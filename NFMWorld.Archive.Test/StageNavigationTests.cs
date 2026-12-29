using System.Net;
using Microsoft.Extensions.DependencyInjection;
using NFMWorld.Archive.Data;
using NFMWorldLibrary;
using NFMWorldLibrary.Navigation;

namespace NFMWorld.Archive.Test;

[TestClass]
public class StageNavigationTests
{
    [TestMethod]
    public async Task PublishedStage_IsBakedWithoutARestart_AlsoAfterReplacement()
    {
        if (ArchiveAppFactory.ValidatorPath is null)
            Assert.Inconclusive("The validator is not built.");
        using var app = new ArchiveAppFactory { BakeNavigation = true };
        using var http = app.CreateClient();
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ArchiveDbContext>();
        var storage = scope.ServiceProvider.GetRequiredService<FileStorage>();
        var asset = await GameplayKeyFixtures.AddUploadAsync(
            scope.ServiceProvider,
            AssetType.Stage,
            "New",
            GameplayKeyFixtures.StageBytes(new StageLoader { nlaps = 3 })
        );
        await WaitForFileAsync(http, asset.ContentHash);

        var replacement = await storage.PutAsync(
            GameplayKeyFixtures.StageBytes(new StageLoader { nlaps = 4 }),
            CancellationToken.None
        );
        (asset.ContentHash, asset.StoragePath) = (replacement.Hash, replacement.RelativePath);
        await db.SaveChangesAsync();
        await WaitForFileAsync(http, replacement.Hash);

        var unlisted = await storage.PutAsync(
            GameplayKeyFixtures.StageBytes(new StageLoader { nlaps = 5 }),
            CancellationToken.None
        );
        (asset.ContentHash, asset.StoragePath, asset.IsPublic) = (unlisted.Hash, unlisted.RelativePath, false);
        await db.SaveChangesAsync();
        await WaitForFileAsync(http, unlisted.Hash);
    }

    internal static async Task WaitForFileAsync(HttpClient http, string hash)
    {
        for (var i = 0; i < 600; i++)
        {
            using var response = await http.GetAsync($"/assets/{hash}/navigation/{StockNavigation.Fingerprint}");

            if (response.IsSuccessStatusCode)
            {
                Assert.IsTrue(StockNavigation.IsUsable(await response.Content.ReadAsByteArrayAsync(), hash));

                return;
            }

            await Task.Delay(100);
        }

        Assert.Fail("The stage was not baked.");
    }

    [TestMethod]
    public async Task StartupPass_BakesPublishedStagesOnceAndServesThemByFingerprint()
    {
        if (ArchiveAppFactory.ValidatorPath is null)
            Assert.Inconclusive("The validator is not built.");
        using var app = new ArchiveAppFactory();
        // Background baking is off in this app, so only the pass below bakes.
        using var http = app.CreateClient();
        using var scope = app.Services.CreateScope();
        var stage = GameplayKeyFixtures.StageBytes(new StageLoader { nlaps = 3 });
        var good = await GameplayKeyFixtures.AddUploadAsync(scope.ServiceProvider, AssetType.Stage, "Good", stage);
        var broken = await GameplayKeyFixtures.AddUploadAsync(scope.ServiceProvider, AssetType.Stage, "Broken", [1, 2, 3]);
        var url = $"/assets/{good.ContentHash}/navigation/{StockNavigation.Fingerprint}";

        using (var early = await http.GetAsync(url))
        {
            Assert.AreEqual(HttpStatusCode.NotFound, early.StatusCode);
            Assert.IsTrue(early.Headers.CacheControl!.NoStore, "a stage that is not baked yet must not be cached as missing");
        }

        var options = app.Services.GetRequiredService<ArchiveOptions>();
        options.NavigationWorkers = 2;
        using var baker = ActivatorUtilities.CreateInstance<StageNavigationBaker>(app.Services);
        Assert.AreEqual(1, await baker.RunAsync(CancellationToken.None));
        var file = await http.GetByteArrayAsync(url);
        Assert.IsTrue(StockNavigation.IsUsable(file, good.ContentHash));
        CollectionAssert.AreEqual(
            stage,
            await http.GetByteArrayAsync($"/assets/{good.ContentHash}"),
            "the stage itself is untouched"
        );

        using var otherBuild = await http.GetAsync($"/assets/{good.ContentHash}/navigation/{new string('0', 64)}");
        Assert.AreEqual(HttpStatusCode.NotFound, otherBuild.StatusCode);
        using var unbakeable = await http.GetAsync($"/assets/{broken.ContentHash}/navigation/{StockNavigation.Fingerprint}");
        Assert.AreEqual(HttpStatusCode.NotFound, unbakeable.StatusCode);

        var folder = Path.Combine(app.Services.GetRequiredService<FileStorage>().Root, "navigation");
        var written = Directory.GetFiles(folder).ToDictionary(path => path, File.GetLastWriteTimeUtc);
        Assert.AreEqual(2, written.Count, "the refused stage is remembered");
        Assert.AreEqual(0, await baker.RunAsync(CancellationToken.None));
        foreach (var (path, time) in written)
            Assert.AreEqual(time, File.GetLastWriteTimeUtc(path), "a current file must not be baked again");

        var db = scope.ServiceProvider.GetRequiredService<ArchiveDbContext>();
        db.Assets.Remove(broken);
        good.IsPublic = false;
        await db.SaveChangesAsync();
        await baker.RunAsync(CancellationToken.None);
        Assert.AreEqual(1, Directory.GetFiles(folder).Length, "files of deleted stages are removed");
        using var unlisted = await http.GetAsync(url);
        Assert.AreEqual(HttpStatusCode.OK, unlisted.StatusCode);
        good.IsTakedown = true;
        await db.SaveChangesAsync();
        using var takenDown = await http.GetAsync(url);
        Assert.AreEqual(HttpStatusCode.NotFound, takenDown.StatusCode);
    }
}
