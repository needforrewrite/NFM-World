using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using NFMWorld.Archive.Data;
using NFMWorldLibrary.Files;

namespace NFMWorld.Archive.Test;

/// <summary>
/// The website's entry point into the browser build. The link only exists when the archive is
/// configured with a preview host, and only for a kind that has a 3D view.
/// </summary>
[TestClass]
public class AssetPreviewTests
{
    private const string GameHost = "https://game.example";

    private static string Hash(char c) => new(c, 64);

    private static Asset NewAsset(string name, AssetType type, string hash) => new()
    {
        ReviewStatus = AssetReviewStatus.Legacy,
        Type = type,
        Name = name,
        ContentHash = hash,
        StoragePath = $"{hash[..2]}/{hash}",
        SizeBytes = 10,
        IsPublic = true,
        IsValidated = true
    };

    private static async Task<Dictionary<string, int>> SeedAsync(ArchiveAppFactory factory, params Asset[] assets)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ArchiveDbContext>();
        db.Users.Add(new User { Username = "artist", UsernameNormalized = "artist" });
        await db.SaveChangesAsync();

        var owner = db.Users.Single();

        foreach (var asset in assets)
        {
            asset.OwnerId ??= owner.Id;
            db.Assets.Add(asset);
        }

        await db.SaveChangesAsync();

        return assets.ToDictionary(a => a.Name, a => a.Id);
    }

    private static async Task<string> PageAsync(HttpClient client, string url)
    {
        var response = await client.GetAsync(url);
        response.EnsureSuccessStatusCode();

        return await response.Content.ReadAsStringAsync();
    }

    [TestMethod]
    public async Task AssetPage_ServesShareMetadataWithTheStoredThumbnail()
    {
        using var factory = new ArchiveAppFactory();
        using var crawler = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://archive.example"),
            AllowAutoRedirect = false,
            HandleCookies = false
        });
        crawler.DefaultRequestHeaders.UserAgent.ParseAdd("Discordbot/2.0");
        var stage = NewAsset("Road & Track", AssetType.Stage, Hash('a'));
        stage.Description = "  Fly through the canyon.\n\n Watch the turns.  ";
        await SeedAsync(factory, stage);

        var storage = factory.Services.GetRequiredService<FileStorage>();
        var source = Path.Combine(storage.Root, stage.StoragePath);
        Directory.CreateDirectory(Path.GetDirectoryName(source)!);
        await File.WriteAllBytesAsync(source, [1]);
        var image = Convert.FromBase64String("UklGRiIAAABXRUJQVlA4IBYAAAAwAQCdASoBAAEADsD+JaQAA3AAAAAA");
        await File.WriteAllBytesAsync(source + ".thumb-2.webp", image);
        await File.WriteAllBytesAsync(source + $".thumb-custom-{stage.Id}.webp", image);

        var page = await PageAsync(crawler, $"/asset/{stage.Id}?shared=1");
        var head = page[..page.IndexOf("</head>", StringComparison.Ordinal)];
        var imagePath = $"/browse/thumbnails/{stage.Id}/{stage.ContentHash}/3.webp";
        StringAssert.Contains(head, $"property=\"og:url\" content=\"https://archive.example/asset/{stage.Id}\"");
        StringAssert.Contains(head, "property=\"og:title\" content=\"Road &amp; Track\"");
        StringAssert.Contains(
            WebUtility.HtmlDecode(head),
            "property=\"og:description\" content=\"Stage by artist · Fly through the canyon. Watch the turns.\""
        );
        StringAssert.Contains(head, $"property=\"og:image\" content=\"https://archive.example{imagePath}\"");
        StringAssert.Contains(head, "property=\"og:image:type\" content=\"image/webp\"");

        using var imageHead = new HttpRequestMessage(HttpMethod.Head, imagePath);
        using var headResponse = await crawler.SendAsync(imageHead);
        Assert.AreEqual(HttpStatusCode.OK, headResponse.StatusCode);
        Assert.AreEqual("image/webp", headResponse.Content.Headers.ContentType?.MediaType);
        Assert.AreEqual((long)image.Length, headResponse.Content.Headers.ContentLength);
        Assert.AreEqual(0, (await headResponse.Content.ReadAsByteArrayAsync()).Length);
        CollectionAssert.AreEqual(image, await crawler.GetByteArrayAsync(imagePath));

        using var gameThumbnail = await crawler.GetAsync($"/assets/thumbnail/{stage.Id}/{stage.ContentHash}/3.png");
        Assert.AreEqual(HttpStatusCode.OK, gameThumbnail.StatusCode);
        Assert.AreEqual("image/png", gameThumbnail.Content.Headers.ContentType?.MediaType);
        var png = await gameThumbnail.Content.ReadAsByteArrayAsync();
        CollectionAssert.AreEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }, png[..8]);
    }

    [TestMethod]
    public async Task StockStageThumbnail_IsServedAsWebp()
    {
        using var factory = new ArchiveAppFactory();
        using var client = factory.CreateClient();
        using var response = await client.GetAsync("/stock-thumbnails/nfm1/1_introductory.webp");
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        Assert.AreEqual("image/webp", response.Content.Headers.ContentType?.MediaType);
    }

    [TestMethod]
    public async Task StageThumbnailByHash_ServesStoredThumbnailOnlyForListedStage()
    {
        using var factory = new ArchiveAppFactory();
        using var client = factory.CreateClient();
        var stage = NewAsset("Road & Track", AssetType.Stage, Hash('d'));
        var hidden = NewAsset("Hidden Stage", AssetType.Stage, Hash('e'));
        hidden.IsPublic = false;
        await SeedAsync(factory, stage, hidden);

        var storage = factory.Services.GetRequiredService<FileStorage>();
        var source = Path.Combine(storage.Root, stage.StoragePath);
        Directory.CreateDirectory(Path.GetDirectoryName(source)!);
        var image = Convert.FromBase64String("UklGRiIAAABXRUJQVlA4IBYAAAAwAQCdASoBAAEADsD+JaQAA3AAAAAA");
        await File.WriteAllBytesAsync(source + ".thumb-2.webp", image);

        using var served = await client.GetAsync($"/assets/{stage.ContentHash}/thumbnail.webp");
        Assert.AreEqual(HttpStatusCode.OK, served.StatusCode);
        Assert.AreEqual("image/webp", served.Content.Headers.ContentType?.MediaType);
        CollectionAssert.AreEqual(image, await served.Content.ReadAsByteArrayAsync());

        using var missing = await client.GetAsync($"/assets/{hidden.ContentHash}/thumbnail.webp");
        Assert.AreEqual(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [TestMethod]
    public async Task AssetPage_SharesTheArchiveIconWhileAnAssetHasNoThumbnail()
    {
        using var factory = new ArchiveAppFactory();
        using var client = factory.CreateClient();
        var car = NewAsset("hot rod", AssetType.Car, Hash('c'));
        await SeedAsync(factory, car);

        var page = await PageAsync(client, $"/asset/{car.Id}");
        StringAssert.Contains(page, $"{client.BaseAddress}branding/share-icon.png");
        StringAssert.Contains(page, "Car by artist on the NFM World Archive.");
        using var icon = await client.GetAsync("/branding/share-icon.png");
        icon.EnsureSuccessStatusCode();
        Assert.AreEqual("image/png", icon.Content.Headers.ContentType?.MediaType);
    }

    [TestMethod]
    public async Task AssetPage_EmbedsThePreviewForAStage()
    {
        using var factory = new ArchiveAppFactory();
        factory.GamePreviewUrl = GameHost;
        await factory.EnableCommentsAsync();
        using var client = factory.CreateClient();
        var ids = await SeedAsync(factory, NewAsset("course", AssetType.Stage, Hash('a')));

        var html = await PageAsync(client, $"/asset/{ids["course"]}");

        StringAssert.Contains(
            html,
            $"""<iframe id="preview-frame" src="{GameHost}/index.html?hash={Hash('a')}&amp;preview=stage&amp;archive="""
        );

        // Beside the swap target, not inside it: the frame outlives every navigation, so it cannot
        // be part of the content that gets replaced.
        StringAssert.Contains(html, """<div class="page-columns preview-on" id="page-columns">""");
        StringAssert.Matches(
            html,
            new Regex(
                """</aside>\s*</div>\s*<div class="page-supplement" id="page-supplement">\s*<section id="comments" """
            )
        );
    }

    [TestMethod]
    public async Task AssetPage_FramesTheGameOrigin()
    {
        using var factory = new ArchiveAppFactory();
        factory.GamePreviewUrl = GameHost;
        using var client = factory.CreateClient();
        var ids = await SeedAsync(factory, NewAsset("course", AssetType.Stage, Hash('a')));

        var response = await client.GetAsync($"/asset/{ids["course"]}");
        response.EnsureSuccessStatusCode();

        // Without this the browser refuses the frame and the page shows an empty box.
        var csp = response.Headers.GetValues("Content-Security-Policy").Single();
        StringAssert.Contains(csp, $"frame-src https://challenges.cloudflare.com {GameHost}");
        StringAssert.Contains(csp, "frame-ancestors 'none'");
    }

    [TestMethod]
    public async Task AssetPage_LinksTheModelViewForAModelKind()
    {
        using var factory = new ArchiveAppFactory();
        factory.GamePreviewUrl = GameHost;
        using var client = factory.CreateClient();
        var ids = await SeedAsync(factory, NewAsset("hot rod", AssetType.Car, Hash('b')));

        var html = await PageAsync(client, $"/asset/{ids["hot rod"]}");

        StringAssert.Contains(html, $"hash={Hash('b')}&amp;preview=model&amp;archive=");
    }

    [TestMethod]
    public async Task AssetPage_OmitsThePreviewWhenNoHostIsConfigured()
    {
        using var factory = new ArchiveAppFactory();
        using var client = factory.CreateClient();
        var ids = await SeedAsync(factory, NewAsset("course", AssetType.Stage, Hash('c')));

        var html = await PageAsync(client, $"/asset/{ids["course"]}");

        Assert.IsFalse(html.Contains("<iframe"), html);
    }

    [TestMethod]
    public async Task AssetPage_OmitsThePreviewForAKindWithNo3DView()
    {
        using var factory = new ArchiveAppFactory();
        factory.GamePreviewUrl = GameHost;
        using var client = factory.CreateClient();
        var ids = await SeedAsync(
            factory,
            NewAsset("road", AssetType.Texture, Hash('d')),
            NewAsset("run", AssetType.Replay, Hash('e'))
        );

        foreach (var name in new[] { "road", "run" })
        {
            var html = await PageAsync(client, $"/asset/{ids[name]}");
            Assert.IsFalse(html.Contains("<iframe"), html);
        }
    }

    [TestMethod]
    public async Task Browse_RendersStaticCardsAndLinksOnlyPreviewableAssets()
    {
        using var factory = new ArchiveAppFactory();
        factory.GamePreviewUrl = GameHost;
        using var client = factory.CreateClient();
        var stage = NewAsset("course", AssetType.Stage, Hash('f'));
        var ids = await SeedAsync(
            factory,
            stage,
            NewAsset("road", AssetType.Texture, Hash('9'))
        );
        var storage = factory.Services.GetRequiredService<FileStorage>();
        var source = Path.Combine(storage.Root, stage.StoragePath);
        Directory.CreateDirectory(Path.GetDirectoryName(source)!);
        byte[] image = Convert.FromBase64String("UklGRiIAAABXRUJQVlA4IBYAAAAwAQCdASoBAAEADsD+JaQAA3AAAAAA");
        await File.WriteAllBytesAsync(source, [1]);
        await File.WriteAllBytesAsync(source + ".thumb-1.webp", image);
        await File.WriteAllBytesAsync(source + ".thumb-2.webp", image);

        var html = await PageAsync(client, "/browse");
        StringAssert.Contains(html, "class=\"browse-cards\"");
        var url = $"/browse/thumbnails/{ids["course"]}/{stage.ContentHash}/2.webp";
        StringAssert.Contains(html, $"<img src=\"{url}\"");
        StringAssert.Contains(html, "class=\"browse-stage-title\">course");
        Assert.IsFalse(html.Contains($"/browse/thumbnails/{ids["road"]}/", StringComparison.Ordinal));
        Assert.IsFalse(html.Contains("thumbnail=1", StringComparison.Ordinal));
        Assert.IsFalse(html.Contains("<iframe", StringComparison.Ordinal));

        StringAssert.Contains(html, "title=\"Preview in 3D\"");
        StringAssert.Contains(html, $"{GameHost}/index.html?hash={Hash('f')}");
        Assert.AreEqual(
            1,
            html.Split("title=\"Preview in 3D\"").Length - 1,
            "only the stage card carries a preview link"
        );

        using var response = await client.GetAsync(url);
        response.EnsureSuccessStatusCode();
        Assert.AreEqual("image/webp", response.Content.Headers.ContentType?.MediaType);
        CollectionAssert.AreEqual(image, await response.Content.ReadAsByteArrayAsync());
        using var conditional = new HttpRequestMessage(HttpMethod.Get, url);
        conditional.Headers.IfNoneMatch.Add(response.Headers.ETag!);
        using var cached = await client.SendAsync(conditional);
        Assert.AreEqual(HttpStatusCode.NotModified, cached.StatusCode);

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ArchiveDbContext>();
        var listed = await db.Assets.FindAsync(stage.Id);
        listed!.IsPublic = false;
        await db.SaveChangesAsync();
        using var hidden = await client.GetAsync(url);
        Assert.AreEqual(HttpStatusCode.NotFound, hidden.StatusCode);
        storage.Delete(stage.StoragePath);
        Assert.IsFalse(File.Exists(source + ".thumb-1.webp"));
        Assert.IsFalse(File.Exists(source + ".thumb-2.webp"));
    }

    [TestMethod]
    public async Task ThumbnailQueue_WakesForNewListingAndApproval()
    {
        using var factory = new ArchiveAppFactory();
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ArchiveDbContext>();
        var queue = scope.ServiceProvider.GetRequiredService<ThumbnailQueue>();
        var stage = NewAsset("stage", AssetType.Stage, Hash('a'));
        stage.ReviewStatus = AssetReviewStatus.Pending;
        var car = NewAsset("car", AssetType.Car, Hash('b'));
        db.Assets.AddRange(stage, car, NewAsset("texture", AssetType.Texture, Hash('c')));

        var wake = queue.WaitAsync(TimeSpan.FromMinutes(1), CancellationToken.None);
        await db.SaveChangesAsync();
        await wake.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.IsTrue(queue.TryRead(out var id));
        Assert.AreEqual(car.Id, id);
        Assert.IsFalse(queue.TryRead(out _));

        car.DownloadCount++;
        await db.SaveChangesAsync();
        Assert.IsFalse(queue.TryRead(out _));

        var approvalWake = queue.WaitAsync(TimeSpan.FromMinutes(1), CancellationToken.None);
        stage.ReviewStatus = AssetReviewStatus.Verified;
        await db.SaveChangesAsync();
        await approvalWake.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.IsTrue(queue.TryRead(out id));
        Assert.AreEqual(stage.Id, id);
    }

    [TestMethod]
    public async Task BrowseThumbnailSource_RespectsVisibilityWithoutCountingDownloads()
    {
        using var factory = new ArchiveAppFactory();
        using var client = factory.CreateClient();
        using var scope = factory.Services.CreateScope();
        var storage = scope.ServiceProvider.GetRequiredService<FileStorage>();
        byte[] bytes = [1, 2, 3];
        var stored = await storage.PutAsync(bytes, CancellationToken.None);
        var asset = NewAsset("course", AssetType.Stage, stored.Hash);
        await SeedAsync(factory, asset);

        var url = $"/assets/{asset.ContentHash}/thumbnail-source";
        using var response = await client.GetAsync(url);
        response.EnsureSuccessStatusCode();
        CollectionAssert.AreEqual(bytes, await response.Content.ReadAsByteArrayAsync());

        var db = scope.ServiceProvider.GetRequiredService<ArchiveDbContext>();
        var listed = await db.Assets.FindAsync(asset.Id);
        Assert.AreEqual(0, listed!.DownloadCount);
        listed.IsPublic = false;
        await db.SaveChangesAsync();
        using var hidden = await client.GetAsync(url);
        Assert.AreEqual(HttpStatusCode.NotFound, hidden.StatusCode);
    }

    [TestMethod]
    public void Url_NamesThisArchiveOnTheGameOrigin()
    {
        var options = new ArchiveOptions
        {
            GamePreviewUrl = GameHost + "/",
            PublicBaseUrl = "https://assets.example"
        };

        Assert.AreEqual(
            $"{GameHost}/index.html?hash={Hash('a')}&preview=stage&archive=https%3A%2F%2Fassets.example",
            AssetPreview.Url(options, AssetType.Stage, Hash('a'))
        );
        Assert.IsNull(AssetPreview.Url(options, AssetType.Texture, Hash('a')));
        Assert.IsNull(AssetPreview.Url(new ArchiveOptions(), AssetType.Stage, Hash('a')));
    }

    [TestMethod]
    public void FrameOrigin_IsTheConfiguredHostsSchemeAndAuthority()
    {
        Assert.AreEqual(
            "https://play.example",
            AssetPreview.FrameOrigin(new ArchiveOptions { GamePreviewUrl = "https://play.example/build/" })
        );
        Assert.AreEqual(
            "http://127.0.0.1:8080",
            AssetPreview.FrameOrigin(new ArchiveOptions { GamePreviewUrl = "http://127.0.0.1:8080" })
        );
        // A bare host would otherwise parse as a relative path and frame nothing useful.
        Assert.AreEqual(
            "https://play.example",
            AssetPreview.FrameOrigin(new ArchiveOptions { GamePreviewUrl = "play.example" })
        );
        Assert.IsNull(AssetPreview.FrameOrigin(new ArchiveOptions()));
    }

    [TestMethod]
    public void TimeTrialRequest_UrlNamesTheReplayOnTheGameOrigin()
    {
        var options = new ArchiveOptions
        {
            GamePreviewUrl = GameHost + "/",
            PublicBaseUrl = "https://assets.example"
        };

        var request = AssetPreview.TimeTrialRequest(options, 42);

        Assert.IsNotNull(request);
        Assert.AreEqual(
            $"{GameHost}/index.html?preview=timetrial&replay=42&archive=https%3A%2F%2Fassets.example",
            request.Url
        );
        Assert.AreEqual("", request.Hash);
        Assert.AreEqual("42", request.Replay);
        Assert.IsNull(AssetPreview.TimeTrialRequest(options, 0));
        Assert.IsNull(AssetPreview.TimeTrialRequest(new ArchiveOptions(), 42));
    }

    [TestMethod]
    public async Task LeaderboardPage_WatchLinkFramesTheReplayPreview()
    {
        using var factory = new ArchiveAppFactory();
        factory.GamePreviewUrl = GameHost;
        using var client = factory.CreateClient();

        int replayId;

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ArchiveDbContext>();
            db.TimeTrials.Add(new TimeTrial
            {
                User = new User { Username = "driver", UsernameNormalized = "driver" },
                StageHash = Hash('1'), CarHash = Hash('2'), StageKey = Hash('a'), CarKey = Hash('b'),
                StageName = "nfmm/road", CarName = "nfmm/radicalone",
                StoragePath = "test/watch", TotalTicks = 2000, ReplayVersion = SavedTimeTrial.CURRENT_VERSION
            });
            await db.SaveChangesAsync();
            replayId = db.TimeTrials.Single().Id;
        }

        var board = await client.GetStringAsync($"/leaderboards?stageKey={Hash('a')}&carKey={Hash('b')}");
        StringAssert.Contains(board, ">Watch</a>");
        StringAssert.Contains(board, $"&amp;replay={replayId}");

        var framed = await client.GetStringAsync($"/leaderboards?stageKey={Hash('a')}&carKey={Hash('b')}&replay={replayId}");
        StringAssert.Contains(framed, $"preview=timetrial&amp;replay={replayId}&amp;archive=");
    }
}
