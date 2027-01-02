using System.ComponentModel.DataAnnotations.Schema;
using NFMWorldLibrary.Multiplayer;

namespace NFMWorld.Archive.Data;

public sealed class User
{
    public int Id { get; set; }

    public required string Username { get; set; }

    /// <summary>Case- and width-folded form of <see cref="Username"/>, the unique index.</summary>
    public required string UsernameNormalized { get; set; }

    /// <summary>When the account last renamed itself; staff renames do not count. Null until the first change.</summary>
    public DateTimeOffset? UsernameChangedAt { get; set; }

    /// <summary>Null for accounts that only sign in through Discord.</summary>
    public string? PasswordHash { get; set; }

    /// <summary>Staff level; <see cref="UserRole.User"/> for everyone else.</summary>
    public UserRole Role { get; set; }

    public bool IsVerifiedUploader { get; set; }

    [NotMapped] public bool IsAdmin => Role == UserRole.Admin;

    [NotMapped] public bool IsModerator => Role >= UserRole.Moderator;

    /// <summary>
    /// <see cref="DateTimeOffset.MaxValue"/> for a permanent ban, null when never banned: "expired"
    /// and "never banned" must stay distinguishable.
    /// </summary>
    public DateTimeOffset? BannedUntil { get; set; }

    public string? BanReason { get; set; }

    /// <summary>A kick with a cooldown: refused lobby admission, but sign-in and uploads still work.</summary>
    public DateTimeOffset? KickedUntil { get; set; }

    public DateTimeOffset? MutedUntil { get; set; }
    public string? MuteReason { get; set; }

    /// <summary>When the account asked to be erased; the sweeper acts after the grace period.</summary>
    public DateTimeOffset? DeletionRequestedAt { get; set; }

    /// <summary>Set on erasure. The row survives as an anonymous tombstone that owns the uploads.</summary>
    public DateTimeOffset? DeletedAt { get; set; }

    /// <summary>Bumped by every action a live lobby connection has to notice.</summary>
    public int ModerationRevision { get; set; }

    /// <summary>Bumped to invalidate every existing session, e.g. after a password change.</summary>
    public int SecurityStamp { get; set; }

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    public DateTimeOffset? LastSeenAt { get; set; }

    /// <summary>Public profile text. Null and empty render the same.</summary>
    public string? Bio { get; set; }

    public string? AvatarHash { get; set; }
    public string? AvatarStoragePath { get; set; }
    public string? AvatarContentType { get; set; }
    public DateTimeOffset? AvatarUpdatedAt { get; set; }

    /// <summary>Last hardware fingerprint reported by the game client; Base64Url blocks.</summary>
    public string? Hwid { get; set; }

    /// <summary>First block of <see cref="Hwid"/> (the CPU), indexed so matching never scans every user.</summary>
    public string? HwidCpu { get; set; }

    public DateTimeOffset? HwidUpdatedAt { get; set; }

    public void ClearAvatar()
    {
        AvatarHash = null;
        AvatarStoragePath = null;
        AvatarContentType = null;
        AvatarUpdatedAt = null;
    }

    public List<Session> Sessions { get; set; } = [];
    public List<ExternalLogin> ExternalLogins { get; set; } = [];
    public List<TimeTrial> TimeTrials { get; set; } = [];
    public List<Rating> Ratings { get; set; } = [];
    public List<AssetVote> AssetVotes { get; set; } = [];
    public List<AssetComment> Comments { get; set; } = [];

    public bool IsBanned(DateTimeOffset now) => BannedUntil is { } until && until > now;

    public bool IsMuted(DateTimeOffset now) => MutedUntil is { } until && until > now;

    public bool IsKicked(DateTimeOffset now) => KickedUntil is { } until && until > now;

    /// <summary>An erased account keeps its row as a tombstone; it is never offered as a person.</summary>
    [NotMapped]
    public bool IsDeleted => DeletedAt is not null;
}

/// <summary>
/// A hardware fingerprint ban. Kept separate from account bans so removing an account ban does
/// not lift the hardware ban, and vice versa. Matching uses the guard's fuzzy matcher.
/// </summary>
public sealed class HwidBan
{
    public int Id { get; set; }

    public required string Hwid { get; set; }

    /// <summary>First block of <see cref="Hwid"/> (the CPU), indexed for candidate lookup.</summary>
    public required string HwidCpu { get; set; }

    public string? Reason { get; set; }

    public int? ActorUserId { get; set; }
    public string? ActorName { get; set; }

    public int? TargetUserId { get; set; }
    public string? TargetName { get; set; }

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>
/// One applied moderation action, by web UI or chat command. No foreign key: the log must survive
/// the erasure of either side, and <see cref="TargetName"/> is the name as it was at the time.
/// </summary>
public sealed class ModerationAction
{
    public long Id { get; set; }

    public int? ActorUserId { get; set; }
    public string? ActorName { get; set; }

    public int? TargetUserId { get; set; }

    public required string TargetName { get; set; }

    public ModerationActionKind Action { get; set; }

    public string? Reason { get; set; }

    /// <summary>End of a temporary action; null for a permanent or instant one.</summary>
    public DateTimeOffset? ExpiresAt { get; set; }

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>
/// A login session. Only the hash of the token is stored: a database leak must not
/// hand out live sessions.
/// </summary>
public sealed class Session
{
    public int Id { get; set; }

    public int UserId { get; set; }
    public User User { get; set; } = null!;

    public required string TokenHash { get; set; }

    /// <summary>Snapshot of the user's stamp when the session was issued; a mismatch revokes it.</summary>
    public int SecurityStamp { get; set; }

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset LastUsedAt { get; set; } = DateTimeOffset.UtcNow;

    public string? UserAgent { get; set; }
    public string? IpAddress { get; set; }
}

public sealed class ExternalLogin
{
    public int Id { get; set; }

    public int UserId { get; set; }
    public User User { get; set; } = null!;

    /// <summary>Provider name, e.g. <c>discord</c>.</summary>
    public required string Provider { get; set; }

    /// <summary>The provider's immutable account id. Never the email: emails can change hands.</summary>
    public required string ProviderUserId { get; set; }
}

/// <summary>
/// A Discord OAuth flow that has started but not finished. Consumed exactly once.
/// </summary>
public sealed class OauthPending
{
    public int Id { get; set; }

    /// <summary>CSRF state parameter; hashed like a session token.</summary>
    public required string StateHash { get; set; }

    /// <summary>PKCE code verifier for the exchange.</summary>
    public required string CodeVerifier { get; set; }

    /// <summary>Hash of the secret a game client is waiting on; null for a plain browser sign-in.</summary>
    public string? DeviceHash { get; set; }

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset ExpiresAt { get; set; }
}

/// <summary>
/// A completed browser sign-in waiting for the game that asked for it. The session is issued when
/// the game redeems it, so no token sits in the database. Consumed exactly once.
/// </summary>
public sealed class DeviceLoginGrant
{
    public int Id { get; set; }

    public required string DeviceHash { get; set; }

    public int UserId { get; set; }

    public DateTimeOffset ExpiresAt { get; set; }
}

public sealed class AuthAudit
{
    public long Id { get; set; }
    public DateTimeOffset Timestamp { get; set; } = DateTimeOffset.UtcNow;
    public int? UserId { get; set; }
    public required string Event { get; set; }
    public string? Detail { get; set; }
    public string? IpAddress { get; set; }
}

public enum AssetType : byte
{
    Car = 0,
    Stage = 1,
    StagePiece = 2,
    Wheel = 3,
    Texture = 4,
    Replay = 5,
    Gamemode = 6,
    Ai = 7,
    Campaign = 8,
    Skin = 9
}

public sealed class Asset
{
    public int Id { get; set; }

    public int? OwnerId { get; set; }
    public User? Owner { get; set; }

    public AssetType Type { get; set; }

    /// <summary>Display name, supplied by the uploader.</summary>
    public required string Name { get; set; }

    public string? Description { get; set; }

    /// <summary>Space-separated hashtags derived from the description; null denotes a legacy row awaiting backfill.</summary>
    public string? Tags { get; set; }

    /// <summary>Invariant-uppercase tags used for Unicode-insensitive SQLite searches.</summary>
    public string? TagsSearch { get; set; }

    /// <summary>Lower-case hex SHA-256 of the stored bytes. This is what a replay pins.</summary>
    public required string ContentHash { get; set; }

    /// <summary>Path within the storage root, derived from the hash.</summary>
    public required string StoragePath { get; set; }

    public long SizeBytes { get; set; }

    /// <summary>
    /// Whether the owner wants the asset listed publicly. An unlisted asset is on no public page,
    /// but still downloads for anyone who has its hash.
    /// </summary>
    public bool IsPublic { get; set; }

    /// <summary>
    /// True once the stored bytes have been read of the right kind by the out-of-process
    /// validator. Only validated data assets are advertised as multiplayer-eligible; a legacy
    /// row's claimed type is never trusted on its own.
    /// </summary>
    public bool IsValidated { get; set; }

    public AssetReviewStatus ReviewStatus { get; set; } = AssetReviewStatus.Pending;

    [NotMapped]
    public bool IsServable => !IsTakedown
                              && ReviewStatus is AssetReviewStatus.Verified or AssetReviewStatus.Legacy;

    [NotMapped] public bool IsListed => IsPublic && IsServable;

    /// <summary>Set by moderation; a taken-down asset is never served.</summary>
    public bool IsTakedown { get; set; }

    /// <summary>
    /// Set by an administrator. The uploader cannot delete the asset, and replacing its file
    /// always returns it to review, even for a verified uploader.
    /// </summary>
    public bool IsContentLocked { get; set; }

    /// <summary>Declared by the uploader: the asset was made with the help of generative AI.</summary>
    public bool IsAiGenerated { get; set; }

    /// <summary>
    /// A replacement awaiting review on a content-locked asset. The published row keeps serving
    /// its current bytes until this is verified.
    /// </summary>
    public AssetPendingVersion? PendingVersion { get; set; }

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? UpdatedAt { get; set; }

    /// <summary>Millisecond sort keys, because SQLite cannot ORDER BY a DateTimeOffset.</summary>
    public long CreatedAtUnixMs { get; set; }

    public long UpdatedAtUnixMs { get; set; }

    /// <summary>
    /// When the upload was posted to the Discord announcement webhook. Null until it first
    /// becomes publicly listed; also set for rows that predate announcements, so enabling the
    /// webhook does not replay the whole archive.
    /// </summary>
    public DateTimeOffset? AnnouncedAt { get; set; }

    public int DownloadCount { get; set; }

    /// <summary>Owner/staff switch for the asset's comment thread.</summary>
    public bool CommentsEnabled { get; set; } = true;

    /// <summary>Denormalised thumbs up/down totals, kept in step with <see cref="Votes"/>.</summary>
    public int UpvoteCount { get; set; }

    public int DownvoteCount { get; set; }

    public List<AssetVote> Votes { get; set; } = [];
    public List<AssetComment> Comments { get; set; } = [];
}

/// <summary>
/// One account's thumbs up/down on an asset. The unique index is the one-vote rule; changing
/// the value updates this row rather than adding another.
/// </summary>
public sealed class AssetVote
{
    public int Id { get; set; }

    public int AssetId { get; set; }
    public Asset Asset { get; set; } = null!;

    public int UserId { get; set; }
    public User User { get; set; } = null!;

    /// <summary>+1 for thumbs up, -1 for thumbs down.</summary>
    public int Value { get; set; }

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>A comment on a public asset. Deletion is a soft hide so reports keep their target.</summary>
public sealed class AssetComment
{
    public int Id { get; set; }

    public int AssetId { get; set; }
    public Asset Asset { get; set; } = null!;

    public int? ParentCommentId { get; set; }
    public AssetComment? ParentComment { get; set; }
    public List<AssetComment> Replies { get; set; } = [];

    public int UserId { get; set; }
    public User User { get; set; } = null!;

    public required string Body { get; set; }

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public long CreatedAtUnixMs { get; set; }

    public bool IsDeleted { get; set; }
    public DateTimeOffset? DeletedAt { get; set; }
    public int? DeletedByUserId { get; set; }
}

public enum ReportTargetKind : byte
{
    Asset = 0,
    Comment = 1,
    Profile = 2
}

public enum ReportReason : byte
{
    Spam = 0,
    Harassment = 1,
    AdultContent = 2,
    Malware = 3,
    Other = 4
}

public enum ReportStatus : byte
{
    Open = 0,
    Resolved = 1,
    Dismissed = 2
}

/// <summary>
/// A user report against an asset, a comment or a profile. Targets are polymorphic, so the row
/// stores the kind and id plus the owner at report time for the queue.
/// </summary>
public sealed class Report
{
    public int Id { get; set; }

    public int? ReporterUserId { get; set; }
    public User? Reporter { get; set; }

    public ReportTargetKind TargetKind { get; set; }
    public int TargetId { get; set; }

    /// <summary>Owner of the reported content when the report was filed.</summary>
    public int? TargetUserId { get; set; }

    public ReportReason Reason { get; set; }
    public string? Details { get; set; }

    public ReportStatus Status { get; set; } = ReportStatus.Open;

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? ResolvedAt { get; set; }
    public int? ResolvedByUserId { get; set; }
    public string? ResolutionNote { get; set; }
}

/// <summary>
/// One staged replacement for a content-locked asset. The asset's own row stays public and
/// unchanged; verifying this row swaps its bytes into the asset, rejecting it drops them.
/// </summary>
public sealed class AssetPendingVersion
{
    public int AssetId { get; set; }
    public Asset Asset { get; set; } = null!;

    public required string ContentHash { get; set; }

    /// <summary>Path within the storage root, derived from the hash.</summary>
    public required string StoragePath { get; set; }

    public long SizeBytes { get; set; }

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public enum AssetReviewStatus
{
    Legacy = 0,
    Pending = 1,
    Verified = 2,
    Rejected = 3
}

public static class AssetCatalog
{
    /// <summary>What can be fetched by hash: reviewed and not taken down, listed or not.</summary>
    public static IQueryable<Asset> Servable(this IQueryable<Asset> assets) => assets.Where(asset =>
        !asset.IsTakedown
        && (asset.ReviewStatus == AssetReviewStatus.Verified || asset.ReviewStatus == AssetReviewStatus.Legacy)
    );

    /// <summary>What browsing, searching and ranking show.</summary>
    public static IQueryable<Asset> Listed(this IQueryable<Asset> assets)
        => assets.Servable().Where(asset => asset.IsPublic);

    public static string ReviewLabel(this AssetReviewStatus status) => status switch
    {
        AssetReviewStatus.Legacy => "Previously published",
        AssetReviewStatus.Pending => "Pending verification",
        AssetReviewStatus.Verified => "Verified",
        AssetReviewStatus.Rejected => "Rejected",
        _ => throw new ArgumentOutOfRangeException(nameof(status))
    };
}

/// <summary>
/// An administrator-curated set of assets: a game's car pool, the stages a competition runs, and
/// so on. Addressed by <see cref="PublicId"/> so renaming it never breaks a reference; the id is
/// generated once and never changes.
/// </summary>
public sealed class AssetList
{
    public int Id { get; set; }

    /// <summary>Immutable reference; lower-case 32 hex characters. Never derived from the name.</summary>
    public required string PublicId { get; set; }

    public required string Name { get; set; }

    public string? Description { get; set; }

    /// <summary>The only asset type the list accepts, or null for a mixed list.</summary>
    public AssetType? Kind { get; set; }

    /// <summary>Published lists are readable without signing in; drafts are admin-only.</summary>
    public bool IsPublic { get; set; }

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;

    public List<AssetListEntry> Entries { get; set; } = [];
}

/// <summary>One asset in a list. Position orders the list; membership is unique per list.</summary>
public sealed class AssetListEntry
{
    public int Id { get; set; }

    public int ListId { get; set; }
    public AssetList List { get; set; } = null!;

    public int? AssetId { get; set; }
    public Asset? Asset { get; set; }
    public string? StockHash { get; set; }
    public StockAsset? StockAsset { get; set; }

    public int Position { get; set; }
    public int? LapCount { get; set; }
    public bool DisableSpecialStageProperties { get; set; }
}

public sealed class StockAsset
{
    public required string ContentHash { get; set; }
    public required string GameId { get; set; }
    public required string Name { get; set; }
    public AssetType Type { get; set; }
    public required string StoragePath { get; set; }
    public long SizeBytes { get; set; }
    public bool IsListed { get; set; } = true;
    public bool IsShipped { get; set; } = true;
    public bool IsCurrentVersion { get; set; } = true;
}

public sealed class Clan
{
    public int Id { get; set; }
    public required string Name { get; set; }
    public required string NameNormalized { get; set; }
    public string? Tag { get; set; }
    public int? OwnerId { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public List<ClanMember> Members { get; set; } = [];
}

public sealed class ClanMember
{
    public int Id { get; set; }
    public int ClanId { get; set; }
    public Clan Clan { get; set; } = null!;
    public int UserId { get; set; }
    public User User { get; set; } = null!;
    public DateTimeOffset JoinedAt { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>
/// A player's competitive rating, per gamemode. Ratings are never written from a client;
/// only a trusted result report changes them.
/// </summary>
public sealed class Rating
{
    public int Id { get; set; }
    public int UserId { get; set; }
    public User User { get; set; } = null!;

    /// <summary>Gamemode id, e.g. <c>nfmm/pvp</c>.</summary>
    public required string Gamemode { get; set; }

    public double Elo { get; set; } = 1500;
    public int Wins { get; set; }
    public int Losses { get; set; }
    public int Matches { get; set; }
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class Match
{
    public int Id { get; set; }

    /// <summary>The lobby's match key. Unique, so a retried report is ignored rather than re-rated.</summary>
    public required string MatchKey { get; set; }

    /// <summary>Id of the trusted server (key id) that reported this result.</summary>
    public required string ResultServerId { get; set; }

    public required string Gamemode { get; set; }
    public required string StageName { get; set; }

    /// <summary>Content hash of the stage the race ran on, so a later edit cannot rewrite history.</summary>
    public string? StageHash { get; set; }

    public TimeSpan Duration { get; set; }
    public DateTimeOffset PlayedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset ReportedAt { get; set; } = DateTimeOffset.UtcNow;

    public List<MatchParticipant> Participants { get; set; } = [];
}

public sealed class MatchParticipant
{
    public int Id { get; set; }
    public int MatchId { get; set; }
    public Match Match { get; set; } = null!;

    /// <summary>Null when the reporter's player id does not map to a registered account.</summary>
    public int? UserId { get; set; }

    public User? User { get; set; }

    /// <summary>Zero-based finish position.</summary>
    public int FinishPosition { get; set; }

    public TimeSpan? FinishTime { get; set; }

    /// <summary>True when the participant was a bot; bots are recorded but never rated.</summary>
    public bool IsBot { get; set; }
}

/// <summary>
/// An accepted time trial. The tick count is the server's simulation result, not the client's
/// claim, so a leaderboard never exposes an unverified time.
/// </summary>
public sealed class TimeTrial
{
    public int Id { get; set; }

    public int UserId { get; set; }
    public User User { get; set; } = null!;

    /// <summary>
    /// Content hash of the stage asset the replay was simulated against. Informational: boards
    /// group on <see cref="StageKey"/>, which survives content changes that do not touch gameplay.
    /// </summary>
    public required string StageHash { get; set; }

    /// <summary>Content hash of the car asset the replay was simulated against. Informational.</summary>
    public required string CarHash { get; set; }

    /// <summary>
    /// Gameplay key (64 lowercase hex) of the stage; null for a replay that could not be keyed or
    /// was superseded by another of the same user's, which keeps it off every board.
    /// </summary>
    public string? StageKey { get; set; }

    /// <summary>Gameplay key (64 lowercase hex) of the car; null under the same conditions as <see cref="StageKey"/>.</summary>
    public string? CarKey { get; set; }

    public required string StageName { get; set; }
    public required string CarName { get; set; }

    /// <summary>Ticks the server's simulation took to finish. The ranking key.</summary>
    public int TotalTicks { get; set; }

    /// <summary>Path within the storage root holding the replay bytes.</summary>
    public required string StoragePath { get; set; }

    /// <summary>Replay format version, from the backend that recorded it.</summary>
    public int ReplayVersion { get; set; }

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    /// <summary>Marked when the assets it was validated against are later removed, so it stops ranking.</summary>
    public bool IsValid { get; set; } = true;

    /// <summary>Driven on a ranked run by an official build. False for every time set before anticheat.</summary>
    public bool IsVerified { get; set; }
}

/// <summary>
/// One ranked attempt: issued before the start, finished the moment the run ends, used by one upload.
/// Times are Unix milliseconds because SQLite cannot compare a DateTimeOffset.
/// </summary>
public sealed class TimeTrialRun
{
    public int Id { get; set; }
    public required string RunId { get; set; }

    public int UserId { get; set; }
    public User User { get; set; } = null!;

    public required string StageKey { get; set; }
    public required string CarKey { get; set; }

    /// <summary>Varies the car's stats slightly, so inputs made for one run do not fit another.</summary>
    public int Seed { get; set; }

    public long IssuedAtUnixMs { get; set; }
    public long? FinishedAtUnixMs { get; set; }
    public int? Ticks { get; set; }

    /// <summary>SHA-256 of the plain recording, fixed at the finish.</summary>
    public string? Digest { get; set; }

    public long? UsedAtUnixMs { get; set; }
}

/// <summary>
/// Cache of one asset's gameplay key. The key is a pure function of the stored bytes and the
/// identity version, so a row never goes stale; a null <see cref="Key"/> records bytes that cannot
/// be keyed (legacy .rad, unreadable) so they are not retried.
/// </summary>
public sealed class GameplayKey
{
    public required string ContentHash { get; set; }

    /// <summary>Only <see cref="AssetType.Stage"/> and <see cref="AssetType.Car"/>.</summary>
    public AssetType Kind { get; set; }

    /// <summary><c>GameplayIdentity.Version</c> the key was computed under.</summary>
    public int IdentityVersion { get; set; }

    public string? Key { get; set; }
}
