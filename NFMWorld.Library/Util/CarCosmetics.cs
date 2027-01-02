using System.Text.Json;
using NFMWorld.PhysicsFS;
using NFMWorld.PluginSystem;
using NFMWorldLibrary.Multiplayer;
using NFMWorldLibrary.Radpack;
using TightPack;

namespace NFMWorldLibrary.Util;

public enum FinishShape : byte
{
    Solid,
    FrontToBack,
    LeftToRight,
    CenterOut,
    Radial,
    TopToBottom
}

public enum FinishPattern : byte
{
    None,
    Checker,
    Stripes,
    DiagonalStripes,
    Dots,
    Stars,
    Hexagons,
    Camo,
    Flames,
    Glitter,
    Voronoi,
    Anodized,
    CelShaded,
    CarbonFiber
}

public enum PaintCoat : byte
{
    Standard,
    Shiny,
    Flake,

    /// <summary>Speed Edition's HSB/overflow colour pass.</summary>
    Speed
}

public enum TrailStyle : byte
{
    None,
    Ribbon,
    Rainbow,
    Stars,
    Bubbles,
    Confetti,
    Lightning
}

public enum WastedStyle : byte
{
    Fire,
    TintedFire,
    Confetti,
    Explosion,
    ShortCircuit,
    Frozen,
    Ascend
}

/// <summary>
/// A gradient and/or pattern over one paint slot. The slot's paint colour is the first gradient stop
/// (unless <see cref="Start"/> replaces it) and the pattern's background.
/// </summary>
[TightPackable, PluginVisible]
public sealed partial class CarFinish
{
    [TightPackOrder(0)] public FinishShape Shape { get; set; }

    /// <summary>Middle stop of a three-stop gradient.</summary>
    [TightPackOrder(1)]
    public Color3? Middle { get; set; }
    [TightPackOrder(2)] public Color3 End { get; set; } = new(255, 255, 255);
    [TightPackOrder(3)] public FinishPattern Pattern { get; set; }
    [TightPackOrder(4)] public Color3 PatternColor { get; set; } = new(255, 255, 255);
    [TightPackOrder(5)] public float PatternScale { get; set; } = 1f;
    [TightPackOrder(6)] public PaintCoat Coat { get; set; }

    /// <summary>First stop of a three-stop gradient; null uses the paint colour.</summary>
    [TightPackOrder(7)]
    public Color3? Start { get; set; }

    public bool IsPlain => Shape == FinishShape.Solid && Pattern == FinishPattern.None && Coat == PaintCoat.Standard;

    public CarFinish Clone() => (CarFinish)MemberwiseClone();
}

/// <summary>A car's purely visual extras. Nothing here is read by the simulation.</summary>
[TightPackable, PluginVisible]
public sealed partial class CarCosmetics
{
    public const float MinPatternScale = 0.25f;
    public const float MaxPatternScale = 4f;

    /// <summary>Indexed by paint slot.</summary>
    [TightPackOrder(0)]
    public CarFinish?[]? Finishes { get; set; }
    [TightPackOrder(1)] public TrailStyle Trail { get; set; }
    [TightPackOrder(2)] public Color3 TrailColor { get; set; } = new(64, 200, 255);
    [TightPackOrder(3)] public Color3 TrailColor2 { get; set; } = new(255, 64, 200);
    [TightPackOrder(4)] public bool SkidMarks { get; set; }
    [TightPackOrder(5)] public Color3 SkidColor { get; set; } = new(30, 30, 30);
    [TightPackOrder(6)] public WastedStyle Wasted { get; set; }
    [TightPackOrder(7)] public Color3 WastedColor { get; set; } = new(64, 160, 255);

    /// <summary>Canonical <c>archive/&lt;sha256&gt;</c> id of a Wheel asset, or null for the car's own wheels.</summary>
    [TightPackOrder(8)]
    public string? WheelAsset { get; set; }

    /// <summary>Null keeps the surface's own dust colour.</summary>
    [TightPackOrder(9)]
    public Color3? DustColor { get; set; }

    /// <summary>Name of a <c>skin()</c> the bundled car declares.</summary>
    [TightPackOrder(10)]
    public string? Skin { get; set; }

    /// <summary>Hides the default black outlines.</summary>
    [TightPackOrder(11)]
    public bool Stonecold { get; set; }

    /// <summary>
    /// Replaces the default black outline. Polygons with their own outline style keep it.
    /// </summary>
    [TightPackOrder(12)]
    public Color3? OutlineColor { get; set; }

    /// <summary>Gradient over <see cref="OutlineColor"/>; only its shape and stops are used.</summary>
    [TightPackOrder(13)]
    public CarFinish? OutlineGradient { get; set; }

    /// <summary>
    /// Only set in old saves and recordings; <see cref="Normalize"/> turns it into <see cref="PaintCoat.Speed"/>.
    /// </summary>
    [TightPackOrder(14)]
    public bool SpeedColors { get; set; }

    /// <summary>A bounded copy. Everything received from a file or the network passes through here.</summary>
    public static CarCosmetics Normalize(CarCosmetics? source)
    {
        var result = new CarCosmetics();

        if (source is null)
            return result;

        result.Finishes = source.Finishes?.Take(CarPaint.SlotCount).Select(NormalizeFinish).ToArray();

        if (source.SpeedColors)
        {
            var finishes = result.Finishes ?? [];
            Array.Resize(ref finishes, CarPaint.SlotCount);
            foreach (ref var finish in finishes.AsSpan())
                (finish ??= new CarFinish()).Coat = PaintCoat.Speed;
            result.Finishes = finishes;
        }

        result.Trail = Enum.IsDefined(source.Trail) ? source.Trail : TrailStyle.None;
        result.TrailColor = CarPaint.ClampColor(source.TrailColor);
        result.TrailColor2 = CarPaint.ClampColor(source.TrailColor2);
        result.SkidMarks = source.SkidMarks;
        result.SkidColor = CarPaint.ClampColor(source.SkidColor);
        result.Wasted = Enum.IsDefined(source.Wasted) ? source.Wasted : WastedStyle.Fire;
        result.WastedColor = CarPaint.ClampColor(source.WastedColor);
        result.DustColor = source.DustColor is { } dust ? CarPaint.ClampColor(dust) : null;
        result.WheelAsset = source.WheelAsset is { } id && MultiplayerContentPolicy.IsCanonicalArchiveId(id) ? id : null;
        result.Skin = source.Skin switch
        {
            null => null,
            var skin when MultiplayerContentPolicy.IsCanonicalArchiveId(skin) => RadpackReader.Identity(skin),
            var skin when skin.Length is > 0 and <= 64 => skin,
            _ => null
        };
        result.Stonecold = source.Stonecold;
        result.OutlineColor = source.OutlineColor is { } outline ? CarPaint.ClampColor(outline) : null;
        result.OutlineGradient = NormalizeFinish(source.OutlineGradient);

        return result;
    }

    private static CarFinish? NormalizeFinish(CarFinish? finish)
    {
        if (finish is null)
            return null;

        var copy = finish.Clone();
        if (!Enum.IsDefined(copy.Shape))
            copy.Shape = FinishShape.Solid;
        if (!Enum.IsDefined(copy.Pattern))
            copy.Pattern = FinishPattern.None;
        if (!Enum.IsDefined(copy.Coat))
            copy.Coat = PaintCoat.Standard;
        copy.Middle = copy.Middle is { } middle ? CarPaint.ClampBodyColor(middle) : null;
        copy.End = CarPaint.ClampBodyColor(copy.End);
        copy.Start = copy.Start is { } start && copy.Middle is not null && copy.Shape != FinishShape.Solid
            ? CarPaint.ClampBodyColor(start)
            : null;
        copy.PatternColor = CarPaint.ClampBodyColor(copy.PatternColor);
        copy.PatternScale = float.IsFinite(copy.PatternScale)
            ? Math.Clamp(copy.PatternScale, MinPatternScale, MaxPatternScale)
            : 1f;

        return copy.IsPlain ? null : copy;
    }
}

/// <summary>The garage's saved cosmetics, per car.</summary>
public static class CarCosmeticsStore
{
    public const string SavePath = "data/cfg/car-cosmetics.json";

    private static readonly Dictionary<string, CarCosmetics> Saved = new(StringComparer.OrdinalIgnoreCase);
    private static readonly object Gate = new();
    private static bool _loaded;
    private static bool _dirty;
    private static long _lastSave;

    /// <summary>Limits a car's saved cosmetics to what the player owns. Set by the client.</summary>
    public static Func<string, CarCosmetics, CarCosmetics>? Restriction { get; set; }

    /// <summary>What the car wears.</summary>
    public static CarCosmetics Get(string carId)
    {
        var saved = GetSaved(carId);

        return Restriction is { } restrict ? restrict(RadpackReader.Identity(carId), saved) : saved;
    }

    /// <summary>The player's choices, including any they cannot currently wear. For editing.</summary>
    public static CarCosmetics GetSaved(string carId)
    {
        lock (Gate)
        {
            if (!_loaded)
                Load();

            return CarCosmetics.Normalize(Saved.GetValueOrDefault(RadpackReader.Identity(carId)));
        }
    }

    public static void Set(string carId, CarCosmetics cosmetics, VirtualFS? fileSystem = null)
    {
        lock (Gate)
        {
            if (!_loaded)
                Load(fileSystem);
            Saved[RadpackReader.Identity(carId)] = CarCosmetics.Normalize(cosmetics);
            _dirty = true;
            if (Environment.TickCount64 - _lastSave >= 250)
                Flush(fileSystem);
        }
    }

    public static void Load(VirtualFS? fileSystem = null)
    {
        lock (Gate)
        {
            _loaded = true;
            _dirty = false;
            Saved.Clear();

            try
            {
                var fs = fileSystem ?? TheVFS.VFS;

                if (!fs.FileExists(SavePath))
                    return;

                var data = JsonSerializer.Deserialize<Dictionary<string, CarCosmetics>>(fs.ReadAllText(SavePath));
                foreach (var (id, cosmetics) in data ?? [])
                    Saved[id] = CarCosmetics.Normalize(cosmetics);
            }
            catch (Exception ex)
            {
                Logging.Warning($"Could not load car cosmetics: {ex.Message}");
            }
        }
    }

    public static void Flush(VirtualFS? fileSystem = null)
    {
        lock (Gate)
        {
            if (!_dirty)
                return;

            try
            {
                using var stream = (fileSystem ?? TheVFS.VFS).OpenWrite(SavePath);
                using var writer = new StreamWriter(stream);
                writer.Write(JsonSerializer.Serialize(Saved));
                _dirty = false;
                _lastSave = Environment.TickCount64;
            }
            catch (Exception ex)
            {
                Logging.Warning($"Could not save car cosmetics: {ex.Message}");
            }
        }
    }
}
