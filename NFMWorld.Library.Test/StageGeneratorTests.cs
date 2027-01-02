using NFMWorldLibrary;
using NFMWorldLibrary.Rad;
using NFMWorldLibrary.StageGeneration;

namespace NFMWorld.Library.Test;

[TestClass]
[DoNotParallelize]
public class StageGeneratorTests
{
    [TestMethod]
    [DataRow(StageGenerationSize.Small, 42)]
    [DataRow(StageGenerationSize.Medium, 101)]
    [DataRow(StageGenerationSize.Large, 42)]
    public void SeededCircuitLoadsWithStockPieces(StageGenerationSize size, int seed)
    {
        TheVFS.VFS.MountDirectory(AppContext.BaseDirectory);
        var stock = new Dictionary<string, Rad3d>();
        var options = new StageGenerationOptions(seed, size, Palette: "night");
        var text = StageGenerator.Generate(options);
        Assert.AreEqual(text, StageGenerator.Generate(options));
        var next = StageGenerator.Generate(options with { Seed = seed + 1 });
        Assert.AreNotEqual(text.Split("\n\n", 2)[1], next.Split("\n\n", 2)[1]);
        Assert.AreNotEqual(SkyLine(text), SkyLine(next), "Different seeds should vary the same named palette.");
        var ice = StageGenerator.Generate(options with { Palette = "ice" });
        Assert.AreEqual(
            text.Split("\n\n", 2)[1],
            ice.Split("\n\n", 2)[1],
            "Palette choice should not change placements."
        );
        var stage = StageLoader.FromLines(
            "generated",
            text.Split('\n'),
            (id, _) =>
            {
                if (!stock.TryGetValue(id, out var model))
                    stock.Add(id, model = StockStageParts.Read(id[5..]));

                return model;
            }
        );
        var parts = stage.pieces.Select(piece => piece.Object.FileName).ToList();
        CollectionAssert.IsSubsetOf(
            new[]
        {
            "nfmm/sroad", "nfmm/halfpipe", "nfmm/roblend", "nfmm/rnblend",
            "nfmm/noblend", "nfmm/roadend", "nfmm/takeoff", "nfmm/uphill", "nfmm/uprise", "nfmm/riseroad",
            "nfmm/twister1", "nfmm/twister2", "nfmm/fixpoint"
        },
            parts
        );
        Assert.HasCount(4, stage.pieces.Where(p => p.Type == PiecePlacementType.CheckPoint).ToArray());
        Assert.AreEqual("nfmm/thewall", stage.BorderModel?.FileName);
        Assert.HasCount(4, stage.wallDefs.ToArray());
        Assert.IsTrue(stage.DrawStars);
        Assert.IsTrue(stage.LightsOn);

        static string SkyLine(string source) => source.Split('\n').First(
            line => line.StartsWith("sky(", StringComparison.Ordinal)
        );
    }

    [TestMethod]
    [DataRow("ice", int.MinValue)]
    [DataRow("night", int.MaxValue)]
    public void PaletteVariationKeepsExtremeColorsInRangeAndPaired(string palette, int seed)
    {
        var text = StageGenerator.Generate(new(seed, Palette: palette));
        var colors = text.Split('\n').Skip(2).Take(4).Select(line =>
            line[(line.IndexOf('(') + 1)..^1].Split(',').Select(int.Parse).ToArray()).ToArray();
        foreach (var channel in colors.SelectMany(color => color))
            Assert.IsTrue(channel is >= 0 and <= 255);
        foreach (var pair in colors.Chunk(2))
            Assert.IsTrue(pair[0].Zip(pair[1]).All(channels => Math.Abs(channels.First - channels.Second) <= 30));
    }

    [TestMethod]
    public void LargeDefaultsSpreadSmallRampsAndKeepTheGapLandingClear()
    {
        var text = StageGenerator.Generate(new(42, StageGenerationSize.Large, RoadGaps: 2, FixSections: 0));
        var lines = text.Split('\n');
        var smallRamps = lines.Count(line => line.EndsWith(")pr", StringComparison.Ordinal)
                                             && (line.StartsWith("set(nfmm/ramp30,", StringComparison.Ordinal)
                                                 || line.StartsWith("set(nfmm/cramp35,", StringComparison.Ordinal)
                                                 || line.StartsWith("set(nfmm/sramp22,", StringComparison.Ordinal)
                                                 || line.StartsWith("set(nfmm/offbump,", StringComparison.Ordinal))
        );
        Assert.IsGreaterThanOrEqualTo(6, smallRamps);
        var gaps = 0;

        for (var i = 0; i + 3 < lines.Length; i++)
        {
            if (!lines[i].StartsWith("set(nfmm/roadend,", StringComparison.Ordinal)
                || !lines[i + 1].StartsWith("set(nfmm/takeoff,", StringComparison.Ordinal)
                || !lines[i + 2].StartsWith("set(nfmm/takeoff,", StringComparison.Ordinal)
                || !lines[i + 3].StartsWith("set(nfmm/roadend,", StringComparison.Ordinal))
                continue;
            var launch = ParsePosition(lines[i + 1]);
            var landing = ParsePosition(lines[i + 2]);
            Assert.IsGreaterThanOrEqualTo(10182, Math.Abs(launch.X - landing.X) + Math.Abs(launch.Z - landing.Z));
            gaps++;
        }

        Assert.AreEqual(2, gaps);

        static (int X, int Z) ParsePosition(string line)
        {
            var fields = line.Split(',');

            return (int.Parse(fields[1]), int.Parse(fields[2]));
        }
    }

    [TestMethod]
    public void ZeroFeatureCountsLeavePlainCircuitWithoutWallsOrFixSections()
    {
        var text = StageGenerator.Generate(
            new(
                -9,
                Palette: "day",
                Ramps: 0,
                BigRamps: 0,
                RoadGaps: 0,
                RaisedPairs: 0,
                TwisterPairs: 0,
                Rollercoasters: 0,
                FixSections: 0,
                Walls: false,
                Scenery: 0
            )
        );
        foreach (var feature in new[]
        {
            ")pr", "wallmodel(", "nfmm/roadend", "nfmm/twister", "nfmm/riseroad", "nfmm/uphill", "fix(", "nfmm/tree"
        })
            Assert.IsFalse(text.Contains(feature, StringComparison.Ordinal), feature);
        Assert.AreEqual(4, text.Split('\n').Count(line => line.StartsWith("chk(", StringComparison.Ordinal)));
    }
}
