using System.Collections.Specialized;
using NFMWorldLibrary;
using NFMWorld.Sfx;
using NFMWorldLibrary.Backend;
using NFMWorldLibrary.Gamemodes;
using NFMWorldLibrary.Util;
using NFMWorldLibrary.Content;
using NFMWorldLibrary.Radpack;
using NFMWorld.Gameplay;
using NFMWorldLibrary.Hud;

namespace NFMWorld;

/// <summary>
/// Client-side representation of a stage. Composes a <see cref="BackendStage"/> for collision/AI data
/// and adds rendering (stage geometry, cars, scene management). Owns camera and light setup.
/// Stage resources can move between phases; car visuals are synced lazily each tick.
/// </summary>
public class ClientStage : IDisposable
{
    private readonly Dictionary<BackendCar, CarVisual> _carVisuals = new();
    private readonly Dictionary<ClientSidePlayer, CarVisual> _playerVisuals = new();
    private readonly Dictionary<BackendCar, WaterContact> _waterContacts = new();
    private readonly CrashSoundQueue<MadSfx> _crashSounds = new();
    private int _waterTick;

    private sealed class WaterContact
    {
        public bool CarInWater;
        public readonly bool[] WheelsInWater = new bool[4];
        public int LastWakeTick = -10000;
    }

    private ObservableUnlimitedArray<BackendCar> _cars;
    private ObservableUnlimitedArray<ClientSidePlayer>? _players;
    private readonly Scene _scene;
    private bool _disposed;
    private IDisposable? _pendingOwnership;

    internal void Adopt()
    {
        _pendingOwnership?.Dispose();
        _pendingOwnership = null;
    }

    public BackendStage Backend { get; }
    public ClientStageRenderer Renderer { get; }

    /// <summary>World-space stage surfaces for the minimap.</summary>
    public IReadOnlyList<MinimapPolygon> Minimap => _minimap ??= StageMinimap.Extract(Backend);
    private IReadOnlyList<MinimapPolygon>? _minimap;

    public Camera Camera { get; set; }
    public bool CarSoundsEnabled { get; set; } = true;
    public int? FadeFromOverride { get; set; }
    public IReadOnlyList<Camera> LightCameras { get; set; }

    // ── Music metadata from stage loader ──
    public string MusicPath { get; }
    public string RemasteredMusicPath { get; }
    public double MusicFreqMul { get; }
    public double MusicTempoMul { get; }
    public MusicLoop? MusicLoop { get; }

    public ClientStage(
        string stageName,
        ObservableUnlimitedArray<BackendCar> cars,
        Camera camera,
        IReadOnlyList<Camera> lightCameras
    ) : this(stageName, cars, camera, lightCameras, null)
    {
    }

    /// <summary>
    /// As the ordinary constructor, but from embedded stage data. A replay viewer must show the
    /// course it was recorded on, not whatever the current install has under the same name.
    /// </summary>
    public ClientStage(
        string stageName,
        ObservableUnlimitedArray<BackendCar> cars,
        Camera camera,
        IReadOnlyList<Camera> lightCameras,
        StageLoader? stageData
    ) : this(cars, camera, lightCameras, new BackendStage(stageName, stageData), null)
    {
    }

    private ClientStage(
        ObservableUnlimitedArray<BackendCar> cars,
        Camera camera,
        IReadOnlyList<Camera> lightCameras,
        BackendStage backend,
        ClientStageRenderer? renderer
    )
    {
        _cars = cars;
        Camera = camera;
        LightCameras = lightCameras;

        Backend = backend;
        Renderer = renderer ?? new ClientStageRenderer(Backend);

        // Scene starts with just the stage renderer — car visuals are added lazily in GameTick().
        // ClientStageRenderer is itself a GameObject.
        _scene = new Scene(GameSparker.GraphicsDevice, [Renderer], camera, lightCameras);

        // ── Music metadata ──
        MusicPath = Backend.StageLoader.musicPath;
        RemasteredMusicPath = RadpackReader.IsArchiveId(Backend.Path) ? "" : Backend.StageLoader.remasteredMusicPath;
        MusicFreqMul = Backend.StageLoader.musicFreqMul;
        MusicTempoMul = Backend.StageLoader.musicTempoMul;
        MusicLoop = Backend.StageLoader.musicLoop;

        if (string.IsNullOrEmpty(MusicPath))
            Logging.Error("No music is defined for this stage!");

        _cars.CollectionChanged += CarsOnCollectionChanged;
    }

    internal static async Task<ClientStage> CreateAsync(
        string stageName,
        ObservableUnlimitedArray<BackendCar> cars,
        Camera camera,
        IReadOnlyList<Camera> lightCameras,
        CancellationToken token,
        StageLoader? stageData = null
    )
    {
        using var loading = LoadingWork.Begin("Loading stage...");
        var backend = await Task.Run(
#if NFMW_PREVIEW
            () =>
#else
            async () =>
#endif
            {
#if !NFMW_PREVIEW
                // The preview always has its stage in hand, so nothing is downloaded here.

                if (stageData is null && RadpackReader.IsArchiveId(stageName))
                {
                    loading.Report("Downloading stage...");
                    var result = await ContentCache.PrepareAsync(
                        GarageController.ContentClient,
                        stageName,
                        AssetKind.Stage,
                        token
                    );

                    if (!result.Ok)
                        throw new InvalidDataException(result.Error);
                }

                // A text stage resolves its pieces while it is parsed. Public ones are downloaded
                // first, or the stage would be built around an error mesh.
                var textPath = $"data/stages/{stageName}.txt";

                if (stageData is null && VFS.FileExists(textPath))
                {
                    foreach (var reference in StageLoader.ReferencedArchiveModels(VFS.ReadAllLines(textPath)))
                    {
                        loading.Report("Downloading stage parts...");
                        var result = await ContentCache.PrepareAsync(
                            GarageController.ContentClient,
                            reference,
                            AssetKind.StagePiece,
                            token
                        );
                        if (!result.Ok)
                            Logging.Warning($"Could not prepare stage part '{reference}': {result.Error}");
                    }
                }

#endif

                token.ThrowIfCancellationRequested();
                loading.Report("Preparing scene...");

                return new BackendStage(stageName, stageData, throwOnError: true);
            },
            token
        );
        var renderer = await ClientStageRenderer.CreateAsync(backend, token);
        await LoadingWork.NextFrame;

        try
        {
            token.ThrowIfCancellationRequested();
            var stage = new ClientStage(cars, camera, lightCameras, backend, renderer);
            stage._pendingOwnership = ContentCacheMaintenance.TrackPending(stage);
            renderer.Adopt();

            return stage;
        }
        catch
        {
            renderer.Dispose();

            throw;
        }
    }

    /// <summary>
    /// Replace the set of backend cars this stage tracks.
    /// </summary>
    public void SetCars(ObservableUnlimitedArray<BackendCar> cars)
    {
        _cars.CollectionChanged -= CarsOnCollectionChanged;
        _cars = cars;
        _cars.CollectionChanged += CarsOnCollectionChanged;
        CarsOnCollectionChanged(cars, new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
    }

    /// <summary>
    /// Replaces the set of players this stage tracks (race path). The stage
    /// creates a <see cref="CarVisual"/> for each player's <see cref="ClientSidePlayer.Car"/>
    /// and keeps it in sync as cars are assigned or players join/leave.
    /// Pass null when the race is over to detach and tear the visuals down.
    /// </summary>
    public void SetPlayers(ObservableUnlimitedArray<ClientSidePlayer>? players)
    {
        if (_players is { } oldPlayers)
        {
            oldPlayers.CollectionChanged -= PlayersOnCollectionChanged;
            foreach (var player in oldPlayers)
                DetachPlayer(player);
        }

        _players = players;

        if (players is null)
            return;

        players.CollectionChanged += PlayersOnCollectionChanged;
        foreach (var player in players)
            AttachPlayer(player);
    }

    /// <summary>
    /// Gets or creates the <see cref="CarVisual"/> for a backend car.
    /// The visual is added to the scene immediately.
    /// </summary>
    public CarVisual GetCarVisual(BackendCar car)
    {
        if (!_carVisuals.TryGetValue(car, out var visual))
            visual = _carVisuals[car] = CreateCarVisual(car);

        return visual;
    }

    private CarVisual CreateCarVisual(BackendCar car)
    {
        var visual = new CarVisual(car, _crashSounds) { IsWeatherSheltered = Renderer.IsUnderWeatherCover };
        _scene.Objects.Add(visual);

        return visual;
    }

    /// <summary>
    /// Gets the <see cref="CarVisual"/> for a backend car by index.
    /// In player mode the index is a player index.
    /// </summary>
    public CarVisual GetCarVisual(int index)
    {
        if (_players is { } players)
        {
            var car = players[index].Car
                      ?? throw new InvalidOperationException($"Player {index} has no car.");

            return GetCarVisual(car);
        }

        return GetCarVisual(_cars.ElementAt(index));
    }

    /// <summary>
    /// The backend cars currently tracked by this stage.
    /// </summary>
    public IReadOnlyCollection<BackendCar> Cars => _cars;

    // ── Scene lifecycle ──

    public void OnBeforeGameTick()
    {
        Camera.OnBeforeGameTick();
        foreach (var lightCamera in LightCameras)
            lightCamera.OnBeforeGameTick();
    }

    private void AttachPlayer(ClientSidePlayer player)
    {
        player.CarChanged += OnPlayerCarChanged;
        if (player.Car is { } car)
            CreatePlayerVisual(player, car);
    }

    private void DetachPlayer(ClientSidePlayer player)
    {
        player.CarChanged -= OnPlayerCarChanged;

        if (_playerVisuals.Remove(player, out var visual))
        {
            _scene.Objects.Remove(visual);
            _carVisuals.Remove(visual.Car);
            visual.Dispose();
        }
    }

    private void OnPlayerCarChanged(ClientSidePlayer player, BackendCar? car)
    {
        if (_playerVisuals.Remove(player, out var oldVisual))
        {
            _scene.Objects.Remove(oldVisual);
            _carVisuals.Remove(oldVisual.Car);
            oldVisual.Dispose();
        }

        if (car is not null)
            CreatePlayerVisual(player, car);
    }

    private void CreatePlayerVisual(ClientSidePlayer player, BackendCar car)
    {
        var visual = GetCarVisual(car);
        if (visual.Sfx is { } sfx)
            sfx.PlayPowerUp = player.Info.IsClientPlayer && !player.IsFake;
        _playerVisuals[player] = visual;
    }

    private void PlayersOnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        switch (e.Action)
        {
            case NotifyCollectionChangedAction.Add:
                foreach (ClientSidePlayer player in e.NewItems!)
                    AttachPlayer(player);

                break;
            case NotifyCollectionChangedAction.Remove:
                foreach (ClientSidePlayer player in e.OldItems!)
                    DetachPlayer(player);

                break;
            case NotifyCollectionChangedAction.Replace:
                foreach (ClientSidePlayer player in e.OldItems!)
                    DetachPlayer(player);
                foreach (ClientSidePlayer player in e.NewItems!)
                    AttachPlayer(player);

                break;
            case NotifyCollectionChangedAction.Move:

                // Visuals are tracked by player reference, not index.
                break;
            case NotifyCollectionChangedAction.Reset:

                if (_players is not { } players)
                    break;
                foreach (var player in players)
                    DetachPlayer(player);
                foreach (var player in players)
                    AttachPlayer(player);

                break;
            default:

                throw new ArgumentOutOfRangeException();
        }
    }

    /// <summary>
    /// Eagerly syncs car visuals against <see cref="_cars"/> (which is a live reference
    /// to the phase's <c>CarsInRace</c>).
    /// </summary>
    private void CarsOnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        switch (e.Action)
        {
            case NotifyCollectionChangedAction.Add:

                foreach (BackendCar car in e.NewItems!)
                {
                    if (!_carVisuals.ContainsKey(car))
                    {
                        _carVisuals[car] = CreateCarVisual(car);
                    }
                }

                break;
            case NotifyCollectionChangedAction.Remove:

                foreach (BackendCar car in e.OldItems!)
                {
                    _waterContacts.Remove(car);

                    if (_carVisuals.Remove(car, out var visual))
                    {
                        _scene.Objects.Remove(visual);
                        visual.Dispose();
                    }
                }

                break;
            case NotifyCollectionChangedAction.Replace:

                foreach (BackendCar car in e.OldItems!)
                {
                    _waterContacts.Remove(car);

                    if (_carVisuals.Remove(car, out var visual))
                    {
                        _scene.Objects.Remove(visual);
                        visual.Dispose();
                    }
                }

                foreach (BackendCar car in e.NewItems!)
                {
                    if (!_carVisuals.ContainsKey(car))
                    {
                        _carVisuals[car] = CreateCarVisual(car);
                    }
                }

                break;
            case NotifyCollectionChangedAction.Move:

                // No need to do anything — the visuals are tracked by reference, not index, so moving items around
                // doesn't affect them.
                break;
            case NotifyCollectionChangedAction.Reset:
                // ── Remove visuals for cars that left the collection ──
                var removed = _carVisuals.Keys.Except(_cars).ToArray();

                foreach (var key in removed)
                {
                    _waterContacts.Remove(key);

                    if (_carVisuals.Remove(key, out var visual))
                    {
                        _scene.Objects.Remove(visual);
                        visual.Dispose();
                    }
                }

                // ── Create visuals for cars that joined the collection ──

                foreach (var car in _cars)
                {
                    if (!_carVisuals.ContainsKey(car))
                    {
                        _carVisuals[car] = CreateCarVisual(car);
                    }
                }

                break;
            default:

                throw new ArgumentOutOfRangeException();
        }
    }

    /// <summary>
    /// Ticks all scene objects.
    /// </summary>
    public void GameTick()
    {
        foreach (var obj in _scene.Objects)
        {
            if (obj is CarVisual { Sfx: { } sfx } visual)
            {
                sfx.Mute = !CarSoundsEnabled;
                sfx.MuteEngine = visual.Car.Undead;
                if (!CarSoundsEnabled)
                    sfx.Stop();
            }

            obj.GameTick(Backend);
        }

        _crashSounds.Flush(static (source, crash) => source.PlayCrashSound(crash));
        TickWaterEffects();
#if !NFMW_PREVIEW
        NFMWorld.Audio.SpatialAudio.UpdateListener(Camera.Position, Camera.LookAt - Camera.Position, Camera.Up);
#endif
    }

    private void TickWaterEffects()
    {
        if (Backend.StageLoader.WaterY is not { } waterY)
        {
            _waterContacts.Clear();

            return;
        }

        var loader = Backend.StageLoader;
        _waterTick++;

        foreach (var car in _carVisuals.Keys)
        {
            var position = (Vector3)car.Position;
            if (!_waterContacts.TryGetValue(car, out var contact))
                _waterContacts.Add(car, contact = new WaterContact());

            var speed = MathF.Abs((float)car.CarPhysics.Speed);
            var summed = car.CarPhysics.SummedWheelVelocity;
            var velocity = new Vector3((float)summed.X * 0.25f, (float)summed.Y * 0.25f, (float)summed.Z * 0.25f);
            var wheels = car.CollisionWheels;
            var wheelCount = Math.Min(contact.WheelsInWater.Length, wheels.Count);
            Span<bool> currentWheels = stackalloc bool[contact.WheelsInWater.Length];
            var wetX = 0f;
            var wetZ = 0f;
            var wetCount = 0;

            for (var w = 0; w < wheelCount; w++)
            {
                var def = wheels[w];
                var offset = car.CarPhysics.ModelOffsetToWorld(def.Position);
                var wheelPosition = position + new Vector3((float)offset.X, (float)offset.Y, (float)offset.Z);
                var wheelRadius = MathF.Max(12f, def.Ground - (float)def.Position.Y);

                // The water only exists where the seabed/terrain is below the water plane.
                // A car on a beach or on a pier has a wheel above that plane and must not splash.
                var wheelInWater = wheelPosition.Y + wheelRadius >= waterY
                                   && loader.TerrainSurfaceY(wheelPosition.X, wheelPosition.Z) >= waterY;
                currentWheels[w] = wheelInWater;

                if (wheelInWater)
                {
                    wetX += wheelPosition.X;
                    wetZ += wheelPosition.Z;
                    wetCount++;
                }
            }

            var carInWater = wetCount > 0;
            var enteringCar = carInWater && !contact.CarInWater;
            var surface = wetCount > 0
                ? new Vector3(wetX / wetCount, waterY, wetZ / wetCount)
                : new Vector3(position.X, waterY, position.Z);

            for (var w = 0; w < wheelCount; w++)
            {
                if (currentWheels[w] && !contact.WheelsInWater[w] && !enteringCar)
                {
                    var def = wheels[w];
                    var offset = car.CarPhysics.ModelOffsetToWorld(def.Position);
                    var wheelPosition = position + new Vector3((float)offset.X, (float)offset.Y, (float)offset.Z);
                    var wheelStrength = Math.Clamp(0.55f + speed / 120f, 0.55f, 2.2f);
                    Renderer.AddWheelSplash(
                        new Vector3(wheelPosition.X, waterY, wheelPosition.Z),
                        waterY,
                        wheelStrength,
                        velocity
                    );
                }

                contact.WheelsInWater[w] = currentWheels[w];
            }

            for (var w = wheelCount; w < contact.WheelsInWater.Length; w++)
                contact.WheelsInWater[w] = false;

            if (enteringCar)
            {
                var entryStrength = Math.Clamp(
                    0.85f + speed / 80f + MathF.Abs(velocity.Y) / 120f,
                    0.85f,
                    3f
                );
                Renderer.AddWaterSplash(surface, waterY, car.MaxRadius, entryStrength, velocity);
                Renderer.PlayStageSound(SfxLibrary.water, surface);
                contact.LastWakeTick = _waterTick;
            }
            else if (carInWater)
            {
                var moving = speed > 10f || velocity.LengthSquared() > 144f;

                if (moving)
                {
                    var interval = speed > 120f ? 4 : speed > 35f ? 6 : 12;

                    if (_waterTick - contact.LastWakeTick >= interval)
                    {
                        var wakeStrength = Math.Clamp(0.35f + speed / 110f, 0.35f, 1.6f);
                        var wakeRadius = Math.Clamp(car.MaxRadius * 0.6f, 55f, 190f);
                        Renderer.AddWaterWake(surface, waterY, wakeRadius, wakeStrength, velocity);

                        if (speed > 60f && wheelCount > 0)
                        {
                            var wheelIndex = _waterTick % wheelCount;

                            if (currentWheels[wheelIndex])
                            {
                                var def = wheels[wheelIndex];
                                var offset = car.CarPhysics.ModelOffsetToWorld(def.Position);
                                var wheelPosition = position + new Vector3((float)offset.X, (float)offset.Y, (float)offset.Z);
                                Renderer.AddWheelSplash(
                                    new Vector3(wheelPosition.X, waterY, wheelPosition.Z),
                                    waterY,
                                    Math.Clamp(wakeStrength * 0.7f, 0.35f, 1.5f),
                                    velocity
                                );
                            }
                        }

                        contact.LastWakeTick = _waterTick;
                    }
                }
            }

            contact.CarInWater = carInWater;
        }
    }

    public void StopSounds()
    {
        _crashSounds.Clear();
        foreach (var visual in _carVisuals.Values)
            visual.Sfx?.Stop();
    }

    public void Render(
        NFMWorld.Graphics.ICommandBuffer cb,
        float alpha,
        bool useShadowMapping = true,
        bool clearRenderBuffer = true
    )
    {
        Renderer.ApplyValues();
        if (FadeFromOverride is { } fadeFrom)
            World.FadeFrom = fadeFrom;
        _scene.ActiveCamera = Camera;
        _scene.Render(cb, alpha, useShadowMapping, clearRenderBuffer);
    }

    #region IDisposable

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        Adopt();

        _cars.CollectionChanged -= CarsOnCollectionChanged;

        if (_players is { } players)
        {
            players.CollectionChanged -= PlayersOnCollectionChanged;
            foreach (var player in players)
                DetachPlayer(player);
        }

        foreach (var visual in _carVisuals.Values)
            visual.Dispose();
        _carVisuals.Clear();

        _scene.Dispose();
        Renderer.Dispose();

        GC.SuppressFinalize(this);
    }

    #endregion
}
