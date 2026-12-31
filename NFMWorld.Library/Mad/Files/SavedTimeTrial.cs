using System.Buffers.Binary;
using TightPack;
using NFMWorld.PluginSystem;
using NFMWorldLibrary.Anticheat;
using NFMWorldLibrary.Backend;
using NFMWorldLibrary.Content;
using NFMWorldLibrary.Files.Demo;
using NFMWorldLibrary.Rad;
using NFMWorldLibrary.Radpack;
using NFMWorldLibrary.Util;

namespace NFMWorldLibrary.Files;

[TightPackable(GenerateType.CircularReference), PluginVisible]
public partial class SavedTimeTrial
{
    /// <summary>
    /// Bumped whenever physics or the file format changes. Only recordings at this version are
    /// ranked: an older one's inputs may no longer reproduce its frames. 11 starts a time-trial car
    /// on the stage grid instead of the world origin, so every earlier run is a different trajectory.
    /// 12 restores the fork's fixed-point rounding after the 2026-12-04 upstream merge drifted it by raw
    /// units, so a run recorded in that window may not reproduce. 13 stops scaling the initial
    /// roll/pitch kick of a stunt that touched the ground by the tick rate.
    /// 14 lets each takeoff earn a tabletop without cancelling the previous leg's opposite rotation.
    /// 15 uses an available start layout when the race count has no exact one, so a stage with only
    /// a 16-car grid still spawns a one-car race at its first slot instead of the stock grid.
    /// 16 restores NFMM's boost-wall collisions.
    /// 17 caps boost acceleration and resolves overlapping box contacts.
    /// 18 adds the ranked run a recording belongs to and the seed its stats were varied with. Physics
    /// without a seed is the same as in 17.
    /// 19 stops rounding from tilting and turning a car in the air that is level at 180 or on an axis.
    /// Serialization-only layout changes (BitFlags tolerance, CarFrame wheel angles) are migrated on load
    /// by TimeTrialFormatMigration rather than bumping this, and files in the zstd format carry a marker.
    /// </summary>
    [PluginVisible] public const int CURRENT_VERSION = 19;

    /// <summary>
    /// The oldest version whose inputs still reproduce on this build. Raise it with any physics change;
    /// a change to the file alone leaves it, so existing times stay on the boards.
    /// </summary>
    [PluginVisible] public const int OLDEST_RANKED_VERSION = 19;

    /// <summary>
    /// The oldest version this build can still read and play from its frames. 7 introduced the
    /// TightPack format; 8 only changed physics. Bump this with any change to the file layout.
    /// </summary>
    [PluginVisible] public const int OLDEST_PLAYABLE_VERSION = 7;

    /// <summary>Whether a recording of this version can be opened in the replay viewer.</summary>
    [PluginVisible]
    public static bool IsPlayable(int version) => version is >= OLDEST_PLAYABLE_VERSION and <= CURRENT_VERSION;

    /// <summary>Playable, but recorded under older physics: shown with a warning and never ranked.</summary>
    [PluginVisible]
    public static bool IsOutdated(int version) => IsPlayable(version) && !IsRanked(version);

    /// <summary>Whether a recording of this version still races and ranks under the current physics.</summary>
    [PluginVisible]
    public static bool IsRanked(int version) => version is >= OLDEST_RANKED_VERSION and <= CURRENT_VERSION;

    [TightPackOrder(0), PluginVisible] public string CarName;
    [TightPackOrder(1), PluginVisible] public string StageName;
    [TightPackOrder(2), PluginVisible] public Demo.Demo DemoData;
    [TightPackOrder(3), PluginVisible] public Splits Splits;
    [TightPackOrder(4), PluginVisible] public int? Version; // New in version 1, defaults to 0
    [TightPackOrder(5), PluginVisible] public StageLoader? StageData; // New in version 2 
    [TightPackOrder(6), PluginVisible] public Rad3d? CarData; // New in version 2

    /// <summary>The ranked run this was recorded on, and the seed its stats were varied with. New in version 18.</summary>
    [TightPackOrder(7), PluginVisible] public int? RunSeed;

    [TightPackOrder(8), PluginVisible] public string? RunId;

    /// <summary>Stored after the recording itself, so files without it still load.</summary>
    [TightPackIgnore, PluginVisible] public CarCosmetics? Cosmetics;

    public static string GetDirName(string carName, string stageName)
    {
        return new FileInfo(GetPathName(carName, stageName)).Directory?.FullName ?? "";
    }

    public static string GetPathName(string carName, string stageName)
    {
        return "data/tts/" + stageName.Replace("/", "++") + "++" + carName.Replace("/", "++") + ".timetrial";
    }

    public static string GetOldPathName(string carName, string stageName)
    {
        return "data/tts/" + stageName + "/" + carName + ".timetrial";
    }

    [PluginVisible]
    public static IEnumerable<(string stageName, string carName, string fileName)> GetTimeTrials()
    {
        foreach (var file in VFS.EnumerateFiles("data/tts", "*.timetrial", SearchOption.AllDirectories))
        {
            var tt = Load(file);

            if (tt != null)
            {
                yield return (tt.StageName, tt.CarName, file);
            }
        }
    }

    [TightPackConstructor]
    private SavedTimeTrial()
    {
        DemoData = new Demo.Demo
        {
            Ticks = []
        };
        Splits = new Splits
        {
            SplitTimes = []
        };
        Version = CURRENT_VERSION;
    }

    private SavedTimeTrial(string carName, string stageName) : this()
    {
        CarName = carName;
        StageName = stageName;
    }

    [PluginVisible]
    public SavedTimeTrial(string carName, string stageName, StageLoader stageData, Rad3d carData) : this(carName, stageName)
    {
        StageData = stageData;
        CarData = carData;
    }

    [PluginVisible]
    public static SavedTimeTrial? Load(string carName, string stageName)
    {
        return Load(GetPathName(carName, stageName)) ?? Load(GetOldPathName(carName, stageName));
    }

    [PluginVisible]
    public static SavedTimeTrial? Load(string fileName)
    {
        try
        {
            if (VFS.FileExists(fileName))
            {
                var file = VFS.ReadAllBytes(fileName);

                if (IsSealed(file))
                {
                    if (Load(file) is { } opened)
                        return opened;

                    Logging.Warning($"{fileName}: {SealedError}");

                    return null;
                }

                if (IsZstd(file))
                    return ParseZstd(file);

                // A recording is untrusted input too: cap what it can expand to before parsing.
                var data = Deflate.Decompress(file, RadpackLimits.MaxDecompressedBytes);
                var converted = TimeTrialFormatMigration.ConvertIfNeeded(data);
                var result = Parse(converted ?? data);

                if (converted is not null)
                {
                    try
                    {
                        VFS.WriteAllBytesAtomic(fileName, Deflate.Compress(converted));
                    }
                    catch (Exception ex)
                    {
                        Logging.Info($"Failed to rewrite migrated time trial {fileName}: {ex.Message}");
                    }
                }

                return result;
            }
            else
            {
                Logging.Info($"No timetrial file for {fileName} found.");
            }
        }
        catch (Exception ex)
        {
            Logging.Info($"Failed to load SavedTimeTrial for {fileName}: {ex}");
        }

        return null;
    }

    /// <summary>
    /// Loads from bytes, capping the decompressed size: this overload also reads uploads, whose
    /// compressed length says nothing about how far they expand.
    /// </summary>
    [PluginVisible]
    public static SavedTimeTrial? Load(ReadOnlyMemory<byte> data)
    {
        var plain = data.Span;

        if (IsSealed(plain))
        {
            if (Unseal(plain, AnticheatRuntime.Client.OpenReplay) is not { } opened)
                return null;
            plain = opened;
        }

        if (IsZstd(plain))
            return ParseZstd(plain);

        var body = Deflate.Decompress(plain, RadpackLimits.MaxDecompressedBytes);

        return Parse(TimeTrialFormatMigration.ConvertIfNeeded(body) ?? body);
    }

    public const string SealedError = "This recording can only be opened by an official build.";

    // In front of a recording an official build encrypted.
    private static ReadOnlySpan<byte> SealMarker => "NFMWTT2\0"u8;

    // In front of a plain recording, then the unpacked length and one zstd frame. Recordings from before
    // are a bare deflate stream, which cannot start with an N.
    private static ReadOnlySpan<byte> ZstdMarker => "NFMWTT3\0"u8;

    public static bool IsSealed(ReadOnlySpan<byte> data) => data.StartsWith(SealMarker);

    private static bool IsZstd(ReadOnlySpan<byte> data) => data.StartsWith(ZstdMarker);

    public delegate byte[]? ReplayOpener(ReadOnlySpan<byte> data);

    /// <summary>The plain recording, or null when it was changed or sealed with another key.</summary>
    public static byte[]? Unseal(ReadOnlySpan<byte> data, ReplayOpener open) => open(data[SealMarker.Length..]);

    /// <summary>The bytes to keep on disk and upload: encrypted by an official build, as they are otherwise.</summary>
    public static byte[] Protect(byte[] plain)
        => AnticheatRuntime.Client is { Available: true } guard ? [.. SealMarker, .. guard.SealReplay(plain)] : plain;

    private static SavedTimeTrial? ParseZstd(ReadOnlySpan<byte> file)
    {
        file = file[ZstdMarker.Length..];
        var length = BinaryPrimitives.ReadInt32LittleEndian(file);

        if (length is < 0 or > RadpackLimits.MaxDecompressedBytes)
            throw new InvalidDataException($"Recording of {length} bytes exceeds the limit.");

        ReadOnlySpan<byte> body = Zstd.Decompress(file[sizeof(int)..], length);
        RecordedFrames? frames = null;
        var read = TightPackSerializer.Deserialize(body, ref frames);
        var replay = Parse(body[read..]);
        if (replay is not null)
            replay.DemoData = new Demo.Demo { Ticks = frames?.ToTicks() ?? [] };

        return replay;
    }

    private static SavedTimeTrial? Parse(ReadOnlySpan<byte> data)
    {
        SavedTimeTrial? replay = null;
        var read = TightPackSerializer.Deserialize(data, ref replay);
        if (replay is not null && read < data.Length)
            replay.Cosmetics = CarCosmetics.Normalize(
                TightPackSerializer.Deserialize<CarCosmetics>(data[read..])
            );

        return replay;
    }

    /// <summary>The frames, then the rest of the recording, then its cosmetics if it has any.</summary>
    private byte[] SerializeBody()
    {
        var recording = (SavedTimeTrial)MemberwiseClone();
        recording.DemoData = new Demo.Demo();

        // The running stage shares this loader, so packaged data is dropped from a copy.
        if (StageData is { } stage && (stage.EmbeddedMusic is not null || stage.NavigationCache is not null))
        {
            recording.StageData = stage.CopyForPackaging();
            recording.StageData.EmbeddedMusic = null;
            recording.StageData.NavigationCache = null;
        }

        return
        [
            .. TightPackSerializer.Serialize(RecordedFrames.From(DemoData.Ticks)),
            .. TightPackSerializer.Serialize(recording),
            .. Cosmetics is null ? [] : TightPackSerializer.Serialize(Cosmetics),
        ];
    }

    /// <summary>
    /// The plain recording. <see cref="Save"/> writes these bytes through <see cref="Protect"/>.
    /// </summary>
    [PluginVisible]
    public byte[] ToBytes()
    {
        var body = SerializeBody();
        Span<byte> length = stackalloc byte[sizeof(int)];
        BinaryPrimitives.WriteInt32LittleEndian(length, body.Length);

        return [.. ZstdMarker, .. length, .. Zstd.Compress(body, CompressionLevel)];
    }

    // The web build saves on the thread that draws; 12 takes a tenth of the time for 5% more bytes.
    private static int CompressionLevel => OperatingSystem.IsBrowser() ? 12 : 19;

    /// <summary>
    /// Hash of what the recording holds, so the same run offered twice — the local best and the
    /// player's own upload on the leaderboard — is recognised as one ghost, whatever compressed it.
    /// </summary>
    [PluginVisible]
    public string Digest() => ContentHashes.Of(SerializeBody());

    [PluginVisible]
    public void Save()
    {
        // Through the VFS: the browser has no writable install directory, so the write root is the
        // in-memory filesystem there. The directory is implied by the path, so it needs no mount
        // of its own.
        using var fileStream = VFS.OpenWrite(GetPathName(CarName, StageName));
        fileStream.Write(Protect(ToBytes()));
    }

    [PluginVisible]
    public bool IsFasterThan(SavedTimeTrial other)
    {
        var ticks = DemoData.Ticks.Count;

        return ticks > 0 && (other.DemoData.Ticks.Count == 0 || ticks < other.DemoData.Ticks.Count);
    }

    [PluginVisible]
    public void RecordTick(BackendCar car)
    {
        CarFrame entry = CarFrame.Create(car);
        DemoData.AddEntry(entry);
    }

    /// <summary>How many ticks the recorded run lasted.</summary>
    [PluginVisible]
    public int TickCount => DemoData.Ticks.Count;

    /// <summary>How many checkpoint splits the recording carries.</summary>
    [PluginVisible]
    public int SplitCount => Splits.SplitTimes.Count;

    /// <summary>One checkpoint split in milliseconds, or 0 when the recording has no such split.</summary>
    [PluginVisible]
    public long GetSplit(int index)
        => index >= 0 && index < Splits.SplitTimes.Count ? Splits.SplitTimes[index] : 0;

    [PluginVisible]
    public (bool Up, bool Down, bool Left, bool Right, bool Handb)? GetTick(int tick)
    {
        if (tick >= DemoData.Ticks.Count)
            return null;
        var tickData = DemoData.GetEntry(tick);

        return (tickData.TheBitFlags.Up, tickData.TheBitFlags.Down, tickData.TheBitFlags.Left, tickData.TheBitFlags.Right,
            tickData.TheBitFlags.Handb);
    }

    [PluginVisible]
    public void RecordSplit(long elapsed)
    {
        Splits.SplitTimes.Add(elapsed);
    }

    [PluginVisible]
    public long GetSplitDiff(SavedTimeTrial other, int sample)
    {
        return Splits.SplitTimes[sample] - other.Splits.SplitTimes[sample];
    }

    [PluginVisible]
    public long GetLapTime(int checkpointsInLap, int lap)
    {
        if (checkpointsInLap <= 0)
            return 0;
        int startIndex = lap * checkpointsInLap;
        int endIndex = startIndex + checkpointsInLap;

        if (startIndex >= Splits.SplitTimes.Count)
            return 0;

        long startTime = startIndex == 0 ? 0 : Splits.SplitTimes[startIndex - 1];
        long endTime = endIndex - 1 < Splits.SplitTimes.Count ? Splits.SplitTimes[endIndex - 1] : Splits.SplitTimes[^1];

        return endTime - startTime;
    }
}
