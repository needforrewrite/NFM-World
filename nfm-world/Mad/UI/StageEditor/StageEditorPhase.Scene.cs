using NFMWorldLibrary;

namespace NFMWorld.UI;

public partial class StageEditorPhase
{
    private void RecreateScene()
    {
        if (ActiveTab?.Stage == null || ActiveTab?.StageRenderer == null)
            return;

        // Create scene with the stage renderer and all current wall meshes
        var sceneObjects = new List<GameObject> { ActiveTab.StageRenderer };
        sceneObjects.AddRange(ActiveTab.WallMeshes);
        var previousScene = ActiveTab.Scene;
        ActiveTab.Scene = new Scene(
            _graphicsDevice,
            sceneObjects,
            activeCamera,
            [] // No shadow cameras for now
        );
        previousScene?.Dispose();
    }

    /// <summary>
    /// Rebuilds the ClientStageRenderer from scratch using the current Stage.pieces,
    /// then re-applies the tab's World settings and recreates the Scene + walls.
    /// Call this whenever pieces are added or removed.
    /// </summary>
    private void RebuildClientRenderer() => _ = RebuildClientRendererAsync();

    private readonly Dictionary<StageEditorTab, CancellationTokenSource> _rendererRequests = new();

    private async Task RebuildClientRendererAsync()
    {
        if (ActiveTab is not { Stage: not null } tab || _editorDisposed)
            return;
        if (_rendererRequests.TryGetValue(tab, out var previous))
            previous.Cancel();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_editorLoading.Token);
        _rendererRequests[tab] = cancellation;
        using var loading = LoadingWork.Begin("Preparing editor scene...");
        ClientStageRenderer? next = null;

        try
        {
            // Pieces can move away from surfaces they overlap when the scene is built.
            next = await ClientStageRenderer.CreateAsync(
                tab.Stage,
                cancellation.Token,
                generateEnvironment: false,
                resolveSurfaceOverlaps: false
            );
            await LoadingWork.NextFrame;

            while (!_editorDisposed
                   && _tabs.Contains(tab)
                   && (!ReferenceEquals(ActiveTab, tab) || !ReferenceEquals(GameSparker.CurrentPhase, this)))
            {
                cancellation.Token.ThrowIfCancellationRequested();
                await LoadingWork.NextFrame;
            }

            cancellation.Token.ThrowIfCancellationRequested();

            if (_editorDisposed || !_tabs.Contains(tab))
                return;
            var old = tab.StageRenderer;

            if (old is not null)
            {
                next.polys = old.polys;
                old.polys = null;
                next.clouds = old.clouds;
                old.clouds = null;
                next.mountains = old.mountains;
                old.mountains = null;
                next.ground = old.ground;
                old.ground = null;
                next.sky = old.sky;
                old.sky = null;
                next.SuppressSurfacePolys = old.SuppressSurfacePolys;
            }

            tab.StageRenderer = next;
            next.Adopt();
            next = null;
            old?.Dispose();
            ApplyTabWorldValuesToWorld();
            if (old is null)
                RecreateEnvironment();
            else
                RecreatePolys(boundsOnly: true);
            RecreateScene();
            if (_autoUpdateWalls && HasPlaceableStageGeometry())
                AutoGenerateStageBordersFromGeometry(selectWall: tab.SelectedPieceIds.Count == 0);
            else
                RebuildAllWalls();
            Touch();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Logging.Warning($"Could not prepare editor scene: {ex.Message}");
        }
        finally
        {
            await LoadingWork.NextFrame;
            next?.Dispose();
            if (_rendererRequests.GetValueOrDefault(tab) == cancellation)
                _rendererRequests.Remove(tab);
        }
    }

    private void ApplyTabWorldValuesToWorld()
    {
        if (ActiveTab == null)
            return;
        World.SetSky(ActiveTab.SkyColor);
        World.Fog = ActiveTab.FogColor;
        World.GroundColor = ActiveTab.GroundColor;

        // Derives GroundPolysColor, so it has to run before the explicit polys colour below.

        if (ActiveTab.Texture is { Length: 4 } texture)
        {
            World.SetTexture(texture);
            World.HasTexture = true;
        }
        else
        {
            World.HasTexture = false;
        }

        World.FadeFrom = ActiveTab.FadeFrom;
        World.HasPolys = ActiveTab.PolysEnabled;
        World.DrawPolys = ActiveTab.PolysEnabled;
        if (ActiveTab.PolysEnabled)
            World.GroundPolysColor = ActiveTab.PolysColor;
        World.HasClouds = ActiveTab.CloudsEnabled;
        World.DrawClouds = ActiveTab.CloudsEnabled;

        if (ActiveTab.CloudsEnabled)
        {
            World.SetClouds(
                [ActiveTab.CloudsColor.R, ActiveTab.CloudsColor.G, ActiveTab.CloudsColor.B, ActiveTab.CloudsParam4, ActiveTab
                    .CloudsHeight]
            );
            World.CloudCoverage = ActiveTab.CloudCoverage;
        }

        // pulsegrnd scales whatever pair is current; the tab just replaced World's own.
        ActiveTab.StageRenderer?.RefreshGroundPulseBase();

        World.DrawMountains = ActiveTab.MountainsEnabled;
        if (ActiveTab.MountainsEnabled)
            World.MountainSeed = ActiveTab.MountainsSeed;
        World.MountainCoverage = ActiveTab.MountainCoverage ?? 1f;
        // density(n) encodes as 2n+1; with no directive the stage keeps ResetValues' default.
        World.FogDensity = ActiveTab.FogDensity is { } fogDensity ? fogDensity * 2 + 1 : 7f;
        World.LightsOn = ActiveTab.LightsOn;
        World.SpeedColors = ActiveTab.SpeedColors;
        World.DrawStars = ActiveTab.StarsEnabled;
        World.LightDirection = ActiveTab.LightDirection;
        World.Snap = new Color3((short)ActiveTab.SnapA, (short)ActiveTab.SnapB, (short)ActiveTab.SnapC);
    }

    private void RecreateEnvironment()
    {
        if (ActiveTab?.StageRenderer is null)
            return;

        RecreateSky();
        RecreateGround();
        RecreatePolys();
        RecreateScenery();
        if (ActiveTab?.StageRenderer is { } renderer)
            renderer.SuppressSurfacePolys = false;
    }

    /// <summary>The ground quad bakes its colour into the vertex buffer, so it has to be rebuilt.</summary>
    private void RecreateGround()
    {
        if (ActiveTab?.StageRenderer is not { } renderer)
            return;

        renderer.ground?.Dispose();
        renderer.ground = new Ground(GameSparker.GraphicsDevice, TerrainBounds(ActiveTab), ActiveTab.Stage!.StageLoader);
        renderer.RefreshWaterFoam();
    }

    /// <summary>The polys mesh bakes the ground/polys colours, so a colour or texture edit rebuilds it.</summary>
    private void RecreatePolys(bool boundsOnly = false, bool rebuildFoam = true)
    {
        if (ActiveTab?.StageRenderer is not { } renderer || ActiveTab.Stage is null)
            return;

        if (rebuildFoam)
            renderer.RebuildWaterFoam();
        var tab = ActiveTab;
        var enabled = tab.PolysEnabled;
        var (sx, ncx, sz, ncz) = PolysBounds(tab);
        var extension = tab.Stage.StageLoader is { FlatIsland: true, Beach: true } island ? island.BeachExtension : -1;

        if (boundsOnly && tab.PolyBounds == (sx, ncx, sz, ncz, extension))
            return;
        tab.PolyBounds = (sx, ncx, sz, ncz, extension);
        if (tab.Stage.StageLoader.FlatIsland && renderer.ground?.LandBounds != new Vector4(sx, sz, sx + ncx, sz + ncz))
            RecreateGround();
        var settings = Environment.GenerationSettings.Capture();
        _ = RecreateEnvironmentPartAsync(
            tab,
            renderer,
            EnvironmentPart.Polys,
            token => enabled
                ? EnvironmentMeshData.Prepare(Environment.BuildPolys(tab.Stage, sx, ncx, sz, ncz, settings), token)
                : null,
            debounce: boundsOnly
        );
    }

    /// <summary>The bounds the saved stage will use, including wall edits not yet written back to the loader.</summary>
    private static (int Sx, int Ncx, int Sz, int Ncz) PolysBounds(StageEditorTab tab)
    {
        var loader = tab.Stage!.StageLoader;
        // A removed wall must not fall back to its saved position.
        int maxl = 100, maxr = 0, maxb = 100, maxt = 0;

        foreach (var wall in tab.StageWalls)
        {
            switch (wall.Direction)
            {
                case WallDirection.Left:
                    maxl = wall.Position;

                    break;
                case WallDirection.Right:
                    maxr = wall.Position;

                    break;
                case WallDirection.Bottom:
                    maxb = wall.Position;

                    break;
                case WallDirection.Top:
                    maxt = wall.Position;

                    break;
            }
        }

        return loader.PolysBounds(maxl, maxr, maxb, maxt, tab.ScenePieces.Select(piece => piece.PiecePlacement));
    }

    /// <summary>The sky gradient bakes the sky and fog colours at construction.</summary>
    private void RecreateSky()
    {
        if (ActiveTab?.StageRenderer is not { } renderer)
            return;

        renderer.sky?.Dispose();
        renderer.sky = new Sky(GameSparker.GraphicsDevice);
    }

    private void RecreateScenery(EnvironmentPart? changedPart = null)
    {
        if (ActiveTab?.StageRenderer is not { } renderer)
            return;

        var tab = ActiveTab;
        var settings = Environment.GenerationSettings.Capture();
        var clouds = tab.CloudsEnabled;
        var mountains = tab.MountainsEnabled;
        if (changedPart is null or EnvironmentPart.Clouds)
            _ = RecreateEnvironmentPartAsync(
                tab,
                renderer,
                EnvironmentPart.Clouds,
                token => clouds ? Environment.BuildClouds(-10000, 10000, -10000, 10000, settings, token) : null,
                debounce: changedPart.HasValue
            );
        if (changedPart is null or EnvironmentPart.Mountains)
            _ = RecreateEnvironmentPartAsync(
                tab,
                renderer,
                EnvironmentPart.Mountains,
                token => mountains
                    ? EnvironmentMeshData.Prepare(Environment.BuildMountains(-10000, 10000, -10000, 10000, settings), token)
                    : null,
                debounce: changedPart.HasValue
            );
    }

    private enum EnvironmentPart
    {
        Polys,
        Clouds,
        Mountains
    }

    private readonly Dictionary<(StageEditorTab Tab, EnvironmentPart Part), CancellationTokenSource> _environmentRequests = new();
    private readonly SemaphoreSlim _environmentGate = new(1, 1);

    private async Task RecreateEnvironmentPartAsync(
        StageEditorTab tab,
        ClientStageRenderer renderer,
        EnvironmentPart part,
        Func<CancellationToken, EnvironmentMeshData?> build,
        bool debounce = false
    )
    {
        var key = (tab, part);
        if (_environmentRequests.TryGetValue(key, out var previous))
            previous.Cancel();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_editorLoading.Token);
        _environmentRequests[key] = cancellation;

        try
        {
            var token = cancellation.Token;
            if (debounce)
                await Task.Delay(150, token);

            using var loading = LoadingWork.Begin("Preparing scenery...");
            await _environmentGate.WaitAsync(token);
            EnvironmentMeshData? polygons;

            try
            {
                polygons = await Task.Run(() => build(token), token);
            }
            finally
            {
                _environmentGate.Release();
            }

            await LoadingWork.NextFrame;
            token.ThrowIfCancellationRequested();

            if (_editorDisposed || !ReferenceEquals(tab.StageRenderer, renderer))
                return;

            switch (part)
            {
                case EnvironmentPart.Polys:
                    var polys = polygons is null ? null : new GroundPolys(_graphicsDevice, polygons);
                    renderer.polys?.Dispose();
                    renderer.polys = polys;

                    if (ReferenceEquals(ActiveTab, tab))
                    {
                        renderer.SuppressSurfacePolys = true;
                        QueueGroundRefresh();
                    }

                    break;
                case EnvironmentPart.Clouds:
                    var clouds = polygons is { Indices.Length: > 0 }
                        ? new GroundPolys(_graphicsDevice, polygons, applyFog: false)
                        : null;
                    renderer.clouds?.Dispose();
                    renderer.clouds = clouds;

                    break;
                case EnvironmentPart.Mountains:
                    var mountains = polygons is null ? null : new Mountains(_graphicsDevice, polygons);
                    renderer.mountains?.Dispose();
                    renderer.mountains = mountains;

                    break;
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Logging.Warning($"Could not prepare scenery: {ex.Message}");
        }
        finally
        {
            await LoadingWork.NextFrame;
            if (_environmentRequests.GetValueOrDefault(key) == cancellation)
                _environmentRequests.Remove(key);
        }
    }

    private void UpdateCameraPosition()
    {
        if (ActiveTab == null)
            return;

        if (ActiveTab.ViewMode == StageEditorTab.ViewModeEnum.Scene)
        {
            // First-person flying camera
            float yaw = ActiveTab.CameraYaw * (float)Math.PI / 180f;
            float pitch = ActiveTab.CameraPitch * (float)Math.PI / 180f;

            // Calculate look direction
            var lookDirection = new Vector3(
                (float)(Math.Cos(pitch) * Math.Sin(yaw)),
                (float)Math.Sin(pitch),
                (float)(Math.Cos(pitch) * Math.Cos(yaw))
            );

            activeCamera = perspectiveCamera;
            activeCamera.Near = 50f;
            activeCamera.Far = 1_000_000f;
            if (ActiveTab.Scene != null)
                ActiveTab.Scene.ActiveCamera = activeCamera;
            activeCamera.PositionWithoutInterpolation = ActiveTab.CameraPosition;
            activeCamera.LookAtWithoutInterpolation = ActiveTab.CameraPosition + lookDirection;
            activeCamera.UpWithoutInterpolation = -Vector3.UnitY;
        }
        else
        {
            // Top down view - look from above at pan position (negative Y is up in this coordinate system)
            activeCamera = ActiveTab.TopDownOrtho ? orthoCamera : perspectiveCamera;
            // Keep top-down rendering visible at very large zoom levels.
            activeCamera.Near = MathF.Max(1f, ActiveTab.TopDownHeight * 0.001f);
            activeCamera.Far = MathF.Max(1_000_000f, ActiveTab.TopDownHeight * 8f + 1_000_000f);
            if (ActiveTab.Scene != null)
                ActiveTab.Scene.ActiveCamera = activeCamera;
            activeCamera.PositionWithoutInterpolation = new Vector3(
                ActiveTab.TopDownPanPosition.X,
                -ActiveTab.TopDownHeight,
                ActiveTab.TopDownPanPosition.Z
            );
            activeCamera.LookAtWithoutInterpolation = new Vector3(
                ActiveTab.TopDownPanPosition.X,
                0,
                ActiveTab.TopDownPanPosition.Z
            );
            activeCamera.UpWithoutInterpolation = Vector3.UnitZ;

            if (ActiveTab.TopDownOrtho)
            {
                // Match the visible world area that perspective would show at this height.
                // half_height_world = TopDownHeight * tan(Fov/2)
                float halfH = ActiveTab.TopDownHeight * MathF.Tan(perspectiveCamera.Fov * MathF.PI / 180f * 0.5f);
                orthoCamera.OrthoScale = (orthoCamera.Height > 0) ? (2f * halfH / orthoCamera.Height) : 1f;
            }
        }
    }
}
