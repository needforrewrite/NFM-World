using FixedMathSharp;
using NFMWorldLibrary.Gamemodes;
using NFMWorldLibrary;
using NFMWorldLibrary.Backend;

namespace NFMWorld.Ai.Classic;

public sealed partial class ClassicAi
{
    private void FlyStunts(BackendCar car)
    {
        switch (_driver.StuntPhase)
        {
            case StuntPhase.Takeoff:
                TakeOff(car);

                break;
            case StuntPhase.Flipping:
                FlyAndWaitForLanding(car);

                break;
            case StuntPhase.Landing:
                Land(car);

                break;
        }
    }

    /// <summary>Decides on a stunt from how hard the car left the ground.</summary>
    private void TakeOff(BackendCar car)
    {
        var mad = car.CarPhysics;
        var height = World.Ground - car.Position.Y;

        // Scy is positive downwards (gravity adds to it) and the original's wheelSpeedY
        // positive upwards: negate it, or the lift is always negative and no bot ever jumps.
        var lift = (-mad.SummedWheelVelocity.Y * (height + 5)) / 40;

        var opening = EffectiveWasting && !_driver.WastingOpened;
        var forcePowerStunt = (EffectiveWasting && (opening || mad.Power < WastingPowerHigh)) || _driver.ForceStunt;

        if (forcePowerStunt)
            _driver.StuntCaution = (fix64)0.9f;

        // Flipping needs enough air control to rotate and straighten out; low-airs cars land
        // on their roofs, so they stay wheels-down.
        var canAirStunt = car.Stats.Airs >= (fix64)0.5 || (!EffectiveWasting && car.Stats.Airs > 0);
        var raceRule = _driver.ForceStunt || !EffectiveWasting;
        var airTicks = PredictAirTicks(mad.SummedWheelVelocity.Y);
        // Overflowing 98 stops the drain for ~300 ticks (~600 past +150), so a stunt at full power still pays
        // on a lap with an aircheck, which needs the speed; elsewhere it only risks the landing.
        // A jump the probe validated to a gate is flown without one, as the probe flew it.
        var lowAirs = !EffectiveWasting && car.Stats.Airs < (fix64)0.5 && car.Stats.Airs > 0;
        var tabletopNeed = Math.Max(TabletopAirTicks, TabletopAirTicks * 0.5 / Math.Max((double)car.Stats.Airs, 0.1));
        var worthIt = !_navDriver.FlyingValidatedJump
                      && (mad.Power < (fix64)95
                          || _objective == BotObjective.Stunt
                          || _navDriver.LapHasAircheck
                          || Settings.Stunts == StuntStyle.Always
                          || Settings.StuntCautionMax is { } caution && Sim() > caution);
        var kind = !worthIt ? StuntKind.None
            : lowAirs ? airTicks >= tabletopNeed ? StuntKind.Tabletop : StuntKind.None
            : raceRule ? PickStunt(airTicks) : StuntKind.Flip;
        kind = StyledStunt(kind, airTicks, lowAirs);
        ChooseLandingHabits(car);
        var canStunt = canAirStunt
                       && kind != StuntKind.None
                       && (!EffectiveWasting || CanWastingStunt(car, height, lift));

        if (canStunt)
        {
            _driver.TakeoffXy = mad.Pxy;
            _driver.TakeoffZy = mad.Pzy;
            _driver.TakeoffTotalZy = mad.TotalStuntZy;
            _driver.TakeoffTotalXy = mad.TotalStuntXy;
            _driver.Tabletop = false;
            _driver.TabletopBack = false;
            _driver.TabletopDone = false;
            _driver.AirTicks = 0;
            _driver.Flip = 0;
            _driver.Roll = 0;
            _driver.FlipReverses = false;
            _driver.RollReverses = false;
            _driver.StuntPhase = StuntPhase.Flipping;
            // The engine only enters a stunt (`StuntState` 1 -> 2) on a handbrake press
            // while airborne, and the direction keys do nothing until it has.
            car.Control.Handb = true;
            ChooseFlipsAndRolls(lift, kind);
            // TotalStuntZy measures rotation since launch, not pitch relative to level ground.
            var launchPitch = Normalize(mad.Pzy) * _driver.Flip;
            // On long flights the released pitch component decays past zero, unwinding part of the flip.
            var unwind = FixedMath.Clamp((fix64)(airTicks - FlipAirTicks) * fix64.Half, fix64.Zero, (fix64)40);
            _driver.FlipTarget = (fix64)360 + launchPitch + unwind;
        }
        else
        {
            _driver.StuntPhase = StuntPhase.None;
        }

        _driver.Afta = true;

        if (_driver.Fixing == Fix.Close)
        {
            _driver.Fixing = Fix.Jumping;
            _driver.RethinkAfter += 30;
        }
    }

    /// <summary>
    /// Wasting drivers only flip when the launch is high enough and the car starts close to
    /// level, leaving time to straighten up before the wheels return.
    /// </summary>
    private bool CanWastingStunt(BackendCar car, fix64 height, fix64 lift)
    {
        if (height < (fix64)250 || lift < (fix64)10)
            return false;

        var mad = car.CarPhysics;

        if ((fix64)100 * mad.DamagePoints / mad.Stat.Maxmag > (fix64)60)
            return false;

        return FixedMath.Abs(Normalize(mad.Pxy)) < (fix64)70
               && FixedMath.Abs(Normalize(-mad.Pzy + (fix64)90)) < (fix64)70;
    }

    private enum StuntKind
    {
        None,
        Tabletop,
        Flip,
    }

    // Measured over the stock benchmark: a front flip finishes 95%+ of the time with 90+ ticks (63 tps) in the air,
    // a tabletop 77%+ from a predicted 60, and airtime is ~11 + 0.235 * upward wheel speed at takeoff.
    private const double FlipAirTicks = 95;
    private const double TabletopAirTicks = 60;

    /// <summary>Keeps to the stunts the settings ask for. A flip still needs the air to finish it.</summary>
    private StuntKind StyledStunt(StuntKind kind, double airTicks, bool lowAirs)
        => kind == StuntKind.None ? kind : Settings.Stunts switch
        {
            StuntStyle.None => StuntKind.None,
            StuntStyle.Rolls => StuntKind.Tabletop,
            StuntStyle.Backflips or StuntStyle.Frontflips or StuntStyle.Flips when !lowAirs =>
                airTicks >= FlipAirTicks ? StuntKind.Flip : StuntKind.None,
            _ => kind
        };

    private void ChooseLandingHabits(BackendCar car)
    {
        // Evenly between always and never correcting, so -1 and 1 are the two ends.
        _driver.LandingSloppiness = (fix64)0.5f + Settings.LandingSloppiness * fix64.Half;
        _driver.LandsPerfectly = Settings.PerfectLanding == Choice.On;
        // The setting's 2 is the normal margin.
        _driver.LandingMargin = (fix64)30;
        if (PlayerGap(car) > 0)
            _driver.LandingMargin *= Settings.LandingMargin * fix64.Half;
    }

    private static double PredictAirTicks(fix64 summedWheelVelocityY) => 11 + 0.235 * -(double)summedWheelVelocityY;

    /// <summary>
    /// The stunt this much airtime allows. A flip that cannot finish lands on its roof, so a shorter jump gets a
    /// tabletop instead (roll to ~180 and back; the engine pays 30 power for it), and one too short even for that
    /// gets no stunt.
    /// </summary>
    private static StuntKind PickStunt(double airTicks)
        => airTicks >= FlipAirTicks ? StuntKind.Flip
            : airTicks >= TabletopAirTicks ? StuntKind.Tabletop
            : StuntKind.None;

    /// <summary>Chooses between a flip and a roll for this jump, with the usual sloppiness.</summary>
    private void ChooseFlipsAndRolls(fix64 lift, StuntKind kind)
    {
        if (_driver.ForceStunt || !EffectiveWasting)
        {
            _driver.FlipAfter = 0;
            _driver.FlipReverses = false;
            _driver.Roll = 0;
            _driver.RollAfter = 0;
            _driver.RollReverses = false;

            if (kind == StuntKind.Flip)
            {
                _driver.Flip = Settings.Stunts switch
                {
                    StuntStyle.Backflips => -1,
                    StuntStyle.Frontflips => 1,
                    StuntStyle.Flips => Sim() > (fix64)0.5f ? 1 : -1,
                    _ => EffectiveWasting ? -1 : 1
                };
            }
            else
            {
                _driver.Flip = 0;
                _driver.Tabletop = true;
                _driver.Roll = Sim() > (fix64)0.5f ? 1 : -1;
            }

            return;
        }

        if (lift < (fix64)16)
        {
            _driver.Flip = -1;
            _driver.FlipAfter = 0;
            _driver.FlipReverses = false;

            if (EffectiveWasting)
            {
                _driver.Roll = Sim() > (fix64)0.5f ? 1 : -1;
                _driver.RollAfter = 0;
                _driver.RollReverses = false;
            }

            return;
        }

        if (Sim() > Sim())
        {
            _driver.Flip = (Sim() > Sim()) ? -1 : 1;
            _driver.FlipAfter = (int)FixedMath.Floor((fix64)10 * Sim() * _driver.StuntCaution);
            if (Sim() > (fix64)0.85f)
                _driver.FlipReverses = true;

            if (Sim() > _driver.StuntCaution + (fix64)0.3f)
            {
                _driver.Roll = (Sim() > Sim()) ? -1 : 1;
                _driver.RollAfter = (int)FixedMath.Floor((fix64)30 * Sim());
                if (Sim() > (fix64)0.75f)
                    _driver.RollReverses = true;
            }
        }
        else
        {
            _driver.Roll = (Sim() > Sim()) ? -1 : 1;
            _driver.RollAfter = (int)FixedMath.Floor((fix64)10 * Sim() * _driver.StuntCaution);
            if (Sim() > (fix64)0.75f)
                _driver.RollReverses = true;

            if (Sim() > _driver.StuntCaution + (fix64)0.3f)
            {
                _driver.Flip = (Sim() > Sim()) ? -1 : 1;
                _driver.FlipAfter = (int)FixedMath.Floor((fix64)30 * Sim());
                if (Sim() > (fix64)0.85f)
                    _driver.FlipReverses = true;
            }
        }

        if (EffectiveWasting && _driver.Flip == -1 && _driver.Roll == 0)
        {
            _driver.Roll = Sim() > (fix64)0.5f ? 1 : -1;
            _driver.RollAfter = 0;
        }
    }

    /// <summary>Keeps flipping and rolling, then watches for the ground.</summary>
    private void FlyAndWaitForLanding(BackendCar car)
    {
        var mad = car.CarPhysics;
        var control = car.Control;
        _driver.AirTicks++;

        // Handbrake is what puts the car in a stunt and keeps it there: releasing it mid-air
        // drops StuntState back to 0 and the direction keys stop doing anything.
        control.Handb = true;

        if (_driver.Tabletop)
            TabletopStep(car);
        else if (_driver.Roll != 0 && _driver.AirTicks > _driver.RollAfter)
        {
            if (_driver.RollReverses && FixedMath.Abs(mad.Pxy - _driver.TakeoffXy) > (fix64)180)
            {
                _driver.Roll = -_driver.Roll;
                _driver.RollReverses = false;
            }

            control.Handb = true;
            if (_driver.Roll == -1)
                control.Left = true;
            else
                control.Right = true;
        }

        if (_driver.Flip != 0 && _driver.AirTicks > _driver.FlipAfter)
        {
            // Releasing the key does not stop a flip: the pitch rate decays by Airs/2 a tick, so the car keeps
            // turning about rate^2/Airs. Let go once that coast completes the turn, or it rolls into a second flip.
            var turned = FixedMath.Abs(mad.TotalStuntZy - _driver.TakeoffTotalZy);
            var rate = FixedMath.Abs(mad.UpComponent - mad.DownComponent);
            var coast = rate * rate / FixedMath.Max(car.Stats.Airs, (fix64)0.1f);

            if ((_driver.ForceStunt || !EffectiveWasting) && turned + coast >= _driver.FlipTarget)
            {
                _driver.Flip = 0;
                control.Up = false;
                control.Down = false;
            }
            else
            {
                if (_driver.FlipReverses && FixedMath.Abs(mad.Pzy - _driver.TakeoffZy) > (fix64)180)
                {
                    _driver.Flip = -_driver.Flip;
                    _driver.FlipReverses = false;
                }

                control.Handb = true;
                if (_driver.Flip == -1)
                    control.Down = true;
                else
                    control.Up = true;
            }
        }

        // Scy points down, so unlike the original's wheelSpeedY a fall is positive here.
        var height = World.Ground - car.Position.Y;
        var fall = (mad.SummedWheelVelocity.Y * (fix64)100) / (height + 5);

        if (fall <= _driver.LandingMargin)
            return;

        _driver.PressedUp = false;
        _driver.PressedDown = false;
        _driver.PressedLeft = false;
        _driver.PressedRight = false;
        _driver.RollSettled = false;
        _driver.PitchSettled = false;
        _driver.StraightenPitch = false;
        _driver.StraightenRoll = false;
        _driver.StuntPhase = StuntPhase.Landing;
        _driver.LandingStep = 0;
    }

    private void Land(BackendCar car)
    {
        var mad = car.CarPhysics;

        if (_driver.LandingStep == 0)
        {
            if (mad.UpComponent != fix64.Zero || mad.DownComponent != fix64.Zero)
                _driver.StraightenPitch = true;
            if (mad.LeftComponent != fix64.Zero || mad.RightComponent != fix64.Zero)
                _driver.StraightenRoll = true;
            _driver.LandingStep = 1;
        }

        if (mad.Wtouch)
        {
            if (_driver.LandingStep == 1)
                _driver.LandingStep = 2;
        }
        else if (_driver.LandingStep == 2)
        {
            if (mad.BadLanding && Sim() > _driver.LandingSloppiness)
            {
                var pitch = _driver.StraightenPitch;
                _driver.StraightenPitch = _driver.StraightenRoll;
                _driver.StraightenRoll = pitch;
            }

            _driver.LandingStep = 3;
        }

        if (_driver.StraightenPitch && !FlipCoastsHome(car))
            StraightenPitch(car);
        // A finished tabletop is level already; "straightening" it rolls on towards the next upright at 360.
        if (_driver.Tabletop)
            TabletopStep(car);
        else if (_driver.StraightenRoll && !_driver.TabletopDone)
            StraightenRoll(car);
    }

    /// <summary>
    /// Runs the tabletop: roll in <c>Roll</c>'s direction until the peak reaches ~175, then roll back until the
    /// predicted end is level. Roll decays by 2*Airs a tick once released, so the car keeps turning
    /// rate^2/(4*Airs) after the key comes up.
    /// </summary>
    private void TabletopStep(BackendCar car)
    {
        var mad = car.CarPhysics;
        var control = car.Control;
        control.Handb = true;
        control.Up = false;
        control.Down = false;

        var dir = (fix64)_driver.Roll;
        var airs = FixedMath.Max(car.Stats.Airs, (fix64)0.1f);
        var rolled = (mad.TotalStuntXy - _driver.TakeoffTotalXy) * dir;
        var rate = (mad.RightComponent - mad.LeftComponent) * dir;

        if (airs < (fix64)0.5)
        {
            // Low air control barely reaches the tabletop's 135-degree threshold; rolling by the
            // measured angle instead of the normal prediction stops the return short.
            if (_driver.StuntPhase == StuntPhase.Landing && !_driver.TabletopBack)
                _driver.TabletopBack = true;

            if (!_driver.TabletopBack)
            {
                if (rolled < (fix64)135)
                {
                    Press(control, _driver.Roll);

                    return;
                }

                _driver.TabletopBack = true;
            }

            if (rolled + rate * FixedMath.Abs(rate) / ((fix64)4 * airs) <= (fix64)10)
            {
                _driver.Tabletop = false;
                _driver.TabletopDone = true;
                _driver.Roll = 0;
                control.Left = false;
                control.Right = false;

                return;
            }

            Press(control, -_driver.Roll);

            return;
        }

        if (!_driver.TabletopBack)
        {
            // Pressing the other way stops the roll twice as fast as letting go (one side decays while the other
            // builds), so the peak is rolled + rate^2/(8*Airs). The engine counts the tabletop past 135.
            if (rolled + rate * FixedMath.Abs(rate) / ((fix64)8 * airs) < (fix64)175)
            {
                Press(control, _driver.Roll);

                return;
            }

            _driver.TabletopBack = true;
        }

        if (rolled + rate * FixedMath.Abs(rate) / ((fix64)4 * airs) <= (fix64)5)
        {
            _driver.Tabletop = false;
            _driver.TabletopDone = true;
            _driver.Roll = 0;
            control.Left = false;
            control.Right = false;

            return;
        }

        Press(control, -_driver.Roll);

        // Keys persist between ticks: holding both sides cancels the roll and the car keeps its momentum.
        static void Press(Control c, int side)
        {
            c.Right = side > 0;
            c.Left = side < 0;
        }
    }

    /// <summary>
    /// A flip released to coast through its last part of the turn ends level by itself; pressing against it to
    /// "straighten" stops it short and lands it on its roof.
    /// </summary>
    private bool FlipCoastsHome(BackendCar car)
    {
        var mad = car.CarPhysics;
        var turned = FixedMath.Abs(mad.TotalStuntZy - _driver.TakeoffTotalZy);
        var rate = FixedMath.Abs(mad.UpComponent - mad.DownComponent);
        var total = turned + rate * rate / FixedMath.Max(car.Stats.Airs, (fix64)0.1f);

        return turned > (fix64)90 && FixedMath.Abs(total - _driver.FlipTarget) <= (fix64)55;
    }

    /// <summary>Levels the car out on the pitch axis before the wheels come down.</summary>
    private void StraightenPitch(BackendCar car)
    {
        var mad = car.CarPhysics;
        var control = car.Control;

        // Up raises the original's pitch but lowers Pzy (the engine adds down - up), so the
        // angle is negated to compare like the original; the key names still map directly.
        var pitch = FixedMath.Abs(Normalize(-mad.Pzy + (fix64)90));

        if (FixedMath.Abs(mad.LeftComponent - mad.RightComponent) < (fix64)5
            && (_driver.PressedDown || _driver.PressedUp))
            _driver.PitchSettled = true;

        if (mad.DownComponent > mad.UpComponent)
        {
            if (mad.BadLanding)
            {
                if (_driver.PitchSettled)
                {
                    if (pitch < (fix64)90)
                        control.Up = true;
                    else
                        control.Down = true;
                }
                else if (!_driver.PressedDown)
                {
                    control.Down = true;
                }
            }
            else
            {
                if (_driver.PitchSettled)
                {
                    if (_driver.LandsPerfectly && FixedMath.Abs(pitch - (fix64)90) > (fix64)30)
                    {
                        if (pitch < (fix64)90)
                            control.Up = true;
                        else
                            control.Down = true;
                    }
                }
                else if (Sim() > _driver.LandingSloppiness)
                {
                    control.Up = true;
                }

                _driver.PressedDown = true;
            }
        }
        else
        {
            if (mad.BadLanding)
            {
                if (_driver.PitchSettled)
                {
                    if (pitch < (fix64)90)
                        control.Up = true;
                    else
                        control.Down = true;
                }
                else if (!_driver.PressedUp)
                {
                    control.Up = true;
                }
            }
            else
            {
                if (_driver.PitchSettled)
                {
                    if (_driver.LandsPerfectly && FixedMath.Abs(pitch - (fix64)90) > (fix64)30)
                    {
                        if (pitch < (fix64)90)
                            control.Up = true;
                        else
                            control.Down = true;
                    }
                }
                else if (Sim() > _driver.LandingSloppiness)
                {
                    control.Down = true;
                }

                _driver.PressedUp = true;
            }
        }
    }

    /// <summary>Levels the car out on the roll axis before the wheels come down.</summary>
    private void StraightenRoll(BackendCar car)
    {
        var mad = car.CarPhysics;
        var control = car.Control;

        // Pxy and the original's roll both move as "angle += right - left", so this is the
        // original's straightenRoll as written.
        var roll = mad.Pxy + (fix64)90;
        if (car.Control.Zyinv)
            roll += (fix64)180;
        roll = FixedMath.Abs(Normalize(roll));

        if (FixedMath.Abs(mad.LeftComponent - mad.RightComponent) < (fix64)10
            && (_driver.PressedLeft || _driver.PressedRight))
            _driver.RollSettled = true;

        if (mad.LeftComponent > mad.RightComponent)
        {
            if (mad.BadLanding)
            {
                if (_driver.RollSettled)
                {
                    if (roll > (fix64)90)
                        control.Left = true;
                    else
                        control.Right = true;
                }
                else if (!_driver.PressedLeft)
                {
                    control.Left = true;
                }
            }
            else
            {
                if (_driver.RollSettled)
                {
                    if (_driver.LandsPerfectly && FixedMath.Abs(roll - (fix64)90) > (fix64)30)
                    {
                        if (roll > (fix64)90)
                            control.Left = true;
                        else
                            control.Right = true;
                    }
                }
                else if (Sim() > _driver.LandingSloppiness)
                {
                    control.Right = true;
                }

                _driver.PressedLeft = true;
            }
        }
        else
        {
            if (mad.BadLanding)
            {
                if (_driver.RollSettled)
                {
                    if (roll > (fix64)90)
                        control.Left = true;
                    else
                        control.Right = true;
                }
                else if (!_driver.PressedRight)
                {
                    control.Right = true;
                }
            }
            else
            {
                if (_driver.RollSettled)
                {
                    if (_driver.LandsPerfectly && FixedMath.Abs(roll - (fix64)90) > (fix64)30)
                    {
                        if (roll > (fix64)90)
                            control.Left = true;
                        else
                            control.Right = true;
                    }
                }
                else if (Sim() > _driver.LandingSloppiness)
                {
                    control.Left = true;
                }

                _driver.PressedRight = true;
            }
        }
    }
}
