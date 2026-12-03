using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using NFMWorld.Archive.Data;
using NFMWorldLibrary;
using NFMWorldLibrary.Content;
using NFMWorldLibrary.Files;
using NFMWorldLibrary.Rad;
using NFMWorldLibrary.Radpack;

namespace NFMWorld.Archive.Test;

/// <summary>
/// The validator is a separate executable that is not built for the test run, so these cover the
/// archive's own behaviour around it: refusing to rank without a validator rather than trusting
/// the client, and the leaderboard's shape.
/// </summary>
[TestClass]
public class TimeTrialEndpointTests
{
    private static async Task<HttpClient> SignedInClient(ArchiveAppFactory factory)
    {
        var client = factory.CreateClient();
        var register = await client.PostAsJsonAsync("/auth/register", ArchiveAppFactory.Registration("racer"));
        var token = (await register.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("token").GetString();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        return client;
    }

    private static MultipartFormDataContent Upload(byte[] replay, string stageHash, string carHash)
    {
        var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(replay);
        file.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        form.Add(file, "file", "replay.timetrial");
        form.Add(new StringContent(stageHash), "stageHash");
        form.Add(new StringContent(carHash), "carHash");
        form.Add(new StringContent("nfmm/road"), "stageName");
        form.Add(new StringContent("nfmm/radicalone"), "carName");

        return form;
    }

    [TestMethod]
    public async Task Upload_RequiresSignIn()
    {
        using var factory = new ArchiveAppFactory();
        using var client = factory.CreateClient();

        var response = await client.PostAsync("/tt/upload", Upload([1, 2, 3], "s", "c"));
        Assert.AreEqual(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [TestMethod]
    public async Task Upload_WithoutAValidator_RefusesRatherThanTrustingTheClient()
    {
        using var factory = new ArchiveAppFactory();
        using var client = await SignedInClient(factory);

        var response = await client.PostAsync("/tt/upload", Upload(new byte[64], Hash('a'), Hash('b')));
        Assert.AreEqual(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [TestMethod]
    public async Task Upload_RefusesContentWithoutAnUploadOrMatchingShippedFiles()
    {
        using var factory = new ArchiveAppFactory();
        using var client = await SignedInClient(factory);

        // Neither an uploaded package nor shipped content matches these hashes.
        var response = await client.PostAsync("/tt/upload", Upload(new byte[64], Hash('a'), Hash('b')));

        Assert.AreEqual(HttpStatusCode.BadRequest, response.StatusCode);
    }

    private static string Hash(char c) => new(c, 64);

    [TestMethod]
    public async Task Leaderboard_IsEmptyForAnUnknownStage()
    {
        using var factory = new ArchiveAppFactory();
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/tt/leaderboard?stageHash=nothing&carHash=nothing");
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);

        var entries = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.AreEqual(0, entries.GetArrayLength());
    }

    private static async Task SeedCurrentAndOutdated(ArchiveAppFactory factory)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ArchiveDbContext>();

        foreach (var (name, ticks, version) in new[]
                 {
                     ("current", 2000, NFMWorldLibrary.Files.SavedTimeTrial.CURRENT_VERSION),
                     ("outdated", 1000, NFMWorldLibrary.Files.SavedTimeTrial.CURRENT_VERSION - 1)
                 })
        {
            db.TimeTrials.Add(new TimeTrial
            {
                User = new User { Username = name, UsernameNormalized = name },
                StageHash = Hash('a'), CarHash = Hash('b'), StageName = "nfmm/road", CarName = "nfmm/radicalone",
                StoragePath = $"test/{name}", TotalTicks = ticks, ReplayVersion = version
            });
        }

        await db.SaveChangesAsync();
    }

    [TestMethod]
    public async Task Leaderboard_RanksOnlyTheCurrentReplayVersion()
    {
        using var factory = new ArchiveAppFactory();
        using var client = factory.CreateClient();
        await SeedCurrentAndOutdated(factory);

        // The outdated time is faster, and must still not rank.
        var entries = await client.GetFromJsonAsync<JsonElement>($"/tt/leaderboard?stageHash={Hash('a')}&carHash={Hash('b')}");
        Assert.AreEqual(1, entries.GetArrayLength());
        Assert.AreEqual("current", entries[0].GetProperty("username").GetString());

        // Both stay watchable.
        var replays = await client.GetFromJsonAsync<JsonElement>("/tt/replays");
        Assert.AreEqual(2, replays.GetProperty("items").GetArrayLength());
    }

    [TestMethod]
    public async Task Leaderboard_CarriesReplayIdsAndHonoursTheLimit()
    {
        using var factory = new ArchiveAppFactory();
        using var client = factory.CreateClient();
        await SeedCurrentAndOutdated(factory);

        var entries = await client.GetFromJsonAsync<JsonElement>(
            $"/tt/leaderboard?stageHash={Hash('a')}&carHash={Hash('b')}&limit=1"
        );

        Assert.AreEqual(1, entries.GetArrayLength());
        var entry = entries[0];
        Assert.IsGreaterThan(0, entry.GetProperty("id").GetInt32(), "the client needs an id to download a ghost");
        Assert.AreEqual("current", entry.GetProperty("username").GetString());
        Assert.AreEqual(
            NFMWorldLibrary.Files.SavedTimeTrial.CURRENT_VERSION,
            entry.GetProperty("replayVersion").GetInt32()
        );
    }

    [TestMethod]
    public async Task LeaderboardPage_ListsOutdatedReplaysSeparately()
    {
        using var factory = new ArchiveAppFactory();
        using var client = factory.CreateClient();
        await SeedCurrentAndOutdated(factory);

        var html = await client.GetStringAsync($"/leaderboards?stageHash={Hash('a')}&carHash={Hash('b')}");
        var outdated = html.IndexOf("Replays from earlier physics versions", StringComparison.Ordinal);
        Assert.IsGreaterThan(-1, outdated);
        Assert.IsLessThan(outdated, html.IndexOf(">current<", StringComparison.Ordinal));
        Assert.IsGreaterThan(outdated, html.IndexOf(">outdated<", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task LeaderboardPage_FindsFullNamesForShippedRetiredAndPublishedStages()
    {
        if (ArchiveAppFactory.ValidatorPath is null)
            Assert.Inconclusive("The validator is required to recover a retired stage title from a recording.");

        using var factory = new ArchiveAppFactory();
        using var client = factory.CreateClient();
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ArchiveDbContext>();
        var storage = scope.ServiceProvider.GetRequiredService<FileStorage>();
        var user = new User { Username = "racer", UsernameNormalized = "racer" };
        var retired = new SavedTimeTrial(
            "nfmm/radicalone",
            "relit/16_lost4d",
            new StageLoader { Name = "Lost in 4D Again" },
            new Rad3d([], castsShadow: false, fileName: "nfmm/radicalone")
        ) { Version = SavedTimeTrial.CURRENT_VERSION - 1 };
        var stored = await storage.PutAsync(retired.ToBytes(), CancellationToken.None);
        var published = new Asset
        {
            Type = AssetType.Stage, ContentHash = Hash('c'), Name = "Midnight Harbor Circuit", StoragePath = "test/published",
            IsPublic = true, IsValidated = true, ReviewStatus = AssetReviewStatus.Verified
        };
        db.Assets.Add(published);

        foreach (var (hash, identity, path) in new[]
                 {
                     (Hash('a'), "nfm2/1_introductory", "test/shipped"),
                     (Hash('b'), retired.StageName, stored.RelativePath),
                     (Hash('c'), "archive/" + Hash('c'), "test/published-replay")
                 })
        {
            db.TimeTrials.Add(new TimeTrial
            {
                User = user, StageHash = hash, StageName = identity, StoragePath = path,
                CarHash = Hash('d'), CarName = retired.CarName, TotalTicks = 2000, ReplayVersion = retired.Version!.Value
            });
        }

        await db.SaveChangesAsync();

        foreach (var title in new[] { "Introductory Stage", "Lost in 4D Again", "Midnight Harbor Circuit" })
        {
            var html = await client.GetStringAsync("/leaderboards?query=" + Uri.EscapeDataString(title));
            StringAssert.Contains(html, $"id=\"tt-stage-title\">{title}");
            StringAssert.Contains(html, $"<strong>{title}</strong>");
            Assert.IsFalse(html.Contains("tt-stage-art", StringComparison.Ordinal), "every stage hero is the plain card");

            if (title == "Midnight Harbor Circuit")
                StringAssert.Contains(html, $"/asset/{published.Id}\"", "an archive stage links to its asset page");
            else
                Assert.IsFalse(
                    html.Contains(">View asset</a>", StringComparison.Ordinal),
                    "shipped and retired stages have no asset page"
                );
        }
    }

    [TestMethod]
    public async Task LeaderboardPage_RanksEachDriversBestRunWithinTheSelectedCarBoard()
    {
        using var factory = new ArchiveAppFactory();
        using var client = await SignedInClient(factory);
        await SeedCurrentAndOutdated(factory);

        TimeTrial original;
        TimeTrial sameClass;
        TimeTrial otherClass;
        TimeTrial otherCollection;
        TimeTrial slower;
        string radicalHash;
        var faster = new TimeTrial
        {
            StageHash = Hash('a'), CarHash = Hash('c'), StageName = "nfm2/14_gunrun", CarName = "archive/" + Hash('c'),
            StoragePath = "test/awesome", TotalTicks = 1760, ReplayVersion = SavedTimeTrial.CURRENT_VERSION
        };

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ArchiveDbContext>();
            var storage = scope.ServiceProvider.GetRequiredService<FileStorage>();
            var racer = db.Users.Single(user => user.Username == "racer");

            async Task<string> StockCar(string gameId, string name, string carClass)
            {
                var rad = new Rad3d([], castsShadow: false, fileName: gameId) { Stats = new CarStats { Class = carClass } };
                var stored = await storage.PutAsync(
                    StockCatalog.PackageModel(AssetKind.Car, gameId, rad),
                    CancellationToken
                        .None
                );
                db.StockAssets.Add(new StockAsset
                {
                    ContentHash = stored.Hash, GameId = gameId, Name = name, Type = AssetType.Car, StoragePath = stored.RelativePath
                });

                return stored.Hash;
            }

            radicalHash = await StockCar("nfmm/radicalone", "Radical One", "A");
            var otherHash = await StockCar("nfmm/other", "Other Car", "A+");
            var classBHash = await StockCar("nfmm/classb", "Class B Car", "B");
            var eloHash = await StockCar("elo/other", "ELO Car", "A");
            original = db.TimeTrials.Single(t => t.User.Username == "current");
            original.UserId = racer.Id;
            original.CarHash = radicalHash;
            original.StageName = "nfm2/14_gunrun";
            original.TotalTicks = 3531;
            var outdated = db.TimeTrials.Single(t => t.User.Username == "outdated");
            outdated.CarHash = radicalHash;
            outdated.StageName = original.StageName;
            faster.UserId = racer.Id;
            sameClass = new TimeTrial
            {
                User = new User { Username = "runnerup", UsernameNormalized = "runnerup" },
                StageHash = Hash('a'), CarHash = otherHash, StageName = original.StageName, CarName = "nfmm/other",
                StoragePath = "test/runnerup", TotalTicks = 3431,
                ReplayVersion = SavedTimeTrial.CURRENT_VERSION
            };
            otherClass = new TimeTrial
            {
                UserId = racer.Id, StageHash = Hash('a'), CarHash = classBHash, StageName = original.StageName, CarName = "nfmm/classb",
                StoragePath = "test/classb", TotalTicks = 3300, ReplayVersion = SavedTimeTrial.CURRENT_VERSION
            };
            otherCollection = new TimeTrial
            {
                UserId = racer.Id, StageHash = Hash('a'), CarHash = eloHash, StageName = original.StageName, CarName = "elo/other",
                StoragePath = "test/elo", TotalTicks = 3200, ReplayVersion = SavedTimeTrial.CURRENT_VERSION
            };
            slower = new TimeTrial
            {
                UserId = racer.Id, StageHash = Hash('a'), CarHash = otherHash, StageName = original.StageName, CarName = "nfmm/other",
                StoragePath = "test/slower", TotalTicks = 3600, ReplayVersion = SavedTimeTrial.CURRENT_VERSION
            };
            db.TimeTrials.AddRange(faster, sameClass, otherClass, otherCollection, slower);
            db.StockAssets.Add(new StockAsset
            {
                ContentHash = Hash('a'), GameId = original.StageName, Name = "The Gun Run", Type = AssetType.Stage, StoragePath = "test/stage"
            });
            db.Assets.Add(new Asset
            {
                ContentHash = Hash('c'), Name = "The Awesome Radical One", Type = AssetType.Car, StoragePath = "test/asset",
                IsPublic = true, IsValidated = true, ReviewStatus = AssetReviewStatus.Verified
            });
            await db.SaveChangesAsync();
        }

        var defaultBoard = await client.GetStringAsync("/leaderboards?query=Gun%20Run");
        StringAssert.Contains(defaultBoard, "id=\"tt-stage-title\">The Gun Run");
        StringAssert.Contains(defaultBoard, "value=\"stock:NFMM:A\" selected=\"selected\"");
        StringAssert.Contains(defaultBoard, "2 ranked drivers");
        StringAssert.Contains(defaultBoard, ">racer (you)<");
        StringAssert.Contains(defaultBoard, "0:56.047");
        StringAssert.Contains(defaultBoard, $"/tt/replay/{original.Id}\"");
        StringAssert.Contains(defaultBoard, $"/tt/replay/{sameClass.Id}\"");
        foreach (var excluded in new[] { faster, otherClass, otherCollection, slower })
            Assert.IsFalse(defaultBoard.Contains($"/tt/replay/{excluded.Id}\"", StringComparison.Ordinal));

        var stageUrl = $"/leaderboards?stageHash={Hash('a')}";
        var filtered = await client.GetStringAsync($"{stageUrl}&carHash={radicalHash}");
        StringAssert.Contains(filtered, "selected=\"selected\">Radical One");
        StringAssert.Contains(filtered, $"/tt/replay/{original.Id}\"");
        Assert.IsFalse(filtered.Contains($"/tt/replay/{sameClass.Id}\"", StringComparison.Ordinal));

        foreach (var (board, run) in new[]
        {
            ("stock:NFMM:B", otherClass), ("stock:ELO:A", otherCollection), ($"car:{Hash('c')}", faster)
        })
        {
            var html = await client.GetStringAsync($"{stageUrl}&board={Uri.EscapeDataString(board)}");
            StringAssert.Contains(html, $"/tt/replay/{run.Id}\"");
            StringAssert.Contains(html, "1 ranked driver");
            Assert.IsFalse(html.Contains($"/tt/replay/{original.Id}\"", StringComparison.Ordinal));
        }
    }

    [TestMethod]
    public async Task ReplayBrowserClient_ReadsTheArchiveContractIncludingPublicationDate()
    {
        using var factory = new ArchiveAppFactory();
        using var client = factory.CreateClient();
        var published = new DateTimeOffset(2026, 11, 12, 10, 30, 0, TimeSpan.Zero);

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ArchiveDbContext>();
            db.TimeTrials.Add(new TimeTrial
            {
                User = new User { Username = "racer", UsernameNormalized = "racer" },
                StageHash = Hash('a'), CarHash = Hash('b'), StageName = "nfmm/road", CarName = "nfmm/radicalone",
                StoragePath = "test/replay", TotalTicks = 1234, ReplayVersion = 7, CreatedAt = published
            });
            await db.SaveChangesAsync();
        }

        using var browser = new ArchiveReplayClient(client.BaseAddress!.ToString(), client);
        var page = await browser.BrowseAsync("nfmm/road", 10, null, CancellationToken.None);
        var replay = page.Items.Single();
        Assert.AreEqual("racer", replay.Username);
        Assert.AreEqual("nfmm/road", replay.StageName);
        Assert.AreEqual("nfmm/radicalone", replay.CarName);
        Assert.AreEqual(1234, replay.TotalTicks);
        Assert.AreEqual(7, replay.ReplayVersion);
        Assert.AreEqual(published, replay.CreatedAt);
    }

    [TestMethod]
    public async Task Replays_ArePublicAndPaged()
    {
        using var factory = new ArchiveAppFactory();
        using var client = factory.CreateClient();

        // Public like the leaderboard: browsing needs no account, and an anonymous client must
        // not be refused a list that carries nothing but a username and a time.
        var response = await client.GetAsync("/tt/replays?limit=10");
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);

        var page = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.AreEqual(0, page.GetProperty("items").GetArrayLength());
        Assert.AreEqual(JsonValueKind.Null, page.GetProperty("nextCursor").ValueKind);
    }
}
