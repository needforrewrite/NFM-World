using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NFMWorld.Archive.Auth;
using NFMWorld.Archive.Data;
using NFMWorld.Archive.Endpoints;
using NFMWorld.Archive.Inventory;
using NFMWorldLibrary.Cosmetics;

namespace NFMWorld.Archive.Pages;

public sealed record WheelUpload(int Id, string Name, string? Owner);

public sealed record SkinUpload(int Id, string Name, string? Owner);

public sealed class AdminCosmeticsModel(ArchiveDbContext db, ArchiveOptions options, FileStorage storage) : ArchivePageModel(db)
{
    private const int ListLimit = 100;

    [BindProperty] public CosmeticForm Form { get; set; } = new();
    [TempData] public string? Message { get; set; }

    public IReadOnlyList<CosmeticDefinition> Items { get; private set; } = [];
    public IReadOnlyList<CosmeticRarity> Rarities { get; private set; } = [];
    public IReadOnlyList<WheelUpload> Wheels { get; private set; } = [];
    public IReadOnlyList<SkinUpload> Skins { get; private set; } = [];
    public IReadOnlyList<Donation> Donations { get; private set; } = [];

    public async Task<IActionResult> OnGetAsync(int? wheel, int? skin)
    {
        if (await AuthorizeAsync() is { } refusal)
            return refusal;

        string? pendingSkin = null;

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
        else if (skin is { } skinId
                 && await Db.Assets.AsNoTracking().FirstOrDefaultAsync(
                     a => a.Id == skinId && a.Type == AssetType.Skin,
                     HttpContext.RequestAborted
                 ) is { } skinAsset)
        {
            Form.Name = skinAsset.Name;
            Form.Kind = CosmeticKind.Skin;
            pendingSkin = skinAsset.ContentHash;
        }

        var formOptions = await LoadAsync();

        if (pendingSkin is not null)
            Form.Value = formOptions.Values
                .FirstOrDefault(v => v.Group == nameof(CosmeticKind.Skin)
                                     && v.Value.EndsWith("|archive/" + pendingSkin, StringComparison.Ordinal)
                )
                ?.Value;

        return Page();
    }

    /// <summary>A wheel's file for the preview. Public downloads refuse one that is still awaiting review.</summary>
    public Task<IActionResult> OnGetWheelAsync(string? hash) => ServeUploadAsync(AssetType.Wheel, hash);

    /// <summary>A skin's file for the preview. Public downloads refuse one that is still awaiting review.</summary>
    public Task<IActionResult> OnGetSkinAsync(string? hash) => ServeUploadAsync(AssetType.Skin, hash);

    private async Task<IActionResult> ServeUploadAsync(AssetType type, string? hash)
    {
        if (await AuthorizeAsync() is { } refusal)
            return refusal;

        var path = await Db.Assets.AsNoTracking()
            .Where(a => a.ContentHash == hash && a.Type == type && a.IsValidated && !a.IsTakedown)
            .Select(a => a.StoragePath)
            .FirstOrDefaultAsync(HttpContext.RequestAborted);

        if (path is null || storage.OpenRead(path) is not { } stream)
            return NotFound();
        Response.Headers.CacheControl = "no-store";

        return File(stream, "application/octet-stream");
    }

    public async Task<IActionResult> OnPostRarityAsync(
        string? id,
        string? tierName,
        string? color,
        int sortOrder,
        int weight,
        int price,
        int duplicatePoints
    )
    {
        if (await AuthorizeAsync() is { } refusal)
            return refusal;

        var ct = HttpContext.RequestAborted;
        var name = tierName?.Trim() ?? "";

        if (!ModelState.IsValid
            || name.Length is 0 or > 40
            || color is not { Length: 7 }
            || color[0] != '#'
            || !int.TryParse(color.AsSpan(1), System.Globalization.NumberStyles.AllowHexSpecifier, null, out var rgb)
            || weight is < 1 or > 1000000 || price is < 1 or > 1000000 || duplicatePoints is < 0 or > 1000000)
            return BadRequest();

        if (await Db.CosmeticRarities.AnyAsync(r => r.Id != id && r.Name.ToLower() == name.ToLower(), ct))
        {
            Message = "That rarity name is already in use.";

            return RedirectToPage();
        }

        CosmeticRarity tier;

        if (string.IsNullOrEmpty(id))
        {
            tier = new CosmeticRarity { Id = $"tier-{Guid.NewGuid():N}" };
            Db.CosmeticRarities.Add(tier);
        }
        else if (await Db.CosmeticRarities.SingleOrDefaultAsync(r => r.Id == id, ct) is { } existing)
            tier = existing;
        else
            return NotFound();

        tier.Name = name;
        tier.Color = rgb;
        tier.SortOrder = sortOrder;
        tier.Weight = weight;
        tier.Price = price;
        tier.DuplicatePoints = duplicatePoints;
        AuthEndpoints.Audit(Db, Account!.Id, "cosmetic_rarity_saved", $"tier={tier.Id}; {name}", HttpContext);
        await Db.SaveChangesAsync(ct);
        Message = $"Saved rarity {name}.";

        return RedirectToPage();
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

    private async Task<CosmeticFormOptions> LoadAsync()
    {
        var ct = HttpContext.RequestAborted;
        var formOptions = await CosmeticFormOptions.LoadAsync(Db, options, ct);
        ViewData[CosmeticFormOptions.ViewDataKey] = formOptions;
        Rarities = formOptions.Rarities;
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
        var approvedSkins = (await Db.CosmeticItems.AsNoTracking()
            .Where(i => i.Kind == CosmeticKind.Skin)
            .Select(i => i.Value)
            .ToListAsync(ct))
            .Select(value => value.Split('|'))
            .Where(parts => parts.Length == 2)
            .Select(parts => parts[1])
            .ToHashSet(StringComparer.Ordinal);
        Skins = (await Db.Assets.AsNoTracking()
            .Where(a => a.Type == AssetType.Skin && a.IsValidated && !a.IsTakedown)
            .OrderByDescending(a => a.Id)
            .Select(
                a => new
                    {
                        a.Id, a.Name, a.ContentHash, Owner = a.Owner != null ? a.Owner.Username : null
                    }
            )
            .ToListAsync(ct))
            .Where(a => !approvedSkins.Contains("archive/" + a.ContentHash))
            .Take(ListLimit)
            .Select(a => new SkinUpload(a.Id, a.Name, a.Owner))
            .ToList();
        Donations = await Db.Donations.AsNoTracking()
            .Where(d => d.UserId == null)
            .OrderByDescending(d => d.Id)
            .Take(ListLimit)
            .ToListAsync(ct);

        return formOptions;
    }
}
