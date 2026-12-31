using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using NFMWorld.Archive.Data;
using NFMWorldLibrary;
using NFMWorldLibrary.Content;
using NFMWorldLibrary.Multiplayer;
using NFMWorldLibrary.Radpack;

namespace NFMWorld.Archive.Test;

/// <summary>
/// Administrator-curated content lists: the public read surface, the admin write surface, and the
/// rule that only publicly listed assets are ever exposed through a list.
/// </summary>
[TestClass]
public class AssetListTests
{
    private static string Hash(char c) => new(c, 64);

    private static HttpClient Browser(ArchiveAppFactory factory)
        => factory.CreateClient(
            new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions
            {
                HandleCookies = true, AllowAutoRedirect = false
            }
        );

    private static async Task<(HttpClient Client, string Token)> SignedInClient(
        ArchiveAppFactory factory,
        string username,
        UserRole role = UserRole.User
    )
    {
        var client = factory.CreateClient();
        var register = await client.PostAsJsonAsync("/auth/register", ArchiveAppFactory.Registration(username));
        var token = (await register.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("token").GetString()!;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        if (role != UserRole.User)
        {
            using var scope = factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ArchiveDbContext>();
            var user = db.Users.Single(candidate => candidate.UsernameNormalized == username);
            user.Role = role;
            await db.SaveChangesAsync();
        }

        return (client, token);
    }

    private static async Task<int> SeedAssetAsync(
        ArchiveAppFactory factory,
        string name,
        AssetType type = AssetType.Car,
        bool isPublic = true,
        string? hash = null
    )
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ArchiveDbContext>();
        var contentHash = hash ?? Hash((char)('a' + db.Assets.Count() % 26));
        var asset = new Asset
        {
            ReviewStatus = AssetReviewStatus.Legacy,
            Type = type,
            Name = name,
            ContentHash = contentHash,
            StoragePath = $"{contentHash[..2]}/{contentHash}",
            SizeBytes = 10,
            IsPublic = isPublic,
            IsValidated = true
        };
        db.Assets.Add(asset);
        await db.SaveChangesAsync();

        return asset.Id;
    }

    private static async Task<JsonElement> CreateListAsync(
        HttpClient admin,
        string name,
        string? kind = "Car",
        bool isPublic = true
    )
    {
        var response = await admin.PostAsJsonAsync(
            "/api/lists",
            new { name, description = "A test list", kind, isPublic }
        );
        Assert.AreEqual(HttpStatusCode.Created, response.StatusCode, await response.Content.ReadAsStringAsync());

        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    [TestMethod]
    public async Task ShippedCarsAndStages_CanBeListed_OnlyCarsCanBeDownloaded()
    {
        if (ArchiveAppFactory.ValidatorPath is null)
            Assert.Inconclusive("The stock catalog requires the archive validator.");

        using var factory = new ArchiveAppFactory();
        factory.IndexStockAssets = true;
        var (client, _) = await SignedInClient(factory, "stocklistadmin", UserRole.Admin);
        using var admin = client;
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ArchiveDbContext>();
        var stock = await db.StockAssets.ToListAsync();
        Assert.AreEqual(
            1,
            await SeedAssetAsync(factory, "First user asset"),
            "Stock indexing must leave the upload ID sequence untouched."
        );

        foreach (var kind in new[] { AssetKind.Car, AssetKind.Stage })
        {
            var asset = stock.FirstOrDefault(asset => asset.Type == (AssetType)kind);
            Assert.IsNotNull(asset, $"The shipped {kind} catalog was empty.");
            var list = await CreateListAsync(admin, $"Stock {kind}", kind.ToString());
            var listId = list.GetProperty("publicId").GetString();
            var add = await admin.PutAsync($"/api/lists/{listId}/stock/{asset.ContentHash}", null);
            Assert.AreEqual(HttpStatusCode.OK, add.StatusCode, await add.Content.ReadAsStringAsync());

            var response = await admin.GetAsync($"/api/lists/{listId}");
            var detail = await response.Content.ReadFromJsonAsync<JsonElement>();
            var entry = detail.GetProperty("items").EnumerateArray().Single();
            Assert.AreEqual(asset.ContentHash, entry.GetProperty("contentHash").GetString());
            Assert.AreEqual(0, entry.GetProperty("id").GetInt32());
            Assert.AreEqual(StockAssetIndex.Author, entry.GetProperty("author").GetString());
            Assert.AreEqual(asset.GameId, entry.GetProperty("stockGameId").GetString());

            using var archive = new ArchiveContentClient(admin.BaseAddress!.ToString(), admin);
            var member = (await archive.ListAssetsAsync(listId!, CancellationToken.None)).Single();
            Assert.AreEqual(asset.GameId, member.StockGameId);
            var pool = (await archive.ListsAsync(kind.ToString(), true, CancellationToken.None))
                .Single(item => item.PublicId == listId);
            Assert.AreEqual(new ArchiveListReference(asset.ContentHash, asset.GameId), pool.Members!.Single());

            var downloadPath = $"/assets/{asset.ContentHash}";
            var page = await admin.GetStringAsync($"/lists/{listId}");
            var metadata = await admin.GetFromJsonAsync<JsonElement>($"/assets/meta/{asset.ContentHash}");

            if (kind == AssetKind.Stage)
            {
                using var download = await admin.GetAsync(downloadPath);
                Assert.AreEqual(HttpStatusCode.NotFound, download.StatusCode);
                Assert.IsFalse(page.Contains(downloadPath, StringComparison.Ordinal));
                Assert.IsFalse(metadata.GetProperty("eligible").GetBoolean());
            }
            else
            {
                var payload = await admin.GetByteArrayAsync(downloadPath);
                Assert.AreEqual(asset.ContentHash, StockCatalog.HashOf(payload));
                StringAssert.Contains(page, downloadPath);
                Assert.IsTrue(metadata.GetProperty("eligible").GetBoolean());
            }
        }

        var entries = stock.Select(asset => new StockListing(asset.GameId, (AssetKind)asset.Type, asset.Name, asset.ContentHash))
            .ToArray();
        Assert.AreEqual(
            0,
            await StockAssetIndex.ImportAsync(
                db,
                scope.ServiceProvider.GetRequiredService<FileStorage>(),
                AppContext.BaseDirectory,
                entries,
                CancellationToken.None
            )
        );
        Assert.AreEqual(stock.Count, await db.StockAssets.CountAsync());
        Assert.AreEqual(1, await db.Assets.CountAsync());
    }

    [TestMethod]
    [DataRow(AssetType.Stage)]
    [DataRow(AssetType.Car)]
    public async Task ReindexingStockContentKeepsOneListEntryAndPreservesItsSettings(AssetType type)
    {
        using var factory = new ArchiveAppFactory();
        var (client, _) = await SignedInClient(factory, "revisionadmin", UserRole.Admin);
        using var admin = client;
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ArchiveDbContext>();
        var storage = scope.ServiceProvider.GetRequiredService<FileStorage>();
        const string gameId = "nfm2/versioned-stage";
        var original = await storage.PutAsync(new byte[] { 1, 2 }, default);
        var second = await storage.PutAsync(new byte[] { 2, 1 }, default);
        var latestBytes = new byte[] { 2, 3 };
        var latest = StockCatalog.HashOf(latestBytes);
        await File.WriteAllBytesAsync(Path.Combine(storage.Root, latest), latestBytes);
        foreach (var package in new[] { original, second })
            db.StockAssets.Add(new StockAsset
            {
                ContentHash = package.Hash, GameId = gameId, Name = "Versioned stage", Type = type,
                StoragePath = package.RelativePath, SizeBytes = package.Size
            });

        var list = new AssetList
        {
            PublicId = "versioned-stage-list", Name = "Stage list", Kind = type, IsPublic = true
        };
        var earliest = new AssetListEntry
        {
            StockHash = original.Hash, Position = 2, LapCount = 4, DisableSpecialStageProperties = true
        };
        list.Entries.Add(earliest);
        list.Entries.Add(new AssetListEntry { StockHash = second.Hash, Position = 3 });
        db.AssetLists.Add(list);
        await db.SaveChangesAsync();

        var manifest = new[] { new StockListing(gameId, (AssetKind)type, "Versioned stage", latest) };
        Assert.AreEqual(1, await StockAssetIndex.ImportAsync(db, storage, storage.Root, manifest, default));
        Assert.AreEqual(0, await StockAssetIndex.ImportAsync(db, storage, storage.Root, manifest, default));
        var current = await db.StockAssets.SelectableStock().SingleAsync();
        Assert.AreEqual(latest, current.ContentHash);
        Assert.AreEqual(3, await db.StockAssets.CountAsync());
        Assert.IsTrue(storage.Exists(original.RelativePath));

        using var addOld = await admin.PutAsync($"/api/lists/{list.PublicId}/stock/{original.Hash}", null);
        Assert.AreEqual(HttpStatusCode.OK, addOld.StatusCode);
        var entry = await db.AssetListEntries.AsNoTracking().SingleAsync();
        Assert.AreEqual(earliest.Id, entry.Id);
        Assert.AreEqual(2, entry.Position);
        Assert.AreEqual(latest, entry.StockHash);
        Assert.AreEqual(4, entry.LapCount);
        Assert.IsTrue(entry.DisableSpecialStageProperties);
    }

    [TestMethod]
    [DataRow(UserRole.Admin)]
    [DataRow(UserRole.Moderator)]
    [DataRow(UserRole.User)]
    public async Task RetiredStages_CanBeRemovedByModeratorsAndAdmins(UserRole role)
    {
        using var factory = new ArchiveAppFactory();
        using var browser = Browser(factory);
        var login = await browser.GetStringAsync("/account/login?flow=register");
        using var registration = await browser.PostAsync(
            "/account/login?handler=Register",
            new FormUrlEncodedContent(
                new Dictionary<string, string>
            {
                ["Username"] = "cataloguser", ["RegisterPassword"] = "password123",
                ["cf-turnstile-response"] = ArchiveAppFactory.Challenge("register"),
                ["__RequestVerificationToken"] = ExtractAntiforgery(login)
            }
            )
        );
        Assert.AreEqual(HttpStatusCode.Redirect, registration.StatusCode);

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ArchiveDbContext>();
        var storage = scope.ServiceProvider.GetRequiredService<FileStorage>();
        var actor = await db.Users.SingleAsync();
        actor.Role = role;
        var retired = await storage.PutAsync(new byte[] { 1, 3 }, CancellationToken.None);
        var current = await storage.PutAsync(new byte[] { 3, 1 }, CancellationToken.None);
        db.StockAssets.AddRange(
            new StockAsset
            {
                ContentHash = retired.Hash, GameId = "custom/retired", Name = "Retired stage", Type = AssetType.Stage,
                StoragePath = retired.RelativePath
            },
            new StockAsset
            {
                ContentHash = current.Hash, GameId = "nfm1/current", Name = "Current stage", Type = AssetType.Stage,
                StoragePath = current.RelativePath
            }
        );
        var list = new AssetList { PublicId = "retired-stage-test", Name = "Mixed stages", IsPublic = true };
        list.Entries.Add(new AssetListEntry { StockHash = retired.Hash, Position = 0 });
        list.Entries.Add(new AssetListEntry { StockHash = current.Hash, Position = 1 });
        db.AssetLists.Add(list);
        db.Assets.Add(new Asset
        {
            Name = "Shared upload", ContentHash = retired.Hash, Type = AssetType.Stage,
            OwnerId = actor.Id, StoragePath = retired.RelativePath
        });
        await db.SaveChangesAsync();
        await StockAssetIndex.ImportAsync(
            db,
            storage,
            AppContext.BaseDirectory,
            [],
            CancellationToken.None,
            new HashSet<string> { "nfm1/current" }
        );

        const string url = "/moderation/stock-stages";
        using var page = await browser.GetAsync(url);

        if (role == UserRole.User)
        {
            Assert.AreEqual(HttpStatusCode.NotFound, page.StatusCode);
            Assert.AreEqual(2, await db.StockAssets.CountAsync());

            return;
        }

        Assert.AreEqual(HttpStatusCode.OK, page.StatusCode);
        var html = await page.Content.ReadAsStringAsync();
        StringAssert.Contains(html, "Retired stage");
        Assert.IsFalse(html.Contains("Current stage", StringComparison.Ordinal));
        var token = ExtractAntiforgery(html);

        Task<HttpResponseMessage> RemoveAsync(string hash) => browser.PostAsync(
            url + "?handler=Delete",
            new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["hash"] = hash, ["__RequestVerificationToken"] = token
            })
        );

        using var refused = await RemoveAsync(current.Hash);
        Assert.AreEqual(HttpStatusCode.NotFound, refused.StatusCode);
        using var removed = await RemoveAsync(retired.Hash);
        Assert.AreEqual(HttpStatusCode.Redirect, removed.StatusCode);
        Assert.AreEqual(current.Hash, (await db.StockAssets.AsNoTracking().SingleAsync()).ContentHash);
        Assert.AreEqual(current.Hash, (await db.AssetListEntries.AsNoTracking().SingleAsync()).StockHash);
        Assert.IsTrue(storage.Exists(retired.RelativePath), "The upload still shares the retired stage's package.");
    }

    [TestMethod]
    public async Task Upgrade_PreservesExistingAssetAndListMembership()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<ArchiveDbContext>().UseSqlite(connection).Options;
        await using var db = new ArchiveDbContext(options);
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync("20261130120000_StockAssetIndex");
        await db.Database.ExecuteSqlRawAsync(
            """
            INSERT INTO Assets (Id, Type, Name, ContentHash, StoragePath, SizeBytes,
                IsPublic, IsTakedown, IsValidated, ReviewStatus, CreatedAt, DownloadCount)
            VALUES (8, 0, 'Existing car', 'original-hash', 'original-path', 120,
                1, 0, 1, 2, '2026-01-01T00:00:00+00:00', 5);
            INSERT INTO AssetLists (Id, PublicId, Name, Kind, IsPublic, CreatedAt, UpdatedAt)
            VALUES (9, 'original-list', 'Existing list', 0, 1,
                '2026-01-01T00:00:00+00:00', '2026-01-01T00:00:00+00:00');
            INSERT INTO AssetListEntries (ListId, AssetId, Position) VALUES (9, 8, 2);
            INSERT INTO Assets (Id, Type, Name, StockId, ContentHash, StoragePath, SizeBytes,
                IsPublic, IsTakedown, IsValidated, ReviewStatus, CreatedAt, DownloadCount)
            VALUES (10, 0, 'Stock car', 'nfmm/test', 'stock-hash', 'stock-path', 120,
                1, 0, 1, 2, '2026-01-01T00:00:00+00:00', 0);
            INSERT INTO AssetListEntries (ListId, AssetId, Position) VALUES (9, 10, 3);
            """
        );

        await migrator.MigrateAsync();

        var members = await db.AssetListEntries.Include(entry => entry.Asset).Include(entry => entry.StockAsset)
            .Include(entry => entry.List).OrderBy(entry => entry.Position).ToArrayAsync();
        Assert.HasCount(2, members);
        var member = members[0];
        Assert.AreEqual("original-list", member.List.PublicId);
        Assert.AreEqual(2, member.Position);
        Assert.AreEqual(8, member.Asset!.Id);
        Assert.AreEqual("original-hash", member.Asset.ContentHash);
        Assert.AreEqual("original-path", member.Asset.StoragePath);
        Assert.AreEqual(5, member.Asset.DownloadCount);
        Assert.IsNull(member.StockHash);
        Assert.IsNull(members[1].AssetId);
        Assert.AreEqual(3, members[1].Position);
        Assert.AreEqual("nfmm/test", members[1].StockAsset!.GameId);
        Assert.IsTrue(members.All(entry => entry.LapCount is null && !entry.DisableSpecialStageProperties));
        Assert.AreEqual(1, await db.Assets.CountAsync());
    }

    [TestMethod]
    public async Task PublicLists_HideDraftsAndUnlistedAssets()
    {
        using var factory = new ArchiveAppFactory();
        var (admin, _) = await SignedInClient(factory, "listadmin", UserRole.Admin);
        var listed = await SeedAssetAsync(factory, "Listed car");
        var hidden = await SeedAssetAsync(factory, "Hidden car", isPublic: false);

        var published = await CreateListAsync(admin, "Elo cars");
        var publishedId = published.GetProperty("publicId").GetString()!;

        var draft = await CreateListAsync(admin, "Draft cars", isPublic: false);
        var draftId = draft.GetProperty("publicId").GetString()!;

        Assert.AreEqual(
            HttpStatusCode.BadRequest,
            (await admin.PutAsync($"/api/lists/{publishedId}/assets/{hidden}", null)).StatusCode,
            "A list must not expose an asset the public archive does not list."
        );
        Assert.AreEqual(
            HttpStatusCode.OK,
            (await admin.PutAsync($"/api/lists/{publishedId}/assets/{listed}", null)).StatusCode
        );

        using var anonymous = factory.CreateClient();
        var index = await anonymous.GetFromJsonAsync<JsonElement>("/api/lists");
        var items = index.GetProperty("items").EnumerateArray().ToArray();
        Assert.AreEqual(1, items.Length);
        Assert.AreEqual(publishedId, items[0].GetProperty("publicId").GetString());
        Assert.AreEqual(1, items[0].GetProperty("count").GetInt32());

        Assert.AreEqual(HttpStatusCode.NotFound, (await anonymous.GetAsync($"/api/lists/{draftId}")).StatusCode);

        var detail = await anonymous.GetFromJsonAsync<JsonElement>($"/api/lists/{publishedId}");
        var members = detail.GetProperty("items").EnumerateArray().ToArray();
        Assert.AreEqual(1, members.Length);
        Assert.AreEqual(Hash('a'), members[0].GetProperty("contentHash").GetString());
    }

    [TestMethod]
    public async Task AdminSurface_RequiresAnAdministrator()
    {
        using var factory = new ArchiveAppFactory();
        using var anonymous = factory.CreateClient();
        var (user, _) = await SignedInClient(factory, "ordinary");

        var body = new { name = "Sneaky", description = (string?)null, kind = (string?)null, isPublic = true };

        Assert.AreEqual(
            HttpStatusCode.Unauthorized,
            (await anonymous.PostAsJsonAsync("/api/lists", body)).StatusCode
        );
        Assert.AreEqual(
            HttpStatusCode.Forbidden,
            (await user.PostAsJsonAsync("/api/lists", body)).StatusCode
        );
    }

    [TestMethod]
    public async Task ListKind_RefusesMembersOfAnotherKind()
    {
        using var factory = new ArchiveAppFactory();
        var (admin, _) = await SignedInClient(factory, "kindadmin", UserRole.Admin);
        var stage = await SeedAssetAsync(factory, "A stage", AssetType.Stage);
        var list = await CreateListAsync(admin, "Car pool");
        var id = list.GetProperty("publicId").GetString()!;

        var response = await admin.PutAsync($"/api/lists/{id}/assets/{stage}", null);

        Assert.AreEqual(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [TestMethod]
    public async Task Members_KeepCuratedOrder_AndCanBeRemoved()
    {
        using var factory = new ArchiveAppFactory();
        var (admin, _) = await SignedInClient(factory, "orderadmin", UserRole.Admin);
        var first = await SeedAssetAsync(factory, "First car");
        var second = await SeedAssetAsync(factory, "Second car");
        var list = await CreateListAsync(admin, "Ordered");
        var id = list.GetProperty("publicId").GetString()!;

        Assert.AreEqual(HttpStatusCode.OK, (await admin.PutAsync($"/api/lists/{id}/assets/{first}", null)).StatusCode);
        Assert.AreEqual(HttpStatusCode.OK, (await admin.PutAsync($"/api/lists/{id}/assets/{second}", null)).StatusCode);

        using var anonymous = factory.CreateClient();
        var detail = await anonymous.GetFromJsonAsync<JsonElement>($"/api/lists/{id}");
        var names = detail.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("name").GetString()).ToArray();
        CollectionAssert.AreEqual(new[] { "First car", "Second car" }, names);

        Assert.AreEqual(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/lists/{id}/assets/{first}")).StatusCode);

        detail = await anonymous.GetFromJsonAsync<JsonElement>($"/api/lists/{id}");
        names = [.. detail.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("name").GetString())];
        CollectionAssert.AreEqual(new[] { "Second car" }, names);
    }

    [TestMethod]
    public async Task StageSettings_AreScopedToOneListAndAvailableToPlaylistClients()
    {
        using var factory = new ArchiveAppFactory();
        var (admin, _) = await SignedInClient(factory, "stagepooladmin", UserRole.Admin);
        using var anonymous = factory.CreateClient();
        var bytes = StockCatalog.PackageStage("Brace for Impact", StageLoader.FromLines("course", ["nlaps(6)", "dam(2)"]));
        var storage = factory.Services.GetRequiredService<FileStorage>();
        var stored = await storage.PutAsync(bytes, default);
        var stage = await SeedAssetAsync(factory, "Brace for Impact", AssetType.Stage, hash: stored.Hash);
        var car = await SeedAssetAsync(factory, "Mixed list car");
        var list = await CreateListAsync(admin, "Elo 2v2", kind: null);
        var otherList = await CreateListAsync(admin, "Elo 3v3", "Stage");
        var listId = list.GetProperty("publicId").GetString()!;
        var otherId = otherList.GetProperty("publicId").GetString()!;
        var stageRoute = $"/api/lists/{listId}/assets/{stage}";
        var carRoute = $"/api/lists/{listId}/assets/{car}";

        Assert.AreEqual(HttpStatusCode.OK, (await admin.PutAsync(stageRoute, null)).StatusCode);
        Assert.AreEqual(HttpStatusCode.OK, (await admin.PutAsync(carRoute, null)).StatusCode);
        Assert.AreEqual(HttpStatusCode.OK, (await admin.PutAsync($"/api/lists/{otherId}/assets/{stage}", null)).StatusCode);
        var stageSettingsRoute = stageRoute + "/stage-settings";
        var settings = new { lapCount = 4, disableSpecialStageProperties = true };
        Assert.AreEqual(HttpStatusCode.Unauthorized, (await anonymous.PutAsJsonAsync(stageSettingsRoute, settings)).StatusCode);
        Assert.AreEqual(
            HttpStatusCode.BadRequest,
            (await admin.PutAsJsonAsync(carRoute + "/stage-settings", settings)).StatusCode
        );
        Assert.AreEqual(HttpStatusCode.NoContent, (await admin.PutAsJsonAsync(stageSettingsRoute, settings)).StatusCode);
        Assert.AreEqual(
            HttpStatusCode.BadRequest,
            (await admin.PutAsJsonAsync(stageSettingsRoute, new { lapCount = 0 })).StatusCode
        );
        Assert.AreEqual(
            HttpStatusCode.BadRequest,
            (await admin.PutAsJsonAsync(stageSettingsRoute, new { lapCount = 256 })).StatusCode
        );

        using var archive = new ArchiveContentClient(anonymous.BaseAddress!.ToString(), anonymous);
        var entry = (await archive.ListAssetsAsync(listId, default)).Single(item => item.Id == stage);
        Assert.AreEqual(4, entry.LapCount);
        Assert.IsTrue(entry.DisableSpecialStageProperties);
        var reference = (await archive.ListsAsync(null, true, default)).Single(item => item.PublicId == listId)
            .Members!.Single(member => member.ContentHash == stored.Hash);
        Assert.AreEqual(new ArchiveListReference(stored.Hash, null, 4, true), reference);
        var otherEntry = (await archive.ListAssetsAsync(otherId, default)).Single();
        Assert.IsNull(otherEntry.LapCount);
        Assert.IsFalse(otherEntry.DisableSpecialStageProperties);

        var page = await anonymous.GetStringAsync($"/lists/{listId}");
        StringAssert.Contains(page, "4 laps");
        StringAssert.Contains(page, "Special properties disabled");
        CollectionAssert.AreEqual(bytes, await anonymous.GetByteArrayAsync($"/assets/{stored.Hash}"));

        var reset = await admin.PutAsJsonAsync(
            stageSettingsRoute,
            new
            {
                lapCount = (int?)null, disableSpecialStageProperties = true
            }
        );
        Assert.AreEqual(HttpStatusCode.NoContent, reset.StatusCode);
        entry = (await archive.ListAssetsAsync(listId, default)).Single(item => item.Id == stage);
        Assert.IsNull(entry.LapCount);
        Assert.IsTrue(entry.DisableSpecialStageProperties);
    }

    [TestMethod]
    public async Task AssetPage_ShowsThePublishedListsItBelongsTo()
    {
        using var factory = new ArchiveAppFactory();
        var (admin, _) = await SignedInClient(factory, "membershipadmin", UserRole.Admin);
        var asset = await SeedAssetAsync(factory, "Pooled car");
        var list = await CreateListAsync(admin, "Elo Class A");
        var id = list.GetProperty("publicId").GetString()!;
        await admin.PutAsync($"/api/lists/{id}/assets/{asset}", null);

        using var anonymous = factory.CreateClient();
        var html = await anonymous.GetStringAsync($"/asset/{asset}");

        StringAssert.Contains(html, "Part of");
        StringAssert.Contains(html, "Elo Class A");
        StringAssert.Contains(html, $"/lists/{id}");
    }

    [TestMethod]
    public async Task AdminPage_RejectsNonAdministrators()
    {
        using var factory = new ArchiveAppFactory();
        using var browser = Browser(factory);

        var page = await browser.GetAsync("/account/login?flow=register");
        var token = ExtractAntiforgery(await page.Content.ReadAsStringAsync());
        await browser.PostAsync(
            "/account/login?handler=Register",
            new FormUrlEncodedContent(
                new Dictionary<string, string>
                {
                    ["Username"] = "pageuser", ["RegisterPassword"] = "password123",
                    ["cf-turnstile-response"] = ArchiveAppFactory.Challenge("register"),
                    ["__RequestVerificationToken"] = token
                }
            )
        );

        Assert.AreEqual(HttpStatusCode.NotFound, (await browser.GetAsync("/admin/lists")).StatusCode);
    }

    [TestMethod]
    public async Task AdminPage_CreatesAListAndOpensItsEditor()
    {
        using var factory = new ArchiveAppFactory();
        using var browser = Browser(factory);

        var login = await browser.GetAsync("/account/login?flow=register");
        var loginToken = ExtractAntiforgery(await login.Content.ReadAsStringAsync());
        await browser.PostAsync(
            "/account/login?handler=Register",
            new FormUrlEncodedContent(
                new Dictionary<string, string>
                {
                    ["Username"] = "pageadmin", ["RegisterPassword"] = "password123",
                    ["cf-turnstile-response"] = ArchiveAppFactory.Challenge("register"),
                    ["__RequestVerificationToken"] = loginToken
                }
            )
        );

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ArchiveDbContext>();
            db.Users.Single(user => user.UsernameNormalized == "pageadmin").Role = UserRole.Admin;
            await db.SaveChangesAsync();
        }

        var adminPage = await browser.GetAsync("/admin/lists");
        Assert.AreEqual(HttpStatusCode.OK, adminPage.StatusCode);
        var adminToken = ExtractAntiforgery(await adminPage.Content.ReadAsStringAsync());

        var create = await browser.PostAsync(
            "/admin/lists?handler=Create",
            new FormUrlEncodedContent(
                new Dictionary<string, string>
                {
                    ["Name"] = "Page stages", ["Kind"] = "Stage", ["IsPublic"] = "true",
                    ["__RequestVerificationToken"] = adminToken
                }
            )
        );

        Assert.AreEqual(HttpStatusCode.Redirect, create.StatusCode);
        var edit = await browser.GetAsync(create.Headers.Location!.ToString());
        Assert.AreEqual(HttpStatusCode.OK, edit.StatusCode);

        var html = await edit.Content.ReadAsStringAsync();
        StringAssert.Contains(html, "Page stages");
        StringAssert.Contains(html, "list:");

        var stockHash = Hash('a');
        using var stockScope = factory.Services.CreateScope();
        var stockDb = stockScope.ServiceProvider.GetRequiredService<ArchiveDbContext>();
        stockDb.StockAssets.AddRange(Enumerable.Range(0, 31).Select(index => new StockAsset
        {
            ContentHash = $"{index:x64}", GameId = $"early/stage{index}", Name = $"Earlier stage {index}",
            Type = AssetType.Stage, StoragePath = "stock-test", SizeBytes = 1
        }));
        stockDb.StockAssets.AddRange(
            new StockAsset
            {
                ContentHash = stockHash, GameId = "nfm1/pagestage", Name = "Stock page stage",
                Type = AssetType.Stage, StoragePath = "stock-test", SizeBytes = 1
            },
            new StockAsset
            {
                ContentHash = Hash('b'), GameId = "nfm2/pagestage", Name = "Stock page stage",
                Type = AssetType.Stage, StoragePath = "stock-test", SizeBytes = 1
            }
        );
        await stockDb.SaveChangesAsync();

        var editorPath = create.Headers.Location!.ToString();
        var allCandidates = await browser.GetStringAsync(editorPath);
        StringAssert.Contains(allCandidates, "Stock page stage");
        var candidateHtml = await browser.GetStringAsync(editorPath + "?source=stock&query=pagestage");
        StringAssert.Contains(candidateHtml, "title=\"nfm1/pagestage\">nfm1</span>");
        StringAssert.Contains(candidateHtml, "title=\"nfm2/pagestage\">nfm2</span>");
        var add = await browser.PostAsync(
            editorPath + "?handler=Add",
            new FormUrlEncodedContent(
                new Dictionary<string, string>
            {
                ["stockHash"] = stockHash, ["source"] = "stock", ["assetId"] = "",
                ["__RequestVerificationToken"] = ExtractAntiforgery(candidateHtml)
            }
            )
        );
        Assert.AreEqual(HttpStatusCode.Redirect, add.StatusCode);
        var entry = await stockDb.AssetListEntries.AsNoTracking().SingleAsync();
        Assert.AreEqual(stockHash, entry.StockHash);
        Assert.IsNull(entry.AssetId);

        var memberHtml = await browser.GetStringAsync(editorPath);
        StringAssert.Contains(memberHtml, "title=\"nfm1/pagestage\">nfm1</span>");
        var settings = await browser.PostAsync(
            editorPath + "?handler=StageSettings",
            new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["entryId"] = entry.Id.ToString(), ["lapCount"] = "2", ["disableSpecialStageProperties"] = "true",
                ["__RequestVerificationToken"] = ExtractAntiforgery(memberHtml)
            })
        );
        Assert.AreEqual(HttpStatusCode.Redirect, settings.StatusCode);
        var configured = await stockDb.AssetListEntries.AsNoTracking().SingleAsync();
        Assert.AreEqual(2, configured.LapCount);
        Assert.IsTrue(configured.DisableSpecialStageProperties);

        var reset = await browser.PostAsync(
            editorPath + "?handler=StageSettings",
            new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["entryId"] = entry.Id.ToString(), ["lapCount"] = "",
                ["__RequestVerificationToken"] = ExtractAntiforgery(memberHtml)
            })
        );
        Assert.AreEqual(HttpStatusCode.Redirect, reset.StatusCode);
        configured = await stockDb.AssetListEntries.AsNoTracking().SingleAsync();
        Assert.IsNull(configured.LapCount);
        Assert.IsFalse(configured.DisableSpecialStageProperties);

        var remove = await browser.PostAsync(
            editorPath + "?handler=Remove",
            new FormUrlEncodedContent(
                new Dictionary<string, string>
            {
                ["entryId"] = entry.Id.ToString(), ["__RequestVerificationToken"] = ExtractAntiforgery(memberHtml)
            }
            )
        );
        Assert.AreEqual(HttpStatusCode.Redirect, remove.StatusCode);
        Assert.IsFalse(await stockDb.AssetListEntries.AnyAsync());
        Assert.IsTrue(await stockDb.StockAssets.AnyAsync());
    }

    [TestMethod]
    public async Task AdminPage_ReordersMembersByArrowAndDrop()
    {
        using var factory = new ArchiveAppFactory();
        var (client, _) = await SignedInClient(factory, "reorderadmin", UserRole.Admin);
        using var admin = client;
        var list = await CreateListAsync(admin, "Reorder cars");
        var listId = list.GetProperty("publicId").GetString();

        foreach (var name in new[] { "One", "Two", "Three", "Four" })
        {
            var assetId = await SeedAssetAsync(factory, name);
            using var add = await admin.PutAsync($"/api/lists/{listId}/assets/{assetId}", null);
            add.EnsureSuccessStatusCode();
        }

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ArchiveDbContext>();
        var entries = db.AssetListEntries.Where(entry => entry.List.PublicId == listId).OrderBy(entry => entry.Position);
        var ids = await entries.Select(entry => entry.Id).ToArrayAsync();
        var path = $"/admin/lists/{listId}";
        var html = await admin.GetStringAsync(path);
        var token = ExtractAntiforgery(html);
        StringAssert.Contains(html, "data-list-grip");
        StringAssert.Contains(html, "data-list-move");

        await AssertMoveAsync(new() { ["entryId"] = ids[1].ToString(), ["delta"] = "-1" }, [ids[1], ids[0], ids[2], ids[3]]);
        await AssertMoveAsync(
            new() { ["entryId"] = ids[1].ToString(), ["anchorId"] = ids[3].ToString(), ["after"] = "true" },
            [ids[0], ids[2], ids[3], ids[1]]
        );
        await AssertMoveAsync(
            new() { ["entryId"] = ids[1].ToString(), ["anchorId"] = ids[2].ToString(), ["after"] = "false" },
            [ids[0], ids[1], ids[2], ids[3]]
        );

        async Task AssertMoveAsync(Dictionary<string, string> fields, int[] expected)
        {
            fields["__RequestVerificationToken"] = token;
            using var request = new HttpRequestMessage(HttpMethod.Post, path + "?handler=Move");
            request.Content = new FormUrlEncodedContent(fields);
            request.Headers.Accept.ParseAdd("application/json");
            using var response = await admin.SendAsync(request);
            Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, await response.Content.ReadAsStringAsync());
            CollectionAssert.AreEqual(expected, await response.Content.ReadFromJsonAsync<int[]>());
            CollectionAssert.AreEqual(expected, await entries.Select(entry => entry.Id).ToArrayAsync());
        }
    }

    [TestMethod]
    public async Task PublishedListPage_RendersHtmlRatherThanTheJsonApi()
    {
        using var factory = new ArchiveAppFactory();
        var (admin, _) = await SignedInClient(factory, "pageviewadmin", UserRole.Admin);
        var asset = await SeedAssetAsync(factory, "Viewed car");
        var list = await CreateListAsync(admin, "Elo Class S");
        var id = list.GetProperty("publicId").GetString()!;
        await admin.PutAsync($"/api/lists/{id}/assets/{asset}", null);

        using var anonymous = factory.CreateClient();

        foreach (var url in new[] { "/lists", $"/lists/{id}" })
        {
            var response = await anonymous.GetAsync(url);
            Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, url);
            Assert.AreEqual("text/html", response.Content.Headers.ContentType?.MediaType, url);
        }

        var html = await anonymous.GetStringAsync($"/lists/{id}");
        StringAssert.Contains(html, "Elo Class S");
        StringAssert.Contains(html, "Viewed car");
    }

    private static string ExtractAntiforgery(string html)
    {
        var match = System.Text.RegularExpressions.Regex.Match(
            html,
            "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\""
        );
        Assert.IsTrue(match.Success, "No antiforgery token in the page.");

        return match.Groups[1].Value;
    }
}
