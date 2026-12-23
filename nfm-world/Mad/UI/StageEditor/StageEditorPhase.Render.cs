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
        if (_bottomTab == BottomTab.Parts)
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
            if (_showAiPaths)
                RenderAiPaths(cb, ActiveTab!);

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

        if (!TerrainEditing && (ActiveTab.ActivePieceId >= 0 || SelectedTriggerPosition() is not null))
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
            if (_pendingPlacementPartIndex >= 0)
                RenderPlacementPreview(cb);
            else if (_pendingSpecialPlacement != SpecialPlacementKind.None)
                RenderSpecialPlacementPreview(cb);
        }

        // Clear the depth buffer so the UI always draws on top of the 3D scene.
        // Without this, geometry close to the camera writes near-zero depth values and
        // UI pixels (rendered later with DepthRead) fail the depth test at those positions.
        cb.Clear(NFMWorld.Graphics.ClearOptions.Depth, default, 1f, 0);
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
