namespace NFMWorld.Reactor.CodeEditing;

/// <summary>The kind of an edit, used to decide where undo stops go (Monaco <c>EditOperationType</c>).</summary>
public enum EditOperationType
{
    /// <summary>Any other edit (paste, cut, word deletion, line operations, ...).</summary>
    Other,
    /// <summary>Backspace.</summary>
    DeletingLeft,
    /// <summary>Delete.</summary>
    DeletingRight,
    /// <summary>Typing anything other than a single space.</summary>
    TypingOther,
    /// <summary>Typing a space after something other than a space.</summary>
    TypingFirstSpace,
    /// <summary>Typing a space right after another typed space.</summary>
    TypingConsecutiveSpace,
}

/// <summary>The result of an editing function.</summary>
public sealed class EditOperation
{
    /// <summary>Non-overlapping edits in pre-edit coordinates, sorted by position.</summary>
    public List<(TextRange Range, string Text)> Edits { get; set; } = [];

    /// <summary>One selection per cursor, in post-edit coordinates, in cursor order.</summary>
    public List<Selection> SelectionsAfter { get; set; } = [];

    public EditOperationType Kind { get; set; }

    public bool PushStackElementBefore { get; set; }

    public bool PushStackElementAfter { get; set; }

    /// <summary>Closing characters this operation auto-inserted, in post-edit coordinates.</summary>
    public List<AutoClosedPair> AutoClosed { get; set; } = [];

    /// <summary>A second operation to apply right after this one, in coordinates after this one's edits.</summary>
    public EditOperation? FollowUp { get; set; }

    internal static EditOperation None(List<Selection> selections, EditOperationType kind) => new()
    {
        SelectionsAfter = selections,
        Kind = kind,
    };
}

/// <summary>Monaco <c>getTypingOperation</c>.</summary>
internal static class EditHelpers
{
    public static EditOperationType TypingOperation(string typedText, EditOperationType previous)
    {
        if (typedText == " ")
        {
            return previous is EditOperationType.TypingFirstSpace or EditOperationType.TypingConsecutiveSpace
                ? EditOperationType.TypingConsecutiveSpace
                : EditOperationType.TypingFirstSpace;
        }

        return EditOperationType.TypingOther;
    }

    private static bool IsTypingOperation(EditOperationType t) =>
        t is EditOperationType.TypingOther or EditOperationType.TypingFirstSpace or EditOperationType.TypingConsecutiveSpace;

    /// <summary>Monaco <c>shouldPushStackElementBetween</c>.</summary>
    public static bool ShouldPushStackElementBetween(EditOperationType previous, EditOperationType current)
    {
        if (IsTypingOperation(previous) && !IsTypingOperation(current))
            return true;
        if (previous == EditOperationType.TypingFirstSpace)
            return false;
        static EditOperationType? Normalize(EditOperationType t) =>
            t is EditOperationType.TypingFirstSpace or EditOperationType.TypingConsecutiveSpace ? null : t;

        return Normalize(previous) != Normalize(current);
    }
}

internal sealed class RawOp
{
    public int Major { get; init; }
    public int Minor { get; init; }
    public required TextRange Range { get; init; }
    public required string Text { get; init; }
    public bool ForceMoveMarkers { get; init; }
    public bool IsNoop { get; init; }
}

internal sealed class Tracked
{
    public required TextRange Range { get; init; }
    public bool Reversed { get; init; }
    public Stickiness Stickiness { get; init; }
}

/// <summary>Monaco <c>IEditOperationBuilder</c>.</summary>
internal sealed class EditBuilder(ICursorModel model, int major)
{
    public ICursorModel Model { get; } = model;
    public int Major { get; set; } = major;
    public int Minor { get; set; }
    public List<RawOp> Ops { get; } = [];
    public List<Tracked> TrackedRanges { get; } = [];

    public void AddEdit(TextRange range, string text) => AddEditWith(range, text, false);

    public void AddEditWith(TextRange range, string text, bool forceMoveMarkers)
    {
        if (range.Start == range.End && text.Length == 0)
            return;
        text = LineEndings.Normalize(text);
        PushOp(range, text, forceMoveMarkers, false);
    }

    /// <summary>Monaco's <c>addEditOperation(range, null)</c> on an empty range.</summary>
    public void AddNoop(TextPosition at) => PushOp(new TextRange(at, at), "", false, true);

    private void PushOp(TextRange range, string text, bool forceMoveMarkers, bool isNoop)
    {
        Ops.Add(new RawOp
        {
            Major = Major,
            Minor = Minor,
            Range = range,
            Text = text,
            ForceMoveMarkers = forceMoveMarkers,
            IsNoop = isNoop,
        });
        Minor += 1;
    }

    public TrackedId TrackSelection(Selection selection, bool? trackPreviousOnEmpty = null)
    {
        var stickiness = EditExecutor.DefaultStickiness(Model, selection, trackPreviousOnEmpty);
        TrackedRanges.Add(new Tracked
        {
            Range = selection.Range,
            Reversed = selection.IsReversed,
            Stickiness = stickiness,
        });

        return new TrackedId(TrackedRanges.Count - 1);
    }
}

internal readonly record struct TrackedId(int Index);

internal static class EditExecutor
{
    public static bool StartSticksToPrevious(Stickiness stickiness) =>
        stickiness is Stickiness.AlwaysGrowsWhenTypingAtEdges or Stickiness.GrowsOnlyWhenTypingBefore;

    public static bool EndSticksToPrevious(Stickiness stickiness) =>
        stickiness is Stickiness.NeverGrowsWhenTypingAtEdges or Stickiness.GrowsOnlyWhenTypingBefore;

    public static Stickiness DefaultStickiness(ICursorModel model, Selection selection, bool? trackPreviousOnEmpty)
    {
        if (!selection.IsEmpty)
            return Stickiness.NeverGrowsWhenTypingAtEdges;
        var previous = trackPreviousOnEmpty
                       ?? (selection.Start.Column == model.LineMaxColumn(selection.Start.Row));

        return previous ? Stickiness.GrowsOnlyWhenTypingBefore : Stickiness.GrowsOnlyWhenTypingAfter;
    }

    private static int CompareUsingEnds(TextRange a, TextRange b)
    {
        var c = a.End.CompareTo(b.End);

        return c != 0 ? c : a.Start.CompareTo(b.Start);
    }

    /// <summary>Monaco <c>CommandExecutor._getLoserCursorMap</c>.</summary>
    private static List<int> LoserCursors(IReadOnlyList<RawOp> rawOps)
    {
        var ops = rawOps.Select(op => (op.Range, op.Major))
            .OrderByDescending(item => item.Item1.End)
            .ThenByDescending(item => item.Item1.Start)
            .ToList();
        var losers = new List<int>();
        var i = 1;

        while (i < ops.Count)
        {
            var previous = ops[i - 1];
            var current = ops[i];

            if (previous.Item1.Start < current.Item1.End)
            {
                var loserMajor = Math.Max(previous.Item2, current.Item2);
                losers.Add(loserMajor);
                var j = 0;

                while (j < ops.Count)
                {
                    if (ops[j].Item2 == loserMajor)
                    {
                        ops.RemoveAt(j);
                        if (j < i)
                            i--;
                        j--;
                    }

                    j++;
                }

                if (i > 0)
                    i--;
            }

            i++;
        }

        return losers;
    }

    private static (int Lines, int Last) TextExtent(string text)
    {
        var i = text.LastIndexOf('\n');

        if (i >= 0)
        {
            var lines = 0;

            foreach (var c in text)
            {
                if (c == '\n')
                    lines++;
            }

            return (lines, text.Length - i - 1);
        }

        return (0, text.Length);
    }

    public static TextPosition Advance(TextPosition start, string text)
    {
        var (lines, last) = TextExtent(text);

        return lines == 0
            ? new TextPosition(start.Row, start.Column + last)
            : new TextPosition(start.Row + lines, last);
    }

    private static long OffsetBetween(ICursorModel model, TextPosition a, TextPosition b)
    {
        if (a.Row == b.Row)
            return Math.Max(b.Column - a.Column, 0);
        var result = Math.Max(model.LineMaxColumn(a.Row) - Math.Min(a.Column, model.LineMaxColumn(a.Row)), 0) + 1L;
        for (var row = a.Row + 1; row < b.Row; row++)
            result += model.LineMaxColumn(row) + 1L;

        return result + b.Column;
    }

    private static TextPosition PositionInText(TextPosition start, string text, long units)
    {
        long count = 0;
        var end = text.Length;

        for (var i = 0; i < text.Length;)
        {
            if (count >= units)
            {
                end = i;

                break;
            }

            var len = char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]) ? 2 : 1;
            count += len;
            i += len;
        }

        return Advance(start, text[..end]);
    }

    private sealed class AppliedOp
    {
        public required TextPosition Start { get; init; }
        public required TextPosition End { get; init; }
        public required string Text { get; init; }
        public long Deleting { get; init; }
        public long Inserting { get; init; }
        public bool ForceMoveMarkers { get; init; }
    }

    private enum MoveSemantics
    {
        MarkerDefined,
        ForceMove,
        ForceStay,
    }

    private static bool MarkerStays(long marker, bool stickToPrevious, long check, MoveSemantics semantics)
    {
        if (marker < check)
            return true;
        if (marker > check)
            return false;

        return semantics switch
        {
            MoveSemantics.ForceMove => false,
            MoveSemantics.ForceStay => true,
            _ => stickToPrevious,
        };
    }

    private static TextPosition AdjustMarker(ICursorModel model, TextPosition marker, bool stickToPrevious, AppliedOp op)
    {
        if (marker < op.Start)
            return marker;

        if (marker > op.End)
        {
            var insertedEnd = Advance(op.Start, op.Text);

            return marker.Row == op.End.Row
                ? new TextPosition(insertedEnd.Row, insertedEnd.Column + (marker.Column - op.End.Column))
                : new TextPosition(marker.Row - op.End.Row + insertedEnd.Row, marker.Column);
        }

        var m = OffsetBetween(model, op.Start, marker);
        var common = Math.Min(op.Deleting, op.Inserting);
        var semantics = op.ForceMoveMarkers
            ? MoveSemantics.ForceMove
            : op.Deleting > 0
                ? MoveSemantics.ForceStay
                : MoveSemantics.MarkerDefined;

        if (MarkerStays(m, stickToPrevious, 0, semantics))
            return op.Start;

        if (common > 0 && !op.ForceMoveMarkers)
        {
            var inner = op.Deleting > op.Inserting ? MoveSemantics.ForceStay : MoveSemantics.MarkerDefined;

            if (MarkerStays(m, stickToPrevious, common, inner))
                return PositionInText(op.Start, op.Text, m);
        }

        return Advance(op.Start, op.Text);
    }

    private static TextRange AdjustRange(ICursorModel model, TextRange range, Stickiness stickiness, IReadOnlyList<AppliedOp> ops)
    {
        var start = range.Start;
        var end = range.End;

        for (var i = ops.Count - 1; i >= 0; i--)
        {
            var op = ops[i];
            start = AdjustMarker(model, start, StartSticksToPrevious(stickiness), op);
            end = AdjustMarker(model, end, EndSticksToPrevious(stickiness), op);
            if (start > end)
                end = start;
        }

        return new TextRange(start, end);
    }

    /// <summary>Runs <paramref name="commands"/> and assembles the result (Monaco <c>CommandExecutor.executeCommands</c>).</summary>
    internal static EditOperation ExecuteCommands(
        ICursorModel model,
        IReadOnlyList<Selection> selectionsBefore,
        IReadOnlyList<IEditCommand?> commands,
        EditOperationType kind,
        bool pushStackElementBefore,
        bool pushStackElementAfter
    )
    {
        var result = new EditOperation
        {
            SelectionsAfter = selectionsBefore.ToList(),
            Kind = kind,
            PushStackElementBefore = pushStackElementBefore,
            PushStackElementAfter = pushStackElementAfter,
        };

        var builder = new EditBuilder(model, 0);

        for (var i = 0; i < commands.Count; i++)
        {
            var command = commands[i];

            if (command is null)
                continue;
            builder.Major = i;
            builder.Minor = 0;
            command.EditOperations(model, builder);
        }

        if (builder.Ops.Count == 0)
            return result;

        var losers = LoserCursors(builder.Ops);

        if (losers.Contains(0))
            return result;
        var ops = builder.Ops.Where(op => !losers.Contains(op.Major))
            .OrderBy(op => op.Range.End)
            .ThenBy(op => op.Range.Start)
            .ToList();

        // Monaco `_getInverseEditRanges`.
        var inverse = new List<TextRange>(ops.Count);
        RawOp? previous = null;
        var prevNewEnd = default(TextPosition);

        foreach (var op in ops)
        {
            TextPosition start;

            if (previous is not null)
            {
                start = previous.Range.End.Row == op.Range.Start.Row
                    ? new TextPosition(prevNewEnd.Row, prevNewEnd.Column + (op.Range.Start.Column - previous.Range.End.Column))
                    : new TextPosition(prevNewEnd.Row + (op.Range.Start.Row - previous.Range.End.Row), op.Range.Start.Column);
            }
            else
            {
                start = op.Range.Start;
            }

            var end = Advance(start, op.Text);
            inverse.Add(new TextRange(start, end));
            previous = op;
            prevNewEnd = end;
        }

        var applied = ops.Select(op => new AppliedOp
        {
            Start = op.Range.Start,
            End = op.Range.End,
            Text = op.Text,
            Deleting = OffsetBetween(model, op.Range.Start, op.Range.End),
            Inserting = op.Text.Length,
            ForceMoveMarkers = op.ForceMoveMarkers,
        }).ToList();

        var tracked = builder.TrackedRanges.Select(t =>
            Selection.FromRange(AdjustRange(model, t.Range, t.Stickiness, applied), t.Reversed)).ToList();

        var selectionsAfter = new List<Selection>(selectionsBefore.Count);
        var autoClosed = new List<AutoClosedPair>();

        for (var i = 0; i < selectionsBefore.Count; i++)
        {
            var own = new List<(int Minor, TextRange Range)>();

            for (var k = 0; k < ops.Count; k++)
            {
                if (ops[k].Major == i)
                    own.Add((ops[k].Minor, inverse[k]));
            }

            var command = i < commands.Count ? commands[i] : null;
            Selection selection;

            if (command is not null && own.Count > 0)
            {
                own.Sort((a, b) => a.Minor.CompareTo(b.Minor));
                var helper = new CursorStateHelper(own.Select(item => item.Range).ToList(), tracked);

                if (!losers.Contains(i))
                {
                    var pair = command.AutoClosed(helper);
                    if (pair is { } closed)
                        autoClosed.Add(closed);
                }

                selection = command.ComputeCursorState(helper);
            }
            else
            {
                var before = selectionsBefore[i];
                var stickiness = DefaultStickiness(model, before, null);
                selection = Selection.FromRange(AdjustRange(model, before.Range, stickiness, applied), before.IsReversed);
            }

            selectionsAfter.Add(selection);
        }

        losers.Sort((a, b) => b.CompareTo(a));

        foreach (var loser in losers)
        {
            if (loser < selectionsAfter.Count)
                selectionsAfter.RemoveAt(loser);
        }

        result.Edits = ops.Where(op => !op.IsNoop).Select(op => (op.Range, op.Text)).ToList();
        result.SelectionsAfter = selectionsAfter;
        result.AutoClosed = autoClosed;

        return result;
    }

    /// <summary>Carries <paramref name="ranges"/> through <paramref name="edits"/> like Monaco decorations.</summary>
    internal static void TransformRanges(
        ICursorModel model,
        List<TextRange> ranges,
        IReadOnlyList<(TextRange Range, string Text)> edits
    )
    {
        if (edits.Count == 0)
            return;
        var sorted = edits.OrderBy(e => e.Range.End).ThenBy(e => e.Range.Start).ToList();
        var applied = sorted.Select(e => new AppliedOp
        {
            Start = e.Range.Start,
            End = e.Range.End,
            Text = e.Text,
            Deleting = OffsetBetween(model, e.Range.Start, e.Range.End),
            Inserting = e.Text.Length,
            ForceMoveMarkers = false,
        }).ToList();
        for (var i = 0; i < ranges.Count; i++)
            ranges[i] = AdjustRange(model, ranges[i], Stickiness.NeverGrowsWhenTypingAtEdges, applied);
    }
}

/// <summary>Monaco <c>ICursorStateComputerData</c>.</summary>
internal sealed class CursorStateHelper(List<TextRange> inverse, IReadOnlyList<Selection> tracked)
{
    public IReadOnlyList<TextRange> InverseEditRanges => inverse;

    public Selection TrackedSelection(TrackedId id) => tracked[id.Index];
}

/// <summary>Monaco <c>ICommand</c>.</summary>
internal interface IEditCommand
{
    void EditOperations(ICursorModel model, EditBuilder builder);
    Selection ComputeCursorState(CursorStateHelper helper);
    AutoClosedPair? AutoClosed(CursorStateHelper helper) => null;
}

/// <summary>Monaco <c>ReplaceCommand</c>: replaces <c>Range</c>, cursor after the new text.</summary>
internal sealed class ReplaceCommand(TextRange range, string text) : IEditCommand
{
    public TextRange Range { get; } = range;
    public string Text { get; } = text;

    public static IEditCommand? Boxed(TextRange range, string text) => new ReplaceCommand(range, text);

    public void EditOperations(ICursorModel model, EditBuilder builder) => builder.AddEdit(Range, Text);

    public Selection ComputeCursorState(CursorStateHelper helper) =>
        Selection.Collapsed(helper.InverseEditRanges[0].End);
}

/// <summary>Monaco <c>ReplaceCommandWithoutChangingPosition</c>: cursor before the new text.</summary>
internal sealed class ReplaceCommandWithoutChangingPosition(TextRange range, string text) : IEditCommand
{
    public TextRange Range { get; } = range;
    public string Text { get; } = text;

    public void EditOperations(ICursorModel model, EditBuilder builder) => builder.AddEdit(Range, Text);

    public Selection ComputeCursorState(CursorStateHelper helper) =>
        Selection.Collapsed(helper.InverseEditRanges[0].Start);
}

/// <summary>Monaco <c>ReplaceCommandWithOffsetCursorState</c>: cursor after the new text, shifted by deltas.</summary>
internal sealed class ReplaceCommandWithOffsetCursorState(
    TextRange range,
    string text,
    int lineDelta,
    int columnDelta) : IEditCommand
{
    public TextRange Range { get; } = range;
    public string Text { get; } = text;
    public int LineDelta { get; } = lineDelta;
    public int ColumnDelta { get; } = columnDelta;

    public void EditOperations(ICursorModel model, EditBuilder builder) => builder.AddEdit(Range, Text);

    public Selection ComputeCursorState(CursorStateHelper helper)
    {
        var end = helper.InverseEditRanges[0].End;

        return Selection.Collapsed(
            new TextPosition(
                Math.Max(end.Row + LineDelta, 0),
                Math.Max(end.Column + ColumnDelta, 0)
            )
        );
    }
}

/// <summary>Monaco <c>ReplaceCommandThatPreservesSelection</c>.</summary>
internal sealed class ReplaceCommandThatPreservesSelection(
    TextRange range,
    string text,
    Selection selection,
    bool forceMoveMarkers) : IEditCommand
{
    public TextRange Range { get; } = range;
    public string Text { get; } = text;
    public Selection Selection { get; } = selection;
    public bool ForceMoveMarkers { get; } = forceMoveMarkers;
    private TrackedId? _tracked;

    public void EditOperations(ICursorModel model, EditBuilder builder)
    {
        builder.AddEditWith(Range, Text, ForceMoveMarkers);
        _tracked = builder.TrackSelection(Selection, null);
    }

    public Selection ComputeCursorState(CursorStateHelper helper) =>
        helper.TrackedSelection(_tracked!.Value);
}
