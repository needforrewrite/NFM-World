using Microsoft.EntityFrameworkCore;
using NFMWorld.Archive.Cache;
using NFMWorld.Archive.Data;
using NFMWorld.Archive.Pages;
using NFMWorld.Archive.Validation;
using NFMWorldLibrary.Content;
using NFMWorldLibrary.Radpack;

namespace NFMWorld.Archive.Endpoints;

/// <summary>
/// One public, non-takedown asset. <see cref="Type"/> is the shared asset-kind name, not the
/// radpack header name, so a stage is always a Stage on every surface.
/// </summary>
public sealed record AssetInfo(
    int Id,
    string Name,
    string Type,
    string ContentHash,
    long SizeBytes,
    int DownloadCount,
    string? Description,
    string[] Tags,
    string? Author,
    DateTimeOffset CreatedAt,
    DateTimeOffset? UpdatedAt,
    bool Eligible,
    string ReviewStatus,
    bool AuthorVerified,
    bool IsContentLocked,
    bool IsAiGenerated,
    bool CommentsEnabled = true,
    int Upvotes = 0,
    int Downvotes = 0
)
{
    public double Stars => AssetSocial.Stars(Upvotes, Downvotes);
}

public sealed record AssetSearchPage(IReadOnlyList<AssetInfo> Items, int? NextCursor, bool CreatorFiltered = false);

/// <summary>
/// One of the signed-in account's own uploads. Unlike <see cref="AssetInfo"/> it carries the
/// row's visibility, because the owner has to be able to see and edit a hidden or taken-down row.
/// </summary>
public sealed record OwnedAssetInfo(
    int Id,
    string Name,
    string Type,
    string ContentHash,
    long SizeBytes,
    int DownloadCount,
    string? Description,
    string[] Tags,
    DateTimeOffset CreatedAt,
    DateTimeOffset? UpdatedAt,
    bool Eligible,
    bool IsPublic,
    bool IsTakedown,
    string ReviewStatus,
    bool IsContentLocked,
    bool IsAiGenerated,
    string? PendingContentHash
);

public sealed record OwnedAssetPage(IReadOnlyList<OwnedAssetInfo> Items, int? NextCursor);

/// <summary>The fields an owner may change without replacing the bytes.</summary>
public sealed record AssetUpdate(
    string? Name,
    string? Description,
    bool? IsPublic,
    bool? IsTakedown,
    bool? IsAiGenerated,
    bool? CommentsEnabled = null
);

/// <summary>
/// Radpack asset upload, search, metadata, download and the owner's edit/delete surface.
///
/// Uploads are validated out of process before being indexed, are addressed by their own hash,
/// and are served with a download disposition from a separate origin: an SVG or HTML payload
/// served inline from the app's own origin under a session cookie would be stored XSS.
/// </summary>
public static class AssetEndpoints
{
    private const int MaxSearchLimit = 100;

    public static void MapAssetEndpoints(this WebApplication app)
    {
        app.MapPost(
            "/assets/replacements",
            async (string[] hashes, ArchiveDbContext db, CancellationToken ct) =>
            {
                if (hashes.Length > 128 || hashes.Any(hash => !ContentHashes.IsCanonical(hash)))
                    return Results.BadRequest();

                var requested = hashes.Select(ContentHashes.Normalize).ToHashSet(StringComparer.Ordinal);
                var servable = db.Assets.Servable();
                var replacements = await db.AssetRevisions
                    .Where(revision => requested.Contains(revision.ContentHash)
                                       && !servable.Any(asset => asset.ContentHash == revision.ContentHash)
                    )
                    .Join(
                        // Listed only: an old public hash must not reveal an unlisted upload's new one.
                        db.Assets.Listed().Where(asset => asset.Type == AssetType.Car || asset.Type == AssetType.Stage),
                        revision => revision.AssetId,
                        asset => asset.Id,
                        (revision, asset) => new { Previous = revision.ContentHash, Latest = asset.ContentHash }
                    )
                    .ToDictionaryAsync(asset => asset.Previous, asset => asset.Latest, ct);

                return Results.Ok(replacements);
            }
        ).WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(16 * 1024));

        var assets = app.MapGroup("/assets").RequireCors(CorsPolicies.CrossOrigin);
        var requestLimit = new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(AssetUpload.MaxRequestBytes);

        assets.MapGet(
            "/limits",
            async (ArchiveDbContext db, HttpContext http, CancellationToken ct) =>
            {
                http.Response.Headers.CacheControl = "no-store";

                return Results.Ok(new { maxUploadBytes = await ArchiveSettings.ReadUploadLimitBytesAsync(db, ct) });
            }
        );

        var upload = async Task<IResult>(
                HttpRequest request, ArchiveDbContext db, ArchiveOptions options, ValidatorRunner validator,
                FileStorage storage, HttpContext http, CancellationToken ct
            ) =>
            {
                var user = await http.GetUserAsync(db, ct);

                if (user is null)
                    return Results.Unauthorized();

                if (options.ReadOnly)
                    return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);

                if (!request.HasFormContentType)
                    return Results.BadRequest(new { error = "Expected a multipart upload." });

                var maxBytes = await ArchiveSettings.ReadUploadLimitBytesAsync(db, ct);

                if (await AssetUpload.ReadFormWithinLimitAsync(request, maxBytes, ct) is not { } form)
                    return UploadTooLarge(maxBytes);

                var file = form.Files["file"];
                var name = AssetUpload.NormalizeName(form["name"].ToString());
                var description = AssetUpload.NormalizeDescription(form["description"].ToString());
                var typeText = form["type"].ToString();

                if (file is null || name is null)
                    return Results.BadRequest(new { error = "Missing file or name." });

                if (AssetUpload.DescriptionTooLong(description))
                    return Results.BadRequest(new { error = "The description is too long." });

                var isPublic = true;

                if (form.ContainsKey("isPublic") && !bool.TryParse(form["isPublic"], out isPublic))
                    return Results.BadRequest(new { error = "Invalid publication visibility." });

                var isAiGenerated = false;

                if (form.ContainsKey("isAiGenerated") && !bool.TryParse(form["isAiGenerated"], out isAiGenerated))
                    return Results.BadRequest(new { error = "Invalid AI declaration." });

                if (!AssetKinds.TryParseName(typeText, out var kind))
                    return Results.BadRequest(new { error = "Unknown asset type." });

                if (file.Length > maxBytes)
                    return UploadTooLarge(maxBytes);
                if (AssetUpload.CheckClaim(kind, file.FileName) is { } claimError)
                    return Results.BadRequest(new { error = claimError });

                await using var source = file.OpenReadStream();
                var stored = await AssetUpload.StoreAndValidateAsync(
                    storage,
                    validator,
                    db,
                    source,
                    file.FileName,
                    kind,
                    maxBytes,
                    ct
                );

                if (stored.Error is { } error)
                    return Results.BadRequest(new { error });

                // Identical bytes are one asset. If it is already catalogued, the upload is a
                // success that reports the canonical hash and metadata rather than a second row.
                var existing = await db.Assets
                    .Include(a => a.Owner)
                    .FirstOrDefaultAsync(a => a.ContentHash == stored.Hash, ct);

                if (existing is null
                    && await AssetUpload.PendingConflictAsync(db, stored.Hash, exceptAssetId: null, ct) is { } pendingConflict)
                    return Results.Conflict(new { error = pendingConflict });

                if (existing is not null)
                {
                    if (!existing.IsListed && existing.OwnerId != user.Id)
                        return Results.Conflict(new { error = "These bytes are already in the Archive." });

                    if ((byte)existing.Type != kind)
                        return Results.BadRequest(
                            new
                            {
                                error = $"Those bytes are already catalogued as a {AssetKinds.Name((byte)existing.Type)}."
                            }
                        );

                    if (!existing.IsValidated)
                    {
                        existing.IsValidated = true;
                        await db.SaveChangesAsync(ct);
                    }

                    var archiveCommentsEnabled = await ArchiveSettings.ReadCommentsEnabledAsync(db, ct);

                    return Results.Ok(new { status = "already present", asset = ToInfo(existing, archiveCommentsEnabled) });
                }

                var asset = new Asset
                {
                    OwnerId = user.Id,
                    Type = (AssetType)kind,
                    Name = name,
                    Description = description,
                    ContentHash = stored.Hash,
                    StoragePath = stored.RelativePath,
                    SizeBytes = stored.SizeBytes,
                    IsPublic = isPublic,
                    IsAiGenerated = isAiGenerated,
                    IsValidated = true,
                    ReviewStatus = await AssetUpload.ReviewStatusForUploadAsync(db, user.Id, ct)
                };
                db.Assets.Add(asset);
                await db.SaveChangesAsync(ct);
                await http.AnnouncePublishedAssetAsync(asset.Id, ct);

                asset.Owner = user;

                var commentsEnabled = await ArchiveSettings.ReadCommentsEnabledAsync(db, ct);

                return Results.Ok(new { status = "stored", asset = ToInfo(asset, commentsEnabled) });
            };
        assets.MapPost("/upload", upload).WithMetadata(requestLimit);
        assets.MapPost("/publish", upload).WithMetadata(requestLimit);

        assets.MapGet(
            "/search",
            async (
                ArchiveDbContext db, string? query, string? type, string? author, int? limit, int? after,
                CancellationToken ct
            ) =>
            {
                byte? kind = null;

                if (!string.IsNullOrWhiteSpace(type))
                {
                    if (!AssetKinds.TryParseName(type, out var parsed))
                        return Results.BadRequest(new { error = "Unknown asset type." });
                    kind = parsed;
                }

                var pageSize = Math.Clamp(limit ?? 50, 1, MaxSearchLimit);

                (query, author) = AssetSearch.Parse(query, author);

                var q = db.Assets.Listed().Filter(query, author);
                if (kind is { } filter)
                    q = q.Where(a => (byte)a.Type == filter);

                // Newest first by id: SQLite cannot ORDER BY a DateTimeOffset, and ids follow
                // creation order. The cursor is the last id of this page, so paging stays stable
                // even while new assets are being uploaded.
                if (after is { } cursor)
                    q = q.Where(a => a.Id < cursor);

                var rows = await q
                    .OrderByDescending(a => a.Id)
                    .Take(pageSize + 1)
                    .Select(
                        a => new AssetRow(
                            a.Id,
                            a.Name,
                            (byte)a.Type,
                            a.ContentHash,
                            a.SizeBytes,
                            a.DownloadCount,
                            a.Description,
                            a.Tags,
                            a.Owner != null && a.Owner.DeletedAt == null ? a.Owner.Username : null,
                            a.CreatedAt,
                            a.UpdatedAt,
                            a.IsValidated,
                            a.ReviewStatus,
                            a.Owner != null && a.Owner.DeletedAt == null && a.Owner.IsVerifiedUploader,
                            a.IsContentLocked,
                            a.IsAiGenerated,
                            a.CommentsEnabled,
                            a.UpvoteCount,
                            a.DownvoteCount
                        )
                    )
                    .ToListAsync(ct);

                var hasMore = rows.Count > pageSize;
                var commentsEnabled = await ArchiveSettings.ReadCommentsEnabledAsync(db, ct);
                var items = rows.Take(pageSize).Select(row => ToInfo(row, commentsEnabled)).ToList();

                return Results.Ok(new AssetSearchPage(items, hasMore ? items[^1].Id : null, !string.IsNullOrWhiteSpace(author)));
            }
        );

        // The signed-in account's own uploads, including hidden and taken-down rows. Editing needs
        // to find a row that the public surfaces deliberately do not list.
        assets.MapGet(
            "/mine",
            async (
                ArchiveDbContext db, string? type, int? limit, int? after, HttpContext http,
                CancellationToken ct
            ) =>
            {
                var user = await http.GetUserAsync(db, ct);

                if (user is null)
                    return Results.Unauthorized();

                byte? kind = null;

                if (!string.IsNullOrWhiteSpace(type))
                {
                    if (!AssetKinds.TryParseName(type, out var parsed))
                        return Results.BadRequest(new { error = "Unknown asset type." });
                    kind = parsed;
                }

                var pageSize = Math.Clamp(limit ?? 50, 1, MaxSearchLimit);
                var q = db.Assets.Where(a => a.OwnerId == user.Id);
                if (kind is { } filter)
                    q = q.Where(a => (byte)a.Type == filter);
                if (after is { } cursor)
                    q = q.Where(a => a.Id < cursor);

                var rows = await q
                    .OrderByDescending(a => a.Id)
                    .Take(pageSize + 1)
                    .Select(
                        a => new
                        {
                            a.Id,
                            a.Name,
                            Type = (byte)a.Type,
                            a.ContentHash,
                            a.SizeBytes,
                            a.DownloadCount,
                            a.Description,
                            a.Tags,
                            a.CreatedAt,
                            a.UpdatedAt,
                            a.IsValidated,
                            a.IsPublic,
                            a.IsTakedown,
                            a.ReviewStatus,
                            a.IsContentLocked,
                            a.IsAiGenerated,
                            PendingContentHash = a.PendingVersion != null ? a.PendingVersion.ContentHash : null
                        }
                    )
                    .ToListAsync(ct);

                var hasMore = rows.Count > pageSize;
                var items = rows.Take(pageSize).Select(
                    a => new OwnedAssetInfo(
                        a.Id,
                        a.Name,
                        AssetKinds.Name(a.Type),
                        a.ContentHash,
                        a.SizeBytes,
                        a.DownloadCount,
                        a.Description,
                        AssetTags.Split(a.Tags),
                        a.CreatedAt,
                        a.UpdatedAt,
                        a.IsValidated
                        && AssetKinds.IsDataAsset(a.Type)
                        && a.ReviewStatus is AssetReviewStatus.Verified or AssetReviewStatus.Legacy,
                        a.IsPublic,
                        a.IsTakedown,
                        a.ReviewStatus.ToString(),
                        a.IsContentLocked,
                        a.IsAiGenerated,
                        a.PendingContentHash
                    )
                ).ToList();

                return Results.Ok(new OwnedAssetPage(items, hasMore ? items[^1].Id : null));
            }
        );

        // Metadata by hash, for eligibility checks before a download.
        assets.MapGet(
            "/meta/{hash}",
            async (string hash, ArchiveDbContext db, CancellationToken ct) =>
            {
                if (!IsHash(hash))
                    return Results.BadRequest(new { error = "Not a content hash." });
                hash = hash.ToLowerInvariant();

                var asset = await db.Assets.Servable().Include(a => a.Owner)
                    .FirstOrDefaultAsync(a => a.ContentHash == hash, ct);

                if (asset is not null)
                    return Results.Ok(ToInfo(asset, await ArchiveSettings.ReadCommentsEnabledAsync(db, ct)));

                var stock = await db.StockAssets.AsNoTracking()
                    .FirstOrDefaultAsync(a => a.ContentHash == hash && a.IsListed, ct);

                return stock is null ? Results.NotFound() : Results.Ok(
                    new AssetInfo(
                        0,
                        stock.Name,
                        stock.Type.ToString(),
                        stock.ContentHash,
                        stock.SizeBytes,
                        0,
                        null,
                        [],
                        StockAssetIndex.Author,
                        DateTimeOffset.UnixEpoch,
                        null,
                        stock.Type != AssetType.Stage,
                        nameof(AssetReviewStatus.Verified),
                        false,
                        false,
                        false,
                        CommentsEnabled: false
                    )
                );
            }
        );

        // Metadata, visibility and takedown. An owner may hide or re-list their own upload; only
        // an administrator may take one down or restore it.
        assets.MapPatch(
            "/{id:int}",
            async (
                int id, AssetUpdate update, ArchiveDbContext db, ArchiveOptions options, HttpContext http,
                CancellationToken ct
            ) =>
            {
                var user = await http.GetUserAsync(db, ct);

                if (user is null)
                    return Results.Unauthorized();

                if (options.ReadOnly)
                    return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);

                var asset = await db.Assets.Include(a => a.Owner).Include(a => a.PendingVersion).FirstOrDefaultAsync(
                    a => a.Id == id,
                    ct
                );

                if (asset is null)
                    return Results.NotFound();

                var isOwner = asset.OwnerId == user.Id;

                if (!isOwner && !user.IsModerator)
                    return Results.StatusCode(StatusCodes.Status403Forbidden);

                // A moderator may only take a row down or restore it; changing a name,
                // description or visibility is the author's (or an admin's) act.

                if (!isOwner
                    && !user.IsAdmin
                    && (update.Name is not null || update.Description is not null || update.IsPublic is not null))
                    return Results.StatusCode(StatusCodes.Status403Forbidden);

                if (update.IsTakedown is not null && !user.IsModerator)
                    return Results.StatusCode(StatusCodes.Status403Forbidden);

                // The AI declaration is the author's statement about their own file; staff may
                // correct it, a moderator acting on someone else's row may not rewrite it.

                if (update.IsAiGenerated is not null && !isOwner && !user.IsAdmin)
                    return Results.StatusCode(StatusCodes.Status403Forbidden);

                var wasListed = asset.IsListed;
                var changed = false;

                if (update.Name is not null)
                {
                    var name = AssetUpload.NormalizeName(update.Name);

                    if (name is null)
                        return Results.BadRequest(new { error = "A name is required and must be short." });
                    asset.Name = name;
                    changed = true;
                }

                if (update.Description is not null)
                {
                    var description = AssetUpload.NormalizeDescription(update.Description);

                    if (AssetUpload.DescriptionTooLong(description))
                        return Results.BadRequest(new { error = "The description is too long." });
                    asset.Description = description;
                    changed = true;
                }

                if (update.IsPublic is { } isPublic)
                {
                    asset.IsPublic = isPublic;
                    changed = true;
                }

                if (update.IsTakedown is { } isTakedown)
                {
                    asset.IsTakedown = isTakedown;
                    changed = true;
                }

                if (update.IsAiGenerated is { } isAiGenerated)
                {
                    asset.IsAiGenerated = isAiGenerated;
                    changed = true;
                }

                if (update.CommentsEnabled is { } commentsEnabled)
                {
                    if (!await ArchiveSettings.ReadCommentsEnabledAsync(db, ct))
                        return Results.Conflict(new { error = "Asset comments are paused across the Archive." });

                    asset.CommentsEnabled = commentsEnabled;
                    changed = true;
                }

                if (changed)
                {
                    await db.SaveChangesAsync(ct);
                    if (wasListed && !asset.IsListed)
                        await TimeTrialInvalidation.InvalidateForRemovedAsync(db, asset.ContentHash, ct);
                    if (!wasListed)
                        http.SignalPublishedAsset(asset);
                    await http.AnnouncePublishedAssetAsync(asset.Id, ct);
                    // The edge holds the old 200 (and the old download name).
                    await http.PurgeAssetsAsync([asset.ContentHash]);
                }

                return Results.Ok(new { asset = ToOwnedInfo(asset) });
            }
        );

        // Replacing the bytes. The row keeps its id and its owner, so a published link and the
        // author's inventory entry survive an update; the hash is what changes, and every replay
        // that ran against the old bytes stops ranking.
        var replace = async Task<IResult>(
                int id, HttpRequest request, ArchiveDbContext db, ArchiveOptions options,
                ValidatorRunner validator, FileStorage storage, HttpContext http, CancellationToken ct
            ) =>
            {
                var user = await http.GetUserAsync(db, ct);

                if (user is null)
                    return Results.Unauthorized();

                if (options.ReadOnly)
                    return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);

                var asset = await db.Assets.Include(a => a.Owner).Include(a => a.PendingVersion).FirstOrDefaultAsync(
                    a => a.Id == id,
                    ct
                );

                if (asset is null)
                    return Results.NotFound();

                // Replacing content is the author's act, or an admin repairing a broken upload;
                // a moderator deletes instead of re-publishing someone else's work.

                if (asset.OwnerId != user.Id && !user.IsAdmin)
                    return Results.StatusCode(StatusCodes.Status403Forbidden);

                if (!request.HasFormContentType)
                    return Results.BadRequest(new { error = "Expected a multipart upload." });

                var maxBytes = await ArchiveSettings.ReadUploadLimitBytesAsync(db, ct);

                if (await AssetUpload.ReadFormWithinLimitAsync(request, maxBytes, ct) is not { } form)
                    return UploadTooLarge(maxBytes);

                var file = form.Files["file"];

                if (file is null)
                    return Results.BadRequest(new { error = "Missing file." });
                if (file.Length > maxBytes)
                    return UploadTooLarge(maxBytes);

                var hasName = form.ContainsKey("name");
                var name = hasName ? AssetUpload.NormalizeName(form["name"].ToString()) : asset.Name;

                if (name is null)
                    return Results.BadRequest(new { error = "A name is required and must be short." });

                var description = form.ContainsKey("description")
                    ? AssetUpload.NormalizeDescription(form["description"].ToString())
                    : asset.Description;

                if (AssetUpload.DescriptionTooLong(description))
                    return Results.BadRequest(new { error = "The description is too long." });

                var isPublic = asset.IsPublic;

                if (form.ContainsKey("isPublic") && !bool.TryParse(form["isPublic"], out isPublic))
                    return Results.BadRequest(new { error = "Invalid publication visibility." });

                var kind = (byte)asset.Type;

                if (AssetUpload.CheckClaim(kind, file.FileName) is { } claimError)
                    return Results.BadRequest(new { error = claimError });

                await using var source = file.OpenReadStream();
                var stored = await AssetUpload.StoreAndValidateReplacementAsync(
                    storage,
                    validator,
                    db,
                    source,
                    kind,
                    maxBytes,
                    ct
                );

                if (stored.Error is { } error)
                    return Results.BadRequest(new { error });

                if (string.Equals(stored.Hash, asset.ContentHash, StringComparison.Ordinal))
                {
                    if (asset.Name == name && asset.Description == description && asset.IsPublic == isPublic)
                        return Results.Ok(new { status = "unchanged", asset = ToOwnedInfo(asset) });

                    var wasListed = asset.IsListed;
                    asset.Name = name;
                    asset.Description = description;
                    asset.IsPublic = isPublic;
                    await db.SaveChangesAsync(ct);
                    if (wasListed && !asset.IsListed)
                        await TimeTrialInvalidation.InvalidateForRemovedAsync(db, asset.ContentHash, ct);
                    if (!wasListed && asset.IsListed)
                        http.SignalPublishedAsset(asset);
                    await http.AnnouncePublishedAssetAsync(asset.Id, ct);
                    await http.PurgeAssetsAsync([asset.ContentHash]);

                    return Results.Ok(new { status = "updated", asset = ToOwnedInfo(asset) });
                }

                // A published, content-locked asset keeps serving its current bytes. The
                // replacement waits in a pending version and replaces the row only when staff
                // verify it.
                if (asset.IsContentLocked && asset.IsServable)
                {
                    // Metadata rides with the staged version in the helper's single save; a
                    // refusal there saves neither, so the live row is untouched.
                    var wasListed = asset.IsListed;
                    asset.Name = name;
                    asset.Description = description;
                    asset.IsPublic = isPublic;

                    if (await AssetUpload.StagePendingReplacementAsync(db, storage, asset, stored, ct) is { } stageError)
                        return Results.BadRequest(new { error = stageError });

                    if (wasListed && !asset.IsListed)
                        await TimeTrialInvalidation.InvalidateForRemovedAsync(db, asset.ContentHash, ct);
                    if (!wasListed && asset.IsListed)
                        http.SignalPublishedAsset(asset);
                    await http.AnnouncePublishedAssetAsync(asset.Id, ct);
                    await http.PurgeAssetsAsync([asset.ContentHash]);

                    return Results.Ok(new { status = "pending", asset = ToOwnedInfo(asset) });
                }

                // One row per distinct file is the archive's invariant: a second row holding the
                // same bytes would compete with this one for /assets/{hash}.
                var other = await db.Assets.FirstOrDefaultAsync(
                    a => a.ContentHash == stored.Hash && a.Id != asset.Id,
                    ct
                );

                if (other is not null)
                    return Results.BadRequest(
                        new
                        {
                            error = other.IsListed || other.OwnerId == user.Id
                            ? $"Those bytes are already uploaded as \"{other.Name}\"."
                            : "These bytes are already in the Archive."
                        }
                    );

                if (await AssetUpload.PendingConflictAsync(db, stored.Hash, asset.Id, ct) is { } pendingConflict)
                    return Results.BadRequest(new { error = pendingConflict });

                var previous = asset.StoragePath;
                var previousHash = asset.ContentHash;
                asset.Name = name;
                asset.Description = description;
                asset.IsPublic = isPublic;
                asset.ContentHash = stored.Hash;
                asset.StoragePath = stored.RelativePath;
                asset.SizeBytes = stored.SizeBytes;
                asset.IsValidated = true;
                // A locked asset with no published version has nothing to protect, so the row is
                // rewritten but still needs review, even when the uploader is verified.
                var review = asset.IsContentLocked
                    ? AssetReviewStatus.Pending
                    : asset.OwnerId == user.Id
                        ? await AssetUpload.ReviewStatusForUploadAsync(db, user.Id, ct)
                        : AssetReviewStatus.Pending;
                AssetUpload.SetReplacementReview(db, asset, review);
                // The lock may have been removed while a version was staged; the row is now the
                // authority, so the stale version must not survive to be promoted over it.
                var stalePending = AssetUpload.DiscardPendingVersion(db, asset);
                await db.SaveChangesAsync(ct);
                http.SignalPublishedAsset(asset);
                await http.AnnouncePublishedAssetAsync(asset.Id, ct);

                // Saved first, so the delete sees the row's new path and leaves the replacement alone.
                await storage.DeleteIfUnreferencedAsync(previous, db, ct);

                if (stalePending is not null)
                    await storage.DeleteIfUnreferencedAsync(stalePending, db, ct);

                // The replaced content's board stays, as an Old board; key the new bytes so an identical one stays current.
                await TimeTrialInvalidation.RefreshKeysAfterReplacementAsync(db, ct);
                await http.PurgeAssetsAsync([previousHash]);

                return Results.Ok(new { status = "replaced", asset = ToOwnedInfo(asset) });
            };
        assets.MapPut("/{id:int}/content", replace).WithMetadata(requestLimit);
        assets.MapPut("/{id:int}/publication", replace).WithMetadata(requestLimit);

        assets.MapDelete(
            "/{id:int}",
            async (int id, ArchiveDbContext db, ArchiveOptions options, FileStorage storage, HttpContext http,
                CancellationToken ct) =>
            {
                var user = await http.GetUserAsync(db, ct);

                if (user is null)
                    return Results.Unauthorized();

                if (options.ReadOnly)
                    return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);

                var asset = await db.Assets.Include(a => a.PendingVersion).FirstOrDefaultAsync(a => a.Id == id, ct);

                if (asset is null)
                    return Results.NotFound();

                if (asset.OwnerId != user.Id && !user.IsModerator)
                    return Results.StatusCode(StatusCodes.Status403Forbidden);

                // A content lock is an administrator's hold on the row; only they may lift it by
                // deleting the upload.

                if (asset.IsContentLocked && !user.IsAdmin)
                    return Results.StatusCode(StatusCodes.Status403Forbidden);

                var path = asset.StoragePath;
                var hash = asset.ContentHash;
                var pendingPath = asset.PendingVersion?.StoragePath;
                db.Assets.Remove(asset);
                await db.SaveChangesAsync(ct);

                await storage.DeleteIfUnreferencedAsync(path, db, ct);

                if (pendingPath is not null)
                    await storage.DeleteIfUnreferencedAsync(pendingPath, db, ct);
                await TimeTrialInvalidation.InvalidateForRemovedAsync(db, hash, ct);
                await http.PurgeAssetsAsync([hash]);

                return Results.NoContent();
            }
        );

        assets.MapGet(
            "/{hash}/soundtrack",
            async (string hash, ArchiveDbContext db, StageSoundtracks soundtracks, HttpContext http, CancellationToken ct) =>
            {
                if (!IsHash(hash))
                    return Results.BadRequest();
                hash = hash.ToLowerInvariant();

                var asset = await db.Assets.Servable()
                    .FirstOrDefaultAsync(a => a.ContentHash == hash && a.Type == AssetType.Stage, ct);

                if (asset is null || await soundtracks.PreviewAsync(asset, ct) is not { } preview)
                    return Results.NotFound();

                http.Response.Headers.CacheControl = "no-store";

                return Results.File(preview, "audio/mpeg", enableRangeProcessing: true);
            }
        );

        assets.MapGet(
            "/mine/{id:int}/content",
            async (
            int id, ArchiveDbContext db, FileStorage storage, HttpContext http, CancellationToken ct) =>
            {
                var user = await http.GetUserAsync(db, ct);

                if (user is null)
                    return Results.Unauthorized();

                var asset = await db.Assets.FirstOrDefaultAsync(
                    row => row.Id == id && row.OwnerId == user.Id && !row.IsTakedown,
                    ct
                );

                if (asset is null || storage.OpenRead(asset.StoragePath) is not { } stream)
                    return Results.NotFound();

                http.Response.Headers.CacheControl = "private, no-store";

                return Results.File(stream, "application/octet-stream");
            }
        );

        assets.MapGet(
            "/{hash}/thumbnail-source",
            async (
            string hash, ArchiveDbContext db, FileStorage storage, HttpContext http, CancellationToken ct
        ) =>
            {
                http.Response.Headers.CacheControl = "no-store";

                if (!IsHash(hash))
                    return Results.BadRequest();
                hash = hash.ToLowerInvariant();

                var asset = await db.Assets.Listed().AsNoTracking().FirstOrDefaultAsync(a => a.ContentHash == hash, ct);

                if (asset is null
                    || AssetPreview.Mode(asset.Type) is null
                    || storage.OpenRead(
                        asset
                            .StoragePath
                    ) is not { } stream)
                    return Results.NotFound();

                http.Response.Headers.CacheControl = "private, max-age=300";

                return Results.File(stream, "application/octet-stream", fileDownloadName: $"{hash}.radpack");
            }
        );

        // A bundled car's skin, for the cosmetic preview: that build ships no car models.
        assets.MapGet(
            "/stock-skin",
            (string car, string name) => CosmeticFormOptions.SkinFile(car, name) is { } file
                ? Results.File(file, "application/octet-stream")
                : Results.NotFound()
        );

        assets.MapGet(
            "/{hash}/navigation/{version}",
            async (
                string hash, string version, ArchiveDbContext db, StageNavigationBaker navigation, HttpContext http,
                CancellationToken ct
            ) =>
            {
                if (!IsHash(hash))
                    return Results.BadRequest();
                hash = hash.ToLowerInvariant();
                // Not baked yet is a temporary answer.
                http.Response.Headers.CacheControl = "no-store";

                if (!await db.Assets.Servable().AnyAsync(a => a.ContentHash == hash && a.Type == AssetType.Stage, ct)
                    || await navigation.ReadAsync(hash, version, ct) is not { } file)
                    return Results.NotFound();
                // A day, not forever: a changed stock model rebakes the file under the same address.
                http.Response.Headers.CacheControl = "public, max-age=86400";

                return Results.File(file, "application/octet-stream");
            }
        );

        // External image proxy (Discord Rich Presence) needs a stable public URL per stage hash.
        assets.MapGet(
            "/{hash}/thumbnail.webp",
            async (
                string hash, ArchiveDbContext db, AssetThumbnails thumbnails, HttpContext http, CancellationToken ct
            ) =>
            {
                if (!ContentHashes.TryResolve(hash, out var normalized))
                    return Results.BadRequest();

                var asset = await db.Assets.Listed().AsNoTracking()
                    .FirstOrDefaultAsync(a => a.ContentHash == normalized && a.Type == AssetType.Stage, ct);

                if (asset is null || thumbnails.OpenStored(asset) is not { } stream)
                    return Results.NotFound();

                http.Response.Headers.CacheControl = "public, max-age=300";
                http.Response.Headers.XContentTypeOptions = "nosniff";

                return Results.File(stream, "image/webp");
            }
        );

        // Fetched by hash so a client can verify what it got and cache immutably. Unlisted uploads
        // are served too: knowing the hash is what grants access to them.
        assets.MapGet(
            "/{hash}",
            async (
                string hash, ArchiveDbContext db, FileStorage storage, HttpContext http, CancellationToken ct
            ) =>
            {
                if (!IsHash(hash))
                    return Results.BadRequest();
                hash = hash.ToLowerInvariant();

                var asset = await db.Assets.Servable().FirstOrDefaultAsync(a => a.ContentHash == hash, ct);
                var stock = asset is null
                    ? await db.StockAssets.AsNoTracking().FirstOrDefaultAsync(a =>
                        a.ContentHash == hash && a.IsListed && a.Type != AssetType.Stage, ct)
                    : null;
                var path = asset?.StoragePath ?? stock?.StoragePath;

                if (path is null)
                {
                    var retainedPath = await RaceAssetEndpoints.FindRetainedPathAsync(db, hash.ToLowerInvariant(), ct);

                    if (retainedPath is null || storage.OpenRead(retainedPath) is not { } retained)
                        return Results.NotFound();

                    http.Response.Headers.CacheControl = "no-store";
                    http.Response.Headers["CDN-Cache-Control"] = "no-store";

                    return Results.File(
                        retained,
                        "application/octet-stream",
                        fileDownloadName: $"{hash}.radpack",
                        enableRangeProcessing: true
                    );
                }

                var stream = storage.OpenRead(path);

                if (stream is null)
                    return Results.NotFound();

                if (asset is not null)
                {
                    asset.DownloadCount++;
                    await db.SaveChangesAsync(ct);
                }

                // Content-addressed, so it never changes: cache it hard. CDN-Cache-Control is the
                // edge-only half (Cloudflare honours it and does not forward it), which keeps the
                // edge policy independent of what browsers are told.
                http.Response.Headers.CacheControl = "public, max-age=31536000, immutable";
                http.Response.Headers["CDN-Cache-Control"] = "max-age=31536000";

                return Results.File(
                    stream,
                    contentType: "application/octet-stream",
                    fileDownloadName: $"{asset?.Name ?? stock?.Name}.radpack",
                    enableRangeProcessing: true
                );
            }
        );
    }

    private static IResult UploadTooLarge(int maxBytes) => Results.Json(
        new { error = AssetUpload.SizeLimitMessage(maxBytes), maxUploadBytes = maxBytes },
        statusCode: StatusCodes.Status413PayloadTooLarge
    );

    private static bool IsHash(string hash) => hash.Length == 64 && hash.All(Uri.IsHexDigit);

    private sealed record AssetRow(
        int Id,
        string Name,
        byte Type,
        string ContentHash,
        long SizeBytes,
        int DownloadCount,
        string? Description,
        string? Tags,
        string? Author,
        DateTimeOffset CreatedAt,
        DateTimeOffset? UpdatedAt,
        bool IsValidated,
        AssetReviewStatus ReviewStatus,
        bool AuthorVerified,
        bool IsContentLocked,
        bool IsAiGenerated,
        bool CommentsEnabled,
        int Upvotes,
        int Downvotes
    );

    private static AssetRow Projection(Asset a) => new(
        a.Id,
        a.Name,
        (byte)a.Type,
        a.ContentHash,
        a.SizeBytes,
        a.DownloadCount,
        a.Description,
        a.Tags,
        a.Owner is { DeletedAt: null } ? a.Owner.Username : null,
        a.CreatedAt,
        a.UpdatedAt,
        a.IsValidated,
        a.ReviewStatus,
        a.Owner is { IsDeleted: false, IsVerifiedUploader: true },
        a.IsContentLocked,
        a.IsAiGenerated,
        a.CommentsEnabled,
        a.UpvoteCount,
        a.DownvoteCount
    );

    internal static AssetInfo ToInfo(Asset asset, bool archiveCommentsEnabled) => ToInfo(
        Projection(asset),
        archiveCommentsEnabled
    );

    private static AssetInfo ToInfo(AssetRow row, bool archiveCommentsEnabled) => new(
        row.Id,
        row.Name,
        AssetKinds.Name(row.Type),
        row.ContentHash,
        row.SizeBytes,
        row.DownloadCount,
        row.Description,
        AssetTags.Split(row.Tags),
        row.Author,
        row.CreatedAt,
        row.UpdatedAt,
        row.IsValidated
        && AssetKinds.IsDataAsset(row.Type)
        && row.ReviewStatus is AssetReviewStatus.Verified or AssetReviewStatus.Legacy,
        row.ReviewStatus.ToString(),
        row.AuthorVerified,
        row.IsContentLocked,
        row.IsAiGenerated,
        archiveCommentsEnabled && row.CommentsEnabled,
        row.Upvotes,
        row.Downvotes
    );

    private static OwnedAssetInfo ToOwnedInfo(Asset asset) => new(
        asset.Id,
        asset.Name,
        AssetKinds.Name((byte)asset.Type),
        asset.ContentHash,
        asset.SizeBytes,
        asset.DownloadCount,
        asset.Description,
        AssetTags.Split(asset.Tags),
        asset.CreatedAt,
        asset.UpdatedAt,
        asset.IsValidated
        && AssetKinds.IsDataAsset((byte)asset.Type)
        && asset.ReviewStatus is AssetReviewStatus.Verified or AssetReviewStatus.Legacy,
        asset.IsPublic,
        asset.IsTakedown,
        asset.ReviewStatus.ToString(),
        asset.IsContentLocked,
        asset.IsAiGenerated,
        asset.PendingVersion?.ContentHash
    );
}
