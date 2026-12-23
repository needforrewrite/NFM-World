namespace NFMWorld.Archive.Inventory;

/// <summary>The <c>UserStats</c> keys an achievement can count, in words.</summary>
public static class AchievementStats
{
    public static readonly (string Key, string Label)[] Totals =
    [
        ("games", "Matches played"), ("wins", "Matches won"),
        ("races", "Races played"), ("race_wins", "Races won"),
        ("wasting_games", "Wasting matches"), ("wasting_wins", "Wasting matches won"),
        ("both_games", "Racing + wasting matches"), ("both_wins_racer", "Racing + wasting won by racing"),
        ("both_wins_waster", "Racing + wasting won by wasting"),
        ("outnumbered_waster_wins", "Outnumbered wasting wins"),
        ("kills", "Cars wasted"), ("deaths", "Times wasted"), ("checkpoints", "Checkpoints passed")
    ];

    // Per car and per stage keys exist once someone has played them.
    public static readonly (string Prefix, string Label)[] Targeted =
    [
        ("wastes:car:", "Cars wasted using"), ("checkpoints:car:", "Checkpoints using"),
        ("stage_played:", "Matches on"), ("stage_wins:", "Wins on")
    ];

    /// <summary>"Cars wasted: 50".</summary>
    public static string Goal(string? stat, long threshold) => $"{Label(stat ?? "")}: {threshold}";

    private static string Label(string stat)
    {
        foreach (var (key, label) in Totals)
            if (key == stat)
                return label;

        foreach (var (prefix, label) in Targeted)
            if (stat.StartsWith(prefix, StringComparison.Ordinal))
                return $"{label} {stat[prefix.Length..]}";

        return stat;
    }
}
