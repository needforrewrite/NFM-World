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

        public GaragePaintList(Node content)
        {
            Name = "Garage color list";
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
            var name = index switch
            {
                >= 0 when index < state.EditingSlots.Count => "Garage color " + state.EditingSlots[index].Slot,
                -1 when state.EditingWheels => "Garage wheel " + (state.OriginalWheels.Value ? "Classic" : "Model"),
                UiState.GarageState.PaintPresetControl when !state.EditingWheels => "Garage paint presets",
                UiState.GarageState.SavePaintPresetControl when !state.EditingWheels => state.NamingPaintPreset.Value
                    ? "Garage paint preset name" : "Garage save paint preset",
                _ => ""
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
                Sx.Show(() => UiState.Garage.HasBodyColors, () => CustomizeTab("Body", false, actions)),
                CustomizeTab("Wheels", true, actions)
            ]
        );

    private static Node CustomizeTab(string label, bool wheels, Actions actions)
    {
        var hovered = new Signal<bool>(false);
        var active = () => UiState.Garage.EditingWheels == wheels;

        return Sx.View(
            name: () => "Garage customize tab " + label,
            style: () => Sx.Styles(
                position: Position.Relative,
                paddingLeft: 24,
                paddingRight: 24,
                height: 36,
                minWidth: 110,
                flexShrink: 0,
                alignItems: Align.Center,
                justifyContent: Justify.Center,
                backgroundColor: active() ? new Color(22, 42, 80, 220)
                    : hovered.Value ? new Color(22, 42, 80, 130) : Theme.Transparent
            ),
            onmousedown: _ => actions.CustomizeTab?.Invoke(wheels),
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
