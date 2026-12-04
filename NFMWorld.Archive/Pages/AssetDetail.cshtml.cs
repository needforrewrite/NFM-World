using System.Globalization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NFMWorld.Archive.Data;

namespace NFMWorld.Archive.Pages;

/// <summary>
/// The public page for one uploaded asset. The bytes are still served by
/// <c>/assets/{hash}</c>, which is what the game fetches; this page is the human-readable half.
/// </summary>
public sealed class AssetDetailModel(
    ArchiveDbContext db,
    ArchiveOptions options,
    StageSoundtracks soundtracks,
    AssetThumbnails thumbnails
)
    : ArchivePageModel(db)
{
    public Asset? Asset { get; private set; }

    /// <summary>
    /// The browser build's view of this upload, or null when it has no 3D view. The layout frames
    /// it; the page itself only describes the asset.
    /// </summary>
    public AssetPreview.PreviewRequest? Preview { get; private set; }

    /// <summary>True for the uploader and for an administrator; the page shows the edit link then.</summary>
    public bool CanEdit { get; private set; }
    public bool CanEditThumbnail => Asset is { } asset && StageThumbnailModel.CanEdit(options, Account, asset);
    public StageDetails? Stage { get; private set; }
    public string? ShareThumbnailPath { get; private set; }
    public string ShareDescription { get; private set; } = "";

    /// <summary>Other public uploads by the same creator, newest first.</summary>
    public IReadOnlyList<(int Id, string Name, string Type)> More { get; private set; } = [];

    /// <summary>Published lists this asset belongs to, so its context is visible from the page.</summary>
    public IReadOnlyList<(string PublicId, string Name)> Lists { get; private set; } = [];

    [BindProperty(SupportsGet = true)] public int? CommentsAfter { get; set; }
    [BindProperty] public string? CommentBody { get; set; }
    [TempData] public string? SocialMessage { get; set; }

    public int? ViewerVote { get; private set; }
    public bool CanManageComments { get; private set; }
    public bool CanComment { get; private set; }
    public IReadOnlyList<AssetCommentView> Comments { get; private set; } = [];
    public int? NextCommentCursor { get; private set; }
    public double Stars => AssetSocial.Stars(Asset?.UpvoteCount ?? 0, Asset?.DownvoteCount ?? 0);

    public async Task<IActionResult> OnGetAsync(int id)
    {
        await ResolveAccountAsync();

        Asset = await Db.Assets.Listed()
            .Include(a => a.Owner)
            .FirstOrDefaultAsync(a => a.Id == id);

        if (Asset is null)

            return NotFound();

        CanEdit = Account is not null && (Asset.OwnerId == Account.Id || Account.IsModerator);
        Preview = AssetPreview.Request(options, Asset.Type, Asset.ContentHash);
        if (Asset.Type == AssetType.Stage)
            Stage = await soundtracks.GetDetailsAsync(Asset, HttpContext.RequestAborted);

        ShareThumbnailPath = thumbnails.Url(Asset);
        ShareDescription = DescribeForSharing(Asset);
        ViewData["Title"] = Asset.Name;
        ViewData["Preview"] = Preview;

        if (Asset.Owner is { IsDeleted: false } owner)
        {
            // Newest first by id: SQLite cannot ORDER BY a DateTimeOffset, and ids follow creation order.
            var rows = await Db.Assets.Listed()
                .Where(a => a.OwnerId == owner.Id && a.Id != Asset.Id)
                .OrderByDescending(a => a.Id)
                .Take(6)
                .Select(a => new { a.Id, a.Name, a.Type })
                .ToListAsync();

            More = rows.Select(a => (a.Id, a.Name, a.Type.ToString())).ToList();
        }

        // Only published lists: a draft list is an admin working document, not public context.
        var lists = await Db.AssetListEntries.AsNoTracking()
            .Where(entry => entry.AssetId == Asset.Id && entry.List.IsPublic)
            .OrderBy(entry => entry.List.Name)
            .Select(entry => new { entry.List.PublicId, entry.List.Name })
            .ToListAsync(HttpContext.RequestAborted);

        Lists = lists.Select(list => (list.PublicId, list.Name)).ToArray();

        var now = DateTimeOffset.UtcNow;
        CanManageComments = Account is not null && (Asset.OwnerId == Account.Id || Account.IsModerator);
        CanComment = Account is not null
                     && Asset.CommentsEnabled
                     && !Account.IsBanned(now)
                     && !Account.IsDeleted;

        if (Account is not null)
            ViewerVote = await Db.AssetVotes.AsNoTracking()
                .Where(vote => vote.AssetId == id && vote.UserId == Account.Id)
                .Select(vote => (int?)vote.Value)
                .FirstOrDefaultAsync();

        if (Asset.CommentsEnabled || CanManageComments)
        {
            var ct = HttpContext.RequestAborted;
            const int pageSize = AssetSocial.CommentPageSize;
            var query = Db.AssetComments.AsNoTracking()
                .Include(comment => comment.User)
                .Where(comment => comment.AssetId == id && !comment.IsDeleted);
            if (CommentsAfter is { } cursor)
                query = query.Where(comment => comment.Id < cursor);
            var rows = await query.OrderByDescending(comment => comment.Id).Take(pageSize + 1).ToListAsync(ct);
            var shown = rows.Take(pageSize).ToList();
            Comments = shown.Select(
                comment => new AssetCommentView(
                    comment,
                    Account is not null && (comment.UserId == Account.Id || Account.IsModerator)
                )
            ).ToArray();
            NextCommentCursor = rows.Count > pageSize ? shown[^1].Id : null;
        }

        return Page();
    }

    public async Task<IActionResult> OnPostVoteAsync(int id, int value)
    {
        if (await ResolveAccountAsync() is null)

            return RedirectToLogin();

        if (value is not (1 or -1))

            return BadRequest();

        if (options.ReadOnly)
        {
            SocialMessage = "This archive is not accepting changes.";

            return Redirect($"/asset/{id}#ratings");
        }

        var asset = await Db.Assets.Listed().FirstOrDefaultAsync(row => row.Id == id);

        if (asset is null)

            return NotFound();

        if (asset.OwnerId == Account!.Id)
        {
            SocialMessage = "You cannot rate your own upload.";

            return Redirect($"/asset/{id}#ratings");
        }

        var vote = await Db.AssetVotes.FirstOrDefaultAsync(row => row.AssetId == id && row.UserId == Account.Id);
        var removed = false;

        if (vote is null)
        {
            Db.AssetVotes.Add(
                new AssetVote { AssetId = id, UserId = Account.Id, Value = value, UpdatedAt = DateTimeOffset.UtcNow }
            );
        }
        else if (vote.Value == value)
        {
            Db.AssetVotes.Remove(vote);
            removed = true;
        }
        else
        {
            vote.Value = value;
            vote.UpdatedAt = DateTimeOffset.UtcNow;
        }

        await Db.SaveChangesAsync();
        await AssetSocial.RecountVotesAsync(Db, id, HttpContext.RequestAborted);
        SocialMessage = removed ? "Rating removed." : "Rating saved.";

        return Redirect($"/asset/{id}#ratings");
    }

    public async Task<IActionResult> OnPostCommentAsync(int id)
    {
        if (await ResolveAccountAsync() is null)

            return RedirectToLogin();

        if (options.ReadOnly)
        {
            SocialMessage = "This archive is not accepting changes.";

            return Redirect($"/asset/{id}#comments");
        }

        var asset = await Db.Assets.Listed().FirstOrDefaultAsync(row => row.Id == id);

        if (asset is null)

            return NotFound();

        if (!asset.CommentsEnabled)
        {
            SocialMessage = "Comments are disabled on this upload.";

            return Redirect($"/asset/{id}#comments");
        }

        var now = DateTimeOffset.UtcNow;

        if (Account!.IsBanned(now))
        {
            SocialMessage = "Your account is banned.";

            return Redirect($"/asset/{id}#comments");
        }

        var body = CommentBody?.Trim();

        if (string.IsNullOrEmpty(body) || body.Length > AssetSocial.MaxCommentLength)
        {
            SocialMessage = $"A comment must be 1-{AssetSocial.MaxCommentLength} characters.";

            return Redirect($"/asset/{id}#comments");
        }

        var recent = await Db.AssetComments.CountAsync(
            comment => comment.UserId == Account.Id
                       && comment.CreatedAtUnixMs > now.AddMinutes(-1).ToUnixTimeMilliseconds()
        );

        if (recent >= AssetSocial.CommentsPerMinute)
        {
            SocialMessage = "You are commenting too quickly. Wait a moment.";

            return Redirect($"/asset/{id}#comments");
        }

        Db.AssetComments.Add(
            new AssetComment
            {
                AssetId = id,
                UserId = Account.Id,
                Body = body,
                CreatedAtUnixMs = now.ToUnixTimeMilliseconds()
            }
        );
        await Db.SaveChangesAsync();

        return Redirect($"/asset/{id}#comments");
    }

    public async Task<IActionResult> OnPostDeleteCommentAsync(int id, int commentId)
    {
        if (await ResolveAccountAsync() is null)

            return RedirectToLogin();

        if (options.ReadOnly)
        {
            SocialMessage = "This archive is not accepting changes.";

            return Redirect($"/asset/{id}#comments");
        }

        var comment = await Db.AssetComments
            .FirstOrDefaultAsync(row => row.Id == commentId && row.AssetId == id && !row.IsDeleted);

        if (comment is null)

            return NotFound();

        if (comment.UserId != Account!.Id && !Account.IsModerator)

            return Forbid();

        comment.IsDeleted = true;
        comment.DeletedAt = DateTimeOffset.UtcNow;
        comment.DeletedByUserId = Account.Id;
        await Db.SaveChangesAsync();
        SocialMessage = "Comment removed.";

        return Redirect($"/asset/{id}#comments");
    }

    public async Task<IActionResult> OnPostToggleCommentsAsync(int id)
    {
        if (await ResolveAccountAsync() is null)

            return RedirectToLogin();

        if (options.ReadOnly)
        {
            SocialMessage = "This archive is not accepting changes.";

            return Redirect($"/asset/{id}#comments");
        }

        var asset = await Db.Assets.FirstOrDefaultAsync(row => row.Id == id);

        if (asset is null)

            return NotFound();

        if (asset.OwnerId != Account!.Id && !Account.IsModerator)

            return Forbid();

        asset.CommentsEnabled = !asset.CommentsEnabled;
        await Db.SaveChangesAsync();
        SocialMessage = asset.CommentsEnabled ? "Comments enabled." : "Comments disabled.";

        return Redirect($"/asset/{id}#comments");
    }

    private static string DescribeForSharing(Asset asset)
    {
        var type = asset.Type == AssetType.StagePiece ? "Stage piece" : asset.Type.ToString();
        var byline = asset.Owner is { IsDeleted: false } owner ? $"{type} by {owner.Username}" : type;
        var description = string.Join(' ', (asset.Description ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

        if (description.Length == 0)

            return $"{byline} on the NFM World Archive.";

        var text = new StringInfo(description);
        if (text.LengthInTextElements > 200)
            description = text.SubstringByTextElements(0, 200).TrimEnd() + "…";

        return $"{byline} · {description}";
    }

    public static string FormatSize(long bytes)
        => bytes switch
        {
            < 1024 => $"{bytes} B",
            < 1024 * 1024 => $"{bytes / 1024.0:0.#} KB",
            _ => $"{bytes / (1024.0 * 1024.0):0.#} MB"
        };
}

public sealed record AssetCommentView(AssetComment Comment, bool CanDelete);
