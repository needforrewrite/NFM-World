using FixedMathSharp;
using NFMWorld.Ai.Classic;
using NFMWorldLibrary;
using NFMWorldLibrary.Backend;
using NFMWorldLibrary.Plugins;

[assembly: AiParameter("holdStart",
    Min = 0, Max = 200, Increment = 1, Default = 0,
    Description = "Ticks (21 Hz) after the start without steering.")]
[assembly: AiParameter("reverseStart",
    Min = 0, Max = 200, Increment = 1, Default = 0,
    Description = "Ticks spent reversing off the start.")]
[assembly: AiParameter("rubberBand",
    Min = 0, Max = 5, Increment = 0.1, Default = 0,
    Description = "Lifts the gas when leading; larger waits more.")]
[assembly: AiParameter("gasPauseMin",
    Min = 0, Max = 100, Increment = 1, Default = 0,
    Description = "Shortest gas pause between pushes, in ticks.")]
[assembly: AiParameter("aimLag",
    Min = 0, Max = 20, Increment = 1, Default = 0,
    Description = "Re-aims late when behind the player; 0 aims every tick.")]
[assembly: AiParameter("roadFollow",
    Min = 0, Max = 1, Increment = 0.05,
    Description = "Set to cut straight to gates and ramps unless leading; the value caps road following.")]
[assembly: AiParameter("steerTolerance",
    Min = 0, Max = 45, Increment = 1, Default = 4,
    Description = "Degrees off the aim left uncorrected.")]
[assembly: AiParameter("ramps",
    Values = ["auto", "avoid", "either", "take", "approach"],
    Description = "How ramps on the path are treated.")]
[assembly: AiParameter("turnStyle",
    Values = ["auto", "steer", "brake", "handbrake"],
    Description = "What it does in sharp turns.")]
[assembly: AiParameter("gasInTurns", Values = ["auto", "on", "off"], Description = "Keeps the gas down in sharp turns.")]
[assembly: AiParameter("landingSloppiness",
    Min = -1, Max = 1, Increment = 0.05, Default = 0,
    Description = "Added chance of not correcting a landing; -1 always corrects.")]
[assembly: AiParameter("landingMargin",
    Min = 0, Max = 10, Increment = 0.1, Default = 2,
    Description = "Stunt safety multiplier while behind the player.")]
[assembly: AiParameter("stunts",
    Values = ["auto", "none", "rolls", "backflips", "frontflips", "flips", "always"],
    Description = "Which stunts it performs.")]
[assembly: AiParameter("stuntCautionMax",
    Min = -1, Max = 1, Increment = 0.05,
    Description = "Upper bound on stunt caution; -1 is always eager.")]
[assembly: AiParameter("bounceLanding", Values = ["auto", "on", "off"], Description = "Drives as soon as wheels touch.")]
[assembly: AiParameter("perfectLanding", Values = ["auto", "on", "off"], Description = "Levels out completely before landing.")]
[assembly: AiParameter("repairAt",
    Min = 0, Max = 101, Increment = 1, Default = 50,
    Description = "Damage percentage at which it repairs on the way; over 100 disables.")]
[assembly: AiParameter("repairUrgentAt",
    Min = 0, Max = 101, Increment = 1, Default = 80,
    Description = "Damage percentage at which it detours to repair; over 100 disables.")]
[assembly: AiParameter("attack", Values = ["on", "off"], Description = "Whether it attacks the player.")]
[assembly: AiParameter("attackPower",
    Min = 0, Max = 100, Increment = 1, Default = 60,
    Description = "Power needed before attacking.")]
[assembly: AiParameter("attackRange",
    Min = 0, Max = 30000, Increment = 100, Default = 2000,
    Description = "Attack range per gate of gap, as a squared tenth distance.")]
[assembly: AiParameter("attackMinRange",
    Min = 0, Max = 30000, Increment = 100, Default = 0,
    Description = "Floor for the attack range.")]
[assembly: AiParameter("attackSight",
    Min = 0, Max = 180, Increment = 1, Default = 85,
    Description = "Degrees either side it notices the player.")]
[assembly: AiParameter("attackScale",
    Min = 0, Max = 10, Increment = 0.1, Default = 1,
    Description = "Multiplies the attack chance.")]
[assembly: AiParameter("attackMaxChance",
    Min = 0, Max = 1, Increment = 0.05, Default = 0.7,
    Description = "Cap on the attack chance.")]
[assembly: AiParameter("attackLeadMax",
    Min = 0, Max = 5, Increment = 0.1, Default = 1,
    Description = "How far ahead of the player it may aim.")]
[assembly: AiParameter("attackMaxTicks",
    Min = 0, Max = 1000, Increment = 10, Default = 500,
    Description = "Longest single attack.")]
[assembly: AiParameter("hunt",
    Values = ["off", "behind", "always"],
    Description = "Drives the route backwards to meet the player.")]
[assembly: AiParameter("huntGap",
    Min = 0, Max = 20, Increment = 1, Default = 3,
    Description = "Gate gap that starts a hunt with hunt=behind.")]
[assembly: AiParameter("huntMinPower", Min = 0, Max = 100, Increment = 1, Default = 50, Description = "Power needed to hunt.")]
[assembly: AiParameter("avoidPlayerLead",
    Min = 0, Max = 20, Increment = 1, Default = 0,
    Description = "Turns away from the player while this many gates ahead.")]
[assembly: AiParameter("camp", CampSpots = true, Description = "Waits at these camp spots until the player arrives.")]

namespace NFMWorld.Ai.Classic;

public sealed partial class ClassicAi
{
    /// <summary>How close the player must come to flush a camping driver out, in tenth distance.</summary>
    private const int CampFlushSquared = 2_500;

    private ClassicSettings? _settings;

    private ClassicSettings Settings => _settings ??= new ClassicSettings(Parameters);

    /// <summary>Gates the player is ahead by; negative when the bot leads.</summary>
    private int PlayerGap(BackendCar car) => RivalCar(car).TotalCheckpoint - car.TotalCheckpoint;

    private bool Hunting(BackendCar car)
    {
        if (WastingMode || Settings.Hunt == Hunt.Off || ReferenceEquals(RivalCar(car), car))
            return false;

        // A critically damaged hunter goes to repair first.
        if (_driver.Fixing is Fix.Nearest or Fix.Close or Fix.Jumping || car.CarPhysics.Power < Settings.HuntMinPower)
            return false;

        return Settings.Hunt == Hunt.Always || Math.Abs(PlayerGap(car)) >= Settings.HuntGap;
    }

    /// <summary>Follows the route the wrong way, looking two points back.</summary>
    private int HuntPoint(BackendCar car)
    {
        var path = Path;

        for (var i = 0; i < 2; i++)
        {
            var previous = path.Step(_driver.PathIndex, -1);

            if (DistanceSquared10(car.Position.X, car.Position.Z, path.X(previous), path.Z(previous))
                >= DistanceSquared10(car.Position.X, car.Position.Z, path.X(_driver.PathIndex), path.Z(_driver.PathIndex)))
                break;

            _driver.PathIndex = previous;
        }

        return path.Step(path.Step(_driver.PathIndex, -1), -1);
    }

    /// <summary>Heads past plain road to the next gate or ramp, unless road following was rolled.</summary>
    private int CutToNextFeature(int point)
    {
        if (Settings.RoadFollow is null || _driver.FollowsRoad)
            return point;

        var path = Path;

        for (var i = 0; i < path.Count && path.Typ(point) is TrackPath.Road or TrackPath.Turn; i++)
            point = path.AdvanceNormal(point, 1);

        return point;
    }

    /// <summary>The original's skip level: rises while leading, falls while behind.</summary>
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

    /// <summary>Holds the old aim for a while when behind, as the original's accuracy did.</summary>
    private bool AimRefreshDue(BackendCar car)
    {
        if (Settings.AimLag == 0)
            return true;

        if (!_originalTick)
            return false;

        if (_driver.AimAge++ <= _driver.AimDelay)
            return false;

        var accuracy = (int)FixedMath.Floor(((fix64)7 - Rank(car)) * Rank(RivalCar(car)) * (fix64)Settings.AimLag);
        _driver.AimAge = 0;
        _driver.AimDelay = (int)FixedMath.Floor((fix64)Math.Max(0, accuracy) * Sim());

        return true;
    }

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

    /// <summary>Sits at a camp spot until the player arrives. True while camping.</summary>
    private bool Camp(BackendCar car)
    {
        var rival = RivalCar(car);

        if (ReferenceEquals(rival, car))
            return false;

        var spots = _campSpots ??= FindCampSpots();

        for (var i = 0; i < spots.Count; i++)
        {
            var spot = spots[i];

            if (spot.Checkpoint != rival.TotalCheckpoint || _driver.CampsDone > i)
                continue;

            var distance = Distance10(car.Position.X, car.Position.Z, (fix64)spot.X, (fix64)spot.Z);

            // Only once it has settled in: the grid itself is within flushing range.
            var flushed = distance < (fix64)300
                          && DistanceSquared10(car.Position.X, car.Position.Z, rival.Position.X, rival.Position.Z)
                          < (fix64)CampFlushSquared;
            var arrived = Distance10(rival.Position.X, rival.Position.Z, (fix64)spot.AreaX, (fix64)spot.AreaZ)
                          < (fix64)spot.AreaRadius / (fix64)10;

            if (flushed || arrived)
            {
                _driver.CampsDone = i + 1;

                if (flushed)
                    StartAttack(car, rival);

                return false;
            }

            var control = car.Control;
            _driver.AimHeading = HeadingTo(car, (fix64)spot.X, (fix64)spot.Z);
            control.Up = !(distance < (fix64)1000 && car.CarPhysics.Speed > (fix64)50);

            if (distance < (fix64)140)
            {
                control.Up = false;
                control.Handb = true;
            }
            else
            {
                SteerToAim(car);
                BounceOffWalls(car);
            }

            return true;
        }

        return false;
    }

    private void AvoidPlayer(BackendCar car)
    {
        if (Settings.AvoidPlayerLead == 0 || -PlayerGap(car) < Settings.AvoidPlayerLead)
            return;

        var rival = RivalCar(car);
        var toRival = (fix64)HeadingTo(car, rival.Position.X, rival.Position.Z);

        if (DistanceSquared10(car.Position.X, car.Position.Z, rival.Position.X, rival.Position.Z) < (fix64)250_000
            && FixedMath.Abs(Normalize(Heading(car) - toRival)) < (fix64)90)
            _driver.AimHeading = Normalize(toRival + (fix64)180);
    }
}
