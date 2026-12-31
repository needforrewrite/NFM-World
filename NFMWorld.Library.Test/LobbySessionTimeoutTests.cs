using NFMWorldLibrary;
using NFMWorldLibrary.Multiplayer;
using NFMWorldLibrary.Multiplayer.Packets.C2S;
using NFMWorldLibrary.Multiplayer.Packets.S2C;
using NFMWorldLibrary.Plugins;
using NFMWorldLibrary.Rad;

namespace NFMWorld.Library.Test;

/// <summary>
/// When a session stops waiting to load. Its load deadline was arm-on-start and never cleared,
/// so every race was declared timed out - and its players told it had failed - 20 seconds in,
/// which is exactly when a race is being played rather than started.
/// </summary>
[TestClass]
public class LobbySessionTimeoutTests
{
    private sealed class StubTransport : IMultiplayerServerTransport
    {
        public IReadOnlyCollection<uint> Connections => [];
        public event EventHandler<(uint ClientIndex, IPacketClientToServer Packet)>? PacketReceived;
        public event EventHandler<uint>? ClientConnecting;
        public event EventHandler<uint>? ClientConnected;
        public event EventHandler<uint>? ClientDisconnected;

        public void SendPacketToClient<T>(uint clientIndex, T packet, bool reliable = true)
            where T : IPacketServerToClient<T>
        {
        }

        public void DisconnectClient(uint clientIndex)
        {
        }

        public void SendPacketToClients<T>(ReadOnlySpan<uint> clientIndices, T packet, bool reliable = true)
            where T : IPacketServerToClient<T>
        {
        }

        public void BroadcastPacket<T>(T packet, bool reliable = true) where T : IPacketServerToClient<T>
        {
        }

        public void Start()
        {
        }

        public void Stop()
        {
        }
    }

    [TestMethod]
    public void Bots_ReserveLobbySlotsAndRejectJoinsWhenFull()
    {
        var transport = new StubTransport();
        var players = new PlayerRegistry();
        var creator = players.GetOrAdd(1, ClientState.Connected);
        players.GetOrAdd(2, ClientState.Connected);
        var sessions = new SessionManager(transport, players);
        var session = sessions.CreateSession(1, "nfmm/road", 16, DefaultGamemodes.PvP, bots: 15)!;

        Assert.HasCount(15, session.Bots);
        Assert.HasCount(1, session.Players);
        var snapshot = new LobbyStateBroadcaster(transport, players, sessions).BuildSnapshot(creator.Id);
        Assert.AreEqual(16, snapshot.ActiveSessions.Single().PlayerCount);
        Assert.IsNull(sessions.JoinSession(2, session.Id).Joined);
    }

    [TestMethod]
    public void Humans_JoinOnlyUnreservedSlots_AndStartingPreservesBots()
    {
        var players = new PlayerRegistry();
        players.GetOrAdd(1, ClientState.Connected);
        players.GetOrAdd(2, ClientState.Connected);
        players.GetOrAdd(3, ClientState.Connected);
        var sessions = new SessionManager(new StubTransport(), players);
        var session = sessions.CreateSession(1, "nfmm/road", 4, DefaultGamemodes.PvP, bots: 2)!;
        var botIds = session.Bots.Values.Select(bot => bot.Id).ToArray();

        Assert.IsNotNull(sessions.JoinSession(2, session.Id).Joined);
        Assert.IsFalse(session.Players.Keys.Intersect(session.Bots.Keys).Any());
        Assert.IsNull(sessions.JoinSession(3, session.Id).Joined);
        Assert.IsFalse(sessions.StartRace(1, session.Id));
        Assert.IsTrue(sessions.SetPlayerReady(1, session.Id, true, session.ReadyRevision));
        Assert.IsFalse(sessions.StartRace(1, session.Id));
        Assert.IsTrue(sessions.SetPlayerReady(2, session.Id, true, session.ReadyRevision));
        Assert.IsFalse(sessions.StartRace(2, session.Id));
        Assert.IsTrue(sessions.StartRace(1, session.Id));
        Assert.AreEqual(4, session.Players.Count + session.Bots.Count);
        CollectionAssert.AreEquivalent(botIds, session.Bots.Values.Select(bot => bot.Id).ToArray());
    }

    [TestMethod]
    public void BotReservation_ClampsToTotalCapacity()
    {
        var players = new PlayerRegistry();
        players.GetOrAdd(1, ClientState.Connected);
        var sessions = new SessionManager(new StubTransport(), players);
        var session = sessions.CreateSession(1, "nfmm/road", 4, DefaultGamemodes.PvP, bots: 15)!;
        Assert.AreEqual(3, session.BotCount);
        Assert.HasCount(3, session.Bots);
        Assert.IsTrue(session.Bots.Keys.All(slot => slot < 4));
    }

    [TestMethod]
    public void CreateSession_RefusesTimeTrialAndKeepsCurrentSession()
    {
        var players = new PlayerRegistry();
        var creator = players.GetOrAdd(1, ClientState.Connected);
        var sessions = new SessionManager(new StubTransport(), players);
        var session = sessions.CreateSession(1, "nfmm/road", 4, DefaultGamemodes.PvP)!;

        Assert.IsNull(sessions.CreateSession(1, "nfmm/road", 4, DefaultGamemodes.TimeTrial));
        Assert.AreEqual<uint?>(session.Id, creator.InSession?.SessionIndex);
        Assert.AreSame(session, sessions.All.Single().Value);
    }

    [TestMethod, DoNotParallelize]
    public void CarListRestrictions_AssignPoolMembersToReservedBotsAndUpdateOnRuleChange()
    {
        const string firstList = "0123456789abcdef0123456789abcdef";
        const string secondList = "fedcba9876543210fedcba9876543210";
        var memberA = "archive/" + new string('a', 64);
        var memberB = "archive/" + new string('b', 64);
        MultiplayerCarLists.Replace([new MultiplayerCarList(firstList, "Elo S", [memberA])]);

        try
        {
            var players = new PlayerRegistry();
            players.GetOrAdd(1, ClientState.Connected);
            var sessions = new SessionManager(new StubTransport(), players);
            const string rule = MultiplayerCarRestriction.RuleName;
            var session = sessions.CreateSession(
                1,
                "nfm2/1_introductory",
                4,
                DefaultGamemodes.PvP,
                new() { [rule] = MultiplayerCarLists.RestrictionId(firstList) },
                bots: 1
            )!;
            var botId = session.Bots[1].Id;
            Assert.AreEqual(memberA, session.Bots[1].CarName);

            var match = new MatchGameplayInfo
            {
                StageName = session.StageName,
                Gamemode = session.Gamemode,
                Parameters = session.GamemodeParameters,
                Players = new Dictionary<byte, ServerSidePlayerInfo>(session.Bots)
            };
            Assert.IsNull(MultiplayerContentPolicy.ValidateMatch(match));
            match.Players[1] = match.Players[1] with { CarName = memberB };
            Assert.IsNotNull(MultiplayerContentPolicy.ValidateMatch(match));
            match.Players[1] = match.Players[1] with { CarName = "nfmm/radicalone" };
            Assert.IsNotNull(MultiplayerContentPolicy.ValidateMatch(match));

            Assert.IsFalse(sessions.SetGameRule(1, session.Id, rule, "invalid"));

            // A second published list, then switching the rule re-places the reserved bots.
            MultiplayerCarLists.Replace(
                [
                    new MultiplayerCarList(firstList, "Elo S", [memberA]),
                    new MultiplayerCarList(secondList, "Elo A", [memberB])
                ]
            );
            Assert.IsTrue(sessions.SetGameRule(1, session.Id, rule, MultiplayerCarLists.RestrictionId(secondList)));
            Assert.AreEqual(botId, session.Bots[1].Id);
            Assert.AreEqual(memberB, session.Bots[1].CarName);
        }
        finally
        {
            MultiplayerCarLists.Replace([]);
        }
    }

    [TestMethod, DoNotParallelize]
    public void SetBotCar_IsForTheHostOfAnOpenGame_AndOnlyTakesAllowedCars()
    {
        const string firstList = "0123456789abcdef0123456789abcdef";
        const string secondList = "fedcba9876543210fedcba9876543210";
        const string rule = MultiplayerCarRestriction.RuleName;
        var a = "archive/" + new string('a', 64);
        var b = "archive/" + new string('b', 64);
        var c = "archive/" + new string('c', 64);
        MultiplayerCarLists.Replace(
            [new MultiplayerCarList(firstList, "First", [a, b]), new MultiplayerCarList(secondList, "Second", [c, b])]
        );

        try
        {
            var players = new PlayerRegistry();
            var host = players.GetOrAdd(1, ClientState.Connected);
            players.GetOrAdd(2, ClientState.Connected);
            var sessions = new SessionManager(new StubTransport(), players);
            var session = sessions.CreateSession(
                1,
                "nfmm/road",
                4,
                DefaultGamemodes.PvP,
                new() { [rule] = MultiplayerCarLists.RestrictionId(firstList) },
                bots: 2
            )!;
            sessions.JoinSession(2, session.Id);
            var first = session.Bots[1];
            var second = session.Bots[2];
            Assert.AreEqual(a, first.CarName);

            Assert.IsFalse(sessions.SetBotCar(2, session.Id, first.Id, b), "only the host");
            Assert.IsFalse(sessions.SetBotCar(1, session.Id, host.Id, b), "not a person");
            Assert.IsFalse(sessions.SetBotCar(1, session.Id, Guid.Empty, b));
            Assert.IsFalse(sessions.SetBotCar(1, session.Id, first.Id, c), "outside the restriction");
            Assert.IsFalse(sessions.SetBotCar(1, session.Id, first.Id, "user/mine"));
            Assert.IsFalse(sessions.SetBotCar(1, session.Id, first.Id, null!));
            Assert.IsFalse(sessions.SetBotCar(1, session.Id, first.Id, a), "unchanged");

            Assert.IsTrue(sessions.SetBotCar(1, session.Id, first.Id, b));
            Assert.AreEqual(first with { CarName = b }, session.Bots[1]);
            Assert.AreEqual(second, session.Bots[2]);

            // A rule change keeps the picks it still allows.
            Assert.IsTrue(sessions.SetGameRule(1, session.Id, rule, MultiplayerCarLists.RestrictionId(secondList)));
            Assert.AreEqual(b, session.Bots[1].CarName);
            Assert.AreEqual(c, session.Bots[2].CarName);
            session.State = SessionState.Started;
            Assert.IsFalse(sessions.SetBotCar(1, session.Id, first.Id, c), "already started");
        }
        finally
        {
            MultiplayerCarLists.Replace([]);
        }
    }

    [TestMethod]
    public void SetBotCar_IsRefusedWhenTheGamemodePicksTheCars()
    {
        var players = new PlayerRegistry();
        players.GetOrAdd(1, ClientState.Connected);
        var sessions = new SessionManager(new StubTransport(), players);
        var gamemode = "archive/" + new string('d', 64);
        var car = "archive/" + new string('a', 64);

        foreach (var picksCars in new[] { false, true })
        {
            var session = sessions.CreateSession(
                1,
                "nfmm/road",
                4,
                gamemode,
                bots: 1,
                gamemodeInfo: new GamemodeInfo("Mode", PicksCars: picksCars)
            )!;
            Assert.AreEqual(!picksCars, sessions.SetBotCar(1, session.Id, session.Bots[1].Id, car));
        }
    }

    [TestMethod, DoNotParallelize]
    public void NfmmRestrictions_AllowAndAssignCarsByClassLetter()
    {
        TheVFS.VFS.MountDirectory(AppContext.BaseDirectory);
        const string bPlus = "mustang", b = "drifter", cMinus = "nimi", cPlus = "maxrevenge", c = "canyenaro";
        Rad3d LoadCar(string name) => RadParser.ParseRad(
            TheVFS.VFS.ReadAllText($"data/models/nfmm/cars/{name}.rad"),
            $"nfmm/{name}"
        );

        var stock = BackendGameSparker.cars;
        var previous = stock.GetValueOrDefault(Collection.NFMM);
        stock[Collection.NFMM] = [LoadCar(bPlus), LoadCar(b), LoadCar(cMinus), LoadCar(cPlus), LoadCar(c)];

        try
        {
            var classB = MultiplayerCarRestriction.Find("nfmm-b")!;
            var classC = MultiplayerCarRestriction.Find("nfmm-c")!;
            Assert.IsTrue(classB.Allows($"nfmm/{b}"));
            Assert.IsTrue(classB.Allows($"nfmm/{bPlus}"));
            Assert.IsFalse(classC.Allows($"nfmm/{bPlus}"));
            Assert.IsTrue(classC.Allows($"nfmm/{c}"));
            Assert.IsTrue(classC.Allows($"nfmm/{cPlus}"));
            Assert.IsTrue(classC.Allows($"nfmm/{cMinus}"));

            var players = new PlayerRegistry();
            players.GetOrAdd(1, ClientState.Connected);
            var sessions = new SessionManager(new StubTransport(), players);
            const string rule = MultiplayerCarRestriction.RuleName;
            var session = sessions.CreateSession(
                1,
                "nfmm/road",
                4,
                DefaultGamemodes.PvP,
                new() { [rule] = "nfmm-b+" },
                bots: 1
            )!;
            Assert.AreEqual("nfmm-b", session.GamemodeParameters[rule]);
            Assert.AreEqual($"nfmm/{bPlus}", session.Bots[1].CarName);
            Assert.IsTrue(sessions.SetGameRule(1, session.Id, rule, "nfmm-c+"));
            Assert.AreEqual("nfmm-c", session.GamemodeParameters[rule]);
            Assert.AreEqual($"nfmm/{cMinus}", session.Bots[1].CarName);
        }
        finally
        {
            if (previous is null)
                stock.Remove(Collection.NFMM);
            else
                stock[Collection.NFMM] = previous;
        }
    }

    [TestMethod]
    public void CreatorLeavingBeforeStart_HandsReservedBotsToTheStartingHuman()
    {
        var players = new PlayerRegistry();
        players.GetOrAdd(1, ClientState.Connected);
        var remaining = players.GetOrAdd(2, ClientState.Connected);
        var sessions = new SessionManager(new StubTransport(), players);
        var session = sessions.CreateSession(1, "nfmm/road", 4, DefaultGamemodes.PvP, bots: 2)!;
        sessions.JoinSession(2, session.Id);
        sessions.LeaveSession(1, session.Id);
        Assert.IsTrue(sessions.SetPlayerReady(2, session.Id, true, session.ReadyRevision));
        Assert.IsTrue(sessions.StartRace(2, session.Id));
        Assert.IsTrue(session.Bots.Values.All(bot => bot.OwnerId == remaining.Id));
    }

    private static (SessionManager Sessions, PlayerRegistry Players, uint ClientIndex) CreateSession()
    {
        var players = new PlayerRegistry();
        var creator = players.GetOrAdd(1, ClientState.Connected);
        creator.Name = "creator";

        var sessions = new SessionManager(new StubTransport(), players);
        var session = sessions.CreateSession(1, "nfmm/road", maxPlayers: 4, DefaultGamemodes.PvP)!;

        return (sessions, players, session.Id);
    }

    [TestMethod]
    public void StartedRace_IsNeverDeclaredTimedOut()
    {
        var (sessions, _, sessionId) = CreateSession();

        Assert.IsTrue(sessions.SetPlayerReady(1, sessionId, true, 0));
        Assert.IsTrue(sessions.StartRace(1, sessionId));
        Assert.AreEqual(SessionState.Started, sessions.Get(sessionId)!.State);
        Assert.IsNull(
            sessions.Get(sessionId)!.StartTime,
            "the load deadline has to be cleared, or the race is timed out mid-play"
        );

        Assert.IsEmpty(sessions.CheckTimeouts());
    }

    [TestMethod]
    public void SessionWaitingToLoad_StillTimesOut()
    {
        var (sessions, _, sessionId) = CreateSession();

        // A session that never starts is what the timeout is for.
        sessions.Get(sessionId)!.State = SessionState.WaitingToLoad;
        sessions.Get(sessionId)!.StartTime = DateTimeOffset.UtcNow.AddSeconds(-1);

        Assert.HasCount(1, sessions.CheckTimeouts());
    }

    /// <summary>
    /// A timed-out player has to be released, or it stays flagged in-game and can never start
    /// another race. The release looked players up by id through the connection-index overload,
    /// so it silently found nothing; this asserts the flag actually clears.
    /// </summary>
    [TestMethod]
    public void TimedOutSession_ReleasesItsPlayers()
    {
        var (sessions, players, sessionId) = CreateSession();
        var creator = players.Get(1)!;
        creator.IsInGame = true;

        sessions.Get(sessionId)!.State = SessionState.WaitingToLoad;
        sessions.Get(sessionId)!.StartTime = DateTimeOffset.UtcNow.AddSeconds(-1);
        sessions.CheckTimeouts();

        Assert.IsFalse(creator.IsInGame, "a timed-out player must be free to start another race");
        Assert.IsNull(creator.InSession);
    }

    /// <summary>
    /// A race whose players all disconnect can never start, so it must not sit in the list at
    /// 0/16. Aborting marks it finished, which the pruner then removes.
    /// </summary>
    [TestMethod]
    public void AbortedSession_IsPruned()
    {
        var (sessions, _, sessionId) = CreateSession();
        var session = sessions.Get(sessionId)!;
        session.State = SessionState.WaitingToLoad;
        session.Players.Clear();

        sessions.AbortSession(sessionId);
        sessions.PruneFinished();

        Assert.IsNull(sessions.Get(sessionId), "an empty, unfinished race is not a race anyone can join");
    }
}
