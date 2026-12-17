using NFMWorldLibrary.Navigation;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NFMWorldLibrary;
using NFMWorldLibrary.Backend;
using NFMWorldLibrary.Helpers;
using NFMWorldLibrary.Rad;

namespace NFMWorld.Library.Test;

public partial class AiPluginTests
{
    // Reproduces the pre-net lap run 1 freeze: bots pinned at low speed against the
    // west/SW outer wall (-43350,-15152 c4 / -43328,-14712 c5), speed 6-13, searches
    // cycling, recovery never achieving measured escape. Unlike WallCornerImpact this
    // has no injected wheel momentum, so the car must escape from a cold wall pin.
    [TestMethod]
    [DoNotParallelize]
    public void NavigationApproach_WestWallWedge()
    {
        CarPhysicsRampTests.Init(null!);
        var carRad = RadParser.ParseRad(TheVFS.VFS.ReadAllText("data/models/nfmm/cars/radicalone.rad"), "nfmm/radicalone");
        var carName = $"sandbox-test/navwestwedge-{Guid.NewGuid():N}";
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
                    $"{tick}:{(double)c2.Position.X:0},{(double)c2.Position.Z:0}@{c2.TotalCheckpoint} sp={(double)c2.CarPhysics.Speed:0} pw={(int)(double)c2.CarPhysics.Power} st={snw?.Status} tg={snw?.Target} rs={snw?.RejectionReason} searches={snw?.SearchStarts} route={snw?.Route.Length}"
                );
                }

                if (tick != 0 || gm.Players[1].Car is not { } car)
                    return;
                // West outer wall x=-43569; yaw 90 nose points -X (into the wall). Checkpoint 4.
                PlaceCar(car, -43350, -15152, 90, 4);
            }
        );
        var moved = Math.Sqrt(
            Math.Pow((double)result.BotFinalPos.X + 43350, 2) + Math.Pow((double)result.BotFinalPos.Z + 15152, 2)
        );
        Assert.IsTrue(
            moved > 3000 || result.BotTotalCheckpoint > 4,
            $"west-wall bot neither escaped nor progressed (moved {moved:0} total {result.BotTotalCheckpoint}) traj [{string.Join(" ", traj)}]: {result.FailureHint}"
        );
    }
}
