using FixedMathSharp;
using NFMWorldLibrary;
using NFMWorldLibrary.Backend;
using NFMWorldLibrary.Navigation;
using NFMWorldLibrary.Gamemodes;

namespace NFMWorld.Ai.Classic;

public sealed partial class ClassicAi
{
    private NavigationDriver? _navDriver;
    private BackendStage? _navDriverStage;
    private NavigationDecision _lastDecision;
    private bool _wasRepairIntent;
    private bool _wastingOptIn;

    // Cars that cannot flip cannot gain power from ramps; they hunt continuously instead of
    // looping on launch ramps that never pay off.
    private static bool CanPowerCycle(BackendCar car) => car.Stats.Airs >= (fix64)0.5;

    private bool EffectiveWasting => WastingMode || _wastingOptIn;
    private bool _warmed;

    public override bool WarmUp()
    {
        if (_warmed)
            return true;
        if (Car is not { } car)
            return false;

        if (_navDriver is null)
        {
            _objective = Objective;

            if (WastingMode
                || Settings.Attack && ComputeWastingOptIn(car)
                || Settings.ReverseStart > 0
                || Settings.Hunt != Hunt.Off
                || Settings.Camp.Length > 0)
                return _warmed = true;

            _navDriver = CreateNavigationDriver();
            _navDriverStage = CurrentStage;
        }

        var intent = new NavigationIntent(false, -1, 0, false, car.Stats.Airs >= (fix64)0.5);

        return _warmed = _navDriver.PrepareOpeningRoute(Players, intent);
    }

    public override void RunAi()
    {
        if (Car is not { } car)
            return;
        var stage = CurrentStage;
        var players = RefreshPlayers();
        var control = car.Control;
        control.Up = false;
        control.Down = false;
        control.Left = false;
        control.Right = false;
        control.Handb = false;

        if (car.Wasted)
            return;
        StartOnStage(stage);

        _originalTick = ++_tickCounter >= Physics.OriginalTicksPerNewTick;

        if (_originalTick)
        {
            _tickCounter = 0;
            var objective = Objective;
            // A target picked under the old objective is nobody's concern any more.
            if (objective != _objective || objective is BotObjective.Race or BotObjective.Stunt)
                _driver.AttackTicks = 0;
            _objective = objective;
            if (_driver.HoldTicks > 0)
                _driver.HoldTicks--;
            if (_driver.ReverseTicks > 0)
                _driver.ReverseTicks--;
            if (_driver.FixCooldown > 0)
                _driver.FixCooldown--;
            _wastingOptIn = Settings.Attack && ComputeWastingOptIn(car);
            // A wasting hunt can follow a route across the map for longer than the original
            // 240-original-tick window; keep the chosen target until it is wasted or leaves.
            if (_driver.AttackTicks > 0 && !EffectiveWasting)
                _driver.AttackTicks--;
            if (EffectiveWasting && !_driver.WastingOpened && ++_driver.WastingOpeningTicks > 600)
                _driver.WastingOpened = true;
        }

        var mad = car.CarPhysics;
        if (mad.Mtouch)
            _settled = true;

        if (_originalTick && _driver.TicksSinceRethink > _driver.RethinkAfter)
        {
            ChooseRoadFollowing(car);
            ChooseGasPause(car);
            _driver.TicksSinceRethink = 0;
            _driver.RethinkAfter = (int)FixedMath.Floor((fix64)20 * Sim());
        }
        else if (_originalTick)
            _driver.TicksSinceRethink++;

        if (_navDriver is null || !ReferenceEquals(_navDriverStage, stage))
        {
            _navDriver = CreateNavigationDriver();
            _navDriverStage = stage;
            _lastDecision = default;
            _wasRepairIntent = false;
        }

        var ride = mad.Mtouch || mad.Wtouch && Settings.BounceLanding != Choice.Off || !_settled;

        if (!ride)
        {
            // Controls persist between ticks: a steering key held at takeoff would roll the car for the whole
            // flight once handbrake enters a stunt. The stunt code manages its own keys.
            if (_driver.StuntPhase is not (StuntPhase.Flipping or StuntPhase.Landing))
            {
                control.Up = false;
                control.Down = false;
                control.Left = false;
                control.Right = false;
                control.Handb = false;
            }

            var airDecision = _navDriver.Step(players, BuildIntent(car, ride: false, stage, players));
            _lastDecision = airDecision;
            _driver.ForceStunt = airDecision.ForcePowerStunt;
            if (EffectiveWasting)
                _driver.WastingOpened = true;

            if (airDecision.AirBoost)
            {
                control.Up = airDecision.Up;
                control.Down = airDecision.Down;
                control.Handb = airDecision.Handb;
                control.Left = false;
                control.Right = false;
            }
            else
            {
                // A flip or tabletop dropped halfway lands on its roof, so one already under way is always finished.
                if (airDecision.Status != NavigationStatus.Airborne
                    || airDecision.AllowStunt
                    || _driver.StuntPhase is StuntPhase.Flipping or StuntPhase.Landing)
                {
                    if (_driver.ForceStunt && _driver.StuntPhase == StuntPhase.None)
                        _driver.StuntPhase = StuntPhase.Takeoff;
                    FlyStunts(car);

                    if (_driver.StuntPhase != StuntPhase.None)
                        return;
                }

                control.Up = true;
            }

            if (airDecision.Left)
                mad.TurnYaw((fix64)(-3));
            else if (airDecision.Right)
                mad.TurnYaw((fix64)3);

            return;
        }

        _driver.ForceStunt = false;
        if (_driver.StuntPhase != StuntPhase.Takeoff)
            _driver.StuntPhase = StuntPhase.Takeoff;

        if (_originalTick)
            RankCars(players, stage);

        if (_driver.ReverseTicks > 0)
        {
            control.Down = true;

            return;
        }

        var camping = TryCamp(car, out var campIndex, out var campSpot);

        if (camping && ParkAt(car, campSpot))
            return;

        if (EffectiveWasting && _originalTick)
        {
            if (_driver.AttackTicks > 0 && AttackTargetGone())
                _driver.AttackTicks = 0;
            ChooseWhomToAttack(car);
        }
        else if (_driver.AttackTicks == 0 && _originalTick && !RacingOnly && !camping)
            ChooseWhomToAttack(car);

        if (_objective == BotObjective.Flee && _originalTick)
            ConsiderRamming(car);

        var intent = BuildIntent(car, ride: true, stage, players);

        if (camping)
            intent = intent with
            {
                AttackSlot = -1, DestinationId = CampDestination + campIndex, DestinationX = campSpot.X, DestinationZ = campSpot.Z
            };
        else if (TryHunt(car, stage, out var huntId, out var huntX, out var huntZ))
            intent = intent with { DestinationId = huntId, DestinationX = huntX, DestinationZ = huntZ };
        var decision = _navDriver.Step(players, intent);
        _lastDecision = decision;

        control.Up = decision.Up;
        control.Down = decision.Down;
        control.Left = decision.Left;
        control.Right = decision.Right;
        control.Handb = decision.Handb;
        ApplyStyle(car, decision);
        if (_objective == BotObjective.Flee && decision.Status == NavigationStatus.Driving)
            Dodge(car);
        AvoidEdge(car);

        _driver.Missed = decision.MissedGate;
        if (EffectiveWasting && !_driver.WastingOpened && !decision.HasPowerRoute)
            _driver.WastingOpened = true;
        if (intent.RepairPriority == 0 && _wasRepairIntent)
            _driver.FixCooldown = 120;
        _wasRepairIntent = intent.RepairPriority > 0;
    }

    private NavigationIntent BuildIntent(
        BackendCar car,
        bool ride,
        BackendStage stage,
        ClientSidePlayer[] players
    )
    {
        var mad = car.CarPhysics;
        var repair = 0;
        var maxmag = mad.Stat.Maxmag;

        if (maxmag > 0 && ride && _driver.FixCooldown == 0 && HasActiveFixHoop(stage))
        {
            var damage = (fix64)100 * mad.DamagePoints / (fix64)maxmag;
            var gateFirst = _lastDecision.NearGate || _lastDecision.MissedGate;

            if (!gateFirst || damage > Settings.RepairUrgentAt)
            {
                if (damage > Settings.RepairUrgentAt)
                    repair = 2;
                else if (damage > Settings.RepairAt)
                    repair = 1;
            }

            if (car.IsFixing)
                repair = Math.Max(repair, 1);
        }

        var attackSlot = -1;

        if (ride && _driver.AttackTicks > 0)
        {
            for (var i = 0; i < players.Length; i++)
            {
                var p = players[i];

                if (p.Car is { } pc && pc.CarPhysics.Im == _driver.AttackedCar && !ReferenceEquals(p, Player))
                {
                    attackSlot = i;

                    break;
                }
            }
        }

        var seekPower = EffectiveWasting
                        && CanPowerCycle(car)
                        && (!_driver.WastingOpened || mad.Power < WastingPowerLow);
        var allowStunt = car.Stats.Airs >= (fix64)0.5;

        // Unlike a detour, a hoop on the racing line is worth taking whatever the gate or the cooldown says.
        var wantsRepair = !car.IsFixing
                          && DamagePercent(car) > FixedMath.Min(Settings.RepairAt, Settings.RepairUrgentAt)
                          && HasActiveFixHoop(stage);

        return new NavigationIntent(
            EffectiveWasting,
            attackSlot,
            repair,
            seekPower,
            allowStunt,
            EffectiveWasting,
            wantsRepair,
            Road: Settings.RoadFollow is null ? NavigationRoadStyle.Auto
                : _driver.FollowsRoad ? NavigationRoadStyle.Follow : NavigationRoadStyle.Cut,
            Ramps: Settings.Ramps switch
            {
                _ when _objective == BotObjective.Stunt => NavigationRampStyle.Take,
                RampStyle.Avoid => NavigationRampStyle.Avoid,
                RampStyle.Take => NavigationRampStyle.Take,
                RampStyle.Approach => NavigationRampStyle.Approach,
                _ => NavigationRampStyle.Auto
            },
            LeadScale: (double)Settings.AttackLeadMax,
            Waiting: _waiting
        );
    }

    private bool HasActiveFixHoop(BackendStage stage)
    {
        var hoops = CachedFixHoops(stage);

        for (var i = 0; i < hoops.Length; i++)
        {
            if (hoops[i].IsFixHoopActive)
                return true;
        }

        return false;
    }

    private bool ComputeWastingOptIn(BackendCar car)
    {
        if (WastingMode)
            return true;
        if (GamemodeId != "nfmm/pvp")
            return false;
        if (RacingOnly)
            return false;
        var ownTop = TopSpeedOf(car.Stats);

        if (ownTop <= 0)
            return false;
        var ownAccel = AccelOf(car.Stats);
        var bestTop = 0.0;
        var bestAccel = 0.0;

        for (var i = 0; i < Players.Count; i++)
        {
            var p = Players[i];

            if (ReferenceEquals(p, Player) || p.Car is not { } oc || p.IsFake)
                continue;
            bestTop = Math.Max(bestTop, TopSpeedOf(oc.Stats));
            bestAccel = Math.Max(bestAccel, AccelOf(oc.Stats));
        }

        if (bestTop <= 0)
            return false;

        // Too little air control to land the stunt-gated gates at all.
        var cannotStunt = car.Stats.Airc <= 10;

        return ownTop < bestTop * 0.72 || (bestAccel > 0 && ownAccel < bestAccel * 0.62) || cannotStunt;
    }

    private static double TopSpeedOf(CarStats stats)
    {
        var top = Math.Abs((double)stats.Swits[2]);
        if (top <= 0)
            top = Math.Abs((double)stats.Swits[0]);

        return top;
    }

    private static double AccelOf(CarStats stats)
    {
        var a = stats.Acelf;
        var x = (double)a.X;
        var y = (double)a.Y;
        var z = (double)a.Z;

        return Math.Sqrt(x * x + y * y + z * z);
    }
}
