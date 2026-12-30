using FixedMathSharp;
using NFMWorld.DriverInterface;
using NFMWorld.DriverInterface.DriverInterface;
using NFMWorld.Library.Test.Anticheat;
using NFMWorld.Reactor;
using NFMWorld.Reactor.Sx;
using NFMWorld.UI.Routes;
using NFMWorldLibrary;
using NFMWorldLibrary.Anticheat;
using NFMWorldLibrary.Backend;
using NFMWorldLibrary.Backend.Gamemodes;
using NFMWorldLibrary.Files;
using NFMWorldLibrary.FixedMath;
using NFMWorldLibrary.Gamemodes;
using NFMWorldLibrary.Multiplayer;
using NFMWorldLibrary.Rad;

namespace NFMWorld.Library.Test;

[TestClass]
[DoNotParallelize]
public class RaceReplayTests
{
    private static readonly string Root = Path.Combine(Path.GetTempPath(), "nfmw-race-replay", Guid.NewGuid().ToString("N"));
    private const int LongEnough = 600;

    [TestInitialize]
    public void UseIsolatedRoot()
    {
        TheVFS.VFS.MountDirectory(AppContext.BaseDirectory);
        TheVFS.VFS.MountWriteDestination(Root);
        IBackend.Backend = new DummyBackend();
    }

    [TestCleanup]
    public void RemoveRoot() => Directory.Delete(Root, recursive: true);

    private static ClientSidePlayer Player(int index, string model, bool local = false)
    {
        var rad = RadParser.ParseRad(TheVFS.VFS.ReadAllText($"data/models/nfmm/cars/{model}.rad"), model);

        return new ClientSidePlayer(new ClientSidePlayerInfo($"Racer {index}", model, default, false, local), index)
        {
            Car = new BackendCar(rad, index, 0, 0, local)
        };
    }

    private static BackendStage Stage(params Rad3d[] models)
    {
        var loader = new StageLoader { Name = "Test stage" };
        foreach (var model in models)
            loader.pieces.Add(new PiecePlacement(PiecePlacementType.CollisionObject, model, default, default));

        return new BackendStage("race-replay-test", loader);
    }

    private static RaceReplay Parked(BackendStage stage, ClientSidePlayer player, Action<int> eachTick)
    {
        var recorder = new RaceReplayRecorder(stage, "race-replay-test", "nfmm/pvp");

        for (var tick = 0; tick < LongEnough; tick++)
        {
            eachTick(tick);
            recorder.Record(player, player.Car!.Position, player.Car.Rotation);
            recorder.EndTick();
        }

        return RaceReplay.Load(recorder.Finish()!.ToBytes());
    }

    [TestMethod]
    public void CarsHandedOutDuringTheRace_AreSwappedInPlayback()
    {
        var player = Player(0, "2000tornados");
        var replay = Parked(
            Stage(),
            player,
            tick =>
            {
                if (tick is 200 or 300 or 400)
                    player.Car = Player(0, tick == 300 ? "2000tornados" : "drmonster").Car;
            }
        );

        Assert.HasCount(1, replay.Body.Cars[0].OtherModels, "each model is stored once");
        var playback = new RaceReplayPlayback(replay);
        var racer = playback.Racers[0];

        string CarAt(int tick)
        {
            playback.Apply(tick, null);

            return racer.Car.Rad.FileName;
        }

        Assert.AreEqual("2000tornados", CarAt(199));
        Assert.AreEqual("drmonster", CarAt(200));
        Assert.AreEqual("2000tornados", CarAt(300));
        Assert.AreEqual("drmonster", CarAt(500));
        Assert.AreEqual("2000tornados", CarAt(0), "and back when rewinding");
    }

    [TestMethod]
    public void RecordedRace_PlaysBackWhereEveryCarWas()
    {
        var stage = Stage();
        var players = new[] { Player(0, "2000tornados", local: true), Player(1, "drmonster") };
        // Nose to nose, so they ram each other.
        players[1].Car!.Position += new Vector3d(0, 0, 4000);
        players[1].Car!.Rotation = new f64Euler(f64AngleSingle.FromDegrees(180), default, default);
        var physics = new PhysicsController(players, stage);
        var recorder = new RaceReplayRecorder(stage, "race-replay-test", "nfmm/pvp");
        var live = new List<(Vector3d Position, int Damage)[]>();

        for (var tick = 0; tick < LongEnough; tick++)
        {
            foreach (var player in players)
                player.Car!.Control.Up = true;
            physics.GameTick();
            foreach (var player in players)
                recorder.Record(player, player.Car!.Position, player.Car.Rotation);
            recorder.EndTick();
            live.Add(players.Select(player => (player.Car!.Position, player.Car.CarPhysics.DamagePoints)).ToArray());
        }

        var bytes = recorder.Finish()!.ToBytes();
        var replay = RaceReplay.Load(bytes);
        var playback = new RaceReplayPlayback(replay);

        Assert.AreEqual(LongEnough - 2, playback.Ticks);
        CollectionAssert.AreEqual(new[] { "Racer 0", "Racer 1" }, replay.Header.Racers);
        Assert.IsTrue(playback.Racers[0].IsLocal);
        Assert.IsTrue(live[^1].Sum(car => car.Damage) > 0, "The cars never met, so this test covers less than it says.");
        Assert.IsTrue(replay.Body.Damage.Length > 0);
        Assert.IsTrue(replay.Body.Crashes.Length > 0);

        for (var tick = 0; tick < playback.Ticks; tick++)
        {
            playback.Apply(tick, null);

            for (var i = 0; i < players.Length; i++)
            {
                var (position, damage) = live[tick][i];
                var car = playback.Racers[i].Car;
                var sampled = tick % RaceReplay.SampleTicks == 0;
                var off = (double)Vector3d.Distance(car.Position, position);
                // Between samples a car that bounces off the other is drawn cutting the corner.
                Assert.IsTrue(off < (sampled ? 0.1 : 150), $"Car {i} is {off} units off at tick {tick}.");
                if (sampled)
                    Assert.AreEqual(damage, car.CarPhysics.DamagePoints);
            }
        }
    }

    [TestMethod]
    public void BetweenSamples_AnglesTurnTheShortWay_AndRespawnsDoNotSlide()
    {
        var player = Player(0, "2000tornados");
        var car = player.Car!;
        var replay = Parked(
            Stage(),
            player,
            tick =>
            {
                car.Rotation = new f64Euler(f64AngleSingle.FromDegrees(tick < 3 ? 358 : 4), default, default);
                car.Position = new Vector3d(tick < 6 ? 0 : 50_000, 0, 0);
            }
        );
        var playback = new RaceReplayPlayback(replay);
        var played = playback.Racers[0].Car;

        playback.Apply(1, null);
        Assert.AreEqual(360, (double)played.Rotation.Xz.Degrees, 0.05);
        playback.Apply(5, null);
        Assert.AreEqual(0, (double)played.Position.X);
        playback.Apply(6, null);
        Assert.AreEqual(50_000, (double)played.Position.X);
    }

    [TestMethod]
    public void HitsRepairsAndBrokenPieces_KeepTheirTicks()
    {
        var stage = Stage(RadParser.ParseRad("maxmag(250)"));
        var player = Player(0, "2000tornados");
        var replay = Parked(
            stage,
            player,
            tick =>
            {
                if (tick == 30)
                    player.Car!.DamageX(2, 5000);
                if (tick == 40)
                    player.Car!.DamageX(2, 1); // Too light to show.
                if (tick == 60)
                    player.Car!.Fix();
                if (tick == 90)
                    stage.DamageObject(new StageImpact { PieceId = 0, Impulse = new Vector3d(200, 0, 0) });
            }
        );

        Assert.AreEqual(2, replay.Body.Damage.Length);
        Assert.AreEqual((30, RaceReplayDamageKind.X), (replay.Body.Damage[0].Tick, replay.Body.Damage[0].Kind));
        Assert.AreEqual((60, RaceReplayDamageKind.Repair), (replay.Body.Damage[1].Tick, replay.Body.Damage[1].Kind));
        Assert.AreEqual(90, replay.Body.Pieces.Single().Tick);

        var target = new BackendStage("race-replay-test", replay.Body.Stage);
        Assert.IsFalse(target.GetDestructible(0)!.IsDestroyed);
        target.ApplyPieceState(replay.Body.Pieces[0].State);
        Assert.IsTrue(target.GetDestructible(0)!.IsDestroyed);
    }

    [TestMethod]
    public void Finish_StopsListening_AndDropsARaceThatHardlyBegan()
    {
        var player = Player(0, "2000tornados");
        var recorder = new RaceReplayRecorder(Stage(), "race-replay-test", "nfmm/pvp");
        recorder.Record(player, default, default);
        recorder.EndTick();

        Assert.IsNull(recorder.Finish());
        // Anything left attached would keep the gamemode's cars alive.
        Assert.IsNull(
            typeof(BackendCar).GetField(
                "DamagedX",
                System.Reflection.BindingFlags.Instance
                | System.Reflection.BindingFlags.NonPublic
            )!
                .GetValue(player.Car)
        );
    }

    [TestMethod]
    public void PublishedStage_IsNamedInsteadOfCopied()
    {
        var stageId = "archive/" + new string('a', 64);
        var player = Player(0, "2000tornados");
        var recorder = new RaceReplayRecorder(Stage(), stageId, "nfmm/pvp");

        for (var tick = 0; tick < LongEnough; tick++)
        {
            recorder.Record(player, default, default);
            recorder.EndTick();
        }

        var replay = RaceReplay.Load(recorder.Finish()!.ToBytes());
        Assert.AreEqual(stageId, replay.Header.Stage);
        Assert.IsNull(replay.Body.Stage);
    }

    [TestMethod]
    public async Task Store_ListsLoadsAndDeletes_AndCountsUnreadableFiles()
    {
        await RaceReplayStore.Save(Parked(Stage(), Player(0, "2000tornados"), _ => { }));
        TheVFS.VFS.WriteAllBytesAtomic(RaceReplayStore.Directory + "/broken.racereplay", [1, 2, 3]);

        var (entries, malformed) = RaceReplayStore.List(10);
        Assert.AreEqual(1, malformed);
        var entry = entries.Single();
        Assert.AreEqual("Test stage", entry.Header.StageTitle);
        Assert.IsFalse(entry.Sealed);
        Assert.AreEqual(LongEnough - 2, RaceReplayStore.Load(entry.Path).Header.Ticks);

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => RaceReplayStore.Delete("data/tts/other.timetrial"));
        await RaceReplayStore.Delete(entry.Path);
        Assert.AreEqual(0, RaceReplayStore.List(10).Entries.Count);
    }

    [TestMethod]
    public void DamagedFile_IsRefused()
    {
        var bytes = Parked(Stage(), Player(0, "2000tornados"), _ => { }).ToBytes();
        Assert.ThrowsExactly<InvalidDataException>(() => RaceReplay.Load(bytes.AsSpan(0, 20)));

        var replay = RaceReplay.Load(bytes);
        replay.Body.Cars[0].Channels[0] = [];
        Assert.ThrowsExactly<InvalidDataException>(() => new RaceReplayPlayback(replay));
    }

    [TestMethod]
    public void OfficialBuild_SealsTheRecording_ButItCanStillBeListed()
    {
        var original = AnticheatRuntime.Client;

        try
        {
            AnticheatRuntime.Client = new FakeGuard();
            var bytes = Parked(Stage(), Player(0, "2000tornados"), _ => { }).ToBytes();
            Assert.AreEqual(LongEnough - 2, RaceReplay.Load(bytes).Header.Ticks);

            AnticheatRuntime.Client = new UnavailableAnticheat();
            var (header, isSealed) = RaceReplay.ReadHeader(new MemoryStream(bytes));
            Assert.IsTrue(isSealed);
            Assert.AreEqual("Test stage", header.StageTitle);
            Assert.ThrowsExactly<InvalidDataException>(() => RaceReplay.Load(bytes));
        }
        finally
        {
            AnticheatRuntime.Client = original;
        }
    }

    [TestMethod]
    public void ClickingARacer_WatchesThem_AndSingleCarRecordingsHaveNoList()
    {
        var state = new ReplayViewState();
        var watched = -1;
        using var mounted = Renderer.Mount(() => ReplayView.Build(
                state,
                new ReplayView.Actions(
                    () => { },
                    () => { },
                    _ => { },
                    _ => { },
                    _ => { },
                    () => { },
                    () => { },
                    index => watched = index
                )
            )
        );
        Assert.IsFalse(Descendants(mounted.Root).Any(node => node.Name == "Replay racers"));

        state.Racers.Value = [new(1, "Second", "1/3", 0, false, false), new(0, "First", "1/3", 0, false, true)];
        Renderer.Flush();
        Descendants(mounted.Root).Single(node => node.Name == "Replay racer 1").MousePressed!.Invoke(default);
        Assert.AreEqual(1, watched);
    }

    private static IEnumerable<Component> Descendants(Node root)
    {
        if (root is Component component)
            yield return component;

        foreach (var child in root.VisualChildren)
        foreach (var descendant in Descendants(child))
            yield return descendant;
    }
}
