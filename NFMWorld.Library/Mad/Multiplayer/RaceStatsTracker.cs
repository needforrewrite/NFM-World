using NFMWorldLibrary.Gamemodes;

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
    }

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

        var roster = players.OrderBy(p => p.Key).Select(p => p.Value.Id).ToArray();
        var attacker = damageSource - 1;

        if (attacker < 0 || attacker >= roster.Length || roster[attacker] == victimId)
            return;

        var stats = Of(roster[attacker]);
        stats.Kills++;
        (stats.Killed ??= []).Add(victimId);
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
                        Killed = stats?.Killed?.ToArray()
                    };
                }
            )
        ]
    };
}
