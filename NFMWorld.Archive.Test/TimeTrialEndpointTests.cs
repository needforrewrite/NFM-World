using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NFMWorld.Archive.Data;
using NFMWorld.Archive.Validation;
using NFMWorldLibrary;
using NFMWorldLibrary.Content;
using NFMWorldLibrary.Files;
using NFMWorldLibrary.Rad;
using NFMWorldLibrary.Radpack;
using static NFMWorld.Archive.Test.GameplayKeyFixtures;

namespace NFMWorld.Archive.Test;

/// <summary>
/// The validator is a separate executable that is not built for the test run, so these cover the
/// archive's own behaviour around it: resolving a replay's stage and car by gameplay key, refusing
/// to rank anything the archive does not own, and the leaderboard's shape.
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

    private static MultipartFormDataContent Upload(byte[] replay)
    {
        var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(replay);
        file.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        form.Add(file, "file", "replay.timetrial");

        return form;
    }

    private static async Task<HttpResponseMessage> UploadRunAsync(ArchiveAppFactory factory, HttpClient client, byte[] recording)
    {
        await AddRunAsync(factory, recording);
        var form = Upload(recording);
        form.Add(new StringContent(SavedTimeTrial.Load(recording)!.RunId!), "runId");

        return await client.PostAsync("/tt/upload", form);
    }

    private static async Task<string> ErrorOf(HttpResponseMessage response)
        => (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString()!;

    private static void RequireValidator()
    {
        if (ArchiveAppFactory.ValidatorPath is null)
            Assert.Inconclusive("The validator executable was not built beside the tests.");
    }

    [TestMethod]
    public async Task Upload_RequiresSignIn()
    {
        using var factory = new ArchiveAppFactory();
        using var client = factory.CreateClient();

        var response = await client.PostAsync("/tt/upload", Upload([1, 2, 3]));
        Assert.AreEqual(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [TestMethod]
    public async Task Upload_RefusesBytesThatAreNotAReplay()
    {
        using var factory = new ArchiveAppFactory();
        using var client = await SignedInClient(factory);

        var response = await client.PostAsync("/tt/upload", Upload(new byte[64]));
        Assert.AreEqual(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [TestMethod]
    public async Task Upload_IgnoresTheOldHashFormFields()
    {
        RequireValidator();
        using var factory = new ArchiveAppFactory();
        using var client = await SignedInClient(factory);

        var recording = Replay(Stage(), Car());
        await AddRunAsync(factory, recording);
        var form = Upload(recording);
        form.Add(new StringContent(SavedTimeTrial.Load(recording)!.RunId!), "runId");
        form.Add(new StringContent(Hash('a')), "stageHash");
        form.Add(new StringContent(Hash('b')), "carHash");
        form.Add(new StringContent("nfmm/road"), "stageName");
        form.Add(new StringContent("nfmm/radicalone"), "carName");

        // Old clients keep uploading; the fields change nothing, so this is refused for the stage.
        var response = await client.PostAsync("/tt/upload", form);
        Assert.AreEqual(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.AreEqual("This stage is not an archived stage.", await ErrorOf(response));
    }

    [TestMethod]
    public async Task Upload_RefusesAStageThatIsNotArchived()
    {
        RequireValidator();
        using var factory = new ArchiveAppFactory();
        using var client = await SignedInClient(factory);

        using (var scope = factory.Services.CreateScope())
            await AddUploadAsync(scope.ServiceProvider, AssetType.Car, "Test Car", CarBytes(Car()));

        var response = await UploadRunAsync(factory, client, Replay(Stage(), Car()));

        Assert.AreEqual(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.AreEqual("This stage is not an archived stage.", await ErrorOf(response));
    }

    [TestMethod]
    public async Task Upload_RefusesACarThatIsNotArchived()
    {
        RequireValidator();
        using var factory = new ArchiveAppFactory();
        using var client = await SignedInClient(factory);

        using (var scope = factory.Services.CreateScope())
            await AddUploadAsync(scope.ServiceProvider, AssetType.Stage, "Archive Stage", StageBytes(Stage()));

        var response = await UploadRunAsync(factory, client, Replay(Stage(), Car()));

        Assert.AreEqual(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.AreEqual("This car is not an archived car.", await ErrorOf(response));
    }

    [TestMethod]
    public async Task Upload_RefusesAStageWhoseGameplayDiffersFromTheArchivedOne()
    {
        RequireValidator();
        using var factory = new ArchiveAppFactory();
        using var client = await SignedInClient(factory);

        using (var scope = factory.Services.CreateScope())
        {
            await AddUploadAsync(scope.ServiceProvider, AssetType.Stage, "Archive Stage", StageBytes(Stage()));
            await AddUploadAsync(scope.ServiceProvider, AssetType.Car, "Test Car", CarBytes(Car()));
        }

        // A replay cannot choose its course: one extra lap is a different stage, however it is named.
        var longer = Stage();
        longer.nlaps = 9;
        var response = await UploadRunAsync(factory, client, Replay(longer, Car()));

        Assert.AreEqual(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.AreEqual("This stage is not an archived stage.", await ErrorOf(response));
    }

    [TestMethod]
    public async Task Upload_ResolvesByKeyAndIgnoresCosmeticDifferencesInTheEmbeddedCopies()
    {
        RequireValidator();
        using var factory = new ArchiveAppFactory();
        using var client = await SignedInClient(factory);
        var archivedStage = Stage();
        var archivedCar = Car();

        using (var scope = factory.Services.CreateScope())
        {
            await AddUploadAsync(scope.ServiceProvider, AssetType.Stage, "Archive Stage", StageBytes(archivedStage));
            await AddUploadAsync(scope.ServiceProvider, AssetType.Car, "Test Car", CarBytes(archivedCar));
        }

        // Another build of the same stage and car: different names, class and fog, same physics.
        var embeddedStage = Stage("Renamed Stage", fog: 7);
        var embeddedCar = Car("Renamed Car", "B");
        Assert.AreEqual(StageKey(archivedStage), StageKey(embeddedStage));
        Assert.AreEqual(CarKey(archivedCar), CarKey(embeddedCar));

        var response = await UploadRunAsync(factory, client, Replay(embeddedStage, embeddedCar));

        // The recording has no real run in it, so the simulation refuses it; what matters is that the
        // stage and car both resolved to the archive's assets first.
        Assert.AreEqual(HttpStatusCode.BadRequest, response.StatusCode);
        var error = await ErrorOf(response);
        Assert.IsFalse(error.Contains("archived", StringComparison.Ordinal), error);
        Assert.IsFalse(error.Contains("version", StringComparison.Ordinal), error);

        // The lazy miss filled the key index from the validator, and both keys match the in-process ones.
        using var check = factory.Services.CreateScope();
        var db = check.ServiceProvider.GetRequiredService<ArchiveDbContext>();
        Assert.AreEqual(StageKey(archivedStage), db.GameplayKeys.Single(k => k.Kind == AssetType.Stage).Key);
        Assert.AreEqual(CarKey(archivedCar), db.GameplayKeys.Single(k => k.Kind == AssetType.Car).Key);
        Assert.AreEqual(0, db.TimeTrials.Count());
    }

    [TestMethod]
    public async Task Upload_RefusesAReplayFromAnotherVersion()
    {
        RequireValidator();
        using var factory = new ArchiveAppFactory();
        using var client = await SignedInClient(factory);

        var response = await UploadRunAsync(factory, client, Replay(Stage(), Car(), SavedTimeTrial.CURRENT_VERSION - 1));

        Assert.AreEqual(HttpStatusCode.BadRequest, response.StatusCode);
        StringAssert.Contains(await ErrorOf(response), "another version");
    }

    [TestMethod]
    public async Task Upload_RefusesAReplayThatCarriesNoStageAndCar()
    {
        RequireValidator();
        using var factory = new ArchiveAppFactory();
        using var client = await SignedInClient(factory);

        var response = await UploadRunAsync(
            factory,
            client,
            new SavedTimeTrial("custom/car", "custom/stage", null!, null!)
            {
                RunId = "bare", RunSeed = 1
            }.ToBytes()
        );

        Assert.AreEqual(HttpStatusCode.BadRequest, response.StatusCode);
        StringAssert.Contains(await ErrorOf(response), "carry");
    }

    [TestMethod]
    public async Task Leaderboard_IsEmptyForAnUnknownBoard()
    {
        using var factory = new ArchiveAppFactory();
        using var client = factory.CreateClient();

        var response = await client.GetAsync($"/tt/leaderboard?stageKey={Hash('e')}&carKey={Hash('f')}");
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);

        var entries = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.AreEqual(0, entries.GetArrayLength());
    }

    [TestMethod]
    [DataRow("/tt/leaderboard?stageHash=nothing&carHash=nothing")]
    [DataRow("/tt/leaderboard")]
    [DataRow("/tt/leaderboard?stageKey=aaaa")]
    public async Task Leaderboard_WithoutKeysTellsAnOldClientToUpdate(string url)
    {
        using var factory = new ArchiveAppFactory();
        using var client = factory.CreateClient();

        var response = await client.GetAsync(url);

        Assert.AreEqual(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.AreEqual(
            "This game version is out of date. Update the game to use time trial leaderboards.",
            await ErrorOf(response)
        );
    }

    [TestMethod]
    public async Task Leaderboard_RefusesAMalformedKey()
    {
        using var factory = new ArchiveAppFactory();
        using var client = factory.CreateClient();

        var response = await client.GetAsync($"/tt/leaderboard?stageKey=nothing&carKey={Hash('b')}");

        Assert.AreEqual(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.AreEqual("Invalid stage or car key.", await ErrorOf(response));
    }

    private static async Task SeedCurrentAndOutdated(ArchiveAppFactory factory)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ArchiveDbContext>();

        foreach (var (name, ticks, version) in new[]
                 {
                     ("current", 2000, SavedTimeTrial.CURRENT_VERSION),
                     ("outdated", 1000, SavedTimeTrial.OLDEST_RANKED_VERSION - 1)
                 })
        {
            db.TimeTrials.Add(new TimeTrial
            {
                User = new User { Username = name, UsernameNormalized = name },
                StageHash = Hash('1'), CarHash = Hash('2'), StageKey = Hash('a'), CarKey = Hash('b'),
                StageName = "nfmm/road", CarName = "nfmm/radicalone",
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
        var entries = await client.GetFromJsonAsync<JsonElement>($"/tt/leaderboard?stageKey={Hash('a')}&carKey={Hash('b')}");
        Assert.AreEqual(1, entries.GetArrayLength());
        Assert.AreEqual("current", entries[0].GetProperty("username").GetString());

        // Both stay watchable, and carry the keys the client needs to address their board.
        var replays = await client.GetFromJsonAsync<JsonElement>("/tt/replays");
        Assert.AreEqual(2, replays.GetProperty("items").GetArrayLength());
        Assert.AreEqual(Hash('a'), replays.GetProperty("items")[0].GetProperty("stageKey").GetString());
        Assert.AreEqual(Hash('b'), replays.GetProperty("items")[0].GetProperty("carKey").GetString());
        Assert.IsFalse(replays.GetProperty("items")[0].TryGetProperty("stageHash", out _));
    }

    [TestMethod]
    public async Task Leaderboard_IsCaseInsensitiveAboutTheKeys()
    {
        using var factory = new ArchiveAppFactory();
        using var client = factory.CreateClient();

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ArchiveDbContext>();
            db.TimeTrials.Add(new TimeTrial
            {
                User = new User { Username = "racer", UsernameNormalized = "racer" },
                StageHash = Hash('1'), CarHash = Hash('2'), StageKey = new string('a', 64), CarKey = new string('b', 64),
                StageName = "s", CarName = "c", StoragePath = "test/x", TotalTicks = 1,
                ReplayVersion = SavedTimeTrial.CURRENT_VERSION
            });
            await db.SaveChangesAsync();
        }

        var entries = await client.GetFromJsonAsync<JsonElement>(
            $"/tt/leaderboard?stageKey={new string('A', 64)}&carKey={new string('B', 64)}"
        );
        Assert.AreEqual(1, entries.GetArrayLength());
    }

    [TestMethod]
    public async Task Replays_LeaveOutRowsWithoutKeysAndKeepTheQueryFilter()
    {
        using var factory = new ArchiveAppFactory();
        using var client = factory.CreateClient();
        await SeedCurrentAndOutdated(factory);

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ArchiveDbContext>();
            db.TimeTrials.Add(new TimeTrial
            {
                User = new User { Username = "legacy", UsernameNormalized = "legacy" },
                StageHash = Hash('1'), CarHash = Hash('2'), StageName = "nfmm/road", CarName = "nfmm/radicalone",
                StoragePath = "test/legacy", TotalTicks = 5, ReplayVersion = SavedTimeTrial.CURRENT_VERSION
            });
            await db.SaveChangesAsync();
        }

        var all = await client.GetFromJsonAsync<JsonElement>("/tt/replays");
        Assert.AreEqual(2, all.GetProperty("items").GetArrayLength());

        var byDriver = await client.GetFromJsonAsync<JsonElement>("/tt/replays?query=outdated");
        Assert.AreEqual(1, byDriver.GetProperty("items").GetArrayLength());
        Assert.AreEqual("outdated", byDriver.GetProperty("items")[0].GetProperty("username").GetString());
    }

    [TestMethod]
    public async Task Leaderboard_CarriesReplayIdsAndHonoursTheLimit()
    {
        using var factory = new ArchiveAppFactory();
        using var client = factory.CreateClient();
        await SeedCurrentAndOutdated(factory);

        var entries = await client.GetFromJsonAsync<JsonElement>(
            $"/tt/leaderboard?stageKey={Hash('a')}&carKey={Hash('b')}&limit=1"
        );

        Assert.AreEqual(1, entries.GetArrayLength());
        var entry = entries[0];
        Assert.IsGreaterThan(0, entry.GetProperty("id").GetInt32(), "the client needs an id to download a ghost");
        Assert.AreEqual("current", entry.GetProperty("username").GetString());
        Assert.AreEqual(SavedTimeTrial.CURRENT_VERSION, entry.GetProperty("replayVersion").GetInt32());
    }

    [TestMethod]
    public async Task LeaderboardPage_ListsOutdatedReplaysSeparately()
    {
        using var factory = new ArchiveAppFactory();
        using var client = factory.CreateClient();
        await SeedCurrentAndOutdated(factory);

        var html = await client.GetStringAsync($"/leaderboards?stageKey={Hash('a')}&carKey={Hash('b')}");
        var outdated = html.IndexOf("Replays from earlier physics versions", StringComparison.Ordinal);
        Assert.IsGreaterThan(-1, outdated);
        Assert.IsLessThan(outdated, html.IndexOf(">current<", StringComparison.Ordinal));
        Assert.IsGreaterThan(outdated, html.IndexOf(">outdated<", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task LeaderboardPage_LeavesOutRowsWithoutKeys()
    {
        using var factory = new ArchiveAppFactory();
        using var client = factory.CreateClient();

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ArchiveDbContext>();
            db.TimeTrials.Add(new TimeTrial
            {
                User = new User { Username = "legacy", UsernameNormalized = "legacy" },
                StageHash = Hash('1'), CarHash = Hash('2'), StageName = "nfmm/road", CarName = "nfmm/radicalone",
                StoragePath = "test/legacy", TotalTicks = 5, ReplayVersion = SavedTimeTrial.CURRENT_VERSION
            });
            await db.SaveChangesAsync();
        }

        var html = await client.GetStringAsync("/leaderboards");
        StringAssert.Contains(html, "No verified time trials yet.");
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
        AddKey(db, published.ContentHash, AssetType.Stage, Hash('c'));
        AddKeyedStock(db, AssetType.Stage, Hash('7'), Hash('a'), "Introductory Stage");

        foreach (var (key, identity, path) in new[]
                 {
                     (Hash('a'), "nfm2/1_introductory", "test/shipped"),
                     (Hash('b'), retired.StageName, stored.RelativePath),
                     (Hash('c'), "archive/" + Hash('c'), "test/published-replay")
                 })
        {
            db.TimeTrials.Add(new TimeTrial
            {
                User = user, StageHash = key, StageKey = key, StageName = identity, StoragePath = path,
                CarHash = Hash('d'), CarKey = Hash('d'), CarName = retired.CarName, TotalTicks = 2000,
                ReplayVersion = retired.Version!.Value
            });
        }

        await db.SaveChangesAsync();

        foreach (var title in new[] { "Introductory Stage", "Lost in 4D Again", "Midnight Harbor Circuit" })
        {
            var html = await client.GetStringAsync("/leaderboards?query=" + Uri.EscapeDataString(title));
            StringAssert.Contains(html, $"id=\"tt-stage-title\">{title}");
            // The retired stage has no archived asset any more, so its frozen board says so.
            StringAssert.Contains(html, title == "Lost in 4D Again" ? $"<strong>{title} (Old, 20" : $"<strong>{title}</strong>");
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
            StageHash = Hash('1'), CarHash = Hash('c'), StageKey = Hash('a'), CarKey = Hash('c'),
            StageName = "nfm2/14_gunrun", CarName = "archive/" + Hash('c'),
            StoragePath = "test/awesome", TotalTicks = 1760, ReplayVersion = SavedTimeTrial.CURRENT_VERSION
        };

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ArchiveDbContext>();
            var storage = scope.ServiceProvider.GetRequiredService<FileStorage>();
            var racer = db.Users.Single(user => user.Username == "racer");

            // The key is the content hash here: the page only needs some key the index maps to the asset.
            async Task<string> StockCar(string gameId, string name, string carClass)
            {
                var rad = new Rad3d([], castsShadow: false, fileName: gameId) { Stats = new CarStats { Class = carClass } };
                var stored = await storage.PutAsync(
                    StockCatalog.PackageModel(AssetKind.Car, gameId, rad),
                    CancellationToken.None
                );
                db.StockAssets.Add(new StockAsset
                {
                    ContentHash = stored.Hash, GameId = gameId, Name = name, Type = AssetType.Car, StoragePath = stored.RelativePath
                });
                AddKey(db, stored.Hash, AssetType.Car, stored.Hash);

                return stored.Hash;
            }

            radicalHash = await StockCar("nfmm/radicalone", "Radical One", "A");
            var otherHash = await StockCar("nfmm/other", "Other Car", "A+");
            var classBHash = await StockCar("nfmm/classb", "Class B Car", "B");
            var eloHash = await StockCar("elo/other", "ELO Car", "A");
            original = db.TimeTrials.Single(t => t.User.Username == "current");
            original.UserId = racer.Id;
            original.CarKey = radicalHash;
            original.StageName = "nfm2/14_gunrun";
            original.TotalTicks = 3531;
            var outdated = db.TimeTrials.Single(t => t.User.Username == "outdated");
            outdated.CarKey = radicalHash;
            outdated.StageName = original.StageName;
            faster.UserId = racer.Id;
            sameClass = new TimeTrial
            {
                User = new User { Username = "runnerup", UsernameNormalized = "runnerup" },
                StageHash = Hash('1'), CarHash = otherHash, StageKey = Hash('a'), CarKey = otherHash,
                StageName = original.StageName, CarName = "nfmm/other",
                StoragePath = "test/runnerup", TotalTicks = 3431,
                ReplayVersion = SavedTimeTrial.CURRENT_VERSION
            };
            otherClass = new TimeTrial
            {
                UserId = racer.Id, StageHash = Hash('1'), CarHash = classBHash, StageKey = Hash('a'), CarKey = classBHash,
                StageName = original.StageName, CarName = "nfmm/classb",
                StoragePath = "test/classb", TotalTicks = 3300, ReplayVersion = SavedTimeTrial.CURRENT_VERSION
            };
            otherCollection = new TimeTrial
            {
                UserId = racer.Id, StageHash = Hash('1'), CarHash = eloHash, StageKey = Hash('a'), CarKey = eloHash,
                StageName = original.StageName, CarName = "elo/other",
                StoragePath = "test/elo", TotalTicks = 3200, ReplayVersion = SavedTimeTrial.CURRENT_VERSION
            };
            slower = new TimeTrial
            {
                UserId = racer.Id, StageHash = Hash('1'), CarHash = otherHash, StageKey = Hash('a'), CarKey = otherHash,
                StageName = original.StageName, CarName = "nfmm/other",
                StoragePath = "test/slower", TotalTicks = 3600, ReplayVersion = SavedTimeTrial.CURRENT_VERSION
            };
            db.TimeTrials.AddRange(faster, sameClass, otherClass, otherCollection, slower);
            db.StockAssets.Add(new StockAsset
            {
                ContentHash = Hash('1'), GameId = original.StageName, Name = "The Gun Run", Type = AssetType.Stage,
                StoragePath = "test/stage"
            });
            AddKey(db, Hash('1'), AssetType.Stage, Hash('a'));
            db.Assets.Add(new Asset
            {
                ContentHash = Hash('c'), Name = "The Awesome Radical One", Type = AssetType.Car, StoragePath = "test/asset",
                IsPublic = true, IsValidated = true, ReviewStatus = AssetReviewStatus.Verified
            });
            AddKey(db, Hash('c'), AssetType.Car, Hash('c'));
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

        var stageUrl = $"/leaderboards?stageKey={Hash('a')}";
        var filtered = await client.GetStringAsync($"{stageUrl}&carKey={radicalHash}");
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
            AddKeyedStock(db, AssetType.Stage, Hash('7'), Hash('a'));
            AddKeyedStock(db, AssetType.Car, Hash('8'), Hash('b'));
            db.TimeTrials.Add(new TimeTrial
            {
                User = new User { Username = "racer", UsernameNormalized = "racer" },
                StageHash = Hash('1'), CarHash = Hash('2'), StageKey = Hash('a'), CarKey = Hash('b'),
                StageName = "nfmm/road", CarName = "nfmm/radicalone",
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
        Assert.AreEqual(Hash('a'), replay.StageKey);
        Assert.AreEqual(Hash('b'), replay.CarKey);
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

    [TestMethod]
    public async Task Backfill_KeepsOneRowPerUserAndKeyAndLeavesUnkeyableRowsAlone()
    {
        RequireValidator();
        using var factory = new ArchiveAppFactory();
        using var client = factory.CreateClient();
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ArchiveDbContext>();
        var storage = scope.ServiceProvider.GetRequiredService<FileStorage>();
        var racer = new User { Username = "racer", UsernameNormalized = "racer" };
        var other = new User { Username = "other", UsernameNormalized = "other" };

        async Task<TimeTrial> Row(User user, byte[] bytes, int ticks, int version = SavedTimeTrial.CURRENT_VERSION)
        {
            var stored = await storage.PutAsync(bytes, CancellationToken.None);
            var row = new TimeTrial
            {
                User = user, StageHash = Hash('1'), CarHash = Hash('2'), StageName = "s", CarName = "c",
                StoragePath = stored.RelativePath, TotalTicks = ticks, ReplayVersion = version
            };
            db.TimeTrials.Add(row);

            return row;
        }

        // Three builds of one stage and car by the same driver: only the best current one may keep the keys.
        var slow = await Row(racer, Replay(Stage("Build A"), Car()), 3000);
        var best = await Row(racer, Replay(Stage("Build B", fog: 9), Car("Build B car")), 2000);
        var outdated = await Row(racer, Replay(Stage("Build C", fog: 3), Car()), 1000, SavedTimeTrial.OLDEST_RANKED_VERSION - 1);
        var elsewhere = await Row(other, Replay(Stage("Build A"), Car()), 4000);
        var garbage = await Row(other, new byte[] { 9, 9, 9, 9 }, 10);
        await db.SaveChangesAsync();

        var validator = scope.ServiceProvider.GetRequiredService<ValidatorRunner>();

        Assert.AreEqual(
            2,
            await TimeTrialKeyBackfill.RunAsync(db, storage, validator, NullLogger.Instance, CancellationToken.None)
        );

        var stageKey = StageKey(Stage());
        var carKey = CarKey(Car());
        Assert.AreEqual(stageKey, best.StageKey);
        Assert.AreEqual(carKey, best.CarKey);
        Assert.IsTrue(best.IsValid);

        foreach (var demoted in new[] { slow, outdated })
        {
            Assert.IsNull(demoted.StageKey);
            Assert.IsNull(demoted.CarKey);
            Assert.IsFalse(demoted.IsValid, "history is kept but unranked");
        }

        Assert.AreEqual(stageKey, elsewhere.StageKey);
        Assert.IsTrue(elsewhere.IsValid);
        Assert.IsNull(garbage.StageKey);
        Assert.IsTrue(garbage.IsValid);

        // Safe on every start: a second run changes nothing.
        Assert.AreEqual(
            0,
            await TimeTrialKeyBackfill.RunAsync(db, storage, validator, NullLogger.Instance, CancellationToken.None)
        );
        Assert.AreEqual(5, await db.TimeTrials.CountAsync());
        Assert.AreEqual(2, await db.TimeTrials.CountAsync(t => t.StageKey != null));
        Assert.AreEqual(2, await db.TimeTrials.CountAsync(t => !t.IsValid));
    }

    [TestMethod]
    public async Task Backfill_PrefersACurrentVersionRowOverAFasterOutdatedOne()
    {
        RequireValidator();
        using var factory = new ArchiveAppFactory();
        using var client = factory.CreateClient();
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ArchiveDbContext>();
        var storage = scope.ServiceProvider.GetRequiredService<FileStorage>();
        var racer = new User { Username = "racer", UsernameNormalized = "racer" };

        TimeTrial Row(string path, int ticks, int version) => new()
        {
            User = racer, StageHash = Hash('1'), CarHash = Hash('2'), StageName = "s", CarName = "c",
            StoragePath = path, TotalTicks = ticks, ReplayVersion = version
        };

        var fastOutdated = Row((await storage.PutAsync(Replay(Stage("Old"), Car(), 7), default)).RelativePath, 500, 7);
        var slowCurrent = Row(
            (await storage.PutAsync(Replay(Stage("New", fog: 5), Car()), default)).RelativePath,
            900,
            SavedTimeTrial.CURRENT_VERSION
        );
        db.TimeTrials.AddRange(fastOutdated, slowCurrent);
        await db.SaveChangesAsync();

        await TimeTrialKeyBackfill.RunAsync(
            db,
            storage,
            scope.ServiceProvider.GetRequiredService<ValidatorRunner>(),
            NullLogger.Instance,
            CancellationToken.None
        );

        Assert.IsNotNull(slowCurrent.StageKey);
        Assert.IsNull(fastOutdated.StageKey);
        Assert.IsFalse(fastOutdated.IsValid);
    }

    /// <summary>A replaced stage with new gameplay: Old board stays valid, new key gets its own board.</summary>
    [TestMethod]
    public async Task Replace_KeepsTheOldBoardValidAndLabelledOld_WhileTheNewKeyGetsItsOwnBoard_AndRevertingRestoresIt()
    {
        using var factory = new ArchiveAppFactory();
        using var client = factory.CreateClient();
        int stageId;
        string oldHash;

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ArchiveDbContext>();
            var stage = await AddUploadAsync(scope.ServiceProvider, AssetType.Stage, "Midnight Run", [1, 1, 1]);
            stageId = stage.Id;
            oldHash = stage.ContentHash;
            AddKey(db, oldHash, AssetType.Stage, Hash('a'));
            AddKeyedStock(db, AssetType.Car, Hash('c'), Hash('b'), "Stock Car");
            db.TimeTrials.Add(new TimeTrial
            {
                User = new User { Username = "racer", UsernameNormalized = "racer" },
                StageHash = oldHash, CarHash = Hash('c'), StageKey = Hash('a'), CarKey = Hash('b'),
                StageName = "Midnight Run", CarName = "Stock Car", StoragePath = "test/replay", TotalTicks = 100,
                ReplayVersion = SavedTimeTrial.CURRENT_VERSION, CreatedAt = new DateTimeOffset(
                    2026,
                    3,
                    2,
                    23,
                    30,
                    0,
                    TimeSpan.Zero
                )
            });
            await db.SaveChangesAsync();
        }

        var current = await client.GetStringAsync($"/leaderboards?stageKey={Hash('a')}");
        Assert.IsFalse(current.Contains("(Old)", StringComparison.Ordinal));

        // Replace with gameplay-different content (a new key).
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ArchiveDbContext>();
            var storage = scope.ServiceProvider.GetRequiredService<FileStorage>();
            var next = await storage.PutAsync(new byte[] { 2, 2, 2 }, CancellationToken.None);
            var stage = db.Assets.Single(a => a.Id == stageId);
            stage.ContentHash = next.Hash;
            stage.StoragePath = next.RelativePath;
            AddKey(db, next.Hash, AssetType.Stage, Hash('d'));
            db.TimeTrials.Add(new TimeTrial
            {
                User = new User { Username = "newracer", UsernameNormalized = "newracer" },
                StageHash = next.Hash, CarHash = Hash('c'), StageKey = Hash('d'), CarKey = Hash('b'),
                StageName = "Midnight Run", CarName = "Stock Car", StoragePath = "test/new", TotalTicks = 200,
                ReplayVersion = SavedTimeTrial.CURRENT_VERSION, CreatedAt = new DateTimeOffset(
                    2026,
                    12,
                    5,
                    8,
                    0,
                    0,
                    TimeSpan.Zero
                )
            });
            await db.SaveChangesAsync();
            await TimeTrialInvalidation.RefreshKeysAfterReplacementAsync(db, CancellationToken.None);
            Assert.IsTrue(db.TimeTrials.All(t => t.IsValid), "a replacement never invalidates");
        }

        // Both boards coexist, current first, the frozen one carrying the suffix.
        var page = await client.GetStringAsync("/leaderboards");
        var currentAt = page.IndexOf("<strong>Midnight Run</strong>", StringComparison.Ordinal);
        var oldAt = page.IndexOf("<strong>Midnight Run (Old, 2026-03-02)</strong>", StringComparison.Ordinal);
        Assert.IsGreaterThan(-1, currentAt);
        Assert.IsGreaterThan(currentAt, oldAt);
        var oldBoard = await client.GetStringAsync($"/leaderboards?stageKey={Hash('a')}");
        StringAssert.Contains(oldBoard, "id=\"tt-stage-title\">Midnight Run (Old, 2026-03-02)");

        var replays = await client.GetFromJsonAsync<JsonElement>("/tt/replays");
        var names = replays.GetProperty("items").EnumerateArray()
            .ToDictionary(i => i.GetProperty("stageKey").GetString()!, i => i.GetProperty("stageName").GetString());
        Assert.AreEqual("Midnight Run (Old, 2026-03-02)", names[Hash('a')]);
        Assert.AreEqual("Midnight Run", names[Hash('d')]);
        var searched = await client.GetFromJsonAsync<JsonElement>("/tt/replays?query=Midnight%20Run");
        Assert.AreEqual(2, searched.GetProperty("items").GetArrayLength(), "search matches the unsuffixed stored name");

        // The old board is still readable, but frozen: nothing can be uploaded against it.
        var board = await client.GetFromJsonAsync<JsonElement>($"/tt/leaderboard?stageKey={Hash('a')}&carKey={Hash('b')}");
        Assert.AreEqual(1, board.GetArrayLength());

        // Reverting to content with the old key makes the board current again.
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ArchiveDbContext>();
            var stage = db.Assets.Single(a => a.Id == stageId);
            var storage = scope.ServiceProvider.GetRequiredService<FileStorage>();
            var reverted = await storage.PutAsync(new byte[] { 4, 4, 4 }, CancellationToken.None);
            stage.ContentHash = reverted.Hash;
            stage.StoragePath = reverted.RelativePath;
            AddKey(db, reverted.Hash, AssetType.Stage, Hash('a'));
            await db.SaveChangesAsync();
        }

        // The label is derived: the reverted key is current again, and the replaced-away key is now the Old one.
        var restored = await client.GetFromJsonAsync<JsonElement>("/tt/replays");
        var restoredNames = restored.GetProperty("items").EnumerateArray()
            .ToDictionary(i => i.GetProperty("stageKey").GetString()!, i => i.GetProperty("stageName").GetString());
        Assert.AreEqual("Midnight Run", restoredNames[Hash('a')]);
        Assert.AreEqual("Midnight Run (Old, 2026-12-05)", restoredNames[Hash('d')]);
    }

    [TestMethod]
    public async Task OldBoards_OfTheSameName_AreToldApartByTheirLastActivityDate_NewestFirst()
    {
        using var factory = new ArchiveAppFactory();
        using var client = factory.CreateClient();

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ArchiveDbContext>();
            AddKeyedStock(db, AssetType.Car, Hash('c'), Hash('b'), "Stock Car");
            var user = new User { Username = "racer", UsernameNormalized = "racer" };

            // Two retired versions of one stage; the older one also has an earlier run, which must not set its date.
            foreach (var (key, day) in new[] { (Hash('e'), 5), (Hash('f'), 20), (Hash('f'), 9) })
                db.TimeTrials.Add(new TimeTrial
                {
                    User = key == Hash('e') ? user : new User { Username = $"r{day}", UsernameNormalized = $"r{day}" },
                    StageHash = Hash('1'), CarHash = Hash('c'), StageKey = key, CarKey = Hash('b'),
                    StageName = "Harbor", CarName = "Stock Car", StoragePath = $"test/{key[0]}{day}", TotalTicks = 100 + day,
                    ReplayVersion = SavedTimeTrial.CURRENT_VERSION, CreatedAt = new DateTimeOffset(
                        2026,
                        6,
                        day,
                        12,
                        0,
                        0,
                        TimeSpan.Zero
                    )
                });

            await db.SaveChangesAsync();
        }

        var page = await client.GetStringAsync("/leaderboards");
        var june20 = page.IndexOf("<strong>Harbor (Old, 2026-06-20)</strong>", StringComparison.Ordinal);
        var june5 = page.IndexOf("<strong>Harbor (Old, 2026-06-05)</strong>", StringComparison.Ordinal);
        Assert.IsGreaterThan(-1, june20);
        Assert.IsGreaterThan(june20, june5, "newest-first among retired versions");

        var replays = await client.GetFromJsonAsync<JsonElement>("/tt/replays");
        var names = replays.GetProperty("items").EnumerateArray()
            .Select(i => i.GetProperty("stageName").GetString()).Distinct().Order().ToArray();
        CollectionAssert.AreEqual(new[] { "Harbor (Old, 2026-06-05)", "Harbor (Old, 2026-06-20)" }, names);
    }

    [TestMethod]
    public async Task Upload_ForAnOldStageSaysItWasUpdated()
    {
        RequireValidator();
        using var factory = new ArchiveAppFactory();
        using var client = await SignedInClient(factory);
        var stage = Stage();

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ArchiveDbContext>();
            db.TimeTrials.Add(new TimeTrial
            {
                User = new User { Username = "other", UsernameNormalized = "other" },
                StageHash = Hash('1'), CarHash = Hash('2'), StageKey = StageKey(stage), CarKey = Hash('b'),
                StageName = "Archive Stage", CarName = "c", StoragePath = "test/old", TotalTicks = 1
            });
            await db.SaveChangesAsync();
        }

        var response = await UploadRunAsync(factory, client, Replay(stage, Car()));

        Assert.AreEqual(HttpStatusCode.BadRequest, response.StatusCode);
        StringAssert.Contains(await ErrorOf(response), "has been updated");
    }

    /// <summary>Removal invalidates exactly the keys that lost their last asset and spares an unrelated Old board.</summary>
    [TestMethod]
    public async Task Remove_InvalidatesOnlyTheRemovedKeys_AndLeavesAnUnrelatedOldBoardAlone()
    {
        using var factory = new ArchiveAppFactory();
        using var client = factory.CreateClient();
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ArchiveDbContext>();
        var stage = await AddUploadAsync(scope.ServiceProvider, AssetType.Stage, "Stage", [1, 1, 1]);
        var other = await AddUploadAsync(scope.ServiceProvider, AssetType.Stage, "Twin", [2, 2, 2]);
        AddKey(db, stage.ContentHash, AssetType.Stage, Hash('a'));
        AddKey(db, other.ContentHash, AssetType.Stage, Hash('t'));
        AddKeyedStock(db, AssetType.Car, Hash('c'), Hash('b'));
        var user = new User { Username = "racer", UsernameNormalized = "racer" };

        TimeTrial Row(string stageKey, string path, string stageHash) => new()
        {
            User = user, StageHash = stageHash, CarHash = Hash('c'), StageKey = stageKey, CarKey = Hash('b'),
            StageName = "s", CarName = "c", StoragePath = path, TotalTicks = 5
        };

        var affected = Row(Hash('a'), "test/a", stage.ContentHash);
        var unrelatedOld = Row(Hash('o'), "test/o", Hash('9')); // an earlier replacement left this key Old
        var untouched = Row(Hash('t'), "test/t", other.ContentHash);
        db.TimeTrials.AddRange(affected, unrelatedOld, untouched);
        await db.SaveChangesAsync();

        // Nothing was removed yet: the content's keys are all still available.
        Assert.AreEqual(0, await TimeTrialInvalidation.InvalidateForRemovedAsync(db, stage.ContentHash, CancellationToken.None));

        db.Assets.Remove(stage);
        await db.SaveChangesAsync();
        Assert.AreEqual(1, await TimeTrialInvalidation.InvalidateForRemovedAsync(db, stage.ContentHash, CancellationToken.None));
        Assert.IsFalse(affected.IsValid);
        Assert.IsTrue(unrelatedOld.IsValid, "an Old board from another replacement stays visible");
        Assert.IsTrue(untouched.IsValid);
    }

    [TestMethod]
    public async Task Remove_KeepsABoardWhoseKeyStillHasAnotherAsset_AndInvalidatesAnOrphanedCar()
    {
        using var factory = new ArchiveAppFactory();
        using var client = factory.CreateClient();
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ArchiveDbContext>();
        var first = await AddUploadAsync(scope.ServiceProvider, AssetType.Stage, "One", [1]);
        var twin = await AddUploadAsync(scope.ServiceProvider, AssetType.Stage, "Twin", [2]);
        AddKey(db, first.ContentHash, AssetType.Stage, Hash('a'));
        AddKey(db, twin.ContentHash, AssetType.Stage, Hash('a'));
        var car = await AddUploadAsync(scope.ServiceProvider, AssetType.Car, "Car", [3]);
        AddKey(db, car.ContentHash, AssetType.Car, Hash('b'));
        var row = new TimeTrial
        {
            User = new User { Username = "racer", UsernameNormalized = "racer" },
            StageHash = first.ContentHash, CarHash = car.ContentHash, StageKey = Hash('a'), CarKey = Hash('b'),
            StageName = "s", CarName = "c", StoragePath = "test/a", TotalTicks = 5
        };
        var unkeyed = new TimeTrial
        {
            User = row.User, StageHash = Hash('1'), CarHash = Hash('2'), StageName = "s", CarName = "c",
            StoragePath = "test/u", TotalTicks = 9
        };
        db.TimeTrials.AddRange(row, unkeyed);
        await db.SaveChangesAsync();

        db.Assets.Remove(first);
        await db.SaveChangesAsync();
        Assert.AreEqual(0, await TimeTrialInvalidation.InvalidateForRemovedAsync(db, first.ContentHash, CancellationToken.None));
        Assert.IsTrue(row.IsValid, "a gameplay-identical twin still serves the key");

        db.Assets.Remove(car);
        await db.SaveChangesAsync();
        Assert.AreEqual(1, await TimeTrialInvalidation.InvalidateForRemovedAsync(db, car.ContentHash, CancellationToken.None));
        Assert.IsFalse(row.IsValid);
        Assert.IsTrue(unkeyed.IsValid);
    }

    [TestMethod]
    public async Task KeyIndex_PrefersStockThenTheLowestAssetId_AndIgnoresUnlistedAssets()
    {
        using var factory = new ArchiveAppFactory();
        using var client = factory.CreateClient();
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ArchiveDbContext>();
        var index = scope.ServiceProvider.GetRequiredService<GameplayKeyIndex>();
        var first = await AddUploadAsync(scope.ServiceProvider, AssetType.Stage, "First", [1]);
        var second = await AddUploadAsync(scope.ServiceProvider, AssetType.Stage, "Second", [2]);
        var hidden = await AddUploadAsync(scope.ServiceProvider, AssetType.Stage, "Hidden", [3]);
        hidden.IsPublic = false;
        AddKey(db, first.ContentHash, AssetType.Stage, Hash('a'));
        AddKey(db, second.ContentHash, AssetType.Stage, Hash('a'));
        AddKey(db, hidden.ContentHash, AssetType.Stage, Hash('h'));
        await db.SaveChangesAsync();

        var found = await index.FindAsync(db, AssetType.Stage, Hash('a'), CancellationToken.None);
        Assert.AreEqual(first.Id, found!.AssetId);
        Assert.AreEqual("First", found.Name);
        Assert.IsNull(await index.FindAsync(db, AssetType.Stage, Hash('h'), CancellationToken.None), "unlisted");
        Assert.IsNull(await index.FindAsync(db, AssetType.Car, Hash('a'), CancellationToken.None), "other kind");

        AddKeyedStock(db, AssetType.Stage, Hash('9'), Hash('a'), "Shipped");
        await db.SaveChangesAsync();
        found = await index.FindAsync(db, AssetType.Stage, Hash('a'), CancellationToken.None);
        Assert.AreEqual("Shipped", found!.Name);
        Assert.IsNotNull(found.Stock);
        Assert.IsNull(found.AssetId);
    }

    [TestMethod]
    public async Task KeyIndex_FillsMissingKeysFromTheValidatorOnce_AndCachesUnkeyableFiles()
    {
        RequireValidator();
        using var factory = new ArchiveAppFactory();
        using var client = factory.CreateClient();
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ArchiveDbContext>();
        var index = scope.ServiceProvider.GetRequiredService<GameplayKeyIndex>();
        var stage = Stage();
        var good = await AddUploadAsync(scope.ServiceProvider, AssetType.Stage, "Good", StageBytes(stage));
        var bad = await AddUploadAsync(scope.ServiceProvider, AssetType.Stage, "Bad", [9, 9, 9, 9]);

        await index.EnsureAsync(db, CancellationToken.None);

        var rows = await db.GameplayKeys.ToListAsync();
        Assert.AreEqual(2, rows.Count);
        Assert.AreEqual(StageKey(stage), rows.Single(r => r.ContentHash == good.ContentHash).Key);
        Assert.IsNull(rows.Single(r => r.ContentHash == bad.ContentHash).Key, "recorded as unkeyable so it is not retried");
        Assert.IsTrue(rows.All(r => r.IdentityVersion == GameplayIdentity.Version && r.Kind == AssetType.Stage));
        Assert.AreEqual(good.Id, (await index.FindAsync(db, AssetType.Stage, StageKey(stage), CancellationToken.None))!.AssetId);

        // A second pass has nothing left to do.
        await index.EnsureAsync(db, CancellationToken.None);
        Assert.AreEqual(2, await db.GameplayKeys.CountAsync());
    }
}
