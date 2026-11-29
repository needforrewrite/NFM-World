using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NFMWorld.Archive.Data;

namespace NFMWorld.Archive.Pages;

public sealed record AdminListMember(int AssetId, string Name, string Type, bool Listed);

public sealed record AdminListCandidate(int AssetId, string Name, string Type, string? Author);

public sealed class AdminListEditModel(ArchiveDbContext db) : ArchivePageModel(db)
{
    [BindProperty] public string? Name { get; set; }
    [BindProperty] public string? Description { get; set; }
    [BindProperty] public string? Kind { get; set; }
    [BindProperty] public bool IsPublic { get; set; }

    [BindProperty(SupportsGet = true)] public string? Query { get; set; }

    [TempData] public string? Message { get; set; }

    public AssetList? List { get; private set; }

    public IReadOnlyList<AdminListMember> Members { get; private set; } = [];

    public IReadOnlyList<AdminListCandidate> Candidates { get; private set; } = [];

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
            && await Db.AssetListEntries.AnyAsync(
                entry => entry.ListId == list.Id && entry.Asset.Type != narrowed,
                HttpContext.RequestAborted
            ))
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

    public async Task<IActionResult> OnPostAddAsync(string publicId, int assetId)
    {
        if (await GuardAsync() is { } refusal)

            return refusal;

        var list = await Db.AssetLists.FirstOrDefaultAsync(
            candidate => candidate.PublicId == publicId,
            HttpContext.RequestAborted
        );

        if (list is null)

            return NotFound();

        var asset = await Db.Assets.Listed()
            .FirstOrDefaultAsync(candidate => candidate.Id == assetId, HttpContext.RequestAborted);

        if (asset is null)
            Message = "Only a publicly listed asset can join a list.";
        else if (list.Kind is { } kind && asset.Type != kind)
            Message = $"This list only accepts {kind} assets.";
        else if (!await Db.AssetListEntries.AnyAsync(
                     entry => entry.ListId == list.Id && entry.AssetId == assetId,
                     HttpContext.RequestAborted
                 ))
        {
            var position = await Db.AssetListEntries
                .Where(entry => entry.ListId == list.Id)
                .Select(entry => (int?)entry.Position)
                .MaxAsync(HttpContext.RequestAborted) ?? -1;

            Db.AssetListEntries.Add(new AssetListEntry { ListId = list.Id, AssetId = assetId, Position = position + 1 });
            list.UpdatedAt = DateTimeOffset.UtcNow;
            await Db.SaveChangesAsync(HttpContext.RequestAborted);
            Message = "Added.";
        }

        return RedirectToPage(new { publicId, query = Query });
    }

    public async Task<IActionResult> OnPostRemoveAsync(string publicId, int assetId)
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
            .Where(entry => entry.ListId == list.Id && entry.AssetId == assetId)
            .ExecuteDeleteAsync(HttpContext.RequestAborted);

        list.UpdatedAt = DateTimeOffset.UtcNow;
        await Db.SaveChangesAsync(HttpContext.RequestAborted);
        Message = "Removed.";

        return RedirectToPage(new { publicId, query = Query });
    }

    /// <summary>Moves a member one place up or down; the list order is what bots and pools pick from.</summary>
    public async Task<IActionResult> OnPostMoveAsync(string publicId, int assetId, int delta)
    {
        if (await GuardAsync() is { } refusal)

            return refusal;

        var list = await Db.AssetLists.FirstOrDefaultAsync(
            candidate => candidate.PublicId == publicId,
            HttpContext.RequestAborted
        );

        if (list is null)

            return NotFound();

        var entries = await Db.AssetListEntries
            .Where(entry => entry.ListId == list.Id)
            .OrderBy(entry => entry.Position)
            .ThenBy(entry => entry.Id)
            .ToListAsync(HttpContext.RequestAborted);

        var index = entries.FindIndex(entry => entry.AssetId == assetId);
        var target = index + Math.Sign(delta);

        if (index >= 0 && target >= 0 && target < entries.Count)
        {
            (entries[index], entries[target]) = (entries[target], entries[index]);

            for (var position = 0; position < entries.Count; position++)
                entries[position].Position = position;

            list.UpdatedAt = DateTimeOffset.UtcNow;
            await Db.SaveChangesAsync(HttpContext.RequestAborted);
        }

        return RedirectToPage(new { publicId });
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
                    entry.Asset.Id,
                    entry.Asset.Name,
                    entry.Asset.Type.ToString(),
                    entry.Asset.IsPublic
                    && !entry.Asset.IsTakedown
                    && (entry.Asset.ReviewStatus == AssetReviewStatus.Verified
                        || entry.Asset.ReviewStatus == AssetReviewStatus.Legacy)
                )
            )
            .ToListAsync(HttpContext.RequestAborted);

        var memberIds = Members.Select(member => member.AssetId).ToArray();
        var candidates = Db.Assets.Listed().Where(asset => !memberIds.Contains(asset.Id));

        if (List.Kind is { } kind)
            candidates = candidates.Where(asset => asset.Type == kind);

        if (!string.IsNullOrWhiteSpace(Query))
        {
            var pattern = "%" + Sql.LikeEscape(Query.Trim()) + "%";
            var tagPattern = "%" + Sql.LikeEscape(AssetTags.SearchText(Query.Trim())) + "%";
            candidates = candidates.Where(asset =>
                EF.Functions.Like(asset.Name, pattern, "\\")
                || EF.Functions.Like(asset.TagsSearch!, tagPattern, "\\")
            );
        }

        Candidates = await candidates
            .OrderByDescending(asset => asset.Id)
            .Take(30)
            .Select(asset => new AdminListCandidate(
                    asset.Id,
                    asset.Name,
                    asset.Type.ToString(),
                    asset.Owner != null && asset.Owner.DeletedAt == null ? asset.Owner.Username : null
                )
            )
            .ToListAsync(HttpContext.RequestAborted);

        return true;
    }
}
