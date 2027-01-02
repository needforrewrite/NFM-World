using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NFMWorld.Archive.Data;
using NFMWorld.Archive.Endpoints;
using NFMWorld.Archive.Inventory;

namespace NFMWorld.Archive.Pages.Admin;

public sealed class InventoryModel(ArchiveDbContext db) : ArchivePageModel(db)
{
    [TempData] public string? Message { get; set; }
    public User Target { get; private set; } = null!;
    public List<CosmeticDefinition> Items { get; private set; } = [];
    public Dictionary<int, InventoryEntry> Owned { get; private set; } = [];
    public Dictionary<string, CosmeticRarity> Tiers { get; private set; } = [];

    private async Task<IActionResult?> LoadTargetAsync(int userId, CancellationToken ct)
    {
        if (await ResolveAccountAsync() is null)
            return RedirectToLogin();
        if (!IsAdmin
            || await Db.Users.AsNoTracking()
            .FirstOrDefaultAsync(u => u.Id == userId && u.DeletedAt == null, ct) is not { } target)
            return NotFound();

        Target = target;

        return null;
    }

    public async Task<IActionResult> OnGetAsync([FromRoute] int userId, CancellationToken ct)
    {
        if (await LoadTargetAsync(userId, ct) is { } refusal)
            return refusal;

        Items = await Db.CosmeticItems.AsNoTracking().OrderBy(i => i.Kind).ThenBy(i => i.Name).ToListAsync(ct);
        Owned = await Db.InventoryItems.AsNoTracking().Where(e => e.UserId == userId).ToDictionaryAsync(e => e.ItemId, ct);
        Tiers = await Db.RaritiesAsync(ct);

        return Page();
    }

    public async Task<IActionResult> OnPostGrantAllAsync([FromRoute] int userId, CancellationToken ct)
    {
        if (await LoadTargetAsync(userId, ct) is { } refusal)
            return refusal;
        if (userId != Account!.Id)
            return BadRequest();

        return await ApplyAsync(null, false, ct);
    }

    public async Task<IActionResult> OnPostBatchAsync(
        [FromRoute] int userId,
        [FromForm] int[] itemIds,
        [FromForm] string operation,
        CancellationToken ct
    )
    {
        if (await LoadTargetAsync(userId, ct) is { } refusal)
            return refusal;
        if (!ModelState.IsValid || operation is not ("grant" or "revoke") || itemIds.Length == 0)
            return BadRequest();

        return await ApplyAsync(itemIds.Distinct().ToArray(), operation == "revoke", ct);
    }

    private async Task<IActionResult> ApplyAsync(int[]? selection, bool revoke, CancellationToken ct)
    {
        await using var transaction = await Db.Database.BeginTransactionAsync(ct);
        var catalog = Db.CosmeticItems.Select(i => i.Id);
        if (selection != null)
            catalog = catalog.Where(id => selection.Contains(id));
        var ids = await catalog.ToListAsync(ct);

        if (selection != null && ids.Count != selection.Length)
            return BadRequest();

        var userId = Target.Id;
        var inventory = Db.InventoryItems.Where(e => e.UserId == userId);
        var owned = await inventory.Select(e => e.ItemId).ToHashSetAsync(ct);
        var changed = ids.Where(id => owned.Contains(id) == revoke).ToArray();
        if (revoke && changed.Length > 0)
            await inventory.Where(e => changed.Contains(e.ItemId)).ExecuteDeleteAsync(ct);

        var now = DateTimeOffset.UtcNow;

        foreach (var id in changed)
        {
            if (!revoke)
                Db.InventoryItems.Add(new InventoryEntry
                {
                    UserId = userId, ItemId = id, Source = CosmeticSource.AdminGrant, GrantedAt = now, Seen = false
                });
            AuthEndpoints.Audit(
                Db,
                Account!.Id,
                revoke ? "cosmetic_revoked" : "cosmetic_granted",
                $"item={id}; account={userId}",
                HttpContext
            );
        }

        await Db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        if (changed.Length > 0)
            InventoryChanges.Signal(userId);

        Message = $"{(revoke ? "Revoked" : "Granted")} {changed.Length} of {ids.Count} items for {Target.Username}.";

        return RedirectToPage(new { userId });
    }
}
