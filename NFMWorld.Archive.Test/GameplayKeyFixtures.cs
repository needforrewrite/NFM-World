using Microsoft.Extensions.DependencyInjection;
using NFMWorld.Archive.Data;
using NFMWorldLibrary;
using NFMWorldLibrary.Content;
using NFMWorldLibrary.Files;
using NFMWorldLibrary.Rad;
using NFMWorldLibrary.Radpack;

namespace NFMWorld.Archive.Test;

/// <summary>Builders for time-trial tests: keyed assets and replays that carry their own stage and car.</summary>
internal static class GameplayKeyFixtures
{
    public static string Hash(char c) => new(c, 64);

    public static StageLoader Stage(string name = "Archive Stage", int? fog = null)
        => new()
        {
            Path = "custom/" + name, Name = name, nlaps = 2, FogDensity = fog, maxr = 5000, maxl = -5000, maxt = 6000, maxb = -6000
        };

    public static Rad3d Car(string name = "Test Car", string carClass = "A")
        => new([], castsShadow: false, fileName: "custom/car") { Stats = CarStats.Default with { Name = name, Class = carClass } };

    public static string StageKey(StageLoader stage) => GameplayIdentity.Stage(stage);

    public static string CarKey(Rad3d car) => GameplayIdentity.Model(car);

    public static byte[] Replay(StageLoader stage, Rad3d car, int? version = null)
    {
        var replay = new SavedTimeTrial("custom/car", "custom/stage", stage, car)
        {
            RunId = Guid.NewGuid().ToString("N"), RunSeed = 7
        };

        if (version is { } v)
            replay.Version = v;

        return replay.ToBytes();
    }

    /// <summary>Registers a finished run for this recording, as if the user had just driven it.</summary>
    public static async Task AddRunAsync(ArchiveAppFactory factory, byte[] recording, string username = "racer")
    {
        var replay = SavedTimeTrial.Load(recording)!;
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ArchiveDbContext>();
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        db.TimeTrialRuns.Add(
            new TimeTrialRun
            {
                RunId = replay.RunId!,
                UserId = db.Users.Single(u => u.UsernameNormalized == username).Id,
                StageKey = replay.StageData is { } stage ? StageKey(stage) : Hash('0'),
                CarKey = replay.CarData is { } car ? CarKey(car) : Hash('0'),
                Seed = replay.RunSeed!.Value,
                IssuedAtUnixMs = now,
                FinishedAtUnixMs = now,
                Ticks = replay.TickCount,
                Digest = ContentHashes.Of(recording)
            }
        );
        await db.SaveChangesAsync();
    }

    /// <summary>Stores a published, validated, verified upload of <paramref name="bytes"/> and returns its row.</summary>
    public static async Task<Asset> AddUploadAsync(
        IServiceProvider services,
        AssetType kind,
        string name,
        byte[] bytes,
        string owner = "artist"
    )
    {
        var db = services.GetRequiredService<ArchiveDbContext>();
        var storage = services.GetRequiredService<FileStorage>();
        var stored = await storage.PutAsync(bytes, CancellationToken.None);
        var asset = new Asset
        {
            Type = kind, Name = name, ContentHash = stored.Hash, StoragePath = stored.RelativePath, SizeBytes = stored.Size,
            IsPublic = true, IsValidated = true, ReviewStatus = AssetReviewStatus.Verified,
            Owner = db.Users.FirstOrDefault(u => u.UsernameNormalized == owner)
                    ?? new User { Username = owner, UsernameNormalized = owner }
        };
        db.Assets.Add(asset);
        await db.SaveChangesAsync();

        return asset;
    }

    public static byte[] StageBytes(StageLoader stage) => StockCatalog.PackageStage("course", stage);

    public static byte[] CarBytes(Rad3d car) => StockCatalog.PackageModel(AssetKind.Car, "custom/car", car);

    /// <summary>A cache row, so a test that does not need the validator can still resolve a key.</summary>
    public static void AddKey(ArchiveDbContext db, string contentHash, AssetType kind, string? key)
        => db.GameplayKeys.Add(
            new GameplayKey { ContentHash = contentHash, Kind = kind, IdentityVersion = GameplayKeyIndex.Version, Key = key }
        );

    /// <summary>A stock asset whose bytes are never read, keyed directly.</summary>
    public static void AddKeyedStock(ArchiveDbContext db, AssetType kind, string hash, string key, string name = "Stock")
    {
        db.StockAssets.Add(
            new StockAsset
            {
                ContentHash = hash, GameId = "nfmm/" + name.ToLowerInvariant(), Name = name, Type = kind, StoragePath = "test/" + hash
            }
        );
        AddKey(db, hash, kind, key);
    }
}
