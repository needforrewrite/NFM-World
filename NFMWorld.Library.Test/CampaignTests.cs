using NFMWorldLibrary;
using NFMWorldLibrary.Campaigns;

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
    public void Progress_WinsUnlockAndCompleteOnce()
    {
        var c = Read("nfm1");
        var progress = new CampaignProgress();

        progress.RecordWin(c, c.Stages[0].Stage);
        var win = progress.RecordWin(c, c.Stages[1].Stage);
        CollectionAssert.AreEqual(new[] { c.Stages[2].Stage }, win.Stages);
        CollectionAssert.AreEqual(new[] { "nfmm/maxrevenge" }, win.Cars);

        Assert.IsTrue(progress.RecordWin(c, c.Stages[^1].Stage).CompletedRun);
        Assert.IsFalse(progress.RecordWin(c, c.Stages[^1].Stage).CompletedRun);

        progress.NewRun(c.Id);
        CollectionAssert.AreEquivalent(c.StartingStages.ToArray(), progress.UnlockedStages(c).ToArray());
        CollectionAssert.AreEquivalent(c.StartingCars.ToArray(), progress.UnlockedCars(c).ToArray());
    }
}
