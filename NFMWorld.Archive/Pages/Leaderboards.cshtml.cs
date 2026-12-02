using System.Globalization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NFMWorld.Archive.Data;
using NFMWorldLibrary;
using NFMWorldLibrary.Files;

namespace NFMWorld.Archive.Pages;

public sealed class LeaderboardsModel(
    ArchiveDbContext db,
    ArchiveOptions options,
    AssetThumbnails thumbnails,
    TimeTrialStageTitles stageTitles
)
    : ArchivePageModel(db)
{
    public sealed record StageGroup(string Hash, string Name, string? Collection, int Count);

    public sealed record CarOption(string Hash, string Name);

    private const int BoardLimit = 100;
    private IReadOnlyDictionary<string, string> _carNames = new Dictionary<string, string>();

    [BindProperty(SupportsGet = true)] public string? StageHash { get; set; }
    [BindProperty(SupportsGet = true)] public string? CarHash { get; set; }
    [BindProperty(SupportsGet = true)] public string? Query { get; set; }

    public IReadOnlyList<StageGroup> Stages { get; private set; } = [];
    public IReadOnlyList<CarOption> Cars { get; private set; } = [];
    public StageGroup? SelectedStage => Stages.FirstOrDefault(stage => stage.Hash == StageHash);
    public string? StageThumbnailUrl { get; private set; }
    public string? StagePreviewUrl { get; private set; }
    public int RankedDrivers { get; private set; }
    public IReadOnlyList<TimeTrial> Entries { get; private set; } = [];
    public IReadOnlyList<TimeTrial> OutdatedEntries { get; private set; } = [];
    public TimeTrial? PersonalBest { get; private set; }

    [TempData] public string? ModerationMessage { get; set; }

    public string CarName(TimeTrial entry)
        => _carNames.GetValueOrDefault(entry.CarHash) ?? ReadableName(entry.CarName);

    public static string FormatTime(int ticks)
    {
        var time = TimeSpan.FromSeconds(ticks / (double)Physics.TargetTps);

        return time.ToString(time.TotalHours >= 1 ? @"h\:mm\:ss\.fff" : @"m\:ss\.fff", CultureInfo.InvariantCulture);
    }

    public async Task<IActionResult> OnGetAsync()
    {
        var account = await ResolveAccountAsync();
        var ct = HttpContext.RequestAborted;
        Query = Query?.Trim();
        StageHash = StageHash?.Trim().ToLowerInvariant();
        CarHash = CarHash?.Trim().ToLowerInvariant();

        var trials = Db.TimeTrials.AsNoTracking().Where(t => t.IsValid);
        var assets = Db.Assets.Listed().AsNoTracking();
        var stock = Db.StockAssets.AsNoTracking().Where(asset => asset.IsListed);
        string[] matchingStageHashes = [];

        if (Query is { Length: > 0 })
        {
            var pattern = "%" + Sql.LikeEscape(Query) + "%";
            matchingStageHashes = await trials.Where(t => EF.Functions.Like(t.StageName, pattern, "\\")
                                                          || EF.Functions.Like(t.CarName, pattern, "\\")
                                                          || EF.Functions.Like(t.User.Username, pattern, "\\")
                                                          || assets.Any(
                                                              a => (a.Type == AssetType.Stage && a.ContentHash == t.StageHash
                                                                    || a.Type == AssetType.Car && a.ContentHash == t.CarHash)
                                                                   && EF.Functions.Like(a.Name, pattern, "\\")
                                                   )
                                                          || stock.Any(
                                                              a => (a.Type == AssetType.Stage && a.ContentHash == t.StageHash
                                                                    || a.Type == AssetType.Car && a.ContentHash == t.CarHash)
                                                                   && EF.Functions.Like(a.Name, pattern, "\\")
                                                   )
            ).Select(t => t.StageHash).Distinct().ToArrayAsync(ct);
        }

        var stageRows = await trials
            .GroupBy(t => t.StageHash)
            .Select(
                g => new
                {
                    Hash = g.Key, StoredName = g.Min(t => t.StageName)!, Count = g.Count(), LastReplay = g.Max(t => t.Id)
                }
            )
            .OrderByDescending(stage => stage.Hash == StageHash)
            .ThenByDescending(stage => matchingStageHashes.Contains(stage.Hash))
            .ThenBy(stage => stage.StoredName)
            .ThenBy(stage => stage.Hash)
            .Take(500)
            .ToListAsync(ct);

        if (stageRows.Count == 0)

            return Page();

        var stageHashes = stageRows.Select(stage => stage.Hash).ToArray();
        var stageAssets = (await assets.Where(a => a.Type == AssetType.Stage && stageHashes.Contains(a.ContentHash))
            .OrderByDescending(a => a.Id).ToListAsync(ct))
            .DistinctBy(a => a.ContentHash)
            .ToDictionary(a => a.ContentHash);
        var stockStages = await stock.Where(a => a.Type == AssetType.Stage && stageHashes.Contains(a.ContentHash))
            .ToDictionaryAsync(a => a.ContentHash, ct);
        var knownTitles = stageRows.ToDictionary(stage => stage.Hash, stage =>
            {
                var title = stageAssets.GetValueOrDefault(stage.Hash)?.Name ?? stockStages.GetValueOrDefault(stage.Hash)?.Name;

                return !string.IsNullOrWhiteSpace(title) && !title.Equals(stage.StoredName, StringComparison.OrdinalIgnoreCase)
                ? title : TimeTrialStageTitles.ShippedTitle(stage.StoredName);
            }
        );
        var unnamedReplayIds = stageRows.Where(stage => knownTitles[stage.Hash] is null).Select(stage => stage.LastReplay)
            .ToArray();
        var recoveredTitles = unnamedReplayIds.Length == 0 ? [] : await stageTitles.FromReplaysAsync(
            await trials.Where(t => unnamedReplayIds.Contains(t.Id)).ToDictionaryAsync(t => t.Id, t => t.StoragePath, ct),
            ct
        );

        Stages = stageRows.Select(stage =>
            {
                var asset = stageAssets.GetValueOrDefault(stage.Hash);
                var builtin = stockStages.GetValueOrDefault(stage.Hash);
                var identity = builtin?.GameId ?? stage.StoredName;
                var slash = identity.IndexOf('/');
                var collection = asset is not null || identity.StartsWith("archive/", StringComparison.OrdinalIgnoreCase)
                    ? "Archive"
                    : slash > 0 ? identity[..slash].ToUpperInvariant() : null;

                var name = knownTitles[stage.Hash] ?? recoveredTitles.GetValueOrDefault(stage.LastReplay)
                           ?? ReadableName(identity);

                return new StageGroup(stage.Hash, name, collection, stage.Count);
            }
        )
            .Where(stage => string.IsNullOrEmpty(Query) || matchingStageHashes.Contains(stage.Hash)
                            || stage.Name.Contains(Query, StringComparison.OrdinalIgnoreCase)
            )
            .OrderBy(stage => stage.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(stage => stage.Collection, StringComparer.OrdinalIgnoreCase)
            .ThenBy(stage => stage.Hash, StringComparer.Ordinal)
            .ToArray();

        if (Stages.Count == 0)

            return Page();

        StageHash = SelectedStage?.Hash ?? Stages[0].Hash;

        if (stageAssets.TryGetValue(StageHash, out var selectedAsset))
        {
            StageThumbnailUrl = thumbnails.Url(selectedAsset);
            StagePreviewUrl = AssetPreview.Url(options, AssetType.Stage, selectedAsset.ContentHash);
        }

        var stageTrials = trials.Where(t => t.StageHash == StageHash);
        var carRows = await stageTrials
            .GroupBy(t => t.CarHash)
            .Select(g => new { Hash = g.Key, StoredName = g.Min(t => t.CarName)! })
            .ToListAsync(ct);
        var carHashes = carRows.Select(car => car.Hash).ToArray();
        var carUploads = await assets.Where(a => a.Type == AssetType.Car && carHashes.Contains(a.ContentHash))
            .OrderByDescending(a => a.Id).Select(a => new { a.ContentHash, a.Name }).ToListAsync(ct);
        var stockCars = await stock.Where(a => a.Type == AssetType.Car && carHashes.Contains(a.ContentHash))
            .ToDictionaryAsync(a => a.ContentHash, a => a.Name, ct);
        var carUploadNames = carUploads.DistinctBy(a => a.ContentHash).ToDictionary(a => a.ContentHash, a => a.Name);
        Cars = carRows.Select(car => new CarOption(
            car.Hash,
                DisplayName(car.StoredName, carUploadNames.GetValueOrDefault(car.Hash) ?? stockCars.GetValueOrDefault(car.Hash))
        )
        )
            .OrderBy(car => car.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(car => car.Hash, StringComparer.Ordinal)
            .ToArray();
        _carNames = Cars.ToDictionary(car => car.Hash, car => car.Name);

        if (CarHash is not null && !_carNames.ContainsKey(CarHash))
            CarHash = null;

        var selectedTrials = CarHash is { } carHash ? stageTrials.Where(t => t.CarHash == carHash) : stageTrials;
        var current = selectedTrials.Where(t => t.ReplayVersion == SavedTimeTrial.CURRENT_VERSION);

        // Equal times across cars use the earlier entry so each driver has one stable row.
        var ranked = CarHash is null
            ? current.Where(t => !current.Any(other => other.UserId == t.UserId
                                                       && (other.TotalTicks < t.TotalTicks || other.TotalTicks == t.TotalTicks
                                                           && other.Id < t.Id)
            )
            )
            : current;

        RankedDrivers = await current.Select(t => t.UserId).Distinct().CountAsync(ct);
        Entries = await ranked.Include(t => t.User).OrderBy(t => t.TotalTicks).ThenBy(t => t.Id)
            .Take(BoardLimit).ToListAsync(ct);
        OutdatedEntries = await selectedTrials.Where(t => t.ReplayVersion != SavedTimeTrial.CURRENT_VERSION)
            .Include(t => t.User).OrderBy(t => t.TotalTicks).ThenBy(t => t.Id)
            .Take(BoardLimit).ToListAsync(ct);

        if (account is not null)
        {
            PersonalBest = Entries.FirstOrDefault(entry => entry.UserId == account.Id);
            if (PersonalBest is null && Entries.Count == BoardLimit && RankedDrivers > BoardLimit)
                PersonalBest = await ranked.FirstOrDefaultAsync(entry => entry.UserId == account.Id, ct);
        }

        return Page();
    }

    private static string DisplayName(string identity, string? title)
        => string.IsNullOrWhiteSpace(title) || title.Equals(identity, StringComparison.OrdinalIgnoreCase)
            ? ReadableName(identity) : title;

    private static string ReadableName(string identity)
    {
        if (identity.StartsWith("archive/", StringComparison.OrdinalIgnoreCase))

            return "Unnamed upload";

        var name = identity[(identity.LastIndexOf('/') + 1)..];
        var separator = name.IndexOf('_');
        if (separator > 0 && name.AsSpan(0, separator).IndexOfAnyExceptInRange('0', '9') < 0)
            name = name[(separator + 1)..];

        return CultureInfo.InvariantCulture.TextInfo.ToTitleCase(name.Replace('_', ' ').Replace('-', ' '));
    }
}
