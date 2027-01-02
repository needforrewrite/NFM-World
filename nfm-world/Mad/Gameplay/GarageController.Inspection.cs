using NFMWorld.UI.ViewModels;
using NFMWorldLibrary;
using NFMWorldLibrary.Backend;
using NFMWorldLibrary.Content;
using NFMWorldLibrary.Cosmetics;
using NFMWorldLibrary.Rad;
using NFMWorldLibrary.Radpack;
using NFMWorldLibrary.Util;

namespace NFMWorld.Gameplay;

internal sealed partial class GarageController
{
    private readonly List<(string Id, string Name, Rad3d? Model)> _inspectionCars = [];
    private BackendCar? _inspectionCar;
    private Rad3d? _explosionSource;
    private int _explosionTick;
    private bool _refreshAfterInspection;
    private CancellationTokenSource? _inspectionSession, _inspectionLoad;

    private void CloseInspection()
    {
        UiState.Garage.ItemMenu.Value = null;

        if (_inspectionSession is null)
            return;

        _inspectionSession.Cancel();
        _inspectionLoad?.Dispose();
        _inspectionLoad = null;
        _inspectionSession.Dispose();
        _inspectionSession = null;
        if (_inspectionCar != null && _backendCar != null && _sceneCars[0] == _inspectionCar)
            _sceneCars[0] = _backendCar;
        _inspectionCar = null;
        _explosionSource = null;
        _inspectionCars.Clear();
        UiState.Garage.Inspection.Value = null;
        UiState.Garage.InspectionCars.Value = [];
        UiState.Garage.InspectionIndex.Value = 0;
        UiState.Garage.InspectionCar.Value = "";
        UiState.Garage.InspectionZoom.Value = 1f;

        if (_refreshAfterInspection)
        {
            _refreshAfterInspection = false;
            OnInventoryChanged();
        }
    }

    private void Inspect(GarageControl tile)
    {
        if (!UiState.Garage.BrowsingItems || tile.Item is not { } item || _backendCar == null || _inspectionSession != null)
            return;

        _lastClick = default;

        if (_confirmBuy != null)
        {
            _confirmBuy = null;
            UiState.Garage.InventoryStatus.Value = "";
            RefreshList();
        }

        _inspectionSession = new();
        UiState.Garage.Inspection.Value = tile;
        var skin = item.Kind == CosmeticKind.Skin;
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Add(string id, Rad3d model)
        {
            if (skin && !SkinFitsCar(item, id))
                return;
            if (ids.Add(id))
                _inspectionCars.Add((id, model.Stats.Name, model));
        }

        var current = CurrentIdentity() ?? _backendCar.Rad.FileName;
        Add(current, _previewSource ?? BackendGameSparker.GetCar(current).Rad ?? _backendCar.Rad);
        foreach (var model in BackendGameSparker.cars.Values.SelectMany(group => group).Where(IsBrowsableCar))
            if (IsShown(model.FileName))
                Add(model.FileName, model);

        UiState.Garage.InspectionCars.Value = _inspectionCars.Select(car => car.Name).ToArray();
        if (_inspectionCars.Count > 0)
            ShowInspectionCar(0);
        else
            UiState.Garage.InspectionCar.Value = "No compatible garage car available.";

        // A stock car's bundled skin never fits an archive car; an archive skin can be for one.
        if ((!skin || SkinTargetsArchiveCar(item)) && GameSparker.AccountManager.LoggedIn)
            _ = AddSavedInspectionCarsAsync(ids, _inspectionSession.Token, id => !skin || SkinFitsCar(item, id));
    }

    private static bool SkinTargetsArchiveCar(CosmeticItem item)
        => TrySkinValue(item.Value, out var carId, out _) && RadpackReader.IsArchiveId(carId);

    private async Task AddSavedInspectionCarsAsync(
        HashSet<string> ids,
        CancellationToken token,
        Func<string, bool>? include = null
    )
    {
        try
        {
            var hadCars = _inspectionCars.Count > 0;
            var saved = await GameSparker.AccountManager.ListSavedAssetsAsync(AssetKind.Car, token);
            await LoadingWork.NextFrame;

            if (token.IsCancellationRequested)
                return;
            foreach (var entry in saved)
                if (ContentHashes.IsCanonical(entry.Asset.ContentHash)
                    && IsShown(entry.Reference)
                    && include?.Invoke(entry.Reference)
                    != false
                    && ids.Add(entry.Reference))
                    _inspectionCars.Add((entry.Reference, entry.Asset.Name, null));
            UiState.Garage.InspectionCars.Value = _inspectionCars.Select(car => car.Name).ToArray();

            if (!hadCars && _inspectionCars.Count > 0 && _inspectionSession is not null && !token.IsCancellationRequested)
                ShowInspectionCar(0);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Logging.Warning($"Could not list saved cars for inspection: {ex.Message}");
        }
    }

    private void CycleInspection(int delta)
    {
        if (_inspectionCars.Count < 2)
            return;
        ShowInspectionCar(Cycle(UiState.Garage.InspectionIndex.Value, delta, _inspectionCars.Count));
    }

    private void ShowInspectionCar(int index)
    {
        if (index < 0 || index >= _inspectionCars.Count)
            return;
        UiState.Garage.InspectionIndex.Value = index;
        _explosionSource = null;
        _inspectionLoad?.Cancel();
        _inspectionLoad?.Dispose();
        _inspectionLoad = CancellationTokenSource.CreateLinkedTokenSource(_inspectionSession!.Token);
        var (id, _, model) = _inspectionCars[index];
        _ = LoadInspectionAsync(UiState.Garage.Inspection.Value!.Item!, id, model, _inspectionLoad.Token);
    }

    private async Task LoadInspectionAsync(CosmeticItem item, string id, Rad3d? model, CancellationToken token)
    {
        UiState.Garage.InspectionCar.Value = "Loading preview...";

        try
        {
            var cosmetics = CosmeticPreview.Wear(item);

            if (item.Kind == CosmeticKind.Wasted)
            {
                var worn = WornCosmetics(id);
                cosmetics.Stonecold = worn.Stonecold;
                cosmetics.OutlineColor = worn.OutlineColor;
                cosmetics.OutlineGradient = worn.OutlineGradient;
            }

            if (item.Kind == CosmeticKind.Skin && TrySkinValue(item.Value, out _, out var skinName))
                cosmetics.Skin = skinName;

            if (model == null)
            {
                var result = await Task.Run(() => ContentCache.PrepareAsync(Content.Value, id, AssetKind.Car, token), token);
                await LoadingWork.NextFrame;
                token.ThrowIfCancellationRequested();

                if (!result.Ok || BackendGameSparker.GetCar(id).Rad is not { } downloaded)
                    throw new IOException(result.Error ?? "Could not load this car.");
                model = downloaded;
            }

            if (cosmetics.WheelAsset != null)
            {
                await WheelPrefetch.PrepareAsync([cosmetics], token);
                await LoadingWork.NextFrame;

                if (WheelPrefetch.IsMissing([cosmetics]))
                    throw new IOException("Could not load these wheels.");
            }

            if (cosmetics.Skin is { } skin && CarSkins.IsArchiveSkin(skin))
            {
                await SkinPrefetch.PrepareAsync([cosmetics], token);
                await LoadingWork.NextFrame;

                if (SkinPrefetch.IsMissing([cosmetics]))
                    throw new IOException("Could not load that skin.");
            }

            token.ThrowIfCancellationRequested();
            SetInspectionCar(model, cosmetics);
            UiState.Garage.InspectionCar.Value = "";

            if (item.Kind == CosmeticKind.Wasted && cosmetics.Wasted == WastedStyle.Explosion)
            {
                _explosionSource = model;
                _explosionTick = 0;
            }
            else if (_visualOf?.Invoke(_inspectionCar!) is { } visual)
            {
                visual.PreviewWasted = item.Kind == CosmeticKind.Wasted;
                visual.PreviewTrail = item.Kind is CosmeticKind.Trail or CosmeticKind.SkidMarks or CosmeticKind.DustColor;
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            await LoadingWork.NextFrame;
            if (!token.IsCancellationRequested)
                UiState.Garage.InspectionCar.Value = ex.Message;
        }
    }

    private void SetInspectionCar(Rad3d model, CarCosmetics cosmetics)
    {
        var original = _backendCar!;
        var instance = CarPaint.CreateInstance(model, skin: cosmetics.Skin, wheelAsset: cosmetics.WheelAsset);
        _inspectionCar = new BackendCar(instance, 0, original.Position.X, original.Position.Z, true)
        {
            Cosmetics = cosmetics, Rotation = original.Rotation
        };
        _sceneCars[0] = _inspectionCar;
    }

    internal void TickInspection()
    {
        if (_explosionSource is not { } model || _inspectionCar is not { } car)
            return;

        if (++_explosionTick == (int)MathF.Round(0.1f * Physics.TargetTps) && _visualOf?.Invoke(car) is { } visual)
            visual.PreviewWasted = true;
        else if (_explosionTick >= 8 * Physics.TargetTps)
        {
            // Burning changes the mesh, so replay on a fresh instance.
            SetInspectionCar(model, car.Cosmetics);
            _explosionTick = 0;
        }
    }
}
