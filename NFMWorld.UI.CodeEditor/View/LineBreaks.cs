namespace NFMWorld.Reactor.CodeEditing;

/// <summary>Soft-wrap break computation for monospace text.</summary>
public static class MonospaceLineBreaks
{
    /// <summary>Monaco <c>wordWrapBreakBeforeCharacters</c> default.</summary>
    public const string DefaultBreakBefore = "([{‘“〈《「『【〔（［｛｢£¥＄￡￥+＋";

    /// <summary>Monaco <c>wordWrapBreakAfterCharacters</c> default.</summary>
    public const string DefaultBreakAfter =
        " \t})]?|/&.,;¢°′″‰℃、。｡､￠，．：；？！％・･ゝゞヽヾーァィゥェォッャュョヮヵヶぁぃぅぇぉっゃゅょゎゕゖㇰㇱㇲㇳㇴㇵㇶㇷㇸㇹㇺㇻㇼㇽㇾㇿ々〻ｧｨｩｪｫｬｭｮｯｰ”〉》」』】〕）］｝｣";
}

/// <summary>Monaco <c>wrappingIndent</c>.</summary>
public enum WrappingIndent
{
    /// <summary>Continuation lines start at column 0.</summary>
    None,
    /// <summary>Continuation lines get the wrapped line's indentation (the default).</summary>
    Same,
    /// <summary>Continuation lines get the wrapped line's indentation plus one tab stop.</summary>
    Indent,
    /// <summary>Continuation lines get the wrapped line's indentation plus two tab stops.</summary>
    DeepIndent,
}

internal enum WrapCharClass
{
    None,
    BreakBefore,
    BreakAfter,
    BreakIdeographic,
}

/// <summary>Classifies UTF-16 code units for wrapping.</summary>
public sealed class WrapClassifier
{
    private readonly WrapCharClass[] _ascii = new WrapCharClass[256];
    private readonly List<(int Code, WrapCharClass Class)> _other = [];

    public WrapClassifier() : this(MonospaceLineBreaks.DefaultBreakBefore, MonospaceLineBreaks.DefaultBreakAfter)
    {
    }

    /// <summary>
    /// A classifier that breaks before any character of <paramref name="breakBefore"/> and
    /// after any character of <paramref name="breakAfter"/>, and around CJK ideographs and
    /// kana. A character in both sets breaks after.
    /// </summary>
    public WrapClassifier(string breakBefore, string breakAfter)
    {
        foreach (var unit in breakBefore)
            Set(unit, WrapCharClass.BreakBefore);
        foreach (var unit in breakAfter)
            Set(unit, WrapCharClass.BreakAfter);
    }

    public static WrapClassifier Default => new();

    private void Set(int code, WrapCharClass cls)
    {
        if (code < 256)
        {
            _ascii[code] = cls;
        }
        else
        {
            _other.RemoveAll(entry => entry.Code == code);
            _other.Add((code, cls));
        }
    }

    internal WrapCharClass Get(int code)
    {
        if (code < 256)
            return _ascii[code];
        if (code is >= 0x3040 and <= 0x30FF
            || code is >= 0x3400 and <= 0x4DBF
            || code is >= 0x4E00 and <= 0x9FFF)
            return WrapCharClass.BreakIdeographic;

        foreach (var (candidate, cls) in _other)
        {
            if (candidate == code)
                return cls;
        }

        return WrapCharClass.None;
    }

    internal static int CharWidth(int code, int visibleColumn, int tabSize)
    {
        if (code == '\t')
            return tabSize - visibleColumn % tabSize;
        if (Strings.IsFullWidthCharacter(code) || code < 32)
            return 2;

        return 1;
    }

    internal static bool CanBreak(
        WrapCharClass previous,
        int code,
        WrapCharClass current,
        bool keepAll
    ) =>
        code != ' '
        && ((previous == WrapCharClass.BreakAfter && current != WrapCharClass.BreakAfter)
            || (previous != WrapCharClass.BreakBefore && current == WrapCharClass.BreakBefore)
            || (!keepAll && previous == WrapCharClass.BreakIdeographic && current != WrapCharClass.BreakAfter)
            || (!keepAll && current == WrapCharClass.BreakIdeographic && previous != WrapCharClass.BreakBefore));
}

/// <summary>Where one model line wraps. <see cref="BreakOffsets"/> ends with the line length.</summary>
public sealed class LineBreakData
{
    /// <summary>UTF-16 offset in the model line where each output line ends.</summary>
    public IReadOnlyList<int> BreakOffsets { get; }

    /// <summary>
    /// Visible column in the model line of each entry of <see cref="BreakOffsets"/>
    /// (without continuation indentation).
    /// </summary>
    public IReadOnlyList<int> BreakOffsetsVisibleColumn { get; }

    /// <summary>Visible columns of indentation added to continuation lines.</summary>
    public int WrappedTextIndentLength { get; }

    internal LineBreakData(int[] breakOffsets, int[] breakOffsetsVisibleColumn, int wrappedTextIndentLength)
    {
        BreakOffsets = breakOffsets;
        BreakOffsetsVisibleColumn = breakOffsetsVisibleColumn;
        WrappedTextIndentLength = wrappedTextIndentLength;
    }

    /// <summary>Number of output (view) lines the model line wraps into.</summary>
    public int OutputLineCount => BreakOffsets.Count;

    /// <summary>Input (model) offsets covered by output line <paramref name="index"/>.</summary>
    public OffsetRange InputRange(int index)
    {
        var start = index == 0 ? 0 : BreakOffsets[index - 1];

        return new OffsetRange(start, BreakOffsets[index]);
    }

    /// <summary>
    /// The output line containing <paramref name="inputOffset"/>. An offset exactly at a break
    /// belongs to the next line, unless <paramref name="preferPrevious"/>.
    /// </summary>
    public int OutputLineFor(int inputOffset, bool preferPrevious)
    {
        int low = 0, high = BreakOffsets.Count;

        while (low < high)
        {
            var middle = (low + high) / 2;
            var before = preferPrevious
                ? BreakOffsets[middle] < inputOffset
                : BreakOffsets[middle] <= inputOffset;
            if (before)
                low = middle + 1;
            else
                high = middle;
        }

        return Math.Min(low, BreakOffsets.Count - 1);
    }
}

public static class LineBreaks
{
    private static bool IsHighSurrogate(int unit) => unit is >= 0xD800 and <= 0xDBFF;

    private static int WrappedTextIndentLength(string line, int tabSize, int firstBreakColumn, WrappingIndent indent)
    {
        if (indent == WrappingIndent.None)
            return 0;
        var firstNonWhitespace = -1;

        for (var i = 0; i < line.Length; i++)
        {
            if (line[i] != ' ' && line[i] != '\t')
            {
                firstNonWhitespace = i;

                break;
            }
        }

        if (firstNonWhitespace < 0)
            return 0;
        var length = 0;
        for (var i = 0; i < firstNonWhitespace; i++)
            length += line[i] == '\t' ? tabSize - length % tabSize : 1;
        var extraTabs = indent switch
        {
            WrappingIndent.DeepIndent => 2,
            WrappingIndent.Indent => 1,
            _ => 0,
        };
        for (var i = 0; i < extraTabs; i++)
            length += tabSize - length % tabSize;
        // Stick to the start if nothing but the indentation would fit.
        if (length + 2 > firstBreakColumn)
            length = 0;

        return length;
    }

    /// <summary>
    /// Computes wrap points for <paramref name="line"/> at <paramref name="wrappingColumn"/> visible
    /// columns, or <c>null</c> if it fits (or wrapping is off: <c>null</c>).
    /// </summary>
    public static LineBreakData? ComputeLineBreaks(
        WrapClassifier classifier,
        string line,
        int tabSize,
        int? wrappingColumn,
        WrappingIndent wrappingIndent,
        bool keepAll
    )
    {
        if (wrappingColumn is not int firstBreakColumn)
            return null;
        // Fast path for the common short line: without tabs, control or full-width
        // characters no character is wider than one UTF-16 unit.
        var fast = line.Length <= firstBreakColumn;

        if (fast)
        {
            foreach (var ch in line)
            {
                if (ch < ' ' || Strings.IsFullWidthCharacter(ch))
                {
                    fast = false;

                    break;
                }
            }
        }

        if (fast)
            return null;
        var len = line.Length;

        if (len <= 1)
            return null;
        tabSize = Math.Max(1, tabSize);
        var indent = WrappedTextIndentLength(line, tabSize, firstBreakColumn, wrappingIndent);
        var wrappedLineBreakWidth = (long)firstBreakColumn - indent;

        var offsets = new List<int>();
        var offsetsVisible = new List<int>();
        var breakOffset = 0;
        var breakOffsetVisible = 0;
        long breakOffsetWidth = 0;
        long breakingWidth = firstBreakColumn;

        var prevCode = (int)line[0];
        var visible = WrapClassifier.CharWidth(prevCode, 0, tabSize);
        long width = visible;
        var start = 1;

        if (IsHighSurrogate(prevCode))
        {
            visible += 1;
            width += 1;
            prevCode = line[1];
            start = 2;
        }

        var prevClass = classifier.Get(prevCode);
        var i = start;

        while (i < len)
        {
            var charStart = i;
            var code = (int)line[i];
            WrapCharClass cls;
            int charWidth;

            if (IsHighSurrogate(code))
            {
                i += 1;
                cls = WrapCharClass.None;
                charWidth = 2;
            }
            else
            {
                cls = classifier.Get(code);
                charWidth = WrapClassifier.CharWidth(code, visible, tabSize);
            }

            if (WrapClassifier.CanBreak(prevClass, code, cls, keepAll))
            {
                breakOffset = charStart;
                breakOffsetVisible = visible;
                breakOffsetWidth = width;
            }

            visible += charWidth;
            width += charWidth;

            if (width > breakingWidth)
            {
                if (breakOffset == 0 || width - breakOffsetWidth > wrappedLineBreakWidth)
                {
                    breakOffset = charStart;
                    breakOffsetVisible = visible - charWidth;
                    breakOffsetWidth = width - charWidth;
                }

                var lineStart = offsets.Count > 0 ? offsets[^1] : 0;

                if (breakOffset > lineStart)
                {
                    offsets.Add(breakOffset);
                    offsetsVisible.Add(breakOffsetVisible);
                    breakingWidth = breakOffsetWidth + wrappedLineBreakWidth;
                    breakOffset = 0;
                }
            }

            prevCode = code;
            prevClass = cls;
            i += 1;
        }

        if (offsets.Count == 0)
            return null;
        offsets.Add(len);
        offsetsVisible.Add(visible);

        return new LineBreakData(offsets.ToArray(), offsetsVisible.ToArray(), indent);
    }
}
