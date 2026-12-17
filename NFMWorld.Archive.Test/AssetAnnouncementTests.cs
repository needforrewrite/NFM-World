using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NFMWorld.Archive.Data;

namespace NFMWorld.Archive.Test;

/// <summary>
/// The first-listing Discord announcement: one post per upload, only once it is actually public,
/// and no row is marked when the post fails.
/// </summary>
[TestClass]
public class AssetAnnouncementTests
{
    private static readonly string Hash = new('a', 64);

    [TestMethod]
    public async Task AnnounceAsync_ListedUpload_PostsOneMessageAndMarksTheRow()
    {
        await using var fixture = await Fixture.CreateAsync();
        var asset = await fixture.SeedAssetAsync(AssetReviewStatus.Verified, isPublic: true);
        var handler = new RecordingHandler(HttpStatusCode.NoContent);

        await fixture.AnnounceAsync(handler, asset.Id);
        await fixture.AnnounceAsync(handler, asset.Id);

        Assert.HasCount(1, handler.Bodies);
        Assert.AreEqual("https://discord.test/webhook", handler.Requests.Single().ToString());

        using var payload = JsonDocument.Parse(handler.Bodies[0]);
        var embed = payload.RootElement.GetProperty("embeds")[0];
        Assert.AreEqual("Coast", embed.GetProperty("title").GetString());
        Assert.AreEqual($"https://archive.test/asset/{asset.Id}", embed.GetProperty("url").GetString());
        Assert.AreEqual("Stage", embed.GetProperty("fields")[0].GetProperty("value").GetString());
        Assert.AreEqual("artist", embed.GetProperty("fields")[1].GetProperty("value").GetString());
        // No stored thumbnail, so the large image is the share icon the asset page uses for OpenGraph.
        Assert.AreEqual(
            "https://archive.test/branding/share-icon.png",
            embed.GetProperty("image").GetProperty("url").GetString()
        );
        Assert.IsFalse(embed.TryGetProperty("thumbnail", out _));

        var saved = await fixture.ReadAsync(asset.Id);
        Assert.IsNotNull(saved.AnnouncedAt);
    }

    [DataRow(false, AssetReviewStatus.Verified)]
    [DataRow(true, AssetReviewStatus.Pending)]
    [DataRow(true, AssetReviewStatus.Rejected)]
    [TestMethod]
    public async Task AnnounceAsync_UnlistedUpload_PostsNothing(bool isPublic, AssetReviewStatus review)
    {
        await using var fixture = await Fixture.CreateAsync();
        var asset = await fixture.SeedAssetAsync(review, isPublic);
        var handler = new RecordingHandler(HttpStatusCode.NoContent);

        await fixture.AnnounceAsync(handler, asset.Id);

        Assert.IsEmpty(handler.Bodies);
        Assert.IsNull((await fixture.ReadAsync(asset.Id)).AnnouncedAt);
    }

    [TestMethod]
    public async Task AnnounceAsync_DiscordRefuses_LeavesTheRowEligible()
    {
        await using var fixture = await Fixture.CreateAsync();
        var asset = await fixture.SeedAssetAsync(AssetReviewStatus.Verified, isPublic: true);
        var handler = new RecordingHandler(HttpStatusCode.InternalServerError);

        await fixture.AnnounceAsync(handler, asset.Id);

        Assert.HasCount(1, handler.Bodies);
        Assert.IsNull((await fixture.ReadAsync(asset.Id)).AnnouncedAt);

        var retry = new RecordingHandler(HttpStatusCode.NoContent);
        await fixture.AnnounceAsync(retry, asset.Id);
        Assert.HasCount(1, retry.Bodies);
        Assert.IsNotNull((await fixture.ReadAsync(asset.Id)).AnnouncedAt);
    }

    [TestMethod]
    public async Task AnnounceAsync_NoWebhookConfigured_DoesNotMarkTheRow()
    {
        await using var fixture = await Fixture.CreateAsync();
        var asset = await fixture.SeedAssetAsync(AssetReviewStatus.Verified, isPublic: true);
        var handler = new RecordingHandler(HttpStatusCode.NoContent);
        fixture.Options.DiscordWebhookUrl = "";

        await fixture.AnnounceAsync(handler, asset.Id);

        Assert.IsEmpty(handler.Bodies);
        Assert.IsNull((await fixture.ReadAsync(asset.Id)).AnnouncedAt);
    }

    [TestMethod]
    public async Task AnnounceAsync_StageWaitsForTheCustomThumbnail()
    {
        await using var fixture = await Fixture.CreateAsync();
        fixture.Options.GamePreviewUrl = "https://play.test/preview";
        var asset = await fixture.SeedAssetAsync(AssetReviewStatus.Verified, isPublic: true);
        var handler = new RecordingHandler(HttpStatusCode.NoContent);

        // The worker's rendered stage image is not the author's custom thumbnail.
        fixture.WriteStageThumbnail(asset, AssetThumbnails.StageRevision);
        await fixture.AnnounceAsync(handler, asset.Id);

        Assert.IsEmpty(handler.Bodies);
        Assert.IsNull((await fixture.ReadAsync(asset.Id)).AnnouncedAt);

        fixture.WriteCustomThumbnail(asset);
        await fixture.AnnounceAsync(handler, asset.Id);

        Assert.HasCount(1, handler.Bodies);
        Assert.IsNotNull((await fixture.ReadAsync(asset.Id)).AnnouncedAt);

        using var payload = JsonDocument.Parse(handler.Bodies.Single());
        var embed = payload.RootElement.GetProperty("embeds")[0];
        var thumbnails = new AssetThumbnails(new FileStorage(fixture.StorageRoot));
        Assert.AreEqual(
            "https://archive.test" + thumbnails.Url(asset),
            embed.GetProperty("image").GetProperty("url").GetString()
        );
        Assert.IsFalse(embed.TryGetProperty("thumbnail", out _));
    }

    [TestMethod]
    [DataRow(AssetType.Car)]
    [DataRow(AssetType.StagePiece)]
    [DataRow(AssetType.Wheel)]
    public async Task AnnounceAsync_WithThumbnailWorker_DefersModelAnnouncement(AssetType type)
    {
        await using var fixture = await Fixture.CreateAsync();
        fixture.Options.GamePreviewUrl = "https://play.test/preview";
        fixture.Options.ThumbnailBrowserEndpoint = "http://127.0.0.1:9222";
        var asset = await fixture.SeedAssetAsync(AssetReviewStatus.Verified, isPublic: true, type: type);
        var handler = new RecordingHandler(HttpStatusCode.NoContent);

        await fixture.AnnounceAsync(handler, asset.Id);

        Assert.IsEmpty(handler.Bodies);
        Assert.IsNull((await fixture.ReadAsync(asset.Id)).AnnouncedAt);
    }

    [TestMethod]
    [DataRow(AssetType.Car, false)]
    [DataRow(AssetType.Texture, true)]
    public async Task AnnounceAsync_WithoutGeneratedThumbnailsForTheKind_PostsImmediately(
        AssetType type,
        bool configureBrowser
    )
    {
        await using var fixture = await Fixture.CreateAsync();
        fixture.Options.GamePreviewUrl = "https://play.test/preview";
        if (configureBrowser)
            fixture.Options.ThumbnailBrowserPath = "chromium";

        var asset = await fixture.SeedAssetAsync(
            AssetReviewStatus.Verified,
            isPublic: true,
            type: type
        );
        var handler = new RecordingHandler(HttpStatusCode.NoContent);

        await fixture.AnnounceAsync(handler, asset.Id);

        Assert.HasCount(1, handler.Bodies);
        Assert.IsNotNull((await fixture.ReadAsync(asset.Id)).AnnouncedAt);
    }

    [TestMethod]
    public async Task ThumbnailWorker_AnnouncesStagePieceWithStoredThumbnailWhenApproved()
    {
        var handler = new RecordingHandler(HttpStatusCode.NoContent);
        using var factory = new ArchiveAppFactory
        {
            GamePreviewUrl = "https://play.test/preview",
            DiscordWebhookUrl = "https://discord.test/webhook",
            DiscordWebhookHandler = handler
        };
        using var app = factory.WithWebHostBuilder(builder => builder.UseSetting("Archive:ThumbnailBrowserPath", "unused"));
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ArchiveDbContext>();
        var storage = scope.ServiceProvider.GetRequiredService<FileStorage>();
        var stored = await storage.PutAsync(new byte[] { 1, 2, 3 }, CancellationToken.None);
        var asset = new Asset
        {
            Type = AssetType.StagePiece,
            Name = "Giant Spike Pillar",
            ContentHash = stored.Hash,
            StoragePath = stored.RelativePath,
            SizeBytes = stored.Size,
            IsPublic = true,
            IsValidated = true,
            ReviewStatus = AssetReviewStatus.Pending
        };
        db.Assets.Add(asset);
        await db.SaveChangesAsync();
        await File.WriteAllBytesAsync(Path.Combine(storage.Root, stored.RelativePath + ".thumb-1.webp"), [1, 2, 3]);

        asset.ReviewStatus = AssetReviewStatus.Verified;
        await db.SaveChangesAsync();

        using var payload = JsonDocument.Parse(await handler.FirstBody.Task.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.AreEqual(
            $"https://archive.test/browse/thumbnails/{asset.Id}/{asset.ContentHash}/1.webp",
            payload.RootElement.GetProperty("embeds")[0].GetProperty("image").GetProperty("url").GetString()
        );
    }

    [TestMethod]
    public async Task AnnounceAsync_FallsBackToPublicBaseUrlForTheLink()
    {
        await using var fixture = await Fixture.CreateAsync();
        var asset = await fixture.SeedAssetAsync(AssetReviewStatus.Verified, isPublic: true);
        var handler = new RecordingHandler(HttpStatusCode.NoContent);
        fixture.Options.PublicSiteUrl = "";
        fixture.Options.PublicBaseUrl = "https://cdn.test/";

        await fixture.AnnounceAsync(handler, asset.Id);

        using var payload = JsonDocument.Parse(handler.Bodies.Single());
        Assert.AreEqual(
            $"https://cdn.test/asset/{asset.Id}",
            payload.RootElement.GetProperty("embeds")[0].GetProperty("url").GetString()
        );
    }

    [TestMethod]
    public async Task VerifiedUpload_PostsTheAnnouncementFromTheUploadEndpoint()
    {
        if (ArchiveAppFactory.ValidatorPath is null)
            Assert.Inconclusive("The validator executable was not built beside the tests.");

        var handler = new RecordingHandler(HttpStatusCode.NoContent);
        using var factory = new ArchiveAppFactory
        {
            DiscordWebhookUrl = "https://discord.test/webhook",
            DiscordWebhookHandler = handler
        };
        using var client = factory.CreateClient();
        var registered = await client.PostAsJsonAsync("/auth/register", ArchiveAppFactory.Registration("artist"));
        var token = (await registered.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("token").GetString()!;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ArchiveDbContext>();
            db.Users.Single(user => user.UsernameNormalized == "artist").IsVerifiedUploader = true;
            await db.SaveChangesAsync();
        }

        using var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(AssetCrudTests.StagePackage("announced"));
        file.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        form.Add(file, "file", "stage.radpack");
        form.Add(new StringContent("Announced stage"), "name");
        form.Add(new StringContent("Stage"), "type");

        using var upload = await client.PostAsync("/assets/upload", form);
        Assert.AreEqual(HttpStatusCode.OK, upload.StatusCode, await upload.Content.ReadAsStringAsync());
        var asset = (await upload.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("asset");
        var id = asset.GetProperty("id").GetInt32();

        Assert.HasCount(1, handler.Bodies);
        using var payload = JsonDocument.Parse(handler.Bodies[0]);
        Assert.AreEqual(
            $"https://archive.test/asset/{id}",
            payload.RootElement.GetProperty("embeds")[0].GetProperty("url").GetString()
        );
    }

    private sealed class Fixture : IAsyncDisposable
    {
        private readonly SqliteConnection _connection;
        private readonly ArchiveDbContext _db;
        private readonly string _root;

        private Fixture(SqliteConnection connection, ArchiveDbContext db, string root, ArchiveOptions options)
        {
            _connection = connection;
            _db = db;
            _root = root;
            Options = options;
        }

        public ArchiveOptions Options { get; }

        public string StorageRoot => _root;

        public static async Task<Fixture> CreateAsync()
        {
            var connection = new SqliteConnection("Data Source=:memory:");
            await connection.OpenAsync();
            var db = new ArchiveDbContext(
                new DbContextOptionsBuilder<ArchiveDbContext>().UseSqlite(connection).Options
            );
            await db.Database.EnsureCreatedAsync();

            var root = Path.Combine(Path.GetTempPath(), "nfmw-announcements", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            var options = new ArchiveOptions
            {
                DiscordWebhookUrl = "https://discord.test/webhook",
                PublicSiteUrl = "https://archive.test"
            };

            return new Fixture(connection, db, root, options);
        }

        public async Task<Asset> SeedAssetAsync(
            AssetReviewStatus review,
            bool isPublic,
            AssetType type = AssetType.Stage
        )
        {
            var owner = new User { Username = "artist", UsernameNormalized = "artist" };
            var asset = new Asset
            {
                Owner = owner,
                Type = type,
                Name = "Coast",
                Description = "Scenic #Rally",
                ContentHash = Hash,
                StoragePath = $"{Hash[..2]}/{Hash}",
                SizeBytes = 10,
                IsPublic = isPublic,
                IsValidated = true,
                ReviewStatus = review
            };
            _db.Assets.Add(asset);
            await _db.SaveChangesAsync();

            return asset;
        }

        public Task<Asset> ReadAsync(int id)
            => _db.Assets.AsNoTracking().SingleAsync(asset => asset.Id == id);

        public void WriteCustomThumbnail(Asset asset)
            => WriteThumbnail(asset, $"thumb-custom-{asset.Id}");

        public void WriteStageThumbnail(Asset asset, int revision)
            => WriteThumbnail(asset, $"thumb-{revision}");

        private void WriteThumbnail(Asset asset, string suffix)
        {
            var path = Path.Combine(StorageRoot, $"{asset.StoragePath}.{suffix}.webp");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, [1, 2, 3]);
        }

        public Task AnnounceAsync(HttpMessageHandler handler, int assetId)
        {
            var service = new AssetAnnouncements(
                _db,
                Options,
                new AssetThumbnails(new FileStorage(_root)),
                new SingleClientFactory(handler),
                NullLogger<AssetAnnouncements>.Instance
            );

            return service.AnnounceAsync(assetId, CancellationToken.None);
        }

        public ValueTask DisposeAsync()
        {
            _db.Dispose();
            _connection.Dispose();

            try
            {
                Directory.Delete(_root, recursive: true);
            }
            catch (IOException)
            {
            }

            return ValueTask.CompletedTask;
        }
    }

    private sealed class SingleClientFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private sealed class RecordingHandler(HttpStatusCode status) : HttpMessageHandler
    {
        public TaskCompletionSource<string> FirstBody { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public List<string> Bodies { get; } = [];
        public List<Uri> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken
        )
        {
            Requests.Add(request.RequestUri!);
            var body = await request.Content!.ReadAsStringAsync(cancellationToken);
            Bodies.Add(body);
            FirstBody.TrySetResult(body);

            return new HttpResponseMessage(status);
        }
    }
}
