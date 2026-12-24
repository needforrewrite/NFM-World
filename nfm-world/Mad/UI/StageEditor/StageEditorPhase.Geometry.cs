using System.Runtime.InteropServices;
using Maxine.Extensions;
using Maxine.Extensions.Collections;
using NFMWorld.DriverInterface.DriverInterface;
using NFMWorldLibrary;
using NFMWorldLibrary.Backend;
using NFMWorldLibrary.FixedMath;
using NFMWorldLibrary.Rad;
using NFMWorld.Sentry;

namespace NFMWorld.UI;

public partial class StageEditorPhase
{
    private bool IsMouseInViewport(int x, int y)
    {
        return x >= _viewportMin.X && x <= _viewportMax.X && y >= _viewportMin.Y && y <= _viewportMax.Y;
    }

    private void RebuildAllWalls()
    {
        if (ActiveTab?.Stage == null)
            return;

        ActiveTab.Stage.StageLoader.wallDefs.Clear();

        foreach (var wall in ActiveTab.StageWalls)
            ActiveTab.Stage.StageLoader.wallDefs.Add(
                new StageWall(wall.Direction, wall.Count, wall.Position, wall.Offset)
            );

        // Get the wall mesh from GameSparker
        var wallPart = BackendGameSparker.GetStagePart("nfmm/thewall");

        if (wallPart.Rad == null)
        {
            SentrySdk.CaptureMessage("Wall mesh not found!");
            Logging.Error("Wall mesh not found!");

            return;
        }

        // Clear the wall meshes list
        ActiveTab.WallMeshes.Clear();

        Logging.Info($"Rebuilding walls: {ActiveTab.StageWalls.Count} wall groups");

        // Generate wall meshes based on StageWalls definitions

        foreach (var wall in ActiveTab.StageWalls)
        {
            var n = wall.Count;
            var o = wall.Position;
            var p = wall.Offset;

            Logging.Debug($"Creating wall: {wall.Direction}, count={n}, pos={o}, offset={p}");

            for (int q = 0; q < n; q++)
            {
                f64Vector3 position;
                f64Euler rotation;

                switch (wall.Direction)
                {
                    case WallDirection.Right:
                        position = new f64Vector3(o, World.Ground, q * 4800 + p);
                        rotation = f64Euler.Identity;

                        break;
                    case WallDirection.Left:
                        position = new f64Vector3(o, World.Ground, q * 4800 + p);
                        rotation = new f64Euler(
                            f64AngleSingle.FromDegrees(180),
                            f64AngleSingle.ZeroAngle,
                            f64AngleSingle.ZeroAngle
                        );

                        break;
                    case WallDirection.Top:
                        position = new f64Vector3(q * 4800 + p, World.Ground, o);
                        rotation = new f64Euler(
                            f64AngleSingle.FromDegrees(90),
                            f64AngleSingle.ZeroAngle,
                            f64AngleSingle.ZeroAngle
                        );

                        break;
                    case WallDirection.Bottom:
                        position = new f64Vector3(q * 4800 + p, World.Ground, o);
                        rotation = new f64Euler(
                            f64AngleSingle.FromDegrees(-90),
                            f64AngleSingle.ZeroAngle,
                            f64AngleSingle.ZeroAngle
                        );

                        break;
                    default:
                        position = f64Vector3.Zero;
                        rotation = f64Euler.Identity;

                        break;
                }

                ActiveTab.WallMeshes.Add(new MeshedGameObject(new Mesh(wallPart.Rad), position, rotation));
            }
        }

        Logging.Debug($"Total wall meshes created: {ActiveTab.WallMeshes.Count}");

        // Rebuild scene so new wall meshes are included in instanced rendering
        RecreateScene();
        if (ActiveTab.Stage.StageLoader is { FlatIsland: true, IslandCount: 0 })
            RecreateGround();
        RecreatePolys(boundsOnly: true);
    }

    private bool HasPlaceableStageGeometry()
    {
        return ActiveTab != null && ActiveTab.ScenePieces.Any(p => !p.PiecePlacement.IsWall);
    }

    private void AutoGenerateStageBordersFromGeometry(bool selectWall = true)
    {
        if (ActiveTab == null)
            return;

        // Collect all non-wall pieces (in the NFM editor, all piece types are unified in ScenePieces)
        var pieces = ActiveTab.ScenePieces.Where(p => !p.PiecePlacement.IsWall).ToList();

        if (pieces.Count == 0)
            return;

        // ── Compute min/max bounds expanded by each piece's MaxRadius ──
        // Matches the Java makeWalls logic: iterate nodes, parts, fixPoints, repairPoints, piles
        float minX = float.PositiveInfinity;
        float maxX = float.NegativeInfinity;
        float minZ = float.PositiveInfinity;
        float maxZ = float.NegativeInfinity;

        foreach (var piece in pieces)
        {
            float px = (float)piece.Position.X;
            float pz = (float)piece.Position.Z;
            // maxR from Models.partMap in Java  ≡  Rad.MaxRadius in C#
            float radius = piece.Obj.MaxRadius;
            minX = MathF.Min(minX, px - radius);
            maxX = MathF.Max(maxX, px + radius);
            minZ = MathF.Min(minZ, pz - radius);
            maxZ = MathF.Max(maxZ, pz + radius);
        }

        if (!float.IsFinite(minX) || !float.IsFinite(maxX) || !float.IsFinite(minZ) || !float.IsFinite(maxZ))
            return;

        const int wallSpacing = 4800;
        const int halfSpacing = wallSpacing / 2; // 2400 — matches the Java constant

        // ── X axis (top/bottom walls) — per Java makeWalls: count = ceil(span/4800) or span/4800+1, center, offset = min+2400 ──
        int minXa = (int)MathF.Floor(minX);
        int maxXa = (int)MathF.Ceiling(maxX);
        int spanX = maxXa - minXa;
        int countX = (int)(spanX / (float)wallSpacing) + 1;
        int stageCenterX = (countX * wallSpacing - spanX) / 2;
        minXa -= stageCenterX;
        maxXa += stageCenterX;
        int offsetX = minXa + halfSpacing;

        // ── Z axis (left/right walls) ──
        int minZa = (int)MathF.Floor(minZ);
        int maxZa = (int)MathF.Ceiling(maxZ);
        int spanZ = maxZa - minZa;
        int countZ = (int)(spanZ / (float)wallSpacing) + 1;
        int stageCenterZ = (countZ * wallSpacing - spanZ) / 2;
        minZa -= stageCenterZ;
        maxZa += stageCenterZ;
        int offsetZ = minZa + halfSpacing;

        // ── Assign wall IDs ──
        int nextWallId = 0;
        foreach (var piece in ActiveTab.ScenePieces)
            nextWallId = Math.Max(nextWallId, piece.Id + 1);
        foreach (var wall in ActiveTab.StageWalls)
            nextWallId = Math.Max(nextWallId, wall.Id + 1);

        var rebuiltWalls = KeyedCollection.From<int, EditorStageWall>(w => w.Id);

        // Per Java: maxl={countZ, minXa, offsetZ}  maxr={countZ, maxXa, offsetZ}
        //           maxb={countX, minZa, offsetX}  maxt={countX, maxZa, offsetX}
        var leftWall = new EditorStageWall(WallDirection.Left, countZ, minXa, offsetZ, nextWallId++);
        var rightWall = new EditorStageWall(WallDirection.Right, countZ, maxXa, offsetZ, nextWallId++);
        var bottomWall = new EditorStageWall(WallDirection.Bottom, countX, minZa, offsetX, nextWallId++);
        var topWall = new EditorStageWall(WallDirection.Top, countX, maxZa, offsetX, nextWallId++);

        rebuiltWalls.Add(leftWall);
        rebuiltWalls.Add(rightWall);
        rebuiltWalls.Add(bottomWall);
        rebuiltWalls.Add(topWall);
        ActiveTab.StageWalls = rebuiltWalls;

        ActiveTab.SelectedWallId = selectWall ? rightWall.Id : -1;

        if (selectWall)
        {
            ActiveTab.ActivePieceId = -1;
            ActiveTab.SelectedPieceIds.Clear();
        }

        ActiveTab.HasUnsavedChanges = true;

        RebuildAllWalls();
    }

    private static void RenderSelectionHighlights(NFMWorld.Graphics.ICommandBuffer cb, StageEditorTab tab)
    {
        if (tab.SelectedPieceIds.Count == 0)
            return;

        int neededVertices = 0;

        foreach (var id in tab.SelectedPieceIds)
        {
            if (tab.ScenePieces.GetValueOrDefault(id)?.Obj != null)
                neededVertices += 24;
        }

        if (neededVertices == 0)
            return;

        Debug.RenderHighlights(
            cb,
            GameSparker.GraphicsDevice,
            tab.SelectedPieceIds
                .Select(id => tab.ScenePieces.GetValueOrDefault(id)?.Obj!)
                .Where(obj => obj != null!),
            activeCamera
        );
    }

    /// <summary>
    /// Renders a translucent ghost preview of the pending placement part at _pendingPlacementPos.
    /// Shows semi-transparent filled polygons plus a bright wireframe outline.
    /// </summary>
    private void RenderPlacementPreview(NFMWorld.Graphics.ICommandBuffer cb)
    {
        if (_pendingPlacementPartIndex < 0 || _pendingPlacementPartIndex >= _availableParts.Count)
            return;
        var part = _availableParts[_pendingPlacementPartIndex];

        var pos = new Vector3(
            (float)_pendingPlacementPos.X,
            (float)_pendingPlacementPos.Y,
            (float)_pendingPlacementPos.Z
        );
        float yawRad = -_pendingPlacementYaw * (float)Math.PI / 180f; // negate to match engine convention
        var rotMatrix = Matrix.CreateRotationY(yawRad);

        var worldMatrix = rotMatrix * Matrix.CreateTranslation(pos);

        var fillColor = new Color(0.3f, 0.8f, 1.0f, 0.35f);
        var wireColor = new Color(0.1f, 0.9f, 1.0f, 1.0f);

        Debug.RenderGhost(cb, GameSparker.GraphicsDevice, part, worldMatrix, fillColor, wireColor, activeCamera);
    }

    private f64Vector3 ComputeSelectionCentroid()
    {
        if (ActiveTab == null)
            return f64Vector3.Zero;
        var ids = ActiveTab.SelectedPieceIds;
        var pieces = ActiveTab.ScenePieces.Where(p => ids.Contains(p.Id)).ToList();

        if (pieces.Count == 0)
            return SelectedTriggerPosition() is { } at
                ? new f64Vector3(at.X, at.Y, at.Z)
                : f64Vector3.Zero;

        if (pieces.Count == 1)
            return pieces[0].Position;

        return new f64Vector3(
            (fix64)pieces.Average(p => (double)p.Position.X),
            (fix64)pieces.Average(p => (double)p.Position.Y),
            (fix64)pieces.Average(p => (double)p.Position.Z)
        );
    }

    private bool DeferPreviewThumbnails()
        => EditorModalOpen()
           || GameSparker.MessageWindow.IsOpen
           || _isRightDragging
           || _isLeftButtonDown
           || _isRectSelecting
           || _gizmoDragging != GizmoAxis.None
           || _startingGridDrag is not null
           || _islandDrag is not null
           || _paintingTab is not null
           || _pendingPlacementPartIndex >= 0
           || _pendingSpecialPlacement != SpecialPlacementKind.None
           || _moveForward
           || _moveBackward
           || _moveLeft
           || _moveRight
           || _moveUp
           || _moveDown;

    private void ProcessOnePreviewThumbnail(NFMWorld.Graphics.ICommandBuffer cb)
    {
        if (_previewQueue.Count == 0)
            return;
        var (name, rad) = _previewQueue.Dequeue();

        if (_partPreviews.ContainsKey(name))
            return;

        NFMWorld.Graphics.IRenderTarget? target = null;

        try
        {
            target = CarThumbnails.RenderModel(
                cb,
                rad,
                (int)(2 * PartPreviewWidth),
                (int)(2 * PartPreviewHeight),
                new Vector3(0.7f, -0.65f, 0.85f),
                supersampling: 1
            );

            if (TheGraphics.G.WrapTexture(target.ColorTexture) is not { } image)
                return;

            _partPreviews[name] = (target, image);
            target = null;
            if (_partPreviewSignals.TryGetValue(name, out var ready))
                ready.Value = true;
        }
        catch (Exception ex)
        {
            Logging.Warning($"Could not render stage part thumbnail '{name}': {ex.Message}");
        }
        finally
        {
            target?.Dispose();
        }
    }

    private void QueuePartPreview(string name, Rad3d rad)
    {
        if (_partPreviews.ContainsKey(name) || !_previewQueued.Add(name))
            return;

        _previewQueue.Enqueue((name, rad));
    }

    /// <summary>
    /// Constructs a pick ray from screen coordinates, handling both perspective and orthographic cameras.
    /// For perspective, the ray originates at the camera position and goes through the near plane.
    /// For orthographic, the ray originates on the near plane at the mouse position and goes
    /// in the camera's forward direction (all rays are parallel).
    /// </summary>
    private (Vector3 Origin, Vector3 Direction) GetPickRay(int screenX, int screenY)
    {
        // The viewport is always the whole window (the old GraphicsDevice.Viewport was read for
        // these dimensions only; screenX/screenY arrive in window pixels).
        float ndcX = (2.0f * screenX) / GameSparker.Game.Window.Width - 1.0f;
        float ndcY = 1.0f - (2.0f * screenY) / GameSparker.Game.Window.Height;

        var projMatrix = activeCamera.ProjectionMatrix;
        Matrix.Invert(projMatrix, out var invProj);
        var viewMatrix = activeCamera.ViewMatrix;
        Matrix.Invert(viewMatrix, out var invView);

        if (activeCamera is OrthoCamera)
        {
            // Orthographic: all rays are parallel in the camera's forward direction.
            // The origin varies per pixel — unproject the NDC point on the near plane.
            var nearView = Vector4.Transform(new Vector4(ndcX, ndcY, 0f, 1f), invProj);
            var nearWorld = Vector4.Transform(new Vector4(nearView.X, nearView.Y, nearView.Z, 1f), invView);
            var origin = new Vector3(nearWorld.X, nearWorld.Y, nearWorld.Z);
            var forward = Vector3.Normalize(activeCamera.LookAt - activeCamera.Position);

            return (origin, forward);
        }
        else
        {
            // Perspective: ray from camera position through the near plane point.
            var rayClip = new Vector4(ndcX, ndcY, -1f, 1f);
            var rayEye = Vector4.Transform(rayClip, invProj);
            rayEye.Z = -1.0f;
            rayEye.W = 0.0f;
            var rayWorld4 = Vector4.Transform(rayEye, invView);
            var direction = Vector3.Normalize(new Vector3(rayWorld4.X, rayWorld4.Y, rayWorld4.Z));

            return (activeCamera.Position, direction);
        }
    }

    private void UpdatePlacementPosition(int x, int y)
    {
        var (origin, direction) = GetPickRay(x, y);
        var ray = new PlacementRay(origin, direction);

        if (ActiveTab?.Stage?.StageLoader is { OceanOnly: false, Terrain.Count: > 0 } land)
        {
            if (land.IslandCount == 0)
                ray.HitTerrain(land.Terrain, TerrainBounds(ActiveTab));
            else
                for (int i = 0; i < land.IslandCount; i++)
                    ray.HitTerrain(land.Terrain, land.IslandAt(i));
        }

        var placingPart = _pendingPlacementPartIndex >= 0 && _pendingPlacementPartIndex < _availableParts.Count;

        if (_snapEnabled && placingPart && ActiveTab is { } tab)
        {
            foreach (var piece in tab.ScenePieces)
                if (PieceGizmo.SupportsTransform(piece.PiecePlacement))
                    ray.Hit(piece.Rad, (Vector3)piece.Position, piece.Obj.LocalTransform);

            var yaw = Matrix.CreateRotationY(-_pendingPlacementYaw * MathF.PI / 180f);
            var pending = _availableParts[_pendingPlacementPartIndex];
            foreach (var piece in tab.ScenePieces)
                if (PieceGizmo.SupportsTransform(piece.PiecePlacement)
                    && (piece.Rad.Atp.Length > 0 || piece.Rad.AtLines is { Count: > 0 }))
                    ray.Attach(piece.Rad, (Vector3)piece.Position, piece.Obj.LocalTransform, pending, yaw);
        }

        _hasValidPlacementPos = ray.Resolve(
            _gridSnapEnabled ? _gridSnapSize : 0,
            placingPart ? _pendingPlacementYOff : 0,
            out var position
        );
        if (_hasValidPlacementPos)
            _pendingPlacementPos = f64Vector3.FromDouble(position.X, position.Y, position.Z);
    }

    private int PerformRayPicking(int screenX, int screenY)
    {
        var (origin, direction) = GetPickRay(screenX, screenY);
        var ray = new PlacementRay(origin, direction);
        int closestPieceId = -1;
        foreach (var piece in ActiveTab.ScenePieces)
            if (ray.Hit(piece.Rad, (Vector3)piece.Position, piece.Obj.LocalTransform))
                closestPieceId = piece.Id;

        return closestPieceId;
    }

    private int PerformWallRayPicking(int screenX, int screenY)
    {
        if (ActiveTab == null || ActiveTab.StageWalls.Count == 0)
            return -1;

        var (rayOrigin, rayDirection) = GetPickRay(screenX, screenY);
        float closestDistance = float.MaxValue;
        int closestWallId = -1;

        foreach (var wall in ActiveTab.StageWalls)
        {
            int n = wall.Count;
            int o = wall.Position;
            int p = wall.Offset;

            for (int q = 0; q < n; q++)
            {
                var center = wall.Direction switch
                {
                    WallDirection.Right => new Vector3(o, World.Ground, q * WALL_SEGMENT_SPACING + p),
                    WallDirection.Left => new Vector3(o, World.Ground, q * WALL_SEGMENT_SPACING + p),
                    WallDirection.Top => new Vector3(q * WALL_SEGMENT_SPACING + p, World.Ground, o),
                    WallDirection.Bottom => new Vector3(q * WALL_SEGMENT_SPACING + p, World.Ground, o),
                    _ => Vector3.Zero
                };

                // Top/bottom walls run along X; left/right walls run along Z.
                var halfExtents = wall.Direction is WallDirection.Top or WallDirection.Bottom
                    ? new Vector3(WALL_SEGMENT_HALF_LENGTH, WALL_SEGMENT_HALF_HEIGHT, WALL_SEGMENT_HALF_WIDTH)
                    : new Vector3(WALL_SEGMENT_HALF_WIDTH, WALL_SEGMENT_HALF_HEIGHT, WALL_SEGMENT_HALF_LENGTH);

                var boxMin = center - halfExtents;
                var boxMax = center + halfExtents;

                if (RayIntersectsBox(rayOrigin, rayDirection, boxMin, boxMax, out float dist) && dist < closestDistance)
                {
                    closestDistance = dist;
                    closestWallId = wall.Id;
                }
            }
        }

        return closestWallId;
    }

    private int PerformDeathZonePicking(int screenX, int screenY)
    {
        if (ActiveTab == null || ActiveTab.DeathZones.Count == 0)
            return -1;

        var (rayOrigin, rayDirection) = GetPickRay(screenX, screenY);
        float closestDistance = float.MaxValue;
        int closestZoneId = -1;

        foreach (var zone in ActiveTab.DeathZones)
        {
            if (zone.Radius <= 0 || Math.Abs(rayDirection.Y) < 0.0001f)
                continue;

            float t = (zone.Y - rayOrigin.Y) / rayDirection.Y;

            if (t <= 0 || t >= closestDistance)
                continue;

            var hit = rayOrigin + rayDirection * t;
            var dx = hit.X - zone.X;
            var dz = hit.Z - zone.Z;

            if (dx * dx + dz * dz > zone.Radius * zone.Radius)
                continue;

            closestDistance = t;
            closestZoneId = zone.Id;
        }

        return closestZoneId;
    }

    private void PlaceSpecialEntity(SpecialPlacementKind kind, f64Vector3 position)
    {
        if (ActiveTab is not { } tab || tab.Stage is null)
            return;

        if (kind == SpecialPlacementKind.DeathZone)
        {
            PushUndoSnapshot();
            var zone = new EditorDeathZone
            {
                Id = tab.GetNextDeathZoneId(),
                X = (int)position.X,
                Y = (int)position.Y,
                Z = (int)position.Z
            };
            tab.DeathZones.Add(zone);
            tab.ActiveDeathZoneId = zone.Id;
            tab.ActivePieceId = -1;
            tab.SelectedWallId = -1;
            tab.SelectedPieceIds.Clear();
            SyncTriggers();

            return;
        }

        if (kind is SpecialPlacementKind.CampSpot or SpecialPlacementKind.CampArea)
        {
            PlaceCampSpot(tab, kind, (int)position.X, (int)position.Z);

            return;
        }

        if (kind != SpecialPlacementKind.Pile)
            return;

        PushUndoSnapshot();
        var seed = _pendingPileSeed;
        var mesh = StagePileBuilder.Build(seed, 4, 4, World.GroundColor, World.GroundPolysColor);
        var placement = new PiecePlacement(
            PiecePlacementType.Pile,
            mesh,
            position,
            f64Euler.Identity,
            PileSeed: seed,
            PileWidth: 4,
            PileHeight: 4
        );
        var obj = new StageObject(mesh, position, f64Euler.Identity, placement);
        var instance = new StagePieceInstance(obj, tab.GetNextPieceId());

        tab.ScenePieces.Add(instance);
        tab.Stage.Pieces[tab.Stage.StagePartCount] = obj;
        tab.ActivePieceId = instance.Id;
        tab.SelectedPieceIds.Clear();
        tab.SelectedPieceIds.Add(instance.Id);
        tab.SelectedWallId = -1;
        tab.ActiveDeathZoneId = -1;
        tab.HasUnsavedChanges = true;
        if (_randomizePileSeed)
            UpdateSpecialPlacementPreview();
        RebuildClientRenderer();
        Touch();
    }

    private void RenderSelectedWallHighlight(NFMWorld.Graphics.ICommandBuffer cb, StageEditorTab tab)
    {
        if (tab.SelectedWallId < 0)
            return;

        var wall = tab.StageWalls.GetValueOrDefault(tab.SelectedWallId);

        if (wall == null)
            return;

        var boxes = new List<(Vector3 Min, Vector3 Max)>();
        var color = new Color(0.35f, 0.9f, 1f, 1f);

        int n = wall.Count;
        int o = wall.Position;
        int p = wall.Offset;

        for (int q = 0; q < n; q++)
        {
            var center = wall.Direction switch
            {
                WallDirection.Right => new Vector3(o, World.Ground, q * WALL_SEGMENT_SPACING + p),
                WallDirection.Left => new Vector3(o, World.Ground, q * WALL_SEGMENT_SPACING + p),
                WallDirection.Top => new Vector3(q * WALL_SEGMENT_SPACING + p, World.Ground, o),
                WallDirection.Bottom => new Vector3(q * WALL_SEGMENT_SPACING + p, World.Ground, o),
                _ => Vector3.Zero
            };

            var halfExtents = wall.Direction is WallDirection.Top or WallDirection.Bottom
                ? new Vector3(WALL_SEGMENT_HALF_LENGTH, WALL_SEGMENT_HALF_HEIGHT, WALL_SEGMENT_HALF_WIDTH)
                : new Vector3(WALL_SEGMENT_HALF_WIDTH, WALL_SEGMENT_HALF_HEIGHT, WALL_SEGMENT_HALF_LENGTH);

            boxes.Add((center - halfExtents, center + halfExtents));
        }

        if (boxes.Count == 0)
            return;

        // Was a raw BasicEffect + DrawUserPrimitives with DepthStencilState.None; Debug draws the
        // same wire boxes as thick lines through the shared debug line pipeline (depth off).
        Debug.RenderWireBoxes(cb, GameSparker.GraphicsDevice, CollectionsMarshal.AsSpan(boxes), color, activeCamera);
    }

    private bool RayIntersectsBox(Vector3 rayOrigin, Vector3 rayDirection, Vector3 boxMin, Vector3 boxMax, out float distance)
    {
        // Slab method for ray-AABB intersection
        distance = 0;
        float tmin = float.MinValue;
        float tmax = float.MaxValue;

        // Check X slab

        if (Math.Abs(rayDirection.X) > 0.0001f)
        {
            float tx1 = (boxMin.X - rayOrigin.X) / rayDirection.X;
            float tx2 = (boxMax.X - rayOrigin.X) / rayDirection.X;
            tmin = Math.Max(tmin, Math.Min(tx1, tx2));
            tmax = Math.Min(tmax, Math.Max(tx1, tx2));
        }
        else if (rayOrigin.X < boxMin.X || rayOrigin.X > boxMax.X)
        {
            return false;
        }

        // Check Y slab

        if (Math.Abs(rayDirection.Y) > 0.0001f)
        {
            float ty1 = (boxMin.Y - rayOrigin.Y) / rayDirection.Y;
            float ty2 = (boxMax.Y - rayOrigin.Y) / rayDirection.Y;
            tmin = Math.Max(tmin, Math.Min(ty1, ty2));
            tmax = Math.Min(tmax, Math.Max(ty1, ty2));
        }
        else if (rayOrigin.Y < boxMin.Y || rayOrigin.Y > boxMax.Y)
        {
            return false;
        }

        // Check Z slab

        if (Math.Abs(rayDirection.Z) > 0.0001f)
        {
            float tz1 = (boxMin.Z - rayOrigin.Z) / rayDirection.Z;
            float tz2 = (boxMax.Z - rayOrigin.Z) / rayDirection.Z;
            tmin = Math.Max(tmin, Math.Min(tz1, tz2));
            tmax = Math.Min(tmax, Math.Max(tz1, tz2));
        }
        else if (rayOrigin.Z < boxMin.Z || rayOrigin.Z > boxMax.Z)
        {
            return false;
        }

        if (tmax >= tmin && tmax >= 0)
        {
            distance = Math.Max(tmin, 0); // Return entry point distance

            return true;
        }

        return false;
    }
}
