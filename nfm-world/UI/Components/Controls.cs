using NFMWorld.DriverInterface.DriverInterface;
using NFMWorld.Reactor;
using System.Numerics;
using static NFMWorld.DriverInterface.DriverInterface.TheGraphics;
using NFMWorld.DriverInterface;
using NFMWorld.Reactor.Sx;
using MouseEvent = NFMWorld.ClayDom.Events.MouseEvent;
using MouseDragEvent = NFMWorld.ClayDom.Events.MouseDragEvent;
using SignalsDotnet;

namespace NFMWorld.UI.Components;

/// <summary>
/// Shared checkbox, slider, dropdown and text-field components.
/// </summary>
public static class Controls
{
    private sealed class DropdownView(Action dismiss) : View
    {
        public void Dismiss() => dismiss();
    }

    private sealed class DropdownListView : View
    {
        private readonly float _rowHeight;
        private readonly IReadOnlyList<string> _options;
        private readonly Func<int> _selected;
        private readonly DropdownOptionView[] _rows;
        private int _lastSelected = -1;

        public DropdownListView(
            IReadOnlyList<string> options,
            Func<int> selected,
            Action<int> onSelect,
            float maxHeight,
            float rowHeight,
            bool compact
        )
        {
            _rowHeight = rowHeight;
            _options = options;
            _selected = selected;
            Styles = Sx.Styles(flexDirection: FlexDirection.Column, maxHeight: maxHeight, overflow: Overflow.Scroll);
            var content = new View
            {
                Styles = Sx.Styles(position: Position.Relative, height: options.Count * rowHeight, flexShrink: 0)
            };
            // Keep the full scroll extent while recycling only the visible rows and a buffer.
            _rows = new DropdownOptionView[Math.Min(options.Count, (int)Math.Ceiling(maxHeight / rowHeight) + 2)];

            for (var i = 0; i < _rows.Length; i++)
            {
                var row = new DropdownOptionView(onSelect, rowHeight, compact);
                row.SetOption(i, options[i], i == selected());
                _rows[i] = row;
                content.AddChild(row);
            }

            AddChild(content);
        }

        protected override bool OnPostLayout()
        {
            var changed = base.OnPostLayout();
            var selected = _selected();

            if (_lastSelected != selected)
            {
                var top = selected * _rowHeight * Math.Max(G.Scale, 0.01f);
                var bottom = top + _rowHeight * Math.Max(G.Scale, 0.01f);
                var previous = ScrollTop;
                if (top < ScrollTop)
                    ScrollTop = top;
                else if (bottom > ScrollTop + LayoutPaddingSize.Y)
                    ScrollTop = bottom - LayoutPaddingSize.Y;
                changed |= previous != ScrollTop;
                if (top >= ScrollTop - 0.5f && bottom <= ScrollTop + LayoutPaddingSize.Y + 0.5f)
                    _lastSelected = selected;
            }

            var first = Math.Clamp(
                (int)(ScrollTop / (_rowHeight * Math.Max(G.Scale, 0.01f))) - 1,
                0,
                Math.Max(0, _options.Count - _rows.Length)
            );

            for (var i = 0; i < _rows.Length; i++)
            {
                var index = first + i;
                changed |= _rows[i].SetOption(index, _options[index], index == selected);
            }

            return changed;
        }

        private sealed class DropdownOptionView : View
        {
            private readonly Text _text = new();
            private readonly float _rowHeight, _fontSize;
            private readonly UiTheme _theme = UiTheme.Current;
            private int _index = -1;
            private bool _selected;
            private bool _hovered;

            public DropdownOptionView(Action<int> onSelect, float rowHeight, bool compact)
            {
                _rowHeight = rowHeight;
                _fontSize = compact ? 11 : 13;
                Styles = Sx.Styles(
                    position: Position.Absolute,
                    left: 0,
                    right: 0,
                    height: rowHeight,
                    overflow: Overflow.Hidden,
                    paddingTop: compact ? 3 : 7,
                    paddingBottom: compact ? 3 : 7,
                    paddingLeft: compact ? 6 : 12,
                    paddingRight: compact ? 6 : 12
                );
                MousePressed = e =>
                {
                    e.StopPropagation();
                    onSelect(_index);
                };
                MouseEntered = _ =>
                {
                    _hovered = true;
                    UpdateColors();
                };
                MouseLeft = _ =>
                {
                    _hovered = false;
                    UpdateColors();
                };
                AddChild(_text);
            }

            public bool SetOption(int index, string option, bool selected)
            {
                if (_index == index && _selected == selected)
                    return false;

                if (_index != index)
                {
                    _hovered = false;
                    var style = Styles;
                    style.Top = index * _rowHeight;
                    Styles = style;
                    // Named after its option so a harness (and the debugger) can address the row.
                    Name = option;
                    _text.TextContent = option;
                }

                _index = index;
                _selected = selected;
                UpdateColors();

                return true;
            }

            private void UpdateColors()
            {
                var (background, text) = _theme.DropdownOption(_selected, _hovered);
                Styles = Styles with { BackgroundColor = background };
                _text.TextStyles = Sx.TextStyles(fontSize: _fontSize, foregroundColor: text);
            }
        }
    }

    public static void DismissDropdowns(View root, Vector2 position)
    {
        var hit = FocusManager.HitTestChain(root, position);

        void Visit(Node node)
        {
            if (node is DropdownView dropdown)
            {
                var inside = hit.Any(target =>
                    {
                        for (Node? current = target; current != null; current = current.VisualParent)

                            if (ReferenceEquals(current, dropdown))
                                return true;

                        return false;
                    }
                );
                if (!inside)
                    dropdown.Dismiss();
            }

            foreach (var child in node.VisualChildren)
                Visit(child);
        }

        Visit(root);
    }

    // ── Checkbox ──────────────────────────────────────────────────────

    public static Node Checkbox(
        Func<bool> checkedValue,
        Action onToggle,
        Func<string?>? label = null,
        Func<bool>? highlighted = null
    )
    {
        var theme = UiTheme.Current;

        return Sx.Pressable(
            onToggle,
            _ => Sx.Styles(flexDirection: FlexDirection.Row, alignItems: Align.Center, gap: 8),
            state => label is null && highlighted is null && theme.Switch is { } makeSwitch ? makeSwitch(state) : new object?[]
            {
                Sx.View(
                    style: () => Sx.Styles(
                        width: 16,
                        height: 16,
                        flexShrink: 0,
                        alignItems: Align.Center,
                        justifyContent: Justify.Center
                    ).Over(theme.Checkbox(state, highlighted?.Invoke() ?? state.Focused)),
                    children: Sx.Show(
                        when: checkedValue,
                        then: () => Sx.Text(style: () => theme.CheckMark, text: () => "✓")
                    )
                ),
                label is null ? null : Sx.Text(style: () => theme.CheckboxLabel(state), text: label)
            },
            selected: checkedValue,
            routing: PressRouting.Bubble,
            handleKey: key =>
            {
                if (key is not (Key.Left or Key.Right))
                    return false;
                if (key == Key.Right != checkedValue())
                    onToggle();

                return true;
            }
        );
    }

    // ── Slider ────────────────────────────────────────────────────────

    /// <summary>
    /// A horizontal 0..1 track. The drag handler maps the pointer's X across the track's
    /// laid-out width, which is why it reads the node's own layout rather than its own.
    /// </summary>
    public static Node Slider(
        Func<double> value,
        Action<double> onValue,
        double min,
        double max,
        double step,
        bool compact = false,
        string? name = null,
        Action<bool>? interactionChanged = null
    )
        => Slider(value, onValue, min, () => max, step, compact, name, interactionChanged);

    public static Node Slider(
        Func<double> value,
        Action<double> onValue,
        double min,
        Func<double> max,
        double step,
        bool compact = false,
        string? name = null,
        Action<bool>? interactionChanged = null
    )
    {
        var theme = UiTheme.Current;
        var bar = theme.SliderMeter is not null;
        var thumbWidth = bar || compact ? 10f : 14f;
        var thumbHeight = bar ? 20f : compact ? 10f : 14f;
        var trackHeight = bar ? 14f : compact ? 3f : 4f;
        var rowHeight = bar ? 22f : compact ? 16f : 20f;
        View? row = null;
        var state = new Interaction();

        double Progress()
        {
            var upper = Math.Max(min, max());

            return upper <= min ? 0 : Math.Clamp((value() - min) / (upper - min), 0, 1);
        }

        // Measured on every read rather than cached: the first layout has no width yet, and
        // the width changes with the window.
        float TrackWidth() => row is null ? 0f : Math.Max(0f, row.LayoutPaddingSize.X - thumbWidth);

        void SetFromPointer(MouseEvent e)
        {
            if (row is null)
                return;

            // Always re-read: the node is laid out before any press can reach it, but its
            // width changes with the window.
            var width = TrackWidth();

            if (width <= 0)
                return;

            var local = (e.Position.X - row.LayoutPaddingPosition.X - (thumbWidth / 2)) / width;
            var upper = Math.Max(min, max());
            var raw = min + (Math.Clamp(local, 0, 1) * (upper - min));
            var stepped = min + (Math.Round((raw - min) / step) * step);
            onValue(Math.Clamp(stepped, min, upper));
        }

        void SetFromDrag(MouseDragEvent e)
        {
            if (!e.Buttons.HasFlag(MouseButtons.Primary))
            {
                interactionChanged?.Invoke(false);

                return;
            }

            SetFromPointer(
                new MouseEvent(
                    e.Position,
                    NFMWorld.DriverInterface.MouseButton.Primary,
                    e.Buttons,
                    e.CtrlKey,
                    e.MetaKey,
                    e.ShiftKey,
                    System.Numerics.Vector2.Zero
                )
            );
        }

        // The track owns both the fill and the handle, and is inset by half a thumb on each
        // side. Percentages on absolutely positioned children resolve against the parent's
        // padding box, so putting them here makes 0%..100% mean exactly the usable range -
        // the same range the pointer math below maps onto.
        var meter = theme.SliderMeter?.Invoke(() => (float)Progress());
        if (meter is not null)
            meter.Styles = Sx.Styles(position: Position.Absolute, inset: 0);
        var fill = meter
                   ?? Sx.View(
                       style: () => theme.SliderFill.Over(
                           Sx.Styles(
                               position: Position.Absolute,
                               left: 0,
                               top: 0,
                               width: ((float)(Progress() * 100)).Percent(),
                               height: 100.Percent()
                           )
                       )
                   );

        var thumb = Sx.View(
            style: () => Sx.Styles(
                position: Position.Absolute,
                left: ((float)(Progress() * 100)).Percent(),
                marginLeft: -thumbWidth / 2,
                top: (trackHeight - thumbHeight) / 2f,
                width: thumbWidth,
                height: thumbHeight,
                borderRadius: thumbWidth / 2,
                zIndex: 1
            ).Over(theme.SliderThumb(state))
        );

        var track = Sx.View(
            style: () => Sx.Styles(
                position: Position.Absolute,
                top: (rowHeight - trackHeight) / 2f,
                height: trackHeight,
                left: thumbWidth / 2,
                right: thumbWidth / 2,
                borderRadius: trackHeight / 2f,
                overflow: Overflow.Hidden
            ).Over(theme.SliderTrack),
            children: new object?[] { fill, thumb }
            );

        row = Sx.View(
            name: name is null ? null : () => name,
            style: () => Sx.Styles(
                flexGrow: 1,
                height: rowHeight,
                minWidth: compact ? 50 : 160,
                position: Position.Relative,
                marginLeft: compact ? 2 : 8,
                marginRight: compact ? 2 : 8
            ).Over(theme.SliderRow(state)),
            onmousedown: e =>
            {
                interactionChanged?.Invoke(true);
                SetFromPointer(e);
            },
            onmousedrag: SetFromDrag,
            onmount: interactionChanged is null ? null : view => view.MouseReleased = _ => interactionChanged(false),
            children: new object?[] { track }
            );

        // The row is positioned, so it is the containing block for the track and thumb.
        return KeyboardNavigation.Bind(
            row,
            key =>
            {
                if (key is Key.Enter or Key.Space)
                    return true;
                if (key is not (Key.Left or Key.Right or Key.Home or Key.End))
                    return false;
                var upper = Math.Max(min, max());
                var next = key == Key.Home ? min
                    : key == Key.End ? upper
                    : Math.Round((value() + (key == Key.Left ? -step : step)) / step) * step;
                interactionChanged?.Invoke(false);
                onValue(Math.Clamp(next, min, upper));

                return true;
            },
            state.SetFocused
        );
    }

    // ── Dropdown ──────────────────────────────────────────────────────

    /// <summary>
    /// A value list that opens within its ancestors' visible scroll region.
    /// </summary>
    public static Node Dropdown(
        Func<IReadOnlyList<string>> options,
        Func<int> value,
        Action<int> onSelect,
        string unselectedLabel = "",
        float width = 240,
        bool compact = false,
        string? name = null,
        bool compactOptions = false,
        string? searchPlaceholder = null
    )
    {
        var rowHeight = compactOptions ? 22f : 32f;
        var open = new Signal<bool>(false);
        var opensAbove = new Signal<bool>(false);
        var popupHeight = new Signal<float>(200);
        var theme = UiTheme.Current;
        var state = new Interaction(selected: () => open.Value);
        var cursor = new Signal<int>(0);
        IReadOnlyList<string> openOptions = [];
        View? root = null;

        Node? popup = null;

        void Toggle()
        {
            if (open.Value)
            {
                open.Value = false;

                return;
            }

            if (root == null)
                return;

            openOptions = options().ToArray();
            cursor.Value = Math.Clamp(value(), 0, Math.Max(0, openOptions.Count - 1));

            var clip = root.ScissorRect;
            var position = root.LayoutBorderPosition;
            var size = root.LayoutBorderSize;
            var scale = Math.Max(G.Scale, 0.01f);
            var above = Math.Max(0, (position.Y - clip.Y) / scale - 4);
            var below = Math.Max(0, (clip.Y + clip.Height - position.Y - size.Y) / scale - 4);
            var desired = Math.Min(200, openOptions.Count * rowHeight + 2 + (searchPlaceholder == null ? 0 : 30));
            opensAbove.Value = below < desired && above > below;
            popupHeight.Value = Math.Min(200, opensAbove.Value ? above : below);
            open.Value = true;
        }

        Node SearchList()
        {
            var query = new Signal<string>("");
            var fieldState = new Interaction();
            var items = openOptions;
            int[]? matches = null;

            void Select(int index)
            {
                if (index >= 0 && index < (matches?.Length ?? items.Count))
                {
                    onSelect(matches == null ? index : matches[index]);
                    open.Value = false;
                    root?.Focus();
                }
            }

            var field = Sx.TextInput(
                style: () => Sx.Styles(height: 30, flexShrink: 0, padding: (4, 6)).Over(theme.TextField(fieldState)),
                text: () => query.Value,
                onchange: text => query.Value = text,
                placeholder: () => searchPlaceholder,
                onsubmit: _ => Select(cursor.Value)
            );
            KeyboardNavigation.Bind(field, _ => false, fieldState.SetFocused);
            field.KeyPressed = e =>
            {
                if (e.KeyCode == Key.Escape)
                {
                    open.Value = false;
                    root?.Focus();
                }

                if (e.KeyCode is Key.Up or Key.Down)
                    cursor.Value = Math.Clamp(
                        cursor.Value + (e.KeyCode == Key.Up ? -1 : 1),
                        0,
                        Math.Max(0, (matches?.Length ?? items.Count) - 1)
                    );
            };
            field.Focus();

            return Sx.View(
                style: () => Sx.Styles(flexDirection: FlexDirection.Column, maxHeight: popupHeight.Value - 2),
                children: [
                    field,
                    Sx.For(
                        each: () => new[] { query.Value.Trim() },
                        row: (filter, _) =>
                        {
                            matches = filter.Length == 0 ? null : Enumerable.Range(0, items.Count)
                                .Where(i => items[i].Contains(filter, StringComparison.OrdinalIgnoreCase)).ToArray();
                            cursor.Value = matches == null ? Math.Max(0, value()) : 0;

                            if (matches is { Length: 0 })
                                return Sx.Text(style: () => theme.DropdownText(state), text: () => "No matches");

                            return new DropdownListView(
                                matches == null ? items : matches.Select(i => items[i]).ToArray(),
                                () => cursor.Value,
                                Select,
                                Math.Max(0, popupHeight.Value - 32),
                                rowHeight,
                                compactOptions
                            );
                        }
                    )
                ]
            );
        }

        popup = Sx.Show(
            when: () => open.Value,
            then: () => Sx.View(
                style: () => Sx.Styles(
                    position: Position.Absolute,
                    top: opensAbove.Value ? MeasurementMarginPosition.Undefined : 100.Percent(),
                    bottom: opensAbove.Value ? 100.Percent() : MeasurementMarginPosition.Undefined,
                    left: 0,
                    width: 100.Percent(),
                    maxHeight: popupHeight.Value,
                    flexDirection: FlexDirection.Column,
                    overflow: Overflow.Hidden,
                    zIndex: 1000
                ).Over(theme.DropdownPopup),
                // The popup can extend outside its modal card; a click here belongs to
                // the dropdown, not to the backdrop underneath it.
                onmousedown: e => e.StopPropagation(),
                children: searchPlaceholder != null ? SearchList() : new DropdownListView(
                    openOptions,
                    () => cursor.Value,
                    index =>
                    {
                        onSelect(index);
                        open.Value = false;
                    },
                    Math.Max(0, popupHeight.Value - 2),
                    rowHeight,
                    compactOptions
                )
            )
        );

        root = new DropdownView(() => open.Value = false)
        {
            Name = name,
            Styles = Sx.Styles(
                position: Position.Relative,
                flexDirection: FlexDirection.Column,
                // A dropdown in a bounded column shrinks to nothing without this, and its
                // popup would then anchor to a zero-height box.
                flexShrink: 0,
                width: width,
                maxWidth: 100.Percent()
            )
        };
        root.AddChild(
            Sx.View(
                style: () => Sx.Styles(
                    width: 100.Percent(),
                    padding: compact ? (2, 6) : (8, 12),
                    flexDirection: FlexDirection.Row,
                    alignItems: Align.Center,
                    justifyContent: Justify.SpaceBetween,
                    gap: 8
                ).Over(theme.Dropdown(state)),
                onmousedown: _ => Toggle(),
                onmount: state.Track,
                children:
                [
                    Sx.Text(
                        style: () => Sx.TextStyles(fontSize: compact ? 10 : 13).Over(theme.DropdownText(state)),
                        text: () => SelectedLabel(options(), value(), unselectedLabel)
                    ),
                    Sx.Text(
                        style: () => Sx.TextStyles(fontSize: compact ? 9 : 12).Over(theme.DropdownArrow),
                        text: () => "▾"
                    )
                ]
            )
        );
        root.AddChild(popup);

        return KeyboardNavigation.Bind(
            root,
            key =>
            {
                if (key == Key.Escape && open.Value)
                {
                    open.Value = false;

                    return true;
                }

                if (key is Key.Enter or Key.Space)
                {
                    if (!open.Value)
                        Toggle();
                    else
                    {
                        if (cursor.Value >= 0 && cursor.Value < openOptions.Count)
                            onSelect(cursor.Value);
                        open.Value = false;
                    }

                    return true;
                }

                if (open.Value && key is (Key.Up or Key.Down or Key.Left or Key.Right or Key.Home or Key.End))
                {
                    cursor.Value = key == Key.Home ? 0
                        : key == Key.End ? Math.Max(0, openOptions.Count - 1)
                        : Math.Clamp(cursor.Value + (key is Key.Up or Key.Left ? -1 : 1), 0, Math.Max(0, openOptions.Count - 1));

                    return true;
                }

                if (!open.Value && key is (Key.Left or Key.Right))
                {
                    var count = options().Count;
                    if (count > 0)
                        onSelect(Math.Clamp(value() + (key == Key.Left ? -1 : 1), 0, count - 1));

                    return true;
                }

                return false;
            },
            value =>
            {
                state.SetFocused(value);
                if (!value && searchPlaceholder == null)
                    open.Value = false;
            }
        );
    }

    private static string SelectedLabel(IReadOnlyList<string> options, int value, string unselectedLabel)
        => value >= 0 && value < options.Count ? options[value] : unselectedLabel;

    // ── Text field ────────────────────────────────────────────────────

    public static Node TextField(
        Func<string> value,
        Action<string> onChange,
        Func<string?>? placeholder = null
    )
    {
        var theme = UiTheme.Current;
        var state = new Interaction();
        var node = Sx.TextInput(
            style: () => Sx.Styles(padding: (6, 10), minWidth: 180).Over(theme.TextField(state)),
            text: value,
            onchange: onChange,
            placeholder: placeholder
        );

        return KeyboardNavigation.Bind(node, _ => false, state.SetFocused);
    }
}
