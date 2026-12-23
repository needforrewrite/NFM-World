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

    internal static Color RarityColor(ItemRarity rarity) => rarity switch
    {
        ItemRarity.Common => new Color(158, 170, 190),
        ItemRarity.Uncommon => new Color(86, 204, 112),
        ItemRarity.Rare => new Color(184, 104, 255),
        _ => new Color(255, 178, 46)
    };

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

    private static Node InventoryPage(Actions actions)
    {
        var state = UiState.Garage;
        var hovered = new Signal<GarageControl?>((GarageControl?)null);

        GarageControl[] Tiles() => [.. state.SectionControls.Value.Where(c => c.Kind == GarageControlKind.Tile)];
        GarageControl[] Options() => [.. state.SectionControls.Value.Where(c => c.Kind != GarageControlKind.Tile)];

        GarageControl? Shown()
        {
            var tiles = Tiles();

            if (hovered.Value is { } tile && tiles.Contains(tile))
                return tile;
            var index = state.ActiveColorSlot.Value;

            return !state.CustomizeTabsFocused.Value && index >= 0 && index < tiles.Length ? tiles[index] : null;
        }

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
                        borderTop: 1,
                        borderBottom: 1,
                        borderLeft: 1,
                        borderRight: 1,
                        borderColor: Theme.MenuBorder
                    ),
                    children: Enum.GetValues<GarageInventoryTab>()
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
                            text: () => state.CurrentCar.Value?.Name ?? "No car selected"
                        ),
                        Sx.Text(
                            style: () => Sx.TextStyles(fontSize: 12, foregroundColor: MenuDim),
                            text: () => $"{state.MadnessPoints.Value} Madness Points"
                        )
                    ]
                ),
                Sx.Show(
                    () => state.InventoryStatus.Value.Length > 0,
                    () => InventoryNote(() => state.InventoryStatus.Value, Theme.Warning)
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
                            Sx.View(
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
                            ),
                            InventoryNote(
                                () => state.InventoryTab.Value == GarageInventoryTab.Shop ? ""
                                    : state.InventoryTab.Value == GarageInventoryTab.Achievements
                                        ? "Online races against other players count towards achievements, and so do the NFM campaigns."
                                    : (Tiles().Length == 0 ? "Nothing here yet. " : "")
                                      + "Items drop from online races, and come from achievements, events, the shop "
                                      + "and supporting the game.",
                                Theme.TextFaint
                            )
                        ]
                    ),
                    "Garage inventory list"
                ),
                Sx.View(
                    name: () => "Garage inventory selected",
                    style: () => Sx.Styles(
                        width: 100.Percent(),
                        height: state.InventoryTab.Value == GarageInventoryTab.Achievements ? 66 : 36,
                        flexShrink: 0,
                        marginTop: 8,
                        flexDirection: FlexDirection.Column,
                        justifyContent: Justify.Center,
                        overflow: Overflow.Hidden,
                        paddingLeft: 10,
                        borderLeft: 3,
                        borderColor: Shown() is { } shown ? TileColor(shown.Item!) : Theme.MenuBorder,
                        backgroundColor: new Color(7, 14, 28, 150)
                    ),
                    children:
                    [
                        Sx.Text(
                            style: () => Sx.TextStyles(
                                fontSize: 13,
                                fontStyle: FontStyle.Bold,
                                foregroundColor: Shown() is { } tile ? TileColor(tile.Item!) : MenuDim
                            ),
                            text: () => Shown()?.Label ?? ""
                        ),
                        Sx.Text(
                            style: () => Sx.WrappingText(fontSize: 11, foregroundColor: MenuDim),
                            layout: () => Sx.Styles(width: 100.Percent(), flexShrink: 0),
                            text: () => Shown() is { } tile
                                ? state.InventoryTab.Value == GarageInventoryTab.Achievements
                                    ? $"{tile.Hint}\nReward: {tile.Item!.Name}, {Describe(tile.Item).ToLowerInvariant()}"
                                    : Describe(tile.Item!)
                                      + (tile.Hint.Length > 0 ? "  ·  " + tile.Hint : "")
                                : ""
                        )
                    ]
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
                                    state.SectionControls.Value.Count - Options().Length + index,
                                    actions
                                )
                            )
                        ),
                        "Garage inventory options",
                        maxHeight: 26.Percent()
                    )
                ),
                Hint("Tab category · Arrows move · Double-click or Enter wear · Esc back")
            ]
        );
    }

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
                           || !UiState.Garage.CustomizeTabsFocused.Value && UiState.Garage.ActiveColorSlot.Value == index;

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
                opacity: tile.Unusable ? 0.45f : tile.Progress < 1 ? 0.7f : 1,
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

    private static Node ItemPicture(CosmeticItem item)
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
