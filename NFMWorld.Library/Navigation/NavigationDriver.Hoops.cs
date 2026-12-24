using FixedMathSharp;
using NFMWorldLibrary.Backend;

namespace NFMWorldLibrary.Navigation;

// Repairs taken from the racing line. Stock fix hoops hang behind ramps the race already uses, so a damaged car
// keeps its gate as the goal and flies the jump through the hoop.
public sealed partial class NavigationDriver
{
    private const double HoopReach = HoopFlight.Reach;

    private bool _wantsRepair;
    private HoopFlight? _hoopFlight;

    private NavigationDecision? FlyThroughHoop(BackendCar car, NavigationIntent intent)
    {
        var step = new f64Vector3((fix64)_stepX, (fix64)_stepY, (fix64)_stepZ);

        if (_airborneTicks == 1)
        {
            _detourJumped = _detourLane >= 0 && LeftDetourRamp(car);
            _hoopFlight = intent.WantsRepair && !_jumpActive && !_recoverActive ? FindHoopAhead(car, step) : null;
        }

        if (_hoopFlight is not { } flight)
            return null;
        var (lift, left, right) = flight.Control(car, step);
        _hoopFlight = flight;

        return new NavigationDecision(
            lift,
            lift,
            left,
            right,
            lift && car.CarPhysics.StuntState != 2,
            _status,
            false,
            false,
            _gateMissed,
            HasPowerRoute(car, intent),
            AirBoost: true
        );
    }

    private HoopFlight? FindHoopAhead(BackendCar car, f64Vector3 step)
    {
        HoopFlight? best = null;
        var bestTicks = double.MaxValue;

        for (var i = 0; i < _stage.FixHoops.Count; i++)
        {
            var hoop = _stage.FixHoops[i];

            if (!hoop.IsFixHoopActive || hoop.IsDestroyed)
                continue;
            var flight = new HoopFlight(hoop);

            if (!flight.CanReach(car, step, out var ticks) || ticks >= bestTicks)
                continue;
            best = flight;
            bestTicks = ticks;
        }

        return best;
    }

    // A detour is the last resort: the racing line gets this long to offer a hoop first.
    private const int DetourAfterTicks = 900;
    private const int DetourTimeLimit = 1500;
    private const int DetourRetryTicks = 3000;
    private const double LongestDetour = 15000;
    private const double ShortestRunUp = 5000;

    private int _detourLane = -1;
    private long _detourRevision;
    private int _criticalSince = -1;
    private int _detourUntil;
    private int _nextDetour;
    private bool _lineHasHoop;
    private bool _detourJumped;

    /// <summary>Whether a nearly wrecked car should leave the racing line for a hoop, and which run-up to drive to.</summary>
    private bool PlanHoopDetour(BackendCar car, NavigationIntent intent, out fix64 x, out fix64 z)
    {
        x = z = fix64.Zero;

        if (intent.RepairPriority < 2 || intent.Wasting || _recoverActive || _gateMissed)
        {
            EndDetour();
            _criticalSince = -1;

            return false;
        }

        if (_criticalSince < 0 || car.IsFixing)
            _criticalSince = _tick;

        if (_detourLane >= 0
            && (car.IsFixing
                || _detourJumped
                || _tick > _detourUntil
                || _detourRevision != Nav.Revision
                || !_stage.FixHoops[Nav.HoopRamps![_detourLane].Hoop].IsFixHoopActive))
        {
            EndDetour();
            _nextDetour = _tick + DetourRetryTicks;
        }

        if (_detourLane < 0
            && !_lineHasHoop
            && _tick - _criticalSince > DetourAfterTicks
            && _tick >= _nextDetour
            && _tick % 30 == 0)
            ChooseDetour(car);

        if (_detourLane < 0)
            return false;
        (x, z) = RunUpStart(Nav.HoopRamps![_detourLane]);

        return true;
    }

    private bool LeftDetourRamp(BackendCar car)
    {
        var lip = Nav.HoopRamps is { } lanes && _detourLane < lanes.Count ? lanes[_detourLane].Ramp.Lip : default;

        return DistXZ(car.Position.X, car.Position.Z, lip.X, lip.Z) < 1000;
    }

    private void EndDetour()
    {
        if (_detourLane < 0)
            return;
        _detourLane = -1;
        _detourJumped = false;
        _hasRoute = false;
        _sFinished = true;
        _unreachable = false;
    }

    private static (fix64 X, fix64 Z) RunUpStart(HoopRamp lane)
        => (lane.Ramp.Lip.X - lane.Ramp.DX * (fix64)lane.RunUp, lane.Ramp.Lip.Z - lane.Ramp.DZ * (fix64)lane.RunUp);

    private void ChooseDetour(BackendCar car)
    {
        if (Nav.HoopRamps is not { Count: > 0 } lanes || (uint)car.CurrentCheckpoint >= (uint)_stage.Checkpoints.Count)
            return;
        var gate = _stage.Checkpoints[car.CurrentCheckpoint].Position;
        var direct = DistXZ(car.Position.X, car.Position.Z, gate.X, gate.Z);

        // Too close to the gate to leave it now.
        if (direct < 6000)
            return;
        var best = LongestDetour;

        for (var i = 0; i < lanes.Count; i++)
        {
            var probe = Nav.HoopProbeFor(car, i);

            if (lanes[i].RunUp < ShortestRunUp
                || !_stage.FixHoops[lanes[i].Hoop].IsFixHoopActive
                || !probe.Done
                || probe.EntrySpeed(MaxSpeed(car)) <= 0)
                continue;
            var (x, z) = RunUpStart(lanes[i]);
            var hoop = _stage.FixHoops[lanes[i].Hoop].Position;
            var extra = DistXZ(car.Position.X, car.Position.Z, x, z)
                        + DistXZ(x, z, hoop.X, hoop.Z)
                        + DistXZ(hoop.X, hoop.Z, gate.X, gate.Z)
                        - direct;

            if (extra >= best
                || PassesNear(gate, car.Position.X, car.Position.Z, x, z)
                || PassesNear(gate, x, z, hoop.X, hoop.Z)
                || !Nav.TryGetSupportNear(x, z, World.Ground, out var start)
                || start.Blocked)
                continue;
            best = extra;
            _detourLane = i;
        }

        _detourRevision = Nav.Revision;
        _detourUntil = _tick + DetourTimeLimit;
        _nextDetour = _tick + DetourRetryTicks;
    }

    // Driving past the owed gate without taking it reads as a miss.
    private static bool PassesNear(f64Vector3 gate, fix64 ax, fix64 az, fix64 bx, fix64 bz)
    {
        double vx = (double)(bx - ax), vz = (double)(bz - az);
        double wx = (double)(gate.X - ax), wz = (double)(gate.Z - az);
        var length2 = vx * vx + vz * vz;
        var t = length2 <= 0 ? 0 : Math.Clamp((wx * vx + wz * vz) / length2, 0, 1);
        var dx = vx * t - wx;
        var dz = vz * t - wz;

        return dx * dx + dz * dz < 5000.0 * 5000.0;
    }

    // The last stretch of a detour: hold the ramp's centre line at the speed the simulation passed the hoop with.
    private NavigationDecision? DriveHoopRunUp(BackendCar car)
    {
        if (_detourLane < 0)
            return null;
        var lane = Nav.HoopRamps![_detourLane];
        var ramp = lane.Ramp;
        double dx = (double)ramp.DX, dz = (double)ramp.DZ;
        var rx = (double)(ramp.Lip.X - car.Position.X);
        var rz = (double)(ramp.Lip.Z - car.Position.Z);
        var ahead = rx * dx + rz * dz;
        var lateral = Math.Abs(rx * dz - rz * dx);
        var off = Math.Abs(AngleDiff(HeadingDeg(car), Math.Atan2(dz, dx) * 180 / Math.PI - 90));

        // Facing the wrong way at the start of the run-up there is still room to swing round; later there is not.
        if (ahead < 0
            || ahead > lane.RunUp + 1500
            || lateral > Math.Max(400, ahead * 0.35)
            || off > (ahead > lane.RunUp - 2000 ? 180 : 50))
            return null;
        var entry = Nav.HoopProbeFor(car, _detourLane).EntrySpeed(MaxSpeed(car));
        if (off > 30)
            entry = Math.Min(entry, 100);

        var drive = LaneDrive(
            car,
            ramp.Lip.X,
            ramp.Lip.Z,
            dx,
            dz,
            entry > 0 ? entry : MaxSpeed(car),
            NavigationStatus.ApproachingJump,
            _gateMissed,
            false
        );

        return LeavesOverLip(car) ? drive with { Left = false, Right = false } : drive;
    }

    // Steers onto a ramp on or beside the route that launches this car through a hoop.
    private bool AimThroughHoopRamp(BackendCar car, double look, ref fix64 tx, ref fix64 tz, out double speedCap)
    {
        speedCap = double.MaxValue;

        if (!_wantsRepair || _gateMissed || Nav.HoopRamps is not { Count: > 0 } ramps)
            return false;
        var nearest = Math.Max(look * 4, 8000);
        var selected = false;

        for (var i = 0; i < ramps.Count; i++)
        {
            var lane = ramps[i];
            var hoop = _stage.FixHoops[lane.Hoop];
            var ramp = lane.Ramp;

            if (!hoop.IsFixHoopActive
                || hoop.IsDestroyed
                || _stage.Pieces[ramp.OwnerIndex] is not StageObject { IsDestroyed: false } piece)
                continue;
            double dx = (double)ramp.DX, dz = (double)ramp.DZ;
            var rx = (double)(ramp.Lip.X - car.Position.X);
            var rz = (double)(ramp.Lip.Z - car.Position.Z);
            var ahead = rx * dx + rz * dz;
            var lateral = rx * dz - rz * dx;
            var probe = Nav.HoopProbeFor(car, i);
            if (!probe.Done)
                probe.Advance(Nav.TakeProbeSteps(16));

            if (ahead <= 0
                || ahead >= nearest
                || Math.Abs(lateral) > Math.Min(2000, ahead * 0.3 + car.MaxRadius)
                || Math.Abs(AngleDiff(CourseDeg(car), Math.Atan2(dz, dx) * 180 / Math.PI - 90)) > 40)
                continue;
            var entry = probe.Done ? probe.EntrySpeed(Math.Max(MaxSpeed(car), (double)car.CarPhysics.Speed)) : 0;

            if (probe.Done && entry <= 0)
                continue;
            // A gate the flight would pass over comes first.
            var gateAlong = (double)(_goalX - ramp.Lip.X) * dx + (double)(_goalZ - ramp.Lip.Z) * dz;

            if (gateAlong < lane.Along || RoutePosition(_route, ramp.Lip.X, ramp.Lip.Z) < 0)
                continue;
            var onRamp = Nav.TryGetSupportNear(car.Position.X, car.Position.Z, ApproxPosSpaceY(car), out var support)
                         && support.OwnerIndex == ramp.OwnerIndex;
            var aimX = car.Position.X + (fix64)(dx * look + dz * lateral);
            var aimZ = car.Position.Z + (fix64)(dz * look - dx * lateral);

            if (!onRamp
                && (Math.Abs((double)(piece.Position.Y - ApproxPosSpaceY(car))) > 600
                    || !SegmentClear(
                        (car.Position.X, ApproxPosSpaceY(car), car.Position.Z),
                        (aimX, ApproxPosSpaceY(car), aimZ),
                        car,
                        probeUncached: true
                    )))
                continue;
            nearest = ahead;
            tx = aimX;
            tz = aimZ;
            selected = true;
            _lineHasHoop |= entry > 0;
            speedCap = double.MaxValue;

            if (entry > 0)
            {
                // Brake late, just enough to be at the entry speed on the ramp.
                var profile = NavigationProbe.ProfileFor(car);
                var room = Math.Max(0, ahead - 1500) / Math.Max(profile.DispPerStat, 0.001);
                speedCap = Math.Sqrt(entry * entry + 2 * profile.BrakeDecelStatPerTick * room);
            }
        }

        return selected;
    }
}
