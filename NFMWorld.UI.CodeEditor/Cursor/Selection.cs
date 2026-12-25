namespace NFMWorld.Reactor.CodeEditing;

/// <summary>A selection: <see cref="Anchor"/> is where it started and <see cref="Head"/> is the cursor position.</summary>
public readonly record struct Selection(TextPosition Anchor, TextPosition Head)
{
    /// <summary>An empty selection (a plain cursor) at <paramref name="p"/>.</summary>
    public static Selection Collapsed(TextPosition p) => new(p, p);

    /// <summary>A selection covering <paramref name="range"/>, reversed (head at the start) if <paramref name="reversed"/>.</summary>
    public static Selection FromRange(TextRange range, bool reversed = false) =>
        reversed ? new Selection(range.End, range.Start) : new Selection(range.Start, range.End);

    /// <summary>The earlier of <see cref="Anchor"/> and <see cref="Head"/>.</summary>
    public TextPosition Start => Anchor < Head ? Anchor : Head;

    /// <summary>The later of <see cref="Anchor"/> and <see cref="Head"/>.</summary>
    public TextPosition End => Anchor > Head ? Anchor : Head;

    /// <summary>True if <see cref="Anchor"/> and <see cref="Head"/> coincide.</summary>
    public bool IsEmpty => Anchor == Head;

    /// <summary>True if the head comes before the anchor (Monaco <c>SelectionDirection.RTL</c>).</summary>
    public bool IsReversed => Head < Anchor;

    /// <summary>The selected range regardless of direction.</summary>
    public TextRange Range => new(Start, End);
}
