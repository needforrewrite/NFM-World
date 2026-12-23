using System.Globalization;
using FixedMathSharp;

namespace NFMWorld.Ai.Classic;

internal enum Choice
{
    Auto,
    On,
    Off
}

internal enum RampStyle
{
    Auto,
    Avoid,
    Either,
    Take,
    Approach
}

internal enum StuntStyle
{
    Auto,
    None,
    Rolls,
    Backflips,
    Frontflips,
    Flips,
    Always
}

internal enum Hunt
{
    Off,
    Behind,
    Always
}

/// <summary>Wait at (X, Z) once the player has crossed <see cref="Checkpoint"/> gates.</summary>
internal sealed record CampSpot(int Checkpoint, fix64 X, fix64 Z, fix64 ReleaseX, fix64 ReleaseZ, fix64 ReleaseRadius);

/// <summary>
/// The bot's parameters. The defaults are the generic free-play driver; campaigns set the
/// values the original game keyed on stage number and car.
/// </summary>
internal sealed class ClassicSettings
{
    public readonly int HoldStart;
    public readonly int ReverseStart;
    public readonly fix64 RubberBand;
    public readonly int GasPauseMin;
    public readonly int AimLag;
    public readonly fix64? RoadFollow;
    public readonly fix64 SteerTolerance;
    public readonly RampStyle Ramps;
    public readonly int? TurnStyle;
    public readonly Choice GasInTurns;
    public readonly fix64 LandingSloppiness;
    public readonly fix64 LandingMargin;
    public readonly StuntStyle Stunts;
    public readonly fix64? StuntCautionMax;
    public readonly Choice BounceLanding;
    public readonly Choice PerfectLanding;
    public readonly fix64 RepairAt;
    public readonly fix64 RepairUrgentAt;
    public readonly bool Attack;
    public readonly fix64 AttackPower;
    public readonly fix64 AttackRange;
    public readonly fix64 AttackMinRange;
    public readonly fix64 AttackSight;
    public readonly fix64 AttackScale;
    public readonly fix64 AttackMaxChance;
    public readonly fix64 AttackLeadMax;
    public readonly int AttackMaxTicks;
    public readonly Hunt Hunt;
    public readonly int HuntGap;
    public readonly fix64 HuntMinPower;
    public readonly int AvoidPlayerLead;
    public readonly CampSpot[] Camp;

    public ClassicSettings(Dictionary<string, string> values)
    {
        HoldStart = Int(values, "holdStart", 0);
        ReverseStart = Int(values, "reverseStart", 0);
        RubberBand = Number(values, "rubberBand") ?? fix64.Zero;
        GasPauseMin = Int(values, "gasPauseMin", 0);
        AimLag = Int(values, "aimLag", 0);
        RoadFollow = Number(values, "roadFollow");
        SteerTolerance = Number(values, "steerTolerance") ?? (fix64)4;
        Ramps = Text(values, "ramps") switch
        {
            "avoid" => RampStyle.Avoid,
            "either" => RampStyle.Either,
            "take" => RampStyle.Take,
            "approach" => RampStyle.Approach,
            _ => RampStyle.Auto
        };
        TurnStyle = Text(values, "turnStyle") switch
        {
            "steer" => SharpTurn.Steer,
            "brake" => SharpTurn.Brake,
            "handbrake" => SharpTurn.Handbrake,
            _ => null
        };
        GasInTurns = Toggle(values, "gasInTurns");
        LandingSloppiness = Number(values, "landingSloppiness") ?? fix64.Zero;
        LandingMargin = Number(values, "landingMargin") ?? (fix64)2;
        Stunts = Text(values, "stunts") switch
        {
            "none" => StuntStyle.None,
            "rolls" => StuntStyle.Rolls,
            "backflips" => StuntStyle.Backflips,
            "frontflips" => StuntStyle.Frontflips,
            "flips" => StuntStyle.Flips,
            "always" => StuntStyle.Always,
            _ => StuntStyle.Auto
        };
        StuntCautionMax = Number(values, "stuntCautionMax");
        BounceLanding = Toggle(values, "bounceLanding");
        PerfectLanding = Toggle(values, "perfectLanding");
        RepairAt = Number(values, "repairAt") ?? (fix64)50;
        RepairUrgentAt = Number(values, "repairUrgentAt") ?? (fix64)80;
        Attack = Toggle(values, "attack") != Choice.Off;
        AttackPower = Number(values, "attackPower") ?? (fix64)60;
        AttackRange = Number(values, "attackRange") ?? (fix64)2000;
        AttackMinRange = Number(values, "attackMinRange") ?? fix64.Zero;
        AttackSight = Number(values, "attackSight") ?? (fix64)85;
        AttackScale = Number(values, "attackScale") ?? fix64.One;
        AttackMaxChance = Number(values, "attackMaxChance") ?? (fix64)0.7f;
        AttackLeadMax = Number(values, "attackLeadMax") ?? fix64.One;
        AttackMaxTicks = Int(values, "attackMaxTicks", 500);
        Hunt = Text(values, "hunt") switch
        {
            "always" => Hunt.Always,
            "behind" => Hunt.Behind,
            _ => Hunt.Off
        };
        HuntGap = Int(values, "huntGap", 3);
        HuntMinPower = Number(values, "huntMinPower") ?? (fix64)50;
        AvoidPlayerLead = Int(values, "avoidPlayerLead", 0);
        Camp = CampSpots(Text(values, "camp"));
    }

    private static string? Text(Dictionary<string, string> values, string key)
        => values.TryGetValue(key, out var value) ? value : null;

    private static Choice Toggle(Dictionary<string, string> values, string key)
        => Text(values, key) switch
        {
            "on" => Choice.On,
            "off" => Choice.Off,
            _ => Choice.Auto
        };

    private static int Int(Dictionary<string, string> values, string key, int fallback)
        => int.TryParse(Text(values, key), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
            ? value
            : fallback;

    private static fix64? Number(Dictionary<string, string> values, string key)
        => float.TryParse(Text(values, key), NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
            ? (fix64)value
            : null;

    /// <summary><c>checkpoint,x,z,releaseX,releaseZ,releaseRadius</c> groups separated by ';'.</summary>
    private static CampSpot[] CampSpots(string? value)
    {
        if (value is null)
            return [];

        var spots = new List<CampSpot>();

        foreach (var group in value.Split(';'))
        {
            var parts = group.Split(',');
            var numbers = new int[6];
            var valid = parts.Length == 6;

            for (var i = 0; valid && i < 6; i++)
                valid = int.TryParse(parts[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out numbers[i]);

            if (valid)
                spots.Add(
                    new CampSpot(
                        numbers[0],
                        (fix64)numbers[1],
                        (fix64)numbers[2],
                        (fix64)numbers[3],
                        (fix64)numbers[4],
                        (fix64)numbers[5]
                    )
                );
        }

        return spots.ToArray();
    }
}
