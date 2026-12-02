using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NFMWorld.Archive.Data;
using NFMWorldLibrary.Files;

namespace NFMWorld.Archive.Pages;

/// <summary>
/// The public time-trial browser. A stage is the first choice, then the car board within it:
/// a run only competes against the same car, so that pair is what a leaderboard is.
/// </summary>
public sealed class LeaderboardsModel(ArchiveDbContext db) : ArchivePageModel(db)
{
    public sealed record StageGroup(string Hash, string Name, int Count, int BestTicks);

    public sealed record CarBoard(string Hash, string Name, int Count, int BestTicks);

    [BindProperty(SupportsGet = true)] public string? StageHash { get; set; }
    [BindProperty(SupportsGet = true)] public string? CarHash { get; set; }
    [BindProperty(SupportsGet = true)] public string? Query { get; set; }

    public IReadOnlyList<StageGroup> Stages { get; private set; } = [];
    public IReadOnlyList<CarBoard> Cars { get; private set; } = [];

    public StageGroup? SelectedStage => Stages.FirstOrDefault(stage => stage.Hash == StageHash);
    public CarBoard? SelectedCar => Cars.FirstOrDefault(car => car.Hash == CarHash);

    /// <summary>Ranked current-version times for the selected stage and car.</summary>
    public IReadOnlyList<TimeTrial> Entries { get; private set; } = [];

    /// <summary>Replays recorded under older physics: listed for watching, never ranked.</summary>
    public IReadOnlyList<TimeTrial> OutdatedEntries { get; private set; } = [];

    [TempData] public string? ModerationMessage { get; set; }

    public async Task<IActionResult> OnGetAsync()
    {
        var account = await ResolveAccountAsync();
        Query = Query?.Trim();

        var baseQuery = Db.TimeTrials.Where(t => t.IsValid);

        if (Query is { Length: > 0 })
        {
            var pattern = "%" + Sql.LikeEscape(Query) + "%";
            baseQuery = baseQuery.Where(t => EF.Functions.Like(t.StageName, pattern, "\\")
                                             || EF.Functions.Like(t.CarName, pattern, "\\")
                                             || EF.Functions.Like(t.User.Username, pattern, "\\")
            );
        }

        // Grouping in SQL keeps the stage list independent of how many runs a stage has.
        var stageRows = await baseQuery
            .GroupBy(t => t.StageHash)
            .Select(g => new
                {
                    Hash = g.Key,
                    Name = g.Min(t => t.StageName),
                    Count = g.Count(),
                    BestTicks = g.Min(t => t.TotalTicks)
                }
            )
            .OrderBy(stage => stage.Name)
            .Take(500)
            .ToListAsync(HttpContext.RequestAborted);

        var stageNames = await AssetNamesAsync(
            stageRows.Select(stage => stage.Hash),
            AssetType.Stage,
            HttpContext.RequestAborted
        );

        Stages = stageRows
            .Select(
                stage => new StageGroup(stage.Hash, DisplayName(stage.Hash, stage.Name, stageNames), stage.Count, stage
                    .BestTicks
                )
            )
            .ToList();

        if (Stages.Count == 0)

            return Page();

        StageHash = Stages.Any(stage => stage.Hash == StageHash)
            ? StageHash
            : Stages[0].Hash;
        StageHash = StageHash!.ToLowerInvariant();

        var carRows = await Db.TimeTrials
            .Where(t => t.IsValid && t.StageHash == StageHash)
            .GroupBy(t => t.CarHash)
            .Select(g => new
                {
                    Hash = g.Key,
                    Name = g.Min(t => t.CarName),
                    Count = g.Count(),
                    BestTicks = g.Min(t => t.TotalTicks)
                }
            )
            .OrderBy(car => car.Name)
            .Take(200)
            .ToListAsync(HttpContext.RequestAborted);

        var carNames = await AssetNamesAsync(
            carRows.Select(car => car.Hash),
            AssetType.Car,
            HttpContext.RequestAborted
        );

        Cars = carRows
            .Select(car => new CarBoard(car.Hash, DisplayName(car.Hash, car.Name, carNames), car.Count, car.BestTicks))
            .ToList();

        if (Cars.Count == 0)

            return Page();

        CarHash = Cars.Any(car => car.Hash == CarHash) ? CarHash : Cars[0].Hash;
        CarHash = CarHash!.ToLowerInvariant();

        var board = Db.TimeTrials
            .Include(t => t.User)
            .Where(t => t.IsValid && t.StageHash == StageHash && t.CarHash == CarHash)
            .OrderBy(t => t.TotalTicks);

        // Current replays are rankable; outdated ones are still watchable but never placed.
        Entries = await board
            .Where(t => t.ReplayVersion == SavedTimeTrial.CURRENT_VERSION)
            .Take(100)
            .ToListAsync(HttpContext.RequestAborted);
        OutdatedEntries = await board
            .Where(t => t.ReplayVersion != SavedTimeTrial.CURRENT_VERSION)
            .Take(100)
            .ToListAsync(HttpContext.RequestAborted);

        if (account is not null)

            ViewData["PersonalBest"] = Entries.FirstOrDefault(entry => entry.UserId == account.Id);

        return Page();
    }

    /// <summary>The upload's own name; archive references are not names a player chose.</summary>
    private static string DisplayName(string hash, string storedName, IReadOnlyDictionary<string, string> names)
        => names.TryGetValue(hash, out var name) && !string.IsNullOrWhiteSpace(name) ? name
            : storedName.StartsWith("archive/", StringComparison.OrdinalIgnoreCase) ? "Unnamed upload"
            : storedName;

    private async Task<IReadOnlyDictionary<string, string>> AssetNamesAsync(
        IEnumerable<string> hashes,
        AssetType type,
        CancellationToken ct
    )
    {
        var wanted = hashes.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

        if (wanted.Length == 0)

            return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        var rows = await Db.Assets
            .Where(asset => asset.Type == type && wanted.Contains(asset.ContentHash))
            .Select(asset => new { asset.ContentHash, asset.Name })
            .ToListAsync(ct);

        return rows.ToDictionary(row => row.ContentHash, row => row.Name, StringComparer.OrdinalIgnoreCase);
    }
}
