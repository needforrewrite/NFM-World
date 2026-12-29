using NFMWorldLibrary.Backend;
using NFMWorldLibrary.Backend.Gamemodes;
using NFMWorldLibrary.Content;
using NFMWorldLibrary.Gamemodes;
using NFMWorldLibrary.Gamemodes.RaceHost;
using NFMWorldLibrary.Multiplayer;
using NFMWorldLibrary.Multiplayer.Packets.S2C;
using NFMWorldLibrary.Plugins;
using NFMWorldLibrary.Radpack;
using TightPack;

namespace NFMWorld.Library.Test;

/// <summary>Minimum players, teams, and archive gamemodes in the lobby.</summary>
[TestClass]
public class GamemodeTeamsTests
{
    private static readonly string Archive = "archive/" + new string('c', 64);

    private static (SessionManager Sessions, PlayerRegistry Players) Lobby(int clients)
    {
        var players = new PlayerRegistry();
        for (uint client = 1; client <= clients; client++)
            players.GetOrAdd(client, ClientState.Connected);

        return (new SessionManager(null!, players), players);
    }

    private static byte[] Dll(string id)
        => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "data", "gamemodes", id, "gamemode.dll"));

    [TestMethod]
    public void ShippedGamemodes_MatchWhatTheLobbyAssumes()
    {
        foreach (var id in MultiplayerContentPolicy.Gamemodes)
            Assert.AreEqual(GamemodeInfo.Read(Dll(id)), GamemodeCatalog.StockInfo(id));
    }

    [TestMethod]
    public void Attributes_AreReadFromMetadataAndClamped()
    {
        Assert.AreEqual(new GamemodeInfo("Hostile", 3, GamemodeTeams.Max), GamemodeInfo.Read(Dll("sandbox/hostile")));
        Assert.IsNull(GamemodeInfo.Read([1, 2, 3]));
        Assert.IsNull(GamemodeInfo.Read(File.ReadAllBytes(typeof(GamemodeTeamsTests).Assembly.Location)));
        Assert.AreEqual(0, GamemodeInfo.Create("one", 0, 1).Teams);
        Assert.AreEqual(1, GamemodeInfo.Create("one", 0, 1).MinPlayers);
    }

    [TestMethod]
    public void MinimumPlayers_AreOnlineOnly()
    {
        NFMWorldLibrary.TheVFS.VFS.MountDirectory(AppContext.BaseDirectory);

        Assert.IsNotNull(GamemodeCatalog.SingleplayerRefusal("sandbox/hostile"));
        Assert.IsNull(GamemodeCatalog.SingleplayerRefusal(DefaultGamemodes.PvP));
    }

    [TestMethod]
    public void Arena_ReplacesTheChosenStageAndHasToBeShipped()
    {
        var (sessions, _) = Lobby(1);
        var info = GamemodeCatalog.StockInfo(DefaultGamemodes.Sumo)!;
        Assert.AreEqual(
            "arenas/sumo",
            sessions.CreateSession(1, "nfmm/road", 4, DefaultGamemodes.Sumo, gamemodeInfo: info)!.StageName
        );
        Assert.IsNull(GamemodeInfo.Create("one", 1, 0, "user/../secret").Arena);
    }

    [TestMethod]
    public void CarRoles_AreReadForTheMenus()
    {
        StockModels.EnsureLoaded(null!);
        var summary = GamemodeInfo.ReadSummary(Dll(DefaultGamemodes.Escort));
        Assert.IsGreaterThan(0, summary.Description.Length);
        Assert.HasCount(2, summary.CarRoles);
        Assert.IsTrue(summary.CarRoles.All(role => NFMWorldLibrary.Gamemodes.GamemodeCars.Describe(role.Cars).Length > 0));
    }

    [TestMethod]
    public void NewPlayersAndBots_FillTheSmallestTeam_AndEveryonePicksTheirOwn()
    {
        var (sessions, players) = Lobby(3);
        var session = sessions.CreateSession(1, "nfmm/road", 5, Archive, bots: 1, gamemodeInfo: new("Teams", 1, 2))!;
        var bot = session.Bots.Single();
        Assert.AreNotEqual(session.SlotTeams[0], session.SlotTeams[bot.Key]);

        sessions.JoinSession(2, session.Id);
        sessions.JoinSession(3, session.Id);
        Assert.AreEqual(2, session.SlotTeams.Values.Count(team => team == 1));
        Assert.AreEqual(2, session.SlotTeams.Values.Count(team => team == 2));

        var second = players.Get(2u)!;
        var slot = second.InSession!.Value.PlayerIndex;
        var other = (byte)(3 - session.SlotTeams[slot]);
        Assert.IsFalse(sessions.SetTeam(3, session.Id, second.Id, other), "another player's team");
        Assert.IsFalse(sessions.SetTeam(1, session.Id, second.Id, other), "the host cannot move people");
        Assert.IsFalse(sessions.SetTeam(2, session.Id, second.Id, 3), "there are two teams");
        Assert.IsFalse(sessions.SetTeam(2, session.Id, second.Id, 0));
        Assert.IsTrue(sessions.SetTeam(2, session.Id, second.Id, other));
        Assert.AreEqual(other, session.SlotTeams[slot]);

        var botTeam = (byte)(3 - session.SlotTeams[bot.Key]);
        Assert.IsFalse(sessions.SetTeam(2, session.Id, bot.Value.Id, botTeam));
        Assert.IsTrue(sessions.SetTeam(1, session.Id, bot.Value.Id, botTeam));

        sessions.LeaveSession(2, session.Id);
        Assert.IsFalse(session.SlotTeams.ContainsKey(slot));
    }

    [TestMethod]
    public void Start_WaitsForTheMinimumNumberOfPeople_NotBots()
    {
        var (sessions, _) = Lobby(2);
        var session = sessions.CreateSession(1, "nfmm/road", 2, Archive, bots: 15, gamemodeInfo: new("Duel", 2))!;
        Assert.IsEmpty(session.Bots, "bots cannot take the seats the minimum needs");
        Assert.IsTrue(sessions.SetPlayerReady(1, session.Id, true, session.ReadyRevision));
        Assert.IsFalse(sessions.StartRace(1, session.Id));

        Assert.IsNotNull(sessions.JoinSession(2, session.Id).Joined);
        Assert.IsTrue(sessions.SetPlayerReady(2, session.Id, true, session.ReadyRevision));
        Assert.IsTrue(sessions.StartRace(1, session.Id));
        Assert.IsFalse(sessions.SetTeam(1, session.Id, session.CreatorId, 1), "no teams, and already started");
    }

    [TestMethod]
    public void ArchiveGamemode_NeedsItsAttributes()
    {
        var (sessions, _) = Lobby(1);
        Assert.IsNull(sessions.CreateSession(1, "nfmm/road", 4, Archive));
        Assert.IsNull(sessions.CreateSession(1, "nfmm/road", 4, "someone/local", gamemodeInfo: new("Local")));
    }

    [TestMethod]
    public void ArchiveGamemode_IsPreparedLikeTheStage()
    {
        var match = new MatchGameplayInfo
        {
            StageName = "nfmm/road", Gamemode = Archive, Players = new Dictionary<byte, ServerSidePlayerInfo>()
        };
        var item = MultiplayerContentPolicy.RequiredArchiveContent(match).Single();
        Assert.AreEqual(Archive, item.Id);
        Assert.AreEqual((byte)AssetKind.Gamemode, item.Kind);
    }

    [TestMethod]
    public void LobbyState_CarriesTeams()
    {
        var (sessions, players) = Lobby(1);
        sessions.CreateSession(1, "nfmm/road", 4, Archive, bots: 1, gamemodeInfo: new("Flags", 1, 4));
        var sent = new LobbyStateBroadcaster(null!, players, sessions).BuildSnapshot(players.Get(1u)!.Id);

        var session = TightPackSerializer.Deserialize<S2C_LobbyState>(TightPackSerializer.Serialize(sent)).ActiveSessions
            .Single();

        Assert.AreEqual("Flags", session.GamemodeName);
        Assert.AreEqual(4, session.Teams);
        Assert.HasCount(2, session.SlotTeams);
    }

    [TestMethod]
    public void Singleplayer_DividesTheRoster()
    {
        ClientSidePlayerInfo[] roster =
        [
            new("human", "unused", default, false, true),
            new("a", "unused", default, true, false),
            new("b", "unused", default, true, false)
        ];
        using var host = LocalRaceHost.CreateDeferred(
            "empty",
            new TeamFactory(),
            new ClientGamemodeParameters
            {
                Players = roster
            }
        );

        CollectionAssert.AreEqual(new[] { 1, 2, 1 }, roster.Select(player => player.Team).ToArray());
    }

    private sealed class TeamFactory : BaseGamemodeFactory
    {
        public override string GamemodeId => "test/teams";
        public override bool HasServerGamemode => false;
        public override int Teams => 2;

        public override IGamemode CreateGameMode(ClientGamemodeParameters parameters, IGamemodeContext context)
            => throw new NotSupportedException();
    }
}
