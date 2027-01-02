using NFMWorld.Accounts;
using NFMWorld.DriverInterface;
using NFMWorld.Reactor;
using NFMWorld.UI.Components;
using NFMWorld.UI.Routes;
using NFMWorld.UI.ViewModels;
using NFMWorldLibrary;
using NFMWorldLibrary.Backend;
using NFMWorldLibrary.Content;
using NFMWorldLibrary.Cosmetics;
using NFMWorldLibrary.Gamemodes;
using NFMWorldLibrary.Multiplayer;
using NFMWorldLibrary.Rad;
using NFMWorldLibrary.Radpack;
using NFMWorldLibrary.Util;

namespace NFMWorld.Gameplay;

internal sealed partial class GarageController
{
    /// <summary>
    /// This should be hooked onto by the calling phase, so that the calling phase can be restored upon car selection.
    /// Returns the car that was selected.
    /// </summary>
    public event EventHandler<Rad3d>? CarSelected;

    /// <summary>
    /// This should be hooked onto by the calling phase, so that the calling phase can be restored upon car selection.
    /// Indicates no selection was made; retain existing car, if any.
    /// </summary>
    public event EventHandler? CarSelectionCancelled;

    private static readonly Lazy<ArchiveContentClient> Content =
        new(() => new ArchiveContentClient(ArchiveEndpoint.Url));

    /// <summary>
    /// The shared public-content client. Downloading a race's assets before it starts uses the
    /// same connection pool as browsing, so a race does not open a second one.
    /// </summary>
    public static ArchiveContentClient ContentClient => Content.Value;

    private int _selectedCarIdx;
    private string? _selectedCarIdentity;
    private string? _selectedCarAuthor;
    private bool _selectionReady = true;
    private CancellationTokenSource? _onlineCancellation;
    private CancellationTokenSource? _savedCarsCancellation;
    private int _onlineGeneration;
    private int _savedCarSession;
    private int _colorScrubDirection;
    private bool _colorScrubShift;
    private long _nextColorScrubAt;

    private Collection _currentCollection = Collection.NFMM;
    private UnlimitedArray<Rad3d> _cars = BackendGameSparker.cars[Collection.NFMM];
    private BackendCar? _backendCar;
    private Rad3d? _previewSource;
    private readonly ObservableUnlimitedArray<BackendCar> _sceneCars;
    private readonly Func<BackendCar, CarVisual?>? _visualOf;
    private readonly bool _quickSelect;
    private readonly string _confirmLabel;
    private readonly bool _ownCar;
    private readonly Func<string, string?>? _getSelectionError;
    private readonly MultiplayerCarRestriction? _carRestriction;
    private readonly Func<string, bool>? _carFilter;
    private readonly RoleCarFilter? _roleFilter;
    private readonly string _filterNote = "";
    private readonly Dictionary<string, RoleCarFilter> _roleViews = [];
    private readonly IReadOnlyList<Rad3d>? _pool;
    private bool _painting;
    private long _lastPaintChange;
    private readonly Dictionary<string, Rad3d> _changedCarThumbnails = new(StringComparer.OrdinalIgnoreCase);
    private IReadOnlyList<UiState.GarageColorSlot> _wheelSlots = [];
    private bool _hasCustomWheels;
    private bool _originalWheels;
    private readonly KeyboardNavigation _quickCategoryNavigation = new();
    private readonly KeyboardNavigation _paintPresetNavigation = new();

    public BackendCar? CurrentCar => _backendCar;
    internal BackendCar? PreviewCar => _inspectionCar ?? _backendCar;

    public GarageController(
        ObservableUnlimitedArray<BackendCar> sceneCars,
        BackendCar? currentCar = null,
        Func<BackendCar, CarVisual?>? visualOf = null,
        bool quickSelect = false,
        string confirmLabel = "Race",
        Func<string, string?>? getSelectionError = null,
        MultiplayerCarRestriction? carRestriction = null,
        Func<string, bool>? carFilter = null,
        IReadOnlyList<Rad3d>? pool = null,
        RoleCarFilter? roleFilter = null,
        string gamemodeName = "",
        IReadOnlyList<(string Role, RoleCarFilter Filter)>? roles = null,
        bool ownCar = true
    )
    {
        // Another driver's car is only picked: it is shown as it was made and does not become the player's own.
        _ownCar = ownCar;
        _sceneCars = sceneCars;
        _backendCar = currentCar;
        _visualOf = visualOf;
        _quickSelect = quickSelect;
        _confirmLabel = confirmLabel;
        _getSelectionError = getSelectionError;
        _carRestriction = carRestriction;
        _carFilter = carFilter ?? (roleFilter is null ? null : roleFilter.Allows);
        _roleFilter = roleFilter;
        if (roleFilter is not null)
            _filterNote = $"Only showing cars that suit {gamemodeName}.";
        foreach (var (role, filter) in roles ?? [])
            _roleViews.TryAdd("Suits " + role, filter);
        _pool = pool;

        if (currentCar == null)
            return;

        var matched = false;

        foreach (var (collection, cars) in BackendGameSparker.cars)
        {
            var index = cars.FindIndex(c => c.FileName == currentCar.Rad.FileName);

            if (index < 0)
                continue;
            _currentCollection = collection;
            _cars = cars;
            _selectedCarIdx = index;
            matched = true;

            break;
        }

        // A saved archive car is not in any installed collection; keep it as the only car so
        // rebuilding the preview for a new paint or skin stays on the same car.
        if (!matched && RadpackReader.IsArchiveId(currentCar.Rad.FileName))
        {
            _cars = new UnlimitedArray<Rad3d>();
            _cars.Add(currentCar.Rad);
            _selectedCarIdx = 0;
        }
    }

    // ── Input ─────────────────────────────────────────────────────────

    public void KeyPressed(Key key, bool imguiWantsKeyboard, in Keys keys)
    {
        // Handled here rather than in the view: a key handler on the tree root only runs
        // while the root has focus, and clicking a field (or any focusable child) takes it
        // away. A text field really does own the keys; anything else does not, or clicking
        // a slider would kill the garage's navigation.

        if (imguiWantsKeyboard && FocusManager.IsEditingText)
            return;

        if (GarageView.HandleNewItemKey(key))
            return;

        switch (UiState.Garage.Page.Value)
        {
            case GaragePage.Home:
                HomeKey(key);

                break;
            case GaragePage.Cars:
                if (_quickSelect)
                    QuickSelectKey(key);
                else
                    CarsKey(key);

                break;
            case GaragePage.Colors:
                ColorsKey(key, keys);

                break;
            case GaragePage.Inventory:
                InventoryKey(key);

                break;
        }
    }

    /// <summary>
    /// A held arrow arrives as a repeat, not as repeated presses. The garage walks its
    /// lists on the same keys it does on a press.
    /// </summary>
    public void KeyRepeated(Key key, bool imguiWantsKeyboard, in Keys keys)
    {
        if (key is not (Key.Up or Key.Down or Key.Left or Key.Right))
            return;

        if (UiState.Garage.Page.Value == GaragePage.Colors
            && key is (Key.Left or Key.Right)
            && CanAdjustSelectedColor())

            return;

        KeyPressed(key, imguiWantsKeyboard, keys);
    }

    public void KeyHeld(bool imguiWantsKeyboard, in Keys keys)
    {
        if (UiState.Garage.Page.Value != GaragePage.Colors
            || imguiWantsKeyboard
            || !CanAdjustSelectedColor())
        {
            StopColorScrub();

            return;
        }

        var direction = keys.Left ? -1 : keys.Right ? 1 : 0;

        if (direction == 0)
        {
            StopColorScrub();

            return;
        }

        var shift = keys.ShiftKey;
        var now = System.Environment.TickCount64;

        if (direction != _colorScrubDirection || shift != _colorScrubShift)
        {
            _colorScrubDirection = direction;
            _colorScrubShift = shift;
            _nextColorScrubAt = now;
        }

        if (now < _nextColorScrubAt)

            return;
        var interval = shift ? 10 : 40;
        var steps = Math.Min(8, (int)((now - _nextColorScrubAt) / interval) + 1);
        for (var step = 0; step < steps; step++)
            SelectedControl()?.Adjust?.Invoke(direction);
        _nextColorScrubAt += steps * interval;
    }

    private void HomeKey(Key key)
    {
        switch (key)
        {
            case Key.Up:
                MoveHome(-1);

                break;
            case Key.Down:
                MoveHome(1);

                break;
            case Key.Enter:
                ActivateHome(UiState.Garage.HomeCursor.Value);

                break;
            case Key.Escape:
                SelectionCancelled();

                break;
        }
    }

    private void CarsKey(Key key)
    {
        if (FocusManager.FocusedNode is TextInput { Name: "Garage saved category name" })
            return;

        if (key == Key.Tab)
        {
            MoveCategory(1);

            return;
        }

        switch (key)
        {
            case Key.Left:
                MoveSelection(-1);

                break;
            case Key.Right:
                MoveSelection(1);

                break;
            case Key.Up:
                MoveGridRow(-1);

                break;
            case Key.Down:
                MoveGridRow(1);

                break;
            case Key.Enter:
                SelectedCar();

                break;
            case Key.Escape:
                if (!GarageView.ClearSearch())
                    SetPage(GaragePage.Home);

                break;
        }
    }

    private void MoveCategory(int delta)
    {
        var categories = UiState.Garage.Categories.Value;

        if (categories.Count <= 1)
            return;
        var index = categories.ToList().IndexOf(UiState.Garage.Category.Value);
        SetCategory(categories[(index + delta + categories.Count) % categories.Count]);
    }

    private void QuickSelectKey(Key key)
    {
        if (FocusManager.FocusedNode is Component { Name: "Quick car category" } category)
        {
            if (key == Key.Escape)
                FocusManager.ClearFocus();
            else
                _quickCategoryNavigation.HandleKey(category, key);

            return;
        }

        if (FocusManager.IsEditingText)
        {
            if (key == Key.Escape)
            {
                FocusManager.ClearFocus();
                GarageView.ClearSearch();
            }

            return;
        }

        switch (key)
        {
            case Key.Left: MoveSelection(-1); break;
            case Key.Right: MoveSelection(1); break;
            case Key.Up: MoveCategory(-1); break;
            case Key.Down: MoveCategory(1); break;
            case Key.Enter: SelectedCar(); break;
            case Key.C when _ownCar: SetPage(GaragePage.Colors); break;
            case Key.I when _ownCar: SetPage(GaragePage.Inventory); break;
            case Key.Escape:
                if (!GarageView.ClearSearch())
                    SelectionCancelled();

                break;
        }
    }

    private void ColorsKey(Key key, in Keys keys)
    {
        var state = UiState.Garage;

        if (state.NamingPaintPreset.Value)
        {
            if (key == Key.Escape)
            {
                state.NamingPaintPreset.Value = false;
                FocusManager.ClearFocus();
            }

            return;
        }

        if (key == Key.Tab)
        {
            if (!state.HasTabs)
                return;
            MoveSection(1, wrap: true);
            state.CustomizeTabsFocused.Value = true;

            return;
        }

        if (FocusManager.FocusedNode is Component { Name: "Garage paint preset dropdown" } dropdown)
        {
            if (!_paintPresetNavigation.HandleKey(dropdown, key) && key == Key.Escape)
                FocusManager.ClearFocus();

            return;
        }

        if (state.CustomizeTabsFocused.Value && key is (Key.Left or Key.Right))
        {
            MoveSection(key == Key.Right ? 1 : -1, wrap: false);
            state.CustomizeTabsFocused.Value = true;

            return;
        }

        if (state.CustomizeTabsFocused.Value && key is (Key.Down or Key.Up or Key.Enter))
        {
            state.CustomizeTabsFocused.Value = false;

            state.ControlCursor.Value = key == Key.Up ? state.LastCustomizeControl : state.FirstCustomizeControl;
            SyncSlot();

            return;
        }

        if (key == Key.Escape)
        {
            if (_openSlot is not null)
                CloseSlot();
            else if (_slot is not { } slot || state.ControlCursor.Value < state.MainControlCount || !SelectControl(slot))
                SetPage(_quickSelect ? GaragePage.Cars : GaragePage.Home);

            return;
        }

        if (state.ControlCursor.Value >= 0)
        {
            ControlKey(key);
            if (key is (Key.Left or Key.Right) && CanAdjustSelectedColor())
                StartColorScrub(key == Key.Left ? -1 : 1, keys.ShiftKey);

            return;
        }

        var presets = state.PaintPresets.Value.Count;

        switch (key)
        {
            case Key.Down:
                SetCursor(state.ControlCursor.Value + 1);

                break;
            case Key.Up when state.ControlCursor.Value == UiState.GarageState.PaintPresetControl:
                state.CustomizeTabsFocused.Value = true;

                break;
            case Key.Up:
                state.ControlCursor.Value--;

                break;
            case Key.Enter when state.ControlCursor.Value == UiState.GarageState.SavePaintPresetControl:
                state.NamingPaintPreset.Value = true;

                break;
            case Key.Left or Key.Right or Key.Enter
                when presets > 0 && state.ControlCursor.Value == UiState.GarageState.PaintPresetControl:
                var index = state.PaintPresetIndex.Value;
                var step = key == Key.Left ? -1 : key == Key.Right ? 1 : 0;
                ApplyPaintPreset(index < 0 ? (step < 0 ? presets - 1 : 0) : (index + presets + step) % presets);

                break;
        }
    }

    /// <summary>The garage view, wired straight to this controller.</summary>
    public Node BuildUi()
    {
        var actions = new GarageView.Actions(
            CarSelected: SelectCar,
            Confirm: SelectedCar,
            Back: SelectionCancelled,
            CategorySelected: SetCategory,
            OnlineSearch: SearchOnline,
            Navigate: SetPage,
            ActivateHome: ActivateHome,
            ApplyPaintPreset: ApplyPaintPreset,
            SavePaintPreset: SavePaintPreset,
            CustomizeTab: SetCustomizeTab,
            SetCosmeticCursor: SetCursor,
            CloseSlot: CloseSlot,
            ClickTile: ClickTile,
            Inspect: Inspect,
            SelectInspectionCar: ShowInspectionCar,
            CycleInspection: CycleInspection,
            CloseInspection: CloseInspection,
            InventoryTab: SelectItemCategory,
            PaintInteraction: active =>
            {
                _painting = active;
                if (!active)
                    FlushThumbnailChanges();
            },
            RequestOnlineThumbnail: id => CarThumbnails.RequestKnown(id, ContentClient),
            BrowseArchive: () => ArchiveBrowser.Open(
                AssetKind.Car,
                () =>
                {
                    if (UiState.Garage.Category.Value == GarageView.SavedCategory || ShowsAll(UiState.Garage.Category.Value))
                        _ = LoadSavedCarsAsync();
                }
            ),
            UpdateSavedCar: UpdateSavedCarAsync
        );

        return _quickSelect
            ? GarageView.BuildQuickSelect(actions, _confirmLabel, thumbnailPreview: _visualOf is null, customizable: _ownCar)
            : GarageView.Build(actions);
    }

    private CarCosmetics WornCosmetics(string identity) => _ownCar ? CarCosmeticsStore.Get(identity) : new CarCosmetics();

    private string ThumbnailKey(string identity) => _ownCar ? identity : CarThumbnails.StockKey(identity);

    private void RequestThumbnail(string identity, Rad3d rad) => CarThumbnails.Request(ThumbnailKey(identity), rad);

    public void Enter()
    {
        CarThumbnails.BeginUse(this);
        UiState.Garage.StockLook = !_ownCar;
        GarageView.NavigatingCategories.Value = false;
        GarageView.ClearSearch();
        _selectionReady = true;
        UiState.Garage.Page.Value = _quickSelect ? GaragePage.Cars : GaragePage.Home;
        UiState.Garage.HomeCursor.Value = 0;
        UiState.Garage.Section.Value = GarageCustomizeSection.Paint;
        UiState.Garage.InventoryTab.Value = GarageInventoryTab.All;
        UiState.Garage.InventoryStatus.Value = "";
        _confirmBuy = null;
        _shop = [];
        CosmeticInventory.Changed -= OnInventoryChanged;
        CosmeticInventory.Changed += OnInventoryChanged;
        PushInventorySummary();
        _ = RefreshInventoryAsync();
        UiState.Garage.NamingPaintPreset.Value = false;
        UiState.Garage.CustomizeTabsFocused.Value = false;
        UiState.Garage.OnlineStatus.Value = "";

        if (_backendCar == null)
        {
            SetupCurrentCar();
        }
        else
        {
            // The committed car can be an archive model the collection arrays do not hold,
            // so its identity has to come from the car itself.
            _selectedCarIdentity ??= _backendCar.Rad.FileName;
            _backendCar.Cosmetics = WornCosmetics(_selectedCarIdentity);
            if (_ownCar)
                CarPaint.Apply(_backendCar.Rad, _selectedCarIdentity);
            _visualOf?.Invoke(_backendCar)?.RefreshCosmetics();
            PushCurrentCar();
            PushColorSlots();
            _ = PrepareEquippedCosmeticsAsync(_backendCar, _selectedCarIdentity);
        }

        if (_quickSelect)
        {
            var categories = CategoryIds();
            UiState.Garage.Categories.Value = categories;
            SetCategory(categories[0]);
        }
        else
        {
            UiState.Garage.Category.Value = _currentCollection.ToString();
            GarageDataRequested();
        }
    }

    /// <summary>Persists whatever paint is still pending. The host calls this when it closes the garage.</summary>
    public void End()
    {
        CloseInspection();
        CarThumbnails.EndUse(this);
        _onlineGeneration++;
        _savedCarSession++;
        _painting = false;
        SetPreview(false, false);
        FlushThumbnailChanges();
        FlushSaves();
        GarageView.CloseNewItems();
        CosmeticInventory.EndGarageVisit();
        CosmeticInventory.Changed -= OnInventoryChanged;
        _wheelSelectCancellation?.Cancel();
        _skinSelectCancellation?.Cancel();
        _onlineCancellation?.Cancel();
        _onlineCancellation?.Dispose();
        _onlineCancellation = null;
        CancelSavedCarsLoad();
        UiState.Garage.Page.Value = GaragePage.Home;
    }

    // ── Pages ─────────────────────────────────────────────────────────

    /// <summary>Opens straight on the achievements, and leaving them closes the garage.</summary>
    public void ShowAchievements()
    {
        _achievementsOnly = true;
        OpenInventory(GarageInventoryTab.Achievements);
    }

    private void OpenInventory(GarageInventoryTab tab)
    {
        UiState.Garage.InventoryTab.Value = tab;
        SetPage(GaragePage.Inventory);
    }

    private void SetPage(GaragePage page)
    {
        if (_achievementsOnly && page == GaragePage.Home)
        {
            SelectionCancelled();

            return;
        }

        _painting = false;
        FlushThumbnailChanges();
        if (_quickSelect && page == GaragePage.Home)
            page = GaragePage.Cars;

        if (UiState.Garage.Page.Value == page)
            return;

        CloseInspection();
        GarageView.CloseNewItems();

        FlushSaves();
        SetPreview(false, false);
        GarageView.NavigatingCategories.Value = false;
        UiState.Garage.NamingPaintPreset.Value = false;
        UiState.Garage.Page.Value = page;

        if (page == GaragePage.Cars && UiState.Garage.Collections.Value.Count == 0)
            GarageDataRequested();

        if (page == GaragePage.Colors)
        {
            PushColorSlots();
            SetCustomizeTab(UiState.Garage.Section.Value);
            _ = RefreshInventoryAsync();
        }
        else if (page == GaragePage.Inventory)
        {
            // Wheel pictures are drawn on the current car.
            if (_backendCar == null)
                SetupCurrentCar();
            SetInventoryTab(UiState.Garage.InventoryTab.Value);
            if (UiState.Garage.ListingItems)
                GarageView.OpenNewItems();
            _ = RefreshInventoryAsync();
        }
    }

    private void MoveHome(int delta)
    {
        var entries = GarageView.HomeEntries;
        var count = entries.Count;

        if (count == 0)
            return;

        var index = Math.Clamp(UiState.Garage.HomeCursor.Value, 0, count - 1);

        for (var step = 0; step < count; step++)
        {
            index = (index + delta + count) % count;

            if (entries[index].Enabled)
                break;
        }

        UiState.Garage.HomeCursor.Value = index;
    }

    private void ActivateHome(int index)
    {
        var entries = GarageView.HomeEntries;

        if (index < 0 || index >= entries.Count)
            return;

        UiState.Garage.HomeCursor.Value = index;
        var entry = entries[index];

        if (!entry.Enabled)
            return;

        switch (entry.Action)
        {
            case GarageHomeAction.ChangeCar:
                SetPage(GaragePage.Cars);

                break;
            case GarageHomeAction.CustomizeCar:
                if (_backendCar == null)
                    SetupCurrentCar();
                SetPage(GaragePage.Colors);

                break;
            case GarageHomeAction.Inventory:
                OpenInventory(UiState.Garage.ListingItems ? UiState.Garage.InventoryTab.Value : GarageInventoryTab.All);

                break;
            case GarageHomeAction.Shop:
                OpenInventory(GarageInventoryTab.Shop);

                break;
            case GarageHomeAction.Back:
                SelectionCancelled();

                break;
        }
    }

    // ── Browse ────────────────────────────────────────────────────────

    /// <summary>
    /// Browses to a car without committing it: the panel and the 3D preview show it, and
    /// Enter or SELECT CAR commits; Back cancels.
    /// </summary>
    private void SelectCar(string collection, string fileName)
    {
        if (!AllowsCar(fileName))
            return;

        if (RadpackReader.IsArchiveId(fileName))
        {
            if (UiState.Garage.Category.Value == GarageView.SavedCategory)
                UiState.Garage.SavedCarSelection.Value = fileName;
            _ = PrepareOnlineCarAsync(fileName);

            return;
        }

        _onlineCancellation?.Cancel();
        _onlineGeneration++;

        // Search ALL collections, switching if the car lives in another one.

        if (Enum.TryParse<Collection>(collection, out var col)
            && BackendGameSparker.cars.TryGetValue(col, out var cars))
        {
            var idx = cars.ToList().FindIndex(c => c.FileName == fileName);

            if (idx >= 0 && BackendCar.IsDrivable(cars[idx]))
            {
                _currentCollection = col;
                _cars = cars;
                _selectedCarIdx = idx;
                _selectedCarIdentity = fileName;
                _selectedCarAuthor = null;
                _selectionReady = true;
                UiState.Garage.OnlineStatus.Value = "";
                SetupCurrentCar();
            }
        }
    }

    private void SetCategory(string category)
    {
        if ((_carRestriction is not null || _carFilter is not null) && !CategoryIds().Contains(category))
            return;

        FlushSaves();
        GarageView.ClearSearch();
        _onlineCancellation?.Cancel();
        CancelSavedCarsLoad();
        _onlineGeneration++;
        UiState.Garage.Category.Value = category;
        UiState.Garage.SavedCarSelection.Value = null;
        if (CurrentIdentity() is { } identity && !RadpackReader.IsArchiveId(identity))
            _selectionReady = _backendCar is not null && AllowsCar(identity);

        if (category == GarageView.PoolCategory && _pool is not null)
        {
            UiState.Garage.OnlineSource.Value = false;
            UiState.Garage.OnlineStatus.Value = "";
            UiState.Garage.Collections.Value = [new CarCollectionViewModel(category, DrivableViews(_pool, category))];

            foreach (var car in _pool.Where(IsBrowsableCar))
                RequestThumbnail(car.FileName, car);

            return;
        }

        if (category == GarageView.SavedCategory || ShowsPool(category))
        {
            UiState.Garage.OnlineSource.Value = ShowsPool(category);
            UiState.Garage.Collections.Value = [];

            if (category == GarageView.SavedCategory)
                _ = LoadSavedCarsAsync();
            else
            {
                _selectionReady = false;
                SearchOnline("");
            }

            return;
        }

        FillCategory(category);
    }

    /// <summary>Publishes one local category's drivable cars and queues their card images.</summary>
    private void FillCategory(string category)
    {
        if (ShowsAll(category))
        {
            UiState.Garage.OnlineSource.Value = false;
            UiState.Garage.OnlineStatus.Value = "";
            UiState.Garage.Collections.Value = BackendGameSparker.cars
                .Select(pair => new CarCollectionViewModel(
                        pair.Key.ToString(),
                        DrivableViews(pair.Value, pair.Key.ToString())
                    )
                )
                .Where(collection => collection.Cars.Count > 0)
                .ToArray();
            if (_quickSelect
                && RoleView is null
                && UiState.Garage.CurrentCar.Value is { } selected
                && AllowsCar(selected.FileName)
                && !RadpackReader.IsArchiveId(selected.FileName)
                && UiState.Garage.Collections.Value.SelectMany(collection => collection.Cars)
                .All(car => car.FileName != selected.FileName))
                AppendCarToAll(selected);

            foreach (var car in BackendGameSparker.cars.Values.SelectMany(cars => cars).Where(IsBrowsableCar))
                RequestThumbnail(car.FileName, car);

            _ = LoadSavedCarsAsync();

            return;
        }

        if (!Enum.TryParse<Collection>(category, out var collection)
            || !BackendGameSparker.cars.TryGetValue(collection, out var cars))
            return;

        UiState.Garage.OnlineSource.Value = false;
        UiState.Garage.OnlineStatus.Value = "";
        UiState.Garage.Collections.Value =
        [
            new CarCollectionViewModel(category, DrivableViews(cars, category))
        ];

        foreach (var car in cars.Where(IsBrowsableCar))
            RequestThumbnail(car.FileName, car);
    }

    private void AppendCarToAll(CarStatsViewModel car)
        => UiState.Garage.Collections.Value =
            [.. UiState.Garage.Collections.Value, new CarCollectionViewModel(car.Collection, [car])];

    /// <summary>
    /// Every installed collection with at least one car the physics can build, then the
    /// archive. An unfinished editor model has no wheels, so it can never be a car here.
    /// </summary>
    private IReadOnlyList<string> CategoryIds() => [.. CarCategoryIds(), .. _roleViews.Keys];

    /// <summary>The filter of the role whose cars are shown, or null in any other category.</summary>
    private RoleCarFilter? RoleView => _roleViews.GetValueOrDefault(UiState.Garage.Category.Value);

    // A role view covers whatever the game lets a player bring: its car list, or installed and saved cars.
    private bool ShowsPool(string category)
        => category == GarageView.PoolCategory || _roleViews.ContainsKey(category) && _carRestriction?.ListPublicId is not null;

    private bool ShowsAll(string category)
        => category == GarageView.AllCategory || _roleViews.ContainsKey(category) && _carRestriction?.ListPublicId is null;

    private string FilterNote => RoleView is null ? _filterNote : "You keep these cars when you get this role.";

    /// <summary>Asks the gamemode about archive cars; <see cref="IsShown"/> reads the answers.</summary>
    private async Task CheckRolesAsync(IReadOnlyCollection<string> cars, RoleCarFilter? roleView, CancellationToken ct)
    {
        if (_roleFilter is not null)
            await _roleFilter.FilterAsync(cars, ct);

        await LoadingWork.NextFrame;

        if (roleView is not null)
            await roleView.FilterAsync(cars, ct);
    }

    private bool IsShown(string fileName) => AllowsCar(fileName) && RoleView?.Allows(fileName) != false;

    private IReadOnlyList<string> CarCategoryIds()
    {
        if (_pool is not null)
            return [GarageView.PoolCategory];
        if (_carRestriction?.ListPublicId is not null)
            return [GarageView.PoolCategory];
        if (_carRestriction is { AllowsArchiveCars: true })
            return [GarageView.SavedCategory];
        if (_carRestriction?.Collection is { } collection)
            return [collection.ToString()];

        if (_carFilter is not null)
            return BackendGameSparker.cars.Values.Any(cars => cars.Any(IsBrowsableCar))
                ? [GarageView.AllCategory, GarageView.SavedCategory]
                : [GarageView.SavedCategory];

        var ids = BackendGameSparker.cars
            .Where(kv => kv.Value.Any(IsBrowsableCar))
            .Select(kv => kv.Key.ToString())
            .ToList();
        ids.Insert(0, GarageView.AllCategory);
        ids.Add(GarageView.SavedCategory);

        return ids;
    }

    private bool AllowsCar(string fileName)
        => _carRestriction?.Allows(fileName) != false && _carFilter?.Invoke(fileName) != false;

    private bool IsBrowsableCar(Rad3d car) => BackendCar.IsDrivable(car) && AllowsCar(car.FileName);

    private CarStatsViewModel[] DrivableViews(IEnumerable<Rad3d> cars, string collection)
        => [.. cars
            .Where(car => IsBrowsableCar(car) && IsShown(car.FileName))
            .Select(car => new CarStatsViewModel(
                    car.FileName,
                    car.Stats.Name,
                    collection,
                    0,
                    0,
                    0,
                    0,
                    0,
                    0,
                    0,
                    0,
                    0
                )
            )];

    /// <summary>Moves the highlighted car through the list the view is showing.</summary>
    private void MoveSelection(int delta)
    {
        var cars = VisibleCars();

        if (cars.Count == 0)
            return;

        var identity = CurrentIdentity();
        var index = -1;

        for (var i = 0; i < cars.Count; i++)
        {
            if (string.Equals(cars[i].FileName, identity, StringComparison.OrdinalIgnoreCase))
            {
                index = i;

                break;
            }
        }

        if (index < 0)
        {
            SelectCar(cars[0].Collection, cars[0].FileName);

            return;
        }

        var next = (index + delta + cars.Count) % cars.Count;
        SelectCar(cars[next].Collection, cars[next].FileName);
    }

    private IReadOnlyList<CarStatsViewModel> VisibleCars()
        => GarageView
            .VisibleCollections()
            .SelectMany(collection => collection.Cars)
            .ToArray();

    private void MoveGridRow(int delta)
    {
        var rows = GarageView.VisibleCollections()
            .SelectMany(collection => collection.Cars.Chunk(GarageView.GridColumns))
            .ToArray();
        var row = Array.FindIndex(rows, cars => cars.Any(car => car.FileName == CurrentIdentity()));

        if (rows.Length == 0)
            return;
        var column = row < 0 ? 0 : Array.FindIndex(rows[row], car => car.FileName == CurrentIdentity());
        var next = rows[(row + delta + rows.Length) % rows.Length];
        var selected = next[Math.Min(column, next.Length - 1)];
        SelectCar(selected.Collection, selected.FileName);
    }

    private void GarageDataRequested()
    {
        var categories = CategoryIds();
        UiState.Garage.Categories.Value = categories;

        var category = UiState.Garage.Category.Value;
        if (!categories.Contains(category))
            category = categories.Count > 0 ? categories[0] : "";

        if (category.Length == 0)
        {
            UiState.Garage.Collections.Value = [];
            PushCurrentCar();

            return;
        }

        UiState.Garage.Category.Value = category;

        if (category == GarageView.SavedCategory || ShowsPool(category))
        {
            SetCategory(category);

            return;
        }

        FillCategory(category);
        PushCurrentCar();
    }

    private void SetupCurrentCar(bool force = false)
    {
        if (_cars.Count == 0)
            return;
        var rad = _cars[_selectedCarIdx];

        if (!BackendCar.IsDrivable(rad) || _carFilter?.Invoke(rad.FileName) == false)
        {
            UiState.Garage.OnlineStatus.Value = "That car is incomplete and cannot be previewed.";

            return;
        }

        var identity = _selectedCarIdentity ?? rad.FileName;

        if (force || _previewSource != rad || _backendCar is null)
        {
            SetPreview(false, false);
            var cosmetics = WornCosmetics(identity);
            var instance = CarPaint.CreateInstance(rad, skin: cosmetics.Skin);
            if (_ownCar)
                CarPaint.Apply(instance, identity);
            var previous = _backendCar;

            try
            {
                _backendCar = new BackendCar(
                    instance,
                    0,
                    previous?.Position.X ?? fix64.Zero,
                    previous?.Position.Z ?? fix64.Zero,
                    true
                )
                {
                    Cosmetics = cosmetics
                };
            }
            catch (Exception ex)
            {
                // A model the physics cannot build must not take the garage down with it.
                Logging.Error($"Could not build the preview car '{rad.FileName}': {ex.Message}");
                UiState.Garage.OnlineStatus.Value = "That car is incomplete and cannot be previewed.";

                return;
            }

            if (previous != null)
                _backendCar.Rotation = previous.Rotation;
            _previewSource = rad;
            _sceneCars[0] = _backendCar;
            _ = PrepareEquippedCosmeticsAsync(_backendCar, identity);
        }

        PushCurrentCar();
        PushColorSlots();
        RequestThumbnail(identity, rad);
    }

    private void PushCurrentCar()
    {
        // create and position stat bars

        if (_backendCar == null)
            return;
        float switsLevel = (_backendCar.Stats.Swits[2] - 220) / 90f;
        switsLevel = Math.Max(0.05f, switsLevel);

        float accel = (float)(_backendCar.Stats.Acelf.X
                              * _backendCar.Stats.Acelf.Y
                              * _backendCar.Stats.Acelf.Z
                              * _backendCar.Stats.Grip
                              / 7700);

        float powerloss = _backendCar.Stats.Powerloss / 5500000f;

        float strength = ((float)_backendCar.Stats.Moment + 0.5f) / 2.6f;

        float health = (float)_backendCar.Stats.Outdam / 1.05f + _backendCar.Stats.Maxmag / 100000f;

        float airs = (_backendCar.Stats.Airc * 2 * ((float)_backendCar.Stats.Airs * 0.5f) * (float)_backendCar.Stats.Bounce + 28f)
                     / 100f;

        float hglide = ((Math.Abs(_backendCar.Stats.Flipy) + Math.Abs(_backendCar.GroundAt)) / 2f / 70f)
                       + (float)_backendCar.Stats.Airs / 230f;

        float ab = _backendCar.Stats.Airc / 75f;

        UiState.Garage.CurrentCar.Value = new CarStatsViewModel(
            _selectedCarIdentity ?? _backendCar.Rad.FileName,
            _backendCar.Stats.Name,
            RadpackReader.IsArchiveId(_selectedCarIdentity ?? _backendCar.Rad.FileName)
                ? GarageView.SavedCategory
                : _currentCollection.ToString(),
            switsLevel,
            accel,
            (float)_backendCar.Stats.Dishandle,
            powerloss,
            strength,
            health,
            airs,
            hglide,
            ab
        )
        {
            Author = _selectedCarAuthor,
            Class = _backendCar.Rad.Stats.Class
        };
    }

    internal string? CurrentIdentity()
        => _selectedCarIdentity ?? _backendCar?.Rad.FileName;

    // ── Paint ─────────────────────────────────────────────────────────

    private void MoveSection(int delta, bool wrap)
    {
        var count = (int)GarageCustomizeSection.Wheels + 1;
        var index = (int)UiState.Garage.Section.Value + delta;
        SetCustomizeTab((GarageCustomizeSection)(wrap ? (index + count) % count : Math.Clamp(index, 0, count - 1)));
    }

    private void SetCustomizeTab(GarageCustomizeSection section)
    {
        var state = UiState.Garage;
        _painting = false;
        SetPreview(false, false);
        FlushThumbnailChanges();
        FlushSaves();
        if (state.NamingPaintPreset.Value
            || FocusManager.FocusedNode is Component { Name: "Garage paint preset dropdown" })
            FocusManager.ClearFocus();
        state.NamingPaintPreset.Value = false;
        state.Section.Value = section;
        state.CustomizeTabsFocused.Value = false;
        state.InventoryStatus.Value = SignedOutStatus;
        _slot = _openSlot = null;
        UpdateWheelSlots();
        PushSectionControls();
        state.ControlCursor.Value = 0;

        if (section is GarageCustomizeSection.Paint or GarageCustomizeSection.Wheels)
            _ = PrefetchItemsAsync(
                CosmeticInventory.Items.Where(item => CategoryOf(item.Kind).Section == section
                                                      && (item.Kind != CosmeticKind.Skin
                                                          || CurrentIdentity() is not { } identity
                                                          || SkinFitsCar(item, identity))
                )
            );
    }

    private void UpdateWheelSlots()
    {
        if (_backendCar is not { } car || CurrentIdentity() is not { } id)
            return;

        // Swapped wheel assets replace the car's wheels, so there is nothing of the stock set to edit.
        if (car.Cosmetics.WheelAsset is { } asset && ContentCache.IsPrepared(asset))
        {
            _hasCustomWheels = false;
            _wheelSlots = [];

            return;
        }

        var style = CarWheels.Get(id);
        _hasCustomWheels = CarWheels.HasCustomMeshes(car.Rad);
        _originalWheels = style.OriginalWheels || !_hasCustomWheels;
        var slots = CarWheels.Slots(car.Rad).Select(slot => new UiState.GarageColorSlot(slot.Slot, slot.Color)).ToList();
        var rims = CarWheels.RimSlots(car.Rad);
        slots.AddRange(
            rims.Select((rim, index) => new UiState.GarageColorSlot(
                    rim.Slot,
                    rim.Color,
                    rims.Count == 1 ? "Rim Color" : $"Rim Color {index + 1}"
                )
        )
        );
        _wheelSlots = slots;
    }

    private void SetWheelStyle(bool original)
    {
        if (_backendCar is not { } car || CurrentIdentity() is not { } id)
            return;
        var style = CarWheels.Get(id);
        style.OriginalWheels = original && CarWheels.HasCustomMeshes(car.Rad);
        CarWheels.Set(id, style);
        RefreshWheelMeshes(car, id);
        UpdateWheelSlots();
    }

    private void PushColorSlots()
    {
        var rad = _backendCar?.Rad;
        UiState.Garage.ColorSlots.Value = rad is null
            ? []
            : CarPaint
                .Slots(rad)
                .Select(slot => new UiState.GarageColorSlot(slot.Slot, slot.Color))
                .ToArray();
        UiState.Garage.PaintPresets.Value = CurrentIdentity() is { Length: > 0 } identity
            ? CarPaint.GetPresets(identity) : [];
        UiState.Garage.PaintPresetIndex.Value = -1;

        UpdateWheelSlots();
        PushSectionControls();
        UiState.Garage.ControlCursor.Value = 0;
    }

    private void ApplyPaintPreset(int index)
    {
        var state = UiState.Garage;
        var presets = state.PaintPresets.Value;

        if (state.EditingWheels
            || (uint)index >= (uint)presets.Count
            || _backendCar is not { } car
            || CurrentIdentity() is not { Length: > 0 } identity)
            return;

        CarPaint.ApplyPreset(car.Rad, identity, presets[index]);
        foreach (var color in CarPaint.Slots(car.Rad))
            state.ColorSlots.Value.First(slot => slot.Slot == color.Slot).Set(color.Color);
        state.CustomizeTabsFocused.Value = false;
        state.ControlCursor.Value = UiState.GarageState.PaintPresetControl;
        state.PaintPresetIndex.Value = index;
        RefreshPreviewPaint(car);
        MarkCarThumbnailChanged(car, identity);
    }

    private string? SavePaintPreset(string name)
    {
        if (_backendCar is not { } car || CurrentIdentity() is not { Length: > 0 } identity)
            return "Choose a car before saving a preset.";
        if (CarPaint.SavePreset(car.Rad, identity, name) is { } error)
            return error;

        var state = UiState.Garage;
        state.PaintPresets.Value = CarPaint.GetPresets(identity);
        state.PaintPresetIndex.Value = state.PaintPresets.Value.Count - 1;
        state.NamingPaintPreset.Value = false;
        state.ControlCursor.Value = 0;
        FocusManager.ClearFocus();

        return null;
    }

    private void SetWheelColor(BackendCar car, string id, int slot, Color3 color)
    {
        var style = CarWheels.Get(id);

        if (slot >= CarPaint.SlotCount)
        {
            var group = slot - CarPaint.SlotCount;
            var colors = style.RimColors ?? [];
            if (group >= colors.Length)
                Array.Resize(ref colors, group + 1);
            colors[group] = color;
            style.RimColors = colors;
        }
        else
        {
            var colors = new Color3?[CarPaint.SlotCount];
            if (style.Colors is { } saved)
                Array.Copy(saved, colors, Math.Min(saved.Length, colors.Length));
            colors[slot] = color;
            style.Colors = colors;
        }

        CarWheels.Set(id, style);
        RefreshWheelMeshes(car, id);
    }

    private void SetBodyColor(BackendCar car, string identity, int slot, Color3 color)
    {
        UiState.Garage.PaintPresetIndex.Value = -1;
        CarPaint.Set(identity, slot, color);
        CarPaint.Apply(car.Rad, identity);
        RefreshPreviewPaint(car);
        MarkCarThumbnailChanged(car, identity);
    }

    private void ResetColors()
    {
        if (_backendCar is not { } car || CurrentIdentity() is not { Length: > 0 } identity)
            return;

        if (UiState.Garage.EditingWheels)
        {
            var style = CarWheels.Get(identity);
            if (!_originalWheels)
                style.Colors = [];

            if (CarWheels.RimSlots(car.Rad).Count > 0)
            {
                style.RimColor = null;
                style.RimColors = null;
            }

            CarWheels.Set(identity, style);
            RefreshWheelMeshes(car, identity);
            UpdateWheelSlots();

            return;
        }

        CarPaint.Reset(identity);
        CarPaint.Apply(car.Rad, identity);
        PushColorSlots();
        RefreshPreviewPaint(car);
        MarkCarThumbnailChanged(car, identity);
    }

    private void MarkCarThumbnailChanged(BackendCar car, string id)
    {
        _changedCarThumbnails[id] = car.Rad;
        _lastPaintChange = System.Environment.TickCount64;
    }

    private void FlushThumbnailChanges()
    {
        foreach (var (id, rad) in _changedCarThumbnails)
        {
            CarThumbnails.Invalidate(id);
            if (UiState.Garage.Page.Value == GaragePage.Cars || _quickSelect && _visualOf is null)
                CarThumbnails.Request(id, rad);
        }

        _changedCarThumbnails.Clear();
    }

    public void FinishPaintInteraction()
    {
        if (!_painting)
            return;
        _painting = false;
        FlushThumbnailChanges();
    }

    internal bool InventoryCoversScene => !_quickSelect
                                          && UiState.Garage.Page.Value == GaragePage.Inventory
                                          && UiState.Garage.Inspection.Value == null;

    private IReadOnlyList<GarageControl>? _wheelThumbnailControls;
    private long _nextWheelCheck;

    public void RenderThumbnails(NFMWorld.Graphics.ICommandBuffer cb)
    {
        if (_painting)
            return;
        if (System.Environment.TickCount64 - _lastPaintChange >= 150)
            FlushThumbnailChanges();

        if (_changedCarThumbnails.Count > 0)
            return;
        var previewIdentity = _quickSelect && _visualOf is null && UiState.Garage.Page.Value == GaragePage.Colors
            ? CurrentIdentity() : null;
        if (previewIdentity is not null && _backendCar is { } previewCar)
            CarThumbnails.Request(previewIdentity, previewCar.Rad);

        if (UiState.Garage.Page.Value == GaragePage.Cars)
        {
            var shown = GarageView.VisibleCollections()
                .SelectMany(collection => collection.Cars)
                .Select(car => ThumbnailKey(car.FileName)).ToHashSet(StringComparer.OrdinalIgnoreCase);

            if (_backendCar is { } car && CurrentIdentity() is { } identity)
            {
                // The selected-car panel stays visible when the grid filters this car out.
                shown.Add(ThumbnailKey(identity));
                RequestThumbnail(identity, car.Rad);
            }

            CarThumbnails.RenderPending(cb, shown.Contains);
        }
        else if (ShowingItems && _backendCar is { } itemCar)
        {
            var controls = UiState.Garage.SectionControls.Value;
            var now = System.Environment.TickCount64;

            if (!ReferenceEquals(controls, _wheelThumbnailControls) || now >= _nextWheelCheck)
            {
                _wheelThumbnailControls = controls;
                _nextWheelCheck = now + 500;
                foreach (var control in controls)
                    if (control.Item is { Kind: CosmeticKind.Wheel } wheel)
                        CarThumbnails.RequestWheelAsset(wheel.Value, itemCar.Rad);
            }

            CarThumbnails.RenderPending(
                cb,
                key => key == previewIdentity
                       || CarThumbnails.IsWheelAssetKey(key)
                       || CarThumbnails.IsItemKey(key)
            );
        }
        else
            CarThumbnails.RenderPending(cb, key => key == previewIdentity);
    }

    private static GarageControl? SelectedControl()
    {
        var state = UiState.Garage;
        var index = state.ControlCursor.Value;

        return index >= 0 && index < state.SectionControls.Value.Count ? state.SectionControls.Value[index] : null;
    }

    private static bool CanAdjustSelectedColor()
        => !UiState.Garage.CustomizeTabsFocused.Value
           && SelectedControl()?.Kind
           == GarageControlKind.Channel
           && !FocusManager.IsEditingText;

    private void StartColorScrub(int direction, bool shift)
    {
        _colorScrubDirection = direction;
        _colorScrubShift = shift;
        _nextColorScrubAt = System.Environment.TickCount64 + 40;
    }

    private void StopColorScrub()
    {
        _colorScrubDirection = 0;
        _colorScrubShift = false;
        _nextColorScrubAt = 0;
    }

    /// <summary>
    /// The visible car already copied the rad's polys when its visual was built, so a
    /// repaint has to be pushed into that mesh. Without a visible car the rad change alone
    /// is enough: the next visual is built from the painted polys.
    /// </summary>
    private void RefreshPreviewPaint(BackendCar car)
    {
        if (_visualOf?.Invoke(car) is not { } visual)
            return;

        var polys = visual.Mesh.Polys;
        var source = car.Rad.Polys;
        var count = Math.Min(polys.Length, source.Length);

        for (var i = 0; i < count; i++)
        {
            if (polys[i].Color.Equals(source[i].Color))
                continue;

            polys[i] = polys[i] with { Color = source[i].Color };
        }

        visual.Mesh.RebuildMesh();
    }

    private void CancelSavedCarsLoad()
    {
        _savedCarsCancellation?.Cancel();
        _savedCarsCancellation?.Dispose();
        _savedCarsCancellation = null;
    }

    private async Task LoadSavedCarsAsync()
    {
        CancelSavedCarsLoad();
        _savedCarsCancellation = new CancellationTokenSource();
        var ct = _savedCarsCancellation.Token;
        var selectionGeneration = _onlineGeneration;
        var all = ShowsAll(UiState.Garage.Category.Value);
        CarCollectionViewModel[] local = all
            ? UiState.Garage.Collections.Value.Where(group => group.Cars.All(car => !car.SavedAssetId.HasValue)).ToArray()
            : [];
        var validateSelection = CurrentIdentity() is { } identity && RadpackReader.IsArchiveId(identity);
        if (validateSelection)
            _selectionReady = false;

        var signedIn = GameSparker.AccountManager.LoggedIn;
        var status = !all && !signedIn ? "Sign in to see your saved cars." : "";
        SavedAssetEntry[] saved = [];

        if (signedIn)
        {
            using var loading = LoadingWork.Begin("Loading saved cars...");
            if (!all)
                UiState.Garage.OnlineStatus.Value = "Loading saved cars...";

            try
            {
                saved = await GameSparker.AccountManager.ListSavedAssetsAsync(AssetKind.Car, ct);
            }
            catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or System.Text.Json.JsonException)
            {
                status = "Could not load your saved cars.";
            }
        }

        await LoadingWork.NextFrame;

        if (ct.IsCancellationRequested)
            return;

        if ((_roleFilter ?? RoleView) is not null && saved.Length > 0)
        {
            using var loading = LoadingWork.Begin("Checking saved cars...");
            UiState.Garage.OnlineStatus.Value = "Checking which saved cars suit this gamemode...";

            try
            {
                await CheckRolesAsync(
                    [
                        .. saved.Where(entry => ContentHashes.IsCanonical(entry.Asset.ContentHash))
                        .Select(entry => entry.Reference)
                        .Where(AllowsCar)
                    ],
                    RoleView,
                    ct
                );
            }
            catch (OperationCanceledException)
            {
                return;
            }

            await LoadingWork.NextFrame;

            if (ct.IsCancellationRequested)
                return;
        }

        if (status.Length == 0)
            status = FilterNote;

        var cars = saved
            .Where(entry => ContentHashes.IsCanonical(entry.Asset.ContentHash) && IsShown(entry.Reference))
            .DistinctBy(entry => entry.Reference, StringComparer.OrdinalIgnoreCase)
            .Select(entry => ArchiveCarView(entry.Asset, entry.Reference) with
            {
                SavedAssetId = entry.Asset.Id,
                SavedCategory = entry.Category
            }).ToArray();

        var savedGroups = GroupSavedCars(cars);

        if (all)
        {
            var savedIds = cars.Select(car => car.FileName).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var installedGroups = local.Select(group => group.Cars.Any(car => savedIds.Contains(car.FileName))
                ? group with { Cars = group.Cars.Where(car => !savedIds.Contains(car.FileName)).ToArray() }
                    : group)
                .Where(group => group.Cars.Count > 0);
            UiState.Garage.Collections.Value = [.. installedGroups, .. savedGroups];
        }
        else
            UiState.Garage.Collections.Value = savedGroups;

        if (selectionGeneration != _onlineGeneration)
            return;

        UiState.Garage.OnlineStatus.Value = status;
        if (validateSelection)
            _selectionReady = _backendCar is not null
                              && UiState.Garage.Collections.Value
                .SelectMany(group => group.Cars).Any(car => car.FileName == CurrentIdentity());
    }

    private static CarCollectionViewModel[] GroupSavedCars(IEnumerable<CarStatsViewModel> cars)
        => [.. cars.GroupBy(
            car => string.IsNullOrEmpty(car.SavedCategory) ? "Uncategorized" : car.SavedCategory,
            StringComparer.OrdinalIgnoreCase
        )
            .OrderBy(group => group.Key, StringComparer.OrdinalIgnoreCase)
            .Select(group => new CarCollectionViewModel(
                    group.Key!,
                    group.OrderBy(car => car.Name, StringComparer.OrdinalIgnoreCase).ToArray()
                )
            )];

    private async Task<string?> UpdateSavedCarAsync(int assetId, string? category)
    {
        var account = GameSparker.AccountManager;
        var token = account.ActiveAccount?.Token;
        var session = _savedCarSession;

        try
        {
            if (category is null)
                await account.SetSavedAssetAsync(assetId, false, CancellationToken.None);
            else
                await account.CategorizeSavedCarAsync(assetId, category, CancellationToken.None);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or InvalidOperationException)
        {
            await LoadingWork.NextFrame;

            return ex.Message;
        }

        await LoadingWork.NextFrame;

        if (_savedCarSession != session || account.ActiveAccount?.Token != token)
            return null;

        if (ShowsAll(UiState.Garage.Category.Value))
        {
            _ = LoadSavedCarsAsync();

            return null;
        }

        if (UiState.Garage.Category.Value != GarageView.SavedCategory)
            return null;

        var cars = UiState.Garage.Collections.Value.SelectMany(group => group.Cars).ToArray();

        if (category is null)
        {
            if (cars.Any(car => car.SavedAssetId == assetId && car.FileName == CurrentIdentity()))
                _selectionReady = false;
            UiState.Garage.Collections.Value = GroupSavedCars(cars.Where(car => car.SavedAssetId != assetId));
        }
        else
        {
            UiState.Garage.Collections.Value = GroupSavedCars(cars.Select(car => car.SavedAssetId == assetId
                ? car with { SavedCategory = category }
                : car));
        }

        return null;
    }

    private static CarStatsViewModel ArchiveCarView(RemoteAsset asset, string identity)
        => new(
            identity,
            asset.Name,
            MultiplayerContentPolicy.IsStockCar(identity) ? nameof(Collection.NFMM) : GarageView.SavedCategory,
            0,
            0,
            0,
            0,
            0,
            0,
            0,
            0,
            0
        )
        {
            Author = RadpackReader.IsArchiveId(identity) ? asset.AuthorByline : null,
            Tags = asset.Tags
        };

    private async void SearchOnline(string query)
    {
        if (_carRestriction?.ListPublicId is not { } publicId)
            return;

        using var loading = LoadingWork.Begin("Searching archive...");
        _onlineCancellation?.Cancel();
        _onlineCancellation?.Dispose();
        _onlineCancellation = new CancellationTokenSource();
        var cancellation = _onlineCancellation;
        var generation = ++_onlineGeneration;
        UiState.Garage.OnlineStatus.Value = "Searching...";

        try
        {
            var members = await Content.Value.ListAssetsAsync(publicId, cancellation.Token);

            await LoadingWork.NextFrame;

            if (generation != _onlineGeneration)
                return;

            if ((_roleFilter ?? RoleView) is not null)
            {
                UiState.Garage.OnlineStatus.Value = "Checking which cars suit this gamemode...";
                await CheckRolesAsync(
                    [
                        .. members.Select(item => MultiplayerCarLists.MemberIdentity(item.ContentHash, item.StockGameId))
                        .OfType<string>()
                        .Where(identity => _carRestriction.Allows(identity))
                    ],
                    RoleView,
                    cancellation.Token
                );
                await LoadingWork.NextFrame;

                if (generation != _onlineGeneration)
                    return;
            }

            var nameQuery = query.Trim();
            var creator = ArchiveUsername.FromSearchQuery(nameQuery);
            var normalizedCreator = creator is null ? null : ArchiveUsername.Normalize(creator);
            var results = members
                .Select(
                    item => (Asset: item, Identity: MultiplayerCarLists.MemberIdentity(item.ContentHash, item.StockGameId))
                )
                .Where(pair => pair.Identity is { } identity && IsShown(identity))
                .Where(pair => normalizedCreator is not null
                    ? ArchiveUsername.Matches(pair.Asset.Author, normalizedCreator)
                    : pair.Asset.Name.Contains(nameQuery, StringComparison.OrdinalIgnoreCase))
                .Select(pair => (pair.Asset, Identity: pair.Identity!))
                .DistinctBy(pair => pair.Identity, StringComparer.Ordinal)
                .ToArray();

            await LoadingWork.NextFrame;

            if (generation != _onlineGeneration)
                return;

            var cars = results.Select(pair => ArchiveCarView(pair.Asset, pair.Identity)).ToArray();

            UiState.Garage.Collections.Value = [new CarCollectionViewModel(GarageView.PoolCategory, cars)];
            if (_backendCar is not null
                && CurrentIdentity() is { } current
                && AllowsCar(current))
                _selectionReady = true;
            UiState.Garage.OnlineStatus.Value = cars.Length == 0
                ? "This pool has no cars to show."
                : $"{cars.Length} car(s) in this pool. Select one to preview it. {FilterNote}".TrimEnd();
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException)
        {
            await LoadingWork.NextFrame;
            if (generation == _onlineGeneration)
                UiState.Garage.OnlineStatus.Value = $"Could not search the archive: {ex.Message}";
        }
    }

    /// <summary>
    /// Downloads and verifies a selected public car, then previews it. The previously committed
    /// car stays untouched until SELECT CAR, so a failed download changes nothing.
    /// </summary>
    private async Task PrepareOnlineCarAsync(string hashOrIdentity)
    {
        using var loading = LoadingWork.Begin("Loading car...");
        _onlineCancellation?.Cancel();
        _onlineCancellation?.Dispose();
        _onlineCancellation = new CancellationTokenSource();
        var cancellation = _onlineCancellation.Token;
        var generation = ++_onlineGeneration;
        UiState.Garage.OnlineStatus.Value = "";
        _selectionReady = false;

        // Keep the published author on the preview: the committed car has no other memory of it.
        var author = UiState.Garage.Collections.Value
            .SelectMany(collection => collection.Cars)
            .FirstOrDefault(car => car.FileName.Equals(hashOrIdentity, StringComparison.OrdinalIgnoreCase))
            ?.Author;

        ContentPrepareResult result;

        try
        {
            result = await Task.Run(
                () => ContentCache.PrepareAsync(Content.Value, hashOrIdentity, AssetKind.Car, cancellation),
                cancellation
            );
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            await LoadingWork.NextFrame;
            if (generation == _onlineGeneration)
                UiState.Garage.OnlineStatus.Value = $"Could not load the car: {ex.Message}";

            return;
        }

        await LoadingWork.NextFrame;

        if (cancellation.IsCancellationRequested || generation != _onlineGeneration)
            return;

        if (!result.Ok)
        {
            UiState.Garage.OnlineStatus.Value = result.Error ?? "That car could not be prepared.";

            return;
        }

        // A bare hash reaches here from a typed id; both forms resolve to the same identity.
        var identity = RadpackReader.Identity(
            RadpackReader.IsArchiveId(hashOrIdentity) ? hashOrIdentity : RadpackReader.ArchivePrefix + hashOrIdentity
        );

        if ((UiState.Garage.Category.Value == GarageView.SavedCategory || ShowsAll(UiState.Garage.Category.Value))
            && UiState.Garage.Collections.Value.SelectMany(group => group.Cars).All(car => car.FileName != identity))
            return;
        var (_, rad) = BackendGameSparker.GetCar(identity);

        if (rad is null)
        {
            UiState.Garage.OnlineStatus.Value = "The downloaded car could not be read.";

            return;
        }

        _cars = new UnlimitedArray<Rad3d>();
        _cars.Add(rad);
        _selectedCarIdx = 0;
        _currentCollection = Collection.User;
        _selectedCarIdentity = identity;
        _selectedCarAuthor = author;
        _selectionReady = true;
        UiState.Garage.OnlineStatus.Value = "";
        SetupCurrentCar();
    }

    private void SelectedCar()
    {
        if (!_selectionReady || _backendCar is null)
        {
            UiState.Garage.OnlineStatus.Value = "That car is not ready yet.";

            return;
        }

        if (CarSelected == null)
            throw new ArgumentNullException(nameof(CarSelected), "Attempted to invoke CarSelected, but it was null.");

        var identity = _selectedCarIdentity ?? _backendCar.Rad.FileName;

        if (_carFilter?.Invoke(identity) == false)
        {
            UiState.Garage.OnlineStatus.Value = "That car is unavailable here.";

            return;
        }

        if (_getSelectionError?.Invoke(identity) is { } error)
        {
            UiState.Garage.OnlineStatus.Value = error;

            return;
        }

        FlushSaves();
        if (_ownCar)
            MenuHistory.Remember(car: identity);
        SetPage(GaragePage.Home);
        CarSelected.Invoke(this, _backendCar!.Rad);
    }

    private void SelectionCancelled()
    {
        if (CarSelectionCancelled == null)
            throw new ArgumentNullException(nameof(CarSelected), "Attempted to invoke CarSelectionCancelled, but it was null.");
        FlushSaves();
        CarSelectionCancelled.Invoke(this, EventArgs.Empty);
    }
}
