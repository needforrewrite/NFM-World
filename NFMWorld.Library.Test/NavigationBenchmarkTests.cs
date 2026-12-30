using Microsoft.VisualStudio.TestTools.UnitTesting;
using NFMWorldLibrary;
using NFMWorldLibrary.Backend;
using NFMWorldLibrary.Backend.Gamemodes;
using NFMWorldLibrary.Gamemodes;
using NFMWorldLibrary.Helpers;
using NFMWorldLibrary.Rad;
using TightPack;

namespace NFMWorld.Library.Test;

[TestClass]
public class NavigationBenchmarkTests
{
    private static readonly string[] DefaultStages =
    [
        "nfm1/1_introductory", "nfm1/2_contrary", "nfm1/4_grapefruit", "nfm1/8_radical",
        "nfm2/1_introductory", "nfm2/2_letthedream", "nfm2/3_arrested", "nfm2/6_stretch",
        "nfm2/10_ghosts", "nfm2/14_gunrun", "nfm2/16_4dv", "mp/evil_clown", "mp/fair_ground"
    ];

    private static readonly string[] RacingCars = ["radicalone"];
    private static readonly string[] WastingCars = ["radicalone", "king", "masheen"];
    private static readonly string[] FullLineup =
        ["koolkat", "radicalone", "2000tornados", "audir8", "formula7", "king", "leadoxide"];

    /// <summary>
    /// Every gate of the benchmark stages gets a precomputed route at load. A segment may stay a straight line only
    /// at a jump: next to a ramp node, or where the line itself cannot be driven on the ground (checked cell by cell
    /// here, independently of the route search).
    /// </summary>
    [TestMethod, DoNotParallelize]
    public void GateRoutes_CoverEveryGate_StraightOnlyAcrossJumps()
    {
        TheVFS.VFS.MountDirectory(AppContext.BaseDirectory);
        CarPhysicsRampTests.Init(null!);
        var failures = new List<string>();

        foreach (var id in DefaultStages)
        {
            var loader = StageLoader.FromLines(id, TheVFS.VFS.ReadAllText($"data/stages/{id}.txt").Split('\n'));
            var nav = new BackendStage(id, loader).Navigation;
            var watch = System.Diagnostics.Stopwatch.StartNew();
            nav.WarmUpBlocking();
            Console.WriteLine($"{id} warm-up {watch.ElapsedMilliseconds} ms");
            var routes = nav.GateRoutes!;
            var gaps = nav.GateRouteGaps!;

            for (var g = 0; g < routes.Length; g++)
            {
                Console
                    .WriteLine(
                        $"{id} gate{g} points={routes[g].Count} straight=[{string.Join(", ", gaps[g].Select(x => $"{x.From}->{x.To} {x.Length:0}"))}]"
                    );
                if (routes[g].Count < 2)
                    failures.Add($"{id} gate{g}: no route");
                foreach (var gap in gaps[g])
                    if (!IsJump(gap.From) && !IsJump(gap.To) && GroundDrivable(nav, gap))
                        failures
                            .Add(
                                $"{id} gate{g}: straight {gap.From}->{gap.To} segment of {gap.Length:0} is drivable on the ground"
                            );
            }
        }

        Assert.AreEqual(0, failures.Count, string.Join("\n", failures));

        static bool IsJump(AiNodeKind kind) => kind is AiNodeKind.Ramp or AiNodeKind.Halfpipe or AiNodeKind.FixRamp;
    }

    // Walks the straight line cell by cell: each step may climb or descend 300, or drop off an edge (Y grows downward).
    private static bool GroundDrivable(
        NFMWorldLibrary.Navigation.StageNavigation nav,
        NFMWorldLibrary.Navigation.StageNavigation.GateRouteGap gap
    )
    {
        double ax = (double)gap.Ax, az = (double)gap.Az, bx = (double)gap.Bx, bz = (double)gap.Bz;
        var steps = (int)Math.Ceiling(gap.Length / 50);
        var cells = new List<(int X, int Z)>();

        for (var s = 0; s <= steps; s++)
        {
            var t = (double)s / steps;
            var cell = ((int)Math.Floor((ax + (bx - ax) * t) / 100), (int)Math.Floor((az + (bz - az) * t) / 100));
            if (cells.Count == 0 || cells[^1] != cell)
                cells.Add(cell);
        }

        foreach (var first in nav.GetSupports(cells[0].X, cells[0].Z))
        {
            if (first.Blocked)
                continue;
            var y = (double)first.Y;
            var reached = true;

            for (var i = 1; i < cells.Count && reached; i++)
            {
                reached = false;
                var best = double.MaxValue;

                foreach (var s in nav.GetSupports(cells[i].X, cells[i].Z))
                {
                    var dy = (double)s.Y - y;

                    if (s.Blocked || dy < -300 || dy > 3000 || Math.Abs(dy) >= Math.Abs(best))
                        continue;
                    best = dy;
                    reached = true;
                }

                y += reached ? best : 0;
            }

            if (reached)
                return true;
        }

        return false;
    }

    [TestMethod, DoNotParallelize, TestCategory("Benchmark")]
    public void StockAndComplexStages_Benchmark()
    {
        TheVFS.VFS.MountDirectory(AppContext.BaseDirectory);
        CarPhysicsRampTests.Init(null!);
        var stages = Environment.GetEnvironmentVariable("NFMW_BENCH_STAGES")?.Split(
            ',',
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries
        )
                     ?? DefaultStages;
        var modes = Environment.GetEnvironmentVariable("NFMW_BENCH_MODES")?.Split(
            ',',
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries
        )
                    ?? ["racing", "wasting"];
        var overrideTicks = int.TryParse(Environment.GetEnvironmentVariable("NFMW_BENCH_TICKS"), out var configured);
        var lineup = Environment.GetEnvironmentVariable("NFMW_BENCH_LINEUP")?.Split(
            ',',
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries
        );
        var racingCars = lineup ?? RacingCars;
        var wastingCars = lineup ?? WastingCars;
        var allBots = Environment.GetEnvironmentVariable("NFMW_BENCH_ALL_BOTS") == "1";
        var carPrefix = $"bench-{Guid.NewGuid():N}/";
        var plugin = NFMWorldLibrary.Gamemodes.DotNet.GamemodePlugin.Load(
            "nfmm/pvp",
            "data/gamemodes/nfmm/pvp/gamemode.dll"
        );
        Assert.IsNotNull(plugin);

        try
        {
            var carNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            foreach (var model in racingCars.Concat(wastingCars).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                var rad = RadParser.ParseRad(
                    TheVFS.VFS.ReadAllText($"data/models/nfmm/cars/{model}.rad"),
                    "nfmm/" + model
                );
                var name = carPrefix + model;
                BackendGameSparker.dynamic_models.Add(name, (0, rad));
                carNames[model] = name;
            }

            var results = new List<(string Line, string Stage, string Mode, bool Finished, int Gates, int Hits, int LastStanding,
                int Aimed, int Contacts, int Deliberate)>();

            foreach (var stageId in stages)

            foreach (var mode in modes)
            {
                var longRace = mode == "racing" && stageId is "nfm2/16_4dv" or "mp/fair_ground";
                var result = RunBenchmark(
                    plugin,
                    stageId,
                    mode,
                    mode == "racing" ? racingCars : wastingCars,
                    lineup is not null && mode == "racing",
                    allBots || mode == "wasting",
                    carNames,
                    overrideTicks ? configured : longRace ? 36000 : 12000
                );
                results.Add(result);
                Console.WriteLine(result.Line);
                if (longRace && !overrideTicks && lineup is null && !allBots)
                    Assert.IsTrue(result.Finished, result.Line);
            }

            if (Environment.GetEnvironmentVariable("NFMW_BENCH_STAGES") is null
                && Environment.GetEnvironmentVariable("NFMW_BENCH_MODES") is null)
            {
                var racing = results.Where(r => r.Mode == "racing").ToArray();
                var wasting = results.Where(r => r.Mode == "wasting").ToArray();
                Assert.IsTrue(racing.Count(r => r.Finished) >= 7, "Stock-stage racing completion regressed.");
                Assert.IsTrue(
                    racing.Where(r => r.Stage is "nfm2/10_ghosts" or "mp/evil_clown")
                        .All(r => Metric(r.Line, "maxNoRouteRun") <= 90),
                    "A car stalled without a route after a checkpoint."
                );
                Assert.IsTrue(
                    racing.Any(r => r.Stage == "mp/evil_clown" && r.Gates >= 8),
                    "Current AI no longer clears the complex Evil Clown circuit."
                );
                Assert.IsTrue(wasting.All(r => r.LastStanding >= 0), "A wasting race did not resolve.");
                Assert.IsTrue(wasting.Sum(r => r.Hits) >= 300, "Wasting hit output regressed.");
            }
        }
        finally
        {
            foreach (var name in BackendGameSparker.dynamic_models.Keys.Where(
                k => k.StartsWith(carPrefix, StringComparison.Ordinal)
            ).ToArray())
                BackendGameSparker.dynamic_models.Remove(name);

            plugin.Unload();
        }
    }

    [TestMethod, DoNotParallelize, TestCategory("Benchmark")]
    public void WastingFullLineup_SteersIntoTargets()
    {
        TheVFS.VFS.MountDirectory(AppContext.BaseDirectory);
        CarPhysicsRampTests.Init(null!);
        var plugin = NFMWorldLibrary.Gamemodes.DotNet.GamemodePlugin.Load(
            "nfmm/pvp",
            "data/gamemodes/nfmm/pvp/gamemode.dll"
        );
        Assert.IsNotNull(plugin);
        var prefix = $"bench-aim-{Guid.NewGuid():N}/";
        var carNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        try
        {
            foreach (var model in FullLineup)
            {
                var rad = RadParser.ParseRad(
                    TheVFS.VFS.ReadAllText($"data/models/nfmm/cars/{model}.rad"),
                    "nfmm/" + model
                );
                var name = prefix + model;
                BackendGameSparker.dynamic_models.Add(name, (0, rad));
                carNames[model] = name;
            }

            var results = new List<(string Line, string Stage, string Mode, bool Finished, int Gates, int Hits, int LastStanding,
                int Aimed, int Contacts, int Deliberate)>();

            foreach (var stage in new[] { "nfm1/2_contrary", "nfm2/14_gunrun", "mp/evil_clown" })
            {
                var result = RunBenchmark(plugin, stage, "wasting", FullLineup, false, true, carNames, 12000);
                results.Add(result);
                Console.WriteLine(result.Line);
            }

            var hits = results.Sum(r => r.Hits);
            var aimed = results.Sum(r => r.Aimed);
            var contacts = results.Sum(r => r.Contacts);
            var deliberate = results.Sum(r => r.Deliberate);
            Console.WriteLine($"AIMED hits={aimed}/{hits}, deliberateContacts={deliberate}/{contacts}");
            Assert.IsTrue(contacts > 0, "No wasting contacts.");
            Assert.IsTrue(
                deliberate * 100 >= contacts * 70,
                $"Too many incidental wasting contacts: {deliberate}/{contacts} deliberate."
            );
            Assert.IsTrue(aimed * 100 >= hits * 50, $"Too many incidental wasting hits: {aimed}/{hits} aimed.");
        }
        finally
        {
            foreach (var name in BackendGameSparker.dynamic_models.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal))
                .ToArray())
                BackendGameSparker.dynamic_models.Remove(name);

            plugin.Unload();
        }
    }

    private static (string Line, string Stage, string Mode, bool Finished, int Gates, int Hits, int LastStanding, int Aimed,
        int Contacts, int Deliberate) RunBenchmark(
            NFMWorldLibrary.Gamemodes.DotNet.GamemodePlugin plugin,
            string stageId,
            string mode,
            string[] models,
            bool singleHuman,
            bool allBots,
            Dictionary<string, string> carNames,
            int tickLimit
        )
    {
        var stageText = TheVFS.VFS.ReadAllText($"data/stages/{stageId}.txt");
        var loader = StageLoader.FromLines(stageId, stageText.Split('\n'));
        var racing = mode == "racing";
        var players = new List<ClientSidePlayerInfo>();

        if (racing && !allBots)
        {
            players.Add(
                new ClientSidePlayerInfo
                {
                    Id = Guid.NewGuid(), PlayerName = "Human", CarName = carNames[models[0]], Color = default,
                    IsClientPlayer = true, IsBot = false
                }
            );
        }
        else if (!racing && !allBots)
        {
            players.Add(
                new ClientSidePlayerInfo
                {
                    Id = Guid.NewGuid(), PlayerName = "Human", CarName = carNames[models[0]], Color = default,
                    IsClientPlayer = true, IsBot = false
                }
            );
        }

        // NFMW_BENCH_CAMPAIGN=1 gives each bot the settings its campaign stage sets for that car;
        // NFMW_BENCH_AI_DROP=roadFollow,ramps leaves those out. NFMW_BENCH_PLAYER=drive has an AI without settings
        // drive the player's car, which otherwise stays on the grid. NFMW_BENCH_CONSTRAINT=both allows attacks and
        // hunts. NFMW_BENCH_MISSES=1 prints what each bot was doing when it missed a gate.
        var dropped = Environment.GetEnvironmentVariable("NFMW_BENCH_AI_DROP")?.Split(',') ?? [];
        var constraint = racing ? Environment.GetEnvironmentVariable("NFMW_BENCH_CONSTRAINT") ?? mode : mode;
        // =path also prints where every bot was each 20 ticks.
        var missSetting = Environment.GetEnvironmentVariable("NFMW_BENCH_MISSES");
        var missTrace = missSetting is "1" or "path";
        var pathEvery = int.TryParse(Environment.GetEnvironmentVariable("NFMW_BENCH_PATH_EVERY"), out var every) ? every : 20;
        var campaignStage = Environment.GetEnvironmentVariable("NFMW_BENCH_CAMPAIGN") == "1"
            ? NFMWorldLibrary.Campaigns.CampaignDefinition.Load(stageId.Split('/')[0])
                .Stages.FirstOrDefault(s => s.Stage == stageId)
            : null;
        var firstBot = singleHuman && !allBots ? 1 : 0;

        for (var i = firstBot; i < models.Length; i++)
        {
            var spec = campaignStage?.Drivers.For($"nfmm/{models[i]}");
            foreach (var key in dropped)
                spec?.Parameters.Remove(key);

            players.Add(
                new ClientSidePlayerInfo
                {
                    Id = Guid.NewGuid(),
                    PlayerName = racing ? "Bot" : models[i],
                    Ai = spec,
                    CarName = carNames[models[i]],
                    Color = default,
                    IsClientPlayer = false,
                    IsBot = true
                }
            );
        }

        var stage = new BackendStage(stageId, loader);
        var game = plugin.CreateClient(
            new ClientGamemodeParameters { Players = players.ToArray() },
            new BenchContext(initialStage: stage),
            new Dictionary<string, object> { ["constraint"] = constraint }
        );
        BaseClientGamemode? started = null;

        try
        {
            started = game;
            game.Begin();

            if (racing && Environment.GetEnvironmentVariable("NFMW_BENCH_PLAYER") == "drive")
                typeof(BaseClientGamemode)
                    .GetMethod("AttachBot", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                    .Invoke(game, ["classic", game.Players.Single(p => !p.Info.IsBot)]);

            if (racing && stage.Checkpoints.Any(g => World.Ground - g.Position.Y > 1200))
            {
                stage.Navigation.WarmUpBlocking();
                Console
                    .WriteLine(
                        $"PREP {stageId} validated={stage.Navigation.AirCache.Values.Count(v => v.Success)} probes={stage.Navigation.AirCache.Count}"
                    );
            }

            // NFMW_BENCH_TIMING=1 reports what each tick cost, after the warm-up RacePhase does at load;
            // =phases also splits it into AI and physics, whose timers cost a noticeable share themselves.
            var timingMode = Environment.GetEnvironmentVariable("NFMW_BENCH_TIMING");
            var timing = timingMode is "1" or "phases";

            if (timing)
            {
                stage.Navigation.WarmUpBlocking();

                foreach (var p in game.Players)
                {
                    if (p.Info.IsBot && p.Car is { } botCar)
                        NFMWorldLibrary.Navigation.StageNavigation.WarmProfile(botCar);

                    if (p.Bot is NFMWorldLibrary.Backend.AI.PluginAi bot)

                        for (var guard = 0; guard < 2000 && !bot.WarmUp(); guard++)
                        {
                        }
                }
            }

            var go = plugin.Assembly.GetExportedTypes().Single(t => t.Name == "CountdownGoEvent");
            game.OnServerEvent(TightPackSerializer.SerializeUntyped(go.BaseType!, Activator.CreateInstance(go)));
            var bots = new List<BackendCar>();
            for (var i = 0; i < players.Count; i++)
                if (game.Players[i].Car is { } car && game.Players[i].Info.IsBot)
                    bots.Add(car);

            var required = stage.Nlaps * stage.Checkpoints.Count;
            var finishTick = -1;
            var bestGates = 0;
            var bestLaps = 0;
            var gateTicks = new List<int>();
            var lastGate = new int[game.Players.Count];
            var firstWasted = -1;
            var lastStanding = -1;
            var creditedHits = 0;
            var lastDamage = new int[game.Players.Count];
            var wasWasted = new bool[game.Players.Count];
            var startX = new double[game.Players.Count];
            var startZ = new double[game.Players.Count];

            for (var i = 0; i < game.Players.Count; i++)
            {
                if (game.Players[i].Car is { } startCar)
                {
                    startX[i] = (double)startCar.Position.X;
                    startZ[i] = (double)startCar.Position.Z;
                }
            }

            var closeHits = 0;
            var awayHits = 0;
            var firstAwayHit = -1;
            var nearStartWasted = 0;
            var lastPairHit = new Dictionary<(int Attacker, int Victim), int>();
            var encounters = 0;
            var targetedHits = 0;
            var alignedHits = 0;
            var aimedHits = 0;
            var noRouteTicks = 0;
            var noRouteRun = new int[game.Players.Count];
            var maxNoRouteRun = 0;
            var contacts = 0;
            var deliberateContacts = 0;
            var contactLastTick = new Dictionary<(int A, int B), int>();
            var contactAimed = new Dictionary<(int A, int B), bool>();
            var prevNoseX = new double[game.Players.Count];
            var prevNoseZ = new double[game.Players.Count];
            var prevPosX = new double[game.Players.Count];
            var prevPosY = new double[game.Players.Count];
            var prevPosZ = new double[game.Players.Count];

            for (var i = 0; i < game.Players.Count; i++)
            {
                if (game.Players[i].Car is { } c)
                {
                    var n = c.CarPhysics.NoseDirection;
                    prevNoseX[i] = (double)n.X;
                    prevNoseZ[i] = (double)n.Z;
                    prevPosX[i] = (double)c.Position.X;
                    prevPosY[i] = (double)c.Position.Y;
                    prevPosZ[i] = (double)c.Position.Z;
                }
            }

            var trace = Environment.GetEnvironmentVariable("NFMW_BENCH_TRACE") == "1";
            var stallTrace = Environment.GetEnvironmentVariable("NFMW_BENCH_STALLS") == "1";
            var stallRun = new int[game.Players.Count];
            var launchTrace = Environment.GetEnvironmentVariable("NFMW_BENCH_LAUNCHES") == "1";
            var wasAirborne = new bool[game.Players.Count];
            var pendingLaunch = new (int Tick, int Gate, string Text)?[game.Players.Count];
            var landing = new string?[game.Players.Count];
            var stuntTrace = Environment.GetEnvironmentVariable("NFMW_BENCH_STUNTS") == "1";
            var inStunt = new bool[game.Players.Count];
            var stuntLift = new double[game.Players.Count];
            var stuntHeight = new double[game.Players.Count];
            var stuntStart = new int[game.Players.Count];
            var stuntVy = new double[game.Players.Count];
            var stuntKeys = new string[game.Players.Count];
            var stuntWatch = new (int Tick, string Kind, bool Bad, double Power0, bool Capsized)?[game.Players.Count];
            int stuntsDone = 0, stuntsBad = 0;
            double stuntPower = 0;
            // The engine pays a stunt ~40 ticks after touchdown (Mtouch settles first), so count its own events.
            double awardedPower = 0;
            var awards = 0;
            double powerSum = 0;
            long powerSamples = 0;

            foreach (var pl in game.Players)
            {
                if (pl.Info.IsBot && pl.Car is { } pc)
                    pc.CarPhysics.PowerUp += (_, amount) =>
                    {
                        awardedPower += amount;
                        awards++;
                    };
            }

            var maxStall = 0;
            var stalls = 0;
            var tick = 0;

            if (!racing)
            {
                // Wasting always starts with at least two cars; the test stops when one is left.
                var human = game.Players[0].Car;
                if (human is not null)
                    wasWasted[0] = false;
            }

            // A missed checkpoint is an owed gate approached on the ground at its mouth and then
            // left beyond 8 km without registering, matching the game's checkpoint-missed rule.
            var checkpointArmed = new bool[game.Players.Count];
            var lastMissedCheckpoint = new int[game.Players.Count];
            Array.Fill(lastMissedCheckpoint, -1);
            var gateMisses = 0;
            // Gates passed by bots that were wrecking, hunting or attacking instead of racing, wasted, or driving on after the
            // player had finished the race.
            var nonRacingPasses = 0;
            var racingSinceArmed = new bool[game.Players.Count];
            // Contact during an approach makes it unsuitable for measuring unforced racing misses.
            const int KnockTicks = 315;
            var contactSinceArmed = new bool[game.Players.Count];
            var knockedPast = 0;
            var lastKnock = new int[game.Players.Count];
            var knockDamage = new int[game.Players.Count];
            Array.Fill(lastKnock, -KnockTicks - 1);
            var missLog = new List<string>();
            var approach = new Dictionary<string, int>[game.Players.Count];
            var approachFrom = new (int Tick, string Text)[game.Players.Count];
            var openMiss = new string?[game.Players.Count];
            var nearestPlayer = new double[game.Players.Count];
            var path = new Queue<string>[game.Players.Count];
            var pathAfter = new int[game.Players.Count];
            var raceOver = -1;
            var tickTimes = new List<long>();
            if (timingMode == "phases")
                NFMWorldLibrary.Util.FrameProfile.Start(Math.Min(tickLimit, 10000));

            // NFMW_BENCH_DAMAGE=75 keeps setting every bot to that damage percentage, each NFMW_BENCH_DAMAGE_EVERY
            // ticks, and reports repairs; NFMW_BENCH_HOOPS=1 prints how each car passed each fix hoop.
            var benchDamage = int.TryParse(Environment.GetEnvironmentVariable("NFMW_BENCH_DAMAGE"), out var damageSetting)
                ? damageSetting
                : -1;
            var damageEvery = int.TryParse(Environment.GetEnvironmentVariable("NFMW_BENCH_DAMAGE_EVERY"), out var everySetting)
                ? Math.Max(1, everySetting)
                : 1500;
            var hoopTrace = Environment.GetEnvironmentVariable("NFMW_BENCH_HOOPS") == "1";
            var repairs = 0;
            var wasFixing = new bool[game.Players.Count];
            var hoopSide = new double[game.Players.Count, stage.FixHoops.Count];

            for (; tick < tickLimit; tick++)
            {
                for (var i = 0; i < game.Players.Count; i++)
                {
                    if (!game.Players[i].Info.IsBot || game.Players[i].Car is not { Wasted: false } hc)
                        continue;
                    if (hc.IsFixing && !wasFixing[i])
                        repairs++;
                    wasFixing[i] = hc.IsFixing;
                    if (benchDamage >= 0 && !hc.IsFixing && tick % damageEvery == damageEvery / 5)
                        hc.CarPhysics.DamagePoints = hc.CarPhysics.Stat.Maxmag / 100 * benchDamage;

                    for (var h = 0; hoopTrace && h < stage.FixHoops.Count; h++)
                    {
                        var hoop = stage.FixHoops[h];
                        var yaw = (double)hoop.Rotation.Xz.Degrees * Math.PI / 180;
                        var hx = (double)(hc.Position.X - hoop.Position.X);
                        var hz = (double)(hc.Position.Z - hoop.Position.Z);
                        var side = hz * Math.Cos(yaw) - hx * Math.Sin(yaw);
                        var lateral = hx * Math.Cos(yaw) + hz * Math.Sin(yaw);

                        if (side * hoopSide[i, h] < 0 && Math.Abs(side) < 1000 && Math.Abs(lateral) < 3000)
                            Console.WriteLine(
                                $"HOOPPASS stage={stageId} t={tick} car={players[i].CarName} hoop={h} high={(double)(hoop.Position.Y - hc.Position.Y):0} "
                                + $"side={lateral:0} sp={(double)hc.CarPhysics.Speed:0} pow={(double)hc.CarPhysics.Power:0} "
                                + $"vy={(double)hc.CarPhysics.SummedWheelVelocity.Y:0} air={!hc.CarPhysics.Mtouch} stunt={hc.CarPhysics.StuntState == 2} fixed={hc.IsFixing} "
                                + $"ckpt={(int)hc.TotalCheckpoint} dmg={(int)(100 * hc.CarPhysics.DamagePoints / hc.CarPhysics.Stat.Maxmag)}"
                            );
                        hoopSide[i, h] = side;
                    }
                }

                for (var i = 0; i < game.Players.Count; i++)
                {
                    if (game.Players[i].Car is { } c)
                    {
                        var n = c.CarPhysics.NoseDirection;
                        prevNoseX[i] = (double)n.X;
                        prevNoseZ[i] = (double)n.Z;
                        prevPosX[i] = (double)c.Position.X;
                        prevPosY[i] = (double)c.Position.Y;
                        prevPosZ[i] = (double)c.Position.Z;
                    }
                }

                if (timing)
                    NFMWorldLibrary.Util.FrameProfile.BeginFrame();
                var tickStart = System.Diagnostics.Stopwatch.GetTimestamp();
                game.GameTick();

                if (timing)
                {
                    tickTimes.Add(System.Diagnostics.Stopwatch.GetTimestamp() - tickStart);
                    NFMWorldLibrary.Util.FrameProfile.EndFrame();
                }

                FrameTrace.ClearMessages();

                if (racing)
                {
                    for (var i = 0; i < game.Players.Count; i++)
                    {
                        if (game.Players[i].Car is { } stalledCar
                            && game.Players[i].Info.IsBot
                            && Math.Abs((double)stalledCar.CarPhysics.Speed) < 50
                            && stage.Navigation.Snapshots.TryGetValue(i, out var stalledSnap)
                            && stalledSnap.RejectionReason == "no ground route")
                        {
                            noRouteTicks++;
                            noRouteRun[i]++;
                            maxNoRouteRun = Math.Max(maxNoRouteRun, noRouteRun[i]);
                        }
                        else
                            noRouteRun[i] = 0;
                    }
                }

                for (var i = 0; i < game.Players.Count; i++)
                {
                    if (game.Players[i].Car is not { } sc || !game.Players[i].Info.IsBot || sc.Wasted || tick < 200)
                    {
                        stallRun[i] = 0;

                        continue;
                    }

                    if (Math.Abs((double)sc.CarPhysics.Speed) < 30)
                    {
                        stallRun[i]++;
                        maxStall = Math.Max(maxStall, stallRun[i]);

                        if (stallRun[i] == 120)
                        {
                            stalls++;

                            if (stallTrace)
                            {
                                stage.Navigation.Snapshots.TryGetValue(i, out var ss);
                                Console.WriteLine(
                                    $"STALL stage={stageId} t={tick} slot={i} car={players[i].CarName} pos=({(double)sc.Position.X:0},{(double)sc.Position.Y:0},{(double)sc.Position.Z:0}) "
                                    + $"cp={(int)sc.TotalCheckpoint}/{sc.CurrentCheckpoint} sp={(double)sc.CarPhysics.Speed:0} pow={(double)sc.CarPhysics.Power:0} "
                                    + $"status={ss?.Status} target={ss?.Target} rej={ss?.RejectionReason} route={ss?.Route.Length} gateRoutes={stage.Navigation.GateRoutes?.Count(r => r.Count >= 2)}/{stage.Checkpoints.Count}"
                                );
                            }
                        }
                    }
                    else
                        stallRun[i] = 0;
                }

                for (var i = 0; i < game.Players.Count; i++)
                {
                    if (game.Players[i].Car is not { } stc || !game.Players[i].Info.IsBot)
                        continue;
                    var sm = stc.CarPhysics;
                    powerSum += (double)sm.Power;
                    powerSamples++;

                    if (!inStunt[i] && sm.StuntState == 2)
                    {
                        inStunt[i] = true;
                        stuntHeight[i] = (double)(World.Ground - stc.Position.Y);
                        stuntLift[i] = -(double)sm.SummedWheelVelocity.Y * (stuntHeight[i] + 5) / 40;
                        stuntStart[i] = tick;
                        stuntVy[i] = (double)sm.SummedWheelVelocity.Y;
                        stuntKeys[i] = "";
                    }
                    else if (inStunt[i] && tick - stuntStart[i] is 5 or 20 or 40)
                    {
                        var k = stc.Control;
                        stuntKeys[i] +=
                            $"[{tick - stuntStart[i]}:{(k.Up ? "U" : "")}{(k.Down ? "D" : "")}{(k.Left ? "L" : "")}{(k.Right ? "R" : "")}{(k.Handb ? "H" : "")} xy={(double)sm.TotalStuntXy:0} st={(stage.Navigation.Snapshots.TryGetValue(i, out var ks) ? ks.Status.ToString() : "?")}]";
                    }

                    if (inStunt[i] && (sm.Mtouch || sm.Wtouch || sm.CapsizedCounter > 0 || stc.Wasted))
                    {
                        inStunt[i] = false;
                        var xy = Math.Abs((double)sm.TotalStuntXy);
                        var zy = Math.Abs((double)sm.TotalStuntZy);
                        var kind = zy > 135 ? (xy > 135 ? "mixed" : "flip")
                            : xy > 135 ? "roll"
                            : sm.RightTabletop ? "tabletop"
                            : "none";
                        stuntWatch[i] = (tick, kind, sm.BadLanding, (double)sm.Power, false);
                        if (stuntTrace)
                            Console
                                .WriteLine(
                                    $"STUNT stage={stageId} t={tick} car={players[i].CarName} kind={kind} xy={(double)sm.TotalStuntXy:0} zy={(double)sm.TotalStuntZy:0} lift={stuntLift[i]:0} height={stuntHeight[i]:0} air={tick - stuntStart[i]} vy={stuntVy[i]:0} airs={(double)stc.Stats.Airs:0.0} bad={sm.BadLanding} pow={(double)sm.Power:0} keys={stuntKeys[i]}"
                                );
                    }

                    if (stuntWatch[i] is { } sw)
                    {
                        if (sm.CapsizedCounter > 0 || sm.BadLanding || stc.Wasted)
                            stuntWatch[i] = sw with { Capsized = true };

                        if (tick - sw.Tick >= 30)
                        {
                            var w = stuntWatch[i]!.Value;
                            var gained = Math.Max(0, (double)sm.Power - w.Power0);

                            if (w.Kind != "none")
                            {
                                stuntsDone++;
                                stuntPower += gained;
                                if (w.Capsized)
                                    stuntsBad++;
                            }

                            if (stuntTrace)
                                Console
                                    .WriteLine(
                                        $"STUNTEND stage={stageId} car={players[i].CarName} kind={w.Kind} capsized={w.Capsized} power+={gained:0}"
                                    );
                            stuntWatch[i] = null;
                        }
                    }
                }

                if (launchTrace)
                {
                    for (var i = 0; i < game.Players.Count; i++)
                    {
                        if (game.Players[i].Car is not { } lc || !game.Players[i].Info.IsBot)
                            continue;
                        stage.Navigation.Snapshots.TryGetValue(i, out var ls);
                        var airborne = ls?.Status == NFMWorldLibrary.Navigation.NavigationStatus.Airborne;
                        if (!airborne && wasAirborne[i] && pendingLaunch[i] is not null && landing[i] is null)
                            landing[i] =
                            $" land=({(double)lc.Position.X:0},{(double)lc.Position.Y:0},{(double)lc.Position.Z:0}) after={tick - pendingLaunch[i]!.Value.Tick}";

                        if (airborne && !wasAirborne[i])
                        {
                            landing[i] = null;
                            pendingLaunch[i] = (tick, lc.CurrentCheckpoint,
                                $"LAUNCH stage={stageId} t={tick} slot={i} car={players[i].CarName} gate={lc.CurrentCheckpoint} sp={(double)lc.CarPhysics.Speed:0} "
                                                + $"pow={(double)lc.CarPhysics.Power:0} lo={ls!.JumpSpeedMin:0} hi={ls.JumpSpeedMax:0} pos=({(double)lc.Position.X:0},{(double)lc.Position.Z:0}) "
                                                + $"vel=({(double)lc.CarPhysics.SummedWheelVelocity.X:0},{(double)lc.CarPhysics.SummedWheelVelocity.Y:0},{(double)lc.CarPhysics.SummedWheelVelocity.Z:0}) "
                                                + $"boost={(ls.JumpBoost ? ls.JumpSustainBoost ? "sustain" : "yes" : "no")} active={ls.JumpSpeedMax > 0}");
                        }

                        wasAirborne[i] = airborne;

                        if (pendingLaunch[i] is { } pl && (lc.CurrentCheckpoint != pl.Gate || tick - pl.Tick >= 300))
                        {
                            Console.WriteLine($"{pl.Text} cleared={lc.CurrentCheckpoint != pl.Gate}{landing[i]}");
                            pendingLaunch[i] = null;
                            landing[i] = null;
                        }
                    }
                }

                if (trace && racing && tick % 250 == 0 && bots.Count > 0)
                {
                    var car = bots[0];
                    stage.Navigation.Snapshots.TryGetValue(1, out var snap);
                    Console.WriteLine(
                        $"TRACE stage={stageId} t={tick} pos=({(double)car.Position.X:0},{(double)car.Position.Y:0},{(double)car.Position.Z:0}) "
                        + $"sp={(double)car.CarPhysics.Speed:0} cp={(int)car.TotalCheckpoint}/{car.CurrentCheckpoint} "
                        + $"status={snap?.Status} target={snap?.Target} rej={snap?.RejectionReason} route={snap?.Route.Length}"
                    );
                }

                for (var i = 0; i < game.Players.Count; i++)
                {
                    var car = game.Players[i].Car;

                    if (car is null)
                        continue;

                    if (car.Wasted && !wasWasted[i])
                    {
                        wasWasted[i] = true;
                        if (firstWasted < 0)
                            firstWasted = tick;
                        if (Dist2((double)car.Position.X, (double)car.Position.Z, startX[i], startZ[i]) < 1500)
                            nearStartWasted++;
                    }

                    if (!racing
                        && car.CarPhysics.DamagePoints > lastDamage[i] + 40
                        && car.CarPhysics.LastDamageFrom >= 0)
                    {
                        creditedHits++;
                        var attacker = -1;

                        for (var j = 0; j < game.Players.Count; j++)

                            if (j != i
                                && game.Players[j].Car is { } attackerCar
                                && attackerCar.CarPhysics.Im
                                == car.CarPhysics
                                .LastDamageFrom)
                            {
                                attacker = j;

                                break;
                            }

                        if (attacker >= 0)
                        {
                            if (!lastPairHit.TryGetValue((attacker, i), out var lastPairTick) || tick - lastPairTick > 126)
                                encounters++;
                            lastPairHit[(attacker, i)] = tick;
                            var attackTarget = stage.Navigation.Snapshots.TryGetValue(attacker, out var attackerSnap)
                                ? attackerSnap.Target
                                : "";
                            var targeted = attackTarget == $"intercept {i}";
                            if (targeted)
                                targetedHits++;
                            else if (trace)
                                Console
                                    .WriteLine(
                                        $"MISS stage={stageId} t={tick} attacker={attacker} victim={i} target={attackTarget} vpos=({(double)car.Position.X:0},{(double)car.Position.Z:0})"
                                    );
                            var ac0 = game.Players[attacker].Car!;
                            var nx = prevNoseX[attacker];
                            var nz = prevNoseZ[attacker];
                            var vx = prevPosX[i] - prevPosX[attacker];
                            var vz = prevPosZ[i] - prevPosZ[attacker];
                            var nl = Math.Sqrt(nx * nx + nz * nz);
                            var vl = Math.Sqrt(vx * vx + vz * vz);
                            var aligned = nl > 1e-6
                                          && vl > 1e-6
                                          && (nx * vx + nz * vz) / (nl * vl) >= 0.5
                                          && (double)ac0.CarPhysics.Speed > 20;
                            if (aligned)
                                alignedHits++;
                            if (targeted && aligned)
                                aimedHits++;
                            var key = attacker < i ? (attacker, i) : (i, attacker);

                            if (!contactLastTick.TryGetValue(key, out var lastContactTick) || tick - lastContactTick > 126)
                            {
                                contacts++;
                                contactAimed[key] = false;
                            }

                            contactLastTick[key] = tick;

                            if (targeted && aligned && !contactAimed[key])
                            {
                                contactAimed[key] = true;
                                deliberateContacts++;
                            }
                        }

                        var attackerAway = attacker >= 0
                                           && Dist2(
                                               (double)game.Players[attacker].Car!.Position.X,
                                               (double)game.Players[attacker].Car!.Position.Z,
                                               startX[attacker],
                                               startZ[attacker]
                                           )
                                           >= 1500;
                        var victimAway = Dist2((double)car.Position.X, (double)car.Position.Z, startX[i], startZ[i]) >= 1500;

                        if (attackerAway && victimAway)
                        {
                            awayHits++;
                            if (firstAwayHit < 0)
                                firstAwayHit = tick;
                        }
                        else
                        {
                            closeHits++;
                        }

                        if (trace && attacker >= 0)
                        {
                            var ac = game.Players[attacker].Car!;
                            Console
                                .WriteLine(
                                    $"WHIT stage={stageId} t={tick} attacker={attacker} victim={i} a=({(double)ac.Position.X:0},{(double)ac.Position.Z:0}) v=({(double)car.Position.X:0},{(double)car.Position.Z:0}) asp={(double)ac.CarPhysics.Speed:0} vsp={(double)car.CarPhysics.Speed:0} attackerDist={Dist2((double)ac.Position.X, (double)ac.Position.Z, startX[attacker], startZ[attacker]):0} victimDist={Dist2((double)car.Position.X, (double)car.Position.Z, startX[i], startZ[i]):0} dmg={car.CarPhysics.DamagePoints}"
                                );
                        }
                    }

                    lastDamage[i] = car.CarPhysics.DamagePoints;
                }

                if (racing)
                {
                    for (var i = 0; i < game.Players.Count; i++)
                    {
                        if (game.Players[i].Car is not { } car || !game.Players[i].Info.IsBot)
                            continue;

                        if (car.CarPhysics.DamagePoints > knockDamage[i] && car.CarPhysics.LastDamageFrom >= 0)
                        {
                            lastKnock[i] = tick;
                            if (checkpointArmed[i])
                                contactSinceArmed[i] = true;
                        }

                        knockDamage[i] = car.CarPhysics.DamagePoints;

                        if (missTrace)
                        {
                            var ahead = game.Players[0].Car!;
                            var apart = Dist2(
                                (double)car.Position.X,
                                (double)car.Position.Z,
                                (double)ahead.Position.X,
                                (double)ahead.Position.Z
                            );
                            if (raceOver < 0 && stage.Checkpoints.Count > 0 && ahead.TotalCheckpoint >= required)
                                raceOver = tick;
                            nearestPlayer[i] = checkpointArmed[i] ? Math.Min(nearestPlayer[i], apart) : apart;

                            if (tick % pathEvery == 0 && (openMiss[i] is null || pathAfter[i] > 0 || missSetting == "path"))
                            {
                                stage.Navigation.Snapshots.TryGetValue(i, out var at);
                                var sample =
                                    $"  t={tick} ({(double)car.Position.X:0},{(double)car.Position.Y:0},{(double)car.Position.Z:0}) yaw={(double)car.Rotation.Xz.Degrees:0} sp={(double)car.CarPhysics.Speed:0} {(car.Control.Up ? "U" : "")}{(car.Control.Down ? "D" : "")}{(car.Control.Left ? "L" : "")}{(car.Control.Right ? "R" : "")}{(car.Control.Handb ? "H" : "")} air={!car.CarPhysics.Mtouch} dmg={car.CarPhysics.DamagePoints} player={apart:0} want={at?.TargetSpeed:0} {at?.Status}:{at?.Target} r={string.Join(">", (at?.Route ?? []).Take(5).Select(p => $"{p.X / 100:0},{p.Z / 100:0}"))}";

                                if (missSetting == "path" && raceOver < 0)
                                    Console.WriteLine($"FULL{i} {stageId} g={car.TotalCheckpoint}{sample}");
                                else if (openMiss[i] is not null && missSetting != "path")
                                {
                                    pathAfter[i]--;
                                    Console.WriteLine($"PATH{i}{sample}");
                                }
                                else
                                {
                                    (path[i] ??= new Queue<string>()).Enqueue(sample);
                                    if (path[i].Count > 25)
                                        path[i].Dequeue();
                                }
                            }
                        }

                        if (car.TotalCheckpoint == lastGate[i] && stage.Checkpoints.Count > 0)
                        {
                            var gate = stage.Checkpoints[Math.Min((int)car.CurrentCheckpoint, stage.Checkpoints.Count - 1)];
                            var bounds = gate.OriginalPlacement.CustomTriggerBounds ?? StageTriggerBounds.CheckpointDefault;
                            var yaw = (double)gate.Rotation.Xz.Degrees * Math.PI / 180;
                            var nx = -Math.Sin(yaw);
                            var nz = Math.Cos(yaw);
                            var dx = (double)(car.Position.X - gate.Position.X);
                            var dz = (double)(car.Position.Z - gate.Position.Z);
                            var lateral = Math.Abs(dx * nz - dz * nx);
                            var distanceSq = dx * dx + dz * dz;
                            var vertical = Math.Abs((double)car.Position.Y - ((double)gate.Position.Y + bounds.OffsetY));
                            var halfWidth = bounds.Width * 0.5;
                            var inMouth = lateral <= halfWidth + 200
                                ? vertical <= bounds.Height * 0.5 + 1000
                                : lateral <= halfWidth + 700 && vertical <= bounds.Height * 0.5 + 300;

                            if (car.CarPhysics.Mtouch
                                && distanceSq < 4000.0 * 4000.0
                                && inMouth)
                            {
                                if (missTrace && !checkpointArmed[i])
                                {
                                    approach[i] = [];
                                    approachFrom[i] = (tick,
                                        $"lateral={lateral:0}/{halfWidth:0} dist={Math.Sqrt(distanceSq):0} sp={(double)car.CarPhysics.Speed:0} pow={(double)car.CarPhysics.Power:0} dmg={(int)(100 * car.CarPhysics.DamagePoints / car.CarPhysics.Stat.Maxmag)}");
                                }

                                if (!checkpointArmed[i])
                                {
                                    racingSinceArmed[i] = true;
                                    contactSinceArmed[i] = tick - lastKnock[i] <= KnockTicks;
                                }

                                checkpointArmed[i] = true;
                            }

                            var wrecking = game.Players[i].Bot?.GetType()
                                .GetField(
                                    "_wastingOptIn",
                                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic
                                )
                                ?.GetValue(game.Players[i].Bot) is true;
                            if (wrecking
                                || car.Wasted
                                || !allBots && stage.Checkpoints.Count > 0 && game.Players[0].Car!.TotalCheckpoint >= required
                                || stage.Navigation.Snapshots.TryGetValue(i, out var goalSnap)
                                && (goalSnap.Target.StartsWith("destination", StringComparison.Ordinal)
                                    || goalSnap.Target.StartsWith("intercept", StringComparison.Ordinal)))
                                racingSinceArmed[i] = false;

                            if (missTrace
                                && checkpointArmed[i]
                                && openMiss[i] is null
                                && stage.Navigation.Snapshots.TryGetValue(i, out var aimSnap))
                            {
                                var doing = $"{aimSnap.Status}:{aimSnap.Target}";
                                approach[i][doing] = approach[i].GetValueOrDefault(doing) + 1;
                            }

                            if (checkpointArmed[i]
                                && distanceSq > 8000.0 * 8000.0
                                && lastMissedCheckpoint[i] != car.TotalCheckpoint)
                            {
                                lastMissedCheckpoint[i] = car.TotalCheckpoint;
                                var knocked = contactSinceArmed[i];
                                if (!racingSinceArmed[i])
                                    nonRacingPasses++;
                                else if (knocked)
                                    knockedPast++;
                                else
                                    gateMisses++;
                                missLog.Add($"{lastGate[i]}:{Math.Sqrt(distanceSq):0}");

                                if (missTrace)
                                {
                                    Console.WriteLine(
                                        $"PATHFOR stage={stageId} gate={lastGate[i]} at=({(double)gate.Position.X:0},{(double)gate.Position.Y:0},{(double)gate.Position.Z:0}) yaw={(double)gate.Rotation.Xz.Degrees:0}\n"
                                        + string.Join('\n', path[i] ?? [])
                                    );
                                    pathAfter[i] = 25;
                                }

                                if (missTrace)
                                    openMiss[i] =
                                        $"MISS stage={stageId} car={players[i].CarName.Split('/')[^1]} slot={i} gate={lastGate[i]} t={approachFrom[i].Tick}->{tick} {approachFrom[i].Text} "
                                        + $"playerGates={game.Players[0].Car?.TotalCheckpoint} wasted={car.Wasted} "
                                        + $"racing={racingSinceArmed[i]} knocked={knocked} sinceKnock={tick - lastKnock[i]} "
                                        + $"playerNearest={nearestPlayer[i]:0} did=[{string.Join(", ", approach[i].OrderByDescending(d => d.Value).Take(5).Select(d => $"{d.Key} {d.Value}"))}]";
                            }
                        }

                        if (car.TotalCheckpoint > lastGate[i])
                        {
                            if (openMiss[i] is { } missed)
                                Console.WriteLine($"{missed} lost={tick - approachFrom[i].Tick}");
                            openMiss[i] = null;
                            if (lastGate[i] == 0 && gateTicks.Count == 0)
                                gateTicks.Add(0);
                            for (var g = lastGate[i] + 1; g <= car.TotalCheckpoint; g++)
                                gateTicks.Add(tick);
                            lastGate[i] = car.TotalCheckpoint;
                            checkpointArmed[i] = false;
                            contactSinceArmed[i] = false;
                        }

                        bestGates = Math.Max(bestGates, car.TotalCheckpoint);
                        bestLaps = Math.Max(bestLaps, car.CurrentLap);
                        if (finishTick < 0 && car.TotalCheckpoint >= required)
                            finishTick = tick;
                    }

                    if (finishTick >= 0)
                    {
                        tick++;

                        break;
                    }
                }
                else
                {
                    var alive = game.Players.Count(p => p.Car is { Wasted: false });

                    if (alive <= 1)
                    {
                        lastStanding = tick;
                        tick++;

                        break;
                    }
                }
            }

            foreach (var missed in openMiss)
            {
                if (missed is not null)
                    Console.WriteLine($"{missed} lost=never playerFinished={raceOver}");
            }

            var parts = new List<string>
            {
                $"stage={stageId}",
                $"mode={mode}",
                $"cars={players.Count}",
                $"ticks={tick}",
                $"gates={bestGates}",
                $"laps={bestLaps}",
                $"required={required}",
                $"finished={(finishTick >= 0 ? 1 : 0)}",
                $"finishTick={finishTick}",
                $"firstWasted={firstWasted}",
                $"lastStanding={lastStanding}",
                $"hits={creditedHits}",
                $"closeHits={closeHits}",
                $"awayHits={awayHits}",
                $"firstAwayHit={firstAwayHit}",
                $"nearStartWasted={nearStartWasted}",
                $"encounters={encounters}",
                $"targetedHits={targetedHits}",
                $"alignedHits={alignedHits}",
                $"aimedHits={aimedHits}",
                $"noRouteTicks={noRouteTicks}",
                $"maxNoRouteRun={maxNoRouteRun}",
                $"gateMisses={gateMisses}",
                $"nonRacingPasses={nonRacingPasses}",
                $"knockedPast={knockedPast}",
                $"repairs={repairs}",
                $"missedBy={string.Join(',', missLog)}",
                $"stunts={stuntsDone}",
                $"badStunts={stuntsBad}",
                $"stuntPower={stuntPower:0}",
                $"awards={awards}",
                $"awardedPower={awardedPower:0}",
                $"meanPower={(powerSamples > 0 ? powerSum / powerSamples : 0):0.0}",
                $"stalls={stalls}",
                $"maxStall={maxStall}",
                $"contacts={contacts}",
                $"deliberateContacts={deliberateContacts}"
            };
            if (racing && gateTicks.Count > 0)
                parts.Add($"gateTicks={string.Join(',', gateTicks)}");

            if (timing && tickTimes.Count > 0)
            {
                var ms = 1000.0 / System.Diagnostics.Stopwatch.Frequency;
                var worst = tickTimes.Select((t, i) => (Tick: i, Ms: t * ms)).OrderByDescending(t => t.Ms).Take(40);
                Console.WriteLine($"TIMING {stageId} {mode} worst {string.Join(' ', worst.Select(t => $"{t.Tick}:{t.Ms:F1}"))}");
                tickTimes.Sort();
                Console
                    .WriteLine(
                        $"TIMING {stageId} {mode} tick mean={tickTimes.Average() * ms:F3} p50={tickTimes[tickTimes.Count / 2] * ms:F3} p95={tickTimes[(int)(tickTimes.Count * 0.95)] * ms:F3} p99={tickTimes[(int)(tickTimes.Count * 0.99)] * ms:F3} p99.9={tickTimes[(int)(tickTimes.Count * 0.999)] * ms:F3} max={tickTimes[^1] * ms:F3} ms"
                    );
                foreach (var row in timingMode == "phases"
                    ? NFMWorldLibrary.Util.FrameProfile.Report().Split('\n') : [])
                    if (row.StartsWith("phase")
                        || row.StartsWith("Ai,")
                        || row.StartsWith("Physics,")
                        || row
                        .StartsWith("frames"))
                        Console.WriteLine($"TIMING {stageId} {mode} {row.Trim()}");
            }

            return ("BENCH " + string.Join(' ', parts), stageId, mode, finishTick >= 0, bestGates, creditedHits, lastStanding,
                aimedHits, contacts, deliberateContacts);
        }
        finally
        {
            try
            {
                started?.End();
            }
            finally
            {
                // each run owns one client gamemode; the plugin assembly stays loaded for the suite
            }
        }
    }

    private static int Metric(string line, string key)
    {
        foreach (var part in line.Split(' '))
            if (part.StartsWith(key + "=", StringComparison.Ordinal)
                && int.TryParse(part[(key.Length + 1)..], out var value))
                return value;

        return 0;
    }

    private static double Dist2(double ax, double az, double bx, double bz) => Math.Sqrt(
        (ax - bx) * (ax - bx) + (az - bz) * (az - bz)
    );

    private sealed class BenchContext(string stageName = "bench_stage", BackendStage? initialStage = null) : IGamemodeContext
    {
        private readonly BackendStage? _stage = initialStage;

        public BackendStage CurrentStage => _stage ?? new BackendStage(stageName);

        public RaceState RaceState => RaceState.InProgress;

        public IClientCallbacks ClientCallbacks => new BenchCallbacks();

        public void SendServerEvent(ReadOnlySpan<byte> payload)
        {
        }

        public void UpdatePlayers(IReadOnlyList<ClientSidePlayer> players)
        {
        }
    }

    private sealed class BenchCallbacks : IClientCallbacks
    {
        public void ResetCheckpointGlow()
        {
        }

        public void UpdateCheckpointGlow(ushort currentCheckpoint, bool isFinish)
        {
        }

        public IClientCarCallbacks GetClientCarCallbacks(BackendCar car) => new BenchCarCallbacks();
    }

    private sealed class BenchCarCallbacks : IClientCarCallbacks
    {
        public bool CastsShadow { get; set; }
        public bool? GetsShadowed { get; set; }
        public float? AlphaOverride { get; set; }
        public bool? Glow { get; set; }
        public bool? Finish { get; set; }
    }
}
