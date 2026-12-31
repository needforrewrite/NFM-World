using NFMWorld.DriverInterface;
using NFMWorld.DriverInterface.DriverInterface;
using NFMWorld.Reactor;
using NFMWorld.Reactor.Sx;
using NFMWorld.UI.Components;
using NFMWorld.UI.ViewModels;

namespace NFMWorld.UI.Routes;

public static partial class GarageView
{
    private const int QuickSidebarWidth = 220;
    private static bool _compactPreview;

    public static Node BuildQuickSelect(
        Actions actions,
        string confirmLabel = "Race",
        bool thumbnailPreview = false,
        bool customizable = true
    )
        => Sx.Show(
            when: () => UiState.Garage.Page.Value is GaragePage.Colors or GaragePage.Inventory,
            then: () => Build(actions, thumbnailPreview),
            otherwise: () => QuickSelectPanels(actions, confirmLabel, thumbnailPreview, customizable)
        );

    private static Node QuickSelectPanels(Actions actions, string confirmLabel, bool thumbnailPreview, bool customizable)
    {
        var customizeHint = customizable ? "  ·  C customize  ·  I items" : "";
        _compactPreview = true;
        var sidebar = Sx.View(
            name: () => "Quick car details",
            style: () => Sx.Styles(
                position: Position.Absolute,
                left: 0,
                top: 0,
                bottom: 0,
                width: QuickSidebarWidth,
                paddingTop: 16,
                paddingBottom: 16,
                paddingLeft: 14,
                paddingRight: 14,
                flexDirection: FlexDirection.Column,
                gapRow: 8,
                backgroundColor: Theme.MenuPanel,
                borderRight: 3,
                borderColor: Theme.MenuBorder
            ),
            children:
            [
                SignUi.Heading(() => customizable ? "CHOOSE YOUR CAR" : "CHOOSE A CAR", 19),
                SelectedCarHeading(QuickSidebarWidth - 28),
                Sx.View(
                    style: () => Sx.Styles(
                        height: 28,
                        flexShrink: 0,
                        flexDirection: FlexDirection.Column
                    ),
                    children: PaintSwatches()
                ),
                StatsPanel(),
                Button.Create(
                    () => confirmLabel,
                    actions.Confirm,
                    ButtonVariant.Primary,
                    fullWidth: true,
                    textStyle: () => Sx.TextStyles(fontSize: 22),
                    name: () => "Quick car confirm"
                ),
                !customizable ? null : Button.Create(
                    () => "Customize",
                    () => actions.Navigate(GaragePage.Colors),
                    size: ButtonSize.Sm,
                    fullWidth: true
                ),
                !customizable ? null : Button.Create(
                    () => "Inventory",
                    () => actions.Navigate(GaragePage.Inventory),
                    size: ButtonSize.Sm,
                    fullWidth: true,
                    name: () => "Quick car inventory"
                ),
                Button.Create(() => "Back", actions.Back, size: ButtonSize.Sm, fullWidth: true)
            ]
        );
        var strip = new ScrollView
        {
            Name = "Quick car strip",
            Styles = Sx.Styles(
                flexGrow: 1,
                minHeight: 0,
                overflow: Overflow.Scroll,
                flexDirection: FlexDirection.Row,
                paddingBottom: 10
            )
        };
        strip.AddChild(
            Sx.View(
                style: () => Sx.Styles(flexDirection: FlexDirection.Row, flexShrink: 0, gapColumn: 10),
                children: Sx.For(
                    each: () => VisibleCollections()
                        .SelectMany(collection => collection.Cars).ToArray(),
                    row: (car, _) =>
                    {
                        var tile = new QuickCarTile(car.FileName)
                    {
                        Styles = Sx.Styles(width: 154, flexShrink: 0, flexDirection: FlexDirection.Column)
                    };
                        tile.AddChild(CarCard(car, car.Collection, actions, fillWidth: true));

                        return tile;
                    }
                )
            )
        );
        bool HasCategoryChoice() => UiState.Garage.Categories.Value.Count > 1;
        var dock = Sx.View(
            name: () => "Quick car picker",
            style: () => Sx.Styles(
                position: Position.Absolute,
                left: QuickSidebarWidth,
                right: 0,
                bottom: 0,
                height: 210,
                paddingTop: 10,
                paddingBottom: 10,
                paddingLeft: 12,
                paddingRight: 12,
                gapRow: 8,
                flexDirection: FlexDirection.Column,
                backgroundColor: Theme.MenuPanel,
                borderTop: 3,
                borderColor: Theme.MenuBorder
            ),
            children:
            [
                Sx.View(
                    style: () => Sx.Styles(
                        flexDirection: FlexDirection.Row,
                        alignItems: Align.Center,
                        justifyContent: Justify.FlexEnd,
                        gapColumn: 10,
                        flexShrink: 0
                    ),
                    children:
                [
                    Sx.Text(
                        style: () => SignUi.Hint,
                        layout: () => Sx.Styles(flexGrow: 1, minWidth: 0),
                        text: () => HasCategoryChoice()
                            ? $"← → car  ·  ↑ ↓ category  ·  Enter {confirmLabel.ToLowerInvariant()}{customizeHint}  ·  Esc back"
                            : $"← → car  ·  Enter {confirmLabel.ToLowerInvariant()}{customizeHint}  ·  Esc back"
                    ),
                    Sx.Show(HasCategoryChoice, () => QuickCategoryPicker(actions)),
                    BrowseArchiveButton(actions),
                    SearchBox(actions, releaseFocus: true, compact: true)
                ]
                ),
                strip,
                StatusLine()
            ]
        );
        MenuPanelNode = sidebar;
        DetailPanelNode = dock;

        return Sx.View(
            name: () => "Quick car select",
            style: () => Sx.Styles(width: 100.Percent(), height: 100.Percent()),
            children: [
                Sx.Show(() => thumbnailPreview, () => ThumbnailPreview(() => QuickSidebarWidth, 210)),
                sidebar, dock]
        );
    }

    private static View QuickCategoryPicker(Actions actions)
    {
        var picker = (View)Controls.Dropdown(
            options: () => UiState.Garage.Categories.Value,
            value: () => UiState.Garage.Categories.Value.ToList().IndexOf(UiState.Garage.Category.Value),
            onSelect: index =>
            {
                actions.CategorySelected(UiState.Garage.Categories.Value[index]);
                FocusManager.ClearFocus();
            },
            width: 190
        );
        picker.Name = "Quick car category";

        return picker;
    }

    private static Node ThumbnailPreview(Func<float> left, float bottom = 0)
        => Sx.View(
            name: () => "Garage thumbnail preview",
            style: () => Sx.Styles(
                position: Position.Absolute,
                left: left(),
                right: 0,
                top: 0,
                bottom: bottom,
                alignItems: Align.Center,
                justifyContent: Justify.Center,
                pointerEvents: false
            ),
            children: [Sx.View(
                style: () => Sx.Styles(width: 70.Percent()),
                children: [
                    Sx.For(
                        () => UiState.Garage.CurrentCar.Value is { } car ? new[] { car.FileName } : [],
                        (identity, _) => CarThumbnail(ThumbnailKey(identity))
                    )
                ]
            )]
        );

    private sealed class QuickCarTile(string identity) : View
    {
        private bool _selected;

        protected override bool OnPostLayout()
        {
            var selected = UiState.Garage.CurrentCar.Value?.FileName == identity;
            if (selected && !_selected)
                ScrollIntoView();
            _selected = selected;

            return base.OnPostLayout();
        }
    }
}
