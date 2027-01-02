using Microsoft.EntityFrameworkCore;

namespace NFMWorld.Archive.Data;

/// <summary>
/// The archive's database. SQLite in WAL mode; uploaded files live on disk and this only
/// indexes them, so a lost database can be rebuilt by rescanning the storage root.
/// </summary>
public sealed class ArchiveDbContext(
    DbContextOptions<ArchiveDbContext> options,
    ThumbnailQueue? thumbnailQueue = null,
    GameplayKeyIndex? keyIndex = null,
    StageNavigationQueue? navigationQueue = null
) : DbContext(options)
{
    /// <summary>The application's gameplay key index; null on a context built by hand.</summary>
    public GameplayKeyIndex? KeyIndex => keyIndex;

    public DbSet<User> Users => Set<User>();
    public DbSet<Session> Sessions => Set<Session>();
    public DbSet<ExternalLogin> ExternalLogins => Set<ExternalLogin>();
    public DbSet<OauthPending> OauthPending => Set<OauthPending>();
    public DbSet<DeviceLoginGrant> DeviceLoginGrants => Set<DeviceLoginGrant>();
    public DbSet<AuthAudit> AuthAudit => Set<AuthAudit>();
    public DbSet<Asset> Assets => Set<Asset>();
    public DbSet<AssetRevision> AssetRevisions => Set<AssetRevision>();
    public DbSet<RaceAssetLease> RaceAssetLeases => Set<RaceAssetLease>();
    public DbSet<SavedAsset> SavedAssets => Set<SavedAsset>();
    public DbSet<AssetVote> AssetVotes => Set<AssetVote>();
    public DbSet<AssetComment> AssetComments => Set<AssetComment>();
    public DbSet<Report> Reports => Set<Report>();
    public DbSet<AssetPendingVersion> AssetPendingVersions => Set<AssetPendingVersion>();
    public DbSet<StockAsset> StockAssets => Set<StockAsset>();
    public DbSet<GameplayKey> GameplayKeys => Set<GameplayKey>();
    public DbSet<AssetList> AssetLists => Set<AssetList>();
    public DbSet<AssetListEntry> AssetListEntries => Set<AssetListEntry>();
    public DbSet<Clan> Clans => Set<Clan>();
    public DbSet<ClanMember> ClanMembers => Set<ClanMember>();
    public DbSet<Rating> Ratings => Set<Rating>();
    public DbSet<Match> Matches => Set<Match>();
    public DbSet<MatchParticipant> MatchParticipants => Set<MatchParticipant>();
    public DbSet<TimeTrial> TimeTrials => Set<TimeTrial>();
    public DbSet<TimeTrialRun> TimeTrialRuns => Set<TimeTrialRun>();
    public DbSet<ModerationAction> ModerationActions => Set<ModerationAction>();
    public DbSet<HwidBan> HwidBans => Set<HwidBan>();
    public DbSet<ArchiveSettings> Settings => Set<ArchiveSettings>();
    public DbSet<CosmeticDefinition> CosmeticItems => Set<CosmeticDefinition>();
    public DbSet<CosmeticRarity> CosmeticRarities => Set<CosmeticRarity>();

    public Task<Dictionary<string, CosmeticRarity>> RaritiesAsync(CancellationToken ct)
        => CosmeticRarities.AsNoTracking().ToDictionaryAsync(r => r.Id, ct);

    public DbSet<InventoryEntry> InventoryItems => Set<InventoryEntry>();
    public DbSet<CosmeticAccount> CosmeticAccounts => Set<CosmeticAccount>();
    public DbSet<UserStat> UserStats => Set<UserStat>();
    public DbSet<Donation> Donations => Set<Donation>();
    public DbSet<DropLog> DropLog => Set<DropLog>();

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        var published = UpdateAssetMetadata();
        var count = base.SaveChanges(acceptAllChangesOnSuccess);
        EnqueuePublishedWork(published);

        return count;
    }

    public override async Task<int> SaveChangesAsync(
        bool acceptAllChangesOnSuccess,
        CancellationToken cancellationToken = default
    )
    {
        var published = UpdateAssetMetadata();
        var count = await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
        EnqueuePublishedWork(published);

        return count;
    }

    /// <summary>
    /// Starts the background work of an asset that became downloadable or changed. Saving does this itself,
    /// except inside a transaction: call it after the commit. Unlisted assets get navigation but no thumbnail.
    /// </summary>
    internal void EnqueuePublishedWork(int assetId)
    {
        thumbnailQueue?.Enqueue(assetId);
        navigationQueue?.Enqueue(assetId);
    }

    private void EnqueuePublishedWork(List<Asset>? assets)
    {
        if (assets is not null)
            foreach (var asset in assets)
                EnqueuePublishedWork(asset.Id);
    }

    private List<Asset>? UpdateAssetMetadata()
    {
        List<Asset>? published = null;
        var notify = thumbnailQueue is not null && Database.CurrentTransaction is null;

        foreach (var entry in ChangeTracker.Entries<Asset>())
        {
            var descriptionChanged = entry.Property(a => a.Description).IsModified;
            var visibilityChanged = entry.Property(a => a.IsPublic).IsModified;
            var hashChanged = entry.Property(a => a.ContentHash).IsModified;

            if (entry.State == EntityState.Added || descriptionChanged)
            {
                entry.Entity.Tags = AssetTags.Extract(entry.Entity.Description);
                entry.Entity.TagsSearch = AssetTags.SearchText(entry.Entity.Tags);
            }

            if (entry.State == EntityState.Added)
            {
                entry.Entity.CreatedAtUnixMs = entry.Entity.CreatedAt.ToUnixTimeMilliseconds();
                entry.Entity.UpdatedAtUnixMs = (entry.Entity.UpdatedAt ?? entry.Entity.CreatedAt).ToUnixTimeMilliseconds();
            }
            else if (entry.State == EntityState.Modified)
            {
                if (descriptionChanged
                    || entry.Property(a => a.Name).IsModified
                    || visibilityChanged
                    || hashChanged)
                    entry.Property(a => a.UpdatedAt).CurrentValue = DateTimeOffset.UtcNow;

                if (entry.Property(a => a.UpdatedAt).IsModified)
                    entry.Entity.UpdatedAtUnixMs =
                        (entry.Entity.UpdatedAt ?? entry.Entity.CreatedAt).ToUnixTimeMilliseconds();
            }

            if (notify
                && entry.Entity.IsServable
                && AssetPreview.Mode(entry.Entity.Type) is not null
                && (entry.State == EntityState.Added
                    || entry.State == EntityState.Modified
                    && (visibilityChanged
                        || hashChanged
                        || entry.Property(a => a.ReviewStatus).IsModified
                        || entry.Property(a => a.IsTakedown).IsModified)))
                (published ??= []).Add(entry.Entity);
        }

        return published;
    }

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.Entity<ArchiveSettings>().Property(setting => setting.Id).ValueGeneratedNever();
        model.Entity<AssetRevision>(e =>
            {
                e.HasKey(revision => revision.ContentHash);
                e.HasOne(revision => revision.Asset).WithMany().HasForeignKey(revision => revision.AssetId);
            }
        );
        model.Entity<RaceAssetLease>(e =>
            {
                e.HasKey(lease => new { lease.MatchKey, lease.ContentHash });
                e.HasIndex(lease => new { lease.ContentHash, lease.ExpiresAtUnixMs });
                e.HasIndex(lease => lease.StoragePath);
            }
        );

        model.Entity<User>(e =>
            {
                // Case-insensitive uniqueness is enforced with a normalised column, because SQLite's
                // NOCASE only folds ASCII and usernames may not be.
                e.HasIndex(u => u.UsernameNormalized).IsUnique();
                // Public lists skip tombstones; the index keeps that cheap.
                e.HasIndex(u => u.DeletedAt);
                e.Property(u => u.Username).HasMaxLength(32);
                e.Property(u => u.UsernameNormalized).HasMaxLength(32);
                e.Property(u => u.Bio).HasMaxLength(2000);
                e.Property(u => u.AvatarHash).HasMaxLength(64);
                e.Property(u => u.AvatarStoragePath).HasMaxLength(256);
                e.Property(u => u.AvatarContentType).HasMaxLength(64);
                e.Property(u => u.Hwid).HasMaxLength(128);
                e.Property(u => u.HwidCpu).HasMaxLength(8);
                e.HasIndex(u => u.HwidCpu);
            }
        );

        model.Entity<HwidBan>(e =>
            {
                e.Property(b => b.Hwid).HasMaxLength(128);
                e.Property(b => b.HwidCpu).HasMaxLength(8);
                e.HasIndex(b => b.HwidCpu);
            }
        );

        model.Entity<Session>(e =>
            {
                e.HasIndex(s => s.TokenHash).IsUnique();
                e.HasOne(s => s.User).WithMany(u => u.Sessions).OnDelete(DeleteBehavior.Cascade);
            }
        );

        model.Entity<ExternalLogin>(e =>
            {
                e.HasIndex(l => new { l.Provider, l.ProviderUserId }).IsUnique();
                e.HasOne(l => l.User).WithMany(u => u.ExternalLogins).OnDelete(DeleteBehavior.Cascade);
            }
        );

        model.Entity<DeviceLoginGrant>(e => { e.HasIndex(g => g.DeviceHash).IsUnique(); });

        model.Entity<AuthAudit>(e => { e.HasIndex(a => a.Timestamp); });

        model.Entity<Asset>(e =>
            {
                // Content-addressed: one row per distinct file, however many names point at it.
                e.HasIndex(a => a.ContentHash);
                e.HasIndex(a => new { a.Type, a.OwnerId });
                e.HasIndex(a => new { a.ReviewStatus, a.Id });
                e.HasIndex(a => new { a.CreatedAtUnixMs, a.Id });
                e.HasIndex(a => new { a.UpdatedAtUnixMs, a.Id });
                e.HasOne(a => a.Owner).WithMany().OnDelete(DeleteBehavior.SetNull);
            }
        );

        model.Entity<SavedAsset>(e =>
            {
                e.HasKey(asset => new { asset.UserId, asset.AssetId });
                e.Property(asset => asset.Category).HasMaxLength(SavedAsset.MaxCategoryLength);
                e.HasOne(asset => asset.Asset).WithMany().OnDelete(DeleteBehavior.Cascade);
                e.HasOne<User>().WithMany().HasForeignKey(asset => asset.UserId).OnDelete(DeleteBehavior.Cascade);
            }
        );

        model.Entity<AssetVote>(e =>
            {
                e.HasIndex(v => new { v.AssetId, v.UserId }).IsUnique();
                e.HasIndex(v => v.UserId);
                e.HasOne(v => v.Asset).WithMany(a => a.Votes).OnDelete(DeleteBehavior.Cascade);
                e.HasOne(v => v.User).WithMany(u => u.AssetVotes).OnDelete(DeleteBehavior.Cascade);
            }
        );

        model.Entity<AssetComment>(e =>
            {
                e.HasIndex(c => new { c.AssetId, c.Id });
                e.HasIndex(c => new { c.ParentCommentId, c.AssetId, c.Id });
                e.HasIndex(c => c.UserId);
                e.Property(c => c.Body).HasMaxLength(2000);
                e.HasOne(c => c.Asset).WithMany(a => a.Comments).OnDelete(DeleteBehavior.Cascade);
                e.HasOne(c => c.ParentComment).WithMany(c => c.Replies).OnDelete(DeleteBehavior.SetNull);
                e.HasOne(c => c.User).WithMany(u => u.Comments).OnDelete(DeleteBehavior.Cascade);
            }
        );

        model.Entity<Report>(e =>
            {
                e.HasIndex(r => new { r.Status, r.Id });
                e.HasIndex(r => new { r.TargetKind, r.TargetId });
                e.HasIndex(r => r.ReporterUserId);
                e.Property(r => r.Details).HasMaxLength(1000);
                e.HasOne(r => r.Reporter).WithMany().HasForeignKey(r => r.ReporterUserId)
                .OnDelete(DeleteBehavior.SetNull);
            }
        );

        model.Entity<AssetPendingVersion>(e =>
            {
                // One staged replacement per asset; deleting the asset drops it too.
                e.HasKey(v => v.AssetId);
                e.HasIndex(v => v.ContentHash);
                e.HasOne(v => v.Asset).WithOne(a => a.PendingVersion)
                .HasForeignKey<AssetPendingVersion>(v => v.AssetId).OnDelete(DeleteBehavior.Cascade);
            }
        );

        model.Entity<AssetList>(e =>
            {
                e.HasIndex(l => l.PublicId).IsUnique();
                e.HasIndex(l => l.IsPublic);
                e.Property(l => l.PublicId).HasMaxLength(32);
                e.Property(l => l.Name).HasMaxLength(AssetListRules.MaxNameLength);
                e.Property(l => l.Description).HasMaxLength(AssetUpload.MaxDescriptionLength);
            }
        );

        model.Entity<StockAsset>(e =>
            {
                e.HasKey(asset => asset.ContentHash);
                e.HasIndex(asset => new { asset.Type, asset.GameId, asset.IsCurrentVersion });
            }
        );

        model.Entity<GameplayKey>(e =>
            {
                e.HasKey(k => new { k.ContentHash, k.Kind, k.IdentityVersion });
                e.HasIndex(k => new { k.Kind, k.IdentityVersion, k.Key });
            }
        );

        model.Entity<AssetListEntry>(e =>
            {
                e.HasIndex(entry => new { entry.ListId, entry.AssetId }).IsUnique();
                e.HasIndex(entry => entry.AssetId);
                e.HasIndex(entry => new { entry.ListId, entry.StockHash }).IsUnique();
                e.HasIndex(entry => entry.StockHash);
                e.HasOne(entry => entry.List).WithMany(list => list.Entries).OnDelete(DeleteBehavior.Cascade);
                // Deleting an asset drops its memberships too; a stale entry would point at nothing.
                e.HasOne(entry => entry.Asset).WithMany().OnDelete(DeleteBehavior.Cascade);
                e.HasOne(entry => entry.StockAsset).WithMany().HasForeignKey(entry => entry.StockHash)
                .OnDelete(DeleteBehavior.Cascade);
                e.ToTable(table => table.HasCheckConstraint(
                        "CK_AssetListEntries_AssetSource",
                        "(AssetId IS NULL) <> (StockHash IS NULL)"
                    )
                );
            }
        );

        model.Entity<Clan>(e =>
            {
                e.HasIndex(c => c.NameNormalized).IsUnique();
                e.Property(c => c.Name).HasMaxLength(32);
                e.Property(c => c.NameNormalized).HasMaxLength(32);
                e.Property(c => c.Tag).HasMaxLength(6);
            }
        );

        model.Entity<ClanMember>(e =>
            {
                // One clan per user for now; relaxing this is a schema change, not a behaviour flag,
                // because membership is what rosters and clan ratings are keyed on.
                e.HasIndex(m => m.UserId).IsUnique();
                e.HasOne(m => m.Clan).WithMany(c => c.Members).OnDelete(DeleteBehavior.Cascade);
                e.HasOne(m => m.User).WithMany().OnDelete(DeleteBehavior.Cascade);
            }
        );

        model.Entity<Rating>(e =>
            {
                // One rating row per user per gamemode: rank is per gamemode, not global.
                e.HasIndex(r => new { r.UserId, r.Gamemode }).IsUnique();
                e.HasOne(r => r.User).WithMany(u => u.Ratings).OnDelete(DeleteBehavior.Cascade);
            }
        );

        model.Entity<Match>(e =>
            {
                // The lobby's MatchKey is the idempotency key: a retried report must not rate twice.
                e.HasIndex(m => m.MatchKey).IsUnique();
                e.HasIndex(m => m.ResultServerId);
            }
        );

        model.Entity<MatchParticipant>(e =>
            {
                e.HasIndex(p => new { p.MatchId, p.UserId });
                e.HasOne(p => p.Match).WithMany(m => m.Participants).OnDelete(DeleteBehavior.Cascade);
                e.HasOne(p => p.User).WithMany().OnDelete(DeleteBehavior.SetNull);
            }
        );

        model.Entity<TimeTrial>(e =>
            {
                e.HasIndex(t => new { t.UserId, t.StageKey, t.CarKey }).IsUnique();
                e.HasIndex(t => new { t.StageKey, t.CarKey, t.TotalTicks });
                e.HasOne(t => t.User).WithMany(u => u.TimeTrials).OnDelete(DeleteBehavior.Cascade);
            }
        );

        model.Entity<TimeTrialRun>(e =>
            {
                e.HasIndex(r => r.RunId).IsUnique();
                e.HasIndex(r => new { r.UserId, r.IssuedAtUnixMs });
                e.HasOne(r => r.User).WithMany().OnDelete(DeleteBehavior.Cascade);
            }
        );

        model.Entity<CosmeticRarity>(e =>
            {
                e.ToTable("CosmeticRarities");
                e.HasIndex(r => r.Name).IsUnique();
            }
        );

        model.Entity<CosmeticDefinition>(e =>
            {
                e.ToTable("CosmeticItems");
                e.HasIndex(i => i.SeedKey).IsUnique();
                e.Property(i => i.Name).HasMaxLength(80);
                e.Property(i => i.Kind).HasConversion<string>();
                e.Property(i => i.Rarity).IsRequired();
                e.Property(i => i.Source).HasConversion<string>();
            }
        );

        model.Entity<InventoryEntry>(e =>
            {
                e.ToTable("InventoryItems");
                e.HasKey(entry => new { entry.UserId, entry.ItemId });
                e.Property(entry => entry.Source).HasConversion<string>();
                e.HasOne(entry => entry.Item).WithMany().HasForeignKey(entry => entry.ItemId)
                .OnDelete(DeleteBehavior.Cascade);
                e.HasOne<User>().WithMany().HasForeignKey(entry => entry.UserId).OnDelete(DeleteBehavior.Cascade);
            }
        );

        model.Entity<CosmeticAccount>(e =>
            {
                e.HasKey(a => a.UserId);
                e.Property(a => a.UserId).ValueGeneratedNever();
                e.HasIndex(a => a.SupporterCode).IsUnique();
            }
        );

        model.Entity<UserStat>(e => { e.HasKey(s => new { s.UserId, s.Key }); });

        model.Entity<Donation>(e => { e.HasIndex(d => d.TransactionId).IsUnique(); });

        model.Entity<DropLog>(e =>
            {
                e.ToTable("DropLog");
                e.HasIndex(d => new { d.UserId, d.GrantedAtUnixMs });
            }
        );

        model.Entity<ModerationAction>(e =>
            {
                e.HasIndex(a => new { a.TargetUserId, a.Id });
                e.HasIndex(a => a.CreatedAt);
            }
        );
    }
}
