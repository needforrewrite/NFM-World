using NFMWorld.Accounts;
using NFMWorld.DriverInterface;
using NFMWorld.Reactor;
using NFMWorld.UI.Components;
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

    private static readonly string[] PatternNames =
    [
        "None", "Checker", "Stripes", "Diagonal stripes", "Dots", "Stars", "Hexagons", "Camo", "Flames", "Glitter",
        "Voronoi", "Anodized", "Cel shaded", "Carbon fiber"
    ];

    private static readonly string[] CoatNames = ["Standard", "Shiny", "Flake"];

    private static readonly string[] TrailNames =
        ["None", "Ribbon", "Rainbow", "Stars", "Bubbles", "Confetti", "Lightning"];

    private static readonly string[] WastedNames =
        ["Fire", "Tinted fire", "Confetti", "Explosion", "Short circuit", "Frozen", "Ascend"];

    private int _finishSlot;
    private bool _previewTrail;
    private bool _previewWasted;
    private CancellationTokenSource? _wheelSelectCancellation;
    private ShopEntry[] _shop = [];
    private int? _confirmBuy;
    private bool _buying;

    /// <summary>The item last picked per control, which tells apart items that look the same.</summary>
    private readonly Dictionary<string, int> _picked = new();

    private sealed record Option(string Name, CosmeticItem? Item, Action<CarCosmetics> Apply);

    private static void FlushSaves()
    {
        CarPaint.Flush();
        CarCosmeticsStore.Flush();
    }

    private async Task PrepareEquippedWheelsAsync(BackendCar car, string id)
    {
        if (car.Cosmetics.WheelAsset is not { } asset || ContentCache.IsPrepared(asset))
            return;

        await WheelPrefetch.PrepareAsync([car.Cosmetics]);
        await LoadingWork.NextFrame;

        if (_backendCar != car || !ContentCache.IsPrepared(asset))
            return;

        RefreshWheelMeshes(car, id);
        PushWheelSlots();
        PushSectionControls();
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

    private void OnInventoryChanged()
    {
        PushInventorySummary();

        if (_backendCar is { } car && CurrentIdentity() is { Length: > 0 } id)
            ReapplyCosmetics(car, id);

        if (UiState.Garage.Page.Value != GaragePage.Inventory)
            return;

        RefreshList();
        _ = PrefetchWheelsAsync(CosmeticInventory.Items);
    }

    private void ReapplyCosmetics(BackendCar car, string id)
    {
        var next = CarCosmeticsStore.Get(id);

        if (next.Skin != car.Cosmetics.Skin)
        {
            SetupCurrentCar(force: true);

            return;
        }

        car.Cosmetics = next;
        _visualOf?.Invoke(car)?.RefreshCosmetics();
        RefreshWheelMeshes(car, id);
        PushWheelSlots();
        _ = PrepareEquippedWheelsAsync(car, id);
    }

    /// <summary>Downloads wheel items so that their rows can show a picture.</summary>
    private async Task PrefetchWheelsAsync(IEnumerable<CosmeticItem> items)
    {
        var wheels = items
            .Where(item => item.Kind == CosmeticKind.Wheel && !ContentCache.IsPrepared(item.Value))
            .Select(item => new CarCosmetics { WheelAsset = item.Value })
            .ToArray();

        if (wheels.Length == 0)
            return;

        await WheelPrefetch.PrepareAsync(wheels);
        await LoadingWork.NextFrame;

        if (UiState.Garage.Page.Value == GaragePage.Inventory)
            RefreshList();
    }

    private void SetInventoryTab(GarageInventoryTab tab)
    {
        var state = UiState.Garage;
        SetPreview(false, false);
        FlushThumbnailChanges();
        FlushSaves();
        _confirmBuy = null;
        state.InventoryTab.Value = tab;
        state.InventoryStatus.Value = SignedOutStatus;
        state.CustomizeTabsFocused.Value = false;
        PushSectionControls();
        state.ActiveColorSlot.Value = 0;

        if (tab == GarageInventoryTab.Wheels)
            _ = PrefetchWheelsAsync(CosmeticInventory.Items);
        else if (tab == GarageInventoryTab.Shop)
            _ = LoadShopAsync();
    }

    private void MoveInventoryTab(int delta)
    {
        SetInventoryTab(
            (GarageInventoryTab)Cycle(
                (int)UiState.Garage.InventoryTab.Value,
                delta,
                Enum.GetValues<GarageInventoryTab>().Length
            )
        );
        UiState.Garage.CustomizeTabsFocused.Value = true;
    }

    private void InventoryKey(Key key)
    {
        var state = UiState.Garage;
        var controls = state.SectionControls.Value;
        var index = state.ActiveColorSlot.Value;

        if (key == Key.Escape)
        {
            SetPage(_quickSelect ? GaragePage.Cars : GaragePage.Home);

            return;
        }

        if (key == Key.Tab)
        {
            MoveInventoryTab(1);

            return;
        }

        if (state.CustomizeTabsFocused.Value)
        {
            if (key is Key.Left or Key.Right)
                MoveInventoryTab(key == Key.Right ? 1 : -1);
            else if (key is Key.Up or Key.Down or Key.Enter && controls.Count > 0)
            {
                state.CustomizeTabsFocused.Value = false;
                state.ActiveColorSlot.Value = key == Key.Up ? controls.Count - 1 : 0;
            }

            return;
        }

        if (key is Key.Up or Key.Down)
        {
            index += key == Key.Up ? -1 : 1;

            if (index < 0 || index >= controls.Count)
                state.CustomizeTabsFocused.Value = true;
            else
                state.ActiveColorSlot.Value = index;

            return;
        }

        if (index < 0 || index >= controls.Count)
            return;

        if (key == Key.Enter)
            controls[index].Activate?.Invoke();
        else if (key is Key.Left or Key.Right)
            controls[index].Adjust?.Invoke(key == Key.Left ? -1 : 1);
    }

    private void PushSectionControls()
    {
        var state = UiState.Garage;
        var controls = new List<GarageControl>();

        if (state.Page.Value == GaragePage.Inventory)
        {
            if (state.InventoryTab.Value == GarageInventoryTab.Shop)
                AddShopControls(controls);
            else if (_backendCar is { } car && CurrentIdentity() is { Length: > 0 } id)
            {
                switch (state.InventoryTab.Value)
                {
                    case GarageInventoryTab.Finish:
                        AddSkinControl(controls, car, id);
                        AddSpeedColorControl(controls, car, id);
                        AddFinishControls(controls, car, id);

                        break;
                    case GarageInventoryTab.Outline:
                        AddOutlineControls(controls, car, id);

                        break;
                    case GarageInventoryTab.Trail:
                        AddTrailControls(controls, car, id);

                        break;
                    case GarageInventoryTab.Wreck:
                        AddWastedControls(controls, car, id);

                        break;
                    case GarageInventoryTab.Wheels:
                        AddWheelControls(controls, car);

                        break;
                }
            }
        }

        state.SectionControls.Value = controls;
    }

    private void RefreshList()
    {
        var state = UiState.Garage;
        var index = state.ActiveColorSlot.Value;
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
        var state = UiState.Garage;
        var controls = state.SectionControls.Value;

        for (var i = 0; i < controls.Count; i++)
        {
            if (controls[i].Id != controlId)
                continue;
            state.ActiveColorSlot.Value = i;

            return;
        }

        state.ActiveColorSlot.Value = Math.Clamp(state.ActiveColorSlot.Value, 0, Math.Max(0, controls.Count - 1));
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
    )
    {
        var state = new HsbColorState(color, minimum);
        string[] labels = ["Hue", "Saturation", "Brightness"];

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
                Adjust = delta => Set(state.Channel(channel) + delta / 100.0)
            });
        }
    }

    private static int Cycle(int value, int delta, int count) => (value + delta + count) % count;

    private static IEnumerable<CosmeticItem> Owned(CosmeticKind kind)
        => CosmeticInventory.Items.Where(item => item.Kind == kind);

    private static string RarityName(ItemRarity rarity) => rarity == ItemRarity.UltraRare ? "Ultra rare" : rarity.ToString();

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

    private void ItemChoice(
        List<GarageControl> controls,
        BackendCar car,
        string id,
        string controlId,
        string label,
        List<Option> options,
        int current,
        string lockedNote = "",
        Action? applied = null
    )
    {
        var item = options[current].Item;
        var key = $"{id}/{_finishSlot}/{controlId}";

        void Change(int delta)
        {
            if (options.Count < 2)
                return;

            var next = options[Cycle(current, delta, options.Count)];
            if (next.Item is { } picked)
                _picked[key] = picked.Id;
            Edit(car, id, next.Apply);
            applied?.Invoke();
            Rebuild(controlId);
        }

        controls.Add(new GarageControl
        {
            Kind = GarageControlKind.Choice, Id = controlId, Label = label, Value = options[current].Name,
            Detail = item is null
                ? lockedNote
                : $"{item.Name} · {RarityName(item.Rarity)}"
                  + (item.Dyeable ? " · dyeable" : item.Colors.Length > 0 ? " · locked colours" : ""),
            Swatches = item is { Dyeable: false } ? item.Colors : [],
            Adjust = Change, Activate = () => Change(1)
        });
    }

    private string PickKey(string id, string controlId) => $"{id}/{_finishSlot}/{controlId}";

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

    private void AddFinishControls(List<GarageControl> controls, BackendCar car, string id)
    {
        var slots = UiState.Garage.ColorSlots.Value;

        if (slots.Count == 0)
            return;

        _finishSlot = Math.Clamp(_finishSlot, 0, slots.Count - 1);
        var slot = slots[_finishSlot].Slot;
        var finish = (car.Cosmetics.Finishes is { } finishes && slot < finishes.Length ? finishes[slot] : null)
                     ?? new CarFinish();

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

        Option Set(string name, CosmeticItem? item, Action<CarFinish> change)
            => new(name, item, c => Change(c, change));

        controls.Add(
            Choice(
                "Finish slot",
                "Paint slot",
                slots[_finishSlot].Name,
                delta => _finishSlot = Cycle(_finishSlot, delta, slots.Count)
            )
        );

        var coats = new List<Option>
        {
            Set(CoatNames[0], null, f => f.Coat = PaintCoat.Standard),
            Set(CoatNames[1], null, f => f.Coat = PaintCoat.Shiny)
        };
        foreach (var item in Owned(CosmeticKind.Coat))
            if (item.Value == nameof(PaintCoat.Flake))
                coats.Add(Set(CoatNames[2], item, f => f.Coat = PaintCoat.Flake));
        ItemChoice(
            controls,
            car,
            id,
            "Finish coat",
            "Paint type",
            coats,
            finish.Coat == PaintCoat.Flake
                ? Worn(PickKey(id, "Finish coat"), coats, _ => true)
                : (int)finish.Coat
        );

        controls.Add(
            Choice(
                "Finish gradient",
                "Gradient",
                ShapeNames[(int)finish.Shape],
                delta => EditFinish(f => f.Shape = (FinishShape)Cycle((int)f.Shape, delta, ShapeNames.Length))
            )
        );

        if (finish.Shape != FinishShape.Solid)
        {
            var stops = new List<Option> { Set("2", null, f => (f.Middle, f.Start) = (null, null)) };
            foreach (var item in Owned(CosmeticKind.ThreeStopGradient))
                stops.Add(
                    Set(
                        "3",
                        item,
                        f =>
                        {
                            f.Middle = ItemColorOr(item, 0, f.Middle ?? new Color3(128, 128, 128));
                            f.End = ItemColorOr(item, 1, f.End);
                            if (!item.Dyeable)
                                f.Start = item.Colors.Length > 2 ? PackedColor.Unpack(item.Colors[2]) : null;
                        }
                    )
                );
            var worn = finish.Middle is null
                ? 0
                : Worn(PickKey(id, "Finish stops"), stops, _ => true, finish.Middle, finish.End, finish.Start);
            ItemChoice(controls, car, id, "Finish stops", "Color stops", stops, worn);

            if (finish.Middle is not null && stops[worn].Item is { Dyeable: true } dyeable)
            {
                controls.Add(
                    Toggle(
                        "Finish start custom",
                        "Custom start color",
                        finish.Start is not null,
                        value => EditFinish(f => f.Start = value ? new Color3(255, 255, 255) : null)
                    )
                );

                if (finish.Start is { } start)
                    ItemColor(
                        controls,
                        "Finish start",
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
                    "Finish middle",
                    "Middle color",
                    middle,
                    stops[worn].Item,
                    0,
                    0,
                    color => EditFinish(f => f.Middle = color)
                );
            ItemColor(
                controls,
                "Finish end",
                "End color",
                finish.End,
                stops[worn].Item,
                1,
                0,
                color => EditFinish(f => f.End = color)
            );
        }

        var patterns = new List<Option> { Set(PatternNames[0], null, f => f.Pattern = FinishPattern.None) };
        foreach (var item in Owned(CosmeticKind.Pattern))
            if (Enum.TryParse<FinishPattern>(item.Value, out var pattern) && pattern != FinishPattern.None)
                patterns.Add(
                    Set(
                        PatternNames[(int)pattern],
                        item,
                        f =>
                        {
                            f.Pattern = pattern;
                            f.PatternColor = ItemColorOr(item, 0, f.PatternColor);
                        }
                    )
                );
        var current = finish.Pattern == FinishPattern.None
            ? 0
            : Worn(
                PickKey(id, "Finish pattern"),
                patterns,
                item => item.Value == finish.Pattern.ToString(),
                finish.PatternColor
            );
        ItemChoice(controls, car, id, "Finish pattern", "Pattern", patterns, current);

        if (finish.Pattern != FinishPattern.None)
        {
            ItemColor(
                controls,
                "Finish pattern color",
                "Pattern color",
                finish.PatternColor,
                patterns[current].Item,
                0,
                0,
                color => EditFinish(f => f.PatternColor = color)
            );
            controls.Add(
                Choice(
                    "Finish scale",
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

        controls.Add(new GarageControl
        {
            Kind = GarageControlKind.Button, Id = "Finish reset", Label = "RESET FINISH",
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
                Rebuild("Finish reset");
            }
        });
    }

    private void AddTrailControls(List<GarageControl> controls, BackendCar car, string id)
    {
        var cosmetics = car.Cosmetics;

        var trails = new List<Option>
        {
            new(TrailNames[0], null, c => c.Trail = TrailStyle.None),
            new(TrailNames[1], null, c => c.Trail = TrailStyle.Ribbon)
        };
        foreach (var item in Owned(CosmeticKind.Trail))
            if (Enum.TryParse<TrailStyle>(item.Value, out var style) && style is not (TrailStyle.None or TrailStyle.Ribbon))
                trails.Add(
                    new(
                        TrailNames[(int)style],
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
        ItemChoice(controls, car, id, "Trail style", "Trail", trails, trail);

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

        var dusts = new List<Option> { new("Surface", null, c => c.DustColor = null) };
        foreach (var item in Owned(CosmeticKind.DustColor))
            dusts.Add(new("Custom", item, c => c.DustColor = ItemColorOr(item, 0, c.DustColor ?? new Color3(230, 120, 255))));
        var dust = cosmetics.DustColor is null
            ? 0
            : Worn(PickKey(id, "Trail custom dust"), dusts, _ => true, cosmetics.DustColor);
        ItemChoice(controls, car, id, "Trail custom dust", "Dust color", dusts, dust);

        if (cosmetics.DustColor is { } dustColor)
            ItemColor(
                controls,
                "Trail dust color",
                "Dust color",
                dustColor,
                dusts[dust].Item,
                0,
                CarPaint.MinimumChannel,
                color => Edit(car, id, c => c.DustColor = color)
            );

        var skids = new List<Option> { new("Off", null, c => c.SkidMarks = false) };
        foreach (var item in Owned(CosmeticKind.SkidMarks))
            skids.Add(
                new(
                    "On",
                    item,
                    c =>
                    {
                        c.SkidMarks = true;
                        c.SkidColor = ItemColorOr(item, 0, c.SkidColor);
                    }
                )
            );
        var skid = cosmetics.SkidMarks
            ? Worn(PickKey(id, "Trail skid marks"), skids, _ => true, cosmetics.SkidColor)
            : 0;
        ItemChoice(controls, car, id, "Trail skid marks", "Skid marks", skids, skid);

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

        if (_visualOf?.Invoke(car) is not null)
            controls.Add(
                Toggle(
                    "Trail preview",
                    "Preview",
                    _previewTrail,
                    value => SetPreview(value, _previewWasted)
                )
            );
    }

    private void AddSkinControl(List<GarageControl> controls, BackendCar car, string id)
    {
        var names = CarSkins.Names(id);

        if (names.Count == 0)
            return;

        var skins = new List<Option> { new("Original", null, c => c.Skin = null) };
        var carId = RadpackReader.Identity(id);
        foreach (var name in names)
            if (Owned(CosmeticKind.Skin).FirstOrDefault(owned => owned.Value == CosmeticEntitlements.SkinValue(carId, name))
                is { } item)
                skins.Add(new(name, item, c => c.Skin = name));

        var current = Math.Max(0, skins.FindIndex(option => option.Item is not null && option.Name == car.Cosmetics.Skin));
        var locked = names.Count - (skins.Count - 1);

        ItemChoice(
            controls,
            car,
            id,
            "Car skin",
            "Skin",
            skins,
            current,
            locked > 0 ? $"{locked} locked" : "",
            () => SetupCurrentCar(force: true)
        );
    }

    private void AddSpeedColorControl(List<GarageControl> controls, BackendCar car, string id)
    {
        controls.Add(
            Toggle(
                "Finish speed colors",
                "Speed Edition colors",
                car.Cosmetics.SpeedColors,
                value => Edit(car, id, c => c.SpeedColors = value)
            )
        );
    }

    private void AddOutlineControls(List<GarageControl> controls, BackendCar car, string id)
    {
        var cosmetics = car.Cosmetics;

        var outlines = new List<Option>
        {
            new(
                "Black",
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
                    "Stonecold",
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
                    "Custom",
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
        ItemChoice(controls, car, id, "Outline style", "Outlines", outlines, outline);

        if (cosmetics.OutlineColor is not { } color)
            return;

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

        void Change(CarCosmetics target, Action<CarFinish> change)
        {
            var value = target.OutlineGradient ?? new CarFinish();
            change(value);
            target.OutlineGradient = value;
        }

        void EditGradient(Action<CarFinish> change) => Edit(car, id, c => Change(c, change));

        var gradients = new List<Option> { new("Off", null, c => c.OutlineGradient = null) };
        foreach (var item in Owned(CosmeticKind.OutlineGradient))
            gradients.Add(
                new(
                    "On",
                    item,
                    c => Change(
                        c,
                        g =>
                        {
                            if (g.Shape == FinishShape.Solid)
                                g.Shape = FinishShape.FrontToBack;
                            if (item.Colors.Length > 0)
                                g.Middle = PackedColor.Unpack(item.Colors[0]);
                            g.End = ItemColorOr(item, 1, g.End);
                        }
                    )
                )
            );

        var gradient = cosmetics.OutlineGradient;
        var worn = gradient is null
            ? 0
            : Worn(PickKey(id, "Outline gradient item"), gradients, _ => true, gradient.Middle, gradient.End);
        ItemChoice(controls, car, id, "Outline gradient item", "Outline gradient", gradients, worn);

        if (gradient is null || gradients[worn].Item is not { } owned)
            return;

        controls.Add(
            Choice(
                "Outline gradient",
                "Gradient shape",
                ShapeNames[(int)gradient.Shape],
                delta => EditGradient(g => g.Shape =
                    (FinishShape)(1 + Cycle((int)g.Shape - 1, delta, ShapeNames.Length - 1)))
            )
        );
        controls.Add(
            Choice(
                "Outline stops",
                "Outline stops",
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
                "Outline middle",
                middle,
                owned,
                0,
                0,
                value => EditGradient(g => g.Middle = value)
            );

        ItemColor(
            controls,
            "Outline end",
            "Outline end",
            gradient.End,
            owned,
            1,
            0,
            value => EditGradient(g => g.End = value)
        );
    }

    private void AddWastedControls(List<GarageControl> controls, BackendCar car, string id)
    {
        var cosmetics = car.Cosmetics;

        var styles = new List<Option> { new(WastedNames[0], null, c => c.Wasted = WastedStyle.Fire) };
        foreach (var item in Owned(CosmeticKind.Wasted))
            if (Enum.TryParse<WastedStyle>(item.Value, out var style) && style != WastedStyle.Fire)
                styles.Add(
                    new(
                        WastedNames[(int)style],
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
                PickKey(id, "Wasted style"),
                styles,
                item => item.Value == cosmetics.Wasted.ToString(),
                cosmetics.WastedColor
            );
        ItemChoice(controls, car, id, "Wasted style", "Wasted effect", styles, worn);

        if (cosmetics.Wasted != WastedStyle.Fire)
            ItemColor(
                controls,
                "Wasted color",
                "Effect color",
                cosmetics.WastedColor,
                styles[worn].Item,
                0,
                CarPaint.MinimumChannel,
                color => Edit(car, id, c => c.WastedColor = color)
            );

        if (_visualOf?.Invoke(car) is not null)
            controls.Add(
                Toggle(
                    "Wasted preview",
                    "Preview",
                    _previewWasted,
                    value => SetPreview(_previewTrail, value)
                )
            );
    }

    // ── Wheel items ───────────────────────────────────────────────────

    private void AddWheelControls(List<GarageControl> controls, BackendCar car)
    {
        var equipped = car.Cosmetics.WheelAsset;

        controls.Add(new GarageControl
        {
            Kind = GarageControlKind.Item, Id = "Wheel asset stock", Label = "Car's own wheels",
            Selected = equipped is null, Value = equipped is null ? "EQUIPPED" : "",
            Activate = () => _ = SelectWheelAsync(null, "Wheel asset stock")
        });

        foreach (var item in Owned(CosmeticKind.Wheel))
        {
            var asset = item.Value;
            var controlId = "Wheel asset " + asset;
            controls.Add(new GarageControl
            {
                Kind = GarageControlKind.Item, Id = controlId, Label = item.Name, Detail = RarityName(item.Rarity),
                Selected = asset == equipped, Value = asset == equipped ? "EQUIPPED" : "",
                Thumbnail = ContentCache.IsPrepared(asset) ? asset : null,
                Activate = () => _ = SelectWheelAsync(asset, controlId)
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
        PushWheelSlots();

        if (UiState.Garage.Page.Value == GaragePage.Inventory)
            Rebuild(controlId);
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

        foreach (var entry in _shop)
        {
            var item = entry.Item;
            var controlId = "Shop item " + item.Id;
            controls.Add(new GarageControl
            {
                Kind = GarageControlKind.Item, Id = controlId, Label = item.Name, Selected = entry.Owned,
                Detail = $"{KindName(item.Kind)} · {RarityName(item.Rarity)}",
                Swatches = item.Colors,
                Value = entry.Owned ? "OWNED" : _confirmBuy == item.Id ? "BUY?" : $"{entry.Price} MP",
                Thumbnail = item.Kind == CosmeticKind.Wheel && ContentCache.IsPrepared(item.Value) ? item.Value : null,
                Activate = () => _ = BuyAsync(entry, controlId)
            });
        }
    }

    private static string KindName(CosmeticKind kind) => kind switch
    {
        CosmeticKind.Coat => "Paint type",
        CosmeticKind.ThreeStopGradient => "Three-colour gradient",
        CosmeticKind.OutlineColor => "Outline colour",
        CosmeticKind.OutlineGradient => "Outline gradient",
        CosmeticKind.SkidMarks => "Skid marks",
        CosmeticKind.DustColor => "Dust colour",
        CosmeticKind.Wasted => "Wreck effect",
        _ => kind.ToString()
    };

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
        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or OperationCanceledException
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
        _ = PrefetchWheelsAsync(shop.Entries.Select(entry => entry.Item));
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
            status.Value = $"Activate again to buy {entry.Item.Name} for {entry.Price} MP.";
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
