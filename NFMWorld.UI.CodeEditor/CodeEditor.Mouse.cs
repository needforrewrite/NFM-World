using System.Numerics;
using NFMWorld.ClayDom.Events;
using NFMWorld.DriverInterface;

namespace NFMWorld.Reactor.CodeEditing;

public sealed partial class CodeEditor
{
    private enum MouseSelectMode
    {
        Character,
        Word,
        Line,
        Column,
    }

    private sealed record MouseSelection(MouseSelectMode Mode, Selection Origin, int CursorIndex);

    private abstract record ScrollbarDrag(float GrabOffset)
    {
        public sealed record Vertical(float GrabOffset) : ScrollbarDrag(GrabOffset);

        public sealed record Horizontal(float GrabOffset) : ScrollbarDrag(GrabOffset);
    }

    private const long ClickIntervalMs = 500;
    private const float ClickDistance = 4f;

    protected override void OnMousePressed(MouseEvent @event)
    {
        IsFocused = true;

        if (@event.Button == MouseButton.Secondary)
        {
            @event.StopPropagation();
            OnEditorMouseDownExtension(@event.Position, true, @event.CtrlKey, @event.ShiftKey, @event.MetaKey);

            if (_layout is not null)
            {
                if (!HasSelection)
                {
                    var caret = PositionForPoint(@event.Position);
                    _cursors.SetSelections([Selection.Collapsed(caret)]);
                    _prevEditKind = null;
                    CursorsChanged(false);
                }

                OpenContextMenu(@event.Position);
            }

            return;
        }

        if (@event.Button != MouseButton.Primary)
            return;
        CloseContextMenu();
        var layout = _layout;

        if (layout is null)
            return;

        if (layout.Minimap is { } minimap && minimap.Bounds.Contains(@event.Position))
        {
            if (!minimap.Slider.Contains(@event.Position))
            {
                var line = MathF.Max(
                    0f,
                    MathF.Floor((@event.Position.Y - minimap.Bounds.Y + minimap.Scroll) / minimap.LineHeight)
                );
                var visible = layout.TextBounds.Height;
                _scrollTop = MathF.Max(layout.Metrics.LineHeight * line - visible / 2f, 0f);
                _minimapDrag = minimap.Slider.Height / 2f;
            }
            else
            {
                _minimapDrag = @event.Position.Y - minimap.Slider.Y;
            }

            ScrollChanged?.Invoke();

            return;
        }

        for (var i = 0; i < layout.StickyBounds.Count; i++)
        {
            var (row, bounds) = layout.StickyBounds[i];

            if (!bounds.Contains(@event.Position))
                continue;
            var line = _viewLines.FirstViewLineOfRow(row);
            _scrollTop = MathF.Max(
                layout.Zones.LineY(line, layout.Metrics.LineHeight) - layout.Metrics.LineHeight * i,
                0f
            );
            SetSelections([Selection.Collapsed(new TextPosition(row, 0))], reveal: false);
            _autoscrollRequested = false;

            return;
        }

        if (layout.VerticalScrollbar is { } vbar && vbar.Track.Contains(@event.Position))
        {
            var grab = vbar.Thumb.Contains(@event.Position)
                ? @event.Position.Y - vbar.Thumb.Y
                : vbar.Thumb.Height / 2f;
            _scrollbarDrag = new ScrollbarDrag.Vertical(grab);
            DragScrollbar(@event.Position);

            return;
        }

        if (layout.HorizontalScrollbar is { } hbar && hbar.Track.Contains(@event.Position))
        {
            var grab = hbar.Thumb.Contains(@event.Position)
                ? @event.Position.X - hbar.Thumb.X
                : hbar.Thumb.Width / 2f;
            _scrollbarDrag = new ScrollbarDrag.Horizontal(grab);
            DragScrollbar(@event.Position);

            return;
        }

        foreach (var widgetBounds in layout.WidgetBounds)
        {
            if (widgetBounds.Contains(@event.Position))
                return;
        }

        foreach (var control in layout.FoldControls)
        {
            if (!control.Bounds.Contains(@event.Position))
                continue;
            ToggleFoldAt(control.Row);

            return;
        }

        OnEditorMouseDownExtension(@event.Position, false, @event.CtrlKey, @event.ShiftKey, @event.MetaKey);
        var position = PositionForPoint(@event.Position);

        if (@event.CtrlKey)
        {
            _hookDefinitionHandled = false;
            HandleDefinitionClickAt(position, @event.Position);

            if (_hookDefinitionHandled)
                return;
        }

        var inGutter = @event.Position.X < layout.TextBounds.X;
        var now = Environment.TickCount64;
        _clickCount = now - _lastClickTimeMs <= ClickIntervalMs
                      && Vector2.Distance(_lastClickPosition, @event.Position) <= ClickDistance
            ? _clickCount + 1
            : 1;
        _lastClickTimeMs = now;
        _lastClickPosition = @event.Position;
        var mode = inGutter
            ? MouseSelectMode.Line
            : _clickCount switch
            {
                1 => MouseSelectMode.Character,
                2 => MouseSelectMode.Word,
                _ => MouseSelectMode.Line,
            };
        var config = BuildCursorConfig();
        var rope = _snapshot.Rope;
        var clicked = mode switch
        {
            MouseSelectMode.Word => Word.WordAt(config, rope, position) is { } word
                ? new Selection(word.Start, word.End)
                : Selection.Collapsed(position),
            MouseSelectMode.Line => LineSelection(position.Row),
            _ => Selection.Collapsed(position),
        };

        if (@event.ShiftKey && @event.MetaKey && !inGutter)
        {
            ColumnSelection.ColumnSelectTo(
                config,
                rope,
                _cursors,
                position,
                MouseVisibleColumn(@event.Position),
                false
            );
            _mouseSelection = new MouseSelection(MouseSelectMode.Column, Selection.Collapsed(position), 0);
            CursorsChanged(false);

            return;
        }

        var addCursor = @event.MetaKey;
        var states = _cursors.All.ToList();
        int cursorIndex;

        if (@event.ShiftKey && mode == MouseSelectMode.Character)
        {
            var anchor = states[0].Selection.Anchor;
            states = [SingleCursorState.FromSelection(new Selection(anchor, position))];
            cursorIndex = 0;
        }
        else if (addCursor)
        {
            states.Add(SingleCursorState.FromSelection(clicked));
            cursorIndex = states.Count - 1;
        }
        else
        {
            states = [SingleCursorState.FromSelection(clicked)];
            cursorIndex = 0;
        }

        var origin = states[cursorIndex].Selection;
        _mouseSelection = new MouseSelection(mode, origin, cursorIndex);
        _cursors.SetStates(states);
        _prevEditKind = null;
        _model.PushStackElement();
        CursorsChanged(false);
    }

    protected override void OnMouseReleased(MouseEvent @event)
    {
        _minimapDrag = null;
        _mouseSelection = null;
        _scrollbarDrag = null;
    }

    protected override void OnMouseDragged(MouseDragEvent @event)
    {
        if (!@event.Buttons.HasFlag(MouseButtons.Primary))
        {
            _mouseSelection = null;
            _minimapDrag = null;
            _scrollbarDrag = null;

            return;
        }

        if (_minimapDrag is { } grab)
        {
            if (_layout?.Minimap is { } minimap)
            {
                var sliderTop = @event.Position.Y - grab - minimap.Bounds.Y;
                _scrollTop = MathF.Max(sliderTop * minimap.DragRatio, 0f);
                ScrollChanged?.Invoke();
            }

            return;
        }

        if (_scrollbarDrag is not null)
        {
            DragScrollbar(@event.Position);

            return;
        }

        if (_mouseSelection is not { } drag)
            return;

        if (_layout is { } layout)
        {
            if (@event.Position.Y < layout.TextBounds.Y)
                _scrollTop = MathF.Max(_scrollTop - layout.Metrics.LineHeight, 0f);
            else if (@event.Position.Y > layout.TextBounds.Bottom)
                _scrollTop += layout.Metrics.LineHeight;
        }

        var position = PositionForPoint(@event.Position);
        var config = BuildCursorConfig();
        var rope = _snapshot.Rope;

        if (drag.Mode == MouseSelectMode.Column)
        {
            ColumnSelection.ColumnSelectTo(
                config,
                rope,
                _cursors,
                position,
                MouseVisibleColumn(@event.Position),
                true
            );
            CursorsChanged(false);

            return;
        }

        var origin = drag.Origin;
        Selection selection;

        switch (drag.Mode)
        {
            case MouseSelectMode.Word:
            {
                var word = Word.WordAt(config, rope, position);
                var start = word?.Start ?? position;
                var end = word?.End ?? position;
                if (position < origin.Start)
                    selection = new Selection(origin.End, start);
                else
                    selection = new Selection(origin.Start, end > origin.End ? end : origin.End);

                break;
            }
            case MouseSelectMode.Line:
            {
                var line = LineSelection(position.Row);
                if (position.Row < origin.Start.Row)
                    selection = new Selection(origin.End, line.Anchor);
                else
                    selection = new Selection(origin.Start, line.Head);

                break;
            }
            default:
                selection = new Selection(origin.Anchor, position);

                break;
        }

        var states = _cursors.All.ToList();
        if (drag.CursorIndex >= 0 && drag.CursorIndex < states.Count)
            states[drag.CursorIndex] = SingleCursorState.FromSelection(selection);
        _cursors.SetStates(states);
        CursorsChanged(false);
    }

    protected override void OnMouseMoved(MouseMoveEvent @event)
    {
        var layout = _layout;
        _minimapHovered = layout?.Minimap is { } minimap && minimap.Bounds.Contains(@event.Position);
        _gutterHovered = layout is not null
                         && layout.Bounds.Contains(@event.Position)
                         && @event.Position.X < layout.TextBounds.X;
        _verticalScrollbarHovered = layout?.VerticalScrollbar is { } vbar && vbar.Track.Contains(@event.Position);
        _horizontalScrollbarHovered = layout?.HorizontalScrollbar is { } hbar && hbar.Track.Contains(@event.Position);

        if (@event.Buttons == MouseButtons.None && _mouseSelection is null)
        {
            var overWidget = layout is not null && layout.WidgetBounds.Any(bounds => bounds.Contains(@event.Position));

            if (!overWidget)
            {
                var position = TextPositionUnderMouse(@event.Position);
                OnEditorMouseMoveExtension(position, @event.Position, @event.MetaKey, @event.CtrlKey, @event.ShiftKey);
            }
        }
    }

    protected override void OnMouseScrolled(MouseWheelEvent @event)
    {
        var layout = _layout;

        if (layout is null)
            return;
        var sensitivity = _options.MouseWheelScrollSensitivity;
        var deltaX = @event.Delta.X;
        var deltaY = @event.Delta.Y;

        if (@event.ShiftKey && deltaX == 0f)
        {
            deltaX = deltaY;
            deltaY = 0f;
        }

        var newLeft = Math.Clamp(_scrollLeft - deltaX * sensitivity, 0f, layout.MaxScrollLeft);
        var newTop = Math.Clamp(_scrollTop - deltaY * sensitivity, 0f, layout.MaxScrollTop);

        if (newLeft == _scrollLeft && newTop == _scrollTop)
            return;
        _scrollLeft = newLeft;
        _scrollTop = newTop;
        OnWheelScrollExtension();
        ScrollChanged?.Invoke();
        @event.StopPropagation();
    }

    private void DragScrollbar(Vector2 position)
    {
        var layout = _layout;

        if (layout is null || _scrollbarDrag is null)
            return;

        switch (_scrollbarDrag)
        {
            case ScrollbarDrag.Vertical vertical when layout.VerticalScrollbar is { } vbar:
            {
                var thumbTop = position.Y - vertical.GrabOffset - vbar.Track.Y;
                _scrollTop = Math.Clamp(MathF.Max(thumbTop * vbar.Ratio, 0f), 0f, layout.MaxScrollTop);

                break;
            }
            case ScrollbarDrag.Horizontal horizontal when layout.HorizontalScrollbar is { } hbar:
            {
                var thumbLeft = position.X - horizontal.GrabOffset - hbar.Track.X;
                _scrollLeft = Math.Clamp(MathF.Max(thumbLeft * hbar.Ratio, 0f), 0f, layout.MaxScrollLeft);

                break;
            }
        }

        ScrollChanged?.Invoke();
    }

    private TextPosition PositionForPoint(Vector2 position)
    {
        var layout = _layout;

        if (layout is null)
            return TextPosition.Zero;
        var lineHeight = layout.Metrics.LineHeight;
        var y = position.Y - layout.Bounds.Y + layout.ScrollTop;

        if (y < 0f)
            return TextPosition.Zero;
        var count = Math.Max(1, _viewLines.LineCount);

        if (y >= layout.Zones.LineY(count, lineHeight))
            return _snapshot.Rope.MaxPosition;
        var viewLine = layout.Zones.LineAt(y, lineHeight, count);
        var x = position.X - layout.TextOriginX;

        if (layout.ViewLine(viewLine) is { } line)
            return new TextPosition(line.Row, line.ColumnForX(x));
        var segment = RowSegmentFor(_viewLines, viewLine);
        var fallback = BuildLineLayout(
            _snapshot,
            segment,
            Math.Max(1, _model.Options.TabSize),
            layout.Metrics,
            _theme.Colors.Foreground,
            Array.Empty<(TextPosition Start, TextPosition End, Decoration Decoration)>(),
            false
        );

        return new TextPosition(fallback.Row, fallback.ColumnForX(x));
    }

    private TextPosition? TextPositionUnderMouse(Vector2 position)
    {
        var layout = _layout;

        if (layout is null || !layout.TextBounds.Contains(position))
            return null;
        var point = PositionForPoint(position);
        var line = layout.LineForPoint(point);

        if (line is null)
            return null;
        var x = position.X - layout.TextOriginX;

        return x <= line.Width() ? point : null;
    }

    private int MouseVisibleColumn(Vector2 position)
    {
        var layout = _layout;

        if (layout is null)
            return 0;
        var x = position.X - layout.TextOriginX;

        return (int)MathF.Max(0f, MathF.Round(x / Math.Max(layout.Metrics.EmWidth, 0.001f)));
    }

    private Selection LineSelection(int row)
    {
        var max = _snapshot.Rope.MaxPosition;
        var end = row < max.Row ? new TextPosition(row + 1, 0) : max;

        return new Selection(new TextPosition(row, 0), end);
    }

    private void OpenContextMenu(Vector2 position) => _contextMenu.ShowAt(this, position);
}
