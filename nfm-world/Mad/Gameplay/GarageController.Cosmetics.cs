using NFMWorld.Accounts;
using NFMWorld.Reactor;
using NFMWorld.UI.Components;
using NFMWorld.UI.ViewModels;
using NFMWorldLibrary.Backend;
using NFMWorldLibrary.Content;
using NFMWorldLibrary.Radpack;
using NFMWorldLibrary.Util;

namespace NFMWorld.Gameplay;

internal sealed partial class GarageController
{
    private static readonly string[] ShapeNames =
        ["Solid", "Front to back", "Left to right", "Center out", "Radial", "Top to bottom"];

    private static readonly string[] PatternNames =
        ["None", "Checker", "Stripes", "Diagonal stripes", "Dots", "Stars", "Hexagons", "Camo", "Flames"];

    private static readonly string[] TrailNames =
        ["None", "Ribbon", "Rainbow", "Stars", "Bubbles", "Confetti", "Lightning"];

    private static readonly string[] WastedNames =
        ["Fire", "Tinted fire", "Confetti", "Explosion", "Short circuit", "Frozen", "Ascend"];

    private int _finishSlot;
    private bool _previewTrail;
    private bool _previewWasted;
    private SavedAssetEntry[] _savedWheels = [];
    private CancellationTokenSource? _savedWheelsCancellation;
    private CancellationTokenSource? _wheelSelectCancellation;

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

    private void SaveCosmetics(BackendCar car, string id)
    {
        CarCosmeticsStore.Set(id, car.Cosmetics);

        _visualOf?.Invoke(car)?.RefreshCosmetics();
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

    // ── Sections ──────────────────────────────────────────────────────

    private void PushSectionControls()
    {
        var state = UiState.Garage;
        var controls = new List<GarageControl>();

        if (_backendCar is { } car && CurrentIdentity() is { Length: > 0 } id)
        {
            switch (state.Section.Value)
            {
                case GarageCustomizeSection.Wheels:
                    AddWheelControls(controls, car, id);

                    break;
                case GarageCustomizeSection.Finish:
                    AddFinishControls(controls, car, id);

                    break;
                case GarageCustomizeSection.Trail:
                    AddTrailControls(controls, car, id);

                    break;
                case GarageCustomizeSection.Wasted:
                    AddWastedControls(controls, car, id);

                    break;
            }
        }

        state.SectionControls.Value = controls;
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
            state.ActiveColorSlot.Value = state.ControlOffset + i;

            return;
        }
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

    private void AddFinishControls(List<GarageControl> controls, BackendCar car, string id)
    {
        var slots = UiState.Garage.ColorSlots.Value;

        if (slots.Count == 0)
            return;

        _finishSlot = Math.Clamp(_finishSlot, 0, slots.Count - 1);
        var slot = slots[_finishSlot].Slot;
        var existing = car.Cosmetics.Finishes is { } finishes && slot < finishes.Length ? finishes[slot] : null;
        var finish = existing ?? new CarFinish();

        void Write(CarFinish? value)
        {
            var all = car.Cosmetics.Finishes ?? [];
            if (all.Length < CarPaint.SlotCount)
                Array.Resize(ref all, CarPaint.SlotCount);
            all[slot] = value;
            car.Cosmetics.Finishes = all;
            SaveCosmetics(car, id);
            MarkCarThumbnailChanged(car, id);
        }

        void Edit(Action<CarFinish> change)
        {
            change(finish);
            Write(finish);
        }

        controls.Add(
            Choice(
                "Finish slot",
                "Paint slot",
                slots[_finishSlot].Name,
                delta => _finishSlot = Cycle(_finishSlot, delta, slots.Count)
            )
        );
        controls.Add(
            Choice(
                "Finish gradient",
                "Gradient",
                ShapeNames[(int)finish.Shape],
                delta => Edit(f => f.Shape = (FinishShape)Cycle((int)f.Shape, delta, ShapeNames.Length))
            )
        );

        if (finish.Shape != FinishShape.Solid)
        {
            controls.Add(
                Choice(
                    "Finish stops",
                    "Color stops",
                    finish.Middle is null ? "2" : "3",
                    _ => Edit(f => f.Middle = f.Middle is null ? new Color3(128, 128, 128) : null)
                )
            );
            if (finish.Middle is { } middle)
                AddColor(
                    controls,
                    "Finish middle",
                    "Middle color",
                    middle,
                    0,
                    color => Edit(f => f.Middle = color)
                );
            AddColor(controls, "Finish end", "End color", finish.End, 0, color => Edit(f => f.End = color));
        }

        controls.Add(
            Choice(
                "Finish pattern",
                "Pattern",
                PatternNames[(int)finish.Pattern],
                delta => Edit(f => f.Pattern = (FinishPattern)Cycle((int)f.Pattern, delta, PatternNames.Length))
            )
        );

        if (finish.Pattern != FinishPattern.None)
        {
            AddColor(
                controls,
                "Finish pattern color",
                "Pattern color",
                finish.PatternColor,
                0,
                color => Edit(f => f.PatternColor = color)
            );
            controls.Add(
                Choice(
                    "Finish scale",
                    "Pattern scale",
                    $"{finish.PatternScale:0.00}x",
                    delta => Edit(f => f.PatternScale = Math.Clamp(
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
                Write(null);
                Rebuild("Finish reset");
            }
        });
    }

    private void AddTrailControls(List<GarageControl> controls, BackendCar car, string id)
    {
        var cosmetics = car.Cosmetics;

        void Edit(Action<CarCosmetics> change)
        {
            change(car.Cosmetics);
            SaveCosmetics(car, id);
        }

        controls.Add(
            Choice(
                "Trail style",
                "Trail",
                TrailNames[(int)cosmetics.Trail],
                delta => Edit(c => c.Trail = (TrailStyle)Cycle((int)c.Trail, delta, TrailNames.Length))
            )
        );

        if (cosmetics.Trail != TrailStyle.None)
        {
            AddColor(
                controls,
                "Trail color",
                "Trail color",
                cosmetics.TrailColor,
                CarPaint.MinimumChannel,
                color => Edit(c => c.TrailColor = color)
            );
            AddColor(
                controls,
                "Trail second color",
                "Second trail color",
                cosmetics.TrailColor2,
                CarPaint.MinimumChannel,
                color => Edit(c => c.TrailColor2 = color)
            );
        }

        controls.Add(
            Toggle(
                "Trail custom dust",
                "Custom dust color",
                cosmetics.DustColor is not null,
                value => Edit(c => c.DustColor = value ? new Color3(230, 120, 255) : null)
            )
        );

        if (cosmetics.DustColor is { } dust)
            AddColor(
                controls,
                "Trail dust color",
                "Dust color",
                dust,
                CarPaint.MinimumChannel,
                color => Edit(c => c.DustColor = color)
            );

        controls.Add(
            Toggle(
                "Trail skid marks",
                "Skid marks",
                cosmetics.SkidMarks,
                value => Edit(c => c.SkidMarks = value)
            )
        );

        if (cosmetics.SkidMarks)
            AddColor(
                controls,
                "Trail skid color",
                "Skid mark color",
                cosmetics.SkidColor,
                CarPaint.MinimumChannel,
                color => Edit(c => c.SkidColor = color)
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

    private void AddWastedControls(List<GarageControl> controls, BackendCar car, string id)
    {
        var cosmetics = car.Cosmetics;

        void Edit(Action<CarCosmetics> change)
        {
            change(car.Cosmetics);
            SaveCosmetics(car, id);
        }

        controls.Add(
            Choice(
                "Wasted style",
                "Wasted effect",
                WastedNames[(int)cosmetics.Wasted],
                delta => Edit(c => c.Wasted = (WastedStyle)Cycle((int)c.Wasted, delta, WastedNames.Length))
            )
        );

        if (cosmetics.Wasted != WastedStyle.Fire)
            AddColor(
                controls,
                "Wasted color",
                "Effect color",
                cosmetics.WastedColor,
                CarPaint.MinimumChannel,
                color => Edit(c => c.WastedColor = color)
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

    // ── Wheel assets ──────────────────────────────────────────────────

    private void AddWheelControls(List<GarageControl> controls, BackendCar car, string id)
    {
        var equipped = car.Cosmetics.WheelAsset;

        controls.Add(new GarageControl
        {
            Kind = GarageControlKind.Item, Id = "Wheel asset stock", Label = "Car's own wheels",
            Header = "WHEEL PARTS", Selected = equipped is null,
            Activate = () => _ = SelectWheelAsync(null, "Wheel asset stock")
        });

        var listed = equipped is null;

        foreach (var entry in _savedWheels)
        {
            if (!ContentHashes.IsCanonical(entry.Asset.ContentHash))
                continue;
            var asset = RadpackReader.Identity(entry.Reference);
            var controlId = "Wheel asset " + asset;
            listed |= asset == equipped;
            controls.Add(new GarageControl
            {
                Kind = GarageControlKind.Item, Id = controlId, Label = entry.Asset.Name, Selected = asset == equipped,
                Thumbnail = ContentCache.IsPrepared(asset) ? asset : null,
                Activate = () => _ = SelectWheelAsync(asset, controlId)
            });
        }

        // Equipped wheels stay visible while signed out or after being unsaved.
        if (!listed)
            controls.Add(new GarageControl
            {
                Kind = GarageControlKind.Item, Id = "Wheel asset " + equipped, Label = "Equipped wheels",
                Selected = true, Thumbnail = ContentCache.IsPrepared(equipped!) ? equipped : null
            });

        controls.Add(new GarageControl
        {
            Kind = GarageControlKind.Button, Id = "Wheel browse", Label = "BROWSE ARCHIVE",
            Activate = () => ArchiveBrowser.Open(AssetKind.Wheel, () => _ = LoadSavedWheelsAsync())
        });
    }

    private async Task LoadSavedWheelsAsync()
    {
        _savedWheelsCancellation?.Cancel();
        _savedWheelsCancellation?.Dispose();
        _savedWheelsCancellation = new CancellationTokenSource();
        var ct = _savedWheelsCancellation.Token;
        var signedIn = GameSparker.AccountManager.LoggedIn;
        SavedAssetEntry[] saved = [];
        var status = signedIn ? "" : "Sign in and save wheels from the Archive browser to use them here.";

        if (signedIn)
        {
            UiState.Garage.WheelStatus.Value = "Loading saved wheels...";

            try
            {
                saved = await GameSparker.AccountManager.ListSavedAssetsAsync(AssetKind.Wheel, ct);
                if (saved.Length == 0)
                    status = "Save wheels from the Archive browser to use them here.";
            }
            catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or OperationCanceledException
                                           or System.Text.Json.JsonException)
            {
                status = "Could not load your saved wheels.";
            }
        }

        await LoadingWork.NextFrame;

        if (ct.IsCancellationRequested)
            return;

        _savedWheels = saved;
        UiState.Garage.WheelStatus.Value = status;

        if (UiState.Garage.Section.Value != GarageCustomizeSection.Wheels)
            return;

        var state = UiState.Garage;
        var index = state.ActiveColorSlot.Value - state.ControlOffset;
        var controls = state.SectionControls.Value;

        if (index >= 0 && index < controls.Count)
            Rebuild(controls[index].Id);
        else
            PushSectionControls();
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
                UiState.Garage.WheelStatus.Value = error;

                return;
            }
        }

        car.Cosmetics.WheelAsset = asset;
        SaveCosmetics(car, id);
        RefreshWheelMeshes(car, id);
        UiState.Garage.WheelStatus.Value = "";
        UiState.Garage.CustomizeTabsFocused.Value = false;
        PushWheelSlots();

        if (UiState.Garage.Section.Value == GarageCustomizeSection.Wheels)
            Rebuild(controlId);
    }
}
