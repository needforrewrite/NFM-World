using NFMWorldLibrary.Util;
using TightPack;

namespace NFMWorldLibrary.Files;

/// <summary>Race replays on this device. They are never uploaded.</summary>
public static class RaceReplayStore
{
    public const string Directory = "data/replays";
    private const string Pattern = "*.racereplay";

    private static readonly SerialWorkQueue Work = new();

    public readonly record struct Entry(string Path, RaceReplayHeader Header, bool Sealed);

    /// <summary>Writes the replay in the background. A failure is logged; the race it came from is over.</summary>
    public static Task Save(RaceReplay replay)
        => Work.Enqueue(() =>
            {
                var recorded = DateTimeOffset.FromUnixTimeMilliseconds(replay.Header.RecordedAtUnixMs).ToLocalTime();
                var path = $"{Directory}/race-{recorded:yyyyMMdd-HHmmss-fff}.racereplay";

                try
                {
                    var bytes = replay.ToBytes();
                    VFS.WriteAllBytesAtomic(path, bytes);
                    Logging.Info($"[Replay] Saved {path} ({bytes.Length / 1024} KB).");
                }
                catch (Exception ex)
                {
                    Logging.Warning($"[Replay] Could not save the race replay: {ex.Message}");
                }

                return true;
            }
        );

    /// <summary>Done when no replay is still being written.</summary>
    public static Task WhenIdle() => Work.WhenIdle();

    /// <summary>The newest replays, and how many files could not be read.</summary>
    public static (IReadOnlyList<Entry> Entries, int Malformed) List(int limit)
    {
        var entries = new List<Entry>();
        var malformed = 0;

        // The names start with the date. Keep scanning past corrupt files until the limit of
        // readable entries is reached, so a few damaged files cannot hide older valid ones.
        foreach (var file in VFS.EnumerateWriteFiles(Directory, Pattern)
            .OrderByDescending(file => file, StringComparer.Ordinal))
        {
            if (entries.Count >= limit)
                break;

            try
            {
                using var stream = VFS.OpenReadFromWriteRoot(file);
                var (header, isSealed) = RaceReplay.ReadHeader(stream);
                entries.Add(new Entry(file, header, isSealed));
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException or TightPackSerializationException)
            {
                Logging.Warning($"[Replay] Skipping unreadable race replay {file}: {ex.Message}");
                malformed++;
            }
        }

        return (entries, malformed);
    }

    public static bool IsRaceReplay(string path) => path.StartsWith(Directory + "/", StringComparison.Ordinal);

    public static RaceReplay Load(string path)
    {
        using var stream = VFS.OpenReadFromWriteRoot(path);
        var bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);

        return RaceReplay.Load(bytes);
    }

    public static Task Delete(string path)
        => Work.Enqueue(() => VFS.EnumerateWriteFiles(Directory, Pattern).Contains(path, StringComparer.Ordinal)
            ? VFS.DeleteWriteFile(path)
            : throw new InvalidOperationException("Only locally saved replays can be deleted."));
}
