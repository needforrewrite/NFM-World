using Microsoft.EntityFrameworkCore;
using NFMWorld.Archive.Auth;
using NFMWorld.Archive.Data;
using NFMWorld.Archive.Inventory;
using NFMWorldLibrary.Cosmetics;

namespace NFMWorld.Archive.Endpoints;

public static class InventoryEndpoints
{
    public static void MapInventoryEndpoints(this WebApplication app)
    {
        var inventory = app.MapGroup("/inventory").RequireCors(CorsPolicies.CrossOrigin);
        inventory.MapGet("", GetAsync);
        inventory.MapGet("/changes", ChangesAsync);
        inventory.MapPost("/seen", SeenAsync);
        inventory.MapGet("/achievements", AchievementsAsync);
        inventory.MapGet("/catalog", CatalogAsync);
        inventory.MapGet("/shop", ShopAsync);
        inventory.MapPost("/shop/{itemId:int}/buy", BuyAsync);
        inventory.MapGet("/account/{accountId:int}", EntitlementsAsync);
    }

    private static async Task<IResult> ChangesAsync(int pending, HttpContext http, ArchiveDbContext db, CancellationToken ct)
    {
        if (await BearerAccountAsync(http, db, ct) is not { } user)
            return Results.Unauthorized();

        http.Response.Headers.CacheControl = "private, no-store";
        using var listener = new InventoryChanges(user.Id);

        if (await db.InventoryItems.CountAsync(e => e.UserId == user.Id && !e.Seen, ct) != pending)
            return Results.Ok();

        return await listener.WaitAsync(ct) ? Results.Ok() : Results.NoContent();
    }

    private static async Task<IResult> GetAsync(HttpContext http, ArchiveDbContext db, CancellationToken ct)
    {
        if (await BearerAccountAsync(http, db, ct) is not { } user)
            return Results.Unauthorized();

        http.Response.Headers.CacheControl = "private, no-store";

        return Results.Json(
            await CosmeticInventory.ResponseAsync(db, user.Id, ct),
            InventoryJsonContext.Default.InventoryResponse
        );
    }

    private static async Task<IResult> SeenAsync(
        SeenItemsRequest request,
        HttpContext http,
        ArchiveDbContext db,
        CancellationToken ct
    )
    {
        if (await BearerAccountAsync(http, db, ct) is not { } user)
            return Results.Unauthorized();

        // More ids than anyone owns is not a real client.
        if (request.Ids is not { Length: <= 5_000 } ids)
            return Results.BadRequest();

        await db.InventoryItems.Where(e => e.UserId == user.Id && ids.Contains(e.ItemId))
            .ExecuteUpdateAsync(s => s.SetProperty(e => e.Seen, true), ct);

        InventoryChanges.Signal(user.Id);

        return Results.NoContent();
    }

    private static async Task<IResult> AchievementsAsync(HttpContext http, ArchiveDbContext db, CancellationToken ct)
    {
        if (await BearerAccountAsync(http, db, ct) is not { } user)
            return Results.Unauthorized();

        http.Response.Headers.CacheControl = "private, no-store";

        return Results.Json(
            await CosmeticInventory.AchievementsAsync(db, user.Id, ct),
            InventoryJsonContext.Default.AchievementsResponse
        );
    }

    private static async Task<IResult> CatalogAsync(HttpContext http, ArchiveDbContext db, CancellationToken ct)
    {
        if (await BearerAccountAsync(http, db, ct) is not { } user)
            return Results.Unauthorized();

        if (!user.IsModerator)
            return Results.Json(new { error = "Staff only." }, statusCode: StatusCodes.Status403Forbidden);

        // Items of an event that has not begun stay a surprise.
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var tiers = await db.RaritiesAsync(ct);
        var items = await db.CosmeticItems.AsNoTracking()
            .Where(i => i.Enabled && (i.EventStartsAtUnixMs == null || i.EventStartsAtUnixMs <= now))
            .OrderBy(i => i.Id)
            .ToListAsync(ct);

        http.Response.Headers.CacheControl = "private, no-store";

        return Results.Json(
            new EntitlementsResponse([.. items.Select(i => i.ToItem(tiers))]),
            InventoryJsonContext.Default.EntitlementsResponse
        );
    }

    private static async Task<IResult> ShopAsync(HttpContext http, ArchiveDbContext db, CancellationToken ct)
    {
        if (await BearerAccountAsync(http, db, ct) is not { } user)
            return Results.Unauthorized();

        var account = await CosmeticInventory.AccountAsync(db, user.Id, ct);
        var tiers = await db.RaritiesAsync(ct);
        var items = await db.CosmeticItems.AsNoTracking()
            .Where(i => i.Enabled && (i.Source == CosmeticSource.Drop || i.Source == CosmeticSource.Donator))
            .OrderBy(i => i.Id)
            .Select(i => new { Item = i, Owned = db.InventoryItems.Any(e => e.UserId == user.Id && e.ItemId == i.Id) })
            .ToListAsync(ct);
        var entries = items
            .Select(i => i.Item.Source == CosmeticSource.Donator
                ? new ShopEntry(i.Item.ToItem(tiers), 0, i.Owned || account.Supporter, Donator: true)
                : new ShopEntry(i.Item.ToItem(tiers), tiers[i.Item.Rarity].Price, i.Owned)
            )
            .ToArray();

        http.Response.Headers.CacheControl = "private, no-store";

        return Results.Json(
            new ShopResponse(entries, account.MadnessPoints),
            InventoryJsonContext.Default.ShopResponse
        );
    }

    private static async Task<IResult> BuyAsync(HttpContext http, ArchiveDbContext db, int itemId, CancellationToken ct)
    {
        if (await BearerAccountAsync(http, db, ct) is not { } user)
            return Results.Unauthorized();

        var item = await db.CosmeticItems.AsNoTracking()
            .FirstOrDefaultAsync(i => i.Id == itemId && i.Enabled && i.Source == CosmeticSource.Drop, ct);

        if (item is null)
            return Results.NotFound(new { error = "This item is not sold." });

        await CosmeticInventory.AccountAsync(db, user.Id, ct);

        await using (var transaction = await db.Database.BeginTransactionAsync(ct))
        {
            if (!await CosmeticInventory.GrantAsync(db, user.Id, item.Id, CosmeticSource.Drop, ct, seen: true))
                return Results.Conflict(new { error = "You already own this item." });

            var price = await db.CosmeticRarities.Where(r => r.Id == item.Rarity).Select(r => r.Price).SingleAsync(ct);
            var paid = await db.CosmeticAccounts.Where(a => a.UserId == user.Id && a.MadnessPoints >= price)
                .ExecuteUpdateAsync(s => s.SetProperty(a => a.MadnessPoints, a => a.MadnessPoints - price), ct);

            // Disposing without a commit takes the grant back.
            if (paid == 0)
                return Results.Conflict(new { error = "Not enough Madness Points." });

            await transaction.CommitAsync(ct);
        }

        return Results.Json(
            await CosmeticInventory.ResponseAsync(db, user.Id, ct),
            InventoryJsonContext.Default.InventoryResponse
        );
    }

    private static async Task<IResult> EntitlementsAsync(
        HttpRequest request,
        ArchiveDbContext db,
        TrustedServerAuth auth,
        int accountId,
        CancellationToken ct
    )
    {
        var error = auth.Verify(
            "GET",
            $"/inventory/account/{accountId}",
            [],
            request.Headers.Authorization,
            out _
        );

        if (error is not null)
            return Results.Json(new { error }, statusCode: StatusCodes.Status401Unauthorized);

        if (!await db.Users.AnyAsync(u => u.Id == accountId && u.DeletedAt == null, ct))
            return Results.NotFound();

        return Results.Json(
            new EntitlementsResponse(await CosmeticInventory.OwnedAsync(db, accountId, ct)),
            InventoryJsonContext.Default.EntitlementsResponse
        );
    }

    private static Task<User?> BearerAccountAsync(HttpContext http, ArchiveDbContext db, CancellationToken ct)
        => string.IsNullOrEmpty(AuthEndpoints.BearerToken(http))
            ? Task.FromResult<User?>(null)
            : http.GetUserAsync(db, ct);
}
