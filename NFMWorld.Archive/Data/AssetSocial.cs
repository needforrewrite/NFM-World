using System.Globalization;
using Microsoft.EntityFrameworkCore;

namespace NFMWorld.Archive.Data;

/// <summary>Shared social rules and display values, so pages, endpoints and tests agree.</summary>
public static class AssetSocial
{
    public const int MaxBioLength = 2000;
    public const int MaxCommentLength = 2000;
    public const int MaxReportDetailsLength = 1000;
    public const int MaxAvatarBytes = 2 * 1024 * 1024;
    public const int CommentPageSize = 50;
    public const int CommentsPerMinute = 6;
    public const int MinimumRatingVotes = 5;

    public static string CommentUrl(int assetId, int commentId) => $"/asset/{assetId}?comment={commentId}#comment-{commentId}";

    public static double Stars(int upvotes, int downvotes)
        => upvotes + downvotes < MinimumRatingVotes ? 0 : 5d * upvotes / (upvotes + downvotes);

    public static string RatingLabel(int upvotes, int downvotes)
        => upvotes + downvotes < MinimumRatingVotes
            ? "Unrated"
            : $"{Stars(upvotes, downvotes).ToString("0.0", CultureInfo.InvariantCulture)} out of 5 stars";

    public static string VoteCountLabel(int upvotes, int downvotes)
    {
        var count = upvotes + downvotes;

        return count == 1 ? "1 vote" : $"{count} votes";
    }

    public static string ReasonLabel(ReportReason reason) => reason switch
    {
        ReportReason.Spam => "Spam or advertising",
        ReportReason.Harassment => "Harassment or abuse",
        ReportReason.AdultContent => "Adult content",
        ReportReason.Malware => "Malware or unsafe files",
        _ => "Other rule violation"
    };

    public static string TargetLabel(ReportTargetKind kind) => kind switch
    {
        ReportTargetKind.Asset => "Asset",
        ReportTargetKind.Comment => "Comment",
        _ => "Profile"
    };

    /// <summary>Receives the denormalised counters from the vote rows, atomically.</summary>
    public static Task RecountVotesAsync(ArchiveDbContext db, int assetId, CancellationToken ct)
        => db.Database.ExecuteSqlInterpolatedAsync(
            $"""
             UPDATE "Assets"
             SET "UpvoteCount" = (SELECT COUNT(*) FROM "AssetVotes" WHERE "AssetId" = {assetId} AND "Value" > 0),
                 "DownvoteCount" = (SELECT COUNT(*) FROM "AssetVotes" WHERE "AssetId" = {assetId} AND "Value" < 0)
             WHERE "Id" = {assetId}
             """,
            ct
        );

    /// <summary>Detects a browser-safe raster image; SVG would be stored XSS.</summary>
    public static string? AvatarContentType(ReadOnlySpan<byte> bytes)
    {
        if (bytes.StartsWith(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }))
            return "image/png";
        if (bytes.StartsWith(new byte[] { 0xFF, 0xD8, 0xFF }))
            return "image/jpeg";

        if (bytes.Length >= 12
            && bytes[..4].SequenceEqual("RIFF"u8)
            && bytes.Slice(8, 4).SequenceEqual("WEBP"u8))
            return "image/webp";

        return null;
    }
}

public enum AssetSort
{
    Popular = 0,
    TopRated = 1,
    Recent = 2,
    Updated = 3,
    Votes = 4
}

public enum AssetTimeFrame
{
    Today = 0,
    Week = 1,
    Month = 2,
    ThreeMonths = 3,
    SixMonths = 4,
    Year = 5,
    All = 6
}

public static class AssetBrowse
{
    public static AssetSort Sort(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "popular" => AssetSort.Popular,
        "rated" or "top-rated" => AssetSort.TopRated,
        "updated" => AssetSort.Updated,
        "votes" => AssetSort.Votes,
        _ => AssetSort.Recent
    };

    public static AssetTimeFrame TimeFrame(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "today" => AssetTimeFrame.Today,
        "week" => AssetTimeFrame.Week,
        "month" => AssetTimeFrame.Month,
        "three_months" => AssetTimeFrame.ThreeMonths,
        "six_months" => AssetTimeFrame.SixMonths,
        "year" => AssetTimeFrame.Year,
        _ => AssetTimeFrame.All
    };

    public static long CutoffUnixMs(AssetTimeFrame frame, DateTimeOffset now) => frame switch
    {
        AssetTimeFrame.Today => now.AddDays(-1).ToUnixTimeMilliseconds(),
        AssetTimeFrame.Week => now.AddDays(-7).ToUnixTimeMilliseconds(),
        AssetTimeFrame.Month => now.AddDays(-30).ToUnixTimeMilliseconds(),
        AssetTimeFrame.ThreeMonths => now.AddDays(-90).ToUnixTimeMilliseconds(),
        AssetTimeFrame.SixMonths => now.AddDays(-180).ToUnixTimeMilliseconds(),
        AssetTimeFrame.Year => now.AddDays(-365).ToUnixTimeMilliseconds(),
        _ => 0
    };

    public static IQueryable<Asset> InTimeFrame(
        this IQueryable<Asset> assets,
        AssetSort sort,
        AssetTimeFrame frame,
        DateTimeOffset now
    )
    {
        if (sort == AssetSort.TopRated || frame == AssetTimeFrame.All)
            return assets;

        var cutoff = CutoffUnixMs(frame, now);

        return sort == AssetSort.Updated
            ? assets.Where(asset => asset.UpdatedAtUnixMs >= cutoff)
            : assets.Where(asset => asset.CreatedAtUnixMs >= cutoff);
    }

    public static IQueryable<Asset> SortBy(this IQueryable<Asset> assets, AssetSort sort) => sort switch
    {
        AssetSort.Popular => assets
            .OrderByDescending(a => a.UpvoteCount + a.DownloadCount - a.DownvoteCount)
            .ThenByDescending(a => a.CreatedAtUnixMs)
            .ThenByDescending(a => a.Id),
        AssetSort.TopRated => assets
            // Bayesian prior stops a single upvote outranking a well-reviewed asset.
            .OrderByDescending(a => (a.UpvoteCount + 1d) / (a.UpvoteCount + a.DownvoteCount + 2d))
            .ThenByDescending(a => a.UpvoteCount + a.DownvoteCount)
            .ThenByDescending(a => a.CreatedAtUnixMs)
            .ThenByDescending(a => a.Id),
        AssetSort.Updated => assets.OrderByDescending(a => a.UpdatedAtUnixMs).ThenByDescending(a => a.Id),
        AssetSort.Votes => assets
            .OrderByDescending(a => a.UpvoteCount + a.DownvoteCount)
            .ThenByDescending(a => a.CreatedAtUnixMs)
            .ThenByDescending(a => a.Id),
        _ => assets.OrderByDescending(a => a.CreatedAtUnixMs).ThenByDescending(a => a.Id)
    };
}
