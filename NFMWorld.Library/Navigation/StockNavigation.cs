using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using NFMWorldLibrary.Backend;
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
public static class StockNavigation
{
    public const string Extension = ".nav";
    private const string Folder = "data/navcache";
    private const string Magic = "NFMWNAV1";
    public const int MaxFileBytes = 16 * 1024 * 1024;
    private const int MaxDataBytes = 128 * 1024 * 1024;

    // Hashed by NFMWorld.Library.csproj, so a cache baked by other navigation code is never used.
    // Sorted here because the order of the files differs between build systems.
    public static readonly string Fingerprint = HashText(
        string.Join(
            '\n',
            (typeof(StockNavigation).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
                .FirstOrDefault(a => a.Key == "NfmwNavigationFingerprint")
                ?.Value
             ?? "").Split('|')
                .Append(AircheckBank.ProbeVersion)
                .Append(SavedTimeTrial.CURRENT_VERSION.ToString())
                .Order(StringComparer.Ordinal)
        )
    );

    private readonly record struct Header(string Fingerprint, string Stage, string Cars)
    {
        public override string ToString() => $"{Magic} {Fingerprint} {Stage} {Cars}\n";
    }

    /// <summary>Hashes text without its carriage returns, which depend on the checkout.</summary>
    public static string HashText(string text)
        => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text.Replace("\r", ""))));

    /// <summary>Identifies the shipped cars a cache holds jump results for.</summary>
    /// <param name="root">The folder holding <c>data</c>.</param>
    public static string HashCars(string root)
        => HashText(
            string.Concat(
                Directory.EnumerateFiles(Path.Combine(root, "data", "models", "nfmm", "cars"), "*.rad")
                    .OrderBy(Path.GetFileName, StringComparer.Ordinal)
                    .Select(file => Path.GetFileName(file) + "\n" + File.ReadAllText(file))
            )
        );

    /// <summary>Whether a cache file is what a bake would produce now, without loading any content.</summary>
    public static bool IsCurrent(ReadOnlySpan<byte> file, string stageHash, string carsHash)
        => TryReadHeader(file, out var header, out _) && header == new Header(Fingerprint, stageHash, carsHash);

    /// <summary>Whether this build can use a cache file for the given stage.</summary>
    public static bool IsUsable(ReadOnlySpan<byte> file, string stageHash)
        => TryReadHeader(file, out var header, out var start)
           && header.Fingerprint == Fingerprint
           && header.Stage == stageHash
           && file.Length > start;

    /// <summary>A file recording that this build cannot bake the stage, so it is not tried again.</summary>
    public static byte[] Unbakeable(string stageHash, string carsHash)
        => Encoding.ASCII.GetBytes(new Header(Fingerprint, stageHash, carsHash).ToString());

    internal static NavCacheData? Find(string stagePath)
    {
        if (RadpackReader.IsArchiveId(stagePath))
            return Content.ContentCache.ReadNavigation(stagePath) is { } published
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

    /// <summary>The contents of a cache file, or null when it was baked from another stage or other code.</summary>
    internal static NavCacheData? Read(byte[] file, string stageHash)
    {
        if (!IsUsable(file, stageHash))
            return null;
        TryReadHeader(file, out _, out var start);

        return TightPackSerializer.Deserialize<StockNavigationData>(Deflate.Decompress(file.AsSpan(start), MaxDataBytes))
            ?.Unpack();
    }

    /// <summary>
    /// Builds a stage's cache file from the loaded stage parts and cars. Anything in the mounted cache
    /// that is still valid is kept, so a changed car only costs its own jump simulations.
    /// </summary>
    public static byte[] Bake(string id, string stageText, string carsHash)
        => Bake(
            new BackendStage(id, StageLoader.FromLines(id, stageText.Split('\n')), throwOnError: true),
            HashText(stageText),
            carsHash
        );

    /// <summary>Builds the cache file of a published stage, whose own cache is ignored because an uploader wrote it.</summary>
    public static byte[] BakePublished(StageLoader loader, string contentHash, string carsHash)
    {
        loader.NavigationCache = null;

        return Bake(new BackendStage("published", loader, throwOnError: true), contentHash, carsHash);
    }

    private static byte[] Bake(BackendStage stage, string stageHash, string carsHash)
    {
        var navigation = stage.Navigation;
        navigation.WarmUpBlocking();
        var data = navigation.ExportCache()
                   ?? throw new InvalidDataException($"Stage '{stage.Path}' has too many navigation cells to cache.");
        data.Airchecks = AircheckBank.Bake(stage, navigation.BakedAirchecks);

        using var file = new MemoryStream();
        file.Write(Encoding.ASCII.GetBytes(new Header(Fingerprint, stageHash, carsHash).ToString()));
        using (var deflate = new DeflateStream(file, CompressionLevel.SmallestSize, leaveOpen: true))
            deflate.Write(TightPackSerializer.Serialize(StockNavigationData.Pack(data)));

        return file.ToArray();
    }

    private static bool TryReadHeader(ReadOnlySpan<byte> file, out Header header, out int length)
    {
        header = default;
        length = file[..Math.Min(file.Length, 512)].IndexOf((byte)'\n') + 1;

        if (length == 0
            || Encoding.ASCII.GetString(file[..(length - 1)]).Split(' ') is not [Magic, var code, var stage,
            var cars])
            return false;
        header = new Header(code, stage, cars);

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

        packed.Runs = runs.ToArray();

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
