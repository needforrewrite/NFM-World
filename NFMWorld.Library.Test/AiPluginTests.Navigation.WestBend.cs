using NFMWorldLibrary.Navigation;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NFMWorldLibrary;
using NFMWorldLibrary.Backend;
using NFMWorldLibrary.Helpers;
using NFMWorldLibrary.Rad;

namespace NFMWorld.Library.Test;

public partial class AiPluginTests
{
    // Ground-truth gate3->gate4 corridor from the human replay (lap0 t1259-1710):
    // after gate3 (-37100,-2800) the road bends EAST at an interior corner around
    // x~-37000, z~-5300..-6800 and runs to gate4 (-9644,-4550). The pre-net lap run 1
    // bot overshot this bend ~8300 south and ~6000 west to the outer SW map corner
    // (-43350,-15152) and froze. Raw displacement is not progress: moving southwest
    // to the outer wall must not satisfy the escape assertion.
    [TestMethod]
    [DoNotParallelize]
    public void NavigationApproach_WestBendToGate4()
    {
        CarPhysicsRampTests.Init(null!);
        var carRad = RadParser.ParseRad(TheVFS.VFS.ReadAllText("data/models/nfmm/cars/radicalone.rad"), "nfmm/radicalone");
        var carName = $"sandbox-test/navwestbend-{Guid.NewGuid():N}";
        var traj = new List<string>();
        BackendStage? stageRef = null;
        var result = RunCourse(
            () => stageRef = MakeEvilClownStage(),
            carName,
            bots: 1,
            tickLimit: 12000,
            generated: true,
            carRad: carRad,
            onTick: (tick, gm) =>
            {
                if (gm.Players[1].Car is { } c2 && tick % 500 == 0)
                {
                    stageRef!.Navigation.Snapshots.TryGetValue(1, out var snb);
                    traj
                .Add(
                    $"{tick}:{(double)c2.Position.X:0},{(double)c2.Position.Z:0}@{c2.TotalCheckpoint} sp={(double)c2.CarPhysics.Speed:0} st={snb?.Status} tg={snb?.Target} rs={snb?.RejectionReason} searches={snb?.SearchStarts} route={snb?.Route.Length}"
                );
                }

                if (tick != 0 || gm.Players[1].Car is not { } car)
                    return;
                // Post-gate3 crossing, southbound (-Z, yaw 180), 4 cleared -> owed gate4.
                PlaceCar(car, -37737, -2519, 180, 4);
            }
        );
        var fx = (double)result.BotFinalPos.X;
        var fz = (double)result.BotFinalPos.Z;
        var reachedGate4 = result.BotTotalCheckpoint >= 5;
        // Human corridor runs east along z~-6700 to x~-9900. Require real eastward
        // progress; ending southwest at the outer wall is the measured freeze, not escape.
        var eastProgress = fx > -20000 && fz > -11000;
        Assert.IsTrue(
            reachedGate4 || eastProgress,
            $"west-bend bot failed gate3->4 corridor (total {result.BotTotalCheckpoint}, final {fx:0},{fz:0}, reachedGate4 {reachedGate4}) traj [{string.Join(" ", traj)}]: {result.FailureHint}"
        );
    }
}
