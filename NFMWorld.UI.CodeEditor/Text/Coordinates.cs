namespace NFMWorld.Reactor.CodeEditing;

// Every offset and column counts UTF-16 code units; rows and columns are 0-based.

/// <summary>Which side a position leans to when it has to move.</summary>
public enum Bias
{
    Left,
    Right,
}

public readonly record struct TextPosition(int Row, int Column) : IComparable<TextPosition>
{
    public static TextPosition Zero => default;

    /// <summary>Resolves to the end of any text.</summary>
    public static TextPosition Max => new(int.MaxValue, int.MaxValue);

    public int CompareTo(TextPosition other)
    {
        var row = Row.CompareTo(other.Row);

        return row != 0 ? row : Column.CompareTo(other.Column);
    }

    public static bool operator <(TextPosition a, TextPosition b) => a.CompareTo(b) < 0;
    public static bool operator >(TextPosition a, TextPosition b) => a.CompareTo(b) > 0;
    public static bool operator <=(TextPosition a, TextPosition b) => a.CompareTo(b) <= 0;
    public static bool operator >=(TextPosition a, TextPosition b) => a.CompareTo(b) >= 0;

    /// <summary>Extends <paramref name="a"/> by a text extent (not a component-wise sum).</summary>
    public static TextPosition operator +(TextPosition a, TextPosition extent) =>
        extent.Row == 0
            ? new TextPosition(a.Row, a.Column + extent.Column)
            : new TextPosition(a.Row + extent.Row, extent.Column);

    /// <summary>The extent from <paramref name="b"/> to <paramref name="a"/>; requires b &lt;= a.</summary>
    public static TextPosition operator -(TextPosition a, TextPosition b) =>
        a.Row == b.Row
            ? new TextPosition(0, a.Column - b.Column)
            : new TextPosition(a.Row - b.Row, a.Column);
}

public readonly record struct OffsetRange(int Start, int End)
{
    public int Length => End - Start;
    public bool IsEmpty => Start >= End;
}

public readonly record struct TextRange(TextPosition Start, TextPosition End)
{
    public bool IsEmpty => Start == End;
}
