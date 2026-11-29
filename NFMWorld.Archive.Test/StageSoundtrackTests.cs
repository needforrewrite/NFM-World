using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using Microsoft.Extensions.DependencyInjection;
using NFMWorld.Archive.Data;
using NFMWorld.Archive.Validation;
using NFMWorldLibrary;
using NFMWorldLibrary.Content;

namespace NFMWorld.Archive.Test;

[TestClass]
public class StageSoundtrackTests
{
    [TestMethod]
    public async Task RemasteredOnlyStageHasNoArchivePreview()
    {
        using var factory = new ArchiveAppFactory();
        using var client = factory.CreateClient();
        const string remaster = "local/remaster.mp3";
        var stage = new StageLoader { remasteredMusicPath = remaster };
        var asset = await StoreAsync(factory, stage, new Dictionary<string, StageMusic>
        {
            [remaster] = new(remaster, [1, 2, 3])
        });

        var page = await client.GetStringAsync($"/asset/{asset.Id}");
        Assert.IsFalse(page.Contains("Soundtrack preview"));
        var url = $"/assets/{asset.ContentHash}/soundtrack";
        Assert.AreEqual(HttpStatusCode.NotFound, (await client.GetAsync(url)).StatusCode);
    }

    [TestMethod]
    [DataRow("custom/breakthsesedited.mp3", true)]
    [DataRow("user/dragnet.ogg", true)]
    [DataRow("custom/a_king_is_born.mod", true)]
    [DataRow("custom/dze_-_zombie_nation.xm", true)]
    [DataRow("nfm1/stage1.zipo", false)]
    public async Task OriginalSoundtrackRendersAndSupportsRanges(string path, bool embedded)
    {
        await RequireFfmpegAsync();
        using var factory = new ArchiveAppFactory();
        using var client = factory.CreateClient();
        const string remaster = "local/remaster.mp3";
        var stage = new StageLoader { musicPath = path };
        Dictionary<string, StageMusic>? music = null;

        if (embedded)
        {
            stage.remasteredMusicPath = remaster;
            music = new()
            {
                [path] = new(path, await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "data/music", path))),
                [remaster] = new(remaster, [1, 2, 3])
            };
        }

        var asset = await StoreAsync(factory, stage, music);
        var url = $"/assets/{asset.ContentHash}/soundtrack";

        var page = await client.GetStringAsync($"/asset/{asset.Id}");
        StringAssert.Contains(page, "<audio controls preload=\"none\"");
        StringAssert.Contains(page, url);
        Assert.IsFalse(page.Contains(remaster));

        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Range = new RangeHeaderValue(0, 127);
        using var response = await client.SendAsync(request);
        Assert.AreEqual(HttpStatusCode.PartialContent, response.StatusCode);
        Assert.AreEqual("audio/mpeg", response.Content.Headers.ContentType?.MediaType);
        Assert.IsTrue(response.Headers.CacheControl?.NoStore);
        CollectionAssert.AreEqual("ID3"u8.ToArray(), (await response.Content.ReadAsByteArrayAsync())[..3]);

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ArchiveDbContext>();
        var row = await db.Assets.FindAsync(asset.Id);
        Assert.AreEqual(0, row!.DownloadCount);
        row.IsTakedown = true;
        await db.SaveChangesAsync();
        Assert.AreEqual(HttpStatusCode.NotFound, (await client.GetAsync(url)).StatusCode);
    }

    [TestMethod]
    public async Task ArchiveValidatorRejectsRemastersAndAcceptsTheOriginalOnly()
    {
        if (ArchiveAppFactory.ValidatorPath is null)
            Assert.Inconclusive("The Archive validator executable is unavailable.");
        using var factory = new ArchiveAppFactory();
        var stage = new StageLoader { musicPath = "original.mod", remasteredMusicPath = "remaster.ogg" };
        var tracks = new Dictionary<string, StageMusic>
        {
            ["original.mod"] = new("original.mod", [1, 2, 3]),
            ["remaster.ogg"] = new("remaster.ogg", [4, 5, 6])
        };
        var both = await StoreAsync(factory, stage, tracks);
        var publishable = stage.WithoutRemasteredMusic();
        Assert.AreEqual("remaster.ogg", stage.remasteredMusicPath);
        tracks.Remove("remaster.ogg");
        var original = await StoreAsync(factory, publishable, tracks);

        var storage = factory.Services.GetRequiredService<FileStorage>();
        var validator = factory.Services.GetRequiredService<ValidatorRunner>();
        var rejected = await validator.RunAsync("radpack", [Path.Combine(storage.Root, both.StoragePath), "Stage"], default);
        Assert.IsFalse(rejected.Ok);
        StringAssert.Contains(rejected.Error, "Only the original soundtrack");
        var accepted = await validator.RunAsync("radpack", [Path.Combine(storage.Root, original.StoragePath), "Stage"], default);
        Assert.IsTrue(accepted.Ok, accepted.Error);
    }

    private static async Task<Asset> StoreAsync(
        ArchiveAppFactory factory,
        StageLoader stage,
        IReadOnlyDictionary<string, StageMusic>? music
    )
    {
        var bytes = music is null ? StockCatalog.PackageStage("course", stage) : StockCatalog.PackageStage(
            "course",
            stage,
            music
        );
        var storage = factory.Services.GetRequiredService<FileStorage>();
        var stored = await storage.PutAsync(bytes, default);
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ArchiveDbContext>();
        var asset = new Asset
        {
            Name = "course",
            ContentHash = stored.Hash,
            StoragePath = stored.RelativePath,
            SizeBytes = stored.Size,
            Type = AssetType.Stage,
            IsPublic = true,
            IsValidated = true,
            ReviewStatus = AssetReviewStatus.Legacy
        };
        db.Assets.Add(asset);
        await db.SaveChangesAsync();

        return asset;
    }

    private static async Task RequireFfmpegAsync()
    {
        try
        {
            using var ffmpeg = Process.Start(new ProcessStartInfo("ffmpeg", "-hide_banner -demuxers")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true
            });
            if (ffmpeg is null || !(await ffmpeg.StandardOutput.ReadToEndAsync()).Contains("libopenmpt"))
                Assert.Inconclusive("FFmpeg with libopenmpt is required to exercise soundtrack decoding.");
        }
        catch (System.ComponentModel.Win32Exception)
        {
            Assert.Inconclusive("FFmpeg is unavailable.");
        }
    }
}
