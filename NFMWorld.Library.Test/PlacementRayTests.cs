using System.Numerics;
using NFMWorldLibrary.Rad;

namespace NFMWorld.Library.Test;

[TestClass]
public class PlacementRayTests
{
    private static Rad3d Road() => new(
        [new Rad3dPoly(
            default,
            null,
            PolyType.Flat,
            null,
            0,
            [new(-800, 0, -2800), new(800, 0, -2800), new(800, 0, 2800), new(-800, 0, 2800)],
            [0, 1, 2, 0, 2, 3]
        )],
        false,
        "road"
    );

    [TestMethod]
    public void FloatingRoadWinsOverGroundAndOffsetIsAppliedOnce()
    {
        var ray = new PlacementRay(new(0, -3000, -4000), Vector3.Normalize(new Vector3(0, 1, 2)));
        var road = Road();
        Assert.IsTrue(ray.Hit(road, new(0, 250, 0), Matrix4x4.Identity));
        Assert.IsTrue(ray.Hit(road, new(0, -1000, 0), Matrix4x4.Identity));
        Assert.IsFalse(ray.Hit(road, new(0, 250, 0), Matrix4x4.Identity));
        Assert.IsTrue(ray.Resolve(0, -50, out var result));
        Assert.IsTrue(Vector3.Distance(result, new(0, -1050, 0)) < 0.01f);
    }

    [TestMethod]
    public void AttachmentLineFollowsElevatedScaledSlope()
    {
        var road = Road();
        road.AtLines = [new(AttachmentLineDirection.Z, 0)];
        var center = new Vector3(0, -1500, 0);
        var transform = Matrix4x4.CreateScale(2) * Matrix4x4.CreateRotationX(MathF.PI / 6);
        var expected = center + Vector3.TransformNormal(new Vector3(0, 0, 1000), transform);
        var ray = new PlacementRay(expected + new Vector3(100, -500, 0), Vector3.UnitY);
        Assert.IsTrue(ray.Hit(road, center, transform));
        ray.Attach(road, center, transform, Road(), Matrix4x4.Identity);
        Assert.IsTrue(ray.Resolve(0, 0, out var result));
        Assert.IsTrue(Vector3.Distance(expected, result) < 0.01f);
    }

    [TestMethod]
    public void PendingEndJoinsFloatingAnchorWithoutGroundIntersection()
    {
        var road = Road();
        road.Atp = [new(0, 2800)];
        var pending = Road();
        pending.Atp = [new(0, -2800)];
        var ray = new PlacementRay(new(0, -1250, 0), Vector3.UnitZ);
        ray.Attach(road, new(2800, -1250, 0), Matrix4x4.Identity, pending, Matrix4x4.CreateRotationY(-MathF.PI / 2));
        Assert.IsTrue(ray.Resolve(100, 0, out var result));
        Assert.IsTrue(Vector3.Distance(new(0, -1250, 2800), result) < 0.01f);
    }

    [TestMethod]
    public void EmptySpaceStillUsesGroundGrid()
    {
        var ray = new PlacementRay(new(120, -500, 290), Vector3.UnitY);
        Assert.IsTrue(ray.Resolve(100, 50, out var result));
        Assert.AreEqual(new Vector3(100, 300, 300), result);
    }
}
