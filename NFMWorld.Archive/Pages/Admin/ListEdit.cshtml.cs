using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NFMWorld.Archive.Data;

namespace NFMWorld.Archive.Pages;

public sealed record AdminListMember(
    int EntryId,
    int? AssetId,
    string? StockHash,
    string Name,
    string Type,
    bool Listed,
    string? StockGameId,
    int? LapCount,
    bool DisableSpecialStageProperties
);

public sealed record AdminListCandidate(
    int? AssetId,
    string? StockHash,
    string Name,
    string Type,
    string? Author,
    string? StockGameId = null
);

public sealed class AdminListEditModel(ArchiveDbContext db) : ArchivePageModel(db)
{
    [BindProperty] public string? Name { get; set; }
    [BindProperty] public string? Description { get; set; }
    [BindProperty] public string? Kind { get; set; }
    [BindProperty] public bool IsPublic { get; set; }

    [BindProperty(SupportsGet = true)] public string? Query { get; set; }
    [BindProperty(SupportsGet = true)] public string? Source { get; set; }

    [TempData] public string? Message { get; set; }

    public AssetList? List { get; private set; }

    public IReadOnlyList<AdminListMember> Members { get; private set; } = [];

    public IReadOnlyList<AdminListCandidate> Candidates { get; private set; } = [];

    public static string StockFolder(string gameId)
    {
        var separator = gameId.LastIndexOf('/');

        return separator < 0 ? "data/stages" : gameId[..separator];
    }

    public async Task<IActionResult> OnGetAsync(string publicId)
    {
        if (await GuardAsync() is { } refusal)
            return refusal;

        if (!await LoadAsync(publicId))
            return NotFound();

        return Page();
    }

    public async Task<IActionResult> OnPostSaveAsync(string publicId)
    {
        if (await GuardAsync() is { } refusal)
            return refusal;

        var list = await Db.AssetLists.FirstOrDefaultAsync(
            candidate => candidate.PublicId == publicId,
            HttpContext.RequestAborted
        );

        if (list is null)
            return NotFound();

        if (AssetListRules.NormalizeName(Name) is not { } name)
        {
            Message = $"Enter a name of 1-{AssetListRules.MaxNameLength} characters.";

            return RedirectToPage(new { publicId });
        }

        if (!AssetListRules.TryNormalizeDescription(Description, out var description))
        {
            Message = "The description is too long.";

            return RedirectToPage(new { publicId });
        }

        if (!AssetListRules.TryParseKind(Kind, out var kind))
        {
            Message = "Unknown asset kind.";

            return RedirectToPage(new { publicId });
        }

        if (kind is { } narrowed
            && await AssetListRules.HasOtherKindAsync(Db, list.Id, narrowed, HttpContext.RequestAborted))
        {
            Message = "Remove members of the other kind first.";

            return RedirectToPage(new { publicId });
        }

        list.Name = name;
        list.Description = description;
        list.Kind = kind;
        list.IsPublic = IsPublic;
        list.UpdatedAt = DateTimeOffset.UtcNow;
        await Db.SaveChangesAsync(HttpContext.RequestAborted);
        Message = "List saved.";

        return RedirectToPage(new { publicId });
    }

    public async Task<IActionResult> OnPostAddAsync(string publicId, int? assetId, string? stockHash)
    {
        if (await GuardAsync() is { } refusal)
            return refusal;

        var list = await Db.AssetLists.FirstOrDefaultAsync(
            candidate => candidate.PublicId == publicId,
            HttpContext.RequestAborted
        );

        if (list is null)
            return NotFound();

        Message = await AssetListRules.AddMemberAsync(Db, list, assetId, stockHash, HttpContext.RequestAborted) ?? "Added.";

        return RedirectToPage(new { publicId, query = Query, source = Source });
    }

    public async Task<IActionResult> OnPostRemoveAsync(string publicId, int entryId)
    {
        if (await GuardAsync() is { } refusal)
            return refusal;

        var list = await Db.AssetLists.FirstOrDefaultAsync(
            candidate => candidate.PublicId == publicId,
            HttpContext.RequestAborted
        );

        if (list is null)
            return NotFound();

        await Db.AssetListEntries
            .Where(entry => entry.ListId == list.Id && entry.Id == entryId)
            .ExecuteDeleteAsync(HttpContext.RequestAborted);

        list.UpdatedAt = DateTimeOffset.UtcNow;
        await Db.SaveChangesAsync(HttpContext.RequestAborted);
        Message = "Removed.";

        return RedirectToPage(new { publicId, query = Query });
    }

    public async Task<IActionResult> OnPostStageSettingsAsync(
        string publicId,
        int entryId,
        int? lapCount,
        bool disableSpecialStageProperties
    )
    {
        if (await GuardAsync() is { } refusal)
            return refusal;

        var ct = HttpContext.RequestAborted;
        var entry = await Db.AssetListEntries.Include(entry => entry.List)
            .Include(entry => entry.Asset).Include(entry => entry.StockAsset)
            .FirstOrDefaultAsync(entry => entry.Id == entryId && entry.List.PublicId == publicId, ct);

        if (entry is null)
            return NotFound();

        Message = !ModelState.IsValid
            ? "Enter a whole number for the lap count, or leave it blank to use the stage default."
            : await AssetListRules.UpdateStageSettingsAsync(
                Db,
                entry,
                lapCount,
                disableSpecialStageProperties,
                ct
            )
              ?? "Stage settings saved.";

        return RedirectToPage(new { publicId, query = Query, source = Source });
    }

    public async Task<IActionResult> OnPostMoveAsync(string publicId, int entryId, int delta, int? anchorId, bool after)
    {
        if (await GuardAsync() is { } refusal)
            return refusal;

        if (!ModelState.IsValid)
            return BadRequest();

        var ct = HttpContext.RequestAborted;
        await using var transaction = await Db.Database.BeginTransactionAsync(ct);
        var list = await Db.AssetLists.FirstOrDefaultAsync(
            candidate => candidate.PublicId == publicId,
            ct
        );

        if (list is null)
            return NotFound();

        var entries = await Db.AssetListEntries
            .Where(entry => entry.ListId == list.Id)
            .OrderBy(entry => entry.Position)
            .ThenBy(entry => entry.Id)
            .ToListAsync(ct);

        var index = entries.FindIndex(entry => entry.Id == entryId);

        if (index < 0)
            return NotFound();

        var target = index + Math.Sign(delta);

        if (anchorId is { } anchor)
        {
            var anchorIndex = entries.FindIndex(entry => entry.Id == anchor);

            if (anchorIndex < 0)
                return NotFound();

            target = anchorIndex == index ? index : anchorIndex + (after ? 1 : 0) - (index < anchorIndex ? 1 : 0);
        }

        if (target != index && target >= 0 && target < entries.Count)
        {
            var entry = entries[index];
            entries.RemoveAt(index);
            entries.Insert(target, entry);

            for (var position = 0; position < entries.Count; position++)
                entries[position].Position = position;

            list.UpdatedAt = DateTimeOffset.UtcNow;
            await Db.SaveChangesAsync(ct);
        }

        await transaction.CommitAsync(ct);

        if (Request.GetTypedHeaders().Accept.Any(value => value.MediaType == "application/json"))
            return new JsonResult(entries.Select(entry => entry.Id).ToArray());

        return RedirectToPage(new { publicId, query = Query, source = Source });
    }

    public async Task<IActionResult> OnPostDeleteAsync(string publicId)
    {
        if (await GuardAsync() is { } refusal)
            return refusal;

        await Db.AssetLists.Where(list => list.PublicId == publicId).ExecuteDeleteAsync(HttpContext.RequestAborted);
        Message = "List deleted.";

        return RedirectToPage("/Admin/Lists");
    }

    private async Task<IActionResult?> GuardAsync()
    {
        if (await ResolveAccountAsync() is null)
            return RedirectToLogin();

        return IsAdmin ? null : NotFound();
    }

    private async Task<bool> LoadAsync(string publicId)
    {
        List = await Db.AssetLists.AsNoTracking()
            .FirstOrDefaultAsync(candidate => candidate.PublicId == publicId, HttpContext.RequestAborted);

        if (List is null)
            return false;

        Members = await Db.AssetListEntries.AsNoTracking()
            .Where(entry => entry.ListId == List.Id)
            .OrderBy(entry => entry.Position)
            .ThenBy(entry => entry.Id)
            .Select(entry => new AdminListMember(
                    entry.Id,
                    entry.AssetId,
                    entry.StockHash,
                    entry.StockAsset != null ? entry.StockAsset.Name : entry.Asset!.Name,
                    (entry.StockAsset != null ? entry.StockAsset.Type : entry.Asset!.Type).ToString(),
                    entry.StockAsset != null ? entry.StockAsset.IsListed : entry.Asset!.IsPublic
                                                                           && !entry.Asset.IsTakedown
                                                                           && (entry.Asset.ReviewStatus
                                                                               == AssetReviewStatus
                                                                               .Verified
                                                                               || entry.Asset.ReviewStatus
                                                                               == AssetReviewStatus
                                                                               .Legacy),
                    entry.StockAsset != null ? entry.StockAsset.GameId : null,
                    entry.LapCount,
                    entry.DisableSpecialStageProperties
                )
            )
            .ToListAsync(HttpContext.RequestAborted);

        var memberIds = Members.Where(member => member.AssetId.HasValue).Select(member => member.AssetId!.Value).ToArray();
        var stockHashes = Members.Where(member => member.StockHash is not null).Select(member => member.StockHash!).ToArray();
        var stockStageIds = Members.Where(member => member.Type == nameof(AssetType.Stage) && member.StockGameId is not null)
            .Select(member => member.StockGameId!).ToArray();
        var uploads = Db.Assets.Listed().Where(asset => !memberIds.Contains(asset.Id));
        var stock = Db.StockAssets.SelectableStock().Where(asset => !stockHashes.Contains(asset.ContentHash)
                                                                    && (asset.Type != AssetType.Stage
                                                                        || !stockStageIds
                                                                        .Contains(asset.GameId))
        );

        if (List.Kind is { } kind)
        {
            uploads = uploads.Where(asset => asset.Type == kind);
            stock = stock.Where(asset => asset.Type == kind);
        }

        if (!string.IsNullOrWhiteSpace(Query))
        {
            var pattern = "%" + Sql.LikeEscape(Query.Trim()) + "%";
            var tagPattern = "%" + Sql.LikeEscape(AssetTags.SearchText(Query.Trim())) + "%";
            uploads = uploads.Where(asset =>
                EF.Functions.Like(asset.Name, pattern, "\\")
                || EF.Functions.Like(asset.TagsSearch!, tagPattern, "\\")
            );
            stock = stock.Where(asset => EF.Functions.Like(asset.Name, pattern, "\\")
                                         || EF.Functions.Like(asset.GameId, pattern, "\\")
            );
        }

        var candidates = new List<AdminListCandidate>();

        if (Source != "stock")
        {
            candidates.AddRange(
                await uploads.OrderByDescending(asset => asset.Id).Take(30)
                    .Select(asset => new AdminListCandidate(
                            asset.Id,
                            null,
                            asset.Name,
                            asset.Type.ToString(),
                            asset.Owner != null && asset.Owner.DeletedAt == null ? asset.Owner.Username : null
                        )
                )
                    .ToListAsync(HttpContext.RequestAborted)
            );
        }

        if (Source != "uploads")
        {
            candidates.AddRange(
                await stock.OrderBy(asset => asset.Name).ThenBy(asset => asset.GameId)
                    .ThenBy(asset => asset.ContentHash)
                    .Select(asset => new AdminListCandidate(
                            null,
                            asset.ContentHash,
                            asset.Name,
                            asset.Type.ToString(),
                            StockAssetIndex.Author,
                            asset.GameId
                        )
                )
                    .ToListAsync(HttpContext.RequestAborted)
            );
        }

        Candidates = candidates;

        return true;
    }
}
