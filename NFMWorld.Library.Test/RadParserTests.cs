using NFMWorldLibrary;
using NFMWorldLibrary.Rad;
using NFMWorldLibrary.Util;

namespace NFMWorld.Library.Test;

[TestClass]
public class RadParserTests
{
    private const string LegacyCarStats = """
                                          stat(200,174,130,16,160)
                                          handling(200)
                                          physics(24,72,100,14,50,90,15,50,10,68,78,139,49,1,0,87189)
                                          """;

    [TestMethod]
    public void MalformedLine_ReportsItsNumber()
    {
        var error = Assert.ThrowsExactly<RadParseException>(() => RadParser.ParseRad("<p>\nc(1,2,3)\np(1,oops,3)\n</p>", "test"));

        Assert.AreEqual(3, error.LineNumber);
    }

    [TestMethod]
    public void LegacyCustomCarStats_MatchNfmmAndRoundTripAsNativeStats()
    {
        const string geometry = """
                                <p>
                                p(0,-30,0)
                                p(320,-30,0)
                                p(0,-30,120)
                                </p>
                                w(-50,0,80,0,10,17)
                                w(50,0,80,0,10,17)
                                w(-50,0,-80,0,10,21)
                                w(50,0,-80,0,10,21)
                                """;
        var stats = RadParser.ParseRad(LegacyCarStats + "\n" + geometry, "user/Legacy Car.rad", out var converted).Stats;

        Assert.IsTrue(converted);
        Assert.AreEqual("Legacy Car", stats.Name);
        Assert.AreEqual("A", stats.Class);
        Assert.AreEqual(new Int3(100, 200, 310), stats.Swits);
        Assert.AreEqual(12.44, (double)stats.Acelf.X, 0.00001);
        Assert.AreEqual(7.26, (double)stats.Acelf.Y, 0.00001);
        Assert.AreEqual(4.48, (double)stats.Acelf.Z, 0.00001);
        Assert.AreEqual(60, stats.Airc);
        Assert.AreEqual(3630000, stats.Powerloss);
        Assert.AreEqual(28981, stats.Clrad);
        Assert.AreEqual(-30, stats.Flipy);
        Assert.AreEqual(0.8025, (double)stats.Comprad, 0.00001);
        Assert.AreEqual(0.8834, (double)stats.Simag, 0.00001);
        Assert.AreEqual(1.0, (double)stats.Dishandle);
        Assert.IsNull(stats.InvalidStat);

        var native = RadParser.ParseRad(RadModelSource.WriteStats(stats, isCar: true) + geometry, "native", out converted);
        Assert.IsFalse(converted);
        Assert.AreEqual(stats with { HasMaxmag = true }, native.Stats);
    }

    [TestMethod]
    public void LegacyCustomCarStats_RescaleDurabilityForNearbyBodyVertices()
    {
        const string nearby = "<p>\np(0,0,0)\np(20,0,0)\np(0,0,20)\n</p>\n";
        const string distant = "<p>\np(500,0,0)\np(520,0,0)\np(500,0,20)\n</p>\n";
        const string wheels = """
                              w(-20,0,20,0,10,20)
                              w(20,0,20,0,10,20)
                              w(-20,0,-20,0,10,20)
                              w(20,0,-20,0,10,20)
                              """;
        var source = LegacyCarStats + "\n" + string.Concat(Enumerable.Repeat(distant, 72));
        var sparse = RadParser.ParseRad(source + string.Concat(Enumerable.Repeat(nearby, 36)) + wheels);
        var detailed = RadParser.ParseRad(source + string.Concat(Enumerable.Repeat(nearby, 72)) + wheels);

        Assert.AreEqual(139502, sparse.Stats.Maxmag);
        Assert.AreEqual(69751, detailed.Stats.Maxmag);
    }

    [TestMethod]
    public void LegacyCustomCarStats_NormalizeRatingsAndUseLowSpeedPhysics()
    {
        const string source = """
                              stat(80,40,120,199,200)
                              physics(200,0,0,100,0,100,100,100,100,100,100,10,-10,100,8,10000)
                              """;
        var stats = RadParser.ParseRad(source, "legacy", out var converted).Stats;

        Assert.IsTrue(converted);
        Assert.AreEqual("B", stats.Class);
        Assert.AreEqual(new Int3(80, 106, 171), stats.Swits);
        Assert.AreEqual(7.5, (double)stats.Acelf.X);
        Assert.AreEqual(41, stats.Airc);
        Assert.AreEqual(2500000, stats.Powerloss);
        Assert.AreEqual(19300, stats.Maxmag);
        Assert.AreEqual(1000, stats.Clrad);
        Assert.AreEqual(30, stats.Lift);
        Assert.AreEqual(2.0, (double)stats.Push);
        Assert.AreEqual(0.0, (double)stats.Dishandle);
        Assert.AreEqual((sbyte)0, stats.Enginsignature);
    }

    [TestMethod]
    public void LegacyCustomCarStats_KeepExplicitNativeStats()
    {
        var expected = CarStats.Default with { Name = "Native Car", HasMaxmag = true };
        var source = LegacyCarStats + "\n" + RadModelSource.WriteStats(expected, isCar: true);
        var model = RadParser.ParseRad(source, "native", out var converted);

        Assert.IsFalse(converted);
        Assert.AreEqual(expected, model.Stats);
    }

    [TestMethod]
    public void ModelColors_ClampBeforeMatchingPaintSlots()
    {
        var model = RadParser.ParseRad(
            """
            1stColor(255,0,127)
            <p>
            c(2147483647,2147483647,2147483647)
            lightF
            gr(-40)
            p(20,-8,133)
            p(34,-10,130)
            p(40,-20,110)
            p(22,-20,110)
            </p>
            <p>
            c(+99999999999999999999,-99999999999999999999,127)
            p(0,0,0)
            p(40,0,0)
            p(0,0,40)
            </p>
            rims(256,-1,64,20,-30,1)
            """
        );

        Assert.AreEqual(new Color3(255, 255, 255), model.Polys[0].Color);
        Assert.AreEqual(new Color3(255, 0, 127), model.Polys[1].Color);
        Assert.AreEqual<int?>(0, model.Polys[1].ColNum);
        Assert.AreEqual<Rad3dRimsDef?>(new Rad3dRimsDef(new Color3(255, 0, 64), 20, -30, true), model.Rims);
    }

    [TestMethod]
    public void MissingPolygonColors_InheritLastDefinedRgbAndPaintSlot()
    {
        const string triangle = "p(0,0,0)\np(40,0,0)\np(0,0,40)";
        var model = RadParser.ParseRad(
            $"""
             1stColor(51,51,51)
             <p>
             {triangle}
             </p>
             <p>
             c(51,51,51)
             glass
             {triangle}
             </p>
             <p>
             gr(-30)
             fs(-1)
             {triangle}
             </p>
             [p]
             {triangle}
             [/p]
             <p>
             c(g)
             {triangle}
             </p>
             <p>
             {triangle}
             </p>
             <p>
             c(0,0,0)
             {triangle}
             </p>
             <p>
             {triangle}
             </p>
             """
        );

        Assert.HasCount(8, model.Polys);
        Assert.AreEqual(new Color3(), model.Polys[0].Color);
        Assert.IsNull(model.Polys[0].ColNum);
        Assert.AreEqual(PolyType.Glass, model.Polys[1].PolyType);

        for (var i = 1; i <= 3; i++)
        {
            Assert.AreEqual(new Color3(51, 51, 51), model.Polys[i].Color);
            Assert.AreEqual<int?>(0, model.Polys[i].ColNum);
        }

        Assert.AreEqual(PolyType.Flat, model.Polys[2].PolyType);
        Assert.AreEqual(PolyType.CGround, model.Polys[4].PolyType);
        Assert.IsNull(model.Polys[4].ColNum);
        Assert.AreEqual(new Color3(51, 51, 51), model.Polys[5].Color);
        Assert.AreEqual<int?>(0, model.Polys[5].ColNum);

        for (var i = 6; i <= 7; i++)
        {
            Assert.AreEqual(new Color3(), model.Polys[i].Color);
            Assert.IsNull(model.Polys[i].ColNum);
        }
    }
}
