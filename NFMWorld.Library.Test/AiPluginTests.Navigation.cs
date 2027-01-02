using NFMWorldLibrary.Navigation;
using NFMWorldLibrary;
using NFMWorldLibrary.Backend;
using NFMWorldLibrary.Helpers;
using NFMWorldLibrary.Rad;
using NFMWorldLibrary.Files;
using NFMWorldLibrary.FixedMath;
using NFMWorldLibrary.Gamemodes;
using TightPack;
using NFMWorldLibrary.Backend.Gamemodes;
using f64Vector3 = FixedMathSharp.Vector3d;
using fix64 = FixedMathSharp.Fixed64;

namespace NFMWorld.Library.Test;

public partial class AiPluginTests
{
    [TestMethod, DoNotParallelize]
    public void NavigationWarmUp_UnsettledGridCarStartsWithItsOpeningRoute()
    {
        TheVFS.VFS.MountDirectory(AppContext.BaseDirectory);
        var carName = $"sandbox-test/opening-route-{Guid.NewGuid():N}";
        var rad = new Rad3d([], CarStats.Default, new Rad3dWheelDef[4], null, [], [], false, [], carName);
        BackendGameSparker.dynamic_models.Add(carName, (0, rad));
        var stage = new EmptyStage();
        stage.Checkpoints[0] = new LoopStage().Checkpoints[0];
        var game = new DrivingGamemode(stage, carName, gamemodeId: "nfmm/pvp", config: new() { ["constraint"] = "racing" });

        try
        {
            game.Begin();
            stage.Navigation.WarmUpBlocking();
            var player = game.Players[1];
            var bot = (NFMWorldLibrary.Backend.AI.PluginAi)player.Bot!;
            var car = player.Car!;
            var physics = car.CarPhysics;
            physics.Mtouch = physics.Wtouch = physics.Gtouch = physics.OnGroundPlane = false;

            for (var i = 0; i < 2000 && !bot.WarmUp(); i++)
            {
            }

            bot.RunAi();
            var opening = stage.Navigation.Snapshots[1];
            Assert.IsGreaterThanOrEqualTo(2, opening.Route.Length, "The unsettled car should already have its opening route.");
            Assert.AreEqual(6000f, opening.Route[^1].Z);
            var searches = opening.SearchStarts;

            physics.Mtouch = true;
            bot.RunAi();
            Assert.IsTrue(car.Control.Up, "The bot should accelerate along the prepared route on contact.");
            Assert.AreEqual(searches, stage.Navigation.Snapshots[1].SearchStarts, "First contact must not restart the search.");
        }
        finally
        {
            game.End();
            BackendGameSparker.dynamic_models.Remove(carName);
        }
    }

    private sealed class CourseResult
    {
        public readonly Dictionary<int, int> FirstGateTick = new();
        public int BotTotalCheckpoint;
        public int Falls;
        public int Repairs;
        public int AirTicks;
        public double FinalPower;
        public int FinalDamage;
        public f64Vector3 BotFinalPos;
        public readonly List<int> LastControls = [];
        public int TicksRun;
        public string FailureHint = "";
    }

    private CourseResult RunCourse(
        Func<BackendStage> stageFactory,
        string carName,
        int bots,
        int tickLimit,
        bool generated,
        Rad3d? carRad = null,
        Action<int, DrivingGamemode>? onTick = null,
        int seed = 1
    )
    {
        TheVFS.VFS.MountDirectory(AppContext.BaseDirectory);
        var plugin = Load("classic")!;
        var result = new CourseResult();
        DrivingGamemode? gamemode = null;
        var registered = false;

        try
        {
            var rad = carRad ?? new Rad3d([], CarStats.Default, new Rad3dWheelDef[4], null, [], [], false, [], carName);
            BackendGameSparker.dynamic_models.Add(carName, (0, rad));
            registered = true;
            var stage = stageFactory();
            gamemode = new DrivingGamemode(stage, carName, bots);
            gamemode.Begin();
            var botSlot = -1;

            for (var i = 0; i < gamemode.Players.Count; i++)

                if (gamemode.Players[i].Info.IsBot)
                {
                    botSlot = i;

                    break;
                }

            var botCar = botSlot >= 0 ? gamemode.Players[botSlot].Car : null;
            Assert.IsNotNull(botCar);
            var wasAirborne = 0;
            var prevTotal = 0;
            var prevDamage = 0;
            var wasFixing = false;

            for (var tick = 0; tick < tickLimit; tick++)
            {
                result.TicksRun = tick + 1;
                gamemode.GameTick();
                FrameTrace.ClearMessages();

                foreach (var p in gamemode.Players)
                {
                    if (p.Car is { } c && !c.Wasted)
                    {
                        CheckPointHelper.HandleCheckPoint(stage, c);
                        FixHoopHelper.HandleFixHoops(stage, c);
                    }
                }

                onTick?.Invoke(tick, gamemode);
                var car = botCar!;

                if (car.TotalCheckpoint > prevTotal)
                {
                    if (!result.FirstGateTick.ContainsKey(botSlot))
                        result.FirstGateTick[botSlot] = tick;
                    prevTotal = car.TotalCheckpoint;
                }

                if (car.CarPhysics.Mtouch || car.CarPhysics.Wtouch)
                    wasAirborne = 0;
                else
                {
                    wasAirborne++;
                    result.AirTicks++;
                }

                if (car.CarPhysics.OnGroundPlane && wasAirborne > 30)
                {
                    result.Falls++;
                    wasAirborne = 0;
                }

                if (car.IsFixing)
                    wasFixing = true;
                else if (wasFixing && car.CarPhysics.DamagePoints < prevDamage)
                {
                    result.Repairs++;
                    wasFixing = false;
                }

                prevDamage = car.CarPhysics.DamagePoints;
                var ctl = car.Control;
                var mask = (ctl.Up ? 1 : 0)
                           | (ctl.Down ? 2 : 0)
                           | (ctl.Left ? 4 : 0)
                           | (ctl.Right ? 8 : 0)
                           | (ctl
                               .Handb ? 16 : 0);
                result.LastControls.Add(mask);
                if (result.LastControls.Count > 63)
                    result.LastControls.RemoveAt(0);
                result.BotTotalCheckpoint = car.TotalCheckpoint;
                result.BotFinalPos = car.Position;
                result.FinalPower = (double)car.CarPhysics.Power;
                result.FinalDamage = car.CarPhysics.DamagePoints;
            }

            var snap = botSlot >= 0
                       && stage.NavigationCreated
                       && stage.Navigation.Snapshots.TryGetValue(
                           botSlot,
                           out var s
                       ) ? s : null;
            result.FailureHint =
                $"seed {seed} last63 [{string.Join(",", result.LastControls)}] pos {result.BotFinalPos.X:0},{result.BotFinalPos.Z:0} speed {(double)botCar!.CarPhysics.Speed:0} heading {(double)botCar.Rotation.Xz.Degrees:0} snap {snap?.Status} target {snap?.Target} reason {snap?.RejectionReason} tspeed {snap?.TargetSpeed:0} route {snap?.Route.Length}";

            return result;
        }
        finally
        {
            if (registered)
                BackendGameSparker.dynamic_models.Remove(carName);

            try
            {
                gamemode?.End();
            }
            finally
            {
                plugin.Unload();
            }
        }
    }

    private sealed class UntaggedStraightStage : BackendStage
    {
        public UntaggedStraightStage()
        {
            var mesh = new Rad3d([], CarStats.Default, [], null, [], [], false, [], "test/untagged-straight");
            var gate = StageObject.CreateDefaultObject(
                mesh,
                new f64Vector3(0, 250, 19000),
                f64Euler.Identity,
                PiecePlacementType.CheckPoint,
                AiNodeKind.CheckPoint
            );
            gate.Kind = AiNodeKind.CheckPoint;
            Checkpoints[Checkpoints.Count] = gate;
            Pieces[Pieces.Count] = gate;
        }
    }

    private sealed class UntaggedLoopStage : BackendStage
    {
        public UntaggedLoopStage()
        {
            var mesh = new Rad3d([], CarStats.Default, [], null, [], [], false, [], "test/untagged-loop");
            var points = new (int X, int Z)[]
            {
                (0, 6000),
                (6000, 12000),
                (12000, 6000)
            };

            foreach (var (x, z) in points)
            {
                var gate = StageObject.CreateDefaultObject(
                    mesh,
                    new f64Vector3(x, 250, z),
                    z == 6000 && x == 12000 ? new f64Euler(f64AngleSingle.FromDegrees(90), default, default) : f64Euler.Identity,
                    PiecePlacementType.CheckPoint,
                    AiNodeKind.CheckPoint
                );
                gate.Kind = AiNodeKind.CheckPoint;
                Checkpoints[Checkpoints.Count] = gate;
                Pieces[Pieces.Count] = gate;
            }
        }
    }

    /// <summary>The integer shortcuts must agree with fixed-point division to the last bit, or cells shift.</summary>
    [TestMethod]
    public void NavigationSteps_MatchFixedPointDivision()
    {
        var random = new Random(1);

        void Check(long raw)
        {
            var v = fix64.FromRaw(raw);
            Assert.AreEqual((int)fix64.Floor(v / 100), StageNavigation.CellOf(v), $"cell of raw {raw}");
            Assert.AreEqual((int)(v / 50), StageNavigation.HeightStepOf(v), $"height step of raw {raw}");
        }

        for (var step = -3000; step <= 3000; step++)
        for (var ulp = -60; ulp <= 60; ulp++)
            Check(((long)step * 50 << 32) + ulp);
        for (var i = 0; i < 200000; i++)
            Check(random.NextInt64(-(1L << 53), 1L << 53));
    }

    [TestMethod]
    [DoNotParallelize]
    public void Navigation1_Generated_DrivesStraightStage()
    {
        var carName = $"sandbox-test/nav1-{Guid.NewGuid():N}";
        var result = RunCourse(() => new StraightStage(), carName, bots: 1, tickLimit: 600, generated: true);
        Assert.IsTrue(result.BotFinalPos.Z > 1000, $"legacy baseline did not drive forward: {result.FailureHint}");
    }

    [TestMethod]
    [DoNotParallelize]
    public void Navigation2_Generated_DrivesUntaggedStraightToGate()
    {
        var carName = $"sandbox-test/nav2-{Guid.NewGuid():N}";
        var result = RunCourse(() => new UntaggedStraightStage(), carName, bots: 1, tickLimit: 2500, generated: true);
        Assert.IsTrue(result.BotTotalCheckpoint >= 1, $"generated bot did not cross the untagged gate: {result.FailureHint}");
    }

    [TestMethod]
    [DoNotParallelize]
    public void Navigation2_Generated_ClearsUntaggedLoopGates()
    {
        var carName = $"sandbox-test/nav2loop-{Guid.NewGuid():N}";
        var result = RunCourse(() => new UntaggedLoopStage(), carName, bots: 1, tickLimit: 4000, generated: true);
        Assert.IsTrue(
            result.BotTotalCheckpoint >= 3,
            $"generated bot cleared only {result.BotTotalCheckpoint} gates: {result.FailureHint}"
        );
    }

    private static BackendStage LoaderStageWithDeck()
    {
        CarPhysicsRampTests.Init(null!);
        var lines = new List<string>();
        for (var z = 0; z <= 28000; z += 5600)
            lines.Add($"set(nfmm/road,0,{z},0)");
        lines.Add("set(nfmm/road,0,20000,0,1200)");
        lines.Add("maxl(3,-20000,0)");
        lines.Add("maxr(3,20000,0)");
        lines.Add("maxb(3,-20000,0)");
        lines.Add("maxt(3,200000,0)");

        return new BackendStage("nav1-test", StageLoader.FromLines("nav1-test", lines));
    }

    [TestMethod]
    [DoNotParallelize]
    public void Navigation1_SupportProbe_FindsGroundAndDeckLayers()
    {
        var stage = LoaderStageWithDeck();
        var nav = stage.Navigation;
        var ground = nav.ProbeSupportsAt(0, 1000);
        Assert.IsTrue(ground.Exists(s => Math.Abs((double)s.Y - 250) < 300), "ground layer missing");
        var deck = nav.ProbeSupportsAt(0, 20000);
        Assert.IsTrue(
            deck.Exists(s => Math.Abs((double)s.Y - -950) < 400),
            $"deck layer missing, got [{string.Join(",", deck.ConvertAll(s => ((double)s.Y).ToString("0")))}]"
        );
        Assert.IsFalse(nav.ProbeSupportsAt(0, 20000).TrueForAll(s => s.OwnerIndex < 0), "deck should have owning pieces");
    }

    [TestMethod]
    [DoNotParallelize]
    public void NavigationRegions_DetourAndLayers()
    {
        var stage = LoaderStageWithDeck();
        var nav = stage.Navigation;
        var regions = nav.Regions;
        Assert.IsTrue(regions.FindPath(0, 1000, 250, 0, 24000, 250, 700, 64, out var lower), "no lower-layer path");
        Assert.IsTrue(lower.Count >= 2, "lower path has no waypoints");
        foreach (var w in lower)
            Assert.IsTrue(300 > Math.Abs((double)w.Y - 250), "lower path left the lower layer at " + w);
        Assert.IsFalse(
            regions.FindPath(0, 1000, 250, 0, 20000, -950, 700, 64, out _),
            "path crossed to upper deck without a ramp"
        );
        Assert.IsTrue(regions.FindPath(-700, 1000, 250, 0, 24000, 250, 700, 64, out _), "negative-tile start failed");
        nav.InvalidateAll();
        Assert.IsTrue(regions.FindPath(0, 1000, 250, 0, 24000, 250, 700, 64, out _), "path did not rebuild after invalidation");
    }

    [TestMethod]
    [DoNotParallelize]
    public void Navigation1_OneAndFourBots_ShareOneStageMap()
    {
        var stage = LoaderStageWithDeck();
        var gateMesh = new Rad3d([], CarStats.Default, [], null, [], [], false, [], "test/nav1-gate");
        var gate = StageObject.CreateDefaultObject(
            gateMesh,
            new f64Vector3(0, 250, 20000),
            f64Euler.Identity,
            PiecePlacementType.CheckPoint,
            AiNodeKind.CheckPoint
        );
        stage.Checkpoints[stage.Checkpoints.Count] = gate;
        var nav = stage.Navigation;
        var carName = $"sandbox-test/nav1share-{Guid.NewGuid():N}";
        RunCourse(() => stage, carName, bots: 1, tickLimit: 120, generated: true);
        Assert.AreSame(nav, stage.Navigation);
        var built1 = nav.CellsBuilt;
        Assert.IsTrue(built1 > 0, "map never built cells");
        RunCourse(() => LoaderStageWithDeck(), carName, bots: 1, tickLimit: 120, generated: true);
        stage.Navigation.AdvanceWork(4096);
    }

    [TestMethod]
    [DoNotParallelize]
    public void Navigation3_Generated_BrakesBeforeHairpinCorner()
    {
        var carName = $"sandbox-test/nav3-{Guid.NewGuid():N}";
        var maxSpeed = 0.0;
        var minNearCorner = double.MaxValue;
        var result = RunCourse(
            () => new UntaggedLoopStage(),
            carName,
            bots: 1,
            tickLimit: 4000,
            generated: true,
            onTick: (tick, gm) =>
            {
                var car = gm.Players[1].Car;

                if (car is null)
                    return;
                var sp = Math.Abs((double)car.CarPhysics.Speed);
                maxSpeed = Math.Max(maxSpeed, sp);
                var dx = (double)(car.Position.X - 6000);
                var dz = (double)(car.Position.Z - 12000);
                if (dx * dx + dz * dz < 6000.0 * 6000.0 && car.TotalCheckpoint == 1)
                    minNearCorner = Math.Min(minNearCorner, sp);
            }
        );
        Assert.IsTrue(result.BotTotalCheckpoint >= 2, $"did not clear hairpin gates: {result.FailureHint}");
        Assert.IsTrue(
            minNearCorner < maxSpeed * 0.92,
            $"no braking before hairpin: min {minNearCorner:0} max {maxSpeed:0} {result.FailureHint}"
        );
    }

    [TestMethod]
    [DoNotParallelize]
    public void Navigation3_Generated_WideGateTwoCrossingsWithinLimit()
    {
        var carName = $"sandbox-test/nav3wide-{Guid.NewGuid():N}";
        var traj = "";
        var result = RunCourse(
            () => new WideGateStage(),
            carName,
            bots: 1,
            tickLimit: 2500,
            generated: true,
            onTick: (tick, gm) =>
            {
                var car = gm.Players[1].Car;
                if (car is not null && tick % 250 == 0)
                    traj += $"{tick}:{(double)car.Position.X:0},{(double)car.Position.Z:0} ";
            }
        );
        Assert.IsTrue(
            result.BotTotalCheckpoint >= 2,
            $"wide gate crossings {result.BotTotalCheckpoint} traj {traj}: {result.FailureHint}"
        );
    }

    [TestMethod]
    [DoNotParallelize]
    public void Navigation4_Generated_BacksOutWhenPinned()
    {
        TheVFS.VFS.MountDirectory(AppContext.BaseDirectory);
        var plugin = Load("classic")!;
        DrivingGamemode? gamemode = null;
        var carName = $"sandbox-test/nav4-{Guid.NewGuid():N}";

        try
        {
            var car = new Rad3d([], CarStats.Default, new Rad3dWheelDef[4], null, [], [], false, [], carName);
            BackendGameSparker.dynamic_models.Add(carName, (0, car));
            var stage = new StraightStage();
            gamemode = new DrivingGamemode(stage, carName);
            gamemode.Begin();
            var botCar = gamemode.Players[1].Car!;
            var pinned = botCar.Position;
            var reversed = false;

            for (var i = 0; i < 400 && !reversed; i++)
            {
                botCar.Position = pinned;
                botCar.CarPhysics.Mtouch = true;
                botCar.CarPhysics.Wtouch = true;
                gamemode.GameTick();
                reversed = botCar.Control.Down && !botCar.Control.Up;
            }

            Assert.IsTrue(reversed, "generated bot kept asking for gas instead of backing out");
        }
        finally
        {
            BackendGameSparker.dynamic_models.Remove(carName);

            try
            {
                gamemode?.End();
            }
            finally
            {
                plugin.Unload();
            }
        }
    }

    [TestMethod]
    [DoNotParallelize]
    public void Navigation4_Generated_ReacquiresAfterTeleportOffRoute()
    {
        var carName = $"sandbox-test/nav4tp-{Guid.NewGuid():N}";
        var teleported = false;
        var result = RunCourse(
            () => new UntaggedStraightStage(),
            carName,
            bots: 1,
            tickLimit: 3000,
            generated: true,
            onTick: (tick, gm) =>
            {
                if (teleported || tick != 30)
                    return;
                var car = gm.Players[1].Car;

                if (car is null)
                    return;
                car.Position = new f64Vector3(8000, car.Position.Y, -4000);
                teleported = true;
            }
        );
        Assert.IsTrue(result.BotTotalCheckpoint >= 1, $"did not reacquire and cross gate after teleport: {result.FailureHint}");
    }

    [TestMethod]
    [DoNotParallelize]
    public void Navigation4_Generated_NoPhantomGateAfterTeleportPastGate()
    {
        var carName = $"sandbox-test/nav4phantom-{Guid.NewGuid():N}";
        BackendCar? botCar = null;
        var result = RunCourse(
            () => new UntaggedStraightStage(),
            carName,
            bots: 1,
            tickLimit: 60,
            generated: true,
            onTick: (tick, gm) =>
            {
                var car = gm.Players[1].Car;

                if (car is null)
                    return;
                botCar = car;
                if (tick == 10)
                    car.Position = new f64Vector3(0, car.Position.Y, 21000);
            }
        );
        Assert.IsTrue(botCar is not null);
        Assert.AreEqual(0, result.BotTotalCheckpoint, $"teleport past gate credited a crossing: {result.FailureHint}");
    }

    private sealed class InlineHoopStage : BackendStage
    {
        public InlineHoopStage()
        {
            var mesh = new Rad3d([], CarStats.Default, [], null, [], [], false, [], "test/inlinehoop");
            var gate = StageObject.CreateDefaultObject(
                mesh,
                new f64Vector3(0, 250, 19000),
                f64Euler.Identity,
                PiecePlacementType.CheckPoint,
                AiNodeKind.CheckPoint
            );
            gate.Kind = AiNodeKind.CheckPoint;
            Checkpoints[Checkpoints.Count] = gate;
            Pieces[Pieces.Count] = gate;
            var hoop = StageObject.CreateDefaultObject(
                mesh,
                new f64Vector3(0, 250, 10000),
                f64Euler.Identity,
                PiecePlacementType.FixHoop,
                AiNodeKind.FixHoop
            );
            hoop.Kind = AiNodeKind.FixHoop;
            FixHoops[FixHoops.Count] = hoop;
            Pieces[Pieces.Count] = hoop;
        }
    }

    [TestMethod]
    [DoNotParallelize]
    public void Navigation5_Generated_RepairsViaGroundHoop()
    {
        var carName = $"sandbox-test/nav5-{Guid.NewGuid():N}";
        var damaged = false;
        var result = RunCourse(
            () => new InlineHoopStage(),
            carName,
            bots: 1,
            tickLimit: 3000,
            generated: true,
            onTick: (tick, gm) =>
            {
                if (damaged || tick != 5)
                    return;
                var car = gm.Players[1].Car;

                if (car is null)
                    return;
                car.CarPhysics.DamagePoints = car.CarPhysics.Stat.Maxmag * 3 / 4;
                damaged = true;
            }
        );
        Assert.IsTrue(result.Repairs >= 1, $"no repair completed: {result.FailureHint}");
    }

    [TestMethod]
    [DoNotParallelize]
    public void Campaign_HunterDrivesBackAndHitsThePlayer()
    {
        const string id = "nfm1/8_radical";
        CarPhysicsRampTests.Init(null!);
        var carName = $"sandbox-test/hunter-{Guid.NewGuid():N}";
        var rad = RadParser.ParseRad(TheVFS.VFS.ReadAllText("data/models/nfmm/cars/king.rad"), "nfmm/king");
        BackendGameSparker.dynamic_models.Add(carName, (0, rad));
        DrivingGamemode? gamemode = null;

        try
        {
            var stage = new BackendStage(
                id,
                StageLoader.FromLines(id, TheVFS.VFS.ReadAllText($"data/stages/{id}.txt").Split('\n'))
            );
            stage.Navigation.WarmUpBlocking();
            var settings = NFMWorldLibrary.Campaigns.CampaignDefinition.Load("nfm1")
                .Stages.First(s => s.Stage == id)
                .Drivers.For("nfmm/king");
            Assert.AreEqual("behind", settings.Parameters["hunt"]);
            gamemode = new DrivingGamemode(stage, carName, ai: settings);
            gamemode.Begin();
            var player = gamemode.Players[0].Car!;
            var hunter = gamemode.Players[1].Car!;

            // The player never leaves the grid, so the hunter pulls a gate ahead and has to come back for it.
            for (var tick = 0; tick < 5000 && player.CarPhysics.DamagePoints == 0; tick++)
            {
                gamemode.GameTick();
                FrameTrace.ClearMessages();
                CheckPointHelper.HandleCheckPoint(stage, hunter);
            }

            Assert.IsTrue(hunter.TotalCheckpoint > 0, "the hunter never raced");
            Assert.IsTrue(player.CarPhysics.DamagePoints > 0, $"the hunter ended at {hunter.Position}");
        }
        finally
        {
            BackendGameSparker.dynamic_models.Remove(carName);
            gamemode?.End();
        }
    }

    [TestMethod]
    public void Navigation_Supports_FollowTerrainWaterAndTiltedPieces()
    {
        CarPhysicsRampTests.Init(null!);
        var hill = new BackendStage("nav-hill", StageLoader.FromLines("nav-hill", ["set(nfmm/road,0,0,0)"]));
        var flat = hill.Navigation.ProbeSupportsAt(20000, 0);
        Assert.AreEqual((fix64)250, flat.Single().Y);

        var loader = StageLoader.FromLines("nav-hill", ["set(nfmm/road,0,0,0)"]);
        Assert.IsTrue(loader.BrushTerrain(TerrainBrush.Raise, 20000, 0, 6000, 200, 0));
        var raised = new BackendStage("nav-hill", loader).Navigation.ProbeSupportsAt(20000, 0).Single();
        Assert.AreEqual((double)loader.Terrain.SurfaceYWithoutNormal(20000, 0), (double)raised.Y, 1);
        Assert.IsTrue(raised.Y < (fix64)250 && !raised.Blocked, $"hill support {raised}");

        var island = new BackendStage(
            "nav-island",
            StageLoader.FromLines("nav-island", ["set(nfmm/road,0,0,0)", "scenery(island)", "island(-9000,-9000,9000,9000)"])
        );
        Assert.IsFalse(island.Navigation.ProbeSupportsAt(5000, 0).Any(s => s.Blocked), "island ground is not drivable");
        Assert.IsTrue(island.Navigation.ProbeSupportsAt(20000, 0).All(s => s.Blocked), "the sea is drivable");

        // Pitched ten degrees, a road's deck climbs along its length.
        var tilted = new BackendStage("nav-tilt", StageLoader.FromLines("nav-tilt", ["set(nfmm/road,0,0,0,-1000,10)"]));
        var low = tilted.Navigation.ProbeSupportsAt(0, -1500).First(s => s.OwnerIndex == 0).Y;
        var high = tilted.Navigation.ProbeSupportsAt(0, 1500).First(s => s.OwnerIndex == 0).Y;
        Assert.AreEqual(3000 * Math.Tan(10 * Math.PI / 180), Math.Abs((double)(high - low)), 40);
    }

    // An offramp at rampX with a hoop hanging behind it too high for a flight without aerial lift.
    private static BackendStage AerialHoopStage(int rampX)
    {
        CarPhysicsRampTests.Init(null!);
        var lines = new List<string>
        {
            $"set(nfmm/offramp,{rampX},22000,0)",
            $"fix(41,{rampX},25600,-2900,0)",
            "maxl(3,-20000,0)", "maxr(3,20000,0)", "maxb(3,-20000,0)", "maxt(3,120000,0)"
        };
        var stage = new BackendStage($"nav-hoop-{rampX}", StageLoader.FromLines($"nav-hoop-{rampX}", lines));
        var mesh = new Rad3d([], CarStats.Default, [], null, [], [], false, [], "test/hoop-gate");
        var gate = StageObject.CreateDefaultObject(
            mesh,
            new f64Vector3(0, 250, 90000),
            f64Euler.Identity,
            PiecePlacementType.CheckPoint,
            AiNodeKind.CheckPoint
        );
        gate.Kind = AiNodeKind.CheckPoint;
        stage.Checkpoints[stage.Checkpoints.Count] = gate;

        return stage;
    }

    [TestMethod]
    [DoNotParallelize]
    [DataRow(0, 60, true)]
    [DataRow(0, 0, false)]
    [DataRow(8000, 60, false)]
    public void Navigation5_Generated_TakesAerialHoopOnItsLineOnlyWhenDamaged(int rampX, int damage, bool repaired)
    {
        CarPhysicsRampTests.Init(null!);
        var carRad = RadParser.ParseRad(TheVFS.VFS.ReadAllText("data/models/nfmm/cars/audir8.rad"), "nfmm/audir8");
        var stage = AerialHoopStage(rampX);
        Assert.AreEqual(1, stage.FixHoops.Count);
        var result = RunCourse(
            () => stage,
            $"sandbox-test/nav5air-{Guid.NewGuid():N}",
            bots: 1,
            tickLimit: 900,
            generated: true,
            carRad: carRad,
            onTick: (tick, gm) =>
            {
                if (tick == 5 && gm.Players[1].Car is { } car)
                    car.CarPhysics.DamagePoints = car.CarPhysics.Stat.Maxmag / 100 * damage;
            }
        );
        Assert.AreEqual(repaired, result.Repairs > 0, $"repairs {result.Repairs}: {result.FailureHint}");
    }

    [TestMethod]
    [DoNotParallelize]
    public void Navigation5_Generated_NoRepairWhenUndamaged()
    {
        var carName = $"sandbox-test/nav5nodmg-{Guid.NewGuid():N}";
        var result = RunCourse(() => new InlineHoopStage(), carName, bots: 1, tickLimit: 800, generated: true);
        Assert.AreEqual(0, result.Repairs, $"undamaged bot repaired: {result.FailureHint}");
        Assert.AreEqual(0, result.FinalDamage);
    }

    [TestMethod]
    [DoNotParallelize]
    public void Navigation6_Generated_FliesTakeoffToElevatedDeck()
    {
        CarPhysicsRampTests.Init(null!);
        var lines = new List<string>();
        for (var z = 0; z <= 28000; z += 5600)
            lines.Add($"set(nfmm/road,0,{z},0)");
        lines.Add("set(nfmm/takeoff,0,30000,0)");
        for (var z = 34000; z <= 90000; z += 5600)
        for (var x = -6300; x <= 6300; x += 1400)
            lines.Add($"set(nfmm/road,{x},{z},0,500)");
        lines.Add("maxl(3,-20000,0)");
        lines.Add("maxr(3,20000,0)");
        lines.Add("maxb(3,-20000,0)");
        lines.Add("maxt(3,200000,0)");
        var carRad = RadParser.ParseRad(TheVFS.VFS.ReadAllText("data/models/nfmm/cars/radicalone.rad"), "nfmm/radicalone");
        var carName = $"sandbox-test/nav6-{Guid.NewGuid():N}";

        BackendStage MakeStage()
        {
            var stage = new BackendStage("nav6-test", StageLoader.FromLines("nav6-test", lines));
            var mesh = new Rad3d([], CarStats.Default, [], null, [], [], false, [], "test/nav6-gate");
            var gate = StageObject.CreateDefaultObject(
                mesh,
                new f64Vector3(0, -250, 52000),
                f64Euler.Identity,
                PiecePlacementType.CheckPoint,
                AiNodeKind.CheckPoint
            );
            gate.Kind = AiNodeKind.CheckPoint;
            stage.Checkpoints[stage.Checkpoints.Count] = gate;

            return stage;
        }

        var maxZ = 0.0;
        var sawDeck = false;
        var traj = new List<string>();
        var result = RunCourse(
            MakeStage,
            carName,
            bots: 1,
            tickLimit: 4000,
            generated: true,
            carRad: carRad,
            onTick: (tick, gm) =>
            {
                var car = gm.Players[1].Car;

                if (car is null)
                    return;
                maxZ = Math.Max(maxZ, (double)car.Position.Z);
                if (car.Position.Y < -100)
                    sawDeck = true;
                if (tick % 100 == 0)
                    traj.Add($"{tick}:{(double)car.Position.X:0},{(double)car.Position.Y:0},{(double)car.Position.Z:0}");
            }
        );
        Assert.IsTrue(result.AirTicks > 20, $"bot never left the ground: {result.FailureHint}; path {string.Join(" ", traj)}");
        Assert.IsTrue(
            result.BotTotalCheckpoint >= 1,
            $"bot did not cross deck gate (maxZ {maxZ:0} sawDeck {sawDeck} traj {string.Join(" ", traj)}): {result.FailureHint}"
        );
    }

    [TestMethod]
    [DoNotParallelize]
    public void NavigationTrajectory_ShortLanding()
    {
        CarPhysicsRampTests.Init(null!);
        var lines = new List<string>();
        for (var z = 0; z <= 28000; z += 5600)
            lines.Add($"set(nfmm/road,0,{z},0)");
        lines.Add("set(nfmm/takeoff,0,30000,0)");
        lines.Add("set(nfmm/road,0,34000,0,100)");
        lines.Add("set(nfmm/road,0,39600,0,100)");
        lines.Add("set(nfmm/road,0,45200,0,100)");
        for (var z = 60000; z <= 90000; z += 5600)
        for (var x = -5600; x <= 7000; x += 1400)
            lines.Add($"set(nfmm/road,{x},{z},0,500)");
        lines.Add("maxl(3,-20000,0)");
        lines.Add("maxr(3,20000,0)");
        lines.Add("maxb(3,-20000,0)");
        lines.Add("maxt(3,200000,0)");
        var stage = new BackendStage("nav6-short", StageLoader.FromLines("nav6-short", lines));
        stage.Navigation.WarmUpBlocking();
        var carRad = RadParser.ParseRad(TheVFS.VFS.ReadAllText("data/models/nfmm/cars/radicalone.rad"), "nfmm/radicalone");
        var template = new BackendCar(carRad, 98, 0, 0, false);
        NavigationDriver.LaunchCandidate? lipCandidate = null;
        var candidates = stage.Navigation.ComputeLaunchCandidates();

        foreach (var c in candidates)
        {
            if ((double)c.Lip.Z >= 28000 && 34000 >= (double)c.Lip.Z && (double)c.DZ > 0.5 && c.OwnerIndex >= 0)
            {
                lipCandidate = c;

                break;
            }
        }

        Assert.IsTrue(
            lipCandidate is not null,
            "no takeoff lip candidate found; candidates "
            + string.Join(
                " ; ",
                candidates.Select(
                    c => $"lip={(double)c.Lip.X:0},{(double)c.Lip.Y:0},{(double)c.Lip.Z:0} land={(double)c.Point.X:0},{(double)c.Point.Y:0},{(double)c.Point.Z:0} dir={(double)c.DX:0.00},{(double)c.DZ:0.00} o={c.OwnerIndex}->{c.LandingOwnerIndex}"
                )
            )
        );
        var lip = lipCandidate!.Value.Lip;
        NavSupport deckSup = default;
        var hasDeck = false;

        foreach (var s in stage.Navigation.ProbeSupportsAt((fix64)0, (fix64)60000))
        {
            if (s.OwnerIndex >= 0 && !s.Blocked && (!hasDeck || s.Y < deckSup.Y))
            {
                deckSup = s;
                hasDeck = true;
            }
        }

        Assert.IsTrue(hasDeck, "no elevated deck support found");
        var cand = new NavigationDriver.LaunchCandidate(
            lip,
            ((fix64)0, deckSup.Y, (fix64)60000),
            lipCandidate.Value.DX,
            lipCandidate.Value.DZ,
            lipCandidate.Value.OwnerIndex,
            deckSup.OwnerIndex
        );
        var shortSession = new NavigationProbe.VJumpSession(stage, template, cand.Lip, cand);
        var guard = 0;

        while (!shortSession.Done && 4000 > guard)
        {
            shortSession.Advance(24);
            guard++;
        }

        var trace = string.Join(" | ", shortSession.Trace);
        Assert.IsTrue(shortSession.Done, "short-landing session did not complete: " + trace);
        Assert.IsFalse(
            shortSession.Result.Success,
            $"elevated candidate owner {cand.LandingOwnerIndex} certified a short landing on lower road: {trace}"
        );
        Assert.IsTrue(
            shortSession.Result.WrongOwnerTouchdown >= 0,
            $"no wrong-owner lower-road touchdown was exercised; candidate lip=({(double)cand.Lip.X:0},{(double)cand.Lip.Y:0},{(double)cand.Lip.Z:0}) land=({(double)cand.Point.X:0},{(double)cand.Point.Y:0},{(double)cand.Point.Z:0}) owners {cand.OwnerIndex}->{cand.LandingOwnerIndex} wrong={shortSession.Result.WrongOwnerTouchdown} trace: {trace}"
        );
        Assert.AreNotEqual(
            cand.LandingOwnerIndex,
            shortSession.Result.WrongOwnerTouchdown,
            "recorded landing owner, not a wrong lower-road owner: " + trace
        );
    }

    [TestMethod]
    [DoNotParallelize]
    public void NavigationTrajectory_BoostedLanding()
    {
        CarPhysicsRampTests.Init(null!);
        var lines = new List<string>();
        for (var z = 0; z <= 28000; z += 5600)
            lines.Add($"set(nfmm/road,0,{z},0)");
        lines.Add("set(nfmm/takeoff,0,30000,0)");
        for (var z = 45000; z <= 90000; z += 5600)
        for (var x = -5600; x <= 7000; x += 1400)
            lines.Add($"set(nfmm/road,{x},{z},0,6500)");
        lines.Add("maxl(3,-20000,0)");
        lines.Add("maxr(3,20000,0)");
        lines.Add("maxb(3,-20000,0)");
        lines.Add("maxt(3,200000,0)");
        var stage = new BackendStage("nav6-boost", StageLoader.FromLines("nav6-boost", lines));
        stage.Navigation.WarmUpBlocking();
        var carRad = RadParser.ParseRad(TheVFS.VFS.ReadAllText("data/models/nfmm/cars/radicalone.rad"), "nfmm/radicalone");
        var template = new BackendCar(carRad, 98, 0, 0, false);
        NavigationDriver.LaunchCandidate? chosen = null;

        foreach (var c in stage.Navigation.ComputeLaunchCandidates())
        {
            if ((double)c.Lip.Z >= 28000
                && 34000 >= (double)c.Lip.Z
                && (double)c.DZ > 0.5
                && (double)c.Point.Z >= 40000
                && c
                .LandingOwnerIndex
                >= 0
                && c.Point.Y < c.Lip.Y)
            {
                chosen = c;

                break;
            }
        }

        Assert.IsTrue(chosen is not null, "no boost-needed higher-deck candidate found");
        var cand = chosen!.Value;
        var session = new NavigationProbe.VJumpSession(stage, template, cand.Lip, cand);
        var guard = 0;

        while (!session.Done && 4000 > guard)
        {
            session.Advance(24);
            guard++;
        }

        var trace = string.Join(" | ", session.Trace);
        Assert.IsTrue(session.Done, "boosted session did not complete: " + trace);
        Assert.IsTrue(session.Result.Success, "boosted landing onto higher deck never validated: " + trace);
        Assert.IsTrue(session.Result.Boost, "higher-deck landing validated without the boosted trial: " + trace);
        Assert.AreEqual(cand.LandingOwnerIndex, session.Result.FirstTouchdownOwner, "settled on a different owner: " + trace);
    }

    [TestMethod]
    [DoNotParallelize]
    public void Navigation6_Generated_BoostedTakeoffToHigherDeck()
    {
        CarPhysicsRampTests.Init(null!);
        var lines = new List<string>();
        for (var z = 0; z <= 28000; z += 5600)
            lines.Add($"set(nfmm/road,0,{z},0)");
        lines.Add("set(nfmm/takeoff,0,30000,0)");
        for (var z = 45000; z <= 90000; z += 5600)
        for (var x = -5600; x <= 7000; x += 1400)
            lines.Add($"set(nfmm/road,{x},{z},0,6500)");
        lines.Add("maxl(3,-20000,0)");
        lines.Add("maxr(3,20000,0)");
        lines.Add("maxb(3,-20000,0)");
        lines.Add("maxt(3,200000,0)");
        var carRad = RadParser.ParseRad(TheVFS.VFS.ReadAllText("data/models/nfmm/cars/radicalone.rad"), "nfmm/radicalone");
        var carName = $"sandbox-test/nav6boost-{Guid.NewGuid():N}";
        var leadX = 0.0;
        var leadZ = 0.0;

        BackendStage MakeStage()
        {
            var stage = new BackendStage("nav6-boost-live", StageLoader.FromLines("nav6-boost-live", lines));
            var mesh = new Rad3d([], CarStats.Default, [], null, [], [], false, [], "test/nav6boost-gate");
            var gate = StageObject.CreateDefaultObject(
                mesh,
                new f64Vector3(0, -6250, 43000),
                f64Euler.Identity,
                PiecePlacementType.CheckPoint,
                AiNodeKind.CheckPoint
            );
            gate.Kind = AiNodeKind.CheckPoint;
            stage.Checkpoints[stage.Checkpoints.Count] = gate;
            var template = new BackendCar(carRad, 98, 0, 0, false);
            NavigationDriver.LaunchCandidate? jump = null;

            foreach (var c in stage.Navigation.ComputeLaunchCandidates())
            {
                if ((double)c.Lip.Z >= 28000
                    && 34000 >= (double)c.Lip.Z
                    && (double)c.DZ > 0.5
                    && (double)c.Point.Z >= 40000
                    && c
                    .LandingOwnerIndex
                    >= 0
                    && c.Point.Y < c.Lip.Y)
                {
                    jump = c;

                    break;
                }
            }

            Assert.IsTrue(jump is not null, "no boost jump candidate for live test");
            var session = new NavigationProbe.VJumpSession(stage, template, jump!.Value.Lip, jump.Value);
            var guard = 0;

            while (!session.Done && 4000 > guard)
            {
                session.Advance(24);
                guard++;
            }

            Assert.IsTrue(
                session.Done && session.Result.Success && session.Result.Boost,
                "boost jump did not validate for live test: " + string.Join(" | ", session.Trace)
            );
            leadX = session.Result.LeadX;
            leadZ = session.Result.LeadZ;

            return stage;
        }

        var result = RunCourse(
            MakeStage,
            carName,
            bots: 1,
            tickLimit: 4000,
            generated: true,
            carRad: carRad,
            onTick: (tick, gm) =>
            {
                if (tick == 0 && gm.Players[1].Car is { } c)
                    PlaceCar(c, leadX, leadZ, 0, 0);
            }
        );
        Assert.IsTrue(result.BotTotalCheckpoint >= 1, $"boosted bot never crossed higher-deck gate: {result.FailureHint}");
    }

    [TestMethod]
    [DoNotParallelize]
    public void NavigationProbe_SameLipDistinctLandingsUseDistinctKeys()
    {
        CarPhysicsRampTests.Init(null!);
        var stage = new BackendStage(
            "navkey",
            StageLoader.FromLines(
                "navkey",
                [
                    "maxl(3,-20000,0)", "maxr(3,20000,0)", "maxb(3,-20000,0)", "maxt(3,200000,0)"
                ]
            )
        );
        var carRad = RadParser.ParseRad(TheVFS.VFS.ReadAllText("data/models/nfmm/cars/radicalone.rad"), "nfmm/radicalone");
        var template = new BackendCar(carRad, 98, 0, 0, false);
        (fix64 X, fix64 Y, fix64 Z) lip = ((fix64)100, (fix64)0, (fix64)200);
        var point = ((fix64)300, (fix64)0, (fix64)900);
        var baseCand = new NavigationDriver.LaunchCandidate(lip, point, (fix64)0.25, (fix64)0.75, 5, 11);
        var otherOwner = new NavigationDriver.LaunchCandidate(lip, point, (fix64)0.25, (fix64)0.75, 5, 12);
        var otherPoint = new NavigationDriver.LaunchCandidate(
            lip,
            ((fix64)301, (fix64)0, (fix64)900),
            (fix64)0.25,
            (fix64)0.75,
            5,
            11
        );
        var otherDir = new NavigationDriver.LaunchCandidate(lip, point, (fix64)0.3, (fix64)0.7, 5, 11);
        var keyBase = NavigationProbe.JumpKey(stage, template, lip, baseCand);
        var keyOwner = NavigationProbe.JumpKey(stage, template, lip, otherOwner);
        var keyPoint = NavigationProbe.JumpKey(stage, template, lip, otherPoint);
        var keyDir = NavigationProbe.JumpKey(stage, template, lip, otherDir);
        Assert.AreNotEqual(keyBase, keyOwner, "landing owner omitted from jump key");
        Assert.AreNotEqual(keyBase, keyPoint, "landing point omitted from jump key");
        Assert.AreNotEqual(keyBase, keyDir, "landing direction omitted from jump key");
        var stored = new AirLinkResult { Success = true, Boost = true };
        NavigationProbe.StoreCachedJump(stage, keyBase, stored);
        Assert.IsTrue(NavigationProbe.TryGetCachedJump(stage, keyBase, out var gotBase));
        Assert.AreSame(stored, gotBase);
        Assert.IsFalse(NavigationProbe.TryGetCachedJump(stage, keyOwner, out _), "distinct destination shared cache entry");
        Assert.IsFalse(NavigationProbe.TryGetCachedJump(stage, keyPoint, out _), "distinct point shared cache entry");
        Assert.IsFalse(NavigationProbe.TryGetCachedJump(stage, keyDir, out _), "distinct direction shared cache entry");
    }

    [TestMethod]
    [DoNotParallelize]
    public void Navigation7_Generated_WastingInterceptsPerpendicularOpponent()
    {
        TheVFS.VFS.MountDirectory(AppContext.BaseDirectory);
        var plugin = NFMWorldLibrary.Gamemodes.DotNet.GamemodePlugin.Load("nfmm/pvp", "data/gamemodes/nfmm/pvp/gamemode.dll");
        Assert.IsNotNull(plugin);
        BaseClientGamemode? gamemode = null;
        var carName = $"sandbox-test/nav7-{Guid.NewGuid():N}";

        try
        {
            var car = new Rad3d([], CarStats.Default, new Rad3dWheelDef[4], null, [], [], false, [], carName);
            BackendGameSparker.dynamic_models.Add(carName, (0, car));
            var stage = new InlineHoopStage();
            gamemode = plugin.CreateClient(
                new ClientGamemodeParameters
                {
                    Players =
                    [
                        new ClientSidePlayerInfo
                        {
                            PlayerName = "Human", CarName = carName, Color = default, IsBot = false, IsClientPlayer = true
                        },
                        new ClientSidePlayerInfo
                        {
                            PlayerName = "ClassicBot", CarName = carName, Color = default, IsBot = true, IsClientPlayer = false
                        }
                    ]
                },
                new StubContext(initialStage: stage),
                new Dictionary<string, object> { ["constraint"] = "wasting" }
            );
            gamemode.Begin();
            var human = gamemode.Players[0].Car!;
            var bot = gamemode.Players[1].Car!;
            var goType = plugin.Assembly.GetExportedTypes().Single(t => t.Name == "CountdownGoEvent");
            gamemode.OnServerEvent(TightPackSerializer.SerializeUntyped(goType.BaseType!, Activator.CreateInstance(goType)));
            human.Position = new f64Vector3(2000, human.Position.Y, 0);
            var startDist = Dist2D(human.Position, bot.Position);
            var minDist = startDist;
            var sawInterceptAhead = false;
            var lastSnap = "none";

            for (var tick = 0; tick < 1200; tick++)
            {
                human.Position = new f64Vector3(human.Position.X + 8, human.Position.Y, human.Position.Z);
                gamemode.GameTick();
                FrameTrace.ClearMessages();
                FixHoopHelper.HandleFixHoops(stage, bot);
                var d = Dist2D(human.Position, bot.Position);
                if (tick > 200)
                    minDist = Math.Min(minDist, d);
                if (stage.NavigationCreated
                    && stage.Navigation.Snapshots.TryGetValue(1, out var snap)
                    && snap.InterceptCross.X > (float)human.Position.X + 100)
                    sawInterceptAhead = true;
            }

            if (stage.NavigationCreated && stage.Navigation.Snapshots.TryGetValue(1, out var fsnap))
                lastSnap = $"{fsnap.Status} {fsnap.Target} cross {fsnap.InterceptCross.X:0},{fsnap.InterceptCross.Z:0}";
            Assert.IsTrue(
                sawInterceptAhead,
                $"bot never predicted an intercept ahead of the moving opponent; lastSnap {lastSnap} botPos {bot.Position.X:0},{bot.Position.Z:0}"
            );
            Assert.IsTrue(
                minDist < startDist * 0.6,
                $"bot did not close on opponent: start {startDist:0} min {minDist:0} botPos {bot.Position.X:0},{bot.Position.Z:0} humanPos {human.Position.X:0},{human.Position.Z:0}"
            );
        }
        finally
        {
            BackendGameSparker.dynamic_models.Remove(carName);

            try
            {
                gamemode?.End();
            }
            finally
            {
                plugin.Unload();
            }
        }
    }

    private static double Dist2D(f64Vector3 a, f64Vector3 b)
    {
        var dx = (double)(a.X - b.X);
        var dz = (double)(a.Z - b.Z);

        return Math.Sqrt(dx * dx + dz * dz);
    }

    [TestMethod]
    [DoNotParallelize]
    public void Navigation1_Cache_RoundTripsThroughPackageStage()
    {
        var stage = LoaderStageWithDeck();
        var nav = stage.Navigation;
        nav.GetSupports(0, 0);
        nav.GetSupports(0, 100);
        var builtBefore = nav.CellsBuilt;
        Assert.IsTrue(builtBefore >= 2, "supports were not built");
        nav.Prepare();
        while (!nav.PreparationComplete)
            nav.AdvanceWork(8192);
        stage.StageLoader.NavigationCache = nav.ExportCache();
        Assert.IsNotNull(stage.StageLoader.NavigationCache);
        var bytes = NFMWorldLibrary.Content.StockCatalog.PackageStage(
            "navcache-test",
            stage.StageLoader,
            includeNavigationCache: true
        );
        var asset = NFMWorldLibrary.Radpack.RadpackSerializer.Deserialize(bytes, int.MaxValue, int.MaxValue);
        var loaded = ((NFMWorldLibrary.Radpack.RadpackStage)asset).Stage;
        Assert.IsNotNull(loaded.NavigationCache, "packaged stage did not carry a navigation cache");
        var stage2 = new BackendStage("navcache-test2", loaded);
        Assert.IsTrue(stage2.Navigation.CellsBuilt >= 2, "imported cache did not restore cells");
        Assert.IsTrue(stage2.Navigation.HasCell(0, 0), "imported cache missing probed cell");
    }

    [TestMethod]
    [DoNotParallelize]
    public void Navigation_Rejoin_AimsPastNearbyNodesTowardGate()
    {
        CarPhysicsRampTests.Init(null!);
        var stage = new BackendStage(
            "rejoin",
            StageLoader.FromLines(
                "rejoin",
                [
                    "set(nfmm/road,0,0,0)p", "set(nfmm/road,0,5600,0)p", "set(nfmm/road,0,11200,0)p",
                    "chk(42,0,13600,0)", "chk(42,0,19000,0)",
                    "maxl(3,-10000,0)", "maxr(3,10000,0)", "maxb(3,-10000,0)", "maxt(3,22000,0)"
                ]
            )
        );
        stage.Navigation.WarmUpBlocking();
        var checkedJoin = false;
        RunCourse(
            () => stage,
            $"sandbox-test/rejoin-{Guid.NewGuid():N}",
            1,
            100,
            true,
            onTick: (tick, game) =>
            {
                if (tick == 30)
                    game.Players[1].Car!.Position = new f64Vector3(2500, 219, 7000);

                if (tick != 32)
                    return;
                var route = stage.Navigation.Snapshots[1].Route;
                Assert.IsTrue(route.Length >= 2 && route[1].Z > 12500, string.Join(", ", route));
                checkedJoin = true;
            }
        );
        Assert.IsTrue(checkedJoin);
    }

    [TestMethod, DoNotParallelize]
    [DataRow("bumproad", 0, "")]
    [DataRow("bumproad", 0, "p")]
    [DataRow("bsideoff", 1190, "")]
    public void Navigation_GateRoute_PrefersSmoothLane(string piece, int offset, string marker)
    {
        CarPhysicsRampTests.Init(null!);
        var stage = new BackendStage(
            "bumps",
            StageLoader.FromLines(
                "bumps",
                [
                    "chk(42,0,-4500,0)",
                    $"set(nfmm/{piece},{offset},0,0){marker}",
                    "chk(42,0,4500,0)",
                    "maxl(3,-10000,0)", "maxr(3,10000,0)", "maxb(3,-10000,0)", "maxt(3,10000,0)"
                ]
            )
        );
        var nav = stage.Navigation;
        nav.WarmUpBlocking();
        Assert.IsTrue(nav.ProbeSupportsAt(0, 0).Any(s => s.Bumpy && !s.Blocked));
        var cache = nav.ExportCache();
        Assert.IsNotNull(cache);
        stage.StageLoader.NavigationCache = TightPackSerializer.Deserialize<NavCacheData>(TightPackSerializer.Serialize(cache));
        var imported = new StageNavigation(stage);
        Assert.IsTrue(imported.TryGetCachedSupports(0, 0)?.Any(s => s.Bumpy && !s.Blocked) == true);
        var route = imported.GateRoutes![1];
        Assert.IsTrue(route.Count >= 2);

        for (var i = 1; i < route.Count; i++)
        {
            var a = route[i - 1];
            var b = route[i];

            if (a.Z > 0 || b.Z <= 0)
                continue;
            var x = a.X - a.Z * (b.X - a.X) / (b.Z - a.Z);
            Assert.IsTrue(nav.ProbeSupportsAt(x, 0).Any(s => !s.Bumpy && !s.Blocked), $"Crossed bump at {x}");

            return;
        }

        Assert.Fail("Route did not cross the piece.");
    }

    [TestMethod, DoNotParallelize]
    public void Navigation_Airchecks_PrepareBeforeCountdownAndReusePowerBands()
    {
        TheVFS.VFS.MountDirectory(AppContext.BaseDirectory);
        CarPhysicsRampTests.Init(null!);
        const string id = "mp/evil_clown";
        var loader = StageLoader.FromLines(id, TheVFS.VFS.ReadAllText($"data/stages/{id}.txt").Split('\n'));
        var rad = RadParser.ParseRad(TheVFS.VFS.ReadAllText("data/models/nfmm/cars/radicalone.rad"), "nfmm/radicalone");
        var car = new BackendCar(rad, 0, 0, 0, false);
        var storage = new NFMWorld.PhysicsFS.VirtualFS();
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        storage.MountWriteDestination(root);

        try
        {
            // Not the shipped path, whose baked results would leave nothing to simulate.
            var stage = new BackendStage("uncached", loader);
            AircheckBank.Prepare(stage, [car, car], storage);
            var results = stage.Navigation.AirCache;
            Assert.IsTrue(results.Values.Any(r => r.Success && r.Hi >= r.Lo && r.Lo > 0));
            Assert.IsTrue(results.Values.Any(r => !r.Success));
            Assert.AreEqual(0, results.Count % 8);
            var path = storage.EnumerateFiles("cache/airchecks").Single();
            Assert.IsTrue(
                Path.GetFileName(path).StartsWith($"{StockNavigation.Version}-"),
                $"Unexpected aircheck cache name: {path}"
            );
            var bank = TightPackSerializer.Deserialize<AircheckBank>(storage.ReadAllBytes(path))!;
            var cache = stage.Navigation.ExportCache()!;
            cache.Airchecks = [bank];
            loader.NavigationCache = TightPackSerializer.Deserialize<NavCacheData>(TightPackSerializer.Serialize(cache));
            var imported = new BackendStage("uncached", loader);
            AircheckBank.Prepare(imported, [car], new NFMWorld.PhysicsFS.VirtualFS());
            var baked = imported.Navigation.BakedAirchecks!.Single();

            foreach (var (key, result) in results)
            {
                var loaded = imported.Navigation.AirCache[key];
                Assert.AreSame(baked.Results[key.ToString()], loaded);
                Assert.AreEqual(result.Success, loaded.Success);
                Assert.AreEqual(result.Lo, loaded.Lo);
                Assert.AreEqual(result.Hi, loaded.Hi);
                CollectionAssert.AreEqual(result.Path, loaded.Path);
                CollectionAssert.AreEqual(result.Arc, loaded.Arc);
            }

            loader.NavigationCache = null;
            var fresh = new BackendStage("uncached", loader);
            AircheckBank.Prepare(fresh, [car], storage);
            CollectionAssert.AreEquivalent(results.Keys.ToArray(), fresh.Navigation.AirCache.Keys.ToArray());
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [TestMethod, DoNotParallelize]
    public void Navigation1_Cache_CarriesGateRoutesAndRejectsMovedNodes()
    {
        TheVFS.VFS.MountDirectory(AppContext.BaseDirectory);
        CarPhysicsRampTests.Init(null!);
        const string id = "nfm2/10_ghosts";
        StageLoader Load2() => StageLoader.FromLines(id, TheVFS.VFS.ReadAllText($"data/stages/{id}.txt").Split('\n'));

        var bytes = NFMWorldLibrary.Content.StockCatalog.PackageStage(id, Load2(), includeNavigationCache: true);
        var loaded = ((NFMWorldLibrary.Radpack.RadpackStage)NFMWorldLibrary.Radpack.RadpackSerializer.Deserialize(
            bytes,
            int.MaxValue,
            int.MaxValue
        )).Stage;
        var cache = loaded.NavigationCache;
        Assert.IsNotNull(cache);
        Assert.AreEqual(4, cache.GateRoutes.Count, "every gate's route is packaged");

        // Another path, so the shipped cache of this stage is not picked up.
        var fresh = new BackendStage("uncached", Load2()).Navigation;
        fresh.WarmUpBlocking();
        Assert.IsTrue(fresh.CellsBuilt > 0);
        var imported = new BackendStage("uncached", loaded).Navigation;
        Assert.IsNotNull(imported.GateRoutes, "routes come from the cache, before any warm-up");
        for (var g = 0; g < 4; g++)
            CollectionAssert.AreEqual(fresh.GateRoutes![g], imported.GateRoutes[g], $"gate {g} route differs from a fresh build");

        var moved = Load2();
        moved.NavigationCache = cache;
        var stage = new BackendStage("uncached", moved);
        var node = stage.Nodes[5];
        node.Position = node.Position with { X = node.Position.X + 400 };
        Assert.IsNull(
            new StageNavigation(stage).GateRoutes,
            "a moved node must not import stale routes"
        );
    }

    // The version is bumped by hand; this is what notices a forgotten bump.
    [TestMethod, DoNotParallelize]
    [DataRow("nfm2/10_ghosts")]
    [DataRow("mp/space_walk")]
    [DataRow("mp/evil_clown")]
    public void StockNavigation_ShippedCache_IsWhatTheCurrentCodeBuilds(string id)
    {
        TheVFS.VFS.MountDirectory(AppContext.BaseDirectory);
        CarPhysicsRampTests.Init(null!);
        const string bump =
            "Navigation results changed: bump NavigationVersion.CURRENT_VERSION (or the replay physics version) and build the game.";
        var text = TheVFS.VFS.ReadAllText($"data/stages/{id}.txt");
        var shipped = StockNavigation.Read(
            TheVFS.VFS.ReadAllBytes($"data/navcache/{id}{StockNavigation.Extension}"),
            StockNavigation.HashText(text)
        );
        Assert.IsNotNull(shipped, "The shipped cache is for another version or stage text: build the game to rebake it.");

        var stage = new BackendStage("uncached", StageLoader.FromLines(id, text.Split('\n')));
        stage.Navigation.WarmUpBlocking();
        var fresh = stage.Navigation.ExportCache()!;

        static string Pack(NavCacheData data)
            => Convert.ToBase64String(
                TightPackSerializer.Serialize(
                    new NavCacheData
                    {
                        Key = data.Key, GateRoutes = data.GateRoutes, Launches = data.Launches,
                        Cells = [.. data.Cells.OrderBy(c => c.Cz).ThenBy(c => c.Cx)]
                    }
                )
            );

        Assert.IsTrue(Pack(fresh) == Pack(shipped), bump);

        var rad = RadParser.ParseRad(TheVFS.VFS.ReadAllText("data/models/nfmm/cars/radicalone.rad"), "nfmm/radicalone");
        AircheckBank.Prepare(stage, [new BackendCar(rad, 0, 0, 0, false)], new NFMWorld.PhysicsFS.VirtualFS());
        var banks = shipped.Airchecks ?? [];

        foreach (var (key, result) in stage.Navigation.AirCache)
        {
            var baked = banks.Select(bank => bank.Results.GetValueOrDefault(key.ToString())).FirstOrDefault(r => r is not null);
            Assert.IsNotNull(baked, bump);
            Assert.AreEqual(
                (result.Success, result.Lo, result.Hi, result.Altitude),
                (baked.Success, baked.Lo, baked.Hi, baked.Altitude),
                bump
            );
        }
    }

    [TestMethod, DoNotParallelize]
    public void StockNavigation_BakedFileMatchesFreshBuildAndRejectsOtherStageText()
    {
        TheVFS.VFS.MountDirectory(AppContext.BaseDirectory);
        CarPhysicsRampTests.Init(null!);
        const string id = "nfm2/10_ghosts";
        var text = TheVFS.VFS.ReadAllText($"data/stages/{id}.txt").Replace("\r", "");
        var root = Directory.CreateTempSubdirectory("nfmw-nav").FullName;
        var parts = Path.Combine(root, "data", "models", "nfmm", "stage");

        foreach (var kind in new[] { "cars", "stage" })
        {
            var target = Directory.CreateDirectory(Path.Combine(root, "data", "models", "nfmm", kind)).FullName;
            foreach (var model in Directory.GetFiles(
                Path.Combine(AppContext.BaseDirectory, "data", "models", "nfmm", kind),
                "*.rad"
            ))
                File.Copy(model, Path.Combine(target, Path.GetFileName(model)));
        }

        var file = StockNavigation.BakeStock("uncached", text, root);

        var fresh = new BackendStage("uncached", StageLoader.FromLines(id, text.Split('\n'))).Navigation;
        fresh.WarmUpBlocking();
        var expected = fresh.ExportCache()!;
        var baked = StockNavigation.Read(file, StockNavigation.HashText(text.Replace("\n", "\r\n")));
        Assert.IsNotNull(baked, "line endings must not invalidate a cache");
        Assert.AreEqual(expected.Key, baked.Key);
        static string[] Cells(NavCacheData data)
            => [.. data.Cells.OrderBy(c => c.Cz).ThenBy(c => c.Cx).Select(c => Convert.ToBase64String(TightPackSerializer.Serialize(c)))];

        CollectionAssert.AreEqual(Cells(expected), Cells(baked));
        static byte[] Routes(NavCacheData data)
            => TightPackSerializer.Serialize(new NavCacheData { Launches = data.Launches, GateRoutes = data.GateRoutes });

        CollectionAssert.AreEqual(Routes(expected), Routes(baked));

        bool IsCurrent(string stage) => StockNavigation.IsStockCurrent(file, StockNavigation.HashText(stage), root);

        try
        {
            Assert.IsTrue(IsCurrent(text));
            Assert.IsFalse(IsCurrent(text + "\n"));
            File.WriteAllText(Path.Combine(parts, "brandnew.rad"), "new");
            File.AppendAllText(Path.Combine(parts, "sumotile.rad"), "\n// changed");
            Assert.IsTrue(IsCurrent(text), "parts the stage does not use");

            var wall = Path.Combine(parts, "thewall.rad");
            var original = File.ReadAllText(wall);
            File.AppendAllText(wall, "\n// changed");
            Assert.IsTrue(IsCurrent(text), "cosmetic changes to a part it uses");
            File.AppendAllText(wall, "\nmaxmag(12345)");
            Assert.IsFalse(IsCurrent(text), "gameplay changes to a part it uses");
            File.Delete(wall);
            Assert.IsFalse(IsCurrent(text), "a part it uses is gone");
            File.WriteAllText(wall, original);
            Assert.IsTrue(IsCurrent(text));

            var car = Path.Combine(root, "data", "models", "nfmm", "cars", "king.rad");
            var carText = File.ReadAllText(car);
            File.AppendAllText(car, "\n// changed\nskin(Example,skins/example.rad)");
            Assert.IsTrue(IsCurrent(text), "cosmetic changes to a car");
            File.WriteAllText(car, carText.Replace("grip(25.0)", "grip(26.0)"));
            Assert.IsFalse(IsCurrent(text), "gameplay changes to a car");
        }
        finally
        {
            Directory.Delete(root, true);
        }

        Assert.IsNull(
            StockNavigation.Read(file, StockNavigation.HashText(text + "\n")),
            "an edited stage must not use the old cache"
        );
        file["NFMWNAV1 ".Length] = (byte)'0';
        Assert.IsNull(
            StockNavigation.Read(file, StockNavigation.HashText(text)),
            "a cache of another version must not be used"
        );
    }

    [TestMethod]
    [DoNotParallelize]
    public void Navigation7_SlowCar_OptsIntoWastingInBothConstraint()
    {
        TheVFS.VFS.MountDirectory(AppContext.BaseDirectory);
        var plugin = NFMWorldLibrary.Gamemodes.DotNet.GamemodePlugin.Load("nfmm/pvp", "data/gamemodes/nfmm/pvp/gamemode.dll");
        Assert.IsNotNull(plugin);
        BaseClientGamemode? gamemode = null;
        var fastName = $"sandbox-test/nav7fast-{Guid.NewGuid():N}";
        var slowName = $"sandbox-test/nav7slow-{Guid.NewGuid():N}";

        try
        {
            var fast = new Rad3d([], CarStats.Default, new Rad3dWheelDef[4], null, [], [], false, [], fastName);
            var slowStats = CarStats.Default with { Swits = new Int3(20, 60, 90) };
            var slow = new Rad3d([], slowStats, new Rad3dWheelDef[4], null, [], [], false, [], slowName);
            BackendGameSparker.dynamic_models.Add(fastName, (0, fast));
            BackendGameSparker.dynamic_models.Add(slowName, (0, slow));
            var stage = new InlineHoopStage();
            gamemode = plugin.CreateClient(
                new ClientGamemodeParameters
                {
                    Players =
                    [
                        new ClientSidePlayerInfo
                        {
                            PlayerName = "FastHuman", CarName = fastName, Color = default, IsBot = false, IsClientPlayer = true
                        },
                        new ClientSidePlayerInfo
                        {
                            PlayerName = "SlowBot", CarName = slowName, Color = default, IsBot = true, IsClientPlayer = false
                        }
                    ]
                },
                new StubContext(initialStage: stage),
                new Dictionary<string, object> { ["constraint"] = "both" }
            );
            gamemode.Begin();
            var goType = plugin.Assembly.GetExportedTypes().Single(t => t.Name == "CountdownGoEvent");
            gamemode.OnServerEvent(TightPackSerializer.SerializeUntyped(goType.BaseType!, Activator.CreateInstance(goType)));
            var sawIntercept = false;
            var lastSnap = "none";

            for (var tick = 0; tick < 900 && !sawIntercept; tick++)
            {
                gamemode.GameTick();
                FrameTrace.ClearMessages();
                if (stage.NavigationCreated
                    && stage.Navigation.Snapshots.TryGetValue(1, out var snap)
                    && snap.Target.StartsWith("intercept"))
                    lastSnap = snap.Status + " " + snap.Target;
                sawIntercept = true;
            }

            Assert.IsTrue(
                sawIntercept,
                $"slow bot never opted into wasting interception; lastSnap {lastSnap} gmId {gamemode.GamemodeId}"
            );
        }
        finally
        {
            BackendGameSparker.dynamic_models.Remove(fastName);
            BackendGameSparker.dynamic_models.Remove(slowName);

            try
            {
                gamemode?.End();
            }
            finally
            {
                plugin.Unload();
            }
        }
    }

    // APPEND

    private static BackendStage MakeEvilClownStage()
    {
        var text = TheVFS.VFS.ReadAllText("data/stages/mp/evil_clown.txt");

        return new BackendStage("nav8-clown", StageLoader.FromLines("nav8-clown", text.Split('\n')));
    }

    private static void PlaceCar(BackendCar car, double x, double z, double yawDeg, int checkpoint)
    {
        car.PlaceAt(
            new StartTransform(
                new f64Vector3((int)x, 250, (int)z),
                new f64Euler(f64AngleSingle.FromDegrees((int)yawDeg), default, default)
            )
        );
        car.CurrentCheckpoint = (ushort)checkpoint;
        car.TotalCheckpoint = checkpoint;
    }

    [TestMethod]
    [DoNotParallelize]
    public void Navigation8_FarOffCorridor_ReachesNextGate()
    {
        CarPhysicsRampTests.Init(null!);
        var carRad = RadParser.ParseRad(TheVFS.VFS.ReadAllText("data/models/nfmm/cars/radicalone.rad"), "nfmm/radicalone");
        var carName = $"sandbox-test/nav8a-{Guid.NewGuid():N}";
        var traj = new List<string>();
        BackendStage? stageRef = null;
        var result = RunCourse(
            () => stageRef = MakeEvilClownStage(),
            carName,
            bots: 1,
            tickLimit: 30000,
            generated: true,
            carRad: carRad,
            onTick: (tick, gm) =>
            {
                if (gm.Players[1].Car is { } c2 && tick % 100 == 0)
                {
                    stageRef!.Navigation.Snapshots.TryGetValue(1, out var sn8);
                    traj
                .Add(
                    $"{tick}:{(double)c2.Position.X:0},{(double)c2.Position.Y:0},{(double)c2.Position.Z:0}@{c2.TotalCheckpoint} st={sn8?.Status} tg={sn8?.Target} rs={sn8?.RejectionReason}"
                );
                }

                if (tick != 0 || gm.Players[1].Car is not { } car)
                    return;
                PlaceCar(car, 2677, 57755, 90, 7);
            }
        );
        Assert.IsTrue(
            result.BotTotalCheckpoint >= 8,
            $"far-off-corridor bot never reached gate 7 traj [{string.Join(" ", traj)}]: {result.FailureHint}"
        );
    }

    [TestMethod]
    [DoNotParallelize]
    public void Navigation8_OutsideWalls_ReturnsInside()
    {
        CarPhysicsRampTests.Init(null!);
        var carRad = RadParser.ParseRad(TheVFS.VFS.ReadAllText("data/models/nfmm/cars/radicalone.rad"), "nfmm/radicalone");
        var carName = $"sandbox-test/nav8b-{Guid.NewGuid():N}";
        BackendStage? stageRef = null;
        var result = RunCourse(
            () =>
            {
                stageRef = MakeEvilClownStage();

                return stageRef;
            },
            carName,
            bots: 1,
            tickLimit: 10000,
            generated: true,
            carRad: carRad,
            onTick: (tick, gm) =>
            {
                if (tick != 0 || gm.Players[1].Car is not { } car)
                    return;
                PlaceCar(car, 4663, 66890, 0, 7);
            }
        );
        var maxZ = (double)stageRef!.Navigation.WallMaxZ;
        Assert.IsTrue(
            (double)result.BotFinalPos.Z < maxZ,
            $"outside-wall bot stayed outside (final z {(double)result.BotFinalPos.Z:0} wallMaxZ {maxZ:0}): {result.FailureHint}"
        );
    }

    [TestMethod]
    [DoNotParallelize]
    public void Navigation8_IsolatedStart_RecoversToFirstGate()
    {
        CarPhysicsRampTests.Init(null!);
        var carRad = RadParser.ParseRad(TheVFS.VFS.ReadAllText("data/models/nfmm/cars/radicalone.rad"), "nfmm/radicalone");
        var carName = $"sandbox-test/nav8c-{Guid.NewGuid():N}";
        var result = RunCourse(
            MakeEvilClownStage,
            carName,
            bots: 1,
            tickLimit: 100000,
            generated: true,
            carRad: carRad,
            onTick: (tick, gm) =>
            {
                if (tick != 0 || gm.Players[1].Car is not { } car)
                    return;
                PlaceCar(car, -9728, -3811, 0, 0);
            }
        );
        Assert.IsTrue(result.BotTotalCheckpoint >= 1, $"isolated-start bot never reached gate 0: {result.FailureHint}");
    }


    [TestMethod]
    [DoNotParallelize]
    public void Navigation8b_SouthLaneRamp35_ReachesGate7()
    {
        CarPhysicsRampTests.Init(null!);
        var carRad = RadParser.ParseRad(TheVFS.VFS.ReadAllText("data/models/nfmm/cars/radicalone.rad"), "nfmm/radicalone");
        var carName = $"sandbox-test/nav8b-{Guid.NewGuid():N}";
        var traj = new List<string>();
        BackendStage? stageRef = null;
        var result = RunCourse(
            () => stageRef = MakeEvilClownStage(),
            carName,
            bots: 1,
            tickLimit: 10000,
            generated: true,
            carRad: carRad,
            onTick: (tick, gm) =>
            {
                if (gm.Players[1].Car is { } c2 && tick % 100 == 0)
                {
                    stageRef!.Navigation.Snapshots.TryGetValue(1, out var sn);
                    traj
                .Add(
                    $"{tick}:{(double)c2.Position.X:0},{(double)c2.Position.Y:0},{(double)c2.Position.Z:0}@{c2.TotalCheckpoint} st={sn?.Status} tg={sn?.Target} rs={sn?.RejectionReason}"
                );
                }

                if (tick != 0 || gm.Players[1].Car is not { } car)
                    return;
                PlaceCar(car, -20300, -11200, 0, 7);

                for (var wi = 0; wi < 4; wi++)
                {
                    car.CarPhysics.Scx[wi] = 0;
                    car.CarPhysics.Scz[wi] = 300;
                    car.CarPhysics.Scy[wi] = 0;
                }
            }
        );
        Assert.IsTrue(
            result.BotTotalCheckpoint >= 8,
            $"south-lane bot never reached gate 7 traj [{string.Join(" ", traj)}]: {result.FailureHint}"
        );
    }

    [TestMethod]
    [DoNotParallelize]
    public void Navigation8c_SouthEastPocket_ReachesGate7()
    {
        CarPhysicsRampTests.Init(null!);
        var carRad = RadParser.ParseRad(TheVFS.VFS.ReadAllText("data/models/nfmm/cars/radicalone.rad"), "nfmm/radicalone");
        var carName = $"sandbox-test/nav8c-{Guid.NewGuid():N}";
        var traj = new List<string>();
        BackendStage? stageRef = null;
        var result = RunCourse(
            () => stageRef = MakeEvilClownStage(),
            carName,
            bots: 1,
            tickLimit: 20000,
            generated: true,
            carRad: carRad,
            onTick: (tick, gm) =>
            {
                if (gm.Players[1].Car is { } c2 && tick % 100 == 0)
                {
                    stageRef!.Navigation.Snapshots.TryGetValue(1, out var sn8C);
                    var nearRamp = (double)c2.Position.X >= -26000
                                   && -14000 >= (double)c2.Position.X
                                   && (double)c2.Position.Z
                                   >= -16000
                                   && 3000 >= (double)c2.Position.Z;
                    if (tick % 1000 == 0 || nearRamp)
                        traj
                .Add(
                    $"{tick}:{(double)c2.Position.X:0},{(double)c2.Position.Y:0},{(double)c2.Position.Z:0}@{c2.TotalCheckpoint} sp={(double)c2.CarPhysics.Speed:0} st={sn8C?.Status} tg={sn8C?.Target} lip={sn8C?.JumpLip} rs={sn8C?.RejectionReason}"
                );
                }

                if (tick != 0 || gm.Players[1].Car is not { } car)
                    return;
                PlaceCar(car, -9666, -15465, 270, 7);
            }
        );
        Assert.IsTrue(
            result.BotTotalCheckpoint >= 8,
            $"pocket bot never reached gate 7 traj [{string.Join(" ", traj)}]: {result.FailureHint}"
        );
    }

    [TestMethod]
    [DoNotParallelize]
    public void NavigationApproach_FirstAttempt()
    {
        CarPhysicsRampTests.Init(null!);
        var carRad = RadParser.ParseRad(TheVFS.VFS.ReadAllText("data/models/nfmm/cars/radicalone.rad"), "nfmm/radicalone");
        var carName = $"sandbox-test/navapproach-{Guid.NewGuid():N}";
        BackendStage? stageRef = null;
        var events = new List<string>();
        var controls = new List<int>();
        var committed = false;
        var expectedOwner = -1;
        var launchOwner = -1;
        var lipX = 0.0;
        var lipZ = 0.0;
        var dirX = 0.0;
        var dirZ = 1.0;
        var prevTotal = 7;
        var prevX = 0.0;
        var prevZ = 0.0;
        var havePrev = false;
        var wasGrounded = true;
        var settledTicks = 0;
        var settledOk = false;
        var gateChanged = false;
        var rampTicks = 0;
        var brakingTicks = 0;
        var stoppedTicks = 0;
        var longestStop = 0;
        var moving = false;
        var result = RunCourse(
            () => stageRef = MakeEvilClownStage(),
            carName,
            bots: 1,
            tickLimit: 4000,
            generated: true,
            carRad: carRad,
            onTick: (tick, gm) =>
            {
                if (gm.Players[1].Car is not { } car)
                    return;

                if (tick == 0)
                {
                    PlaceCar(car, -9666, -15465, 270, 7);
                    prevTotal = car.TotalCheckpoint;
                    prevX = (double)car.Position.X;
                    prevZ = (double)car.Position.Z;
                    havePrev = true;

                    return;
                }

                var ctl = car.Control;
                controls.Add(
                    (ctl.Up ? 1 : 0) | (ctl.Down ? 2 : 0) | (ctl.Left ? 4 : 0) | (ctl.Right ? 8 : 0) | (ctl.Handb ? 16 : 0)
                );
                if (controls.Count > 63)
                    controls.RemoveAt(0);
                stageRef!.Navigation.Snapshots.TryGetValue(1, out var snap);
                var lip = snap?.JumpLip ?? default;
                var ring = snap?.LandingRing ?? default;
                var hasLip = lip.X != 0f || lip.Z != 0f;
                double proj = 0;

                if (havePrev)
                {
                    var mvx = (double)car.Position.X - prevX;
                    var mvz = (double)car.Position.Z - prevZ;
                    var ml = Math.Sqrt(mvx * mvx + mvz * mvz);
                    if (ml > 0.001)
                        proj = (mvx * dirX + mvz * dirZ) / ml * (double)car.CarPhysics.Speed;
                }

                var pos =
                    $"pos={(double)car.Position.X:0},{(double)car.Position.Y:0},{(double)car.Position.Z:0} speed={(double)car.CarPhysics.Speed:0} proj={proj:0} power={(int)(double)car.CarPhysics.Power} status={snap?.Status} searches={snap?.SearchStarts}";

                if (hasLip && !committed)
                {
                    committed = true;
                    launchOwner = snap?.LaunchOwner ?? -1;
                    expectedOwner = snap?.ExpectedLandingOwner ?? -1;
                    lipX = lip.X;
                    lipZ = lip.Z;
                    var ddx = (double)ring.X - lipX;
                    var ddz = (double)ring.Z - lipZ;
                    var dl = Math.Sqrt(ddx * ddx + ddz * ddz);

                    if (dl > 0.001)
                    {
                        dirX = ddx / dl;
                        dirZ = ddz / dl;
                    }

                    events
                .Add(
                    $"t{tick} commit lip=({lip.X:0},{lip.Y:0},{lip.Z:0}) launchOwner={launchOwner} expected={expectedOwner} {pos}"
                );
                }

                if (hasLip && committed && snap!.ExpectedLandingOwner >= 0)
                    expectedOwner = snap.ExpectedLandingOwner;
                var groundedNow = car.CarPhysics.Mtouch || car.CarPhysics.Wtouch || car.CarPhysics.OnGroundPlane;

                if (!gateChanged)
                {
                    moving |= car.CarPhysics.Speed > 50;
                    stoppedTicks = moving && fix64.Abs(car.CarPhysics.Speed) < 5 ? stoppedTicks + 1 : 0;
                    longestStop = Math.Max(longestStop, stoppedTicks);

                    if (hasLip
                        && snap!.Status == NavigationStatus.ApproachingJump
                        && stageRef.Navigation.TryGetSupportNear(
                            car.Position.X,
                            car.Position.Z,
                            car.Position.Y + car.GroundAt,
                            out var surface
                        )
                        && surface.OwnerIndex == snap.LaunchOwner)
                    {
                        rampTicks++;
                        if (ctl.Down || ctl.Handb)
                            brakingTicks++;
                    }

                    if (committed && wasGrounded && !groundedNow)
                        events.Add($"t{tick} takeoff {pos}");
                }

                if (committed && groundedNow && expectedOwner >= 0)
                {
                    var sy = car.Position.Y + car.GroundAt;
                    var owner = stageRef!.Navigation.TryGetSupportNear(car.Position.X, car.Position.Z, sy, out var sup) ? sup
                        .OwnerIndex : -99;
                    if (owner == expectedOwner)
                        settledTicks++;
                    else
                        settledTicks = 0;

                    if (settledTicks >= 12 && !settledOk)
                    {
                        settledOk = true;
                        events.Add($"t{tick} settled-on-expected owner={owner} {pos}");
                    }
                }
                else
                    settledTicks = 0;

                wasGrounded = groundedNow;

                if (car.TotalCheckpoint != prevTotal)
                {
                    gateChanged = true;
                    events.Add($"t{tick} gate {prevTotal}->{car.TotalCheckpoint} {pos}");
                    prevTotal = car.TotalCheckpoint;
                }

                prevX = (double)car.Position.X;
                prevZ = (double)car.Position.Z;
                havePrev = true;
            }
        );
        var run = $"ramp ticks={rampTicks}, braking={brakingTicks}, longest stop={longestStop}; {string.Join(" | ", events)}";
        Console.WriteLine(run);
        Assert.IsTrue(rampTicks > 0 && brakingTicks == 0, run);
        Assert.IsTrue(longestStop < 63, run);
        Assert.IsTrue(
            gateChanged,
            $"missed aircheck; events [{string.Join(" | ", events)}] last63 [{string.Join(",", controls)}] hint {result.FailureHint}"
        );
    }

    [TestMethod]
    [DoNotParallelize]
    public void NavigationApproach_WallCorner()
    {
        CarPhysicsRampTests.Init(null!);
        var carRad = RadParser.ParseRad(TheVFS.VFS.ReadAllText("data/models/nfmm/cars/radicalone.rad"), "nfmm/radicalone");
        var carName = $"sandbox-test/navcorner-{Guid.NewGuid():N}";
        var traj = new List<string>();
        BackendStage? stageRef = null;
        var result = RunCourse(
            () => stageRef = MakeEvilClownStage(),
            carName,
            bots: 1,
            tickLimit: 6000,
            generated: true,
            carRad: carRad,
            onTick: (tick, gm) =>
            {
                if (gm.Players[1].Car is { } c2 && tick % 500 == 0)
                {
                    stageRef!.Navigation.Snapshots.TryGetValue(1, out var snc);
                    traj
                .Add(
                    $"{tick}:{(double)c2.Position.X:0},{(double)c2.Position.Z:0} sp={(double)c2.CarPhysics.Speed:0} st={snc?.Status} tg={snc?.Target} rs={snc?.RejectionReason} searches={snc?.SearchStarts} route={snc?.Route.Length}"
                );
                }

                if (tick != 0 || gm.Players[1].Car is not { } car)
                    return;
                PlaceCar(car, 4230, -15451, 180, 5);
            }
        );
        var moved = Math.Sqrt(
            Math.Pow((double)result.BotFinalPos.X - 4230, 2) + Math.Pow((double)result.BotFinalPos.Z + 15451, 2)
        );
        Assert.IsTrue(
            moved > 4000 || result.BotTotalCheckpoint > 5,
            $"corner bot neither escaped nor progressed (moved {moved:0} total {result.BotTotalCheckpoint}) traj [{string.Join(" ", traj)}]: {result.FailureHint}"
        );
    }

    [TestMethod]
    [DoNotParallelize]
    public void NavigationApproach_WallCornerImpact()
    {
        CarPhysicsRampTests.Init(null!);
        var carRad = RadParser.ParseRad(TheVFS.VFS.ReadAllText("data/models/nfmm/cars/radicalone.rad"), "nfmm/radicalone");
        var carName = $"sandbox-test/navcorner2-{Guid.NewGuid():N}";
        var traj = new List<string>();
        BackendStage? stageRef = null;
        var result = RunCourse(
            () => stageRef = MakeEvilClownStage(),
            carName,
            bots: 1,
            tickLimit: 6000,
            generated: true,
            carRad: carRad,
            onTick: (tick, gm) =>
            {
                if (gm.Players[1].Car is { } c2 && tick % 500 == 0)
                {
                    stageRef!.Navigation.Snapshots.TryGetValue(1, out var snc);
                    traj
                .Add(
                    $"{tick}:{(double)c2.Position.X:0},{(double)c2.Position.Z:0} sp={(double)c2.CarPhysics.Speed:0} pw={(int)(double)c2.CarPhysics.Power} st={snc?.Status} tg={snc?.Target} rs={snc?.RejectionReason} searches={snc?.SearchStarts} route={snc?.Route.Length}"
                );
                }

                if (tick != 0 || gm.Players[1].Car is not { } car)
                    return;
                PlaceCar(car, 4230, -15451, 225, 5);
                car.CarPhysics.Power = 12;

                for (var wi = 0; wi < 4; wi++)
                {
                    car.CarPhysics.Scx[wi] = -140;
                    car.CarPhysics.Scz[wi] = -140;
                    car.CarPhysics.Scy[wi] = 0;
                }
            }
        );
        var moved = Math.Sqrt(
            Math.Pow((double)result.BotFinalPos.X - 4230, 2) + Math.Pow((double)result.BotFinalPos.Z + 15451, 2)
        );
        Assert.IsTrue(
            moved > 4000 || result.BotTotalCheckpoint > 5,
            $"impact corner bot neither escaped nor progressed (moved {moved:0} total {result.BotTotalCheckpoint}) traj [{string.Join(" ", traj)}]: {result.FailureHint}"
        );
    }

    [TestMethod]
    [DoNotParallelize]
    public void NavigationController_RouteWedge()
    {
        CarPhysicsRampTests.Init(null!);
        var carRad = RadParser.ParseRad(TheVFS.VFS.ReadAllText("data/models/nfmm/cars/radicalone.rad"), "nfmm/radicalone");
        var carName = $"sandbox-test/navwedge-{Guid.NewGuid():N}";
        var traj = new List<string>();
        BackendStage? stageRef = null;
        var result = RunCourse(
            () => stageRef = MakeEvilClownStage(),
            carName,
            bots: 1,
            tickLimit: 8000,
            generated: true,
            carRad: carRad,
            onTick: (tick, gm) =>
            {
                if (gm.Players[1].Car is { } c2 && tick % 500 == 0)
                {
                    stageRef!.Navigation.Snapshots.TryGetValue(1, out var snw);
                    traj
                .Add(
                    $"{tick}:{(double)c2.Position.X:0},{(double)c2.Position.Z:0} sp={(double)c2.CarPhysics.Speed:0} pw={(int)(double)c2.CarPhysics.Power} st={snw?.Status} tg={snw?.Target} rs={snw?.RejectionReason} searches={snw?.SearchStarts} route={snw?.Route.Length}"
                );
                }

                if (tick != 0 || gm.Players[1].Car is not { } car)
                    return;
                PlaceCar(car, -43300, 65671, 0, 2);
                car.CarPhysics.Power = 12;

                for (var wi = 0; wi < 4; wi++)
                {
                    car.CarPhysics.Scx[wi] = 0;
                    car.CarPhysics.Scz[wi] = 200;
                    car.CarPhysics.Scy[wi] = 0;
                }
            }
        );
        var moved = Math.Sqrt(
            Math.Pow((double)result.BotFinalPos.X + 43300, 2) + Math.Pow((double)result.BotFinalPos.Z - 65671, 2)
        );
        Assert.IsTrue(
            moved > 4000 || result.BotTotalCheckpoint > 2,
            $"route-wedged bot neither escaped nor progressed (moved {moved:0} total {result.BotTotalCheckpoint}) traj [{string.Join(" ", traj)}]: {result.FailureHint}"
        );
    }

    [TestMethod]
    [DoNotParallelize]
    public void Navigation9_GateFromNorthWallOvershoot()
    {
        CarPhysicsRampTests.Init(null!);
        var carRad = RadParser.ParseRad(TheVFS.VFS.ReadAllText("data/models/nfmm/cars/radicalone.rad"), "nfmm/radicalone");
        var carName = $"sandbox-test/nav9-{Guid.NewGuid():N}";
        var result = RunCourse(
            MakeEvilClownStage,
            carName,
            bots: 1,
            tickLimit: 100000,
            generated: true,
            carRad: carRad,
            onTick: (tick, gm) =>
            {
                if (tick != 0 || gm.Players[1].Car is not { } car)
                    return;
                PlaceCar(car, -43372, 65673, 45, 6);

                for (var wi = 0; wi < 4; wi++)
                {
                    car.CarPhysics.Scx[wi] = 25;
                    car.CarPhysics.Scz[wi] = 25;
                    car.CarPhysics.Scy[wi] = 0;
                }
            }
        );
        Assert.IsTrue(result.BotTotalCheckpoint >= 7, $"north-wall bot never reached gate 6: {result.FailureHint}");
    }
}
