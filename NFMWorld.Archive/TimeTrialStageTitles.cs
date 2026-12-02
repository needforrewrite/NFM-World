using System.Text.Json;
using Microsoft.Extensions.Caching.Memory;
using NFMWorld.Archive.Validation;
using NFMWorld.PhysicsFS;
using NFMWorldLibrary.Multiplayer;
using NFMWorldLibrary.Radpack;
using NFMWorldLibrary.Util;

namespace NFMWorld.Archive;

public sealed class TimeTrialStageTitles(FileStorage storage, ValidatorRunner validator, IMemoryCache cache)
{
    private static readonly VirtualFS ShippedContent = CreateShippedContent();

    public static string? ShippedTitle(string identity)
    {
        if (RadpackReader.IsArchiveId(identity) || !MultiplayerContentPolicy.IsStockStage(identity))

            return null;

        var path = $"data/stages/{identity}.txt";

        return ShippedContent.FileExists(path) ? MenuPreferences.GetStageName(ShippedContent, path) : null;
    }

    public async Task<Dictionary<int, string>> FromReplaysAsync(
        IReadOnlyDictionary<int, string> replays,
        CancellationToken ct
    )
    {
        var titles = new Dictionary<int, string>();
        var pending = new List<KeyValuePair<int, string>>();

        foreach (var replay in replays)
        {
            if (cache.TryGetValue((typeof(TimeTrialStageTitles), replay.Value), out string? title))
            {
                if (!string.IsNullOrWhiteSpace(title))
                    titles.Add(replay.Key, title);
            }
            else if (storage.Exists(replay.Value))
            {
                pending.Add(replay);
            }
        }

        foreach (var batch in pending.Chunk(32))
        {
            var result = await validator.RunAsync(
                "tt-stage-titles",
                batch.Select(replay => Path.Combine(storage.Root, replay.Value)).ToArray(),
                ct
            );
            var names = result.Ok && result.Output is { } output && output.TryGetProperty("titles", out var values)
                ? values.Deserialize<string?[]>() : null;

            for (var i = 0; i < batch.Length; i++)
            {
                var name = names?.ElementAtOrDefault(i)?.Trim();
                if (!string.IsNullOrWhiteSpace(name))
                    titles.Add(batch[i].Key, name);

                cache.Set(
                    (typeof(TimeTrialStageTitles), batch[i].Value),
                    name,
                    string.IsNullOrWhiteSpace(name) ? TimeSpan.FromMinutes(2) : TimeSpan.FromHours(6)
                );
            }
        }

        return titles;
    }

    private static VirtualFS CreateShippedContent()
    {
        var fs = new VirtualFS();
        fs.MountDirectory(AppContext.BaseDirectory);

        return fs;
    }
}
