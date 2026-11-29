using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NFMWorld.Archive.Data;

namespace NFMWorld.Archive.Pages;

public sealed record ListMemberRow(int Id, string Name, string Type, long SizeBytes, string? Author);

public sealed class ListDetailModel(ArchiveDbContext db) : ArchivePageModel(db)
{
    public AssetList? List { get; private set; }

    public IReadOnlyList<ListMemberRow> Members { get; private set; } = [];

    public async Task<IActionResult> OnGetAsync(string publicId)
    {
        await ResolveAccountAsync();

        List = await Db.AssetLists.AsNoTracking()
            .FirstOrDefaultAsync(candidate => candidate.PublicId == publicId && candidate.IsPublic);

        if (List is null)

            return NotFound();

        Members = await Db.AssetListEntries.AsNoTracking()
            .Where(entry => entry.ListId == List.Id
                            && entry.Asset.IsPublic
                            && !entry.Asset.IsTakedown
                            && (entry.Asset.ReviewStatus == AssetReviewStatus.Verified
                                || entry.Asset.ReviewStatus == AssetReviewStatus.Legacy)
            )
            .OrderBy(entry => entry.Position)
            .ThenBy(entry => entry.Id)
            .Select(entry => new ListMemberRow(
                    entry.Asset.Id,
                    entry.Asset.Name,
                    entry.Asset.Type.ToString(),
                    entry.Asset.SizeBytes,
                    entry.Asset.Owner != null && entry.Asset.Owner.DeletedAt == null
                        ? entry.Asset.Owner.Username
                        : null
                )
            )
            .ToListAsync(HttpContext.RequestAborted);

        ViewData["Title"] = List.Name;

        return Page();
    }
}
