namespace NFMWorld.Reactor.CodeEditing;

/// <summary>
/// A foldable region: <see cref="StartRow"/> stays visible; rows <see cref="StartRow"/> + 1
/// through <see cref="EndRow"/> hide when collapsed. Rows are 0-based.
/// </summary>
public readonly record struct FoldRange(int StartRow, int EndRow, int? Parent, bool IsMarker);

/// <summary>Folding range computation.</summary>
public static class FoldingRanges
{
    /// <summary>
    /// Visible indent width, or <c>null</c> for a whitespace-only line.
    /// </summary>
    public static int? IndentLevel(string line, int tabSize)
    {
        var indent = 0;

        foreach (var ch in line)
        {
            switch (ch)
            {
                case ' ':
                    indent++;

                    break;
                case '\t':
                    tabSize = Math.Max(1, tabSize);
                    indent = indent - indent % tabSize + tabSize;

                    break;
                default:

                    return indent;
            }
        }

        return null;
    }

    private sealed class Previous(long indent, int endAbove, int line)
    {
        public long Indent { get; set; } = indent;
        public int EndAbove { get; set; } = endAbove;
        public int Line { get; set; } = line;
    }

    /// <summary>
    /// Folding ranges for <paramref name="rope"/> (Monaco 1-based logic, returned 0-based),
    /// sorted by start row with parents set.
    /// </summary>
    public static List<FoldRange> ComputeIndentRanges(
        Rope rope,
        int tabSize,
        bool offSide,
        (Pattern Start, Pattern End)? markers = null
    )
    {
        tabSize = Math.Max(1, tabSize);
        var lineCount = rope.LineCount;
        var collected = new List<(int Start, int End, bool IsMarker)>();
        var previous = new List<Previous> { new(-1, lineCount + 1, lineCount + 1) };
        var rows = new List<(int? Indent, bool IsStart, bool IsEnd)>(lineCount);
        rope.ForEachLine(
            new OffsetRange(0, rope.Length),
            (_, content) =>
            {
                var indent = IndentLevel(content, tabSize);
                var isStart = false;
                var isEnd = false;

                if (indent is not null && markers is { } patterns)
                {
                    isStart = patterns.Start.IsMatch(content);
                    isEnd = !isStart && patterns.End.IsMatch(content);
                }

                rows.Add((indent, isStart, isEnd));

                return true;
            }
        );

        for (var line = lineCount; line >= 1; line--)
        {
            var (indentOption, isStart, isEnd) = rows[line - 1];

            if (indentOption is not int indentValue)
            {
                if (offSide)
                    previous[^1].EndAbove = line;

                continue;
            }

            var indent = (long)indentValue;

            if (isStart)
            {
                var i = previous.Count - 1;
                while (i > 0 && previous[i].Indent != -2)
                    i--;

                if (i > 0)
                {
                    previous.RemoveRange(i + 1, previous.Count - (i + 1));
                    var end = previous[i].Line;
                    collected.Add((line, end, true));
                    var last = previous[i];
                    last.Line = line;
                    last.Indent = indent;
                    last.EndAbove = line;

                    continue;
                }
            }
            else if (isEnd)
            {
                previous.Add(new Previous(-2, line, line));

                continue;
            }

            var lastIx = previous.Count - 1;

            if (previous[lastIx].Indent > indent)
            {
                while (previous[lastIx].Indent > indent)
                {
                    previous.RemoveAt(previous.Count - 1);
                    lastIx = previous.Count - 1;
                }

                var endLine = previous[lastIx].EndAbove - 1;
                if (endLine > line)
                    collected.Add((line, endLine, false));
            }

            if (previous[lastIx].Indent == indent)
            {
                previous[lastIx].EndAbove = line;
            }
            else
            {
                previous.Add(new Previous(indent, line, line));
            }
        }

        collected.Reverse();
        var ranges = new List<FoldRange>(collected.Count);
        var stack = new List<int>();

        foreach (var (start, end, isMarker) in collected)
        {
            // The parent is the nearest enclosing range (Monaco FoldingRegions).
            while (stack.Count > 0)
            {
                var top = ranges[stack[^1]];

                if (top.StartRow < start - 1 && end - 1 <= top.EndRow)
                    break;
                stack.RemoveAt(stack.Count - 1);
            }

            int? parent = stack.Count > 0 ? stack[^1] : null;
            ranges.Add(new FoldRange(start - 1, end - 1, parent, isMarker));
            stack.Add(ranges.Count - 1);
        }

        return ranges;
    }
}

/// <summary>Fold ranges plus which are collapsed. Collapsed regions are tracked with anchors so they follow edits.</summary>
public sealed class FoldState
{
    private readonly List<FoldRange> _ranges = [];
    private readonly List<(Anchor Start, Anchor End)> _collapsed = [];
    private int? _rangesVersion;

    public IReadOnlyList<FoldRange> Ranges => _ranges;

    public FoldState Clone()
    {
        var copy = new FoldState();
        copy._ranges.AddRange(_ranges);
        copy._rangesVersion = _rangesVersion;
        copy._collapsed.AddRange(_collapsed);

        return copy;
    }

    public int? RangesVersion => _rangesVersion;

    /// <summary>Replaces the fold ranges with ones computed for text <paramref name="version"/>.</summary>
    public void SetRanges(IEnumerable<FoldRange> ranges, int version)
    {
        _ranges.Clear();
        _ranges.AddRange(ranges);
        _rangesVersion = version;
    }

    /// <summary>Collapsed regions as inclusive model row ranges (start, end).</summary>
    public List<(int Start, int End)> CollapsedRows(TextBuffer buffer)
    {
        var rows = new List<(int Start, int End)>();

        foreach (var (startAnchor, endAnchor) in _collapsed)
        {
            var start = buffer.Rope.OffsetToPosition(buffer.Resolve(startAnchor)).Row;
            var end = buffer.Rope.OffsetToPosition(buffer.Resolve(endAnchor)).Row;
            end = Math.Max(end, start);
            if (end > start)
                rows.Add((start, end));
        }

        rows.Sort();

        return rows;
    }

    /// <summary>Model rows hidden by collapsed regions.</summary>
    public List<OffsetRange> HiddenRows(TextBuffer buffer)
    {
        var hidden = new List<OffsetRange>();
        foreach (var (start, end) in CollapsedRows(buffer))
            hidden.Add(new OffsetRange(start + 1, end + 1));

        return hidden;
    }

    public bool IsCollapsed(TextBuffer buffer, int startRow) =>
        CollapsedRows(buffer).Any(row => row.Start == startRow);

    /// <summary>The innermost fold range containing <paramref name="row"/>.</summary>
    public FoldRange? InnermostRangeContaining(int row)
    {
        foreach (var range in ChainFrom(PartitionPoint(range => range.StartRow <= row), row))
            return range;

        return null;
    }

    /// <summary>The ranges starting above <paramref name="row"/> and ending at or below it, outermost first.</summary>
    public List<FoldRange> RangesEnclosing(int row)
    {
        var chain = ChainFrom(PartitionPoint(range => range.StartRow < row), row).ToList();
        chain.Reverse();

        return chain;
    }

    private IEnumerable<FoldRange> ChainFrom(int end, int row)
    {
        int? index = end > 0 ? end - 1 : null;
        while (index is int i && _ranges[i].EndRow < row)
            index = _ranges[i].Parent;
        var current = index;

        while (current is int ix)
        {
            yield return _ranges[ix];
            current = _ranges[ix].Parent;
        }
    }

    private int PartitionPoint(Func<FoldRange, bool> predicate)
    {
        int low = 0, high = _ranges.Count;

        while (low < high)
        {
            var middle = (low + high) / 2;
            if (predicate(_ranges[middle]))
                low = middle + 1;
            else
                high = middle;
        }

        return low;
    }

    /// <summary>The first fold range whose start row is <paramref name="row"/>, if any.</summary>
    public FoldRange? RangeStartingAt(int row)
    {
        var index = PartitionPoint(range => range.StartRow < row);

        return index < _ranges.Count && _ranges[index].StartRow == row ? _ranges[index] : null;
    }

    /// <summary>
    /// Collapses model rows <c>startRow + 1 ..= endRow</c> under <paramref name="startRow"/>.
    /// Does nothing if <paramref name="endRow"/> &lt;= <paramref name="startRow"/> or a region
    /// starting at <paramref name="startRow"/> is already collapsed.
    /// </summary>
    public void Collapse(TextBuffer buffer, int startRow, int endRow)
    {
        if (endRow <= startRow || IsCollapsed(buffer, startRow))
            return;
        var start = buffer.AnchorBefore(buffer.Rope.PositionToOffset(new TextPosition(startRow, 0)));
        var end = buffer.AnchorAfter(buffer.Rope.PositionToOffset(new TextPosition(endRow, int.MaxValue)));
        _collapsed.Add((start, end));
    }

    /// <summary>Expands collapsed regions starting at <paramref name="startRow"/>.</summary>
    public bool Expand(TextBuffer buffer, int startRow)
    {
        var before = _collapsed.Count;
        _collapsed.RemoveAll(range =>
            buffer.Rope.OffsetToPosition(buffer.Resolve(range.Start)).Row == startRow);

        return _collapsed.Count != before;
    }

    /// <summary>Expands collapsed regions whose hidden rows intersect <paramref name="rows"/>.</summary>
    public bool ExpandIntersecting(TextBuffer buffer, OffsetRange rows)
    {
        var before = _collapsed.Count;
        _collapsed.RemoveAll(range =>
            {
                var start = buffer.Rope.OffsetToPosition(buffer.Resolve(range.Start)).Row;
                var end = buffer.Rope.OffsetToPosition(buffer.Resolve(range.End)).Row;

                return start + 1 < rows.End && rows.Start <= end;
            }
        );

        return _collapsed.Count != before;
    }

    /// <summary>Collapses every fold range.</summary>
    public void CollapseAll(TextBuffer buffer)
    {
        var ranges = _ranges.ToArray();
        foreach (var range in ranges)
            Collapse(buffer, range.StartRow, range.EndRow);
    }

    public void ExpandAll() => _collapsed.Clear();

    public bool HasCollapsed => _collapsed.Count > 0;
}
