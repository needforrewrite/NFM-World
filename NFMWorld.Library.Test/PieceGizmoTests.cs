using System.Numerics;
using FixedMathSharp;
using NFMWorldLibrary;
using NFMWorldLibrary.FixedMath;
using NFMWorldLibrary.Rad;
using NFMWorldLibrary.Util;

namespace NFMWorld.Library.Test;

[TestClass]
public class PieceGizmoTests
{
    private static readonly PiecePlacement Start = new(
        PiecePlacementType.CollisionObject,
        RadParser.ParseRad("", "road"),
        new Vector3d(20, 30, 40),
        new f64Euler(f64AngleSingle.FromDegrees(45), f64AngleSingle.FromDegrees(20), f64AngleSingle.FromDegrees(-10))
    );

    [TestMethod]
    [DataRow(GizmoAxis.X)]
    [DataRow(GizmoAxis.Y)]
    [DataRow(GizmoAxis.Z)]
    [DataRow(GizmoAxis.Scale)]
    public void InspectorRejectsOverflowingPaste(GizmoAxis axis)
    {
        Assert.IsFalse(PieceGizmo.TryEditField(Start, Start, Start.Position, axis, 5794646016f, out var result));
        Assert.AreEqual(Start, result);
        Assert.IsTrue(PieceGizmo.TryEditField(Start, Start, Start.Position, axis, 2, out result));
        Assert.AreNotEqual(Start, result);
    }

    [TestMethod]
    [DataRow(GizmoAxis.RotX)]
    [DataRow(GizmoAxis.RotY)]
    [DataRow(GizmoAxis.RotZ)]
    public void RingMatchesSinglePieceRotation(GizmoAxis axis)
    {
        var rotated = PieceGizmo.Rotate(Start, Start.Position, axis, 90, false);
        Assert.AreEqual(Start.Position, rotated.Position);
        var frame = PieceGizmo.RingFrame(axis, Start.Rotation);
        var before = PieceGizmo.RingPoint(axis, frame, 0);
        var after = PieceGizmo.RingPoint(axis, frame, MathF.PI / 2);
        var local = Vector3.TransformNormal(before, Matrix4x4.Transpose(Matrix4x4.CreateFromEuler((Euler)Start.Rotation)));
        var actual = Vector3.TransformNormal(local, Matrix4x4.CreateFromEuler((Euler)rotated.Rotation));
        Assert.IsTrue(Vector3.Distance(after, actual) < 0.0001f);
    }

    [TestMethod]
    [DataRow(GizmoAxis.RotX)]
    [DataRow(GizmoAxis.RotY)]
    [DataRow(GizmoAxis.RotZ)]
    public void GroupRotationKeepsGeometryRigid(GizmoAxis axis)
    {
        var pivot = new Vector3d(10, 10, 10);
        var rotated = PieceGizmo.Rotate(Start, pivot, axis, 90, true);
        var delta = axis switch
        {
            GizmoAxis.RotX => Matrix4x4.CreateRotationX(MathF.PI / 2),
            GizmoAxis.RotZ => Matrix4x4.CreateRotationZ(MathF.PI / 2),
            _ => Matrix4x4.CreateRotationY(-MathF.PI / 2)
        };
        var point = new Vector3(3, 5, 7);
        Vector3 World(PiecePlacement p) => (Vector3)(p.Position - pivot)
                                           + Vector3.TransformNormal(point, Matrix4x4.CreateFromEuler((Euler)p.Rotation));

        Assert.IsTrue(Vector3.Distance(Vector3.TransformNormal(World(Start), delta), World(rotated)) < 0.001f);
        Assert.AreEqual(Start, PieceGizmo.Rotate(Start, pivot, axis, 0, true));
    }

    [TestMethod]
    public void FlatRoadSnapsToElevatedEndOfScaledSlope()
    {
        var road = RadParser.ParseRad("", "road");
        road.Atp = [new Vector2(0, 2800), new Vector2(0, -2800)];
        var slope = new PiecePlacement(
            PiecePlacementType.CollisionObject,
            road,
            default,
            new f64Euler(f64AngleSingle.FromDegrees(90), f64AngleSingle.FromDegrees(30), default)
        ) { UniformScale = 2 };
        var flat = slope with
        {
            UniformScale = null, Position = new Vector3d(-6800, -2650, 80),
            Rotation = new f64Euler(f64AngleSingle.FromDegrees(90), default, default)
        };
        var points = new PieceGizmo.SnapPoints();
        points.Add(flat, true);
        points.Add(slope, false);
        Assert.IsNull(points.FindTranslation(default));
        var delta = points.FindTranslation(new Vector3d(-850, 0, 0));
        Assert.IsTrue(delta.HasValue);
        var center = flat.Position + delta.Value;
        Assert.AreEqual(-2800 - 5600 * Math.Cos(Math.PI / 6), (double)center.X, 0.01);
        Assert.AreEqual(-2800, (double)center.Y, 0.01);
        Assert.AreEqual(0, (double)center.Z, 0.01);
    }

    [TestMethod]
    public void SnapSkipsSelectedPiecesAndChoosesClosestInThreeDimensions()
    {
        var road = RadParser.ParseRad("", "road");
        road.Atp = [Vector2.Zero];
        var piece = Start with { Object = road, Position = default };
        var points = new PieceGizmo.SnapPoints();
        points.Add(piece, true);
        points.Add(piece with { Position = new Vector3d(1, 0, 0) }, true);
        points.Add(piece with { Position = new Vector3d(0, 600, 0) }, false);
        Assert.IsNull(points.FindTranslation(default));
        points.Add(piece with { Position = new Vector3d(0, 300, 0) }, false);
        points.Add(piece with { Position = new Vector3d(50, 20, 10) }, false);
        Assert.AreEqual(new Vector3d(49, 20, 10), points.FindTranslation(default)!.Value);
    }

    [TestMethod]
    [DataRow(GizmoAxis.X, 120f, 100, 0, 0)]
    [DataRow(GizmoAxis.Y, -320f, 0, -100, 0)]
    [DataRow(GizmoAxis.Z, 140f, 0, 0, 100)]
    public void InspectorCoordinatesTranslateTheSelection(GizmoAxis axis, float value, int x, int y, int z)
    {
        var other = Start with { Position = new Vector3d(300, -400, 800) };
        var delta = new Vector3d(x, y, z);

        foreach (var piece in new[] { Start, other })
        {
            var result = PieceGizmo.EditField(piece, Start, default, axis, value);
            Assert.AreEqual(piece.Position + delta, result.Position);
            Assert.AreEqual(piece.Rotation, result.Rotation);
        }
    }

    [TestMethod]
    public void InspectorYawTurnsStackAroundSharedCenter()
    {
        var primary = Start with { Rotation = new f64Euler(f64AngleSingle.FromDegrees(90), default, default) };
        var other = Start with { Position = new Vector3d(40, 10, 40) };
        var pivot = new Vector3d(30, 20, 40);
        var a = PieceGizmo.EditField(primary, primary, pivot, GizmoAxis.RotY, 180);
        var b = PieceGizmo.EditField(other, primary, pivot, GizmoAxis.RotY, 180);
        Assert.AreEqual(new Vector3d(30, 30, 30), a.Position);
        Assert.AreEqual(new Vector3d(30, 10, 50), b.Position);
        Assert.AreEqual(180, (int)a.Rotation.Yaw.Degrees);
        Assert.AreEqual(135, (int)b.Rotation.Yaw.Degrees);
        Assert.AreEqual(other, PieceGizmo.EditField(other, primary, pivot, GizmoAxis.RotY, 90));
    }

    [TestMethod]
    [DataRow(GizmoAxis.RotX)]
    [DataRow(GizmoAxis.RotZ)]
    public void InspectorTiltPreservesRelativePose(GizmoAxis axis)
    {
        var other = Start with { Position = new Vector3d(100, 60, 80), Rotation = f64Euler.Identity };
        var pivot = new Vector3d(60, 45, 60);
        var a = PieceGizmo.EditField(Start, Start, pivot, axis, 65);
        var b = PieceGizmo.EditField(other, Start, pivot, axis, 65);
        Assert.AreEqual(65, (int)PieceGizmo.Degrees(a.Rotation, axis));

        static Vector3 Relative(PiecePlacement first, PiecePlacement second)
        {
            var direction = Vector3.TransformNormal(Vector3.UnitX, Matrix4x4.CreateFromEuler((Euler)second.Rotation));

            return Vector3.TransformNormal(
                (Vector3)(second.Position - first.Position) + direction,
                Matrix4x4.Transpose(Matrix4x4.CreateFromEuler((Euler)first.Rotation))
            );
        }

        Assert.IsTrue(Vector3.Distance(Relative(Start, other), Relative(a, b)) < 0.001f);
    }

    [TestMethod]
    public void InspectorScaleKeepsRelativeSizes()
    {
        var primary = Start with { UniformScale = 2 };
        var other = Start with { Position = new Vector3d(40, 30, 40), UniformScale = 3 };
        var result = PieceGizmo.EditField(other, primary, new Vector3d(30, 30, 40), GizmoAxis.Scale, 1);
        Assert.AreEqual(1.5f, result.Scale);
        Assert.AreEqual(new Vector3d(35, 30, 40), result.Position);
    }

    [TestMethod]
    public void ScaleUsesOriginalSpacingAndScale()
    {
        var start = Start with { UniformScale = 1.5f, LegacyModel = true };
        var pivot = new Vector3d(10, 10, 10);
        var scaled = PieceGizmo.Scale(start, pivot, 2);
        Assert.AreEqual(new Vector3d(30, 50, 70), scaled.Position);
        Assert.AreEqual(3f, scaled.Scale);
        Assert.IsFalse(scaled.LegacyModel);
        Assert.AreEqual(start, PieceGizmo.Scale(start, pivot, 1));
        Assert.IsFalse(PieceGizmo.SupportsTransform(start with { Type = PiecePlacementType.CheckPoint }));
        Assert.IsFalse(PieceGizmo.SupportsTransform(start with { IsWall = true }));
    }
}
