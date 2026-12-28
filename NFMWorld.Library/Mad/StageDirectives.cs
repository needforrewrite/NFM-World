using System.Globalization;
using TightPack;
using NFMWorldLibrary.Radpack;
using NFMWorld.PluginSystem;
using NFMWorldLibrary.FixedMath;

namespace NFMWorldLibrary;

/// <summary>Which component of a car's spawn a start directive sets.</summary>
[PluginVisible]
public enum StartAxis : byte
{
    X,
    Z,
    Y,
    Yaw,
    Pitch,
    Roll
}

/// <summary>
/// One <c>xstart</c>/<c>ystart</c>/<c>xzstart</c>/<c>startheight</c> line: the player count it was
/// written for and its per-player values. phy-addons applies a line only when the count matches the
/// race's player count, so the raw lines are kept and resolved at spawn time.
/// </summary>
[TightPackable(GenerateType.VersionTolerant), PluginVisible]
public partial record StageStart(
    [property: TightPackOrder(0), PluginVisible, AffectsGameplay] StartAxis Axis,
    [property: TightPackOrder(1), PluginVisible, AffectsGameplay] int PlayerCount,
    [property: TightPackOrder(2), PluginVisible, AffectsGameplay] float[] Values
);

/// <summary>
/// <c>pulsegrnd(a,b,c)</c>: ground and ground-polygon colours scale by
/// <c>a + b * sin(tick * c)</c>.
/// </summary>
[TightPackable(GenerateType.VersionTolerant), PluginVisible]
public readonly partial record struct GroundPulse(
    [property: TightPackOrder(0), PluginVisible] float A,
    [property: TightPackOrder(1), PluginVisible] float B,
    [property: TightPackOrder(2), PluginVisible] float C
);

/// <summary>
/// <c>soundtrackloop(start,end)</c>: where the soundtrack loops, in seconds of the original track. It plays
/// from the beginning, and jumps back to <c>Start</c> whenever it reaches <c>End</c>.
/// </summary>
[TightPackable(GenerateType.VersionTolerant), PluginVisible]
public readonly partial record struct MusicLoop(
    [property: TightPackOrder(0), PluginVisible] double Start,
    [property: TightPackOrder(1), PluginVisible] double End
)
{
    public static MusicLoop? Create(double start, double end)
        => start >= 0 && end > start && double.IsFinite(end) ? new MusicLoop(start, end) : null;
}

/// <summary>
/// <c>deathzone(x,y,z,radius,height,damage,interval,fire,particles[,r,g,b])</c>: a cylindrical
/// hazard. <c>Y</c> is the floor height, <c>Height</c> reaches upward from it, and <c>Damage</c>
/// is applied once every <c>IntervalTicks</c> simulation ticks. <c>fire</c> selects the permanent
/// burning visual, <c>particles</c> is how many flame tongues it draws, and the optional colour
/// overrides the stage's flame palette for this zone.
/// </summary>
[TightPackable(GenerateType.VersionTolerant), PluginVisible]
public readonly partial record struct DeathZone(
    [property: TightPackOrder(0), PluginVisible, AffectsGameplay] int X,
    [property: TightPackOrder(1), PluginVisible, AffectsGameplay] int Y,
    [property: TightPackOrder(2), PluginVisible, AffectsGameplay] int Z,
    [property: TightPackOrder(3), PluginVisible, AffectsGameplay] int Radius,
    [property: TightPackOrder(4), PluginVisible, AffectsGameplay] int Height,
    [property: TightPackOrder(5), PluginVisible, AffectsGameplay] int Damage,
    [property: TightPackOrder(6), PluginVisible, AffectsGameplay] int IntervalTicks,
    [property: TightPackOrder(7), PluginVisible, NoGameplayEffect] bool Fire,
    [property: TightPackOrder(8), PluginVisible, NoGameplayEffect] int FireParticles = 24,
    [property: TightPackOrder(9), PluginVisible, NoGameplayEffect] Color3? FireColor = null
)
{
    public const int DefaultFireParticles = 24;
    public const int MaxFireParticles = 128;
}

/// <summary>
/// <c>campspot(id,checkpoint,x,z,areaX,areaZ,areaRadius)</c>: where a computer driver told to use
/// <c>Id</c> waits once the player has crossed <c>Checkpoint</c> gates (every lap counts), until the
/// player enters the area. Spots may share an id; a driver takes them in file order.
/// </summary>
[TightPackable(GenerateType.VersionTolerant), PluginVisible]
public readonly partial record struct CampSpot(
    [property: TightPackOrder(0), PluginVisible] string Id,
    [property: TightPackOrder(1), PluginVisible] int Checkpoint,
    [property: TightPackOrder(2), PluginVisible] int X,
    [property: TightPackOrder(3), PluginVisible] int Z,
    [property: TightPackOrder(4), PluginVisible] int AreaX,
    [property: TightPackOrder(5), PluginVisible] int AreaZ,
    [property: TightPackOrder(6), PluginVisible] int AreaRadius
)
{
    public const string Directive = "campspot(";

    /// <summary>Keeps an id readable in a stage line and in a campaign's list of ids.</summary>
    public static string CleanId(string id)
        => string.Concat(id.Where(c => char.IsLetterOrDigit(c) || c is '_' or '-'));

    public static bool TryParse(string line, out CampSpot spot)
    {
        spot = default;
        var end = line.IndexOf(')');

        if (!line.StartsWith(Directive, StringComparison.Ordinal) || end < 0)
            return false;

        var args = line[Directive.Length..end].Split(',', StringSplitOptions.TrimEntries);
        var id = CleanId(args[0]);

        if (args.Length != 7 || id.Length == 0)
            return false;

        Span<int> numbers = stackalloc int[6];

        for (var i = 0; i < numbers.Length; i++)
        {
            if (!int.TryParse(args[i + 1], NumberStyles.Integer, CultureInfo.InvariantCulture, out numbers[i]))
                return false;
        }

        spot = new CampSpot(
            id,
            Math.Max(numbers[0], 0),
            numbers[1],
            numbers[2],
            numbers[3],
            numbers[4],
            Math.Max(numbers[5], 0)
        );

        return true;
    }

    /// <summary>The distinct ids a stage offers, without building the stage. Empty when it cannot be read.</summary>
    public static string[] IdsOn(string stage)
    {
        var path = $"data/stages/{stage}.txt";
        IEnumerable<CampSpot> spots = [];

        if (!RadpackReader.IsArchiveId(stage) && TheVFS.VFS.FileExists(path))
            spots = TheVFS.VFS.ReadAllLines(path)
                .Select(line => TryParse(line.Trim(), out var spot) ? spot : default)
                .Where(spot => spot.Id is not null);
        else if (RadpackReader.TryReadTrack(stage, out _) is { } track)
            spots = track.CampSpots;

        return spots.Select(spot => spot.Id).Distinct().ToArray();
    }
}

/// <summary>
/// <c>flameColor1/2/3(r,g,b)</c> and <c>flameSnapDiv(x,y,z)</c>: the two wasted-car fire colours
/// (outer, inner), the pre-fire ember colour (<c>flameColor3</c>, a phy-addons extension — phy
/// hardcodes it) and the per-channel snap divisors.
/// </summary>
[TightPackable(GenerateType.VersionTolerant), PluginVisible]
public readonly partial record struct FlamePalette(
    [property: TightPackOrder(0), PluginVisible] Color3 Outer,
    [property: TightPackOrder(1), PluginVisible] Color3 Inner,
    [property: TightPackOrder(2), PluginVisible] Color3 Ember,
    [property: TightPackOrder(3), PluginVisible] float SnapDivX,
    [property: TightPackOrder(4), PluginVisible] float SnapDivY,
    [property: TightPackOrder(5), PluginVisible] float SnapDivZ
)
{
    /// <summary>phy's stock palette: orange/light-orange fire, near-white embers.</summary>
    public static FlamePalette Default { get; } = new(
        new Color3(255, 169, 89),
        new Color3(255, 207, 136),
        new Color3(230, 230, 230),
        4f,
        3f,
        2f
    );
}
