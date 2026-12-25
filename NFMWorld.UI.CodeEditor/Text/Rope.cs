using System.Text;

namespace NFMWorld.Reactor.CodeEditing;

/// <summary>Aggregate measurements of a span of text.</summary>
/// <param name="Length">UTF-16 code units.</param>
/// <param name="LineBreaks">Number of <c>\n</c>.</param>
/// <param name="FirstLineLength">Length of the text before the first <c>\n</c>.</param>
/// <param name="LastLineLength">Length of the text after the last <c>\n</c>.</param>
/// <param name="LongestRow">First row, relative to the span, with the longest line.</param>
/// <param name="LongestRowLength">Length of that line, excluding the newline.</param>
public readonly record struct TextSummary(
    int Length,
    int LineBreaks,
    int FirstLineLength,
    int LastLineLength,
    int LongestRow,
    int LongestRowLength)
{
    public bool IsEmpty => Length == 0;

    /// <summary>The position just past the last character.</summary>
    public TextPosition Lines => new(LineBreaks, LastLineLength);

    public static TextSummary Of(ReadOnlySpan<char> text)
    {
        var rest = text;
        int breaks = 0, first = 0, longestRow = 0, longest = 0;
        int newline;

        while ((newline = rest.IndexOf('\n')) >= 0)
        {
            if (breaks == 0)
                first = newline;

            if (newline > longest)
            {
                longestRow = breaks;
                longest = newline;
            }

            breaks++;
            rest = rest[(newline + 1)..];
        }

        var last = rest.Length;
        if (breaks == 0)
            first = last;

        if (last > longest)
        {
            longestRow = breaks;
            longest = last;
        }

        return new TextSummary(text.Length, breaks, first, last, longestRow, longest);
    }

    /// <summary>The summary of the two spans concatenated.</summary>
    public static TextSummary operator +(TextSummary a, TextSummary b)
    {
        var longestRow = a.LongestRow;
        var longest = a.LongestRowLength;
        var joined = a.LastLineLength + b.FirstLineLength;

        if (joined > longest)
        {
            longestRow = a.LineBreaks;
            longest = joined;
        }

        if (b.LongestRowLength > longest)
        {
            longestRow = a.LineBreaks + b.LongestRow;
            longest = b.LongestRowLength;
        }

        return new TextSummary(
            a.Length + b.Length,
            a.LineBreaks + b.LineBreaks,
            a.LineBreaks == 0 ? a.FirstLineLength + b.FirstLineLength : a.FirstLineLength,
            b.LineBreaks == 0 ? a.LastLineLength + b.FirstLineLength : b.LastLineLength,
            longestRow,
            longest
        );
    }
}

/// <summary>
/// Immutable text stored as a height-balanced tree of string leaves, so edits, slices and
/// offset/position conversions are <c>O(log n)</c> and share structure with the original.
/// </summary>
public sealed partial class Rope : IEquatable<Rope>
{
    /// <summary>Maximum chars per leaf. Leaves never split a surrogate pair.</summary>
    internal const int LeafMax = 1024;

    public static Rope Empty { get; } = new((Node?)null);

    private readonly Node? _root;

    private Rope(Node? root) => _root = root;

    public Rope() => _root = null;

    public Rope(string text) => _root = Build(text);

    private static Rope Wrap(Node? root) => root is null ? Empty : new Rope(root);

    public TextSummary Summary => _root?.Summary ?? default;

    public int Length => _root?.Summary.Length ?? 0;

    public bool IsEmpty => _root is null;

    /// <summary>The position just past the last character.</summary>
    public TextPosition MaxPosition => Summary.Lines;

    /// <summary>Number of lines. An empty rope has one (empty) line.</summary>
    public int LineCount => Summary.LineBreaks + 1;

    /// <summary>The first row with the longest line.</summary>
    public int LongestRow => Summary.LongestRow;

    public int LongestRowLength => Summary.LongestRowLength;

    public char this[int offset]
    {
        get
        {
            ArgumentOutOfRangeException.ThrowIfNegative(offset);
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(offset, Length);
            var node = _root!;

            while (node.Text is null)
            {
                var left = node.Left!.Summary.Length;

                if (offset < left)
                {
                    node = node.Left;
                }
                else
                {
                    offset -= left;
                    node = node.Right!;
                }
            }

            return node.Text[offset];
        }
    }

    // Edits

    public Rope Append(Rope other)
    {
        if (other._root is null)
            return this;
        if (_root is null)
            return other;

        return Wrap(Concat(_root, other._root));
    }

    public Rope Append(string text) => text.Length == 0 ? this : Wrap(Concat(_root, Build(text)));

    /// <summary>The text in <paramref name="range"/>, clamped to the rope.</summary>
    public Rope Slice(OffsetRange range)
    {
        var (start, end) = Clamp(range);

        if (start == end)
            return Empty;
        if (start == 0 && end == Length)
            return this;
        var (head, _) = Split(_root, end);
        var (_, slice) = Split(head, start);

        return Wrap(slice);
    }

    /// <summary>A rope with the text in <paramref name="range"/> replaced by <paramref name="text"/>.</summary>
    public Rope Replace(OffsetRange range, string text)
    {
        var (start, end) = Clamp(range);

        if (start == end && text.Length == 0)
            return this;
        var (head, _) = Split(_root, start);
        var (_, tail) = Split(_root, end);

        return Wrap(Concat(Concat(head, Build(text)), tail));
    }

    // Conversions

    /// <summary>Clamps to the rope. An offset inside a surrogate pair maps to the start of the pair.</summary>
    public TextPosition OffsetToPosition(int offset)
    {
        var node = _root;

        if (node is null)
            return default;
        offset = Math.Clamp(offset, 0, node.Summary.Length);
        var position = TextPosition.Zero;

        while (node.Text is null)
        {
            var left = node.Left!.Summary;

            if (offset <= left.Length)
            {
                node = node.Left;
            }
            else
            {
                position += left.Lines;
                offset -= left.Length;
                node = node.Right!;
            }
        }

        var text = node.Text;
        if (SplitsPair(text, offset))
            offset--;
        var head = text.AsSpan(0, offset);

        return position + new TextPosition(head.Count('\n'), offset - head.LastIndexOf('\n') - 1);
    }

    /// <summary>
    /// Rows past the end map to the end of the text, columns past the end of their row to the end
    /// of that row, and a column inside a surrogate pair to the start of the pair.
    /// </summary>
    public int PositionToOffset(TextPosition position)
    {
        if (position.Row > Summary.LineBreaks)
            return Length;
        if (position.Row < 0)
            return 0;
        var range = LineRange(position.Row);
        var offset = range.Start + Math.Clamp(position.Column, 0, range.Length);

        return SplitsPair(offset) ? offset - 1 : offset;
    }

    /// <summary>Moves <paramref name="offset"/> into the rope and off the middle of a surrogate pair.</summary>
    public int ClipOffset(int offset, Bias bias)
    {
        offset = Math.Clamp(offset, 0, Length);

        if (!SplitsPair(offset))
            return offset;

        return bias == Bias.Left ? offset - 1 : offset + 1;
    }

    /// <summary>Clamps to a valid row, a column within that row and a whole character.</summary>
    public TextPosition ClipPosition(TextPosition position, Bias bias)
    {
        var offset = PositionToOffset(position);
        var clipped = OffsetToPosition(offset);

        if (clipped == position || bias == Bias.Left)
            return clipped;

        // Inside a pair with a right bias: step over the character.
        return clipped.Row == position.Row && position.Column > clipped.Column && SplitsPair(offset + 1)
            ? new TextPosition(clipped.Row, clipped.Column + 2)
            : clipped;
    }

    /// <summary>The start clips left; the end of a non-empty range clips right.</summary>
    public TextRange ClipRange(TextRange range)
    {
        var start = ClipPosition(range.Start, Bias.Left);

        if (range.IsEmpty)
            return new TextRange(start, start);
        var end = ClipPosition(range.End, Bias.Right);

        return new TextRange(start, end < start ? start : end);
    }

    // Lines

    /// <summary>Length of <paramref name="row"/> excluding the newline; 0 past the end.</summary>
    public int LineLength(int row) => row < 0 || row >= LineCount ? 0 : LineRange(row).Length;

    /// <summary>Offsets of <paramref name="row"/>, excluding the newline. Rows are clamped.</summary>
    public OffsetRange LineRange(int row)
    {
        if (row > Summary.LineBreaks)
            return new OffsetRange(Length, Length);
        row = Math.Max(row, 0);
        var start = LineStart(row);
        var end = row == Summary.LineBreaks ? Length : LineStart(row + 1) - 1;

        return new OffsetRange(start, end);
    }

    /// <summary>The text of <paramref name="row"/>, excluding the newline.</summary>
    public string Line(int row) => TextForRange(LineRange(row));

    /// <summary>
    /// Calls <paramref name="action"/> with each line's start offset and text (without the
    /// <c>\n</c>) for the lines in <paramref name="range"/>, which should start at a line start,
    /// until it returns false. Much cheaper than <see cref="Line"/> per row.
    /// </summary>
    public void ForEachLine(OffsetRange range, Func<int, string, bool> action)
    {
        var lineStart = Math.Clamp(range.Start, 0, Length);
        StringBuilder? pending = null;

        foreach (var chunk in Chunks(range))
        {
            var rest = chunk.Span;
            int newline;

            while ((newline = rest.IndexOf('\n')) >= 0)
            {
                // Only lines spanning leaves go through the builder.
                string line;

                if (pending is { Length: > 0 })
                {
                    line = pending.Append(rest[..newline]).ToString();
                    pending.Clear();
                }
                else
                {
                    line = new string(rest[..newline]);
                }

                if (!action(lineStart, line))
                    return;
                lineStart += line.Length + 1;
                rest = rest[(newline + 1)..];
            }

            if (rest.Length > 0)
                (pending ??= new StringBuilder()).Append(rest);
        }

        action(lineStart, pending?.ToString() ?? "");
    }

    /// <summary>The text of every row. Prefer <see cref="ForEachLine"/> for bulk scans.</summary>
    public IEnumerable<string> Lines()
    {
        for (var row = 0; row < LineCount; row++)
            yield return Line(row);
    }

    // Text access

    public TextSummary TextSummaryForRange(OffsetRange range)
    {
        var summary = default(TextSummary);
        foreach (var chunk in Chunks(range))
            summary += TextSummary.Of(chunk.Span);

        return summary;
    }

    public string TextForRange(OffsetRange range)
    {
        var (start, end) = Clamp(range);

        if (start == end)
            return "";

        return string.Create(end - start, (Root: _root!, start), static (span, state) => CopyTo(state.Root, state.start, span));
    }

    public override string ToString() =>
        _root is null ? "" : _root.Text ?? TextForRange(new OffsetRange(0, Length));

    /// <summary>The pieces of text covering <paramref name="range"/>, in order.</summary>
    public IEnumerable<ReadOnlyMemory<char>> Chunks(OffsetRange range) => Pieces(range, reversed: false);

    /// <summary>The pieces of text covering <paramref name="range"/>, last piece first.</summary>
    public IEnumerable<ReadOnlyMemory<char>> ReversedChunks(OffsetRange range) => Pieces(range, reversed: true);

    public IEnumerable<ReadOnlyMemory<char>> Chunks() => Chunks(new OffsetRange(0, Length));

    /// <summary>Chars starting at <paramref name="offset"/>.</summary>
    public IEnumerable<char> CharsAt(int offset)
    {
        foreach (var chunk in Chunks(new OffsetRange(offset, Length)))
        {
            for (var i = 0; i < chunk.Length; i++)
                yield return chunk.Span[i];
        }
    }

    /// <summary>Chars before <paramref name="offset"/>, nearest first.</summary>
    public IEnumerable<char> ReversedCharsAt(int offset)
    {
        foreach (var chunk in ReversedChunks(new OffsetRange(0, offset)))
        {
            for (var i = chunk.Length - 1; i >= 0; i--)
                yield return chunk.Span[i];
        }
    }

    // Equality

    public bool Equals(Rope? other)
    {
        if (other is null)
            return false;
        if (ReferenceEquals(_root, other._root))
            return true;
        if (Length != other.Length)
            return false;
        var offset = 0;

        foreach (var chunk in Chunks())
        {
            var at = offset;

            foreach (var piece in other.Chunks(new OffsetRange(offset, offset + chunk.Length)))
            {
                if (!chunk.Span.Slice(at - offset, piece.Length).SequenceEqual(piece.Span))
                    return false;
                at += piece.Length;
            }

            offset += chunk.Length;
        }

        return true;
    }

    public bool Equals(string text)
    {
        if (Length != text.Length)
            return false;
        var offset = 0;

        foreach (var chunk in Chunks())
        {
            if (!chunk.Span.SequenceEqual(text.AsSpan(offset, chunk.Length)))
                return false;
            offset += chunk.Length;
        }

        return true;
    }

    public override bool Equals(object? obj) => obj is Rope other && Equals(other);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        foreach (var c in CharsAt(0))
            hash.Add(c);

        return hash.ToHashCode();
    }

    // Tree

    private sealed class Node
    {
        public readonly string? Text;
        public readonly Node? Left;
        public readonly Node? Right;
        public readonly int Height;
        public readonly TextSummary Summary;

        public Node(string text)
        {
            Text = text;
            Height = 1;
            Summary = TextSummary.Of(text);
        }

        public Node(Node left, Node right)
        {
            Left = left;
            Right = right;
            Height = Math.Max(left.Height, right.Height) + 1;
            Summary = left.Summary + right.Summary;
        }
    }

    private (int Start, int End) Clamp(OffsetRange range)
    {
        var end = Math.Clamp(range.End, 0, Length);

        return (Math.Clamp(range.Start, 0, end), end);
    }

    private static bool SplitsPair(string text, int offset) =>
        offset > 0 && offset < text.Length && char.IsLowSurrogate(text[offset]) && char.IsHighSurrogate(text[offset - 1]);

    private bool SplitsPair(int offset) =>
        offset > 0 && offset < Length && char.IsLowSurrogate(this[offset]) && char.IsHighSurrogate(this[offset - 1]);

    private int LineStart(int row)
    {
        if (row == 0)
            return 0;
        var node = _root!;
        var offset = 0;

        while (node.Text is null)
        {
            var left = node.Left!.Summary;

            if (row <= left.LineBreaks)
            {
                node = node.Left;
            }
            else
            {
                row -= left.LineBreaks;
                offset += left.Length;
                node = node.Right!;
            }
        }

        var index = -1;
        while (row-- > 0)
            index = node.Text.IndexOf('\n', index + 1);

        return offset + index + 1;
    }

    private static Node? Build(string text)
    {
        if (text.Length == 0)
            return null;
        if (text.Length <= LeafMax)
            return new Node(text);

        var leaves = new List<Node>(text.Length / LeafMax + 1);

        for (var start = 0; start < text.Length;)
        {
            var end = Math.Min(start + LeafMax, text.Length);
            if (SplitsPair(text, end))
                end--;
            leaves.Add(new Node(text[start..end]));
            start = end;
        }

        return BuildTree(leaves, 0, leaves.Count);
    }

    private static Node BuildTree(List<Node> leaves, int start, int count)
    {
        if (count == 1)
            return leaves[start];
        var half = count / 2;

        return new Node(BuildTree(leaves, start, half), BuildTree(leaves, start + half, count - half));
    }

    /// <summary>Joins two trees, merging the leaves at the seam when they fit in one.</summary>
    private static Node? Concat(Node? a, Node? b)
    {
        if (a is null)
            return b;
        if (b is null)
            return a;

        var last = a;
        while (last.Text is null)
            last = last.Right!;
        var first = b;
        while (first.Text is null)
            first = first.Left!;

        if (last.Text.Length + first.Text.Length <= LeafMax)
        {
            var merged = new Node(last.Text + first.Text);

            return Join(Join(RemoveLast(a), merged), RemoveFirst(b));
        }

        if (char.IsHighSurrogate(last.Text[^1]) && char.IsLowSurrogate(first.Text[0]))
        {
            // Move both halves into one leaf.
            var (head, high) = Split(a, a.Summary.Length - 1);
            var (low, tail) = Split(b, 1);

            return Join(Join(head, new Node(high!.Text! + low!.Text!)), tail);
        }

        return Join(a, b);
    }

    private static Node? RemoveLast(Node node) =>
        node.Text is null ? Join(node.Left, RemoveLast(node.Right!)) : null;

    private static Node? RemoveFirst(Node node) =>
        node.Text is null ? Join(RemoveFirst(node.Left!), node.Right) : null;

    /// <summary>AVL join: every branch's children differ in height by at most one.</summary>
    private static Node? Join(Node? a, Node? b)
    {
        if (a is null)
            return b;
        if (b is null)
            return a;
        if (a.Height > b.Height + 1)
            return Balance(a.Left!, Join(a.Right, b)!);
        if (b.Height > a.Height + 1)
            return Balance(Join(a, b.Left)!, b.Right!);

        return new Node(a, b);
    }

    private static Node Balance(Node a, Node b)
    {
        if (a.Height > b.Height + 1)
        {
            return a.Left!.Height >= a.Right!.Height
                ? new Node(a.Left, new Node(a.Right, b))
                : new Node(new Node(a.Left, a.Right.Left!), new Node(a.Right.Right!, b));
        }

        if (b.Height > a.Height + 1)
        {
            return b.Right!.Height >= b.Left!.Height
                ? new Node(new Node(a, b.Left), b.Right)
                : new Node(new Node(a, b.Left.Left!), new Node(b.Left.Right!, b.Right));
        }

        return new Node(a, b);
    }

    private static (Node? Head, Node? Tail) Split(Node? node, int offset)
    {
        if (node is null || offset <= 0)
            return (null, node);
        if (offset >= node.Summary.Length)
            return (node, null);
        if (node.Text is { } text)
            return (new Node(text[..offset]), new Node(text[offset..]));

        var left = node.Left!.Summary.Length;

        if (offset <= left)
        {
            var (head, tail) = Split(node.Left, offset);

            return (head, Join(tail, node.Right));
        }
        else
        {
            var (head, tail) = Split(node.Right, offset - left);

            return (Join(node.Left, head), tail);
        }
    }

    private static void CopyTo(Node node, int start, Span<char> destination)
    {
        while (node.Text is null)
        {
            var left = node.Left!.Summary.Length;

            if (start >= left)
            {
                start -= left;
                node = node.Right!;

                continue;
            }

            var fromLeft = left - start;

            if (destination.Length <= fromLeft)
            {
                node = node.Left;

                continue;
            }

            CopyTo(node.Left, start, destination[..fromLeft]);
            destination = destination[fromLeft..];
            start = 0;
            node = node.Right!;
        }

        node.Text.AsSpan(start, destination.Length).CopyTo(destination);
    }

    private IEnumerable<ReadOnlyMemory<char>> Pieces(OffsetRange range, bool reversed)
    {
        var (start, end) = Clamp(range);

        if (start == end)
            yield break;

        var stack = new Stack<(Node Node, int Offset)>();
        stack.Push((_root!, 0));

        while (stack.TryPop(out var entry))
        {
            var (node, offset) = entry;

            if (offset >= end || offset + node.Summary.Length <= start)
                continue;

            if (node.Text is { } text)
            {
                var from = Math.Max(start - offset, 0);
                var to = Math.Min(end - offset, text.Length);

                yield return text.AsMemory(from, to - from);

                continue;
            }

            var left = (node.Left!, offset);
            var right = (node.Right!, offset + node.Left!.Summary.Length);
            stack.Push(reversed ? left : right);
            stack.Push(reversed ? right : left);
        }
    }

    /// <summary>Height of the tree and whether it is balanced with legal leaves; for tests.</summary>
    internal (int Height, bool Valid) CheckTree()
    {
        return (_root?.Height ?? 0, Valid(_root));

        static bool Valid(Node? node)
        {
            if (node is null)
                return true;
            if (node.Text is { } text)
                return text.Length is > 0 and <= LeafMax;

            return Math.Abs(node.Left!.Height - node.Right!.Height) <= 1 && Valid(node.Left) && Valid(node.Right);
        }
    }
}
