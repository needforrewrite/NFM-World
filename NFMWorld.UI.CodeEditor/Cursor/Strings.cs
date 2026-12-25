using System.Globalization;

namespace NFMWorld.Reactor.CodeEditing;

/// <summary>
/// String helpers for cursor logic, measured in UTF-16 code units like Monaco.
/// Grapheme clusters come from <see cref="StringInfo"/> (UAX #29).
/// </summary>
public static class Strings
{
    /// <summary>The number of UTF-16 code units in <paramref name="s"/>.</summary>
    public static int Utf16Len(string s) => s.Length;

    /// <summary>A grapheme cluster of a line: start offset, UTF-16 length and first code point.</summary>
    public readonly record struct Grapheme(int Start, int Len, int First);

    public static IEnumerable<Grapheme> Graphemes(string line)
    {
        var enumerator = StringInfo.GetTextElementEnumerator(line);

        while (enumerator.MoveNext())
        {
            var start = enumerator.ElementIndex;
            var g = (string)enumerator.Current;

            yield return new Grapheme(start, g.Length, CodePointAt(g, 0));
        }
    }

    private static int CodePointAt(string s, int index)
    {
        if (index < 0 || index >= s.Length)
            return 0;
        if (char.IsHighSurrogate(s[index]) && index + 1 < s.Length && char.IsLowSurrogate(s[index + 1]))
            return char.ConvertToUtf32(s[index], s[index + 1]);

        return s[index];
    }

    /// <summary>Monaco <c>strings.nextCharLength</c>: UTF-16 length of the grapheme starting at (or containing) <paramref name="offset"/>.</summary>
    public static int NextCharLength(string line, int offset)
    {
        foreach (var g in Graphemes(line))
        {
            if (g.Start + g.Len > offset)
                return g.Start + g.Len - offset;
        }

        return 0;
    }

    /// <summary>Monaco <c>strings.prevCharLength</c>: UTF-16 length of the grapheme ending at (or containing) <paramref name="offset"/>.</summary>
    public static int PrevCharLength(string line, int offset)
    {
        int? lastStart = null;

        foreach (var g in Graphemes(line))
        {
            if (g.Start >= offset)
                break;
            lastStart = g.Start;
        }

        return lastStart is { } start ? offset - start : 0;
    }

    /// <summary>Monaco <c>strings.isFullWidthCharacter</c>.</summary>
    public static bool IsFullWidthCharacter(int codePoint) =>
        (codePoint >= 0x2E80 && codePoint <= 0xD7AF)
        || (codePoint >= 0xF900 && codePoint <= 0xFAFF)
        || (codePoint >= 0xFF01 && codePoint <= 0xFF5E)
        || (codePoint >= 0xFFE0 && codePoint <= 0xFFE6);

    public static bool IsFullWidthCharacter(char c) => IsFullWidthCharacter((int)c);

    /// <summary>Monaco <c>strings.isEmojiImprecise</c>.</summary>
    public static bool IsEmojiImprecise(int x) =>
        (x >= 0x1F1E6 && x <= 0x1F1FF)
        || x == 8986
        || x == 8987
        || x == 9200
        || x == 9203
        || (x >= 9728 && x <= 10175)
        || x == 11088
        || x == 11093
        || (x >= 127744 && x <= 128591)
        || (x >= 128640 && x <= 128764)
        || (x >= 128992 && x <= 129008)
        || (x >= 129280 && x <= 129535)
        || (x >= 129648 && x <= 129782);

    private static bool IsWhitespaceUnit(char c) => c == ' ' || c == '\t';

    /// <summary>Monaco <c>strings.firstNonWhitespaceIndex</c> (only space and tab count).</summary>
    public static int? FirstNonWhitespaceIndex(string line)
    {
        for (var i = 0; i < line.Length; i++)
        {
            if (!IsWhitespaceUnit(line[i]))
                return i;
        }

        return null;
    }

    /// <summary>Monaco <c>strings.lastNonWhitespaceIndex</c>, searching from <paramref name="startIndex"/> (inclusive) backwards.</summary>
    public static int? LastNonWhitespaceIndex(string line, int? startIndex)
    {
        var end = startIndex is { } i ? Math.Min(i + 1, line.Length) : line.Length;

        for (var at = end - 1; at >= 0; at--)
        {
            if (!IsWhitespaceUnit(line[at]))
                return at;
        }

        return null;
    }

    /// <summary>Monaco <c>strings.getLeadingWhitespace</c>.</summary>
    public static string LeadingWhitespace(string line)
    {
        var end = 0;
        while (end < line.Length && (line[end] == ' ' || line[end] == '\t'))
            end++;

        return line[..end];
    }

    /// <summary>UTF-16 length of the leading whitespace (Monaco <c>indentOfLine</c>).</summary>
    public static int IndentLen(string line) => LeadingWhitespace(line).Length;

    /// <summary>The prefix of <paramref name="s"/> that is <paramref name="units"/> UTF-16 code units long (clamped).</summary>
    public static string Utf16Prefix(string s, int units)
    {
        var count = 0;

        for (var i = 0; i < s.Length;)
        {
            if (count >= units)
                return s[..i];
            var len = char.IsHighSurrogate(s[i]) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1]) ? 2 : 1;
            count += len;
            i += len;
        }

        return s;
    }

    /// <summary>The substring of <paramref name="s"/> between two UTF-16 offsets (clamped).</summary>
    public static string Utf16Slice(string s, int start, int end)
    {
        end = Math.Min(end, s.Length);
        start = Math.Min(start, end);

        return s[start..end];
    }

    // cursorColumns.ts

    private static int NextVisibleColumn(int codePoint, int visibleColumn, int tabSize)
    {
        if (codePoint == '\t')
            return NextRenderTabStop(visibleColumn, tabSize);
        if (IsFullWidthCharacter(codePoint) || IsEmojiImprecise(codePoint))
            return visibleColumn + 2;

        return visibleColumn + 1;
    }

    /// <summary>Monaco <c>CursorColumns.visibleColumnFromColumn</c>, with a 0-based <paramref name="column"/>.</summary>
    public static int VisibleColumnFromColumn(string line, int column, int tabSize)
    {
        var result = 0;

        foreach (var g in Graphemes(line))
        {
            if (g.Start >= column)
                break;
            result = NextVisibleColumn(g.First, result, tabSize);
        }

        return result;
    }

    /// <summary>Monaco <c>CursorColumns.columnFromVisibleColumn</c>, returning a 0-based column.</summary>
    public static int ColumnFromVisibleColumn(string line, long visibleColumn, int tabSize)
    {
        if (visibleColumn <= 0)
            return 0;
        long beforeVisibleColumn = 0;
        var beforeColumn = 0;

        foreach (var g in Graphemes(line))
        {
            var afterVisibleColumn = NextVisibleColumn(g.First, (int)beforeVisibleColumn, tabSize);
            var afterColumn = g.Start + g.Len;

            if (afterVisibleColumn >= visibleColumn)
            {
                var beforeDelta = visibleColumn - beforeVisibleColumn;
                var afterDelta = afterVisibleColumn - visibleColumn;

                return afterDelta < beforeDelta ? afterColumn : beforeColumn;
            }

            beforeVisibleColumn = afterVisibleColumn;
            beforeColumn = afterColumn;
        }

        return line.Length;
    }

    /// <summary>Monaco <c>CursorColumns.nextRenderTabStop</c> (0-based visible columns).</summary>
    public static int NextRenderTabStop(int visibleColumn, int tabSize) =>
        visibleColumn + tabSize - visibleColumn % tabSize;

    /// <summary>Monaco <c>CursorColumns.nextIndentTabStop</c>.</summary>
    public static int NextIndentTabStop(int visibleColumn, int indentSize) =>
        NextRenderTabStop(visibleColumn, indentSize);

    /// <summary>Monaco <c>CursorColumns.prevRenderTabStop</c>.</summary>
    public static int PrevRenderTabStop(int column, int tabSize)
    {
        if (column == 0)
            return 0;

        return (column - 1) - (column - 1) % tabSize;
    }

    /// <summary>Monaco <c>CursorColumns.prevIndentTabStop</c>.</summary>
    public static int PrevIndentTabStop(int column, int indentSize) =>
        PrevRenderTabStop(column, indentSize);

    // indentation.ts

    /// <summary>Monaco <c>normalizeIndentation</c>.</summary>
    public static string NormalizeIndentation(string s, int indentSize, bool insertSpaces)
    {
        var ws = LeadingWhitespace(s);
        var spacesCnt = 0;

        foreach (var c in ws)
        {
            if (c == '\t')
                spacesCnt = NextIndentTabStop(spacesCnt, indentSize);
            else
                spacesCnt++;
        }

        var result = "";

        if (!insertSpaces)
        {
            var tabsCnt = spacesCnt / indentSize;
            spacesCnt %= indentSize;
            result += new string('\t', tabsCnt);
        }

        result += new string(' ', spacesCnt);
        result += s[ws.Length..];

        return result;
    }

    // strings.getLeftDeleteOffset

    private const int ZeroWidthJoiner = 0x200D;
    private const int EmojiVariantSelector = 0xFE0F;
    private const int EnclosingKeyCap = 0x20E3;

    private static bool IsEmojiModifier(int codePoint) => codePoint >= 0x1F3FB && codePoint <= 0x1F3FF;

    private static bool IsHighSurrogate(char c) => c >= 0xD800 && c <= 0xDBFF;

    private static bool IsLowSurrogate(char c) => c >= 0xDC00 && c <= 0xDFFF;

    /// <summary>Monaco <c>CodePointIterator.prevCodePoint</c>: returns the code point before <paramref name="offset"/> and moves it back over it.</summary>
    private static int PrevCodePoint(string units, ref int offset)
    {
        var c = units[offset - 1];

        if (IsLowSurrogate(c) && offset > 1)
        {
            var h = units[offset - 2];

            if (IsHighSurrogate(h))
            {
                offset -= 2;

                return 0x10000 + ((h - 0xD800) << 10) + (c - 0xDC00);
            }
        }

        offset -= 1;

        return c;
    }

    /// <summary>Monaco <c>strings.getLeftDeleteOffset</c>: the offset after a left delete at <paramref name="offset"/>.</summary>
    public static int LeftDeleteOffset(int offset, string line)
    {
        if (offset == 0)
            return 0;
        if (OffsetBeforeLastEmojiComponent(offset, line) is { } o)
            return o;
        var at = offset;
        PrevCodePoint(line, ref at);

        return at;
    }

    private static int? OffsetBeforeLastEmojiComponent(int initialOffset, string units)
    {
        var offset = initialOffset;
        var codePoint = PrevCodePoint(units, ref offset);

        while (IsEmojiModifier(codePoint)
               || codePoint == EmojiVariantSelector
               || codePoint == EnclosingKeyCap)
        {
            if (offset == 0)
                return null;
            codePoint = PrevCodePoint(units, ref offset);
        }

        if (!IsEmojiImprecise(codePoint))
            return null;
        var result = offset;

        if (result > 0)
        {
            var optionalZwj = PrevCodePoint(units, ref offset);
            if (optionalZwj == ZeroWidthJoiner)
                result = offset;
        }

        return result;
    }

    /// <summary>True if the UTF-16 unit before <paramref name="column"/> is a high surrogate.</summary>
    public static bool SplitsSurrogatePair(string line, int column)
    {
        if (column == 0)
            return false;

        return column <= line.Length && IsHighSurrogate(line[column - 1]);
    }

    // cursorAtomicMoveOperations.ts

    public enum AtomicDirection
    {
        Left,
        Right,
        Nearest,
    }

    /// <summary>
    /// Monaco <c>AtomicTabMoveOperations.whitespaceVisibleColumn</c>. Returns
    /// (prevTabStopPosition, prevTabStopVisibleColumn, visibleColumn), with -1 meaning "not applicable".
    /// </summary>
    private static (long PrevTabStopPosition, long PrevTabStopVisibleColumn, long VisibleColumn)
        WhitespaceVisibleColumn(string line, int position, int tabSize)
    {
        long visibleColumn = 0;
        long prevTabStopPosition = -1;
        long prevTabStopVisibleColumn = -1;

        for (var i = 0; i < line.Length; i++)
        {
            if (i == position)
                return (prevTabStopPosition, prevTabStopVisibleColumn, visibleColumn);

            if (visibleColumn % tabSize == 0)
            {
                prevTabStopPosition = i;
                prevTabStopVisibleColumn = visibleColumn;
            }

            switch (line[i])
            {
                case ' ':
                    visibleColumn += 1;

                    break;
                case '\t':
                    visibleColumn = NextRenderTabStop((int)visibleColumn, tabSize);

                    break;
                default:

                    return (-1, -1, -1);
            }
        }

        if (position == line.Length)
            return (prevTabStopPosition, prevTabStopVisibleColumn, visibleColumn);

        return (-1, -1, -1);
    }

    /// <summary>Monaco <c>AtomicTabMoveOperations.atomicPosition</c> (0-based in and out).</summary>
    public static int? AtomicPosition(string line, int position, int tabSize, AtomicDirection direction)
    {
        long tab = tabSize;
        var (prevTabStopPosition, prevTabStopVisibleColumn, visibleColumn) =
            WhitespaceVisibleColumn(line, position, tabSize);

        if (visibleColumn == -1)
            return null;
        bool left;

        switch (direction)
        {
            case AtomicDirection.Left:
                left = true;

                break;
            case AtomicDirection.Right:
                left = false;

                break;
            default:

                if (visibleColumn % tab == 0)
                    return position;
                left = visibleColumn % tab <= tab / 2.0;

                break;
        }

        long? Step(long current, char ch) => ch switch
        {
            ' ' => current + 1,
            '\t' => NextRenderTabStop((int)current, tabSize),
            _ => null,
        };

        if (left)
        {
            if (prevTabStopPosition == -1)
                return null;
            var current = prevTabStopVisibleColumn;

            for (var i = (int)prevTabStopPosition; i < line.Length; i++)
            {
                if (current == prevTabStopVisibleColumn + tab)
                    return (int)prevTabStopPosition;
                var next = Step(current, line[i]);

                if (next is null)
                    return null;
                current = next.Value;
            }

            if (current == prevTabStopVisibleColumn + tab)
                return (int)prevTabStopPosition;

            return null;
        }

        var target = NextRenderTabStop((int)visibleColumn, tabSize);
        var currentRight = visibleColumn;

        for (var i = position; i < line.Length; i++)
        {
            if (currentRight == target)
                return i;
            var next = Step(currentRight, line[i]);

            if (next is null)
                return null;
            currentRight = next.Value;
        }

        if (currentRight == target)
            return line.Length;

        return null;
    }
}
