using FixedMathSharp;
using NFMWorld.Sentry;
using NFMWorldLibrary;
using NFMWorldLibrary.Backend;
using NFMWorldLibrary.FixedMath;
using NFMWorldLibrary.Multiplayer;
using NFMWorldLibrary.Rad;
using NFMWorldLibrary.Util;
using TightPack;
using f64Euler = NFMWorldLibrary.FixedMath.f64Euler;
using fix64 = FixedMathSharp.Fixed64;

namespace NFMWorld.Library.Test;

/// <summary>
/// phy-addons stage directives: spawn overrides, ground pulse, flame palette, fset/fchk and
/// converging walls. Each case pins the format the original parser accepts.
/// </summary>
[TestClass]
public class StageParityDirectiveTests
{
    [ClassInitialize]
    public static void Init(TestContext _)
    {
        try
        {
            SentrySdk.Init(options =>
                {
                    options.Dsn = "https://public@localhost/1";
                    options.TracesSampleRate = 0;
                }
            );
        }
        catch (InvalidOperationException)
        {
            // Another test class got there first; Sentry is a process-wide singleton.
        }

        TheVFS.VFS.MountDirectory(AppContext.BaseDirectory);

        if (BackendGameSparker.stage_parts.Count != 0)
            return;
        var n = 0;
        foreach (var part in BackendGameSparker.StageRads)
            BackendGameSparker.stage_parts[n++] = RadParser.ParseRad(
                TheVFS.VFS.ReadAllText($"data/models/nfmm/stage/{part}.rad"),
                $"nfmm/{part}"
            );
    }

    private static StageLoader Load(params string[] lines) => StageLoader.FromLines("parity-test", lines);

    [TestMethod]
    [DataRow("clouds(210,210,210,1)", -1000)]
    [DataRow("clouds(210,210,210,1,-1000)", -1000)]
    [DataRow("clouds(210,210,210,1,-2400)", -2400)]
    public void StageLoader_CloudHeightIsOptional(string directive, int expectedHeight)
    {
        var loader = Load(directive, "name(Cloud test)");
        var clouds = loader.EnvironmentInstructions.OfType<CloudsInstruction>().Single();

        CollectionAssert.AreEqual(new[] { 210, 210, 210, 1, expectedHeight }, clouds.Clouds.ToArray());
        Assert.AreEqual("Cloud test", loader.Name);
    }

    [TestMethod]
    public void StageLoader_ParsesStartOverrides()
    {
        var loader = Load(
            "xstart(2,100,200)",
            "zstart(2,-300,-400)",
            "ystart(2,260,270)",
            "xzstart(2,90,180)",
            "xystart(1,10)",
            "zystart(1,20)",
            "startheight(30)"
        );

        Assert.AreEqual(7, loader.Starts.Count);

        var x = loader.Starts[0];
        Assert.AreEqual(StartAxis.X, x.Axis);
        Assert.AreEqual(2, x.PlayerCount);
        CollectionAssert.AreEqual(new[] { 100f, 200f }, x.Values);

        Assert.AreEqual(StartAxis.Z, loader.Starts[1].Axis);
        Assert.AreEqual(StartAxis.Y, loader.Starts[2].Axis);
        Assert.AreEqual(StartAxis.Yaw, loader.Starts[3].Axis);
        Assert.AreEqual(StartAxis.Pitch, loader.Starts[4].Axis);
        Assert.AreEqual(StartAxis.Roll, loader.Starts[5].Axis);

        // startheight() is a wildcard for every player, 250 minus the parsed height.
        var height = loader.Starts[6];
        Assert.AreEqual(StartAxis.Y, height.Axis);
        Assert.AreEqual(0, height.PlayerCount);
        Assert.AreEqual(220f, height.Values[0]);
    }

    [TestMethod]
    public void StageLoader_AngleTagIsYaw()
    {
        var loader = Load("angle(2,45,90)");
        Assert.AreEqual(1, loader.Starts.Count);
        Assert.AreEqual(StartAxis.Yaw, loader.Starts[0].Axis);
        CollectionAssert.AreEqual(new[] { 45f, 90f }, loader.Starts[0].Values);
    }

    [TestMethod]
    public void BackendStage_StartTransform_PrefersTheExactCountThenTheSmallestFittingLayout()
    {
        var stage = new BackendStage(
            "parity-test",
            Load("xstart(2,100,200)", "zstart(2,-300,-400)", "xzstart(2,90,180)", "ystart(2,260,270)", "xstart(4,1,2,3,4)")
        );

        var first = stage.GetStartTransform(0, 2);
        Assert.AreEqual(100.0, (double)first.Position.X, 0.001);
        Assert.AreEqual(-300.0, (double)first.Position.Z, 0.001);
        Assert.AreEqual(260.0, (double)first.Position.Y, 0.001);
        Assert.AreEqual(90.0, (double)first.Rotation.Xz.Degrees, 0.001);

        var second = stage.GetStartTransform(1, 2);
        Assert.AreEqual(200.0, (double)second.Position.X, 0.001);
        Assert.AreEqual(180.0, (double)second.Rotation.Xz.Degrees, 0.001);

        // A three-player race has no exact line; the smallest larger layout (4) supplies X,
        // while the axes it does not define stay on the stock grid.
        var fallback = stage.GetStartTransform(0, 3);
        Assert.AreEqual(1.0, (double)fallback.Position.X, 0.001);
        Assert.AreEqual(-760.0, (double)fallback.Position.Z, 0.001);
        Assert.AreEqual(0.0, (double)fallback.Rotation.Xz.Degrees, 0.001);
    }

    [TestMethod]
    public void BackendStage_StartTransform_UsesTheOnlyLayoutForFewerCars()
    {
        var stage = new BackendStage(
            "parity-test",
            Load(
                "xstart(6,10,20,30,40,50,60)",
                "ystart(6,-1400,-1400,-1400,-1400,-1400,-1400)",
                "zstart(6,-7500,-7500,-7500,-7500,-7500,-7500)",
                "xzstart(6,45,90,135,180,225,270)"
            )
        );

        var first = stage.GetStartTransform(0, 1);
        Assert.AreEqual(10.0, (double)first.Position.X, 0.001);
        Assert.AreEqual(-1400.0, (double)first.Position.Y, 0.001);
        Assert.AreEqual(-7500.0, (double)first.Position.Z, 0.001);
        Assert.AreEqual(45.0, (double)first.Rotation.Xz.Degrees, 0.001);

        var third = stage.GetStartTransform(2, 3);
        Assert.AreEqual(30.0, (double)third.Position.X, 0.001);
        Assert.AreEqual(135.0, (double)third.Rotation.Xz.Degrees, 0.001);
    }

    [TestMethod]
    public void BackendStage_StartTransform_UsesTheLargestLayoutAndStockForExtraSlots()
    {
        var stage = new BackendStage(
            "parity-test",
            Load(
                "xstart(2,-490,490)",
                "xstart(8,-490,490,-1190,1190,-2170,2170,-2870,2870)",
                "ystart(8,-1400,-1400,-1400,-1400,-1400,-1400,-1400,-1400)",
                "zstart(8,-7500,-7500,-7500,-7500,-7500,-7500,-7500,-7500)",
                "zystart(8,-47,-47,-47,-47,-47,-47,-47,-47)"
            )
        );

        // Exact layouts still win, so a two-player race is unchanged by the eight-player data.
        var two = stage.GetStartTransform(0, 2);
        Assert.AreEqual(-490.0, (double)two.Position.X, 0.001);
        Assert.AreEqual(250.0, (double)two.Position.Y, 0.001);

        // A race larger than every layout uses the largest one where it has values...
        var eighth = stage.GetStartTransform(7, 16);
        Assert.AreEqual(2870.0, (double)eighth.Position.X, 0.001);
        Assert.AreEqual(-1400.0, (double)eighth.Position.Y, 0.001);
        Assert.AreEqual(-7500.0, (double)eighth.Position.Z, 0.001);
        Assert.AreEqual(-47.0, (double)eighth.Rotation.Roll.Degrees, 0.001);

        // ...and slots past its values fall back to the stock grid on each axis.
        var extra = stage.GetStartTransform(8, 16);
        Assert.AreEqual(350.0, (double)extra.Position.X, 0.001);
        Assert.AreEqual(250.0, (double)extra.Position.Y, 0.001);
        Assert.AreEqual(1140.0, (double)extra.Position.Z, 0.001);
        Assert.AreEqual(0.0, (double)extra.Rotation.Roll.Degrees, 0.001);
    }

    [TestMethod]
    [DataRow(9)]
    [DataRow(MatchGameplayInfo.MaxPlayers)]
    public void StartingGrid_ExtendedCountSurvivesStageCodeAndPacking(int count)
    {
        string Coordinates(int first) => string.Join(',', Enumerable.Range(first, count));

        var loader = Load(
            "xstart(8,-490,490,-1190,1190,-2170,2170,-2870,2870)",
            "ystart(8,-1400,-1400,-1400,-1400,-1400,-1400,-1400,-1400)",
            "zstart(8,-7500,-7500,-7500,-7500,-7500,-7500,-7500,-7500)",
            "zystart(8,-47,-47,-47,-47,-47,-47,-47,-47)",
            $"xstart({count},{Coordinates(1000)})",
            $"ystart({count},{Coordinates(-1400)})",
            $"zstart({count},{Coordinates(-7500)})",
            $"xzstart({count},{Coordinates(45)})",
            $"xystart({count},{Coordinates(10)})",
            $"zystart({count},{Coordinates(-47)})",
            $"xstart({MatchGameplayInfo.MaxPlayers + 1},99)"
        );

        var saved = Load(StageCode.Reconstruct(loader).Text.Split('\n'));
        var packed = TightPackSerializer.Deserialize<StageLoader>(TightPackSerializer.Serialize(saved));
        Assert.AreEqual(10, packed.Starts.Count);
        var stage = new BackendStage("parity-test", packed);

        var legacy = stage.GetStartTransform(7, 8);
        Assert.AreEqual(2870d, (double)legacy.Position.X, 0.001);
        Assert.AreEqual(-1400d, (double)legacy.Position.Y, 0.001);
        Assert.AreEqual(-7500d, (double)legacy.Position.Z, 0.001);
        Assert.AreEqual(-47d, (double)legacy.Rotation.Roll.Degrees, 0.001);

        var lastIndex = count - 1;
        var start = stage.GetStartTransform(lastIndex, count);
        Assert.AreEqual(1000d + lastIndex, (double)start.Position.X, 0.001);
        Assert.AreEqual(-1400d + lastIndex, (double)start.Position.Y, 0.001);
        Assert.AreEqual(-7500d + lastIndex, (double)start.Position.Z, 0.001);
        Assert.AreEqual(45d + lastIndex, (double)start.Rotation.Yaw.Degrees, 0.001);
        Assert.AreEqual(10d + lastIndex, (double)start.Rotation.Pitch.Degrees, 0.001);
        Assert.AreEqual(-47d + lastIndex, (double)start.Rotation.Roll.Degrees, 0.001);

        // Seven players has no exact line: the smallest larger layout (8) applies.
        var seven = stage.GetStartTransform(0, 7);
        Assert.AreEqual(-490d, (double)seven.Position.X, 0.001);
        Assert.AreEqual(-1400d, (double)seven.Position.Y, 0.001);
        Assert.AreEqual(-7500d, (double)seven.Position.Z, 0.001);
    }

    [TestMethod]
    public void StageLoader_ParsesPulseAndFlamePalette()
    {
        var loader = Load(
            "pulsegrnd(0.95,0.04,0.845)",
            "flameColor1(1,2,3)",
            "flameColor2(4,5,6)",
            "flameColor3(7,8,9)",
            "flameSnapDiv(2,3,4)"
        );

        Assert.IsNotNull(loader.Pulse);
        Assert.AreEqual(0.95f, loader.Pulse.Value.A);
        Assert.AreEqual(0.04f, loader.Pulse.Value.B);
        Assert.AreEqual(0.845f, loader.Pulse.Value.C);

        Assert.IsNotNull(loader.FlameColors);
        var flames = loader.FlameColors.Value;
        Assert.AreEqual(new Color3(1, 2, 3), flames.Outer);
        Assert.AreEqual(new Color3(4, 5, 6), flames.Inner);
        Assert.AreEqual(new Color3(7, 8, 9), flames.Ember);
        Assert.AreEqual(2f, flames.SnapDivX);
        Assert.AreEqual(3f, flames.SnapDivY);
        Assert.AreEqual(4f, flames.SnapDivZ);
    }

    [TestMethod]
    public void BumpPieces_CarryTheBumpSurfaceType()
    {
        // Bump ramps are ordinary parts; what matters for parity is that their collision boxes
        // keep the model's `skid(3)`/`skid(4)` surface types the bump physics switches on.
        var loader = Load("set(nfmm/bumproad,0,0,0)", "set(nfmm/bsideoff,5000,0,0)");

        Assert.IsTrue(
            loader.pieces[0].Object.Boxes.Any(b => b.SurfaceType == SurfaceType.Bump),
            "OffroadBumpRamp must keep its bump surface"
        );
        Assert.IsTrue(
            loader.pieces[1].Object.Boxes.Any(b => b.SurfaceType == SurfaceType.BumpySides),
            "BumpySides must keep its surface"
        );
    }

    [TestMethod]
    public void StageLoader_FsetPutsTheAbsoluteHeightBeforeTheAngle()
    {
        var loader = Load("fset(nfmm/road,100,200,140,90)");

        var piece = loader.pieces[0];
        Assert.AreEqual(100.0, (double)piece.Position.X, 0.001);
        Assert.AreEqual(200.0, (double)piece.Position.Z, 0.001);
        Assert.AreEqual(140.0, (double)piece.Position.Y, 0.001);
        Assert.AreEqual(90.0, (double)piece.Rotation.Xz.Degrees, 0.001);
    }

    [TestMethod]
    public void StageLoader_FchkPutsTheAbsoluteHeightBeforeTheAngle()
    {
        var loader = Load("fchk(nfmm/checkpoint,100,200,140,90)");

        var piece = loader.pieces[0];
        Assert.AreEqual(PiecePlacementType.CheckPoint, piece.Type);
        Assert.AreEqual(140.0, (double)piece.Position.Y, 0.001);
        Assert.AreEqual(90.0, (double)piece.Rotation.Xz.Degrees, 0.001);
    }

    [TestMethod]
    public void StageLoader_PileIsProceduralAndDeterministic()
    {
        var loader = Load("ground(90,180,90)", "pile(7,4,3,500,-600)");

        var pile = loader.pieces[0];
        Assert.AreEqual(PiecePlacementType.Pile, pile.Type);
        Assert.AreEqual(7, pile.PileSeed);
        Assert.AreEqual(4, pile.PileWidth);
        Assert.AreEqual(3, pile.PileHeight);
        Assert.AreEqual(500.0, (double)pile.Position.X, 0.001);
        Assert.AreEqual(-600.0, (double)pile.Position.Z, 0.001);
        Assert.AreEqual(5, pile.Object.Polys.Length);
        Assert.AreEqual(5, pile.Object.Boxes.Length);

        var again = Load("ground(90,180,90)", "pile(7,4,3,500,-600)").pieces[0].Object;
        CollectionAssert.AreEqual(
            pile.Object.Polys.Select(p => p.Points[0]).ToArray(),
            again.Polys.Select(p => p.Points[0]).ToArray()
        );
    }

    [TestMethod]
    public void StageLoader_NewDirectives_SurviveARadpackRoundTrip()
    {
        var loader = Load(
            "desc(A briefing\\nwith two lines)",
            "xstart(2,100,200)",
            "pulsegrnd(0.95,0.04,0.845)",
            "flameColor1(1,2,3)",
            "set(28,10,20,0)",
            "pile(7,4,3,500,-600)",
            "maxl(1,-2000,0)",
            "maxr(1,2000,0)",
            "maxb(1,-2000,0)",
            "maxt(1,2000,0)"
        );

        var bytes = TightPackSerializer.Serialize(loader);
        var back = TightPackSerializer.Deserialize<StageLoader>(bytes);

        CollectionAssert.AreEqual(new[] { "A briefing", "with two lines" }, back.Description.ToArray());
        Assert.AreEqual(1, back.Starts.Count);
        Assert.AreEqual(StartAxis.X, back.Starts[0].Axis);
        CollectionAssert.AreEqual(new[] { 100f, 200f }, back.Starts[0].Values);
        Assert.AreEqual(0.95f, back.Pulse!.Value.A);
        Assert.AreEqual(new Color3(1, 2, 3), back.FlameColors!.Value.Outer);
        Assert.AreEqual(1, back.WallCentres.Count);
        Assert.AreEqual(10.0, (double)back.WallCentres[0].X, 0.001);

        var pile = back.pieces.Single(p => p.Type == PiecePlacementType.Pile);
        Assert.AreEqual(7, pile.PileSeed);
        Assert.AreEqual(4, pile.PileWidth);
        Assert.AreEqual(3, pile.PileHeight);
        Assert.AreEqual(5, pile.Object.Polys.Length);

        Assert.AreEqual(4, back.wallDefs.Count);
        Assert.IsTrue(back.wallDefs.Any(w => w.Direction == WallDirection.Right));
    }

    [TestMethod]
    public void StageLoader_ParsesBothDescriptionForms()
    {
        var loader = Load(
            "desc(First line\\nSecond line\\n\\nFourth line)",
            "desc(1,Replaced by the indexed form)"
        );

        CollectionAssert.AreEqual(
            new[] { "First line", "Replaced by the indexed form", "", "Fourth line" },
            loader.Description.ToArray()
        );
    }

    [TestMethod]
    public void StageLoader_DescriptionKeepsPhyFiveLineLimit()
    {
        var loader = Load("desc(one\\ntwo\\nthree\\nfour\\nfive\\nsix)");

        Assert.AreEqual(5, loader.Description.Count);
        Assert.AreEqual("five", loader.Description[4]);

        // The indexed form ignores an out-of-range line, as phy did.
        var indexed = Load("desc(7,ignored)");
        Assert.AreEqual(0, indexed.Description.Count);
    }

    [TestMethod]
    public void RealStageFile_DescriptionParsesThroughTheVfs()
    {
        // The fixture is the file an editor save produces; no shipped stage carries a briefing.
        var loader = new StageLoader("parity/briefing");

        Assert.AreEqual(StageLoader.MaxDescriptionLines, loader.Description.Count);
        Assert.AreEqual("A stage saved to disk keeps its briefing.", loader.Description[0]);
        Assert.AreEqual("Five", loader.Description[4]);
    }

    [TestMethod]
    public void StagePileBuilder_EverySeedAndSizeProducesACompletePile()
    {
        for (var seed = 0; seed < 48; seed++)
        {
            for (var width = 2; width <= 6; width++)
            {
                for (var height = 2; height <= 6; height++)
                {
                    var rad = StagePileBuilder.Build(seed, width, height, new Color3(100, 200, 100), new Color3(120, 180, 120));
                    Assert.AreEqual(5, rad.Polys.Length, $"seed {seed}, {width}x{height}");
                    Assert.AreEqual(5, rad.Boxes.Length, $"seed {seed}, {width}x{height}");
                    foreach (var poly in rad.Polys)
                        Assert.IsTrue(poly.Triangles.Length > 0, $"seed {seed}, {width}x{height}: empty triangulation");
                }
            }
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void ClosingWalls_MovesEveryWallSegmentAfterRadpackRoundTrip(bool legacy)
    {
        var loader = Load(
            "maxl(3,-20000,-4800)",
            "maxr(3,20000,-4800)",
            "maxb(3,-20000,-4800)",
            "maxt(3,20000,-4800)"
        );
        var originalSides = loader.pieces.Select(piece => piece.WallSide!.Value).ToArray();

        if (legacy)
        {
            for (var i = 0; i < loader.pieces.Count; i++)
                loader.pieces[i] = loader.pieces[i] with { WallSide = null };
        }

        var decoded = TightPackSerializer.Deserialize<StageLoader>(TightPackSerializer.Serialize(loader));
        var stage = new BackendStage("parity-test", decoded, throwOnError: true);
        var segments = stage.Pieces.OfType<StageObject>().ToArray();
        Assert.AreEqual(12, segments.Length);

        stage.Walls.Begin(1, decoded);
        stage.Walls.Update(3);

        for (var i = 0; i < segments.Length; i++)
        {
            var original = decoded.pieces[i].Position;
            var expected = originalSides[i] switch
            {
                WallDirection.Right => new Vector3d(stage.Walls.Right, original.Y, original.Z),
                WallDirection.Left => new Vector3d(stage.Walls.Left, original.Y, original.Z),
                WallDirection.Top => new Vector3d(original.X, original.Y, stage.Walls.Top),
                WallDirection.Bottom => new Vector3d(original.X, original.Y, stage.Walls.Bottom),
                _ => throw new InvalidOperationException()
            };
            Assert.AreNotEqual(original, expected);
            Assert.AreEqual(expected, segments[i].Position);
        }
    }

    [TestMethod]
    public void ClosingWalls_ClosesTowardsTheCentreAndDropsOutOfBoundsCars()
    {
        var stage = new BackendStage(
            "parity-test",
            Load("maxl(3,-20000,0)", "maxr(3,20000,0)", "maxb(3,-20000,0)", "maxt(3,20000,0)")
        );

        Assert.IsTrue(stage.Walls.Enabled);
        stage.Walls.Begin(1, stage.StageLoader);
        stage.Walls.Update(0);

        Assert.IsFalse(stage.Walls.Closing);
        Assert.AreEqual(20000.0, (double)stage.Walls.Right, 0.001);

        stage.Walls.Update(3);
        Assert.IsTrue(stage.Walls.Closing);
        Assert.IsTrue((double)stage.Walls.Right < 20000.0);
        Assert.IsTrue((double)stage.Walls.Right > 3600.0);
        // The shrink is measured from the stage's original rectangle: a second update at the same
        // time must not compound it, or the walls slam shut within a couple of ticks.
        var afterFirstUpdate = (double)stage.Walls.Right;
        stage.Walls.Update(3);
        Assert.AreEqual(afterFirstUpdate, (double)stage.Walls.Right, 0.001);

        Assert.IsFalse(stage.Walls.IsInBounds(19000, 0));
        Assert.IsTrue(stage.Walls.IsInBounds(0, 0));

        // The moving boundary is collision geometry too, ahead of the static quadtree entries.
        Assert.IsTrue(stage.RetrievePointCollidables(19000, 0).Length > 0);
    }
}
