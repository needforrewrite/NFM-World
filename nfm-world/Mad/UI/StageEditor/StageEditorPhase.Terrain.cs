using NFMWorldLibrary;

namespace NFMWorld.UI;

public partial class StageEditorPhase
{
    private bool _sculpt, _strokeStarted;
    private StageEditorTab? _paintingTab;
    private Vector2? _lastStamp;
    private TerrainBrush _brush;
    private int _brushRadius = 1500, _brushStrength = 100, _brushTarget;
    private bool TerrainEditing => _sculpt && _bottomTab == BottomTab.Ground && ActiveTab?.Stage != null;

    private sealed record TerrainSnapshot(
        int[]? Data,
        bool Island,
        int? Level,
        bool Beach,
        int Extension,
        int Angle,
        bool Ocean,
        int[]? Islands,
        int[]? SandMap) : EditorSnapshot;

    private static int[]? PackedTerrain(StageEditorTab tab, StageLoader land)
    {
        if (land.Terrain.Count == 0)
            return null;
        if (ReferenceEquals(tab.PackedTerrainSource, land.Terrain) && tab.PackedTerrainRevision == land.Terrain.Revision)
            return tab.PackedTerrainData;
        var data = land.Terrain.Snapshot();
        tab.PackedTerrainSource = land.Terrain;
        tab.PackedTerrainRevision = land.Terrain.Revision;
        tab.PackedTerrainData = data;

        return data;
    }

    private static int[]? PackedSandMap(StageEditorTab tab, StageLoader land)
    {
        if (land.SandMap.Count == 0)
            return null;
        if (ReferenceEquals(tab.PackedSandSource, land.SandMap) && tab.PackedSandRevision == land.SandMap.Revision)
            return tab.PackedSandData;
        var data = land.SandMap.Snapshot();
        tab.PackedSandSource = land.SandMap;
        tab.PackedSandRevision = land.SandMap.Revision;
        tab.PackedSandData = data;

        return data;
    }

    private static TerrainSnapshot CaptureTerrain(StageEditorTab tab)
    {
        var land = tab.Stage!.StageLoader;

        return new(
            PackedTerrain(tab, land),
            land.FlatIsland,
            land.SeaLevel,
            land.Beach,
            land.BeachExtension,
            land.BeachAngle,
            land.OceanOnly,
            land.Islands,
            PackedSandMap(tab, land)
        );
    }

    private void PushTerrainSnapshot(StageEditorTab tab, TerrainSnapshot? before = null)
    {
        var history = _editorHistories.GetValue(tab, static _ => new EditorHistory());
        PushHistory(history.Undo, before ?? CaptureTerrain(tab));
        history.Redo.Clear();
    }

    private bool _groundRefreshing;
    private bool _needsDrape;
    private StageEditorTab? _groundRefreshPending;
    private Vector4? _dirtyGroundBounds;
    private bool _fullGroundRefresh;

    private void QueueGroundRefresh(Vector4? dirty = null)
    {
        if (ActiveTab is not { Stage: not null, StageRenderer: not null })
            return;
        _groundRefreshPending = ActiveTab;
        _needsDrape = true;

        if (dirty is null)
        {
            _fullGroundRefresh = true;
            _dirtyGroundBounds = null;
        }
        else if (!_fullGroundRefresh)
        {
            _dirtyGroundBounds = _dirtyGroundBounds is { } current ? Union(current, dirty.Value) : dirty;
        }

        if (_isOpen && !_groundRefreshing)
            _ = RefreshGroundAsync();
    }

    private static Vector4 Union(Vector4 a, Vector4 b) =>
        new(MathF.Min(a.X, b.X), MathF.Min(a.Y, b.Y), MathF.Max(a.Z, b.Z), MathF.Max(a.W, b.W));

    private static List<int> AffectedIslands(StageLoader land, Vector4 dirty)
    {
        var result = new List<int>();

        if (land.IslandCount == 0)
            return result;

        var shore = new StageBeach(
            land.Terrain,
            land.IslandAt(0),
            land.WaterY ?? 600,
            land.BeachExtension,
            land.BeachAngle
        );
        float margin = shore.Width + StageTerrain.Cell * 2;

        for (int i = 0; i < land.IslandCount; i++)
        {
            var bounds = land.IslandAt(i);
            if (dirty.X < bounds.Z + margin
                && dirty.Z > bounds.X - margin
                && dirty.Y < bounds.W + margin
                && dirty.W > bounds.Y - margin)
                result.Add(i);
        }

        return result;
    }

    private void EndTerrainStroke()
    {
        if (_paintingTab is null)
            return;
        _paintingTab = null;
        if (_needsDrape)
            QueueGroundRefresh();
    }

    private async Task RefreshGroundAsync()
    {
        _groundRefreshing = true;

        try
        {
            while (!_editorDisposed && _groundRefreshPending is { } tab)
            {
                if (!_isOpen)
                    break;
                _groundRefreshPending = null;

                if (!ReferenceEquals(ActiveTab, tab)
                    || !_tabs.Contains(tab)
                    || tab.Stage is not { } stage
                    || tab.StageRenderer is not { } renderer)
                    continue;
                bool includeDrape = _paintingTab is null;

                if (_needsDrape || _paintingTab is not null)
                {
                    await Task.Delay(_paintingTab is null ? 120 : 50);

                    if (_editorDisposed)
                        break;

                    if (!_isOpen)
                    {
                        _groundRefreshPending = tab;

                        break;
                    }

                    if (_paintingTab is not null)
                        includeDrape = false;

                    if (!ReferenceEquals(ActiveTab, tab) || !_tabs.Contains(tab) || !ReferenceEquals(tab.StageRenderer, renderer))
                        continue;
                }

                _groundRefreshPending = null;
                var live = stage.StageLoader;
                var fullRefresh = _fullGroundRefresh;
                var dirty = fullRefresh ? (Vector4?)null : _dirtyGroundBounds;
                _fullGroundRefresh = false;
                _dirtyGroundBounds = null;

                var partial = !fullRefresh
                              && dirty is not null
                              && !includeDrape
                              && renderer.ground is { IslandCount: > 0 };
                var snapshot = live.CloneForTerrainBuild();
                int groundHeight = World.Ground;
                var color = (Color)World.GroundColor.Snap(World.Snap);
                var bounds = TerrainBounds(tab);
                var polys = renderer.polys;
                var source = polys?.Source;

                if (partial)
                {
                    var rootGround = renderer.ground!;
                    var islandCount = rootGround.IslandCount;
                    var built = await Task.Run(() =>
                        {
                            var affected = AffectedIslands(snapshot, dirty!.Value);
                            var list = new List<(int Index, Ground.Prepared Data)>();

                            foreach (int index in affected)
                            {
                                if (index >= islandCount)
                                    continue;
                                list.Add((index, Ground.PrepareIsland(groundHeight, color, snapshot.IslandAt(index), snapshot)));
                            }

                            return list;
                        }
                    );

                    if (_editorDisposed)
                        break;

                    if (!_isOpen)
                    {
                        _groundRefreshPending = tab;
                        _needsDrape = true;

                        break;
                    }

                    if (!ReferenceEquals(ActiveTab, tab) || !_tabs.Contains(tab))
                        continue;

                    if (!ReferenceEquals(tab.StageRenderer, renderer) || !ReferenceEquals(renderer.ground, rootGround))
                    {
                        _groundRefreshPending = tab;
                        _needsDrape = true;

                        continue;
                    }

                    foreach (var (index, data) in built)
                        rootGround.ReplaceIsland(index, new Ground(GameSparker.GraphicsDevice, data, live));
                    renderer.SuppressSurfacePolys = polys is not null;
                    _needsDrape = true;
                    ApplyTabWorldValuesToWorld();
                    Touch();

                    continue;
                }

                var (prepared, draped, beach) = await Task.Run(() =>
                    {
                        var data = Ground.Prepare(groundHeight, color, bounds, snapshot, includeDrape && source is not null);
                        EnvironmentMeshData? next = null, shore = null;

                        if (includeDrape && source is not null)
                        {
                            if (data.Sculpted)
                                next = source.Drape(snapshot.Terrain, snapshot.SandMap.Count > 0 ? snapshot.SandMap : null);
                            shore = data.BeachCells?.Drape(source);
                        }

                        return (data, next, shore);
                    }
                );

                if (_editorDisposed)
                    break;

                if (!_isOpen)
                {
                    _groundRefreshPending = tab;
                    _needsDrape = true;

                    break;
                }

                if (!ReferenceEquals(ActiveTab, tab) || !_tabs.Contains(tab))
                    continue;

                if (!ReferenceEquals(tab.StageRenderer, renderer) || !ReferenceEquals(renderer.polys, polys))
                {
                    _groundRefreshPending = tab;
                    _needsDrape = true;

                    continue;
                }

                var ground = new Ground(GameSparker.GraphicsDevice, prepared, live);

                if (polys is not null)
                {
                    if (includeDrape)
                    {
                        ground.SetPreparedDrape(polys, draped, beach);
                        renderer.SuppressSurfacePolys = _paintingTab is not null;
                        _needsDrape = _paintingTab is not null || _groundRefreshPending is not null;
                    }
                    else
                    {
                        renderer.SuppressSurfacePolys = true;
                        _needsDrape = true;
                    }
                }
                else
                {
                    renderer.SuppressSurfacePolys = false;
                    _needsDrape = false;
                }

                renderer.ground?.Dispose();
                renderer.ground = ground;
                renderer.RefreshWaterFoam();
                ApplyTabWorldValuesToWorld();
                Touch();
            }
        }
        catch (Exception ex)
        {
            Logging.Warning($"Could not refresh terrain: {ex.Message}");
        }
        finally
        {
            _groundRefreshing = false;
            if (!_editorDisposed && _isOpen && _groundRefreshPending is not null)
                _ = RefreshGroundAsync();
        }
    }

    private string? _islandError;

    private static int IslandIndex(StageEditorTab tab) =>
        Math.Clamp(tab.EditingIsland, 0, Math.Max(0, tab.Stage!.StageLoader.IslandCount - 1));

    private static Vector4 EditedBounds(StageEditorTab tab) =>
        tab.Stage!.StageLoader.IslandCount == 0 ? TerrainBounds(tab) : tab.Stage.StageLoader.IslandAt(IslandIndex(tab));

    private void ApplyIslandBounds(StageEditorTab tab, Vector4 bounds)
    {
        if (ActiveTab != tab || tab.Stage?.StageLoader.FlatIsland != true || bounds == EditedBounds(tab))
            return;
        var before = CaptureTerrain(tab);

        if (!tab.Stage.StageLoader.ResizeIsland(IslandIndex(tab), (int)bounds.X, (int)bounds.Y, (int)bounds.Z, (int)bounds.W))
        {
            _islandError = "Invalid bounds or island overlap.";
            Touch();

            return;
        }

        _islandError = null;
        PushTerrainSnapshot(tab, before);
        StageGroundChanged();
    }

    private sealed record IslandDrag(StageEditorTab Tab, int Index, Vector4 Start, int Edge, Vector2 Pointer, Vector2 Scale)
    {
        public Vector4 Preview = Start;
    }

    private IslandDrag? _islandDrag;
    private bool IslandHandlesEnabled => _bottomTab == BottomTab.Ground
                                         && !TerrainEditing
                                         && ActiveTab?.Stage?.StageLoader.FlatIsland
                                         == true
                                         && _pendingPlacementPartIndex < 0
                                         && _pendingSpecialPlacement == SpecialPlacementKind.None;

    private Vector4 PreviewBounds(StageEditorTab tab) =>
        _islandDrag is { } drag && drag.Tab == tab && drag.Index == IslandIndex(tab) ? drag.Preview : EditedBounds(tab);

    private void MoveIslandEdge(int x, int y, bool shift, bool finish)
    {
        if (_islandDrag is not { } drag)
            return;

        if (!IslandHandlesEnabled
            || drag.Tab != ActiveTab
            || drag.Index != IslandIndex(drag.Tab)
            || drag.Start != EditedBounds(drag.Tab))
        {
            _islandDrag = null;

            return;
        }

        drag.Preview = IslandGizmo.Resize(
            drag.Start,
            drag.Edge,
            new Vector2(x, y) - drag.Pointer,
            drag.Scale,
            shift != _gridSnapEnabled ? (int)_gridSnapSize : 1
        );

        if (finish)
        {
            _islandDrag = null;
            ApplyIslandBounds(drag.Tab, drag.Preview);
        }

        Touch();
    }

    private readonly PositionColorVertex[] _islandOutline = new PositionColorVertex[4 * 256 * 2 + 24];

    private void RenderIslandOutline(NFMWorld.Graphics.ICommandBuffer cb, StageEditorTab tab)
    {
        var bounds = PreviewBounds(tab);
        var land = tab.Stage!.StageLoader;
        int count = 0;

        void Edge(float x, float z, float endX, float endZ)
        {
            int steps = land.Terrain.Count == 0 ? 1 : Math.Clamp(
                (int)MathF.Ceiling((Math.Abs(endX - x) + Math.Abs(endZ - z)) / StageTerrain.Cell),
                1,
                256
            );

            for (int i = 0; i <= steps; i++)
            {
                float u = (float)i / steps;
                float px = x + (endX - x) * u, pz = z + (endZ - z) * u;
                float y = Math.Min(land.Terrain.SurfaceY(px, pz), land.WaterY ?? int.MaxValue);
                var vertex = new PositionColorVertex(new Vector3(px, y - 8, pz), new Color(0, 255, 255));
                if (i > 0)
                    _islandOutline[count++] = vertex;
                if (i < steps)
                    _islandOutline[count++] = vertex;
            }
        }

        Edge(bounds.X, bounds.Y, bounds.Z, bounds.Y);
        Edge(bounds.Z, bounds.Y, bounds.Z, bounds.W);
        Edge(bounds.Z, bounds.W, bounds.X, bounds.W);
        Edge(bounds.X, bounds.W, bounds.X, bounds.Y);

        if (IslandHandlesEnabled)
        {
            var (x, y) = _cursorPosition.Value;
            IslandHandles(tab, new Vector2(x, y), _islandOutline.AsSpan(count), out int added);
            count += added;
        }

        Debug.DrawLines(
            cb,
            GameSparker.GraphicsDevice,
            _islandOutline.AsSpan(0, count),
            Matrix.Identity,
            activeCamera.ViewMatrix,
            activeCamera.ProjectionMatrix
        );
    }

    private IslandDrag? IslandHandles(StageEditorTab tab, Vector2 pointer, Span<PositionColorVertex> lines, out int count)
    {
        count = 0;
        var bounds = PreviewBounds(tab);
        float nearest = 12;
        int hit = -1;
        Vector2 scale = default;

        for (int edge = 0; edge < 4; edge++)
        {
            var start = IslandGizmo.Center(bounds, edge);
            var land = tab.Stage!.StageLoader;
            start.Y = Math.Min(land.Terrain.SurfaceY(start.X, start.Z), land.WaterY ?? int.MaxValue) - 8;
            var axis = edge % 2 == 0 ? Vector3.UnitX : Vector3.UnitZ;
            float units = Debug.ComputeGizmoMetrics(start, activeCamera).ArrowLength * (edge < 2 ? -0.55f : 0.55f);
            var end = start + axis * units;

            if (!Debug.WorldToScreen(start, out var a, activeCamera)
                || !Debug.WorldToScreen(end, out var b, activeCamera)
                || Vector2.DistanceSquared(a, b) < 4)
                continue;
            float distance = Debug.DistanceToSegment(pointer, a, b);

            if (distance < nearest)
            {
                nearest = distance;
                hit = edge;
                scale = (b - a) / units;
            }

            if (lines.IsEmpty)
                continue;
            var color = (_islandDrag?.Edge ?? hit) == edge ? Color.Yellow :
                edge % 2 == 0 ? new Color(255, 85, 75) : new Color(65, 150, 255);
            var side = (edge % 2 == 0 ? Vector3.UnitZ : Vector3.UnitX) * (units * 0.12f);
            var neck = end - axis * (units * 0.24f);
            lines[count++] = new(start, color);
            lines[count++] = new(end, color);
            lines[count++] = new(neck + side, color);
            lines[count++] = new(end, color);
            lines[count++] = new(neck - side, color);
            lines[count++] = new(end, color);
        }

        return lines.IsEmpty && hit >= 0 ? new IslandDrag(tab, IslandIndex(tab), bounds, hit, pointer, scale) : null;
    }

    private void AddSelectionIsland(StageEditorTab tab)
    {
        var pieces = tab.ScenePieces.Where(p => !p.PiecePlacement.IsWall && tab.SelectedPieceIds.Contains(p.Id)).ToArray();

        if (pieces.Length == 0)
        {
            _islandError = "Select track pieces first.";
            Touch();

            return;
        }

        var land = tab.Stage!.StageLoader;
        var before = CaptureTerrain(tab);

        if (!land.AddIsland(
            pieces.Min(p => (int)p.Position.X - p.Obj.MaxRadius) - 500,
            pieces.Min(p => (int)p.Position.Z - p.Obj.MaxRadius) - 500,
            pieces.Max(p => (int)p.Position.X + p.Obj.MaxRadius) + 500,
            pieces.Max(p => (int)p.Position.Z + p.Obj.MaxRadius) + 500
        ))
        {
            _islandError = "Island overlaps or exceeds limits.";
            Touch();

            return;
        }

        _islandError = null;
        tab.EditingIsland = land.IslandCount - 1;
        PushTerrainSnapshot(tab, before);
        StageGroundChanged();
    }

    private static bool PickLand(StageEditorTab tab, Vector3 origin, Vector3 direction, out Vector3 hit)
    {
        var land = tab.Stage!.StageLoader;
        hit = default;

        if (land.OceanOnly)
            return false;
        bool beach = land.FlatIsland && land.Beach;

        if (land.IslandCount == 0 && !beach)
            return land.Terrain.Raycast(origin, direction, TerrainBounds(tab), out hit);
        float nearest = float.PositiveInfinity;

        for (int i = 0; i < Math.Max(1, land.IslandCount); i++)
        {
            var bounds = land.IslandCount == 0 ? TerrainBounds(tab) : land.IslandAt(i);

            if (beach)
            {
                var shore = new StageBeach(land.Terrain, bounds, land.WaterY ?? 600, land.BeachExtension, land.BeachAngle);
                bounds += new Vector4(-1, -1, 1, 1) * shore.Width;
            }

            if (!land.Terrain.Raycast(
                origin,
                direction,
                bounds,
                out var point,
                beach ? land.TerrainSurfaceY : null,
                land.WaterY
            ))
                continue;
            float distance = Vector3.DistanceSquared(origin, point);

            if (distance >= nearest)
                continue;
            nearest = distance;
            hit = point;
        }

        return float.IsFinite(nearest);
    }

    private static Vector4 TerrainBounds(StageEditorTab tab)
    {
        if (!tab.Stage!.StageLoader.FlatIsland)
            return default;
        var (x, width, z, depth) = PolysBounds(tab);

        return new(x, z, x + width, z + depth);
    }

    private void PaintTerrain(int x, int y)
    {
        var tab = ActiveTab!;
        var land = tab.Stage!.StageLoader;
        var (origin, direction) = GetPickRay(x, y);

        if (!PickLand(tab, origin, direction, out var hit))
        {
            _lastStamp = null;

            return;
        }

        var end = new Vector2(hit.X, hit.Z);
        var start = _lastStamp ?? end;
        float spacing = _brushRadius * 0.3f;
        float distance = Vector2.Distance(start, end);

        if (_lastStamp != null && distance < spacing)
            return;

        if (!_strokeStarted)
        {
            PushTerrainSnapshot(tab);
            _strokeStarted = true;
        }

        bool changed = false;
        bool forceFull = false;
        Vector4? dirty = null;
        int target = _brushTarget;

        if (_brush == TerrainBrush.Lake)
        {
            if (land.WaterY == null)
            {
                land.SeaLevel = -350;
                changed = true;
                forceFull = true;
            }

            target = (land.SeaLevel ?? -350) - 700;
        }

        int count = Math.Clamp((int)(distance / spacing), 1, 64);
        float pad = _brushRadius + StageTerrain.Cell * 2;

        for (int i = 1; i <= count; i++)
        {
            var point = Vector2.Lerp(start, end, (float)i / count);
            var stampChanged = land.BrushTerrain(
                _brush,
                point.X,
                point.Y,
                _brushRadius,
                PaintingSurface ? _paintStrength : _brushStrength,
                target
            );
            changed |= stampChanged;

            if (stampChanged)
            {
                var rect = new Vector4(point.X - pad, point.Y - pad, point.X + pad, point.Y + pad);
                dirty = dirty is { } current ? Union(current, rect) : rect;
            }
        }

        _lastStamp = end;
        if (changed)
            StageGroundChanged(forceFull ? null : dirty);
    }

    private void RenderTerrainBrush(NFMWorld.Graphics.ICommandBuffer cb)
    {
        var (x, y) = _cursorPosition.Value;

        if (!CanUseViewport(x, y, false))
            return;
        var tab = ActiveTab!;
        var land = tab.Stage!.StageLoader;
        var (origin, direction) = GetPickRay(x, y);

        if (!PickLand(tab, origin, direction, out var hit))
            return;

        Vector3 Point(float angle)
        {
            float px = hit.X + _brushRadius * MathF.Cos(angle);
            float pz = hit.Z + _brushRadius * MathF.Sin(angle);
            float height = land.TerrainSurfaceY(px, pz);
            if (land.WaterY is { } sea && origin.Y < sea)
                height = Math.Min(height, sea);

            return new(px, height - 8, pz);
        }

        var vertices = new PositionColorVertex[128];
        var previous = Point(0);

        for (int i = 0; i < 64; i++)
        {
            vertices[2 * i] = new(previous, Color.Yellow);
            previous = Point((i + 1) * MathF.Tau / 64);
            vertices[2 * i + 1] = new(previous, Color.Yellow);
        }

        Debug.DrawLines(
            cb,
            GameSparker.GraphicsDevice,
            vertices,
            Matrix.Identity,
            activeCamera.ViewMatrix,
            activeCamera.ProjectionMatrix
        );
    }
}
