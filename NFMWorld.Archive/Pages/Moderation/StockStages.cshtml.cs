using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NFMWorld.Archive.Cache;
using NFMWorld.Archive.Data;

namespace NFMWorld.Archive.Pages.Moderation;

public sealed class StockStagesModel(ArchiveDbContext db, FileStorage storage) : ArchivePageModel(db)
{
    public sealed record Row(string Hash, string Name, string GameId, int ListCount);

    public IReadOnlyList<Row> Stages { get; private set; } = [];
    [TempData] public string? Message { get; set; }

    private IQueryable<StockAsset> RetiredStages => Db.StockAssets.Where(
        stage => stage.Type == AssetType.Stage && !stage.IsShipped
    );

    public async Task<IActionResult> OnGetAsync()
    {
        if (await ResolveAccountAsync() is null)
            return RedirectToLogin();
        if (!IsModerator)
            return NotFound();

        Stages = await RetiredStages.OrderBy(stage => stage.Name).ThenBy(stage => stage.ContentHash)
            .Select(stage => new Row(
                    stage.ContentHash,
                    stage.Name,
                    stage.GameId,
                    Db.AssetListEntries.Count(entry => entry.StockHash == stage.ContentHash)
                )
            )
            .ToListAsync(HttpContext.RequestAborted);

        return Page();
    }

    public async Task<IActionResult> OnPostDeleteAsync(string hash)
    {
        if (await ResolveAccountAsync() is null)
            return RedirectToLogin();
        if (!IsModerator)
            return NotFound();

        var ct = HttpContext.RequestAborted;
        string path;

        await using (var transaction = await Db.Database.BeginTransactionAsync(ct))
        {
            var stage = await RetiredStages.SingleOrDefaultAsync(candidate => candidate.ContentHash == hash, ct);

            if (stage is null)
                return NotFound();

            path = stage.StoragePath;
            Db.StockAssets.Remove(stage);
            Db.AuthAudit.Add(new AuthAudit
            {
                UserId = Account!.Id, Event = "moderation", Detail = $"delete-stock-stage: {hash}",
                IpAddress = HttpContext.Connection.RemoteIpAddress?.ToString()
            });
            await Db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }

        await storage.DeleteIfUnreferencedAsync(path, Db, ct);
        await HttpContext.PurgeAssetsAsync([hash]);
        Message = "Stock stage removed from the Archive.";

        return RedirectToPage();
    }
}
