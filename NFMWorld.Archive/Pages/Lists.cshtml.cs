using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NFMWorld.Archive.Data;

namespace NFMWorld.Archive.Pages;

/// <summary>One row on the public lists index.</summary>
public sealed record PublicListRow(string PublicId, string Name, string? Description, string? Kind, int Count);

public sealed class ListsModel(ArchiveDbContext db) : ArchivePageModel(db)
{
    public IReadOnlyList<PublicListRow> Lists { get; private set; } = [];

    public async Task<IActionResult> OnGetAsync()
    {
        await ResolveAccountAsync();

        var rows = await Db.AssetLists.AsNoTracking()
            .Where(list => list.IsPublic)
            .OrderBy(list => list.Name)
            .Select(list => new
            {
                list.PublicId,
                list.Name,
                list.Description,
                list.Kind,
                Count = list.Entries.Count(entry => entry.Asset.IsPublic
                                                    && !entry.Asset.IsTakedown
                                                    && (entry.Asset.ReviewStatus == AssetReviewStatus.Verified
                                                        || entry.Asset.ReviewStatus == AssetReviewStatus.Legacy)
                )
            })
            .ToListAsync(HttpContext.RequestAborted);

        Lists = rows.Select(row => new PublicListRow(
                row.PublicId,
            row.Name,
            row.Description,
            row.Kind?.ToString(),
            row.Count
            ))
            .ToArray();

        return Page();
    }
}
