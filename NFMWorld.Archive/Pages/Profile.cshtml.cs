using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NFMWorld.Archive.Data;

namespace NFMWorld.Archive.Pages;

public sealed class ProfileModel(ArchiveDbContext db) : ArchivePageModel(db)
{
    public User Profile { get; private set; } = null!;
    public int PublishedCount { get; private set; }
    public int TotalDownloads { get; private set; }
    public bool IsOwnProfile { get; private set; }

    public async Task<IActionResult> OnGetAsync(int id)
    {
        await ResolveAccountAsync();
        var ct = HttpContext.RequestAborted;
        var profile = await Db.Users.AsNoTracking()
            .FirstOrDefaultAsync(user => user.Id == id && user.DeletedAt == null, ct);

        if (profile is null)

            return NotFound();

        Profile = profile;
        IsOwnProfile = Account?.Id == id;

        PublishedCount = await Db.Assets.Listed().CountAsync(asset => asset.OwnerId == id, ct);
        TotalDownloads = await Db.Assets.Listed()
            .Where(asset => asset.OwnerId == id)
            .SumAsync(asset => (int?)asset.DownloadCount, ct)
                         ?? 0;

        return Page();
    }
}
