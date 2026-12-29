using NFMWorld.Archive.Endpoints;
using NFMWorldLibrary.Gamemodes;
using NFMWorldLibrary.Multiplayer;

namespace NFMWorld.Archive.Inventory;

/// <summary>One-race achievements that need more than a running total. Each earns its own <c>goal:</c> stat.</summary>
public static class RaceGoals
{
    public const string Prefix = "goal:";

    private const string Nimi = "nfmm/nimi";
    private const string Formula7 = "nfmm/formula7";
    private const string SwordOfJustice = "nfmm/policecops";

    private static readonly string[] Bosses = ["nfmm/drmonster", "nfmm/king", "nfmm/masheen"];

    // Classes C-, C and C+ of the shipped cars.
    private static readonly string[] ClassC =
        ["nfmm/2000tornados", "nfmm/canyenaro", Formula7, "nfmm/lescrab", "nfmm/maxrevenge", Nimi];

    private static readonly (string Key, string Stage, int Seconds)[] TimeLimits =
    [
        ("time_confusion", "nfm1/10_confusion", 140), ("time_stretch", "nfm2/6_stretch", 60),
        ("time_gunrun", "nfm2/14_gunrun", 60), ("time_monsters", "nfm2/15_dwm", 165),
        ("time_4dv", "nfm2/16_4dv", 175)
    ];

    /// <param name="wonByRacing">Crossed the line first, as opposed to outlasting everyone.</param>
    public static IEnumerable<string> Earned(
        MatchResultRequest match,
        ResultPlayer player,
        bool wonByRacing,
        bool wonByWasting
    )
    {
        // Other modes hand out cars and extra health, so the result does not say what was driven.
        if (match.Gamemode is not (DefaultGamemodes.PvP or DefaultGamemodes.Deathmatch or DefaultGamemodes.Rocket))
            yield break;

        bool Did(RaceFeat feat) => player.Feats?.GetValueOrDefault(feat.ToString()) > 0;

        var car = player.CarName?.ToLowerInvariant() ?? "";
        var stage = match.StageName;

        if (player.Feats?.GetValueOrDefault(nameof(RaceFeat.SuperStar)) >= 2)
            yield return "super_star_repeat";
        if (player.Kills >= 4)
            yield return "multikill_4";
        if (player.Kills >= 6)
            yield return "multikill_6";
        if (car is Nimi or Formula7 && (player.KilledCars ?? []).Any(killed => Bosses.Contains(killed.ToLowerInvariant())))
            yield return "c_beast";
        if (match.Gamemode == DefaultGamemodes.Deathmatch && Did(RaceFeat.Overkill))
            yield return "overkill";
        if (wonByWasting && Did(RaceFeat.FinalKill))
            yield return "final_kill";

        // Modes that respawn cars bring everyone back, which is no feat.
        var respawns = match.Gamemode == DefaultGamemodes.Deathmatch
                       || RaceConstraint.From(match.Constraint) is { Racing: true, Wasting: false };

        if (!respawns && Did(RaceFeat.Revived))
            yield return "revived";

        if (!wonByRacing)
            yield break;

        if (Did(RaceFeat.NearlyWasted))
            yield return "dead_man_driving";

        // The rest are about whole stages, so a shortened race does not count.
        if (!match.StockLaps)
            yield break;

        switch (stage)
        {
            case "nfm1/11_madparty" or "nfm2/17_madparty" when car is Nimi or Formula7:

                yield return "rough_party";

                break;
            case "nfm1/5_heiscoming" or "nfm2/7_garden":

                yield return "nine_laps";

                break;
            case "nfm1/10_confusion" when car == Formula7 && Did(RaceFeat.Undamaged):

                yield return "nifty_7";

                break;
            case "nfm2/4_twisted" when match.Players.Any(other => other != player && IsSword(other.CarName))
                                       && !(player.HitByCars ?? []).Any(IsSword):

                yield return "twelve";

                break;
            case "nfm2/6_stretch" when car == Nimi:

                yield return "stretch_nimi";

                break;
            case "nfm2/9_majestic" when car == "nfmm/king":

                yield return "king";

                break;
            case "nfm2/13_diggers" when car == "nfmm/masheen":

                yield return "digger";

                break;
            case "nfm2/16_4dv" when ClassC.Contains(car) && Did(RaceFeat.Undamaged):

                yield return "4d_nightmare";

                break;
        }

        // Shipped cars only; an archive car could be built for the time.
        if (match.DurationTicks > 0 && car.StartsWith("nfmm/", StringComparison.Ordinal))
            foreach (var (key, limited, seconds) in TimeLimits)
                if (stage == limited && match.DurationTicks < TimeSpan.FromSeconds(seconds).Ticks)
                    yield return key;
    }

    private static bool IsSword(string? car) => string.Equals(car, SwordOfJustice, StringComparison.OrdinalIgnoreCase);
}
