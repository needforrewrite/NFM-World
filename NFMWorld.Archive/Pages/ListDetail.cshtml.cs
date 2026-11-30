using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NFMWorld.Archive.Data;

namespace NFMWorld.Archive.Pages;

public sealed class ListDetailModel(ArchiveDbContext db) : ArchivePageModel(db)
{
    public AssetList? List { get; private set; }

    public IReadOnlyList<PublicListMember> Members { get; private set; } = [];

    public async Task<IActionResult> OnGetAsync(string publicId)
    {
        await ResolveAccountAsync();

        List = await Db.AssetLists.AsNoTracking()
            .FirstOrDefaultAsync(candidate => candidate.PublicId == publicId && candidate.IsPublic);

        if (List is null)

            return NotFound();

        Members = await Db.AssetListEntries.AsNoTracking()
            .Where(entry => entry.ListId == List.Id)
            .DescribePublicMembers()
            .ToListAsync(HttpContext.RequestAborted);

        ViewData["Title"] = List.Name;

        return Page();
    }
}
