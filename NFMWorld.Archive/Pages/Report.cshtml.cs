using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using NFMWorld.Archive.Data;

namespace NFMWorld.Archive.Pages;

/// <summary>Report an asset, a comment or a profile for staff review.</summary>
public sealed class ReportModel(ArchiveDbContext db, ArchiveOptions options) : ArchivePageModel(db)
{
    [BindProperty(SupportsGet = true)] public string? Kind { get; set; }
    [BindProperty(SupportsGet = true)] public int Id { get; set; }
    [BindProperty] public string? Reason { get; set; }
    [BindProperty] public string? Details { get; set; }

    public ReportTargetKind TargetKind { get; private set; }
    public string TargetLabel { get; private set; } = "";
    public string TargetUrl { get; private set; } = "";
    public string? Error { get; private set; }
    public bool Submitted { get; private set; }
    public bool CanReport { get; private set; }

    public async Task<IActionResult> OnGetAsync()
    {
        await ResolveAccountAsync();

        return await LoadTargetAsync();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        if (await ResolveAccountAsync() is null)

            return RedirectToLogin();

        var loaded = await LoadTargetAsync();

        if (loaded is not PageResult)

            return loaded;

        if (options.ReadOnly)
        {
            Error = "This archive is not accepting reports.";

            return Page();
        }

        if (!CanReport)
        {
            Error = "You cannot report your own content.";

            return Page();
        }

        if (!Enum.TryParse<ReportReason>(Reason, true, out var reason))
            reason = ReportReason.Other;

        var details = Details?.Trim();

        if (details is { Length: > AssetSocial.MaxReportDetailsLength })
        {
            Error = $"Details must be at most {AssetSocial.MaxReportDetailsLength} characters.";

            return Page();
        }

        var ct = HttpContext.RequestAborted;
        await using var transaction = TargetKind == ReportTargetKind.Comment
            ? await Db.Database.BeginTransactionAsync(ct)
            : null;
        var target = await FindTargetAsync();

        if (target is null)

            return NotFound();

        var duplicate = await Db.Reports.AnyAsync(
            report => report.ReporterUserId == Account!.Id
                      && report.TargetKind == TargetKind
                      && report.TargetId == Id
                      && report.Status == ReportStatus.Open
        );

        if (duplicate)
        {
            Error = "You already have an open report for this.";

            return Page();
        }

        Db.Reports.Add(
            new Report
            {
                ReporterUserId = Account!.Id,
                TargetKind = TargetKind,
                TargetId = Id,
                TargetUserId = target.OwnerId,
                Reason = reason,
                Details = string.IsNullOrWhiteSpace(details) ? null : details
            }
        );
        await Db.SaveChangesAsync(ct);
        if (transaction is not null)
            await transaction.CommitAsync(ct);
        Submitted = true;

        return Page();
    }

    private async Task<IActionResult> LoadTargetAsync()
    {
        if (!Enum.TryParse<ReportTargetKind>(Kind, true, out var kind))
            kind = ReportTargetKind.Asset;

        TargetKind = kind;

        var target = await FindTargetAsync();

        if (target is null)

            return NotFound();

        TargetLabel = target.Label;
        TargetUrl = target.Url;
        CanReport = Account is not null && target.OwnerId != Account.Id;

        return Page();
    }

    private async Task<TargetInfo?> FindTargetAsync()
    {
        if (Id <= 0)

            return null;

        switch (TargetKind)
        {
            case ReportTargetKind.Asset:
                var asset = await Db.Assets.Listed().AsNoTracking()
                    .Where(row => row.Id == Id)
                    .Select(row => new { row.Id, row.Name, row.OwnerId })
                    .FirstOrDefaultAsync();

                return asset is null
                    ? null
                    : new TargetInfo($"Asset: {asset.Name}", $"/asset/{asset.Id}", asset.OwnerId);

            case ReportTargetKind.Comment:

                if (!await ArchiveSettings.ReadCommentsEnabledAsync(Db, HttpContext.RequestAborted))
                    return null;

                var comment = await Db.AssetComments.AsNoTracking()
                    .Where(row => row.Id == Id
                                  && !row.IsDeleted
                                  && row.Asset.IsPublic
                                  && !row.Asset.IsTakedown
                                  && (row.Asset.ReviewStatus == AssetReviewStatus.Verified
                                      || row.Asset.ReviewStatus == AssetReviewStatus.Legacy)
                    )
                    .Select(row => new { row.Id, row.AssetId, row.UserId, AssetName = row.Asset.Name })
                    .FirstOrDefaultAsync();

                return comment is null
                    ? null
                    : new TargetInfo(
                        $"Comment on {comment.AssetName}",
                        AssetSocial.CommentUrl(comment.AssetId, comment.Id),
                        comment.UserId
                    );

            default:
                var profile = await Db.Users.AsNoTracking()
                    .Where(user => user.Id == Id && user.DeletedAt == null)
                    .Select(user => new { user.Id, user.Username })
                    .FirstOrDefaultAsync();

                return profile is null
                    ? null
                    : new TargetInfo($"Profile: {profile.Username}", $"/profile/{profile.Id}", profile.Id);
        }
    }

    private sealed record TargetInfo(string Label, string Url, int? OwnerId);
}
