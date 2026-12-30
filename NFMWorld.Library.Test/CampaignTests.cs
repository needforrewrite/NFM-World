using NFMWorldLibrary;
using NFMWorldLibrary.Campaigns;
using NFMWorldLibrary.Content;
using NFMWorldLibrary.Multiplayer;
using NFMWorldLibrary.Radpack;

namespace NFMWorld.Library.Test;

[TestClass]
public class CampaignTests
{
    private static readonly string Data = Path.Combine(AppContext.BaseDirectory, "data");

    private static CampaignDefinition Read(string id)
        => CampaignDefinition.Parse(id, File.ReadAllText(Path.Combine(Data, "campaigns", id + ".txt")));

    private static (string Car, string? Name)[] Lineup(CampaignDefinition c, int stage, string car, int seed)
        => CampaignLineup.Create(c, c.Stages[stage - 1], c.Stages[stage - 1], car, new Random(seed));

    [TestMethod]
    public void Parse_UnknownOrMisplacedDirective_Throws()
    {
        Assert.ThrowsExactly<InvalidDataException>(() => CampaignDefinition.Parse("x", "nope(1)"));
        Assert.ThrowsExactly<InvalidDataException>(() => CampaignDefinition.Parse("x", "boss(nfmm/king)"));
    }

    [TestMethod]
    public void Parse_NamedBoss_KeepsCarAndName()
    {
        var santa = Read("nfm2").Stages[11];

        Assert.AreEqual("nfmm/masheen", santa.Ai.Boss);
        Assert.AreEqual("S A N T A", santa.Ai.BossName);
    }

    [TestMethod]
    [DataRow("nfm1", 11)]
    [DataRow("nfm2", 17)]
    public void Bundled_ReferencesShippedContent(string id, int stages)
    {
        var campaign = Read(id);

        Assert.HasCount(stages, campaign.Stages);

        foreach (var stage in campaign.Stages)
            Assert.IsTrue(File.Exists(Path.Combine(Data, "stages", stage.Stage + ".txt")), stage.Stage);

        foreach (var car in campaign.Roster)
        {
            var name = car["nfmm/".Length..];
            Assert.IsTrue(File.Exists(Path.Combine(Data, "models", "nfmm", "cars", name + ".rad")), car);
        }
    }

    [TestMethod]
    public void Lineup_FirstStage_PutsBossLastWithinPool()
    {
        var c = Read("nfm1");

        for (var seed = 0; seed < 200; seed++)
        {
            var lineup = Lineup(c, 1, "nfmm/2000tornados", seed);
            var cars = lineup.Select(e => e.Car).ToArray();

            Assert.HasCount(4, cars.Distinct().ToArray());
            Assert.AreEqual("nfmm/maxrevenge", cars[^1]);
            Assert.DoesNotContain("nfmm/2000tornados", cars);
            Assert.IsTrue(cars.All(car => c.Roster.ToList().IndexOf(car) <= 5 && !c.AiExcluded.Contains(car)));
        }
    }

    [TestMethod]
    public void Lineup_PlayerDrivesBoss_BossAbsent()
    {
        var c = Read("nfm1");

        for (var seed = 0; seed < 200; seed++)
        {
            var cars = Lineup(c, 1, "nfmm/maxrevenge", seed).Select(e => e.Car).ToArray();

            Assert.HasCount(4, cars.Distinct().ToArray());
            Assert.DoesNotContain("nfmm/maxrevenge", cars);
        }
    }

    [TestMethod]
    public void Lineup_GuaranteesAndNamedBoss()
    {
        var c = Read("nfm2");

        for (var seed = 0; seed < 200; seed++)
        {
            var gunrun = Lineup(c, 14, "nfmm/2000tornados", seed).Select(e => e.Car).ToArray();
            Assert.Contains("nfmm/audir8", gunrun);
            Assert.Contains("nfmm/mustang", gunrun);
            Assert.HasCount(6, gunrun.Distinct().ToArray());

            var santa = Lineup(c, 12, "nfmm/2000tornados", seed)[^1];
            Assert.AreEqual(("nfmm/masheen", "S A N T A"), santa);
        }
    }

    [TestMethod]
    public void Drivers_CarParametersOverrideStage_AndAnotherAiStartsClean()
    {
        var stage = CampaignDefinition.Parse(
            "x",
            """
            name(X)
            roster(a,b,c)
            startcars(a)
            startstages(s)
            stage(s)
            gamemode(nfmm/pvp)
            opponents(1)
            pool(a,c)
            weighting(1,10,10,0.8)
            aiparam(hunt,off)
            aiparam(camp,1,2,3;4,5,6)
            carparam(b,hunt,always)
            carai(c,el_stupido)
            """
        ).Stages[0];

        Assert.AreEqual("off", stage.Drivers.For("a").Parameters["hunt"]);
        Assert.AreEqual("1,2,3;4,5,6", stage.Drivers.For("a").Parameters["camp"]);
        Assert.AreEqual("always", stage.Drivers.For("b").Parameters["hunt"]);
        Assert.AreEqual("el_stupido", stage.Drivers.For("c").Id);
        Assert.IsEmpty(stage.Drivers.For("c").Parameters);
    }

    [TestMethod]
    [DataRow("nfm1")]
    [DataRow("nfm2")]
    public void Serialize_RoundTrips(string id)
    {
        var text = Read(id).Serialize();

        Assert.AreEqual(text, CampaignDefinition.Parse(id, text).Serialize());
    }

    private static CampaignDefinition Custom(Func<CampaignDefinition, CampaignDefinition>? change = null)
    {
        var campaign = Read("nfm1") with { Id = CampaignDefinition.CustomPrefix + new string('a', 32), Bundled = false };

        return change?.Invoke(campaign) ?? campaign;
    }

    [TestMethod]
    public void Serialize_KeepsFreeTextAndCustomId()
    {
        var source = Custom(c => c with
        {
            Name = "A (b), c",
            Description = "One, two (three)",
            Stages = [c.Stages[0] with { Title = "Home (1), again" }, .. c.Stages.Skip(1)]
        });

        var read = CampaignDefinition.Parse("file", source.Serialize());

        Assert.AreEqual(source.Id, read.Id);
        Assert.IsFalse(read.Bundled);
        Assert.AreEqual(source.Name, read.Name);
        Assert.AreEqual(source.Description, read.Description);
        Assert.AreEqual(source.Stages[0].Title, read.Stages[0].Title);
    }

    [TestMethod]
    public void Serialize_EmptyDraft_LoadsAgainAndIsInvalid()
    {
        var empty = new CampaignDefinition(CampaignDefinition.CustomPrefix + new string('b', 32), "", [], [], [], [], [])
        {
            Bundled = false
        };

        var read = CampaignDefinition.Parse("file", empty.Serialize());

        Assert.IsEmpty(read.Stages);
        Assert.IsNotEmpty(CampaignValidator.Validate(read));
    }

    [TestMethod]
    public void Validate_ReportsBrokenStages()
    {
        var bundled = Read("nfm1");
        Assert.IsEmpty(CampaignValidator.Validate(bundled));
        Assert.IsEmpty(CampaignValidator.Validate(Read("nfm2")));

        var first = bundled.Stages[0];
        var broken = Custom(c => c with
        {
            Stages =
            [
                first with
                {
                    Gamemode = "nfmm/rocket",
                    UnlocksStages = [],
                    Ai = first.Ai with { Weakest = first.Ai.Strongest, Strongest = first.Ai.Weakest }
                },
                c.Stages[1] with { UnlocksStages = [] }
            ]
        });

        var errors = string.Join("\n", CampaignValidator.Validate(broken));

        StringAssert.Contains(errors, "Stage 1: Rocket takes no opponents.");
        StringAssert.Contains(errors, "Stage 1: the weakest pool car");
        StringAssert.Contains(errors, "Stage 2 can never be unlocked.");
    }

    [TestMethod]
    public void Lineup_ShortRoster_OnlyRosterCars()
    {
        var c = Read("nfm1");
        var roster = c.Roster.Take(8).ToArray();
        var stage = c.Stages[0] with
        {
            Ai = c.Stages[0].Ai with { Boss = roster[^1], Weakest = roster[0], Strongest = roster[^1] }
        };
        var small = c with { Roster = roster, AiExcluded = [], Stages = [stage] };

        for (var seed = 0; seed < 200; seed++)
        {
            var cars = Lineup(small, 1, roster[0], seed).Select(e => e.Car).ToArray();

            Assert.HasCount(4, cars.Distinct().ToArray());
            Assert.IsTrue(cars.All(roster.Contains));
        }
    }

    [TestMethod]
    public void Package_RoundTripsTheText()
    {
        var campaign = Custom();
        var bytes = CampaignPackage.Serialize(campaign, campaign.Name, null);

        var package = (RadpackCampaign)RadpackSerializer.Deserialize(bytes);

        Assert.AreEqual(campaign.Serialize(), package.Text);
        Assert.AreEqual(RadpackType.Campaign, package.Metadata.Type);
    }

    [TestMethod]
    public void Gamemode_LoadsFromAPublishedPackage()
    {
        var root = Path.Combine(Path.GetTempPath(), "nfmw-content-cache-tests");
        ContentCache.MountAt(root);
        var assembly = File.ReadAllBytes(Path.Combine(Data, "gamemodes", "nfmm", "pvp", "gamemode.dll"));
        var bytes = PluginPackage.Serialize(AssetKind.Gamemode, "pvp", null, assembly);
        var hash = ContentHashes.Of(bytes);
        File.WriteAllBytes(Path.Combine(root, hash), bytes);

        var factory = GamemodeFactory.Create(RadpackReader.ArchivePrefix + hash);

        Assert.IsNotNull(factory);
        factory.End();
    }

    [TestMethod]
    public void RunFeats_DescribeFirstWinsOnly_AndSkipRunsBegunBeforeTracking()
    {
        var c = Read("nfm1");
        var progress = new CampaignProgress();
        progress.RecordWin(c, c.Stages[0].Stage, "nfmm/nimi", 0);
        progress.RecordWin(c, c.Stages[0].Stage, "nfmm/king", 3);
        Assert.AreEqual(new CampaignRunFeats(true, true, "nfmm/nimi"), progress.RunFeats(c));

        progress.RecordWin(c, c.Stages[1].Stage, "nfmm/king", 2);
        Assert.AreEqual(new CampaignRunFeats(false, false, null), progress.RunFeats(c));

        progress.NewRun(c.Id);
        Assert.IsNull(progress.RunFeats(c));
        progress.RecordWin(c, c.Stages[0].Stage, "nfmm/formula7", 0);
        Assert.AreEqual(new CampaignRunFeats(true, true, "nfmm/formula7"), progress.RunFeats(c));

        // A save from before tracking has wins but no cars.
        var old = new CampaignProgress { Campaigns = { [c.Id] = new CampaignSave { Won = [c.Stages[0].Stage] } } };
        old.RecordWin(c, c.Stages[1].Stage, "nfmm/nimi", 0);
        Assert.IsNull(old.RunFeats(c));
    }

    [TestMethod]
    public void Progress_WinsUnlockAndCompleteOnce()
    {
        var c = Read("nfm1");
        var progress = new CampaignProgress();

        progress.RecordWin(c, c.Stages[0].Stage, c.StartingCars[0], 0);
        var win = progress.RecordWin(c, c.Stages[1].Stage, c.StartingCars[0], 0);
        CollectionAssert.AreEqual(new[] { c.Stages[2].Stage }, win.Stages);
        CollectionAssert.AreEqual(new[] { "nfmm/maxrevenge" }, win.Cars);

        Assert.IsTrue(progress.RecordWin(c, c.Stages[^1].Stage, c.StartingCars[0], 0).CompletedRun);
        Assert.IsFalse(progress.RecordWin(c, c.Stages[^1].Stage, c.StartingCars[0], 0).CompletedRun);

        progress.NewRun(c.Id);
        CollectionAssert.AreEquivalent(c.StartingStages.ToArray(), progress.UnlockedStages(c).ToArray());
        CollectionAssert.AreEquivalent(c.StartingCars.ToArray(), progress.UnlockedCars(c).ToArray());
    }
}
