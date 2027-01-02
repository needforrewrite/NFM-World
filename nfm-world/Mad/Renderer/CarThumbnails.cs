using System.Runtime.InteropServices;
using System.Diagnostics;
using NFMWorld.DriverInterface.DriverInterface;
using NFMWorld.Graphics;
using NFMWorldLibrary;
using NFMWorldLibrary.Rad;
using NFMWorldLibrary.Util;
using NFMWorldLibrary.Content;
using NFMWorldLibrary.Cosmetics;
using NFMWorldLibrary.Radpack;
using SignalsDotnet;

namespace NFMWorld;

/// <summary>
/// Bakes each car into a small texture for the garage's cards, one or two a frame.
/// </summary>
/// <remarks>
/// A bake is a scene draw, so it borrows the caller's frame buffer and restores the
/// backbuffer before returning.
/// </remarks>
internal static class CarThumbnails
{
    private const int Width = 512;
    private const int Height = 256;
    private const int Supersampling = 4;
    private const int MaxOnlineModelLoads = 2;
    private const float Fov = 34f;
    private const float NearPlane = 50f;
    private const float FrameFill = 0.88f;

    private static readonly Dictionary<string, Entry> Cache =
        new(StringComparer.OrdinalIgnoreCase);

    private static readonly Dictionary<string, WeakReference<Signal<bool>>> Ready =
        new(StringComparer.OrdinalIgnoreCase);

    private static readonly Queue<(string Id, Rad3d Rad, int Version, long ReadyAfterFrame)> Pending = new();
    private static readonly List<(IDisposable Target, long AfterFrame)> Retired = [];
    private static readonly Dictionary<string, int> Versions = new(StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> Queued = new(StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<object> Users = new(ReferenceEqualityComparer.Instance);
    private static int _nextVersion;
    private static readonly HashSet<string> LoadingModels = new(StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> FailedModels = new(StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> SkinPrefetches = new(StringComparer.OrdinalIgnoreCase);
    private static CancellationTokenSource? _modelLoads;

    private const string StockPrefix = "$stock/";

    private const string WheelAssetPrefix = "$wheel/asset/";

    /// <summary>Items in popups, whose pictures are drawn whatever phase is showing.</summary>
    private static readonly Dictionary<string, CosmeticItem> Notices = new(StringComparer.OrdinalIgnoreCase);

    private const string ItemPrefix = "$item/";
    private const int ItemSize = 256;
    private static readonly List<AtlasPage> Pages = [];

    private static readonly Dictionary<string, CosmeticItem> Items = new(StringComparer.OrdinalIgnoreCase);
    private static Rad3d? _sample;
    private static Rad3d? _outlinedSample;

    private static long _nextTrim;

    private static RewardOrbit? _reward;

    private sealed record Entry(IDisposable Target, IImage Image, Rad3d Rad)
    {
        public long Used = Stopwatch.GetTimestamp();
    }

    /// <summary>Flips when a card's image is (re)rendered. Cards bind to their own signal.</summary>
    public static Signal<bool> ReadySignal(string id)
    {
        if (Ready.TryGetValue(id, out var reference) && reference.TryGetTarget(out var current))
            return current;
        var signal = new Signal<bool>(Cache.ContainsKey(id));
        Ready[id] = new(signal);

        return signal;
    }

    public static IImage? Get(string id)
    {
        if (!Cache.TryGetValue(id, out var entry))
            return null;
        entry.Used = Stopwatch.GetTimestamp();

        return entry.Image;
    }

    public static void BeginUse(object owner) => Users.Add(owner);

    public static void EndUse(object owner)
    {
        Users.Remove(owner);

        if (Users.Count != 0)
            return;
        CancelModelLoads();
        Pending.Clear();
        Queued.Clear();
        Versions.Clear();
    }

    public static void Request(string id, Rad3d rad)
    {
        if (id.Length == 0 || Cache.ContainsKey(id) || Queued.Contains(id))
            return;

        if (IsCarKey(id)
            && CarCosmeticsStore.Get(id).Skin is { } skin
            && CarSkins.IsArchiveSkin(skin)
            && !ContentCache.IsPrepared(skin))
        {
            if (!FailedModels.Contains(id) && SkinPrefetches.Add(id))
                _ = PrefetchCarSkinAsync(id, rad);

            return;
        }

        if (!Queued.Add(id))
            return;

        var version = Versions[id] = ++_nextVersion;
        Pending.Enqueue((id, rad, version, LoadingWork.FrameId + 1));
    }

    private static bool IsCarKey(string id)
        => !IsStockKey(id) && !IsItemKey(id) && !IsWheelAssetKey(id);

    private static async Task PrefetchCarSkinAsync(string id, Rad3d rad)
    {
        try
        {
            await Gameplay.SkinPrefetch.PrepareAsync([CarCosmeticsStore.Get(id)]);
            await LoadingWork.NextFrame;
            SkinPrefetches.Remove(id);

            if (CarCosmeticsStore.Get(id).Skin is { } skin
                && CarSkins.IsArchiveSkin(skin)
                && !ContentCache.IsPrepared(skin))
            {
                FailedModels.Add(id);

                return;
            }

            Request(id, rad);
        }
        catch (Exception ex)
        {
            SkinPrefetches.Remove(id);
            FailedModels.Add(id);
            Logging.Warning($"Could not prepare the skin for thumbnail '{id}': {ex.Message}");
        }
    }

    /// <summary>The image of a car as it was made, without the player's paint and cosmetics.</summary>
    public static string StockKey(string id) => StockPrefix + id;

    private static bool IsStockKey(string key) => key.StartsWith(StockPrefix, StringComparison.Ordinal);

    private static string CarId(string key) => IsStockKey(key) ? key[StockPrefix.Length..] : key;

    public static bool RequestKnown(string id, ArchiveContentClient? archive = null)
    {
        var car = CarId(id);

        if (Cache.ContainsKey(id) || Queued.Contains(id) || LoadingModels.Contains(id))
            return true;

        if (FailedModels.Contains(id))
            return false;

        if (BackendGameSparker.FindLoadedCar(car) is { } model)
        {
            Request(id, model);

            return true;
        }

        if (Users.Count > 0
            && RadpackReader.IsArchiveId(car)
            && (archive is null ? ContentCache.IsPrepared(car) : LoadingModels.Count < MaxOnlineModelLoads))
        {
            LoadingModels.Add(id);
            _modelLoads ??= new CancellationTokenSource();
            _ = LoadModelAsync(id, archive, _modelLoads.Token);
        }

        return true;
    }

    private static async Task LoadModelAsync(string id, ArchiveContentClient? archive, CancellationToken cancellation)
    {
        using var loading = archive is null ? LoadingWork.Begin("Loading car preview...") : null;
        var car = CarId(id);
        Rad3d? model = null;

        try
        {
            model = await Task.Run(
                async () =>
                {
                    if (archive is not null)
                    {
                        var prepared = await ContentCache.PrepareAsync(archive, car, AssetKind.Car, cancellation);

                        if (!prepared.Ok)
                            throw new InvalidDataException(prepared.Error);
                    }

                    cancellation.ThrowIfCancellationRequested();

                    return RadpackReader.TryReadModel(car, RadpackType.Car, out _);
                },
                cancellation
            );
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex)
        {
            if (!cancellation.IsCancellationRequested)
                Logging.Warning($"Could not load car thumbnail '{id}': {ex.Message}");
        }

        await LoadingWork.NextFrame;

        if (cancellation.IsCancellationRequested)
            return;

        LoadingModels.Remove(id);
        if (model is not null)
            Request(id, model);
        else if (archive is not null)
            FailedModels.Add(id);
    }

    private static void CancelModelLoads()
    {
        _modelLoads?.Cancel();
        _modelLoads?.Dispose();
        _modelLoads = null;
        LoadingModels.Clear();
        FailedModels.Clear();
    }

    public static string WheelAssetKey(string asset) => WheelAssetPrefix + asset;

    public static bool IsWheelAssetKey(string key) => key.StartsWith(WheelAssetPrefix, StringComparison.Ordinal);

    /// <summary>A downloaded wheel asset, shown as it fits <paramref name="rad"/>.</summary>
    public static void RequestWheelAsset(string asset, Rad3d rad)
    {
        var key = WheelAssetKey(asset);

        if (Cache.ContainsKey(key)
            || Queued.Contains(key)
            || rad.Wheels.Length == 0
            || !ContentCache.IsPrepared(asset))
            return;
        var source = CarPaint.CreateInstance(rad);
        WheelSwap.Apply(source, asset);
        RequestWheelModel(key, source);
    }

    public static void RequestForNotice(CosmeticItem item)
    {
        switch (item.Kind)
        {
            // The popup draws an icon for these.
            case CosmeticKind.Trail or CosmeticKind.SkidMarks or CosmeticKind.DustColor or CosmeticKind.Wasted:

                return;
            case CosmeticKind.Wheel:
                _ = RequestWheelForNoticeAsync(item);

                return;
            case CosmeticKind.Skin when Gameplay.SkinPrefetch.ArchiveSkinOf(item) is { } skin:
                _ = RequestSkinForNoticeAsync(item, skin);

                return;
            default:
                Notices[ItemKey(item)] = item;

                return;
        }
    }

    private static async Task RequestSkinForNoticeAsync(CosmeticItem item, string skin)
    {
        await Gameplay.SkinPrefetch.PrepareAsync([new CarCosmetics { Skin = skin }]);
        await LoadingWork.NextFrame;
        if (ContentCache.IsPrepared(skin))
            Notices[ItemKey(item)] = item;
    }

    private static async Task RequestWheelForNoticeAsync(CosmeticItem item)
    {
        await Gameplay.WheelPrefetch.PrepareAsync([new CarCosmetics { WheelAsset = item.Value }]);
        await LoadingWork.NextFrame;
        if (ContentCache.IsPrepared(item.Value))
            Notices[WheelAssetKey(item.Value)] = item;
    }

    /// <summary>Called every frame, before the phase draws.</summary>
    public static void RenderNotices(ICommandBuffer cb)
    {
        if (_reward is { } preview)
        {
            try
            {
                using var profile = FrameProfile.Measure(FrameProfilePhase.RewardPreview);
                preview.Render(cb);
            }
            catch (Exception ex)
            {
                Logging.Warning($"Reward preview failed: {ex.Message}");
                EndReward();
            }
        }

        if (Notices.Count == 0)
            return;

        foreach (var (key, item) in Notices.ToArray())
            if (Cache.ContainsKey(key) || FailedModels.Contains(key) || !RequestNotice(item))
                Notices.Remove(key);

        // Otherwise whoever is using the pictures draws these as well.
        if (Users.Count == 0)
            RenderPending(cb, static _ => false);
    }

    private static bool RequestNotice(CosmeticItem item)
    {
        if (item.Kind != CosmeticKind.Wheel)
            return RequestItem(item);
        if (BackendGameSparker.cars.Values.SelectMany(cars => cars).FirstOrDefault(NFMWorldLibrary.Backend.BackendCar.IsDrivable)
            is not { } car)
            return false;
        RequestWheelAsset(item.Value, car);

        return true;
    }

    private sealed class AtlasPage(int cellSize, int columns)
    {
        public readonly int CellSize = cellSize;
        public readonly int Columns = columns;
        public readonly Stack<int> Free = new(Enumerable.Range(0, columns * columns).Reverse());
        public readonly IRenderTarget Target = GameSparker.GraphicsDevice.CreateRenderTarget(
            new RenderTargetDesc(cellSize * columns, cellSize * columns, TextureFormat.Rgba8, HasDepthStencil: false)
        );
    }

    private sealed class AtlasSlot(AtlasPage page, int index) : IDisposable
    {
        public IRenderTarget Target => page.Target;
        public int X => index % page.Columns * page.CellSize;
        public int Y => index / page.Columns * page.CellSize;

        public void Dispose()
        {
            page.Free.Push(index);

            if (page.Free.Count != page.Columns * page.Columns)
                return;
            Pages.Remove(page);
            page.Target.Dispose();
        }
    }

    // Sharing a texture lets ShapeBatch draw adjacent cards without flushing between them.
    private static void BakeCard(
        ICommandBuffer cb,
        string key,
        Rad3d original,
        Rad3d model,
        int width,
        int height,
        CarCosmetics? cosmetics,
        float outline
    )
    {
        var page = Pages.Find(p => p.CellSize == width && p.Free.Count > 0);

        if (page == null)
        {
            page = new AtlasPage(width, width == ItemSize ? 6 : 2);
            Pages.Add(page);
        }

        var slot = new AtlasSlot(page, page.Free.Pop());

        try
        {
            RenderInto(
                cb,
                model,
                width,
                height,
                new Vector3(0.85f, -0.24f, 0.46f),
                cosmetics,
                outline,
                Supersampling,
                slot
            );
        }
        catch
        {
            slot.Dispose();

            throw;
        }

        var texture = slot.Target.ColorTexture;
        var top = GameSparker.GraphicsDevice.HasBottomLeftFramebufferOrigin ? texture.Height - slot.Y - height : slot.Y;
        Store(key, slot, original, new ThumbnailRegion(texture, slot.X, top, width, height));
    }

    /// <summary>Items that look the same share an image.</summary>
    public static string ItemKey(CosmeticItem item)
        => $"{ItemPrefix}{item.Kind}/{item.Value}/{string.Join(',', item.Colors)}";

    public static bool IsItemKey(string key) => key.StartsWith(ItemPrefix, StringComparison.Ordinal);

    internal static void RequestVisibleItem(CosmeticItem item, string key)
    {
        if (!Queued.Contains(key) && !Cache.ContainsKey(key) && !FailedModels.Contains(key))
            RequestItem(item);
    }

    /// <summary>
    /// A paint or outline item on a sample ball, or a skin on its own car. False when there is
    /// nothing to draw it on.
    /// </summary>
    public static bool RequestItem(CosmeticItem item)
    {
        Rad3d? model;

        switch (item.Kind)
        {
            case CosmeticKind.Skin:
                model = item.Value.Split('|', 2) is [var carId, _] ? BackendGameSparker.FindLoadedCar(carId) : null;

                break;
            case CosmeticKind.OutlineColor or CosmeticKind.OutlineGradient or CosmeticKind.Stonecold:
                model = _outlinedSample ??= SampleBall(7, 12, LineType.Flat, new Color3(176, 186, 204));

                break;
            default:
                model = _sample ??= SampleBall(14, 24, null, new Color3(130, 140, 160));

                break;
        }

        var key = ItemKey(item);

        if (model is null)
        {
            if (item.Kind == CosmeticKind.Skin
                && item.Value.Split('|', 2) is [var itemCarId, _]
                && RadpackReader.IsArchiveId(itemCarId)
                && !FailedModels.Contains(key))
            {
                if (SkinPrefetches.Add(key))
                    _ = LoadItemCarAsync(key, item, itemCarId);

                return true;
            }

            return false;
        }

        if (FailedModels.Contains(key))
            return false;

        if (item.Kind == CosmeticKind.Skin
            && Gameplay.SkinPrefetch.ArchiveSkinOf(item) is { } archiveSkin
            && !ContentCache.IsPrepared(archiveSkin))
        {
            if (SkinPrefetches.Add(key))
                _ = PrefetchItemSkinAsync(key, item, archiveSkin);

            return true;
        }

        Items[key] = item;
        Request(key, model);

        return true;
    }

    private static async Task LoadItemCarAsync(string key, CosmeticItem item, string carId)
    {
        try
        {
            var prepared = await ContentCache.PrepareAsync(
                Gameplay.GarageController.ContentClient,
                carId,
                AssetKind.Car,
                CancellationToken.None
            );
            await LoadingWork.NextFrame;
            SkinPrefetches.Remove(key);

            if (!prepared.Ok || BackendGameSparker.GetCar(carId).Rad is null)
            {
                FailedModels.Add(key);

                return;
            }

            RequestItem(item);
        }
        catch (Exception ex)
        {
            SkinPrefetches.Remove(key);
            FailedModels.Add(key);
            Logging.Warning($"Could not prepare the car for thumbnail '{key}': {ex.Message}");
        }
    }

    private static async Task PrefetchItemSkinAsync(string key, CosmeticItem item, string skin)
    {
        try
        {
            await Gameplay.SkinPrefetch.PrepareAsync([new CarCosmetics { Skin = skin }]);
            await LoadingWork.NextFrame;
            SkinPrefetches.Remove(key);

            if (!ContentCache.IsPrepared(skin))
            {
                FailedModels.Add(key);

                return;
            }

            if (!RequestItem(item))
                FailedModels.Add(key);
        }
        catch (Exception ex)
        {
            SkinPrefetches.Remove(key);
            FailedModels.Add(key);
            Logging.Warning($"Could not prepare the skin for thumbnail '{key}': {ex.Message}");
        }
    }

    private static Rad3d SampleBall(int rings, int segments, LineType? lines, Color3 color)
    {
        const float radius = 100;

        Vector3 Point(int ring, int segment)
        {
            var (y, r) = MathF.SinCos(MathF.PI * ring / rings - MathF.PI / 2);
            var (z, x) = MathF.SinCos(MathF.Tau * segment / segments);

            return new Vector3(x * r, y, z * r) * radius;
        }

        var polys = new List<Rad3dPoly>();

        for (var ring = 0; ring < rings; ring++)

        for (var segment = 0; segment < segments; segment++)
        {
            List<Vector3> points = [Point(ring, segment)];
            if (ring > 0)
                points.Add(Point(ring, segment + 1));
            points.Add(Point(ring + 1, segment + 1));
            if (ring < rings - 1)
                points.Add(Point(ring + 1, segment));
            polys.Add(new Rad3dPoly(color, 0, PolyType.Flat, lines, 0, points.ToArray()) { Shade = PolyShade.Plain });
        }

        return new Rad3d(polys.ToArray(), false, "cosmeticSample");
    }

    private static CarCosmetics SampleCosmetics(CosmeticItem item)
    {
        var cosmetics = CosmeticPreview.Wear(item);

        // The ball is small, so patterns are drawn larger. Flames reach along the body and would cover it.
        if (cosmetics.Finishes is [ { Pattern: not (FinishPattern.None or FinishPattern.Flames) } finish, ..])
            finish.PatternScale = 2;

        return cosmetics;
    }

    private static void RenderItem(ICommandBuffer cb, string key, CosmeticItem item, Rad3d rad)
    {
        var skin = item.Kind == CosmeticKind.Skin;
        var model = skin ? CarPaint.CreateInstance(rad, skin: item.Value[(item.Value.IndexOf('|') + 1)..]) : rad;
        BakeCard(
            cb,
            key,
            rad,
            model,
            ItemSize,
            skin ? ItemSize / 2 : ItemSize,
            skin ? null : SampleCosmetics(item),
            skin ? 0.75f : 4f
        );
    }

    private static void RequestWheelModel(string key, Rad3d source)
    {
        var wheels = source.RenderWheels.Where(wheel => wheel.Height != 0);
        var wheel = wheels.FirstOrDefault(wheel => wheel.Position.X >= 0);
        if (wheel.Height == 0)
            wheel = wheels.FirstOrDefault();
        if (wheel.Height == 0)
            wheel = source.RenderWheels[0];
        Request(key, new WheelMeshBuilder(wheel, source.Rims).BuildModel());
    }

    /// <summary>Drops a baked image so the next request renders it again (used after painting).</summary>
    public static void Invalidate(string id)
    {
        if (Cache.Remove(id, out var entry))
            Retired.Add((entry.Target, LoadingWork.FrameId + 1));

        FailedModels.Remove(id);
        Queued.Remove(id);
        Versions.Remove(id);
        if (Ready.TryGetValue(id, out var reference) && reference.TryGetTarget(out var signal))
            signal.Value = false;
    }

    public static void InvalidateAll()
    {
        foreach (var (id, entry) in Cache.ToArray())
        {
            Invalidate(id);
            Request(id, entry.Rad);
        }
    }

    /// <summary>Renders at most one queued car. Called from the garage phase's frame.</summary>
    public static void RenderPending(ICommandBuffer cb, Func<string, bool> visible)
    {
        var now = System.Environment.TickCount64;

        if (now >= _nextTrim)
        {
            TrimUnused(visible);
            _nextTrim = now + 1000;
        }

        if (_reward is { } reward && Queued.Contains(reward.Key))
        {
            for (var i = Pending.Count; i > 0 && Pending.Peek().Id != reward.Key; i--)
                Pending.Enqueue(Pending.Dequeue());
        }

        (string Id, Rad3d Rad, int Version, long ReadyAfterFrame) next = default;
        var found = false;

        for (var remaining = Pending.Count; remaining > 0; remaining--)
        {
            var pending = Pending.Dequeue();

            if (pending.Version != Versions.GetValueOrDefault(pending.Id))
                continue;

            if (pending.ReadyAfterFrame > LoadingWork.FrameId)
            {
                Pending.Enqueue(pending);

                continue;
            }

            if (!visible(pending.Id) && !Notices.ContainsKey(pending.Id))
            {
                Queued.Remove(pending.Id);
                Versions.Remove(pending.Id);

                continue;
            }

            next = pending;
            found = true;

            break;
        }

        if (!found)
            return;
        var (id, rad, _, _) = next;

        try
        {
            using var profile = FrameProfile.Measure(FrameProfilePhase.ThumbnailBake);
            Render(cb, id, rad);
        }
        catch (Exception ex)
        {
            // A model that cannot be drawn only costs its card image.
            FailedModels.Add(id);
            Logging.Warning($"Could not render a car thumbnail for '{id}': {ex.Message}");
        }
        finally
        {
            Queued.Remove(id);
            Versions.Remove(id);
        }
    }

    public static void TrimUnused(Func<string, bool>? visible = null, bool clear = false)
    {
        if (!clear && visible is null && Users.Count > 0)
            return;
        var now = Stopwatch.GetTimestamp();
        if (visible is not null)
            foreach (var pair in Cache)
                if (visible(pair.Key))
                    pair.Value.Used = now;
        var unused = Cache.Where(pair => visible is null || !visible(pair.Key))
            .OrderBy(pair => pair.Value.Used).ToArray();
        var excess = Math.Max(0, unused.Length - 32);

        foreach (var pair in unused)
        {
            if (!clear && excess <= 0 && Stopwatch.GetElapsedTime(pair.Value.Used, now) < TimeSpan.FromMinutes(2))
                continue;
            Invalidate(pair.Key);
            excess--;
        }

        foreach (var pair in Ready.Where(pair => !pair.Value.TryGetTarget(out _)).ToArray())
            Ready.Remove(pair.Key);

        if (clear || (visible is null && Users.Count == 0 && Notices.Count == 0))
        {
            Pending.Clear();
            Queued.Clear();
            Versions.Clear();

            if (clear)
            {
                CancelModelLoads();
                Users.Clear();
            }
        }

        if (clear)
            ReleaseRetired(force: true);
    }

    // Image nodes stop referencing retired textures when the UI scheduler flushes.
    public static void ReleaseRetired(bool force = false)
    {
        for (var index = Retired.Count - 1; index >= 0; index--)
        {
            if (!force && Retired[index].AfterFrame > LoadingWork.FrameId)
                continue;
            Retired[index].Target.Dispose();
            Retired.RemoveAt(index);
        }
    }

    private static void Render(ICommandBuffer cb, string id, Rad3d rad)
    {
        if (IsItemKey(id))
        {
            if (Items.TryGetValue(id, out var item))
                RenderItem(cb, id, item, rad);

            return;
        }

        var square = id.StartsWith("$wheel/", StringComparison.Ordinal);
        var cosmetics = square || IsStockKey(id) ? null : CarCosmeticsStore.Get(id);

        if (cosmetics is not null)
        {
            rad = CarPaint.CreateInstance(rad, skin: cosmetics.Skin);
            CarPaint.Apply(rad, id);
        }

        if (IsWheelAssetKey(id))
        {
            BakeCard(cb, id, rad, rad, Width, Width, null, 0.75f);

            return;
        }

        var target = RenderModel(cb, rad, Width, square ? Width : Height, new Vector3(0.85f, -0.24f, 0.46f), cosmetics);
        Store(id, target, rad, TheGraphics.G.WrapTexture(target.ColorTexture)!);
    }

    private static void Store(string id, IDisposable target, Rad3d rad, IImage image)
    {
        if (Cache.Remove(id, out var previous))
            Retired.Add((previous.Target, LoadingWork.FrameId + 1));
        Cache[id] = new(target, image, rad);
        ReadySignal(id).Value = true;
    }

    internal static RewardOrbit? BeginReward(CosmeticItem item)
    {
        if (_reward?.Item.Id == item.Id)
            return _reward;
        EndReward();

        return _reward = item.Kind is CosmeticKind.Wheel or CosmeticKind.Skin ? new RewardOrbit(item) : null;
    }

    internal static void EndReward()
    {
        _reward?.Dispose();
        _reward = null;
    }

    internal sealed class RewardOrbit(CosmeticItem item) : IDisposable
    {
        internal CosmeticItem Item => item;
        internal string Key { get; } = item.Kind == CosmeticKind.Skin ? ItemKey(item) : WheelAssetKey(item.Value);
        internal readonly Signal<IImage?> Image = new(null);

        private readonly PerspectiveCamera _camera = new()
        {
            Fov = CarThumbnails.Fov, Near = NearPlane, UpWithoutInterpolation = -Vector3.UnitY
        };

        private Vector3 _center;
        private float _distance;
        private readonly List<MeshedGameObject> _wheels = [];
        private MeshedGameObject? _body;
        private RenderQueue? _queue;
        private IRenderTarget? _target;
        private float _yaw = 1.06f, _pitch = -0.24f;
        private long _last = Stopwatch.GetTimestamp();

        internal void Drag(float dx, float dy)
        {
            _yaw -= dx * 0.009f;
            _pitch = Math.Clamp(_pitch + dy * 0.008f, -1.3f, 1.3f);
            _last = Stopwatch.GetTimestamp() + Stopwatch.Frequency;
        }

        internal void Render(ICommandBuffer cb)
        {
            var skin = item.Kind == CosmeticKind.Skin;
            const int height = 640;
            var width = skin ? 1280 : height;

            if (_body == null)
            {
                if (!Cache.TryGetValue(Key, out var entry))
                    return;

                var rad = skin ? CarPaint.CreateInstance(entry.Rad, skin: item.Value.Split('|', 2)[1]) : entry.Rad;
                _body = new MeshedGameObject(new Mesh(rad)) { GetsShadowed = false };
                foreach (var wheel in rad.RenderWheels)
                    _wheels.Add(new WheelMeshBuilder(wheel, rad.Rims).BuildGameObject(_body));
                _body.Children = _wheels.ToArray();
                _body.OnBeforeRender(1f);
                var points = new List<Vector3>();
                AddMeshPoints(_body, points);
                foreach (var wheel in _wheels)
                    AddMeshPoints(wheel, points);

                // A fixed bounding sphere keeps the orbit stable even when viewed end-on.
                _camera.Width = width;
                _camera.Height = height;
                _center = ModelCenter(points);
                _camera.LookAtWithoutInterpolation = _center;
                var radius = points.Count == 0 ? 0f : points.Max(p => (p - _center).Length());
                var halfAngle = MathF.Atan(FrameFill * MathF.Tan(Fov * MathF.PI / 360));
                _distance = MathF.Max(radius + NearPlane * 2, radius / MathF.Sin(halfAngle));
                _queue = new RenderQueue(GameSparker.GraphicsDevice);
                _target = GameSparker.GraphicsDevice.CreateRenderTarget(
                    new RenderTargetDesc(width, height, TextureFormat.Rgba8, HasDepthStencil: true)
                );
                Image.Value = TheGraphics.G.WrapTexture(_target.ColorTexture);
            }

            var now = Stopwatch.GetTimestamp();

            if (now > _last)
            {
                _yaw += Math.Min(0.1f, (float)Stopwatch.GetElapsedTime(_last, now).TotalSeconds) * 0.32f;
                _last = now;
            }

            var direction = new Vector3(
                MathF.Sin(_yaw) * MathF.Cos(_pitch),
                MathF.Sin(_pitch),
                MathF.Cos(_yaw) * MathF.Cos(_pitch)
            );

            try
            {
                cb.SetRenderTarget(_target!);
                cb.SetViewport(new Viewport(0, 0, width, height));
                cb.SetScissorRect(new ScissorRect(0, 0, width, height));
                cb.Clear(ClearOptions.Color | ClearOptions.Depth, new ColorRgba(0, 0, 0, 0));
                _queue!.Clear();
                _camera.PositionWithoutInterpolation = _center + direction * _distance;
                _camera.OnBeforeRender(1f);
                DrawModel(cb, _body, _camera, _queue, 1.5f);
            }
            finally
            {
                cb.SetRenderTarget(null);
                cb.SetViewport(new Viewport(0, 0, GameSparker.Game.Window.Width, GameSparker.Game.Window.Height));
                GameSparker.Game.SetFullScreenScissor(cb);
            }
        }

        public void Dispose()
        {
            Image.Value = null;
            _queue?.Dispose();
            _body?.Mesh.Dispose();
            foreach (var wheel in _wheels)
                wheel.Mesh.Dispose();
            if (_target != null)
                Retired.Add((_target, LoadingWork.FrameId + 1));
        }
    }

    private static void DrawModel(
        ICommandBuffer cb,
        MeshedGameObject body,
        PerspectiveCamera camera,
        RenderQueue queue,
        float outline
    )
    {
        var oldSnap = World.Snap;
        var oldFade = World.FadeFrom;
        var oldThickness = World.OutlineThickness;
        var oldPixels = World.PixelOutlines;
        var oldOutlineBehavior = World.DistantOutlineBehavior;

        try
        {
            World.Snap = new Color3(0, 0, 0);
            World.FadeFrom = 100_000;
            World.OutlineThickness = outline;
            World.PixelOutlines = false;
            World.DistantOutlineBehavior = DistantOutlineBehavior.AlwaysRender;
            queue.Begin(camera, null);
            body.SubmitDraws(queue, camera, null, RenderPass.Main());
            queue.Flush(cb);
        }
        finally
        {
            World.Snap = oldSnap;
            World.FadeFrom = oldFade;
            World.OutlineThickness = oldThickness;
            World.PixelOutlines = oldPixels;
            World.DistantOutlineBehavior = oldOutlineBehavior;
        }
    }

    internal static IRenderTarget RenderModel(
        ICommandBuffer cb,
        Rad3d rad,
        int width,
        int height,
        Vector3 direction,
        CarCosmetics? cosmetics = null,
        float outline = 0.75f,
        int supersampling = Supersampling
    )
        => RenderInto(cb, rad, width, height, direction, cosmetics, outline, supersampling, null);

    private static IRenderTarget RenderInto(
        ICommandBuffer cb,
        Rad3d rad,
        int width,
        int height,
        Vector3 direction,
        CarCosmetics? cosmetics,
        float outline,
        int supersampling,
        AtlasSlot? slot
    )
    {
        supersampling = Math.Max(1, supersampling);
        var direct = supersampling == 1;
        var renderWidth = width * supersampling;
        var renderHeight = height * supersampling;
        var target = slot?.Target
                     ?? GameSparker.GraphicsDevice.CreateRenderTarget(
                         new RenderTargetDesc(width, height, TextureFormat.Rgba8, HasDepthStencil: direct)
                     );

        try
        {
            using IRenderTarget? samples = direct
                ? null
                : GameSparker.GraphicsDevice.CreateRenderTarget(
                    new RenderTargetDesc(renderWidth, renderHeight, TextureFormat.Rgba8)
                );
            cb.SetRenderTarget(direct ? target : samples!);
            cb.SetViewport(new Viewport(0, 0, renderWidth, renderHeight));
            cb.SetScissorRect(new ScissorRect(0, 0, renderWidth, renderHeight));
            cb.Clear(ClearOptions.Color | ClearOptions.Depth, new ColorRgba(0, 0, 0, 0));

            using var mesh = new Mesh(rad);
            mesh.Cosmetics = cosmetics;
            var body = new MeshedGameObject(mesh) { GetsShadowed = false };
            var wheels = new List<MeshedGameObject>();

            try
            {
                foreach (var wheel in rad.RenderWheels)
                    wheels.Add(new WheelMeshBuilder(wheel, rad.Rims).BuildGameObject(body));
                foreach (var wheel in wheels)
                    wheel.Mesh.Cosmetics = Mesh.WheelCosmetics(cosmetics);
                body.Children = wheels.ToArray();
                body.OnBeforeRender(1f);

                var points = new List<Vector3>();
                AddMeshPoints(body, points);
                foreach (var wheel in wheels)
                    AddMeshPoints(wheel, points);
                using var queue = new RenderQueue(GameSparker.GraphicsDevice);
                var camera = FitCamera(points, renderWidth, renderHeight, Vector3.Normalize(direction));
                DrawModel(cb, body, camera, queue, outline * supersampling);
            }
            finally
            {
                foreach (var wheel in wheels)
                    wheel.Mesh.Dispose();
            }

            if (!direct)
                Downsample(cb, samples!.ColorTexture, target, width, height, supersampling, slot?.X ?? 0, slot?.Y ?? 0);

            return target;
        }
        catch
        {
            if (slot == null)
                target.Dispose();

            throw;
        }
        finally
        {
            cb.SetRenderTarget(null);
            cb.SetViewport(new Viewport(0, 0, GameSparker.Game.Window.Width, GameSparker.Game.Window.Height));
            GameSparker.Game.SetFullScreenScissor(cb);
        }
    }

    private static void Downsample(
        ICommandBuffer cb,
        ITexture source,
        IRenderTarget target,
        int width,
        int height,
        int supersampling,
        int x,
        int y
    )
    {
        var device = GameSparker.GraphicsDevice;
        // Store the image's top row at V=0 for UI sampling, including on GL.
        float[] vertices = [-1, -1, 0, 1, 3, -1, 2, 1, -1, 3, 0, -1];
        var bytes = MemoryMarshal.AsBytes(vertices.AsSpan());
        using var buffer = device.CreateBuffer(
            new BufferDesc(BufferKind.Vertex, BufferUsage.Immutable, bytes.Length),
            bytes
        );
        using var sampler = device.CreateSampler(
            new SamplerDesc(
                Filter: TextureFilter.Linear,
                AddressU: TextureAddressMode.Clamp,
                AddressV: TextureAddressMode.Clamp
            )
        );
        cb.SetRenderTarget(target);
        cb.SetViewport(new Viewport(x, y, width, height));
        cb.SetScissorRect(new ScissorRect(x, y, width, height));
        cb.SetPipeline(Effects.ThumbnailPipeline);
        cb.SetVertexBuffer(0, buffer, 16);
        Effects.ThumbnailParameters.TexelSize.SetValue(
            cb,
            new Vector2(1f / (width * supersampling), 1f / (height * supersampling))
        );
        Effects.ThumbnailParameters.Texture.SetValue(cb, source, sampler);
        cb.Draw(0, 1);
    }

    private static void AddMeshPoints(MeshedGameObject obj, List<Vector3> points)
    {
        var transform = obj.MatrixWorld;
        foreach (var poly in obj.Mesh.Polys)
        foreach (var point in poly.Points)
            points.Add(Vector3.Transform(point, transform));
    }

    private static Vector3 ModelCenter(IReadOnlyList<Vector3> points)
        => points.Count > 0
            ? (points.Aggregate(Vector3.Min) + points.Aggregate(Vector3.Max)) * 0.5f
            : Vector3.Zero;

    private static PerspectiveCamera FitCamera(IReadOnlyList<Vector3> points, int width, int height, Vector3 direction)
    {
        var center = ModelCenter(points);
        var right = Vector3.Normalize(Vector3.Cross(-direction, -Vector3.UnitY));
        var up = Vector3.Cross(right, -direction);
        var tanVertical = MathF.Tan(Fov * MathF.PI / 360);
        var tanHorizontal = tanVertical * width / height;
        var distance = 50f;

        foreach (var point in points)
        {
            var relative = point - center;
            var depth = Vector3.Dot(relative, direction);
            distance = MathF.Max(distance, depth + NearPlane * 2);
            distance = MathF.Max(
                distance,
                depth
                + 1.12f
                * MathF.Max(
                    MathF.Abs(Vector3.Dot(relative, right)) / tanHorizontal,
                    MathF.Abs(Vector3.Dot(relative, up)) / tanVertical
                )
            );
        }

        var camera = new ThumbnailCamera(points)
        {
            Fov = Fov, Width = width, Height = height, Near = NearPlane,
            PositionWithoutInterpolation = center + direction * distance,
            LookAtWithoutInterpolation = center,
            UpWithoutInterpolation = -Vector3.UnitY
        };
        camera.OnBeforeRender(1f);

        return camera;
    }

    private sealed class ThumbnailCamera(IReadOnlyList<Vector3> points) : PerspectiveCamera
    {
        public override void OnBeforeRender(float alpha)
        {
            base.OnBeforeRender(alpha);

            if (points.Count == 0)
                return;

            var minimum = new Vector2(float.PositiveInfinity);
            var maximum = new Vector2(float.NegativeInfinity);

            foreach (var point in points)
            {
                var clip = Vector4.Transform(new Vector4(point, 1f), ViewProjectionMatrix);
                var projected = new Vector2(clip.X, clip.Y) / clip.W;
                minimum = Vector2.Min(minimum, projected);
                maximum = Vector2.Max(maximum, projected);
            }

            var midpoint = (minimum + maximum) * 0.5f;
            var halfSize = (maximum - minimum) * 0.5f;
            var extent = MathF.Max(halfSize.X, halfSize.Y);
            var zoom = extent > 0f ? FrameFill / extent : 1f;

            // Shift and scale the projected silhouette while keeping the perspective and clip depths.
            ProjectionMatrix *= Matrix.CreateTranslation(-midpoint.X, -midpoint.Y, 0f)
                                * Matrix.CreateScale(zoom, zoom, 1f);
            ViewProjectionMatrix = ViewMatrix * ProjectionMatrix;
        }
    }
}
