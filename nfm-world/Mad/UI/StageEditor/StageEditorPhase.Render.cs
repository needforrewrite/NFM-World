using Maxine.Extensions;
using NFMWorldLibrary;
using NFMWorldLibrary.FixedMath;

namespace NFMWorld.UI;

public partial class StageEditorPhase
{
    private static f64Euler? PieceGizmoFrame(StageEditorTab tab)
    {
        if (tab.SelectedPieceIds.Count == 0)
            return null;
        var frame = f64Euler.Identity;

        foreach (var id in tab.SelectedPieceIds)
        {
            if (tab.ScenePieces.GetValueOrDefault(id) is not { } piece || !PieceGizmo.SupportsTransform(piece.PiecePlacement))
                return null;
            if (tab.SelectedPieceIds.Count == 1)
                frame = piece.Rotation;
        }

        return frame;
    }

    public override void Render(NFMWorld.Graphics.ICommandBuffer cb, float alpha)
    {
        if (!_isOpen || ActiveTab?.Stage is null)
            return;
        if (_bottomTab == BottomTab.Parts && !DeferPreviewThumbnails())
            ProcessOnePreviewThumbnail(cb);

        // Pending top-down export (requested from the export dialog, see _exportRequested).

        if (_exportRequested)
        {
            _exportRequested = false;
            ExportTopDownImage(cb);
        }

        // Clear with appropriate background color based on view mode

        if (ActiveTab.ViewMode == StageEditorTab.ViewModeEnum.TopDown)
        {
            // Gray background for top-down view
            cb.Clear(NFMWorld.Graphics.ClearOptions.Color, new NFMWorld.Graphics.ColorRgba(128 / 255f, 128 / 255f, 128 / 255f));
        }
        else
        {
            // Sky blue background for 3D scene view
            cb.Clear(NFMWorld.Graphics.ClearOptions.Color, new NFMWorld.Graphics.ColorRgba(135 / 255f, 206 / 255f, 235 / 255f));
        }

        // Clip the 3D view to the UI viewport rect the panels computed, so scene geometry doesn't
        // bleed under/over the editor's panels. Every game pipeline has scissor testing enabled
        // (Effects.ScissorRasterizer), so setting the rect is all this needs; CullMode needs no
        // equivalent of the old RasterizerState override, since each pipeline already bakes its own.
        // When no valid rect is known, bind the full-window one - the invariant every place that
        // binds a target or viewport follows (see WorldGame.SetFullScreenScissor).

        if (_viewportMax.X > _viewportMin.X && _viewportMax.Y > _viewportMin.Y)
        {
            cb.SetScissorRect(
                new NFMWorld.Graphics.ScissorRect(
                    (int)_viewportMin.X,
                    (int)_viewportMin.Y,
                    (int)(_viewportMax.X - _viewportMin.X),
                    (int)(_viewportMax.Y - _viewportMin.Y)
                )
            );
        }
        else
        {
            GameSparker.Game.SetFullScreenScissor(cb);
        }

        // Render the 3D scene

        if (ActiveTab?.Scene != null && ActiveTab?.Stage != null && ActiveTab?.StageRenderer != null)
        {
            if (ActiveTab.ViewMode == StageEditorTab.ViewModeEnum.TopDown)
            {
                var oldGround = ActiveTab?.StageRenderer.ground;
                var oldSky = ActiveTab?.StageRenderer.sky;
                var oldPolys = ActiveTab?.StageRenderer.polys;
                var oldClouds = ActiveTab?.StageRenderer.clouds;
                var oldMountains = ActiveTab?.StageRenderer.mountains;
                var oldFadeFrom = World.FadeFrom;
                float requestedFade = ActiveTab.TopDownHeight * 24f;
                int topDownFadeFrom = requestedFade >= int.MaxValue
                    ? int.MaxValue
                    : Math.Max(10_000, (int)MathF.Ceiling(requestedFade));

                // Temporarily remove environment elements and suppress fog
                if (!TerrainEditing && oldGround?.Sculpted != true && ActiveTab.Stage.StageLoader.WaterY == null)
                    ActiveTab?.StageRenderer.ground = null!;
                ActiveTab?.StageRenderer.sky = null!;
                if (!TerrainEditing && oldGround?.Sculpted != true)
                    ActiveTab?.StageRenderer.polys = null;
                ActiveTab?.StageRenderer.clouds = null;
                ActiveTab?.StageRenderer.mountains = null;
                World.FadeFrom = Math.Max(oldFadeFrom, topDownFadeFrom);

                // Render with lighting preserved
                ActiveTab?.Scene.Render(cb, alpha, false);

                // Restore environment elements
                ActiveTab?.StageRenderer.ground = oldGround;
                ActiveTab?.StageRenderer.sky = oldSky;
                ActiveTab?.StageRenderer.polys = oldPolys;
                ActiveTab?.StageRenderer.clouds = oldClouds;
                ActiveTab?.StageRenderer.mountains = oldMountains;
                World.FadeFrom = oldFadeFrom;
            }
            else
            {
                // Normal 3D view with lighting and ground
                ActiveTab?.Scene.Render(cb, alpha, false);
            }

            if (_bottomTab == BottomTab.Ground && ActiveTab is { Stage.StageLoader.FlatIsland: true } islandTab)
                RenderIslandOutline(cb, islandTab);
            if (TerrainEditing)
                RenderTerrainBrush(cb);
            if (_routeOrder is { } route)
                RenderRouteOrder(cb, ActiveTab!, route);
            else if (_showAiPaths)
                RenderAiPaths(cb, ActiveTab!);
            if (_bottomTab == BottomTab.Parts && ActiveTab is { } mirrorTab && (mirrorTab.MirrorX || mirrorTab.MirrorZ))
                RenderMirrorLines(cb, mirrorTab);
            if (ActiveTab is { } drownTab)
                RenderDrownDepthBoundary(cb, drownTab);

            if (SelectedPiece() is { PiecePlacement.HasTrigger: true } triggerPiece)
                RenderTriggerBounds(cb, triggerPiece.PiecePlacement);

            if (_bottomTab == BottomTab.StartingGrid && ActiveTab is { } startingGridTab)
                RenderStartingGrid(cb, startingGridTab);
        }

        // Render wall meshes separately (editor-only visualization) - BEFORE restoring scissor state
        if (ActiveTab != null)
            // Wall meshes are now part of the Scene (added in RecreateScene), no separate render needed

            // Highlights, gizmo and the placement ghost are drawn outside the viewport rect on purpose -
            // matching the pre-migration order, which restored the scissor before them.
            GameSparker.Game.SetFullScreenScissor(cb);

        // Render selection highlight for all selected pieces, gizmo on primary
        RenderSelectionHighlights(cb, ActiveTab);
        RenderSelectedWallHighlight(cb, ActiveTab);

        RenderCampSpots(cb, ActiveTab);

        if (SelectedDeathZone() is { } selectedZone)
            RenderCylinderOutline(
                cb,
                new Vector3(selectedZone.X, selectedZone.Y, selectedZone.Z),
                selectedZone.Radius,
                selectedZone.Height,
                new Color(0.35f, 0.9f, 1f, 1f)
            );

        if (_preferences.ShowGizmo && !TerrainEditing && (ActiveTab.ActivePieceId >= 0 || SelectedTriggerPosition() is not null))
        {
            var selectedPiece = ActiveTab.ActivePieceId >= 0
                ? ActiveTab.ScenePieces.GetValueOrDefault(ActiveTab.ActivePieceId)
                : null;

            if (selectedPiece?.Obj != null || SelectedTriggerPosition() is not null)
                Debug.RenderGizmo(
                    cb,
                    GameSparker.GraphicsDevice,
                    (Vector3)ComputeSelectionCentroid(),
                    activeCamera,
                    ref _gizmoHovered,
                    ref _gizmoDragging,
                    new Vector2(_mouseX, _mouseY),
                    selectedPiece is null ? null : PieceGizmoFrame(ActiveTab)
                );
        }
        else
            _gizmoHovered = GizmoAxis.None;

        // Render placement ghost if in placement mode and mouse is over viewport
        if (_hasValidPlacementPos)
        {
            if (IsPlacingPieces)
                RenderPlacementPreview(cb);
            else if (_pendingSpecialPlacement != SpecialPlacementKind.None)
                RenderSpecialPlacementPreview(cb);
        }

        // Clear the depth buffer so the UI always draws on top of the 3D scene.
        // Without this, geometry close to the camera writes near-zero depth values and
        // UI pixels (rendered later with DepthRead) fail the depth test at those positions.
        cb.Clear(NFMWorld.Graphics.ClearOptions.Depth, default);
    }

    private readonly PositionColorVertex[] _drownBoundaryVertices = new PositionColorVertex[2048];

    private static bool TryDrowningBoundaryBounds(StageEditorTab tab, out Vector4 bounds)
    {
        bounds = default;

        if (tab.Stage?.StageLoader is not { } land)
            return false;
        var union = default(Vector4);
        var hasBounds = false;

        void Include(Vector4 candidate)
        {
            if (candidate.Z <= candidate.X || candidate.W <= candidate.Y)
                return;

            if (!hasBounds)
            {
                union = candidate;
                hasBounds = true;

                return;
            }

            union = new(
                MathF.Min(union.X, candidate.X),
                MathF.Min(union.Y, candidate.Y),
                MathF.Max(union.Z, candidate.Z),
                MathF.Max(union.W, candidate.W)
            );
        }

        if (land.IslandCount > 0)
            for (var i = 0; i < land.IslandCount; i++)
                Include(land.IslandAt(i));

        Include(TerrainBounds(tab));

        var (sx, ncx, sz, ncz) = PolysBounds(tab);

        if (ncx > 0 && ncz > 0)
            Include(new(sx, sz, sx + ncx, sz + ncz));

        if (!hasBounds)
            union = new(-5000, -5000, 5000, 5000);

        var width = union.Z - union.X;
        var depth = union.W - union.Y;
        var margin = Math.Clamp(MathF.Max(width, depth) * 0.15f, 1000f, 10000f);

        bounds = new(
            union.X - margin,
            union.Y - margin,
            union.Z + margin,
            union.W + margin
        );

        return true;
    }

    private void RenderDrownDepthBoundary(NFMWorld.Graphics.ICommandBuffer cb, StageEditorTab tab)
    {
        if (tab.Stage?.StageLoader is not { } land
            || land.WaterY is not { } water
            || land.DrownDepth is not > 0)
            return;
        if (!TryDrowningBoundaryBounds(tab, out var bounds))
            return;

        var drowningY = (float)land.DrowningYFor(water);
        var width = bounds.Z - bounds.X;
        var depth = bounds.W - bounds.Y;
        var step = MathF.Max(250f, MathF.Max(width, depth) / 20f);
        var divisionsX = Math.Clamp((int)MathF.Ceiling(width / step), 1, 20);
        var divisionsZ = Math.Clamp((int)MathF.Ceiling(depth / step), 1, 20);
        var borderColor = new Color(1f, 0.2f, 0.15f, 1f);
        var gridColor = new Color(1f, 0.55f, 0.45f, 1f);
        var vertices = _drownBoundaryVertices;
        var count = 0;

        void Add(Vector3 a, Vector3 b, Color color)
        {
            if (count + 2 > vertices.Length)
                return;
            vertices[count++] = new PositionColorVertex(a, color);
            vertices[count++] = new PositionColorVertex(b, color);
        }

        bool Submerged(float x, float z) => land.TerrainSurfaceY(x, z) >= drowningY;

        for (var i = 0; i <= divisionsZ; i++)
        {
            var z = bounds.Y + depth * i / divisionsZ;

            for (var j = 0; j < divisionsX; j++)
            {
                var x0 = bounds.X + width * j / divisionsX;
                var x1 = bounds.X + width * (j + 1) / divisionsX;

                if (Submerged((x0 + x1) * 0.5f, z))
                    Add(new(x0, drowningY, z), new(x1, drowningY, z), gridColor);
            }
        }

        for (var i = 0; i <= divisionsX; i++)
        {
            var x = bounds.X + width * i / divisionsX;

            for (var j = 0; j < divisionsZ; j++)
            {
                var z0 = bounds.Y + depth * j / divisionsZ;
                var z1 = bounds.Y + depth * (j + 1) / divisionsZ;

                if (Submerged(x, (z0 + z1) * 0.5f))
                    Add(new(x, drowningY, z0), new(x, drowningY, z1), gridColor);
            }
        }

        var xMin = bounds.X;
        var xMax = bounds.Z;
        var zMin = bounds.Y;
        var zMax = bounds.W;
        Add(new(xMin, drowningY, zMin), new(xMax, drowningY, zMin), borderColor);
        Add(new(xMax, drowningY, zMin), new(xMax, drowningY, zMax), borderColor);
        Add(new(xMax, drowningY, zMax), new(xMin, drowningY, zMax), borderColor);
        Add(new(xMin, drowningY, zMax), new(xMin, drowningY, zMin), borderColor);

        Debug.DrawLines(
            cb,
            GameSparker.GraphicsDevice,
            vertices.AsSpan(0, count),
            Matrix.Identity,
            activeCamera.ViewMatrix,
            activeCamera.ProjectionMatrix
        );
    }

    private void RenderSpecialPlacementPreview(NFMWorld.Graphics.ICommandBuffer cb)
    {
        var floor = new Vector3((float)_pendingPlacementPos.X, (float)_pendingPlacementPos.Y, (float)_pendingPlacementPos.Z);

        if (_pendingSpecialPlacement == SpecialPlacementKind.Pile && _pendingSpecialPreview is { } rad)
        {
            Debug.RenderGhost(
                cb,
                GameSparker.GraphicsDevice,
                rad,
                Matrix.CreateTranslation(floor),
                new Color(0.3f, 0.8f, 1f, 0.35f),
                new Color(0.1f, 0.9f, 1f, 1f),
                activeCamera
            );

            return;
        }

        if (_pendingSpecialPlacement == SpecialPlacementKind.DeathZone)
            RenderCylinderOutline(cb, floor, 600f, 600f, new Color(0.1f, 0.9f, 1f, 1f));
        else if (_pendingSpecialPlacement == SpecialPlacementKind.CampSpot)
            RenderCylinderOutline(cb, floor, CampMarkerRadius, CampMarkerHeight, CampColor);
        else if (_pendingSpecialPlacement == SpecialPlacementKind.CampArea && ActiveTab?.ActiveCampSpot is { Spot: var camp })
            RenderCampArea(cb, camp with { AreaX = (int)floor.X, AreaZ = (int)floor.Z }, CampSelectedColor);
    }

    private void RenderCylinderOutline(
        NFMWorld.Graphics.ICommandBuffer cb,
        Vector3 floor,
        float radius,
        float height,
        Color color
    )
    {
        const int segments = 32;
        var vertices = new List<PositionColorVertex>(segments * 6 + 8 * 2);
        var bottom = floor.Y;
        var top = floor.Y - height;

        for (var i = 0; i < segments; i++)
        {
            var a0 = i * MathF.Tau / segments;
            var a1 = (i + 1) * MathF.Tau / segments;
            var b0 = new Vector3(floor.X + MathF.Cos(a0) * radius, bottom, floor.Z + MathF.Sin(a0) * radius);
            var b1 = new Vector3(floor.X + MathF.Cos(a1) * radius, bottom, floor.Z + MathF.Sin(a1) * radius);
            var t0 = new Vector3(b0.X, top, b0.Z);
            var t1 = new Vector3(b1.X, top, b1.Z);

            vertices.Add(new PositionColorVertex(b0, color));
            vertices.Add(new PositionColorVertex(b1, color));
            vertices.Add(new PositionColorVertex(t0, color));
            vertices.Add(new PositionColorVertex(t1, color));

            if (i % 4 == 0)
            {
                vertices.Add(new PositionColorVertex(b0, color));
                vertices.Add(new PositionColorVertex(t0, color));
            }
        }

        Debug.DrawLines(
            cb,
            GameSparker.GraphicsDevice,
            vertices.ToArray(),
            Matrix.Identity,
            activeCamera.ViewMatrix,
            activeCamera.ProjectionMatrix
        );
    }
}
