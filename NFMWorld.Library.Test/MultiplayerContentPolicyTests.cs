using NFMWorldLibrary.Multiplayer;
using NFMWorldLibrary.Radpack;
using NFMWorldLibrary.Util;

namespace NFMWorld.Library.Test;

[TestClass]
public class MultiplayerContentPolicyTests
{
    private static readonly string ArchiveCar = "archive/" + new string('a', 64);
    private static readonly string ArchiveOtherCar = "archive/" + new string('c', 64);
    private static readonly string ArchiveStage = "archive/" + new string('d', 64);

    [TestMethod]
    [DataRow("nfmm/2000tornados")]
    public void ShippedCars_AreAccepted(string id)
        => Assert.IsTrue(MultiplayerContentPolicy.IsAcceptedCar(id));

    [TestMethod]
    public void CanonicalArchiveCar_IsAccepted()
        => Assert.IsTrue(MultiplayerContentPolicy.IsAcceptedCar(ArchiveCar));

    [TestMethod]
    [DataRow("world/icytower")]
    [DataRow("elo/whatever")]
    [DataRow("football/bruiser")]
    [DataRow("user/mycar")]
    [DataRow("mycar")]
    [DataRow("content/me/car")]
    [DataRow("https://example.com/car.radpack")]
    [DataRow(@"C:\cars\mine.rad")]
    [DataRow("../nfmm/2000tornados")]
    [DataRow("nfmm/../user/mine")]
    [DataRow("nfmm/2000tornados.rad")]
    [DataRow("archive/not-a-hash")]
    public void LocalCustomAndUnsafeIds_AreRefused(string id)
        => Assert.IsFalse(MultiplayerContentPolicy.IsAcceptedCar(id));

    [TestMethod]
    public void CoerceCar_FallsBackToAStockCar()
        => Assert.AreEqual(MultiplayerContentPolicy.DefaultCar, MultiplayerContentPolicy.CoerceCar("user/mine"));

    [TestMethod]
    [DataRow("nfm2/1_introductory")]
    [DataRow("mp/rocket_arena")]
    public void ShippedStages_AreAccepted(string id)
        => Assert.IsTrue(MultiplayerContentPolicy.IsAcceptedStage(id));

    [TestMethod]
    [DataRow("user/my_stage")]
    [DataRow("elo/Zero Margin")]
    [DataRow("elo/Overtake 7")]
    [DataRow("ai_test")]
    [DataRow("custom/nested/track")]
    public void LocalCustomStages_AreRefused(string id)
        => Assert.IsFalse(MultiplayerContentPolicy.IsAcceptedStage(id));

    [TestMethod]
    public void ArchiveStage_IsAccepted()
        => Assert.IsTrue(MultiplayerContentPolicy.IsAcceptedStage("archive/" + new string('b', 64)));

    [TestMethod]
    public void ValidateMatch_RefusesACustomCarAnywhereInTheRoster()
    {
        var info = new MatchGameplayInfo
        {
            StageName = "nfm2/1_introductory",
            Gamemode = DefaultGamemodes.PvP,
            Players = new Dictionary<byte, ServerSidePlayerInfo>
            {
                [0] = Player("nfmm/radicalone"),
                [1] = Player("user/mine")
            }
        };

        Assert.IsNotNull(MultiplayerContentPolicy.ValidateMatch(info));
    }

    [TestMethod]
    public void ValidateMatch_RefusesALocalStage()
    {
        var info = new MatchGameplayInfo
        {
            StageName = "elo/Zero Margin",
            Gamemode = DefaultGamemodes.PvP,
            Players = new Dictionary<byte, ServerSidePlayerInfo> { [0] = Player("nfmm/radicalone") }
        };

        Assert.IsNotNull(MultiplayerContentPolicy.ValidateMatch(info));
    }

    [TestMethod]
    public void ValidateMatch_RefusesTimeTrial()
    {
        var info = new MatchGameplayInfo
        {
            StageName = "nfm2/1_introductory",
            Gamemode = DefaultGamemodes.TimeTrial,
            Players = new Dictionary<byte, ServerSidePlayerInfo> { [0] = Player("nfmm/radicalone") }
        };

        Assert.IsNotNull(MultiplayerContentPolicy.ValidateMatch(info));
    }

    [TestMethod]
    public void ValidateMatch_AcceptsStockAndArchiveContent()
    {
        var info = new MatchGameplayInfo
        {
            StageName = "nfm2/1_introductory",
            Gamemode = DefaultGamemodes.PvP,
            Players = new Dictionary<byte, ServerSidePlayerInfo>
            {
                [0] = Player("nfmm/radicalone"),
                [1] = Player(ArchiveCar)
            }
        };

        Assert.IsNull(MultiplayerContentPolicy.ValidateMatch(info));
    }

    [TestMethod]
    public void RequiredArchiveContent_CoversTheStageAndDistinctCars()
    {
        var info = new MatchGameplayInfo
        {
            StageName = ArchiveStage,
            Gamemode = DefaultGamemodes.PvP,
            Players = new Dictionary<byte, ServerSidePlayerInfo>
            {
                [0] = Player(ArchiveCar),
                [1] = Player(ArchiveCar),
                [2] = Player("nfmm/radicalone"),
                [3] = Player(ArchiveOtherCar)
            }
        };

        var required = MultiplayerContentPolicy.RequiredArchiveContent(info);

        Assert.AreEqual(3, required.Length);
        Assert.AreEqual(ArchiveStage, required[0].Id);
        Assert.AreEqual((byte)AssetKind.Stage, required[0].Kind);
        CollectionAssert.AreEquivalent(
            new[] { ArchiveCar, ArchiveOtherCar },
            required.Skip(1).Select(item => item.Id).ToArray()
        );
        Assert.IsTrue(required.Skip(1).All(item => item.Kind == (byte)AssetKind.Car));
    }

    [TestMethod]
    public void RequiredArchiveContent_IsEmptyForShippedContent()
    {
        var info = new MatchGameplayInfo
        {
            StageName = "nfm2/1_introductory",
            Gamemode = DefaultGamemodes.PvP,
            Players = new Dictionary<byte, ServerSidePlayerInfo> { [0] = Player("nfmm/radicalone") }
        };

        Assert.AreEqual(0, MultiplayerContentPolicy.RequiredArchiveContent(info).Length);
    }

    private static ServerSidePlayerInfo Player(string car)
        => new()
        {
            Id = Guid.NewGuid(),
            PlayerName = "racer",
            CarName = car,
            Color = new Color3(255, 0, 0)
        };
}
