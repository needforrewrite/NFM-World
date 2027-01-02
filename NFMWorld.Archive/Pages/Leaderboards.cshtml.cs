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
    GameplayKeyIndex keyIndex,
    FileStorage storage,
    IMemoryCache cache,
    ArchiveOptions options
)
    : ArchivePageModel(db)
{
    public sealed record StageGroup(string Key, string Name, string? Collection, int Count);

    public sealed record CarBoard(string Key, string Name, string[] CarKeys, string? StockCollection);

    private const int BoardLimit = 100;
    private IReadOnlyDictionary<string, string> _carNames = new Dictionary<string, string>();

    [BindProperty(SupportsGet = true)] public string? StageKey { get; set; }
    [BindProperty(SupportsGet = true)] public string? CarKey { get; set; }
    [BindProperty(SupportsGet = true)] public string? Board { get; set; }
    [BindProperty(SupportsGet = true)] public string? Query { get; set; }
    [BindProperty(SupportsGet = true)] public int? Replay { get; set; }

    public bool CanPreview => AssetPreview.CanPreviewTimeTrials(options);

    public bool CanWatch(TimeTrial entry) => CanPreview && SavedTimeTrial.IsPlayable(entry.ReplayVersion);

    public IReadOnlyList<StageGroup> Stages { get; private set; } = [];
    public IReadOnlyList<CarBoard> CarCategories { get; private set; } = [];
    public IReadOnlyList<CarBoard> Cars { get; private set; } = [];
    public StageGroup? SelectedStage => Stages.FirstOrDefault(stage => stage.Key == StageKey);

    /// <summary>The archive upload backing the selected stage, so the hero can link to its page.</summary>
    public int? StageAssetId { get; private set; }
    public int RankedDrivers { get; private set; }
    public IReadOnlyList<TimeTrial> Entries { get; private set; } = [];
    public IReadOnlyList<TimeTrial> OutdatedEntries { get; private set; } = [];
    public TimeTrial? PersonalBest { get; private set; }

    [TempData] public string? ModerationMessage { get; set; }

    public string CarName(TimeTrial entry)
        => _carNames.GetValueOrDefault(entry.CarKey ?? "") ?? ReadableName(entry.CarName);

    /// <summary>Ranked, but set before times had to come from an official build.</summary>
    public static bool IsBeforeAnticheat(TimeTrial entry) => !entry.IsVerified && entry.ReplayVersion < 18;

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
        StageKey = StageKey?.Trim().ToLowerInvariant();
        CarKey = CarKey?.Trim().ToLowerInvariant();

        // A row without keys is on no board.
        var trials = Db.TimeTrials.AsNoTracking().Where(t => t.IsValid && t.StageKey != null && t.CarKey != null);
        string[] matchingStageKeys = [];

        if (Query is { Length: > 0 })
        {
            var pattern = "%" + Sql.LikeEscape(Query) + "%";
            var assets = Db.Assets.Listed().AsNoTracking();
            var stock = Db.StockAssets.AsNoTracking().Where(asset => asset.IsListed);

            // Keys whose current server asset carries a matching title.
            var titledKeys = Db.GameplayKeys
                .Where(k => k.IdentityVersion == GameplayKeyIndex.Version
                            && k.Key != null
                            && (assets.Any(a => a.ContentHash == k.ContentHash
                                                && a.Type == k.Kind
                                                && EF.Functions.Like(a.Name, pattern, "\\")
                            )
                                || stock.Any(a => a.ContentHash == k.ContentHash
                                                  && a.Type == k.Kind
                                                  && EF.Functions.Like(a.Name, pattern, "\\")
                                ))
                )
                .Select(k => k.Key!);
            matchingStageKeys = await trials.Where(t => EF.Functions.Like(t.StageName, pattern, "\\")
                                                        || EF.Functions.Like(t.CarName, pattern, "\\")
                                                        || EF.Functions.Like(t.User.Username, pattern, "\\")
                                                        || titledKeys.Contains(t.StageKey!)
                                                        || titledKeys.Contains(t.CarKey!)
            ).Select(t => t.StageKey!).Distinct().ToArrayAsync(ct);
        }

        var stageRows = await trials
            .GroupBy(t => t.StageKey!)
            .Select(
                g => new
                {
                    g.Key, StoredName = g.Min(t => t.StageName)!, Count = g.Count(), LastReplay = g.Max(t => t.Id)
                }
            )
            .OrderByDescending(stage => stage.Key == StageKey)
            .ThenByDescending(stage => matchingStageKeys.Contains(stage.Key))
            .ThenBy(stage => stage.StoredName)
            .ThenBy(stage => stage.Key)
            .Take(500)
            .ToListAsync(ct);

        if (stageRows.Count == 0)
            return Page();

        var stageAssets = await keyIndex.ResolveAsync(
            Db,
            AssetType.Stage,
            stageRows.Select(stage => stage.Key).ToArray(),
            ct
        );

        // A board whose stage no longer has an available asset is frozen: shown from the stored names.
        var availableStages = await GameplayKeyIndex.AvailableKeysAsync(Db, AssetType.Stage, ct);
        var knownTitles = stageRows.ToDictionary(
            stage => stage.Key,
            stage =>
            {
                if (!availableStages.Contains(stage.Key) && !stage.StoredName.Contains('/'))
                    return stage.StoredName;

                var title = stageAssets.GetValueOrDefault(stage.Key)?.Name;

                return !string.IsNullOrWhiteSpace(title) && !title.Equals(stage.StoredName, StringComparison.OrdinalIgnoreCase)
                ? title : TimeTrialStageTitles.ShippedTitle(stage.StoredName);
            }
        );
        var unnamedReplayIds = stageRows.Where(stage => knownTitles[stage.Key] is null).Select(stage => stage.LastReplay)
            .ToArray();
        var recoveredTitles = unnamedReplayIds.Length == 0 ? [] : await stageTitles.FromReplaysAsync(
            await trials.Where(t => unnamedReplayIds.Contains(t.Id)).ToDictionaryAsync(t => t.Id, t => t.StoragePath, ct),
            ct
        );

        var oldStageActivity = await GameplayKeyIndex.NewestActivityAsync(
            Db,
            AssetType.Stage,
            stageRows.Select(stage => stage.Key).Where(key => !availableStages.Contains(key)).ToArray(),
            ct
        );
        Stages = stageRows.Select(stage =>
            {
                var resolved = stageAssets.GetValueOrDefault(stage.Key);
                var identity = resolved?.Stock?.GameId ?? stage.StoredName;
                var slash = identity.IndexOf('/');
                var collection = resolved?.AssetId is not null
                                 || identity.StartsWith("archive/", StringComparison.OrdinalIgnoreCase)
                    ? "Archive"
                    : slash > 0 ? identity[..slash].ToUpperInvariant() : null;

                var name = knownTitles[stage.Key]
                           ?? recoveredTitles.GetValueOrDefault(stage.LastReplay)
                           ?? ReadableName(identity);
                var isOld = !availableStages.Contains(stage.Key);
                var newest = oldStageActivity.GetValueOrDefault(stage.Key);

                return (Group: new StageGroup(
                    stage.Key,
                    isOld ? GameplayKeyIndex.OldLabel(name, newest) : name,
                    collection,
                    stage.Count
                ),
                    BaseName: name, IsOld: isOld, Newest: newest);
            }
        )
            .Where(stage => string.IsNullOrEmpty(Query)
                            || matchingStageKeys.Contains(stage.Group.Key)
                            || stage.Group.Name.Contains(Query, StringComparison.OrdinalIgnoreCase)
            )
            .OrderBy(stage => stage.BaseName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(stage => stage.IsOld)
            .ThenByDescending(stage => stage.Newest)
            .ThenBy(stage => stage.Group.Collection, StringComparer.OrdinalIgnoreCase)
            .ThenBy(stage => stage.Group.Key, StringComparer.Ordinal)
            .Select(stage => stage.Group)
            .ToArray();

        if (Stages.Count == 0)
            return Page();

        StageKey = SelectedStage?.Key ?? Stages[0].Key;
        StageAssetId = stageAssets.GetValueOrDefault(StageKey)?.AssetId;

        var stageTrials = trials.Where(t => t.StageKey == StageKey);
        var carRows = await stageTrials
            .GroupBy(t => t.CarKey!)
            .Select(g => new
            {
                g.Key,
                StoredName = g.Min(t => t.CarName)!,
                HasRankedRuns = g.Any(t => t.ReplayVersion >= SavedTimeTrial.OLDEST_RANKED_VERSION)
            })
            .ToListAsync(ct);

        if (carRows.Count == 0)
            return Page();

        var cars = await keyIndex.ResolveAsync(Db, AssetType.Car, carRows.Select(car => car.Key).ToArray(), ct);
        var stockCollections = cars.Values.Where(car => car.Stock is not null)
            .ToDictionary(car => car.Key, car => StockCollectionName(car.Stock!.GameId));
        var classMembers = new List<(string Collection, string Class, string Key)>();

        foreach (var car in cars.Values.Where(car => car.Stock is not null))
        {
            var collection = stockCollections[car.Key];
            if (collection is not null && await StockCarClassAsync(car.Stock!, collection, ct) is { } carClass)
                classMembers.Add((collection, carClass, car.Key));
        }

        CarCategories = classMembers.GroupBy(car => (car.Collection, car.Class))
            .Select(group => new CarBoard(
                    $"stock:{group.Key.Collection}:{group.Key.Class}",
                    $"{group.Key.Collection} · Class {group.Key.Class}",
                    group.Select(car => car.Key).ToArray(),
                    group.Key.Collection
                )
            )
            .OrderBy(category => category.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var availableCars = await GameplayKeyIndex.AvailableKeysAsync(Db, AssetType.Car, ct);
        var oldCarActivity = await GameplayKeyIndex.NewestActivityAsync(
            Db,
            AssetType.Car,
            carRows.Select(car => car.Key).Where(key => !availableCars.Contains(key)).ToArray(),
            ct
        );
        Cars = carRows.Select(car =>
            {
                var isOld = !availableCars.Contains(car.Key);
                var name = DisplayName(car.StoredName, cars.GetValueOrDefault(car.Key)?.Name);
                var newest = oldCarActivity.GetValueOrDefault(car.Key);

                return (Board: new CarBoard(
                    $"car:{car.Key}",
                    isOld ? GameplayKeyIndex.OldLabel(name, newest) : name,
                    [car.Key],
                    stockCollections.GetValueOrDefault(car.Key)
                ), BaseName: name, IsOld: isOld, Newest: newest);
            }
        )
            .OrderBy(car => car.BaseName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(car => car.IsOld)
            .ThenByDescending(car => car.Newest)
            .ThenBy(car => car.Board.Key, StringComparer.Ordinal)
            .Select(car => car.Board)
            .ToArray();
        _carNames = Cars.ToDictionary(car => car.CarKeys[0], car => car.Name);

        var rankedCarKeys = carRows.Where(car => car.HasRankedRuns).Select(car => car.Key).ToHashSet();
        var boards = CarCategories.Concat(Cars);
        var requestedBoard = Board?.Trim() ?? (CarKey is null ? null : $"car:{CarKey}");
        var selectedBoard = boards.FirstOrDefault(board => board.Key.Equals(requestedBoard, StringComparison.OrdinalIgnoreCase))
                            ?? boards.OrderByDescending(board => board.CarKeys.Any(rankedCarKeys.Contains))
            .ThenByDescending(board => board.StockCollection == "NFMM")
            .ThenByDescending(board => board.StockCollection is not null)
            .ThenBy(board => board.Key.StartsWith("car:", StringComparison.Ordinal))
            .First();
        Board = selectedBoard.Key;
        CarKey = Board.StartsWith("car:", StringComparison.Ordinal) ? selectedBoard.CarKeys[0] : null;

        var selectedKeys = selectedBoard.CarKeys;
        var selectedTrials = selectedKeys.Length == 1
            ? stageTrials.Where(t => t.CarKey == selectedKeys[0])
            : stageTrials.Where(t => selectedKeys.Contains(t.CarKey!));
        var current = selectedTrials.Where(t => t.ReplayVersion >= SavedTimeTrial.OLDEST_RANKED_VERSION);

        // Equal times across cars use the earlier entry so each driver has one stable row.
        var ranked = selectedKeys.Length > 1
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
        OutdatedEntries = await selectedTrials.Where(t => t.ReplayVersion < SavedTimeTrial.OLDEST_RANKED_VERSION)
            .Include(t => t.User).OrderBy(t => t.TotalTicks).ThenBy(t => t.Id)
            .Take(BoardLimit).ToListAsync(ct);

        if (account is not null)
        {
            PersonalBest = Entries.FirstOrDefault(entry => entry.UserId == account.Id);
            if (PersonalBest is null && Entries.Count == BoardLimit && RankedDrivers > BoardLimit)
                PersonalBest = await ranked.FirstOrDefaultAsync(entry => entry.UserId == account.Id, ct);
        }

        if (Replay is { } replayId
            && Entries.Concat(OutdatedEntries).Any(entry => entry.Id == replayId
                                                            && SavedTimeTrial.IsPlayable(entry.ReplayVersion)
            )
            && AssetPreview.TimeTrialRequest(options, replayId) is { } preview)
            ViewData["Preview"] = preview;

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

            if (source is null || source.Length > RadpackLimits.MaxCompressedBytes + RadpackCipher.Overhead)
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
