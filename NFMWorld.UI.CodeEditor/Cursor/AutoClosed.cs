namespace NFMWorld.Reactor.CodeEditing;

/// <summary>A closing character the editor inserted while auto-closing a pair.</summary>
public readonly record struct AutoClosedPair(TextRange Closing, TextRange Enclosing);

/// <summary>One typing operation's auto-closed pairs (one per cursor).</summary>
internal sealed class AutoClosedAction
{
    public List<TextRange> Closing { get; init; } = [];
    public List<TextRange> Enclosing { get; init; } = [];

    /// <summary>Monaco <c>AutoClosedAction.isValid</c>: every cursor must be strictly inside its enclosing range, on one line.</summary>
    public bool IsValid(IReadOnlyList<Selection> selections)
    {
        var enclosing = new List<TextRange>(Enclosing);

        if (enclosing.Any(r => r.Start.Row != r.End.Row))
            return false;
        enclosing.Sort((a, b) =>
            {
                var c = a.Start.CompareTo(b.Start);

                return c != 0 ? c : a.End.CompareTo(b.End);
            }
        );
        var sortedSelections = selections.Select(s => s.Range).ToList();
        sortedSelections.Sort((a, b) =>
            {
                var c = a.Start.CompareTo(b.Start);

                return c != 0 ? c : a.End.CompareTo(b.End);
            }
        );

        for (var i = 0; i < sortedSelections.Count; i++)
        {
            if (i >= enclosing.Count)
                return false;
            var range = enclosing[i];
            var selection = sortedSelections[i];

            // Monaco `Range.strictContainsRange`.
            if (!(range.Start < selection.Start && selection.End < range.End))
                return false;
        }

        return true;
    }
}

/// <summary>The closing characters the editor auto-inserted and has not given up on yet.</summary>
public sealed class AutoClosedRanges
{
    private readonly List<AutoClosedAction> _actions = [];

    /// <summary>The auto-inserted closing characters (Monaco <c>getAutoClosedCharacters</c>).</summary>
    public List<TextRange> ClosingRanges()
    {
        var result = new List<TextRange>();
        foreach (var action in _actions)
            result.AddRange(action.Closing);

        return result;
    }

    /// <summary>True if no auto-closed characters are tracked.</summary>
    public bool IsEmpty => _actions.Count == 0;

    /// <summary>Forgets all auto-closed characters.</summary>
    public void Clear() => _actions.Clear();

    /// <summary>Carries the ranges through <paramref name="edits"/> in coordinates of <paramref name="modelBefore"/>.</summary>
    public void Transform(ICursorModel modelBefore, IReadOnlyList<(TextRange Range, string Text)> edits)
    {
        if (edits.Count == 0)
            return;

        foreach (var action in _actions)
        {
            EditExecutor.TransformRanges(modelBefore, action.Closing, edits);
            EditExecutor.TransformRanges(modelBefore, action.Enclosing, edits);
        }
    }

    /// <summary>Records the pairs one operation auto-closed, in coordinates after its edits.</summary>
    public void Push(IReadOnlyList<AutoClosedPair> pairs)
    {
        if (pairs.Count == 0)
            return;
        _actions.Add(new AutoClosedAction
        {
            Closing = [.. pairs.Select(p => p.Closing)],
            Enclosing = [.. pairs.Select(p => p.Enclosing)],
        });
    }

    /// <summary>Drops the pairs whose cursors left them.</summary>
    public void Validate(IReadOnlyList<Selection> selections) =>
        _actions.RemoveAll(action => !action.IsValid(selections));
}
