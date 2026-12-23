using TightPack;
using NFMWorld.Sentry;
using NFMWorldLibrary;
using NFMWorldLibrary.Anticheat;
using NFMWorldLibrary.Backend;
using NFMWorldLibrary.Backend.Gamemodes;
using NFMWorldLibrary.Gamemodes;
using NFMWorldLibrary.Gamemodes.DotNet;
using NFMWorldLibrary.Files;
using NFMWorldLibrary.Multiplayer;
using NFMWorldLibrary.Rad;
using NFMWorldLibrary.Util;
using f64Euler = NFMWorldLibrary.FixedMath.f64Euler;
using f64Vector3 = FixedMathSharp.Vector3d;
using fix64 = FixedMathSharp.Fixed64;

namespace NFMWorld.Library.Test;

[TestClass]
public class TimeTrialMultiplayerTests
{
    private static readonly Guid FirstId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid SecondId = Guid.Parse("22222222-2222-2222-2222-222222222222");

    [ClassInitialize]
    public static void InitSentry(TestContext _)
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
            // Sentry is shared with the other physics tests.
        }
    }

    [TestInitialize]
    public void MountWriteRoot()
        => TheVFS.VFS.MountWriteDestination(
            Path.Combine(Path.GetTempPath(), "nfmw-tt-tests", Guid.NewGuid().ToString("N"))
        );

    private static BackendStage CreateStage(int checkpoints = 2, ushort laps = 1)
    {
        var stage = new BackendStage("timetrial-test", new StageLoader { nlaps = laps });
        for (var i = 0; i < checkpoints; i++)
            stage.Checkpoints.Add(
                StageObject.CreateDefaultObject(
                    new Rad3d([], CarStats.Default, new Rad3dWheelDef[4], null, [], [], false, [], "checkpoint"),
                    new f64Vector3(100_000 + i * 20_000, World.Ground, 0),
                    f64Euler.Identity,
                    PiecePlacementType.CheckPoint,
                    AiNodeKind.CheckPoint
                )
            );

        return stage;
    }

    private static BaseGamemodeFactory CreateFactory(
        bool simulation = false,
        SavedTimeTrial[]? ghosts = null,
        string[]? ghostNames = null,
        bool localBest = false
    )
    {
        TheVFS.VFS.MountDirectory(AppContext.BaseDirectory);

        var config = new Dictionary<string, object> { ["simulation"] = simulation };

        if (ghosts is not null)
            config["ghosts"] = ghosts;
        if (ghostNames is not null)
            config["ghostNames"] = ghostNames;
        if (localBest)
            config["localBest"] = true;

        return GamemodeFactory.Create("nfmm/timetrial", config);
    }

    private static byte[] Event(BaseGamemodeFactory factory, string name, params object[] args)
    {
        var type = ((NativeGamemodeFactory)factory).Plugin.Assembly.GetExportedTypes().Single(t => t.Name == name);
        var instance = Activator.CreateInstance(type, args);

        return TightPackSerializer.SerializeUntyped(name == "RaceStateEvent" ? type : type.BaseType!, instance);
    }

    private sealed class CarCallbacks : IClientCarCallbacks
    {
        public bool CastsShadow { get; set; }
        public bool? GetsShadowed { get; set; }
        public float? AlphaOverride { get; set; }
        public bool? Glow { get; set; }
        public bool? Finish { get; set; }
    }

    private sealed class ClientContext(BackendStage stage, bool multiplayer) : IGamemodeContext, IClientCallbacks
    {
        public BackendStage CurrentStage => stage;
        public RaceState RaceState => RaceState.InProgress;
        public bool IsMultiplayer => multiplayer;
        public IClientCallbacks ClientCallbacks => this;
        public Dictionary<BackendCar, CarCallbacks> Cars { get; } = [];
        public List<byte[]> Sent { get; } = [];
        public int Restarts { get; private set; }
        public void RaceRestarted() => Restarts++;
        public Func<RankedRunTicket?> NextRun { get; set; } = () => null;
        public RankedRunTicket? RequestRankedRun(StageLoader stage, Rad3d car) => NextRun();
        public SavedTimeTrial? Completed { get; private set; }

        public void TimeTrialCompleted(SavedTimeTrial recording, bool saveBest)
        {
            Completed = recording;
            if (saveBest)
                recording.Save();
        }

        public void ResetCheckpointGlow()
        {
        }

        public void UpdateCheckpointGlow(ushort currentCheckpoint, bool isFinish)
        {
        }

        public IClientCarCallbacks GetClientCarCallbacks(BackendCar car)
        {
            if (!Cars.TryGetValue(car, out var callbacks))
                Cars[car] = callbacks = new CarCallbacks();

            return callbacks;
        }

        public void SendServerEvent(ReadOnlySpan<byte> payload) => Sent.Add(payload.ToArray());

        public void UpdatePlayers(IReadOnlyList<ClientSidePlayer> players)
        {
        }
    }

    private sealed class ClientRace : IDisposable
    {
        private readonly string _carName;
        public BaseGamemodeFactory Factory { get; }
        public BaseClientGamemode Client { get; }
        public ClientContext Context { get; }

        public ClientRace(
            int localSlot = 1,
            bool simulation = false,
            int checkpoints = 2,
            bool multiplayer = true,
            SavedTimeTrial[]? ghosts = null,
            string[]? ghostNames = null,
            ushort laps = 1,
            bool localBest = false,
            string? carName = null,
            Rad3d? carModel = null
        )
        {
            _carName = carName ?? $"timetrial-test/{Guid.NewGuid():N}";
            BackendGameSparker.dynamic_models.Add(
                _carName,
                (0, carModel ?? new Rad3d([], CarStats.Default, new Rad3dWheelDef[4], null, [], [], false, [], _carName))
            );
            Factory = CreateFactory(simulation, ghosts, ghostNames, localBest);
            Context = new ClientContext(CreateStage(checkpoints, laps), multiplayer);
            Client = (BaseClientGamemode)Factory.CreateGameMode(
                new ClientGamemodeParameters
                {
                    Players = Enumerable.Range(0, multiplayer ? 2 : 1).Select(i => new ClientSidePlayerInfo(
                            $"Player {i}",
                            _carName,
                            new Color3(255, 0, 0),
                            isBot: false,
                            isClientPlayer: i == localSlot
                        )
                    ).ToList()
                },
                Context
            );
            Client.Begin();
        }

        public string CarName => _carName;

        public void Start() => Client.OnServerState(Event(Factory, "RaceStateEvent", true, 0));

        public void Dispose()
        {
            Client.End();
            Factory.End();
            BackendGameSparker.dynamic_models.Remove(_carName);
        }
    }

    private sealed class ServerContext : IServerGamemodeContext
    {
        public BackendStage CurrentStage { get; } = CreateStage();
        public List<byte[]> Broadcasts { get; } = [];
        public f64Vector3? GetPlayerPosition(Guid playerId) => null;
        public bool? IsPlayerWasted(Guid playerId) => null;
        public void BroadcastEvent(ReadOnlyMemory<byte> payload) => Broadcasts.Add(payload.ToArray());
    }

    private static IServerGamemode CreateServer(BaseGamemodeFactory factory, ServerContext context)
    {
        var server = factory.CreateServerGamemode(
            new ServerGamemodeParameters
            {
                Players = new List<ServerSidePlayerInfo>
                {
                    new() { Id = FirstId, PlayerName = "first", CarName = "test", Color = default },
                    new() { Id = SecondId, PlayerName = "second", CarName = "test", Color = default }
                }
            },
            context
        )!;
        server.Begin();

        return server;
    }

    private static void StartServer(IServerGamemode server)
    {
        server.StartRace();
        for (var i = 0; i < GamemodeUtils.ServerCountdownInterval * 3; i++)
            server.GameTick();
    }

    [TestMethod]
    public void Begin_ConstructsEveryRosterCarAndUsesTheActualLocalSlot()
    {
        using var race = new ClientRace();
        var client = race.Client;
        Assert.AreSame(client.Players[1], client.ClientPlayer);
        Assert.IsNotNull(client.Players[0].Car, "relayed states can arrive before the first game tick");
        Assert.IsNotNull(client.Players[1].Car);
        Assert.AreEqual(1, client.ClientPlayer!.Car!.CarPhysics.Im);
        Assert.IsFalse(client.Players[0].IsFake, "a real opponent must stay in the real-player roster");
        Assert.IsFalse(client.Players[1].IsFake);
        Assert.AreEqual(0.5f, race.Context.Cars[client.Players[0].Car!].AlphaOverride);
        Assert.IsFalse(race.Context.Cars.ContainsKey(client.ClientPlayer.Car), "the local car stays opaque");
        Assert.AreEqual(0, race.Context.Restarts, "initialization must not restart the host");
        var relayedPosition = new f64Vector3(15_000, World.Ground, 20_000);
        client.Players[0].Car!.Position = relayedPosition;
        client.GameTick();
        Assert.AreEqual(relayedPosition, client.Players[0].Car!.Position, "the first tick must not erase a received state");
    }

    [TestMethod]
    public void RemoteGhost_AdvancesIndependentlyAfterTheLocalPlayerFinishes()
    {
        using var race = new ClientRace(simulation: true);
        var own = race.Client.ClientPlayer!.Car!;
        var remote = race.Client.Players[0].Car!;
        own.CurrentLap = 1;
        remote.Control.Up = true;

        race.Client.GameTick();
        Assert.IsTrue(own.CarPhysics.Halted);
        Assert.IsFalse(remote.CarPhysics.Halted, "the other player is still racing");
        Assert.AreEqual(1, race.Context.Sent.Count);
        var position = remote.Position;
        for (var i = 0; i < 20; i++)
            race.Client.GameTick();

        Assert.AreNotEqual(position, remote.Position);
        Assert.IsFalse(remote.CarPhysics.Halted);
        Assert.AreEqual(1, race.Context.Sent.Count, "finish is reported once, by the local slot only");
        StringAssert.Contains(race.Client.HudState.StateText ?? "", "Waiting for other players");
        Assert.IsFalse((race.Client.HudState.StateText ?? "").Contains("Press R"));
    }

    [TestMethod]
    public void TimeTrial_IsNotAnOnlineLobbyGamemode()
    {
        // Time trials are singleplayer runs ranked by uploaded ghosts; a hosted race is not a
        // valid way to produce one.
        Assert.IsFalse(MultiplayerContentPolicy.IsAcceptedGamemode(DefaultGamemodes.TimeTrial));
        Assert.IsFalse(MultiplayerContentPolicy.Gamemodes.Contains(DefaultGamemodes.TimeTrial));
        Assert.IsTrue(MultiplayerContentPolicy.IsAcceptedGamemode(DefaultGamemodes.PvP));
    }

    [TestMethod]
    public void ConfiguredGhosts_UseTheirRecordedCarAppearanceAndAreReportedOnTheHud()
    {
        var carName = $"timetrial-test/{Guid.NewGuid():N}";
        var local = Model(new Color3(200, 30, 30), new Color3(80, 80, 80), new Color3(90, 90, 90));
        var first = Model(new Color3(30, 200, 30), new Color3(170, 170, 170), new Color3(30, 60, 200));
        var second = Model(new Color3(30, 30, 200), new Color3(220, 220, 220), new Color3(200, 60, 30));
        var ghosts = new[]
        {
            SavedTimeTrial.Load(Ghost(20, first).ToBytes())!,
            SavedTimeTrial.Load(Ghost(30, second).ToBytes())!
        };
        using var race = new ClientRace(
            localSlot: 0,
            multiplayer: false,
            ghosts: ghosts,
            ghostNames: ["alpha", "beta"],
            carName: carName,
            carModel: local
        );

        Assert.AreEqual(3, race.Client.NumPlayers, "the local car plus both selected ghosts");
        Assert.AreEqual(3, race.Client.HudState.TotalRacers);
        Assert.HasCount(2, race.Client.HudState.Ghosts);
        CollectionAssert.AreEqual(
            new[] { "alpha", "beta" },
            race.Client.HudState.Ghosts.Select(ghost => ghost.Name).ToArray()
        );
        CollectionAssert.AreEqual(new[] { 20, 30 }, race.Client.HudState.Ghosts.Select(ghost => ghost.TotalTicks).ToArray());

        var models = new[] { local, first, second };

        for (var i = 0; i < models.Length; i++)
        {
            var actual = race.Client.Players[i].Car!.Rad;
            Assert.AreEqual(models[i].Polys[0].Color, actual.Polys[0].Color);
            Assert.AreEqual(models[i].Wheels[0].Polys![0].Color, actual.Wheels[0].Polys![0].Color);
            Assert.AreEqual(models[i].Rims, actual.Rims);
        }

        for (var i = 0; i < GamemodeUtils.CountdownInterval * 4; i++)
            race.Client.GameTick();

        Assert.AreEqual(3, race.Client.HudState.TotalRacers);
        Assert.AreEqual(2, race.Client.HudState.Ghosts.Count);
        Assert.IsTrue(race.Client.Players.Skip(1).All(player => player.Car is not null));

        Rad3d Model(Color3 body, Color3 wheel, Color3 rims)
        {
            var poly = new Rad3dPoly(body, 0, PolyType.Flat, null, 0, [Vector3.Zero, Vector3.UnitY * 10, Vector3.UnitZ * 10]);
            var wheels = new Rad3dWheelDef[4];
            Array.Fill(wheels, new Rad3dWheelDef(default, 0, 20, 20, [poly with { Color = wheel }]));

            return new Rad3d([], CarStats.Default, wheels, new Rad3dRimsDef(rims, 20, 30), [], [poly], false, [], carName);
        }
    }

    [TestMethod]
    public void GhostWithoutAnEmbeddedCar_UsesTheInstalledModel()
    {
        var carName = $"timetrial-test/{Guid.NewGuid():N}";
        var recording = Ghost(20);
        recording.CarName = carName;
        recording.CarData = null;

        using var race = new ClientRace(localSlot: 0, multiplayer: false, ghosts: [recording], carName: carName);
        Assert.AreSame(BackendGameSparker.GetCar(carName).Rad, race.Client.Players[1].Car!.Rad);
    }

    [TestMethod]
    public void LapSplits_GrowOnlyAtLapCompletionAndClearOnRestart()
    {
        using var race = new ClientRace(localSlot: 0, simulation: true, multiplayer: false, laps: 2);
        var client = race.Client;
        var car = client.ClientPlayer!.Car!;
        var checkpoints = race.Context.CurrentStage.Checkpoints;
        var splits = client.HudState.CompletedLapSplits;
        Assert.IsEmpty(splits);

        for (var lap = 0; lap < 2; lap++)
        {
            car.Position = checkpoints[0].Position;
            client.GameTick();
            Assert.HasCount(lap, splits);

            car.Position = checkpoints[1].Position;
            client.GameTick();
            Assert.HasCount(lap + 1, splits);
        }

        Assert.IsGreaterThanOrEqualTo(splits[0], splits[1]);
        Assert.AreEqual(splits[1], client.HudState.LapTime);
        client.Reset();
        Assert.IsEmpty(splits);
    }

    [TestMethod]
    public void SoloFinish_ShowsTheTimeOfTheRecordedTickCount()
    {
        using var race = new ClientRace(localSlot: 0, multiplayer: false);
        var client = race.Client;
        var car = client.ClientPlayer!.Car!;
        var checkpoints = race.Context.CurrentStage.Checkpoints;
        for (var i = 0; i < GamemodeUtils.CountdownInterval * 3; i++)
            client.GameTick();
        Assert.AreEqual(0, client.HudState.LapTime);

        car.Position = checkpoints[0].Position;
        client.GameTick();
        for (var i = 1; i < 3396; i++)
            client.GameTick();
        Assert.AreEqual(53_904, client.HudState.LapTime);

        car.Position = checkpoints[1].Position;
        client.GameTick();
        Assert.AreEqual(53_920, client.HudState.LapTime);
        CollectionAssert.AreEqual(new[] { 53_920 }, client.HudState.CompletedLapSplits);

        client.GameTick();
        Assert.AreEqual(53_920, client.HudState.LapTime);
        StringAssert.Contains(client.HudState.StateText ?? "", "00:53.920");
        var recording = SavedTimeTrial.Load(race.CarName, race.Context.CurrentStage.Path);
        Assert.IsNotNull(recording);
        Assert.AreEqual(3397, recording.TickCount);
        Assert.AreEqual(53_920L, recording.GetSplit(1));
    }

    [TestMethod]
    public void SoloGhostDelta_UsesThePlaybackTickWhenAnExistingReplayHasWallClockSplits()
    {
        var recording = Ghost(3);
        recording.RecordSplit(1_000);
        using var race = new ClientRace(localSlot: 0, multiplayer: false, ghosts: [recording]);
        var client = race.Client;
        for (var i = 0; i < GamemodeUtils.CountdownInterval * 3; i++)
            client.GameTick();

        var checkpoint = race.Context.CurrentStage.Checkpoints[0];
        client.Players[1].Car!.Position = checkpoint.Position;
        client.GameTick();
        client.ClientPlayer!.Car!.Position = checkpoint.Position;
        client.GameTick();

        Assert.AreEqual(16, client.HudState.Ghosts[0].DeltaMilliseconds);
    }

    [TestMethod]
    public void OutdatedLocalBest_IsNotRacedAndIsReplacedByACurrentRun()
    {
        const string stage = "timetrial-test";
        var carName = $"timetrial-test/{Guid.NewGuid():N}";
        var outdated = new SavedTimeTrial(
            carName,
            stage,
            new StageLoader { nlaps = 1 },
            new Rad3d([], castsShadow: false, fileName: carName)
        ) { Version = SavedTimeTrial.OLDEST_RANKED_VERSION - 1 };
        for (var i = 0; i < 5; i++)
            outdated.DemoData.Ticks.Add(default);
        outdated.Save();

        using var race = new ClientRace(localSlot: 0, multiplayer: false, localBest: true, carName: carName);
        var client = race.Client;
        var car = client.ClientPlayer!.Car!;
        Assert.IsEmpty(client.HudState.Ghosts, "an older recording cannot play as the local best");

        // Three countdown intervals reach InProgress; five further ticks make this run six ticks
        // long, so the obsolete five-tick file is the faster one and only the version check can
        // let the new run replace it.
        for (var i = 0; i < GamemodeUtils.CountdownInterval * 3; i++)
            client.GameTick();
        for (var i = 0; i < 5; i++)
            client.GameTick();

        car.CurrentLap = (byte)race.Context.CurrentStage.Nlaps;
        client.GameTick();
        client.GameTick();

        var saved = SavedTimeTrial.Load(carName, race.Context.CurrentStage.Path)!;
        Assert.AreEqual(SavedTimeTrial.CURRENT_VERSION, saved.Version, "the current run replaces the obsolete file");
        Assert.AreEqual(6, saved.TickCount);

        client.Reset();
        var ghost = client.HudState.Ghosts.Single();
        Assert.AreEqual("Your best", ghost.Name);
        Assert.AreEqual(6, ghost.TotalTicks);
    }

    private static RankedRunTicket Issued(string id, int seed)
    {
        var ticket = new RankedRunTicket();
        ticket.Complete(id, seed);

        return ticket;
    }

    private static void Countdown(ClientRace race)
    {
        for (var i = 0; i < GamemodeUtils.CountdownInterval * 3; i++)
            race.Client.GameTick();
    }

    private static SavedTimeTrial Finish(ClientRace race)
    {
        race.Client.ClientPlayer!.Car!.CurrentLap = (byte)race.Context.CurrentStage.Nlaps;
        race.Client.GameTick();
        race.Client.GameTick();

        return race.Context.Completed!;
    }

    [TestMethod]
    public void RankedRun_EachAttemptDrivesItsOwnSeed()
    {
        var next = 0;
        using var race = new ClientRace(localSlot: 0, multiplayer: false);
        race.Context.NextRun = () => Issued($"run{++next}", next);
        var stock = race.Client.ClientPlayer!.Car!.CarPhysics.Stat;

        foreach (var attempt in new[] { 1, 2 })
        {
            Countdown(race);
            Assert.AreEqual(StatVariation.Apply(stock, attempt), race.Client.ClientPlayer!.Car!.CarPhysics.Stat);
            var recording = Finish(race);
            Assert.AreEqual($"run{attempt}", recording.RunId);
            Assert.AreEqual(attempt, recording.RunSeed);
            race.Client.Reset();
        }

        // The seeded best run now races as the ghost, in the car it was driven with.
        Assert.IsTrue(race.Client.Players[1].IsFake);
        Assert.AreNotEqual(stock, race.Client.Players[1].Car!.CarPhysics.Stat);
    }

    [TestMethod]
    public void RankedRun_Paused_KeepsItsSeedButLosesItsRank()
    {
        using var race = new ClientRace(localSlot: 0, multiplayer: false);
        race.Context.NextRun = () => Issued("run", 5);
        Countdown(race);
        race.Client.LocalPaused();
        race.Client.GameTick();
        Assert.AreEqual("Paused: this run will not be ranked.", race.Client.HudState.StateText);

        var recording = Finish(race);
        Assert.IsNull(recording.RunId);
        Assert.AreEqual(5, recording.RunSeed);
    }

    [TestMethod]
    public void RankedRun_LateAnswer_HoldsTheStartForTwoSecondsThenRunsUnranked()
    {
        var ticket = new RankedRunTicket();
        using var race = new ClientRace(localSlot: 0, multiplayer: false);
        race.Context.NextRun = () => ticket;
        Countdown(race);
        for (var i = 0; i < 126; i++)
            race.Client.GameTick();
        Assert.AreEqual(0, race.Client.HudState.LapTime, "still waiting");

        race.Client.GameTick();
        ticket.Complete("late", 9);
        race.Client.GameTick();
        Assert.IsGreaterThan(0, race.Client.HudState.LapTime);
        Assert.AreEqual(
            "This run will not be ranked: the Archive did not answer in time.",
            race.Client.HudState.StateText
        );
        Assert.IsNull(Finish(race).RunId);
    }

    [TestMethod]
    public void RankedRun_Refused_SaysWhyAndStartsAtOnce()
    {
        using var race = new ClientRace(localSlot: 0, multiplayer: false);
        race.Context.NextRun = () => RankedRunTicket.Failed("This stage is not an archived stage.");
        Countdown(race);
        race.Client.GameTick();
        Assert.IsGreaterThan(0, race.Client.HudState.LapTime);
        Assert.AreEqual("This run will not be ranked: This stage is not an archived stage.", race.Client.HudState.StateText);
    }

    [TestMethod]
    public void DuplicateGhostRecordings_AreRacedOnce()
    {
        // The player's own upload is a leaderboard row beside the local best; both name the same run.
        using var race = new ClientRace(
            localSlot: 0,
            multiplayer: false,
            ghosts: [Ghost(50), Ghost(50), Ghost(60)],
            ghostNames: ["same", "same again", "other"]
        );

        CollectionAssert.AreEqual(
            new[] { "same", "other" },
            race.Client.HudState.Ghosts.Select(ghost => ghost.Name).ToArray()
        );
        Assert.AreEqual(3, race.Client.NumPlayers, "the local car plus two distinct ghosts");
    }

    [TestMethod]
    public void Restart_RefreshesTheLocalBestGhostAfterAFinish()
    {
        using var race = new ClientRace(
            localSlot: 0,
            multiplayer: false,
            ghosts: [Ghost(50)],
            ghostNames: ["remote"],
            localBest: true
        );
        var client = race.Client;
        var car = client.ClientPlayer!.Car!;
        CollectionAssert.AreEqual(
            new[] { "remote" },
            client.HudState.Ghosts.Select(ghost => ghost.Name).ToArray(),
            "there is no local best before the first finished run"
        );

        // Exactly the three-interval countdown, so the only recorded tick is the finishing one.
        for (var i = 0; i < GamemodeUtils.CountdownInterval * 3; i++)
            client.GameTick();

        car.CurrentLap = (byte)race.Context.CurrentStage.Nlaps;
        client.GameTick(); // records the last tick and ends the run
        client.GameTick(); // hands the completed run back as the new best

        client.Reset();

        CollectionAssert.AreEqual(
            new[] { "Your best", "remote" },
            client.HudState.Ghosts.Select(ghost => ghost.Name).ToArray()
        );
        Assert.AreEqual(1, client.HudState.Ghosts[0].TotalTicks);
    }

    [TestMethod]
    public void CarStartsOnTheStageGridInsteadOfTheWorldOrigin()
    {
        using var race = new ClientRace(localSlot: 0, multiplayer: false);
        var car = race.Client.ClientPlayer!.Car!;
        var start = race.Context.CurrentStage.GetStartTransform(0, 1);

        Assert.AreNotEqual(fix64.Zero, start.Position.Z);
        Assert.AreEqual(start.Position.X, car.Position.X);
        Assert.AreEqual(start.Position.Y - car.GroundAt, car.Position.Y);
        Assert.AreEqual(start.Position.Z, car.Position.Z);
        Assert.AreEqual(start.Rotation, car.Rotation);
    }

    private static SavedTimeTrial Ghost(int ticks, Rad3d? car = null)
    {
        car ??= new Rad3d([], CarStats.Default, new Rad3dWheelDef[4], null, [], [], false, [], "test/car");
        var recording = new SavedTimeTrial(
            car.FileName,
            "test/stage",
            new StageLoader(),
            car
        );

        for (var i = 0; i < ticks; i++)
            recording.DemoData.Ticks.Add(default);

        return recording;
    }

    [TestMethod]
    public void OverlappingGhost_DoesNotChangeTheLocalCarsPhysics()
    {
        using var multiplayer = new ClientRace(localSlot: 0, simulation: true);
        using var solo = new ClientRace(localSlot: 0, simulation: true, multiplayer: false);
        var own = multiplayer.Client.ClientPlayer!.Car!;
        var alone = solo.Client.ClientPlayer!.Car!;
        own.Control.Up = alone.Control.Up = true;
        multiplayer.Client.Players[1].Car!.Control.Up = true;

        for (var i = 0; i < 20; i++)
        {
            multiplayer.Client.GameTick();
            solo.Client.GameTick();
            Assert.AreEqual(alone.Position, own.Position);
            Assert.AreEqual(alone.CarPhysics.DamagePoints, own.CarPhysics.DamagePoints);
        }
    }

    [TestMethod]
    public void OnlineReset_DoesNotReplaceCarsOrRestartTheHost()
    {
        using var race = new ClientRace();
        var car = race.Client.ClientPlayer!.Car;
        race.Client.Reset();
        Assert.AreSame(car, race.Client.ClientPlayer.Car);
        Assert.AreEqual(0, race.Context.Restarts);
    }

    [TestMethod]
    public void SpectatorBaseline_StartsRemotePhysicsWithoutCreatingALocalPlayer()
    {
        using var race = new ClientRace(localSlot: -1);
        Assert.IsNull(race.Client.ClientPlayer);
        race.Start();
        var car = race.Client.Players[0].Car!;
        car.Control.Up = true;
        var position = car.Position;
        for (var i = 0; i < 20; i++)
            race.Client.GameTick();
        race.Client.Forfeit();
        Assert.AreEqual(0, race.Client.HudState.CountdownTimer);
        Assert.AreNotEqual(position, car.Position);
        Assert.IsEmpty(race.Context.Sent, "a spectator neither finishes nor forfeits a player");
        Assert.IsFalse(race.Client.HudState.ClientWon);
        Assert.IsFalse(race.Client.HudState.ClientLost);
    }

    [TestMethod]
    public void CountdownBaseline_RetainsTheServersCountUntilGo()
    {
        using var race = new ClientRace();
        race.Client.OnServerState(Event(race.Factory, "RaceStateEvent", false, 2));
        race.Client.GameTick();
        Assert.AreEqual(2, race.Client.HudState.CountdownTimer);
        var own = race.Client.ClientPlayer!.Car!;
        own.CurrentLap = 1;
        for (var i = 0; i < GamemodeUtils.CountdownInterval * 4; i++)
            race.Client.GameTick();
        Assert.IsEmpty(race.Context.Sent, "the client must wait for the server's go event");
        race.Start();
        race.Client.GameTick();
        Assert.AreEqual(0, race.Client.HudState.CountdownTimer);
        Assert.HasCount(1, race.Context.Sent);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void NoCheckpoints_RemainsUnavailableWithoutConstructingCars(bool simulation)
    {
        using var race = new ClientRace(simulation: simulation, checkpoints: 0);
        race.Start();
        race.Client.Reset();
        race.Client.GameTick();
        Assert.IsTrue(race.Client.Players.All(p => p.Car is null));
        Assert.AreEqual(0, race.Client.HudState.Position);
        Assert.AreEqual(0, race.Client.HudState.CountdownTimer);
        StringAssert.Contains(race.Client.HudState.StateText ?? "", "no checkpoints");
    }

    [TestMethod]
    public void FirstFinish_LeavesTheOtherPlayerRacingAndIgnoresDuplicateOrUnknownFinishers()
    {
        var factory = CreateFactory();
        var server = CreateServer(factory, new ServerContext());

        try
        {
            StartServer(server);
            var finish = Event(factory, "FinishedEvent");
            server.OnClientEvent(FirstId, finish);
            server.OnClientEvent(FirstId, finish);
            server.OnClientEvent(Guid.NewGuid(), finish);
            Assert.IsFalse(server.GetStateSnapshot() is { IsFinished: true });

            server.OnClientEvent(SecondId, finish);
            var results = server.GetStateSnapshot()?.Results;
            Assert.IsNotNull(results);
            CollectionAssert.AreEqual(new[] { FirstId, SecondId }, results.Value.Standings.Select(p => p.PlayerId).ToArray());
            CollectionAssert.AreEqual(new[] { 0, 1 }, results.Value.Standings.Select(p => p.FinishPosition).ToArray());
        }
        finally
        {
            server.End();
            factory.End();
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void FinishAndDeparture_EndOnlyAfterBothAreDone(bool disconnect)
    {
        var factory = CreateFactory();
        var server = CreateServer(factory, new ServerContext());

        try
        {
            StartServer(server);
            if (disconnect)
                server.OnClientDisconnected(FirstId);
            else
                server.OnClientEvent(FirstId, Event(factory, "ForfeitEvent"));
            Assert.IsFalse(server.GetStateSnapshot() is { IsFinished: true });
            server.OnClientEvent(FirstId, Event(factory, "FinishedEvent"));
            Assert.IsFalse(server.GetStateSnapshot() is { IsFinished: true });

            server.OnClientEvent(SecondId, Event(factory, "FinishedEvent"));
            var results = server.GetStateSnapshot()?.Results;
            Assert.IsNotNull(results);
            Assert.AreEqual(SecondId, results.Value.Standings[0].PlayerId, "finishers rank ahead of departures");
            Assert.AreEqual(FirstId, results.Value.Standings[1].PlayerId);
            Assert.IsNull(results.Value.Standings[1].FinishTime);
        }
        finally
        {
            server.End();
            factory.End();
        }
    }

    [TestMethod]
    public void EveryoneDisconnecting_EndsTheSession()
    {
        var factory = CreateFactory();
        var server = CreateServer(factory, new ServerContext());

        try
        {
            StartServer(server);
            server.OnClientDisconnected(FirstId);
            server.OnClientDisconnected(SecondId);
            Assert.IsTrue(server.GetStateSnapshot() is { IsFinished: true });
        }
        finally
        {
            server.End();
            factory.End();
        }
    }

    [TestMethod]
    public void ServerBaseline_IsAbsentBeforeStartAndStartsALateSpectatorAfterCountdown()
    {
        using var race = new ClientRace(localSlot: -1);
        var context = new ServerContext();
        var server = CreateServer(race.Factory, context);

        try
        {
            Assert.IsNull(server.CaptureState());
            server.StartRace();
            Assert.IsNotNull(server.CaptureState());
            for (var i = 0; i < GamemodeUtils.ServerCountdownInterval; i++)
                server.GameTick();
            race.Client.OnServerState(server.CaptureState()!.Value.Span);
            Assert.AreEqual(2, race.Client.HudState.CountdownTimer);
            for (var i = 0; i < GamemodeUtils.ServerCountdownInterval * 2; i++)
                server.GameTick();
            Assert.HasCount(1, context.Broadcasts);
            race.Client.OnServerState(server.CaptureState()!.Value.Span);
            race.Client.GameTick();
            Assert.AreEqual(0, race.Client.HudState.CountdownTimer);
        }
        finally
        {
            server.End();
        }
    }
}
