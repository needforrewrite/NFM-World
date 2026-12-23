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

        public GaragePaintList(Node content, string name = "Garage color list")
        {
            Name = name;
            Styles = Sx.Styles(
                flexGrow: 1,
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
            var index = state.ActiveColorSlot.Value;
            var control = index - state.ControlOffset;
            var body = state.Section.Value == GarageCustomizeSection.Body;
            var name = index switch
            {
                >= 0 when index < state.EditingSlots.Count => "Garage color " + state.EditingSlots[index].Slot,
                >= 0 when index == state.EditingSlots.Count && state.EditingWheels && index > 0
                    => "Garage reset colors",
                -1 when state.EditingWheels => "Garage wheel " + (state.OriginalWheels.Value ? "Classic" : "Model"),
                UiState.GarageState.PaintPresetControl when body => "Garage paint presets",
                UiState.GarageState.SavePaintPresetControl when body => state.NamingPaintPreset.Value
                    ? "Garage paint preset name" : "Garage save paint preset",
                _ => control >= 0 && control < state.SectionControls.Value.Count
                    ? "Garage cosmetic " + state.SectionControls.Value[control].Id
                    : ""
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
        bool IsActive(int index) => !state.CustomizeTabsFocused.Value && state.ActiveColorSlot.Value == index;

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
                                state.ActiveColorSlot.Value = UiState.GarageState.PaintPresetControl;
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
                                state.ActiveColorSlot.Value = UiState.GarageState.SavePaintPresetControl;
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
                Sx.For(
                    each: () => UiState.Garage.Sections,
                    row: (section, _) => CustomizeTab(section, actions)
                )
            ]
        );

    private static Node CustomizeTab(GarageCustomizeSection section, Actions actions)
        => TabButton(
            "Garage customize tab " + section,
            section.ToString(),
            () => UiState.Garage.Section.Value == section,
            () => actions.CustomizeTab?.Invoke(section)
        );

    private static Node InventoryPage(Actions actions)
    {
        var state = UiState.Garage;

        Node Note(Func<string> text, Color color) => Sx.Text(
            style: () => Sx.WrappingText(fontSize: 11, foregroundColor: color),
            layout: () => Sx.Styles(width: 100.Percent(), flexShrink: 0, marginTop: 6),
            text: text
        );

        Node ShopHeader() => Sx.View(
            name: () => "Garage shop header",
            style: () => Sx.Styles(width: 100.Percent(), flexShrink: 0, flexDirection: FlexDirection.Column, gapRow: 4),
            children:
            [
                Sx.Text(
                    style: () => Sx.TextStyles(fontSize: 18, fontFamily: FontFamily.Adventure, foregroundColor: MenuBlue),
                    text: () => $"MADNESS POINTS: {state.MadnessPoints.Value}"
                ),
                Note(() => "Duplicate drops turn into points.", MenuDim),
                Note(
                    () => state.SupporterCode.Value.Length == 0 ? ""
                        : (state.Supporter.Value ? "Thank you for supporting! " : "")
                          + "Donate on Ko-fi with this code in your message to unlock donator items: "
                          + state.SupporterCode.Value,
                    TextBlue
                )
            ]
        );

        return Sx.View(
            name: () => "Garage inventory",
            style: () => Sx.Styles(width: 100.Percent(), height: 100.Percent(), flexDirection: FlexDirection.Column),
            children:
            [
                PageHeader("INVENTORY", "Wear what you own.", () => actions.Navigate(GaragePage.Home)),
                Sx.View(
                    style: () => Sx.Styles(
                        flexDirection: FlexDirection.Row,
                        flexShrink: 0,
                        marginTop: 12,
                        backgroundColor: new Color(7, 14, 28, 180),
                        borderBottom: 1,
                        borderColor: Theme.MenuBorder
                    ),
                    children: Enum.GetValues<GarageInventoryTab>()
                        .Select(tab => TabButton(
                                "Garage inventory tab " + tab,
                                tab.ToString(),
                                () => state.InventoryTab.Value == tab,
                                () => actions.InventoryTab?.Invoke(tab)
                            )
                        )
                        .ToArray()
                ),
                Sx.Text(
                    style: () => Sx.TextStyles(
                        fontSize: 18,
                        fontFamily: FontFamily.Adventure,
                        fontStyle: FontStyle.Bold,
                        foregroundColor: TextBlue
                    ),
                    layout: () => Sx.Styles(marginTop: 12, flexShrink: 0),
                    text: () => state.CurrentCar.Value?.Name ?? "No car selected"
                ),
                new GaragePaintList(
                    Sx.View(
                        style: () => Sx.Styles(
                            width: 100.Percent(),
                            flexShrink: 0,
                            flexDirection: FlexDirection.Column,
                            gapRow: 10
                        ),
                        children:
                        [
                            Sx.Show(() => state.InventoryTab.Value == GarageInventoryTab.Shop, ShopHeader),
                            Sx.For(
                                each: () => state.SectionControls.Value,
                                row: (control, index) => CosmeticControl(control, index, actions)
                            ),
                            Sx.Show(
                                () => state.InventoryStatus.Value.Length > 0,
                                () => Note(() => state.InventoryStatus.Value, Theme.Warning)
                            ),
                            Note(
                                () => "Only what you own is listed. More is locked: it drops from online races, "
                                      + "or comes from achievements, events, the shop and supporting the game.",
                                Theme.TextFaint
                            )
                        ]
                    ),
                    "Garage inventory list"
                ),
                Hint("Tab tabs · ↑ ↓ select · ← → adjust · Enter activate · Esc back")
            ]
        );
    }

    private static Node TabButton(string name, string label, Func<bool> active, Action press)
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
                        fontSize: 14,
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
                           && UiState.Garage.ActiveColorSlot.Value == UiState.Garage.ControlOffset + index;
        void Select() => actions.SetCosmeticCursor?.Invoke(UiState.Garage.ControlOffset + index);

        var row = Sx.View(
            name: () => "Garage cosmetic row " + control.Id,
            style: () => Sx.Styles(
                width: 100.Percent(),
                flexShrink: 0,
                flexDirection: FlexDirection.Row,
                alignItems: Align.Center,
                gapColumn: 8,
                minHeight: control.Kind == GarageControlKind.Channel ? 22 : 34,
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
                row,
                control.Detail.Length == 0 && control.Swatches.Length == 0 ? null : ControlDetail(control)
            ]
        );
    }

    private static Node ControlDetail(GarageControl control)
        => Sx.View(
            style: () => Sx.Styles(
                width: 100.Percent(),
                flexShrink: 0,
                flexDirection: FlexDirection.Row,
                alignItems: Align.Center,
                gapColumn: 4,
                paddingLeft: 10
            ),
            children:
            [
                .. control.Swatches.Select(packed => Sx.View(
                        style: () => Sx.Styles(
                            width: 14,
                            height: 10,
                            flexShrink: 0,
                            borderRadius: 2,
                            backgroundColor: new Color(
                                (byte)(packed >> 16),
                                (byte)(packed >> 8),
                                (byte)packed
                            )
                        )
                    )
                ),
                Sx.Text(
                    style: () => Sx.WrappingText(fontSize: 10, foregroundColor: MenuDim),
                    layout: () => Sx.Styles(flexGrow: 1, flexShrink: 1, minWidth: 0),
                    text: () => control.Detail
                )
            ]
        );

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

        Node Value(string text) => Sx.Text(
            style: () => Sx.WrappingText(
                fontSize: 12,
                horizontalAlignment: TextHorizontalAlignment.Center,
                foregroundColor: new Color(235, 244, 255)
            ),
            layout: () => Sx.Styles(width: 150, flexShrink: 0),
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
            case GarageControlKind.Choice:

                return [Label(), Arrow("‹", -1), Value(control.Value), Arrow("›", 1)];
            case GarageControlKind.Toggle:

                return [Label(), Value(control.Selected ? "On" : "Off")];
            case GarageControlKind.Channel:

                return
                [
                    Label(66),
                    new ColorSpectrumSlider(control.Color!, control.Channel, control.SetChannel!, actions.PaintInteraction)
                    {
                        Styles = Sx.Styles(flexGrow: 1, minWidth: 0, height: 22)
                    }
                ];
            case GarageControlKind.Item:

                return
                [
                    Sx.View(
                        style: () => Sx.Styles(width: 44, flexShrink: 0, flexDirection: FlexDirection.Column),
                        children: control.Thumbnail is { } asset
                            ? WheelThumbnail(CarThumbnails.WheelAssetKey(asset))
                            : null
                    ),
                    Label(),
                    Sx.Text(
                        style: () => Sx.TextStyles(fontSize: 10, foregroundColor: MenuDim),
                        layout: () => Sx.Styles(flexShrink: 0),
                        text: () => control.Value
                    )
                ];
            default:

                return [Label()];
        }
    }

    private static Node WheelChoices(Actions actions)
        => Sx.View(
            style: () => Sx.Styles(
                width: 100.Percent(),
                flexDirection: FlexDirection.Row,
                gapColumn: 10,
                flexShrink: 0
            ),
            children:
            [
                Sx.Show(
                    when: () => UiState.Garage.HasCustomWheels.Value,
                    then: () => WheelChoice("Model", false, actions)
                ),
                WheelChoice("Classic", true, actions)
            ]
        );

    private static Node WheelChoice(string label, bool original, Actions actions)
    {
        var hovered = new Signal<bool>(false);
        var selected = () => UiState.Garage.OriginalWheels.Value == original;
        var key = () => CarThumbnails.WheelKey(UiState.Garage.CurrentCar.Value?.FileName ?? "", original);

        return Sx.View(
            name: () => "Garage wheel " + label,
            style: () => Sx.Styles(
                width: 108,
                flexShrink: 0,
                flexDirection: FlexDirection.Column,
                paddingTop: 6,
                paddingBottom: 6,
                paddingLeft: 6,
                paddingRight: 6,
                gapRow: 4,
                borderTop: 1,
                borderBottom: 1,
                borderLeft: 1,
                borderRight: 1,
                borderColor: selected() ? RowBorderActive : Theme.MenuBorder,
                backgroundColor: selected() || hovered.Value ? Theme.MenuHighlight : Theme.MenuFill
            ),
            onmousedown: _ => actions.WheelStyle?.Invoke(original),
            onmouseenter: _ => hovered.Value = true,
            onmouseleave: _ => hovered.Value = false,
            children:
            [
                Sx.For<string>(() => [key()], (id, _) => WheelThumbnail(id)),
                Sx.Text(
                    style: () => Sx.TextStyles(
                        fontSize: 11,
                        horizontalAlignment: TextHorizontalAlignment.Center,
                        foregroundColor: Theme.MenuTextBlue
                    ),
                    layout: () => Sx.Styles(width: 100.Percent()),
                    text: () => label
                )
            ]
        );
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
