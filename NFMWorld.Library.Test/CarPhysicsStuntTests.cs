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

    [TestMethod]
    [DataRow("right", -50, 30)]
    [DataRow("left", 50, 30)]
    [DataRow("up", -50, 45)]
    [DataRow("down", 50, 45)]
    public void Drive_BounceAfterOppositeCorrection_EarnsTabletopWithoutLosingCombo(string direction, int correction, int ticks)
    {
        var rad = RadParser.ParseRad(TheVFS.VFS.ReadAllText("data/models/nfmm/cars/2000tornados.rad"), "2000tornados");
        var stage = new BackendStage("stunt-bounce", new StageLoader(), throwOnError: true);
        var roll = direction is "right" or "left";

        BackendCar Bounce(int prior)
        {
            var car = new BackendCar(rad, 0, 0, 0, isClientPlayer: false);
            for (var tick = 0; tick < 8; tick++)
                car.Drive(stage);
            var physics = car.CarPhysics;
            Assert.IsTrue(physics.Mtouch);
            if (roll)
                physics.TotalStuntXy = prior;
            else
                physics.TotalStuntZy = prior;
            physics.TabletopCounter = 1;
            physics.AddImpulse(0, -100, 0);
            car.Drive(stage);
            Assert.IsFalse(physics.Wtouch);
            car.Control.Handb = true;
            car.Control.Right = direction == "right";
            car.Control.Left = direction == "left";
            car.Control.Up = direction == "up";
            car.Control.Down = direction == "down";

            return car;
        }

        bool Tabletop(CarPhysics physics) => direction switch
        {
            "up" => physics.ForwardTabletop,
            "down" => physics.BackwardsTabletop,
            _ => physics.RightTabletop
        };

        double Total(CarPhysics physics) => (double)(roll ? physics.TotalStuntXy : physics.TotalStuntZy);

        var fresh = Bounce(0);
        var corrected = Bounce(correction);

        for (var tick = 0; tick < ticks; tick++)
        {
            FrameTrace.ClearMessages();
            fresh.Drive(stage);
            corrected.Drive(stage);
            if (tick == ticks / 2)
                Assert.IsFalse(Tabletop(corrected.CarPhysics), "the takeoff still needs the normal tabletop angle");
        }

        Assert.IsTrue(Tabletop(fresh.CarPhysics), "the input must complete a tabletop from a fresh takeoff");
        Assert.IsTrue(Tabletop(corrected.CarPhysics), "the previous leg's opposite correction must not delay the tabletop");
        Assert.IsTrue(Math.Abs(Total(corrected.CarPhysics)) < 135, "the combo's signed total alone must not qualify");
        Assert.AreEqual(
            correction,
            Total(corrected.CarPhysics) - Total(fresh.CarPhysics),
            0.01,
            "the prior rotation must remain in the combo total"
        );
    }
}
