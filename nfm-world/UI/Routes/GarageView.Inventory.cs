using NFMWorld.DriverInterface;
using NFMWorld.DriverInterface.DriverInterface;
using NFMWorld.Reactor;
using NFMWorld.Reactor.Sx;
using NFMWorld.UI.Components;
using NFMWorld.UI.ViewModels;
using NFMWorldLibrary.Cosmetics;
using SignalsDotnet;

namespace NFMWorld.UI.Routes;

public static partial class GarageView
{
    /// <summary>Tiles per row; <see cref="ItemTileWidth"/> has to fit that many beside the scrollbar.</summary>
    internal const int InventoryColumns = 4;
    private const int ItemTileWidth = 93;
    private const int ItemTileGap = 10;
    private const int InventoryPanelLeft = PanelInset + MenuWidth + 12;
    private const int InventoryPanelWidth = 320;

    internal static Color RarityColor(ItemRarity rarity) => rarity switch
    {
        ItemRarity.Common => new Color(158, 170, 190),
        ItemRarity.Uncommon => new Color(86, 204, 112),
        ItemRarity.Rare => new Color(184, 104, 255),
        _ => new Color(255, 178, 46)
    };

    private const string ItemSources =
        "Items drop from online races, and come from achievements, events, the shop and supporting the game.";

    private static Color TileColor(CosmeticItem item)
        => item.Id == 0 ? new Color(96, 112, 140) : RarityColor(item.Rarity);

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
        var rarity = item.Id == 0 ? "Free" : item.Rarity == ItemRarity.UltraRare ? "Ultra rare" : item.Rarity.ToString();

        return $"{rarity} {KindName(item.Kind)}{(item.Dyeable ? "  ·  choose your own colours" : "")}";
    }

    private static GarageControl[] Tiles()
        => [.. UiState.Garage.SectionControls.Value.Where(c => c.Kind == GarageControlKind.Tile)];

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

            return state.Page.Value == GaragePage.Inventory && state.InventoryTab.Value == GarageInventoryTab.Achievements
                ? $"{tile.Hint}\nReward: {tile.Item!.Name}, {kind.ToLowerInvariant()}"
                : tile.Hint.Length > 0 ? $"{kind}\n{char.ToUpperInvariant(tile.Hint[0])}{tile.Hint[1..]}" : kind;
        }

        return Sx.View(
            name: () => "Garage inventory panel",
            style: () => Sx.Styles(
                position: Position.Absolute,
                left: InventoryPanelLeft,
                top: PanelInset,
                width: InventoryPanelWidth,
                maxHeight: 90.Percent(),
                display: state.ShowsItemPanel ? Display.Flex : Display.None,
                flexDirection: FlexDirection.Column,
                paddingTop: 16,
                paddingBottom: 16,
                paddingLeft: 16,
                paddingRight: 16,
                backgroundColor: Theme.MenuPanel,
                borderTop: 1,
                borderBottom: 1,
                borderLeft: 1,
                borderRight: 1,
                borderColor: Theme.MenuBorder,
                borderRadius: 10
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
                    () => Options().Length > 0,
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
        var (title, subtitle, hint) = state.InventoryTab.Value switch
        {
            GarageInventoryTab.Shop => ("SHOP", "Spend your Madness Points.", "Arrows move · Double-click or Enter buy · Esc back"),
            GarageInventoryTab.Achievements => ("ACHIEVEMENTS", "Goals to reach, and the items they give.", "Arrows move · Esc back"),
            _ => ("INVENTORY", "Every item you own.", "Tab category · Arrows move · Double-click or Enter customize · Esc back")
        };

        return Sx.View(
            name: () => "Garage inventory",
            style: () => Sx.Styles(width: 100.Percent(), height: 100.Percent(), flexDirection: FlexDirection.Column),
            children:
            [
                PageHeader(title, subtitle, () => actions.Navigate(GaragePage.Home)),
                !listing ? null : Sx.View(
                    style: () => Sx.Styles(
                        flexDirection: FlexDirection.Row,
                        flexShrink: 0,
                        marginTop: 12,
                        backgroundColor: new Color(7, 14, 28, 180),
                        borderTop: 1,
                        borderBottom: 1,
                        borderLeft: 1,
                        borderRight: 1,
                        borderColor: Theme.MenuBorder
                    ),
                    children: Enum.GetValues<GarageInventoryTab>()
                        .Where(tab => tab <= GarageInventoryTab.Wheels)
                        .Select(tab => TabButton(
                                "Garage inventory tab " + tab,
                                tab.ToString(),
                                () => state.InventoryTab.Value == tab,
                                () => actions.InventoryTab?.Invoke(tab),
                                fontSize: 12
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
                            style: () => Sx.TextStyles(
                                fontSize: 18,
                                fontFamily: FontFamily.Adventure,
                                fontStyle: FontStyle.Bold,
                                foregroundColor: TextBlue
                            ),
                            text: () => !listing ? "" : $"{Tiles().Length} collected"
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
                            Sx.Show(() => state.InventoryTab.Value == GarageInventoryTab.Shop, ShopHeader),
                            ItemGrid(hovered, actions),
                            InventoryNote(
                                () => state.InventoryTab.Value == GarageInventoryTab.Shop ? ""
                                    : state.InventoryTab.Value == GarageInventoryTab.Achievements
                                        ? "Online races against other players count towards achievements, and so do the NFM campaigns."
                                    : (Tiles().Length == 0 ? "Nothing here yet. " : "") + ItemSources,
                                Theme.TextFaint
                            )
                        ]
                    ),
                    "Garage inventory list"
                ),
                Hint(hint)
            ]
        );
    }

    private static Node ItemGrid(Signal<GarageControl?> hovered, Actions actions) => Sx.View(
        name: () => "Garage inventory grid",
        style: () => Sx.Styles(
            width: 100.Percent(),
            flexShrink: 0,
            flexDirection: FlexDirection.Row,
            flexWrap: Wrap.Wrap,
            gapColumn: ItemTileGap,
            gapRow: ItemTileGap
        ),
        children: Sx.For(each: Tiles, row: (tile, index) => ItemTile(tile, index, hovered, actions))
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

    private static Node ShopHeader()
    {
        var state = UiState.Garage;

        return Sx.View(
            name: () => "Garage shop header",
            style: () => Sx.Styles(width: 100.Percent(), flexShrink: 0, flexDirection: FlexDirection.Column),
            children:
            [
                InventoryNote(() => "Duplicate drops turn into Madness Points, which buy items here.", MenuDim),
                InventoryNote(
                    () => state.SupporterCode.Value.Length == 0 ? ""
                        : (state.Supporter.Value ? "Thank you for supporting! " : "")
                          + "Donate on Ko-fi with this code in your message to unlock donator items: "
                          + state.SupporterCode.Value,
                    TextBlue
                )
            ]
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

        return Sx.View(
            name: () => "Garage cosmetic " + tile.Id,
            style: () => Sx.Styles(
                position: Position.Relative,
                width: ItemTileWidth,
                flexShrink: 0,
                flexDirection: FlexDirection.Column,
                gapRow: 4,
                paddingTop: 5,
                paddingBottom: 9,
                paddingLeft: 5,
                paddingRight: 5,
                overflow: Overflow.Hidden,
                opacity: tile.Locked || tile.Progress < 1 ? 0.7f : 1,
                borderTop: 1,
                borderBottom: 1,
                borderLeft: 1,
                borderRight: 1,
                borderColor: active() ? Color.White : tile.Selected ? RowBorderActive : new Color(
                    rarity.R,
                    rarity.G,
                    rarity.B,
                    (byte)110
                ),
                backgroundColor: tile.Selected ? Theme.MenuHighlight : Tint(active() ? 0.3f : 0.14f)
            ),
            onmousedown: _ => actions.ClickTile?.Invoke(index),
            onmouseenter: _ =>
            {
                hovered.Value = true;
                shown.Value = tile;
            },
            onmouseleave: _ =>
            {
                hovered.Value = false;
                if (ReferenceEquals(shown.Value, tile))
                    shown.Value = null;
            },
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
                Sx.Text(
                    style: () => Sx.WrappingText(
                        fontSize: 11,
                        horizontalAlignment: TextHorizontalAlignment.Center,
                        foregroundColor: tile.Selected ? new Color(255, 255, 255) : TextBlue
                    ),
                    layout: () => Sx.Styles(width: 100.Percent(), flexShrink: 0),
                    text: () => tile.Label
                ),
                tile.Value.Length == 0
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
                        borderRadius: 4,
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
                        borderRadius: 9,
                        alignItems: Align.Center,
                        justifyContent: Justify.Center,
                        backgroundColor: RowBorderActive,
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
            () => CarThumbnails.RequestItem(item)
                ? new LoadingSpinner { Styles = Sx.Styles(width: 100.Percent(), aspectRatio: 1, flexShrink: 0) }
                : new View()
        );
    }
}
