namespace NFMWorld.Reactor.CodeEditing;

/// <summary>Whole-line editing commands.</summary>
public static class Lines
{
    private static Selection SetEndPosition(Selection selection, TextPosition end) =>
        Selection.FromRange(new TextRange(selection.Start, end), selection.IsReversed);

    /// <summary>Indents the lines of every selection.</summary>
    public static EditOperation IndentLines(CursorConfig config, ICursorModel model, CursorCollection cursors) =>
        Typing.Shift(config, model, cursors, false);

    /// <summary>Outdents the lines of every selection.</summary>
    public static EditOperation OutdentLines(CursorConfig config, ICursorModel model, CursorCollection cursors) =>
        Typing.Shift(config, model, cursors, true);

    private sealed class MoveLinesCommand : IEditCommand
    {
        public required Selection Selection { get; init; }
        public bool Down { get; init; }
        private TrackedId? _tracked;
        private bool _moveEndPositionDown;

        public void EditOperations(ICursorModel model, EditBuilder builder)
        {
            var last = CursorModelHelpers.LastRow(model);

            if ((Down && Selection.End.Row == last) || (!Down && Selection.Start.Row == 0))
            {
                _tracked = builder.TrackSelection(Selection, null);

                return;
            }

            var s = Selection;

            if (s.Start.Row < s.End.Row && s.End.Column == 0)
            {
                _moveEndPositionDown = true;
                var row = s.End.Row - 1;
                s = SetEndPosition(s, new TextPosition(row, model.LineMaxColumn(row)));
            }

            if (s.Start.Row == s.End.Row && model.LineMaxColumn(s.Start.Row) == 0)
            {
                var row = s.Start.Row;
                var other = Down ? row + 1 : row - 1;

                if (model.LineMaxColumn(other) == 0)
                {
                    builder.AddNoop(TextPosition.Zero);
                }
                else
                {
                    builder.AddEdit(
                        new TextRange(new TextPosition(row, 0), new TextPosition(row, 0)),
                        model.LineContent(other)
                    );
                    builder.AddEdit(
                        new TextRange(new TextPosition(other, 0), new TextPosition(other, model.LineMaxColumn(other))),
                        ""
                    );
                }

                s = Selection.Collapsed(new TextPosition(other, 0));
            }
            else if (Down)
            {
                var moving = s.End.Row + 1;
                var movingText = model.LineContent(moving);
                builder.AddEdit(
                    new TextRange(
                        new TextPosition(moving - 1, model.LineMaxColumn(moving - 1)),
                        new TextPosition(moving, model.LineMaxColumn(moving))
                    ),
                    ""
                );
                builder.AddEdit(
                    new TextRange(new TextPosition(s.Start.Row, 0), new TextPosition(s.Start.Row, 0)),
                    movingText + "\n"
                );
            }
            else
            {
                var moving = s.Start.Row - 1;
                var movingText = model.LineContent(moving);
                builder.AddEdit(new TextRange(new TextPosition(moving, 0), new TextPosition(moving + 1, 0)), "");
                var endRow = s.End.Row;
                var end = new TextPosition(endRow, model.LineMaxColumn(endRow));
                builder.AddEdit(new TextRange(end, end), "\n" + movingText);
            }

            _tracked = builder.TrackSelection(s, null);
        }

        public Selection ComputeCursorState(CursorStateHelper helper)
        {
            var result = helper.TrackedSelection(_tracked!.Value);
            if (_moveEndPositionDown)
                result = SetEndPosition(result, new TextPosition(result.End.Row + 1, 0));

            return result;
        }
    }

    private static EditOperation MoveLines(ICursorModel model, CursorCollection cursors, bool down)
    {
        var selections = cursors.Selections;
        var commands = selections
            .Select(selection => (IEditCommand?)new MoveLinesCommand { Selection = selection, Down = down })
            .ToList();

        return EditExecutor.ExecuteCommands(model, selections, commands, EditOperationType.Other, true, true);
    }

    public static EditOperation MoveLinesUp(CursorConfig config, ICursorModel model, CursorCollection cursors) =>
        MoveLines(model, cursors, false);

    public static EditOperation MoveLinesDown(CursorConfig config, ICursorModel model, CursorCollection cursors) =>
        MoveLines(model, cursors, true);

    private sealed class CopyLinesCommand : IEditCommand
    {
        public required Selection Selection { get; init; }
        public bool Down { get; init; }
        public bool Noop { get; init; }
        private TrackedId? _tracked;
        private int _startRowDelta;
        private int _endRowDelta;

        public void EditOperations(ICursorModel model, EditBuilder builder)
        {
            var s = Selection;
            _startRowDelta = 0;
            _endRowDelta = 0;

            if (s.Start.Row < s.End.Row && s.End.Column == 0)
            {
                _endRowDelta = 1;
                var row = s.End.Row - 1;
                s = SetEndPosition(s, new TextPosition(row, model.LineMaxColumn(row)));
            }

            var sourceText = string.Join(
                "\n",
                Enumerable.Range(s.Start.Row, s.End.Row - s.Start.Row + 1).Select(model.LineContent)
            );

            if (sourceText.Length == 0 && Down)
            {
                _startRowDelta += 1;
                _endRowDelta += 1;
            }

            var endRow = s.End.Row;
            var endOfSelectionLine = new TextPosition(endRow, model.LineMaxColumn(endRow));

            if (Noop)
            {
                builder.AddNoop(endOfSelectionLine);
            }
            else if (!Down)
            {
                builder.AddEdit(new TextRange(endOfSelectionLine, endOfSelectionLine), "\n" + sourceText);
            }
            else
            {
                var start = new TextPosition(s.Start.Row, 0);
                builder.AddEdit(new TextRange(start, start), sourceText + "\n");
            }

            _tracked = builder.TrackSelection(s, null);
        }

        public Selection ComputeCursorState(CursorStateHelper helper)
        {
            var result = helper.TrackedSelection(_tracked!.Value);

            if (_startRowDelta == 0 && _endRowDelta == 0)
                return result;
            var start = result.Start;
            var end = result.End;
            if (_startRowDelta != 0)
                start = new TextPosition(start.Row + _startRowDelta, 0);
            if (_endRowDelta != 0)
                end = new TextPosition(end.Row + _endRowDelta, 0);

            return Selection.FromRange(new TextRange(start, end), Selection.IsReversed);
        }
    }

    private sealed class SortedSelection
    {
        public int Index { get; init; }
        public Selection Selection { get; init; }
        public bool Noop { get; set; }
    }

    private static EditOperation CopyLines(ICursorModel model, CursorCollection cursors, bool down)
    {
        var selections = cursors.Selections;
        var sorted = selections
            .Select((s, i) => new SortedSelection { Index = i, Selection = s })
            .OrderBy(s => s.Selection.Start)
            .ThenBy(s => s.Selection.End)
            .ToList();
        var prev = 0;

        for (var i = 1; i < sorted.Count; i++)
        {
            if (sorted[prev].Selection.End.Row == sorted[i].Selection.Start.Row)
            {
                if (sorted[prev].Index < sorted[i].Index)
                {
                    sorted[i].Noop = true;
                }
                else
                {
                    sorted[prev].Noop = true;
                    prev = i;
                }
            }
        }

        var ordered = sorted.Select(s => s.Selection).ToList();
        var commands = sorted
            .Select(s => (IEditCommand?)new CopyLinesCommand { Selection = s.Selection, Down = down, Noop = s.Noop })
            .ToList();

        return EditExecutor.ExecuteCommands(model, ordered, commands, EditOperationType.Other, true, true);
    }

    public static EditOperation CopyLinesUp(CursorConfig config, ICursorModel model, CursorCollection cursors) =>
        CopyLines(model, cursors, false);

    public static EditOperation CopyLinesDown(CursorConfig config, ICursorModel model, CursorCollection cursors) =>
        CopyLines(model, cursors, true);

    private sealed class DeleteOp
    {
        public int StartRow { get; init; }
        public int EndRow { get; set; }
        public int PositionColumn { get; init; }
    }

    /// <summary>Deletes the lines touched by every selection.</summary>
    public static EditOperation DeleteLines(CursorConfig config, ICursorModel model, CursorCollection cursors)
    {
        var selections = cursors.Selections;

        if (model.LineCount == 1 && model.LineMaxColumn(0) == 0)
            return EditOperation.None(selections.ToList(), EditOperationType.Other);

        var ops = selections.Select(s =>
            {
                var endRow = s.End.Row;
                if (s.Start.Row < s.End.Row && s.End.Column == 0)
                    endRow--;

                return new DeleteOp { StartRow = s.Start.Row, EndRow = endRow, PositionColumn = s.Head.Column };
            }
        ).OrderBy(op => op.StartRow).ThenBy(op => op.EndRow).ToList();

        var merged = new List<DeleteOp>();

        foreach (var op in ops)
        {
            if (merged.Count > 0 && merged[^1].EndRow + 1 >= op.StartRow)
                merged[^1].EndRow = op.EndRow;
            else
                merged.Add(op);
        }

        var last = CursorModelHelpers.LastRow(model);
        var linesDeleted = 0;
        var edits = new List<(TextRange Range, string Text)>();
        var cursorState = new List<Selection>();

        foreach (var op in merged)
        {
            var startRow = op.StartRow;
            var endRow = op.EndRow;
            var startColumn = 0;
            var endColumn = model.LineMaxColumn(endRow);

            if (endRow < last)
            {
                endRow++;
                endColumn = 0;
            }
            else if (startRow > 0)
            {
                startRow--;
                startColumn = model.LineMaxColumn(startRow);
            }

            edits.Add((
                new TextRange(new TextPosition(startRow, startColumn), new TextPosition(endRow, endColumn)),
                ""));
            cursorState.Add(Selection.Collapsed(new TextPosition(startRow - linesDeleted, op.PositionColumn)));
            linesDeleted += op.EndRow - op.StartRow + 1;
        }

        return new EditOperation
        {
            Edits = edits.Where(e => e.Range.Start != e.Range.End).ToList(),
            SelectionsAfter = cursorState,
            Kind = EditOperationType.Other,
            PushStackElementBefore = true,
            PushStackElementAfter = true,
        };
    }

    /// <summary>Inserts an empty line above each cursor's line and moves the cursor there.</summary>
    public static EditOperation InsertLineAbove(CursorConfig config, ICursorModel model, CursorCollection cursors)
    {
        var selections = cursors.Selections;
        var commands = selections.Select(s =>
            {
                var row = s.Head.Row;

                if (row == 0)
                    return (IEditCommand?)new ReplaceCommandWithoutChangingPosition(
                        new TextRange(TextPosition.Zero, TextPosition.Zero),
                        "\n"
                    );
                var at = new TextPosition(row - 1, model.LineMaxColumn(row - 1));

                return Typing.EnterCommand(config, model, false, new TextRange(at, at));
            }
        ).ToList();

        return EditExecutor.ExecuteCommands(model, selections, commands, EditOperationType.Other, true, false);
    }

    /// <summary>Inserts an empty line below each cursor's line and moves the cursor there.</summary>
    public static EditOperation InsertLineBelow(CursorConfig config, ICursorModel model, CursorCollection cursors)
    {
        var selections = cursors.Selections;
        var commands = selections.Select(s =>
            {
                var row = s.Head.Row;
                var at = new TextPosition(row, model.LineMaxColumn(row));

                return Typing.EnterCommand(config, model, false, new TextRange(at, at));
            }
        ).ToList();

        return EditExecutor.ExecuteCommands(model, selections, commands, EditOperationType.Other, true, false);
    }
}
