using System.Runtime.CompilerServices;
using NFMWorldLibrary;
using NFMWorldLibrary.Backend;
using NFMWorld.Sentry;
using NFMWorldLibrary.Rad;
using NFMWorldLibrary.Rendering;
using NFMWorldLibrary.Util;
using NFMWorldLibrary.FixedMath;

namespace NFMWorld;

/**
Represents a stage. Holds all information relating to track pices, scenery, etc.
But does NOT hold any information relating to the actual game being played, unless such game affects the layout or scenery of the stage.
*/
public partial class ClientStageRenderer : GameObject, IDisposable
{
    private bool _disposed;
    private int _environmentSeed;
    private IDisposable? _pendingOwnership;

    internal void Adopt()
    {
        _pendingOwnership?.Dispose();
        _pendingOwnership = null;
    }

    public Sky? sky;
    public Ground? ground;
    public GroundPolys? polys;
    public GroundPolys? clouds;
    public Mountains? mountains;
    internal bool SuppressSurfacePolys;
    private WaterFoam? _waterFoam;
    private int? _waterFoamY;
    private bool _waterFoamDirty;
    private WaterRipples? _waterRipples;
    private StageWeather? _weather;
    private StageHazardFire? _hazardFire;

    private readonly BackendStage backendStage;

    private readonly Dictionary<StageObject, StageObjectGameObject> _cachedObjects = new(StageObjectVisualComparer.Instance);
    private List<GameObject> _mutableChildren = [];

    private (bool drawPolys, int sx, int ncx, int sz, int ncz) _polysKey;
    private (bool drawClouds, int maxl, int maxr, int maxb, int maxt) _cloudsKey;
    private (bool drawMountains, int maxl, int maxr, int maxb, int maxt) _mountainsKey;

    private int _lastIndex;
    private readonly List<Mesh> _resolvedMeshes = [];
    private readonly Dictionary<Rad3d, ResourceLease<Mesh>> _sharedMeshes = new(Rad3d.VisualEqualityComparer.Instance);

    private Mesh GetStageMesh(Rad3d model, Mesh.Prepared? prepared = null)
    {
        if (!_sharedMeshes.TryGetValue(model, out var lease))
            _sharedMeshes.Add(model, lease = StageMeshCache.Acquire(model, prepared));

        return lease.Value;
    }

    // we use the object instance hashcode instead of the value hashcode for performance
    private class StageObjectVisualComparer : IEqualityComparer<StageObject>
    {
        public static StageObjectVisualComparer Instance { get; } = new();

        public bool Equals(StageObject? x, StageObject? y) => ReferenceEquals(x, y);

        // One visual per stage object. Value equality would let a pasted duplicate share (or
        // suppress) the original's visual, since the renderer keys its cache by this comparer.
        public int GetHashCode(StageObject obj) => RuntimeHelpers.GetHashCode(obj);
    }

    /**
     * Loads stage currently set by checkpoints.stage onto stageContos
     */
    public ClientStageRenderer(BackendStage backendStage)
    {
        this.backendStage = backendStage;
        InitializeDestructionRendering();
        Children = _mutableChildren;
        World.ResetValues();
        _environmentSeed = World.MountainSeed;

        try
        {
            var stageLoader = backendStage.StageLoader;

            ApplyValues();

            if (stageLoader.DrawPolys)
            {
                polys?.Dispose();
                var (sx, width, sz, depth) = stageLoader.PolysBounds();
                polys = Environment.MakePolys(backendStage, sx, width, sz, depth);
                _polysKey = (true, sx, width, sz, depth);
            }
            else
            {
                _polysKey = (false, 0, 0, 0, 0);
            }

            if (stageLoader.DrawClouds)
            {
                clouds?.Dispose();
                clouds = Environment.MakeClouds(stageLoader.maxl, stageLoader.maxr, stageLoader.maxb, stageLoader.maxt);
                _cloudsKey = (stageLoader.DrawClouds, stageLoader.maxl, stageLoader.maxr, stageLoader.maxb, stageLoader.maxt);
            }
            else
            {
                _cloudsKey = (false, 0, 0, 0, 0);
            }

            if (stageLoader.DrawMountains)
            {
                mountains?.Dispose();
                mountains = Environment.MakeMountains(stageLoader.maxl, stageLoader.maxr, stageLoader.maxb, stageLoader.maxt);
                _mountainsKey = (stageLoader.DrawMountains, stageLoader.maxl, stageLoader.maxr, stageLoader.maxb,
                    stageLoader.maxt);
            }
            else
            {
                _mountainsKey = (false, 0, 0, 0, 0);
            }

            foreach (var piece in backendStage.Pieces)
            {
                if (piece is StageObject obj)
                {
                    if (_cachedObjects.ContainsKey(obj))
                        continue;

                    var mesh = GetStageMesh(obj.Rad);

                    if (obj.Kind == AiNodeKind.CheckPoint)
                    {
                        var clientObj = new StageObjectGameObject(mesh, obj)
                        {
                            Parent = this,
                            Layer = _lastIndex++
                        };
                        _mutableChildren.Add(clientObj);

                        _cachedObjects[obj] = clientObj;
                    }
                    else if (obj.Kind == AiNodeKind.FixHoop)
                    {
                        var clientObj = new FixHoop(mesh, obj)
                        {
                            Parent = this,
                            Layer = _lastIndex++
                        };
                        _mutableChildren.Add(clientObj);

                        _cachedObjects[obj] = clientObj;
                    }
                    else
                    {
                        var clientObj = new StageObjectGameObject(mesh, obj)
                        {
                            Parent = this,
                            Layer = _lastIndex++
                        };
                        _mutableChildren.Add(clientObj);

                        _cachedObjects[obj] = clientObj;
                    }
                }
            }

            ResolveSurfaceOverlaps();
        }
        catch (Exception exception)
        {
            SentrySdk.CaptureException(exception);
            Logging.Error($"Error in stage: {backendStage.Name}");
            Logging.Error(exception.ToString());
        }

        sky = new Sky(GameSparker.GraphicsDevice);
        ground = new Ground(GameSparker.GraphicsDevice, backendStage.StageLoader.LandBounds(), backendStage.StageLoader);
        RebuildWaterFoam();
    }

    internal void RefreshWaterFoam()
    {
        if (_waterFoamY == backendStage.StageLoader.WaterY)
            return;
        RebuildWaterFoam();
    }

    internal void AddWaterSplash(Vector3 position, float waterY, float carRadius, float strength, Vector3 velocity)
    {
        _waterRipples ??= new WaterRipples(GameSparker.GraphicsDevice);
        _waterRipples.AddSplash(position, waterY, carRadius, strength, velocity);
    }

    internal void AddWaterWake(Vector3 position, float waterY, float radius, float strength, Vector3 velocity)
    {
        _waterRipples ??= new WaterRipples(GameSparker.GraphicsDevice);
        _waterRipples.AddWake(position, waterY, radius, strength, velocity);
    }

    internal void AddWheelSplash(Vector3 position, float waterY, float strength, Vector3 velocity)
    {
        _waterRipples ??= new WaterRipples(GameSparker.GraphicsDevice);
        _waterRipples.AddWheelSplash(position, waterY, strength, velocity);
    }

    internal void RebuildWaterFoam()
    {
        var loader = backendStage.StageLoader;
        var waterY = loader.WaterY;
        _waterFoamY = waterY;
        _waterFoam?.Dispose();
        _waterFoam = null;

        if (waterY is not { } level)
            return;
        var data = WaterFoam.Build(level, backendStage.Pieces.OfType<StageObject>(), CancellationToken.None);
        if (data is not null)
            _waterFoam = new WaterFoam(GameSparker.GraphicsDevice, data, loader, level);
    }

    private readonly bool _resolveSurfaceOverlaps = true;

    private ClientStageRenderer(BackendStage stage, bool resolveSurfaceOverlaps)
    {
        backendStage = stage;
        _resolveSurfaceOverlaps = resolveSurfaceOverlaps;
        InitializeDestructionRendering();
        Children = _mutableChildren;
    }

    private Environment.GenerationSettings CaptureGenerationSettings()
    {
        var saved = (World.HasTexture, World.HasClouds, World.HasPolys, World.CloudCoverage,
            World.MountainCoverage, World.LightsOn, World.DrawClouds, World.DrawMountains, World.DrawStars, World.SpeedColors,
            World.DrawPolys, World.MountainSeed, World.FogDensity, World.LightDirection, World.Snap, World.Fog,
            World.Sky, World.GroundColor, World.GroundPolysColor, World.FadeFrom, World.Clouds, World.CloudColor,
            World.Texture);

        try
        {
            World.ResetValues();
            ApplyValues();

            return Environment.GenerationSettings.Capture();
        }
        finally
        {
            (World.HasTexture, World.HasClouds, World.HasPolys, World.CloudCoverage,
                World.MountainCoverage, World.LightsOn, World.DrawClouds, World.DrawMountains, World.DrawStars, World.SpeedColors,
                World.DrawPolys, World.MountainSeed, World.FogDensity, World.LightDirection, World.Snap, World.Fog,
                World.Sky, World.GroundColor, World.GroundPolysColor, World.FadeFrom, World.Clouds, World.CloudColor,
                World.Texture) = saved;
        }
    }

    internal static async Task<ClientStageRenderer> CreateAsync(
        BackendStage stage,
        CancellationToken token,
        bool generateEnvironment = true,
        bool resolveSurfaceOverlaps = true
    )
    {
        await LoadingWork.NextFrame;
        token.ThrowIfCancellationRequested();
        var renderer = new ClientStageRenderer(stage, resolveSurfaceOverlaps);
        renderer._pendingOwnership = ContentCacheMaintenance.TrackPending(renderer);

        try
        {
            var settings = renderer.CaptureGenerationSettings();
            renderer._environmentSeed = settings.MountainSeed;
            var loader = stage.StageLoader;
            var bounds = generateEnvironment && loader.DrawPolys ? loader.PolysBounds() : default;
            var objects = stage.Pieces.OfType<StageObject>().Select(obj => (Object: obj, Polys: obj.Rad.Polys,
                World: obj.LocalTransform * Matrix.CreateTranslation((Vector3)obj.Position))).ToArray();
            var foamObjects = objects.Select(entry => entry.Object).ToArray();
            foreach (var entry in objects)
                if (!renderer._sharedMeshes.ContainsKey(entry.Object.Rad)
                    && StageMeshCache.TryAcquire(entry.Object.Rad, out var lease))
                    renderer._sharedMeshes.Add(entry.Object.Rad, lease!);
            var cachedModels = new HashSet<Rad3d>(renderer._sharedMeshes.Keys, Rad3d.VisualEqualityComparer.Instance);
            var prepared = await Task.Run(
                () =>
                {
                    token.ThrowIfCancellationRequested();
                    var groundPolys = generateEnvironment && loader.DrawPolys ? EnvironmentMeshData.Prepare(
                        Environment.BuildPolys(
                            stage,
                            bounds.Sx,
                            bounds.Ncx,
                            bounds.Sz,
                            bounds.Ncz,
                            settings
                        )
                    ) : null;
                    token.ThrowIfCancellationRequested();
                    Ground.Prepared? groundData = null;
                    EnvironmentMeshData? draped = null, beachDrape = null;

                    if (generateEnvironment)
                    {
                        groundData = Ground.Prepare(
                            settings.Ground,
                            (Color)settings.GroundColor.Snap(settings.Snap),
                            loader.LandBounds(),
                            loader
                        );

                        if (groundPolys is not null)
                        {
                            if (groundData.Sculpted)
                                draped = groundPolys.Drape(
                                    loader.Terrain,
                                    loader.SandMap.Count > 0 ? loader.SandMap : null
                                );
                            beachDrape = groundData.BeachCells?.Drape(groundPolys);
                        }
                    }

                    token.ThrowIfCancellationRequested();
                    var waterFoam = loader.WaterY is { } waterY ? WaterFoam.Build(waterY, foamObjects, token) : null;
                    token.ThrowIfCancellationRequested();
                    var clouds = generateEnvironment && loader.DrawClouds
                    ? Environment.BuildClouds(loader.maxl, loader.maxr, loader.maxb, loader.maxt, settings, token)
                    : null;
                    token.ThrowIfCancellationRequested();
                    var mountains = generateEnvironment && loader.DrawMountains
                    ? EnvironmentMeshData.Prepare(
                        Environment.BuildMountains(
                            loader.maxl,
                            loader.maxr,
                            loader.maxb,
                            loader.maxt,
                            settings
                        )
                    ) : null;
                    var resolver = resolveSurfaceOverlaps ? new CoplanarSurfaceResolver() : null;
                    var pieces = new (StageObject Object, Mesh.Prepared? Replacement)[objects.Length];
                    var meshes = new Dictionary<Rad3d, Mesh.Prepared>(Rad3d.VisualEqualityComparer.Instance);

                    // Earlier surfaces win. Keep draw order independent of clipping priority.
                    var order = Enumerable.Range(0, objects.Length);
                    if (resolver is not null)
                        order = StageSurfaceOverlaps.PaintFirst(order, i => objects[i].Polys);

                    foreach (var index in order)
                    {
                        token.ThrowIfCancellationRequested();
                        var entry = objects[index];
                        var rad = entry.Object.Rad;
                        if (!cachedModels.Contains(rad) && !meshes.ContainsKey(rad))
                            meshes.Add(rad, Mesh.Prepare(rad));
                        var polygons = resolver is null || entry.Object.Durability > 0 ? entry.Polys
                            : StageSurfaceOverlaps.Resolve(resolver, index, entry.Polys, entry.World);
                        var replacement = ReferenceEquals(polygons, entry.Polys) ? null
                        : Mesh.Prepare(new Rad3d(polygons, rad.CastsShadow, rad.FileName));
                        pieces[index] = (entry.Object, replacement);
                    }

                    return (groundPolys, clouds, mountains, pieces, meshes, groundData, draped, beachDrape, waterFoam);
                },
                token
            );

            await LoadingWork.NextFrame;
            token.ThrowIfCancellationRequested();
            if (prepared.groundPolys is { } polys)
                renderer.polys = new GroundPolys(GameSparker.GraphicsDevice, polys);
            await LoadingWork.NextFrame;
            token.ThrowIfCancellationRequested();
            if (prepared.clouds is { Indices.Length: > 0 } clouds)
                renderer.clouds = new GroundPolys(GameSparker.GraphicsDevice, clouds, applyFog: false);
            await LoadingWork.NextFrame;
            token.ThrowIfCancellationRequested();
            if (prepared.mountains is { } mountains)
                renderer.mountains = new Mountains(GameSparker.GraphicsDevice, mountains);
            var uploadTimer = System.Diagnostics.Stopwatch.StartNew();

            foreach (var (obj, replacement) in prepared.pieces)
            {
                if (uploadTimer.ElapsedMilliseconds >= 2)
                {
                    await LoadingWork.NextFrame;
                    uploadTimer.Restart();
                }

                token.ThrowIfCancellationRequested();
                var mesh = renderer.GetStageMesh(obj.Rad, prepared.meshes.GetValueOrDefault(obj.Rad));

                if (replacement is not null)
                {
                    mesh = new Mesh(replacement);
                    renderer._resolvedMeshes.Add(mesh);
                }

                StageObjectGameObject visual = obj.Kind == AiNodeKind.FixHoop
                    ? new FixHoop(mesh, obj)
                    : new StageObjectGameObject(mesh, obj);
                visual.Parent = renderer;
                visual.Layer = renderer._lastIndex++;
                renderer._mutableChildren.Add(visual);
                renderer._cachedObjects.Add(obj, visual);
            }

            await LoadingWork.NextFrame;
            token.ThrowIfCancellationRequested();

            if (generateEnvironment)
            {
                renderer.sky = new Sky(
                    GameSparker.GraphicsDevice,
                    settings.Sky.Snap(settings.Snap),
                    settings.Fog.Snap(
                        settings
                            .Snap
                    )
                );

                if (prepared.groundData is { } groundData)
                {
                    renderer.ground = new Ground(GameSparker.GraphicsDevice, groundData, loader);
                    if (renderer.polys is { } surfaceSource)
                        renderer.ground.SetPreparedDrape(surfaceSource, prepared.draped, prepared.beachDrape);
                }
            }

            renderer._polysKey = (generateEnvironment && loader.DrawPolys, bounds.Sx, bounds.Ncx, bounds.Sz, bounds.Ncz);
            renderer._cloudsKey = loader.DrawClouds ? (true, loader.maxl, loader.maxr, loader.maxb, loader.maxt) : (false, 0, 0,
                0, 0);
            renderer._mountainsKey = loader.DrawMountains ? (true, loader.maxl, loader.maxr, loader.maxb, loader.maxt) : (false,
                0, 0, 0, 0);
            renderer._waterFoamY = loader.WaterY;
            if (prepared.waterFoam is not null)
                renderer._waterFoam = new WaterFoam(GameSparker.GraphicsDevice, prepared.waterFoam, loader, loader.WaterY!.Value);

            return renderer;
        }
        catch
        {
            await LoadingWork.NextFrame;
            renderer.Dispose();

            throw;
        }
    }

    public void DetectChanges(bool updateEnvironment = false)
    {
        var stageLoader = backendStage.StageLoader;

        (bool drawPolys, int sx, int ncx, int sz, int ncz) polysKey;
        (bool drawClouds, int maxl, int maxr, int maxb, int maxt) cloudsKey;
        (bool drawMountains, int maxl, int maxr, int maxb, int maxt) mountainsKey;

        if (stageLoader.DrawPolys)
        {
            var (sx, width, sz, depth) = stageLoader.PolysBounds();
            polysKey = (true, sx, width, sz, depth);
        }
        else
        {
            polysKey = (false, 0, 0, 0, 0);
        }

        if (stageLoader.DrawClouds)
        {
            cloudsKey = (stageLoader.DrawClouds, stageLoader.maxl, stageLoader.maxr, stageLoader.maxb, stageLoader.maxt);
        }
        else
        {
            cloudsKey = (false, 0, 0, 0, 0);
        }

        if (stageLoader.DrawMountains)
        {
            mountainsKey = (stageLoader.DrawMountains, stageLoader.maxl, stageLoader.maxr, stageLoader.maxb, stageLoader.maxt);
        }
        else
        {
            mountainsKey = (false, 0, 0, 0, 0);
        }

        if (_polysKey != polysKey)
        {
            var nextPolys = stageLoader.DrawPolys ? Environment.MakePolys(
                backendStage,
                polysKey.sx,
                polysKey.ncx,
                polysKey.sz,
                polysKey.ncz
            ) : null;
            polys?.Dispose();
            polys = nextPolys;
            _polysKey = polysKey;
        }

        if (_cloudsKey != cloudsKey)
        {
            var nextClouds = stageLoader.DrawClouds
                ? Environment.MakeClouds(stageLoader.maxl, stageLoader.maxr, stageLoader.maxb, stageLoader.maxt) : null;
            clouds?.Dispose();
            clouds = nextClouds;
            _cloudsKey = cloudsKey;
        }

        if (_mountainsKey != mountainsKey)
        {
            var nextMountains = stageLoader.DrawMountains
                ? Environment.MakeMountains(stageLoader.maxl, stageLoader.maxr, stageLoader.maxb, stageLoader.maxt) : null;
            mountains?.Dispose();
            mountains = nextMountains;
            _mountainsKey = mountainsKey;
        }

        SyncPieceVisuals(colorsOnly: false);
    }

    internal void SyncPieceVisuals(bool colorsOnly)
    {
        var seenObjects = new HashSet<StageObject>(StageObjectVisualComparer.Instance);
        var geometryChanged = false;

        foreach (var piece in backendStage.Pieces)
        {
            if (piece is StageObject obj)
            {
                seenObjects.Add(obj);

                if (_cachedObjects.ContainsKey(obj))
                    continue;
                geometryChanged = true;

                var mesh = GetStageMesh(obj.Rad);

                if (obj.Kind == AiNodeKind.CheckPoint)
                {
                    var clientObj = new StageObjectGameObject(mesh, obj)
                    {
                        Parent = this,
                        Layer = _lastIndex++,
                    };
                    _mutableChildren.Add(clientObj);

                    _cachedObjects[obj] = clientObj;
                }
                else if (obj.Kind == AiNodeKind.FixHoop)
                {
                    var clientObj = new FixHoop(mesh, obj)
                    {
                        Parent = this,
                        Layer = _lastIndex++,
                    };
                    _mutableChildren.Add(clientObj);

                    _cachedObjects[obj] = clientObj;
                }
                else
                {
                    var clientObj = new StageObjectGameObject(mesh, obj)
                    {
                        Parent = this,
                        Layer = _lastIndex++,
                    };
                    _mutableChildren.Add(clientObj);

                    _cachedObjects[obj] = clientObj;
                }
            }
        }

        var objsToRemove = new List<StageObject>();

        foreach (var (obj, clientObj) in _cachedObjects)
        {
            if (!seenObjects.Contains(obj))
            {
                _mutableChildren.Remove(clientObj);
                clientObj.Dispose();
                objsToRemove.Add(obj);
            }
        }

        foreach (var obj in objsToRemove)
        {
            _cachedObjects.Remove(obj);
        }

        if (_resolveSurfaceOverlaps && (geometryChanged || objsToRemove.Count > 0))
            ResolveSurfaceOverlaps();
        if (!colorsOnly && (geometryChanged || objsToRemove.Count > 0))
            RebuildWaterFoam();
        var neededModels = new HashSet<Rad3d>(_cachedObjects.Keys.Select(obj => obj.Rad), Rad3d.VisualEqualityComparer.Instance);

        foreach (var model in _sharedMeshes.Keys.Where(model => !neededModels.Contains(model)).ToArray())
        {
            _sharedMeshes[model].Dispose();
            _sharedMeshes.Remove(model);
        }
    }

    private readonly Dictionary<StageObject, (f64Vector3 Position, f64Euler Rotation, float Scale)> _editorTransforms =
        new(StageObjectVisualComparer.Instance);

    private bool _editorOverlapsPending;

    internal void UpdateEditorOverlaps(bool speedColors)
    {
        if (_resolveSurfaceOverlaps || _disposed)
            return;

        if (!speedColors)
        {
            if (_editorTransforms.Count != 0)
            {
                RestoreEditorMeshes();
                _editorTransforms.Clear();
            }

            _editorOverlapsPending = false;

            return;
        }

        var changed = _editorTransforms.Count != _cachedObjects.Count;

        if (!changed)
        {
            foreach (var obj in _cachedObjects.Keys)
            {
                if (!_editorTransforms.TryGetValue(obj, out var previous)
                    || !previous.Equals((obj.Position, obj.Rotation, obj.Scale)))
                {
                    changed = true;

                    break;
                }
            }
        }

        if (changed)
        {
            // A moving piece must not carry a cutout from its previous position.
            RestoreEditorMeshes();
            _editorTransforms.Clear();
            foreach (var obj in _cachedObjects.Keys)
                _editorTransforms.Add(obj, (obj.Position, obj.Rotation, obj.Scale));
            _editorOverlapsPending = true;
        }
        else if (_editorOverlapsPending)
        {
            ResolveSurfaceOverlaps();
            _editorOverlapsPending = false;
        }
    }

    private void RestoreEditorMeshes()
    {
        if (_resolvedMeshes.Count == 0)
            return;
        foreach (var (obj, visual) in _cachedObjects)
            visual.Mesh = GetStageMesh(obj.Rad);
        foreach (var mesh in _resolvedMeshes)
            mesh.Dispose();
        _resolvedMeshes.Clear();
    }

    private void ResolveSurfaceOverlaps()
    {
        var resolver = new CoplanarSurfaceResolver();
        var layers = _cachedObjects.OrderBy(entry => entry.Value.Layer ?? 0);
        var entries = StageSurfaceOverlaps.PaintFirst(layers, entry => entry.Key.Rad.Polys).ToArray();
        var replacements = new List<(StageObjectGameObject Visual, Mesh Mesh)>();
        var owned = new List<Mesh>();

        try
        {
            for (var i = 0; i < entries.Length; i++)
            {
                var (obj, visual) = entries[i];
                var world = obj.LocalTransform * Matrix.CreateTranslation((Vector3)obj.Position);
                var polygons = obj.Durability > 0 ? obj.Rad.Polys
                    : StageSurfaceOverlaps.Resolve(resolver, i, obj.Rad.Polys, world);
                var mesh = GetStageMesh(obj.Rad);

                if (!ReferenceEquals(polygons, obj.Rad.Polys))
                {
                    mesh = new Mesh(new Rad3d(polygons, obj.Rad.CastsShadow, obj.Rad.FileName)) { IsStagePiece = true };
                    owned.Add(mesh);
                }

                replacements.Add((visual, mesh));
            }
        }
        catch
        {
            foreach (var mesh in owned)
                mesh.Dispose();

            throw;
        }

        foreach (var (visual, mesh) in replacements)
            visual.Mesh = mesh;
        foreach (var mesh in _resolvedMeshes)
            mesh.Dispose();
        _resolvedMeshes.Clear();
        _resolvedMeshes.AddRange(owned);
    }

    public void ApplyValues()
    {
        IReadOnlyList<int>? cloudSettings = null;

        foreach (var instruction in backendStage.StageLoader.EnvironmentInstructions)
        {
            switch (instruction)
            {
                case CloudsInstruction clouds:
                    cloudSettings = clouds.Clouds;
                    World.HasClouds = true;

                    break;
                case FogInstruction fog:
                    World.Fog = fog.Color;

                    break;
                case GroundInstruction ground:
                    World.SetGround(ground.Color);

                    break;
                case PolysInstruction polys:
                    World.GroundPolysColor = polys.Color;
                    World.HasPolys = true;

                    break;
                case SkyInstruction sky:
                    World.SetSky(sky.Color);

                    break;
                case SnapInstruction snap:
                    World.Snap = snap.Color;

                    break;
                case TextureInstruction texture:
                    World.SetTexture(texture.Texture);
                    World.HasTexture = true;

                    break;
                default:

                    throw new ArgumentOutOfRangeException(nameof(instruction), instruction, null);
            }
        }

        World.DrawPolys = backendStage.StageLoader.DrawPolys;
        World.HasPolys = backendStage.StageLoader.DrawPolys && World.HasPolys;

        World.DrawClouds = backendStage.StageLoader.DrawClouds;
        World.HasClouds = backendStage.StageLoader.DrawClouds && World.HasClouds;
        if (cloudSettings is not null)
            World.SetClouds(cloudSettings);

        if (backendStage.StageLoader.CloudCoverage is { } cloudCoverage)
        {
            World.CloudCoverage = cloudCoverage;
        }

        if (backendStage.StageLoader.FogDensity is { } fogDensity)
        {
            World.FogDensity = fogDensity;
        }

        if (backendStage.StageLoader.FadeFrom is { } fadeFrom)
        {
            World.FadeFrom = fadeFrom;
        }

        if (backendStage.StageLoader.LightsOn)
        {
            World.LightsOn = true;
        }

        World.DrawMountains = backendStage.StageLoader.DrawMountains;
        World.DrawStars = backendStage.StageLoader.DrawStars;
        World.SpeedColors = backendStage.StageLoader.SpeedColors;

        if (backendStage.StageLoader.MountainSeed is { } mountainSeed)
        {
            World.MountainSeed = mountainSeed;
        }

        if (backendStage.StageLoader.MountainCoverage is { } mountainCoverage)
        {
            World.MountainCoverage = mountainCoverage;
        }

        if (backendStage.StageLoader.LightDirection is { } lightDirection)
        {
            World.LightDirection = lightDirection;
        }

        if (backendStage.StageLoader.FlameColors is { } flames)
        {
            World.FlameOuter = flames.Outer;
            World.FlameInner = flames.Inner;
            World.FlameEmber = flames.Ember;
            World.FlameSnapDiv = new Vector3(flames.SnapDivX, flames.SnapDivY, flames.SnapDivZ);
        }

        // pulsegrnd scales the colours the ground and its polygons were built with, so keep the
        // base pair and tint the draw rather than rebuilding any mesh.
        _pulse = backendStage.StageLoader.Pulse;
        _pulseGround = World.GroundColor;
        _pulsePolys = World.GroundPolysColor;
        _pulseTicks = 0;
        _pulsePhase = 0f;
        World.GroundPulseTint = Vector3.One;
    }

    private GroundPulse? _pulse;
    private Color3 _pulseGround;
    private Color3 _pulsePolys;
    private int _pulseTicks;
    private float _pulsePhase;

    /// <summary>
    /// Advances <c>pulsegrnd</c> at the original game's rate: phy stepped its ground pulse once
    /// per 21.4 Hz tick, not once per frame.
    /// </summary>
    private void TickGroundPulse()
    {
        if (_pulse is not { } pulse)
            return;
        if (++_pulseTicks < Physics.OriginalTicksPerNewTick)
            return;
        _pulseTicks = 0;

        var t = pulse.A + pulse.B * MathF.Sin(_pulsePhase * pulse.C);
        _pulsePhase++;
        World.GroundPulseTint = new Vector3(t, t, t);
        World.GroundColor = Scale(_pulseGround, t);

        // Ground polygons are baked, so their colour only reaches the shader through the tint;
        // this pair keeps the CGround polys (which read World.GroundColor) in step.
        World.GroundPolysColor = Scale(_pulsePolys, t);
    }

    /// <summary>
    /// Re-reads the un-pulsed ground colours. The editor changes them live without re-running
    /// <see cref="ApplyValues"/>, and the pulse must scale the new pair, not the old one.
    /// </summary>
    public void RefreshGroundPulseBase()
    {
        _pulseGround = World.GroundColor;
        _pulsePolys = World.GroundPolysColor;
    }

    private static Color3 Scale(Color3 color, float factor)
        => new(
            (short)Math.Clamp((int)(color.R * factor), 0, 255),
            (short)Math.Clamp((int)(color.G * factor), 0, 255),
            (short)Math.Clamp((int)(color.B * factor), 0, 255)
        );

    public void Activate()
    {
        World.ResetValues();
        World.MountainSeed = _environmentSeed;
        ApplyValues();
    }

    public override void SubmitDraws(RenderQueue queue, Camera camera, Lighting? lighting, RenderPass pass)
    {
        sky?.SubmitDraws(queue, camera, lighting, pass);
        ground?.SubmitDraws(queue, camera, lighting, pass);

        if (!SuppressSurfacePolys && polys != null && !pass.IsShadow && ground?.OceanOnly != true)
        {
            var surface = ground?.SurfacePolys(polys) ?? polys;
            surface.LandBounds = ground?.LandBounds ?? default;
            surface.Regions = ground?.Regions;
            surface.SubmitDraws(queue, camera, lighting, pass);
            ground?.BeachPolys?.SubmitDraws(queue, camera, lighting, pass);
        }

        clouds?.SubmitDraws(queue, camera, lighting, pass);
        mountains?.SubmitDraws(queue, camera, lighting, pass);
        _waterFoam?.SubmitDraws(queue, camera, lighting, pass);
        if (!pass.IsShadow && _waterRipples is { HasRipples: true } ripples)
            queue.AddImmediate(SortKey.Create(RenderBucket.WaterRipples), ripples);

        base.SubmitDraws(queue, camera, lighting, pass);
        foreach (var debris in _debris)
            debris.SubmitDraws(queue, camera, lighting, pass);

        var stage = backendStage.StageLoader;

        if (!pass.IsShadow && stage.DeathZones.Count > 0)
        {
            _hazardFire ??= new StageHazardFire(GameSparker.GraphicsDevice, backendStage);
            queue.AddImmediate(SortKey.Create(RenderBucket.StageHazard), _hazardFire);
        }

        if (World.WeatherEffects && !pass.IsShadow && (stage.RainEnabled || stage.SnowColor.HasValue))
        {
            _weather ??= new StageWeather(GameSparker.GraphicsDevice, backendStage);
            queue.AddImmediate(SortKey.Create(RenderBucket.Weather), _weather);
        }
    }

    /// <summary>
    /// Whether stage geometry shelters <paramref name="position"/> from this stage's rain.
    /// </summary>
    internal bool IsUnderWeatherCover(Vector3 position)
    {
        if (!World.WeatherEffects || !backendStage.StageLoader.RainEnabled)
            return false;

        _weather ??= new StageWeather(GameSparker.GraphicsDevice, backendStage);

        return _weather.IsUnderCover(position);
    }

    public void ResetCheckpointGlow()
    {
        foreach (var checkpoint in _mutableChildren)
        {
            if (checkpoint is StageObjectGameObject stageObjectGameObject)
            {
                stageObjectGameObject.Glow = false;
                stageObjectGameObject.Finish = false;
            }
        }
    }

    public void UpdateCheckpointGlow(ushort currentCheckpoint, bool isFinish)
    {
        ResetCheckpointGlow();

        // A stage can declare laps and no checkpoint gates at all (football/stadium does), and the
        // array hands back default past its end - a null key is not a dictionary lookup here.

        if (currentCheckpoint >= backendStage.Checkpoints.Count)
            return;
        if (backendStage.Checkpoints[currentCheckpoint] is not { } checkpointStageObject)
            return;

        if (_cachedObjects.TryGetValue(checkpointStageObject, out var gameObject))
        {
            if (isFinish)
            {
                gameObject.Finish = true;
            }

            gameObject.Glow = true;
        }
    }

    #region IDisposable

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        DisposeDestructionRendering();
        Adopt();

        sky?.Dispose();
        ground?.Dispose();
        polys?.Dispose();
        clouds?.Dispose();
        mountains?.Dispose();
        _waterFoam?.Dispose();
        _waterRipples?.Dispose();
        _weather?.Dispose();
        _hazardFire?.Dispose();

        foreach (var mesh in _resolvedMeshes)
            mesh.Dispose();
        _resolvedMeshes.Clear();

        foreach (var visual in _cachedObjects.Values)
            visual.Dispose();
        _cachedObjects.Clear();
        _mutableChildren.Clear();
        foreach (var lease in _sharedMeshes.Values)
            lease.Dispose();
        _sharedMeshes.Clear();

        GC.SuppressFinalize(this);
    }

    #endregion
}
