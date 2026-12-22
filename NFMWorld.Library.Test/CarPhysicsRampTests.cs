using FixedMathSharp;
using NFMWorld.Sentry;
using NFMWorldLibrary;
using NFMWorldLibrary.Backend;
using NFMWorldLibrary.Collision;
using NFMWorldLibrary.Rad;

namespace NFMWorld.Library.Test;

/// <summary>
/// Drives cars at full speed over stock jump pieces and checks they keep their speed.
/// </summary>
[TestClass]
public class CarPhysicsRampTests
{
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

        if (BackendGameSparker.stage_parts.Count != 0)
            return;
        var n = 0;
        foreach (var part in BackendGameSparker.StageRads)
            BackendGameSparker.stage_parts[n++] = RadParser.ParseRad(
                TheVFS.VFS.ReadAllText($"data/models/nfmm/stage/{part}.rad"),
                $"nfmm/{part}"
            );
    }

    private static BackendStage Stage(string piece)
    {
        var lines = new List<string>();
        for (var z = 0; z <= 28000; z += 5600)
            lines.Add($"set(nfmm/road,0,{z},0)");
        lines.Add($"set(nfmm/{piece},0,30000,0)");
        lines.Add("maxl(3,-20000,0)");
        lines.Add("maxr(3,20000,0)");
        lines.Add("maxb(3,-20000,0)");
        lines.Add("maxt(3,200000,0)");

        return new BackendStage("ramp-test", StageLoader.FromLines("ramp-test", lines));
    }

    /// <summary>Speed at the ramp, slowest speed on it, and speed one second after landing.</summary>
    private static (double Entry, double Min, double AfterLanding) Jump(string carName, string piece, double yaw)
    {
        var stage = Stage(piece);
        var rad = RadParser.ParseRad(TheVFS.VFS.ReadAllText($"data/models/nfmm/cars/{carName}.rad"), carName);
        var car = new BackendCar(rad, 0, (int)(22000 * Math.Tan(yaw * Math.PI / 180)), 8000, isClientPlayer: false);
        ContO conto = car;
        conto.Xz = (Fixed64)yaw;
        var physics = car.CarPhysics;
        car.Control.Up = true;
        physics.Speed = car.Stats.Swits[2];
        for (var i = 0; i < 4; i++)
            physics.Scz[i] = car.Stats.Swits[2];

        var tps = (int)Math.Round(1 / Physics.PHYSICS_MULTIPLIER);
        double entry = 0, min = double.MaxValue;
        var onRamp = false;
        var air = 0;
        var landedAt = -1;

        for (var tick = 0; tick < 3000; tick++)
        {
            FrameTrace.ClearMessages(); // only the game loop clears it
            car.Drive(stage);

            if (physics.Wtouch && !physics.Gtouch && !onRamp)
            {
                onRamp = true;
                entry = (double)physics.Speed;
            }

            if (!onRamp)
                continue;

            if (landedAt >= 0)
            {
                if (tick == landedAt + 21 * tps)
                    return (entry, min, (double)physics.Speed);
            }
            else if (!physics.Wtouch)
                air++;
            else if (air > 4 * tps)
                landedAt = tick;
            else
            {
                air = 0;
                min = Math.Min(min, (double)physics.Speed);
            }
        }

        Assert.Fail($"{carName} never landed after {piece}");

        return default;
    }

    [TestMethod]
    public void Drive_ClimbsPitchedStockRoad()
    {
        var stage = new BackendStage(
            "slope",
            StageLoader.FromLines(
                "slope",
                [
                    "set(nfmm/road,0,0,0)",
                    "set(nfmm/road,0,5505,0,725,15)",
                    "maxl(3,-20000,0)", "maxr(3,20000,0)", "maxb(3,-20000,0)", "maxt(3,20000,0)"
                ]
            )
        );
        var rad = RadParser.ParseRad(TheVFS.VFS.ReadAllText("data/models/nfmm/cars/2000tornados.rad"), "2000tornados");
        var car = new BackendCar(rad, 0, 0, 0, isClientPlayer: false);
        ContO body = car;
        car.Control.Up = true;

        for (int tick = 0; tick < 1500 && body.Z < 6000; tick++)
        {
            FrameTrace.ClearMessages();
            car.Drive(stage);
        }

        Assert.IsTrue(body.Z >= 6000 && body.Y < -500, $"z={body.Z}, y={body.Y}");
    }

    [TestMethod]
    [DataRow("radicalone", 1.0)]
    [DataRow("radicalone", 4.0)]
    [DataRow("2000tornados", 2.0)]
    [DataRow("formula7", 1.0)]
    public void Drive_LaunchpadOffAxis_ScrapesTheRailWithoutStalling(string carName, double yaw)
    {
        // The original game loses about a third of its speed scraping the rail.
        var (entry, min, _) = Jump(carName, "launchpad", yaw);
        Assert.IsGreaterThan(entry * 0.4, min, $"entry {entry:0} min {min:0}");
    }

    [TestMethod]
    [DataRow("radicalone")]
    [DataRow("formula7")]
    [DataRow("drmonster")]
    public void Drive_TakeoffAtTopSpeed_KeepsSpeedAcrossTheRampJoints(string carName)
    {
        var (entry, min, _) = Jump(carName, "takeoff", 0);
        Assert.IsGreaterThan(entry * 0.95, min, $"entry {entry:0} min {min:0}");
    }

    [TestMethod]
    public void Drive_TsideFormationFromTheRamp_AcceleratesInTheAir()
    {
        string[] lines =
        [
            "set(10,-6104,13554,90)",
            "fset(23,-3304,13554,246.48935,-90)",
            "set(26,-5642,13554,90)pr",
            "set(49,-7176,13408,180)",
            "set(49,-7622,13430,180)",
            "set(49,-8128,13430,180)",
            "set(49,-8460,13408,180)"
        ];
        var stage = new BackendStage("tside-test", StageLoader.FromLines("tside-test", lines));
        var (entry, peak, after, _) = DriveThrough(stage, -1500, 13554, 90, 60);

        Assert.IsGreaterThan(entry * 1.5, after);
        Assert.IsLessThanOrEqualTo(entry * 2.21, peak);
    }

    [TestMethod]
    [DataRow(2997)]
    [DataRow(4392)]
    public void Drive_OverTheBoostPanelRoadSurface_Accelerates(int panelZ)
    {
        var road = new Rad3dBoxDef(0, 0, new(700, 285, 630), new(0, -35, 0), SurfaceType.Road, 1, false, default);
        var boost = road with { Zy = -90, Radius = new(700, 100, 287), Translation = default };
        var panel = new Rad3d(
            [],
            CarStats.Default,
            [],
            null,
            [road, boost, boost with { Translation = new(0, 0, 574) }, boost with { Translation = new(0, 0, -574) }],
            [],
            false,
            [],
            "panel"
        );
        string[] lines = ["set(nfmm/road,0,2483,0)", $"set(panel,0,{panelZ},0)"];
        var stage = new BackendStage(
            "panel-test",
            StageLoader.FromLines(
                "panel-test",
                lines,
                (name, _) => name == "panel" ? panel : BackendGameSparker.GetStagePart(name).Rad
            )
        );
        var (entry, peak, after, _) = DriveThrough(stage, 0, panelZ - 1300, 0, 25);

        Assert.IsGreaterThan(entry * 1.5, after);
        Assert.IsLessThanOrEqualTo(entry * 2.21, peak);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Drive_RampOverRoad_ClimbsRampInEitherPlacementOrder(bool rampFirst)
    {
        var road = new Rad3dBoxDef(0, 0, new(700, 300, 1400), new(0, -35, 0), SurfaceType.Road, 1, false, default);
        var ramp = road with { Zy = -30, Radius = new(700, 500, 700) };
        var stage = OverlapStage(road, ramp, rampFirst);
        var (_, _, _, position) = DriveThrough(stage, 0, -1300, 0, 17);

        Assert.IsLessThan(140d, (double)position.Y);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Drive_WallOverRoad_BlocksCarInEitherPlacementOrder(bool wallFirst)
    {
        var road = new Rad3dBoxDef(0, 0, new(700, 300, 1400), new(0, -35, 0), SurfaceType.Road, 1, false, default);
        var wall = road with { Zy = 90, Radius = new(700, 150, 100) };
        var stage = OverlapStage(road, wall, wallFirst);
        var (_, _, _, position) = DriveThrough(stage, 0, -1300, 0, 23);

        Assert.IsLessThan(-100d, (double)position.Z);
    }

    [TestMethod]
    public void Drive_CitadelRoadOverlap_StillHitsTheRollercoasterSupport()
    {
        string[] lines =
        [
            "fset(nfmm/road,-7465,6012,-7750,0)",
            "fset(nfmm/roll5,-7465,5630,-7750,-90)",
            "fset(nfmm/roll5,-7465,4620,-7750,180)"
        ];
        var stage = new BackendStage("citadel-overlap", StageLoader.FromLines("citadel-overlap", lines));
        var (_, _, _, position) = DriveThrough(stage, -7465, 3440, 0, 40, ground: -7750);

        Assert.IsLessThan(4620d, (double)position.Z);
    }

    [TestMethod]
    [DataRow(1000, false, false)]
    [DataRow(1900, false, false)]
    [DataRow(1960, false, false)]
    [DataRow(2000, false, false)]
    [DataRow(1960, false, true)]
    [DataRow(1960, true, false)]
    public void Drive_AlongJoinedHalfpipes_CrossesBothSeams(int spacing, bool rotated, bool reverse)
    {
        var lines = Enumerable.Range(0, 3).Select(i => rotated
            ? $"set(36,0,{i * spacing},90)"
            : $"set(36,{i * spacing},0,0)");
        var stage = new BackendStage("halfpipe-row", StageLoader.FromLines("halfpipe-row", lines));
        var start = reverse ? 2 * spacing + 500 : -500;
        var (x, z, yaw) = rotated ? (650, start, 0) : (start, -650, reverse ? 90 : -90);
        var (entry, _, after, position) = DriveThrough(stage, x, z, yaw, 45, ground: 196, speed: 220);
        var along = (double)(rotated ? position.Z : position.X);
        var progress = reverse ? 2 * spacing - along : along;

        Assert.IsGreaterThan(1.5 * spacing, progress);
        Assert.IsGreaterThan(entry * 0.8, after);
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("set(36,-2500,0,0)")]
    [DataRow("set(36,-1960,160,0)")]
    [DataRow("fset(36,-1960,0,400,0)")]
    public void Drive_IntoExposedHalfpipeEnd_StillHitsWall(string nearbyPiece)
    {
        string[] lines = ["set(36,0,0,0)", nearbyPiece];
        var stage = new BackendStage("halfpipe-end", StageLoader.FromLines("halfpipe-end", lines));
        var (entry, _, after, _) = DriveThrough(stage, -1350, -650, -90, 25, ground: 196, speed: 220);

        Assert.IsLessThan(entry * 0.65, after);
    }

    private static BackendStage OverlapStage(Rad3dBoxDef road, Rad3dBoxDef obstacle, bool obstacleFirst)
    {
        var roadModel = new Rad3d([], CarStats.Default, [], null, [road], [], false, [], "test-road");
        var obstacleModel = new Rad3d([], CarStats.Default, [], null, [obstacle], [], false, [], "test-obstacle");
        string[] lines = ["set(test-road,0,0,0)", "set(test-obstacle,0,0,0)"];
        if (obstacleFirst)
            Array.Reverse(lines);

        return new BackendStage(
            "overlap-test",
            StageLoader.FromLines(
                "overlap-test",
                lines,
                (name, _) => name == roadModel.FileName ? roadModel : obstacleModel
            )
        );
    }

    [TestMethod]
    [DataRow(286)]
    [DataRow(287)]
    public void ShapeWall_ReboundsOnlyIncomingWheels(int radius)
    {
        var wall = new ShapeWall(new(287, 100, radius), 0, default, 0, default);

        Assert.IsNull(wall.ResolveCollision(default, new(0, 0, 300)));
        Assert.IsNotNull(wall.ResolveCollision(default, new(0, 0, -300)));
    }

    private static (double Entry, double Peak, double After, Vector3d Position) DriveThrough(
        BackendStage stage,
        int x,
        int z,
        int yaw,
        int ticks,
        int ground = 250,
        int? speed = null
    )
    {
        var rad = RadParser.ParseRad(TheVFS.VFS.ReadAllText("data/models/nfmm/cars/radicalone.rad"), "radicalone");
        var car = new BackendCar(rad, 0, x, z, isClientPlayer: false);
        car.Position = new(x, ground - car.GroundAt, z);
        ContO conto = car;
        conto.Xz = (Fixed64)yaw;
        var physics = car.CarPhysics;
        var entry = speed ?? car.Stats.Swits[2];
        var directionX = yaw == 90 ? -1 : yaw == -90 ? 1 : 0;
        var directionZ = yaw == 0 ? 1 : 0;
        car.Control.Up = true;
        physics.Speed = entry;

        for (var i = 0; i < 4; i++)
        {
            physics.Scx[i] = directionX * entry;
            physics.Scz[i] = directionZ * entry;
        }

        var peak = 0d;
        var forwardSpeed = 0d;

        for (var tick = 0; tick < ticks; tick++)
        {
            FrameTrace.ClearMessages();
            car.Drive(stage);
            var velocity = physics.SummedWheelVelocity;
            forwardSpeed = (double)(directionX * velocity.X + directionZ * velocity.Z) / 4;
            peak = Math.Max(peak, forwardSpeed);
        }

        return ((double)entry, peak, forwardSpeed, car.Position);
    }
}
