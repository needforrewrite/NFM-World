using System.Text;
using System.Text.RegularExpressions;

namespace NFMWorld.Reactor.CodeEditing;

/// <summary>What to search for.</summary>
public sealed record SearchParams
{
    /// <summary>The text or regular expression to find.</summary>
    public string Query { get; init; } = "";

    /// <summary>Treat <see cref="Query"/> as a regular expression rather than literal text.</summary>
    public bool IsRegex { get; init; }

    /// <summary>Match case exactly; otherwise case-insensitive.</summary>
    public bool MatchCase { get; init; }

    /// <summary>Word separators for whole-word matching; <c>null</c> matches anywhere.</summary>
    public string? WordSeparators { get; init; }

    public SearchParams()
    {
    }

    public SearchParams(string query, bool isRegex, bool matchCase, string? wordSeparators = null)
    {
        Query = query;
        IsRegex = isRegex;
        MatchCase = matchCase;
        WordSeparators = wordSeparators;
    }

    /// <summary>
    /// Compiles the search, or <c>null</c> for an empty query or an invalid regex.
    /// Regular expressions run with a 250 ms match timeout.
    /// </summary>
    public SearchData? Parse()
    {
        if (Query.Length == 0)
            return null;
        var multiline = IsRegex ? Search.IsMultilineRegexSource(Query) : Query.Contains('\n');
        var source = IsRegex ? Query : Regex.Escape(Query);
        var options = RegexOptions.Multiline | RegexOptions.CultureInvariant;
        if (!MatchCase)
            options |= RegexOptions.IgnoreCase;
        Regex regex;

        try
        {
            regex = new Regex(source, options, TimeSpan.FromMilliseconds(250));
        }
        catch (ArgumentException)
        {
            return null;
        }

        return new SearchData(regex, multiline, WordSeparators);
    }
}

/// <summary>A compiled search.</summary>
public sealed class SearchData
{
    internal Regex Regex { get; }
    private readonly WordSeparators? _wordSeparators;

    internal SearchData(Regex regex, bool multiline, string? wordSeparators)
    {
        Regex = regex;
        IsMultiline = multiline;
        _wordSeparators = wordSeparators is null ? null : new WordSeparators(wordSeparators);
    }

    /// <summary>
    /// True if matches can span lines (the regex can match a line break, or the literal
    /// query contains one), so the search runs over the whole text instead of line by line.
    /// </summary>
    public bool IsMultiline { get; }

    private sealed record WordSeparators(string Value)
    {
        public bool IsBoundary(Rune ch) =>
            ch.Value is ' ' or '\t' or '\r' or '\n'
            || (ch.Value <= 0xFFFF && Value.IndexOf((char)ch.Value) >= 0);
    }

    /// <summary>Whole-word boundaries on both sides of the match.</summary>
    private bool IsValid(string text, OffsetRange range)
    {
        if (_wordSeparators is null)
            return true;
        var before = RuneBefore(text, range.Start);
        var first = range.IsEmpty ? null : RuneAt(text, range.Start);
        var after = RuneAt(text, range.End);
        var last = range.IsEmpty ? null : RuneBefore(text, range.End);
        var left = before is not Rune b || _wordSeparators.IsBoundary(b) || (first is Rune f && _wordSeparators.IsBoundary(f));
        var right = after is not Rune a || _wordSeparators.IsBoundary(a) || (last is Rune l && _wordSeparators.IsBoundary(l));

        return left && right;
    }

    private static Rune? RuneAt(string text, int index)
    {
        if (index < 0 || index >= text.Length)
            return null;

        return Rune.TryGetRuneAt(text, index, out var rune) ? rune : null;
    }

    private static Rune? RuneBefore(string text, int index)
    {
        if (index <= 0)
            return null;
        var at = index - 1;
        if (at > 0 && char.IsLowSurrogate(text[at]) && char.IsHighSurrogate(text[at - 1]))
            at--;

        return Rune.TryGetRuneAt(text, at, out var rune) ? rune : null;
    }

    private static int UnitLengthAt(string text, int index) =>
        index + 1 < text.Length && char.IsHighSurrogate(text[index]) && char.IsLowSurrogate(text[index + 1]) ? 2 : 1;

    /// <summary>Valid matches in <paramref name="text"/> starting at or after <paramref name="from"/>.</summary>
    internal IEnumerable<OffsetRange> MatchesIn(string text, int from)
    {
        var at = from;
        int? previousEnd = null;

        while (at <= text.Length)
        {
            if (previousEnd == text.Length)
                yield break;
            Match match;

            try
            {
                match = Regex.Match(text, at);
            }
            catch (RegexMatchTimeoutException)
            {
                yield break;
            }

            if (!match.Success)
                yield break;
            var start = match.Index;
            var end = match.Index + match.Length;
            previousEnd = end;

            if (start == end)
            {
                // Step over the next character so empty matches advance.
                at = end >= text.Length ? end + 1 : end + UnitLengthAt(text, end);
            }
            else
            {
                at = end;
            }

            if (IsValid(text, new OffsetRange(start, end)))
                yield return new OffsetRange(start, end);
        }
    }
}

public static class Search
{
    /// <summary>Whether a regex can match across lines.</summary>
    public static bool IsMultilineRegexSource(string source)
    {
        for (var i = 0; i < source.Length; i++)
        {
            var ch = source[i];

            if (ch == '\n')
                return true;

            if (ch != '\\')
                continue;

            if (i + 1 >= source.Length)
                return false;
            var next = source[++i];

            if (next is 'n' or 'r' or 'W')
                return true;
        }

        return false;
    }

    /// <summary>All matches within <paramref name="range"/> of <paramref name="rope"/>, up to <paramref name="limit"/>.</summary>
    public static List<OffsetRange> FindMatches(Rope rope, SearchData data, OffsetRange range, int limit)
    {
        var start = Math.Min(range.Start, rope.Length);
        var end = Math.Min(range.End, rope.Length);
        var result = new List<OffsetRange>();

        if (data.IsMultiline)
        {
            var text = rope.TextForRange(new OffsetRange(start, end));

            foreach (var match in data.MatchesIn(text, 0))
            {
                result.Add(new OffsetRange(start + match.Start, start + match.End));

                if (result.Count >= limit)
                    break;
            }

            return result;
        }

        var firstRow = rope.OffsetToPosition(start).Row;
        var lastRow = rope.OffsetToPosition(end).Row;
        var firstLine = rope.LineRange(firstRow);
        var lastLine = rope.LineRange(lastRow);
        rope.ForEachLine(
            new OffsetRange(firstLine.Start, lastLine.End),
            (lineStart, line) =>
            {
                var from = Math.Min(Math.Max(0, start - lineStart), line.Length);
                var until = end - lineStart;

                foreach (var match in data.MatchesIn(line, from))
                {
                    if (match.End > until || result.Count >= limit)
                        break;
                    result.Add(new OffsetRange(lineStart + match.Start, lineStart + match.End));
                }

                return result.Count < limit;
            }
        );

        return result;
    }

    /// <summary>The first match starting at or after <paramref name="from"/>, wrapping to the start.</summary>
    public static OffsetRange? FindNext(Rope rope, SearchData data, int from)
    {
        from = Math.Min(from, rope.Length);

        if (data.IsMultiline)
        {
            var text = rope.ToString();

            foreach (var match in data.MatchesIn(text, from))
                return match;
            foreach (var match in data.MatchesIn(text, 0))
                return match;

            return null;
        }

        var startRow = rope.OffsetToPosition(from).Row;
        var lineCount = rope.LineCount;

        for (var i = 0; i <= lineCount; i++)
        {
            var row = (startRow + i) % lineCount;
            var lineRange = rope.LineRange(row);
            var line = rope.TextForRange(lineRange);
            var fromColumn = i == 0 ? from - lineRange.Start : 0;
            using var matches = data.MatchesIn(line, fromColumn).GetEnumerator();

            if (!matches.MoveNext())
                continue;
            var match = matches.Current;

            if (i == lineCount && match.Start >= from - lineRange.Start)
            {
                // Wrapped back to the start row: only matches before `from`.
                return null;
            }

            return new OffsetRange(lineRange.Start + match.Start, lineRange.Start + match.End);
        }

        return null;
    }

    /// <summary>The last match ending at or before <paramref name="before"/>, wrapping to the end.</summary>
    public static OffsetRange? FindPrevious(Rope rope, SearchData data, int before)
    {
        before = Math.Min(before, rope.Length);

        if (data.IsMultiline)
        {
            var text = rope.ToString();
            var all = data.MatchesIn(text, 0).ToList();

            for (var i = all.Count - 1; i >= 0; i--)
            {
                if (all[i].End <= before)
                    return all[i];
            }

            return all.Count > 0 ? all[^1] : null;
        }

        var startRow = rope.OffsetToPosition(before).Row;
        var lineCount = rope.LineCount;

        for (var i = 0; i <= lineCount; i++)
        {
            var row = (startRow + lineCount - i % lineCount) % lineCount;
            var lineRange = rope.LineRange(row);
            var line = rope.TextForRange(lineRange);
            var limit = i == 0 ? before - lineRange.Start : line.Length;
            limit = Math.Clamp(limit, 0, line.Length);
            // Search the line truncated at the position.
            var truncated = line[..limit];
            OffsetRange? last = null;
            foreach (var match in data.MatchesIn(truncated, 0))
                last = match;

            if (last is { } found)
                return new OffsetRange(lineRange.Start + found.Start, lineRange.Start + found.End);
        }

        return null;
    }

    /// <summary>
    /// The text a match was found in and its start offset: the match's line, or the whole
    /// text for multiline searches.
    /// </summary>
    public static (string Text, int Start) MatchContext(Rope rope, SearchData data, OffsetRange matched)
    {
        if (data.IsMultiline)
            return (rope.TextForRange(new OffsetRange(0, rope.Length)), 0);
        var row = rope.OffsetToPosition(matched.Start).Row;
        var line = rope.LineRange(row);

        return (rope.TextForRange(line), line.Start);
    }

    /// <summary>
    /// Expands <c>$1</c>, <c>$&amp;</c> and <c>$$</c> in a regex replace pattern for the match at
    /// <paramref name="matched"/> in <paramref name="haystack"/>.
    /// </summary>
    public static string ExpandReplacement(
        SearchData data,
        bool isRegex,
        string haystack,
        OffsetRange matched,
        string replacement
    )
    {
        if (!isRegex)
            return replacement;
        Match match;

        try
        {
            match = data.Regex.Match(haystack, Math.Clamp(matched.Start, 0, haystack.Length));
        }
        catch (RegexMatchTimeoutException)
        {
            return replacement;
        }

        if (!match.Success || match.Index != matched.Start || match.Length != matched.Length)
            return replacement;

        StringBuilder output = new();

        for (var i = 0; i < replacement.Length; i++)
        {
            var ch = replacement[i];

            if (ch != '$')
            {
                if (ch == '\\' && i + 1 < replacement.Length)
                {
                    var next = replacement[i + 1];

                    if (next == 'n')
                    {
                        i++;
                        output.Append('\n');

                        continue;
                    }

                    if (next == 't')
                    {
                        i++;
                        output.Append('\t');

                        continue;
                    }

                    if (next == '\\')
                    {
                        i++;
                        output.Append('\\');

                        continue;
                    }
                }

                output.Append(ch);

                continue;
            }

            if (i + 1 >= replacement.Length)
            {
                output.Append('$');

                continue;
            }

            var after = replacement[i + 1];

            if (after == '$')
            {
                i++;
                output.Append('$');
            }
            else if (after == '&')
            {
                i++;
                output.Append(match.Value);
            }
            else if (after is >= '0' and <= '9')
            {
                var digits = new StringBuilder();

                while (i + 1 < replacement.Length && replacement[i + 1] is >= '0' and <= '9')
                {
                    digits.Append(replacement[i + 1]);
                    i++;
                }

                var index = int.TryParse(digits.ToString(), out var parsed) ? parsed : 0;
                if (index >= 0 && index < match.Groups.Count)
                    output.Append(match.Groups[index].Value);
            }
            else
            {
                output.Append('$');
            }
        }

        return output.ToString();
    }
}
