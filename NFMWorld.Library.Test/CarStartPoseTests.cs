using FixedMathSharp;
using NFMWorld.Sentry;
using NFMWorldLibrary;
using NFMWorldLibrary.Backend;
using NFMWorldLibrary.FixedMath;
using NFMWorldLibrary.Rad;
using f64Vector3 = FixedMathSharp.Vector3d;
using fix64 = FixedMathSharp.Fixed64;

namespace NFMWorld.Library.Test;

/// <summary>
/// A car placed on an authored start seeds the physics' pitch/roll, so the first step does not
/// flatten the pose, and its physics keeps running without input.
/// </summary>
[TestClass]
public class CarStartPoseTests
{
    private static Rad3d? _rad;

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

    private static BackendCar CreateCar()
    {
        _rad ??= RadParser.ParseRad(TheVFS.VFS.ReadAllText("data/models/nfmm/cars/2000tornados.rad"), "2000tornados");
        var car = new BackendCar(_rad, 0, 0, 0, isClientPlayer: false);
        // The empty stage is all off-road; a road's traction is the harder case.
        car.CarPhysics.Stat = car.Stats = car.Stats with { OffRoadGrip = Fixed64.One };

        return car;
    }

    private static BackendStage CreateStage() => new("start-pose-test", new StageLoader(), throwOnError: true);

    private static StartTransform StartPose() => new(
        f64Vector3.FromDouble(0, World.Ground, -760),
        new f64Euler(
            f64AngleSingle.FromDegrees((fix64)30),
            f64AngleSingle.FromDegrees((fix64)12),
            f64AngleSingle.FromDegrees((fix64)(-15))
        )
    );

    [TestMethod]
    public void PlaceAt_SeedsThePhysicsTilt()
    {
        var car = CreateCar();
        car.PlaceAt(StartPose());

        Assert.AreEqual(30.0, (double)car.Rotation.Yaw.Degrees, 0.1, "yaw");
        Assert.AreEqual(12.0, (double)car.CarPhysics.Pzy, 0.1, "pitch");
        Assert.AreEqual(-15.0, (double)car.CarPhysics.Pxy, 0.1, "roll");
    }

    [TestMethod]
    public void PlaceAt_SeedsFollowCameraHeading()
    {
        var car = CreateCar();
        car.PlaceAt(StartPose() with
        {
            Rotation = new f64Euler(f64AngleSingle.FromDegrees((fix64)180), default, default)
        });

        Assert.AreEqual(180.0, (double)car.CarPhysics.Cxz, 0.1, "camera heading");
        Assert.AreEqual(180.0, (double)car.CarPhysics.Mxz, 0.1, "wheel heading");
        Assert.AreEqual(180.0, (double)car.CarPhysics.StaticCameraXz, 0.1, "static camera heading");
    }

    [TestMethod]
    public void Drive_KeepsRunningWithoutInput()
    {
        var stage = CreateStage();
        var car = CreateCar();
        car.PlaceAt(StartPose());
        var spawn = car.Position;

        for (var tick = 0; tick < 120; tick++)
        {
            FrameTrace.ClearMessages(); // only the game loop clears it
            car.Drive(stage);
        }

        Assert.IsTrue(car.CarPhysics.Mtouch, "the car must touch down without input");
        Assert.AreNotEqual(spawn, car.Position, "the car must not stay frozen at its spawn");
    }
}
