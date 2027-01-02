using System.Collections.Concurrent;
using System.Text;
using NFMWorld.PluginSystem;
using NFMWorldLibrary.Backend;
using NFMWorldLibrary.Content;
using NFMWorldLibrary.Rad;
using NFMWorldLibrary.Radpack;

namespace NFMWorldLibrary.Util;

/// <summary>
/// Alternate bodies for cars. A bundled skin is declared in the car's .rad as
/// <c>skin(Name,skins/file.rad)</c> relative to <c>data/models</c>; an archive skin is a Skin
/// radpack addressed by its canonical <c>archive/&lt;sha256&gt;</c> id. A skin is a complete copy
/// of the car with different visuals; only its polygons, colours, rims and visual wheel geometry
/// are used, so the source car's simulation fields and gameplay key are kept.
/// </summary>
[PluginVisible]
public static class CarSkins
{
    private const string Collection = "nfmm/";
    private const string Folder = "./data/models/";

    private static readonly ConcurrentDictionary<string, (string Name, string Path)[]> Declared =
        new(StringComparer.OrdinalIgnoreCase);

    private static readonly ConcurrentDictionary<(Rad3d, string), Rad3d> Variants = new();

    /// <summary>Decoded archive skin art, keyed by canonical id. Null means the asset was unusable.</summary>
    private static readonly Dictionary<string, Rad3d?> Archive = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Lock Gate = new();

    public static IReadOnlyList<string> Names(string carId)
        => Declarations(carId).Select(static skin => skin.Name).ToArray();

    /// <summary>Whether <paramref name="skin"/> names an archive skin asset rather than a bundled one.</summary>
    public static bool IsArchiveSkin(string? skin)
        => skin is not null && RadpackReader.IsArchiveId(skin);

    /// <summary>Supplies an archive skin that was downloaded without the content cache.</summary>
    public static bool Preload(string skinAsset, Rad3d skin)
    {
        if (SkinModelValidator.Validate(skin) is not null)
            return false;

        lock (Gate)
            Archive[RadpackReader.Identity(skinAsset)] = skin;

        return true;
    }

    /// <summary>The art of an archive skin, or null when it is not cached or unusable.</summary>
    public static Rad3d? ReadArchive(string skinAsset)
    {
        if (!RadpackReader.IsArchiveId(skinAsset))
            return null;

        var id = RadpackReader.Identity(skinAsset);

        lock (Gate)
            return LoadArchive(id);
    }

    /// <summary>
    /// The skinned variant of <paramref name="source"/> for a bundled or archive skin, or
    /// <paramref name="source"/> when it declares no such skin or the archive asset is not cached.
    /// </summary>
    public static Rad3d Resolve(Rad3d source, string? skin)
    {
        if (string.IsNullOrEmpty(skin))
            return source;

        if (RadpackReader.IsArchiveId(skin))
        {
            var id = RadpackReader.Identity(skin);

            if (Variants.TryGetValue((source, id), out var archived))
                return archived;

            if (ReadArchive(id) is not { } art)
                return source;

            return Variants.GetOrAdd((source, id), _ => Combine(source, art));
        }

        if (Variants.TryGetValue((source, skin), out var cached))
            return cached;

        foreach (var (name, path) in Declarations(source.FileName))
        {
            if (name != skin)
                continue;

            try
            {
                var art = RadParser.ParseRad(Encoding.UTF8.GetString(TheVFS.VFS.ReadAllBytes(Folder + path)), source.FileName);

                return Variants.GetOrAdd((source, skin), Combine(source, art));
            }
            catch (Exception ex)
            {
                Logging.Warning($"Could not load skin '{skin}' of '{source.FileName}': {ex.Message}");
            }
        }

        return source;
    }

    private static Rad3d? LoadArchive(string id)
    {
        if (Archive.TryGetValue(id, out var cached))
            return cached;

        // Not remembered as missing: it may be downloaded later.
        if (!ContentCache.IsPrepared(id))
            return null;

        if (RadpackReader.TryRead(id, RadpackType.Skin, out var error) is not RadpackRad3d asset)
        {
            Logging.Warning($"Could not read skin '{id}': {error}");

            return null;
        }

        if (SkinModelValidator.Validate(asset.Rad) is { } invalid)
        {
            Logging.Warning($"Unusable skin '{id}': {invalid}");

            return Archive[id] = null;
        }

        return Archive[id] = asset.Rad;
    }

    /// <summary>
    /// The body a replay records for <paramref name="car"/>. A skin's polygons would change its
    /// gameplay key, so a skinned car is recorded on the stock body.
    /// </summary>
    [PluginVisible]
    public static Rad3d Recorded(BackendCar car)
        => car.Cosmetics.Skin is null
            ? car.Rad
            : CarPaint.CreateInstance(
                BackendGameSparker.GetCar(car.Player.CarName).Rad!,
                car.Player.CarColors,
                car.Player.Wheels,
                car.Cosmetics.WheelAsset
            );

    /// <summary>Puts a replay's skin on its recorded stock body, keeping the recorded paint.</summary>
    [PluginVisible]
    public static Rad3d Dress(Rad3d recorded, CarCosmetics? cosmetics)
    {
        var variant = Resolve(recorded, cosmetics?.Skin);

        if (ReferenceEquals(variant, recorded))
            return recorded;

        var colors = new Color3?[CarPaint.SlotCount];

        foreach (var (slot, color) in CarPaint.Slots(recorded))
            colors[slot] = color;

        // The recording holds the stock colours of slots the player left alone; those keep the skin's own.
        if (BackendGameSparker.GetCar(recorded.FileName).Rad is { } stock)
            foreach (var (slot, color) in CarPaint.Slots(stock))
                if (colors[slot] == color)
                    colors[slot] = null;

        return CarPaint.CreateInstance(variant, colors, wheelAsset: cosmetics!.WheelAsset);
    }

    /// <summary>The skin's looks on the source car; everything the simulation reads stays the source's.</summary>
    public static Rad3d Combine(Rad3d source, Rad3d art)
    {
        return new Rad3d(
            art.Colors.ToArray(),
            source.Stats,
            source.Wheels,
            art.Rims,
            source.Boxes,
            art.Polys,
            art.CastsShadow,
            source.Atp,
            source.FileName,
            source.CollisionMesh,
            source.CollisionHull,
            source.AtLines?.ToArray(),
            source.RechargedStats
        )
        {
            CollisionRadius = source.MaxRadius,
            SkinWheels = art.Wheels
        };
    }

    /// <summary>Model-space Y offset that keeps a skin's wheel bottoms at the stock contact height.</summary>
    public static int GroundOffset(BackendCar car)
    {
        if (car.Rad.SkinWheels is not { Length: > 0 } wheels)
            return 0;

        var ground = wheels[0].Ground;
        for (var i = 1; i < wheels.Length; i++)
            ground = Math.Max(ground, wheels[i].Ground);

        return car.GroundAt - ground;
    }

    /// <summary>The source of a bundled car's skin, or null when the car declares no such skin.</summary>
    public static byte[]? ReadSource(string carId, string skin)
    {
        foreach (var (name, path) in Declarations(carId))
            if (name == skin && TheVFS.VFS.FileExists(Folder + path))
                return TheVFS.VFS.ReadAllBytes(Folder + path);

        return null;
    }

    public static (string Name, string Path)[] ParseDeclarations(string rad)
    {
        var skins = new List<(string, string)>();

        foreach (var raw in rad.AsSpan().EnumerateLines())
        {
            var line = raw.Trim();

            if (!line.StartsWith("skin(") || line.LastIndexOf(')') is var end && end < 0)
                continue;

            var body = line[5..end];
            var comma = body.IndexOf(',');

            if (comma < 0)
                continue;

            var name = body[..comma].Trim().ToString();
            var path = body[(comma + 1)..].Trim().ToString().Replace('\\', '/');

            if (name.Length is > 0 and <= 64
                && path.EndsWith(".rad", StringComparison.OrdinalIgnoreCase)
                && !path.StartsWith('/')
                && !path.Contains("..")
                && !path.Contains(':'))
                skins.Add((name, path));
        }

        return [.. skins];
    }

    private static (string Name, string Path)[] Declarations(string carId)
    {
        if (!carId.StartsWith(Collection, StringComparison.OrdinalIgnoreCase))
            return [];

        return Declared.GetOrAdd(
            carId,
            static id =>
            {
                var path = Folder + "nfmm/cars/" + id[Collection.Length..] + ".rad";

                return TheVFS.VFS.FileExists(path)
                    ? ParseDeclarations(Encoding.UTF8.GetString(TheVFS.VFS.ReadAllBytes(path)))
                    : [];
            }
        );
    }
}
