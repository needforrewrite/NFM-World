using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NFMWorld.Archive.Auth;
using NFMWorld.Archive.Data;
using NFMWorld.Archive.Endpoints;
using NFMWorld.Archive.Inventory;
using NFMWorldLibrary.Cosmetics;

namespace NFMWorld.Archive.Pages;

public sealed record WheelUpload(int Id, string Name, string? Owner);

public sealed class AdminCosmeticsModel(ArchiveDbContext db, ArchiveOptions options, FileStorage storage) : ArchivePageModel(db)
{
    private const int ListLimit = 100;

    [BindProperty] public CosmeticForm Form { get; set; } = new();
    [TempData] public string? Message { get; set; }

    public IReadOnlyList<CosmeticDefinition> Items { get; private set; } = [];
    public IReadOnlyList<WheelUpload> Wheels { get; private set; } = [];
    public IReadOnlyList<Donation> Donations { get; private set; } = [];

    public async Task<IActionResult> OnGetAsync(int? wheel)
    {
        if (await AuthorizeAsync() is { } refusal)
            return refusal;

        if (wheel is { } assetId
            && await Db.Assets.AsNoTracking().FirstOrDefaultAsync(
                a => a.Id == assetId && a.Type == AssetType.Wheel,
                HttpContext.RequestAborted
            ) is { } asset)
        {
            Form.Name = asset.Name;
            Form.Kind = CosmeticKind.Wheel;
            Form.Value = "archive/" + asset.ContentHash;
        }

        await LoadAsync();

        return Page();
    }

    /// <summary>A wheel's file for the preview. Public downloads refuse one that is still awaiting review.</summary>
    public async Task<IActionResult> OnGetWheelAsync(string? hash)
    {
        if (await AuthorizeAsync() is { } refusal)
            return refusal;

        var path = await Db.Assets.AsNoTracking()
            .Where(a => a.ContentHash == hash && a.Type == AssetType.Wheel && a.IsValidated && !a.IsTakedown)
            .Select(a => a.StoragePath)
            .FirstOrDefaultAsync(HttpContext.RequestAborted);

        if (path is null || storage.OpenRead(path) is not { } stream)
            return NotFound();
        Response.Headers.CacheControl = "no-store";

        return File(stream, "application/octet-stream");
    }

    public async Task<IActionResult> OnPostCreateAsync()
    {
        if (await AuthorizeAsync() is { } refusal)
            return refusal;
        if (!ModelState.IsValid)
            return BadRequest();

        var ct = HttpContext.RequestAborted;
        var item = new CosmeticDefinition { Name = "" };

        if (await Form.ApplyAsync(item, Db, ct) is { } error)
        {
            // Rendered in place so nothing typed is lost.
            Message = error;
            await LoadAsync();

            return Page();
        }

        await using var transaction = await Db.Database.BeginTransactionAsync(ct);
        Db.CosmeticItems.Add(item);
        await Db.SaveChangesAsync(ct);
        AuthEndpoints.Audit(Db, Account!.Id, "cosmetic_created", $"item={item.Id}; {item.Name}", HttpContext);
        await Db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        Message = $"Created “{item.Name}”.";

        return RedirectToPage(new { wheel = (int?)null });
    }

    public async Task<IActionResult> OnPostGrantAsync(string? username, int itemId, bool revoke)
    {
        if (await AuthorizeAsync() is { } refusal)
            return refusal;
        if (!ModelState.IsValid)
            return BadRequest();

        var ct = HttpContext.RequestAborted;
        var user = await FindUserAsync(username);
        var item = await Db.CosmeticItems.AsNoTracking().FirstOrDefaultAsync(i => i.Id == itemId, ct);

        if (user is null || item is null)
        {
            Message = user is null ? "No account matches that username." : "No such item.";

            return RedirectToPage();
        }

        var changed = revoke
            ? await Db.InventoryItems.Where(e => e.UserId == user.Id && e.ItemId == item.Id).ExecuteDeleteAsync(ct) > 0
            : await CosmeticInventory.GrantAsync(Db, user.Id, item.Id, CosmeticSource.AdminGrant, ct);

        if (changed)
        {
            AuthEndpoints.Audit(
                Db,
                Account!.Id,
                revoke ? "cosmetic_revoked" : "cosmetic_granted",
                $"item={item.Id}; account={user.Id}",
                HttpContext
            );
            await Db.SaveChangesAsync(ct);
        }

        Message = (changed, revoke) switch
        {
            (true, false) => $"Granted “{item.Name}” to {user.Username}.",
            (true, true) => $"Revoked “{item.Name}” from {user.Username}.",
            (false, false) => $"{user.Username} already owns “{item.Name}”.",
            _ => $"{user.Username} does not own “{item.Name}”."
        };

        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostLinkAsync(int donationId, string? username)
    {
        if (await AuthorizeAsync() is { } refusal)
            return refusal;
        if (!ModelState.IsValid)
            return BadRequest();

        var ct = HttpContext.RequestAborted;

        if (await FindUserAsync(username) is not { } user)
        {
            Message = "No account matches that username.";

            return RedirectToPage();
        }

        await using var transaction = await Db.Database.BeginTransactionAsync(ct);
        var linked = await Db.Donations.Where(d => d.Id == donationId && d.UserId == null)
            .ExecuteUpdateAsync(s => s.SetProperty(d => d.UserId, (int?)user.Id), ct);

        if (linked == 0)
        {
            Message = "That donation is already linked.";

            return RedirectToPage();
        }

        await CosmeticInventory.MakeSupporterAsync(Db, user.Id, ct);
        AuthEndpoints.Audit(Db, Account!.Id, "donation_linked", $"donation={donationId}; account={user.Id}", HttpContext);
        await Db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        Message = $"Linked the donation to {user.Username}.";

        return RedirectToPage();
    }

    private Task<User?> FindUserAsync(string? username)
    {
        var search = UsernamePolicy.Normalize((username ?? "").Trim());

        return Db.Users.AsNoTracking()
            .FirstOrDefaultAsync(u => u.UsernameNormalized == search && u.DeletedAt == null, HttpContext.RequestAborted);
    }

    private async Task<IActionResult?> AuthorizeAsync()
    {
        if (await ResolveAccountAsync() is null)
            return RedirectToLogin();

        return IsAdmin ? null : NotFound();
    }

    private async Task LoadAsync()
    {
        var ct = HttpContext.RequestAborted;
        ViewData[CosmeticFormOptions.ViewDataKey] = await CosmeticFormOptions.LoadAsync(Db, options, ct);
        Items = await Db.CosmeticItems.AsNoTracking()
            .OrderBy(i => i.Kind).ThenBy(i => i.Name)
            .ToListAsync(ct);
        Wheels = await Db.Assets.AsNoTracking()
            .Where(a => a.Type == AssetType.Wheel
                        && a.IsValidated
                        && !a.IsTakedown
                        && !Db.CosmeticItems.Any(
                            i => i.Kind == CosmeticKind.Wheel && i.Value == "archive/" + a.ContentHash
                        )
            )
            .OrderByDescending(a => a.Id)
            .Take(ListLimit)
            .Select(a => new WheelUpload(a.Id, a.Name, a.Owner != null ? a.Owner.Username : null))
            .ToListAsync(ct);
        Donations = await Db.Donations.AsNoTracking()
            .Where(d => d.UserId == null)
            .OrderByDescending(d => d.Id)
            .Take(ListLimit)
            .ToListAsync(ct);
    }
}
