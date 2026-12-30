namespace NFMWorld.Reactor.CodeEditing;

/// <summary>How <see cref="ViewLines"/> soft-wraps model rows.</summary>
public sealed record WrapSettings
{
    /// <summary>Wrap at this many visible columns.</summary>
    public required int Column { get; init; }

    /// <summary>Width of a tab character in visible columns.</summary>
    public required int TabSize { get; init; }

    /// <summary>Indentation of continuation lines.</summary>
    public WrappingIndent Indent { get; init; }

    /// <summary>Don't break between CJK characters.</summary>
    public bool KeepAll { get; init; }
}

/// <summary>One view line: a segment of a model row.</summary>
public readonly record struct ViewLine(int Row, int Segment);

/// <summary>A view line's place in its model row.</summary>
/// <param name="Columns">UTF-16 columns of the model row shown on this view line.</param>
/// <param name="Indent">Indentation (spaces) prepended to continuation lines.</param>
/// <param name="StartVisibleColumn">Visible column of <paramref name="Columns"/>.Start in the model row (for tab stops).</param>
/// <param name="IsLast">True if this is the row's last segment.</param>
public readonly record struct SegmentInfo(
    OffsetRange Columns,
    int Indent,
    int StartVisibleColumn,
    bool IsLast);

/// <summary>
/// The mapping from model rows to view lines for one snapshot of the text, given the hidden
/// (folded) rows and the wrap settings.
/// </summary>
public sealed class ViewLines
{
    private Rope _rope;
    private int _version;
    private WrapSettings? _wrap;
    private WrapClassifier _classifier = new();
    private List<LineBreakData?> _breaks;
    private List<OffsetRange> _hidden = [];
    private PrefixSum _counts = new();

    /// <summary>View lines for <paramref name="rope"/> at <paramref name="version"/>, with no wrapping and nothing hidden.</summary>
    public ViewLines(Rope rope, int version)
    {
        _rope = rope;
        _version = version;
        _breaks = Enumerable.Repeat<LineBreakData?>(null, rope.LineCount).ToList();
        RebuildCounts();
    }

    /// <summary>The text version this mapping is for.</summary>
    public int Version => _version;

    /// <summary>The text this mapping is for.</summary>
    public Rope Rope => _rope;

    /// <summary>The wrap settings; <c>null</c> when wrapping is off.</summary>
    public WrapSettings? Wrap => _wrap;

    /// <summary>The hidden model row ranges, sorted and disjoint.</summary>
    public IReadOnlyList<OffsetRange> Hidden => _hidden;

    /// <summary>Hidden row ranges sorted, with empty ones dropped and overlapping or adjacent ones merged.</summary>
    public static List<OffsetRange> NormalizeHidden(IEnumerable<OffsetRange> hidden)
    {
        var ranges = hidden.Where(range => range.Start < range.End).ToList();
        ranges.Sort((a, b) => a.Start.CompareTo(b.Start));
        var merged = new List<OffsetRange>();

        foreach (var range in ranges)
        {
            if (merged.Count > 0 && merged[^1].End >= range.Start)
            {
                var last = merged[^1];
                merged[^1] = new OffsetRange(last.Start, Math.Max(last.End, range.End));
            }
            else
            {
                merged.Add(range);
            }
        }

        return merged;
    }

    private LineBreakData? ComputeRow(int row)
    {
        if (_wrap is not { } wrap)
            return null;

        return LineBreaks.ComputeLineBreaks(
            _classifier,
            _rope.Line(row),
            wrap.TabSize,
            wrap.Column,
            wrap.Indent,
            wrap.KeepAll
        );
    }

    private void RebuildCounts()
    {
        var counts = _breaks.Select(lineBreak => lineBreak?.OutputLineCount ?? 1).ToList();

        foreach (var range in _hidden)
        {
            for (var row = range.Start; row < range.End; row++)
            {
                if (row >= 0 && row < counts.Count)
                    counts[row] = 0;
            }
        }

        _counts = new PrefixSum(counts);
    }

    /// <summary>Changes the wrap settings, rewrapping every row if they differ.</summary>
    public void SetWrap(WrapSettings? wrap)
    {
        if (Equals(_wrap, wrap))
            return;
        _wrap = wrap;

        if (wrap is null)
        {
            _breaks = Enumerable.Repeat<LineBreakData?>(null, _rope.LineCount).ToList();
        }
        else
        {
            var breaks = new List<LineBreakData?>(_rope.LineCount);
            _rope.ForEachLine(
                new OffsetRange(0, _rope.Length),
                (_, line) =>
                {
                    breaks.Add(
                        LineBreaks.ComputeLineBreaks(
                            _classifier,
                            line,
                            wrap.TabSize,
                            wrap.Column,
                            wrap.Indent,
                            wrap.KeepAll
                        )
                    );

                    return true;
                }
            );
            _breaks = breaks;
        }

        RebuildCounts();
    }

    /// <summary>Changes which characters wrapping may break around, rewrapping every row.</summary>
    public void SetClassifier(WrapClassifier classifier)
    {
        _classifier = classifier;
        var wrap = _wrap;
        _wrap = null;
        SetWrap(wrap);
    }

    /// <summary>Sets the hidden (folded) model rows. Ranges are normalized.</summary>
    public void SetHidden(IEnumerable<OffsetRange> hidden)
    {
        var merged = NormalizeHidden(hidden);

        if (merged.SequenceEqual(_hidden))
            return;
        _hidden = merged;
        RebuildCounts();
    }

    /// <summary>Catches up with <paramref name="rope"/> at <paramref name="version"/>, given the edits since our version.</summary>
    public void ApplyEdits(Rope rope, int version, Patch patch)
    {
        var old = _rope;
        _rope = rope;
        _version = version;
        // Row ranges (old rows, new rows) touched by each edit, merged.
        var spans = new List<(OffsetRange OldRows, OffsetRange NewRows)>();

        foreach (var edit in patch.Edits)
        {
            var oldRows = new OffsetRange(
                old.OffsetToPosition(edit.Old.Start).Row,
                old.OffsetToPosition(edit.Old.End).Row + 1
            );
            var newRows = new OffsetRange(
                _rope.OffsetToPosition(edit.New.Start).Row,
                _rope.OffsetToPosition(edit.New.End).Row + 1
            );

            if (spans.Count > 0 && oldRows.Start < spans[^1].OldRows.End)
            {
                var last = spans[^1];
                spans[^1] = (
                    new OffsetRange(last.OldRows.Start, Math.Max(last.OldRows.End, oldRows.End)),
                    new OffsetRange(last.NewRows.Start, Math.Max(last.NewRows.End, newRows.End)));
            }
            else
            {
                spans.Add((oldRows, newRows));
            }
        }

        // Apply back to front so earlier indices stay valid.
        for (var i = spans.Count - 1; i >= 0; i--)
        {
            var (oldRows, newRows) = spans[i];
            var replacement = new List<LineBreakData?>(newRows.Length);
            for (var row = newRows.Start; row < newRows.End; row++)
                replacement.Add(ComputeRow(row));
            var start = oldRows.Start;
            var end = Math.Min(oldRows.End, _breaks.Count);

            if (start <= _breaks.Count)
            {
                var removeCount = Math.Max(0, end - start);
                _breaks.RemoveRange(start, removeCount);
                _breaks.InsertRange(start, replacement);
            }
        }

        // Shift hidden ranges by the row delta of edits above them; ranges touched by an edit
        // are dropped (the caller re-derives folds).
        var hidden = new List<OffsetRange>();

        foreach (var range in _hidden)
        {
            long delta = 0;
            var keep = true;

            foreach (var (oldRows, newRows) in spans)
            {
                long oldLength = oldRows.Length;
                long newLength = newRows.Length;

                if (oldRows.End <= range.Start)
                {
                    delta += newLength - oldLength;
                }
                else if (oldRows.Start < range.End)
                {
                    keep = false;
                }
            }

            if (keep)
                hidden.Add(new OffsetRange((int)(range.Start + delta), (int)(range.End + delta)));
        }

        var unchangedRows = hidden.Count == _hidden.Count
                            && spans.All(span => span.OldRows.Length == span.NewRows.Length);
        _hidden = hidden;

        if (unchangedRows)
        {
            // Typing within lines: update just the edited rows' counts.
            foreach (var (_, newRows) in spans)
            {
                for (var row = newRows.Start; row < newRows.End; row++)
                {
                    var count = _hidden.Any(range => range.Start <= row && row < range.End)
                        ? 0
                        : _breaks[row]?.OutputLineCount ?? 1;
                    _counts.Set(row, count);
                }
            }
        }
        else
        {
            RebuildCounts();
        }
    }

    /// <summary>Number of view lines.</summary>
    public int LineCount => (int)_counts.Total;

    /// <summary>True if model <paramref name="row"/> is hidden by a fold. Rows past the end are not hidden.</summary>
    public bool IsRowHidden(int row) =>
        (uint)row < (uint)_counts.Count && _counts.Value(row) == 0;

    /// <summary>The view line at <paramref name="index"/> (clamped).</summary>
    public ViewLine GetViewLine(int index)
    {
        var (row, segment) = _counts.Find(index);

        return new ViewLine(row, segment);
    }

    /// <summary>Index of the first view line of <paramref name="row"/>, or of the next visible row if hidden.</summary>
    public int FirstViewLineOfRow(int row) => (int)_counts.Prefix(row);

    /// <summary>Which part of its model row <paramref name="line"/> shows. A segment past the row's last is clamped.</summary>
    public SegmentInfo SegmentInfo(ViewLine line)
    {
        var data = line.Row >= 0 && line.Row < _breaks.Count ? _breaks[line.Row] : null;

        if (data is null)
        {
            return new SegmentInfo(
                new OffsetRange(0, _rope.LineLength(line.Row)),
                0,
                0,
                true
            );
        }

        var segment = Math.Min(line.Segment, data.OutputLineCount - 1);
        var columns = data.InputRange(segment);

        return new SegmentInfo(
            columns,
            segment > 0 ? data.WrappedTextIndentLength : 0,
            segment > 0 ? data.BreakOffsetsVisibleColumn[segment - 1] : 0,
            segment + 1 == data.OutputLineCount
        );
    }

    /// <summary>
    /// The view line and view column showing model point <paramref name="point"/>. Points at a
    /// wrap boundary show at the start of the next segment unless <paramref name="preferPrevious"/>.
    /// </summary>
    public (int Line, int Column) ToView(TextPosition point, bool preferPrevious)
    {
        var row = Math.Clamp(point.Row, 0, _rope.MaxPosition.Row);

        // Points in hidden rows show at the end of the fold's start row.
        if (IsRowHidden(row))
        {
            while (row > 0 && IsRowHidden(row))
                row--;
            var first = FirstViewLineOfRow(row);
            var count = Math.Max(1, _counts.Value(row));
            var last = new ViewLine(row, count - 1);
            var info = SegmentInfo(last);

            return (first + count - 1, info.Indent + info.Columns.Length);
        }

        var firstLine = FirstViewLineOfRow(row);
        var data = row >= 0 && row < _breaks.Count ? _breaks[row] : null;

        if (data is null)
            return (firstLine, point.Column);
        var segment = data.OutputLineFor(point.Column, preferPrevious);
        var columns = data.InputRange(segment);
        var indent = segment > 0 ? data.WrappedTextIndentLength : 0;

        return (firstLine + segment, indent + Math.Max(0, point.Column - columns.Start));
    }

    /// <summary>The model point shown at view <paramref name="line"/>, view <paramref name="column"/>.</summary>
    public TextPosition ToModel(int line, int column)
    {
        var viewLine = GetViewLine(line);
        var info = SegmentInfo(viewLine);
        var inner = Math.Max(0, column - info.Indent);
        inner = Math.Min(info.Columns.Start + inner, info.Columns.End);

        return new TextPosition(viewLine.Row, inner);
    }

    /// <summary>View line content, with continuation indentation as spaces.</summary>
    public string LineContent(int line)
    {
        var viewLine = GetViewLine(line);
        var info = SegmentInfo(viewLine);
        var text = _rope.Line(viewLine.Row);
        var start = Utf16IndexOf(text, info.Columns.Start);
        var end = Utf16IndexOf(text, info.Columns.End);

        return new string(' ', info.Indent) + text[start..end];
    }

    private static int Utf16IndexOf(string text, int column)
    {
        int index = 0, units = 0;

        while (index < text.Length)
        {
            if (units >= column)
                return index;
            var length = char.IsHighSurrogate(text[index])
                         && index + 1 < text.Length
                         && char.IsLowSurrogate(text[index + 1])
                ? 2
                : 1;
            units += length;
            index += length;
        }

        return text.Length;
    }
}
