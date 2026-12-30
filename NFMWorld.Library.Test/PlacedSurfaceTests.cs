using System.Numerics;
using FixedMathSharp;
using NFMWorldLibrary;
using NFMWorldLibrary.Backend;
using NFMWorldLibrary.Collision;
using NFMWorldLibrary.FixedMath;
using NFMWorldLibrary.Rad;

namespace NFMWorld.Library.Test;

[TestClass]
public class PlacedSurfaceTests
{
    private static BackendStage Road(int pitch, int roll, int yaw = 0, float scale = 1)
    {
        var rad = RadParser.ParseRad("", "road");
        rad.Boxes = [new(0, 0, new(100, 50, 500), new(0, -20, 0), SurfaceType.Road, 1, false, default)];
        var rotation = new f64Euler(
            f64AngleSingle.FromDegrees(yaw),
            f64AngleSingle.FromDegrees(pitch),
            f64AngleSingle.FromDegrees(roll)
        );
        var loader = new StageLoader { maxl = -2000, maxr = 2000, maxb = -2000, maxt = 2000 };
        loader.pieces.Add(
            new PiecePlacement(
                PiecePlacementType.CollisionObject,
                rad,
                default,
                rotation
            ) { UniformScale = scale }
        );

        return new BackendStage("transform", loader, throwOnError: true);
    }

    [TestMethod]
    [DataRow(15, 0, 0)]
    [DataRow(0, -30, 90)]
    [DataRow(25, 30, 45)]
    public void SlopedRoadProjectsWheelOntoRenderedPlane(int pitch, int roll, int yaw)
    {
        var stage = Road(pitch, roll, yaw, 2);
        var piece = (StageObject)stage.Pieces[0];
        var point = Vector3.Transform(new Vector3(80, -15, 400), piece.LocalTransform);
        var target = Vector3.Transform(new Vector3(80, -20, 400), piece.LocalTransform);
        var wheel = Vector3d.FromDouble(point.X, point.Y, point.Z);
        var shape = stage.RetrievePointCollidables(wheel.X, wheel.Z)[0];
        Assert.IsTrue(shape.TryGetValue(out ShapeRamp ramp));
        var hit = ramp.ResolveCollision(wheel);
        Assert.IsTrue(hit.HasValue);
        Assert.AreEqual(10, (double)hit.Value.zTmp, 0.1);
        Assert.AreEqual(target.X, (float)hit.Value.newPosition.X, 0.1f);
        Assert.AreEqual(target.Y, (float)hit.Value.newPosition.Y, 0.1f);
        Assert.AreEqual(target.Z, (float)hit.Value.newPosition.Z, 0.1f);
    }

    [TestMethod]
    [DataRow(90, 0, 0, 0, -1)]
    [DataRow(0, 90, 1, 0, 0)]
    [DataRow(180, 0, 0, 1, 0)]
    public void WallOrCeilingRejectsIncomingWheel(int pitch, int roll, int x, int y, int z)
    {
        var shape = Road(pitch, roll).RetrievePointCollidables(0, 0)[0];
        Assert.IsTrue(shape.TryGetValue(out ShapeWall wall));
        var normal = new Vector3d(x, y, z);
        var hit = wall.ResolveCollision(normal * 15, normal * -5);
        Assert.IsTrue(hit.HasValue);
        Assert.AreEqual(5, (double)Vector3d.Dot(hit.Value.positionDelta, normal), 0.01);
        Assert.IsNull(wall.ResolveCollision(normal * 15, normal * 5));
    }

    [TestMethod]
    public void LegacyModelKeepsYawOnlyCollision()
    {
        var original = (StageObject)Road(90, 0).Pieces[0];
        var loader = new StageLoader { maxl = -2000, maxr = 2000, maxb = -2000, maxt = 2000 };
        loader.pieces.Add(original.OriginalPlacement with { LegacyModel = true });
        var stage = new BackendStage("legacy", loader, throwOnError: true);
        Assert.IsTrue(stage.RetrievePointCollidables(0, 0)[0].TryGetValue(out ShapeRoad _));
    }

    [TestMethod]
    public void ScaleChangesRoadExtentAndOffset()
    {
        var shape = Road(0, 0, scale: 2).RetrievePointCollidables(150, 0)[0];
        Assert.IsTrue(shape.TryGetValue(out ShapeRoad road));
        Assert.AreEqual(-40d, (double)road.ResolveCollision(new(150, -30, 0))!.Value.newY);
        Assert.IsNull(road.ResolveCollision(new(201, -30, 0)));
    }
}
