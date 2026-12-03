using System.Globalization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using NFMWorld.Archive.Data;
using NFMWorldLibrary;
using NFMWorldLibrary.Files;
using NFMWorldLibrary.Radpack;

namespace NFMWorld.Archive.Pages;

public sealed class LeaderboardsModel(
    ArchiveDbContext db,
    TimeTrialStageTitles stageTitles,
    FileStorage storage,
    IMemoryCache cache
)
    : ArchivePageModel(db)
{
    public sealed record StageGroup(string Hash, string Name, string? Collection, int Count);

    public sealed record CarBoard(string Key, string Name, string[] CarHashes, string? StockCollection);

    private const int BoardLimit = 100;
    private IReadOnlyDictionary<string, string> _carNames = new Dictionary<string, string>();

    [BindProperty(SupportsGet = true)] public string? StageHash { get; set; }
    [BindProperty(SupportsGet = true)] public string? CarHash { get; set; }
    [BindProperty(SupportsGet = true)] public string? Board { get; set; }
    [BindProperty(SupportsGet = true)] public string? Query { get; set; }

    public IReadOnlyList<StageGroup> Stages { get; private set; } = [];
    public IReadOnlyList<CarBoard> CarCategories { get; private set; } = [];
    public IReadOnlyList<CarBoard> Cars { get; private set; } = [];
    public StageGroup? SelectedStage => Stages.FirstOrDefault(stage => stage.Hash == StageHash);

    /// <summary>The archive upload backing the selected stage, so the hero can link to its page.</summary>
    public int? StageAssetId { get; private set; }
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
        var knownTitles = stageRows.ToDictionary(
            stage => stage.Hash,
            stage =>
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

                var name = knownTitles[stage.Hash]
                           ?? recoveredTitles.GetValueOrDefault(stage.LastReplay)
                           ?? ReadableName(identity);

                return new StageGroup(stage.Hash, name, collection, stage.Count);
            }
        )
            .Where(stage => string.IsNullOrEmpty(Query)
                            || matchingStageHashes.Contains(stage.Hash)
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
            StageAssetId = selectedAsset.Id;

        var stageTrials = trials.Where(t => t.StageHash == StageHash);
        var carRows = await stageTrials
            .GroupBy(t => t.CarHash)
            .Select(g => new
            {
                Hash = g.Key,
                StoredName = g.Min(t => t.CarName)!,
                HasRankedRuns = g.Any(t => t.ReplayVersion == SavedTimeTrial.CURRENT_VERSION)
            })
            .ToListAsync(ct);

        if (carRows.Count == 0)
            return Page();

        var carHashes = carRows.Select(car => car.Hash).ToArray();
        var carUploads = await assets.Where(a => a.Type == AssetType.Car && carHashes.Contains(a.ContentHash))
            .OrderByDescending(a => a.Id).Select(a => new { a.ContentHash, a.Name }).ToListAsync(ct);
        var stockCars = await stock.Where(a => a.Type == AssetType.Car && carHashes.Contains(a.ContentHash))
            .ToDictionaryAsync(a => a.ContentHash, ct);
        var carUploadNames = carUploads.DistinctBy(a => a.ContentHash).ToDictionary(a => a.ContentHash, a => a.Name);
        var stockCollections = stockCars.Values.ToDictionary(car => car.ContentHash, car => StockCollectionName(car.GameId));
        var classMembers = new List<(string Collection, string Class, string Hash)>();

        foreach (var car in stockCars.Values)
        {
            var collection = stockCollections[car.ContentHash];
            if (collection is not null && await StockCarClassAsync(car, collection, ct) is { } carClass)
                classMembers.Add((collection, carClass, car.ContentHash));
        }

        CarCategories = classMembers.GroupBy(car => (car.Collection, car.Class))
            .Select(group => new CarBoard(
                    $"stock:{group.Key.Collection}:{group.Key.Class}",
                    $"{group.Key.Collection} · Class {group.Key.Class}",
                    group.Select(car => car.Hash).ToArray(),
                    group.Key.Collection
                )
            )
            .OrderBy(category => category.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        Cars = carRows.Select(car => new CarBoard(
                $"car:{car.Hash}",
                DisplayName(
                    car.StoredName,
                    carUploadNames.GetValueOrDefault(car.Hash) ?? stockCars.GetValueOrDefault(car.Hash)?.Name
                ),
                [car.Hash],
                stockCollections.GetValueOrDefault(car.Hash)
            )
        )
            .OrderBy(car => car.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(car => car.Key, StringComparer.Ordinal)
            .ToArray();
        _carNames = Cars.ToDictionary(car => car.CarHashes[0], car => car.Name);

        var rankedCarHashes = carRows.Where(car => car.HasRankedRuns).Select(car => car.Hash).ToHashSet();
        var boards = CarCategories.Concat(Cars);
        var requestedBoard = Board?.Trim() ?? (CarHash is null ? null : $"car:{CarHash}");
        var selectedBoard = boards.FirstOrDefault(board => board.Key.Equals(requestedBoard, StringComparison.OrdinalIgnoreCase))
                            ?? boards.OrderByDescending(board => board.CarHashes.Any(rankedCarHashes.Contains))
            .ThenByDescending(board => board.StockCollection == "NFMM")
            .ThenByDescending(board => board.StockCollection is not null)
            .ThenBy(board => board.Key.StartsWith("car:", StringComparison.Ordinal))
            .First();
        Board = selectedBoard.Key;
        CarHash = Board.StartsWith("car:", StringComparison.Ordinal) ? selectedBoard.CarHashes[0] : null;

        var selectedHashes = selectedBoard.CarHashes;
        var selectedTrials = selectedHashes.Length == 1
            ? stageTrials.Where(t => t.CarHash == selectedHashes[0])
            : stageTrials.Where(t => selectedHashes.Contains(t.CarHash));
        var current = selectedTrials.Where(t => t.ReplayVersion == SavedTimeTrial.CURRENT_VERSION);

        // Equal times across cars use the earlier entry so each driver has one stable row.
        var ranked = selectedHashes.Length > 1
            ? current.Where(t => !current.Any(other => other.UserId == t.UserId
                                                       && (other.TotalTicks < t.TotalTicks
                                                           || other.TotalTicks == t.TotalTicks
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

    private static string? StockCollectionName(string gameId)
        => gameId.Split('/', 2)[0] switch
        {
            "nfmm" => "NFMM",
            "elo" => "ELO",
            "world" => "World",
            "football" => "Football",
            _ => null
        };

    private async Task<string?> StockCarClassAsync(StockAsset car, string collection, CancellationToken ct)
    {
        var key = (typeof(LeaderboardsModel), car.ContentHash);

        if (cache.TryGetValue(key, out string? carClass))
            return carClass;

        try
        {
            await using var source = storage.OpenRead(car.StoragePath);

            if (source is null || source.Length > RadpackLimits.MaxCompressedBytes)
                return null;

            var bytes = new byte[(int)source.Length];
            await source.ReadExactlyAsync(bytes, ct);
            carClass = (RadpackSerializer.Deserialize(bytes) as RadpackRad3d)?.Rad.Stats.Class?.Trim().ToUpperInvariant();
            if (collection == "NFMM")
                carClass = carClass?.TrimEnd('+', '-', '−');

            carClass = string.IsNullOrEmpty(carClass) ? null : carClass;
            cache.Set(key, carClass, TimeSpan.FromHours(6));

            return carClass;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            return null;
        }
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
