using NFMWorld.DriverInterface;
using NFMWorld.DriverInterface.DriverInterface;
using NFMWorld.Reactor;
using NFMWorld.Reactor.Sx;
using NFMWorld.UI.Components;
using NFMWorld.UI.ViewModels;
using SignalsDotnet;

namespace NFMWorld.UI.Routes;

public static partial class GarageView
{
    private sealed class GaragePaintList : ScrollView
    {
        private Component? _revealed;

        /// <param name="fill">Takes the panel's free height instead of only what the content needs.</param>
        public GaragePaintList(Node content, string name = "Garage color list", bool fill = true)
        {
            Name = name;
            Styles = Sx.Styles(
                flexGrow: fill ? 1 : 0,
                flexShrink: 1,
                minHeight: 0,
                marginTop: 10,
                flexDirection: FlexDirection.Column,
                overflow: Overflow.Scroll,
                paddingRight: 8
            );
            AddChild(content);
        }

        protected override void RenderContent(Vector2 position, Vector2 size)
        {
            base.RenderContent(position, size);
            var state = UiState.Garage;
            var index = state.ControlCursor.Value;
            var controls = state.SectionControls.Value;
            var name = index switch
            {
                UiState.GarageState.PaintPresetControl => "Garage paint presets",
                UiState.GarageState.SavePaintPresetControl => state.NamingPaintPreset.Value
                    ? "Garage paint preset name" : "Garage save paint preset",
                _ => index < controls.Count ? "Garage cosmetic " + controls[index].Id : ""
            };
            var target = state.CustomizeTabsFocused.Value ? null : Find(this, name);

            if (ReferenceEquals(target, _revealed))
                return;
            _revealed = target;
            target?.ScrollIntoView();
        }

        private static Component? Find(Node node, string name)
        {
            if (node is Component component && component.Name == name)
                return component;

            foreach (var child in node.VisualChildren)

                if (Find(child, name) is { } found)
                    return found;

            return null;
        }
    }

    private static Node PaintPresets(Actions actions)
    {
        var state = UiState.Garage;
        bool IsActive(int index) => !state.CustomizeTabsFocused.Value && state.ControlCursor.Value == index;

        return Sx.View(
            style: () => Sx.Styles(width: 100.Percent(), flexShrink: 0, flexDirection: FlexDirection.Column, gapRow: 6),
            children:
            [
                Sx.View(
                    style: () => Sx.Styles(flexDirection: FlexDirection.Row, flexWrap: Wrap.Wrap, gapColumn: 8, gapRow: 6),
                    children:
                    [
                        Sx.View(
                            name: () => "Garage paint presets",
                            style: () => Sx.Styles(
                                flexShrink: 0,
                                backgroundColor: IsActive(UiState.GarageState.PaintPresetControl)
                                    ? Theme.MenuHighlight : Theme.Transparent
                            ),
                            onmousedown: _ =>
                            {
                                state.CustomizeTabsFocused.Value = false;
                                state.ControlCursor.Value = UiState.GarageState.PaintPresetControl;
                            },
                            children: Controls.Dropdown(
                                () => state.PaintPresets.Value.Select(preset => preset.Name).ToArray(),
                                () => state.PaintPresetIndex.Value,
                                actions.ApplyPaintPreset,
                                unselectedLabel: "Choose a paint preset",
                                width: 220,
                                name: "Garage paint preset dropdown"
                            )
                        ),
                        MenuButton.Create(
                            () => "Save preset",
                            () =>
                            {
                                state.CustomizeTabsFocused.Value = false;
                                state.ControlCursor.Value = UiState.GarageState.SavePaintPresetControl;
                                state.NamingPaintPreset.Value = true;
                            },
                            active: () => IsActive(UiState.GarageState.SavePaintPresetControl),
                            size: ButtonSize.Sm,
                            name: () => "Garage save paint preset"
                        )
                    ]
                ),
                Sx.Show(() => state.NamingPaintPreset.Value, () => PaintPresetNameField(actions))
            ]
        );
    }

    private static Node PaintPresetNameField(Actions actions)
    {
        var name = new Signal<string>("");
        var error = new Signal<string?>((string?)null);
        void Save() => error.Value = actions.SavePaintPreset(name.Value);

        void Cancel()
        {
            UiState.Garage.NamingPaintPreset.Value = false;
            FocusManager.ClearFocus();
        }

        var input = EditorControls.Field(
            () => name.Value,
            value => { name.Value = value; error.Value = null; },
            placeholder: () => "Preset name",
            onSubmit: Save,
            style: () => Sx.Styles(flexGrow: 1)
        );
        input.Name = "Garage paint preset name";
        input.Focus();

        return Sx.View(
            style: () => Sx.Styles(flexDirection: FlexDirection.Column, flexShrink: 0, gapRow: 6),
            children:
            [
                Sx.View(
                    style: () => Sx.Styles(flexDirection: FlexDirection.Row, flexWrap: Wrap.Wrap, gapColumn: 6, gapRow: 6),
                    children:
                    [
                        input,
                        MenuButton.Create(() => "Save", Save, size: ButtonSize.Sm),
                        MenuButton.Create(() => "Cancel", Cancel, size: ButtonSize.Sm)
                    ]
                ),
                Sx.Show(
                    () => error.Value is not null,
                    () => Sx.Text(
                        style: () => Sx.WrappingText(fontSize: 11, foregroundColor: Theme.Warning),
                        text: () => error.Value
                    )
                )
            ]
        );
    }

    private static Node CustomizeTabs(Actions actions)
        => Sx.View(
            style: () => Sx.Styles(
                flexDirection: FlexDirection.Row,
                flexShrink: 0,
                marginTop: 12,
                backgroundColor: new Color(7, 14, 28, 180),
                borderBottom: 1,
                borderColor: Theme.MenuBorder
            ),
            children:
            [
                .. Enum.GetValues<GarageCustomizeSection>().Select(section => CustomizeTab(section, actions))
            ]
        );

    private static Node CustomizeTab(GarageCustomizeSection section, Actions actions)
        => TabButton(
            "Garage customize tab " + section,
            section.ToString(),
            () => UiState.Garage.Section.Value == section,
            () => actions.CustomizeTab?.Invoke(section),
            fontSize: 13
        );

    private static Node TabButton(string name, string label, Func<bool> active, Action press, float fontSize = 14)
    {
        var hovered = new Signal<bool>(false);

        return Sx.View(
            name: () => name,
            style: () => Sx.Styles(
                position: Position.Relative,
                paddingLeft: 4,
                paddingRight: 4,
                height: 36,
                flexGrow: 1,
                minWidth: 0,
                flexShrink: 1,
                alignItems: Align.Center,
                justifyContent: Justify.Center,
                backgroundColor: active() ? new Color(22, 42, 80, 220)
                    : hovered.Value ? new Color(22, 42, 80, 130) : Theme.Transparent
            ),
            onmousedown: _ => press(),
            onmouseenter: _ => hovered.Value = true,
            onmouseleave: _ => hovered.Value = false,
            children:
            [
                Sx.Text(
                    style: () => Sx.TextStyles(
                        fontSize: fontSize,
                        fontFamily: FontFamily.NotoSans,
                        fontStyle: FontStyle.Bold,
                        horizontalAlignment: TextHorizontalAlignment.Center,
                        foregroundColor: active() ? RowBorderActive : Theme.MenuDim
                    ),
                    text: () => label
                ),
                Sx.View(style: () => Sx.Styles(
                        position: Position.Absolute,
                        left: 0,
                        right: 0,
                        bottom: 0,
                        height: 3,
                        pointerEvents: false,
                        backgroundColor: active() ? UiState.Garage.CustomizeTabsFocused.Value
                            ? RowBorderActive : Theme.MenuBlue : Theme.Transparent
                    )
                )
            ]
        );
    }

    private static Node CosmeticControl(GarageControl control, int index, Actions actions)
    {
        var hovered = new Signal<bool>(false);
        var active = () => !UiState.Garage.CustomizeTabsFocused.Value
                           && UiState.Garage.ControlCursor.Value == index;
        void Select() => actions.SetCosmeticCursor?.Invoke(index);

        var row = Sx.View(
            name: () => "Garage cosmetic row " + control.Id,
            style: () => Sx.Styles(
                width: 100.Percent(),
                flexShrink: 0,
                flexDirection: FlexDirection.Row,
                alignItems: Align.Center,
                gapColumn: 8,
                minHeight: control.Kind switch
                {
                    GarageControlKind.Channel => 22,
                    GarageControlKind.Slot => 40,
                    _ => 34
                },
                paddingLeft: 8,
                paddingRight: 8,
                borderRadius: 4,
                borderLeft: 2,
                borderColor: control.Selected ? RowBorderActive : Theme.MenuBorder,
                backgroundColor: active() ? Theme.MenuHighlight
                    : hovered.Value ? Theme.MenuFill : new Color(255, 255, 255, 12)
            ),
            onmousedown: _ =>
            {
                Select();
                if (control.Kind is not (GarageControlKind.Choice or GarageControlKind.Channel))
                    control.Activate?.Invoke();
            },
            onmouseenter: _ => hovered.Value = true,
            onmouseleave: _ => hovered.Value = false,
            children: CosmeticControlContent(control, actions)
        );

        return Sx.View(
            name: () => "Garage cosmetic " + control.Id,
            style: () => Sx.Styles(
                width: 100.Percent(),
                flexShrink: 0,
                flexDirection: FlexDirection.Column,
                gapRow: 4
            ),
            children:
            [
                control.Header is null ? null : ControlHeader(control),
                row
            ]
        );
    }

    private static Node ControlHeader(GarageControl control)
        => Sx.View(
            style: () => Sx.Styles(
                flexDirection: FlexDirection.Row,
                alignItems: Align.Center,
                gapColumn: 8,
                marginTop: 6,
                flexShrink: 0
            ),
            children:
            [
                control.Color is not { } color
                    ? null
                : Sx.View(
                    style: () => Sx.Styles(
                        width: 26,
                        height: 14,
                        flexShrink: 0,
                        borderRadius: 3,
                        backgroundColor: new Color((byte)color.R.Value, (byte)color.G.Value, (byte)color.B.Value)
                    )
                ),
                Sx.Text(
                    style: () => Sx.TextStyles(
                        fontSize: 13,
                        fontFamily: FontFamily.Adventure,
                        foregroundColor: MenuBlue
                    ),
                    text: () => control.Header
                )
            ]
        );

    private static Node[] CosmeticControlContent(GarageControl control, Actions actions)
    {
        Node Label(float? width = null) => Sx.Text(
            style: () => Sx.WrappingText(fontSize: 12, foregroundColor: TextBlue),
            layout: () => width is { } fixedWidth
                ? Sx.Styles(width: fixedWidth, flexShrink: 0)
                : Sx.Styles(flexGrow: 1, flexShrink: 1, minWidth: 0),
            text: () => control.Label
        );

        Node Value(string text, float width) => Sx.Text(
            style: () => Sx.WrappingText(
                fontSize: 12,
                horizontalAlignment: TextHorizontalAlignment.Center,
                foregroundColor: new Color(235, 244, 255)
            ),
            layout: () => Sx.Styles(width: width, flexShrink: 0),
            text: () => text
        );

        Node Arrow(string glyph, int delta) => Sx.View(
            name: () => $"Garage cosmetic {control.Id} {glyph}",
            style: () => Sx.Styles(
                width: 26,
                height: 26,
                flexShrink: 0,
                alignItems: Align.Center,
                justifyContent: Justify.Center,
                backgroundColor: Theme.MenuFill,
                borderRadius: 4
            ),
            onmousedown: _ => control.Adjust?.Invoke(delta),
            children:
            [
                Sx.Text(
                    style: () => Sx.TextStyles(fontSize: 16, foregroundColor: TextBlue),
                    text: () => glyph
                )
            ]
        );

        switch (control.Kind)
        {
            case GarageControlKind.Slot:

                return SlotContent(control, Label(110), actions);
            case GarageControlKind.Choice:

                return [Label(), Arrow("‹", -1), Value(control.Value, 88), Arrow("›", 1)];
            case GarageControlKind.Toggle:

                return [Label(), Value(control.Selected ? "On" : "Off", 40)];
            case GarageControlKind.Channel:

                return
                [
                    Label(66),
                    new ColorSpectrumSlider(control.Color!, control.Channel, control.SetChannel!, actions.PaintInteraction)
                    {
                        Styles = Sx.Styles(flexGrow: 1, minWidth: 0, height: 22)
                    },
                    Sx.Text(
                        style: () => Sx.TextStyles(fontSize: 10, foregroundColor: new Color(255, 255, 255, 160)),
                        layout: () => Sx.Styles(width: 32, flexShrink: 0),
                        text: () => control.Channel == 0
                            ? $"{Math.Round(control.Color!.Hue.Value * 360)}°"
                            : $"{Math.Round(control.Color!.Channel(control.Channel) * 100)}%"
                    )
                ];
            default:

                return [Label()];
        }
    }

    /// <summary>What a slot wears and its colours. Pressing a colour shows its sliders without opening the slot.</summary>
    private static Node[] SlotContent(GarageControl slot, Node label, Actions actions)
    {
        Node Swatch(HsbColorState color, int index) => Sx.View(
            name: () => $"Garage swatch {slot.Id} {index}",
            style: () => Sx.Styles(
                height: 22,
                minWidth: 14,
                flexGrow: slot.Value.Length == 0 ? 1 : 0,
                flexShrink: 0,
                borderRadius: 3,
                borderTop: 1,
                borderBottom: 1,
                borderLeft: 1,
                borderRight: 1,
                borderColor: new Color(255, 255, 255, 70),
                backgroundColor: new Color((byte)color.R.Value, (byte)color.G.Value, (byte)color.B.Value)
            ),
            onmousedown: e =>
            {
                e.StopPropagation();
                actions.SetCosmeticCursor?.Invoke(
                    UiState.Garage.SectionControls.Value.TakeWhile(control => control.Id != slot.Id).Count()
                );
            }
        );

        return
        [
            label,
            .. slot.Swatches.Select(Swatch),
            slot.Value.Length == 0
                ? null!
            : Sx.View(
                style: () => Sx.Styles(
                    flexGrow: 1,
                    flexShrink: 1,
                    width: 0,
                    minWidth: 0,
                    height: 32,
                    flexDirection: FlexDirection.Row,
                    alignItems: Align.Center,
                    gapColumn: 8,
                    paddingLeft: 8,
                    paddingRight: 8,
                    borderTop: 1,
                    borderBottom: 1,
                    borderLeft: 1,
                    borderRight: 1,
                    borderRadius: 4,
                    borderColor: Theme.MenuBorder,
                    backgroundColor: Theme.MenuFill
                ),
                children:
                    [
                        slot.Item is null
                            ? null
                        : Sx.View(
                            style: () => Sx.Styles(
                                width: 26,
                                height: 26,
                                flexShrink: 0,
                                flexDirection: FlexDirection.Column,
                                justifyContent: Justify.Center
                            ),
                            children: ItemPicture(slot.Item)
                        ),
                        Sx.Text(
                            style: () => Sx.WrappingText(
                                fontSize: 12,
                                foregroundColor: slot.Item is null ? MenuDim : slot.Item.Id == 0 ? TextBlue : TileColor(slot.Item)
                            ),
                            layout: () => Sx.Styles(flexGrow: 1, flexShrink: 1, minWidth: 0),
                            text: () => slot.Value
                        ),
                        Sx.Text(
                            style: () => Sx.TextStyles(fontSize: 16, foregroundColor: TextBlue),
                            text: () => "›"
                        )
                    ]
            )
        ];
    }

    private static Node WheelThumbnail(string id)
    {
        var ready = CarThumbnails.ReadySignal(id);

        return Sx.Show(
            () => ready.Value,
            () => new NFMWorld.DriverInterface.UI.Image
            {
                ImageData = CarThumbnails.Get(id)!,
                Styles = Sx.Styles(width: 100.Percent(), aspectRatio: 1, flexShrink: 0)
            },
            () => new LoadingSpinner
            {
                Styles = Sx.Styles(width: 100.Percent(), aspectRatio: 1, flexShrink: 0)
            }
        );
    }
}
