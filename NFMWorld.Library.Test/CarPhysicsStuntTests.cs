using NFMWorld.Sentry;
using NFMWorldLibrary;
using NFMWorldLibrary.Backend;
using NFMWorldLibrary.Rad;

namespace NFMWorld.Library.Test;

[TestClass]
public class CarPhysicsStuntTests
{
    // BackendCar.Drive opens a Sentry transaction, and nothing else in this suite initializes it.
    [ClassInitialize]
    public static void Init(TestContext _)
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

        TheVFS.VFS.MountDirectory(AppContext.BaseDirectory);
    }

    private static double RollAfterHoldingRight(sbyte stuntState)
    {
        var rad = RadParser.ParseRad(TheVFS.VFS.ReadAllText("data/models/nfmm/cars/2000tornados.rad"), "2000tornados");
        var stage = new BackendStage("stunt-test", new StageLoader(), throwOnError: true);
        var car = new BackendCar(rad, 0, 0, 0, isClientPlayer: false);
        ContO conto = car;
        conto.Y = -3000;
        car.Drive(stage);
        car.CarPhysics.StuntState = stuntState;
        car.Control.Right = true;

        // Ten original frames.
        for (var tick = 0; tick < 10 * Physics.OriginalTicksPerNewTick; tick++)
            car.Drive(stage);

        return (double)car.CarPhysics.TotalStuntXy;
    }

    /// <summary>
    /// A stunt whose wheels touched the ground (state -1) keeps air control once it bounces back
    /// up, and the original starts that control with the same kick as a fresh stunt. Scaling the
    /// kick by the tick rate made a bounce-then-roll tabletop need a much longer roll.
    /// </summary>
    [TestMethod]
    public void Drive_RollAfterGroundTouch_TurnsAsFastAsAFreshStunt()
    {
        var fresh = RollAfterHoldingRight(2);
        var touched = RollAfterHoldingRight(-1);

        Assert.IsTrue(fresh > 135, $"a fresh stunt should pass the tabletop threshold: {fresh}");
        Assert.AreEqual(fresh, touched, 0.5, "a ground-touched stunt must roll as fast as a fresh one");
    }
}
