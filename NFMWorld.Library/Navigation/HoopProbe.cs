using FixedMathSharp;
using NFMWorldLibrary.FixedMath;
using NFMWorldLibrary.Backend;
using NFMWorldLibrary.Helpers;
using NFMWorldLibrary.Rad;
using NFMWorldLibrary.Util;

namespace NFMWorldLibrary.Navigation;

/// <summary>A ramp facing a fix hoop, how far past its lip the hoop hangs, and the clear straight leading up to it.</summary>
internal readonly record struct HoopRamp(NavigationDriver.LaunchCandidate Ramp, int Hoop, double Along, double RunUp);

/// <summary>Steers a flight through a fix hoop. Bots and <see cref="HoopProbe"/> fly with the same controls.</summary>
internal struct HoopFlight(StageObject hoop)
{
    // The hoop's trigger is 548 across; stay well inside it.
    public const double Reach = 400;

    // Fall per tick squared in free flight.
    private const double Gravity = 0.8;

    public readonly StageObject Hoop = hoop;
    private bool _lifting;

    private static double LiftPerTick(BackendCar car) => (double)(car.Stats.Airc * Physics.PHYSICS_MULTIPLIER_F64);

    /// <summary>Whether the hoop is within reach from here. <paramref name="step"/> is the last tick's movement.</summary>
    public readonly bool CanReach(BackendCar car, f64Vector3 step, out double ticks)
    {
        if (!Crossing(car, step, out ticks, out var side, out var below))
            return false;
        var push = LiftPerTick(car) * ticks;

        return Math.Abs(side) < Reach + push * 0.3 && below > -Reach && below - push < Reach;
    }

    /// <summary>Holds aerial lift while the flight would pass below the centre; level once past the hoop.</summary>
    public (bool Lift, bool Left, bool Right) Control(BackendCar car, f64Vector3 step)
    {
        if (!Crossing(car, step, out _, out var side, out var below))
        {
            _lifting = false;

            return default;
        }

        _lifting = below > 0;
        var (nx, nz) = Facing();
        // Lift also pushes along the nose, so aim it against the sideways error.
        var dx = (double)(Hoop.Position.X - car.Position.X) - 2 * side * nz;
        var dz = (double)(Hoop.Position.Z - car.Position.Z) + 2 * side * nx;
        var off = Math.Atan2(dz, dx) * 180 / Math.PI - 90 - NavigationDriver.HeadingDeg(car);
        off -= 360 * Math.Round(off / 360);

        return (_lifting, off > 3, off < -3);
    }

    private readonly (double X, double Z) Facing()
    {
        var yaw = (double)Hoop.Rotation.Xz.Degrees * Math.PI / 180;

        return (-Math.Sin(yaw), Math.Cos(yaw));
    }

    // Where free flight crosses the hoop's plane: ticks until then, and how far beside and below its centre.
    private readonly bool Crossing(BackendCar car, f64Vector3 step, out double ticks, out double side, out double below)
    {
        var (nx, nz) = Facing();
        var dx = (double)(Hoop.Position.X - car.Position.X);
        var dz = (double)(Hoop.Position.Z - car.Position.Z);
        double vx = (double)step.X, vz = (double)step.Z;
        var closing = vx * nx + vz * nz;
        ticks = side = below = 0;

        if (Math.Abs(closing) < 1)
            return false;
        ticks = (dx * nx + dz * nz) / closing;

        if (ticks is <= 0 or > 400)
            return false;
        side = (vx * ticks - dx) * nz - (vz * ticks - dz) * nx;
        // Lift moves the car without changing its fall speed, so it is not carried forward.
        var fall = (double)step.Y + (_lifting ? LiftPerTick(car) : 0);
        below = (double)(car.Position.Y - Hoop.Position.Y) + fall * ticks + 0.5 * Gravity * ticks * ticks;

        return true;
    }
}

/// <summary>Finds the takeoff speeds at which one car model flies through a hoop from one ramp.</summary>
internal sealed class HoopProbe
{
    private const int SlowestTrial = 100;
    private const int TrialStep = 20;
    private const int Trials = 12;
    private const int TicksPerTrial = 400;
    private const double RunUp = 2500;

    private readonly BackendStage _stage;
    private readonly Rad3d _model;
    private readonly HoopRamp _lane;
    private readonly bool[] _hits = new bool[Trials];
    private BackendCar? _car;
    private HoopFlight _flight;
    private f64Vector3 _last;
    private int _trial;
    private int _tick;
    private bool _flying;

    public HoopProbe(BackendStage stage, BackendCar template, HoopRamp lane)
    {
        _stage = stage;
        _model = template.Rad;
        _lane = lane;
    }

    public bool Done => _trial >= Trials;

    /// <summary>The fastest entry at or below <paramref name="top"/> that passes the hoop, or 0 when none does.</summary>
    public double EntrySpeed(double top)
    {
        for (var i = Trials - 1; i >= 0; i--)
        {
            var speed = SlowestTrial + i * TrialStep;

            if (_hits[i] && speed <= top + TrialStep * 0.5)
                return speed;
        }

        return 0;
    }

    public void Advance(int ticks)
    {
        for (; ticks > 0 && !Done; ticks--)
            Step();
    }

    private void Step()
    {
        var car = _car ??= StartTrial();
        double dx = (double)_lane.Ramp.DX, dz = (double)_lane.Ramp.DZ;
        double want = SlowestTrial + _trial * TrialStep;
        var physics = car.CarPhysics;
        var step = car.Position - _last;
        _last = car.Position;
        var grounded = physics.Mtouch || physics.Wtouch || physics.OnGroundPlane;
        var along = (double)(car.Position.X - _lane.Ramp.Lip.X) * dx + (double)(car.Position.Z - _lane.Ramp.Lip.Z) * dz;

        if (_flying && grounded || car.Wasted || ++_tick > TicksPerTrial)
        {
            NextTrial();

            return;
        }

        var control = car.Control;

        if (!grounded && _tick > 3)
        {
            _flying |= along > -1000;
            var (lift, left, right) = _flight.Control(car, step);
            control.Up = control.Down = lift;
            control.Handb = lift && physics.StuntState != 2;
            control.Left = control.Right = false;
            if (left)
                physics.TurnYaw((fix64)(-3));
            else if (right)
                physics.TurnYaw((fix64)3);
        }
        else
        {
            var speed = (double)physics.Speed;
            control.Up = speed < want;
            control.Down = speed > want * 1.05;
            control.Left = control.Right = control.Handb = false;
        }

        car.Drive(_stage);

        if (!FixHoopHelper.IsInRange(_flight.Hoop, car.Position, StageTriggerBounds.FixHalfDepth))
            return;
        _hits[_trial] = true;
        NextTrial();
    }

    private BackendCar StartTrial()
    {
        var ramp = _lane.Ramp;
        var x = ramp.Lip.X - ramp.DX * (fix64)RunUp;
        var z = ramp.Lip.Z - ramp.DZ * (fix64)RunUp;
        // Start on the surface that leads up to the lip.
        fix64 y = World.Ground;

        foreach (var support in _stage.Navigation.ProbeSupportsAt(x, z))
            if (!support.Blocked && support.Y > ramp.Lip.Y && support.Y < y)
                y = support.Y;
        var car = new BackendCar(_model, 99, 0, 0, false) { DamagesStageObjects = false };
        car.PlaceAt(
            new StartTransform(
                new f64Vector3(x, y, z),
                new f64Euler(
                    f64AngleSingle.FromDegrees((fix64)(Math.Atan2(-(double)ramp.DX, (double)ramp.DZ) * 180 / Math.PI)),
                    f64AngleSingle.ZeroAngle,
                    f64AngleSingle.ZeroAngle
                )
            )
        );
        car.CarPhysics.Speed = (fix64)(SlowestTrial + _trial * TrialStep);
        _flight = new HoopFlight(_stage.FixHoops[_lane.Hoop]);
        _last = car.Position;
        _tick = 0;
        _flying = false;

        return car;
    }

    private void NextTrial()
    {
        _trial++;
        _car = null;
    }
}
