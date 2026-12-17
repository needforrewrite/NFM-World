using Microsoft.VisualStudio.TestTools.UnitTesting;
using NFMWorldLibrary;
using NFMWorldLibrary.Backend;
using NFMWorldLibrary.Backend.Gamemodes;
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
