using FixedMathSharp;
using NFMWorldLibrary;
using NFMWorldLibrary.Backend;
using NFMWorldLibrary.Navigation;

namespace NFMWorld.Ai.Classic;

// What the AI settings change. The navigation driver still finds the way; a bot without settings drives as it decides.
public sealed partial class ClassicAi
{
    /// <summary>How close the player must come to flush a camping driver out, in tenth distance.</summary>
    private const int CampFlushSquared = 2_500;

    // Distinct per kind of destination, so the driver replans when the place to drive to changes.
    private const int HuntDestination = 1;
    private const int CampDestination = 100_000;
    private const int PreyDestination = 1_000_000;

    // Beyond this the held aim is dropped: late steering, not driving into a wall.
    private static readonly fix64 AimLagLimit = (fix64)30;

    private bool _waiting;
    private ClassicSettings? _settings;
    private BackendStage? _startStage;

    private ClassicSettings Settings => _settings ??= new ClassicSettings(Parameters);

    private void StartOnStage(BackendStage stage)
    {
        if (ReferenceEquals(_startStage, stage))
            return;
        _startStage = stage;
        _campSpots = null;
        _driver.HoldTicks = Settings.HoldStart;
        _driver.ReverseTicks = Settings.ReverseStart;
        _driver.CampsDone = 0;
        _driver.HuntGate = -1;
    }

    /// <summary>Gates the player is ahead by; negative when the bot leads.</summary>
    private int PlayerGap(BackendCar car) => RivalCar(car).TotalCheckpoint - car.TotalCheckpoint;

    // ---- hunting ---------------------------------------------------------------------

    private bool Hunting(BackendCar car)
    {
        if (EffectiveWasting || RacingOnly || Settings.Hunt == Hunt.Off)
            return false;
        var rival = RivalCar(car);

        if (ReferenceEquals(rival, car) || rival.Wasted || rival.HasLeftRace)
            return false;

        // A critically damaged hunter goes to repair first. Driving backwards earns little power, so once under way
        // a hunt is not called off for lack of it.
        if (_driver.HuntGate < 0 && car.CarPhysics.Power < Settings.HuntMinPower || DamagePercent(car) > Settings.RepairUrgentAt)
            return false;

        return Settings.Hunt == Hunt.Always || Math.Abs(PlayerGap(car)) >= Settings.HuntGap;
    }

    /// <summary>Follows the course the wrong way round, gate by gate, to meet the player.</summary>
    private bool TryHunt(BackendCar car, BackendStage stage, out int id, out fix64 x, out fix64 z)
    {
        id = 0;
        x = z = fix64.Zero;

        if (!Hunting(car))
        {
            _driver.HuntGate = -1;

            return false;
        }

        var gates = CachedCheckpoints(stage);

        if (gates.Length == 0)
        {
            var rival = RivalCar(car).Position;
            (id, x, z) = (HuntDestination, rival.X, rival.Z);

            return true;
        }

        if (_driver.HuntGate < 0 || _driver.HuntGate >= gates.Length)
            _driver.HuntGate = (car.CurrentCheckpoint + gates.Length - 1) % gates.Length;
        var prey = RivalCar(car).Position;

        // Close enough to leave the course, but only head-on: from beside the player on the grid it goes round first.
        // The cell keeps a moving player from restarting the route every tick.
        if (DistanceSquared10(car.Position.X, car.Position.Z, prey.X, prey.Z) < (fix64)4_000_000
            && FixedMath.Abs(Normalize((fix64)HeadingTo(car, prey.X, prey.Z) - Heading(car))) < (fix64)80)
        {
            var cellX = (int)FixedMath.Floor(prey.X / (fix64)4000);
            var cellZ = (int)FixedMath.Floor(prey.Z / (fix64)4000);
            (id, x, z) = (PreyDestination + (cellX & 0xFF) * 256 + (cellZ & 0xFF), prey.X, prey.Z);

            return true;
        }

        // A gate in the air cannot be driven to backwards, so it is passed over.
        for (var i = 0; i < gates.Length; i++)
        {
            var gate = gates[_driver.HuntGate].Position;

            if (World.Ground - gate.Y <= (fix64)1200
                && DistanceSquared10(car.Position.X, car.Position.Z, gate.X, gate.Z) > (fix64)62_500)
            {
                (id, x, z) = (HuntDestination + _driver.HuntGate, gate.X, gate.Z);

                return true;
            }

            _driver.HuntGate = (_driver.HuntGate + gates.Length - 1) % gates.Length;
        }

        return false;
    }

    // ---- camping ---------------------------------------------------------------------

    private List<CampSpot>? _campSpots;

    private List<CampSpot> FindCampSpots()
    {
        var spots = new List<CampSpot>();

        foreach (var spot in CurrentStage.StageLoader.CampSpots)
        {
            foreach (var id in Settings.Camp)
            {
                if (id != spot.Id)
                    continue;

                spots.Add(spot);

                break;
            }
        }

        return spots;
    }

    /// <summary>The camp spot to wait at now, until the player arrives there or comes close enough to flush the bot out.</summary>
    private bool TryCamp(BackendCar car, out int index, out CampSpot spot)
    {
        index = 0;
        spot = default;

        if (Settings.Camp.Length == 0)
            return false;
        var rival = RivalCar(car);

        if (ReferenceEquals(rival, car))
            return false;
        var spots = _campSpots ??= FindCampSpots();

        for (var i = _driver.CampsDone; i < spots.Count; i++)
        {
            spot = spots[i];

            if (spot.Checkpoint != rival.TotalCheckpoint)
                continue;

            // Only once it has settled in: the grid itself is within flushing range.
            var flushed = DistanceSquared10(car.Position.X, car.Position.Z, (fix64)spot.X, (fix64)spot.Z) < (fix64)90_000
                          && DistanceSquared10(car.Position.X, car.Position.Z, rival.Position.X, rival.Position.Z)
                          < (fix64)CampFlushSquared;
            var radius = (fix64)spot.AreaRadius / (fix64)10;
            var arrived = DistanceSquared10(rival.Position.X, rival.Position.Z, (fix64)spot.AreaX, (fix64)spot.AreaZ)
                          < radius * radius;

            if (!flushed && !arrived)
            {
                index = i;

                return true;
            }

            _driver.CampsDone = i + 1;
            if (flushed)
                StartAttack(car, rival);

            return false;
        }

        return false;
    }

    /// <summary>Creeps the last stretch to a camp spot and parks on it. False while it is still far away.</summary>
    private bool ParkAt(BackendCar car, CampSpot spot)
    {
        var away = DistanceSquared10(car.Position.X, car.Position.Z, (fix64)spot.X, (fix64)spot.Z);

        if (away > (fix64)90_000)
            return false;
        var control = car.Control;

        if (away < (fix64)19_600)
        {
            control.Handb = true;

            return true;
        }

        control.Up = car.CarPhysics.Speed < (fix64)50;
        Steer(control, Normalize((fix64)HeadingTo(car, (fix64)spot.X, (fix64)spot.Z) - Heading(car)), (fix64)4);

        return true;
    }

    // ---- driving style ---------------------------------------------------------------

    /// <summary>The original's skip level: rises while behind, falls while leading, and is rolled against each rethink.</summary>
    private void ChooseRoadFollowing(BackendCar car)
    {
        if (Settings.RoadFollow is not { } cap)
            return;

        if (car.Placement - RivalCar(car).Placement >= -1)
            _driver.SkipLevel = FixedMath.Max(fix64.Zero, _driver.SkipLevel - (fix64)0.1f);
        else
            _driver.SkipLevel = FixedMath.Min(cap, _driver.SkipLevel + (fix64)0.2f);

        _driver.FollowsRoad = Sim() <= _driver.SkipLevel;
    }

    private void ChooseGasPause(BackendCar car)
    {
        var lead = Rank(RivalCar(car)) - Rank(car);
        var pause = (int)FixedMath.Floor(lead * lead * lead * Settings.RubberBand);
        _driver.GasPause = Math.Max(Settings.GasPauseMin, Math.Min(80, pause));
    }

    /// <summary>Coasts between pushes when rubber-banding; true while the gas is down.</summary>
    private bool GasCycle()
    {
        if (Settings.RubberBand == fix64.Zero && Settings.GasPauseMin == 0)
            return true;
        var down = _driver.GasTicks < 30;

        if (_originalTick)
        {
            if (_driver.GasTicks < 25 + _driver.ActivePause)
                _driver.GasTicks++;
            else
            {
                _driver.GasTicks = 0;
                _driver.ActivePause = _driver.GasPause;
            }
        }

        return down;
    }

    /// <summary>
    /// Bends the driver's controls to the settings. Run-ups to a validated jump and recoveries are left alone: they
    /// only work as planned.
    /// </summary>
    private void ApplyStyle(BackendCar car, NavigationDecision decision)
    {
        var control = car.Control;

        if (decision.Status == NavigationStatus.Driving && _navDriver!.HasAim)
        {
            var off = (fix64)_navDriver.AimOffset;

            if (LaggedAim(car, ref off))
                Steer(control, off, (fix64)2);

            if (Settings.SteerTolerance is { } tolerance)
                Steer(control, off, tolerance);
            AvoidPlayer(car);

            if (_navDriver.Overshot)
            {
                // Coming back for a missed gate takes the tightest turn, whatever the style.
            }
            else if (FixedMath.Abs(off) > (fix64)50 && car.CarPhysics.Speed > car.Stats.Swits.X)
                TakeSharpTurn(control);
            else if (Settings.GasInTurns == Choice.On && !control.Down)
                control.Up = true;

            // Off the gas, a car knocked backwards would roll on for hundreds of ticks.
            _waiting = _driver.AttackTicks == 0 && !GasCycle() && car.CarPhysics.Speed > -(fix64)10;
            if (_waiting)
                control.Up = false;
        }
        else
            _waiting = false;

        if (_driver.HoldTicks > 0)
            control.Left = control.Right = control.Handb = false;
    }

    private static void Steer(Control control, fix64 off, fix64 tolerance)
    {
        control.Left = off > tolerance;
        control.Right = off < -tolerance;
    }

    private void TakeSharpTurn(Control control)
    {
        switch (Settings.TurnStyle)
        {
            case SharpTurn.Steer:
                control.Handb = false;

                break;
            case SharpTurn.Brake when control.Handb:
                control.Handb = false;
                control.Down = true;

                break;
            case SharpTurn.Handbrake when control.Left || control.Right:
                control.Handb = true;

                break;
        }

        if (Settings.GasInTurns != Choice.Auto)
            control.Up = Settings.GasInTurns == Choice.On;
    }

    /// <summary>Keeps the old aim for a while when behind, as the original's accuracy did. True while it is held.</summary>
    private bool LaggedAim(BackendCar car, ref fix64 off)
    {
        if (Settings.AimLag == 0 || _driver.AttackTicks > 0)
            return false;
        var heading = car.Rotation.Xz.Degrees;
        var held = Normalize(_driver.HeldAim - heading);

        if (_originalTick)
            _driver.AimAge++;

        if (_driver.AimAge > _driver.AimDelay || FixedMath.Abs(Normalize(held - off)) > AimLagLimit)
        {
            var accuracy = ((fix64)7 - Rank(car)) * Rank(RivalCar(car)) * (fix64)Settings.AimLag;
            _driver.AimAge = 0;
            _driver.AimDelay = (int)FixedMath.Floor(FixedMath.Max(fix64.Zero, accuracy) * Sim());
            _driver.HeldAim = heading + off;

            return false;
        }

        off = held;

        return true;
    }

    private void AvoidPlayer(BackendCar car)
    {
        if (Settings.AvoidPlayerLead == 0 || -PlayerGap(car) < Settings.AvoidPlayerLead)
            return;
        var rival = RivalCar(car);

        if (DistanceSquared10(car.Position.X, car.Position.Z, rival.Position.X, rival.Position.Z) >= (fix64)250_000)
            return;
        var bearing = Normalize((fix64)HeadingTo(car, rival.Position.X, rival.Position.Z) - Heading(car));

        if (FixedMath.Abs(bearing) >= (fix64)45)
            return;
        car.Control.Left = bearing < fix64.Zero;
        car.Control.Right = !car.Control.Left;
    }

    private static fix64 DamagePercent(BackendCar car)
        => car.CarPhysics.Stat.Maxmag > 0
            ? (fix64)100 * car.CarPhysics.DamagePoints / (fix64)car.CarPhysics.Stat.Maxmag
            : fix64.Zero;
}
