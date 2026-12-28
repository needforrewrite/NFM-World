using System.Diagnostics;
using NFMWorld.DriverInterface.DriverInterface;

namespace NFMWorldLibrary.Navigation;

/// <summary>
/// Build-time only: bakes the navigation cache of every shipped text stage that is not already current.
/// Each stage bakes in its own process, because the simulation keeps static per-stage state.
/// </summary>
public static class StockNavigationBaker
{
    /// <param name="self">Arguments that make <c>dotnet</c> call this method again.</param>
    /// <param name="args">The NFMWorld.Library directory; for a single stage also its id and the hash of the cars.</param>
    public static int Run(string[] self, string[] args)
    {
        var root = Path.GetFullPath(args[0]);

        if (args.Length == 3)
        {
            BakeStage(root, args[1], args[2]);

            return 0;
        }

        var stages = Path.Combine(root, "data", "stages");
        var output = Path.Combine(root, "data", "navcache");
        var cars = StockNavigation.HashText(
            string.Concat(
                Directory.EnumerateFiles(Path.Combine(root, "data", "models", "nfmm", "cars"), "*.rad")
                    .Order(StringComparer.Ordinal)
                    .Select(file => Path.GetFileName(file) + "\n" + File.ReadAllText(file))
            )
        );
        var ids = Directory.EnumerateFiles(stages, "*.txt", SearchOption.AllDirectories)
            .Select(file => Id(stages, file))
            .Where(id => !id.StartsWith("user/", StringComparison.OrdinalIgnoreCase))
            .ToHashSet(StringComparer.Ordinal);

        if (Directory.Exists(output))
        {
            foreach (var file in Directory.EnumerateFiles(output, "*" + StockNavigation.Extension, SearchOption.AllDirectories))
                if (!ids.Contains(Id(output, file)))
                    File.Delete(file);
        }

        var stale = ids.Where(id => !File.Exists(CacheFile(root, id))
                                    || !StockNavigation.IsCurrent(
                                        File.ReadAllBytes(CacheFile(root, id)),
                                        StageText(root, id),
                                        cars
                                    )
        )
            .ToArray();
        var failed = 0;

        Parallel.ForEach(
            stale,
            new ParallelOptions { MaxDegreeOfParallelism = Environment.ProcessorCount },
            id =>
            {
                var clock = Stopwatch.StartNew();
                using var child = Process.Start(
                    new ProcessStartInfo("dotnet", [..self, root, id, cars])
                    {
                        RedirectStandardOutput = true, RedirectStandardError = true
                    }
                )!;
                var error = child.StandardError.ReadToEndAsync();
                child.StandardOutput.ReadToEnd();
                child.WaitForExit();

                if (child.ExitCode == 0)
                {
                    Console.WriteLine($"navcache: baked {id} in {clock.Elapsed.TotalSeconds:F1} s");

                    return;
                }

                Interlocked.Increment(ref failed);
                Console.Error.WriteLine($"navcache: error : could not bake {id}\n{error.Result}");
            }
        );
        Console.WriteLine($"navcache: {stale.Length - failed} baked, {ids.Count - stale.Length} current, {failed} failed");

        return failed == 0 ? 0 : 1;
    }

    private static void BakeStage(string root, string id, string cars)
    {
        IBackend.Backend = new ServerBackend();
        TheVFS.VFS.MountDirectory(root);
        BackendGameSparker.LoadStockModels();

        var file = CacheFile(root, id);
        var bytes = StockNavigation.Bake(id, StageText(root, id), cars);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllBytes(file + ".tmp", bytes);
        File.Move(file + ".tmp", file, true);
    }

    private static string Id(string folder, string file)
        => Path.ChangeExtension(Path.GetRelativePath(folder, file), null).Replace('\\', '/');

    private static string StageText(string root, string id) => File.ReadAllText(
        Path.Combine(
            root,
            "data",
            "stages",
            id
            + ".txt"
        )
    );

    private static string CacheFile(string root, string id)
        => Path.Combine(root, "data", "navcache", id + StockNavigation.Extension);
}
