using NFMWorldLibrary.Rad;

namespace NFMWorld.Library.Test;

[TestClass]
public class PolyShadingTests
{
    private const string Points = "p(0,0,0)\np(100,0,0)\np(0,0,100)\n";

    private static Rad3dPoly Parse(string header, string polygon)
        => RadParser.ParseRad($"{header}\n<p>\nc(10,20,30)\n{polygon}\n{Points}</p>").Polys.Single();

    [TestMethod]
    [DataRow("", "", PolyShade.Plain)]
    [DataRow("", "gr(-14)", PolyShade.Plain)]
    [DataRow("stonecold()", "", PolyShade.Stone)]
    [DataRow("stonecold()", "gr(150)", PolyShade.Stone)]
    [DataRow("stonecold()", "gr(-7)", PolyShade.StoneTwoSided)]
    [DataRow("stonecold()", "gr(-14)", PolyShade.Marking)]
    [DataRow("stonecold()", "gr(-40)", PolyShade.Stone)]
    [DataRow("stonecold()", "noOutline()", PolyShade.Plain)]
    [DataRow("newstone()", "", PolyShade.Plain)]
    public void Parser_ClassifiesShade_AndSourceRoundTrips(string header, string polygon, PolyShade expected)
    {
        var poly = Parse(header, polygon);
        Assert.AreEqual(expected, poly.Shade);

        var model = new Rad3d([poly], false, "test");
        var restored = RadParser.ParseRad(RadModelSource.Write(model, isCar: false)).Polys.Single();
        Assert.AreEqual(expected, restored.Shade);
        Assert.AreEqual(poly.LineType, restored.LineType);
    }

    [TestMethod]
    public void PackagedModel_InfersStoneFromMissingOutlines()
    {
        var poly = Parse("stonecold()", "") with { Shade = PolyShade.Unspecified };

        Assert.AreEqual(PolyShade.Stone, PolyShading.Resolve(poly, outlinedModel: false));
        Assert.AreEqual(PolyShade.Plain, PolyShading.Resolve(poly, outlinedModel: true));
        Assert.AreEqual(PolyShade.Stone, PolyShading.Resolve(poly with { LineType = LineType.Colored }, outlinedModel: true));
    }

    [TestMethod]
    public void Edges_SkipACollapsedFirstTriangle()
    {
        var (first, second) = PolyShading.Edges([new(0, 0, 0), new(0, 0, 0), new(100, 0, 0), new(100, 0, 100)]);

        Assert.IsGreaterThan(0f, Vector3.Cross(first, second).LengthSquared());
        Assert.AreEqual(default, PolyShading.Edges([new(5, 5, 5), new(5, 5, 5), new(5, 5, 5)]));
    }
}
