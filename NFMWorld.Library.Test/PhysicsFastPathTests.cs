using FixedMathSharp;
using NFMWorldLibrary;
using NFMWorldLibrary.Collision;

namespace NFMWorld.Library.Test;

[TestClass]
public class PhysicsFastPathTests
{
    [TestMethod]
    public void ConstantDivision_MatchesFixedDivisionAtTiesAndLimits()
    {
        foreach (int divisor in new[] { 5, 20, 100, 196, 250 })

        foreach (long start in new[] { long.MinValue, -1L << 46, -(long)divisor, 1L << 46, long.MaxValue - 2 * divisor })

            for (int i = 0; i <= 2 * divisor; i++)
            {
                var value = Fixed64.FromRaw(start + i);
                Assert.AreEqual((value / divisor).rawValue, CarPhysics.DivideByConstant(value, (uint)divisor).rawValue);
            }
    }

    private sealed record Shape(int Id, f64Bounds Bounds) : IQuadObject;

    [TestMethod]
    public void FourPoints_MatchIndividualQueriesAcrossSplitsAndEdges()
    {
        var tree = new QuadTree<Shape>(0, 0, 256, 256);
        for (int i = 0; i < 256; i++)
            tree.Insert(new Shape(i, new f64Bounds(i % 16 * 16, i / 16 * 16, 12, 12)));
        tree.Insert(new Shape(256, new f64Bounds(20, 20, 180, 180)));
        tree.Insert(new Shape(257, new f64Bounds(128, 128, 0, 0)));

        List<Shape>[] hits = [[], [], [], []];

        foreach (int center in new[] { 24, 64, 128, 192, 257, -1 })

        foreach (int radius in new[] { 0, 1, 4, 33, 128 })
        {
            Fixed64[] x = [center - radius, center + radius, center - radius, center + radius];
            Fixed64[] z = [center - radius, center - radius, center + radius, center + radius];
            tree.RetrieveFour(hits, x, z);
            for (int k = 0; k < 4; k++)
                CollectionAssert.AreEqual(tree.RetrievePoint(x[k], z[k]), hits[k]);
        }
    }
}
