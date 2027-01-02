using System.Text;
using NFMWorld.Sfx;
using NFMWorldLibrary;
using NFMWorldLibrary.Backend;
using NFMWorldLibrary.Content;
using NFMWorldLibrary.Cosmetics;
using NFMWorldLibrary.Rad;
using NFMWorldLibrary.Radpack;
using NFMWorldLibrary.Util;

namespace NFMWorld.Gameplay;

/// <summary>A stock car wearing the item the archive's admin form describes.</summary>
public sealed partial class ArchivePreviewPhase
{
    /// <summary>Wreck effects play once, so they start over this often.</summary>
    private const int WreckTicks = (int)(8 * Physics.TargetTps);
    private const int DustTicks = 2;

    private Rad3d? _cosmeticBody;
    private CosmeticItem? _cosmeticItem;
    private CarVisual? _cosmeticCar;
    private MeshedGameObject? _floor;
    private int _cosmeticVersion;
    private int _cosmeticTick;
    private bool _orbited;
    private bool _zoomed;

    private bool CanOrbit => _model is not null || _cosmeticCar is not null;

    /// <summary>Changes the item without reloading the car. False when this preview shows something else.</summary>
    internal bool TryWear(ArchivePreviewRequest request)
    {
        if (_request.Mode != ArchivePreviewMode.Cosmetic
            || request.Mode != ArchivePreviewMode.Cosmetic
            || !string.Equals(request.Hash, _request.Hash, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(request.ArchiveUrl, _request.ArchiveUrl, StringComparison.Ordinal)
            || _failed && _cosmeticBody is null)
            return false;

        // While the car itself is still loading, it puts on whatever is current when it arrives.
        _cosmeticItem = request.Item;
        if (_cosmeticBody is not null)
            _ = ChangeItemAsync(request.Item);

        return true;
    }

    private async Task ChangeItemAsync(CosmeticItem? item)
    {
        try
        {
            await WearAsync(item);
        }
        catch (OperationCanceledException) when (_cancellation.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            await FailAsync("Could not preview the item", DescribeFailure(ex));
        }
    }

    private async Task WearAsync(CosmeticItem? item)
    {
        var version = ++_cosmeticVersion;
        var body = _cosmeticBody!;

        if (item is { Kind: CosmeticKind.Wheel } && ContentHashes.TryResolve(item.Value, out var wheel))
        {
            var bytes = RadpackCipher.Plain(await FetchAssetAsync(wheel));

            if (ContentHashes.OfAsset(bytes) != wheel
                || RadpackReader.Read(
                    bytes,
                    item.Value,
                    RadpackType.Wheel,
                    RadpackLimits.MaxCompressedBytes,
                    RadpackLimits.MaxDecompressedBytes
                ) is not RadpackRad3d asset
                || !WheelSwap.Preload(item.Value, asset.Rad))
                throw new InvalidDataException("That upload is not a usable wheel.");
        }
        else if (item is { Kind: CosmeticKind.Skin } && item.Value.Split('|', 2) is [var carId, var skin])
        {
            if (CarSkins.IsArchiveSkin(skin) && ContentHashes.TryResolve(skin, out var skinHash))
            {
                var bytes = RadpackCipher.Plain(await FetchAssetAsync(skinHash));

                if (ContentHashes.OfAsset(bytes) != skinHash
                    || RadpackReader.Read(
                        bytes,
                        item.Value,
                        RadpackType.Skin,
                        RadpackLimits.MaxCompressedBytes,
                        RadpackLimits.MaxDecompressedBytes
                    ) is not RadpackRad3d skinAsset
                    || !CarSkins.Preload(skin, skinAsset.Rad))
                    throw new InvalidDataException("That upload is not a usable skin.");

                body = CarSkins.Combine(body, skinAsset.Rad);
            }
            else
            {
                var source = await FetchSkinAsync(carId, skin);
                body = CarSkins.Combine(body, RadParser.ParseRad(Encoding.UTF8.GetString(source), carId));
            }
        }

        await LoadingWork.NextFrame;

        // A newer item, or the phase going away, overtook this one.
        if (!_cancellation.IsCancellationRequested && version == _cosmeticVersion)
            ShowCosmetic(body, item);
    }

    /// <summary>Best-effort load of a replay's archive skin before the viewer builds its car.</summary>
    private async Task PreloadReplaySkinAsync(CarCosmetics? cosmetics)
    {
        if (cosmetics?.Skin is not { } skin
            || !CarSkins.IsArchiveSkin(skin)
            || !ContentHashes.TryResolve(skin, out var hash))
            return;

        try
        {
            var bytes = RadpackCipher.Plain(await FetchAssetAsync(hash));

            if (ContentHashes.OfAsset(bytes) == hash
                && RadpackReader.Read(
                    bytes,
                    skin,
                    RadpackType.Skin,
                    RadpackLimits.MaxCompressedBytes,
                    RadpackLimits.MaxDecompressedBytes
                ) is RadpackRad3d asset)
                CarSkins.Preload(skin, asset.Rad);
        }
        catch (Exception ex) when (!_cancellation.IsCancellationRequested)
        {
            Logging.Warning($"Could not load the replay's skin '{skin}': {ex.Message}");
        }
    }

    private Task<byte[]> FetchAssetAsync(string hash)
#if NFMW_PREVIEW
        => Downloader(
            _request.Thumbnail? $"assets/{hash}/thumbnail-source": $"assets/{hash}",
            _request.ArchiveUrl,
            _cancellation.Token
        );
#else
    => Client.DownloadAsync(hash, RadpackLimits.MaxCompressedBytes, _cancellation.Token, _request.Thumbnail);
#endif

    private Task<byte[]> FetchSkinAsync(string carId, string skin)
#if NFMW_PREVIEW
        // This build ships no car models.
        => Downloader(
            $"assets/stock-skin?car={Uri.EscapeDataString(carId)}&name={Uri.EscapeDataString(skin)}",
            _request.ArchiveUrl,
            _cancellation.Token
        );
#else
    => Task.FromResult(CarSkins.ReadSource(carId, skin) ?? throw new InvalidDataException("That car has no such skin."));
#endif

    private void ShowCosmetic(Rad3d body, CosmeticItem? item)
    {
        var cosmetics = item is null? new CarCosmetics(): CosmeticPreview.Wear(item);
        var car = new BackendCar(CarPaint.CreateInstance(body, wheelAsset: cosmetics.WheelAsset), 0, 0, 0, true)
        {
            Cosmetics = cosmetics
        };

        if (_scene is null)
        {
            World.ResetValues();
            _floor = new MeshedGameObject(new Mesh(Floor())) { GetsShadowed = false };
            _scene = new Scene(GameSparker.GraphicsDevice, [_floor], Camera, []);
            _yaw = 145;
            _pitch = 14;
        }

        RemoveCosmeticCar();
        _cosmeticCar = new CarVisual(car, new CrashSoundQueue<MadSfx>())
        {
            PreviewTrail = item?.Kind is CosmeticKind.Trail or CosmeticKind.SkidMarks,
            PreviewWasted = item?.Kind == CosmeticKind.Wasted
        };
        _scene.Objects.Add(_cosmeticCar);
        _cosmeticTick = 0;
        _focus = new Vector3(0, (float)car.Position.Y, 0);

        // Trails, dust and wrecks reach well past the car.
        if (!_zoomed)
            _distance = Math.Clamp(
                car.Rad.MaxRadius
                * (item?.Kind is CosmeticKind.Trail or CosmeticKind.SkidMarks or CosmeticKind.DustColor or CosmeticKind.Wasted
                    ? 2.4f
                    : 1.7f),
                MinDistance,
                MaxDistance
            );
        UpdateModelCamera();
    }

    private void TickCosmetic()
    {
        var visual = _cosmeticCar!;
        _cosmeticTick++;

        if (visual.PreviewWasted && _cosmeticTick >= WreckTicks)
        {
            // Burning changes the mesh, so the next round needs a fresh car.
            ShowCosmetic(visual.Car.Rad, _cosmeticItem);
            visual = _cosmeticCar!;
        }

        if (_cosmeticItem?.Kind == CosmeticKind.DustColor && _cosmeticTick % DustTicks == 0)
            RaiseDust(visual);

        visual.GameTick();

        if (!_orbited && !_orbiting)
            _yaw =(_yaw + SpinDegreesPerSecond / 2 / Physics.TargetTps) % 360f;
        else
            _orbited = true;
        UpdateModelCamera();
    }

    /// <summary>The puffs a moving car would leave behind its rear wheels.</summary>
    private static void RaiseDust(CarVisual visual)
    {
        var wheels = visual.Car.CollisionWheels;

        for (var i = 0;
            i
            < 4;
            i++
        )
        {
            var position =(Vector3) wheels [i].Position;

            if (position.Z < 0)
                visual.Dust.AddDust(i, position.X, World.Ground, position.Z - 20, 0, -200, 1, 0, 0, null);
        }
    }

    /// <summary>Skid marks and dust need something to lie on.</summary>
    private static Rad3d Floor()
    {
        const float half = 20_000;
        var y = (float) World.Ground;

        return new Rad3d(
            [
                new Rad3dPoly(
                    new Color3(82, 88, 100),
                    null,
                    PolyType.Flat,
                    null,
                    0,
                    [new (-half, y, -half), new (half, y, -half), new (half, y, half), new (-half, y, half)]
                ) { Shade = PolyShade.Plain }
            ],
            false,
            "previewFloor"
        );
    }

    private void RemoveCosmeticCar()
    {
        if (_cosmeticCar is not { } old)
            return;
        _scene?.Objects.Remove(old);
        old.Dispose();
        _cosmeticCar = null;
    }

    private void DisposeCosmetic()
    {
        _cosmeticCar?.Dispose();
        _cosmeticCar = null;
        _floor?.Mesh.Dispose();
        _floor = null;
    }
}
