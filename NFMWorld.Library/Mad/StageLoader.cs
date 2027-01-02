using System.Globalization;
using System.Text;
using TightPack;
using NFMWorld.PluginSystem;
using NFMWorldLibrary.FixedMath;
using NFMWorldLibrary.Multiplayer;
using NFMWorldLibrary.Rad;
using NFMWorldLibrary.Radpack;
using NFMWorldLibrary.Navigation;
using NFMWorldLibrary.Util;
using NFMWorld.Sentry;

namespace NFMWorldLibrary;

[TightPackable(GenerateType.VersionTolerant), PluginVisible]
[TightPackAllowSerialize]
public readonly partial record struct PiecePlacement(
    [property: TightPackOrder(0), PluginVisible, AffectsGameplay]
    PiecePlacementType Type,
    [property: TightPackOrder(1), PluginVisible, AffectsGameplay]
    Rad3d Object,
    [property: TightPackOrder(2), PluginVisible, AffectsGameplay]
    f64Vector3 Position,
    [property: TightPackOrder(3), PluginVisible, AffectsGameplay]
    f64Euler Rotation,
    [property: TightPackOrder(4), PluginVisible, AffectsGameplay]
    AiNodeKind? NodeKind = null,
    [property: TightPackOrder(5), PluginVisible, AffectsGameplay]
    bool IsSpecial = false,
    [property: TightPackOrder(6), PluginVisible, AffectsGameplay]
    bool IsWall = false,
    // pile(seed,width,height,x,z): the mesh in Object is generated from these three.
    [property: TightPackOrder(7), PluginVisible, NoGameplayEffect]
    int PileSeed = 0,
    [property: TightPackOrder(8), PluginVisible, NoGameplayEffect]
    int PileWidth = 0,
    [property: TightPackOrder(9), PluginVisible, NoGameplayEffect]
    int PileHeight = 0,
    // Set on the pieces a maxr/maxl/maxt/maxb line generates, so converging walls move their own side.
    [property: TightPackOrder(10), PluginVisible, AffectsGameplay]
    WallDirection? WallSide = null
)
{
    [TightPackIgnore] public PlacementText? TextSource { get; init; }
    [TightPackOrder(11), AffectsGameplay] public StageTriggerBounds? TriggerBounds { get; init; }
    [TightPackOrder(12), AffectsGameplay] public float? UniformScale { get; init; }
    [TightPackOrder(13), AffectsGameplay] public bool LegacyModel { get; init; }
    public float Scale => UniformScale is > 0 and <= float.MaxValue ? UniformScale.Value : 1f;

    public bool HasTrigger => Type is PiecePlacementType.CheckPoint or PiecePlacementType.FixHoop;
    public StageTriggerBounds? CustomTriggerBounds => HasTrigger && TriggerBounds is { IsValid: true } bounds
        ? bounds : null;

    public StageTriggerBounds DefaultTriggerBounds => Type == PiecePlacementType.FixHoop
        ? StageTriggerBounds.FixDefault : StageTriggerBounds.CheckpointDefault;
}

public readonly record struct PlacementText(
    PiecePlacementType Type,
    string? NumericId,
    int ModelOffset,
    string Suffix,
    bool FloatHeight,
    AiNodeKind? OriginalAiTag = null
);

[PluginVisible]
public enum PiecePlacementType : byte
{
    CollisionObject,
    CheckPoint,
    FixHoop,
    Pile
}

// count = n parameter
// position = o parameter
// offset = p parameter
[TightPackable(GenerateType.VersionTolerant), PluginVisible]
public partial record StageWall(
    [property: TightPackOrder(0), PluginVisible, AffectsGameplay]
    WallDirection Direction,
    [property: TightPackOrder(1), PluginVisible, AffectsGameplay]
    int Count,
    [property: TightPackOrder(2), PluginVisible, AffectsGameplay]
    int Position,
    [property: TightPackOrder(3), PluginVisible, AffectsGameplay]
    int Offset
);

[PluginVisible]
public enum WallDirection : byte
{
    Right,
    Left,
    Top,
    Bottom
}

[TightPackable(GenerateType.VersionTolerant), PluginVisible]
public readonly partial record struct HierarchyGroup(
    [property: TightPackOrder(0), PluginVisible]
    string Name,
    [property: TightPackOrder(1), PluginVisible]
    UnlimitedArray<PiecePlacement> Pieces,
    // Old group format: #editor_group(Name,x:z,...)
    [property: TightPackOrder(2), PluginVisible]
    UnlimitedArray<string> CoordinateKeys
);

// colors have to be processed in order, so we provide a list of instructions in order
[TightPackable]
[TightPackUnion(0, typeof(SnapInstruction))]
[TightPackUnion(1, typeof(SkyInstruction))]
[TightPackUnion(2, typeof(FogInstruction))]
[TightPackUnion(3, typeof(CloudsInstruction))]
[TightPackUnion(4, typeof(GroundInstruction))]
[TightPackUnion(5, typeof(TextureInstruction))]
[TightPackUnion(6, typeof(PolysInstruction))]
[PluginVisible]
public abstract partial record EnvironmentInstruction;

[TightPackable(GenerateType.VersionTolerant), PluginVisible]
[method: TightPackConstructor]
public partial record SnapInstruction(
    [property: TightPackOrder(0), PluginVisible]
    Color3 Color
) : EnvironmentInstruction;

[TightPackable(GenerateType.VersionTolerant), PluginVisible]
[method: TightPackConstructor]
public partial record SkyInstruction(
    [property: TightPackOrder(0), PluginVisible]
    Color3 Color
) : EnvironmentInstruction;

[TightPackable(GenerateType.VersionTolerant), PluginVisible]
[method: TightPackConstructor]
public partial record FogInstruction(
    [property: TightPackOrder(0), PluginVisible]
    Color3 Color
) : EnvironmentInstruction;

[TightPackable(GenerateType.VersionTolerant), PluginVisible]
[method: TightPackConstructor]
public partial record CloudsInstruction(
    [property: TightPackOrder(0), PluginVisible]
    IReadOnlyList<int> Clouds
) : EnvironmentInstruction;

[TightPackable(GenerateType.VersionTolerant), PluginVisible]
[method: TightPackConstructor]
public partial record GroundInstruction(
    [property: TightPackOrder(0), PluginVisible]
    Color3 Color
) : EnvironmentInstruction;

[TightPackable(GenerateType.VersionTolerant), PluginVisible]
[method: TightPackConstructor]
public partial record TextureInstruction(
    [property: TightPackOrder(0), PluginVisible]
    IReadOnlyList<int> Texture
) : EnvironmentInstruction;

[TightPackable(GenerateType.VersionTolerant), PluginVisible]
[method: TightPackConstructor]
public partial record PolysInstruction(
    [property: TightPackOrder(0), PluginVisible]
    Color3 Color
) : EnvironmentInstruction;

[TightPackable(GenerateType.CircularReference), PluginVisible]
public partial class StageLoader
{
    [TightPackOrder(0), PluginVisible, NoGameplayEffect]
    public string Path;

    [TightPackOrder(1), PluginVisible, AffectsGameplay]
    public ushort nlaps = 3;

    // soundtrack(folder,fileName)
    [TightPackOrder(2), PluginVisible, NoGameplayEffect]
    public string musicPath = "";

    // soundtrackremaster(folder,fileName)
    [TightPackOrder(3), PluginVisible, NoGameplayEffect]
    public string remasteredMusicPath = "";

    // soundtrackfreqmul(mul)
    [TightPackOrder(4), PluginVisible, NoGameplayEffect]
    public double musicFreqMul = 1.0d;

    [TightPackOrder(5), PluginVisible, NoGameplayEffect]
    public double musicTempoMul = 1.0d;

    [TightPackOrder(6), PluginVisible, NoGameplayEffect]
    public string Name = "hogan rewish";

    [TightPackOrder(7), PluginVisible, NoGameplayEffect]
    public int indexOffset = 10;

    // left
    [TightPackOrder(8), PluginVisible, AffectsGameplay]
    public int Sx;

    // top
    [TightPackOrder(9), PluginVisible, AffectsGameplay]
    public int Sz;

    // width
    [TightPackOrder(10), PluginVisible, AffectsGameplay]
    public int Ncx;

    // height
    [TightPackOrder(11), PluginVisible, AffectsGameplay]
    public int Ncz;

    [TightPackOrder(21), PluginVisible, NoGameplayEffect]
    public float? CloudCoverage;

    [TightPackOrder(22), PluginVisible, NoGameplayEffect]
    public int? FogDensity;

    [TightPackOrder(23), PluginVisible, NoGameplayEffect]
    public int? FadeFrom;

    [TightPackOrder(24), PluginVisible, NoGameplayEffect]
    public bool LightsOn;

    [TightPackOrder(25), PluginVisible, NoGameplayEffect]
    public bool DrawMountains = true;

    [TightPackOrder(26), PluginVisible, NoGameplayEffect]
    public int? MountainSeed;

    [TightPackOrder(27), PluginVisible, NoGameplayEffect]
    public float? MountainCoverage;

    [TightPackOrder(28), PluginVisible, NoGameplayEffect]
    public Vector3? LightDirection;

    [TightPackOrder(29), PluginVisible, AffectsGameplay]
    public UnlimitedArray<PiecePlacement> pieces = new();

    [TightPackOrder(30), PluginVisible, AffectsGameplay]
    public UnlimitedArray<Rad3dBoxDef> walls = new();

    [TightPackIgnore] public Rad3d? BorderModel;

    [TightPackOrder(31), PluginVisible, AffectsGameplay]
    public int maxr;

    [TightPackOrder(32), PluginVisible, AffectsGameplay]
    public int maxl = 100;

    [TightPackOrder(33), PluginVisible, AffectsGameplay]
    public int maxt;

    [TightPackOrder(34), PluginVisible, AffectsGameplay]
    public int maxb = 100;

    [TightPackOrder(35), PluginVisible, NoGameplayEffect]
    public UnlimitedArray<EnvironmentInstruction> EnvironmentInstructions = new();

    [TightPackOrder(36), PluginVisible, NoGameplayEffect]
    public bool DrawPolys = true;

    [TightPackOrder(37), PluginVisible, NoGameplayEffect]
    public bool DrawClouds = true;

    // aerial()
    [TightPackOrder(38), PluginVisible, AffectsGameplay]
    public bool Aerial;

    [TightPackOrder(40), PluginVisible, AffectsGameplay]
    public UnlimitedArray<StageWall> wallDefs = [];

    [TightPackIgnore, PluginVisible] public UnlimitedArray<HierarchyGroup> groups = [];
    [TightPackIgnore, PluginVisible] public HierarchyGroup ungrouped = new("Ungrouped", [], []);
    [TightPackIgnore, PluginVisible] public HierarchyGroup currentGroup;
    [TightPackIgnore, PluginVisible] public int UngroupedOrderIndex = -1;

    [TightPackOrder(41), PluginVisible, NoGameplayEffect]
    public UnlimitedArray<string> unknownParameters = [];

    [TightPackOrder(42), PluginVisible, NoGameplayEffect]
    public bool DrawStars;

    [TightPackOrder(71), PluginVisible, NoGameplayEffect]
    public bool SpeedColors;

    /// <summary>The <c>soundtrackloop</c> directive. It applies to the original soundtrack only.</summary>
    [TightPackOrder(72), PluginVisible, NoGameplayEffect]
    public MusicLoop? musicLoop;

    /// <summary>Start-position/angle overrides (<c>xstart</c>/<c>ystart</c>/<c>xzstart</c>/…).</summary>
    [TightPackOrder(43), PluginVisible, AffectsGameplay]
    public UnlimitedArray<StageStart> Starts = [];

    /// <summary>The <c>pulsegrnd</c> directive, or null when the ground is static.</summary>
    [TightPackOrder(44), PluginVisible, NoGameplayEffect]
    public GroundPulse? Pulse;

    /// <summary>The <c>flameColor1/2/3</c> palette and snap divisors, or null for the stock fire.</summary>
    [TightPackOrder(45), PluginVisible, NoGameplayEffect]
    public FlamePalette? FlameColors;

    /// <summary>Centres a converging-wall race may close towards (<c>set</c> option parts).</summary>
    [TightPackOrder(46), PluginVisible, AffectsGameplay]
    public UnlimitedArray<f64Vector3> WallCentres = [];

    /// <summary>
    /// The <c>desc()</c> briefing lines, at most <see cref="MaxDescriptionLines"/> as in phy.
    /// A line the stage did not set is empty rather than absent.
    /// </summary>
    [TightPackOrder(47), PluginVisible, NoGameplayEffect]
    public UnlimitedArray<string> Description = [];

    [TightPackOrder(48), PluginVisible, NoGameplayEffect]
    public bool RainEnabled;

    [TightPackOrder(49), PluginVisible, NoGameplayEffect]
    public Color3? SnowColor;

    [TightPackOrder(50), PluginVisible, NoGameplayEffect]
    public Color3? RainColor;

    /// <summary>Burning hazard cylinders (<c>deathzone</c> directives).</summary>
    [TightPackOrder(51), PluginVisible, AffectsGameplay]
    public UnlimitedArray<DeathZone> DeathZones = [];

    public static readonly Color3 DefaultRainColor = new(178, 204, 232);
    public static readonly Color3 DefaultSnowColor = new(255, 255, 255);

    // amodel/amodel2 models, resolved while loading only; pieces hold the Rad3d directly.
    [TightPackIgnore] private readonly Dictionary<string, Rad3d> _embeddedModels = new(StringComparer.OrdinalIgnoreCase);
    [TightPackIgnore] private readonly Func<string, int, Rad3d?>? _resolveModel;

    /// <summary>
    /// The wall-piece count from a <c>maxr/l/t/b</c> line, clamped. The value comes from a
    /// user-editable file and drives a loop that allocates one piece per iteration.
    /// </summary>
    private const int MaxWallCount = 10_000;

    /// <summary>phy's <c>xt.desc</c> holds five briefing lines; anything past that was dropped.</summary>
    [PluginVisible] public const int MaxDescriptionLines = 5;

    [TightPackIgnore] public bool SwapYAndRotation { get; private set; }
    [TightPackIgnore] public bool ReverseCheckpointY { get; private set; }

    /// <summary>Per-stage physics overrides (phy-addons stage properties).</summary>
    [TightPackOrder(39), PluginVisible, AffectsGameplay]
    public StagePhysics Physics { get; set; } = new();

    // Fields are stored by position, not number: a new one must take the highest order.
    [TightPackOrder(69), PluginVisible, NoGameplayEffect]
    public NavCacheData? NavigationCache { get; set; }

    [TightPackOrder(70), NoGameplayEffect] public IReadOnlyDictionary<string, byte[]>? EmbeddedMusic { get; set; }

    /// <summary>Where computer drivers may wait (<c>campspot</c>). Time trials have none, so no board depends on it.</summary>
    [TightPackOrder(66), PluginVisible, NoGameplayEffect]
    public UnlimitedArray<CampSpot> CampSpots = [];

    [TightPackOrder(52), AffectsGameplay] public bool FlatIsland;

    [TightPackOrder(57), AffectsGameplay] public bool Beach;
    [TightPackOrder(58), AffectsGameplay] public int BeachExtension;
    [TightPackOrder(59), AffectsGameplay] public int BeachAngle;
    [TightPackOrder(60), NoGameplayEffect] public Color3? SandColor;
    [TightPackOrder(61), AffectsGameplay] public bool OceanOnly;
    [TightPackOrder(62), AffectsGameplay] public int[]? Islands;
    public static readonly Color3 DefaultSandColor = new(226, 198, 139);

    [TightPackOrder(53), AffectsGameplay] public int? SeaLevel;

    /// <summary>Seconds a car may stay fully submerged before it drowns (<c>watergrace</c>).</summary>
    [TightPackOrder(64), PluginVisible, AffectsGameplay]
    public float? WaterGraceSeconds;

    /// <summary>Ocean clearness, 0 opaque to 1 fully transparent (<c>watertransparency</c>).</summary>
    [TightPackOrder(65), PluginVisible, NoGameplayEffect]
    public float? WaterTransparency;

    /// <summary>Ocean floor depth below the water surface (<c>seabed</c>).</summary>
    [TightPackOrder(68), PluginVisible, AffectsGameplay]
    public int? SeabedDepth;

    /// <summary>Depth below the water surface where cars start drowning (<c>drowndepth</c>).</summary>
    [TightPackOrder(67), PluginVisible, AffectsGameplay]
    public int? DrownDepth;

    [TightPackOrder(55), NoGameplayEffect] public Color3? ShallowWater;
    [TightPackOrder(56), NoGameplayEffect] public Color3? DeepWater;
    public const float DefaultWaterGraceSeconds = 10f;
    public const float DefaultWaterTransparency = 0.55f;
    public const int DefaultSeabedDepth = 1000;
    public static readonly Color3 DefaultShallowWater = new(87, 191, 194);
    public static readonly Color3 DefaultDeepWater = new(31, 74, 130);
    [TightPackIgnore] public StageTerrain Terrain { get; private set; } = new();
    [TightPackIgnore] public StageTerrain SandMap { get; private set; } = new();

    [TightPackOrder(63), NoGameplayEffect]
    public int[]? SandMapData
    {
        get => SandMap.Count == 0 ? null : SandMap.Pack();
        set => SandMap = StageTerrain.Unpack(value);
    }

    public bool BrushTerrain(TerrainBrush brush, float x, float z, int radius, int strength, int target)
    {
        if (brush is TerrainBrush.Sand or TerrainBrush.Ground or TerrainBrush.Reset)
            return SandMap.Sculpt(brush, x, z, radius, Math.Min(200, strength * 2), 0);

        return Terrain.Sculpt(brush, x, z, radius, strength, target, FlatIsland && Beach ? TerrainSurfaceY : null);
    }

    [TightPackOrder(54), AffectsGameplay]
    public int[]? TerrainData
    {
        get => Terrain.Count == 0 ? null : Terrain.Pack();
        set => Terrain = StageTerrain.Unpack(value);
    }

    private System.Numerics.Vector4? _automaticBounds;
    [TightPackIgnore] public int? WaterY => SeaLevel.HasValue || FlatIsland || OceanOnly ? 250 - (SeaLevel ?? -350) : null;
    [TightPackIgnore] public int IslandCount => FlatIsland ? (Islands?.Length ?? 0) / 4 : 0;

    /// <summary>Absolute seabed height for a water surface level, honoring <see cref="SeabedDepth"/>.</summary>
    public int SeabedFloorYFor(int sea) =>
        SeabedDepth is { } depth ? sea + depth : (Beach ? StageBeach.FloorY(sea) : sea + 2000);

    [TightPackIgnore] public int? SeabedFloorY => WaterY is { } sea ? SeabedFloorYFor(sea) : null;

    [TightPackIgnore] public int EffectiveSeabedDepth => SeabedFloorY is { } floor && WaterY is { } sea
        ? floor - sea
        : DefaultSeabedDepth;

    public int DrowningYFor(int sea) => sea + (DrownDepth ?? 0);

    [TightPackIgnore] public int? DrowningY => WaterY is { } sea ? DrowningYFor(sea) : null;

    public System.Numerics.Vector4 IslandAt(int index)
    {
        int i = index * 4;

        return new(Islands![i], Islands[i + 1], Islands[i + 2], Islands[i + 3]);
    }

    private bool ValidIsland(int left, int bottom, int right, int top, int skip = -1)
    {
        if (left >= right
            || bottom >= top
            || left < -900000
            || bottom < -900000
            || right > 900000
            || top > 900000)
            return false;

        for (int i = 0; i < (Islands?.Length ?? 0); i += 4)
            if (i / 4 != skip && left < Islands![i + 2] && right > Islands[i] && bottom < Islands[i + 3] && top > Islands[i + 1])
                return false;

        return true;
    }

    public bool ResizeIsland(int index, int left, int bottom, int right, int top)
    {
        if (!FlatIsland
            || index < 0
            || index >= Math.Max(1, IslandCount)
            || !ValidIsland(left, bottom, right, top, index))
            return false;
        int[] resized = IslandCount == 0 ? new int[4] : (int[])Islands!.Clone();
        int offset = index * 4;
        resized[offset] = left;
        resized[offset + 1] = bottom;
        resized[offset + 2] = right;
        resized[offset + 3] = top;
        Islands = resized;

        return true;
    }

    public bool AddIsland(int left, int bottom, int right, int top)
    {
        if (Islands?.Length >= 128 || !ValidIsland(left, bottom, right, top))
            return false;
        Islands = [.. Islands ?? [], left, bottom, right, top];
        FlatIsland = true;
        OceanOnly = false;

        return true;
    }

    public fix64 OffshoreY(fix64 x, fix64 z, out f64Vector3 normal)
    {
        normal = new(0, -1, 0);
        int sea = WaterY ?? 600;

        if (!Beach || OceanOnly)
            return SeabedFloorYFor(sea);
        fix64? floor = null;
        var floorY = (fix64)SeabedFloorYFor(sea);

        for (int i = 0; i < Math.Max(1, IslandCount); i++)
        {
            var bounds = IslandCount == 0 ? LandBounds() : IslandAt(i);
            var shore = new StageBeach(Terrain, bounds, sea, BeachExtension, BeachAngle);

            if (!shore.Contains(x, z))
                continue;
            var y = shore.SurfaceY(x, z, out var n, floorY);

            if (floor.HasValue && y >= floor.Value)
                continue;
            normal = n;
            floor = y;
        }

        return floor ?? floorY;
    }

    public StageLoader CloneForTerrainBuild()
    {
        var clone = (StageLoader)MemberwiseClone();
        clone.Terrain = Terrain.Clone();
        clone.SandMap = SandMap.Clone();
        clone.Islands = (int[]?)Islands?.Clone();

        return clone;
    }

    private float OffshoreY(float x, float z)
    {
        int sea = WaterY ?? 600;

        if (!Beach || OceanOnly)
            return SeabedFloorYFor(sea);
        float? floor = null;
        var floorY = SeabedFloorYFor(sea);

        for (int i = 0; i < Math.Max(1, IslandCount); i++)
        {
            var bounds = IslandCount == 0 ? LandBounds() : IslandAt(i);
            var shore = new StageBeach(Terrain, bounds, sea, BeachExtension, BeachAngle);

            if (!shore.ContainsFloat(x, z))
                continue;
            var y = shore.SurfaceYFloat(x, z, floorY);

            if (floor.HasValue && y >= floor.Value)
                continue;
            floor = y;
        }

        return floor ?? floorY;
    }

    public float TerrainSurfaceY(float x, float z)
    {
        if (OutsideIslandFloat(x, z))
            return OffshoreY(x, z);

        return Terrain.SurfaceY(x, z);
    }

    public fix64 TerrainSurfaceY(fix64 x, fix64 z, out f64Vector3 normal)
    {
        if (OutsideIsland(x, z))
            return OffshoreY(x, z, out normal);

        return Terrain.SurfaceY(x, z, out normal);
    }

    private bool OutsideIslandFloat(float x, float z)
    {
        if (OceanOnly)
            return true;

        if (IslandCount > 0)
        {
            for (int i = 0; i < IslandCount * 4; i += 4)
                if (x >= Islands![i] && z >= Islands[i + 1] && x <= Islands[i + 2] && z <= Islands[i + 3])
                    return false;

            return true;
        }

        if (!FlatIsland)
            return false;
        if (maxl < maxr && maxb < maxt)
            return x < maxl || x > maxr || z < maxb || z > maxt;
        var bounds = LandBounds();

        return x < bounds.X || x > bounds.Z || z < bounds.Y || z > bounds.W;
    }

    public bool OutsideIsland(fix64 x, fix64 z)
    {
        if (OceanOnly)
            return true;

        if (IslandCount > 0)
        {
            for (int i = 0; i < IslandCount * 4; i += 4)
                if (x >= Islands![i] && z >= Islands[i + 1] && x <= Islands[i + 2] && z <= Islands[i + 3])
                    return false;

            return true;
        }

        if (!FlatIsland)
            return false;
        if (maxl < maxr && maxb < maxt)
            return x < maxl || x > maxr || z < maxb || z > maxt;
        var bounds = LandBounds();

        return x < (fix64)bounds.X || x > (fix64)bounds.Z || z < (fix64)bounds.Y || z > (fix64)bounds.W;
    }

    public void WriteTerrain(TextWriter writer)
    {
        if (OceanOnly)
            writer.WriteLine("scenery(ocean)");
        else if (FlatIsland)
            writer.WriteLine(
                !Beach ? "scenery(island)" : BeachAngle > 0
                    ? $"scenery(island,beach,{BeachExtension},{BeachAngle})" : BeachExtension == 0
                        ? "scenery(island,beach)" : $"scenery(island,beach,{BeachExtension})"
            );
        for (int i = 0; i < IslandCount * 4; i += 4)
            writer.WriteLine($"island({Islands![i]},{Islands[i+1]},{Islands[i+2]},{Islands[i+3]})");
        if (SeaLevel.HasValue)
            writer.WriteLine($"sealevel({SeaLevel.Value})");
        if (WaterGraceSeconds is { } waterGrace)
            writer.WriteLine($"watergrace({waterGrace.ToString("R", CultureInfo.InvariantCulture)})");
        if (WaterTransparency is { } waterTransparency)
            writer.WriteLine($"watertransparency({waterTransparency.ToString("R", CultureInfo.InvariantCulture)})");
        if (SeabedDepth is { } seabedDepth)
            writer.WriteLine($"seabed({seabedDepth})");
        if (DrownDepth is { } drownDepth)
            writer.WriteLine($"drowndepth({drownDepth})");
        if (SandColor is { } sand)
            writer.WriteLine($"sandcolor({sand.R},{sand.G},{sand.B})");
        if (ShallowWater is { } shallow)
            writer.WriteLine($"shallowwater({shallow.R},{shallow.G},{shallow.B})");
        if (DeepWater is { } deep)
            writer.WriteLine($"deepwater({deep.R},{deep.G},{deep.B})");
        Terrain.Write(writer);
        SandMap.Write(writer, "sandmap");
    }

    public (int Sx, int Ncx, int Sz, int Ncz) PolysBounds() =>
        PolysBounds(maxl, maxr, maxb, maxt, pieces);

    public (int Sx, int Ncx, int Sz, int Ncz) PolysBounds(
        int left,
        int right,
        int bottom,
        int top,
        IEnumerable<PiecePlacement> placements
    )
    {
        if (FlatIsland)
        {
            var land = LandBounds(left, right, bottom, top, placements);

            return ((int)land.X, (int)(land.Z - land.X), (int)land.Y, (int)(land.W - land.Y));
        }

        bool hasX = left < right, hasZ = bottom < top;

        foreach (var piece in placements)
        {
            if (piece.IsWall)
                continue;
            double radius = piece.Object.MaxRadius * (double)piece.Scale;
            double x = (double)piece.Position.X, z = (double)piece.Position.Z;
            int lowX = (int)Math.Floor(Math.Clamp(x - radius, -1000000, 1000000));
            int highX = (int)Math.Ceiling(Math.Clamp(x + radius, -1000000, 1000000));
            int lowZ = (int)Math.Floor(Math.Clamp(z - radius, -1000000, 1000000));
            int highZ = (int)Math.Ceiling(Math.Clamp(z + radius, -1000000, 1000000));
            left = hasX ? Math.Min(left, lowX) : lowX;
            right = hasX ? Math.Max(right, highX) : highX;
            bottom = hasZ ? Math.Min(bottom, lowZ) : lowZ;
            top = hasZ ? Math.Max(top, highZ) : highZ;
            hasX = hasZ = true;
        }

        return (left, right - left, bottom, top - bottom);
    }

    public System.Numerics.Vector4 LandBounds() => LandBounds(maxl, maxr, maxb, maxt);

    public System.Numerics.Vector4 LandBounds(
        int left,
        int right,
        int bottom,
        int top,
        IEnumerable<PiecePlacement>? placements = null
    )
    {
        if (!FlatIsland)
            return default;

        if (IslandCount > 0)
        {
            var union = IslandAt(0);

            for (int i = 1; i < IslandCount; i++)
            {
                var b = IslandAt(i);
                union = new(Math.Min(union.X, b.X), Math.Min(union.Y, b.Y), Math.Max(union.Z, b.Z), Math.Max(union.W, b.W));
            }

            return union;
        }

        if (left < right && bottom < top)
            return new(left, bottom, right, top);

        if (_automaticBounds is not { } extents || placements != null)
        {
            extents = new(-10000, -10000, 10000, 10000);

            foreach (var piece in placements ?? pieces)
            {
                var x = (int)piece.Position.X;
                var z = (int)piece.Position.Z;
                extents.X = Math.Min(extents.X, x - 4000);
                extents.Y = Math.Min(extents.Y, z - 4000);
                extents.Z = Math.Max(extents.Z, x + 4000);
                extents.W = Math.Max(extents.W, z + 4000);
            }

            if (placements == null)
                _automaticBounds = extents;
        }

        return new(
            left < right ? left : extents.X,
            bottom < top ? bottom : extents.Y,
            left < right ? right : extents.Z,
            bottom < top ? top : extents.W
        );
    }

    public StageLoader(string stageName)
    : this(stageName, stageName, null)
    {
    }

    /// <summary>
    /// Parses explicit stage lines instead of reading them from the VFS. Used by the archive's
    /// validator, which must simulate against the stage it was told to, not one the replay carries.
    /// </summary>
    public static StageLoader FromLines(string stageName, IEnumerable<string> stageLines)
        => new(stageName, stageName, stageLines);

    public static StageLoader FromLines(string stageName, IEnumerable<string> stageLines, Func<string, int, Rad3d?> resolveModel)
        => new(stageName, stageName, stageLines, resolveModel);

    public StageLoader WithoutRemasteredMusic()
    {
        var copy = (StageLoader)MemberwiseClone();
        copy.remasteredMusicPath = "";

        return copy;
    }

    internal StageLoader CopyForPackaging() => (StageLoader)MemberwiseClone();

    /// <summary>
    /// The <c>archive/&lt;sha256&gt;</c> models a stage's placement lines refer to. A piece is
    /// resolved while the stage is parsed, so these have to be prepared before its loader is
    /// constructed.
    /// </summary>
    public static IReadOnlyList<string> ReferencedArchiveModels(IEnumerable<string> stageLines)
    {
        var references = new List<string>();
        var length = RadpackReader.ArchivePrefix.Length + 64;

        foreach (var rawLine in stageLines)
        {
            // Only a placement names a model. Anything else (a briefing or a comment) must not be
            // able to make the client download an asset it does not use.
            var line = rawLine.AsSpan().TrimStart();
            if (line.StartsWith("ds:"))
                line = line[3..];
            if (line.StartsWith("?"))
                line = line[1..];

            if (!line.StartsWith("set(")
                && !line.StartsWith("fset(")
                && !line.StartsWith("chk(")
                && !line.StartsWith("fchk(")
                && !line.StartsWith("fix(")
                && !line.StartsWith("wallmodel(")
                && !line.StartsWith("model("))
                continue;

            var rest = line;

            while (true)
            {
                var index = rest.IndexOf(RadpackReader.ArchivePrefix, StringComparison.OrdinalIgnoreCase);

                if (index < 0)
                    break;

                rest = rest[index..];

                if (rest.Length >= length && RadpackReader.IsArchiveId(rest[..length].ToString()))
                {
                    var reference = rest[..length].ToString().ToLowerInvariant();
                    references.Add(reference);
                }

                rest = rest[RadpackReader.ArchivePrefix.Length..];
            }
        }

        return references;
    }

    private StageLoader(
        string stageName,
        string path,
        IEnumerable<string>? providedLines,
        Func<string, int, Rad3d?>? resolveModel = null
    )
    {
        currentGroup = ungrouped;
        _resolveModel = resolveModel;

        Path = path;

        // Read-only legacy fallback: a tracks .radq the user put in data/legacy/tracks, then the
        // original track host.
        var stageLines = providedLines
                         ?? (VFS.FileExists($"data/stages/{stageName}.txt")
                             ? VFS.ReadAllLines($"data/stages/{stageName}.txt")
                             : (LegacyAssets.LegacyAssetImporter.TryReadLocal("tracks", stageName)
                                ?? LegacyAssets.LegacyAssetImporter.TryFetch("tracks", stageName)) is { } legacy
                                    ? legacy.Split('\n').Select(l => l.TrimEnd('\r'))
                                 : []);

        var line = "";
        int lineNumber = 0;
        string? embeddedLabel = null;
        var embeddedLines = 0;
        var embeddedData = new StringBuilder();

        // Running ground colours, so a pile is tinted by the directives above it (phy reads the
        // medium's live values when it builds the cluster).
        var pileGround = new Color3(100, 200, 100);
        var pilePolys = new Color3(120, 180, 120);

        try
        {
            foreach (var aline in stageLines)
            {
                line = aline.Trim();

                // ds:/? prefixes mark lines a phy-addons stage editor added; load them as usual.
                if (line.StartsWith("ds:"))
                    line = line[3..];
                if (line.StartsWith('?'))
                    line = line[1..];

                lineNumber++;

                // amodel2 payload: the model data continues on `//- ` lines.

                if (embeddedLabel != null)
                {
                    if (line.StartsWith("//- "))
                    {
                        embeddedData.Append(line[4..]);

                        if (--embeddedLines > 0)
                            continue;

                        RegisterEmbeddedModel(embeddedLabel, embeddedData.ToString());
                        embeddedLabel = null;
                        embeddedData.Clear();

                        continue;
                    }

                    embeddedLabel = null;
                }

                if (line.StartsWith("#editor_group"))
                {
                    HierarchyGroup group;

                    if (!line.Contains(','))
                    {
                        group = new HierarchyGroup(Utility.GetString("#editor_group", line, 0), [], []);
                    }
                    else
                    {
                        // Old format
                        var gparts = line["#editor_group(".Length..^1].Split(',');
                        group = new HierarchyGroup(gparts[0], [], []);

                        if (gparts.Length >= 1)
                        {
                            var keys = gparts.Skip(1).Select(s => s.Trim());
                            group = group with { CoordinateKeys = [.. keys] };
                        }
                    }

                    groups.Add(group);
                    currentGroup = group;
                }

                else if (line.StartsWith("#editor_ungrouped_order"))
                {
                    UngroupedOrderIndex = Utility.GetInt("#editor_ungrouped_order", line, 0);
                }

                else if (line.StartsWith("#editor_ungrouped"))
                {
                    // Ends the current #editor_group block: the pieces after it are ungrouped.
                    currentGroup = ungrouped;
                }

                else if (line.StartsWith("snap"))
                {
                    EnvironmentInstructions.Add(
                        new SnapInstruction(
                            new Color3(
                                (short)Utility.GetInt("snap", line, 0),
                                (short)Utility.GetInt("snap", line, 1),
                                (short)Utility.GetInt("snap", line, 2)
                            )
                        )
                    );
                }

                else if (line.StartsWith("sky"))
                {
                    EnvironmentInstructions.Add(
                        new SkyInstruction(
                            new Color3(
                                (short)Utility.GetInt("sky", line, 0),
                                (short)Utility.GetInt("sky", line, 1),
                                (short)Utility.GetInt("sky", line, 2)
                            )
                        )
                    );
                }

                else if (line.StartsWith("ground"))
                {
                    pileGround = new Color3(
                        (short)Utility.GetInt("ground", line, 0),
                        (short)Utility.GetInt("ground", line, 1),
                        (short)Utility.GetInt("ground", line, 2)
                    );
                    EnvironmentInstructions.Add(new GroundInstruction(pileGround));
                }

                else if (line.StartsWith("polys"))
                {
                    if (line.Contains("false", StringComparison.OrdinalIgnoreCase))
                    {
                        DrawPolys = false;
                    }
                    else
                    {
                        pilePolys = new Color3(
                            (short)Utility.GetInt("polys", line, 0),
                            (short)Utility.GetInt("polys", line, 1),
                            (short)Utility.GetInt("polys", line, 2)
                        );
                        EnvironmentInstructions.Add(new PolysInstruction(pilePolys));
                    }
                }

                else if (line.StartsWith("fog"))
                {
                    EnvironmentInstructions.Add(
                        new FogInstruction(
                            new Color3(
                                (short)Utility.GetInt("fog", line, 0),
                                (short)Utility.GetInt("fog", line, 1),
                                (short)Utility.GetInt("fog", line, 2)
                            )
                        )
                    );
                }

                else if (line.StartsWith("texture"))
                {
                    var texture = new[]
                    {
                        Utility.GetInt("texture", line, 0),
                        Utility.GetInt("texture", line, 1),
                        Utility.GetInt("texture", line, 2),
                        Utility.GetInt("texture", line, 3)
                    };
                    EnvironmentInstructions.Add(new TextureInstruction(texture));

                    // phy blends the texture into the polygon colour; piles read the result.
                    var weight = Math.Clamp(texture[3], 20, 60);
                    pilePolys = new Color3(
                        (short)((pileGround.R * weight + texture[0]) / (1 + weight)),
                        (short)((pileGround.G * weight + texture[1]) / (1 + weight)),
                        (short)((pileGround.B * weight + texture[2]) / (1 + weight))
                    );
                }

                else if (line.StartsWith("clouds"))
                {
                    if (line.Contains("false", StringComparison.OrdinalIgnoreCase))
                    {
                        DrawClouds = false;
                    }
                    else
                    {
                        // Support both single seed value and full cloud parameters
                        var cloudParams = line.Split(')', 2)[0].Split(',');

                        if (cloudParams.Length == 1) // clouds(seed) format
                        {
                            CloudCoverage = Utility.GetInt("clouds", line, 0);
                        }
                        else // clouds(param1,param2,...) format
                        {
                            var clouds = new[]
                            {
                                Utility.GetInt("clouds", line, 0),
                                Utility.GetInt("clouds", line, 1),
                                Utility.GetInt("clouds", line, 2),
                                Utility.GetInt("clouds", line, 3),
                                cloudParams.Length > 4 ? Utility.GetInt("clouds", line, 4) : -1000
                            };
                            EnvironmentInstructions.Add(new CloudsInstruction(clouds));
                        }
                    }
                }

                else if (line.StartsWith("cloudcoverage"))
                {
                    CloudCoverage = Utility.GetFloat("cloudcoverage", line, 0);
                }

                else if (line.StartsWith("density"))
                {
                    FogDensity = (Utility.GetInt("density", line, 0) + 1) * 2 - 1;

                    if (FogDensity < 1)
                    {
                        FogDensity = 1;
                    }

                    if (FogDensity > 30)
                    {
                        FogDensity = 30;
                    }
                }

                else if (line.StartsWith("fadefrom"))
                {
                    FadeFrom = Utility.GetInt("fadefrom", line, 0);
                }

                else if (line.StartsWith("distfog"))
                {
                    FadeFrom = Utility.GetInt("distfog", line, 0);
                }

                else if (line.StartsWith("lightson"))
                {
                    LightsOn = true;
                }

                else if (line.StartsWith("speedcolors("))
                {
                    SpeedColors = !Utility.GetString("speedcolors", line, 0).Trim().Equals(
                        "false",
                        StringComparison.OrdinalIgnoreCase
                    );
                }

                else if (line.StartsWith("stars("))
                {
                    DrawStars = !line.Contains("false", StringComparison.OrdinalIgnoreCase);
                }

                else if (line.StartsWith("rain("))
                {
                    var first = Utility.GetString("rain", line, 0).Trim();
                    RainEnabled = !first.Equals("false", StringComparison.OrdinalIgnoreCase);
                    RainColor = RainEnabled && first.Length > 0 && !first.Equals("true", StringComparison.OrdinalIgnoreCase)
                        ? ParseWeatherColor("rain", line)
                        : null;
                }

                else if (line.StartsWith("snow("))
                {
                    var first = Utility.GetString("snow", line, 0).Trim();
                    SnowColor = first.Length == 0 ? DefaultSnowColor
                        : first.Equals("false", StringComparison.OrdinalIgnoreCase) ? null
                        : ParseWeatherColor("snow", line);
                }

                else if (line.StartsWith("mountains"))
                {
                    // Check for mountains(false) first

                    if (line.Contains("false", StringComparison.OrdinalIgnoreCase))
                    {
                        DrawMountains = false;
                    }
                    else
                    {
                        MountainSeed = Utility.GetInt("mountains", line, 0);
                    }
                }

                else if (line.StartsWith("mountaincoverage"))
                {
                    MountainCoverage = Utility.GetFloat("mountaincoverage", line, 0);
                }

                else if (line.StartsWith("lightdir"))
                {
                    LightDirection = new Vector3(
                        Utility.GetFloat("lightdir", line, 0),
                        Utility.GetFloat("lightdir", line, 1),
                        Utility.GetFloat("lightdir", line, 2)
                    );
                }

                else if (line.StartsWith("modeloffset"))
                {
                    indexOffset = Utility.GetInt("modeloffset", line, 0);
                }

                else if (line.StartsWith("swapRotY"))
                {
                    SwapYAndRotation = true;
                }

                else if (line.StartsWith("reverseChkY"))
                {
                    ReverseCheckpointY = true;
                }

                else if (line.StartsWith("set") || line.StartsWith("fset"))
                {
                    // `fset` is phy's float-compat form: the height is absolute and comes before the
                    // angle (y at 3, angle at 4), where `set` puts the angle first and offsets the y
                    // from the ground plane.
                    var setPrefix = line.StartsWith("fset") ? "fset" : "set";
                    var setModel = Utility.GetString(setPrefix, line, 0);

                    if (!TryGetPieceToPlace(setModel, ref line, out var set))
                        continue;

                    // phy marks a handful of part ids as candidates for the converging-wall centre.

                    if (int.TryParse(setModel, NumberStyles.Integer, CultureInfo.InvariantCulture, out var rawModel)
                        && IsWallCentre(rawModel))
                    {
                        WallCentres.Add(
                            new f64Vector3(
                                Utility.GetInt(setPrefix, line, 1),
                                0,
                                Utility.GetInt(setPrefix, line, 2)
                            )
                        );
                    }

                    var floatCompat = setPrefix == "fset";
                    var absoluteY = floatCompat || SwapYAndRotation;
                    var setheight = (double)World.Ground;

                    var hasCustomY = HasPlacementHeight(line);

                    if (hasCustomY)
                    {
                        if (absoluteY)
                        {
                            setheight = Utility.GetFloat(setPrefix, line, 3);
                        }
                        else
                        {
                            setheight = Utility.GetFloat(setPrefix, line, 4) * -1 + World.Ground;
                        }
                    }

                    var rotPlace = absoluteY ? 4 : 3;
                    var (pitch, roll, scale) = ReadPieceTransform(line);

                    var obj = new PiecePlacement(
                        PiecePlacementType.CollisionObject,
                        set,
                        f64Vector3.FromDouble(
                            Utility.GetInt(setPrefix, line, 1),
                            setheight,
                            Utility.GetInt(setPrefix, line, 2)
                        ),
                        new f64Euler(
                            f64AngleSingle.FromDegrees(Utility.GetInt(setPrefix, line, rotPlace)),
                            f64AngleSingle.FromDegrees((fix64)pitch),
                            f64AngleSingle.FromDegrees((fix64)roll)
                        )
                    ) { UniformScale = scale };

                    if (line.Contains(")p")) //AI tags
                    {
                        obj = obj with { NodeKind = AiNodeKind.Road };

                        if (line.Contains(")pt"))
                        {
                            obj = obj with { NodeKind = AiNodeKind.Turn };
                        }
                        else if (line.Contains(")pr"))
                        {
                            obj = obj with { NodeKind = AiNodeKind.Ramp };
                        }
                        else if (line.Contains(")po"))
                        {
                            obj = obj with { NodeKind = AiNodeKind.FixRoadStart };
                        }
                        else if (line.Contains(")ph"))
                        {
                            obj = obj with { NodeKind = AiNodeKind.Halfpipe };
                        }
                    }
                    else if (line.Contains(")nfmw_CheckPoint"))
                        obj = obj with { NodeKind = AiNodeKind.CheckPoint };
                    else if (line.Contains(")nfmw_Road"))
                        obj = obj with { NodeKind = AiNodeKind.Road };
                    else if (line.Contains(")nfmw_Turn"))
                        obj = obj with { NodeKind = AiNodeKind.Turn };
                    else if (line.Contains(")nfmw_Auto"))
                        obj = obj with { NodeKind = AiNodeKind.Auto };
                    else if (line.Contains(")nfmw_Ramp"))
                        obj = obj with { NodeKind = AiNodeKind.Ramp };
                    else if (line.Contains(")nfmw_Halfpipe"))
                        obj = obj with { NodeKind = AiNodeKind.Halfpipe };
                    else if (line.Contains(")nfmw_SequenceStart"))
                        obj = obj with { NodeKind = AiNodeKind.SequenceStart };
                    else if (line.Contains(")nfmw_SequenceEnd"))
                        obj = obj with { NodeKind = AiNodeKind.SequenceEnd };
                    else if (line.Contains(")nfmw_FixRoadStart"))
                        obj = obj with { NodeKind = AiNodeKind.FixRoadStart };
                    else if (line.Contains(")nfmw_FixRamp"))
                        obj = obj with { NodeKind = AiNodeKind.FixRamp };
                    else if (line.Contains(")nfmw_FixHoop"))
                        obj = obj with { NodeKind = AiNodeKind.FixHoop };
                    else if (line.Contains(")nfmw_FixRoadEnd"))
                        obj = obj with { NodeKind = AiNodeKind.FixRoadEnd };
                    else if (line.Contains(")nfmw_Avoid"))
                        obj = obj with { NodeKind = AiNodeKind.Avoid };
                    else if (line.Contains(")nfmw_Reset"))
                        obj = obj with { NodeKind = AiNodeKind.Reset };

                    obj = obj with
                    {
                        TextSource = ReadPlacementText(obj.Type, setModel, line, floatCompat) with
                        {
                            OriginalAiTag = obj.NodeKind
                        }
                    };
                    pieces.Add(obj);
                    // if (Medium.Loadnew)
                    // {
                    //     Medium.Loadnew = false;
                    // }

                    currentGroup.Pieces.Add(obj);
                }
                else if (line.StartsWith("chk") || line.StartsWith("fchk"))
                {
                    var chkPrefix = line.StartsWith("fchk") ? "fchk" : "chk";
                    var floatCompat = chkPrefix == "fchk";
                    var ymult = -1;
                    var isAirCheckpoint = false;

                    var chkModel = Utility.GetString(chkPrefix, line, 0);

                    if (!TryGetPieceToPlace(chkModel, ref line, out var mesh))
                        continue;

                    if (mesh.FileName == "nfmm/aircheckpoint")
                    {
                        ymult = 1; // default to inverted Y for stupid rollercoaster chks for compatibility reasons
                        isAirCheckpoint = true;
                    }

                    if (ReverseCheckpointY)
                    {
                        ymult = 1;
                    }

                    var chkheight = (double)World.Ground;

                    var rotPlace = floatCompat || SwapYAndRotation ? 4 : 3;

                    f64AngleSingle rotation = f64AngleSingle.FromDegrees(Utility.GetInt(chkPrefix, line, rotPlace));

                    // Check if optional Y coordinate is provided (5 parameters instead of 4)
                    var hasCustomY = HasPlacementHeight(line);

                    if (hasCustomY)
                    {
                        if (floatCompat)
                        {
                            // fchk: the height is absolute and precedes the angle.
                            chkheight = Utility.GetFloat(chkPrefix, line, 3);
                        }
                        else if (SwapYAndRotation)
                        {
                            chkheight = Utility.GetFloat(chkPrefix, line, 3) * ymult * -1;
                        }
                        else
                        {
                            chkheight = Utility.GetFloat(chkPrefix, line, 4) * ymult
                                        + (isAirCheckpoint ? 0 : World.Ground);
                        }
                    }

                    var obj = new PiecePlacement(
                        PiecePlacementType.CheckPoint,
                        mesh,
                        f64Vector3.FromDouble(
                            Utility.GetInt(chkPrefix, line, 1),
                            chkheight,
                            Utility.GetInt(chkPrefix, line, 2)
                        ),
                        new f64Euler(rotation, f64AngleSingle.ZeroAngle, f64AngleSingle.ZeroAngle),
                        AiNodeKind.CheckPoint
                    );
                    obj = obj with
                    {
                        TextSource = ReadPlacementText(obj.Type, chkModel, line, floatCompat),
                        TriggerBounds = ReadTriggerBounds(chkPrefix, line)
                    };
                    pieces.Add(obj);

                    // CheckPoints.X[CheckPoints.N] = Utility.GetInt("chk", astring, 1);
                    // CheckPoints.Z[CheckPoints.N] = Utility.GetInt("chk", astring, 2);
                    // CheckPoints.Y[CheckPoints.N] = chkheight;
                    // if (Utility.GetInt("chk", astring, 3) == 0)
                    // {
                    //     CheckPoints.Typ[CheckPoints.N] = 1;
                    // }
                    // else
                    // {
                    //     CheckPoints.Typ[CheckPoints.N] = 2;
                    // }
                    // CheckPoints.Pcs = CheckPoints.N;
                    // CheckPoints.N++;
                    //stage_parts[stagePartCount].Checkpoint = CheckPoints.Nsp + 1;
                    //CheckPoints.Nsp++;

                    currentGroup.Pieces.Add(obj);
                }
                else if (line.StartsWith("fix"))
                {
                    var fixModel = Utility.GetString("fix", line, 0);

                    if (!TryGetPieceToPlace(fixModel, ref line, out var mesh))
                        continue;

                    var fix = new PiecePlacement(
                        PiecePlacementType.FixHoop,
                        mesh,
                        new f64Vector3(
                            Utility.GetInt("fix", line, 1),
                            Utility.GetInt("fix", line, 3),
                            Utility.GetInt("fix", line, 2)
                        ),
                        new f64Euler(
                            f64AngleSingle.FromDegrees(Utility.GetInt("fix", line, 4)),
                            f64AngleSingle.ZeroAngle,
                            f64AngleSingle.ZeroAngle
                        ),
                        AiNodeKind.FixHoop
                    );

                    var comment = line.IndexOf("//", StringComparison.Ordinal);
                    var directive = comment < 0 ? line.AsSpan() : line.AsSpan(0, comment).TrimEnd();

                    if (directive.EndsWith(")s", StringComparison.Ordinal))
                    {
                        fix = fix with { IsSpecial = true };
                    }

                    fix = fix with
                    {
                        TextSource = ReadPlacementText(fix.Type, fixModel, line, false),
                        TriggerBounds = ReadTriggerBounds("fix", line)
                    };
                    pieces.Add(fix);

                    currentGroup.Pieces.Add(fix);
                }
                else if (line.StartsWith("pile"))
                {
                    var seed = Utility.GetInt("pile", line, 0);
                    var width = Utility.GetInt("pile", line, 1);
                    var height = Utility.GetInt("pile", line, 2);
                    var mesh = StagePileBuilder.Build(seed, width, height, pileGround, pilePolys);

                    var pile = new PiecePlacement(
                        PiecePlacementType.Pile,
                        mesh,
                        new f64Vector3(
                            Utility.GetInt("pile", line, 3),
                            World.Ground,
                            Utility.GetInt("pile", line, 4)
                        ),
                        f64Euler.Identity,
                        PileSeed: seed,
                        PileWidth: width,
                        PileHeight: height
                    );

                    pieces.Add(pile);
                    currentGroup.Pieces.Add(pile);
                }
                else if (line.StartsWith("nlaps"))
                {
                    var laps = Utility.GetInt("nlaps", line, 0);
                    nlaps = _resolveModel is null ? (ushort)laps : checked((ushort)laps);
                }
                else if (line.StartsWith("desc"))
                    ParseDescription(line);
                else if (line.StartsWith("xstart"))
                    ParseStart(line, StartAxis.X);
                else if (line.StartsWith("zstart"))
                    ParseStart(line, StartAxis.Z);
                else if (line.StartsWith("ystart"))
                    ParseStart(line, StartAxis.Y);
                else if (line.StartsWith("xzstart"))
                    ParseStart(line, StartAxis.Yaw);
                else if (line.StartsWith("xystart"))
                    ParseStart(line, StartAxis.Pitch);
                else if (line.StartsWith("zystart"))
                    ParseStart(line, StartAxis.Roll);
                // `angle` is the ds-addons spelling of the yaw tag.
                else if (line.StartsWith("angle"))
                    ParseStart(line, StartAxis.Yaw);
                else if (line.StartsWith("startheight"))
                {
                    // One height for every car; phy subtracts it from the stock 250.
                    Starts.Add(
                        new StageStart(StartAxis.Y, 0, [250f - Utility.GetFloat("startheight", line, 0)])
                    );
                }
                else if (line.StartsWith("pulsegrnd"))
                {
                    Pulse = new GroundPulse(
                        Utility.GetFloat("pulsegrnd", line, 0),
                        Utility.GetFloat("pulsegrnd", line, 1),
                        Utility.GetFloat("pulsegrnd", line, 2)
                    );
                }
                else if (line.StartsWith("flameColor1"))
                {
                    FlameColors = (FlameColors ?? FlamePalette.Default) with
                    {
                        Outer = ReadColor(line, "flameColor1")
                    };
                }
                else if (line.StartsWith("flameColor2"))
                {
                    FlameColors = (FlameColors ?? FlamePalette.Default) with
                    {
                        Inner = ReadColor(line, "flameColor2")
                    };
                }
                else if (line.StartsWith("flameColor3"))
                {
                    FlameColors = (FlameColors ?? FlamePalette.Default) with
                    {
                        Ember = ReadColor(line, "flameColor3")
                    };
                }
                else if (line.StartsWith("flameSnapDiv"))
                {
                    FlameColors = (FlameColors ?? FlamePalette.Default) with
                    {
                        SnapDivX = Utility.GetFloat("flameSnapDiv", line, 0),
                        SnapDivY = Utility.GetFloat("flameSnapDiv", line, 1),
                        SnapDivZ = Utility.GetFloat("flameSnapDiv", line, 2)
                    };
                }
                // phy-addons stage properties. `gravity`, `grip`, `dam` etc. are not stock
                // directives; they are read by phy-addons that scan for these prefixes. The
                // parenthesis is required: a bare prefix makes `dam` swallow `damagevents()` and
                // `lava` swallow `lavavents()`, which are other addons' scenery directives, and
                // the numeric parse then throws the whole stage away.
                else if (line.StartsWith("stats("))
                {
                    Physics = Physics with { RechargedStats = true };
                }
                else if (line.StartsWith("gravity("))
                {
                    Physics = Physics with { Gravity = Utility.GetFloat("gravity(", line, 0) };
                }
                else if (line.StartsWith("grip("))
                {
                    Physics = Physics with { Grip = Utility.GetFloat("grip(", line, 0) };
                }
                else if (line.StartsWith("powerloss("))
                {
                    Physics = Physics with { Powerloss = Utility.GetFloat("powerloss(", line, 0) };
                }
                else if (line.StartsWith("dam("))
                {
                    Physics = Physics with { Damage = Utility.GetFloat("dam(", line, 0) };
                }
                else if (line.StartsWith("lava("))
                {
                    Physics = Physics with { Lava = Utility.GetFloat("lava(", line, 0) };
                }
                else if (line.StartsWith(CampSpot.Directive))
                {
                    if (CampSpot.TryParse(line, out var campSpot))
                        CampSpots.Add(campSpot);
                }
                else if (line.StartsWith("deathzone("))
                {
                    var particlesArg = Utility.GetString("deathzone(", line, 8);
                    var particles = int.TryParse(
                        particlesArg,
                        NumberStyles.Integer,
                        CultureInfo.InvariantCulture,
                        out var parsedParticles
                    )
                        ? Math.Clamp(parsedParticles, 0, DeathZone.MaxFireParticles)
                        : DeathZone.DefaultFireParticles;

                    Color3? fireColor = null;

                    if (int.TryParse(
                        Utility.GetString("deathzone(", line, 9),
                        NumberStyles.Integer,
                        CultureInfo.InvariantCulture,
                        out var fireR
                    )
                        && int.TryParse(
                            Utility.GetString("deathzone(", line, 10),
                            NumberStyles.Integer,
                            CultureInfo.InvariantCulture,
                            out var fireG
                        )
                        && int.TryParse(
                            Utility.GetString("deathzone(", line, 11),
                            NumberStyles.Integer,
                            CultureInfo.InvariantCulture,
                            out var fireB
                        ))
                    {
                        fireColor = new Color3(
                            (short)Math.Clamp(fireR, 0, 255),
                            (short)Math.Clamp(fireG, 0, 255),
                            (short)Math.Clamp(fireB, 0, 255)
                        );
                    }

                    DeathZones.Add(
                        new DeathZone(
                            Utility.GetInt("deathzone(", line, 0),
                            Utility.GetInt("deathzone(", line, 1),
                            Utility.GetInt("deathzone(", line, 2),
                            Math.Max(Utility.GetInt("deathzone(", line, 3), 0),
                            Math.Max(Utility.GetInt("deathzone(", line, 4), 0),
                            Math.Max(Utility.GetInt("deathzone(", line, 5), 0),
                            Math.Max(Utility.GetInt("deathzone(", line, 6), 1),
                            Utility.GetInt("deathzone(", line, 7) != 0,
                            particles,
                            fireColor
                        )
                    );
                }
                else if (line.StartsWith("maxhit("))
                {
                    // The directive is a multiplier on the stock 300 impulse clamp.
                    Physics = Physics with { MaxHit = 300f * Utility.GetFloat("maxhit(", line, 0) };
                }
                else if (line.StartsWith("recoil("))
                {
                    Physics = Physics with { Recoil = Utility.GetFloat("recoil(", line, 0) };
                }
                else if (line.StartsWith("rage("))
                {
                    Physics = Physics with { Rage = Math.Max(Utility.GetFloat("rage(", line, 0), 1f) };
                }
                else if (line.StartsWith("noarrow(") || line.StartsWith("disableArrow("))
                {
                    Physics = Physics with { NoArrow = true };
                }
                else if (line.StartsWith("name("))
                {
                    Name = Utility.GetString("name(", line, 0).Replace('|', ',');
                }
                else if (line.StartsWith("terrain("))
                {
                    Terrain.ReadRow(line);
                }
                else if (line.StartsWith("sandmap("))
                    SandMap.ReadRow(line);
                else if (line.StartsWith("sandcolor("))
                    SandColor = ParseWeatherColor("sandcolor", line);
                else if (line.StartsWith("shallowwater("))
                    ShallowWater = ParseWeatherColor("shallowwater", line);
                else if (line.StartsWith("deepwater("))
                    DeepWater = ParseWeatherColor("deepwater", line);
                else if (line.StartsWith("sealevel("))
                {
                    SeaLevel = Math.Clamp(Utility.GetInt("sealevel", line, 0), -30000, 30000);
                }
                else if (line.StartsWith("watergrace("))
                {
                    float seconds = Utility.GetFloat("watergrace", line, 0);
                    if (float.IsFinite(seconds))
                        WaterGraceSeconds = Math.Clamp(seconds, 0f, 600f);
                }
                else if (line.StartsWith("watertransparency("))
                {
                    float transparency = Utility.GetFloat("watertransparency", line, 0);
                    if (float.IsFinite(transparency))
                        WaterTransparency = Math.Clamp(transparency, 0f, 1f);
                }
                else if (line.StartsWith("seabed("))
                {
                    SeabedDepth = Math.Clamp(Utility.GetInt("seabed", line, 0), 0, 100000);
                }
                else if (line.StartsWith("drowndepth("))
                {
                    DrownDepth = Math.Clamp(Utility.GetInt("drowndepth", line, 0), 0, 100000);
                }
                else if (line.StartsWith("island("))
                {
                    if (!AddIsland(
                        Utility.GetInt("island", line, 0),
                        Utility.GetInt("island", line, 1),
                        Utility.GetInt("island", line, 2),
                        Utility.GetInt("island", line, 3)
                    ))
                        throw new FormatException("Invalid or overlapping island bounds.");
                }
                else if (line.StartsWith("scenery("))
                {
                    OceanOnly = Utility.GetString("scenery", line, 0).Trim().Equals("ocean", StringComparison.OrdinalIgnoreCase);
                    if (OceanOnly)
                        Islands = null;
                    FlatIsland = Utility.GetString("scenery", line, 0).Trim().Equals(
                        "island",
                        StringComparison
                            .OrdinalIgnoreCase
                    );
                    Beach = FlatIsland
                            && Utility.GetString("scenery", line, 1).Trim().Equals(
                                "beach",
                                StringComparison.OrdinalIgnoreCase
                            );
                    BeachExtension = Beach && int.TryParse(Utility.GetString("scenery", line, 2), out int extra)
                        ? Math.Clamp(extra, 0, StageBeach.MaxExtension) : 0;
                    BeachAngle = Beach && int.TryParse(Utility.GetString("scenery", line, 3), out int degrees)
                        ? Math.Clamp(degrees, 0, 75) : 0;
                }
                else if (line.StartsWith("aerial("))
                {
                    Aerial = true;
                }
                else if (line.StartsWith("amodel("))
                {
                    // phy-addons embedded model. The third argument is a source URL phy-addons
                    // would fetch instead; NFMW never fetches from a stage file.
                    var label = Utility.GetString("amodel", line, 0);
                    var data = Utility.GetString("amodel", line, 1);
                    if (data.Length > 0)
                        RegisterEmbeddedModel(label, data);
                }
                else if (line.StartsWith("amodel2("))
                {
                    // Same model, with the payload continued over the next `//- ` lines.
                    embeddedLabel = Utility.GetString("amodel2", line, 0);
                    embeddedLines = Math.Max(Utility.GetInt("amodel2", line, 1), 0);
                    embeddedData.Clear();
                    if (embeddedLines == 0)
                        embeddedLabel = null;
                }
                else if (line.StartsWith("model("))
                {
                    // phy-addons free-placed model: model(label,x,y,z,xy,xz,zy)

                    var modelId = Utility.GetString("model", line, 0);

                    if (!TryGetPieceToPlace(modelId, ref line, out var model))
                        continue;

                    var obj = new PiecePlacement(
                        PiecePlacementType.CollisionObject,
                        model,
                        new f64Vector3(
                            Utility.GetInt("model", line, 1),
                            World.Ground - Utility.GetInt("model", line, 2),
                            Utility.GetInt("model", line, 3)
                        ),
                        new f64Euler(
                            f64AngleSingle.FromDegrees(Utility.GetInt("model", line, 5)),
                            f64AngleSingle.FromDegrees(Utility.GetInt("model", line, 6)),
                            f64AngleSingle.FromDegrees(Utility.GetInt("model", line, 4))
                        )
                    )
                    {
                        LegacyModel = true,
                        TextSource = ReadPlacementText(PiecePlacementType.CollisionObject, modelId, line, false)
                    };
                    pieces.Add(obj);
                    currentGroup.Pieces.Add(obj);
                }
                else if (line.StartsWith("stagemaker"))
                {
                    //CheckPoints.Maker = Getastring("stagemaker", astring, 0);
                }
                else if (line.StartsWith("publish"))
                {
                    //CheckPoints.Pubt = Utility.GetInt("publish", astring, 0);
                }
                else if (line.StartsWith("soundtrack("))
                {
                    string folder = Utility.GetString("soundtrack", line, 0);
                    string fileName = Utility.GetString("soundtrack", line, 1);

                    if (folder.Contains('.') || folder.Contains('/') || fileName.Contains("..") || fileName.Contains('/'))
                    {
                        Logging.Error("Invalid folder or file name in soundtrack() directive");
                    }
                    else
                    {
                        musicPath = $"{folder}/{fileName}";
                    }
                }
                else if (line.StartsWith("soundtrackfreqmul"))
                {
                    float mul = Utility.GetFloat("soundtrackfreqmul", line, 0);
                    musicFreqMul = mul;
                }
                else if (line.StartsWith("soundtracktempomul"))
                {
                    float mul = Utility.GetFloat("soundtracktempomul", line, 0);
                    musicTempoMul = mul;
                }
                else if (line.StartsWith("soundtrackloop("))
                {
                    double Seconds(int index) => double.TryParse(
                        Utility.GetString("soundtrackloop", line, index),
                        NumberStyles.Float,
                        CultureInfo.InvariantCulture,
                        out var value
                    ) ? value : double.NaN;

                    musicLoop = MusicLoop.Create(Seconds(0), Seconds(1));
                    if (musicLoop is null)
                        Logging.Error("soundtrackloop() needs a start time and a later end time, in seconds");
                }
                else if (line.StartsWith("soundtrackremaster"))
                {
                    string folder = Utility.GetString("soundtrackremaster", line, 0);
                    string fileName = Utility.GetString("soundtrackremaster", line, 1);

                    if (folder.Contains('.') || folder.Contains('/') || fileName.Contains("..") || fileName.Contains('/'))
                    {
                        Logging.Error("Invalid folder or file name in soundtrackremaster() directive");
                    }
                    else
                    {
                        remasteredMusicPath = $"{folder}/{fileName}";
                    }
                }

                // stage walls
                else if (line.StartsWith("wallmodel("))
                {
                    if (wallDefs.Count != 0)
                        throw new FormatException("Place wallmodel before the border rows.");
                    if (TryGetPieceToPlace(Utility.GetString("wallmodel", line, 0).Trim(), out var model))
                        BorderModel = model;
                }
                else if (line.StartsWith("maxr"))
                {
                    var wall = BorderModel;

                    if (wall == null && !TryGetPieceToPlace("nfmm/thewall", out wall))
                        continue;

                    var n = GetWallCount("maxr", line);
                    var o = Utility.GetInt("maxr", line, 1);
                    maxr = o;
                    var p = Utility.GetInt("maxr", line, 2);

                    for (var q = 0; q < n; q++)
                    {
                        pieces.Add(
                            new PiecePlacement(
                                PiecePlacementType.CollisionObject,
                                wall,
                                new f64Vector3(o, World.Ground, q * 4800 + p),
                                f64Euler.Identity,
                                IsWall: true,
                                WallSide: WallDirection.Right
                            )
                        );
                    }

                    walls.Add(
                        new Rad3dBoxDef(
                            Translation: f64Vector3.FromDouble(o + 500, -5000, (long)n * 4800 / 2 + p - 2400),
                            Radius: f64Vector3.FromDouble(600, 7100, (long)n * 4800 / 2),
                            Xy: 90,
                            Zy: 0,
                            SurfaceType: 0,
                            NotWall: false,
                            Color: new Color3(),
                            Damage: 1
                        )
                    );

                    wallDefs.Add(new StageWall(WallDirection.Right, n, o, p));
                }
                else if (line.StartsWith("maxl"))
                {
                    var wall = BorderModel;

                    if (wall == null && !TryGetPieceToPlace("nfmm/thewall", out wall))
                        continue;

                    var n = GetWallCount("maxl", line);
                    var o = Utility.GetInt("maxl", line, 1);
                    maxl = o;
                    var p = Utility.GetInt("maxl", line, 2);

                    for (var q = 0; q < n; q++)
                    {
                        pieces.Add(
                            new PiecePlacement(
                                PiecePlacementType.CollisionObject,
                                wall,
                                new f64Vector3(o, World.Ground, q * 4800 + p),
                                new f64Euler(f64AngleSingle.FromDegrees(180), f64AngleSingle.ZeroAngle, f64AngleSingle.ZeroAngle),
                                IsWall: true,
                                WallSide: WallDirection.Left
                            )
                        );
                    }

                    walls.Add(
                        new Rad3dBoxDef(
                            Translation: f64Vector3.FromDouble(o - 500, -5000, (long)n * 4800 / 2 + p - 2400),
                            Radius: f64Vector3.FromDouble(600, 7100, (long)n * 4800 / 2),
                            Xy: -90,
                            Zy: 0,
                            SurfaceType: 0,
                            NotWall: false,
                            Color: new Color3(),
                            Damage: 1
                        )
                    );

                    wallDefs.Add(new StageWall(WallDirection.Left, n, o, p));
                }
                else if (line.StartsWith("maxt"))
                {
                    var wall = BorderModel;

                    if (wall == null && !TryGetPieceToPlace("nfmm/thewall", out wall))
                        continue;

                    var n = GetWallCount("maxt", line);
                    var o = Utility.GetInt("maxt", line, 1);
                    maxt = o;
                    var p = Utility.GetInt("maxt", line, 2);

                    for (var q = 0; q < n; q++)
                    {
                        pieces.Add(
                            new PiecePlacement(
                                PiecePlacementType.CollisionObject,
                                wall,
                                new f64Vector3(q * 4800 + p, World.Ground, o),
                                new f64Euler(f64AngleSingle.FromDegrees(90), f64AngleSingle.ZeroAngle, f64AngleSingle.ZeroAngle),
                                IsWall: true,
                                WallSide: WallDirection.Top
                            )
                        );
                    }

                    walls.Add(
                        new Rad3dBoxDef(
                            Translation: f64Vector3.FromDouble((long)n * 4800 / 2 + p - 2400, -5000, o + 500),
                            Radius: f64Vector3.FromDouble((long)n * 4800 / 2, 7100, 600),
                            Xy: 0,
                            Zy: 90,
                            SurfaceType: 0,
                            NotWall: false,
                            Color: new Color3(),
                            Damage: 1
                        )
                    );

                    wallDefs.Add(new StageWall(WallDirection.Top, n, o, p));
                }
                else if (line.StartsWith("maxb"))
                {
                    var wall = BorderModel;

                    if (wall == null && !TryGetPieceToPlace("nfmm/thewall", out wall))
                        continue;

                    var n = GetWallCount("maxb", line);
                    var o = Utility.GetInt("maxb", line, 1);
                    maxb = o;
                    var p = Utility.GetInt("maxb", line, 2);

                    for (var q = 0; q < n; q++)
                    {
                        pieces.Add(
                            new PiecePlacement(
                                PiecePlacementType.CollisionObject,
                                wall,
                                new f64Vector3(q * 4800 + p, World.Ground, o),
                                new f64Euler(f64AngleSingle.FromDegrees(-90), f64AngleSingle.ZeroAngle, f64AngleSingle.ZeroAngle),
                                IsWall: true,
                                WallSide: WallDirection.Bottom
                            )
                        );
                    }

                    walls.Add(
                        new Rad3dBoxDef(
                            Translation: f64Vector3.FromDouble((long)n * 4800 / 2 + p - 2400, -5000, o - 500),
                            Radius: f64Vector3.FromDouble((long)n * 4800 / 2, 7100, 600),
                            Xy: 180,
                            Zy: -90,
                            SurfaceType: 0,
                            NotWall: false,
                            Color: new Color3(),
                            Damage: 1
                        )
                    );

                    wallDefs.Add(new StageWall(WallDirection.Bottom, n, o, p));
                }
                else
                {
                    unknownParameters.Add(line);
                }
            }
        }
        catch (Exception ex)
        {
            throw new StageLoadException(line, lineNumber, ex);
        }
    }

    [TightPackConstructor]
    public StageLoader()
    {
        // Create an empty stage loader for editor purposes
        currentGroup = ungrouped;
        Path = "default_stage";
    }

    private static Color3 ParseWeatherColor(string directive, string line) => new(
        (short)Math.Clamp(Utility.GetInt(directive, line, 0), 0, 255),
        (short)Math.Clamp(Utility.GetInt(directive, line, 1), 0, 255),
        (short)Math.Clamp(Utility.GetInt(directive, line, 2), 0, 255)
    );

    [TightPackOnDeserialized]
    private void RestoreOptionalCollections()
    {
        // Older packs omit these fields, and TightPack overwrites the field initializers with null.
        Starts ??= [];
        WallCentres ??= [];
        Description ??= [];
        DeathZones ??= [];
        CampSpots ??= [];
    }

    /// <summary>
    /// Reads <c>desc()</c> in both of phy's spellings: <c>desc(index,text)</c> sets one line, and
    /// <c>desc(text)</c> sets all of them, splitting on the <c>\n</c>/<c>\r</c> escapes a stage
    /// file uses because the whole briefing is one physical line.
    /// </summary>
    private void ParseDescription(string line)
    {
        var end = line.LastIndexOf(')');
        if (end < 0)
            end = line.Length;

        if (end <= 5)
            return;

        var body = line[5..end];

        if (body.Length >= 2 && body[0] is >= '0' and <= '9' && body[1] == ',')
        {
            var comma = body.IndexOf(',');

            if (!int.TryParse(body[..comma], NumberStyles.Integer, CultureInfo.InvariantCulture, out var index))
                return;
            if (index is < 0 or >= MaxDescriptionLines)
                return;

            SetDescriptionLine(index, body[(comma + 1)..]);

            return;
        }

        var text = body.Replace("\\r", "\r").Replace("\\n", "\n");
        var lines = text.Replace("\r\n", "\n").Split('\n');
        for (var i = 0; i < lines.Length && i < MaxDescriptionLines; i++)
            SetDescriptionLine(i, lines[i]);
    }

    private void SetDescriptionLine(int index, string text)
    {
        while (Description.Count <= index)
            Description.Add("");
        Description[index] = text;
    }

    /// <summary>
    /// Reads a start line: <c>tag(count, v0, v1, …)</c>. phy applies the line only when the count
    /// matches the race's player count, so the count is kept rather than resolved here.
    /// </summary>
    private void ParseStart(string line, StartAxis axis)
    {
        var open = line.IndexOf('(');

        if (open < 0)
            return;

        var close = line.LastIndexOf(')');
        var args = close > open ? line[(open + 1)..close] : line[(open + 1)..];
        var parts = args.Split(',');

        if (parts.Length < 2)
            return;
        if (!int.TryParse(parts[0].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var count))
            return;
        if (count is <= 0 or > MatchGameplayInfo.MaxPlayers)
            return;

        var values = new List<float>(count);

        for (var i = 1; i < parts.Length && values.Count < count; i++)
        {
            if (float.TryParse(parts[i].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
                values.Add(value);
        }

        if (values.Count == 0)
            return;

        Starts.Add(new StageStart(axis, count, [.. values]));
    }

    private static Color3 ReadColor(string line, string prefix)
        => new(
            (short)Utility.GetInt(prefix, line, 0),
            (short)Utility.GetInt(prefix, line, 1),
            (short)Utility.GetInt(prefix, line, 2)
        );

    /// <summary>phy's <c>Walls.isOption</c>: part ids a converging-wall race may centre on.</summary>
    private static bool IsWallCentre(int model)
        => model is 28 or 29 or 33 or 34 or 35 or 53 or 55;

    private static int GetWallCount(string command, string line)
        => Math.Clamp(Utility.GetInt(command, line, 0), 0, MaxWallCount);

    /// <summary>Registers an amodel/amodel2 payload so <c>set</c>/<c>chk</c>/<c>fix</c> can place it.</summary>
    private void RegisterEmbeddedModel(string label, string data)
    {
        if (string.IsNullOrWhiteSpace(label))
            return;

        if (LegacyAssets.LegacyAssetImporter.DecodeEmbeddedRad(data) is not { } text)
        {
            if (_resolveModel is not null)
                throw new InvalidDataException($"Could not decode embedded stage model '{label}'.");

            Logging.Error($"Could not decode embedded stage model '{label}'.");

            return;
        }

        try
        {
            _embeddedModels[label] = RadParser.ParseRad(text, label);
        }
        catch (Exception ex) when (_resolveModel is null)
        {
            // A stage's embedded model is untrusted input; it must not take the stage down.
            Logging.Error($"Could not parse embedded stage model '{label}': {ex.Message}");
        }
    }

    private static (float Pitch, float Roll, float? Scale) ReadPieceTransform(string line)
    {
        int end = line.IndexOf(')');

        if (end < 0)
            return default;

        var args = line.AsSpan(0, end);
        Span<Range> fields = stackalloc Range[9];
        int count = args.Split(fields, ',');

        if (count is < 6 or > 8)
            return default;

        static float Number(ReadOnlySpan<char> field) =>
            float.TryParse(field, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
            && float.IsFinite(value) ? value : 0;

        float scale = count == 8 ? Number(args[fields[7]]) : 1;

        return (Number(args[fields[5]]) % 360, count >= 7 ? Number(args[fields[6]]) % 360 : 0,
            scale > 0 && scale != 1 ? scale : null);
    }

    private static bool HasPlacementHeight(string line)
    {
        var end = line.IndexOf(')');
        var args = end < 0 ? line.AsSpan() : line.AsSpan(0, end);

        return args.Count(',') >= 4;
    }

    private static StageTriggerBounds? ReadTriggerBounds(string prefix, string line)
    {
        var end = line.IndexOf(')');

        if (end <= prefix.Length)
            return null;

        var args = line.AsSpan(prefix.Length + 1, end - prefix.Length - 1);
        Span<Range> fields = stackalloc Range[11];

        if (args.Split(fields, ',') != fields.Length)
            return null;

        Span<float> values = stackalloc float[6];

        for (var i = 0; i < values.Length; i++)
            if (!float.TryParse(args[fields[5 + i]], NumberStyles.Float, CultureInfo.InvariantCulture, out values[i]))
                throw new FormatException("Invalid trigger bounds.");

        var bounds = new StageTriggerBounds(values[0], values[1], values[2], values[3], values[4], values[5]);

        return bounds.IsValid ? bounds : throw new FormatException("Invalid trigger bounds.");
    }

    private PlacementText ReadPlacementText(PiecePlacementType type, string id, string line, bool floatHeight)
    {
        var end = line.IndexOf(')');

        return new PlacementText(
            type,
            int.TryParse(id, out _) ? id : null,
            indexOffset,
            end < 0 ? "" : line[(end + 1)..],
            floatHeight
        );
    }

    /// <summary>Follows a placement whose <c>detail()</c> polygons are hidden.</summary>
    internal const string NoDetailTag = " @nodetail";

    [TightPackIgnore] private readonly Dictionary<Rad3d, Dictionary<string, Rad3d>> _variants = new(
        ReferenceEqualityComparer.Instance
    );

    private bool TryGetPieceToPlace(string setstring, ref string line, out Rad3d mesh)
    {
        if (!TryGetPieceToPlace(setstring, out mesh))
            return false;
        var hideDetail = line.Contains(NoDetailTag, StringComparison.Ordinal);
        if (hideDetail)
            line = line.Replace(NoDetailTag, "", StringComparison.Ordinal);
        var marker = line.LastIndexOf(" @paint=", StringComparison.Ordinal);

        if (marker < 0 && !hideDetail)
            return true;
        var paint = marker < 0 ? "" : line[(marker + 8)..];
        if (marker >= 0)
            line = line[..marker];
        var source = mesh;
        if (!_variants.TryGetValue(source, out var variants))
            _variants[source] = variants = new(StringComparer.OrdinalIgnoreCase);
        var key = hideDetail ? paint + NoDetailTag : paint;
        if (!variants.TryGetValue(key, out mesh!))
            variants[key] = mesh = source.WithStagePaint(paint).WithDetail(!hideDetail);

        return true;
    }

    private bool TryGetPieceToPlace(string setstring, out Rad3d mesh)
    {
        if (_resolveModel is not null)
        {
            if (!int.TryParse(setstring, out _) && _embeddedModels.TryGetValue(setstring, out mesh!))
                return true;

            mesh = _resolveModel(setstring, indexOffset)
                   ?? throw new InvalidDataException($"Stage part '{setstring}' was not found.");

            return true;
        }

        if (int.TryParse(setstring, out var setindex))
        {
            setindex -= indexOffset;
            mesh = BackendGameSparker.stage_parts[setindex];

            if (mesh == null!)
            {
                SentrySdk.CaptureMessage($"Stage part '{setstring}' not found.");
                Logging.Error($"Stage part '{setstring}' not found.");
                mesh = BackendGameSparker.error_mesh;
            }

            return true;
        }
        else
        {
            // Numbered labels stay stock parts, as in phy-addons, which only reaches its model
            // cache for a label it cannot parse as an index.

            if (_embeddedModels.TryGetValue(setstring, out var embedded))
            {
                mesh = embedded;

                return true;
            }

            var stagePart = BackendGameSparker.GetStagePart(setstring);

            if (stagePart.Rad == null)
            {
                SentrySdk.CaptureMessage($"Stage part '{setstring}' not found.");
                Logging.Error($"Stage part '{setstring}' not found.");
                mesh = BackendGameSparker.error_mesh;

                return true;
            }

            mesh = stagePart.Rad;

            return true;
        }
    }
}

public class StageLoadException(string line, int lineNumber, Exception exception)
    : Exception($"Error loading stage at line {lineNumber}: {line}", exception)
{
    public string Line { get; } = line;
    public int LineNumber { get; } = lineNumber;
}
