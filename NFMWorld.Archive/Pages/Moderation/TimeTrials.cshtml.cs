using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NFMWorld.Archive.Data;
using NFMWorldLibrary.Files;

namespace NFMWorld.Archive.Pages.Moderation;

/// <summary>
/// Staff control over submitted time trials: a replay that should not be public is removed
/// outright, and an administrator can clear the board to start from a clean slate.
/// </summary>
public sealed class TimeTrialsModel(ArchiveDbContext db, FileStorage storage) : ArchivePageModel(db)
{
    [BindProperty(SupportsGet = true)] public string? Query { get; set; }
    [BindProperty(SupportsGet = true)] public string? StageHash { get; set; }
    [BindProperty(SupportsGet = true)] public string? CarHash { get; set; }
    [BindProperty(SupportsGet = true)] public int? After { get; set; }

    public IReadOnlyList<TimeTrial> Rows { get; private set; } = [];
    public int? NextCursor { get; private set; }
    public int TotalCount { get; private set; }

    [TempData] public string? StatusMessage { get; set; }

    public async Task<IActionResult> OnGetAsync()
    {
        if (await ResolveAccountAsync() is null)

            return RedirectToLogin();
        if (!IsModerator)

            return NotFound();

        await LoadAsync(HttpContext.RequestAborted);

        return Page();
    }

    private async Task LoadAsync(CancellationToken ct)
    {
        const int page = 50;
        var q = Db.TimeTrials.Include(t => t.User).AsQueryable();

        if (StageHash is { Length: > 0 })
            q = q.Where(t => t.StageHash == StageHash);
        if (CarHash is { Length: > 0 })
            q = q.Where(t => t.CarHash == CarHash);

        Query = Query?.Trim();

        if (Query is { Length: > 0 } query)
        {
            if (int.TryParse(query, out var id))
                q = q.Where(t => t.Id == id);
            else
            {
                var pattern = "%" + Sql.LikeEscape(query) + "%";
                q = q.Where(t => EF.Functions.Like(t.StageName, pattern, "\\")
                                 || EF.Functions.Like(t.CarName, pattern, "\\")
                                 || EF.Functions.Like(t.User.Username, pattern, "\\")
                );
            }
        }

        TotalCount = await q.CountAsync(ct);

        if (After is { } cursor)
            q = q.Where(t => t.Id < cursor);

        var rows = await q.OrderByDescending(t => t.Id).Take(page + 1).ToListAsync(ct);
        NextCursor = rows.Count > page ? rows[page - 1].Id : null;
        Rows = rows.Take(page).ToList();
    }

    public Task<IActionResult> OnPostDeleteAsync(int id, string? query, string? stageHash, string? carHash, int? after)
        => DeleteAsync(id, query, stageHash, carHash, after);

    private async Task<IActionResult> DeleteAsync(
        int id,
        string? query,
        string? stageHash,
        string? carHash,
        int? after
    )
    {
        if (await ResolveAccountAsync() is null)

            return RedirectToLogin();
        if (!IsModerator)

            return NotFound();

        var entry = await Db.TimeTrials.FirstOrDefaultAsync(t => t.Id == id, HttpContext.RequestAborted);

        if (entry is not null)
        {
            Db.TimeTrials.Remove(entry);
            Db.AuthAudit.Add(
                new AuthAudit
                {
                    UserId = Account!.Id,
                    Event = "timetrial-delete",
                    Detail = $"#{id} {entry.StageName} / {entry.CarName}",
                    IpAddress = HttpContext.Connection.RemoteIpAddress?.ToString()
                }
            );
            await Db.SaveChangesAsync(HttpContext.RequestAborted);

            // Replays are content-addressed, so the file may still be another row's recording.
            await storage.DeleteIfUnreferencedAsync(entry.StoragePath, Db, HttpContext.RequestAborted);
            StatusMessage = $"Deleted time trial #{id}.";
        }

        return RedirectToPage(Route(query, stageHash, carHash, after));
    }

    public async Task<IActionResult> OnPostDeleteAllAsync(string? confirm)
    {
        if (await ResolveAccountAsync() is null)

            return RedirectToLogin();
        if (!IsAdmin)

            return NotFound();

        if (!string.Equals(confirm, "DELETE", StringComparison.Ordinal))
        {
            StatusMessage = "Type DELETE to clear every submitted time trial.";

            return RedirectToPage();
        }

        var paths = await Db.TimeTrials
            .Select(t => t.StoragePath)
            .Distinct()
            .ToListAsync(HttpContext.RequestAborted);
        var count = await Db.TimeTrials.ExecuteDeleteAsync(HttpContext.RequestAborted);

        Db.AuthAudit.Add(
            new AuthAudit
            {
                UserId = Account!.Id,
                Event = "timetrial-delete-all",
                Detail = $"{count} submissions",
                IpAddress = HttpContext.Connection.RemoteIpAddress?.ToString()
            }
        );
        await Db.SaveChangesAsync(HttpContext.RequestAborted);

        foreach (var path in paths)
            await storage.DeleteIfUnreferencedAsync(path, Db, HttpContext.RequestAborted);

        StatusMessage = count
                        == 0 ? "There were no time trials to delete." : $"Deleted {count} time trials. The boards are empty.";

        return RedirectToPage();
    }

    private Dictionary<string, string> Route(string? query, string? stageHash, string? carHash, int? after)
    {
        Dictionary<string, string> route = [];

        if (!string.IsNullOrWhiteSpace(query))
            route["query"] = query;
        if (!string.IsNullOrWhiteSpace(stageHash))
            route["stageHash"] = stageHash;
        if (!string.IsNullOrWhiteSpace(carHash))
            route["carHash"] = carHash;
        if (after is { } cursor)
            route["after"] = cursor.ToString(System.Globalization.CultureInfo.InvariantCulture);

        return route;
    }
}
