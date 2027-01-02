using NFMWorld.Accounts;
using NFMWorld.DriverInterface;
using NFMWorld.Reactor;
using NFMWorld.UI.Routes;
using NFMWorld.UI.ViewModels;
using NFMWorldLibrary.Backend;
using NFMWorldLibrary.Content;
using NFMWorldLibrary.Cosmetics;
using NFMWorldLibrary.Radpack;
using NFMWorldLibrary.Util;

namespace NFMWorld.Gameplay;

internal sealed partial class GarageController
{
    private static readonly string[] ShapeNames =
        ["Solid", "Front to back", "Left to right", "Center out", "Radial", "Top to bottom"];

    // Styles that need no item still get a tile.
    private static readonly CosmeticItem ShinyPaint = Free("Shiny Paint", CosmeticKind.Coat, nameof(PaintCoat.Shiny));
    private static readonly CosmeticItem RibbonTrail = Free("Ribbon Trail", CosmeticKind.Trail, nameof(TrailStyle.Ribbon));

    private readonly List<GarageControl> _tiles = [];

    /// <summary>The slots of the customize tab, and the options of the selected one.</summary>
    private readonly List<GarageControl> _rows = [];
    private readonly List<GarageControl> _options = [];

    /// <summary>The slot whose options are showing, and the one whose items are.</summary>
    private string? _slot;
    private string? _openSlot;
    private bool _previewTrail;
    private bool _previewWasted;
    private CancellationTokenSource? _wheelSelectCancellation;
    private CancellationTokenSource? _skinSelectCancellation;
    private ShopEntry[] _shop = [];
    private int? _confirmBuy;
    private bool _buying;
    private bool _achievementsOnly;
    private AchievementEntry[] _achievements = [];

    private const long DoubleClickMs = 500;
    private (string? Id, long At) _lastClick;
    private long _confirmAt;

    /// <summary>The item last picked per control, which tells apart items that look the same.</summary>
    private readonly Dictionary<string, int> _picked = new();

    private sealed record Option(CosmeticItem? Item, Action<CarCosmetics> Apply);

    private static CosmeticItem Free(string name, CosmeticKind kind, string value)
        => new(0, name, kind, value, [], false, ItemRarity.Common);

    private static void FlushSaves()
    {
        CarPaint.Flush();
        CarCosmeticsStore.Flush();
    }

    private async Task PrepareEquippedCosmeticsAsync(BackendCar car, string id)
    {
        var skin = car.Cosmetics.Skin;
        var skinPending = skin is not null && CarSkins.IsArchiveSkin(skin) && !ContentCache.IsPrepared(skin);
        var wheel = car.Cosmetics.WheelAsset;
        var wheelPending = wheel is not null && !ContentCache.IsPrepared(wheel);

        if (!skinPending && !wheelPending)
            return;

        await Task.WhenAll(
            WheelPrefetch.PrepareAsync([car.Cosmetics]),
            SkinPrefetch.PrepareAsync([car.Cosmetics])
        );
        await LoadingWork.NextFrame;

        if (_backendCar != car)
            return;

        if (_inspectionSession != null)
        {
            _refreshAfterInspection = true;

            return;
        }

        // An archive skin changes the body, so the whole preview car is rebuilt once it arrives.
        if (skinPending && skin is not null && ContentCache.IsPrepared(skin))
        {
            SetupCurrentCar(force: true);

            return;
        }

        if (wheelPending && wheel is not null && ContentCache.IsPrepared(wheel))
        {
            RefreshWheelMeshes(car, id);
            UpdateWheelSlots();
            RefreshList();
        }
    }

    private void RefreshWheelMeshes(BackendCar car, string id)
    {
        CarPaint.Apply(car.Rad, id);
        _visualOf?.Invoke(car)?.RebuildWheels();
        MarkCarThumbnailChanged(car, id);
    }

    /// <summary>Changes the saved choices, keeping any the player cannot currently wear.</summary>
    private void Edit(BackendCar car, string id, Action<CarCosmetics> change)
    {
        var saved = CarCosmeticsStore.GetSaved(id);
        change(saved);
        CarCosmeticsStore.Set(id, saved);
        car.Cosmetics = CarCosmeticsStore.Get(id);
        _visualOf?.Invoke(car)?.RefreshCosmetics();
        MarkCarThumbnailChanged(car, id);
    }

    private void SetPreview(bool trail, bool wasted)
    {
        var endedTrail = _previewTrail && !trail;
        var endedWasted = _previewWasted && !wasted;
        _previewTrail = trail;
        _previewWasted = wasted;

        if (_backendCar is not { } car || _visualOf?.Invoke(car) is not { } visual)
            return;

        visual.PreviewTrail = trail;
        visual.PreviewWasted = wasted;

        if (endedWasted)
        {
            visual.VisuallyWasted = false;
            visual.Flames.Reset();
        }

        // Recreating the effects drops whatever the preview left behind.
        if (endedWasted || endedTrail)
            visual.RefreshCosmetics();
    }

    // ── Inventory ─────────────────────────────────────────────────────

    private static bool ShowingItems => UiState.Garage.Page.Value is GaragePage.Inventory or GaragePage.Colors;

    private static string SignedOutStatus => GameSparker.AccountManager.LoggedIn
        ? "" : "Sign in from the main menu to use the items you own.";

    private static void PushInventorySummary()
    {
        var inventory = CosmeticInventory.Current;
        UiState.Garage.SupporterCode.Value = inventory?.SupporterCode ?? "";
        UiState.Garage.Supporter.Value = inventory?.Supporter ?? false;
        UiState.Garage.MadnessPoints.Value = inventory?.MadnessPoints ?? 0;
    }

    private async Task RefreshInventoryAsync()
    {
        if (!GameSparker.AccountManager.LoggedIn)
            return;

        if (await CosmeticInventory.RefreshAsync(GameSparker.AccountManager) is { } error)
            UiState.Garage.InventoryStatus.Value = $"Could not refresh your inventory: {error}";
    }

    /// <summary>Everything new has been on screen, so it stops being marked.</summary>
    private static void LeaveInventory()
    {
        if (UiState.Garage.Page.Value == GaragePage.Inventory && UiState.Garage.ListingItems)
            _ = CosmeticInventory.MarkAllSeenAsync(GameSparker.AccountManager);
    }

    /// <summary>One click selects a tile, a second uses it: wear, take off, customize with or ask to buy.</summary>
    private void ClickTile(int index)
    {
        var state = UiState.Garage;
        var controls = state.SectionControls.Value;

        if (index < 0 || index >= controls.Count || controls[index] is not { Item: { } item } tile)
            return;

        state.CustomizeTabsFocused.Value = false;
        state.ControlCursor.Value = index;
        var now = System.Environment.TickCount64;

        if (_confirmBuy == item.Id)
        {
            // The rest of a hasty triple click must not buy anything.
            if (now - _confirmAt > DoubleClickMs)
                tile.Activate?.Invoke();

            return;
        }

        // Tiles are rebuilt between clicks, so the pair is matched by id.
        if (_lastClick.Id == tile.Id && now - _lastClick.At <= DoubleClickMs)
        {
            _lastClick = default;
            tile.Activate?.Invoke();

            return;
        }

        _lastClick = (tile.Id, now);
    }

    private void OnInventoryChanged()
    {
        UiState.Garage.ItemMenu.Value = null;

        if (_inspectionSession != null)
        {
            _refreshAfterInspection = true;

            return;
        }

        PushInventorySummary();

        if (_ownCar && _backendCar is { } car && CurrentIdentity() is { Length: > 0 } id)
            ReapplyCosmetics(car, id);

        if (!ShowingItems)
            return;

        RefreshList();
        _ = PrefetchItemsAsync(CosmeticInventory.Items);
    }

    private void ReapplyCosmetics(BackendCar car, string id)
    {
        var next = CarCosmeticsStore.Get(id);

        if (next.Skin != car.Cosmetics.Skin
            || (next.Skin is { } archiveSkin
                && CarSkins.IsArchiveSkin(archiveSkin)
                && car.Rad.SkinWheels is null
                && CarSkins.ReadArchive(archiveSkin) is not null))
        {
            SetupCurrentCar(force: true);

            return;
        }

        car.Cosmetics = next;
        _visualOf?.Invoke(car)?.RefreshCosmetics();
        RefreshWheelMeshes(car, id);
        UpdateWheelSlots();
        _ = PrepareEquippedCosmeticsAsync(car, id);
    }

    /// <summary>Downloads archive wheel and skin items so that their tiles can show a picture.</summary>
    private async Task PrefetchItemsAsync(IEnumerable<CosmeticItem> items)
    {
        var list = items as IReadOnlyCollection<CosmeticItem> ?? items.ToArray();
        var wheels = list
            .Where(item => item.Kind == CosmeticKind.Wheel && !ContentCache.IsPrepared(item.Value))
            .Select(item => new CarCosmetics { WheelAsset = item.Value })
            .ToArray();
        var skins = list
            .Select(SkinPrefetch.ArchiveSkinOf)
            .OfType<string>()
            .Where(skin => !ContentCache.IsPrepared(skin))
            .Select(skin => new CarCosmetics { Skin = skin })
            .ToArray();

        if (wheels.Length == 0 && skins.Length == 0)
            return;

        await Task.WhenAll(WheelPrefetch.PrepareAsync(wheels), SkinPrefetch.PrepareAsync(skins));
        await LoadingWork.NextFrame;

        if (ShowingItems)
            RefreshList();
    }

    private void SetInventoryTab(GarageInventoryTab tab)
    {
        CloseInspection();
        var state = UiState.Garage;
        _confirmBuy = null;
        if (tab == GarageInventoryTab.Shop)
            state.ShopCategory.Value = GarageInventoryTab.All;
        state.InventoryTab.Value = tab;
        state.InventoryStatus.Value = GameSparker.AccountManager.LoggedIn
            ? "" : "Sign in from the main menu to see the items you own.";
        state.CustomizeTabsFocused.Value = false;
        PushSectionControls();
        state.ControlCursor.Value = 0;

        if (tab is GarageInventoryTab.All or GarageInventoryTab.Paint or GarageInventoryTab.Wheels)
            _ = PrefetchItemsAsync(
                CosmeticInventory.Items.Where(item => tab == GarageInventoryTab.All || CategoryOf(item.Kind).Tab == tab)
            );
        else if (tab == GarageInventoryTab.Shop)
            _ = LoadShopAsync();
        else if (tab == GarageInventoryTab.Achievements)
            _ = LoadAchievementsAsync();
    }

    private void SelectItemCategory(GarageInventoryTab tab)
    {
        var state = UiState.Garage;

        if (state.InventoryTab.Value != GarageInventoryTab.Shop)
        {
            SetInventoryTab(tab);

            return;
        }

        CloseInspection();
        _lastClick = default;
        if (_confirmBuy != null)
            state.InventoryStatus.Value = "";
        _confirmBuy = null;
        state.ShopCategory.Value = tab;
        state.CustomizeTabsFocused.Value = false;
        PushSectionControls();
        state.ControlCursor.Value = 0;
    }

    private void MoveInventoryTab(int delta)
    {
        SelectItemCategory(
            (GarageInventoryTab)Cycle(
                (int)UiState.Garage.ItemCategory,
                delta,
                (int)GarageInventoryTab.Wheels + 1
            )
        );
        UiState.Garage.CustomizeTabsFocused.Value = true;
    }

    private void InventoryKey(Key key)
    {
        var state = UiState.Garage;

        if (state.ItemMenu.Value is { } item)
        {
            state.ItemMenu.Value = null;
            if (key is Key.Enter or Key.Space)
                Inspect(item);

            return;
        }

        if (state.Inspection.Value != null)
        {
            if (FocusManager.FocusedNode is Component { Name: "Inspection car" } dropdown
                && _paintPresetNavigation.HandleKey(dropdown, key))
                return;
            if (key == Key.Escape)
                CloseInspection();
            else if (key is Key.Left or Key.Right)
                CycleInspection(key == Key.Left ? -1 : 1);

            return;
        }

        if (key == Key.Space
            && state.BrowsingItems
            && !state.CustomizeTabsFocused.Value
            && SelectedControl() is { Item: not null } tile)
        {
            Inspect(tile);

            return;
        }

        if (key == Key.Escape)
        {
            SetPage(_quickSelect ? GaragePage.Cars : GaragePage.Home);

            return;
        }

        if (key == Key.Tab)
        {
            if (state.HasTabs)
                MoveInventoryTab(1);

            return;
        }

        if (state.CustomizeTabsFocused.Value)
        {
            var count = state.SectionControls.Value.Count;

            if (key is Key.Left or Key.Right)
                MoveInventoryTab(key == Key.Right ? 1 : -1);
            else if (key is Key.Up or Key.Down or Key.Enter && count > 0)
            {
                state.CustomizeTabsFocused.Value = false;
                state.ControlCursor.Value = key == Key.Up ? count - 1 : 0;
            }

            return;
        }

        ControlKey(key);
    }

    /// <summary>Moves through and uses the slots or tiles and their options.</summary>
    private void ControlKey(Key key)
    {
        var state = UiState.Garage;
        var controls = state.SectionControls.Value;
        var index = state.ControlCursor.Value;

        if (index < 0 || index >= controls.Count)
        {
            if (key is Key.Up or Key.Down)
                state.CustomizeTabsFocused.Value = state.HasTabs;

            return;
        }

        var main = state.MainControlCount;

        if (controls[index].Kind == GarageControlKind.Tile && key is (Key.Left or Key.Right or Key.Up or Key.Down))
        {
            MoveTile(key, index, main, controls.Count);

            return;
        }

        switch (key)
        {
            case Key.Up when index == 0:
                LeaveControlsUpwards();

                break;
            case Key.Up when index == main && state.Page.Value == GaragePage.Colors && _openSlot is null && _slot is { } slot:
                SelectControl(slot);

                break;
            case Key.Down when index == controls.Count - 1 || index == main - 1:
                state.CustomizeTabsFocused.Value = state.HasTabs;

                break;
            case Key.Up or Key.Down:
                state.ControlCursor.Value += key == Key.Up ? -1 : 1;
                SyncSlot();

                break;
            case Key.Enter:
                controls[index].Activate?.Invoke();

                break;
            case Key.Right when controls[index].Kind == GarageControlKind.Slot:
                if (controls.Count > main)
                    state.ControlCursor.Value = main;

                break;
            case Key.Left or Key.Right:
                controls[index].Adjust?.Invoke(key == Key.Left ? -1 : 1);

                break;
        }
    }

    /// <summary>To the paint presets above the slots, or else to the tabs.</summary>
    private static void LeaveControlsUpwards()
    {
        var state = UiState.Garage;

        if (state.FirstCustomizeControl < 0)
            state.ControlCursor.Value = -1;
        else
            state.CustomizeTabsFocused.Value = state.HasTabs;
    }

    private void SetCursor(int index)
    {
        UiState.Garage.CustomizeTabsFocused.Value = false;
        UiState.Garage.ControlCursor.Value = index;
        SyncSlot();
    }

    /// <summary>Shows the options of the slot the cursor is on.</summary>
    private void SyncSlot()
    {
        var state = UiState.Garage;
        var controls = state.SectionControls.Value;
        var index = state.ControlCursor.Value;

        if (index < 0
            || index >= controls.Count
            || controls[index] is not { Kind: GarageControlKind.Slot } row
            || row.Id == _slot)
            return;

        _slot = row.Id;
        PushSectionControls();
    }

    private void OpenSlot(string slotId)
    {
        _slot = _openSlot = slotId;
        PushSectionControls();
        var worn = _tiles.Find(tile => tile.Selected);
        if (worn is null || !SelectControl(worn.Id))
            UiState.Garage.ControlCursor.Value = 0;
        UiState.Garage.CustomizeTabsFocused.Value = false;
    }

    private void CloseSlot()
    {
        _openSlot = null;
        PushSectionControls();
        UiState.Garage.CustomizeTabsFocused.Value = false;
        if (_slot is null || !SelectControl(_slot))
            UiState.Garage.ControlCursor.Value = 0;
    }

    private static void MoveTile(Key key, int index, int tiles, int count)
    {
        var columns = GarageView.InventoryColumns;

        switch (key)
        {
            // The options are in the panel to the right.
            case Key.Right when count > tiles && (index == tiles - 1 || index % columns == columns - 1):
                index = tiles;

                break;
            case Key.Left:
                index = Math.Max(0, index - 1);

                break;
            case Key.Right:
                index = Math.Min(tiles - 1, index + 1);

                break;
            case Key.Up when index < columns:
                LeaveControlsUpwards();

                return;
            case Key.Up:
                index -= columns;

                break;
            default:
                // The last row continues into the options, when there are any.
                index = index / columns == (tiles - 1) / columns
                    ? Math.Min(tiles, count - 1)
                    : Math.Min(tiles - 1, index + columns);

                break;
        }

        UiState.Garage.ControlCursor.Value = index;
    }

    private void PushSectionControls()
    {
        var state = UiState.Garage;
        _tiles.Clear();
        _rows.Clear();
        _options.Clear();

        if (state.Page.Value == GaragePage.Inventory)
        {
            switch (state.InventoryTab.Value)
            {
                case GarageInventoryTab.Shop:
                    AddShopControls(_options);

                    break;
                case GarageInventoryTab.Achievements:
                    AddAchievementTiles();
                    state.MainControlCount = _tiles.Count;
                    state.SectionControls.Value = _tiles.ToArray();

                    return;
                default:
                    AddOwnedTiles(state.InventoryTab.Value);

                    break;
            }
        }
        else if (state.Page.Value == GaragePage.Colors
                 && _backendCar is { } car
                 && CurrentIdentity() is { Length: > 0 } id)
        {
            AddSection(state.Section.Value, car, id);

            // Another car may not have the slot that was selected.
            if (_rows.All(row => row.Id != _slot))
            {
                _slot = _openSlot = null;
                _tiles.Clear();
                _rows.Clear();
                _options.Clear();
                AddSection(state.Section.Value, car, id);
            }
        }

        state.OpenSlot.Value = _openSlot is null ? "" : _rows.Find(row => row.Id == _openSlot)?.Title ?? "";

        // Best first; what everybody has goes last.
        GarageControl[] main = _openSlot is null && state.Page.Value == GaragePage.Colors
            ? [.. _rows]
            :
            [
                .. _tiles.OrderBy(tile => tile.Locked)
                .ThenBy(tile => tile.Item!.Id == 0)
                .ThenByDescending(tile => tile.Item!.Rarity)
                .ThenBy(tile => tile.Item!.Kind)
                .ThenBy(tile => tile.Label, StringComparer.OrdinalIgnoreCase)
            ];
        state.MainControlCount = main.Length;
        state.SectionControls.Value = [.. main, .. _options];
    }

    private void AddSection(GarageCustomizeSection section, BackendCar car, string id)
    {
        switch (section)
        {
            case GarageCustomizeSection.Paint:
                AddSkinSlot(car, id);
                foreach (var slot in UiState.Garage.ColorSlots.Value)
                    AddPaintSlots(car, id, slot);
                if (UiState.Garage.HasBodyColors)
                    AddResetColors();

                break;
            case GarageCustomizeSection.Outline:
                AddOutlineSlots(car, id);

                break;
            case GarageCustomizeSection.Trail:
                AddTrailSlots(car, id);

                break;
            case GarageCustomizeSection.Wreck:
                AddWreckSlot(car, id);

                break;
            case GarageCustomizeSection.Wheels:
                AddWheelSlots(car, id);

                break;
        }
    }

    private void AddResetColors() => _rows.Add(new GarageControl
    {
        Kind = GarageControlKind.Button, Id = "Reset colors", Label = "RESET COLORS",
        Activate = () =>
        {
            ResetColors();
            Rebuild("Reset colors");
        }
    });

    /// <summary>
    /// A row of the customizer. The one selected puts its <paramref name="options"/> in the side panel, and
    /// opening it lists <paramref name="items"/>; a slot without items goes to its options instead.
    /// </summary>
    private void AddSlot(
        string slotId,
        string label,
        string value,
        CosmeticItem? item,
        Action? items,
        Action<List<GarageControl>>? options,
        string? group = null,
        string hint = ""
    )
    {
        _slot ??= slotId;
        var controls = new List<GarageControl>();
        options?.Invoke(controls);

        if (_slot == slotId)
            _options.AddRange(controls);
        if (_openSlot == slotId)
            items?.Invoke();

        var title = group is null ? label : $"{group}: {label}";
        _rows.Add(new GarageControl
        {
            Kind = GarageControlKind.Slot, Id = slotId, Label = label, Title = title, Value = value, Item = item,
            Header = group is not null && _rows.All(row => row.Title != group && !row.Title.StartsWith(group + ": "))
                ? group : null,
            Selected = _slot == slotId, Hint = hint,
            Swatches = [.. controls.Where(c => c is { Kind: GarageControlKind.Channel, Channel: 0 }).Select(c => c.Color!)],
            Activate = items is not null ? () => OpenSlot(slotId)
                : controls.Count > 0 ? () => SelectControl(controls[0].Id) : null
        });
    }

    private void AddItemSlot(
        BackendCar car,
        string id,
        string slotId,
        string label,
        string standard,
        List<Option> choices,
        int current,
        Action<List<GarageControl>>? options,
        string? group = null,
        string hint = "",
        Action? applied = null
    ) => AddSlot(
        slotId,
        label,
        choices[current].Item?.Name ?? standard,
        choices[current].Item,
        () => AddTiles(car, id, slotId, choices, current, applied),
        options,
        group,
        hint
    );

    private static (GarageInventoryTab Tab, GarageCustomizeSection Section) CategoryOf(CosmeticKind kind) => kind switch
    {
        CosmeticKind.OutlineColor or CosmeticKind.OutlineGradient or CosmeticKind.Stonecold
            => (GarageInventoryTab.Outline, GarageCustomizeSection.Outline),
        CosmeticKind.Trail or CosmeticKind.SkidMarks or CosmeticKind.DustColor
            => (GarageInventoryTab.Trail, GarageCustomizeSection.Trail),
        CosmeticKind.Wasted => (GarageInventoryTab.Wreck, GarageCustomizeSection.Wreck),
        CosmeticKind.Wheel => (GarageInventoryTab.Wheels, GarageCustomizeSection.Wheels),
        _ => (GarageInventoryTab.Paint, GarageCustomizeSection.Paint)
    };

    private void AddOwnedTiles(GarageInventoryTab tab)
    {
        foreach (var item in CosmeticInventory.Items)
        {
            if (tab != GarageInventoryTab.All && tab != CategoryOf(item.Kind).Tab)
                continue;

            _tiles.Add(new GarageControl
            {
                Kind = GarageControlKind.Tile, Id = $"Item {item.Id}", Label = item.Name, Item = item,
                New = CosmeticInventory.IsNew(item.Id), Hint = "double-click to use it in Customize car",
                Activate = () => CustomizeWith(item)
            });
        }
    }

    /// <summary>Opens the slot of CUSTOMIZE CAR where an owned item is worn.</summary>
    internal void CustomizeWith(CosmeticItem item)
    {
        var section = CategoryOf(item.Kind).Section;

        if (UiState.Garage.Page.Value == GaragePage.Colors)
            SetCustomizeTab(section);
        else
        {
            if (_backendCar is null)
                SetupCurrentCar();
            UiState.Garage.Section.Value = section;
            SetPage(GaragePage.Colors);
        }

        var paint = UiState.Garage.ColorSlots.Value is [var first, ..] ? first.Slot : 0;
        var slot = item.Kind switch
        {
            CosmeticKind.Skin => "Skin",
            CosmeticKind.Coat => $"Paint {paint} type",
            CosmeticKind.ThreeStopGradient => $"Paint {paint} gradient",
            CosmeticKind.Pattern => $"Paint {paint} pattern",
            CosmeticKind.OutlineColor or CosmeticKind.Stonecold => "Outline style",
            CosmeticKind.OutlineGradient => "Outline gradient",
            CosmeticKind.DustColor => "Trail dust",
            CosmeticKind.SkidMarks => "Trail skids",
            CosmeticKind.Trail => "Trail style",
            CosmeticKind.Wasted => "Wreck style",
            _ => "Wheel item"
        };

        if (_rows.Any(row => row.Id == slot))
        {
            OpenSlot(slot);

            if (SelectControl($"Item {item.Id}"))
                return;
            CloseSlot();
        }

        UiState.Garage.InventoryStatus.Value = item.Kind == CosmeticKind.Skin
            ? $"{item.Name} is for another car."
            : $"This car cannot wear {item.Name}.";
    }

    private void RefreshList()
    {
        var state = UiState.Garage;
        var index = state.ControlCursor.Value;
        var controls = state.SectionControls.Value;

        if (index >= 0 && index < controls.Count)
            Rebuild(controls[index].Id);
        else
            PushSectionControls();
    }

    /// <summary>Rebuilds the rows after a structural change and keeps the cursor on the same control.</summary>
    private void Rebuild(string controlId)
    {
        PushSectionControls();

        if (SelectControl(controlId))
            return;

        var state = UiState.Garage;
        var first = state.FirstCustomizeControl;
        state.ControlCursor.Value = Math.Clamp(
            state.ControlCursor.Value,
            first,
            Math.Max(first, state.SectionControls.Value.Count - 1)
        );
    }

    private static bool SelectControl(string controlId)
    {
        var state = UiState.Garage;
        var controls = state.SectionControls.Value;

        for (var i = 0; i < controls.Count; i++)
        {
            if (controls[i].Id != controlId)
                continue;
            state.ControlCursor.Value = i;

            return true;
        }

        return false;
    }

    private GarageControl Choice(string controlId, string label, string value, Action<int> adjust)
    {
        void Change(int delta)
        {
            adjust(delta);
            Rebuild(controlId);
        }

        return new GarageControl
        {
            Kind = GarageControlKind.Choice, Id = controlId, Label = label, Value = value,
            Adjust = Change, Activate = () => Change(1)
        };
    }

    private GarageControl Toggle(string controlId, string label, bool value, Action<bool> set)
    {
        void Change(bool next)
        {
            if (next == value)
                return;
            set(next);
            Rebuild(controlId);
        }

        return new GarageControl
        {
            Kind = GarageControlKind.Toggle, Id = controlId, Label = label, Selected = value,
            Adjust = delta => Change(delta > 0), Activate = () => Change(!value)
        };
    }

    private static void AddColor(
        List<GarageControl> controls,
        string controlId,
        string title,
        Color3 color,
        int minimum,
        Action<Color3> write
    ) => AddColor(controls, controlId, title, new HsbColorState(color, minimum), write);

    private static void AddColor(
        List<GarageControl> controls,
        string controlId,
        string title,
        HsbColorState state,
        Action<Color3> write
    )
    {
        string[] labels = ["Hue", "Saturation", "Brightness"];

        void SetColor(Color3 color)
        {
            color = state.Clamp(color);

            if (color == state.Color)
                return;

            state.Set(color);
            write(color);
        }

        for (var i = 0; i < labels.Length; i++)
        {
            var channel = i;

            void Set(double value)
            {
                state.SetChannel(channel, value);
                write(state.Color);
            }

            controls.Add(new GarageControl
            {
                Kind = GarageControlKind.Channel, Id = controlId + " " + labels[channel], Label = labels[channel],
                Header = channel == 0 ? title : null, Color = state, Channel = channel, SetChannel = Set,
                SetColor = channel == 0 ? SetColor : null,
                Adjust = delta => Set(state.Channel(channel) + delta / 255.0)
            });
        }
    }

    private static int Cycle(int value, int delta, int count) => (value + delta + count) % count;

    private static IEnumerable<CosmeticItem> Owned(CosmeticKind kind)
        => CosmeticInventory.Items.Where(item => item.Kind == kind);

    private static Color3 ItemColorOr(CosmeticItem item, int index, Color3 fallback)
        => index < item.Colors.Length ? PackedColor.Unpack(item.Colors[index]) : fallback;

    /// <summary>
    /// The option showing the item being worn: the one picked here, else one with exactly these
    /// colours, else a dyeable one. Zero when nothing matches.
    /// </summary>
    private int Worn(string key, List<Option> options, Func<CosmeticItem, bool> matches, params Color3?[] colors)
    {
        int exact = 0, dyeable = 0, first = 0;
        var picked = _picked.GetValueOrDefault(key, -1);

        for (var i = 0; i < options.Count; i++)
        {
            if (options[i].Item is not { } item || !matches(item))
                continue;

            var same = true;
            for (var c = 0; same && c < Math.Min(item.Colors.Length, colors.Length); c++)
                same = colors[c] is not { } color || item.Colors[c] == PackedColor.Pack(color);

            if (item.Id == picked && (same || item.Dyeable))
                return i;
            if (first == 0)
                first = i;
            if (same && exact == 0)
                exact = i;
            if (item.Dyeable && dyeable == 0)
                dyeable = i;
        }

        return exact != 0 ? exact : dyeable != 0 ? dyeable : first;
    }

    /// <summary>
    /// A tile per option after the first, which is what taking the worn one off returns to.
    /// </summary>
    private void AddTiles(
        BackendCar car,
        string id,
        string slotId,
        List<Option> options,
        int current,
        Action? applied = null
    )
    {
        var key = PickKey(id, slotId);

        for (var i = 1; i < options.Count; i++)
        {
            var option = options[i];
            var item = option.Item!;
            var worn = i == current;
            var tileId = item.Id == 0 ? "Free " + item.Value : $"Item {item.Id}";

            void Activate()
            {
                if (worn)
                    _picked.Remove(key);
                else
                    _picked[key] = item.Id;
                UiState.Garage.InventoryStatus.Value = SignedOutStatus;
                Edit(car, id, worn ? options[0].Apply : option.Apply);
                applied?.Invoke();
                Rebuild(tileId);
            }

            _tiles.Add(new GarageControl
            {
                Kind = GarageControlKind.Tile, Id = tileId, Label = item.Name, Item = item, Selected = worn,
                New = CosmeticInventory.IsNew(item.Id),
                Hint = worn ? "double-click to take off" : "double-click to wear", Activate = Activate
            });
        }
    }

    private static string PickKey(string id, string slotId) => $"{id}/{slotId}";

    /// <summary>Colour sliders, unless the worn item locks this colour.</summary>
    private static void ItemColor(
        List<GarageControl> controls,
        string controlId,
        string title,
        Color3 color,
        CosmeticItem? item,
        int index,
        int minimum,
        Action<Color3> write
    )
    {
        if (item is null || item.Dyeable || index >= item.Colors.Length)
            AddColor(controls, controlId, title, color, minimum, write);
    }

    /// <summary>One paint slot of the car: its colour, paint type, gradient and pattern.</summary>
    private void AddPaintSlots(BackendCar car, string id, UiState.GarageColorSlot paint)
    {
        var slot = paint.Slot;
        var prefix = $"Paint {slot}";
        var finish = car.Cosmetics.Finishes is { } finishes && slot < finishes.Length ? finishes[slot] : null;
        finish ??= new CarFinish();

        void Change(CarCosmetics cosmetics, Action<CarFinish> change)
        {
            var all = cosmetics.Finishes ?? [];
            if (all.Length < CarPaint.SlotCount)
                Array.Resize(ref all, CarPaint.SlotCount);
            var value = all[slot] ?? new CarFinish();
            change(value);
            all[slot] = value;
            cosmetics.Finishes = all;
        }

        void EditFinish(Action<CarFinish> change) => Edit(car, id, c => Change(c, change));

        Option Set(CosmeticItem? item, Action<CarFinish> change) => new(item, c => Change(c, change));

        AddSlot(
            prefix + " color",
            "Color",
            "",
            null,
            null,
            controls =>
            {
                AddColor(controls, prefix + " color", "Paint color", paint, color => SetBodyColor(car, id, slot, color));
                controls.Add(new GarageControl
                {
                    Kind = GarageControlKind.Button, Id = prefix + " reset", Label = "RESET FINISH",
                    Activate = () =>
                    {
                        Edit(
                            car,
                            id,
                            c =>
                            {
                                if (c.Finishes is { } all && slot < all.Length)
                                    all[slot] = null;
                            }
                        );
                        Rebuild(prefix + " reset");
                    }
                });
            },
            paint.Name,
            finish.Shape == FinishShape.Solid ? ""
                : finish.Start is null ? "The gradient starts from this color." : "The gradient has its own start color."
        );

        var coats = new List<Option>
        {
            Set(null, f => f.Coat = PaintCoat.Standard),
            Set(ShinyPaint, f => f.Coat = PaintCoat.Shiny)
        };
        foreach (var item in Owned(CosmeticKind.Coat))
            if (Enum.TryParse<PaintCoat>(item.Value, out var style) && style is not (PaintCoat.Standard or PaintCoat.Shiny))
                coats.Add(Set(item, f => f.Coat = style));
        var coat = finish.Coat is PaintCoat.Standard or PaintCoat.Shiny
            ? (int)finish.Coat
            : Worn(PickKey(id, prefix + " type"), coats, item => item.Value == finish.Coat.ToString());
        AddItemSlot(car, id, prefix + " type", "Paint type", "Standard", coats, coat, null, paint.Name);

        var stops = new List<Option> { Set(null, f => (f.Middle, f.Start) = (null, null)) };
        foreach (var item in Owned(CosmeticKind.ThreeStopGradient))
            stops.Add(
                Set(
                    item,
                    f =>
                    {
                        if (f.Shape == FinishShape.Solid)
                            f.Shape = FinishShape.FrontToBack;
                        f.Middle = ItemColorOr(item, 0, f.Middle ?? new Color3(128, 128, 128));
                        f.End = ItemColorOr(item, 1, f.End);
                        if (!item.Dyeable)
                            f.Start = item.Colors.Length > 2 ? PackedColor.Unpack(item.Colors[2]) : null;
                    }
                )
            );
        var gradient = finish.Shape == FinishShape.Solid || finish.Middle is null
            ? 0
            : Worn(PickKey(id, prefix + " gradient"), stops, _ => true, finish.Middle, finish.End, finish.Start);

        void GradientOptions(List<GarageControl> controls)
        {
            controls.Add(
                Choice(
                    prefix + " shape",
                    "Shape",
                    ShapeNames[(int)finish.Shape],
                    delta => EditFinish(f => f.Shape = (FinishShape)Cycle((int)f.Shape, delta, ShapeNames.Length))
                )
            );

            if (finish.Shape == FinishShape.Solid)
                return;

            if (finish.Middle is not null && stops[gradient].Item is { Dyeable: true } dyeable)
            {
                controls.Add(
                    Toggle(
                        prefix + " custom start",
                        "Custom start color",
                        finish.Start is not null,
                        value => EditFinish(f => f.Start = value ? new Color3(255, 255, 255) : null)
                    )
                );

                if (finish.Start is { } start)
                    ItemColor(
                        controls,
                        prefix + " start",
                        "Start color",
                        start,
                        dyeable,
                        2,
                        0,
                        color => EditFinish(f => f.Start = color)
                    );
            }

            if (finish.Middle is { } middle)
                ItemColor(
                    controls,
                    prefix + " middle",
                    "Middle color",
                    middle,
                    stops[gradient].Item,
                    0,
                    0,
                    color => EditFinish(f => f.Middle = color)
                );
            ItemColor(
                controls,
                prefix + " end",
                "End color",
                finish.End,
                stops[gradient].Item,
                1,
                0,
                color => EditFinish(f => f.End = color)
            );
        }

        AddItemSlot(
            car,
            id,
            prefix + " gradient",
            "Gradient",
            finish.Shape == FinishShape.Solid ? "None" : ShapeNames[(int)finish.Shape],
            stops,
            gradient,
            GradientOptions,
            paint.Name,
            "Two-color gradients are free: pick a shape. Items add a third color."
        );

        var patterns = new List<Option> { Set(null, f => f.Pattern = FinishPattern.None) };
        foreach (var item in Owned(CosmeticKind.Pattern))
            if (Enum.TryParse<FinishPattern>(item.Value, out var pattern) && pattern != FinishPattern.None)
                patterns.Add(
                    Set(
                        item,
                        f =>
                        {
                            f.Pattern = pattern;
                            f.PatternColor = ItemColorOr(item, 0, f.PatternColor);
                        }
                    )
                );
        var worn = finish.Pattern == FinishPattern.None
            ? 0
            : Worn(
                PickKey(id, prefix + " pattern"),
                patterns,
                item => item.Value == finish.Pattern.ToString(),
                finish.PatternColor
            );

        void PatternOptions(List<GarageControl> controls)
        {
            if (finish.Pattern == FinishPattern.None)
                return;
            ItemColor(
                controls,
                prefix + " pattern color",
                "Pattern color",
                finish.PatternColor,
                patterns[worn].Item,
                0,
                0,
                color => EditFinish(f => f.PatternColor = color)
            );
            controls.Add(
                Choice(
                    prefix + " scale",
                    "Pattern scale",
                    $"{finish.PatternScale:0.00}x",
                    delta => EditFinish(f => f.PatternScale = Math.Clamp(
                            f.PatternScale + delta * 0.25f,
                            CarCosmetics.MinPatternScale,
                            CarCosmetics.MaxPatternScale
                        )
                    )
                )
            );
        }

        AddItemSlot(car, id, prefix + " pattern", "Pattern", "None", patterns, worn, PatternOptions, paint.Name);
    }

    private void AddTrailSlots(BackendCar car, string id)
    {
        var cosmetics = car.Cosmetics;

        var trails = new List<Option>
        {
            new(null, c => c.Trail = TrailStyle.None),
            new(RibbonTrail, c => c.Trail = TrailStyle.Ribbon)
        };
        foreach (var item in Owned(CosmeticKind.Trail))
            if (Enum.TryParse<TrailStyle>(item.Value, out var style) && style is not (TrailStyle.None or TrailStyle.Ribbon))
                trails.Add(
                    new(
                        item,
                        c =>
                        {
                            c.Trail = style;
                            c.TrailColor = ItemColorOr(item, 0, c.TrailColor);
                            c.TrailColor2 = ItemColorOr(item, 1, c.TrailColor2);
                        }
                    )
                );
        var trail = cosmetics.Trail is TrailStyle.None or TrailStyle.Ribbon
            ? (int)cosmetics.Trail
            : Worn(
                PickKey(id, "Trail style"),
                trails,
                item => item.Value == cosmetics.Trail.ToString(),
                cosmetics.TrailColor,
                cosmetics.TrailColor2
            );

        void Preview(List<GarageControl> controls)
        {
            if (_visualOf?.Invoke(car) is not null)
                controls.Add(
                    Toggle("Trail preview", "Preview", _previewTrail, value => SetPreview(value, _previewWasted))
                );
        }

        AddItemSlot(
            car,
            id,
            "Trail style",
            "Trail",
            "None",
            trails,
            trail,
            controls =>
            {
                if (cosmetics.Trail != TrailStyle.None)
                {
                    ItemColor(
                        controls,
                        "Trail color",
                        "Trail color",
                        cosmetics.TrailColor,
                        trails[trail].Item,
                        0,
                        CarPaint.MinimumChannel,
                        color => Edit(car, id, c => c.TrailColor = color)
                    );
                    ItemColor(
                        controls,
                        "Trail second color",
                        "Second trail color",
                        cosmetics.TrailColor2,
                        trails[trail].Item,
                        1,
                        CarPaint.MinimumChannel,
                        color => Edit(car, id, c => c.TrailColor2 = color)
                    );
                }

                Preview(controls);
            }
        );

        var dusts = new List<Option> { new(null, c => c.DustColor = null) };
        foreach (var item in Owned(CosmeticKind.DustColor))
            dusts.Add(new(item, c => c.DustColor = ItemColorOr(item, 0, c.DustColor ?? new Color3(230, 120, 255))));
        var dust = cosmetics.DustColor is null
            ? 0
            : Worn(PickKey(id, "Trail dust"), dusts, _ => true, cosmetics.DustColor);
        AddItemSlot(
            car,
            id,
            "Trail dust",
            "Dust",
            "Standard",
            dusts,
            dust,
            controls =>
            {
                if (cosmetics.DustColor is { } color)
                    ItemColor(
                        controls,
                        "Trail dust color",
                        "Dust color",
                        color,
                        dusts[dust].Item,
                        0,
                        CarPaint.MinimumChannel,
                        value => Edit(car, id, c => c.DustColor = value)
                    );
                Preview(controls);
            }
        );

        var skids = new List<Option> { new(null, c => c.SkidMarks = false) };
        foreach (var item in Owned(CosmeticKind.SkidMarks))
            skids.Add(
                new(
                    item,
                    c =>
                    {
                        c.SkidMarks = true;
                        c.SkidColor = ItemColorOr(item, 0, c.SkidColor);
                    }
                )
            );
        var skid = cosmetics.SkidMarks
            ? Worn(PickKey(id, "Trail skids"), skids, _ => true, cosmetics.SkidColor)
            : 0;
        AddItemSlot(
            car,
            id,
            "Trail skids",
            "Skid marks",
            "None",
            skids,
            skid,
            controls =>
            {
                if (cosmetics.SkidMarks)
                    ItemColor(
                        controls,
                        "Trail skid color",
                        "Skid mark color",
                        cosmetics.SkidColor,
                        skids[skid].Item,
                        0,
                        CarPaint.MinimumChannel,
                        color => Edit(car, id, c => c.SkidColor = color)
                    );
                Preview(controls);
            }
        );
    }

    private void AddSkinSlot(BackendCar car, string id)
    {
        var carId = RadpackReader.Identity(id);
        var skins = new List<(CosmeticItem Item, string Name)>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        // Bundled skins stay in the order the car declares them.
        foreach (var name in CarSkins.Names(id))
        {
            if (Owned(CosmeticKind.Skin).FirstOrDefault(owned => owned.Value == CosmeticEntitlements.SkinValue(carId, name))
                is not { } item)
                continue;

            if (seen.Add(name))
                skins.Add((item, name));
        }

        // Archive skins are bound to the car they were made for.
        foreach (var item in Owned(CosmeticKind.Skin).OrderBy(item => item.Name, StringComparer.OrdinalIgnoreCase))
        {
            if (!TrySkinValue(item.Value, out var itemCar, out var name)
                || !CarSkins.IsArchiveSkin(name)
                || !string.Equals(RadpackReader.Identity(itemCar), carId, StringComparison.OrdinalIgnoreCase)
                || !seen.Add(name))
                continue;

            skins.Add((item, name));
        }

        CosmeticItem? worn = null;

        foreach (var (item, name) in skins)
            if (string.Equals(name, car.Cosmetics.Skin, StringComparison.Ordinal))
                worn = item;

        AddSlot(
            "Skin",
            "Skin",
            worn?.Name ?? "Original",
            worn,
            () => AddSkinTiles(car, skins),
            null
        );
    }

    private void AddSkinTiles(BackendCar car, List<(CosmeticItem Item, string Name)> skins)
    {
        foreach (var (item, name) in skins)
        {
            var worn = name == car.Cosmetics.Skin;
            var tileId = $"Item {item.Id}";
            _tiles.Add(new GarageControl
            {
                Kind = GarageControlKind.Tile, Id = tileId, Label = item.Name, Item = item, Selected = worn,
                New = CosmeticInventory.IsNew(item.Id),
                Hint = worn ? "double-click to take off" : "double-click to wear",
                Activate = () => _ = SelectSkinAsync(worn ? null : name, tileId)
            });
        }
    }

    private async Task SelectSkinAsync(string? skin, string controlId)
    {
        if (_backendCar is not { } car || CurrentIdentity() is not { Length: > 0 } id)
            return;

        _skinSelectCancellation?.Cancel();
        _skinSelectCancellation?.Dispose();
        _skinSelectCancellation = new CancellationTokenSource();
        var ct = _skinSelectCancellation.Token;

        if (skin is not null && CarSkins.IsArchiveSkin(skin) && !ContentCache.IsPrepared(skin))
        {
            using var loading = LoadingWork.Begin("Loading skin...");
            string? error;

            try
            {
                var result = await Task.Run(
                    () => ContentCache.PrepareAsync(Content.Value, skin, AssetKind.Skin, ct),
                    ct
                );
                error = result.Ok ? null : result.Error ?? "That skin could not be prepared.";
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                error = $"Could not load the skin: {ex.Message}";
            }

            await LoadingWork.NextFrame;

            if (ct.IsCancellationRequested || _backendCar != car)
                return;

            if (error is not null)
            {
                UiState.Garage.InventoryStatus.Value = error;

                return;
            }
        }

        Edit(car, id, c => c.Skin = skin);
        UiState.Garage.InventoryStatus.Value = "";
        UiState.Garage.CustomizeTabsFocused.Value = false;
        SetupCurrentCar(force: true);

        if (UiState.Garage.Page.Value == GaragePage.Colors)
            Rebuild(controlId);
    }

    private static bool TrySkinValue(string value, out string carId, out string skin)
    {
        if (value.Split('|', 2) is [var car, var name] && car.Length > 0 && name.Length > 0)
        {
            carId = car;
            skin = name;

            return true;
        }

        carId = skin = "";

        return false;
    }

    /// <summary>Whether a skin item can be worn by the car with identity <paramref name="id"/>.</summary>
    private static bool SkinFitsCar(CosmeticItem item, string id)
    {
        if (!TrySkinValue(item.Value, out var itemCar, out var skin)
            || !string.Equals(RadpackReader.Identity(itemCar), RadpackReader.Identity(id), StringComparison.OrdinalIgnoreCase))
            return false;

        return CarSkins.IsArchiveSkin(skin) || CarSkins.Names(id).Contains(skin, StringComparer.Ordinal);
    }

    private void AddOutlineSlots(BackendCar car, string id)
    {
        var cosmetics = car.Cosmetics;

        var outlines = new List<Option>
        {
            new(
                null,
                c =>
                {
                    c.Stonecold = false;
                    c.OutlineColor = null;
                }
            )
        };
        foreach (var item in Owned(CosmeticKind.Stonecold))
            outlines.Add(
                new(
                    item,
                    c =>
                    {
                        c.Stonecold = true;
                        c.OutlineColor = null;
                    }
                )
            );
        foreach (var item in Owned(CosmeticKind.OutlineColor))
            outlines.Add(
                new(
                    item,
                    c =>
                    {
                        c.Stonecold = false;
                        c.OutlineColor = ItemColorOr(item, 0, c.OutlineColor ?? new Color3(255, 255, 255));
                    }
                )
            );

        var key = PickKey(id, "Outline style");
        var outline = cosmetics.Stonecold
            ? Worn(key, outlines, item => item.Kind == CosmeticKind.Stonecold)
            : cosmetics.OutlineColor is null
                ? 0
                : Worn(key, outlines, item => item.Kind == CosmeticKind.OutlineColor, cosmetics.OutlineColor);
        AddItemSlot(
            car,
            id,
            "Outline style",
            "Outline",
            "Standard",
            outlines,
            outline,
            controls =>
            {
                if (cosmetics.OutlineColor is { } color)
                    ItemColor(
                        controls,
                        "Outline color",
                        "Outline color",
                        color,
                        outlines[outline].Item,
                        0,
                        0,
                        value => Edit(car, id, c => c.OutlineColor = value)
                    );
            }
        );

        void Change(CarCosmetics target, Action<CarFinish> change)
        {
            var value = target.OutlineGradient ?? new CarFinish();
            change(value);
            target.OutlineGradient = value;
        }

        void EditGradient(Action<CarFinish> change) => Edit(car, id, c => Change(c, change));

        var gradients = new List<Option> { new(null, c => c.OutlineGradient = null) };
        foreach (var item in Owned(CosmeticKind.OutlineGradient))
            gradients.Add(
                new(
                    item,
                    c =>
                    {
                        // A gradient needs an outline colour to run over.
                        if (c.OutlineColor is null && Owned(CosmeticKind.OutlineColor).FirstOrDefault() is { } solid)
                        {
                            c.Stonecold = false;
                            c.OutlineColor = ItemColorOr(solid, 0, new Color3(255, 255, 255));
                        }

                        Change(
                            c,
                            g =>
                            {
                                if (g.Shape == FinishShape.Solid)
                                    g.Shape = FinishShape.FrontToBack;
                                if (item.Colors.Length > 0)
                                    g.Middle = PackedColor.Unpack(item.Colors[0]);
                                g.End = ItemColorOr(item, 1, g.End);
                            }
                        );
                    }
                )
            );

        var gradient = cosmetics.OutlineGradient;
        var worn = gradient is null
            ? 0
            : Worn(PickKey(id, "Outline gradient"), gradients, _ => true, gradient.Middle, gradient.End);

        void GradientOptions(List<GarageControl> controls)
        {
            if (cosmetics.OutlineColor is null || gradient is null || gradients[worn].Item is not { } owned)
                return;

            controls.Add(
                Choice(
                    "Outline shape",
                    "Shape",
                    ShapeNames[(int)gradient.Shape],
                    delta => EditGradient(g => g.Shape =
                        (FinishShape)(1 + Cycle((int)g.Shape - 1, delta, ShapeNames.Length - 1)))
                )
            );
            controls.Add(
                Choice(
                    "Outline stops",
                    "Colors",
                    gradient.Middle is null ? "2" : "3",
                    _ => EditGradient(g => g.Middle = g.Middle is null
                        ? ItemColorOr(owned, 0, new Color3(128, 128, 128))
                        : null)
                )
            );

            if (gradient.Middle is { } middle)
                ItemColor(
                    controls,
                    "Outline middle",
                    "Middle color",
                    middle,
                    owned,
                    0,
                    0,
                    value => EditGradient(g => g.Middle = value)
                );

            ItemColor(
                controls,
                "Outline end",
                "End color",
                gradient.End,
                owned,
                1,
                0,
                value => EditGradient(g => g.End = value)
            );
        }

        AddItemSlot(
            car,
            id,
            "Outline gradient",
            "Gradient",
            "None",
            gradients,
            worn,
            GradientOptions,
            applied: () =>
            {
                if (car.Cosmetics.OutlineGradient is null && CarCosmeticsStore.GetSaved(id).OutlineGradient is not null)
                    UiState.Garage.InventoryStatus.Value = "This gradient shows once you own an outline colour.";
            }
        );
    }

    private void AddWreckSlot(BackendCar car, string id)
    {
        var cosmetics = car.Cosmetics;

        var styles = new List<Option> { new(null, c => c.Wasted = WastedStyle.Fire) };
        foreach (var item in Owned(CosmeticKind.Wasted))
            if (Enum.TryParse<WastedStyle>(item.Value, out var style) && style != WastedStyle.Fire)
                styles.Add(
                    new(
                        item,
                        c =>
                        {
                            c.Wasted = style;
                            c.WastedColor = ItemColorOr(item, 0, c.WastedColor);
                        }
                    )
                );
        var worn = cosmetics.Wasted == WastedStyle.Fire
            ? 0
            : Worn(
                PickKey(id, "Wreck style"),
                styles,
                item => item.Value == cosmetics.Wasted.ToString(),
                cosmetics.WastedColor
            );
        AddItemSlot(
            car,
            id,
            "Wreck style",
            "Wreck effect",
            "Fire",
            styles,
            worn,
            controls =>
            {
                if (cosmetics.Wasted != WastedStyle.Fire)
                    ItemColor(
                        controls,
                        "Wreck color",
                        "Effect color",
                        cosmetics.WastedColor,
                        styles[worn].Item,
                        0,
                        CarPaint.MinimumChannel,
                        color => Edit(car, id, c => c.WastedColor = color)
                    );

                if (_visualOf?.Invoke(car) is not null)
                    controls.Add(
                        Toggle("Wreck preview", "Preview", _previewWasted, value => SetPreview(_previewTrail, value))
                    );
            }
        );
    }

    // ── Wheel items ───────────────────────────────────────────────────

    private void AddWheelSlots(BackendCar car, string id)
    {
        var worn = Owned(CosmeticKind.Wheel).FirstOrDefault(item => item.Value == car.Cosmetics.WheelAsset);
        AddSlot(
            "Wheel item",
            "Wheels",
            worn?.Name ?? "Stock",
            worn,
            () => AddWheelTiles(car),
            null,
            hint: worn is null ? "" : "These wheels keep their own colors."
        );

        if (_hasCustomWheels)
            _rows.Add(
                Choice("Wheel style", "Stock style", _originalWheels ? "Classic" : "Model", _ => SetWheelStyle(!_originalWheels))
            );

        foreach (var slot in _wheelSlots)
            AddSlot(
                $"Wheel {slot.Slot} color",
                slot.Name,
                "",
                null,
                null,
                controls => AddColor(
                    controls,
                    $"Wheel {slot.Slot} color",
                    slot.Name,
                    slot,
                    color => SetWheelColor(car, id, slot.Slot, color)
                )
            );

        if (_wheelSlots.Count > 0)
            AddResetColors();
    }

    private void AddWheelTiles(BackendCar car)
    {
        foreach (var item in Owned(CosmeticKind.Wheel))
        {
            var worn = item.Value == car.Cosmetics.WheelAsset;
            var tileId = $"Item {item.Id}";
            _tiles.Add(new GarageControl
            {
                Kind = GarageControlKind.Tile, Id = tileId, Label = item.Name, Item = item, Selected = worn,
                New = CosmeticInventory.IsNew(item.Id),
                Hint = worn ? "double-click to take off" : "double-click to wear",
                Activate = () => _ = SelectWheelAsync(worn ? null : item.Value, tileId)
            });
        }
    }

    private async Task SelectWheelAsync(string? asset, string controlId)
    {
        if (_backendCar is not { } car || CurrentIdentity() is not { Length: > 0 } id)
            return;

        _wheelSelectCancellation?.Cancel();
        _wheelSelectCancellation?.Dispose();
        _wheelSelectCancellation = new CancellationTokenSource();
        var ct = _wheelSelectCancellation.Token;

        if (asset is not null)
        {
            using var loading = LoadingWork.Begin("Loading wheels...");
            string? error;

            try
            {
                var result = await Task.Run(
                    () => ContentCache.PrepareAsync(Content.Value, asset, AssetKind.Wheel, ct),
                    ct
                );
                error = result.Ok ? null : result.Error ?? "Those wheels could not be prepared.";
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                error = $"Could not load the wheels: {ex.Message}";
            }

            await LoadingWork.NextFrame;

            if (ct.IsCancellationRequested || _backendCar != car)
                return;

            if (error is not null)
            {
                UiState.Garage.InventoryStatus.Value = error;

                return;
            }
        }

        Edit(car, id, c => c.WheelAsset = asset);
        RefreshWheelMeshes(car, id);
        UiState.Garage.InventoryStatus.Value = "";
        UiState.Garage.CustomizeTabsFocused.Value = false;
        UpdateWheelSlots();

        if (UiState.Garage.Page.Value == GaragePage.Colors)
            Rebuild(controlId);
    }

    // ── Achievements ──────────────────────────────────────────────────

    private void AddAchievementTiles()
    {
        foreach (var entry in _achievements.OrderByDescending(a => a.Owned).ThenByDescending(a => a.UnlockedAt))
            _tiles.Add(new GarageControl
            {
                Kind = GarageControlKind.Tile, Id = "Achievement " + entry.Item.Id, Label = entry.Name,
                Item = entry.Item, Selected = entry.Owned, New = CosmeticInventory.IsNew(entry.Item.Id),
                UnlockedAt = entry.UnlockedAt,
                Value = entry.Owned || entry.Threshold <= 1 ? "" : $"{entry.Progress:N0} / {entry.Threshold:N0}",
                Progress = entry.Owned ? 1 : (float)entry.Progress / Math.Max(1, entry.Threshold),
                Hint = entry.Goal
            });
    }

    private async Task LoadAchievementsAsync()
    {
        if (!GameSparker.AccountManager.LoggedIn)
            return;

        var status = _achievements.Length == 0 ? "Loading achievements..." : "";
        UiState.Garage.InventoryStatus.Value = status;

        try
        {
            var response = await GameSparker.AccountManager.GetAchievementsAsync(CancellationToken.None);
            await LoadingWork.NextFrame;
            _achievements = response.Entries;
            status = response.Entries.Length == 0 ? "There are no achievements yet." : "";
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException
                                       or System.Text.Json.JsonException)
        {
            await LoadingWork.NextFrame;
            status = $"Could not load achievements: {ex.Message}";
        }

        if (UiState.Garage.Page.Value != GaragePage.Inventory
            || UiState.Garage.InventoryTab.Value != GarageInventoryTab.Achievements)
            return;

        UiState.Garage.InventoryStatus.Value = status;
        RefreshList();
    }

    // ── Shop ──────────────────────────────────────────────────────────

    private void AddShopControls(List<GarageControl> controls)
    {
        if (!GameSparker.AccountManager.LoggedIn)
            return;

        if (CosmeticInventory.Current is { SupporterCode.Length: > 0 } inventory)
            controls.Add(new GarageControl
            {
                Kind = GarageControlKind.Button, Id = "Shop copy code", Label = "COPY SUPPORTER CODE",
                Activate = () =>
                {
                    TextInput.DefaultSetClipboardText?.Invoke(inventory.SupporterCode);
                    UiState.Garage.InventoryStatus.Value = "Supporter code copied.";
                }
            });

        var category = UiState.Garage.ShopCategory.Value;

        foreach (var entry in _shop)
        {
            var item = entry.Item;

            if (category != GarageInventoryTab.All && CategoryOf(item.Kind).Tab != category)
                continue;
            var controlId = "Shop item " + item.Id;

            if (entry is { Donator: true, Owned: false })
            {
                _tiles.Add(new GarageControl
                {
                    Kind = GarageControlKind.Tile, Id = controlId, Label = item.Name, Item = item, Locked = true,
                    Value = "DONATOR", Hint = "comes with supporting the game, not for sale",
                    Activate = () => UiState.Garage.InventoryStatus.Value =
                        $"{item.Name} cannot be bought. Donate on Ko-fi with your supporter code to unlock it."
                });

                continue;
            }

            _tiles.Add(new GarageControl
            {
                Kind = GarageControlKind.Tile, Id = controlId, Label = item.Name, Item = item, Selected = entry.Owned,
                Value = entry.Owned ? "OWNED" : _confirmBuy == item.Id ? "BUY?" : $"{entry.Price} MP",
                Hint = entry.Owned ? "owned" : _confirmBuy == item.Id ? "click to buy" : "double-click to buy",
                Activate = () => _ = BuyAsync(entry, controlId)
            });
        }
    }

    private async Task LoadShopAsync()
    {
        if (!GameSparker.AccountManager.LoggedIn)
            return;

        UiState.Garage.InventoryStatus.Value = _shop.Length == 0 ? "Loading the shop..." : "";
        ShopResponse shop;

        try
        {
            shop = await GameSparker.AccountManager.GetShopAsync(CancellationToken.None);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException
                                       or System.Text.Json.JsonException)
        {
            await LoadingWork.NextFrame;
            UiState.Garage.InventoryStatus.Value = $"Could not load the shop: {ex.Message}";

            return;
        }

        await LoadingWork.NextFrame;
        _shop = shop.Entries;
        UiState.Garage.MadnessPoints.Value = shop.MadnessPoints;

        if (UiState.Garage.Page.Value != GaragePage.Inventory
            || UiState.Garage.InventoryTab.Value != GarageInventoryTab.Shop)
            return;

        UiState.Garage.InventoryStatus.Value = shop.Entries.Length == 0 ? "The shop has nothing for sale yet." : "";
        RefreshList();
        _ = PrefetchItemsAsync(shop.Entries.Select(entry => entry.Item));
    }

    private async Task BuyAsync(ShopEntry entry, string controlId)
    {
        if (entry.Owned || _buying)
            return;

        var status = UiState.Garage.InventoryStatus;

        if (UiState.Garage.MadnessPoints.Value < entry.Price)
        {
            status.Value = "Not enough Madness Points.";

            return;
        }

        if (_confirmBuy != entry.Item.Id)
        {
            _confirmBuy = entry.Item.Id;
            _confirmAt = System.Environment.TickCount64;
            status.Value = $"Click or press Enter to buy {entry.Item.Name} for {entry.Price} MP.";
            Rebuild(controlId);

            return;
        }

        _confirmBuy = null;
        _buying = true;
        status.Value = "Buying...";
        var error = await CosmeticInventory.BuyAsync(GameSparker.AccountManager, entry.Item.Id);
        _buying = false;

        if (error is null)
            await LoadShopAsync();
        else
            status.Value = error;
    }
}
