namespace NFMWorld.Reactor.CodeEditing;

/// <summary>A cursor movement, as bound to keys by Monaco's default keymap.</summary>
public enum MoveCommand
{
    Left,
    Right,
    Up,
    Down,
    WordLeft,
    WordRight,
    WordStartLeft,
    WordStartRight,
    WordEndLeft,
    WordEndRight,
    WordPartLeft,
    WordPartRight,
    Home,
    End,
    Top,
    Bottom,
    PageUp,
    PageDown,
    PrevBlankLine,
    NextBlankLine,
}

/// <summary>Cursor movement and selection commands.</summary>
public static class Movement
{
    /// <summary>Moves every cursor. <paramref name="select"/> extends selections; <paramref name="pageLines"/> is PageUp/PageDown size.</summary>
    public static void MoveCursors(
        CursorConfig config,
        ICursorModel model,
        CursorCollection cursors,
        MoveCommand command,
        bool select,
        int pageLines
    )
    {
        void PerCursor(Func<SingleCursorState, SingleCursorState> f)
        {
            var states = cursors.All.Select(f).ToList();
            cursors.ValidatedStates(model, states);
        }

        void WordMove(bool left, WordNavigationType nav) =>
            Word.MoveWord(config, model, cursors, left, nav, select);

        switch (command)
        {
            case MoveCommand.Left:
                PerCursor(c => MoveLeft(config, model, c, select, 1));

                break;
            case MoveCommand.Right:
                PerCursor(c => MoveRight(config, model, c, select, 1));

                break;
            case MoveCommand.Up:
                PerCursor(c => MoveUp(config, model, c, select, 1));

                break;
            case MoveCommand.Down:
                PerCursor(c => MoveDown(config, model, c, select, 1));

                break;
            case MoveCommand.PageUp:
            {
                var n = Math.Max(pageLines, 1);
                PerCursor(c => MoveUp(config, model, c, select, n));

                break;
            }
            case MoveCommand.PageDown:
            {
                var n = Math.Max(pageLines, 1);
                PerCursor(c => MoveDown(config, model, c, select, n));

                break;
            }
            case MoveCommand.Home:
                PerCursor(c => MoveToBeginningOfLine(model, c, select));

                break;
            case MoveCommand.End:
                PerCursor(c => MoveToEndOfLine(model, c, select, false));

                break;
            case MoveCommand.Top:
                PerCursor(c => c.MoveTo(select, TextPosition.Zero, 0));

                break;
            case MoveCommand.Bottom:
                PerCursor(c => c.MoveTo(select, CursorModelHelpers.MaxPosition(model), 0));

                break;
            case MoveCommand.PrevBlankLine:
                PerCursor(c => MoveToPrevBlankLine(model, c, select));

                break;
            case MoveCommand.NextBlankLine:
                PerCursor(c => MoveToNextBlankLine(model, c, select));

                break;
            case MoveCommand.WordLeft:
                WordMove(true, WordNavigationType.WordStartFast);

                break;
            case MoveCommand.WordRight:
                WordMove(false, WordNavigationType.WordEnd);

                break;
            case MoveCommand.WordStartLeft:
                WordMove(true, WordNavigationType.WordStart);

                break;
            case MoveCommand.WordStartRight:
                WordMove(false, WordNavigationType.WordStart);

                break;
            case MoveCommand.WordEndLeft:
                WordMove(true, WordNavigationType.WordEnd);

                break;
            case MoveCommand.WordEndRight:
                WordMove(false, WordNavigationType.WordEnd);

                break;
            case MoveCommand.WordPartLeft:
            case MoveCommand.WordPartRight:
            {
                var classifier = new WordClassifier(config.WordSeparators);
                var hasMulticursor = cursors.All.Count > 1;
                var left = command == MoveCommand.WordPartLeft;
                Word.MoveSelectionsBy(model, cursors, select, p =>
                    left
                        ? Word.MoveWordPartLeft(classifier, model, p, hasMulticursor)
                        : Word.MoveWordPartRight(classifier, model, p));

                break;
            }
        }
    }

    /// <summary>Monaco <c>MoveOperations.leftPosition</c>.</summary>
    internal static TextPosition LeftPosition(ICursorModel model, TextPosition p)
    {
        if (p.Column > 0)
        {
            var line = model.LineContent(p.Row);

            return new TextPosition(p.Row, p.Column - Strings.PrevCharLength(line, p.Column));
        }

        if (p.Row > 0)
            return new TextPosition(p.Row - 1, model.LineMaxColumn(p.Row - 1));

        return p;
    }

    private static TextPosition LeftPositionAtomicSoftTabs(ICursorModel model, TextPosition p, int tabSize)
    {
        var line = model.LineContent(p.Row);

        if (p.Column <= Strings.IndentLen(line)
            && Strings.AtomicPosition(line, p.Column, tabSize, Strings.AtomicDirection.Left) is { } column)
            return new TextPosition(p.Row, column);

        return LeftPosition(model, p);
    }

    internal static TextPosition Left(CursorConfig config, ICursorModel model, TextPosition p) =>
        config.StickyTabStops
            ? LeftPositionAtomicSoftTabs(model, p, config.TabSize)
            : LeftPosition(model, p);

    private static TextPosition ClipColumn(ICursorModel model, int row, long column) =>
        new(row, (int)Math.Clamp(column, 0, model.LineMaxColumn(row)));

    /// <summary>Monaco <c>MoveOperations.moveLeft</c>.</summary>
    internal static SingleCursorState MoveLeft(
        CursorConfig config,
        ICursorModel model,
        SingleCursorState cursor,
        bool inSelectionMode,
        int noOfColumns
    )
    {
        var p = cursor.HasSelection && !inSelectionMode
            ? cursor.Selection.Start
            : Left(config, model, ClipColumn(model, cursor.Position.Row, cursor.Position.Column - (noOfColumns - 1)));

        return cursor.MoveTo(inSelectionMode, p, 0);
    }

    /// <summary>Monaco <c>MoveOperations.rightPosition</c>.</summary>
    internal static TextPosition RightPosition(ICursorModel model, int row, int column)
    {
        if (column < model.LineMaxColumn(row))
        {
            var line = model.LineContent(row);

            return new TextPosition(row, column + Strings.NextCharLength(line, column));
        }

        if (row < CursorModelHelpers.LastRow(model))
            return new TextPosition(row + 1, 0);

        return new TextPosition(row, column);
    }

    private static TextPosition RightPositionAtomicSoftTabs(ICursorModel model, int row, int column, int tabSize)
    {
        var line = model.LineContent(row);

        if (column < Strings.IndentLen(line)
            && Strings.AtomicPosition(line, column, tabSize, Strings.AtomicDirection.Right) is { } c)
            return new TextPosition(row, c);

        return RightPosition(model, row, column);
    }

    /// <summary>Monaco <c>MoveOperations.right</c>.</summary>
    internal static TextPosition Right(CursorConfig config, ICursorModel model, TextPosition p) =>
        config.StickyTabStops
            ? RightPositionAtomicSoftTabs(model, p.Row, p.Column, config.TabSize)
            : RightPosition(model, p.Row, p.Column);

    /// <summary>Monaco <c>MoveOperations.moveRight</c>.</summary>
    internal static SingleCursorState MoveRight(
        CursorConfig config,
        ICursorModel model,
        SingleCursorState cursor,
        bool inSelectionMode,
        int noOfColumns
    )
    {
        var p = cursor.HasSelection && !inSelectionMode
            ? cursor.Selection.End
            : Right(config, model, ClipColumn(model, cursor.Position.Row, cursor.Position.Column + (noOfColumns - 1)));

        return cursor.MoveTo(inSelectionMode, p, 0);
    }

    /// <summary>Moves to <paramref name="newRow"/>, keeping the visible column (plus leftover).</summary>
    internal static (TextPosition Position, int Leftover) Vertical(
        CursorConfig config,
        ICursorModel model,
        int row,
        int column,
        int leftoverVisibleColumns,
        long newRow,
        bool allowMoveOnEdgeLine
    )
    {
        var currentVisibleColumn =
            (long)Strings.VisibleColumnFromColumn(model.LineContent(row), column, config.TabSize)
            + leftoverVisibleColumns;
        var last = CursorModelHelpers.LastRow(model);
        var wasOnFirstPosition = row == 0 && column == 0;
        var wasOnLastPosition = row == last && column == model.LineMaxColumn(row);
        var wasAtEdgePosition = newRow < row ? wasOnFirstPosition : wasOnLastPosition;

        int resultRow, resultColumn;

        if (newRow < 0)
        {
            resultRow = 0;
            resultColumn = allowMoveOnEdgeLine ? 0 : Math.Min(model.LineMaxColumn(0), column);
        }
        else if (newRow > last)
        {
            resultRow = last;
            resultColumn = allowMoveOnEdgeLine
                ? model.LineMaxColumn(last)
                : Math.Min(model.LineMaxColumn(last), column);
        }
        else
        {
            resultRow = (int)newRow;
            resultColumn = config.ColumnFromVisibleColumn(model, resultRow, currentVisibleColumn);
        }

        var leftover = wasAtEdgePosition
            ? 0
            : currentVisibleColumn
              - Strings.VisibleColumnFromColumn(
                  model.LineContent(resultRow),
                  resultColumn,
                  config.TabSize
              );

        return (new TextPosition(resultRow, resultColumn), (int)leftover);
    }

    /// <summary>Monaco <c>MoveOperations.moveDown</c>.</summary>
    internal static SingleCursorState MoveDown(
        CursorConfig config,
        ICursorModel model,
        SingleCursorState cursor,
        bool inSelectionMode,
        int linesCount
    )
    {
        var from = cursor.HasSelection && !inSelectionMode ? cursor.Selection.End : cursor.Position;
        var (p, leftover) = Vertical(
            config,
            model,
            from.Row,
            from.Column,
            cursor.LeftoverVisibleColumns,
            from.Row + linesCount,
            true
        );

        return cursor.MoveTo(inSelectionMode, p, leftover);
    }

    /// <summary>Monaco <c>MoveOperations.moveUp</c>.</summary>
    internal static SingleCursorState MoveUp(
        CursorConfig config,
        ICursorModel model,
        SingleCursorState cursor,
        bool inSelectionMode,
        int linesCount
    )
    {
        var from = cursor.HasSelection && !inSelectionMode ? cursor.Selection.Start : cursor.Position;
        var (p, leftover) = Vertical(
            config,
            model,
            from.Row,
            from.Column,
            cursor.LeftoverVisibleColumns,
            from.Row - linesCount,
            true
        );

        return cursor.MoveTo(inSelectionMode, p, leftover);
    }

    private static SingleCursorState Translate(CursorConfig config, ICursorModel model, SingleCursorState cursor, long delta)
    {
        var selection = cursor.Selection;
        var (start, startLeftover) = Vertical(
            config,
            model,
            selection.Anchor.Row,
            selection.Anchor.Column,
            cursor.SelectionStartLeftoverVisibleColumns,
            selection.Anchor.Row + delta,
            false
        );
        var (position, leftover) = Vertical(
            config,
            model,
            selection.Head.Row,
            selection.Head.Column,
            cursor.LeftoverVisibleColumns,
            selection.Head.Row + delta,
            false
        );

        return new SingleCursorState
        {
            SelectionStart = new TextRange(start, start),
            SelectionStartKind = SelectionStartKind.Simple,
            SelectionStartLeftoverVisibleColumns = startLeftover,
            Position = position,
            LeftoverVisibleColumns = leftover,
        };
    }

    private static bool IsBlankLine(ICursorModel model, int row) =>
        CursorModelHelpers.FirstNonWhitespaceColumn(model, row) is null;

    private static SingleCursorState MoveToPrevBlankLine(ICursorModel model, SingleCursorState cursor, bool select)
    {
        var row = cursor.Position.Row;
        while (row > 0 && IsBlankLine(model, row))
            row--;
        while (row > 0 && !IsBlankLine(model, row))
            row--;

        return cursor.MoveTo(select, new TextPosition(row, 0), 0);
    }

    private static SingleCursorState MoveToNextBlankLine(ICursorModel model, SingleCursorState cursor, bool select)
    {
        var last = CursorModelHelpers.LastRow(model);
        var row = cursor.Position.Row;
        while (row < last && IsBlankLine(model, row))
            row++;
        while (row < last && !IsBlankLine(model, row))
            row++;

        return cursor.MoveTo(select, new TextPosition(row, 0), 0);
    }

    private static SingleCursorState MoveToBeginningOfLine(ICursorModel model, SingleCursorState cursor, bool select)
    {
        var row = cursor.Position.Row;
        var firstNonBlankColumn = CursorModelHelpers.FirstNonWhitespaceColumn(model, row) ?? 0;
        var column = cursor.Position.Column == firstNonBlankColumn ? 0 : firstNonBlankColumn;

        return cursor.MoveTo(select, new TextPosition(row, column), 0);
    }

    private static SingleCursorState MoveToEndOfLine(ICursorModel model, SingleCursorState cursor, bool select, bool sticky)
    {
        var row = cursor.Position.Row;
        var maxColumn = model.LineMaxColumn(row);
        var leftover = sticky ? (1 << 30) - maxColumn : 0;

        return cursor.MoveTo(select, new TextPosition(row, maxColumn), leftover);
    }

    /// <summary>Selects the whole text, leaving a single cursor.</summary>
    public static void SelectAll(ICursorModel model, CursorCollection cursors)
    {
        var state = new SingleCursorState
        {
            SelectionStart = new TextRange(TextPosition.Zero, TextPosition.Zero),
            SelectionStartKind = SelectionStartKind.Simple,
            Position = CursorModelHelpers.MaxPosition(model),
        };
        cursors.SetStates([state]);
    }

    /// <summary>Extends each selection to cover whole lines, then one more line on each repeat.</summary>
    public static void ExpandLineSelection(ICursorModel model, CursorCollection cursors)
    {
        var last = CursorModelHelpers.LastRow(model);
        var states = cursors.All.Select(cursor =>
            {
                var selection = cursor.Selection;
                var startRow = selection.Start.Row;
                var endRow = selection.End.Row;
                int endColumn;

                if (endRow == last)
                {
                    endColumn = model.LineMaxColumn(last);
                }
                else
                {
                    endRow++;
                    endColumn = 0;
                }

                var start = new TextPosition(startRow, 0);

                return new SingleCursorState
            {
                SelectionStart = new TextRange(start, start),
                SelectionStartKind = SelectionStartKind.Simple,
                Position = new TextPosition(endRow, endColumn),
            };
            }
        ).ToList();
        cursors.ValidatedStates(model, states);
    }

    public static void AddCursorAbove(CursorConfig config, ICursorModel model, CursorCollection cursors) =>
        AddCursors(config, model, cursors, -1);

    public static void AddCursorBelow(CursorConfig config, ICursorModel model, CursorCollection cursors) =>
        AddCursors(config, model, cursors, 1);

    private static void AddCursors(CursorConfig config, ICursorModel model, CursorCollection cursors, long delta)
    {
        var states = new List<SingleCursorState>(cursors.All.Count * 2);

        foreach (var cursor in cursors.All)
        {
            states.Add(cursor);
            states.Add(Translate(config, model, cursor, delta));
        }

        cursors.ValidatedStates(model, states);
    }

    /// <summary>Moves the primary cursor to <paramref name="p"/>, dropping secondary cursors; with <paramref name="select"/> extends.</summary>
    public static void MoveTo(
        CursorConfig config,
        ICursorModel model,
        CursorCollection cursors,
        TextPosition p,
        bool select
    )
    {
        var primary = cursors.Primary;

        if (select)
        {
            switch (primary.SelectionStartKind)
            {
                case SelectionStartKind.Word:
                    SelectWordImpl(config, model, cursors, p, true);

                    return;
                case SelectionStartKind.Line:
                    SelectLineImpl(model, cursors, p, true);

                    return;
            }
        }

        p = CursorModelHelpers.ValidatePosition(model, p);
        cursors.ValidatedStates(model, [primary.MoveTo(select, p, 0)]);
    }

    /// <summary>Selects the word at <paramref name="p"/>, or with <paramref name="select"/> extends a word selection to it.</summary>
    public static void SelectWord(
        CursorConfig config,
        ICursorModel model,
        CursorCollection cursors,
        TextPosition p,
        bool select
    ) =>
        SelectWordImpl(config, model, cursors, p, select);

    private static void SelectWordImpl(
        CursorConfig config,
        ICursorModel model,
        CursorCollection cursors,
        TextPosition p,
        bool select
    )
    {
        p = CursorModelHelpers.ValidatePosition(model, p);
        var state = Word.WordSelection(config, model, cursors.Primary, select, p);
        cursors.ValidatedStates(model, [state]);
    }

    /// <summary>Selects the line at <paramref name="p"/>, or with <paramref name="select"/> extends a line selection to it.</summary>
    public static void SelectLine(ICursorModel model, CursorCollection cursors, TextPosition p, bool select) =>
        SelectLineImpl(model, cursors, p, select);

    private static void SelectLineImpl(ICursorModel model, CursorCollection cursors, TextPosition p, bool select)
    {
        var position = CursorModelHelpers.ValidatePosition(model, p);
        var last = CursorModelHelpers.LastRow(model);
        TextPosition LineEnd(int row) =>
            row + 1 > last
                ? new TextPosition(last, model.LineMaxColumn(last))
                : new TextPosition(row + 1, 0);

        var primary = cursors.Primary;
        SingleCursorState state;

        if (!select)
        {
            var end = LineEnd(position.Row);
            state = new SingleCursorState
            {
                SelectionStart = new TextRange(new TextPosition(position.Row, 0), end),
                SelectionStartKind = SelectionStartKind.Line,
                Position = end,
            };
        }
        else
        {
            var enteringRow = primary.SelectionStart.Start.Row;
            if (position.Row < enteringRow)
                state = primary.MoveTo(true, new TextPosition(position.Row, 0), 0);
            else if (position.Row > enteringRow)
                state = primary.MoveTo(true, LineEnd(position.Row), 0);
            else
                state = primary.MoveTo(true, primary.SelectionStart.End, 0);
        }

        cursors.ValidatedStates(model, [state]);
    }
}
