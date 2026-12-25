namespace NFMWorld.Reactor.CodeEditing;

/// <summary>The rectangle of an ongoing column selection, in rows and visible columns.</summary>
public record struct ColumnSelectData
{
    public int FromRow { get; set; }
    public int FromVisibleColumn { get; set; }
    public int ToRow { get; set; }
    public int ToVisibleColumn { get; set; }
}

/// <summary>Keyboard column selection commands.</summary>
public enum ColumnSelectCommand
{
    Left,
    Right,
    Up,
    Down,
    PageUp,
    PageDown,
}

/// <summary>Column (box) selection.</summary>
public static class ColumnSelection
{
    private static List<SingleCursorState> ColumnSelectStates(
        CursorConfig config,
        ICursorModel model,
        ColumnSelectData data
    )
    {
        var fromRow = data.FromRow;
        var fromVisibleColumn = data.FromVisibleColumn;
        var toRow = data.ToRow;
        var toVisibleColumn = data.ToVisibleColumn;
        var lineCount = Math.Abs(fromRow - toRow) + 1;
        var reversed = fromRow > toRow;
        var isRtl = fromVisibleColumn > toVisibleColumn;
        var isLtr = fromVisibleColumn < toVisibleColumn;
        int RowAt(int i) => reversed ? fromRow - i : fromRow + i;

        var result = new List<SingleCursorState>();

        for (var i = 0; i < lineCount; i++)
        {
            var row = RowAt(i);
            var startColumn = config.ColumnFromVisibleColumn(model, row, fromVisibleColumn);
            var endColumn = config.ColumnFromVisibleColumn(model, row, toVisibleColumn);
            var visibleStartColumn = config.VisibleColumnFromColumn(model, new TextPosition(row, startColumn));
            var visibleEndColumn = config.VisibleColumnFromColumn(model, new TextPosition(row, endColumn));

            if (isLtr && (visibleStartColumn > toVisibleColumn || visibleEndColumn < fromVisibleColumn))
                continue;
            if (isRtl && (visibleEndColumn > fromVisibleColumn || visibleStartColumn < toVisibleColumn))
                continue;
            var start = new TextPosition(row, startColumn);
            result.Add(new SingleCursorState
            {
                SelectionStart = new TextRange(start, start),
                SelectionStartKind = SelectionStartKind.Simple,
                Position = new TextPosition(row, endColumn),
            });
        }

        if (result.Count == 0)
        {
            for (var i = 0; i < lineCount; i++)
            {
                var row = RowAt(i);
                result.Add(SingleCursorState.FromPosition(new TextPosition(row, model.LineMaxColumn(row))));
            }
        }

        return result;
    }

    private static ColumnSelectData CurrentData(
        CursorConfig config,
        ICursorModel model,
        CursorCollection cursors
    )
    {
        if (cursors.ColumnSelectData is { } data)
            return data;
        var primary = cursors.Primary;
        var start = primary.SelectionStart.Start;

        return new ColumnSelectData
        {
            FromRow = start.Row,
            FromVisibleColumn = config.VisibleColumnFromColumn(model, start),
            ToRow = primary.Position.Row,
            ToVisibleColumn = config.VisibleColumnFromColumn(model, primary.Position),
        };
    }

    private static void Apply(
        CursorConfig config,
        ICursorModel model,
        CursorCollection cursors,
        ColumnSelectData data
    )
    {
        var states = ColumnSelectStates(config, model, data);
        cursors.ValidatedStates(model, states);
        cursors.SetColumnSelectData(data);
    }

    /// <summary>Extends the column selection with the keyboard.</summary>
    public static void ColumnSelect(
        CursorConfig config,
        ICursorModel model,
        CursorCollection cursors,
        ColumnSelectCommand command,
        int pageLines
    )
    {
        var data = CurrentData(config, model, cursors);

        switch (command)
        {
            case ColumnSelectCommand.Left:
                data.ToVisibleColumn = Math.Max(data.ToVisibleColumn - 1, 0);

                break;
            case ColumnSelectCommand.Right:
            {
                var minRow = Math.Min(data.FromRow, data.ToRow);
                var maxRow = Math.Max(data.FromRow, data.ToRow);
                var maxVisibleColumn = 0;

                for (var row = minRow; row <= maxRow; row++)
                {
                    var visible = config.VisibleColumnFromColumn(
                        model,
                        new TextPosition(row, model.LineMaxColumn(row))
                    );
                    if (visible > maxVisibleColumn)
                        maxVisibleColumn = visible;
                }

                if (data.ToVisibleColumn < maxVisibleColumn)
                    data.ToVisibleColumn += 1;

                break;
            }
            case ColumnSelectCommand.Up:
            case ColumnSelectCommand.PageUp:
            {
                var lines = command == ColumnSelectCommand.PageUp ? Math.Max(pageLines, 1) : 1;
                data.ToRow = Math.Max(data.ToRow - lines, 0);

                break;
            }
            case ColumnSelectCommand.Down:
            case ColumnSelectCommand.PageDown:
            {
                var lines = command == ColumnSelectCommand.PageDown ? Math.Max(pageLines, 1) : 1;
                data.ToRow = Math.Min(data.ToRow + lines, CursorModelHelpers.LastRow(model));

                break;
            }
        }

        Apply(config, model, cursors, data);
    }

    /// <summary>Column selection with the mouse.</summary>
    public static void ColumnSelectTo(
        CursorConfig config,
        ICursorModel model,
        CursorCollection cursors,
        TextPosition to,
        int mouseVisibleColumn,
        bool extend
    )
    {
        to = CursorModelHelpers.ValidatePosition(model, to);
        var prev = CurrentData(config, model, cursors);
        var data = new ColumnSelectData
        {
            FromRow = extend ? prev.FromRow : to.Row,
            FromVisibleColumn = extend ? prev.FromVisibleColumn : mouseVisibleColumn,
            ToRow = to.Row,
            ToVisibleColumn = mouseVisibleColumn,
        };
        Apply(config, model, cursors, data);
    }
}
