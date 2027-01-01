using NFMWorld.Graphics;
using NFMWorldLibrary;
using NFMWorldLibrary.Backend;
using NFMWorldLibrary.FixedMath;
using NFMWorldLibrary.Rad;
using NFMWorldLibrary.Util;

namespace NFMWorld.UI;

public partial class StageEditorPhase
{
    private sealed record StartingGridDrag(
        StageEditorTab Tab,
        int Slot,
        bool WholeGrid,
        StartTransform[] Before,
        StartTransform[] Preview,
        GizmoAxis Axis,
        Vector3 Pivot,
        Vector2 Pointer,
        Vector3 PlaneHit,
        Vector2 AxisPixelsPerUnit
    );

    private StartingGridDrag? _startingGridDrag;
    private GizmoAxis _startingGridHovered;
    private Rad3d? _startingGridModel;
    private Vector3 _startingGridModelMin;
    private Vector3 _startingGridModelMax;
    private int _startingGridGroundAt;

    private Rad3d? GetStartingGridModel()
    {
        if (_startingGridModel is not null)
            return _startingGridModel;
        if (BackendGameSparker.GetCar("nfmm/2000tornados").Rad is not { } model)
            return null;

        var min = new Vector3(float.MaxValue);
        var max = new Vector3(float.MinValue);

        foreach (var poly in model.Polys)

        foreach (var point in poly.Points)
        {
            min = Vector3.Min(min, point);
            max = Vector3.Max(max, point);
        }

        _startingGridModelMin = min - new Vector3(12);
        _startingGridModelMax = max + new Vector3(12);
        _startingGridGroundAt = model.Wheels.FirstOrDefault().Ground;

        return _startingGridModel = model;
    }

    private Vector3 StartingGridOrigin(StartTransform start)
    {
        GetStartingGridModel();

        return (Vector3)start.Position - new Vector3(0, _startingGridGroundAt, 0);
    }

    private Matrix StartingGridModelMatrix(StartTransform start)
        => Matrix.CreateFromEuler((Euler)start.Rotation) * Matrix.CreateTranslation(StartingGridOrigin(start));

    private static bool HasStartingGridSelection(StageEditorTab tab, StartTransform[] grid)
    {
        var slot = tab.SelectedStartSlot.Value;

        return tab.MoveWholeStartingGrid || slot >= 0 && slot < grid.Length;
    }

    private Vector3 StartingGridPivot(StageEditorTab tab, StartTransform[] grid)
    {
        var slot = tab.SelectedStartSlot.Value;

        if (!tab.MoveWholeStartingGrid && slot >= 0 && slot < grid.Length)
            return StartingGridOrigin(grid[slot]);

        var center = Vector3.Zero;
        foreach (var start in grid)
            center += StartingGridOrigin(start);

        return center / grid.Length;
    }

    private void RenderStartingGrid(ICommandBuffer cb, StageEditorTab tab)
    {
        var grid = _startingGridDrag is { } drag && ReferenceEquals(tab, drag.Tab)
            ? drag.Preview
            : ReadStartingGrid(tab, GetStartingGridSize(tab));

        if (GetStartingGridModel() is { } model)
        {
            Span<Debug.GhostInstance> ghosts = stackalloc Debug.GhostInstance[grid.Length];

            for (var i = 0; i < grid.Length; i++)
            {
                var selected = tab.MoveWholeStartingGrid || tab.SelectedStartSlot.Value == i;
                ghosts[i] = new Debug.GhostInstance(
                    StartingGridModelMatrix(grid[i]),
                    selected ? new Color(0.35f, 0.9f, 1f, 0.5f) : new Color(0.25f, 0.54f, 0.92f, 0.3f),
                    selected ? new Color(0.55f, 0.95f, 1f, 1f) : new Color(0.38f, 0.62f, 0.9f, 1f)
                );
            }

            Debug.RenderGhosts(cb, _graphicsDevice, model, ghosts, activeCamera);
        }

        if (_preferences.ShowGizmo && HasStartingGridSelection(tab, grid))
        {
            var axis = _startingGridDrag?.Axis ?? GizmoAxis.None;
            Debug.RenderGizmo(
                cb,
                _graphicsDevice,
                StartingGridPivot(tab, grid),
                activeCamera,
                ref _startingGridHovered,
                ref axis,
                new Vector2(_mouseX, _mouseY)
            );
        }
    }

    private int PickStartingGridCar(StartTransform[] grid, int x, int y)
    {
        if (GetStartingGridModel() is null)
            return -1;

        var (origin, direction) = GetPickRay(x, y);
        var closestDistance = float.MaxValue;
        var slot = -1;

        for (var i = 0; i < grid.Length; i++)
        {
            if (!Matrix.Invert(StartingGridModelMatrix(grid[i]), out var inverse))
                continue;

            if (RayIntersectsBox(
                Vector3.Transform(origin, inverse),
                Vector3.TransformNormal(direction, inverse),
                _startingGridModelMin,
                _startingGridModelMax,
                out var distance
            )
                && distance < closestDistance)
            {
                closestDistance = distance;
                slot = i;
            }
        }

        return slot;
    }

    private void BeginStartingGridDrag(StageEditorTab tab, int x, int y)
    {
        CancelStartingGridDrag();
        var grid = ReadStartingGrid(tab, GetStartingGridSize(tab));
        var pointer = new Vector2(x, y);
        var axis = GizmoAxis.None;
        var pivot = Vector3.Zero;
        var axisPixelsPerUnit = Vector2.Zero;

        if (_preferences.ShowGizmo && HasStartingGridSelection(tab, grid))
        {
            pivot = StartingGridPivot(tab, grid);
            var metrics = Debug.ComputeGizmoMetrics(pivot, activeCamera);
            var dragging = GizmoAxis.None;
            Debug.UpdateGizmoHover(pivot, metrics, ref dragging, ref axis, activeCamera, pointer);

            if (axis is GizmoAxis.X or GizmoAxis.Y or GizmoAxis.Z)
            {
                var direction = axis == GizmoAxis.X ? Vector3.UnitX : axis == GizmoAxis.Y ? -Vector3.UnitY : Vector3.UnitZ;
                if (!Debug.WorldToScreen(pivot, out var screenStart, activeCamera)
                    || !Debug.WorldToScreen(pivot + direction * metrics.ArrowLength, out var screenEnd, activeCamera)
                    || Vector2.DistanceSquared(screenStart, screenEnd) <= 1f)
                    axis = GizmoAxis.None;
                else
                    axisPixelsPerUnit = (screenEnd - screenStart) / metrics.ArrowLength;
            }
        }

        var slot = tab.SelectedStartSlot.Value;
        var planeHit = Vector3.Zero;

        if (axis == GizmoAxis.None)
        {
            slot = PickStartingGridCar(grid, x, y);
            tab.SelectedStartSlot.Value = slot;

            if (slot < 0 || !TryStartingGridPlaneHit(x, y, StartingGridOrigin(grid[slot]).Y, out planeHit))
                return;
            pivot = StartingGridPivot(tab, grid);
        }

        _startingGridDrag = new StartingGridDrag(
            tab,
            slot,
            tab.MoveWholeStartingGrid,
            grid,
            (StartTransform[])grid.Clone(),
            axis,
            pivot,
            pointer,
            planeHit,
            axisPixelsPerUnit
        );
    }

    private bool TryStartingGridPlaneHit(int x, int y, float height, out Vector3 hit)
    {
        var (origin, direction) = GetPickRay(x, y);
        hit = default;

        if (MathF.Abs(direction.Y) < 0.0001f)
            return false;
        var distance = (height - origin.Y) / direction.Y;

        if (!(distance > 0 && distance <= activeCamera.Far))
            return false;
        hit = origin + direction * distance;

        return true;
    }

    private void UpdateStartingGridDrag(StartingGridDrag drag, int x, int y, bool shift)
    {
        var pointerDelta = new Vector2(x, y) - drag.Pointer;
        var delta = Vector3.Zero;
        var yaw = 0f;

        if (drag.Axis == GizmoAxis.None)
        {
            if (!TryStartingGridPlaneHit(x, y, drag.PlaneHit.Y, out var hit))
                return;
            delta = new Vector3(hit.X - drag.PlaneHit.X, 0, hit.Z - drag.PlaneHit.Z);
        }
        else if (drag.Axis == GizmoAxis.RotY)
        {
            yaw = pointerDelta.X * 0.5f;
            if (shift)
                yaw = MathF.Round(yaw / 15f) * 15f;
        }
        else
        {
            var units = Vector2.Dot(pointerDelta, drag.AxisPixelsPerUnit) / drag.AxisPixelsPerUnit.LengthSquared();
            delta = drag.Axis switch
            {
                GizmoAxis.X => new Vector3(units, 0, 0),
                GizmoAxis.Y => new Vector3(0, -units, 0),
                _ => new Vector3(0, 0, units)
            };
        }

        if (drag.Axis != GizmoAxis.RotY && shift != _gridSnapEnabled && _gridSnapSize > 0)
        {
            delta = new Vector3(
                SnapStartingGridDelta(drag.Pivot.X, delta.X),
                SnapStartingGridDelta(drag.Pivot.Y + _startingGridGroundAt, delta.Y),
                SnapStartingGridDelta(drag.Pivot.Z, delta.Z)
            );
        }

        var first = drag.WholeGrid ? 0 : drag.Slot;
        var end = drag.WholeGrid ? drag.Before.Length : first + 1;
        for (var i = first; i < end; i++)
            drag.Preview[i] = MoveStartingGridCar(drag.Before[i], drag.Pivot, delta, yaw);
    }

    private float SnapStartingGridDelta(float origin, float delta)
        => delta == 0 ? 0 : MathF.Round((origin + delta) / _gridSnapSize) * _gridSnapSize - origin;

    private static StartTransform MoveStartingGridCar(StartTransform start, Vector3 pivot, Vector3 delta, float yaw)
    {
        var rotation = start.Rotation;

        if (yaw != 0)
        {
            var radians = yaw * MathF.PI / 180f;
            var cos = MathF.Cos(radians);
            var sin = MathF.Sin(radians);
            var offset = (Vector3)start.Position - pivot;
            delta += new Vector3(
                offset.X * cos - offset.Z * sin - offset.X,
                0,
                offset.X * sin + offset.Z * cos - offset.Z
            );
            var nextYaw = (float)rotation.Yaw.Degrees + yaw;
            rotation.Yaw = f64AngleSingle.FromDegrees((fix64)(nextYaw % 360f));
        }

        return new StartTransform(start.Position + f64Vector3.FromDouble(delta.X, delta.Y, delta.Z), rotation);
    }

    private void CancelStartingGridDrag()
    {
        _startingGridDrag = null;
        _startingGridHovered = GizmoAxis.None;
    }

    private void CompleteStartingGridDrag(int x, int y, bool shift)
    {
        var drag = _startingGridDrag;
        CancelStartingGridDrag();

        if (drag is null || !ReferenceEquals(ActiveTab, drag.Tab) || _bottomTab != BottomTab.StartingGrid)
            return;

        UpdateStartingGridDrag(drag, x, y, shift);
        ApplyStartingGrid(drag.Tab, drag.Before, drag.Preview);
    }

    private void FrameStartingGrid(StageEditorTab tab)
    {
        CancelStartingGridDrag();
        var grid = ReadStartingGrid(tab, GetStartingGridSize(tab));

        if (grid.Length == 0)
            return;
        var center = Vector3.Zero;
        foreach (var start in grid)
            center += (Vector3)start.Position;
        center /= grid.Length;
        var radius = grid.Max(start => Vector3.Distance((Vector3)start.Position, center));
        FrameView(tab, center, 4f * radius + 1800f);
    }

    private void FrameView(StageEditorTab tab, Vector3 center, float distance)
    {
        // The panels leave the visible part of the view off the window's centre.
        SyncViewportBounds();
        var window = new Vector2(GameSparker.Game.Window.Width, GameSparker.Game.Window.Height);
        var offCentre = _viewportMax.Y > _viewportMin.Y ? window / 2 - (_viewportMin + _viewportMax) / 2 : Vector2.Zero;
        float UnitsPerPixel(float depth) => 2 * depth * MathF.Tan(perspectiveCamera.Fov * MathF.PI / 360f) / window.Y;

        if (tab.ViewMode == StageEditorTab.ViewModeEnum.TopDown)
        {
            tab.TopDownHeight = MathF.Max(500f, distance - center.Y);
            var shift = offCentre * UnitsPerPixel(tab.TopDownHeight + center.Y);
            tab.TopDownPanPosition = center + new Vector3(shift.X, 0, -shift.Y);
        }
        else
        {
            // Backing away while looking level or up would end below the ground.
            tab.CameraPitch = MathF.Max(tab.CameraPitch, 20f);
            var (sinYaw, cosYaw) = MathF.SinCos(tab.CameraYaw * MathF.PI / 180f);
            var (sinPitch, cosPitch) = MathF.SinCos(tab.CameraPitch * MathF.PI / 180f);
            var shift = offCentre * UnitsPerPixel(distance);
            tab.CameraPosition = center
                                 - new Vector3(cosPitch * sinYaw, sinPitch, cosPitch * cosYaw) * distance
                                 + new Vector3(cosYaw, 0, -sinYaw) * shift.X
                                 + new Vector3(-sinPitch * sinYaw, cosPitch, -sinPitch * cosYaw) * shift.Y;
        }

        UpdateCameraPosition();
        Touch();
    }
}
