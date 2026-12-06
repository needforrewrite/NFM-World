using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NFMWorld.Archive.Auth;
using NFMWorld.Archive.Data;
using NFMWorld.Archive.Endpoints;
using NFMWorldLibrary.Radpack;

namespace NFMWorld.Archive.Pages.Admin;

public sealed class SavedAssetsModel(ArchiveDbContext db) : ArchivePageModel(db)
{
    private const int PageSize = 50;

    [BindProperty(SupportsGet = true)] public int? UserId { get; set; }
    [BindProperty(SupportsGet = true)] public string? Username { get; set; }
    [BindProperty(SupportsGet = true)] public int P { get; set; } = 1;
    [TempData] public string? Message { get; set; }
    public User? Target { get; private set; }
    public int PageCount { get; private set; }
    public IReadOnlyList<Entry> Entries { get; private set; } = [];
    public IReadOnlyList<TypeCount> Counts { get; private set; } = [];

    public sealed record Entry(int Id, string Name, AssetType Type, string Category);

    public sealed record TypeCount(AssetType Type, int Count);

    public async Task<IActionResult> OnGetAsync(CancellationToken ct)
    {
        if (await AuthorizeAsync() is { } refusal)
            return refusal;
        if (!ModelState.IsValid)
            return BadRequest();

        if (!string.IsNullOrWhiteSpace(Username))
        {
            var search = UsernamePolicy.Normalize(Username.Trim());
            var user = await Db.Users.SingleOrDefaultAsync(row => row.UsernameNormalized == search && row.DeletedAt == null, ct);
            if (user is null)
                Message = "No account matches that username.";

            return RedirectToPage(new { userId = user?.Id });
        }

        var saved = Db.SavedAssets.AsNoTracking();

        if (UserId is { } id)
        {
            Target = await Db.Users.SingleOrDefaultAsync(user => user.Id == id && user.DeletedAt == null, ct);

            if (Target is null)
                return NotFound();
            saved = saved.Where(entry => entry.UserId == id);
        }

        Counts = await saved.GroupBy(entry => entry.Asset.Type).OrderBy(group => group.Key)
            .Select(group => new TypeCount(group.Key, group.Count())).ToListAsync(ct);

        if (Target is not null)
        {
            PageCount = Math.Max(1, (Counts.Sum(group => group.Count) + PageSize - 1) / PageSize);
            P = Math.Clamp(P, 1, PageCount);
            Entries = await saved.OrderByDescending(entry => entry.AssetId).Skip((P - 1) * PageSize).Take(PageSize)
                .Select(entry => new Entry(entry.AssetId, entry.Asset.Name, entry.Asset.Type, entry.Category))
                .ToListAsync(ct);
        }

        return Page();
    }

    public async Task<IActionResult> OnPostClearAsync(string? scope, string? type, bool confirmed, CancellationToken ct)
    {
        if (await AuthorizeAsync() is { } refusal)
            return refusal;
        if (!ModelState.IsValid
            || !confirmed
            || !AssetKinds.TryParseName(type ?? "", out var kind)
            || !AssetKinds.IsDataAsset(kind))
            return BadRequest();
        if (scope != (UserId.HasValue ? "account" : "all"))
            return BadRequest();

        var saved = Db.SavedAssets.Where(entry => entry.Asset.Type == (AssetType)kind);
        if (UserId is { } id)
            saved = saved.Where(entry => entry.UserId == id);

        await RemoveAsync(saved, $"type={AssetKinds.Name(kind)}; account={UserId?.ToString() ?? "all"}", ct);

        return RedirectToPage(new { userId = UserId });
    }

    public async Task<IActionResult> OnPostRemoveAsync(int assetId, CancellationToken ct)
    {
        if (await AuthorizeAsync() is { } refusal)
            return refusal;
        if (!ModelState.IsValid || UserId is not { } id || assetId <= 0)
            return BadRequest();

        await RemoveAsync(
            Db.SavedAssets.Where(entry => entry.UserId == id && entry.AssetId == assetId),
            $"asset={assetId}; account={id}",
            ct
        );

        return RedirectToPage(new { userId = id, p = P });
    }

    private async Task RemoveAsync(IQueryable<SavedAsset> saved, string detail, CancellationToken ct)
    {
        await using var transaction = await Db.Database.BeginTransactionAsync(ct);
        var count = await saved.ExecuteDeleteAsync(ct);
        AuthEndpoints.Audit(Db, Account!.Id, "saved_assets_removed", $"{detail}; count={count}", HttpContext);
        await Db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        Message = $"Removed {count} saved {(count == 1 ? "entry" : "entries")}.";
    }

    private async Task<IActionResult?> AuthorizeAsync()
    {
        if (await ResolveAccountAsync() is null)
            return RedirectToLogin();

        return IsAdmin ? null : NotFound();
    }
}
