using NFMWorld.PluginSystem;

namespace NFMWorldLibrary.Navigation;

[PluginVisible]
public enum NavigationStatus
{
    Building,
    Driving,
    ApproachingJump,
    Airborne,
    Recovering,
    Unreachable
}

/// 
[PluginVisible(Visible.IncludingAllMembersOfType)]
public readonly record struct NavigationIntent(
    bool Wasting,
    int AttackSlot,
    int RepairPriority,
    bool SeekPower,
    bool AllowStunt,
    bool Patrol = false,
    bool WantsRepair = false,
    // A place to drive to instead of the next gate; a new id replans. Zero is none.
    int DestinationId = 0,
    fix64 DestinationX = default,
    fix64 DestinationZ = default,
    NavigationRoadStyle Road = NavigationRoadStyle.Auto,
    NavigationRampStyle Ramps = NavigationRampStyle.Auto,
    // Scales how far ahead of an attack target to aim.
    double LeadScale = 1,
    // The bot is off the gas on purpose, so standing still is not being stuck.
    bool Waiting = false
);

[PluginVisible]
public enum NavigationRoadStyle : byte
{
    Auto,

    // Keep to the road instead of cutting corners and gates.
    Follow,

    // Cut across clear ground whatever the car.
    Cut
}

[PluginVisible]
public enum NavigationRampStyle : byte
{
    Auto,
    Avoid,
    Take,

    // Take, lining up from further back.
    Approach
}

[PluginVisible(Visible.IncludingAllMembersOfType)]
public readonly record struct NavigationDecision(
    bool Up,
    bool Down,
    bool Left,
    bool Right,
    bool Handb,
    NavigationStatus Status,
    bool AllowStunt,
    bool NearGate,
    bool MissedGate,
    bool HasPowerRoute = false,
    bool AirBoost = false,
    bool ForcePowerStunt = false
)
{
    public static NavigationDecision Neutral(NavigationStatus status = NavigationStatus.Driving)
        => new(false, false, false, false, false, status, false, false, false);
}
