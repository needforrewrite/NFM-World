namespace NFMWorld.Reactor.CodeEditing;

/// <summary>Bracket matching over the text, skipping brackets in strings and comments.</summary>
internal sealed class Brackets
{
    /// <summary>How far matching scans in each direction, in UTF-16 units.</summary>
    private const int MaxScanUnits = 20_000;

    /// <summary>Documents longer than this are not scanned for unmatched closing brackets.</summary>
    private const int MaxBalanceLines = 10_000;

    private static readonly (string Open, string Close)[] DefaultBrackets = [("(", ")"), ("[", "]"), ("{", "}")];

    private readonly List<(string Open, string Close)> _pairs;

    private Brackets(List<(string Open, string Close)> pairs) => _pairs = pairs;

    public int PairCount => _pairs.Count;

    public string OpenText(int pair) => _pairs[pair].Open;

    public string CloseText(int pair) => _pairs[pair].Close;

    private static bool IsWordUnit(char c) => c == '_' || char.IsAsciiLetterOrDigit(c);

    /// <summary>The configured brackets, or null if the language has none.</summary>
    public static Brackets? Configured(LanguageConfiguration config)
    {
        var pairs = config.Brackets
            .Where(p => p.Open.Length > 0 && p.Close.Length > 0)
            .Select(p => (p.Open, p.Close))
            .ToList();

        return pairs.Count > 0 ? new Brackets(pairs) : null;
    }

    private static Brackets ConfiguredOrDefault(LanguageConfiguration config) =>
        Configured(config) ?? new Brackets(DefaultBrackets.ToList());

    public bool HasOpen(string open) => _pairs.Any(p => p.Open == open);

    private static bool MatchesAt(string line, int i, string text)
    {
        if (!line.AsSpan(i).StartsWith(text))
            return false;
        var wordy = text.All(c => IsWordUnit(c) || c == ' ');

        if (wordy)
        {
            if (i > 0 && IsWordUnit(line[i - 1]))
                return false;
            if (i + text.Length < line.Length && IsWordUnit(line[i + text.Length]))
                return false;
        }

        return true;
    }

    internal readonly record struct Found(int Start, int Len, int Pair, bool IsOpen);

    /// <summary>The brackets in <paramref name="line"/>, left to right, skipping those where <paramref name="skip"/> says so.</summary>
    public List<Found> InLine(string line, Func<int, bool> skip)
    {
        var result = new List<Found>();
        var i = 0;

        while (i < line.Length)
        {
            Found? best = null;

            for (var pair = 0; pair < _pairs.Count; pair++)
            {
                foreach (var (text, isOpen) in new[] { (_pairs[pair].Open, true), (_pairs[pair].Close, false) })
                {
                    if ((best is null || text.Length > best.Value.Len) && MatchesAt(line, i, text))
                        best = new Found(i, text.Length, pair, isOpen);
                }
            }

            if (best is { } found)
            {
                if (!skip(found.Start))
                    result.Add(found);
                i += found.Len;
            }
            else
            {
                i++;
            }
        }

        return result;
    }

    internal static TextRange FoundRange(int row, Found found) =>
        new(new TextPosition(row, found.Start), new TextPosition(row, found.Start + found.Len));

    /// <summary>Monaco <c>hasUnmatchedClosingBracketAfter</c>.</summary>
    public static bool HasUnmatchedClosingBracketAfter(
        ICursorModel model,
        Brackets brackets,
        TextPosition position,
        string open,
        Func<TextPosition, bool> skip
    )
    {
        if (!brackets.HasOpen(open) || model.LineCount > MaxBalanceLines)
            return false;
        var stack = new List<int>();

        for (var row = 0; row < model.LineCount; row++)
        {
            var line = CursorModelHelpers.LineUnits(model, row);

            foreach (var found in brackets.InLine(line, i => skip(new TextPosition(row, i))))
            {
                if (found.IsOpen)
                {
                    stack.Add(found.Pair);

                    continue;
                }

                var close = brackets.CloseText(found.Pair);
                var index = stack.FindLastIndex(p => brackets.CloseText(p) == close);

                if (index >= 0)
                {
                    stack.RemoveRange(index, stack.Count - index);
                }
                else
                {
                    var closesOpen = brackets._pairs.Any(p => p.Open == open && p.Close == close);

                    if (closesOpen && new TextPosition(row, found.Start) >= position)
                        return true;
                }
            }
        }

        return false;
    }

    /// <summary>Monaco <c>findMatchingBracketUp</c>.</summary>
    public static TextRange? FindMatchingBracketUp(
        ICursorModel model,
        Brackets brackets,
        string close,
        TextPosition position,
        Func<TextPosition, bool> skip
    )
    {
        close = close.ToLowerInvariant();
        bool Kind(int pair) => brackets.CloseText(pair) == close;

        if (!Enumerable.Range(0, brackets.PairCount).Any(Kind))
            return null;
        var depth = 0;
        var scanned = 0;
        var row = position.Row;

        while (row >= 0 && scanned <= MaxScanUnits * 50)
        {
            var r = row;
            var line = CursorModelHelpers.LineUnits(model, r);
            scanned += line.Length + 1;
            var found = brackets.InLine(line, i => skip(new TextPosition(r, i)));

            for (var k = found.Count - 1; k >= 0; k--)
            {
                var f = found[k];

                if (r == position.Row && f.Start + f.Len > position.Column)
                    continue;
                if (!Kind(f.Pair))
                    continue;

                if (f.IsOpen)
                {
                    if (depth == 0)
                        return FoundRange(r, f);
                    depth--;
                }
                else
                {
                    depth++;
                }
            }

            row--;
        }

        return null;
    }

    private static TextRange? FindCloseForward(
        ICursorModel model,
        Brackets brackets,
        int pair,
        TextPosition from,
        Func<TextPosition, bool> skip
    )
    {
        var depth = 0;
        var scanned = 0;
        var open = brackets.OpenText(pair);
        var close = brackets.CloseText(pair);

        for (var row = from.Row; row < model.LineCount; row++)
        {
            var line = CursorModelHelpers.LineUnits(model, row);

            foreach (var f in brackets.InLine(line, i => skip(new TextPosition(row, i))))
            {
                if (row == from.Row && f.Start < from.Column)
                    continue;
                var text = f.IsOpen ? brackets.OpenText(f.Pair) : brackets.CloseText(f.Pair);

                if (f.IsOpen && text == open)
                {
                    depth++;
                }
                else if (!f.IsOpen && text == close)
                {
                    if (depth == 0)
                        return FoundRange(row, f);
                    depth--;
                }
            }

            scanned += line.Length + 1;

            if (scanned > MaxScanUnits)
                break;
        }

        return null;
    }

    private static TextRange? FindOpenBackward(
        ICursorModel model,
        Brackets brackets,
        int pair,
        TextPosition to,
        Func<TextPosition, bool> skip
    )
    {
        var depth = 0;
        var scanned = 0;
        var open = brackets.OpenText(pair);
        var close = brackets.CloseText(pair);

        for (var row = to.Row; row >= 0; row--)
        {
            var line = CursorModelHelpers.LineUnits(model, row);
            var found = brackets.InLine(line, i => skip(new TextPosition(row, i)));

            for (var k = found.Count - 1; k >= 0; k--)
            {
                var f = found[k];

                if (row == to.Row && f.Start + f.Len > to.Column)
                    continue;
                var text = f.IsOpen ? brackets.OpenText(f.Pair) : brackets.CloseText(f.Pair);

                if (!f.IsOpen && text == close)
                {
                    depth++;
                }
                else if (f.IsOpen && text == open)
                {
                    if (depth == 0)
                        return FoundRange(row, f);
                    depth--;
                }
            }

            scanned += line.Length + 1;

            if (scanned > MaxScanUnits)
                break;
        }

        return null;
    }

    /// <summary>
    /// The bracket pair to highlight or jump between for a cursor at <paramref name="position"/>:
    /// the pair of the bracket right after the cursor, else right before it, else the nearest enclosing pair.
    /// </summary>
    public static (TextRange Open, TextRange Close)? MatchingBracket(
        ICursorModel model,
        LanguageConfiguration config,
        TextPosition position,
        Func<TextPosition, bool> isSkippable
    )
    {
        if (position.Row >= model.LineCount)
            return null;
        var brackets = ConfiguredOrDefault(config);
        var line = CursorModelHelpers.LineUnits(model, position.Row);
        var found = brackets.InLine(line, i => isSkippable(new TextPosition(position.Row, i)));
        var afterIndex = found.FindIndex(f => f.Start == position.Column);
        var beforeIndex = found.FindIndex(f => f.Start + f.Len == position.Column);

        foreach (var index in new[] { afterIndex, beforeIndex })
        {
            if (index < 0)
                continue;
            var f = found[index];
            var range = FoundRange(position.Row, f);

            if (f.IsOpen)
            {
                if (FindCloseForward(model, brackets, f.Pair, range.End, isSkippable) is { } close)
                    return (range, close);
            }
            else if (FindOpenBackward(model, brackets, f.Pair, range.Start, isSkippable) is { } open)
            {
                return (open, range);
            }
        }

        var pendingCloses = new List<int>();
        var scanned = 0;

        for (var row = position.Row; row >= 0; row--)
        {
            var rLine = CursorModelHelpers.LineUnits(model, row);
            var inLine = brackets.InLine(rLine, i => isSkippable(new TextPosition(row, i)));

            for (var k = inLine.Count - 1; k >= 0; k--)
            {
                var f = inLine[k];

                if (row == position.Row && f.Start + f.Len > position.Column)
                    continue;

                if (!f.IsOpen)
                {
                    pendingCloses.Add(f.Pair);
                }
                else
                {
                    var index = pendingCloses.FindLastIndex(p => brackets.CloseText(p) == brackets.CloseText(f.Pair));

                    if (index >= 0)
                    {
                        pendingCloses.RemoveRange(index, pendingCloses.Count - index);
                    }
                    else
                    {
                        var openRange = FoundRange(row, f);
                        var close = FindCloseForward(model, brackets, f.Pair, openRange.End, isSkippable);

                        if (close is null)
                            return null;

                        return (openRange, close.Value);
                    }
                }
            }

            scanned += rLine.Length + 1;

            if (scanned > MaxScanUnits)
                break;
        }

        return null;
    }
}
