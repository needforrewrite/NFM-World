using NFMWorldLibrary;
using NFMWorldLibrary.Rad;
using NFMWorldLibrary.Content;
using NFMWorldLibrary.FixedMath;
using NFMWorld.UI;

namespace NFMWorld.Library.Test;

[TestClass]
public class StageTerrainTests
{
    [TestMethod]
    public void WaterTransparencyRoundTripsAndSeabedQuadsReachFloor()
    {
        var stage = StageLoader.FromLines(
            "transparent",
            [
                "scenery(island,beach)",
                "island(-2000,-2000,0,2000)",
                "sealevel(-350)",
                "watertransparency(0.6)"
            ]
        );
        using var writer = new StringWriter();
        stage.WriteTerrain(writer);
        var reloaded = StageLoader.FromLines("transparent", writer.ToString().Split('\n'));
        Assert.AreEqual(0.6f, reloaded.WaterTransparency!.Value, 0.0001f);

        var water = stage.WaterY!.Value;
        var floor = (float)StageBeach.FloorY(water);
        var beach = new StageBeach(stage.Terrain, stage.IslandAt(0), water);
        var outer = beach.Quads(stage, floor)
            .SelectMany(q => new[] { q.A, q.B, q.C, q.D })
            .Where(p => p.X == beach.Width)
            .ToArray();
        Assert.IsTrue(outer.Length > 0);
        foreach (var p in outer)
            Assert.AreEqual(floor, p.Y, 0.1f);
    }

    [TestMethod]
    public void SeabedAndDrowningDepthRoundTrip()
    {
        var stage = StageLoader.FromLines(
            "water-depth",
            [
                "scenery(island,beach)",
                "island(-2000,-2000,0,2000)",
                "sealevel(-350)",
                "seabed(2500)",
                "drowndepth(700)"
            ]
        );
        var water = stage.WaterY!.Value;
        Assert.AreEqual(water + 2500, stage.SeabedFloorYFor(water));
        Assert.AreEqual(water + 700, stage.DrowningYFor(water));
        Assert.AreEqual(2500, stage.EffectiveSeabedDepth);

        using var writer = new StringWriter();
        stage.WriteTerrain(writer);
        var reloaded = StageLoader.FromLines("water-depth", writer.ToString().Split('\n'));
        Assert.AreEqual(2500, reloaded.SeabedDepth);
        Assert.AreEqual(700, reloaded.DrownDepth);
    }

    [TestMethod]
    public void SculptedShoreMeetsTheSeabedFloorWithoutACollisionStep()
    {
        var stage = StageLoader.FromLines(
            "sculpted-shore",
            [
                "scenery(island,beach)",
                "island(-2000,-2000,0,2000)",
                "sealevel(-350)"
            ]
        );
        stage.Terrain.Sculpt(TerrainBrush.Lower, 0, 1000, 900, 600, 0);
        var bounds = stage.IslandAt(0);
        var sea = stage.WaterY!.Value;
        var beach = new StageBeach(stage.Terrain, bounds, sea);
        var outer = (FixedMathSharp.Fixed64)((int)bounds.Z + beach.Width - 1);
        var y = (float)stage.OffshoreY(outer, (FixedMathSharp.Fixed64)1000, out _);
        Assert.AreEqual((float)StageBeach.FloorY(sea), y, 0.5f);
    }

    [TestMethod]
    public void LoweringOverlappingShoreAtOuterEdgeKeepsTheEntireStroke()
    {
        var stage = StageLoader.FromLines(
            "test",
            ["scenery(island,beach)", "island(-3000,-2000,0,2000)",
                "island(7000,-2000,9500,2000)", "island(40000,0,42000,2000)"]
        );
        var beach = new StageBeach(stage.Terrain, stage.IslandAt(0), 600);
        int x = beach.Width;
        Assert.AreEqual(5000, x);
        var other = new StageBeach(stage.Terrain, stage.IslandAt(1), 600);
        var start = stage.TerrainSurfaceY(x, 0);
        Assert.IsTrue(stage.BrushTerrain(TerrainBrush.Lower, x, 0, 1500, 2000, 0));
        Assert.IsTrue(stage.BrushTerrain(TerrainBrush.Lower, x, 0, 1500, 2000, 0));
        Assert.AreEqual(1600f, stage.TerrainSurfaceY(x, 0), 0.02f);

        foreach (var shore in new[] { beach, other })
        {
            var vertices = shore.Quads(stage).SelectMany(q => new[] { q.A, q.B, q.C, q.D })
                .Where(p => p.X == x && p.Z == 0).ToArray();
            Assert.IsTrue(vertices.Length > 0);
            foreach (var p in vertices)
                Assert.AreEqual(1600f, p.Y, 0.02f);
        }

        Assert.AreEqual(1600f, stage.TerrainSurfaceY(25000, 0));
    }

    [TestMethod]
    public void SubmergedBrushTargetsWaterFromAboveAndSeabedFromBelow()
    {
        var stage = StageLoader.FromLines("test", ["scenery(island,beach)", "island(-2000,-2000,0,2000)"]);
        stage.BrushTerrain(TerrainBrush.Lower, 0, 0, 3000, 1600, 0);
        Assert.IsTrue(stage.Terrain.Raycast(new(-600, 0, 0), new(1, 1, 0), default, out var top, stage.TerrainSurfaceY, 600));
        Assert.AreEqual(0f, top.X, 0.05f);
        Assert.AreEqual(600f, top.Y, 0.05f);
        Assert.IsTrue(stage.Terrain.Raycast(new(0, 800, 0), new(0, 1, 0), default, out var below, stage.TerrainSurfaceY, 600));
        Assert.AreEqual(1850f, below.Y, 0.05f);
        Assert.IsTrue(
            stage.Terrain.Raycast(
                new(6100, 0, 1500),
                new(-1, 1, 0),
                new(-7000, -7000, 5000, 7000),
                out var edge,
                stage.TerrainSurfaceY,
                600
            )
        );
        Assert.AreEqual(4500f, edge.X, 0.05f);
        Assert.AreEqual(1600f, edge.Y, 0.05f);
    }

    [TestMethod]
    public void SculptedIslandAndBeachShareEveryBorderSegment()
    {
        var stage = StageLoader.FromLines(
            "test",
            ["scenery(island,beach)", "island(-2175,-1329,3701,4512)",
                "island(10100,21,13000,3050)"]
        );
        stage.BrushTerrain(TerrainBrush.Lake, 3700, 0, 1800, 100, -1100);
        stage.BrushTerrain(TerrainBrush.Sand, -2100, 500, 1400, 100, 0);
        var box = stage.IslandAt(0);
        var beach = new StageBeach(stage.Terrain, box, 600);
        var shore = beach.Quads(stage).SelectMany(q => new[] { (q.A, q.B), (q.C, q.D), (q.A, q.C), (q.B, q.D) }).ToHashSet();
        double area = 0;

        foreach (var (a, b, c) in beach.LandTriangles(stage, stage.SandMap))
        {
            area += Math.Abs((double)(b.X - a.X) * (c.Z - a.Z) - (double)(c.X - a.X) * (b.Z - a.Z)) / 2;

            foreach (var (p, q) in new[] { (a, b), (b, c), (c, a) })
            {
                Assert.IsTrue(p.X >= box.X && p.X <= box.Z && p.Z >= box.Y && p.Z <= box.W);
                if ((p.X == q.X && (p.X == box.X || p.X == box.Z))
                    || (p.Z == q.Z && (p.Z == box.Y || p.Z == box.W)))
                    Assert.IsTrue(shore.Contains((p, q)) || shore.Contains((q, p)), $"{p} to {q}");
            }
        }

        Assert.AreEqual((double)(box.Z - box.X) * (box.W - box.Y), area, 1);
    }

    [TestMethod]
    public void ShorePaintSurvivesStageCodeAndPackingWithoutChangingHeight()
    {
        var stage = StageLoader.FromLines("test", ["scenery(island,beach)", "terrain(0,0,-400)"]);
        var heights = stage.TerrainData!;
        Assert.IsTrue(stage.BrushTerrain(TerrainBrush.Sand, 0, 0, 1500, 100, 0));
        Assert.IsTrue(stage.BrushTerrain(TerrainBrush.Ground, 3000, 0, 1500, 100, 0));
        Assert.AreEqual((byte)255, stage.SandMap.PaintAlpha(new(0, 0, 0), 0));
        Assert.AreEqual((byte)0, stage.SandMap.PaintAlpha(new(3000, 0, 0), 255));
        Assert.IsTrue(stage.SandMap.PaintAlpha(new(1000, 0, 0), 0) is > 0 and < 255);
        CollectionAssert.AreEqual(heights, stage.TerrainData!);
        var packed = TightPack.TightPackSerializer.Deserialize<StageLoader>(TightPack.TightPackSerializer.Serialize(stage))!;
        CollectionAssert.AreEqual(stage.SandMapData!, packed.SandMapData!);
        using var writer = new StringWriter();
        packed.WriteTerrain(writer);
        var code = StageSourceMerge.Apply("nlaps(1)", "nlaps(1)", "nlaps(1)\n" + writer);
        var loaded = StageLoader.FromLines("test", code.Split('\n'));
        CollectionAssert.AreEqual(stage.SandMapData!, loaded.SandMapData!);
        Assert.IsTrue(loaded.BrushTerrain(TerrainBrush.Reset, 0, 0, 500, 100, 0));
        Assert.AreEqual((byte)79, loaded.SandMap.PaintAlpha(new(0, 0, 0), 79));
        CollectionAssert.AreEqual(heights, loaded.TerrainData!);
    }

    [TestMethod]
    public void PaintingFlatGroundSplitsTheSurfaceAndPolygonsAtPaintNodes()
    {
        var stage = StageLoader.FromLines("test", ["sandmap(0,0,100)"]);
        Assert.IsNull(stage.TerrainData);
        Assert.IsTrue(stage.Terrain.Quads(default, stage.SandMap).Any(q => q.A.X == 0 && q.A.Z == 0));
        var points = new List<System.Numerics.Vector3>();
        Assert.IsTrue(
            TerrainDrape.Project(
                stage.Terrain,
                new(-800, 250, -800),
                new(1200, 250, 0),
                new(0, 250, 1200),
                points,
                stage.SandMap
            )
        );
        Assert.IsTrue(points.Any(p => stage.SandMap.PaintAlpha(p) == 255));
        Assert.IsTrue(points.All(p => p.Y == 250));
        stage.BrushTerrain(TerrainBrush.Reset, 0, 0, 500, 100, 0);
        Assert.IsNull(stage.SandMapData);
    }

    [TestMethod]
    public void IslandHandlesMoveOnlyTheirOwnEdge()
    {
        System.Numerics.Vector4 bounds = new(-1200, -1800, 1300, 2100);

        for (int edge = 0; edge < 4; edge++)
        {
            var center = IslandGizmo.Center(bounds, edge);
            Assert.AreEqual(bounds[edge], center[edge % 2 * 2]);
            var expected = bounds;
            expected[edge] += 300;
            Assert.AreEqual(expected, IslandGizmo.Resize(bounds, edge, new(-75, 20), new(-0.25f, 0), 1));
            Assert.AreEqual(bounds, IslandGizmo.Resize(bounds, edge, default, new(1, 0), 500));
        }

        Assert.AreEqual(1500f, IslandGizmo.Resize(bounds, 2, new(18, 0), new(0.1f, 0), 500).Z);
        Assert.AreEqual(1299f, IslandGizmo.Resize(bounds, 0, new(4000, 0), new(1, 0), 1).X);
    }

    [TestMethod]
    public void BeachPolygonsFollowBothSlopesAndKeepTheSandMask()
    {
        var points = new List<System.Numerics.Vector4>();
        System.Numerics.Vector4 a = new(-75, 250, 0, 0),
            b = new(0, 275, 0, 100),
            c = new(-75, 250, 500, 0), d = new(0, 325, 500, 200);
        TerrainDrape.ProjectBeach(new(-200, 250, -500), new(500, 250, -500), new(-200, 250, 1500), a, b, c, points);
        TerrainDrape.ProjectBeach(new(-200, 250, -500), new(500, 250, -500), new(-200, 250, 1500), d, c, b, points);
        double area = 0;

        for (int i = 0; i < points.Count; i += 3)
        {
            var u = points[i + 1] - points[i];
            var v = points[i + 2] - points[i];
            area += Math.Abs(u.X * v.Z - u.Z * v.X) / 2;
        }

        Assert.AreEqual(37500d, area, 0.1);
        foreach (var corner in new[] { a, b, c, d })
            Assert.IsTrue(points.Any(p => System.Numerics.Vector4.Distance(p, corner) < 0.01f));
    }

    [TestMethod]
    public void ResizeOneShorePreservesOtherIslandsAndUndoData()
    {
        var stage = StageLoader.FromLines("test", ["scenery(island,beach,1000)"]);
        Assert.IsTrue(stage.ResizeIsland(0, -5000, -5000, 5000, 5000));
        Assert.IsTrue(stage.AddIsland(12000, -5000, 22000, 5000));
        var before = stage.Islands!;
        var depth = stage.OffshoreY(8000, 0, out _);
        Assert.IsTrue(stage.ResizeIsland(0, -5000, -5000, 3000, 5000));
        Assert.AreEqual(5000, before[2]);
        Assert.IsTrue(stage.OutsideIsland(4000, 0));
        Assert.IsTrue(stage.OffshoreY(8000, 0, out _) > depth);
        Assert.IsFalse(stage.ResizeIsland(0, -5000, -5000, 13000, 5000));
        Assert.IsFalse(stage.ResizeIsland(0, 3000, -5000, 3000, 5000));
        Assert.AreEqual(3000, stage.Islands![2]);
        Assert.AreEqual(12000, stage.Islands[4]);
        using var writer = new StringWriter();
        stage.WriteTerrain(writer);
        CollectionAssert.AreEqual(stage.Islands, StageLoader.FromLines("test", writer.ToString().Split('\n')).Islands!);
    }

    [TestMethod]
    public void OverlappingBeachesShareWaterAndUseTheShallowerDepth()
    {
        var stage = StageLoader.FromLines(
            "test",
            ["scenery(island,beach)",
                "island(-2000,-2000,0,2000)", "island(6125,-1750,8125,2250)"]
        );
        var cells = Enumerable.Range(0, 2).SelectMany(i =>
            new StageBeach(stage.Terrain, stage.IslandAt(i), 600).Quads(stage)).ToArray();

        for (int x = 25; x < 6125; x += 100)
        {
            var q = cells.Single(q => x >= q.A.X && x < q.D.X && 10 >= q.A.Z && 10 < q.D.Z);
            foreach (var p in new[] { q.A, q.B, q.C, q.D })
                Assert.AreEqual((float)stage.OffshoreY((int)p.X, (int)p.Z, out _), p.Y, 0.01f);
        }
    }

    [TestMethod]
    public void BeachStrokeChangesPickingMeshAndCollisionTogether()
    {
        var stage = StageLoader.FromLines("test", ["scenery(island,beach,1000)", "island(-2100,-1700,75,1700)"]);
        float start = stage.TerrainSurfaceY(3500, 0);
        Assert.IsTrue(start > 250);
        stage.Terrain.Sculpt(TerrainBrush.Raise, 3500, 0, 900, 200, 0, stage.TerrainSurfaceY);
        Assert.AreEqual(start - 200, stage.TerrainSurfaceY(3500, 0), 0.02f);
        var beach = new StageBeach(stage.Terrain, stage.IslandAt(0), 600, 1000);
        var point = beach.Quads().First(q => q.A.X == 3500 && q.A.Z == 0).A;
        Assert.IsTrue(stage.Terrain.Raycast(new(3500, -1000, 0), new(0, 1, 0), default, out var hit, stage.TerrainSurfaceY));
        Assert.AreEqual(point.Y, hit.Y, 0.05f);
        stage.Terrain.Sculpt(TerrainBrush.Flatten, 3500, 0, 900, 2000, 0, stage.TerrainSurfaceY);
        Assert.AreEqual(250f, stage.TerrainSurfaceY(3500, 0), 0.51f);
    }

    [TestMethod]
    public void SeparateIslandsKeepTheFreewayAndChannelOverWater()
    {
        var stage = StageLoader.FromLines(
            "test",
            ["scenery(island,beach,0,11)",
                "island(-23500,-24000,23000,14000)", "island(38000,-5500,54500,15000)"]
        );
        Assert.AreEqual(2, stage.IslandCount);
        Assert.IsFalse(stage.OutsideIsland(0, 0));
        Assert.IsFalse(stage.OutsideIsland(42404, 4691));
        Assert.IsTrue(stage.OutsideIsland(0, 36520));
        Assert.IsTrue(stage.OutsideIsland(30500, 4691));
        Assert.IsTrue(stage.OffshoreY(30500, 4691, out _) > 600);
        Assert.IsFalse(stage.AddIsland(-200, -200, 200, 200));
        var packed = TightPack.TightPackSerializer.Deserialize<StageLoader>(TightPack.TightPackSerializer.Serialize(stage))!;
        CollectionAssert.AreEqual(stage.Islands!, packed.Islands!);
        using var writer = new StringWriter();
        packed.WriteTerrain(writer);
        var text = StageSourceMerge.Apply("nlaps(1)", "nlaps(1)", "nlaps(1)\n" + writer);
        CollectionAssert.AreEqual(stage.Islands!, StageLoader.FromLines("test", text.Split('\n')).Islands!);
        var tiles = OceanTiles.Build(stage, 0).ToArray();
        int Count(float x, float z) => tiles.Count(t => x > t.X && x < t.Z && z > t.Y && z < t.W);
        Assert.AreEqual(0, Count(0, 0));
        Assert.AreEqual(0, Count(42404, 4691));
        Assert.AreEqual(1, Count(30500, 4691));
        Assert.AreEqual(1, Count(0, 36520));
        var ocean = StageLoader.FromLines("test", ["scenery(ocean)"]);
        Assert.IsTrue(ocean.OutsideIsland(0, 0));
        Assert.AreEqual(600, ocean.WaterY);
        Assert.AreEqual(1, OceanTiles.Build(ocean, 0).Count());
    }

    [TestMethod]
    public void LivePolygonCoverageUsesMovedAndScaledPiecesWithoutModifyingSavedBounds()
    {
        var mesh = new Rad3d(
            [new Rad3dPoly(
                default,
                null,
                PolyType.Flat,
                null,
                0,
                [new(300, 0, 400), new(0, 0, 100), new(100, 0, 0)],
                [0, 1, 2]
            )],
            false,
            "road"
        );
        var stage = new StageLoader();
        var piece = new PiecePlacement(PiecePlacementType.CollisionObject, mesh, new(25000, 250, -31000), f64Euler.Identity);
        stage.pieces.Add(piece);
        var saved = stage.PolysBounds();
        Assert.AreEqual((24500, 1000, -31500, 1000), saved);
        var moved = piece with { Position = new(-15000, 250, 18000), UniformScale = 2 };
        var wall = piece with { IsWall = true };
        Assert.AreEqual((-16000, 22000, -3000, 22000), stage.PolysBounds(-6000, 6000, -3000, 3000, [moved, wall]));
        Assert.AreEqual(saved, stage.PolysBounds());
        stage.FlatIsland = true;
        Assert.AreEqual((-19000, 29000, -10000, 32000), stage.PolysBounds(100, 0, 100, 0, [moved]));
        Assert.AreEqual((-6000, 12000, -3000, 6000), stage.PolysBounds(-6000, 6000, -3000, 3000, [moved]));
    }

    [TestMethod]
    public void DraftKeepsIndependentEditsAndDetectsConflicts()
    {
        const string baseline = "name(stage)\nswapRotY()";
        const string next = "name(stage)\nscenery(island)\nswapRotY()";
        Assert.IsTrue(StageSourceMerge.TrySyncTerrain("name(edit)\nswapRotY()", baseline, baseline, next, out var updated));
        Assert.AreEqual("name(edit)\nscenery(island)\nswapRotY()", updated);
        Assert.IsFalse(StageSourceMerge.TrySyncTerrain("scenery(classic)\n" + baseline, baseline, baseline, next, out _));
        Assert.IsTrue(StageSourceMerge.TrySyncTerrain(updated, next, next, baseline, out var removed));
        Assert.AreEqual("name(edit)\nswapRotY()", removed);
    }

    [TestMethod]
    public void DraftAndStageRoundTrip()
    {
        const string baseline = "nlaps(10)\nsoundtrack(custom,30.mp3)\nswapRotY()";
        var stage = StageLoader.FromLines("test", baseline.Split('\n'));
        Assert.IsNull(stage.WaterY);
        stage.FlatIsland = true;
        stage.SeaLevel = -200;
        stage.ShallowWater = new(80, 190, 195);
        stage.DeepWater = new(35, 75, 140);
        stage.SandColor = new(195, 110, 75);
        stage.Terrain.Sculpt(TerrainBrush.Lake, -500, 500, 1800, 100, -900);
        var writer = new StringWriter();
        stage.WriteTerrain(writer);
        var next = baseline.Replace("swapRotY()", writer + "swapRotY()");
        string source = StageSourceMerge.Apply(baseline, baseline, next);
        var loaded = StageLoader.FromLines("test", source.Split('\n'));
        Assert.IsTrue(loaded.FlatIsland);
        Assert.AreEqual(450, loaded.WaterY);
        CollectionAssert.AreEqual(stage.TerrainData!, loaded.TerrainData!);
        var packed = TightPack.TightPackSerializer.Deserialize<StageLoader>(TightPack.TightPackSerializer.Serialize(loaded))!;
        CollectionAssert.AreEqual(loaded.TerrainData!, packed.TerrainData!);
        Assert.AreEqual(GameplayIdentity.Stage(loaded), GameplayIdentity.Stage(packed));
        var (text, _) = StageCode.Reconstruct(packed);
        var rebuilt = StageLoader.FromLines("test", text.Split('\n'));
        Assert.IsTrue(rebuilt.FlatIsland);
        Assert.AreEqual(450, rebuilt.WaterY);
        Assert.AreEqual(stage.ShallowWater, rebuilt.ShallowWater);
        Assert.AreEqual(stage.DeepWater, rebuilt.DeepWater);
        Assert.AreEqual(stage.SandColor, rebuilt.SandColor);
        var identity = GameplayIdentity.Stage(rebuilt);
        rebuilt.SandColor = null;
        Assert.AreEqual(identity, GameplayIdentity.Stage(rebuilt));
        rebuilt.DeepWater = null;
        rebuilt.ShallowWater = null;
        Assert.AreEqual(identity, GameplayIdentity.Stage(rebuilt));
        CollectionAssert.AreEqual(stage.TerrainData!, rebuilt.TerrainData!);
        Assert.AreEqual(1150f, loaded.Terrain.SurfaceY(-500, 500), 0.01f);
        var restored = StageLoader.FromLines("test", StageSourceMerge.Apply(source, next, baseline).Split('\n'));
        Assert.IsNull(restored.WaterY);
        Assert.AreEqual(0, restored.Terrain.Count);
    }

    [TestMethod]
    public void MeshMatchesContactAndPickingOnBothTriangles()
    {
        var terrain = StageTerrain.Unpack([-1, -1, 100, 0, -1, 200, -1, 0, 300, 0, 0, 600]);
        var quad = terrain.Quads(default).Single(q => q.A.X == -500 && q.A.Z == -500);

        foreach (var center in new[] { (quad.A + quad.B + quad.C) / 3, (quad.B + quad.C + quad.D) / 3 })
        {
            Assert.AreEqual(center.Y, terrain.SurfaceY(center.X, center.Z), 0.01f);
            Assert.IsTrue(
                terrain.Raycast(
                    center - new System.Numerics.Vector3(100, 1000, 0),
                    new(0.1f, 1, 0),
                    default,
                    out var hit
                )
            );
            Assert.AreEqual(center.Y, hit.Y, 0.01f);
        }
    }

    [TestMethod]
    public void BeachAngleControlsRunIndependentlyOfFlatExtension()
    {
        var stage = StageLoader.FromLines("test", ["scenery(island,beach,1500,10)"]);
        Assert.AreEqual(10, stage.BeachAngle);
        using var writer = new StringWriter();
        stage.WriteTerrain(writer);
        Assert.AreEqual("scenery(island,beach,1500,10)", writer.ToString().Trim());
        StageBeach Make(int angle) => new(stage.Terrain, new(-1000, -1000, 1000, 1000), 600, stage.BeachExtension, angle);
        var gentle = Make(10);
        var steep = Make(45);
        Assert.IsTrue(gentle.Width > steep.Width);
        Assert.AreEqual(250f, (float)gentle.SurfaceY(3200, 0, out _));
        Assert.AreEqual(250f, (float)steep.SurfaceY(3200, 0, out _));
        float rise = (float)(gentle.SurfaceY(5500, 0, out _) - gentle.SurfaceY(5000, 0, out _));
        Assert.AreEqual(500f * MathF.Tan(MathF.PI / 18), rise, 0.1f);
        Assert.IsTrue(steep.SurfaceY(5000, 0, out _) > 600);
        Assert.IsTrue(gentle.SurfaceY(5000, 0, out _) < 600);
        Assert.AreEqual(6500, Make(0).Width);
    }

    [TestMethod]
    public void ExtendedBeachMatchesTheBorderAndMovesTheSlope()
    {
        var stage = StageLoader.FromLines("test", ["scenery(island,beach,3250)"]);
        Assert.AreEqual(3250, stage.BeachExtension);
        using var writer = new StringWriter();
        stage.WriteTerrain(writer);
        Assert.AreEqual("scenery(island,beach,3250)", writer.ToString().Trim());
        var bounds = new System.Numerics.Vector4(-875, -625, 1150, 1425);
        var beach = new StageBeach(stage.Terrain, bounds, 600, stage.BeachExtension);
        Assert.AreEqual((byte)0, beach.SandWeight(new(1150, 250, 0)));
        Assert.AreEqual((byte)255, beach.SandWeight(new(8150, 250, 0)));
        Assert.AreEqual(
            new StageBeach(stage.Terrain, bounds, 600).SandWeight(new(2800, 250, 0)),
            beach.SandWeight(new(6050, 250, 0))
        );
        Assert.AreEqual(250f, (float)beach.SurfaceY(5150, 0, out _));
        Assert.IsTrue(beach.SurfaceY(8150, 0, out _) > 600);
        var edges = beach.Quads().SelectMany(q => new[] { (q.A, q.B), (q.C, q.D), (q.A, q.C), (q.B, q.D) }).ToHashSet();
        foreach (var (a, b) in beach.Border())
            Assert.IsTrue(edges.Contains((a, b)) || edges.Contains((b, a)));

        stage.Terrain.Sculpt(TerrainBrush.Raise, 1150, 250, 1400, 400, 0);

        foreach (var (a, b) in beach.Border())
        {
            var p = (a + b) / 2;
            Assert.AreEqual(
                stage.Terrain.SurfaceY(p.X, p.Z),
                (stage.Terrain.SurfaceY(a.X, a.Z) + stage.Terrain.SurfaceY(b.X, b.Z)) / 2,
                0.01f
            );
        }
    }

    [TestMethod]
    public void BeachIsOptionalAndFollowsRenderedTriangles()
    {
        var stage = StageLoader.FromLines("test", ["scenery(island)"]);
        Assert.IsFalse(stage.Beach);
        stage.Beach = true;
        using var writer = new StringWriter();
        stage.WriteTerrain(writer);
        var loaded = StageLoader.FromLines("test", writer.ToString().Split('\n'));
        Assert.IsTrue(loaded.Beach);
        var beach = new StageBeach(loaded.Terrain, new(-1200, -1800, 1000, 1300), 600);
        Assert.AreEqual(250f, (float)beach.SurfaceY(1500, 0, out _));
        Assert.IsTrue(beach.SurfaceY(3800, 0, out _) > 250);
        Assert.IsTrue(beach.SurfaceY(5500, 0, out _) > 600);
        foreach (var (a, b, c, d) in beach.Quads())
        foreach (var p in new[] { (a + b + c) / 3, (b + c + d) / 3 })
            Assert.AreEqual(p.Y, (float)beach.SurfaceY((FixedMathSharp.Fixed64)p.X, (FixedMathSharp.Fixed64)p.Z, out _), 0.02f);
    }

    [TestMethod]
    public void GroundPolygonFollowsBothHalvesOfEveryCellWithoutChangingItsFootprint()
    {
        var land = StageTerrain.Unpack([-1, 0, 175, 0, 0, -350, 1, 1, 125]);
        var points = new List<System.Numerics.Vector3>();
        Assert.IsFalse(TerrainDrape.Project(land, new(2000, 250, 0), new(2200, 250, 0), new(2000, 250, 200), points));
        Assert.IsTrue(TerrainDrape.Project(land, new(-800, 250, -600), new(950, 250, -600), new(50, 250, 850), points));
        double area = 0;

        for (int i = 0; i < points.Count; i += 3)
        {
            var a = points[i];
            var b = points[i + 1];
            var c = points[i + 2];
            var center = (a + b + c) / 3;
            Assert.AreEqual(land.SurfaceY(center.X, center.Z), center.Y, 0.01f);
            area += Math.Abs(System.Numerics.Vector3.Cross(b - a, c - a).Y) / 2;
        }

        Assert.AreEqual(1750 * 1450 / 2.0, area, 1.0);
    }

    [TestMethod]
    public void BrushAndUndoData()
    {
        var terrain = new StageTerrain();
        void Stamp(TerrainBrush brush) => terrain.Sculpt(brush, 0, 0, 500, 100, 0);
        Stamp(TerrainBrush.Raise);
        var data = terrain.Pack();
        Stamp(TerrainBrush.Smooth);
        Assert.AreEqual(0, terrain.Count);
        Stamp(TerrainBrush.Lower);
        Assert.AreEqual(-100, terrain.Height(0, 0));
        Stamp(TerrainBrush.Flatten);
        Assert.AreEqual(0, terrain.Count);
        Assert.AreEqual(100, StageTerrain.Unpack(data).Height(0, 0));
    }

    [TestMethod]
    public void ThreeQuarterWaterline()
    {
        bool Wet(int y) => StageTerrain.Submerged(
            new(0, y, 0),
            f64Euler.Identity,
            new(-60, -100, -150),
            new(60, 100, 150),
            600
        );

        Assert.IsFalse(Wet(649));
        Assert.IsTrue(Wet(650));
    }
}
