using NFMWorldLibrary.Gamemodes;
using NFMWorldLibrary.Hud;

namespace NFMWorldLibrary.Multiplayer;

/// <summary>Per-player race stats a game master gathers from relayed car states.</summary>
public sealed class RaceStatsTracker
{
    private sealed class Stats
    {
        public int Kills;
        public int Deaths;
        public int Checkpoints;
        public (byte Lap, ushort Checkpoint) Furthest;
        public List<Guid>? Killed;
        public readonly Dictionary<RaceFeat, int> Feats = [];
        public readonly HashSet<Guid> HitBy = [];

        /// <summary>Share of each opponent's health taken, summed over its lives.</summary>
        public readonly Dictionary<Guid, double> Dealt = [];

        public bool Seen;
        public bool WasDamaged;
        public bool WasWasted;
        public int Damage;
        public int MaxDamage;
        public uint HealthyTick;
        public uint Stunt;
        public int PowerStreak;
        public bool Bouncing;
        public int Bounces;
        public bool Outside;

        public void Add(RaceFeat feat) => Feats[feat] = Feats.GetValueOrDefault(feat) + 1;
    }

    private const double NearlyWasted = 0.95;
    private const double OverkillShare = 1.5;
    private const int PowerStreakLength = 5;
    private const int BounceChainLength = 10;

    /// <summary>One hit lands over a few collision passes; this is a quarter second of owner ticks.</summary>
    private const uint OneHitTicks = 16;

    private Guid[]? _roster;
    private Guid? _lastKiller;

    private readonly Dictionary<Guid, Stats> _stats = [];

    private Stats Of(Guid player)
    {
        if (!_stats.TryGetValue(player, out var stats))
            _stats[player] = stats = new Stats();

        return stats;
    }

    /// <summary>Counts one checkpoint each time a car gets further than it has been.</summary>
    public void Progress(Guid player, byte lap, ushort checkpoint)
    {
        var stats = Of(player);

        if (lap < stats.Furthest.Lap || (lap == stats.Furthest.Lap && checkpoint <= stats.Furthest.Checkpoint))
            return;

        stats.Furthest = (lap, checkpoint);
        stats.Checkpoints++;
    }

    /// <summary>Counts a death, and the kill when <paramref name="damageSource"/> names another car.</summary>
    public void Wasted(IEnumerable<KeyValuePair<byte, ServerSidePlayerInfo>> players, Guid victimId, int damageSource)
    {
        Of(victimId).Deaths++;
        _lastKiller = Attacker(players, victimId, damageSource);

        if (_lastKiller is not { } attacker)
            return;

        var stats = Of(attacker);
        stats.Kills++;
        (stats.Killed ??= []).Add(victimId);
    }

    private Guid? Attacker(IEnumerable<KeyValuePair<byte, ServerSidePlayerInfo>> players, Guid victim, int damageSource)
    {
        _roster ??= players.OrderBy(p => p.Key).Select(p => p.Value.Id).ToArray();
        var index = damageSource - 1;

        return index >= 0 && index < _roster.Length && _roster[index] != victim ? _roster[index] : null;
    }

    /// <summary>Compares a car's state with its last one to find feats, its own or its attacker's.</summary>
    /// <param name="maxDamage">Zero when the car's stats are unknown, which skips everything health based.</param>
    /// <param name="outside">Whether the car is past the stage's boundary walls.</param>
    public void Observe(
        IEnumerable<KeyValuePair<byte, ServerSidePlayerInfo>> players,
        Guid player,
        in PlayerState state,
        int maxDamage,
        bool outside
    )
    {
        var frame = state.CarFrame;
        var stats = Of(player);
        var wasted = frame.TheBitFlags.Wasted;
        var attackerId = Attacker(players, player, state.DamageSource);
        var attacker = attackerId is { } source ? Of(source) : null;

        if (!stats.Seen)
        {
            stats.Seen = true;
            stats.Stunt = state.CompletedStunt.Sequence;
            stats.HealthyTick = state.Ticks;
        }

        stats.MaxDamage = maxDamage;
        stats.WasDamaged |= frame.Damage > 0;

        if (maxDamage > 0)
        {
            var before = Math.Min(stats.Damage, maxDamage);
            var now = Math.Clamp(frame.Damage, 0, maxDamage);

            if (now > before && attacker is not null && attackerId is { } hitter)
            {
                stats.HitBy.Add(hitter);
                var dealt = attacker.Dealt.GetValueOrDefault(player);
                var total = dealt + (now - before) / (double)maxDamage;
                attacker.Dealt[player] = total;
                if (dealt < OverkillShare && total >= OverkillShare)
                    attacker.Add(RaceFeat.Overkill);
                if (before < maxDamage && now == maxDamage && state.Ticks - stats.HealthyTick <= OneHitTicks)
                    attacker.Add(RaceFeat.Assassination);
            }

            if (now < before && !stats.WasWasted && before >= maxDamage * NearlyWasted)
                stats.Add(RaceFeat.CloseFix);
        }

        if (stats.WasWasted && !wasted)
            stats.Add(RaceFeat.Revived);
        if (frame.Damage <= 0)
            stats.HealthyTick = state.Ticks;
        if (outside && !stats.Outside)
            attacker?.Add(RaceFeat.Launch);

        ObserveStunts(stats, state);

        stats.Outside = outside;
        stats.WasWasted = wasted;
        stats.Damage = frame.Damage;
    }

    private static void ObserveStunts(Stats stats, in PlayerState state)
    {
        var frame = state.CarFrame;

        if (state.CompletedStunt.Sequence > stats.Stunt)
        {
            stats.Stunt = state.CompletedStunt.Sequence;
            if ((float)state.CompletedStunt.Powerup > RaceAnnouncer.SuperStarPowerup)
                stats.Add(RaceFeat.SuperStar);

            // 98 is a full power bar.
            stats.PowerStreak = (float)frame.Power >= 98 * 0.9f ? stats.PowerStreak + 1 : 0;

            if (stats.PowerStreak == PowerStreakLength)
            {
                stats.PowerStreak = 0;
                stats.Add(RaceFeat.PowerStreak);
            }
        }

        // An aerial bounce is gas and brake pressed together.
        var bouncing = !frame.TheBitFlags.Mtouch && frame.TheBitFlags is { Up: true, Down: true };

        if (frame.TheBitFlags.Mtouch)
            stats.Bounces = 0;
        else if (bouncing && !stats.Bouncing && ++stats.Bounces == BounceChainLength)
            stats.Add(RaceFeat.BounceChain);

        stats.Bouncing = bouncing;
    }

    private RaceFeatCount[]? FeatsOf(Guid player, Stats stats)
    {
        var feats = new Dictionary<RaceFeat, int>(stats.Feats);

        if (_lastKiller == player)
            feats[RaceFeat.FinalKill] = 1;
        if (stats is { Seen: true, WasDamaged: false })
            feats[RaceFeat.Undamaged] = 1;
        if (stats is { WasWasted: false, MaxDamage: > 0 } && stats.Damage >= stats.MaxDamage * NearlyWasted)
            feats[RaceFeat.NearlyWasted] = 1;

        return feats.Count == 0 ? null : [.. feats.Select(feat => new RaceFeatCount(feat.Key, feat.Value))];
    }

    public RaceResults Apply(RaceResults results) => new()
    {
        GamemodeId = results.GamemodeId,
        RaceDuration = results.RaceDuration,
        Standings =
        [
            .. results.Standings.Select(standing =>
                {
                    var stats = _stats.GetValueOrDefault(standing.PlayerId);

                    return standing with
                    {
                        Kills = stats?.Kills ?? 0,
                        Deaths = stats?.Deaths ?? 0,
                        Checkpoints = stats?.Checkpoints ?? 0,
                        Killed = stats?.Killed?.ToArray(),
                        Feats = stats is null ? null : FeatsOf(standing.PlayerId, stats),
                        HitBy = stats is { HitBy.Count: > 0 } ? [.. stats.HitBy] : null
                    };
                }
            )
        ]
    };
}
