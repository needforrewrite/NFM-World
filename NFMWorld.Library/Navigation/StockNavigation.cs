using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using NFMWorldLibrary.Backend;
using NFMWorldLibrary.Files;
using TightPack;

namespace NFMWorldLibrary.Navigation;

/// <summary>
/// Navigation caches of the shipped text stages, baked at build time by NFMWorld.NavCache.Tool.
/// A file is one header line and a deflated <see cref="StockNavigationData"/>.
/// </summary>
public static class StockNavigation
{
    public const string Extension = ".nav";
    private const string Folder = "data/navcache";
    private const string Magic = "NFMWNAV1";

    // Hashed by NFMWorld.Library.csproj, so a cache baked by other navigation code is never used.
    // Sorted here because the order of the files differs between build systems.
    private static readonly string Fingerprint = HashText(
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

    /// <summary>Whether a cache file is what <see cref="Bake"/> would produce, without loading any content.</summary>
    public static bool IsCurrent(byte[] file, string stageText, string carsHash)
        => TryReadHeader(file, out var header, out _) && header == new Header(Fingerprint, HashText(stageText), carsHash);

    internal static NavCacheData? Find(string stagePath)
    {
        var vfs = TheVFS.VFS;
        var file = $"{Folder}/{stagePath}{Extension}";
        var text = $"data/stages/{stagePath}.txt";

        try
        {
            if (!vfs.FileExists(file) || !vfs.FileExists(text))
                return null;

            return Read(vfs.ReadAllBytes(file), vfs.ReadAllText(text));
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or TightPackSerializationException)
        {
            Logging.Warning($"Ignoring navigation cache '{file}': {ex.Message}");

            return null;
        }
    }

    /// <summary>The contents of a cache file, or null when it was baked from another stage text or other code.</summary>
    internal static NavCacheData? Read(byte[] file, string stageText)
    {
        if (!TryReadHeader(file, out var header, out var start)
            || header.Fingerprint != Fingerprint
            || header.Stage != HashText(stageText))
            return null;
        using var inflate = new DeflateStream(
            new MemoryStream(file, start, file.Length - start, writable: false),
            CompressionMode.Decompress
        );
        using var data = new MemoryStream();
        inflate.CopyTo(data);

        return TightPackSerializer.Deserialize<StockNavigationData>(data.GetBuffer().AsSpan(0, (int)data.Length))?.Unpack();
    }

    /// <summary>
    /// Builds a stage's cache file from the loaded stage parts and cars. Anything in the mounted cache
    /// that is still valid is kept, so a changed car only costs its own jump simulations.
    /// </summary>
    public static byte[] Bake(string id, string stageText, string carsHash)
    {
        var stage = new BackendStage(id, StageLoader.FromLines(id, stageText.Split('\n')), throwOnError: true);
        var navigation = stage.Navigation;
        navigation.WarmUpBlocking();
        var data = navigation.ExportCache()
                   ?? throw new InvalidDataException($"Stage '{id}' has too many navigation cells to cache.");
        data.Airchecks = AircheckBank.Bake(stage, navigation.BakedAirchecks);

        using var file = new MemoryStream();
        file.Write(Encoding.ASCII.GetBytes(new Header(Fingerprint, HashText(stageText), carsHash).ToString()));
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
            for (var n = 0; n < Runs[i + 3]; n++)
                Data.Cells.Add(new NavCacheCell { Cx = Runs[i + 1] + n, Cz = z, Supports = Supports[Runs[i + 2]] });
        }

        return Data;
    }
}
