using NFMWorldLibrary;
using NFMWorldLibrary.Backend;
using NFMWorldLibrary.Backend.Gamemodes;
using NFMWorldLibrary.FixedMath;
using NFMWorldLibrary.Gamemodes;
using NFMWorldLibrary.Gamemodes.Match;
using NFMWorldLibrary.Multiplayer;
using NFMWorldLibrary.Rad;
using NFMWorldLibrary.Util;
using TightPack;
using f64Vector3 = FixedMathSharp.Vector3d;

namespace NFMWorld.Library.Test;

/// <summary>The rules of the match gamemodes, played by reporting events to their server side.</summary>
[TestClass]
public class MatchGamemodeTests
{
    private const int Gates = 3;

    [ClassInitialize]
    public static void Load(TestContext context) => StockModels.EnsureLoaded(context);

    /// <summary>What everyone drives once a match has started.</summary>
    internal static string[] AssignedCars(string gamemode, int players, string ownCar, params (string, string)[] options)
    {
        using var server = new Server(gamemode, players, gamemode == DefaultGamemodes.Escort ? 2 : 0, options, ownCar);

        return [.. Enumerable.Range(0, players).Select(server.CarOf)];
    }

    private sealed class Server : IServerGamemodeContext, IDisposable
    {
        private readonly BaseGamemodeFactory _factory;
        private readonly IServerGamemode _gamemode;
        private readonly Dictionary<Guid, f64Vector3> _positions = [];
        private readonly List<ServerSidePlayerInfo> _players = [];

        public BackendStage CurrentStage { get; }
        public MatchState State { get; private set; } = new();
        public List<string> Notices { get; } = [];
        public Dictionary<Guid, string> Cars { get; } = [];

        public Server(string gamemode, int players, int teams = 0, params (string, string)[] options)
            : this(gamemode, players, teams, options, "nfmm/radicalone")
        {
        }

        public Server(string gamemode, int players, int teams, (string, string)[] options, string ownCar)
        {
            CurrentStage = new BackendStage("match-test", new StageLoader { nlaps = 2 });
            var rad = new Rad3d([], CarStats.Default, new Rad3dWheelDef[4], null, [], [], false, [], "match-test");
            for (var i = 0; i < Gates; i++)
                CurrentStage.Checkpoints.Add(
                    StageObject.CreateDefaultObject(
                        rad,
                        new f64Vector3(i * 20_000, World.Ground, 0),
                        f64Euler.Identity,
                        PiecePlacementType.CheckPoint,
                        AiNodeKind.CheckPoint
                    )
                );

            for (var i = 0; i < players; i++)
            {
                _players.Add(
                    new ServerSidePlayerInfo
                    {
                        Id = Guid.NewGuid(), PlayerName = $"P{i}", CarName = ownCar, Color = default,
                        Team = (byte)(teams > 0 ? i % teams + 1 : 0)
                    }
                );
                _positions[_players[i].Id] = new f64Vector3(0, World.Ground, 0);
            }

            _factory = GamemodeFactory.Create(gamemode, options.ToDictionary(option => option.Item1, option => option.Item2));
            _gamemode = _factory.CreateServerGamemode(new ServerGamemodeParameters { Players = _players }, this)!;
            _gamemode.Begin();
            State = Read(_gamemode.CaptureState()!.Value);
            _gamemode.StartRace();
            while (State.Phase != MatchPhase.InProgress)
                _gamemode.GameTick();
        }

        public f64Vector3? GetPlayerPosition(Guid playerId) => _positions[playerId];
        public bool? IsPlayerWasted(Guid playerId) => false;
        public void SetPlayerCar(Guid playerId, string carName, CarModifiers modifiers) => Cars[playerId] = carName;

        public void BroadcastEvent(ReadOnlyMemory<byte> payload)
        {
            switch (TightPackSerializer.Deserialize<MatchMessage>(payload.Span))
            {
                case MatchStateMessage message: State = message.State; break;
                case MatchNoticeMessage notice: Notices.Add(notice.Text); break;
            }
        }

        private static MatchState Read(ReadOnlyMemory<byte> payload)
            => ((MatchStateMessage)TightPackSerializer.Deserialize<MatchMessage>(payload.Span)!).State;

        public void Seconds(double seconds)
        {
            for (var i = 0; i < seconds * 20 + 1; i++)
                _gamemode.GameTick();
        }

        public void Send(int sender, MatchReport report)
        {
            _gamemode.OnClientEvent(_players[sender].Id, TightPackSerializer.Serialize(report));
            _gamemode.GameTick();
        }

        public void Lap(int slot, int lap)
        {
            for (var gate = 1; gate <= Gates; gate++)
                Pass(slot, lap, gate);
        }

        public void Pass(int slot, int lap, int gate)
        {
            _positions[_players[slot].Id] = CurrentStage.Checkpoints[gate - 1].Position;
            Send(slot, new MatchCheckpointReport(slot, (ushort)(gate % Gates), (byte)(gate == Gates ? lap : lap - 1)));
        }

        public void Waste(int victim, int killer = -1, int[]? damageBy = null)
            => Send(victim, new MatchWastedReport(victim, killer, damageBy ?? []));

        public void Leave(int slot)
        {
            _gamemode.OnClientDisconnected(_players[slot].Id);
            _gamemode.GameTick();
        }

        public int[] Role(int role) => [.. Enumerable.Range(0, _players.Count).Where(slot => State.Racers[slot].Role == role)];
        public string CarOf(int slot) => State.Racers[slot].Car ?? _players[slot].CarName;

        public RaceStanding[] Standings => _gamemode.GetStateSnapshot()!.Value.Results!.Value.Standings;
        public Guid IdOf(int slot) => _players[slot].Id;

        public void AssertWon(params int[] slots)
        {
            Assert.AreEqual(MatchPhase.Finished, State.Phase);
            CollectionAssert.AreEquivalent(slots, State.Winners);
            CollectionAssert.Contains(slots.Select(IdOf).ToArray(), Standings[0].PlayerId);
            Assert.HasCount(_players.Count, Standings);
        }

        public void Dispose()
        {
            _gamemode.End();
            _factory.End();
        }
    }

    [TestMethod]
    public void Knockout_DropsTheLastPlaceEveryLap()
    {
        using var server = new Server(DefaultGamemodes.Knockout, 4);
        Assert.AreEqual(4, server.State.Laps, "as many laps as players");

        server.Lap(0, 1);
        server.Lap(1, 1);
        Assert.IsFalse(server.State.Racers.Any(racer => racer.Out), "two are still on their first lap");
        server.Lap(2, 1);
        Assert.IsTrue(server.State.Racers[3].Out);

        server.Waste(2);
        Assert.IsTrue(server.State.Racers[2].Out, "no respawns");
        Assert.AreEqual(MatchPhase.InProgress, server.State.Phase);
        server.Lap(1, 2);
        server.AssertWon(1);
        CollectionAssert.AreEqual(
            new[] { 1, 0, 2, 3 }.Select(server.IdOf).ToArray(),
            server.Standings.Select(standing => standing.PlayerId).ToArray()
        );
    }

    [TestMethod]
    public void Bomb_MovesOnContactAndTakesItsCarrier()
    {
        using var server = new Server(DefaultGamemodes.Bomb, 3, 0, ("fuse", "10"), ("headstart", "0"));
        server.Seconds(1);
        var carrier = server.State.Focus;
        var other = (carrier + 1) % 3;
        Assert.IsGreaterThanOrEqualTo(0, carrier);
        Assert.IsTrue(server.State.Racers.All(racer => racer.Modifiers!.Invulnerable));

        server.Send(carrier, new MatchContactReport(carrier, other));
        Assert.AreEqual(other, server.State.Focus);
        server.Send(carrier, new MatchContactReport(carrier, other));
        Assert.AreEqual(other, server.State.Focus, "still the same hit");
        server.Seconds(1);
        server.Send(other, new MatchContactReport(carrier, (carrier + 2) % 3));
        Assert.AreEqual(other, server.State.Focus, "neither of them had it, and somebody else reported it");

        server.Seconds(9);
        Assert.IsTrue(server.State.Racers[other].Out, "passing it on does not reset the fuse");
        server.Seconds(4);
        Assert.IsGreaterThanOrEqualTo(0, server.State.Focus, "the next bomb");
        Assert.AreNotEqual(other, server.State.Focus);
        var last = server.State.Focus;
        server.Seconds(11);
        server.AssertWon(3 - other - last);
    }

    [TestMethod]
    public void Bomb_IsHandedOutAgainWhenItsCarrierLeaves()
    {
        using var server = new Server(DefaultGamemodes.Bomb, 3, 0, ("headstart", "0"));
        server.Seconds(1);
        var carrier = server.State.Focus;
        server.Leave(carrier);
        server.Seconds(1);
        Assert.AreNotEqual(carrier, server.State.Focus);
        Assert.IsGreaterThan(28, server.State.FuseSeconds, "a whole new fuse");
    }

    [TestMethod]
    public void Bomb_CarrierWaitsWhileTheOthersGetAway()
    {
        using var server = new Server(DefaultGamemodes.Bomb, 3, 0, ("fuse", "10"));
        server.Seconds(1);
        var carrier = server.State.Focus;
        var other = (carrier + 1) % 3;
        Assert.IsGreaterThan(0, server.State.Racers[carrier].HeldSeconds);
        Assert.AreEqual(0, server.State.Racers[other].HeldSeconds);
        Assert.AreEqual(-1, server.State.FuseSeconds, "not lit yet");
        server.Send(carrier, new MatchContactReport(carrier, other));
        Assert.AreEqual(carrier, server.State.Focus, "no passing it on before the release");

        // The first one leaves, and the next is held for a full head start of their own.
        server.Leave(carrier);
        server.Seconds(1);
        carrier = server.State.Focus;
        Assert.IsGreaterThan(3, server.State.Racers[carrier].HeldSeconds);
        server.Seconds(5);
        Assert.AreEqual(0, server.State.Racers[carrier].HeldSeconds);
        Assert.IsGreaterThan(8, server.State.FuseSeconds, "the fuse starts at the release");
        server.Seconds(11);
        Assert.IsTrue(server.State.Racers[carrier].Out);
    }

    [TestMethod]
    public void Stunts_AddUpUntilTimeRunsOut()
    {
        using var server = new Server(DefaultGamemodes.Stunts, 2, 0, ("minutes", "1"));
        Assert.IsTrue(server.State.Racers.All(racer => racer.Modifiers is { Invulnerable: true, FullPower: true }));
        server.Send(0, new MatchStuntReport(0, 90));
        server.Send(1, new MatchStuntReport(1, 60));
        server.Send(1, new MatchStuntReport(1, 60));
        server.Seconds(1);
        server.Send(1, new MatchStuntReport(1, 60));
        server.Send(0, new MatchStuntReport(1, 1000));
        Assert.AreEqual(90, server.State.Racers[0].Score);
        Assert.AreEqual(120, server.State.Racers[1].Score, "one landing counts once, and only from its own client");
        server.Seconds(60);
        server.AssertWon(1);
    }

    [TestMethod]
    public void Gauntlet_IsWonAtTheFinish()
    {
        using var server = new Server(DefaultGamemodes.Gauntlet, 3);
        var hunter = server.Role(1).Single();
        var racers = server.Role(0);
        Assert.AreEqual(5, server.State.Racers[hunter].RespawnSeconds);
        Assert.AreEqual(server.CarOf(hunter), server.Cars[server.IdOf(hunter)]);
        CollectionAssert.Contains(new[] { "nfmm/drmonster", "nfmm/policecops" }, server.CarOf(hunter));
        server.Lap(hunter, 1);
        server.Lap(hunter, 2);
        server.Waste(hunter);
        Assert.IsFalse(server.State.Racers[hunter].Out, "always comes back");
        server.Waste(racers[0], hunter);
        Assert.AreEqual(MatchPhase.InProgress, server.State.Phase, "one racer can still make it");
        server.Lap(racers[1], 1);
        server.Lap(racers[1], 2);
        server.AssertWon(racers[1]);
    }

    [TestMethod]
    public void Gauntlet_IsWonByTheHunterWhenNoRacerIsLeft()
    {
        using var server = new Server(DefaultGamemodes.Gauntlet, 3);
        var hunter = server.Role(1).Single();
        foreach (var racer in server.Role(0))
            server.Waste(racer, hunter);
        server.AssertWon(hunter);
    }

    [TestMethod]
    public void Escort_EscortsWaitForTheHeadStart()
    {
        using var server = new Server(DefaultGamemodes.Escort, 4, 2);
        var weak = server.Role(1);
        var strong = server.Role(2);
        Assert.IsTrue(weak.All(slot => server.State.Racers[slot].HeldSeconds == 0), "the escorted cars may go");
        Assert.IsTrue(strong.All(slot => server.State.Racers[slot].HeldSeconds == 5), "the escorts are held");
        server.Seconds(3);
        Assert.IsTrue(strong.All(slot => server.State.Racers[slot].HeldSeconds > 0), "still held");
        server.Seconds(3);
        Assert.IsTrue(strong.All(slot => server.State.Racers[slot].HeldSeconds == 0), "let go");
    }

    [TestMethod]
    public void Escort_DependsOnTheWeakCar()
    {
        using var server = new Server(DefaultGamemodes.Escort, 4, 2);
        var weak = server.Role(1);
        var strong = server.Role(2);
        Assert.HasCount(2, weak);
        Assert.AreNotEqual(weak[0] % 2, weak[1] % 2, "one for each team");
        Assert.IsLessThan(1, server.State.Racers[weak[0]].Modifiers!.Strength);
        Assert.IsGreaterThan(1, server.State.Racers[strong[0]].Modifiers!.Strength);

        server.Lap(strong[0], 1);
        server.Lap(strong[0], 2);
        Assert.AreEqual(MatchPhase.InProgress, server.State.Phase, "an escort's finish is worth nothing");
        server.Waste(strong[0]);
        server.Lap(weak[0], 1);
        server.Lap(weak[0], 2);
        server.AssertWon(weak[0], (weak[0] + 2) % 4);
    }

    [TestMethod]
    public void Escort_TeammateTakesOverWhenTheWeakCarsDriverLeaves()
    {
        using var server = new Server(DefaultGamemodes.Escort, 4, 2);
        var weak = server.Role(1);
        server.Leave(weak[0]);
        var successor = server.Role(1).Single(slot => slot != weak[0] && slot != weak[1]);
        Assert.AreEqual(weak[0] % 2, successor % 2, "a teammate takes over");
        server.Waste(successor);
        server.AssertWon(weak[1], (weak[1] + 2) % 4);
    }

    [TestMethod]
    [DataRow(DefaultGamemodes.Sumo, 0)]
    [DataRow(DefaultGamemodes.TeamSumo, 2)]
    public void Sumo_ShrinksUntilOneSideIsLeft(string gamemode, int teams)
    {
        using var server = new Server(gamemode, 4, teams, ("interval", "10"));
        Assert.AreEqual(0, server.State.ArenaRadius);
        Assert.IsTrue(server.State.Racers.All(racer => racer.Modifiers!.Health > 1));
        server.Seconds(4);
        Assert.AreEqual(0, server.State.ArenaWarningRadius);
        server.Seconds(3);
        var warned = server.State.ArenaWarningRadius;
        server.Seconds(3);
        var first = server.State.ArenaRadius;
        Assert.AreEqual(first, warned, "what blinked is what fell");
        Assert.AreEqual(0, server.State.ArenaWarningRadius);
        server.Seconds(10);
        Assert.IsLessThan(first, server.State.ArenaRadius);
        server.Seconds(100);
        Assert.AreEqual(1, server.State.ArenaRadius, "the middle tile stays");

        server.Waste(1);
        Assert.AreEqual(MatchPhase.InProgress, server.State.Phase);
        server.Waste(3);

        if (teams > 0)
            server.AssertWon(0, 2);
        else
        {
            server.Waste(0);
            server.AssertWon(2);
        }
    }

    [TestMethod]
    public void Zombie_SpreadsAndLosesToTheClock()
    {
        using var server = new Server(DefaultGamemodes.Zombie, 3, 0, ("minutes", "1"));
        var zombie = server.Role(1).Single();
        var victims = server.Role(0);
        var before = server.State.Racers[victims[0]].CarRevision;
        server.Waste(victims[0], zombie);
        CollectionAssert.AreEquivalent(new[] { zombie, victims[0] }, server.Role(1));
        Assert.AreEqual(1, server.State.Racers[zombie].Score);
        Assert.AreNotEqual(before, server.State.Racers[victims[0]].CarRevision);
        Assert.IsTrue(server.State.Racers[victims[0]].Repaired);
        server.Waste(zombie);
        Assert.IsFalse(server.State.Racers[zombie].Out);
        server.Seconds(60);
        server.AssertWon(victims[1]);
    }

    [TestMethod]
    public void Zombie_WinsByTurningEveryone()
    {
        using var server = new Server(DefaultGamemodes.Zombie, 3);
        var zombie = server.Role(1).Single();
        foreach (var victim in server.Role(0))
            server.Waste(victim, zombie);
        server.AssertWon(zombie);
    }

    [TestMethod]
    public void Zombie_SomebodyElseTurnsWhenTheZombieLeaves()
    {
        using var server = new Server(DefaultGamemodes.Zombie, 3);
        server.Leave(server.Role(1).Single());
        Assert.HasCount(1, server.Role(1).Where(slot => !server.State.Racers[slot].Out).ToArray(), "somebody else turns");
    }

    [TestMethod]
    public void Undead_DeadCarsKeepDrivingAndLastLivingWins()
    {
        using var server = new Server(DefaultGamemodes.Undead, 3);
        server.Waste(0);
        Assert.IsFalse(server.State.Racers[0].Out, "dead cars stay in");
        Assert.AreEqual(1, server.State.Racers[0].Role);
        Assert.IsTrue(server.State.Racers[0].Repaired);
        Assert.IsNotNull(server.State.Racers[0].Paint);
        server.Waste(0);
        Assert.IsFalse(server.State.Racers[0].Out, "undead do not die again");
        Assert.AreEqual(1, server.State.Racers[0].Role);
        server.Waste(1);
        server.AssertWon(2);
        Assert.IsTrue(server.State.Racers[0].Out && server.State.Racers[1].Out, "the undead die");
        Assert.IsFalse(server.State.Racers[2].Out, "the last living player lives");
    }

    [TestMethod]
    public void Undead_FirstLivingCarToFinishWins()
    {
        using var server = new Server(DefaultGamemodes.Undead, 4, 0, ("laps", "2"));
        server.Lap(0, 1);
        server.Waste(0);
        Assert.AreEqual(3, server.State.Racers[0].Place, "the undead rank behind the living");
        server.Lap(0, 2);
        Assert.AreEqual(MatchPhase.InProgress, server.State.Phase, "an undead car's finish is worth nothing");
        server.Lap(2, 1);
        server.Lap(2, 2);
        server.AssertWon(2);
        Assert.IsTrue(server.State.Racers[0].Out, "the undead die");
        Assert.IsFalse(server.State.Racers[1].Out, "the living only lost");
    }

    [TestMethod]
    public void Undead_AloneEndsWhenWasted()
    {
        using var server = new Server(DefaultGamemodes.Undead, 1);
        server.Seconds(2);
        Assert.AreEqual(MatchPhase.InProgress, server.State.Phase, "one car can still race");
        server.Waste(0);
        Assert.AreEqual(MatchPhase.Finished, server.State.Phase);
        Assert.IsEmpty(server.State.Winners);
    }

    [TestMethod]
    public void Undead_LastLivingWinsWhenAnotherLeaves()
    {
        using var server = new Server(DefaultGamemodes.Undead, 3);
        server.Waste(0);
        server.Leave(1);
        server.AssertWon(2);
    }

    [TestMethod]
    public void CarGame_EveryWasteBringsAWeakerCarUntilFormula7Wins()
    {
        using var server = new Server(DefaultGamemodes.CarGame, 3, 0, ("cars", "16"));
        Assert.IsTrue(Enumerable.Range(0, 3).All(slot => server.CarOf(slot) == "nfmm/masheen"));

        server.Waste(1);
        Assert.AreEqual("nfmm/masheen", server.CarOf(0), "nobody gets credit for a car that wrecked itself");

        var cars = new List<string> { server.CarOf(0) };

        for (var i = 1; i < 16; i++)
        {
            server.Waste(1, 0);
            Assert.IsTrue(server.State.Racers[0].Repaired, "the next car is whole");
            cars.Add(server.CarOf(0));
        }

        Assert.HasCount(16, cars.Distinct().ToArray());
        Assert.AreEqual("nfmm/formula7", cars[^1]);
        Assert.AreEqual(MatchPhase.InProgress, server.State.Phase, "reaching the last car is not enough");
        Assert.AreEqual("nfmm/masheen", server.CarOf(1), "being wasted keeps the car");
        server.Waste(2, 0);
        server.AssertWon(0);
    }

    [TestMethod]
    [DataRow("2", 2)]
    [DataRow("", 7)]
    [DataRow("99", 7)]
    public void CarGame_AnyLengthStartsAsMasheenAndEndsAsFormula7(string option, int wastes)
    {
        using var server = new Server(DefaultGamemodes.CarGame, 2, 0, ("cars", option));
        Assert.AreEqual("nfmm/masheen", server.CarOf(0));
        for (var i = 1; i < wastes; i++)
            server.Waste(1, 0);
        Assert.AreEqual("nfmm/formula7", server.CarOf(0));
        server.Waste(1, 0);
        server.AssertWon(0);
    }

    [TestMethod]
    public void CarGame_IsWonByWhoeverStaysWhenTheRestLeave()
    {
        using var server = new Server(DefaultGamemodes.CarGame, 2);
        server.Leave(0);
        server.AssertWon(1);
    }

    [TestMethod]
    public void RandomRaces_SwapCarsAtEveryCheckpointAndStayFair()
    {
        using var server = new Server(DefaultGamemodes.RandomRaces, 3, 0, ("laps", "15"));
        Assert.HasCount(1, Enumerable.Range(0, 3).Select(server.CarOf).Distinct().ToArray(), "everyone starts in the same car");
        var ratings = GamemodeCars.Rated("nfmm").ToDictionary(car => car.Id, car => car.Rating);
        var totals = Enumerable.Range(0, 3).Select(slot => ratings[server.CarOf(slot)]).ToArray();

        for (var lap = 1; lap < 15; lap++)

        for (var gate = 1; gate <= Gates; gate++)

        for (var slot = 0; slot < 3; slot++)
        {
            var before = server.CarOf(slot);
            server.Pass(slot, lap, gate);
            Assert.AreNotEqual(before, server.CarOf(slot));
            totals[slot] += ratings[server.CarOf(slot)];
        }

        Assert.IsLessThan(0.15f, (totals.Max() - totals.Min()) / (14 * Gates + 1), "nobody was given better cars on average");
    }

    [TestMethod]
    public void Juggernaut_PassesToWhoeverDidTheMostDamage()
    {
        using var server = new Server(DefaultGamemodes.Juggernaut, 4, 0, ("minutes", "1"));
        var first = server.State.Focus;
        var others = server.Role(0);
        Assert.AreEqual(10, server.State.Racers[first].Modifiers!.Health);
        server.Seconds(10);
        Assert.IsGreaterThanOrEqualTo(9, server.State.Racers[first].Score);

        server.Waste(others[1], first);
        Assert.AreEqual(first, server.State.Focus);
        var damage = new int[4];
        damage[others[0]] = 100;
        damage[others[1]] = 900;
        server.Waste(first, others[0], damage);
        Assert.AreEqual(others[1], server.State.Focus, "the most damage counts, not the last hit");
        Assert.IsNull(server.State.Racers[first].Car, "back in their own car");
        Assert.AreEqual(1, server.State.Racers[first].Modifiers!.Health);
        Assert.IsFalse(server.State.Racers[first].Repaired);

        server.Seconds(50);
        server.AssertWon(others[1]);
    }

    [TestMethod]
    public void EveryoneLeaving_EndsTheMatch()
    {
        using var server = new Server(DefaultGamemodes.Zombie, 2);
        server.Leave(0);
        server.AssertWon(1);

        using var empty = new Server(DefaultGamemodes.RandomRaces, 1);
        empty.Leave(0);
        Assert.AreEqual(MatchPhase.Finished, empty.State.Phase);
    }
}
