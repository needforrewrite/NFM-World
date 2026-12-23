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
    bool WantsRepair = false
);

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
