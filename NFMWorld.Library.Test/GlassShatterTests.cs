using NFMWorldLibrary.Rad;
using NFMWorldLibrary.Util;

namespace NFMWorld.Library.Test;

[TestClass]
public class GlassShatterTests
{
    private static Rad3dPoly Window() => new(
        new Color3(120, 170, 230),
        null,
        PolyType.Glass,
        LineType.Flat,
        0,
        [new(0, 0, 0), new(20, 0, 0), new(20, 0, 10), new(0, 0, 10)],
        [0, 1, 2, 0, 2, 3]
    );

    [TestMethod]
    public void CrackStage_KeepsThePaneAndAddsInPlaneCracks()
    {
        var source = Window();
        var original = source.Points.ToArray();

        var result = GlassShatter.Build(source, 1, seed: 1234);

        Assert.IsTrue(result.Length is >= 1 and <= 7);
        Assert.AreEqual(PolyType.Glass, result[0].PolyType);
        Assert.AreEqual(4, result[0].Points.Length);
        Assert.IsTrue(result.Skip(1).All(line => line.Points.Length == 2 && line.Triangles.IsEmpty));
        Assert.IsTrue(result.Skip(1).All(line => line.LineType == LineType.Flat));

        foreach (var point in result.SelectMany(poly => poly.Points))
        {
            Assert.IsTrue(point.X is >= -0.001f and <= 20.001f);
            Assert.IsTrue(MathF.Abs(point.Y) < 0.001f);
            Assert.IsTrue(point.Z is >= -0.001f and <= 10.001f);
        }

        CollectionAssert.AreEqual(original, source.Points);
        Assert.IsFalse(ReferenceEquals(source.Points, result[0].Points));
    }

    [TestMethod]
    public void ShatterStages_LeaveOnlyRimFragmentsWithAClearCentre()
    {
        var source = Window();

        var stageTwo = GlassShatter.Build(source, 2, seed: 99);
        var last = GlassShatter.Build(source, GlassShatter.LastStage, seed: 99);

        Assert.IsTrue(stageTwo.Length >= 3);
        Assert.IsTrue(last.Length >= 3 && last.Length <= stageTwo.Length);
        Assert.IsTrue(last.All(fragment => fragment.Points.Length == 3));
        Assert.IsTrue(last.All(fragment => fragment.PolyType == PolyType.Glass));
        Assert.IsTrue(last.All(fragment => fragment.LineType == LineType.Flat));

        // Every fragment keeps two points on the window perimeter; the tip points inward.
        Assert.IsTrue(last.All(fragment => BoundaryPoints(fragment, source) == 2));

        foreach (var point in last.SelectMany(fragment => fragment.Points))
        {
            Assert.IsTrue(point.X is >= -0.01f and <= 20.01f);
            Assert.IsTrue(MathF.Abs(point.Y) < 0.01f);
            Assert.IsTrue(point.Z is >= -0.01f and <= 10.01f);
        }

        // The layout is stable between stages: a surviving fragment keeps the same rim edge.
        var stageTwoByEdge = stageTwo.ToDictionary(
            fragment => (fragment.Points[0], fragment.Points[1]),
            fragment => fragment
        );

        Assert.IsTrue(last.All(fragment => stageTwoByEdge.ContainsKey((fragment.Points[0], fragment.Points[1]))));
        Assert.IsTrue(
            last.Any(fragment =>
                stageTwoByEdge.TryGetValue((fragment.Points[0], fragment.Points[1]), out var earlier)
                && earlier.Points[2] != fragment.Points[2]
            )
        );
    }

    [TestMethod]
    public void MaxPolygonCount_CoversEveryStage()
    {
        var source = Window();
        var max = GlassShatter.MaxPolygonCount(source);

        for (var stage = 1; stage <= GlassShatter.LastStage; stage++)
            Assert.IsTrue(GlassShatter.Build(source, stage, seed: 7).Length <= max);
    }

    [TestMethod]
    public void Build_IsDeterministicForTheSameSeed()
    {
        var source = Window();

        var first = GlassShatter.Build(source, 3, seed: 77);
        var second = GlassShatter.Build(source, 3, seed: 77);

        Assert.AreEqual(first.Length, second.Length);

        for (var i = 0; i < first.Length; i++)
            CollectionAssert.AreEqual(first[i].Points, second[i].Points);
    }

    [TestMethod]
    public void StageZero_ReturnsACloneOfTheIntactWindow()
    {
        var source = Window();

        var result = GlassShatter.Build(source, 0, seed: 1);

        Assert.AreEqual(1, result.Length);
        CollectionAssert.AreEqual(source.Points, result[0].Points);
        Assert.IsFalse(ReferenceEquals(source.Points, result[0].Points));
    }

    private static int BoundaryPoints(Rad3dPoly shard, Rad3dPoly source)
        => shard.Points.Count(point => OnBoundary(point, source));

    private static bool OnBoundary(System.Numerics.Vector3 point, Rad3dPoly source)
    {
        for (var i = 0; i < source.Points.Length; i++)
        {
            var a = source.Points[i];
            var b = source.Points[(i + 1) % source.Points.Length];
            var ab = b - a;
            var lengthSquared = ab.LengthSquared();

            var t = lengthSquared <= 0.000001f
                ? 0f
                : Math.Clamp(System.Numerics.Vector3.Dot(point - a, ab) / lengthSquared, 0f, 1f);

            if (System.Numerics.Vector3.DistanceSquared(point, a + ab * t) < 0.01f)
                return true;
        }

        return false;
    }
}
