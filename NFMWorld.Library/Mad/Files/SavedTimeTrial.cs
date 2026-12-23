using Maxine.Extensions;
using TightPack;
using NFMWorld.PluginSystem;
using NFMWorldLibrary.Backend;
using NFMWorldLibrary.Content;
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
    /// 18 was supposed to be for when the internal ends of joined halfpipes don't stop your car, but we decided it wouldnt impact replays as much.
    /// Serialization-only layout changes (BitFlags tolerance, CarFrame wheel angles) are migrated on load
    /// by TimeTrialFormatMigration rather than bumping this.
    /// </summary>
    [PluginVisible] public const int CURRENT_VERSION = 17;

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
    public static bool IsOutdated(int version) => IsPlayable(version) && version != CURRENT_VERSION;

    [TightPackOrder(0), PluginVisible] public string CarName;
    [TightPackOrder(1), PluginVisible] public string StageName;
    [TightPackOrder(2), PluginVisible] public Demo.Demo DemoData;
    [TightPackOrder(3), PluginVisible] public Splits Splits;
    [TightPackOrder(4), PluginVisible] public int? Version; // New in version 1, defaults to 0
    [TightPackOrder(5), PluginVisible] public StageLoader? StageData; // New in version 2 
    [TightPackOrder(6), PluginVisible] public Rad3d? CarData; // New in version 2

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
                using var stream = VFS.OpenRead(fileName);
                using var sequence = stream.AsPooledReadOnlySequence();
                // A recording is untrusted input too: cap what it can expand to before parsing.
                var data = Deflate.Decompress(sequence.Sequence, RadpackLimits.MaxDecompressedBytes);
                var converted = TimeTrialFormatMigration.ConvertIfNeeded(data);
                var result = TightPackSerializer.Deserialize<SavedTimeTrial>(converted ?? data);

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
        var decompData = Deflate.Decompress(data.Span, RadpackLimits.MaxDecompressedBytes);
        var converted = TimeTrialFormatMigration.ConvertIfNeeded(decompData);

        return TightPackSerializer.Deserialize<SavedTimeTrial>(converted ?? decompData);
    }

    /// <summary>
    /// The same bytes <see cref="Save"/> writes, for a caller that holds the run in memory and
    /// must not depend on what is currently on disk.
    /// </summary>
    [PluginVisible]
    public byte[] ToBytes()
    {
        var body = TightPackSerializer.Serialize(this);

        return Deflate.Compress(body);
    }

    /// <summary>
    /// Hash of the recording's own bytes, so the same run offered twice — the local best and the
    /// player's own upload on the leaderboard — is recognised as one ghost.
    /// </summary>
    [PluginVisible]
    public string Digest() => ContentHashes.Of(ToBytes());

    [PluginVisible]
    public void Save()
    {
        // Through the VFS: the browser has no writable install directory, so the write root is the
        // in-memory filesystem there. The directory is implied by the path, so it needs no mount
        // of its own.
        using var fileStream = VFS.OpenWrite(GetPathName(CarName, StageName));
        var body = TightPackSerializer.Serialize(this);
        Deflate.Compress(body, fileStream.AsBufferWriter<byte>());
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
