namespace NFMWorld.Reactor.CodeEditing;

/// <summary>What the user has typed since the session started.</summary>
/// <param name="LeadingLineContent">The cursor's line up to the cursor.</param>
/// <param name="CharacterCountDelta">Cursor column minus the session's start column, in UTF-16 code units.</param>
public sealed record LineContext(string LeadingLineContent, int CharacterCountDelta);

/// <summary>An item that passed the filter.</summary>
/// <param name="Index">Index into the items passed to the model.</param>
/// <param name="Score">The typed word's score against the item's filter text (or label).</param>
/// <param name="Highlights">Ranges (UTF-16) in the item's label to highlight.</param>
public sealed record ScoredCompletion(int Index, FuzzyScore Score, IReadOnlyList<OffsetRange> Highlights);

/// <summary>Where snippets sort relative to other items.</summary>
public enum SnippetSortOrder
{
    /// <summary>Snippets before other items.</summary>
    Top = 1,
    /// <summary>Snippets after other items.</summary>
    Bottom = 2,
    /// <summary>Snippets sorted like other items (the default).</summary>
    Inline = 0,
}

/// <summary>The editor options the completion model reads.</summary>
public sealed record CompletionModelOptions
{
    /// <summary>Tolerate small typos (swapped neighbouring characters) when filtering.</summary>
    public bool FilterGraceful { get; init; } = true;

    /// <summary>How snippets are sorted.</summary>
    public SnippetSortOrder SnippetSortOrder { get; init; } = SnippetSortOrder.Inline;

    /// <summary>Fuzzy score options.</summary>
    public FuzzyScoreOptions FuzzyScoreOptions { get; init; } = FuzzyScoreOptions.MonacoDefault;
}

/// <summary>Sorted, filtered completion view model.</summary>
public sealed class CompletionModel
{
    private sealed record PreparedItem(
        Utf16Text Label,
        Utf16Text? FilterText,
        int[]? SortTextLow,
        int? OverwriteBefore);

    private enum Refilter
    {
        All,
        Incremental,
    }

    private readonly CompletionItem[] _items;
    private readonly PreparedItem[] _prepared;
    private readonly List<int> _providerOrder;
    private readonly CompletionModelOptions _options;
    private LineContext _lineContext;
    private ScoredCompletion[] _filtered = [];

    public CompletionModel(
        IEnumerable<CompletionItem> items,
        TextPosition position,
        int wordStartColumn,
        LineContext lineContext
    )
        : this(items, position, wordStartColumn, lineContext, new CompletionModelOptions())
    {
    }

    public CompletionModel(
        IEnumerable<CompletionItem> items,
        TextPosition position,
        int wordStartColumn,
        LineContext lineContext,
        CompletionModelOptions options
    )
    {
        _items = items.ToArray();
        _prepared = _items.Select(item => Prepare(item, position, wordStartColumn)).ToArray();
        _lineContext = lineContext;
        _options = options;
        _providerOrder = Enumerable.Range(0, _items.Length).ToList();
        _providerOrder.Sort((a, b) =>
            {
                var comparison = ProviderCompare(_items[a], _prepared[a], _items[b], _prepared[b], options.SnippetSortOrder);

                return comparison != 0 ? comparison : a.CompareTo(b);
            }
        );
        RefilterItems(Refilter.All);
    }

    /// <summary>What the user has typed, as last set.</summary>
    public LineContext LineContext => _lineContext;

    /// <summary>All items, unfiltered, in the order they were passed in.</summary>
    public IReadOnlyList<CompletionItem> Items => _items;

    /// <summary>Filtered and sorted items (score descending, then sort text, then label).</summary>
    public IReadOnlyList<ScoredCompletion> Filtered => _filtered;

    /// <summary>Updates what the user typed and re-filters.</summary>
    public void SetLineContext(LineContext lineContext)
    {
        if (_lineContext == lineContext)
            return;
        var kind = _lineContext.CharacterCountDelta < lineContext.CharacterCountDelta
            ? Refilter.Incremental
            : Refilter.All;
        _lineContext = lineContext;
        RefilterItems(kind);
    }

    /// <summary>
    /// The index into <see cref="Filtered"/> to select initially: the first <c>Preselect</c>
    /// item among those sharing the top score, else 0.
    /// </summary>
    public int PreselectedIndex()
    {
        if (_filtered.Length == 0)
            return 0;
        var top = _filtered[0];

        for (var i = 0; i < _filtered.Length; i++)
        {
            var scored = _filtered[i];

            if (scored.Score.Score != top.Score.Score)
                break;

            if (_items[scored.Index].Preselect)
                return i;
        }

        return 0;
    }

    private void RefilterItems(Refilter kind)
    {
        var source = kind == Refilter.Incremental
            ? _filtered.Select(scored => scored.Index).ToList()
            : _providerOrder.ToList();
        Scorer scorer = !_options.FilterGraceful || source.Count > 2000
            ? Fuzzy.ScoreUtf16
            : Fuzzy.ScoreGracefulAggressiveUtf16;

        var leading = new Utf16Text(_lineContext.LeadingLineContent);
        var delta = _lineContext.CharacterCountDelta;
        var target = new List<(int SourcePosition, ScoredCompletion Scored)>();
        var word = new Utf16Text("");
        int? wordLenCached = null;

        for (var index = 0; index < source.Count; index++)
        {
            var itemIndex = source[index];
            var prepared = _prepared[itemIndex];

            if (prepared.OverwriteBefore is not { } overwriteBefore)
                continue;
            var wordLen = overwriteBefore + delta;

            if (wordLenCached != wordLen)
            {
                var start = Math.Clamp(leading.Length - wordLen, 0, leading.Length);
                word = leading.Slice(start);
                wordLenCached = wordLen;
            }

            FuzzyScore score;
            IReadOnlyList<OffsetRange> highlights;

            if (wordLen == 0)
            {
                score = FuzzyScore.DefaultScore();
                highlights = Array.Empty<OffsetRange>();
            }
            else
            {
                // Skip leading whitespace of the word until the replace range.
                var wordPos = 0;

                while (wordPos < overwriteBefore
                       && wordPos < word.Length
                       && word.Units[wordPos] is 0x20 or 0x09)
                {
                    wordPos++;
                }

                if (wordPos >= wordLen)
                {
                    // Only whitespace: same as having no word.
                    score = FuzzyScore.DefaultScore();
                    highlights = Array.Empty<OffsetRange>();
                }
                else if (prepared.FilterText is { } filterText)
                {
                    // A filterText must match the word; the label is matched separately for highlights.
                    var matched = scorer(word, wordPos, filterText, 0, _options.FuzzyScoreOptions);

                    if (matched is null)
                        continue;

                    if (filterText.SameLowAs(prepared.Label))
                    {
                        score = matched;
                        highlights = matched.Matches;
                    }
                    else
                    {
                        var labelMatch = Fuzzy.AnyScoreUtf16(word, wordPos, prepared.Label, 0);
                        score = matched;
                        highlights = labelMatch.Matches;
                    }
                }
                else
                {
                    var matched = scorer(word, wordPos, prepared.Label, 0, _options.FuzzyScoreOptions);

                    if (matched is null)
                        continue;
                    score = matched;
                    highlights = matched.Matches;
                }
            }

            target.Add((index, new ScoredCompletion(itemIndex, score, highlights)));
        }

        var order = _options.SnippetSortOrder;
        target.Sort((a, b) =>
            {
                var comparison = SnippetCompare(_items[a.Scored.Index].Kind, _items[b.Scored.Index].Kind, order);

                if (comparison != 0)
                    return comparison;
                comparison = b.Scored.Score.Score.CompareTo(a.Scored.Score.Score);

                if (comparison != 0)
                    return comparison;

                return a.SourcePosition.CompareTo(b.SourcePosition);
            }
        );
        _filtered = target.Select(entry => entry.Scored).ToArray();
    }

    private static PreparedItem Prepare(CompletionItem item, TextPosition position, int wordStartColumn)
    {
        var label = new Utf16Text(item.Label);
        int? overwriteBefore;

        if (item.Label.Length == 0)
        {
            overwriteBefore = null;
        }
        else if (item.Range is { } range)
        {
            // Monaco: ranges must be single-line, on the cursor's line.
            overwriteBefore = range.Start.Row != position.Row || range.End.Row != range.Start.Row
                ? null
                : Math.Max(0, position.Column - range.Start.Column);
        }
        else
        {
            overwriteBefore = Math.Max(0, position.Column - wordStartColumn);
        }

        return new PreparedItem(
            label,
            item.FilterText is { } filterText ? new Utf16Text(filterText) : null,
            item.SortText is { } sortText ? new Utf16Text(sortText).Low : null,
            overwriteBefore
        );
    }

    private static int ProviderCompare(
        CompletionItem a,
        PreparedItem aPrepared,
        CompletionItem b,
        PreparedItem bPrepared,
        SnippetSortOrder snippetOrder
    )
    {
        var comparison = SnippetCompare(a.Kind, b.Kind, snippetOrder);

        if (comparison != 0)
            return comparison;
        comparison = aPrepared.SortTextLow is not null && bPrepared.SortTextLow is not null
            ? CompareUnits(aPrepared.SortTextLow, bPrepared.SortTextLow)
            : 0;

        if (comparison != 0)
            return comparison;
        comparison = CompareUnits(aPrepared.Label.Units, bPrepared.Label.Units);

        if (comparison != 0)
            return comparison;

        return ((int)a.Kind).CompareTo((int)b.Kind);
    }

    private static int CompareUnits(int[] a, int[] b)
    {
        var length = Math.Min(a.Length, b.Length);

        for (var i = 0; i < length; i++)
        {
            var comparison = a[i].CompareTo(b[i]);

            if (comparison != 0)
                return comparison;
        }

        return a.Length.CompareTo(b.Length);
    }

    private static int SnippetCompare(CompletionItemKind a, CompletionItemKind b, SnippetSortOrder order)
    {
        var snippetFirst = order switch
        {
            SnippetSortOrder.Top => -1,
            SnippetSortOrder.Bottom => 1,
            _ => 0,
        };

        if (order == SnippetSortOrder.Inline)
            return 0;

        return (a == CompletionItemKind.Snippet, b == CompletionItemKind.Snippet) switch
        {
            (true, false) => snippetFirst,
            (false, true) => -snippetFirst,
            _ => 0,
        };
    }
}
