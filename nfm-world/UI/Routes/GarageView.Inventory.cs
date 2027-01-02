using NFMWorld.DriverInterface;
using NFMWorld.DriverInterface.DriverInterface;
using NFMWorld.Reactor;
using NFMWorld.Reactor.Sx;
using NFMWorld.UI.Components;
using NFMWorld.UI.ViewModels;
using NFMWorldLibrary;
using NFMWorldLibrary.Cosmetics;
using SignalsDotnet;

namespace NFMWorld.UI.Routes;

public static partial class GarageView
{
    private static readonly Signal<Vector2> ItemTip = new(Vector2.Zero);
    private static View? _inspectionBar;
    internal static int InventoryColumns => UiState.Garage.BrowsingItems ? 10
        : UiState.Garage.Page.Value == GaragePage.Inventory ? 1 : 4;

    private const int ItemTileWidth = 93;
    private const int ItemTileGap = 10;
    private const int InventoryPanelLeft = PanelInset + MenuWidth + 12;
    private const int InventoryPanelWidth = 320;

    internal static Color RarityColor(CosmeticItem item)
    {
        if (item.Tier is { Color: var rgb })
            return new Color((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);

        return item.Rarity switch
        {
            ItemRarity.Common => new Color(158, 170, 190),
            ItemRarity.Uncommon => new Color(86, 204, 112),
            ItemRarity.Rare => new Color(184, 104, 255),
            _ => new Color(255, 178, 46)
        };
    }

    private const string ItemSources =
        "Items drop from online races and the NFM 1 campaign, and come from achievements, events, the shop and supporting the game.";

    private static Color TileColor(CosmeticItem item)
        => item.Id == 0 ? new Color(96, 112, 140) : RarityColor(item);

    private static string KindName(CosmeticKind kind) => kind switch
    {
        CosmeticKind.Coat => "paint type",
        CosmeticKind.ThreeStopGradient => "three-colour gradient",
        CosmeticKind.OutlineColor => "outline colour",
        CosmeticKind.OutlineGradient => "outline gradient",
        CosmeticKind.Stonecold => "outline style",
        CosmeticKind.SkidMarks => "skid marks",
        CosmeticKind.DustColor => "dust colour",
        CosmeticKind.Wasted => "wreck effect",
        CosmeticKind.Wheel => "wheels",
        _ => kind.ToString().ToLowerInvariant()
    };

    private static string Describe(CosmeticItem item)
    {
        var rarity = item.Id == 0 ? "Free" : item.Tier?.Name
                                             ?? (item.Rarity == ItemRarity.UltraRare ? "Ultra rare" : item.Rarity.ToString());

        return $"{rarity} {KindName(item.Kind)}{(item.Dyeable ? "  ·  choose your own colours" : "")}";
    }

    private static GarageControl[] Tiles()
        => [.. UiState.Garage.SectionControls.Value.Where(c => c.Kind == GarageControlKind.Tile)];

    private static string ItemDescription(CosmeticItem item) => item.Kind switch
    {
        CosmeticKind.Skin => BackendGameSparker.GetCar(item.Value.Split('|', 2)[0]).Rad is { } car
                             && !string.IsNullOrWhiteSpace(car.Stats.Name)
            ? $"Alternate body for {car.Stats.Name}."
            : "Alternate car body.",
        CosmeticKind.Coat => $"Applies a {item.Value} finish to the painted panels.",
        CosmeticKind.Pattern => $"Adds a {item.Value} pattern over the base paint.",
        CosmeticKind.ThreeStopGradient => "Blends three colours across the body.",
        CosmeticKind.OutlineColor => "Recolours the lines around the body panels.",
        CosmeticKind.OutlineGradient => "Blends colours along the car’s outlines.",
        CosmeticKind.Stonecold => "Applies the Stonecold outline style.",
        CosmeticKind.Trail => "Leaves a coloured trail behind the car.",
        CosmeticKind.SkidMarks => "Leaves coloured tyre marks when you skid.",
        CosmeticKind.DustColor => "Changes the dust kicked up by the tyres.",
        CosmeticKind.Wasted => "Plays when the car is wrecked.",
        CosmeticKind.Wheel => "Replaces the car’s original wheels.",
        _ => ""
    };

    private static Node ItemContextMenu(Actions actions)
    {
        var state = UiState.Garage;
        var position = state.ItemMenuPosition;
        var scale = Math.Max(G.Scale, 0.01f);
        var hot = new Signal<bool>(false);

        return Sx.View(
            name: () => "Inventory context menu",
            style: () => Sx.Styles(position: Position.Absolute, inset: 0),
            onmousedown: e =>
            {
                e.ConsumeGesture();
                state.ItemMenu.Value = null;
            },
            children: Sx.View(
                style: () => SignUi.PanelStyle.Over(
                    Sx.Styles(
                        position: Position.Absolute,
                        width: 160,
                        height: 40,
                        left: Math.Clamp(position.X, 0, Math.Max(0, G.Viewport.X / scale - 160)),
                        top: Math.Clamp(position.Y, 0, Math.Max(0, G.Viewport.Y / scale - 40)),
                        paddingLeft: 14,
                        alignItems: Align.Center,
                        backgroundColor: hot.Value ? SignPalette.Hot : SignPalette.Panel
                    )
                ),
                onmouseenter: _ => hot.Value = true,
                onmouseleave: _ => hot.Value = false,
                onmousedown: e =>
                {
                    e.ConsumeGesture();
                    var tile = state.ItemMenu.Value;
                    state.ItemMenu.Value = null;
                    if (e.Button == MouseButton.Primary && tile != null)
                        actions.Inspect?.Invoke(tile);
                },
                children: Sx.Text(
                    style: () => Sx.TextStyles(fontSize: 14, foregroundColor: Color.White),
                    text: () => "Inspect"
                )
            )
        );
    }

    private static Node InspectionView(Actions actions)
    {
        var state = UiState.Garage;
        var item = state.Inspection.Value!.Item!;
        Node Step(string label, int delta) => Sx.Show(
            () => state.InspectionCars.Value.Count > 1,
            () => MenuButton.Create(() => label, () => actions.CycleInspection?.Invoke(delta))
        );

        _inspectionBar = Sx.View(
            style: () => SignUi.PanelStyle.Over(
                Sx.Styles(
                    position: Position.Absolute,
                    bottom: PanelInset,
                    padding: 14,
                    gapColumn: 14,
                    alignItems: Align.Center,
                    maxWidth: 95.Percent()
                )
            ),
            children: [
                Step("Previous", -1),
                Sx.Show(
                    () => state.InspectionCars.Value.Count > 1,
                    () => Controls.Dropdown(
                        () => state.InspectionCars.Value,
                        () => state.InspectionIndex.Value,
                        index => actions.SelectInspectionCar?.Invoke(index),
                        name: "Inspection car",
                        compactOptions: true
                    ),
                    () => Sx.Text(
                        style: () => Sx.WrappingText(fontSize: 15, foregroundColor: TextBlue),
                        text: () => state.InspectionCars.Value.FirstOrDefault() ?? ""
                    )
                ),
                Step("Next", 1),
                MenuButton.Create(() => "Close", () => actions.CloseInspection?.Invoke())
            ]
        );

        return Sx.View(
            name: () => "Inspect inventory item",
            style: () => Sx.Styles(
                position: Position.Absolute,
                inset: 0,
                flexDirection: FlexDirection.Column,
                alignItems: Align.Center,
                paddingTop: PanelInset
            ),
            children: [
                Sx.View(
                    style: () => Sx.Styles(position: Position.Absolute, inset: 0),
                    onmount: view => view.MouseScrolled = e =>
                    {
                        state.InspectionZoom.Value = Math.Clamp(
                            state.InspectionZoom.Value * MathF.Pow(1.1f, e.Delta.Y / 120f),
                            0.7f,
                            1.8f
                        );
                        e.StopPropagation();
                    }
                ),
                Sx.View(
                    style: () => SignUi.PanelStyle.Over(
                        Sx.Styles(
                            width: 480,
                            flexDirection: FlexDirection.Column,
                            padding: (12, 24),
                            gapRow: 4,
                            alignItems: Align.Center,
                            maxWidth: 90.Percent(),
                            borderBottom: 4,
                            borderColor: TileColor(item),
                            pointerEvents: false
                        )
                    ),
                    children: [
                        SignUi.Title(() => item.Name, 32),
                        Sx.Text(
                            style: () => Sx.WrappingText(fontSize: 13, foregroundColor: TileColor(item)),
                            text: () => Describe(item)
                        ),
                        Sx.Text(
                            style: () => Sx.WrappingText(fontSize: 12, foregroundColor: TextBlue),
                            text: () => ItemDescription(item)
                        )
                    ]
                ),
                Sx.Text(
                    style: () => SignUi.Caption(12),
                    layout: () => Sx.Styles(position: Position.Absolute, bottom: PanelInset + 76, pointerEvents: false),
                    text: () => state.InspectionCar.Value.Length > 0 ? state.InspectionCar.Value
                        : "Drag to orbit   ·   Scroll to zoom   ·   Esc to close"
                ),
                _inspectionBar
            ]
        );
    }

    private static GarageControl[] Options()
        => [.. UiState.Garage.SectionControls.Value.Skip(UiState.Garage.MainControlCount)];

    private static GarageControl[] Slots() => UiState.Garage.Page.Value == GaragePage.Colors
                                              && UiState.Garage.OpenSlot.Value.Length == 0
        ? [.. UiState.Garage.SectionControls.Value.Take(UiState.Garage.MainControlCount)]
        : [];

    /// <summary>The highlighted item, and when customizing the colours and options of what is worn.</summary>
    private static View InventoryPanel(Actions actions, Signal<GarageControl?> hovered)
    {
        var state = UiState.Garage;
        string? lastTile = null;

        // Adjusting an option keeps the tile it was reached from on show.
        GarageControl? Shown()
        {
            if (Array.Find(Slots(), slot => slot is { Kind: GarageControlKind.Slot, Selected: true }) is { } selected)
                return selected;
            var tiles = Tiles();

            if (hovered.Value is { } tile && tiles.Contains(tile))
                return tile;
            var index = state.ControlCursor.Value;

            if (state.CustomizeTabsFocused.Value || index < 0)
                return null;
            if (index >= tiles.Length)
                return Array.Find(tiles, candidate => candidate.Id == lastTile);
            lastTile = tiles[index].Id;

            return tiles[index];
        }

        string Details(GarageControl tile)
        {
            if (tile.Kind == GarageControlKind.Slot)
                return tile.Item is null
                    ? tile.Hint
                    : $"{tile.Item.Name}\n{Describe(tile.Item)}{(tile.Hint.Length > 0 ? "\n" + tile.Hint : "")}";
            var kind = Describe(tile.Item!);

            if (state.BrowsingItems)
            {
                var price = state.InventoryTab.Value == GarageInventoryTab.Shop ? $"   ·   {tile.Value}" : "";

                return $"{kind}{price}\n{ItemDescription(tile.Item!)}";
            }

            return tile.Hint.Length > 0 ? $"{kind}\n{char.ToUpperInvariant(tile.Hint[0])}{tile.Hint[1..]}" : kind;
        }

        return Sx.View(
            name: () => "Garage inventory panel",
            style: () => SignUi.PanelStyle.Over(
                Sx.Styles(
                    position: Position.Absolute,
                    left: state.BrowsingItems ? ItemTip.Value.X : InventoryPanelLeft,
                    top: state.BrowsingItems ? ItemTip.Value.Y : PanelInset,
                    width: InventoryPanelWidth,
                    maxHeight: 90.Percent(),
                    pointerEvents: !state.BrowsingItems,
                    display: state.ShowsItemPanel
                                                                 && (!state.BrowsingItems
                                                                     || state.ItemMenu.Value == null
                                                                     && state.Inspection.Value == null
                                                                     && hovered.Value != null
                                                                     && Tiles().Contains(hovered.Value)) ? Display.Flex : Display
                                                                         .None,
                    flexDirection: FlexDirection.Column,
                    padding: state.BrowsingItems ? 8 : 16
                )
            ),
            children:
            [
                Sx.Text(
                    style: () => Sx.WrappingText(
                        fontSize: 15,
                        fontStyle: FontStyle.Bold,
                        foregroundColor: Shown() is not { } tile ? MenuDim
                            : tile.Item is null ? TextBlue : TileColor(tile.Item)
                    ),
                    layout: () => Sx.Styles(width: 100.Percent(), flexShrink: 0),
                    text: () => Shown() is not { } tile ? "No item selected" : tile.Kind == GarageControlKind.Slot ? tile
                        .Title : tile.Label
                ),
                Sx.Text(
                    style: () => Sx.WrappingText(fontSize: 11, foregroundColor: MenuDim),
                    // Two lines at least, so hovering over tiles does not move the options.
                    layout: () => Sx.Styles(width: 100.Percent(), flexShrink: 0, marginTop: 4, minHeight: 32),
                    text: () => Shown() is { } tile ? Details(tile) : "Click an item to see it here."
                ),
                Sx.Show(
                    () => !state.BrowsingItems && Options().Length > 0,
                    () => new GaragePaintList(
                        Sx.View(
                            style: () => Sx.Styles(
                                width: 100.Percent(),
                                flexShrink: 0,
                                flexDirection: FlexDirection.Column,
                                gapRow: 6
                            ),
                            children: Sx.For(
                                each: Options,
                                row: (control, index) => CosmeticControl(
                                    control,
                                    state.MainControlCount + index,
                                    actions
                                )
                            )
                        ),
                        "Garage inventory options",
                        fill: false
                    )
                )
            ]
        );
    }

    private static Node InventoryPage(Actions actions, Signal<GarageControl?> hovered)
    {
        var state = UiState.Garage;
        var listing = state.ListingItems;
        var achievements = state.InventoryTab.Value == GarageInventoryTab.Achievements;
        var (title, subtitle, hint) = state.InventoryTab.Value switch
        {
            GarageInventoryTab.Shop => ("SHOP", "Spend your Madness Points.", "Right-click for options · Space to inspect · Double-click or Enter to buy · Tab changes category · Esc back"),
            GarageInventoryTab.Achievements => ("ACHIEVEMENTS", "Goals to reach, and the items they give.", "Arrows move · Esc back"),
            _ => ("INVENTORY", "Every item you own.", "Tab category · Arrows move · Double-click or Enter customize · Esc back")
        };

        return Sx.View(
            name: () => "Garage inventory",
            style: () => Sx.Styles(width: 100.Percent(), height: 100.Percent(), flexDirection: FlexDirection.Column),
            children:
            [
                state.InventoryTab.Value == GarageInventoryTab.Shop
                    ? Sx.View(
                        style: () => Sx.Styles(
                            justifyContent: Justify.SpaceBetween,
                            alignItems: Align.Center,
                            flexWrap: Wrap.Wrap,
                            flexShrink: 0,
                            gap: 8
                        ),
                        children: [
                            PageHeader(title, subtitle, () => actions.Navigate(GaragePage.Home)),
                            ShopHeader(actions)
                        ]
                    )
                : PageHeader(title, subtitle, () => actions.Navigate(GaragePage.Home)),
                !state.BrowsingItems ? null : Sx.View(
                    style: () => Sx.Styles(
                        flexDirection: FlexDirection.Row,
                        flexShrink: 0,
                        marginTop: 12,
                        gap: 4
                    ),
                    children: Enum.GetValues<GarageInventoryTab>()
                        .Where(tab => tab <= GarageInventoryTab.Wheels)
                        .Select(tab => TabButton(
                                "Garage inventory tab " + tab,
                                tab.ToString(),
                                () => state.ItemCategory == tab,
                                () => actions.InventoryTab?.Invoke(tab),
                                fontSize: 14
                            )
                        )
                        .ToArray()
                ),
                Sx.View(
                    style: () => Sx.Styles(
                        width: 100.Percent(),
                        marginTop: 12,
                        flexShrink: 0,
                        alignItems: Align.Center,
                        justifyContent: Justify.SpaceBetween
                    ),
                    children:
                    [
                        Sx.Text(
                            style: () => Signs.Label(20, outline: 1.5f),
                            text: () => listing ? $"{Tiles().Length} collected"
                                : achievements ? $"{Tiles().Count(t => t.Selected)} / {Tiles().Length} unlocked"
                                : $"{Tiles().Length} items"
                        ),
                        Sx.Text(
                            style: () => Sx.TextStyles(fontSize: 12, foregroundColor: MenuDim),
                            text: () => $"{state.MadnessPoints.Value} Madness Points"
                        )
                    ]
                ),
                StatusNote(),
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
                            achievements ? AchievementList() : ItemGrid(hovered, actions),
                            Sx.Show(
                                () => Tiles().Length == 0 && state.InventoryStatus.Value.Length == 0,
                                () => InventoryNote(
                                    () => achievements ? "Sign in to see your achievements." : "Nothing here yet.",
                                    Theme.TextFaint
                                )
                            )
                        ]
                    ),
                    "Garage inventory list"
                ),
                Hint(
                    listing ? "Right-click for options   ·   Space to inspect   ·   Double-click or Enter to customize   ·   Tab changes category   ·   Esc back" : hint
                )
            ]
        );
    }

    private static Node AchievementList() => Sx.View(
        style: () => Sx.Styles(flexDirection: FlexDirection.Column, flexShrink: 0),
        children: Sx.For(
            each: Tiles,
            row: (tile, index) =>
            {
                var item = tile.Item!;
                var path = $"data/images/achievements/{item.Id}.png";
                var image = TheVFS.VFS.FileExists(path) ? Hud.HudImages.TryLoad(path) : null;
                var state = UiState.Garage;
                var status = tile.Selected
                ? tile.UnlockedAt is { } date ? $"Unlocked {date.ToLocalTime():MMM d, yyyy, h:mm tt}" : "Unlocked"
                : tile.Value.Length > 0 ? tile.Value : "Locked";

                return Sx.View(
                    style: () => Sx.Styles(flexDirection: FlexDirection.Column, flexShrink: 0),
                    children: [
                        Sx.Show(
                            () => index == 0 || state.SectionControls.Value.ElementAtOrDefault(index - 1)?.Selected
                                  != tile
                                .Selected,
                            () => Sx.Text(
                                style: () => Signs.Label(16, MenuBlue),
                                text: () => $"{(tile.Selected ? "Unlocked" : "Locked")} achievements ({Tiles().Count(t => t.Selected == tile.Selected)})"
                            )
                        ),
                        Sx.View(
                            name: () => "Garage cosmetic " + tile.Id,
                            style: () => Sx.Styles(
                                padding: (9, 12),
                                gap: 14,
                                alignItems: Align.Center,
                                flexShrink: 0,
                                borderBottom: 1,
                                borderColor: new Color(54, 77, 114),
                                backgroundColor: state.ControlCursor.Value == index ? new Color(36, 67, 117) : new Color(
                                    13,
                                    30,
                                    60
                                )
                            ),
                            onmousedown: e =>
                            {
                                if (e.Button == MouseButton.Primary)
                                    state.ControlCursor.Value = index;
                            },
                            children: [
                                Sx.View(
                                    style: () => Sx.Styles(
                                        width: 50,
                                        height: 50,
                                        flexShrink: 0,
                                        alignItems: Align.Center,
                                        justifyContent: Justify.Center,
                                        backgroundColor: new Color(29, 49, 82),
                                        border: 1,
                                        borderColor: tile.Selected ? MenuBlue : MenuDim,
                                        opacity: tile.Selected ? 1 : 0.6f
                                    ),
                                    children: image is null
                                        ? Sx.Text(
                                            style: () => Signs.Label(25, MenuBlue),
                                            text: () => tile.Label.FirstOrDefault().ToString()
                                        )
                                    : new NFMWorld.DriverInterface.UI.Image
                                    {
                                        ImageData = image, Styles = Sx.Styles(width: 100.Percent(), height: 100.Percent())
                                    }
                                ),
                                Sx.View(
                                    style: () => Sx.Styles(
                                        flexGrow: 1,
                                        flexShrink: 1,
                                        minWidth: 0,
                                        flexDirection: FlexDirection.Column,
                                        gap: 2
                                    ),
                                    children: [
                                        Sx.Text(
                                            style: () => Sx.WrappingText(
                                                fontSize: 15,
                                                fontStyle: FontStyle.Bold,
                                                foregroundColor: Color.White
                                            ),
                                            text: () => tile.Label
                                        ),
                                        Sx.Text(
                                            style: () => Sx.WrappingText(fontSize: 12, foregroundColor: TextBlue),
                                            text: () => tile.Hint
                                        ),
                                        Sx.Text(
                                            style: () => Sx.WrappingText(fontSize: 11, foregroundColor: TileColor(item)),
                                            text: () => $"Reward: {item.Name} · {Describe(item)}"
                                        )
                                    ]
                                ),
                                Sx.View(
                                    style: () => Sx.Styles(
                                        width: 200,
                                        flexShrink: 0,
                                        flexDirection: FlexDirection.Column,
                                        alignItems: Align.FlexEnd,
                                        gap: 4
                                    ),
                                    children: [
                                        Sx.Text(
                                            style: () => Sx.TextStyles(
                                                fontSize: 12,
                                                foregroundColor: tile.Selected ? TextBlue : MenuDim
                                            ),
                                            text: () => status
                                        ),
                                        tile.Value.Length > 0 ? SignUi.Meter(() => tile.Progress, height: 8) : null
                                    ]
                                )
                            ]
                        )
                    ]
                );
            }
        )
    );

    private static Node ItemGrid(Signal<GarageControl?> hovered, Actions actions) => Sx.View(
        name: () => "Garage inventory grid",
        style: () => Sx.Styles(
            width: 100.Percent(),
            flexShrink: 0,
            flexDirection: FlexDirection.Row,
            flexWrap: Wrap.Wrap,
            gapColumn: UiState.Garage.BrowsingItems ? 0 : ItemTileGap,
            gapRow: ItemTileGap
        ),
        children: Sx.For(
            each: Tiles,
            row: (tile, index) => UiState.Garage.BrowsingItems
                ? Sx.View(
                    style: () => Sx.Styles(
                        width: (100f / InventoryColumns).Percent(),
                        flexShrink: 0,
                        padding: (0, 5),
                        flexDirection: FlexDirection.Column
                    ),
                    children: ItemTile(tile, index, hovered, actions)
                )
            : ItemTile(tile, index, hovered, actions)
        )
    );

    private static Node StatusNote() => Sx.Show(
        () => UiState.Garage.InventoryStatus.Value.Length > 0,
        () => InventoryNote(() => UiState.Garage.InventoryStatus.Value, Theme.Warning)
    );

    private static Node InventoryNote(Func<string> text, Color color) => Sx.Text(
        style: () => Sx.WrappingText(fontSize: 11, foregroundColor: color),
        layout: () => Sx.Styles(width: 100.Percent(), flexShrink: 0, marginTop: 6),
        text: text
    );

    private static Node ShopHeader(Actions actions)
    {
        var state = UiState.Garage;

        return Sx.For(
            each: Options,
            row: (control, index) => Sx.View(
                name: () => "Garage shop header",
                style: () => Sx.Styles(flexDirection: FlexDirection.Column, alignItems: Align.FlexEnd, gapRow: 4),
                children: [
                    Sx.View(
                        style: () => Sx.Styles(alignItems: Align.Center, gapColumn: 10),
                        children: [
                            Sx.Text(
                                style: () => Sx.TextStyles(fontSize: 13, fontStyle: FontStyle.Bold, foregroundColor: TextBlue),
                                text: () => state.SupporterCode.Value
                            ),
                            Button.Create(
                                () => state.SupporterCodeCopied.Value ? "CODE COPIED" : control.Label,
                                () =>
                                {
                                    actions.SetCosmeticCursor?.Invoke(state.MainControlCount + index);
                                    control.Activate?.Invoke();
                                },
                                active: () => !state.CustomizeTabsFocused.Value
                                              && state.ControlCursor.Value == state.MainControlCount + index,
                                size: ButtonSize.Sm,
                                style: () => Sx.Styles(minWidth: 158),
                                name: () => "Garage cosmetic row " + control.Id
                            )
                        ]
                    ),
                    Sx.Text(
                        style: () => Sx.WrappingText(fontSize: 11, foregroundColor: MenuDim),
                        text: () => (state.Supporter.Value ? "Thanks for supporting! " : "")
                                    + "Include this code in your Ko-fi message to unlock donator items."
                    )
                ]
            )
        );
    }

    private static Node ItemTile(GarageControl tile, int index, Signal<GarageControl?> shown, Actions actions)
    {
        var item = tile.Item!;
        var rarity = TileColor(item);
        var hovered = new Signal<bool>(false);
        var active = () => hovered.Value
                           || !UiState.Garage.CustomizeTabsFocused.Value
                           && UiState.Garage.ControlCursor.Value
                           == index;

        // The rarity tints an otherwise dark tile.
        Color Tint(float amount) => new(
            (byte)(14 + (rarity.R - 14) * amount),
            (byte)(26 + (rarity.G - 26) * amount),
            (byte)(52 + (rarity.B - 52) * amount),
            (byte)225
        );

        var browsing = UiState.Garage.BrowsingItems;
        var outside = browsing || UiState.Garage.Page.Value == GaragePage.Colors;
        var parts = tile.Label.Split('|', 2, StringSplitOptions.TrimEntries);
        var split = parts.Length == 2 && parts[0].Length > 0 && parts[1].Length > 0;

        Node Caption(string text, Color color, bool bold = false) => Sx.Text(
            style: () => Sx.WrappingText(
                fontSize: bold ? 11 : 10,
                fontStyle: bold ? FontStyle.Bold : FontStyle.Plain,
                horizontalAlignment: TextHorizontalAlignment.Left,
                foregroundColor: color
            ),
            layout: () => Sx.Styles(width: 100.Percent(), flexShrink: 0),
            text: () => text
        );

        return Sx.View(
            name: () => "Garage cosmetic " + tile.Id,
            style: () => Sx.Styles(
                width: browsing ? 100.Percent() : ItemTileWidth,
                flexShrink: 0,
                flexDirection: FlexDirection.Column,
                gapRow: 2,
                opacity: tile.Locked || tile.Progress < 1 ? 0.7f : 1
            ),
            children: [
                Frame(),
                outside ? Caption(split ? parts[0] : tile.Label, Color.White, true) : null,
                outside && split ? Caption(parts[1], TextBlue) : null,
                outside && tile.Value.Length > 0 ? Caption(tile.Value, MenuBlue, true) : null
            ],
            onmousedown: e =>
            {
                if (e.Button == MouseButton.Secondary && browsing)
                {
                    e.ConsumeGesture();
                    shown.Value = null;
                    hovered.Value = false;
                    UiState.Garage.ItemMenuPosition = e.Position / Math.Max(G.Scale, 0.01f);
                    UiState.Garage.ItemMenu.Value = tile;
                }
                else if (e.Button == MouseButton.Primary)
                    actions.ClickTile?.Invoke(index);
            },
            onmouseenter: e =>
            {
                if (browsing)
                {
                    var scale = Math.Max(G.Scale, 0.01f);
                    var point = e.Position / scale;
                    var x = point.X + 18;
                    if (x + InventoryPanelWidth > G.Viewport.X / scale)
                        x = point.X - InventoryPanelWidth - 18;
                    ItemTip.Value = new Vector2(Math.Max(0, x), Math.Clamp(point.Y, 0, Math.Max(0, G.Viewport.Y / scale - 130)));
                }

                hovered.Value = true;
                shown.Value = tile;
            },
            onmouseleave: _ =>
            {
                hovered.Value = false;
                if (ReferenceEquals(shown.Value, tile))
                    shown.Value = null;
            }
        );

        Node Frame() => Sx.View(
            style: () => Sx.Styles(
                position: Position.Relative,
                width: 100.Percent(),
                flexShrink: 0,
                flexDirection: FlexDirection.Column,
                gapRow: 4,
                paddingTop: 5,
                paddingBottom: 9,
                paddingLeft: 5,
                paddingRight: 5,
                overflow: Overflow.Hidden,
                border: 2,
                borderColor: active() ? Color.White : tile.Selected ? SignPalette.SelectedTop : new Color(
                    rarity.R,
                    rarity.G,
                    rarity.B,
                    (byte)110
                ),
                backgroundColor: tile.Selected ? SignPalette.Hot : Tint(active() ? 0.3f : 0.14f)
            ),
            children:
            [
                Sx.View(
                    style: () => Sx.Styles(
                        width: 100.Percent(),
                        aspectRatio: 1,
                        flexShrink: 0,
                        flexDirection: FlexDirection.Column,
                        justifyContent: Justify.Center
                    ),
                    children: ItemPicture(item)
                ),
                outside ? null : Sx.Text(
                    style: () => Sx.WrappingText(
                        fontSize: 11,
                        horizontalAlignment: TextHorizontalAlignment.Center,
                        foregroundColor: tile.Selected ? new Color(255, 255, 255) : TextBlue
                    ),
                    layout: () => Sx.Styles(width: 100.Percent(), flexShrink: 0),
                    text: () => tile.Label
                ),
                outside || tile.Value.Length == 0
                    ? null
                : Sx.Text(
                    style: () => Sx.WrappingText(
                        fontSize: 11,
                        fontStyle: FontStyle.Bold,
                        horizontalAlignment: TextHorizontalAlignment.Center,
                        foregroundColor: MenuBlue
                    ),
                    layout: () => Sx.Styles(width: 100.Percent(), flexShrink: 0),
                    text: () => tile.Value
                ),
                Sx.View(
                    style: () => Sx.Styles(
                        position: Position.Absolute,
                        left: 0,
                        right: 0,
                        bottom: 0,
                        height: 4,
                        backgroundColor: new Color(7, 14, 28, 200),
                        pointerEvents: false
                    ),
                    children: Sx.View(
                        style: () => Sx.Styles(
                            width: (tile.Progress * 100).Percent(),
                            height: 100.Percent(),
                            backgroundColor: rarity
                        )
                    )
                ),
                !tile.New
                    ? null
                : Sx.View(
                    name: () => "Garage new " + tile.Id,
                    style: () => Sx.Styles(
                        position: Position.Absolute,
                        top: 4,
                        left: 4,
                        paddingLeft: 5,
                        paddingRight: 5,
                        backgroundColor: Theme.Warning,
                        pointerEvents: false
                    ),
                    children: Sx.Text(
                        style: () => Sx.TextStyles(
                            fontSize: 10,
                            fontStyle: FontStyle.Bold,
                            foregroundColor: new Color(20, 34, 66)
                        ),
                        text: () => "NEW"
                    )
                ),
                !tile.Selected
                    ? null
                : Sx.View(
                    name: () => "Garage worn " + tile.Id,
                    style: () => Sx.Styles(
                        position: Position.Absolute,
                        top: 4,
                        right: 4,
                        width: 18,
                        height: 18,
                        alignItems: Align.Center,
                        justifyContent: Justify.Center,
                        backgroundColor: SignPalette.SelectedTop,
                        pointerEvents: false
                    ),
                    children: Sx.Text(
                        style: () => Sx.TextStyles(
                            fontSize: 12,
                            fontStyle: FontStyle.Bold,
                            foregroundColor: new Color(20, 34, 66)
                        ),
                        text: () => "✓"
                    )
                )
            ]
        );
    }

    internal static Node ItemPicture(CosmeticItem item)
    {
        switch (item.Kind)
        {
            case CosmeticKind.Trail or CosmeticKind.SkidMarks or CosmeticKind.DustColor or CosmeticKind.Wasted:

                return new CosmeticIcon(item)
                {
                    Styles = Sx.Styles(width: 100.Percent(), aspectRatio: 1, flexShrink: 0)
                };
            case CosmeticKind.Wheel:

                return WheelThumbnail(CarThumbnails.WheelAssetKey(item.Value));
        }

        var key = CarThumbnails.ItemKey(item);
        var ready = CarThumbnails.ReadySignal(key);

        return Sx.Show(
            () => ready.Value,
            () => new NFMWorld.DriverInterface.UI.Image
            {
                ImageData = CarThumbnails.Get(key)!,
                Styles = Sx.Styles(
                    width: 100.Percent(),
                    aspectRatio: item.Kind == CosmeticKind.Skin ? 2 : 1,
                    flexShrink: 0
                )
            },
            () => new ItemSpinner(item, key)
            {
                Styles = Sx.Styles(width: 100.Percent(), aspectRatio: 1, flexShrink: 0)
            }
        );
    }

    private sealed class ItemSpinner(CosmeticItem item, string key) : LoadingSpinner
    {
        protected override void RenderContent(Vector2 position, Vector2 size)
        {
            // Clipped inventory rows never reach paint.
            CarThumbnails.RequestVisibleItem(item, key);
            base.RenderContent(position, size);
        }
    }
}
