namespace NFMWorld.Ai.Classic;

internal static class Fix
{
    public const int None = 0;
    public const int OnTheWay = 1;
    public const int Nearest = 2;
    public const int Close = 3;
    public const int Jumping = 4;
}

internal static class StuntPhase
{
    public const int None = -1;
    public const int Takeoff = 0;
    public const int Flipping = 1;
    public const int Landing = 2;
}

internal static class SharpTurn
{
    public const int Steer = 0;
    public const int Brake = 1;
    public const int Handbrake = 2;
    public const int LiftGas = 3;
}

internal sealed class DriverState
{
    public int AttackTicks;
    public int AttackedCar;
    public bool Afta;
    public int Fixing;
    public int RethinkAfter;
    public int TicksSinceRethink;
    public fix64 SteerTolerance = (fix64)4;
    public int SharpTurn;
    public fix64 LandingMargin = (fix64)30;
    public fix64 LandingSloppiness = (fix64)0.5;
    public fix64 StuntCaution = (fix64)0.5;
    public bool LandsPerfectly;
    public fix64 LeadAhead;
    public int StuntPhase;
    public fix64 TakeoffXy;
    public fix64 TakeoffZy;
    public int AirTicks;
    public int Flip;
    public int Roll;
    public bool FlipReverses;
    public bool RollReverses;
    public int FlipAfter;
    public fix64 TakeoffTotalZy;
    public fix64 FlipTarget;
    public fix64 TakeoffTotalXy;

    // Tabletop: roll Roll's way to ~180, then back to level.
    public bool Tabletop;
    public bool TabletopBack;
    public bool TabletopDone;
    public int RollAfter;
    public bool PressedUp;
    public bool PressedDown;
    public bool PressedLeft;
    public bool PressedRight;
    public bool RollSettled;
    public bool PitchSettled;
    public bool StraightenPitch;
    public bool StraightenRoll;
    public int LandingStep;
    public bool Missed;
    public bool WastingOpened;
    public int WastingOpeningTicks;
    public bool ForceStunt;
    public int FixCooldown;

    /// <summary>Original ticks left of the start hold and the start reverse.</summary>
    public int HoldTicks;

    public int ReverseTicks;

    /// <summary>Gas/coast cycle while rubber-banding.</summary>
    public int GasTicks;

    public int GasPause;
    public int ActivePause;

    public fix64 SkipLevel = fix64.One;
    public bool FollowsRoad = true;

    public int AimAge;
    public int AimDelay;
    public fix64 HeldAim;

    /// <summary>Gate a hunter is driving back to, or -1.</summary>
    public int HuntGate = -1;

    /// <summary>Camp spots already sprung, in order.</summary>
    public int CampsDone;
}
