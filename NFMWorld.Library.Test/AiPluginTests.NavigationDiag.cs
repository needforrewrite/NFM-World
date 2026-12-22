using Microsoft.VisualStudio.TestTools.UnitTesting;
using NFMWorldLibrary;
using NFMWorldLibrary.Backend;
using NFMWorldLibrary.Backend.Gamemodes;
using NFMWorldLibrary.Gamemodes;
using NFMWorldLibrary.Helpers;
using NFMWorldLibrary.Rad;
using NFMWorldLibrary.FixedMath;
using NFMWorldLibrary.Navigation;
using f64Vector3 = FixedMathSharp.Vector3d;
using fix64 = FixedMathSharp.Fixed64;

namespace NFMWorld.Library.Test;

public partial class AiPluginTests
{
    // Stretch goal: all eight ordered gates including the expert net aircheck (file idx7),
    // which the human replay clears only with sustained emergent Up+Down aerial boost.
    [TestMethod]
    [DoNotParallelize]
    public void NavigationDiag_EvilClownFullLap()
        => RunEvilClownCourse(targetTotal: 8, requireLap: true, maxTicks: 120000);

    [TestMethod]
    [DoNotParallelize]
    public void NavigationDiag_EvilClownAllBotsFullLap()
        => RunEvilClownCourse(targetTotal: 8, requireLap: true, maxTicks: 120000, allBots: true);

    [TestMethod]
    [DoNotParallelize]
    public void NavigationDiag_EvilClownFirstAircheck_KoolKat()
        => RunEvilClownCourse(targetTotal: 6, requireLap: false, maxTicks: 120000, carModel: "data/models/nfmm/cars/koolkat.rad");

    [TestMethod]
    [DoNotParallelize]
    public void NavigationDiag_EvilClownFullStage_KoolKat()
        => RunEvilClownCourse(
            targetTotal: 24,
            requireLap: true,
            maxTicks: 360000,
            carModel: "data/models/nfmm/cars/koolkat.rad",
            minLaps: 3
        );

    [TestMethod]
    [DataRow(-100.0, 500.0, 15.0, 0.92)]
    [DataRow(100.0, 300.0, -20.0, 1.0)]
    [DataRow(0.0, -300.0, 25.0, 1.0)]
    [DoNotParallelize]
    public void NavigationDiag_EvilClownFullLap_SpawnVariation(double shiftX, double shiftZ, double yawDeg, double spread)
        => RunEvilClownCourse(targetTotal: 8, requireLap: true, maxTicks: 120000, shiftX, shiftZ, yawDeg, spread);

    // Feasible cold benchmark: Evil Clown minus the net. Gates file idx0..6 are seven ordered
    // checkpoints through the easy first aircheck (idx5); the net is the 8th crossing and is the
    // aerial-boost stretch goal. One bot reaching TotalCheckpoint 7 clears this circuit boundary.
    [TestMethod]
    [DoNotParallelize]
    public void NavigationDiag_EvilClownPreNet()
        => RunEvilClownCourse(targetTotal: 7, requireLap: false, maxTicks: 120000);

    [TestMethod, DoNotParallelize]
    public void NavigationFreePlay_EvilClownMixedRace()
    {
        TheVFS.VFS.MountDirectory(AppContext.BaseDirectory);
        CarPhysicsRampTests.Init(null!);
        string[] models = ["koolkat", "radicalone", "2000tornados", "audir8", "formula7", "king", "leadoxide"];
        var prefix = $"sandbox-test/race-{Guid.NewGuid():N}/";
        var plugin = NFMWorldLibrary.Gamemodes.DotNet.GamemodePlugin.Load("nfmm/pvp", "data/gamemodes/nfmm/pvp/gamemode.dll");
        Assert.IsNotNull(plugin);
        BaseClientGamemode? game = null;

        try
        {
            var roster = new ClientSidePlayerInfo[models.Length];

            for (var i = 0; i < roster.Length; i++)
            {
                var model = models[i];
                var rad = RadParser.ParseRad(TheVFS.VFS.ReadAllText($"data/models/nfmm/cars/{model}.rad"), "nfmm/" + model);
                BackendGameSparker.dynamic_models.Add(prefix + model, (0, rad));
                roster[i] = new ClientSidePlayerInfo
                {
                    Id = Guid.NewGuid(), PlayerName = model, CarName = prefix + model,
                    IsClientPlayer = i == 0, IsBot = i != 0, Color = default
                };
            }

            var stage = MakeEvilClownStage();
            Assert.AreEqual(24, stage.Nlaps * stage.Checkpoints.Count);
            game = plugin.CreateClient(
                new ClientGamemodeParameters { Players = roster },
                new StubContext(initialStage: stage),
                new Dictionary<string, object> { ["constraint"] = "both" }
            );
            game.Begin();
            var stunts = new int[models.Length];
            var stopped = new int[models.Length];
            var longest = new int[models.Length];
            var moving = new bool[models.Length];
            var slow = new int[models.Length];
            var driving = new int[models.Length];
            var kills = new int[models.Length];
            var wasMasked = new bool[models.Length];
            var crossings = new List<int>[models.Length];

            for (var i = 1; i < models.Length; i++)
            {
                var slot = i;
                crossings[i] = [];
                Assert.IsNotNull(game.Players[i].Bot);
                game.Players[i].Car!.CarPhysics.PowerUp += (_, power) =>
                {
                    if (power > 0)
                        stunts[slot]++;
                };
            }

            var go = plugin.Assembly.GetExportedTypes().Single(t => t.Name == "CountdownGoEvent");
            game.OnServerEvent(TightPack.TightPackSerializer.SerializeUntyped(go.BaseType!, Activator.CreateInstance(go)));
            var winner = -1;
            var tick = 0;
            var lastProgressTick = 0;
            const int progressTimeout = 20000;

            while (winner < 0 && tick < 360000)
            {
                game.GameTick();
                FrameTrace.ClearMessages();
                tick++;

                if (game.Players.Count(p => p.Car is { Wasted: false }) <= 1)
                    break;
                if (tick - lastProgressTick > progressTimeout)
                    break;

                for (var i = 1; i < models.Length; i++)
                {
                    var car = game.Players[i].Car!;

                    if (car.TotalCheckpoint != crossings[i].Count)
                    {
                        Assert.AreEqual(crossings[i].Count + 1, (int)car.TotalCheckpoint, models[i]);
                        crossings[i].Add(tick);
                        lastProgressTick = tick;
                        if (winner < 0 && car.CurrentLap >= stage.Nlaps)
                            winner = i;
                    }

                    if (car.Wasted && !wasMasked[i])
                    {
                        wasMasked[i] = true;
                        var from = car.CarPhysics.LastDamageFrom;
                        for (var j = 0; j < models.Length; j++)
                            if (game.Players[j].Car is { } killer && killer.CarPhysics.Im == from && j != i)
                                kills[j]++;
                    }

                    if (!car.Wasted && moving[i] && car.CarPhysics.Mtouch)
                    {
                        driving[i]++;
                        if (fix64.Abs(car.CarPhysics.Speed) < 60)
                            slow[i]++;
                    }

                    moving[i] |= car.CarPhysics.Speed > 50;
                    stopped[i] = moving[i] && !car.Wasted && fix64.Abs(car.CarPhysics.Speed) < 5 ? stopped[i] + 1 : 0;
                    longest[i] = Math.Max(longest[i], stopped[i]);
                }
            }

            Console.WriteLine($"Race ticks={tick}, tps={Physics.TargetTps}, winner={(winner < 0 ? "none" : models[winner])}");

            for (var i = 1; i < models.Length; i++)
            {
                var car = game.Players[i].Car!;
                Console.WriteLine(
                    $"{models[i]}: gates={car.TotalCheckpoint}, laps={car.CurrentLap}, stunts={stunts[i]}, "
                    + $"slow%={(driving[i] == 0 ? 0 : 100 * slow[i] / driving[i])}, kills={kills[i]}, longest stop={longest[i]}, power={(double)car.CarPhysics.Power:F1}, wasted={car.Wasted}, ticks=[{string.Join(",", crossings[i])}]"
                );
            }

            Console.WriteLine($"alive={game.Players.Count(p => p.Car is { Wasted: false })}");
            var bestGates = crossings.Skip(1).Max(c => c.Count);
            Assert.IsTrue(
                winner > 0
                || bestGates >= stage.Checkpoints.Count
                || game.Players.Count(p => p.Car is { Wasted: false }) <= 1,
                "No bot cleared a full circuit and the race did not end with one car standing."
            );

            if (winner < 0)
                return;
            Assert.AreEqual(24, crossings[winner].Count);
            Assert.IsTrue(game.Players[winner].Car!.CarPhysics.Halted, "PvP did not end the race.");
        }
        finally
        {
            foreach (var model in models)
                BackendGameSparker.dynamic_models.Remove(prefix + model);

            try
            {
                game?.End();
            }
            finally
            {
                plugin.Unload();
            }
        }
    }

    [TestMethod, DoNotParallelize, TestCategory("Slow")]
    public void NavigationFreePlay_EvilClownRacersClearAirchecksOnFirstLaunch()
    {
        TheVFS.VFS.MountDirectory(AppContext.BaseDirectory);
        CarPhysicsRampTests.Init(null!);
        string[] models = ["koolkat", "radicalone", "2000tornados", "audir8", "formula7", "maxrevenge", "leadoxide"];
        var prefix = $"sandbox-test/first-{Guid.NewGuid():N}/";
        var plugin = NFMWorldLibrary.Gamemodes.DotNet.GamemodePlugin.Load("nfmm/pvp", "data/gamemodes/nfmm/pvp/gamemode.dll");
        Assert.IsNotNull(plugin);
        BaseClientGamemode? game = null;

        try
        {
            var roster = new ClientSidePlayerInfo[models.Length];

            for (var i = 0; i < roster.Length; i++)
            {
                var rad = RadParser.ParseRad(
                    TheVFS.VFS.ReadAllText($"data/models/nfmm/cars/{models[i]}.rad"),
                    "nfmm/" + models[i]
                );
                BackendGameSparker.dynamic_models.Add(prefix + models[i], (0, rad));
                roster[i] = new ClientSidePlayerInfo
                {
                    Id = Guid.NewGuid(), PlayerName = models[i], CarName = prefix + models[i],
                    IsClientPlayer = i == 0, IsBot = i != 0, Color = default
                };
            }

            var stage = MakeEvilClownStage();
            game = plugin.CreateClient(
                new ClientGamemodeParameters { Players = roster },
                new StubContext(initialStage: stage),
                new Dictionary<string, object> { ["constraint"] = "racing" }
            );
            game.Begin();
            var go = plugin.Assembly.GetExportedTypes().Single(t => t.Name == "CountdownGoEvent");
            game.OnServerEvent(TightPack.TightPackSerializer.SerializeUntyped(go.BaseType!, Activator.CreateInstance(go)));
            // Gate crossings 6 and 7 in file order (idx 5 and idx 6) are the two airchecks; a launch counts as an
            // attempt when the bot leaves the ground while its next gate is one of them.
            var elevated = Enumerable.Range(0, stage.Checkpoints.Count)
                .Where(g => Math.Abs((double)stage.Checkpoints[g].Position.Y - (double)World.Ground) > 1200).ToArray();
            // Per car and aircheck: the cleaner measure is "how many separate times did it fly with that gate next
            // before crossing it". A flight is separate when it lands on the ground for at least half a second.
            var flights = new Dictionary<(int Car, int Gate, int Lap), int>();
            var airTicks = new int[models.Length];
            var groundTicks = new int[models.Length];
            var inFlight = new bool[models.Length];
            var lastTotal = new int[models.Length];
            var tickLimit = 24000;
            var traceFlights = Environment.GetEnvironmentVariable("NFMW_BENCH_LAUNCHES") == "1";
            var flightPeak = new double[models.Length];
            var flightAb = new int[models.Length];
            var flightTakeoff = new string[models.Length];
            NavigationProbe.EntrySweep = Environment.GetEnvironmentVariable("NFMW_NO_SWEEP") != "1";

            for (var tick = 0; tick < tickLimit; tick++)
            {
                game.GameTick();
                FrameTrace.ClearMessages();

                for (var i = 1; i < models.Length; i++)
                {
                    var car = game.Players[i].Car!;
                    var next = car.CurrentCheckpoint;
                    var onGround = car.CarPhysics.Mtouch || car.CarPhysics.Wtouch;
                    groundTicks[i] = onGround ? groundTicks[i] + 1 : 0;
                    airTicks[i] = onGround ? 0 : airTicks[i] + 1;
                    var planned = stage.Navigation.Snapshots.TryGetValue(i, out var ps) && ps.JumpSpeedMax > 0;

                    // NFMW_BENCH_LAUNCHES=1: one line per aircheck flight, for comparing takeoff speed with the window.
                    if (traceFlights && Array.IndexOf(elevated, next) >= 0)
                    {
                        if (airTicks[i] == 1)
                        {
                            flightPeak[i] = 0;
                            flightAb[i] = 0;
                            flightTakeoff[i] =
                                $"t={tick} x={(int)car.Position.X} z={(int)car.Position.Z} sp={(int)car.CarPhysics.Speed} pow={(int)car.CarPhysics.Power} lo={ps?.JumpSpeedMin:0} hi={ps?.JumpSpeedMax:0}";
                        }

                        if (!onGround)
                        {
                            flightPeak[i] = Math.Max(flightPeak[i], (double)(World.Ground - car.Position.Y));
                            if (car.Control.Up && car.Control.Down)
                                flightAb[i]++;
                        }
                        else if (groundTicks[i] == 1 && airTicks[i] == 0 && flightTakeoff[i] is not null && flightPeak[i] > 600)
                        {
                            Console
                                .WriteLine(
                                    $"FLIGHT {models[i]} g={next} {flightTakeoff[i]} peak={(int)flightPeak[i]} ab={flightAb[i]} land x={(int)car.Position.X} y={(int)car.Position.Y} z={(int)car.Position.Z} pow={(int)car.CarPhysics.Power} total={car.TotalCheckpoint}"
                                );
                            flightTakeoff[i] = null!;
                        }
                    }

                    if (!inFlight[i]
                        && airTicks[i] >= 20
                        && planned
                        && Array.IndexOf(elevated, next) >= 0
                        && car.CarPhysics.Speed > 100
                        && car.Position.Y < -700)
                    {
                        inFlight[i] = true;
                        var key = (i, next, car.CurrentLap);
                        flights[key] = flights.GetValueOrDefault(key) + 1;
                    }

                    if (inFlight[i] && groundTicks[i] >= 30)
                        inFlight[i] = false;
                    lastTotal[i] = (int)car.TotalCheckpoint;
                }
            }

            var firstTry = flights.Values.Count(v => v == 1);
            var gateRuns = flights.Count;

            for (var i = 1; i < models.Length; i++)
            {
                var car = game.Players[i].Car!;
                var line = string.Join(
                    ", ",
                    flights.Where(p => p.Key.Car == i).OrderBy(p => p.Key.Lap).ThenBy(p => p.Key.Gate)
                        .Select(p => $"L{p.Key.Lap}g{p.Key.Gate}x{p.Value}")
                );
                Console.WriteLine($"FIRST {models[i]}: gates={car.TotalCheckpoint}, {line}");
            }

            Console.WriteLine($"FIRST firstTry={firstTry}/{gateRuns}");
            Assert.IsTrue(gateRuns > 0, "No bot attempted an aircheck.");
            // Measured: ~50% without the entry sweep, ~60% with it, over ~14-20 launches; small samples swing
            // several launches, so the bar only guards against a clear regression.
            Assert.IsTrue(firstTry * 100 >= gateRuns * 35, $"Too many airchecks needed several tries: {firstTry}/{gateRuns}.");
        }
        finally
        {
            foreach (var model in models)
                BackendGameSparker.dynamic_models.Remove(prefix + model);

            try
            {
                game?.End();
            }
            finally
            {
                plugin.Unload();
            }
        }
    }

    [TestMethod, DoNotParallelize]
    public void NavigationWasting_KingOptsIntoWastingInMixedRace()
    {
        TheVFS.VFS.MountDirectory(AppContext.BaseDirectory);
        CarPhysicsRampTests.Init(null!);
        string[] models = ["formula7", "king", "radicalone", "koolkat"];
        var prefix = $"sandbox-test/kingw-{Guid.NewGuid():N}/";
        var plugin = NFMWorldLibrary.Gamemodes.DotNet.GamemodePlugin.Load("nfmm/pvp", "data/gamemodes/nfmm/pvp/gamemode.dll");
        Assert.IsNotNull(plugin);
        BaseClientGamemode? game = null;

        try
        {
            var roster = new ClientSidePlayerInfo[models.Length];

            for (var i = 0; i < roster.Length; i++)
            {
                var rad = RadParser.ParseRad(
                    TheVFS.VFS.ReadAllText($"data/models/nfmm/cars/{models[i]}.rad"),
                    "nfmm/" + models[i]
                );
                BackendGameSparker.dynamic_models.Add(prefix + models[i], (0, rad));
                roster[i] = new ClientSidePlayerInfo
                {
                    Id = Guid.NewGuid(), PlayerName = models[i], CarName = prefix + models[i],
                    IsClientPlayer = i == 0, IsBot = i != 0, Color = default
                };
            }

            var stage = MakeEvilClownStage();
            game = plugin.CreateClient(
                new ClientGamemodeParameters { Players = roster },
                new StubContext(initialStage: stage),
                new Dictionary<string, object> { ["constraint"] = "both" }
            );
            game.Begin();
            var go = plugin.Assembly.GetExportedTypes().Single(t => t.Name == "CountdownGoEvent");
            game.OnServerEvent(TightPack.TightPackSerializer.SerializeUntyped(go.BaseType!, Activator.CreateInstance(go)));
            var intercepting = false;
            var lastTarget = "";

            for (var tick = 0; tick < 1500; tick++)
            {
                game.GameTick();
                FrameTrace.ClearMessages();

                if (stage.Navigation.Snapshots.TryGetValue(1, out var s))
                {
                    lastTarget = s.Target ?? "";
                    intercepting |= lastTarget.StartsWith("intercept") || lastTarget.Contains("launch");
                }
            }

            Console.WriteLine($"KING target={lastTarget}");
            Assert.IsTrue(intercepting, "King raced instead of wasting.");
            foreach (var other in new[] { 2, 3 })
                Assert.IsFalse(
                    stage.Navigation.Snapshots.TryGetValue(other, out var o)
                    && (o.Target ?? "").StartsWith("intercept"),
                    "A fast racer opted into wasting."
                );
        }
        finally
        {
            foreach (var model in models)
                BackendGameSparker.dynamic_models.Remove(prefix + model);

            try
            {
                game?.End();
            }
            finally
            {
                plugin.Unload();
            }
        }
    }

    [TestMethod, DoNotParallelize]
    public void NavigationWasting_MasheenInBothConstraint()
    {
        TheVFS.VFS.MountDirectory(AppContext.BaseDirectory);
        CarPhysicsRampTests.Init(null!);
        // Hits in one race swing between 3 and 27 with the grid, so the bar is an average.
        string[][] grids =
        [
            ["koolkat", "masheen", "radicalone", "audir8", "leadoxide"],
            ["leadoxide", "masheen", "koolkat", "radicalone", "audir8"],
            ["audir8", "masheen", "leadoxide", "koolkat", "radicalone"],
            ["formula7", "masheen", "lescrab", "policecops", "maxrevenge"]
        ];
        var credited = 0;
        var aimed = 0;

        foreach (var grid in grids)
        {
            var hits = RunMasheenHunt(grid);
            credited += hits.Credited;
            aimed += hits.Aimed;
        }

        Assert.IsTrue(credited >= 8 * grids.Length, $"Masheen did not ram opponents with intent: {credited} credited hits.");
        Assert.IsTrue(aimed >= 8 * grids.Length, $"Masheen's hits were mostly incidental: {aimed}/{credited} aimed.");
    }

    private static (int Credited, int Aimed) RunMasheenHunt(string[] models)
    {
        var prefix = $"sandbox-test/masheen-{Guid.NewGuid():N}/";
        var plugin = NFMWorldLibrary.Gamemodes.DotNet.GamemodePlugin.Load("nfmm/pvp", "data/gamemodes/nfmm/pvp/gamemode.dll");
        Assert.IsNotNull(plugin);
        BaseClientGamemode? game = null;

        try
        {
            var roster = new ClientSidePlayerInfo[models.Length];

            for (var i = 0; i < roster.Length; i++)
            {
                var rad = RadParser.ParseRad(
                    TheVFS.VFS.ReadAllText($"data/models/nfmm/cars/{models[i]}.rad"),
                    "nfmm/" + models[i]
                );
                BackendGameSparker.dynamic_models.Add(prefix + models[i], (0, rad));
                roster[i] = new ClientSidePlayerInfo
                {
                    Id = Guid.NewGuid(), PlayerName = models[i], CarName = prefix + models[i],
                    IsClientPlayer = i == 0, IsBot = true, Color = default
                };
            }

            var stage = MakeEvilClownStage();
            game = plugin.CreateClient(
                new ClientGamemodeParameters { Players = roster },
                new StubContext(initialStage: stage),
                new Dictionary<string, object> { ["constraint"] = "both" }
            );
            game.Begin();
            var go = plugin.Assembly.GetExportedTypes().Single(t => t.Name == "CountdownGoEvent");
            game.OnServerEvent(TightPack.TightPackSerializer.SerializeUntyped(go.BaseType!, Activator.CreateInstance(go)));
            var waster = game.Players[1].Car!;
            var lastPerDamage = new int[models.Length];
            var creditedHits = 0;
            var aimedHits = 0;
            var stunts = 0;
            var prevPosX = new double[models.Length];
            var prevPosZ = new double[models.Length];
            var prevNose = waster.CarPhysics.NoseDirection;
            var start = (X: (double)waster.Position.X, Z: (double)waster.Position.Z);
            var moved = 0;
            var idle = 0;
            var longestIdle = 0;
            var lastTarget = "";
            var targetChanges = 0;

            for (var tick = 0; tick < 14000
                 && !waster.Wasted
                 && game.Players.Count(p => p.Car is { Wasted: false }) > 1; tick++)
            {
                for (var i = 0; i < models.Length; i++)
                {
                    var pc = game.Players[i].Car!;
                    prevPosX[i] = (double)pc.Position.X;
                    prevPosZ[i] = (double)pc.Position.Z;
                }

                prevNose = waster.CarPhysics.NoseDirection;
                game.GameTick();
                FrameTrace.ClearMessages();
                if (!waster.CarPhysics.Mtouch && waster.CarPhysics.StuntState != 0)
                    stunts++;

                if (stage.Navigation.Snapshots.TryGetValue(1, out var ts) && ts.Target != lastTarget)
                {
                    lastTarget = ts.Target;
                    targetChanges++;
                }

                for (var i = 0; i < models.Length; i++)
                {
                    var c = game.Players[i].Car!;

                    if (i == 1)
                        continue;

                    if (c.CarPhysics.DamagePoints > lastPerDamage[i] + 50
                        && c.CarPhysics.LastDamageFrom == waster.CarPhysics.Im)
                    {
                        creditedHits++;
                        var nx = (double)prevNose.X;
                        var nz = (double)prevNose.Z;
                        var vx = prevPosX[i] - prevPosX[1];
                        var vz = prevPosZ[i] - prevPosZ[1];
                        var nl = Math.Sqrt(nx * nx + nz * nz);
                        var vl = Math.Sqrt(vx * vx + vz * vz);
                        var aligned = nl > 1e-6 && vl > 1e-6 && (nx * vx + nz * vz) / (nl * vl) >= 0.5;
                        var snapTarget = stage.Navigation.Snapshots.TryGetValue(1, out var asnap) ? asnap.Target : "";
                        if (aligned && snapTarget == $"intercept {i}")
                            aimedHits++;
                    }

                    lastPerDamage[i] = c.CarPhysics.DamagePoints;
                }

                if (Math.Abs((double)waster.CarPhysics.Speed) > 20)
                    moved++;
                idle = tick > 250 && Math.Abs((double)waster.CarPhysics.Speed) < 5 ? idle + 1 : 0;
                longestIdle = Math.Max(longestIdle, idle);
            }

            var movedDistance = Math.Sqrt(
                Math.Pow((double)waster.Position.X - start.X, 2) + Math.Pow((double)waster.Position.Z - start.Z, 2)
            );
            Console.WriteLine(
                $"MASHEEN both: moved={movedDistance:0}, activeTicks={moved}, idle={longestIdle}, "
                + $"credited={creditedHits}, aimed={aimedHits}, stunts={stunts}, targetChanges={targetChanges}, wasted={waster.Wasted}"
            );
            Assert.IsTrue(movedDistance > 2000 && moved > 3000, "Masheen did not hunt across the stage.");
            Assert.IsTrue(longestIdle < 126, "Masheen sat idle while hunting.");
            Assert.IsTrue(targetChanges <= 40, $"Masheen's target churned: {targetChanges} changes.");
            Assert.AreEqual(0, stunts, "Masheen has too little air control to perform stunts.");

            return (creditedHits, aimedHits);
        }
        finally
        {
            foreach (var model in models)
                BackendGameSparker.dynamic_models.Remove(prefix + model);

            try
            {
                game?.End();
            }
            finally
            {
                plugin.Unload();
            }
        }
    }

    [TestMethod, DoNotParallelize]
    public void NavigationWasting_KingInBothConstraint()
    {
        TheVFS.VFS.MountDirectory(AppContext.BaseDirectory);
        CarPhysicsRampTests.Init(null!);
        string[] models = ["koolkat", "king", "masheen", "radicalone", "audir8", "leadoxide"];
        var prefix = $"sandbox-test/kingb-{Guid.NewGuid():N}/";
        var plugin = NFMWorldLibrary.Gamemodes.DotNet.GamemodePlugin.Load("nfmm/pvp", "data/gamemodes/nfmm/pvp/gamemode.dll");
        Assert.IsNotNull(plugin);
        BaseClientGamemode? game = null;

        try
        {
            var roster = new ClientSidePlayerInfo[models.Length];

            for (var i = 0; i < roster.Length; i++)
            {
                var rad = RadParser.ParseRad(
                    TheVFS.VFS.ReadAllText($"data/models/nfmm/cars/{models[i]}.rad"),
                    "nfmm/" + models[i]
                );
                BackendGameSparker.dynamic_models.Add(prefix + models[i], (0, rad));
                roster[i] = new ClientSidePlayerInfo
                {
                    Id = Guid.NewGuid(), PlayerName = models[i], CarName = prefix + models[i],
                    IsClientPlayer = i == 0, IsBot = true, Color = default
                };
            }

            var stage = MakeEvilClownStage();
            game = plugin.CreateClient(
                new ClientGamemodeParameters { Players = roster },
                new StubContext(initialStage: stage),
                new Dictionary<string, object> { ["constraint"] = "both" }
            );
            game.Begin();
            var go = plugin.Assembly.GetExportedTypes().Single(t => t.Name == "CountdownGoEvent");
            game.OnServerEvent(TightPack.TightPackSerializer.SerializeUntyped(go.BaseType!, Activator.CreateInstance(go)));
            var waster = game.Players[1].Car!;
            var lastPerDamage = new int[models.Length];
            var creditedHits = 0;
            var aimedHits = 0;
            var stunts = 0;
            var prevPosX = new double[models.Length];
            var prevPosZ = new double[models.Length];
            var prevNose = waster.CarPhysics.NoseDirection;
            var start = (X: (double)waster.Position.X, Z: (double)waster.Position.Z);
            var moved = 0;
            var idle = 0;
            var longestIdle = 0;
            var lastTarget = "";
            var targetChanges = 0;

            for (var tick = 0; tick < 12000
                 && !waster.Wasted
                 && game.Players.Count(p => p.Car is { Wasted: false }) > 1; tick++)
            {
                for (var i = 0; i < models.Length; i++)
                {
                    var pc = game.Players[i].Car!;
                    prevPosX[i] = (double)pc.Position.X;
                    prevPosZ[i] = (double)pc.Position.Z;
                }

                prevNose = waster.CarPhysics.NoseDirection;
                game.GameTick();
                FrameTrace.ClearMessages();
                if (!waster.CarPhysics.Mtouch && waster.CarPhysics.StuntState != 0)
                    stunts++;

                if (stage.Navigation.Snapshots.TryGetValue(1, out var ts) && ts.Target != lastTarget)
                {
                    lastTarget = ts.Target;
                    targetChanges++;
                }

                for (var i = 0; i < models.Length; i++)
                {
                    var c = game.Players[i].Car!;

                    if (i == 1)
                        continue;

                    if (c.CarPhysics.DamagePoints > lastPerDamage[i] + 50
                        && c.CarPhysics.LastDamageFrom == waster.CarPhysics.Im)
                    {
                        creditedHits++;
                        var nx = (double)prevNose.X;
                        var nz = (double)prevNose.Z;
                        var vx = prevPosX[i] - prevPosX[1];
                        var vz = prevPosZ[i] - prevPosZ[1];
                        var nl = Math.Sqrt(nx * nx + nz * nz);
                        var vl = Math.Sqrt(vx * vx + vz * vz);
                        var aligned = nl > 1e-6 && vl > 1e-6 && (nx * vx + nz * vz) / (nl * vl) >= 0.5;
                        var snapTarget = stage.Navigation.Snapshots.TryGetValue(1, out var asnap) ? asnap.Target : "";
                        if (aligned && snapTarget == $"intercept {i}")
                            aimedHits++;
                    }

                    lastPerDamage[i] = c.CarPhysics.DamagePoints;
                }

                if (Math.Abs((double)waster.CarPhysics.Speed) > 20)
                    moved++;
                idle = tick > 250 && Math.Abs((double)waster.CarPhysics.Speed) < 5 ? idle + 1 : 0;
                longestIdle = Math.Max(longestIdle, idle);
            }

            var movedDistance = Math.Sqrt(
                Math.Pow((double)waster.Position.X - start.X, 2) + Math.Pow((double)waster.Position.Z - start.Z, 2)
            );
            Console.WriteLine(
                $"KING both: moved={movedDistance:0}, activeTicks={moved}, idle={longestIdle}, "
                + $"credited={creditedHits}, aimed={aimedHits}, stunts={stunts}, targetChanges={targetChanges}, wasted={waster.Wasted}"
            );
            Assert.IsTrue(movedDistance > 2000, "King did not hunt across the stage.");
            Assert.IsTrue(longestIdle < 126, $"King sat still while hunting: {longestIdle} ticks.");
            Assert.IsTrue(creditedHits >= 5, $"King did not ram opponents: {creditedHits} credited hits.");
            Assert.IsTrue(aimedHits >= 3, $"King's hits were mostly incidental: {aimedHits}/{creditedHits} aimed.");
            Assert.IsTrue(targetChanges <= 40, $"King's target churned: {targetChanges} changes.");
        }
        finally
        {
            foreach (var model in models)
                BackendGameSparker.dynamic_models.Remove(prefix + model);

            try
            {
                game?.End();
            }
            finally
            {
                plugin.Unload();
            }
        }
    }

    [TestMethod, DoNotParallelize]
    public void NavigationWasting_MasheenWastesOpponent()
    {
        TheVFS.VFS.MountDirectory(AppContext.BaseDirectory);
        CarPhysicsRampTests.Init(null!);
        string[] models = ["radicalone", "masheen", "audir8"];
        var prefix = $"sandbox-test/waste-{Guid.NewGuid():N}/";
        var plugin = NFMWorldLibrary.Gamemodes.DotNet.GamemodePlugin.Load("nfmm/pvp", "data/gamemodes/nfmm/pvp/gamemode.dll");
        Assert.IsNotNull(plugin);
        BaseClientGamemode? game = null;

        try
        {
            var roster = new ClientSidePlayerInfo[models.Length];

            for (var i = 0; i < roster.Length; i++)
            {
                var rad = RadParser.ParseRad(
                    TheVFS.VFS.ReadAllText($"data/models/nfmm/cars/{models[i]}.rad"),
                    "nfmm/" + models[i]
                );
                BackendGameSparker.dynamic_models.Add(prefix + models[i], (0, rad));
                roster[i] = new ClientSidePlayerInfo
                {
                    Id = Guid.NewGuid(), PlayerName = models[i], CarName = prefix + models[i],
                    IsClientPlayer = i == 0, IsBot = i != 0, Color = default
                };
            }

            var stage = MakeEvilClownStage();
            game = plugin.CreateClient(
                new ClientGamemodeParameters { Players = roster },
                new StubContext(initialStage: stage),
                new Dictionary<string, object> { ["constraint"] = "wasting" }
            );
            game.Begin();
            var go = plugin.Assembly.GetExportedTypes().Single(t => t.Name == "CountdownGoEvent");
            game.OnServerEvent(TightPack.TightPackSerializer.SerializeUntyped(go.BaseType!, Activator.CreateInstance(go)));
            var wasted = game.Players[2].Car!;
            var waster = game.Players[1].Car!;
            var start = (X: (double)waster.Position.X, Z: (double)waster.Position.Z);
            var movedTicks = 0;
            var closest = double.MaxValue;
            var peakDamage = 0;
            var idle = 0;
            var longestIdle = 0;
            var hits = 0;
            var lastWastedDamage = 0;
            var lastHumanDamage = 0;
            var human = game.Players[0].Car!;

            for (var tick = 0; tick < 12000 && !wasted.Wasted && !human.Wasted; tick++)
            {
                game.GameTick();
                FrameTrace.ClearMessages();
                var d = Math.Sqrt(
                    Math.Pow((double)(waster.Position.X - wasted.Position.X), 2)
                    + Math.Pow((double)(waster.Position.Z - wasted.Position.Z), 2)
                );
                if (Math.Abs((double)waster.CarPhysics.Speed) > 20)
                    movedTicks++;
                idle = tick > 250 && Math.Abs((double)waster.CarPhysics.Speed) < 5 ? idle + 1 : 0;
                longestIdle = Math.Max(longestIdle, idle);
                closest = Math.Min(closest, d);

                if (wasted.CarPhysics.DamagePoints > lastWastedDamage + 40
                    && wasted.CarPhysics.LastDamageFrom == waster.CarPhysics.Im)
                    hits++;
                lastWastedDamage = wasted.CarPhysics.DamagePoints;
                if (human.CarPhysics.DamagePoints > lastHumanDamage + 40
                    && human.CarPhysics.LastDamageFrom == waster.CarPhysics.Im)
                    hits++;
                lastHumanDamage = human.CarPhysics.DamagePoints;
                var damage = human.CarPhysics.DamagePoints + wasted.CarPhysics.DamagePoints;
                peakDamage = Math.Max(peakDamage, damage);
            }

            var movedDistance = Math.Sqrt(
                Math.Pow((double)waster.Position.X - start.X, 2) + Math.Pow((double)waster.Position.Z - start.Z, 2)
            );
            Console
                .WriteLine(
                    $"WASTE moved={movedDistance:0}, activeTicks={movedTicks}, idle={longestIdle}, hits={hits}, closest={closest:0}, damage={peakDamage}, wasted={wasted.Wasted}"
                );
            Assert.IsTrue(movedTicks > 100 && movedDistance > 200, "Masheen did not drive.");
            Assert.IsTrue(longestIdle < 126, "Masheen sat idle while hunting.");
            Assert.IsTrue(hits >= 2, $"Masheen did not deliberately ram an opponent: {hits} credited hits.");
        }
        finally
        {
            foreach (var model in models)
                BackendGameSparker.dynamic_models.Remove(prefix + model);

            try
            {
                game?.End();
            }
            finally
            {
                plugin.Unload();
            }
        }
    }

    [TestMethod, DoNotParallelize]
    public void NavigationWasting_MasheenRamsStationaryTarget()
    {
        TheVFS.VFS.MountDirectory(AppContext.BaseDirectory);
        CarPhysicsRampTests.Init(null!);
        string[] models = ["radicalone", "masheen"];
        var prefix = $"sandbox-test/ram-{Guid.NewGuid():N}/";
        var plugin = NFMWorldLibrary.Gamemodes.DotNet.GamemodePlugin.Load("nfmm/pvp", "data/gamemodes/nfmm/pvp/gamemode.dll");
        Assert.IsNotNull(plugin);
        BaseClientGamemode? game = null;

        try
        {
            var roster = new ClientSidePlayerInfo[models.Length];

            for (var i = 0; i < roster.Length; i++)
            {
                var rad = RadParser.ParseRad(
                    TheVFS.VFS.ReadAllText($"data/models/nfmm/cars/{models[i]}.rad"),
                    "nfmm/" + models[i]
                );
                BackendGameSparker.dynamic_models.Add(prefix + models[i], (0, rad));
                roster[i] = new ClientSidePlayerInfo
                {
                    Id = Guid.NewGuid(), PlayerName = models[i], CarName = prefix + models[i],
                    IsClientPlayer = i == 0, IsBot = i != 0, Color = default
                };
            }

            game = plugin.CreateClient(
                new ClientGamemodeParameters { Players = roster },
                new StubContext(initialStage: MakeEvilClownStage()),
                new Dictionary<string, object> { ["constraint"] = "wasting" }
            );
            game.Begin();
            var go = plugin.Assembly.GetExportedTypes().Single(t => t.Name == "CountdownGoEvent");
            game.OnServerEvent(TightPack.TightPackSerializer.SerializeUntyped(go.BaseType!, Activator.CreateInstance(go)));
            var target = game.Players[0].Car!;
            var waster = game.Players[1].Car!;
            var top = (double)waster.Stats.Swits[2];
            var impactSpeeds = new List<double>();
            var lastDamage = 0;
            var sweep = 0.0;
            var maxSweep = 0.0;
            double? lastBearing = null;

            for (var tick = 0; tick < 4000 && !target.Wasted; tick++)
            {
                var prevSpeed = Math.Abs((double)waster.CarPhysics.Speed);
                game.GameTick();
                FrameTrace.ClearMessages();
                var dx = (double)(waster.Position.X - target.Position.X);
                var dz = (double)(waster.Position.Z - target.Position.Z);

                if (Math.Sqrt(dx * dx + dz * dz) < 3000)
                {
                    var bearing = Math.Atan2(dz, dx) * 180 / Math.PI;

                    if (lastBearing is { } lb)
                    {
                        var d = bearing - lb;
                        while (d > 180)
                            d -= 360;
                        while (d < -180)
                            d += 360;
                        sweep += d;
                        maxSweep = Math.Max(maxSweep, Math.Abs(sweep));
                    }

                    lastBearing = bearing;
                }
                else
                    lastBearing = null;

                if (target.CarPhysics.DamagePoints > lastDamage + 40 && target.CarPhysics.LastDamageFrom == waster.CarPhysics.Im)
                {
                    impactSpeeds.Add(prevSpeed);
                    sweep = 0;
                }

                lastDamage = target.CarPhysics.DamagePoints;
            }

            impactSpeeds.Sort();
            var median = impactSpeeds.Count > 0 ? impactSpeeds[impactSpeeds.Count / 2] : 0;
            Console.WriteLine(
                $"RAM hits={impactSpeeds.Count} speeds=[{string.Join(",", impactSpeeds.Select(s => s.ToString("0")))}] top={top:0} maxSweep={maxSweep:0} wasted={target.Wasted}"
            );
            Assert.IsTrue(impactSpeeds.Count >= 2, $"Masheen landed {impactSpeeds.Count} hits on a stationary car.");
            Assert.IsTrue(maxSweep < 540, $"Masheen circled the target ({maxSweep:0} degrees) without hitting it.");
            Assert.IsTrue(median >= top * 0.5, $"Median impact speed {median:0} is under half of top speed {top:0}.");
        }
        finally
        {
            foreach (var model in models)
                BackendGameSparker.dynamic_models.Remove(prefix + model);

            try
            {
                game?.End();
            }
            finally
            {
                plugin.Unload();
            }
        }
    }

    [TestMethod, DoNotParallelize]
    public void NavigationFreePlay_MixedGridTakesRampAndContinuesToGate()
    {
        CarPhysicsRampTests.Init(null!);
        string[] models = ["koolkat", "radicalone", "2000tornados", "audir8", "formula7", "maxrevenge", "leadoxide"];
        var prefix = $"sandbox-test/freeplay-{Guid.NewGuid():N}/";
        var names = models.Select(model => prefix + model).ToArray();
        var plugin = Load("classic")!;
        DrivingGamemode? game = null;

        try
        {
            for (var i = 0; i < names.Length; i++)
            {
                var rad = RadParser.ParseRad(
                    TheVFS.VFS.ReadAllText($"data/models/nfmm/cars/{models[i]}.rad"),
                    "nfmm/" + models[i]
                );
                BackendGameSparker.dynamic_models.Add(names[i], (0, rad));
            }

            var lines = new List<string>();
            for (var z = 0; z <= 56000; z += 5600)
                lines.Add($"set(nfmm/road,0,{z},0)p");
            lines.Add("set(nfmm/takeoff,0,30000,0)pr");
            lines.Add("chk(42,0,52000,0)");
            lines.Add("chk(42,0,65000,0)");
            lines.AddRange(["maxl(3,-20000,0)", "maxr(3,20000,0)", "maxb(3,-20000,0)", "maxt(3,70000,0)"]);
            var stage = new BackendStage("mixed-grid", StageLoader.FromLines("mixed-grid", lines));
            game = new DrivingGamemode(
                stage,
                names[0],
                names.Length - 1,
                names[1..],
                "nfmm/pvp",
                new()
                {
                    ["constraint"] = "both"
                }
            );
            game.Begin();
            var airborne = new bool[names.Length];
            var peak = new double[names.Length];
            var awarded = new bool[names.Length];
            var passed = new bool[names.Length];
            var finished = 0;

            for (var i = 0; i < names.Length; i++)
            {
                var slot = i;
                var car = game.Players[i].Car!;
                car.PlaceAt(stage.GetStartTransform(i, names.Length));
                car.CarPhysics.PowerUp += (_, power) =>
                {
                    if (airborne[slot] && power > 0)
                        awarded[slot] = true;
                };
            }

            for (var tick = 0; tick < 2400 && finished < names.Length - 1; tick++)
            {
                game.GameTick();
                FrameTrace.ClearMessages();

                for (var i = 1; i < names.Length; i++)
                {
                    var car = game.Players[i].Car!;

                    if (car.TotalCheckpoint > 0)
                        continue;
                    if (car.Position.Z < 26000)
                        peak[i] = Math.Max(peak[i], (double)car.CarPhysics.Speed / NavigationProbe.AvailableTopSpeed(car));
                    if (car.Position.Z > 30000 && car.Position.Y < -500)
                        airborne[i] = true;
                    if (car.Position.Z > 36000)
                        passed[i] = true;
                    if (passed[i])
                        Assert.IsTrue(car.Position.Z > 30000, $"{models[i]} returned to the ramp before clearing the gate");
                    CheckPointHelper.HandleCheckPoint(stage, car);
                    if (car.TotalCheckpoint > 0)
                        finished++;
                }
            }

            var progress = string.Join(
                ", ",
                Enumerable.Range(1, names.Length - 1)
                    .Select(
                        i => $"{models[i]}: peak={peak[i]:P0}, flew={airborne[i]}, stunt={awarded[i]}, gates={game.Players[i].Car!.TotalCheckpoint}"
                    )
            );
            Console.WriteLine(progress);
            Assert.IsTrue(peak.Count(speed => speed >= 0.9) >= 4, progress);
            Assert.IsTrue(airborne.Any(flew => flew), progress);
            Assert.IsTrue(awarded.Count(scored => scored) * 2 >= airborne.Count(flew => flew), progress);
            Assert.AreEqual(names.Length - 1, finished, progress);
        }
        finally
        {
            foreach (var name in names)
                BackendGameSparker.dynamic_models.Remove(name);
            game?.End();
            plugin.Unload();
        }
    }

    private void RunEvilClownCourse(
        int targetTotal,
        bool requireLap,
        int maxTicks,
        double spawnShiftX = 0,
        double spawnShiftZ = 0,
        double spawnYawDeg = 0,
        double spawnSpread = 1,
        bool allBots = false,
        string carModel = "data/models/nfmm/cars/radicalone.rad",
        int minLaps = 1
    )
    {
        TheVFS.VFS.MountDirectory(AppContext.BaseDirectory);
        CarPhysicsRampTests.Init(null!);
        var plugin = Load("classic")!;
        DrivingGamemode? gamemode = null;
        var carName = $"sandbox-test/diag5-{Guid.NewGuid():N}";

        try
        {
            var carKey = Path.GetFileNameWithoutExtension(carModel);
            var carRad = RadParser.ParseRad(TheVFS.VFS.ReadAllText(carModel), "nfmm/" + carKey);
            BackendGameSparker.dynamic_models.Add(carName, (0, carRad));
            var text = TheVFS.VFS.ReadAllText("data/stages/mp/evil_clown.txt");
            var stage = new BackendStage("diag-clownlap", StageLoader.FromLines("diag-clownlap", text.Split('\n')));
            gamemode = new DrivingGamemode(stage, carName, bots: 4);
            gamemode.Begin();
            stage.Navigation.WarmUpBlocking();

            for (var pi = 0; pi < gamemode.Players.Count; pi++)
            {
                var start = stage.GetStartTransform(pi, gamemode.Players.Count);
                if (spawnShiftX != 0 || spawnShiftZ != 0 || spawnYawDeg != 0 || spawnSpread != 1)
                    start = OffsetStart(start, spawnShiftX, spawnShiftZ, spawnYawDeg, spawnSpread);
                gamemode.Players[pi].Car?.PlaceAt(start);
            }

            var gateCount = stage.Checkpoints.Count;
            Assert.AreEqual(8, gateCount, "Evil Clown fixture must contain eight checkpoints.");
            var botSlotBuffer = new int[gamemode.Players.Count];
            var botCount = 0;
            var playerIndex = 0;

            foreach (var player in gamemode.Players)
            {
                if (player.Info.IsBot && player.Car is not null)
                    botSlotBuffer[botCount++] = playerIndex;
                playerIndex++;
            }

            Assert.AreEqual(4, botCount, "Evil Clown fixture must contain four bot cars.");
            var botSlots = botSlotBuffer.Take(botCount).ToArray();
            var previousTotals = new int[gamemode.Players.Count];
            var gateTicks = new string[gamemode.Players.Count];
            var lastProgressTick = new int[gamemode.Players.Count];
            System.Array.Fill(lastProgressTick, -1);

            foreach (var slot in botSlots)
            {
                gateTicks[slot] = "";
                previousTotals[slot] = gamemode.Players[slot].Car!.TotalCheckpoint;
                Assert.AreEqual(0, previousTotals[slot], "Bot slot " + slot + " did not start at checkpoint zero.");
            }

            var completed = new bool[gamemode.Players.Count];
            var finishTick = new int[gamemode.Players.Count];
            System.Array.Fill(finishTick, -1);
            var completionCount = 0;
            var doneLap = false;
            var winningSlot = -1;
            var invalidTransition = "";
            var finalTick = -1;

            for (var tick = 0; tick < maxTicks && !doneLap && invalidTransition.Length == 0; tick++)
            {
                gamemode.GameTick();
                finalTick = tick;

                foreach (var p in gamemode.Players)

                    if (p.Car is { } c && !c.Wasted)
                    {
                        CheckPointHelper.HandleCheckPoint(stage, c);
                        FixHoopHelper.HandleFixHoops(stage, c);
                    }

                FrameTrace.ClearMessages();

                foreach (var slot in botSlots)
                {
                    var car = gamemode.Players[slot].Car!;
                    var previous = previousTotals[slot];
                    var total = car.TotalCheckpoint;

                    if (previous > total || total > previous + 1)
                    {
                        invalidTransition = "Bot slot " + slot + " moved " + previous + " -> " + total + " at tick " + tick + ".";

                        break;
                    }

                    if (total == previous + 1)
                    {
                        gateTicks[slot] = gateTicks[slot].Length == 0 ? tick.ToString() : gateTicks[slot] + "," + tick;
                        lastProgressTick[slot] = tick;
                    }

                    previousTotals[slot] = total;
                    var reachedTarget = total >= targetTotal && (!requireLap || car.CurrentLap >= minLaps);

                    if (reachedTarget && !completed[slot])
                    {
                        completed[slot] = true;
                        finishTick[slot] = tick;
                        completionCount++;
                        if (winningSlot < 0)
                            winningSlot = slot;

                        if (!allBots)
                        {
                            doneLap = true;

                            break;
                        }
                    }
                }

                if (allBots && invalidTransition.Length == 0 && completionCount == botCount)
                    doneLap = true;
            }

            var totals = string.Join(",", botSlots.Select(slot => slot + ":" + gamemode.Players[slot].Car!.TotalCheckpoint));
            var gateSummary = string.Join(
                " ",
                botSlots.Select(slot => "slot" + slot + "=[" + gateTicks[slot] + "] last=" + lastProgressTick[slot])
            );
            var finishSummary = string.Join(" ", botSlots.Select(slot => "slot" + slot + "=" + finishTick[slot]));
            Assert.IsTrue(invalidTransition.Length == 0, invalidTransition);
            Assert.IsTrue(doneLap, allBots
                ? $"Only {completionCount}/{botCount} bots reached checkpoint target {targetTotal}{(requireLap ? " and one lap" : "")} by tick {finalTick}; finish=[{finishSummary}]; totals [{totals}]; gates {gateSummary}."
                : $"No bot reached checkpoint target {targetTotal}{(requireLap ? " and one lap" : "")} by tick {finalTick}; totals [{totals}]; gates {gateSummary}.");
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

    private static StartTransform OffsetStart(StartTransform start, double shiftX, double shiftZ, double yawDeg, double spread)
    {
        var baseYaw = (double)start.Rotation.Xz.Degrees;

        return new StartTransform(
            new f64Vector3(
                (fix64)((double)start.Position.X * spread + shiftX),
                start.Position.Y,
                (fix64)((double)start.Position.Z * spread + shiftZ)
            ),
            new f64Euler(f64AngleSingle.FromDegrees((fix64)(baseYaw + yawDeg)), default, default)
        );
    }
}
