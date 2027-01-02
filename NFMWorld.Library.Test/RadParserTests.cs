using NFMWorldLibrary;
using NFMWorldLibrary.Rad;
using NFMWorldLibrary.Util;
using TightPack;
using TightPack.Formatters;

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

    [TestMethod]
    public void BlinkDirective_ParsesDurationsAndPhase()
    {
        const string triangle = "p(0,0,0)\np(40,0,0)\np(0,0,40)";
        var model = RadParser.ParseRad(
            $"""
             <p>
             c(255,0,0)
             blink(0.25,0.25)
             {triangle}
             </p>
             <p>
             c(0,0,255)
             blink(0.4,0.6,0.3)
             gr(-18)
             {triangle}
             </p>
             <p>
             c(0,255,0)
             {triangle}
             </p>
             <p>
             c(255,255,0)
             blink
             {triangle}
             </p>
             <p>
             c(0,255,255)
             blink(0.08,0.08,0.08,0.4,0.2)
             {triangle}
             </p>
             """
        );

        Assert.HasCount(5, model.Polys);
        Assert.IsTrue(model.Polys[0].Blink);
        Assert.AreEqual(0.25f, model.Polys[0].BlinkOn);
        Assert.AreEqual(0.25f, model.Polys[0].BlinkOff);
        Assert.AreEqual(0f, model.Polys[0].BlinkPhase);
        Assert.AreEqual(LineType.Flat, model.Polys[0].LineType);

        Assert.IsTrue(model.Polys[1].Blink);
        Assert.AreEqual(0.4f, model.Polys[1].BlinkOn);
        Assert.AreEqual(0.6f, model.Polys[1].BlinkOff);
        Assert.AreEqual(0.3f, model.Polys[1].BlinkPhase);
        Assert.AreEqual(LineType.Charged, model.Polys[1].LineType);

        Assert.IsFalse(model.Polys[2].Blink);
        Assert.AreEqual(0f, model.Polys[2].BlinkOn);

        Assert.IsTrue(model.Polys[3].Blink);
        Assert.AreEqual(1f, model.Polys[3].BlinkOn);
        Assert.AreEqual(1f, model.Polys[3].BlinkOff);
        Assert.AreEqual(0f, model.Polys[3].BlinkPhase);

        Assert.IsTrue(model.Polys[4].Blink);
        Assert.AreEqual(0.08f, model.Polys[4].BlinkOn);
        Assert.AreEqual(0.08f, model.Polys[4].BlinkOff);
        Assert.AreEqual(0.08f, model.Polys[4].BlinkOn2);
        Assert.AreEqual(0.4f, model.Polys[4].BlinkOff2);
        Assert.AreEqual(0.2f, model.Polys[4].BlinkPhase);
    }

    [TestMethod]
    public void BlinkDirective_RejectsInvalidDurations()
    {
        const string triangle = "p(0,0,0)\np(40,0,0)\np(0,0,40)";
        string[] invalid =
        [
            "blink()",
            "blink(0.25)",
            "blink(0,0.25)",
            "blink(0.25,0)",
            "blink(0.25,0.25,-0.1)",
            "blink(0.25,0.25,0,1)",
            "blink(0.25,0.25,0.1,0)",
            "blink(0.25,0.25,0.1,0.1,-1)",
            "blink(0.25,0.25,0.1,0.1,0.1,0.1)",
            "blink(oops,0.25)",
        ];

        foreach (var directive in invalid)
            Assert.ThrowsExactly<RadParseException>(
                () => RadParser.ParseRad($"<p>\n{directive}\n{triangle}\n</p>", "test")
            );
    }

    [TestMethod]
    public void BlinkDirective_RoundTripsThroughModelSourceAndTightPack()
    {
        const string triangle = "p(0,0,0)\np(40,0,0)\np(0,0,40)";
        var model = RadParser.ParseRad(
            $"""
             <p>
             c(255,0,0)
             blink(0.1,0.9,0.05)
             {triangle}
             </p>
             <p>
             c(0,0,255)
             {triangle}
             </p>
             <p>
             c(0,255,0)
             blink(0.08,0.08,0.08,0.4,0.2)
             {triangle}
             </p>
             """
        );

        var restored = RadParser.ParseRad(RadModelSource.Write(model, isCar: true));
        Assert.AreEqual(model.Polys[0], restored.Polys[0]);
        Assert.AreEqual(model.Polys[1], restored.Polys[1]);
        Assert.AreEqual(model.Polys[2], restored.Polys[2]);

        var packed = TightPackSerializer.Deserialize<Rad3dPoly>(TightPackSerializer.Serialize(model.Polys[0]));
        Assert.AreEqual(model.Polys[0].BlinkOn, packed.BlinkOn);
        Assert.AreEqual(model.Polys[0].BlinkOff, packed.BlinkOff);
        Assert.AreEqual(model.Polys[0].BlinkPhase, packed.BlinkPhase);
        Assert.AreEqual(model.Polys[0], packed);

        var doublePacked = TightPackSerializer.Deserialize<Rad3dPoly>(
            TightPackSerializer.Serialize(model.Polys[2])
        );
        Assert.AreEqual(model.Polys[2].BlinkOn2, doublePacked.BlinkOn2);
        Assert.AreEqual(model.Polys[2].BlinkOff2, doublePacked.BlinkOff2);
        Assert.AreEqual(model.Polys[2], doublePacked);
    }

    [TestMethod]
    public void BlinkDirective_KeepsLegacyPolygonBytesAndReadsOldPayloads()
    {
        const string triangle = "p(0,0,0)\np(40,0,0)\np(0,0,40)";
        var model = RadParser.ParseRad(
            $"""
             <p>
             c(255,0,0)
             shiny(2,1)
             gr(-10)
             {triangle}
             </p>
             """
        );
        var poly = model.Polys[0];

        // A polygon without blink data must serialize in the original 14-member layout, byte for byte.
        var legacy = LegacySerialize(poly);
        Assert.AreEqual(14, legacy[0]);
        CollectionAssert.AreEqual(legacy, TightPackSerializer.Serialize(poly));

        var restored = TightPackSerializer.Deserialize<Rad3dPoly>(legacy);
        Assert.AreEqual(poly, restored);
        Assert.IsFalse(restored.Blink);

        // A package written before blink existed has no blink members at all.
        var legacyNoShiny = LegacySerialize(
            new Rad3dPoly(
                new Color3(10, 20, 30),
                null,
                PolyType.Flat,
                LineType.Flat,
                0f,
                [new Vector3(0, 0, 0), new Vector3(10, 0, 0), new Vector3(0, 0, 10)]
            )
        );
        Assert.AreEqual(14, legacyNoShiny[0]);
        var plain = TightPackSerializer.Deserialize<Rad3dPoly>(legacyNoShiny);
        Assert.IsFalse(plain.Blink);
        Assert.AreEqual(new Color3(10, 20, 30), plain.Color);
    }

#nullable disable
    private static byte[] LegacySerialize(Rad3dPoly value)
    {
        var buffer = TightPackBufferWriter.Rent();

        try
        {
            var writer = new TightPackWriter<TightPackBufferWriter>(ref buffer);
            writer.WriteObjectHeader(14);
            var scratch = TightPackScratch.Rent();

            try
            {
                var sw = new TightPackWriter<TightPackBufferWriter>(ref scratch, writer.State, writer.Depth);
                var color = value.Color;
                sw.WritePackable(in color);
                sw.Flush();
                TightPackScratch.Commit(ref writer, scratch);

                var colNum = value.ColNum;
                sw.WriteValueWithFormatter(new NullableFormatter<int>(), in colNum);
                sw.Flush();
                TightPackScratch.Commit(ref writer, scratch);

                var polyType = value.PolyType;
                sw.WriteEnum(polyType);
                sw.Flush();
                TightPackScratch.Commit(ref writer, scratch);

                var lineType = value.LineType;
                sw.WriteValueWithFormatter(new NullableFormatter<LineType>(), in lineType);
                sw.Flush();
                TightPackScratch.Commit(ref writer, scratch);

                var decalOffset = value.DecalOffset;
                sw.WriteSingle(decalOffset);
                sw.Flush();
                TightPackScratch.Commit(ref writer, scratch);

                var points = value.Points;
                sw.WriteValueWithFormatter(new ArrayFormatter<Vector3>(), in points);
                sw.Flush();
                TightPackScratch.Commit(ref writer, scratch);

                var triangles = value.Triangles;
                sw.WriteValueWithFormatter(new ImmutableArrayFormatter<uint>(), in triangles);
                sw.Flush();
                TightPackScratch.Commit(ref writer, scratch);

                var centroid = value.Centroid;
                sw.WriteValueWithFormatter(new Vector3Formatter(), in centroid);
                sw.Flush();
                TightPackScratch.Commit(ref writer, scratch);

                var normal = value.Normal;
                sw.WriteValueWithFormatter(new Vector3Formatter(), in normal);
                sw.Flush();
                TightPackScratch.Commit(ref writer, scratch);

                var triangulationVersion = value.TriangulationVersion;
                sw.WriteInt32(triangulationVersion);
                sw.Flush();
                TightPackScratch.Commit(ref writer, scratch);

                var triangulationAlgorithm = value.TriangulationAlgorithm;
                sw.WriteEnum(triangulationAlgorithm);
                sw.Flush();
                TightPackScratch.Commit(ref writer, scratch);

                var shiny = value.Shiny;
                sw.WriteBoolean(shiny);
                sw.Flush();
                TightPackScratch.Commit(ref writer, scratch);

                var shinyStrength = value.ShinyStrength;
                sw.WriteSingle(shinyStrength);
                sw.Flush();
                TightPackScratch.Commit(ref writer, scratch);

                var shinyBrightness = value.ShinyBrightness;
                sw.WriteSingle(shinyBrightness);
                sw.Flush();
                TightPackScratch.Commit(ref writer, scratch);
            }
            finally
            {
                TightPackScratch.Return(scratch);
            }

            writer.Flush();

            return buffer.ToArray();
        }
        finally
        {
            TightPackBufferWriter.Return(buffer);
        }
    }
#nullable restore
}
