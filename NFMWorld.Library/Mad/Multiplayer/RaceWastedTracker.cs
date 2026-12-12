namespace NFMWorldLibrary.Multiplayer;

/// <summary>Orders owner snapshots and detects one wasted transition per car life.
/// Tick ordering is wrap-safe (see TickSequence): tick zero is a valid first tick, and a tick
/// after uint.MaxValue wraps to zero still counts as after. A new stream generation resets
/// ordering entirely, since a reconnected owner's tick counter may restart near zero.
/// </summary>
public sealed class RaceWastedTracker
{
    private readonly Dictionary<Guid, (uint Tick, bool Wasted, ulong Generation)> _states = [];

    public bool TryUpdate(Guid player, uint tick, bool wasted, out bool newlyWasted)
        => TryUpdate(player, tick, wasted, 0, out newlyWasted);

    public bool TryUpdate(Guid player, uint tick, bool wasted, ulong generation, out bool newlyWasted)
    {
        newlyWasted = false;

        if (_states.TryGetValue(player, out var previous)
            && previous.Generation == generation
            && !TickSequence.IsAfter(tick, previous.Tick))
            return false;
        newlyWasted = wasted && (previous == default || previous.Generation != generation || !previous.Wasted);
        _states[player] = (tick, wasted, generation);

        return true;
    }

    public void Reset(Guid player) => _states.Remove(player);

    public static string? Message(IEnumerable<KeyValuePair<byte, ServerSidePlayerInfo>> players, Guid victimId, int damageSource)
    {
        var roster = players.OrderBy(p => p.Key).Select(p => p.Value).ToArray();
        var victim = Array.FindIndex(roster, p => p.Id == victimId);

        if (victim < 0)
            return null;
        var attacker = damageSource - 1;

        return attacker >= 0 && attacker < roster.Length && attacker != victim
            ? $"{roster[victim].PlayerName} has been wasted by {roster[attacker].PlayerName}!"
            : $"{roster[victim].PlayerName} has been wasted!";
    }
}
