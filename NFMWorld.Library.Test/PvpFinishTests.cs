using TightPack;
using NFMWorld.Sentry;
using NFMWorldLibrary;
using NFMWorldLibrary.Backend;
using NFMWorldLibrary.Backend.Gamemodes;
using NFMWorldLibrary.Gamemodes;
using NFMWorldLibrary.Gamemodes.DotNet;
using NFMWorldLibrary.Helpers;
using NFMWorldLibrary.Multiplayer;
using NFMWorldLibrary.Rad;
using NFMWorldLibrary.Util;
using NFMWorldLibrary.FixedMath;
using f64Euler = NFMWorldLibrary.FixedMath.f64Euler;
using f64Vector3 = FixedMathSharp.Vector3d;
using fix64 = FixedMathSharp.Fixed64;

namespace NFMWorld.Library.Test;

/// <summary>
/// A PvP race has to end on its final lap. Both halves used to miss it: the server rejected the
/// checkpoint event that completes the last lap, and the client had no finish of its own, so the
/// car kept driving and the lap counter kept climbing.
/// </summary>
[TestClass]
public class PvpFinishTests
{
    private static readonly Guid PlayerId = Guid.Parse("11111111-1111-1111-1111-111111111111");

    // Driving a car opens a Sentry transaction, and nothing else in this suite initializes it.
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
            // Another test class got there first; Sentry is a process-wide singleton.
        }
    }

    private static StageObject CreateCheckpoint(fix64 x)
        => StageObject.CreateDefaultObject(
            new Rad3d([], CarStats.Default, new Rad3dWheelDef[4], null, [], [], false, [], "pvp-test"),
            new f64Vector3(x, World.Ground, 0),
            f64Euler.Identity,
            PiecePlacementType.CheckPoint,
            AiNodeKind.CheckPoint
        );

    private static BackendStage CreateStage(ushort laps, int checkpoints, bool withWalls = false)
    {
        var loader = new StageLoader { nlaps = laps };

        if (withWalls)
        {
            loader.wallDefs.Add(new StageWall(WallDirection.Right, 1, 20000, 0));
            loader.wallDefs.Add(new StageWall(WallDirection.Left, 1, -20000, 0));
            loader.wallDefs.Add(new StageWall(WallDirection.Top, 1, 20000, 0));
            loader.wallDefs.Add(new StageWall(WallDirection.Bottom, 1, -20000, 0));
        }

        var stage = new BackendStage("pvp-test", loader);
        for (var i = 0; i < checkpoints; i++)
            stage.Checkpoints.Add(CreateCheckpoint(100_000 + i * 20_000));

        return stage;
    }

    private static BaseGamemodeFactory CreateFactory(Dictionary<string, object>? config = null)
    {
        NFMWorldLibrary.TheVFS.VFS.MountDirectory(AppContext.BaseDirectory);

        return GamemodeFactory.Create("nfmm/pvp", config ?? new Dictionary<string, object> { ["constraint"] = "racing" });
    }

    private static ReadOnlyMemory<byte> SerializeEvent(BaseGamemodeFactory factory, string name, params object[] args)
    {
        var type = ((NativeGamemodeFactory)factory).Plugin.Assembly.GetExportedTypes()
            .Single(t => t.Name == name);

        return TightPackSerializer.SerializeUntyped(type.BaseType!, Activator.CreateInstance(type, args));
    }

    private sealed class ServerContext(BackendStage stage) : IServerGamemodeContext
    {
        public BackendStage CurrentStage { get; } = stage;
        public f64Vector3? Position { get; set; }
        public Dictionary<Guid, f64Vector3> PlayerPositions { get; } = [];
        public bool? Wasted { get; set; }
        public List<ReadOnlyMemory<byte>> Events { get; } = [];
        public f64Vector3? GetPlayerPosition(Guid playerId)
            => PlayerPositions.TryGetValue(playerId, out var position) ? position : Position;

        public bool? IsPlayerWasted(Guid playerId) => Wasted;

        public void BroadcastEvent(ReadOnlyMemory<byte> payload)
        {
            Events.Add(payload);
        }
    }

    /// <summary>
    /// Relays what the client sends after crossing <paramref name="crossed"/>: the event carries
    /// the checkpoint being headed for next, which wraps to 0 when a lap completes, plus the lap
    /// just completed.
    /// </summary>
    private static void ReportCrossing(
        BaseGamemodeFactory factory,
        IServerGamemode server,
        ServerContext context,
        int crossed,
        int checkpointCount,
        byte lap
    )
    {
        context.Position = context.CurrentStage.Checkpoints[crossed].Position;
        server.OnClientEvent(
            PlayerId,
            SerializeEvent(
                factory,
                "CheckpointEvent",
                (ushort)((crossed + 1) % checkpointCount),
                lap,
                0,
                0
            ).Span
        );
    }

    private static (BaseGamemodeFactory Factory, IServerGamemode Server, ServerContext Context) CreateRace(
        ushort laps,
        int checkpoints,
        Dictionary<string, object>? config = null,
        StageObject[]? hoops = null,
        bool withWalls = false,
        List<ServerSidePlayerInfo>? players = null
    )
    {
        var factory = CreateFactory(config);
        var context = new ServerContext(CreateStage(laps, checkpoints, withWalls));
        if (hoops is not null)
            foreach (var hoop in hoops)
                context.CurrentStage.FixHoops.Add(hoop);
        var server = factory.CreateServerGamemode(
            new ServerGamemodeParameters
            {
                // A concrete List, as the real hosts pass: the sandbox cannot enumerate the
                // compiler's single-element collection-expression type.
                Players = players
                          ?? new List<ServerSidePlayerInfo>
                {
                    new() { Id = PlayerId, PlayerName = "test", CarName = "test", Color = default }
                }
            },
            context
        )!;
        server.Begin();
        server.StartRace();
        for (var i = 0; i < GamemodeUtils.ServerCountdownInterval * 3; i++)
            server.GameTick();

        return (factory, server, context);
    }

    [TestMethod]
    public void WallCountdownBroadcastsEachWarningOnce()
    {
        var (factory, server, context) = CreateRace(3, 2, new() { ["walls"] = "1" }, withWalls: true);

        try
        {
            for (var tick = 0; tick < 61 * GamemodeUtils.ServerTps; tick++)
                server.GameTick();
            var type = ((NativeGamemodeFactory)factory).Plugin.Assembly.GetExportedTypes()
                .Single(t => t.Name == "WallWarningEvent");
            var warnings = new List<int>();

            foreach (var payload in context.Events)
            {
                object? received = null;
                TightPackSerializer.DeserializeUntyped(type.BaseType!, payload.Span, ref received);
                if (received?.GetType() == type)
                    warnings.Add((int)type.GetProperty("Seconds")!.GetValue(received)!);
            }

            CollectionAssert.AreEqual(new[] { 60, 30, 10, 0 }, warnings.ToArray());
        }
        finally
        {
            factory.End();
        }
    }

    [TestMethod]
    public void FinalLapCheckpoint_FinishesTheRace()
    {
        var (factory, server, context) = CreateRace(laps: 2, checkpoints: 2);

        try
        {
            ReportCrossing(factory, server, context, crossed: 0, checkpointCount: 2, lap: 0);
            ReportCrossing(factory, server, context, crossed: 1, checkpointCount: 2, lap: 1);
            ReportCrossing(factory, server, context, crossed: 0, checkpointCount: 2, lap: 1);
            Assert.IsFalse(server.GetStateSnapshot() is { IsFinished: true }, "one lap is still to go");

            ReportCrossing(factory, server, context, crossed: 1, checkpointCount: 2, lap: 2);

            Assert.IsTrue(
                server.GetStateSnapshot() is { IsFinished: true },
                "crossing the last checkpoint on the final lap has to finish the race"
            );
        }
        finally
        {
            factory.End();
        }
    }

    [TestMethod]
    public void LapRuleOverridesTheStageDefault()
    {
        var (factory, server, context) = CreateRace(3, 2, new() { ["constraint"] = "racing", ["laps"] = "1" });

        try
        {
            Assert.AreEqual((ushort)1, context.CurrentStage.Nlaps);
            ReportCrossing(factory, server, context, crossed: 0, checkpointCount: 2, lap: 0);
            ReportCrossing(factory, server, context, crossed: 1, checkpointCount: 2, lap: 1);
            Assert.IsTrue(server.GetStateSnapshot() is { IsFinished: true });
        }
        finally
        {
            factory.End();
        }
    }

    [TestMethod]
    public void WastingDoesNotCountCheckpointsEvenWithALapOverride()
    {
        var (factory, server, context) = CreateRace(3, 2, new() { ["constraint"] = "wasting", ["laps"] = "1" });

        try
        {
            Assert.AreEqual((ushort)0, context.CurrentStage.Nlaps);
            Assert.AreEqual(2, context.CurrentStage.Checkpoints.Count);
            ReportCrossing(factory, server, context, crossed: 0, checkpointCount: 2, lap: 0);
            ReportCrossing(factory, server, context, crossed: 1, checkpointCount: 2, lap: 1);
            var standing = ((PluginServerGamemode)server).GetLiveState()!.Value.Standings.Single();
            Assert.AreEqual((ushort)0, standing.Checkpoint);
            Assert.AreEqual(0, (int)standing.Lap);
            Assert.IsNull(server.GetStateSnapshot());
        }
        finally
        {
            factory.End();
        }
    }

    [TestMethod]
    [DataRow("1", 1)]
    [DataRow("10", 10)]
    [DataRow("0", 3)]
    [DataRow("11", 3)]
    [DataRow(null, 3)]
    public void LimitedFixHoopBroadcastsUsesUntilItsLimit(string? limit, int expectedUses)
    {
        var hoop = CreateCheckpoint(1000);
        var rules = new Dictionary<string, object> { ["fixing"] = "limited" };
        if (limit is not null)
            rules["fix_limit"] = limit;
        var (factory, server, context) = CreateRace(3, 2, rules, [hoop]);

        try
        {
            var request = SerializeEvent(factory, "UseFixHoopEvent", 0, 0);
            var type = ((NativeGamemodeFactory)factory).Plugin.Assembly.GetExportedTypes()
                .Single(t => t.Name == "FixHoopUsedEvent");
            context.Position = hoop.Position;
            context.Events.Clear();

            for (var use = 0; use <= expectedUses; use++)
            {
                server.OnClientEvent(PlayerId, request.Span);
                for (var tick = 0; tick < GamemodeUtils.ServerTps; tick++)
                    server.GameTick();
            }

            Assert.HasCount(expectedUses, context.Events);

            for (var i = 0; i < context.Events.Count; i++)
            {
                object? used = null;
                TightPackSerializer.DeserializeUntyped(type.BaseType!, context.Events[i].Span, ref used);
                Assert.AreEqual(expectedUses - 1 - i, (int)type.GetProperty("Remaining")!.GetValue(used)!);
            }
        }
        finally
        {
            factory.End();
        }
    }

    [TestMethod]
    public void LimitedFixHoopsShareUsesAcrossCarsAndExpireForLiveAndRejoiningClients()
    {
        var otherId = Guid.NewGuid();
        var carName = $"pvp-test/{Guid.NewGuid():N}";
        int[] hoopPositions = [1000, 8000, 16_000];
        var (factory, server, context) = CreateRace(
            3,
            2,
            new() { ["constraint"] = "racing", ["fixing"] = "limited", ["fix_limit"] = 2 },
            hoopPositions.Select(x => CreateCheckpoint(x)).ToArray(),
            players:
            [
                new() { Id = PlayerId, PlayerName = "first", CarName = carName, Color = default },
                new() { Id = otherId, PlayerName = "second", CarName = carName, Color = default }
            ]
        );
        var stage = CreateStage(3, 2);
        foreach (var x in hoopPositions)
            stage.FixHoops.Add(CreateCheckpoint(x));
        var client = (BaseClientGamemode)factory.CreateGameMode(
            new ClientGamemodeParameters
            {
                Players =
                [
                    new ClientSidePlayerInfo("first", carName, default, isBot: false, isClientPlayer: true),
                    new ClientSidePlayerInfo("second", carName, default, isBot: false, isClientPlayer: false)
                ]
            },
            new ClientContext(stage, multiplayer: true)
        );

        try
        {
            BackendGameSparker.dynamic_models.Add(
                carName,
                (0, new Rad3d([], CarStats.Default, new Rad3dWheelDef[4], null, [], [], false, [], carName))
            );
            client.Begin();
            context.Events.Clear();
            context.PlayerPositions[PlayerId] = context.CurrentStage.FixHoops[0].Position;
            context.PlayerPositions[otherId] = context.CurrentStage.FixHoops[1].Position;

            var firstUse = SerializeEvent(factory, "UseFixHoopEvent", 0, 0);
            var lastUse = SerializeEvent(factory, "UseFixHoopEvent", 1, 1);
            server.OnClientEvent(PlayerId, firstUse.Span);
            client.OnServerEvent(context.Events.Single().Span);
            Assert.IsTrue(client.Players[0].Car!.IsFixing);
            Assert.IsFalse(client.Players[1].Car!.IsFixing);
            Assert.IsTrue(stage.FixHoops.All(hoop => hoop.IsFixHoopActive));

            server.OnClientEvent(otherId, lastUse.Span);
            Assert.HasCount(2, context.Events);
            client.OnServerEvent(context.Events[^1].Span);
            Assert.IsTrue(client.Players[1].Car!.IsFixing);
            foreach (var hoop in stage.FixHoops)
                Assert.AreEqual(-1, FixHoopHelper.FindFixHoop(stage, hoop.Position));

            for (var tick = 0; tick < GamemodeUtils.ServerTps; tick++)
                server.GameTick();
            server.OnClientEvent(PlayerId, firstUse.Span);
            server.OnClientEvent(otherId, lastUse.Span);
            Assert.HasCount(2, context.Events);

            client.Reset();
            Assert.IsTrue(stage.FixHoops.All(hoop => hoop.IsFixHoopActive));
            client.OnServerState(server.CaptureState()!.Value.Span);
            Assert.IsTrue(stage.FixHoops.All(hoop => !hoop.IsFixHoopActive));
        }
        finally
        {
            client.End();
            server.End();
            factory.End();
            BackendGameSparker.dynamic_models.Remove(carName);
        }
    }

    [TestMethod]
    public void CheckpointClaimFarFromTheCheckpoint_IsRejected()
    {
        var (factory, server, context) = CreateRace(laps: 1, checkpoints: 2);

        try
        {
            context.Position = new f64Vector3(900_000, World.Ground, 900_000);
            server.OnClientEvent(PlayerId, SerializeEvent(factory, "CheckpointEvent", (ushort)1, (byte)0, 0, 0).Span);

            Assert.IsFalse(server.GetStateSnapshot() is { IsFinished: true });
        }
        finally
        {
            factory.End();
        }
    }

    private static readonly Guid OtherPlayerId = Guid.Parse("22222222-2222-2222-2222-222222222222");

    [TestMethod]
    public void FinalStandings_UseLiveProgressAndDistanceInsteadOfStaleClientPlaces()
    {
        var leading = PlayerId;
        var parked = OtherPlayerId;
        var firstChaser = Guid.NewGuid();
        var secondChaser = Guid.NewGuid();
        var departed = Guid.NewGuid();
        var factory = CreateFactory();

        try
        {
            var players = new List<ServerSidePlayerInfo>();
            foreach (var id in new[] { parked, leading, firstChaser, secondChaser, departed })
                players.Add(new ServerSidePlayerInfo { Id = id, PlayerName = "test", CarName = "test", Color = default });

            var context = new ServerContext(CreateStage(laps: 1, checkpoints: 2));
            var server = (PluginServerGamemode)factory.CreateServerGamemode(
                new ServerGamemodeParameters { Players = players },
                context
            )!;
            server.Begin();
            server.StartRace();
            for (var i = 0; i < GamemodeUtils.ServerCountdownInterval * 3; i++)
                server.GameTick();

            CrossFirstCheckpoint(leading, 0);
            CrossFirstCheckpoint(firstChaser, 1);
            CrossFirstCheckpoint(secondChaser, 4);
            CrossFirstCheckpoint(departed, 2);
            server.OnClientEvent(departed, SerializeEvent(factory, "ForfeitEvent").Span);

            context.PlayerPositions[leading] = new f64Vector3(119_500, World.Ground, 0);
            context.PlayerPositions[firstChaser] = new f64Vector3(106_000, World.Ground, 0);
            context.PlayerPositions[secondChaser] = new f64Vector3(114_000, World.Ground, 0);
            context.PlayerPositions[parked] = new f64Vector3(119_900, World.Ground, 0);

            var expected = new[] { leading, secondChaser, firstChaser, parked, departed };
            CollectionAssert.AreEqual(expected, server.GetLiveState()!.Value.Standings.Select(row => row.PlayerId).ToArray());

            for (var i = 0; i < GamemodeUtils.ServerTps * 5; i++)
                server.GameTick();
            context.PlayerPositions[leading] = context.CurrentStage.Checkpoints[1].Position;
            server.OnClientEvent(leading, SerializeEvent(factory, "CheckpointEvent", (ushort)0, (byte)1, 0, 0).Span);

            var results = server.GetStateSnapshot()?.Results ?? throw new AssertFailedException("The race did not finish.");
            Assert.AreEqual(5, results.RaceDuration.TotalSeconds, 0.5);
            CollectionAssert.AreEqual(expected, results.Standings.Select(row => row.PlayerId).ToArray());
            CollectionAssert.AreEqual(new[] { 0, 1, 2, 3, 4 }, results.Standings.Select(row => row.FinishPosition).ToArray());
            Assert.IsNull(results.Standings[^1].FinishTime);

            void CrossFirstCheckpoint(Guid id, int reportedPlace)
            {
                context.PlayerPositions[id] = context.CurrentStage.Checkpoints[0].Position;
                server.OnClientEvent(id, SerializeEvent(factory, "CheckpointEvent", (ushort)1, (byte)0, reportedPlace, 0).Span);
            }
        }
        finally
        {
            factory.End();
        }
    }

    /// <summary>
    /// Leaving mid-race forfeits: the leaver is placed last but the race carries on, because
    /// ending it on one player's departure would take everyone else's race away too.
    /// </summary>
    [TestMethod]
    public void OnePlayerForfeiting_LeavesTheRaceRunning()
    {
        var factory = CreateFactory();

        try
        {
            var server = factory.CreateServerGamemode(
                new ServerGamemodeParameters
                {
                    Players = new List<ServerSidePlayerInfo>
                    {
                        new() { Id = PlayerId, PlayerName = "a", CarName = "a", Color = default },
                        new() { Id = OtherPlayerId, PlayerName = "b", CarName = "b", Color = default }
                    }
                },
                new ServerContext(CreateStage(laps: 1, checkpoints: 2))
            )!;
            server.Begin();
            server.StartRace();

            server.OnClientEvent(PlayerId, SerializeEvent(factory, "ForfeitEvent").Span);

            Assert.IsFalse(
                server.GetStateSnapshot() is { IsFinished: true },
                "the other player is still racing"
            );
        }
        finally
        {
            factory.End();
        }
    }

    [TestMethod]
    public void EveryoneForfeiting_EndsTheRace()
    {
        var factory = CreateFactory();

        try
        {
            var server = factory.CreateServerGamemode(
                new ServerGamemodeParameters
                {
                    Players = new List<ServerSidePlayerInfo>
                    {
                        new() { Id = PlayerId, PlayerName = "a", CarName = "a", Color = default },
                        new() { Id = OtherPlayerId, PlayerName = "b", CarName = "b", Color = default }
                    }
                },
                new ServerContext(CreateStage(laps: 1, checkpoints: 2))
            )!;
            server.Begin();
            server.StartRace();

            server.OnClientEvent(PlayerId, SerializeEvent(factory, "ForfeitEvent").Span);
            server.OnClientEvent(OtherPlayerId, SerializeEvent(factory, "ForfeitEvent").Span);

            Assert.IsTrue(
                server.GetStateSnapshot() is { IsFinished: true },
                "an empty race has nothing left to run"
            );
        }
        finally
        {
            factory.End();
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

    private sealed class ClientContext(BackendStage stage, bool multiplayer = false) : IGamemodeContext, IClientCallbacks
    {
        public BackendStage CurrentStage { get; } = stage;
        public RaceState RaceState => RaceState.InProgress;
        public bool IsMultiplayer => multiplayer;
        public IClientCallbacks ClientCallbacks => this;
        public List<byte[]> SentEvents { get; } = [];
        public Dictionary<BackendCar, CarCallbacks> Cars { get; } = [];
        public ushort? FinishSoundCheckpoint { get; private set; }

        public void RaceRestarted()
        {
        }

        public void ResetCheckpointGlow()
        {
        }

        public void UpdateCheckpointGlow(ushort currentCheckpoint, bool isFinish)
        {
        }

        public void PlayFinishCheckpointSound(ushort checkpoint) => FinishSoundCheckpoint = checkpoint;

        public IClientCarCallbacks GetClientCarCallbacks(BackendCar car)
        {
            if (!Cars.TryGetValue(car, out var callbacks))
                Cars.Add(car, callbacks = new CarCallbacks());

            return callbacks;
        }

        public void SendServerEvent(ReadOnlySpan<byte> payload) => SentEvents.Add(payload.ToArray());

        public void UpdatePlayers(IReadOnlyList<ClientSidePlayer> players)
        {
        }
    }

    [TestMethod]
    [DataRow("racing", "on", true, false)]
    [DataRow("racing", "off", true, true)]
    [DataRow("both", "on", true, true)]
    [DataRow("wasting", "on", true, true)]
    [DataRow("racing", "on", false, true)]
    public void GhostRacing_OnlyGhostsOpponentsInMultiplayerPureRacing(
        string constraint,
        string ghostRacing,
        bool multiplayer,
        bool expectedCollisions
    )
    {
        var factory = CreateFactory(new() { ["constraint"] = constraint, ["ghost_racing"] = ghostRacing });
        var carName = $"pvp-test/{Guid.NewGuid():N}";
        var context = new ClientContext(CreateStage(laps: 3, checkpoints: 2), multiplayer);
        var client = (BaseClientGamemode)factory.CreateGameMode(
            new ClientGamemodeParameters
            {
                Players =
                [
                    new ClientSidePlayerInfo("local", carName, default, isBot: false, isClientPlayer: true),
                    new ClientSidePlayerInfo("opponent", carName, default, isBot: false, isClientPlayer: false)
                ]
            },
            context
        );

        try
        {
            BackendGameSparker.dynamic_models.Add(
                carName,
                (0, new Rad3d([], CarStats.Default, new Rad3dWheelDef[4], null, [], [], false, [], carName))
            );
            client.Begin();
            var physics = (PhysicsController)client.GetType().GetField(
                "_physics",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic
            )!.GetValue(client)!;
            Assert.AreEqual(expectedCollisions, physics.CarCollisionsEnabled);
            Assert.IsNull(context.Cars.GetValueOrDefault(client.Players[0].Car!)?.AlphaOverride);
            Assert.AreEqual<float?>(
                expectedCollisions ? null : 0.5f,
                context.Cars.GetValueOrDefault(client.Players[1].Car!)?.AlphaOverride
            );
        }
        finally
        {
            BackendGameSparker.dynamic_models.Remove(carName);
            client.End();
            factory.End();
        }
    }

    /// <summary>
    /// The client's own finish. Without it a free-play race never ends from the cockpit: the car
    /// keeps driving and the lap counter keeps climbing past the stage's lap count.
    /// </summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void RacingClientFinishesTheFinalLap(bool wastedBeforeFinish)
    {
        var factory = CreateFactory(wastedBeforeFinish ? new() { ["constraint"] = "racing", ["fixing"] = "none" } : null);
        var carName = $"pvp-test/{Guid.NewGuid():N}";
        BaseClientGamemode? client = null;

        try
        {
            BackendGameSparker.dynamic_models.Add(
                carName,
                (0, new Rad3d([], CarStats.Default, new Rad3dWheelDef[4], null, [], [], false, [], carName))
            );

            var stage = CreateStage(laps: 3, checkpoints: 2);
            var hoop = CreateCheckpoint(5000);
            stage.FixHoops.Add(hoop);
            stage.Pieces.Add(hoop);
            var context = new ClientContext(stage);
            client = (BaseClientGamemode)factory.CreateGameMode(
                new ClientGamemodeParameters
                {
                    Players =
                    [
                        new ClientSidePlayerInfo(
                            carName,
                            carName,
                            new Color3(255, 0, 0),
                            isBot: false,
                            isClientPlayer: true
                        )
                    ]
                },
                context
            );
            client.Begin();
            client.OnServerEvent(SerializeEvent(factory, "CountdownGoEvent").Span);
            client.OnServerEvent(SerializeEvent(factory, "FinishCheckpointSoundEvent", (ushort)0).Span);
            Assert.AreEqual<ushort?>((ushort)0, context.FinishSoundCheckpoint);

            var car = client.ClientPlayer!.Car!;

            if (wastedBeforeFinish)
            {
                Assert.IsTrue(stage.Pieces.Contains(hoop));
                Assert.IsFalse(hoop.IsFixHoopActive);
                Assert.AreEqual(-1, FixHoopHelper.FindFixHoop(stage, hoop.Position));
                car.CurrentLap = 1;
                car.CarPhysics.Wasted = true;
                var respawnTick = (int)Math.Ceiling(3 * Physics.TargetTps);
                for (var tick = 1; tick < respawnTick; tick++)
                    client.GameTick();
                Assert.IsTrue(car.Wasted, "the car stays wasted for three seconds");

                client.GameTick();
                Assert.IsFalse(car.Wasted);
                Assert.AreEqual((byte)1, car.CurrentLap);
            }

            car.CurrentLap = 3;
            client.GameTick();

            Assert.AreEqual(3, client.HudState.Lap, "the lap counter must stop at the stage's lap count");
            Assert.IsTrue(client.ClientPlayer.Car.CarPhysics.Halted, "the car stops driving once the race is over");
            Assert.IsTrue(client.HudState.Finished);
            Assert.IsTrue(client.HudState.ClientWon);
            Assert.IsFalse(client.HudState.ClientLost);
            StringAssert.Contains(client.HudState.StateText ?? "", "You finished first");
        }
        finally
        {
            BackendGameSparker.dynamic_models.Remove(carName);
            client?.End();
            factory.End();
        }
    }

    /// <summary>
    /// A race that has not started yet has nothing to catch up on, so the server sends no
    /// baseline. Sending one carrying its own not-yet-started state wiped the client's countdown
    /// and a fresh race went from "waiting for players" straight to racing.
    /// </summary>
    [TestMethod]
    public void ServerNotStartedYet_CapturesNoBaseline()
    {
        var factory = CreateFactory();
        IServerGamemode? server = null;

        try
        {
            server = factory.CreateServerGamemode(
                new ServerGamemodeParameters
                {
                    Players = new List<ServerSidePlayerInfo>
                    {
                        new() { Id = PlayerId, PlayerName = "test", CarName = "test", Color = default }
                    }
                },
                new ServerContext(CreateStage(laps: 3, checkpoints: 2))
            )!;
            server.Begin();

            Assert.IsNull(server.CaptureState(), "nothing has been broadcast before the start");

            server.StartRace();
            Assert.IsNotNull(server.CaptureState(), "a countdown in progress is state a late join missed");
        }
        finally
        {
            server?.End();
            factory.End();
        }
    }

    /// <summary>
    /// A baseline taken mid-countdown carries the count left, so a late attach counts down the
    /// remainder rather than starting the race early or from three again.
    /// </summary>
    [TestMethod]
    public void AttachingDuringTheCountdown_ResumesItAtTheServersRemainingCount()
    {
        var factory = CreateFactory();
        var carName = $"pvp-test/{Guid.NewGuid():N}";
        BaseClientGamemode? client = null;

        try
        {
            BackendGameSparker.dynamic_models.Add(
                carName,
                (0, new Rad3d([], CarStats.Default, new Rad3dWheelDef[4], null, [], [], false, [], carName))
            );

            client = (BaseClientGamemode)factory.CreateGameMode(
                new ClientGamemodeParameters
                {
                    Players =
                    [
                        new ClientSidePlayerInfo(
                            carName,
                            carName,
                            new Color3(255, 0, 0),
                            isBot: false,
                            isClientPlayer: false
                        )
                    ]
                },
                new ClientContext(CreateStage(laps: 3, checkpoints: 2))
            );
            client.Begin();
            client.OnServerState(SerializeEvent(factory, "RaceStateEvent", false, 2).Span);
            client.GameTick();

            Assert.AreEqual(2, client.HudState.CountdownTimer, "the baseline's count is what the HUD shows");
        }
        finally
        {
            BackendGameSparker.dynamic_models.Remove(carName);
            client?.End();
            factory.End();
        }
    }

    /// <summary>
    /// A spectator owns nobody, so someone else winning is neither a win nor a loss for it.
    /// </summary>
    [TestMethod]
    public void SpectatorWithSomeoneElseFinishing_IsNeitherWinNorLoss()
    {
        var factory = CreateFactory();
        var carName = $"pvp-test/{Guid.NewGuid():N}";
        BaseClientGamemode? client = null;

        try
        {
            BackendGameSparker.dynamic_models.Add(
                carName,
                (0, new Rad3d([], CarStats.Default, new Rad3dWheelDef[4], null, [], [], false, [], carName))
            );

            client = (BaseClientGamemode)factory.CreateGameMode(
                new ClientGamemodeParameters
                {
                    Players =
                    [
                        new ClientSidePlayerInfo(
                            carName,
                            carName,
                            new Color3(255, 0, 0),
                            isBot: false,
                            isClientPlayer: false
                        )
                    ]
                },
                new ClientContext(CreateStage(laps: 3, checkpoints: 2))
            );
            Assert.IsNull(client.ClientPlayer);
            client.Begin();

            // The baseline a mid-race attach receives in place of the start event it missed.
            // Without it the race never leaves the countdown, so no car is driven - and the
            // camera yaw Drive computes stays at zero.
            client.OnServerState(SerializeEvent(factory, "RaceStateEvent", true, 0).Span);
            client.GameTick();
            Assert.AreEqual(0, client.HudState.CountdownTimer, "a spectator's race is already under way");

            client.Players[0].Car!.CurrentLap = 3;
            client.GameTick();

            Assert.IsTrue(client.HudState.Finished);
            Assert.IsFalse(client.HudState.ClientWon);
            Assert.IsFalse(client.HudState.ClientLost);
            StringAssert.Contains(client.HudState.StateText ?? "", "finished first, race over");
        }
        finally
        {
            BackendGameSparker.dynamic_models.Remove(carName);
            client?.End();
            factory.End();
        }
    }

    /// <summary>
    /// Leaving online sends a forfeit to the server, so the abandoned car does not sit on the
    /// grid forever and the race can still end.
    /// </summary>
    [TestMethod]
    public void ClientForfeiting_TellsTheServer()
    {
        var factory = CreateFactory();
        var carName = $"pvp-test/{Guid.NewGuid():N}";
        BaseClientGamemode? client = null;

        try
        {
            BackendGameSparker.dynamic_models.Add(
                carName,
                (0, new Rad3d([], CarStats.Default, new Rad3dWheelDef[4], null, [], [], false, [], carName))
            );

            var context = new ClientContext(CreateStage(laps: 1, checkpoints: 2));
            client = (BaseClientGamemode)factory.CreateGameMode(
                new ClientGamemodeParameters
                {
                    Players =
                    [
                        new ClientSidePlayerInfo(
                            carName,
                            carName,
                            new Color3(255, 0, 0),
                            isBot: false,
                            isClientPlayer: true
                        )
                    ]
                },
                context
            );
            client.Begin();

            client.Forfeit();

            Assert.AreEqual(1, context.SentEvents.Count, "forfeiting must reach the server");
        }
        finally
        {
            BackendGameSparker.dynamic_models.Remove(carName);
            client?.End();
            factory.End();
        }
    }

    /// <summary>
    /// A bot crossing the line has to end the race. The client-only finish check let every
    /// bot complete the race while the player kept driving.
    /// </summary>
    [TestMethod]
    public void BotPassingItsFinalLap_EndsTheRaceForTheClient()
    {
        var factory = CreateFactory();
        var carName = $"pvp-test/{Guid.NewGuid():N}";
        BaseClientGamemode? client = null;

        try
        {
            BackendGameSparker.dynamic_models.Add(
                carName,
                (0, new Rad3d([], CarStats.Default, new Rad3dWheelDef[4], null, [], [], false, [], carName))
            );

            client = (BaseClientGamemode)factory.CreateGameMode(
                new ClientGamemodeParameters
                {
                    Players =
                    [
                        new ClientSidePlayerInfo(
                            carName,
                            carName,
                            new Color3(255, 0, 0),
                            isBot: false,
                            isClientPlayer: true
                        ),
                        new ClientSidePlayerInfo(
                            "Classic",
                            carName,
                            new Color3(0, 0, 255),
                            isBot: true,
                            isClientPlayer: false
                        )
                    ]
                },
                new ClientContext(CreateStage(laps: 1, checkpoints: 2))
            );
            client.Begin();
            client.OnServerEvent(SerializeEvent(factory, "CountdownGoEvent").Span);

            var bot = client.Players[1];
            Assert.IsNotNull(bot.Car);
            bot.Car.CurrentLap = 1;
            client.GameTick();

            Assert.IsTrue(client.HudState.Finished, "a bot finishing has to end the race");
            Assert.IsTrue(client.HudState.ClientLost);
            Assert.IsFalse(client.HudState.ClientWon);
            StringAssert.Contains(client.HudState.StateText ?? "", "Classic finished first, race over!");
            Assert.IsTrue(client.ClientPlayer.Car!.CarPhysics.Halted, "the client car stops with the race");
        }
        finally
        {
            BackendGameSparker.dynamic_models.Remove(carName);
            client?.End();
            factory.End();
        }
    }
}
