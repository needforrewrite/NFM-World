using NFMWorld.DriverInterface;
using NFMWorld.DriverInterface.DriverInterface;
using NFMWorld.Reactor;
using NFMWorld.Reactor.Sx;
using NFMWorld.UI.Components;
using NFMWorld.UI.ViewModels;
using SignalsDotnet;
using NFMWorldLibrary.Radpack;
using NFMWorldLibrary.Util;

namespace NFMWorld.UI.Routes;

/// <summary>What a row on the garage's home menu does.</summary>
public enum GarageHomeAction
{
    ChangeCar,
    CustomizeCar,
    Inventory,
    Shop,
    Back
}

/// <summary>A row on the garage's home menu.</summary>
public sealed record GarageHomeEntry(
    string Label,
    string Description,
    GarageHomeAction Action,
    bool Enabled = true
);

/// <summary>
/// Garage menus over the live preview, with a full-screen car catalogue.
/// </summary>
public static partial class GarageView
{
    /// <summary>Id of the archive tab, alongside the installed collection ids.</summary>
    public const string SavedCategory = "Saved";
    public const string PoolCategory = "Car Pool";
    public const string AllCategory = "All";

    /// <summary>Home and paint menu width.</summary>
    internal const int MenuWidth = 460;

    /// <summary>Stats card width, anchored to the opposite edge.</summary>
    internal const int DetailWidth = 292;

    /// <summary>Distance from the window edges for the floating panels.</summary>
    private const int PanelInset = 24;

    internal static readonly Signal<int> ColumnCount = new(3);
    public static int GridColumns => ColumnCount.Value;
    internal static int ColumnsForWidth(float width) => Math.Max(3, (int)(width / 480));
    internal static readonly Signal<bool> NavigatingCategories = new(false);
    private const int TileGap = 14;

    /// <summary>Height cap for the paint editor.</summary>

    /// <summary>The panels, so an orbit press can be ignored over them and only over them.</summary>
    internal static View? MenuPanelNode { get; private set; }

    /// <summary>The item panel beside the menu, whose node stays mounted but hidden on other pages.</summary>
    private static View? InventoryPanelNode { get; set; }

    /// <summary>Where the free space beside the panels starts.</summary>
    private static float PreviewLeft() => UiState.Garage.ShowsItemPanel
        ? InventoryPanelLeft + InventoryPanelWidth + 20
        : MenuWidth + PanelInset + 20;

    /// <summary>
    /// How much further right than usual the car is framed, as a fraction of half the viewport, so that it
    /// stands in the middle of what the menu and the item panel leave free.
    /// </summary>
    internal static float PanelShift(int viewportWidth)
    {
        if (UiState.Garage.BrowsingItems)
            return -MenuCameraDirector.GarageFraming;
        if (_compactPreview
            || !UiState.Garage.ShowsItemPanel
            || InventoryPanelNode is not { LayoutBorderSize.X: > 0 } panel) // NaN until its first layout
            return 0;

        var edge = (panel.LayoutBorderPosition.X + panel.LayoutBorderSize.X) / Math.Max(1, viewportWidth);

        return Math.Clamp(edge - MenuCameraDirector.GarageFraming, 0, 0.4f);
    }

    internal static View? DetailPanelNode { get; private set; }

    /// <summary>The home menu. The keyboard walks the same list the view renders.</summary>
    public static readonly IReadOnlyList<GarageHomeEntry> HomeEntries =
    [
        new("CHANGE CAR", "Choose the vehicle you drive.", GarageHomeAction.ChangeCar),
        new(
            "CUSTOMIZE CAR",
            "Paint, finishes, skins, outlines, trails, wreck effects and wheels.",
            GarageHomeAction
                .CustomizeCar
        ),
        new(
            "INVENTORY",
            "Every item you own.",
            GarageHomeAction.Inventory
        ),
        new("SHOP", "Spend Madness Points on items.", GarageHomeAction.Shop),
        new("BACK", "Return to the main menu.", GarageHomeAction.Back)
    ];

    /// <summary>What the garage asks the game to do. The controller fills these in.</summary>
    public sealed record Actions(
        Action<string, string> CarSelected,
        Action Confirm,
        Action Back,
        Action<string> CategorySelected,
        Action<string> OnlineSearch,
        Action<GaragePage> Navigate,
        Action<int> ActivateHome,
        Action<int> ApplyPaintPreset,
        Func<string, string?> SavePaintPreset,
        Action<GarageCustomizeSection>? CustomizeTab = null,
        Action<int>? SetCosmeticCursor = null,
        Action? CloseSlot = null,
        Action<bool>? PaintInteraction = null,
        Func<string, bool>? RequestOnlineThumbnail = null,
        Action? BrowseArchive = null,
        Func<int, string?, Task<string?>>? UpdateSavedCar = null,
        Action<GarageInventoryTab>? InventoryTab = null,
        Action<int>? ClickTile = null,
        Action<GarageControl>? Inspect = null,
        Action<int>? SelectInspectionCar = null,
        Action<int>? CycleInspection = null,
        Action? CloseInspection = null
    );

    private static readonly Color MenuBlue = Theme.MenuBlue;
    private static readonly Color TextBlue = Theme.MenuTextBlue;
    private static readonly Color MenuDim = Theme.MenuDim;
    private static readonly Color RowBorder = SignPalette.Ink;
    private static readonly Color RowBorderActive = new(255, 255, 255);

    private static readonly Styles CarCardSelected = CardStyle(SignPalette.Selected, RowBorderActive);
    private static readonly Styles CarCardHover = CardStyle(SignPalette.Hot, SignPalette.SelectedTop);
    private static readonly Styles CarCardIdle = CardStyle(SignPalette.Board, RowBorder);

    private static Styles CardStyle(Color background, Color border)
        => Sx.Styles(
            width: 0,
            flexGrow: 1,
            minWidth: 0,
            flexShrink: 0,
            flexDirection: FlexDirection.Column,
            overflow: Overflow.Hidden,
            border: 3,
            backgroundColor: background,
            borderColor: border
        );

    /// <summary>Empties the search box. Returns false when it was already empty.</summary>
    public static bool ClearSearch()
    {
        if (UiState.Garage.SearchQuery.Value.Length == 0)
            return false;

        UiState.Garage.SearchQuery.Value = "";

        return true;
    }

    /// <summary>The car list after the search filter, shared by the view and the keyboard.</summary>
    public static IReadOnlyList<CarCollectionViewModel> VisibleCollections()
        => UiState.Garage.OnlineSource.Value
            ? UiState.Garage.Collections.Value
            : FilterLocal(UiState.Garage.Collections.Value, UiState.Garage.SearchQuery.Value);

    private static IReadOnlyList<CarCollectionViewModel> FilterLocal(
        IReadOnlyList<CarCollectionViewModel> collections,
        string query
    )
    {
        query = query.Trim();

        if (query.Length == 0)
            return collections;

        var result = new List<CarCollectionViewModel>();

        foreach (var collection in collections)
        {
            var matched = collection.Cars
                .Where(car => (car.SavedAssetId.HasValue
                               && collection.Id.Contains(query, StringComparison.OrdinalIgnoreCase))
                              || car.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
                              || car.Tags?.Any(tag => tag.Contains(query, StringComparison.OrdinalIgnoreCase))
                              == true
                )
                .ToArray();

            if (matched.Length > 0)
                result.Add(collection with { Cars = matched });
        }

        return result;
    }

    public static Node Build(Actions actions, bool thumbnailPreview = false)
    {
        _compactPreview = false;
        var hovered = new Signal<GarageControl?>((GarageControl?)null);
        var menu = MenuPanel(actions, hovered);
        var options = InventoryPanel(actions, hovered);
        var detail = DetailPanel(actions);
        MenuPanelNode = menu;
        DetailPanelNode = detail;
        InventoryPanelNode = options;

        return Sx.View(
            name: () => "Garage",
            style: () => Sx.Styles(
                width: 100.Percent(),
                height: 100.Percent(),
                backgroundColor: UiState.Garage.Page.Value == GaragePage.Cars
                || UiState.Garage.Page.Value == GaragePage.Inventory && UiState.Garage.Inspection.Value == null
                    ? SignPalette.Panel : Theme.Transparent
            ),
            children: [
                thumbnailPreview ? ThumbnailPreview(PreviewLeft) : null,
                menu, options, detail,
                thumbnailPreview ? null : PreviewHint(),
                Sx.Show(() => UiState.Garage.ItemMenu.Value != null, () => ItemContextMenu(actions)),
                Sx.Show(() => UiState.Garage.Inspection.Value != null, () => InspectionView(actions)),
                NewItemWindow()]
        );
    }

    /// <summary>True when a point is over a panel, so the orbit must not start there.</summary>
    internal static bool OverUi(int x, int y) => NewItems.Value != null
                                                 || (UiState.Garage.Inspection.Value != null
                                                     ? Inside(_inspectionBar, x, y)
                                                 : !_compactPreview && UiState.Garage.Page.Value == GaragePage.Cars
                                                   || Inside(MenuPanelNode, x, y)
                                                   || Inside(InventoryPanelNode, x, y)
                                                   || Inside(DetailPanelNode, x, y));

    private static bool Inside(View? panel, int x, int y)
    {
        if (panel is not { IsDisplayed: true } || panel.LayoutBorderSize.X <= 0)
            return false;

        var position = panel.LayoutBorderPosition;
        var size = panel.LayoutBorderSize;

        return x >= position.X
               && x <= position.X + size.X
               && y >= position.Y
               && y <= position.Y + size.Y;
    }

    // ── Left menu ─────────────────────────────────────────────────────

    private static View MenuPanel(Actions actions, Signal<GarageControl?> hovered)
        => Sx.View(
            name: () => "Garage menu",
            style: () =>
            {
                var browsing = UiState.Garage.Page.Value == GaragePage.Cars;
                var inventory = UiState.Garage.Page.Value == GaragePage.Inventory;
                var home = UiState.Garage.Page.Value == GaragePage.Home;
                var bounded = !home;

                return (home || browsing ? default : SignUi.PanelStyle).Over(
                    Sx.Styles(
                        position: Position.Absolute,
                        left: home ? 0 : PanelInset,
                        top: home ? 90 : PanelInset,
                        visibility: UiState.Garage.Inspection.Value == null ? Visibility.Visible : Visibility.Hidden,
                        right: inventory ? PanelInset : browsing ? DetailWidth
                                                                   + PanelInset
                                                                   + 20 : (MeasurementMarginPosition?)null,
                        width: browsing || inventory ? MeasurementWidthHeight.Auto() : MenuWidth,
                        bottom: bounded ? PanelInset : (MeasurementMarginPosition?)null,
                        height: MeasurementWidthHeight.Auto(),
                        padding: home || browsing ? 0 : 20,
                        flexDirection: FlexDirection.Column
                    )
                );
            },
            children:
            [
                Sx.Switch(
                    key: UiState.Garage.Page,
                    branches: new Dictionary<GaragePage, Func<Node>>
                    {
                        [GaragePage.Home] = () => HomePage(actions),
                        [GaragePage.Cars] = () => CarsPage(actions),
                        [GaragePage.Colors] = () => ColorsPage(actions, hovered),
                        [GaragePage.Inventory] = () => InventoryPage(actions, hovered)
                    }
                )
            ]
        );

    /// <summary>The one line under the car: the panels own the key hints.</summary>
    private static View PreviewHint()
        => Sx.View(
            name: () => "Garage preview",
            style: () => Sx.Styles(
                position: Position.Absolute,
                left: PreviewLeft(),
                right: PanelInset,
                bottom: 18,
                display: UiState.Garage.Page.Value is GaragePage.Cars or GaragePage.Inventory ? Display.None : Display.Flex,
                justifyContent: Justify.Center,
                alignItems: Align.Center,
                pointerEvents: false
            ),
            children:
            [
                Sx.Text(
                    style: () => SignUi.Caption(12),
                    text: () => "Drag to orbit"
                )
            ]
        );

    private static Node HomePage(Actions actions)
        => Sx.View(
            name: () => "Garage home",
            style: () => Sx.Styles(
                width: 100.Percent(),
                flexShrink: 0,
                flexDirection: FlexDirection.Column
            ),
            children:
            [
                SignUi.Title(() => "GARAGE", 78, () => Sx.Styles(marginLeft: SignUi.Inset - 4)),
                Sx.View(
                    name: () => "Garage home rows",
                    style: () => Sx.Styles(
                        flexDirection: FlexDirection.Column,
                        alignItems: Align.FlexStart,
                        flexShrink: 0,
                        gapRow: SignUi.RowGap,
                        marginTop: 14
                    ),
                    children:
                    [
                        Sx.For(
                            each: () => HomeEntries,
                            row: (entry, index) => HomeRow(entry, index, actions)
                        )
                    ]
                ),
                Sx.Text(
                    style: () => SignUi.Caption(),
                    layout: () => Sx.Styles(marginTop: 12, marginLeft: SignUi.Inset),
                    text: () => HomeEntries[Math.Clamp(UiState.Garage.HomeCursor.Value, 0, HomeEntries.Count - 1)].Description
                )
            ]
        );

    private static Node HomeRow(GarageHomeEntry entry, int index, Actions actions) => SignUi.Row(
        () => entry.Label,
        () => UiState.Garage.HomeCursor.Value == index,
        () => actions.ActivateHome(index),
        () => UiState.Garage.HomeCursor.Value = index,
        "Garage home " + entry.Label,
        !entry.Enabled,
        entry.Action == GarageHomeAction.Inventory ? NewItemBadge() : null
    );

    // ── Change car ────────────────────────────────────────────────────

    private static Node CarsPage(Actions actions)
        => Sx.View(
            name: () => "Garage cars",
            style: () => Sx.Styles(
                width: 100.Percent(),
                height: 100.Percent(),
                flexDirection: FlexDirection.Column
            ),
            children:
            [
                Sx.View(
                    name: () => "Garage catalogue toolbar",
                    style: () => Sx.Styles(
                        width: 100.Percent(),
                        flexShrink: 0,
                        alignItems: Align.Center,
                        gapColumn: 12
                    ),
                    children:
                    [
                        BackLink(() => actions.Navigate(GaragePage.Home)),
                        SignUi.Title(() => "CHANGE CAR", 44, () => Sx.Styles(flexGrow: 1, minWidth: 0)),
                        BrowseArchiveButton(actions),
                        SearchBox(actions)
                    ]
                ),
                CategoryTabs(actions),
                StatusLine(),
                CarList(actions),
                Hint("Tab categories · ← → ↑ ↓ pick · Enter select · Esc back")
            ]
        );

    /// <summary>The picker's tabs: one per installed collection, then the archive.</summary>
    private static Node CategoryTabs(Actions actions)
        => Sx.View(
            name: () => "Garage categories",
            style: () => Sx.Styles(
                flexDirection: FlexDirection.Row,
                flexWrap: Wrap.Wrap,
                alignItems: Align.FlexStart,
                gap: 6,
                marginTop: 12,
                flexShrink: 0
            ),
            children:
            [
                Sx.For(
                    each: () => UiState.Garage.Categories.Value,
                    row: (category, _) => CategoryTab(category, actions)
                )
            ]
        );

    private static View CategoryTab(string category, Actions actions)
        => MenuTab.Create(
            () => category,
            () => UiState.Garage.Category.Value == category,
            () =>
            {
                NavigatingCategories.Value = false;
                actions.CategorySelected(category);
            },
            name: () => "Garage category " + category,
            highlighted: () => UiState.Garage.Category.Value == category && NavigatingCategories.Value,
            keyboardNavigation: false,
            style: () => Sx.Styles(flexShrink: 0)
        );

    private static Node SearchBox(Actions actions, bool releaseFocus = false, bool compact = false)
    {
        var input = Sx.TextInput(
            style: () => Sx.Styles(
                width: compact ? MeasurementWidthHeight.Point(180) : 40.Percent(),
                paddingTop: compact ? 8 : 9,
                paddingBottom: compact ? 8 : 9,
                paddingLeft: 12,
                paddingRight: 12,
                backgroundColor: SignPalette.Field,
                border: 2,
                borderColor: SignPalette.Board,
                flexShrink: 0
            ),
            text: () => UiState.Garage.SearchQuery.Value,
            onchange: value => UiState.Garage.SearchQuery.Value = value,
            placeholder: () => UiState.Garage.OnlineSource.Value
                ? "Search or @creator ↵"
                : "Search cars...",
            // Enter picks the first match; online it runs the archive search.
            onsubmit: _ =>
            {
                if (UiState.Garage.OnlineSource.Value)
                {
                    actions.OnlineSearch(UiState.Garage.SearchQuery.Value);

                    return;
                }

                if (VisibleCollections().FirstOrDefault() is { Cars.Count: > 0 } first)
                {
                    actions.CarSelected(first.Id, first.Cars[0].FileName);
                    UiState.Garage.SearchQuery.Value = "";
                    if (releaseFocus)
                        FocusManager.ClearFocus();
                }
            }
        );
        input.Name = "Garage search";
        if (compact)
            input.TextStyles = Sx.TextStyles(fontSize: 13, foregroundColor: TextBlue).Resolved;

        return input;
    }

    private static Node StatusLine()
        => Sx.Show(
            when: () => UiState.Garage.OnlineStatus.Value.Length > 0,
            then: () => Sx.Text(
                style: () => Sx.WrappingText(fontSize: 11, foregroundColor: MenuDim),
                layout: () => Sx.Styles(width: 100.Percent(), marginTop: 8, flexShrink: 0),
                text: () => UiState.Garage.OnlineStatus.Value
            ),
            otherwise: () => Sx.View(style: () => Sx.Styles(height: 0, flexShrink: 0))
        );

    private static View CarList(Actions actions)
    {
        var collections = Sx.Computed(VisibleCollections);
        var cars = Sx.Computed(
            () => collections.Value
                .SelectMany(collection => collection.Cars)
                .ToArray()
        );

        return new GarageCarList
        {
            Name = "Garage car list",
            Styles = Sx.Styles(
                flexGrow: 1,
                flexShrink: 1,
                minHeight: 0,
                marginTop: 10,
                marginBottom: 10,
                flexDirection: FlexDirection.Column,
                overflow: Overflow.Scroll,
                paddingRight: 8
            ),
            Children =
            {
                // A fixed-width column: the scroller then only ever scrolls vertically.
                Sx.View(
                    name: () => "Garage car list content",
                    style: () => Sx.Styles(
                        width: 100.Percent(),
                        flexShrink: 0,
                        flexDirection: FlexDirection.Column,
                        gapRow: 8
                    ),
                    children:
                    [
                        Sx.View(
                            name: () => "Garage grid",
                            style: () => Sx.Styles(
                                width: 100.Percent(),
                                flexShrink: 0,
                                flexDirection: FlexDirection.Column,
                                gapRow: 24
                            ),
                            children:
                            [
                                Sx.For(
                                    each: () => collections.Value,
                                    row: (collection, _) => CarSection(collection, actions)
                                )
                            ]
                        ),
                        Sx.Show(
                            when: () => cars.Value.Length == 0 && UiState.Garage.OnlineStatus.Value.Length == 0,
                            then: () => Sx.Text(
                                style: () => Sx.WrappingText(fontSize: 13, foregroundColor: Theme.TextFaint),
                                layout: () => Sx.Styles(
                                    width: 100.Percent(),
                                    paddingTop: 20,
                                    paddingBottom: 20,
                                    paddingLeft: 4
                                ),
                                text: () => UiState.Garage.Category.Value == SavedCategory
                                    ? UiState.Garage.SearchQuery.Value.Trim().Length > 0
                                        ? "No saved cars match."
                                        : "Save cars from the Archive to see them here."
                                    : UiState.Garage.OnlineSource.Value
                                        ? UiState.Garage.SearchQuery.Value.Trim().Length > 0
                                            ? $"No cars match \"{UiState.Garage.SearchQuery.Value}\""
                                        : "No cars in this pool."
                                    : UiState.Garage.SearchQuery.Value.Trim().Length > 0
                                        ? $"No cars match \"{UiState.Garage.SearchQuery.Value}\""
                                        : "No cars in this category."
                            )
                        )
                    ]
                )
            }
        };
    }

    private static View CarSection(CarCollectionViewModel collection, Actions actions)
        => Sx.View(
            name: () => "Garage collection " + collection.Id,
            style: () => Sx.Styles(
                width: 100.Percent(),
                flexShrink: 0,
                flexDirection: FlexDirection.Column,
                gapRow: TileGap
            ),
            children:
            [
                Sx.Show(
                    when: () => UiState.Garage.Category.Value is AllCategory or SavedCategory,
                    then: () => Sx.View(
                        style: () => Sx.Styles(
                            width: 100.Percent(),
                            flexShrink: 0,
                            marginTop: 8
                        ),
                        children: SignUi.Heading(() => collection.Id.ToUpperInvariant(), 24)
                    )
                ),
                Sx.For(
                    each: () => collection.Cars.Chunk(GridColumns).ToArray(),
                    row: (row, _) => CarRow(row, actions)
                )
            ]
        );

    private static View CarRow(CarStatsViewModel[] cars, Actions actions)
        => Sx.View(
            style: () => Sx.Styles(
                width: 100.Percent(),
                flexShrink: 0,
                flexDirection: FlexDirection.Row,
                gapColumn: TileGap
            ),
            children: Enumerable.Range(0, GridColumns).Select(index => Sx.View(
                    style: () => Sx.Styles(
                        width: 0,
                        flexGrow: 1,
                        minWidth: 0,
                        flexShrink: 0,
                        flexDirection: FlexDirection.Column,
                        pointerEvents: index < cars.Length
                    ),
                    children: index < cars.Length
                        ? CarCard(cars[index], cars[index].Collection, actions, fillWidth: true)
                    : null
                )
            )
                .ToArray()
        );

    private static View CarCard(CarStatsViewModel car, string collectionId, Actions actions, bool fillWidth = false)
    {
        var isSelected = () => SelectedCarIdentity() == car.FileName;
        var hovered = new Signal<bool>(false);

        return Sx.View(
            name: () => "Garage car " + car.FileName,
            style: () =>
            {
                var style = isSelected() ? CarCardSelected : hovered.Value ? CarCardHover : CarCardIdle;

                return fillWidth ? style.Over(Sx.Styles(width: 100.Percent(), flexGrow: 0)) : style;
            },
            onmousedown: _ =>
            {
                NavigatingCategories.Value = false;
                actions.CarSelected(collectionId, car.FileName);
            },
            onmouseenter: _ => hovered.Value = true,
            onmouseleave: _ => hovered.Value = false,
            children:
            [
                CarThumbnail(
                    ThumbnailKey(car.FileName),
                    RadpackReader.IsArchiveId(car.FileName) ? actions.RequestOnlineThumbnail : null
                ),
                Sx.Text(
                    style: () => Sx.WrappingText().Over(UiThemes.Lettering(17, isSelected())),
                    layout: () => Sx.Styles(width: 100.Percent(), height: 32, padding: (6, 10, 0, 10), overflow: Overflow.Hidden),
                    text: () => car.Name
                )
            ]
        );
    }

    private static Node BrowseArchiveButton(Actions actions)
        => Sx.Show(
            () => actions.BrowseArchive is not null && UiState.Garage.Category.Value == SavedCategory,
            () => Button.Create(
                () => "BROWSE ARCHIVE",
                actions.BrowseArchive!,
                size: ButtonSize.Sm,
                style: () => Sx.Styles(flexShrink: 0)
            )
        );

    private static Node SavedControls(Actions actions)
        => Sx.Show(
            () => actions.UpdateSavedCar is not null
                  && UiState.Garage.Page.Value == GaragePage.Cars
                  && UiState.Garage.Category.Value == SavedCategory,
            () => Sx.For(
                () => SelectedSavedCar() is { } car ? new[] { car } : [],
                (car, _) => SavedCarControls(car, actions.UpdateSavedCar!)
            )
        );

    private static CarStatsViewModel? SelectedSavedCar()
    {
        var identity = SelectedCarIdentity();

        return UiState.Garage.Collections.Value.SelectMany(group => group.Cars)
            .FirstOrDefault(car => car.SavedAssetId.HasValue && car.FileName == identity);
    }

    private static string? SelectedCarIdentity()
        => (UiState.Garage.Category.Value == SavedCategory ? UiState.Garage.SavedCarSelection.Value : null)
           ?? UiState.Garage.CurrentCar.Value?.FileName;

    private static Node SavedCarControls(CarStatsViewModel car, Func<int, string?, Task<string?>> update)
    {
        var editing = new Signal<bool>(false);
        var name = new Signal<string>(car.SavedCategory ?? "");
        var pending = new Signal<bool>(false);
        var error = new Signal<string?>();

        async Task SaveAsync(string? category)
        {
            if (pending.Value)
                return;
            pending.Value = true;
            error.Value = await update(car.SavedAssetId!.Value, category);
            pending.Value = false;
            if (error.Value is null)
                editing.Value = false;
        }

        return Sx.View(
            style: () => Sx.Styles(
                width: 100.Percent(),
                flexDirection: FlexDirection.Column,
                flexShrink: 0,
                gapRow: 6,
                marginBottom: 8
            ),
            children:
            [
                Sx.Show(
                    () => !editing.Value,
                    () => Sx.View(
                        style: () => Sx.Styles(gapColumn: 8, flexShrink: 0),
                        children:
                    [
                        Button.Create(() => "CATEGORY", () => { if (!pending.Value) editing.Value = true; }, size: ButtonSize.Sm),
                        Button.Create(() => "UNSAVE", () => _ = SaveAsync(null), size: ButtonSize.Sm)
                    ]
                    )
                ),
                Sx.Show(
                    () => editing.Value,
                    () =>
                    {
                        void Save() => _ = SaveAsync(name.Value.Trim());
                        var input = EditorControls.Field(
                            () => name.Value,
                            value => { name.Value = value; error.Value = null; },
                            placeholder: () => "Uncategorized",
                            onSubmit: Save,
                            style: () => Sx.Styles(width: 100.Percent())
                        );
                        input.Name = "Garage saved category name";
                        input.KeyPressed = key =>
                    {
                        if (key.KeyChar == Key.Escape && !pending.Value)
                            editing.Value = false;
                    };
                        input.Focus();

                        return Sx.View(
                            style: () => Sx.Styles(flexDirection: FlexDirection.Column, gapRow: 6),
                            children:
                    [
                        input,
                        Sx.View(
                            style: () => Sx.Styles(gapColumn: 8, gapRow: 6, flexWrap: Wrap.Wrap),
                            children:
                            [
                                Button.Create(() => pending.Value ? "SAVING…" : "SAVE CATEGORY", Save, size: ButtonSize.Sm),
                                Button.Create(
                                    () => "CANCEL",
                                    () => { if (!pending.Value) editing.Value = false; },
                                    size: ButtonSize.Sm
                                )
                            ]
                        )
                    ]
                        );
                    }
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

    private static string ThumbnailKey(string car) => UiState.Garage.StockLook ? CarThumbnails.StockKey(car) : car;

    /// <summary>
    /// The card's car image. A model is baked to a texture a couple of times a frame, so the
    /// card holds a placeholder until its bake lands; the per-car signal keeps that swap local
    /// to the one card instead of rebuilding the grid.
    /// </summary>
    internal static Node CarThumbnail(string id, Func<string, bool>? requestOnline = null)
    {
        var ready = CarThumbnails.ReadySignal(id);

        return Sx.Show(
            when: () => ready.Value,
            then: () => new NFMWorld.DriverInterface.UI.Image
            {
                ImageData = CarThumbnails.Get(id)!,
                Styles = Sx.Styles(
                    width: 100.Percent(),
                    aspectRatio: 2,
                    flexShrink: 0
                )
            },
            otherwise: () =>
            {
                if (requestOnline is null)
                    CarThumbnails.RequestKnown(id);

                return new CarThumbnailSpinner(id, requestOnline)
                {
                    Name = "Garage car placeholder " + id,
                    Styles = Sx.Styles(
                        width: 100.Percent(),
                        aspectRatio: 2,
                        flexShrink: 0,
                        backgroundColor: SignPalette.QuietTop
                    )
                };
            }
        );
    }

    private sealed class CarThumbnailSpinner(string id, Func<string, bool>? requestOnline) : LoadingSpinner
    {
        protected override void RenderContent(System.Numerics.Vector2 position, System.Numerics.Vector2 size)
        {
            if (requestOnline?.Invoke(id) != false)
                base.RenderContent(position, size);
        }
    }

    // ── Paint ─────────────────────────────────────────────────────────

    private static Node ColorsPage(Actions actions, Signal<GarageControl?> hovered)
        => Sx.View(
            name: () => "Garage colors",
            style: () => Sx.Styles(
                width: 100.Percent(),
                height: 100.Percent(),
                flexDirection: FlexDirection.Column
            ),
            children:
            [
                PageHeader(
                    "CUSTOMIZE CAR",
                    "Make it yours.",
                    () =>
                    {
                        if (UiState.Garage.OpenSlot.Value.Length > 0)
                            actions.CloseSlot?.Invoke();
                        else
                            actions.Navigate(GaragePage.Home);
                    }
                ),
                Sx.Show(() => UiState.Garage.OpenSlot.Value.Length == 0, () => CustomizeTabs(actions)),
                Sx.Text(
                    style: () => Signs.Label(22, outline: 1.5f),
                    layout: () => Sx.Styles(marginTop: 12, flexShrink: 0),
                    text: () => UiState.Garage.OpenSlot.Value is { Length: > 0 } slot
                        ? slot : UiState.Garage.CurrentCar.Value?.Name ?? "No car selected"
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
                                Sx.Show(
                                    when: () => UiState.Garage.ShowsPaintPresets,
                                    then: () => PaintPresets(actions)
                                ),
                                Sx.For(each: Slots, row: (slot, index) => CosmeticControl(slot, index, actions)),
                                Sx.Show(
                                    when: () => UiState.Garage.CurrentCar.Value is null,
                                    then: () => Sx.Text(
                                        style: () => Sx.WrappingText(fontSize: 13, foregroundColor: Theme.TextFaint),
                                        layout: () => Sx.Styles(width: 100.Percent(), paddingTop: 12),
                                        text: () => "Choose a car before painting it."
                                    )
                                ),
                                Sx.Show(
                                    when: () => UiState.Garage.OpenSlot.Value.Length > 0,
                                    then: () => ItemGrid(hovered, actions)
                                ),
                                Sx.Show(
                                    when: () => UiState.Garage.OpenSlot.Value.Length > 0 && Tiles().Length == 0,
                                    then: () => InventoryNote(() => "Nothing here yet. " + ItemSources, Theme.TextFaint)
                                )
                            ]
                    )
                ),
                Hint(() => UiState.Garage.OpenSlot.Value.Length > 0
                    ? "Arrows move · Double-click or Enter wear · Esc back to slots"
                    : "Tab tabs · ↑ ↓ select · Enter open · → options · Esc back")
            ]
        );

    // ── Stats card ────────────────────────────────────────────────────

    private static View DetailPanel(Actions actions)
        => Sx.View(
            name: () => "Garage detail",
            style: () => Sx.Styles(
                position: Position.Absolute,
                right: PanelInset,
                top: PanelInset,
                bottom: PanelInset,
                width: DetailWidth,
                flexDirection: FlexDirection.Column,
                overflow: Overflow.Hidden,
                visibility: UiState.Garage.Page.Value == GaragePage.Cars
                    ? Visibility.Visible
                    : Visibility.Hidden
            ),
            children:
            [
                Sx.Show(
                    when: () => UiState.Garage.CurrentCar.Value is not null,
                    then: () => Sx.View(
                        style: () => Sx.Styles(
                            width: 100.Percent(),
                            flexShrink: 0,
                            flexDirection: FlexDirection.Column,
                            gapRow: 8
                        ),
                        children:
                        [
                            Sx.View(
                                style: () => Sx.Styles(
                                    width: 100.Percent(),
                                    flexShrink: 0,
                                    flexDirection: FlexDirection.Column,
                                    border: 3,
                                    borderColor: SignPalette.Ink,
                                    backgroundColor: SignPalette.QuietTop
                                ),
                                children: [(() => CarThumbnail(UiState.Garage.CurrentCar.Value!.FileName))]
                            ),
                            SelectedCarHeading()
                        ]
                    ),
                    otherwise: () => Sx.Text(
                        style: () => Signs.Label(22, MenuBlue),
                        layout: () => Sx.Styles(flexShrink: 0),
                        text: () => "Nothing selected"
                    )
                ),
                PaintSwatches(),
                StatsPanel(),
                SavedControls(actions),
                Sx.Show(
                    when: () => UiState.Garage.CurrentCar.Value is not null,
                    then: () => Button.Create(
                        label: () => "SELECT CAR",
                        onPress: actions.Confirm,
                        variant: ButtonVariant.Primary,
                        fullWidth: true,
                        style: () => Sx.Styles(height: 54, flexShrink: 0),
                        textStyle: () => Sx.TextStyles(fontSize: 27),
                        name: () => "Garage confirm"
                    )
                )
            ]
        );

    private static View SelectedCarHeading(float contentWidth = DetailWidth)
        => Sx.View(
            name: () => "Garage selected car",
            style: () => Sx.Styles(flexDirection: FlexDirection.Column, flexShrink: 0, gapRow: 2),
            children:
            [
                Sx.Text(
                    style: () => Signs.Title(FittedCarNameSize(contentWidth)).Over(
                        Sx.TextStyles(verticalAlignment: TextVerticalAlignment.Center)
                    ),
                    layout: () => Sx.Styles(width: 100.Percent(), height: 42, flexShrink: 0, overflow: Overflow.Hidden),
                    text: () => UiState.Garage.CurrentCar.Value?.Name ?? ""
                ),
                Sx.Text(
                    style: () => SignUi.Hint,
                    layout: () => Sx.Styles(height: 18, flexShrink: 0, overflow: Overflow.Hidden),
                    text: () => Subtitle(UiState.Garage.CurrentCar.Value)
                ),
                Sx.Text(
                    style: () => Sx.TextStyles(fontSize: 14, foregroundColor: TextBlue),
                    layout: () => Sx.Styles(
                        flexShrink: 0,
                        display: string.IsNullOrWhiteSpace(UiState.Garage.CurrentCar.Value?.Class) ? Display.None : Display.Flex
                    ),
                    text: () => string.IsNullOrWhiteSpace(UiState.Garage.CurrentCar.Value?.Class)
                        ? "" : "Class " + UiState.Garage.CurrentCar.Value!.Class
                )
            ]
        );

    private static float FittedCarNameSize(float contentWidth)
    {
        var name = UiState.Garage.CurrentCar.Value?.Name ?? "";
        const float size = 34;
        // The outline needs a little room on both sides.
        contentWidth -= 8;
        var width = TheGraphics.G.GetFontMetrics(new Font(FontFamily.Adventure, FontStyle.Bold, size))
            .MeasureText(name).X;

        return width > contentWidth ? Math.Max(1, size * contentWidth / width) : size;
    }

    /// <summary>A row of paint chips, the one-glance answer to "what can I change".</summary>
    private static Node PaintSwatches()
        => Sx.Show(
            when: () => UiState.Garage.CurrentCar.Value is not null
                        && UiState.Garage.ColorSlots.Value.Count > 0,
            then: () => Sx.View(
                name: () => "Garage paint swatches",
                style: () => Sx.Styles(
                    flexDirection: FlexDirection.Row,
                    alignItems: Align.Center,
                    gapColumn: 6,
                    marginTop: 10,
                    flexShrink: 0
                ),
                children:
                [
                    Sx.Text(
                        style: () => Sx.TextStyles(fontSize: 13, foregroundColor: TextBlue),
                        layout: () => Sx.Styles(marginRight: 4),
                        text: () => "Paint"
                    ),
                    Sx.For(
                        each: () => UiState.Garage.ColorSlots.Value,
                        row: (slot, _) => Sx.View(
                            name: () => "Garage paint chip " + slot.Slot,
                            style: () => Sx.Styles(
                                width: 26,
                                height: 18,
                                border: 2,
                                borderColor: SignPalette.Ink,
                                backgroundColor: new Color(
                                    (byte)slot.R.Value,
                                    (byte)slot.G.Value,
                                    (byte)slot.B.Value
                                )
                            )
                        )
                    )
                ]
            ),
            otherwise: () => Sx.View(style: () => Sx.Styles(height: 0, flexShrink: 0))
        );

    private static View StatsPanel()
        => Sx.View(
            name: () => "Garage stats",
            style: () => Sx.Styles(
                flexGrow: 1,
                flexShrink: 1,
                minHeight: 0,
                marginTop: 10,
                marginBottom: 10,
                flexDirection: FlexDirection.Column,
                overflow: Overflow.Scroll,
                paddingRight: 12
            ),
            children:
            [
                Sx.View(
                    style: () => Sx.Styles(width: 100.Percent(), flexShrink: 0, flexDirection: FlexDirection.Column),
                    children:
                    [
                        Sx.Show(
                            when: () => UiState.Garage.CurrentCar.Value is not null,
                            then: () => StatsCard(),
                            otherwise: () => Sx.Text(
                                style: () => Sx.TextStyles(fontSize: 13, foregroundColor: Theme.TextFaint),
                                layout: () => Sx.Styles(marginTop: 12),
                                text: () => "Select a car to view its stats."
                            )
                        )
                    ]
                )
            ]
        );

    private static View StatsCard()
        => Sx.View(
            style: () => Sx.Styles(
                width: 100.Percent(),
                flexDirection: FlexDirection.Column,
                gapRow: 4
            ),
            children:
            [
                Stat("Top Speed", c => c.TopSpeed),
                Stat("Acceleration", c => c.Acceleration),
                Stat("Handling", c => c.Handling),
                Stat("Power Save", c => c.PowerSave),
                Stat("Strength", c => c.Strength),
                Stat("Max Health", c => c.MaxHealth),
                Stat("Stunting", c => c.Stunting),
                Stat("Hypergliding", c => c.Hypergliding),
                Stat("AB'ing", c => c.Abing)
            ]
        );

    private static View Stat(string label, Func<CarStatsViewModel, double> read)
    {
        float Value() => UiState.Garage.CurrentCar.Value is { } car ? (float)Math.Clamp(read(car), 0, 1) : 0;

        return Sx.View(
            style: () => Sx.Styles(flexDirection: FlexDirection.Column, width: 100.Percent(), flexShrink: 0, gapRow: 2),
            children:
            [
                Sx.View(
                    style: () => Sx.Styles(justifyContent: Justify.SpaceBetween),
                    children:
                    [
                        Sx.Text(style: () => Sx.TextStyles(fontSize: 13, foregroundColor: TextBlue), text: () => label),
                        Sx.Text(
                            style: () => Sx.TextStyles(
                                fontSize: 13,
                                fontStyle: FontStyle.Bold,
                                foregroundColor: Theme.TextPrimary
                            ),
                            text: () => $"{MathF.Round(Value() * 100)}"
                        )
                    ]
                ),
                SignUi.Meter(Value, 13)
            ]
        );
    }

    // ── Shell helpers ─────────────────────────────────────────────────

    private static Node PageHeader(string title, string subtitle, Action? back = null)
        => Sx.View(
            name: () => "Garage header " + title,
            style: () => Sx.Styles(flexDirection: FlexDirection.Column, flexShrink: 0, gapRow: 2),
            children:
            [
                Sx.View(
                    style: () => Sx.Styles(
                        flexDirection: FlexDirection.Row,
                        alignItems: Align.Center,
                        gapColumn: 8,
                        flexShrink: 0
                    ),
                    children:
                    [
                        back is null
                            ? null
                        : BackLink(back),
                        SignUi.Title(() => title, 38)
                    ]
                ),
                Sx.Text(
                    style: () => SignUi.Hint,
                    layout: () => Sx.Styles(flexShrink: 0),
                    text: () => subtitle
                )
            ]
        );

    private static Node BackLink(Action back) => Button.Create(
        () => "‹",
        back,
        style: () => Sx.Styles(padding: (2, 12), minHeight: 34, flexShrink: 0),
        textStyle: () => Sx.TextStyles(fontSize: 22),
        name: () => "Garage back link"
    );

    private static Node Hint(string text) => Hint(() => text);

    private static Node Hint(Func<string> text)
        => Sx.Text(
            style: () => SignUi.Hint,
            layout: () => Sx.Styles(marginTop: 8, flexShrink: 0),
            text: text
        );

    private static string Subtitle(CarStatsViewModel? car)
        => car is null
            ? ""
            : car.Author is { Length: > 0 } author
                ? $"Published by {author}"
                : car.Collection;
}
