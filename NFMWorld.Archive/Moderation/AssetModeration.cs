using Microsoft.EntityFrameworkCore;
using NFMWorld.Archive.Auth;
using NFMWorld.Archive.Cache;
using NFMWorld.Archive.Data;
using NFMWorldLibrary.Multiplayer;

namespace NFMWorld.Archive.Moderation;

/// <summary>
/// Takes down or restores one asset. The user-scoped <c>Unlist</c>/<c>Relist</c> actions hit
/// every asset an account owns; this is the single-asset form the moderation pages use.
/// </summary>
public static class AssetModeration
{
    internal static string VerificationReason(int assetId, string contentHash, bool pendingReplacement)
        => pendingReplacement
            ? $"Asset #{assetId} pending replacement ({contentHash})"
            : $"Asset #{assetId} ({contentHash})";

    public static async Task<bool> ReviewAsync(
        ArchiveDbContext db,
        int assetId,
        string contentHash,
        AssetReviewStatus status,
        User actor,
        FileStorage storage,
        HttpContext http,
        CancellationToken ct
    )
    {
        if (!actor.IsModerator || status is not (AssetReviewStatus.Verified or AssetReviewStatus.Rejected))
            return false;

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var asset = await db.Assets.Include(a => a.PendingVersion)
            .FirstOrDefaultAsync(a => a.Id == assetId, ct);

        if (asset is null)
            return false;

        // A content-locked asset keeps its published bytes while a replacement is reviewed, so
        // the queue carries the pending hash rather than the live one.
        if (asset.PendingVersion is { } pending
            && string.Equals(pending.ContentHash, contentHash, StringComparison.Ordinal))
        {
            if (status == AssetReviewStatus.Verified
                && (await db.Assets.AnyAsync(row => row.ContentHash == contentHash && row.Id != asset.Id, ct)
                    || await db.AssetPendingVersions.AnyAsync(
                        row => row.ContentHash == contentHash && row.AssetId != asset.Id,
                        ct
                    )))
                return false;

            db.ModerationActions.Add(
                new ModerationAction
                {
                    ActorUserId = actor.Id,
                    ActorName = actor.Username,
                    TargetUserId = asset.OwnerId,
                    TargetName = asset.Name,
                    Action = status == AssetReviewStatus.Verified
                        ? ModerationActionKind.VerifyAsset
                        : ModerationActionKind.RejectAsset,
                    Reason = VerificationReason(asset.Id, contentHash, pendingReplacement: true)
                }
            );

            if (status == AssetReviewStatus.Rejected)
            {
                var rejectedPath = pending.StoragePath;
                db.AssetPendingVersions.Remove(pending);
                asset.PendingVersion = null;
                await db.SaveChangesAsync(ct);
                await transaction.CommitAsync(ct);
                await storage.DeleteIfUnreferencedAsync(rejectedPath, db, ct);
                await http.PurgeAssetsAsync([contentHash]);

                return true;
            }

            var previousPath = asset.StoragePath;
            var previousHash = asset.ContentHash;

            asset.ContentHash = pending.ContentHash;
            asset.StoragePath = pending.StoragePath;
            asset.SizeBytes = pending.SizeBytes;
            asset.IsValidated = true;
            asset.ReviewStatus = AssetReviewStatus.Verified;
            db.AssetPendingVersions.Remove(pending);
            asset.PendingVersion = null;
            await db.SaveChangesAsync(ct);

            // The old bytes stopped being served; their replays stay on an Old board unless the new content keys the same.
            await TimeTrialInvalidation.RefreshKeysAfterReplacementAsync(db, ct);
            await transaction.CommitAsync(ct);
            http.SignalPublishedAsset(asset);
            await http.AnnouncePublishedAssetAsync(asset.Id, ct);
            await storage.DeleteIfUnreferencedAsync(previousPath, db, ct);
            db.EnqueuePublishedWork(asset.Id);
            await http.PurgeAssetsAsync([previousHash, asset.ContentHash]);

            return true;
        }

        if (!string.Equals(asset.ContentHash, contentHash, StringComparison.Ordinal))
            return false;
        if (asset.ReviewStatus == status)
            return true;
        if (status == AssetReviewStatus.Verified
            && await db.AssetPendingVersions.AnyAsync(
                row => row.ContentHash == contentHash && row.AssetId != asset.Id,
                ct
            ))
            return false;

        asset.ReviewStatus = status;
        db.ModerationActions.Add(new ModerationAction
        {
            ActorUserId = actor.Id,
            ActorName = actor.Username,
            TargetUserId = asset.OwnerId,
            TargetName = asset.Name,
            Action = status == AssetReviewStatus.Verified ? ModerationActionKind.VerifyAsset : ModerationActionKind.RejectAsset,
            Reason = VerificationReason(asset.Id, contentHash, pendingReplacement: false)
        });
        await db.SaveChangesAsync(ct);
        if (status == AssetReviewStatus.Rejected)
            await TimeTrialInvalidation.InvalidateForRemovedAsync(db, contentHash, ct);
        await transaction.CommitAsync(ct);
        http.SignalPublishedAsset(asset);
        await http.AnnouncePublishedAssetAsync(asset.Id, ct);
        if (asset.IsServable)
            db.EnqueuePublishedWork(asset.Id);
        await http.PurgeAssetsAsync([contentHash]);

        return true;
    }

    public static async Task<bool> SetTakedownAsync(
        ArchiveDbContext db,
        int assetId,
        bool isTakedown,
        User actor,
        HttpContext http,
        CancellationToken ct
    )
    {
        var asset = await db.Assets.FirstOrDefaultAsync(a => a.Id == assetId, ct);

        if (asset is null)
            return false;

        var wasListed = asset.IsListed;
        asset.IsTakedown = isTakedown;

        db.ModerationActions.Add(
            new ModerationAction
            {
                ActorUserId = actor.Id,
                ActorName = actor.Username,
                TargetUserId = asset.OwnerId,
                TargetName = asset.Name,
                Action = isTakedown ? ModerationActionKind.Unlist : ModerationActionKind.Relist
            }
        );

        db.AuthAudit.Add(
            new AuthAudit
            {
                UserId = actor.Id,
                Event = "moderation",
                Detail = isTakedown ? "unlist" : "relist",
                IpAddress = http.Connection.RemoteIpAddress?.ToString()
            }
        );

        await db.SaveChangesAsync(ct);
        if (isTakedown)
            await TimeTrialInvalidation.InvalidateForRemovedAsync(db, asset.ContentHash, ct);
        if (!wasListed)
            http.SignalPublishedAsset(asset);
        await http.AnnouncePublishedAssetAsync(asset.Id, ct);

        // The edge copy does not know the row was hidden: its 200 would outlive the takedown.
        await http.PurgeAssetsAsync([asset.ContentHash]);

        return true;
    }

    /// <summary>
    /// Moves an upload to another account. Only an administrator may do it, and the target must
    /// be a live account; the row keeps its id, bytes, lists and verification.
    /// </summary>
    public static async Task<string?> TransferAsync(
        ArchiveDbContext db,
        Asset asset,
        string? username,
        User actor,
        CancellationToken ct
    )
    {
        if (!actor.IsAdmin)
            return "Only an administrator may transfer an upload.";

        var normalized = UsernamePolicy.Normalize((username ?? "").Trim());

        if (normalized.Length == 0)
            return "Enter the username of the new owner.";

        var target = await db.Users.FirstOrDefaultAsync(user => user.UsernameNormalized == normalized, ct);

        if (target is null)
            return "No account has that username.";
        if (target.IsDeleted)
            return "That account has been erased.";
        if (target.Id == asset.OwnerId)
            return "That account already owns this upload.";

        var previous = asset.OwnerId is { } ownerId
            ? await db.Users.Where(user => user.Id == ownerId).Select(user => user.Username)
                .FirstOrDefaultAsync(ct)
            : null;

        asset.OwnerId = target.Id;
        db.ModerationActions.Add(
            new ModerationAction
            {
                ActorUserId = actor.Id,
                ActorName = actor.Username,
                TargetUserId = target.Id,
                TargetName = target.Username,
                Action = ModerationActionKind.TransferAsset,
                Reason = $"Asset #{asset.Id} ({asset.Name}) transferred from {previous ?? "no owner"}"
            }
        );
        await db.SaveChangesAsync(ct);

        return null;
    }

    /// <summary>
    /// Sets the administrator content lock. While it is on, the uploader cannot delete the row
    /// (see the delete endpoints) and a replacement is returned to review.
    /// </summary>
    public static async Task<bool> SetContentLockAsync(
        ArchiveDbContext db,
        Asset asset,
        bool locked,
        User actor,
        CancellationToken ct
    )
    {
        if (!actor.IsAdmin || asset.IsContentLocked == locked)
            return false;

        asset.IsContentLocked = locked;

        db.ModerationActions.Add(
            new ModerationAction
            {
                ActorUserId = actor.Id,
                ActorName = actor.Username,
                TargetUserId = asset.OwnerId,
                TargetName = asset.Name,
                Action = locked ? ModerationActionKind.LockAsset : ModerationActionKind.UnlockAsset,
                Reason = $"Asset #{asset.Id}"
            }
        );

        await db.SaveChangesAsync(ct);

        return true;
    }
}
