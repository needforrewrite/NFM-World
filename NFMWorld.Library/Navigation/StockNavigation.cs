using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using NFMWorldLibrary.Backend;
using NFMWorldLibrary.Content;
using NFMWorldLibrary.Rad;
using NFMWorldLibrary.Files;
using NFMWorldLibrary.Radpack;
using NFMWorldLibrary.Util;
using TightPack;

namespace NFMWorldLibrary.Navigation;

/// <summary>
/// Navigation caches stored beside a stage: baked at build time by NFMWorld.NavCache.Tool for the
/// shipped text stages, and by the archive for published ones.
/// A file is one header line and a deflated <see cref="StockNavigationData"/>, or the header alone
/// when the stage could not be baked.
/// </summary>
public static partial class StockNavigation
{
    public const string Extension = ".nav";
    private const string Folder = "data/navcache";
    private const string Magic = "NFMWNAV1";
    public const int MaxFileBytes = 16 * 1024 * 1024;
    private const int MaxDataBytes = 128 * 1024 * 1024;

    /// <summary>What a cache has to be baked by for this build to use it.</summary>
    public static string Version { get; } = $"{NavigationVersion.CURRENT_VERSION}-{SavedTimeTrial.CURRENT_VERSION}";

    private readonly record struct Header(string Version, string Stage, string Models)
    {
        public override string ToString() => $"{Magic} {Version} {Stage} {Models}\n";
    }

    /// <summary>Hashes text without its carriage returns, which depend on the checkout.</summary>
    public static string HashText(string text)
        => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text.Replace("\r", ""))));

    /// <summary>Identifies the shipped cars and the given shipped stage parts, whose names follow the hash.</summary>
    /// <param name="root">The folder holding <c>data</c>.</param>
    /// <param name="parts">The parts a stage file names. A published stage holds its own.</param>
    public static string HashModels(string root, params IEnumerable<string> parts)
    {
        var folder = Path.Combine(root, "data", "models", "nfmm");
        var used = parts.Distinct(StringComparer.Ordinal)
            .Where(part => File.Exists(Path.Combine(folder, "stage", part + ".rad")))
            .Order(StringComparer.Ordinal)
            .ToArray();
        var hash = HashText(
            string.Concat(
                Directory.EnumerateFiles(Path.Combine(folder, "cars"), "*.rad")
                    .Concat(used.Select(part => Path.Combine(folder, "stage", part + ".rad")))
                    .Select(file => (Name: Path.GetRelativePath(folder, file).Replace('\\', '/'), File: file))
                    .OrderBy(model => model.Name, StringComparer.Ordinal)
                    .Select(
                        model => model.Name
                                 + "\n"
                                 + GameplayIdentity.Model(
                                     RadParser.ParseRad(File.ReadAllText(model.File), model.Name)
                                 )
                    )
            )
        );

        return used.Length == 0 ? hash : $"{hash}:{string.Join(',', used)}";
    }

    /// <summary>Whether a cache file is what a bake would produce now, without loading any content.</summary>
    public static bool IsCurrent(ReadOnlySpan<byte> file, string stageHash, string modelsHash)
        => TryReadHeader(file, out var header, out _) && header == new Header(Version, stageHash, modelsHash);

    /// <summary>The same for a shipped stage, going by the parts its cache was baked with.</summary>
    public static bool IsStockCurrent(ReadOnlySpan<byte> file, string stageHash, string root)
        => TryReadHeader(file, out var header, out _)
           && header
           == new Header(
               Version,
               stageHash,
               HashModels(root, header.Models.Split(':') is [_, var parts] ? parts.Split(',') : [])
           );

    /// <summary>Whether this build can use a cache file for the given stage.</summary>
    public static bool IsUsable(ReadOnlySpan<byte> file, string stageHash)
        => TryReadHeader(file, out var header, out var start)
           && header.Version == Version
           && header.Stage == stageHash
           && file.Length > start;

    /// <summary>A file recording that this build cannot bake the stage, so it is not tried again.</summary>
    public static byte[] Unbakeable(string stageHash, string modelsHash)
        => Encoding.ASCII.GetBytes(new Header(Version, stageHash, modelsHash).ToString());

    internal static NavCacheData? Find(string stagePath)
    {
        if (RadpackReader.IsArchiveId(stagePath))
            return ContentCache.ReadNavigation(stagePath) is { } published
                ? TryRead(published, stagePath[RadpackReader.ArchivePrefix.Length..].ToLowerInvariant(), stagePath)
                : null;

        var vfs = TheVFS.VFS;
        var file = $"{Folder}/{stagePath}{Extension}";
        var text = $"data/stages/{stagePath}.txt";

        return vfs.FileExists(file) && vfs.FileExists(text)
            ? TryRead(vfs.ReadAllBytes(file), HashText(vfs.ReadAllText(text)), stagePath)
            : null;
    }

    private static NavCacheData? TryRead(byte[] file, string stageHash, string stagePath)
    {
        try
        {
            return Read(file, stageHash);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or TightPackSerializationException)
        {
            Logging.Warning($"Ignoring the navigation cache of '{stagePath}': {ex.Message}");

            return null;
        }
    }

    /// <summary>The contents of a cache file, or null when it was baked from another stage or another version.</summary>
    internal static NavCacheData? Read(byte[] file, string stageHash)
    {
        if (!IsUsable(file, stageHash))
            return null;
        TryReadHeader(file, out _, out var start);

        return TightPackSerializer.Deserialize<StockNavigationData>(Deflate.Decompress(file.AsSpan(start), MaxDataBytes))
            ?.Unpack();
    }

    /// <summary>
    /// Builds a shipped stage's cache file from the loaded stage parts and cars.
    /// </summary>
    /// <param name="root">The folder holding the <c>data</c> they were loaded from.</param>
    public static byte[] BakeStock(string id, string stageText, string root)
    {
        const string prefix = "nfmm/";
        var loader = StageLoader.FromLines(id, stageText.Split('\n'));
        var parts = loader.pieces.Select(piece => piece.Object.FileName)
            .Where(name => name.StartsWith(prefix, StringComparison.Ordinal))
            .Select(name => name[prefix.Length..]);

        return Bake(
            // Not under its own path, which would load the cache being replaced.
            new BackendStage("baking", loader, throwOnError: true),
            HashText(stageText),
            HashModels(root, parts)
        );
    }

    /// <summary>Builds the cache file of a published stage, whose own cache is ignored because an uploader wrote it.</summary>
    public static byte[] BakePublished(StageLoader loader, string contentHash, string modelsHash)
    {
        loader.NavigationCache = null;

        return Bake(new BackendStage("published", loader, throwOnError: true), contentHash, modelsHash);
    }

    private static byte[] Bake(BackendStage stage, string stageHash, string modelsHash)
    {
        var navigation = stage.Navigation;
        navigation.WarmUpBlocking();
        var data = navigation.ExportCache()
                   ?? throw new InvalidDataException($"Stage '{stage.Path}' has too many navigation cells to cache.");
        data.Airchecks = AircheckBank.Bake(stage);

        using var file = new MemoryStream();
        file.Write(Encoding.ASCII.GetBytes(new Header(Version, stageHash, modelsHash).ToString()));
        using (var deflate = new DeflateStream(file, CompressionLevel.SmallestSize, leaveOpen: true))
            deflate.Write(TightPackSerializer.Serialize(StockNavigationData.Pack(data)));

        return file.ToArray();
    }

    private static bool TryReadHeader(ReadOnlySpan<byte> file, out Header header, out int length)
    {
        header = default;
        length = file[..Math.Min(file.Length, 4096)].IndexOf((byte)'\n') + 1;

        if (length == 0
            || Encoding.ASCII.GetString(file[..(length - 1)]).Split(' ') is not [Magic, var version, var stage,
            var models])
            return false;
        header = new Header(version, stage, models);

        return true;
    }
}

/// <summary>A navigation cache whose cells are stored as runs of identical ones, because most of a map is bare ground.</summary>
[TightPackable]
internal sealed partial class StockNavigationData
{
    private const int RunLength = 4;
    private const int MaxCells = 250_000;

    [TightPackOrder(0)] public NavCacheData Data = new();
    [TightPackOrder(1)] public List<List<NavCacheSupport>> Supports = [];

    // Per run: cell z relative to the previous run, first cell x, index into Supports, cell count.
    [TightPackOrder(2)] public int[] Runs = [];

    public static StockNavigationData Pack(NavCacheData source)
    {
        var packed = new StockNavigationData
        {
            Data = new NavCacheData
            {
                Key = source.Key, Launches = source.Launches, GateRoutes = source.GateRoutes, Airchecks = source.Airchecks
            }
        };
        var known = new Dictionary<string, int>();
        var runs = new List<int>();
        int lastX = 0, lastZ = 0, previousRunZ = 0, lastSupports = -1;

        foreach (var cell in source.Cells.OrderBy(c => c.Cz).ThenBy(c => c.Cx))
        {
            var key = Convert.ToBase64String(TightPackSerializer.Serialize(new NavCacheCell { Supports = cell.Supports }));

            if (!known.TryGetValue(key, out var supports))
            {
                known.Add(key, supports = packed.Supports.Count);
                packed.Supports.Add(cell.Supports);
            }

            if (supports == lastSupports && cell.Cz == lastZ && cell.Cx == lastX + 1)
                runs[^1]++;
            else
            {
                runs.AddRange([cell.Cz - previousRunZ, cell.Cx, supports, 1]);
                previousRunZ = cell.Cz;
            }

            (lastX, lastZ, lastSupports) = (cell.Cx, cell.Cz, supports);
        }

        packed.Runs = [.. runs];

        return packed;
    }

    public NavCacheData Unpack()
    {
        var z = 0;

        for (var i = 0; i + RunLength <= Runs.Length; i += RunLength)
        {
            z += Runs[i];

            if (Runs[i + 3] < 0 || Runs[i + 3] > MaxCells - Data.Cells.Count || (uint)Runs[i + 2] >= (uint)Supports.Count)
                throw new InvalidDataException("The cell runs are damaged.");
            for (var n = 0; n < Runs[i + 3]; n++)
                Data.Cells.Add(new NavCacheCell { Cx = Runs[i + 1] + n, Cz = z, Supports = Supports[Runs[i + 2]] });
        }

        return Data;
    }
}
