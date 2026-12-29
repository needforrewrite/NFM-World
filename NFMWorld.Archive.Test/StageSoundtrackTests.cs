using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Net;
using System.Net.Http.Headers;
using System.Text.RegularExpressions;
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
    [DataRow(true)]
    [DataRow(false)]
    public async Task StagePropertiesFollowTheSoundtrackAndPrecedeVotingWithOrWithoutTheViewer(bool hasViewer)
    {
        using var factory = new ArchiveAppFactory();
        factory.GamePreviewUrl = hasViewer ? "https://game.example" : "";
        using var client = factory.CreateClient();
        const string track = "test/tone.wav";
        var asset = await StoreAsync(
            factory,
            StageLoader.FromLines(
                "course",
                [
                    "soundtrack(test,tone.wav)", "nlaps(5)", "lava(0.75)", "dam(1.5)", "powerloss(2)",
                    "aerial()", "recoil(0.5)", "rage(1.25)", "grip(0.8)", "noarrow()",
                    "gravity(0.6)", "maxhit(2)", "stats()"
                ]
            ),
            new Dictionary<string, StageMusic> { [track] = new(track, [1, 2, 3]) }
        );

        var page = await client.GetStringAsync($"/asset/{asset.Id}");
        const string player = "<div class=\"asset-soundtrack\">";
        const string properties = "<dl class=\"asset-stage-properties\"";
        var playerStart = page.IndexOf(player, StringComparison.Ordinal);
        var propertiesStart = page.IndexOf(properties, StringComparison.Ordinal);
        var ratingStart = page.IndexOf("id=\"ratings\"", StringComparison.Ordinal);
        var viewerStart = page.IndexOf("id=\"preview-host\"", StringComparison.Ordinal);
        Assert.IsTrue(playerStart >= 0);
        Assert.AreEqual(playerStart, page.LastIndexOf(player, StringComparison.Ordinal));
        Assert.IsTrue(propertiesStart > playerStart);
        Assert.AreEqual(propertiesStart, page.LastIndexOf(properties, StringComparison.Ordinal));
        Assert.IsTrue(ratingStart > propertiesStart);
        Assert.AreEqual(ratingStart, page.LastIndexOf("id=\"ratings\"", StringComparison.Ordinal));
        StringAssert.Contains(page, "<audio controls preload=\"none\" aria-label=\"Soundtrack preview\"");
        Assert.IsFalse(page.Contains(">Soundtrack preview<", StringComparison.Ordinal));

        (string Label, string Value)[] expected =
        [
            ("Laps", "5"), ("Aerial", "true"), ("Arrow", "false"), ("Lava", "0.75%"),
            ("Damage", "1.5×"), ("Powerloss", "2×"), ("Recoil", "0.5×"), ("Rage", "1.25×"),
            ("Grip", "0.8×"), ("Gravity", "0.6×"), ("Maxhit", "600"), ("Stats", "true")
        ];
        var decoded = WebUtility.HtmlDecode(page);
        foreach (var (label, value) in expected)
            Assert.IsTrue(
                Regex.IsMatch(decoded, $"<dt>{label}</dt>\\s*<dd>{Regex.Escape(value)}</dd>"),
                $"Missing {label} {value}"
            );

        if (hasViewer)
        {
            var frameEnd = page.IndexOf("</iframe>", viewerStart, StringComparison.Ordinal);
            var viewerEnd = page.IndexOf("</aside>", viewerStart, StringComparison.Ordinal);
            Assert.IsTrue(frameEnd > viewerStart && playerStart > frameEnd && ratingStart < viewerEnd);
        }
        else
        {
            var mainStart = page.IndexOf("id=\"main-content\"", StringComparison.Ordinal);
            Assert.IsTrue(playerStart > mainStart && ratingStart < viewerStart);
        }
    }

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
        Assert.IsFalse(page.Contains("class=\"asset-soundtrack\"", StringComparison.Ordinal));
        StringAssert.Contains(page, "class=\"asset-stage-properties\"");
        Assert.IsTrue(Regex.IsMatch(page, "<dt>Laps</dt>\\s*<dd>3</dd>"));
        Assert.IsFalse(page.Contains("<dt>Aerial</dt>", StringComparison.Ordinal));
        Assert.IsFalse(page.Contains("<dt>Arrow</dt>", StringComparison.Ordinal));
        Assert.IsFalse(page.Contains("<dt>Lava</dt>", StringComparison.Ordinal));
        Assert.IsFalse(page.Contains("<dt>Grip</dt>", StringComparison.Ordinal));
        var url = $"/assets/{asset.ContentHash}/soundtrack";
        Assert.AreEqual(HttpStatusCode.NotFound, (await client.GetAsync(url)).StatusCode);
    }

    [TestMethod]
    [DataRow("interface/dancefevr.mp3", true)]
    [DataRow("mp/ROZ_Shuffle.mod", true)]
    [DataRow("mp/quake.mod", true)]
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
    [DataRow(1.5, 1.0, 660, 2.67)]
    [DataRow(1.0, 1.6, 440, 2.50)]
    [DataRow(0.75, 0.4, 330, 13.33)]
    public async Task PreviewAppliesFrequencyAndTempo(double frequency, double tempo, int expectedHertz, double expectedSeconds)
    {
        await RequireFfmpegAsync();
        using var factory = new ArchiveAppFactory();
        using var client = factory.CreateClient();
        const string track = "test/tone.wav";
        var stage = StageLoader.FromLines(
            "tone",
            [
                "soundtrack(test,tone.wav)",
                FormattableString.Invariant($"soundtrackfreqmul({frequency})"),
                FormattableString.Invariant($"soundtracktempomul({tempo})")
            ]
        );
        var asset = await StoreAsync(factory, stage, new Dictionary<string, StageMusic> { [track] = new(track, Tone()) });
        var preview = await client.GetByteArrayAsync($"/assets/{asset.ContentHash}/soundtrack");
        var pcm = await DecodePreviewAsync(preview);
        var samples = MemoryMarshal.Cast<byte, short>(pcm);
        const int sampleRate = 44100;
        Assert.AreEqual(expectedSeconds, (double)samples.Length / sampleRate, 0.15);
        int upwardCrossings = 0;
        for (int i = sampleRate / 2; i < sampleRate * 3 / 2; i++)
            if (samples[i - 1] < 0 && samples[i] >= 0)
                upwardCrossings++;
        Assert.AreEqual((double)expectedHertz, upwardCrossings, 8);
    }

    private static byte[] Tone()
    {
        const int sampleRate = 22050;
        const int sampleCount = 4 * sampleRate;
        using var wav = new MemoryStream();
        using var writer = new BinaryWriter(wav);
        writer.Write("RIFF"u8);
        writer.Write(36 + sampleCount * sizeof(short));
        writer.Write("WAVEfmt "u8);
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)1);
        writer.Write(sampleRate);
        writer.Write(sampleRate * sizeof(short));
        writer.Write((short)sizeof(short));
        writer.Write((short)16);
        writer.Write("data"u8);
        writer.Write(sampleCount * sizeof(short));
        for (int i = 0; i < sampleCount; i++)
            writer.Write((short)(12000 * Math.Sin(2 * Math.PI * 440 * i / sampleRate)));

        return wav.ToArray();
    }

    private static async Task<byte[]> DecodePreviewAsync(byte[] preview)
    {
        using var ffmpeg = Process.Start(new ProcessStartInfo(
            "ffmpeg",
            "-v error -f mp3 -i pipe:0 -ac 1 -ar 44100 -f s16le pipe:1"
        )
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true
        })!;
        using var output = new MemoryStream();
        var reading = ffmpeg.StandardOutput.BaseStream.CopyToAsync(output);
        await ffmpeg.StandardInput.BaseStream.WriteAsync(preview);
        ffmpeg.StandardInput.Close();
        await reading;
        await ffmpeg.WaitForExitAsync();
        Assert.AreEqual(0, ffmpeg.ExitCode);

        return output.ToArray();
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
