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
        ("won_racing", "Matches won by racing"), ("won_wasting", "Matches won by wasting"),
        ("kills", "Cars wasted"), ("deaths", "Times wasted"), ("checkpoints", "Checkpoints passed")
    ];

    // Per car and per stage keys exist once someone has played them.
    public static readonly (string Prefix, string Label)[] Targeted =
    [
        ("wastes:car:", "Cars wasted using"), ("checkpoints:car:", "Checkpoints using"),
        ("stage_played:", "Matches on"), ("stage_wins:", "Wins on")
    ];

    /// <summary>Things to do once, worded as an instruction.</summary>
    public static readonly (string Key, string Label)[] Goals =
    [
        ("campaign:nfm1", "Complete the NFM 1 campaign"),
        ("campaign:nfm2", "Complete the NFM 2 campaign"),
        ("goal:nfm1_starters", "Complete the NFM 1 campaign using only starting cars"),
        ("goal:nfm2_starters", "Complete the NFM 2 campaign using only starting cars"),
        ("goal:nfm1_pacifist", "Complete the NFM 1 campaign without wasting an opponent"),
        ("goal:nfm2_pacifist", "Complete the NFM 2 campaign without wasting an opponent"),
        ("goal:nfm1_nimi", "Complete the NFM 1 campaign using only Nimi"),
        ("goal:nfm2_nimi", "Complete the NFM 2 campaign using only Nimi"),
        ("goal:rough_party", "Win The Mad Party by racing with Nimi or Formula 7"),
        ("goal:nine_laps", "Win He Is Coming For You Next or The Garden of the King by racing all 9 laps"),
        ("goal:nifty_7", "Win Confusion In An Illusion by racing Formula 7 without taking any damage"),
        ("goal:twelve", "Win Twisted Revenge by racing without being hit by a Sword of Justice in the race"),
        ("goal:stretch_nimi", "Win The Stretch by racing with Nimi"),
        ("goal:king", "Win Majestic Duty by racing with EL KING"),
        ("goal:digger", "Win Digger's Revenge by racing with M A S H E E N"),
        ("goal:4d_nightmare", "Win Four Dimensional Vertigo by racing a class C car without taking any damage"),
        ("feat:SuperStar", "Perform a super star stunt"),
        ("goal:super_star_repeat", "Perform two super star stunts in one race"),
        ("goal:dead_man_driving", "Win by racing while at 95% damage or more"),
        ("feat:CloseFix", "Fix your car while at 95% damage or more"),
        ("goal:revived", "Get fixed after being wasted, where wasted cars do not respawn"),
        ("goal:final_kill", "Win a race by wasting the last opponent"),
        ("goal:multikill_4", "Waste 4 opponents in one race"),
        ("goal:multikill_6", "Waste 6 opponents in one race"),
        ("goal:c_beast", "Waste DR Monstaa, EL KING or M A S H E E N using Nimi or Formula 7"),
        ("feat:Assassination", "Waste an undamaged opponent with one hit"),
        ("feat:PowerStreak", "Land 5 stunts in a row that each leave you at 90% power or more"),
        ("feat:Launch", "Launch an opponent outside the stage"),
        ("feat:BounceChain", "Do 10 aerial bounces without landing"),
        ("goal:overkill", "Deal over 150% damage to one opponent in Deathmatch"),
        ("goal:time_confusion", "Win Confusion In An Illusion in under 2:20 with a base car"),
        ("goal:time_stretch", "Win The Stretch in under 1:00 with a base car"),
        ("goal:time_gunrun", "Win The Gun Run in under 1:00 with a base car"),
        ("goal:time_monsters", "Win Dances with Monsters in under 2:45 with a base car"),
        ("goal:time_4dv", "Win Four Dimensional Vertigo in under 2:55 with a base car")
    ];

    /// <summary>"Cars wasted: 50", or the instruction when once is enough.</summary>
    public static string Goal(string? stat, long threshold)
    {
        var label = Label(stat ?? "");

        return threshold == 1 && Goals.Any(goal => goal.Key == stat) ? label : $"{label}: {threshold}";
    }

    private static string Label(string stat)
    {
        foreach (var (key, label) in Totals)
            if (key == stat)
                return label;

        foreach (var (key, label) in Goals)
            if (key == stat)
                return label;

        foreach (var (prefix, label) in Targeted)
            if (stat.StartsWith(prefix, StringComparison.Ordinal))
                return $"{label} {stat[prefix.Length..]}";

        return stat;
    }
}
