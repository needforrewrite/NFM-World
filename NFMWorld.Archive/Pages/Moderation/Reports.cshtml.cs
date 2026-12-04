using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NFMWorld.Archive.Data;

namespace NFMWorld.Archive.Pages.Moderation;

/// <summary>Staff queue for asset, comment and profile reports.</summary>
public sealed class ReportsModel(ArchiveDbContext db) : ArchivePageModel(db)
{
    [BindProperty(SupportsGet = true)] public string? StatusFilter { get; set; } = "open";
    [BindProperty(SupportsGet = true)] public int? After { get; set; }
    [BindProperty] public string? Note { get; set; }
    [TempData] public string? Message { get; set; }

    public ReportStatus? Status { get; private set; }
    public IReadOnlyList<ReportRow> Rows { get; private set; } = [];
    public int? NextCursor { get; private set; }

    public async Task<IActionResult> OnGetAsync(string? status)
    {
        var redirect = await AuthorizeAsync();

        if (redirect is not null)

            return redirect;

        Status = (status ?? StatusFilter)?.ToLowerInvariant() switch
        {
            "resolved" => ReportStatus.Resolved,
            "dismissed" => ReportStatus.Dismissed,
            "all" => null,
            _ => ReportStatus.Open
        };

        var ct = HttpContext.RequestAborted;
        IQueryable<Report> query = Db.Reports.AsNoTracking().Include(report => report.Reporter);
        if (!await ArchiveSettings.ReadCommentsEnabledAsync(Db, ct))
            query = query.Where(report => report.TargetKind != ReportTargetKind.Comment);
        if (Status is { } activeStatus)
            query = query.Where(report => report.Status == activeStatus);
        if (After is { } cursor)
            query = query.Where(report => report.Id < cursor);

        var reports = await query.OrderByDescending(report => report.Id).Take(101).ToListAsync(ct);
        var shown = reports.Take(100).ToList();
        NextCursor = reports.Count > 100 ? shown[^1].Id : null;

        var assetIds = shown.Where(r => r.TargetKind == ReportTargetKind.Asset).Select(r => r.TargetId).ToArray();
        var commentIds = shown.Where(r => r.TargetKind == ReportTargetKind.Comment).Select(r => r.TargetId).ToArray();
        var profileIds = shown.Where(r => r.TargetKind == ReportTargetKind.Profile).Select(r => r.TargetId).ToArray();

        var assets = await Db.Assets.AsNoTracking().Where(asset => assetIds.Contains(asset.Id))
            .Select(asset => new { asset.Id, asset.Name }).ToDictionaryAsync(asset => asset.Id, ct);
        var comments = await Db.AssetComments.AsNoTracking().Where(comment => commentIds.Contains(comment.Id))
            .Select(comment => new { comment.Id, comment.AssetId, comment.Body })
            .ToDictionaryAsync(comment => comment.Id, ct);
        var profiles = await Db.Users.AsNoTracking().Where(user => profileIds.Contains(user.Id))
            .Select(user => new { user.Id, user.Username })
            .ToDictionaryAsync(user => user.Id, ct);

        Rows = shown.Select(
            report =>
            {
                var (label, url) = report.TargetKind switch
                {
                    ReportTargetKind.Asset when assets.TryGetValue(report.TargetId, out var asset)
                        => (asset.Name, $"/asset/{asset.Id}"),
                    ReportTargetKind.Comment when comments.TryGetValue(report.TargetId, out var comment)
                        => (Snippet(comment.Body), AssetSocial.CommentUrl(comment.AssetId, comment.Id)),
                    ReportTargetKind.Profile when profiles.TryGetValue(report.TargetId, out var profile)
                        => (profile.Username, $"/profile/{profile.Id}"),
                    _ => ("(removed)", null)
                };

                return new ReportRow(
                    report,
                    report.Reporter?.IsDeleted == false ? report.Reporter.Username : "Deleted account",
                    AssetSocial.TargetLabel(report.TargetKind),
                    label,
                    url
                );
            }
        ).ToArray();

        return Page();
    }

    public Task<IActionResult> OnPostResolveAsync(int id) => SetStatusAsync(id, ReportStatus.Resolved);

    public Task<IActionResult> OnPostDismissAsync(int id) => SetStatusAsync(id, ReportStatus.Dismissed);

    private async Task<IActionResult> SetStatusAsync(int id, ReportStatus status)
    {
        var redirect = await AuthorizeAsync();

        if (redirect is not null)

            return redirect;

        var ct = HttpContext.RequestAborted;
        var report = await Db.Reports.FirstOrDefaultAsync(row => row.Id == id, ct);

        if (report is null)

            return NotFound();

        await using var transaction = report.TargetKind == ReportTargetKind.Comment
            ? await Db.Database.BeginTransactionAsync(ct)
            : null;

        if (transaction is not null && !await ArchiveSettings.ReadCommentsEnabledAsync(Db, ct))
            return NotFound();

        if (report.Status == ReportStatus.Open)
        {
            report.Status = status;
            report.ResolvedAt = DateTimeOffset.UtcNow;
            report.ResolvedByUserId = Account!.Id;
            report.ResolutionNote = string.IsNullOrWhiteSpace(Note) ? null : Note.Trim();
            await Db.SaveChangesAsync(ct);
            if (transaction is not null)
                await transaction.CommitAsync(ct);
            Message = status == ReportStatus.Resolved ? "Report resolved." : "Report dismissed.";
        }

        return RedirectToPage("/Moderation/Reports", new { status = StatusFilter });
    }

    private async Task<IActionResult?> AuthorizeAsync()
    {
        if (await ResolveAccountAsync() is null)

            return RedirectToLogin();

        return Account!.IsModerator ? null : NotFound();
    }

    private static string Snippet(string body)
    {
        body = body.Trim().ReplaceLineEndings(" ");

        return body.Length <= 80 ? body : body[..80] + "…";
    }

    public sealed record ReportRow(Report Report, string Reporter, string Kind, string TargetLabel, string? TargetUrl);
}
