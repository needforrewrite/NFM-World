namespace NFMWorld.Archive;

/// <summary>
/// Archive configuration, read from the <c>Archive</c> configuration section.
/// </summary>
public sealed class ArchiveOptions
{
    /// <summary>SQLite connection string.</summary>
    public string Database { get; set; } = "Data Source=archive.db";

    /// <summary>Directory holding uploaded files. Files are the source of truth; the database indexes them.</summary>
    public string StorageRoot { get; set; } = "storage";

    /// <summary>
    /// Stores and serves uploaded radpacks encrypted, sealing existing ones at startup. Only official
    /// builds can read them, and turning this off does not decrypt them again.
    /// </summary>
    public bool EncryptAssets { get; set; }

    /// <summary>Public origin uploaded files are served from. Must differ from this app's origin.</summary>
    public string PublicBaseUrl { get; set; } = "http://localhost:5288";

    /// <summary>
    /// Root the browser build is deployed at, e.g. <c>https://play.nfmw.net</c>. Empty disables the
    /// per-upload 3D preview, which would otherwise link into a host that is not there.
    /// </summary>
    public string GamePreviewUrl { get; set; } = "";

    /// <summary>Chromium executable for background thumbnail capture. Empty disables generation.</summary>
    public string? ThumbnailBrowserPath { get; set; }

    /// <summary>Loopback DevTools HTTP endpoint for a separate thumbnail browser.</summary>
    public string? ThumbnailBrowserEndpoint { get; set; }

    internal bool ThumbnailGenerationEnabled => !string.IsNullOrWhiteSpace(GamePreviewUrl)
                                                && (!string.IsNullOrWhiteSpace(ThumbnailBrowserPath)
                                                    || !string
                                                    .IsNullOrWhiteSpace(ThumbnailBrowserEndpoint));

    /// <summary>FFmpeg executable used to render stage soundtrack previews.</summary>
    public string SoundtrackFfmpegPath { get; set; } = "ffmpeg";

    /// <summary>
    /// Keys trusted to report match results, in <c>id=base64secret</c> form, comma separated.
    /// The lobby signs with one of these; nothing else may write ratings.
    /// </summary>
    public string TrustedServerKeys { get; set; } = "";

    /// <summary>Discord application credentials. Registration is disabled when either is empty.</summary>
    public string DiscordClientId { get; set; } = "";

    public string DiscordClientSecret { get; set; } = "";

    /// <summary>Origin the Discord OAuth flow returns to; must match the redirect URI registered with Discord.</summary>
    public string DiscordRedirectUri { get; set; } = "";

    /// <summary>
    /// Discord webhook that receives one message when an upload is first listed. Empty disables
    /// announcements. The URL is a secret: anyone holding it can post to that channel.
    /// </summary>
    public string DiscordWebhookUrl { get; set; } = "";

    /// <summary>
    /// Discord webhook that receives one message when a new time trial is recorded. Empty disables
    /// time-trial announcements (asset announcements above are unaffected). Set it to the same URL
    /// as <see cref="DiscordWebhookUrl"/> to post both kinds to one channel.
    /// </summary>
    public string DiscordTimeTrialWebhookUrl { get; set; } = "";

    /// <summary>
    /// Origin the website pages are served from, used to build links in outbound announcements.
    /// Empty falls back to <see cref="PublicBaseUrl"/>; a deployment that serves uploads from a
    /// different origin must set this.
    /// </summary>
    public string PublicSiteUrl { get; set; } = "";

    /// <summary>Verification token of the Ko-fi webhook. Empty disables <c>POST /kofi</c>.</summary>
    public string KofiVerificationToken { get; set; } = "";

    /// <summary>Chance that a winner of an eligible match gets a drop.</summary>
    public double DropChance { get; set; } = 0.5;

    /// <summary>Minimum time between two drops for one account.</summary>
    public TimeSpan DropCooldown { get; set; } = TimeSpan.FromMinutes(30);

    /// <summary>Most drops one account receives in 24 hours.</summary>
    public int DropDailyLimit { get; set; } = 5;

    /// <summary>Minimum gap between rewarded completions of one campaign by one account.</summary>
    public TimeSpan CampaignCooldown { get; set; } = TimeSpan.FromHours(1);

    /// <summary>Cookie/session lifetime.</summary>
    public TimeSpan SessionLifetime { get; set; } = TimeSpan.FromDays(28);

    /// <summary>Disables the registration and upload endpoints, for a read-only or private deployment.</summary>
    public bool ReadOnly { get; set; }

    /// <summary>Path to the validator executable. Time-trial and radpack validation are refused when empty.</summary>
    public string? ValidatorPath { get; set; }

    /// <summary>Directory the validator runs in; it needs the game's data tree beside it.</summary>
    public string? ValidatorWorkingDirectory { get; set; }

    /// <summary>Index the validator build's shipped cars and stages for curated lists.</summary>
    public bool IndexStockAssets { get; set; } = true;

    /// <summary>Hard wall clock for one validation. The validator is killed when it expires.</summary>
    public TimeSpan ValidationTimeout { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// How many stages have their bot navigation baked at once at startup. Unset uses half the
    /// processors; 0 turns baking off, for new uploads too.
    /// </summary>
    public int? NavigationWorkers { get; set; }

    /// <summary>Hard wall clock for baking one stage's navigation. Generous, because it runs at low priority.</summary>
    public TimeSpan NavigationTimeout { get; set; } = TimeSpan.FromMinutes(15);

    /// <summary>Grace between a deletion request and the sweep that erases the account.</summary>
    public TimeSpan DeletionGracePeriod { get; set; } = TimeSpan.FromDays(30);

    /// <summary>Minimum time between a player's own username changes.</summary>
    public TimeSpan UsernameChangeCooldown { get; set; } = TimeSpan.FromDays(30);

    /// <summary>
    /// Origins allowed to fetch asset downloads cross-origin, comma separated; <c>*</c> allows any
    /// page. Assets are public, credential-free downloads, so a page elsewhere - the standalone
    /// radpack preview - can read them without exposing anything a direct request would not.
    /// </summary>
    public string CorsOrigins { get; set; } = "*";

    /// <summary>
    /// Cloudflare zone whose edge caches <c>/assets/&lt;hash&gt;</c>; empty disables purging.
    /// </summary>
    public string? CloudflareZoneId { get; set; }

    /// <summary>
    /// API token with <c>Zone → Cache Purge → Purge</c> on that zone. Never logged. The purge URL is
    /// built from <see cref="PublicBaseUrl"/>, so it has to be the hostname players download from.
    /// </summary>
    public string? CloudflareApiToken { get; set; }
}
