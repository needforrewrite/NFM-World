using NFMWorld.PluginSystem;
using NFMWorldLibrary;
using NFMWorldLibrary.Backend;
using NFMWorldLibrary.Backend.Gamemodes;
using NFMWorldLibrary.Gamemodes;
using NFMWorldLibrary.Gamemodes.Match;
using NFMWorldLibrary.Gamemodes.RaceHost;
using NFMWorldLibrary.Multiplayer;
using NFMWorldLibrary.Plugins;
using NFMWorldLibrary.Util;
using f64Vector3 = FixedMathSharp.Vector3d;

namespace NFMWorld.Library.Test;

/// <summary>Both sides of each match gamemode, sandboxed as shipped, driving real cars.</summary>
[TestClass]
public class MatchGamemodeRunTests
{
    [ClassInitialize]
    public static void Load(TestContext context) => StockModels.EnsureLoaded(context);

    private sealed class Race : IGamemodeContext, IClientCallbacks, IDisposable
    {
        private readonly BaseGamemodeFactory _factory;
        private readonly LocalRaceHost _host;

        public MatchGamemode Gamemode { get; }
        public BackendStage CurrentStage { get; }
        public RaceState RaceState { get; private set; } = RaceState.WaitingToStart;
        public IClientCallbacks ClientCallbacks => this;
        public RaceResults? Results { get; private set; }

        public Race(string gamemode, string stage, int players, params (string, string)[] options)
        {
            var parameters = new ClientGamemodeParameters
            {
                Players =
                [
                    .. Enumerable.Range(0, players).Select(slot => new ClientSidePlayerInfo
                        {
                            PlayerName = $"P{slot}", CarName = "nfmm/radicalone", Color = default,
                            IsClientPlayer = slot == 0, IsBot = slot > 0
                        }
                    )
                ]
            };
            CurrentStage = new BackendStage(stage);
            _factory = GamemodeFactory.Create(gamemode, options.ToDictionary(option => option.Item1, option => option.Item2));
            _host = LocalRaceHost.CreateDeferred(stage, _factory, parameters);
            Gamemode = (MatchGamemode)_factory.CreateGameMode(parameters, this);
            _host.ServerEventReceived += payload => Gamemode.OnServerEvent(payload.Span);
            _host.ServerStateReceived += payload => Gamemode.OnServerState(payload.Span);
            _host.GameFinished += results => Results = results;
            _host.InitializeStage(CurrentStage);
            Gamemode.Begin();
            _host.Start();
            while (Gamemode.State!.Phase != MatchPhase.InProgress)
                _host.Update();
            RaceState = RaceState.InProgress;
        }

        public BackendCar Car(int slot) => Gamemode.Players[slot].Car!;

        public void Tick()
        {
            // The game loop clears it every frame.
            FrameTrace.ClearMessages();
            _host.Update();
            Gamemode.GameTick();
            for (var slot = 0; slot < Gamemode.Players.Count; slot++)
                _host.SendPlayerStateForSlot(slot, PlayerState.CreateFrom(0, Car(slot)));
        }

        public void Seconds(double seconds)
        {
            for (var i = 0; i < seconds * 63 && Results is null; i++)
                Tick();
        }

        public void Waste(int slot)
        {
            var car = Car(slot);
            car.CarPhysics.DamagePoints = car.Stats.Maxmag + 1;
            for (var i = 0; i < 63 && !car.CarPhysics.Wasted; i++)
                Tick();
            Tick();
        }

        public void SendServerEvent(ReadOnlySpan<byte> payload) => _host.SendServerEvent(payload.ToArray());

        public void UpdatePlayers(IReadOnlyList<ClientSidePlayer> players)
        {
        }

        public void ResetCheckpointGlow()
        {
        }

        public void UpdateCheckpointGlow(ushort currentCheckpoint, bool isFinish)
        {
        }

        public IClientCarCallbacks GetClientCarCallbacks(BackendCar car) => new CarCallbacks();

        public void Dispose()
        {
            _host.Dispose();
            Gamemode.End();
            _factory.End();
        }
    }

    private sealed class CarCallbacks : IClientCarCallbacks
    {
        public bool CastsShadow { get; set; }
        public bool? GetsShadowed { get; set; }
        public float? AlphaOverride { get; set; }
        public bool? Glow { get; set; }
        public bool? Finish { get; set; }
    }

    [TestMethod]
    [DataRow(DefaultGamemodes.Knockout)]
    [DataRow(DefaultGamemodes.Bomb)]
    [DataRow(DefaultGamemodes.Stunts)]
    [DataRow(DefaultGamemodes.Gauntlet)]
    [DataRow(DefaultGamemodes.Escort)]
    [DataRow(DefaultGamemodes.Sumo)]
    [DataRow(DefaultGamemodes.TeamSumo)]
    [DataRow(DefaultGamemodes.Zombie)]
    [DataRow(DefaultGamemodes.Undead)]
    [DataRow(DefaultGamemodes.CarGame)]
    [DataRow(DefaultGamemodes.RandomRaces)]
    [DataRow(DefaultGamemodes.Juggernaut)]
    public void EveryMode_RunsWithBots(string id)
    {
        using var race = new Race(id, GamemodeCatalog.Info(id)!.Arena ?? "nfm1/1_introductory", 4);
        var starts = Enumerable.Range(0, 4).Select(slot => race.Car(slot).Position).ToArray();
        var teams = race.Gamemode.Players.Select(player => player.Info.Team).ToArray();

        for (var slot = 0; slot < 4; slot++)
        {
            var car = race.Gamemode.StateOf(slot)!.Car ?? "nfmm/radicalone";
            Assert.AreEqual(
                BackendGameSparker.GetCar(car).Rad.Stats.Name,
                race.Car(slot).Stats.Name,
                "the assigned car stands on the grid"
            );

            if (teams[slot] > 0)
            {
                Assert.AreEqual(GamemodeTeams.Color(teams[slot]), race.Gamemode.Players[slot].Info.Livery);
                Assert.AreEqual(GamemodeTeams.Color(teams[slot]), race.Gamemode.TeamFor(race.Gamemode.Players[slot])!.Color);
            }
        }

        // A fast bot may be passing its start again by the end, so what counts is how far it got.
        var played = new bool[4];

        for (var second = 0; second < 20; second++)
        {
            race.Seconds(1);
            for (var slot = 1; slot < 4; slot++)
                played[slot] |= (race.Car(slot).Position - starts[slot]).Magnitude > 500;
        }

        Assert.IsTrue(played[1] && played[2] && played[3], "the bots play");
        Assert.IsNotEmpty(race.Gamemode.GetHudWidgets().Select(widget => widget.Readout?.Invoke() ?? "").ToArray());
    }

    [TestMethod]
    public void Sumo_BotsFightWithoutDrivingOffTheEdge()
    {
        using var race = new Race(DefaultGamemodes.Sumo, "arenas/sumo", 5, ("interval", "60"));
        race.Seconds(5);
        Assert.IsTrue(race.Gamemode.Players.All(player => player.Car!.Position.Y < -1900));
        Assert.IsTrue(race.Gamemode.Players.Any(player => player.Car!.CarPhysics.DamagePoints > 0), "they do ram each other");
    }

    [TestMethod]
    [DataRow(DefaultGamemodes.Knockout)]
    [DataRow(DefaultGamemodes.TeamSumo)]
    [DataRow(DefaultGamemodes.Undead)]
    public void Bots_PlayAMatchToItsEnd(string id)
    {
        using var race = new Race(id, GamemodeCatalog.Info(id)!.Arena ?? "nfm1/1_introductory", 4);
        race.Seconds(300);
        Assert.IsNotNull(race.Results);
        Assert.IsNotEmpty(race.Gamemode.State!.Winners);
        Assert.HasCount(4, race.Results.Value.Standings);
    }

    [TestMethod]
    public void SumoArena_HoldsCarsUntilItFallsAway()
    {
        using var race = new Race(DefaultGamemodes.Sumo, "arenas/sumo", 2, ("interval", "10"));
        race.Seconds(1);
        Assert.IsFalse(race.Car(0).CarPhysics.Wasted);
        Assert.AreEqual(-2000, (double)race.Car(0).Position.Y, 200, "it stands on the platform");

        race.CurrentStage.CollapseArena(1);
        for (var i = 0; i < 63 * 10 && !race.Car(0).CarPhysics.Wasted; i++)
            race.Tick();
        Assert.IsTrue(race.Car(0).CarPhysics.Wasted, "fell in the sea");
        race.Tick();
        race.Tick();
        Assert.IsTrue(race.Gamemode.StateOf(0)!.Out);

        race.CurrentStage.ResetDestruction();
        Assert.IsTrue(race.CurrentStage.Pieces.Count > 200, "a restart brings the platform back");
    }

    [TestMethod]
    public void SumoArena_MarksTheTilesThatFallNext()
    {
        // Alone, because a bot could end the match before the platform shrinks.
        using var race = new Race(DefaultGamemodes.Sumo, "arenas/sumo", 1, ("interval", "10"));
        int Marked() => race.CurrentStage.Pieces.Count(piece => piece is StageObject { AboutToCollapse: true });
        var tiles = race.CurrentStage.Pieces.Count;
        race.Seconds(4);
        Assert.AreEqual(0, Marked());
        race.Seconds(3);
        Assert.AreEqual(56, Marked(), "the outer ring of 15 x 15");
        race.Seconds(3.5);
        Assert.AreEqual(tiles - 56, race.CurrentStage.Pieces.Count);
        Assert.AreEqual(0, Marked());
    }

    [TestMethod]
    [DataRow(4)]
    [DataRow(7)]
    public void Escort_EscortedCarsStartAtTheFront(int players)
    {
        using var race = new Race(DefaultGamemodes.Escort, "nfm1/1_introductory", players);
        var escorted = Enumerable.Range(0, players).Where(slot => race.Gamemode.RoleOf(slot) == 1).ToArray();
        var escorts = Enumerable.Range(0, players).Except(escorted).ToArray();
        Assert.HasCount(2, escorted);
        // This stage's grid faces +Z.
        Assert.IsGreaterThanOrEqualTo(
            escorts.Max(slot => (double)race.Car(slot).Position.Z),
            escorted.Min(slot => (double)race.Car(slot).Position.Z)
        );
        Assert.AreEqual(
            players,
            Enumerable.Range(0, players).Select(slot => (race.Car(slot).Position.X, race.Car(slot).Position.Z)).Distinct()
                .Count(),
            "everyone has a place of their own"
        );
    }

    [TestMethod]
    public void Zombie_VictimsComeBackAsZombiesInTheirCar()
    {
        using var race = new Race(DefaultGamemodes.Zombie, "nfm1/1_introductory", 3);
        var victim = race.Gamemode.RoleOf(0) == 0 ? 0 : 1;
        var weak = race.Car(victim).Stats.Maxmag;
        var widgets = race.Gamemode.GetHudWidgets();
        string Shown(string label) => widgets.Single(widget => widget.Label == label).Readout!();
        Assert.AreEqual("Survivors", race.Gamemode.TeamFor(race.Gamemode.Players[victim])!.Name);
        Assert.AreEqual(("2", "1"), (Shown("SURVIVORS"), Shown("ZOMBIES")));
        race.Waste(victim);
        Assert.AreEqual(1, race.Gamemode.RoleOf(victim));
        Assert.AreEqual("Zombies", race.Gamemode.TeamFor(race.Gamemode.Players[victim])!.Name);
        Assert.AreEqual(("1", "2"), (Shown("SURVIVORS"), Shown("ZOMBIES")));
        Assert.IsFalse(race.Car(victim).CarPhysics.Wasted, "back at once");
        Assert.IsNotNull(race.Gamemode.StateOf(victim)!.Paint);
        Assert.IsGreaterThan(weak, race.Car(victim).Stats.Maxmag);
    }

    [TestMethod]
    public void Zombie_ZombiesWaitForTheHeadStart()
    {
        using var race = new Race(DefaultGamemodes.Zombie, "nfm1/1_introductory", 3);
        var zombie = race.Gamemode.Players.Single(player => race.Gamemode.RoleOf(player.Index) == 1);
        var survivor = race.Gamemode.Players.First(player => player.Index > 0 && race.Gamemode.RoleOf(player.Index) == 0);
        Assert.AreEqual(5, race.Gamemode.StateOf(zombie.Index)!.HeldSeconds);
        var zombieStart = race.Car(zombie.Index).Position;
        var survivorStart = race.Car(survivor.Index).Position;
        race.Seconds(3);
        Assert.IsTrue((race.Car(zombie.Index).Position - zombieStart).Magnitude < 5, "held in place");
        Assert.IsGreaterThan(500, (race.Car(survivor.Index).Position - survivorStart).Magnitude, "survivors get away");
        race.Seconds(3);
        Assert.AreEqual(0, race.Gamemode.StateOf(zombie.Index)!.HeldSeconds);
        Assert.IsFalse(race.Car(zombie.Index).CarPhysics.Halted, "let go");
        // The test roster's first slot has no driver, so only a bot zombie drives off.
        if (zombie.Index > 0)
            Assert.IsGreaterThan(500, (race.Car(zombie.Index).Position - zombieStart).Magnitude, "and drives off");
    }

    [TestMethod]
    public void Undead_DeadCarDrivesOnAndUndeadAreHiddenFromTargets()
    {
        using var race = new Race(DefaultGamemodes.Undead, "nfm1/1_introductory", 3);
        var victim = 1;
        Assert.IsFalse(race.Car(victim).Undead);
        race.Waste(victim);
        Assert.IsFalse(race.Car(victim).CarPhysics.Wasted, "back at once");
        Assert.IsTrue(race.Car(victim).Undead, "on fire");
        Assert.AreEqual(1, race.Gamemode.RoleOf(victim));
        Assert.AreEqual("Undead", race.Gamemode.TeamFor(race.Gamemode.Players[victim])!.Name);
        Assert.AreEqual(BotObjective.Attack, race.Gamemode.BotObjectiveFor(race.Gamemode.Players[victim]));
        Assert.AreEqual(BotObjective.Flee, race.Gamemode.BotObjectiveFor(race.Gamemode.Players[2]));
        var widgets = race.Gamemode.GetHudWidgets();
        Assert.AreEqual("LIVING", widgets.Single(widget => widget.Label == "YOU ARE").Readout!());
        Assert.AreEqual(
            ("2", "1"),
            (widgets.Single(w => w.Label == "LIVING").Readout!(), widgets.Single(w => w.Label == "UNDEAD").Readout!())
        );
        Assert.IsFalse(race.Gamemode.Races(victim), "its laps no longer count");
        var start = race.Car(victim).Position;
        race.Seconds(1);
        Assert.IsGreaterThan(100, (race.Car(victim).Position - start).Magnitude, "keeps driving");
        Assert.AreEqual(2, race.Car(victim).Placement, "behind the living");

        using var end = new Race(DefaultGamemodes.Undead, "nfm1/1_introductory", 3);
        end.Waste(1);
        end.Waste(2);
        Assert.IsNotNull(end.Results);
        Assert.AreEqual(0, end.Results.Value.Standings[0].FinishPosition);
        Assert.IsFalse(end.Gamemode.StateOf(0)!.Out, "the last living player wins");
        Assert.IsTrue(end.Gamemode.StateOf(1)!.Out && end.Gamemode.StateOf(2)!.Out, "the undead die");
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void CarGame_KillerDrivesOnInTheNextCar(bool bothWasted)
    {
        using var race = new Race(DefaultGamemodes.CarGame, "nfm1/1_introductory", 3, ("cars", "2"));
        Assert.AreEqual("Formula 7", race.Gamemode.GetHudWidgets().Single(widget => widget.Label == "NEXT CAR").Readout!());

        if (bothWasted)
        {
            race.Waste(0);
            Assert.IsTrue(race.Car(0).CarPhysics.Wasted);
        }

        race.Car(1).CarPhysics.LastDamageFrom = 0;
        race.Waste(1);
        Assert.AreEqual("Formula 7", race.Car(0).Stats.Name);
        Assert.AreEqual("M A S H E E N", race.Car(1).Stats.Name);
        Assert.AreEqual(bothWasted, race.Car(0).CarPhysics.Wasted, "a wreck waits for its respawn");
        Assert.AreEqual("WIN!", race.Gamemode.GetHudWidgets().Single(widget => widget.Label == "NEXT CAR").Readout!());

        race.Seconds(3.5);
        Assert.IsFalse(race.Car(0).CarPhysics.Wasted);
        Assert.IsFalse(race.Car(1).CarPhysics.Wasted);
        Assert.AreEqual("Formula 7", race.Car(0).Stats.Name, "a respawn keeps the car");
    }

    [TestMethod]
    public void AttackingBots_DoNotStayWedged()
    {
        using var race = new Race(DefaultGamemodes.CarGame, "nfm1/1_introductory", 4);
        var anchors = Enumerable.Range(0, 4).Select(slot => race.Car(slot).Position).ToArray();
        var ticks = new int[4];

        for (var tick = 0; tick < 63 * 150 && race.Results is null; tick++)
        {
            race.Tick();

            for (var slot = 1; slot < 4; slot++)
            {
                var car = race.Car(slot);

                if (car.CarPhysics.Wasted || (car.Position - anchors[slot]).Magnitude > 700)
                {
                    anchors[slot] = car.Position;
                    ticks[slot] = 0;
                }
                else
                    Assert.IsLessThan(63 * 30, ++ticks[slot], $"bot {slot} is stuck at {car.Position}");
            }
        }
    }

    [TestMethod]
    public void IsWaterAt_TellsWallsFromTheSea()
    {
        var walled = new BackendStage("nfm1/1_introductory");
        var navigation = walled.Navigation;
        var walls = 0;

        for (var z = navigation.WallMinZ; z < navigation.WallMaxZ; z += 100)
        {
            var x = navigation.WallMaxX;
            Assert.IsFalse(navigation.IsWaterAt(x, z), "a wall is not water");
            if (!navigation.TryGetSupportNear(x, z, World.Ground, out _))
                walls++;
        }

        Assert.IsGreaterThan(0, walls, "the wall was probed");

        var arena = new BackendStage("arenas/sumo").Navigation;
        Assert.IsFalse(arena.IsWaterAt(0, 0), "the platform stands over the sea");
        Assert.IsTrue(arena.IsWaterAt(30_000, 0));
    }

    [TestMethod]
    public void Zombie_BotsOnlyTheZombiesHunt()
    {
        using var race = new Race(DefaultGamemodes.Zombie, "nfm1/1_introductory", 3);
        var zombie = race.Gamemode.Players.Single(player => race.Gamemode.RoleOf(player.Index) == 1);
        var survivor = race.Gamemode.Players.First(player => race.Gamemode.RoleOf(player.Index) == 0);
        Assert.AreEqual(BotObjective.Attack, race.Gamemode.BotObjectiveFor(zombie));
        Assert.AreEqual(BotObjective.Flee, race.Gamemode.BotObjectiveFor(survivor));
        Assert.IsTrue(race.Gamemode.BotMayAttack(zombie, survivor));
        Assert.IsFalse(race.Gamemode.BotMayAttack(survivor, zombie));
        Assert.IsFalse(race.Gamemode.BotMayAttack(survivor, race.Gamemode.Players.First(p => p != survivor && p != zombie)));
    }

    [TestMethod]
    public void Juggernaut_BotsChaseTheJuggernautWhichFleesAndRams()
    {
        using var race = new Race(DefaultGamemodes.Juggernaut, "nfm1/1_introductory", 3);
        var focus = race.Gamemode.State!.Focus;
        var juggernaut = race.Gamemode.Players[focus];
        var others = race.Gamemode.Players.Where(player => player.Index != focus).ToArray();
        var challenger = others[0];
        Assert.AreEqual(BotObjective.Flee, race.Gamemode.BotObjectiveFor(juggernaut));
        Assert.IsTrue(
            race.Gamemode.Players.All(
                player => player.Index == focus || race.Gamemode.BotObjectiveFor(player) == BotObjective.Attack
            )
        );
        Assert.IsTrue(race.Gamemode.BotMayAttack(juggernaut, challenger), "the juggernaut may ram");
        Assert.IsTrue(race.Gamemode.BotMayAttack(challenger, juggernaut), "challengers go for the juggernaut");
        Assert.IsFalse(race.Gamemode.BotMayAttack(challenger, others[1]), "challengers do not hunt each other");
    }

    [TestMethod]
    public void Gauntlet_HunterRespawnsAfterFiveSeconds()
    {
        using var race = new Race(DefaultGamemodes.Gauntlet, "nfm1/1_introductory", 3);
        var hunter = Enumerable.Range(0, 3).Single(slot => race.Gamemode.RoleOf(slot) == 1);
        race.Waste(hunter);
        Assert.IsTrue(race.Car(hunter).CarPhysics.Wasted);
        race.Seconds(4.5);
        Assert.IsTrue(race.Car(hunter).CarPhysics.Wasted);
        race.Seconds(1);
        Assert.IsFalse(race.Car(hunter).CarPhysics.Wasted);
    }

    [TestMethod]
    public void Invulnerable_CarsTakeNoDamageAndKeepFullPower()
    {
        using var race = new Race(DefaultGamemodes.Stunts, "nfm1/1_introductory", 2);
        race.Car(0).CarPhysics.Power = 20;
        race.Waste(0);
        Assert.IsFalse(race.Car(0).CarPhysics.Wasted);
        Assert.AreEqual(0, race.Car(0).CarPhysics.DamagePoints);
        Assert.IsGreaterThan(97, (float)race.Car(0).CarPhysics.Power);
    }

    [TestMethod]
    public void SwappingCars_KeepsSpeedAndShareOfDamage()
    {
        using var race = new Race(DefaultGamemodes.RandomRaces, "nfm1/1_introductory", 2);
        race.Seconds(6);
        var before = race.Car(1);
        before.CarPhysics.DamagePoints = before.Stats.Maxmag / 2;
        var after = new BackendCar(
            new ClientSidePlayerInfo
            {
                PlayerName = "", CarName = "nfmm/masheen", Color = default, IsBot = false, IsClientPlayer = false
            },
            1,
            0,
            0
        );
        after.TakeOver(before, repaired: false);
        Assert.AreEqual(before.Position.Y + before.GroundAt, after.Position.Y + after.GroundAt, "on the same ground");
        Assert.AreEqual((double)before.CarPhysics.ForwardSpeed, (double)after.CarPhysics.ForwardSpeed, 1);
        Assert.AreEqual(0.5, (double)after.CarPhysics.DamagePoints / after.Stats.Maxmag, 0.01);
    }

    [TestMethod]
    public void SwappingCars_InTheAir_KeepsTheStuntAndItsControl()
    {
        using var race = new Race(DefaultGamemodes.Knockout, "nfm1/1_introductory", 2);
        var before = race.Car(0);
        before.Position = new f64Vector3(before.Position.X, before.Position.Y - 4000, before.Position.Z);

        void Fly(BackendCar car, bool handbrake, int ticks)
        {
            for (var tick = 0; tick < ticks; tick++)
            {
                FrameTrace.ClearMessages();
                car.Control.Handb = handbrake;
                car.Control.Up = true;
                car.Drive(race.CurrentStage);
            }
        }

        Fly(before, handbrake: false, 3);
        Fly(before, handbrake: true, 10);
        var turned = before.CarPhysics.TotalStuntZy;
        Assert.AreEqual(2, before.CarPhysics.StuntState);
        Assert.IsGreaterThan(10, (double)turned);

        var after = new BackendCar(before.Player, 0, 0, 0);
        after.TakeOver(before, repaired: false);
        Fly(after, handbrake: false, 10);
        Assert.IsGreaterThan(
            (double)turned + 10,
            (double)after.CarPhysics.TotalStuntZy,
            "the flip goes on without a new handbrake press"
        );
    }

    [TestMethod]
    public void HandedOutCars_StartWithTheStagesAirchecks()
    {
        using var race = new Race(DefaultGamemodes.RandomRaces, "mp/evil_clown", 2);
        var navigation = race.CurrentStage.Navigation;
        var known = navigation.AirCache.Keys.Select(key => key.Model).ToHashSet();

        foreach (var car in BackendGameSparker.cars[Collection.NFMM].Where(BackendCar.IsDrivable))
            Assert.Contains(navigation.AirModelKey(car), known, car.FileName);
    }
}
