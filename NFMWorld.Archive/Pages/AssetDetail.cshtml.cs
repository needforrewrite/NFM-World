using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NFMWorld.Archive.Data;
using NFMWorld.Archive.Moderation;
using NFMWorldLibrary.Multiplayer;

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
    public int SaveCount { get; private set; }

    /// <summary>
    /// The browser build's view of this upload, or null when it has no 3D view. The layout frames
    /// it; the page itself only describes the asset.
    /// </summary>
    public AssetPreview.PreviewRequest? Preview { get; private set; }

    /// <summary>True for the uploader and for an administrator; the page shows the edit link then.</summary>
    public bool CanEdit { get; private set; }

    /// <summary>
    /// Direct download stays with the uploader and staff; everyone else saves the upload to their
    /// library, which is how the game client gets it.
    /// </summary>
    public bool CanDownload { get; private set; }

    /// <summary>This kind can live in a player's library, so the save toggle applies.</summary>
    public bool SupportsSaving { get; private set; }

    public bool IsSaved { get; private set; }

    /// <summary>Who verified the current file, shown only to moderators and administrators.</summary>
    public string? VerifiedBy { get; private set; }
    public bool CanEditThumbnail => Asset is { } asset && StageThumbnailModel.CanEdit(options, Account, asset);
    public StageDetails? Stage { get; private set; }
    public string? ShareThumbnailPath { get; private set; }
    public string ShareDescription { get; private set; } = "";

    /// <summary>Other public uploads by the same creator, newest first.</summary>
    public IReadOnlyList<(int Id, string Name, string Type)> More { get; private set; } = [];

    /// <summary>Published lists this asset belongs to, so its context is visible from the page.</summary>
    public IReadOnlyList<(string PublicId, string Name)> Lists { get; private set; } = [];

    [BindProperty(SupportsGet = true)] public int? CommentsAfter { get; set; }
    [BindProperty(SupportsGet = true)] public int? Thread { get; set; }

    [BindProperty(Name = "comment", SupportsGet = true)]
    public int? FocusedCommentId { get; set; }
    [BindProperty] public string? CommentBody { get; set; }
    [TempData] public string? RatingMessage { get; set; }
    [TempData] public string? CommentMessage { get; set; }
    [TempData] public string? SaveMessage { get; set; }

    public int? ViewerVote { get; private set; }
    public bool ArchiveCommentsEnabled { get; private set; }
    public bool CanManageComments { get; private set; }
    public bool CanComment { get; private set; }
    public IReadOnlyList<AssetCommentThread> CommentThreads { get; private set; } = [];
    public int? NextCommentCursor { get; private set; }

    public async Task<IActionResult> OnGetAsync(int id)
    {
        await ResolveAccountAsync();

        Asset = await Db.Assets.Servable()
            .Include(a => a.Owner)
            .FirstOrDefaultAsync(a => a.Id == id);

        // Ids are guessable and the page shows the hash, so an unlisted upload's page is not public.
        if (Asset is null
            || !Asset.IsListed && (Account is null || Asset.OwnerId != Account.Id && !Account.IsModerator))
            return NotFound();

        SaveCount = await Db.SavedAssets.CountAsync(entry => entry.AssetId == id, HttpContext.RequestAborted);
        CanEdit = Account is not null && (Asset.OwnerId == Account.Id || Account.IsModerator);
        CanDownload = Account is not null && (Asset.OwnerId == Account.Id || Account.IsModerator);
        if (Account?.IsModerator == true && Asset.ReviewStatus == AssetReviewStatus.Verified)
            VerifiedBy = await ResolveVerifiedByAsync(Asset, HttpContext.RequestAborted);
        SupportsSaving = Asset.IsListed && CanBeSaved(Asset);
        IsSaved = SupportsSaving
                  && Account is not null
                  && await Db.SavedAssets.AnyAsync(
                      entry => entry.UserId == Account.Id && entry.AssetId == id,
                      HttpContext.RequestAborted
                  );
        Preview = AssetPreview.Request(options, Asset.Type, Asset.ContentHash);
        if (Asset.Type == AssetType.Stage)
            Stage = await soundtracks.GetDetailsAsync(Asset, HttpContext.RequestAborted);

        ShareThumbnailPath = Asset.IsListed ? thumbnails.Url(Asset) : null;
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

        ArchiveCommentsEnabled = Asset.IsListed
                                 && await ArchiveSettings.ReadCommentsEnabledAsync(Db, HttpContext.RequestAborted);
        var now = DateTimeOffset.UtcNow;
        CanManageComments = ArchiveCommentsEnabled && Account is not null && (Asset.OwnerId == Account.Id || Account.IsModerator);
        CanComment = ArchiveCommentsEnabled
                     && Account is not null
                     && Asset.CommentsEnabled
                     && !Account.IsBanned(now)
                     && !Account.IsDeleted;

        if (Account is not null)
            ViewerVote = await Db.AssetVotes.AsNoTracking()
                .Where(vote => vote.AssetId == id && vote.UserId == Account.Id)
                .Select(vote => (int?)vote.Value)
                .FirstOrDefaultAsync();

        if (ArchiveCommentsEnabled && (Asset.CommentsEnabled || CanManageComments))
            await LoadCommentsAsync(id);

        return Page();
    }

    private async Task<string> ResolveVerifiedByAsync(Asset asset, CancellationToken ct)
    {
        var hash = asset.ContentHash;
        var normal = AssetModeration.VerificationReason(asset.Id, hash, pendingReplacement: false);
        var pending = AssetModeration.VerificationReason(asset.Id, hash, pendingReplacement: true);
        var actor = await Db.ModerationActions.AsNoTracking()
            .Where(action => action.Action == ModerationActionKind.VerifyAsset
                             && (action.Reason == normal || action.Reason == pending)
            )
            .OrderByDescending(action => action.Id)
            .Select(action => action.ActorName)
            .FirstOrDefaultAsync(ct);

        if (!string.IsNullOrWhiteSpace(actor))
            return actor;

        return asset.Owner is { IsVerifiedUploader: true, DeletedAt: null }
            ? "Automatic (verified uploader)"
            : "Not recorded";
    }

    private async Task LoadCommentsAsync(int assetId)
    {
        var ct = HttpContext.RequestAborted;
        var comments = Db.AssetComments.AsNoTracking().Where(comment => comment.AssetId == assetId);
        var focused = FocusedCommentId is { } focusId
            ? await comments.Where(comment => comment.Id == focusId)
                .Select(comment => new { comment.Id, comment.ParentCommentId })
                .FirstOrDefaultAsync(ct)
            : null;

        if (focused is not null)
            Thread = focused.ParentCommentId ?? focused.Id;

        var isThread = Thread is not null;
        var replyCursor = isThread ? CommentsAfter : null;
        var focusReply = focused?.ParentCommentId is not null ? focused.Id : (int?)null;
        var threadPageSize = isThread ? 1 : AssetSocial.CommentPageSize;
        var replyPageSize = isThread ? AssetSocial.CommentPageSize : 3;
        var roots = comments.Where(comment => comment.ParentCommentId == null
                                              && (!comment.IsDeleted
                                                  || comment.Replies.Any(
                                                      reply => !reply.IsDeleted && reply.AssetId == assetId
                                                  ))
        );
        if (Thread is { } thread)
            roots = roots.Where(comment => comment.Id == thread);
        else if (CommentsAfter is { } cursor)
            roots = roots.Where(comment => comment.Id < cursor);

        var rows = await roots
            .OrderByDescending(comment => comment.Id)
            .Take(threadPageSize + 1)
            .Include(comment => comment.User)
            .ToListAsync(ct);

        if (rows.Count == 0)
            return;

        var threadPage = rows.Take(threadPageSize).ToArray();
        var threadIds = JsonSerializer.Serialize(threadPage.Select(root => root.Id));
        var replyRows = await Db.AssetComments
            .FromSql(
                $"""
                 SELECT * FROM (
                     SELECT *, ROW_NUMBER() OVER (PARTITION BY "ParentCommentId" ORDER BY "Id" DESC) AS "ReplyNumber"
                     FROM "AssetComments"
                     WHERE "AssetId" = {assetId} AND "IsDeleted" = 0
                       AND "ParentCommentId" IN (SELECT value FROM json_each({threadIds}))
                       AND "Id" < {(long?)replyCursor ?? (long)int.MaxValue + 1}
                       AND "Id" <= {focusReply ?? int.MaxValue}
                 )
                 WHERE "ReplyNumber" <= {replyPageSize + 1}
                 """
            )
            .AsNoTracking()
            .Include(reply => reply.User)
            .OrderByDescending(reply => reply.Id)
            .ToListAsync(ct);
        var repliesByThread = replyRows.ToLookup(reply => reply.ParentCommentId);

        AssetCommentView View(AssetComment comment) => new(
            comment,
            !comment.IsDeleted && Account is not null && (comment.UserId == Account.Id || Account.IsModerator),
            CanComment && !comment.IsDeleted && comment.ParentCommentId is null
        );

        CommentThreads = threadPage.Select(root =>
            {
                var replies = repliesByThread[root.Id].Take(replyPageSize + 1).ToArray();

                return new AssetCommentThread(
                    View(root),
                    replies.Take(replyPageSize).Reverse().Select(View).ToArray(),
                    replies.Length > replyPageSize ? replies[replyPageSize - 1].Id : null
                );
            }
        ).ToArray();
        NextCommentCursor = rows.Count > threadPageSize ? rows[threadPageSize - 1].Id : null;
    }

    /// <summary>Adds this upload to the viewer's library, or removes it when already saved.</summary>
    public async Task<IActionResult> OnPostSaveAsync(int id)
    {
        if (await ResolveAccountAsync() is null)
            return RedirectToLogin();

        if (options.ReadOnly)
        {
            SaveMessage = "This archive is not accepting changes.";

            return Redirect($"/asset/{id}");
        }

        var asset = await Db.Assets.Listed().FirstOrDefaultAsync(row => row.Id == id);

        if (asset is null || !CanBeSaved(asset))
            return NotFound();

        var ct = HttpContext.RequestAborted;
        var entry = await Db.SavedAssets.FirstOrDefaultAsync(
            row => row.UserId == Account!.Id && row.AssetId == id,
            ct
        );

        if (entry is null)
        {
            Db.SavedAssets.Add(new SavedAsset { UserId = Account!.Id, AssetId = id });
            SaveMessage = $"Saved. This {asset.Type} is now in your library.";
        }
        else
        {
            Db.SavedAssets.Remove(entry);
            SaveMessage = "Removed from your library.";
        }

        await Db.SaveChangesAsync(ct);

        return Redirect($"/asset/{id}");
    }

    public async Task<IActionResult> OnPostVoteAsync(int id, int value)
    {
        var wantsJson = Request.GetTypedHeaders().Accept?.Any(type => type.MediaType == "application/json") == true;

        if (await ResolveAccountAsync() is null)
            return wantsJson
                ? new JsonResult(new { message = "Sign in again to rate this upload." }) { StatusCode = 401 }
                : RedirectToLogin();

        if (value is not (1 or -1))
            return BadRequest();

        if (options.ReadOnly)
            return RejectVote("This archive is not accepting changes.");

        var asset = await Db.Assets.Listed().FirstOrDefaultAsync(row => row.Id == id);

        if (asset is null)
            return NotFound();

        if (asset.OwnerId == Account!.Id)
            return RejectVote("You cannot rate your own upload.");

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
        var cancellationToken = HttpContext.RequestAborted;
        await AssetSocial.RecountVotesAsync(Db, id, cancellationToken);
        var message = removed ? "Rating removed." : "Rating saved.";

        if (wantsJson)
        {
            var counts = await Db.Assets.Where(row => row.Id == id)
                .Select(row => new { row.UpvoteCount, row.DownvoteCount })
                .SingleOrDefaultAsync(cancellationToken);

            if (counts is null)
                return NotFound();

            return new JsonResult(new
            {
                viewerVote = removed ? (int?)null : value,
                countLabel = AssetSocial.VoteCountLabel(counts.UpvoteCount, counts.DownvoteCount),
                ratingLabel = AssetSocial.RatingLabel(counts.UpvoteCount, counts.DownvoteCount),
                ratingPercent = Math.Round(AssetSocial.Stars(counts.UpvoteCount, counts.DownvoteCount) * 20, 2),
                message
            });
        }

        RatingMessage = message;

        return Redirect($"/asset/{id}#ratings");

        IActionResult RejectVote(string reason)
        {
            if (wantsJson)
                return new JsonResult(new { message = reason }) { StatusCode = 403 };

            RatingMessage = reason;

            return Redirect($"/asset/{id}#ratings");
        }
    }

    public async Task<IActionResult> OnPostCommentAsync(int id, int? parentCommentId)
    {
        if (await ResolveAccountAsync() is null)
            return RedirectToLogin();

        if (!ModelState.IsValid)
            return BadRequest();

        if (options.ReadOnly)
        {
            CommentMessage = "This archive is not accepting changes.";

            return Redirect($"/asset/{id}#comments");
        }

        var ct = HttpContext.RequestAborted;
        await using var transaction = await Db.Database.BeginTransactionAsync(ct);

        if (!await ArchiveSettings.ReadCommentsEnabledAsync(Db, ct))
            return NotFound();

        var asset = await Db.Assets.Listed().FirstOrDefaultAsync(row => row.Id == id, ct);

        if (asset is null)
            return NotFound();

        if (!asset.CommentsEnabled)
            return Redirect($"/asset/{id}#comments");

        var threadUrl = $"/asset/{id}#comments";

        if (parentCommentId is { } parentId)
        {
            var parentExists = await Db.AssetComments.AnyAsync(
                comment => comment.Id == parentId
                           && comment.AssetId == id
                           && comment.ParentCommentId == null
                           && !comment
                    .IsDeleted,
                ct
            );

            if (!parentExists)
            {
                CommentMessage = "This comment is no longer available for replies.";

                return Redirect(threadUrl);
            }

            threadUrl = $"/asset/{id}?thread={parentId}#comments";
        }

        var now = DateTimeOffset.UtcNow;

        if (Account!.IsBanned(now))
        {
            CommentMessage = "Your account is banned.";

            return Redirect(threadUrl);
        }

        var body = CommentBody?.Trim();

        if (string.IsNullOrEmpty(body) || body.Length > AssetSocial.MaxCommentLength)
        {
            CommentMessage = $"A comment must be 1-{AssetSocial.MaxCommentLength} characters.";

            return Redirect(threadUrl);
        }

        var recent = await Db.AssetComments.CountAsync(
            comment => comment.UserId == Account.Id
                       && comment.CreatedAtUnixMs > now.AddMinutes(-1).ToUnixTimeMilliseconds(),
            ct
        );

        if (recent >= AssetSocial.CommentsPerMinute)
        {
            CommentMessage = "You are commenting too quickly. Wait a moment.";

            return Redirect(threadUrl);
        }

        var savedComment = new AssetComment
        {
            AssetId = id,
            ParentCommentId = parentCommentId,
            UserId = Account.Id,
            Body = body,
            CreatedAtUnixMs = now.ToUnixTimeMilliseconds()
        };
        Db.AssetComments.Add(savedComment);
        await Db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);

        return Redirect(parentCommentId is null ? threadUrl : AssetSocial.CommentUrl(id, savedComment.Id));
    }

    public async Task<IActionResult> OnPostDeleteCommentAsync(int id, int commentId)
    {
        if (await ResolveAccountAsync() is null)
            return RedirectToLogin();

        if (options.ReadOnly)
        {
            CommentMessage = "This archive is not accepting changes.";

            return Redirect($"/asset/{id}#comments");
        }

        var ct = HttpContext.RequestAborted;
        await using var transaction = await Db.Database.BeginTransactionAsync(ct);

        if (!await ArchiveSettings.ReadCommentsEnabledAsync(Db, ct))
            return NotFound();

        var comment = await Db.AssetComments
            .FirstOrDefaultAsync(row => row.Id == commentId && row.AssetId == id && !row.IsDeleted, ct);

        if (comment is null)
            return NotFound();

        if (comment.UserId != Account!.Id && !Account.IsModerator)
            return Forbid();

        comment.IsDeleted = true;
        comment.DeletedAt = DateTimeOffset.UtcNow;
        comment.DeletedByUserId = Account.Id;
        await Db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        CommentMessage = "Comment removed.";

        return Redirect(comment.ParentCommentId is { } parentId
            ? $"/asset/{id}?thread={parentId}#comments"
            : $"/asset/{id}#comments");
    }

    public async Task<IActionResult> OnPostToggleCommentsAsync(int id)
    {
        if (await ResolveAccountAsync() is null)
            return RedirectToLogin();

        if (options.ReadOnly)
        {
            CommentMessage = "This archive is not accepting changes.";

            return Redirect($"/asset/{id}#comments");
        }

        var ct = HttpContext.RequestAborted;
        await using var transaction = await Db.Database.BeginTransactionAsync(ct);

        if (!await ArchiveSettings.ReadCommentsEnabledAsync(Db, ct))
            return NotFound();

        var asset = await Db.Assets.FirstOrDefaultAsync(row => row.Id == id, ct);

        if (asset is null)
            return NotFound();

        if (asset.OwnerId != Account!.Id && !Account.IsModerator)
            return Forbid();

        asset.CommentsEnabled = !asset.CommentsEnabled;
        await Db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        CommentMessage = asset.CommentsEnabled ? "Comments enabled." : null;

        return Redirect($"/asset/{id}#comments");
    }

    /// <summary>The same kinds the client's save endpoint accepts.</summary>
    private static bool CanBeSaved(Asset asset)
        => asset.IsValidated
           && asset.Type is AssetType.Car or AssetType.Stage or AssetType.StagePiece or AssetType.Wheel or AssetType.Skin
               or AssetType.Texture or AssetType.Campaign;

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

public sealed record AssetCommentView(AssetComment Comment, bool CanDelete, bool CanReply);

public sealed record AssetCommentThread(AssetCommentView Root, IReadOnlyList<AssetCommentView> Replies, int? EarlierReplyCursor);
