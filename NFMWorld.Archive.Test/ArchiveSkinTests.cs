using System.Buffers;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NFMWorld.Archive.Data;
using NFMWorld.Archive.Pages;
using NFMWorldLibrary.Content;
using NFMWorldLibrary.Cosmetics;
using NFMWorldLibrary.Multiplayer;
using NFMWorldLibrary.Rad;
using NFMWorldLibrary.Radpack;

namespace NFMWorld.Archive.Test;

/// <summary>
/// Uploaded skins follow the wheel pipeline: a validated Skin asset is a separate step from the
/// administrator's cosmetic item, and the item targets one car through the existing
/// <c>carId|archive/&lt;hash&gt;</c> identifier.
/// </summary>
[TestClass]
public class ArchiveSkinTests
{
    private const string StockCarId = "nfmm/2000tornados";
    private const string StockCarName = "Tornado Shark";

    private static string Hash(char c) => new(c, 64);

    private static string SkinRadPath => Path.Combine(
        AppContext.BaseDirectory,
        "data",
        "models",
        "skins",
        "nfm1",
        "2000tornados.rad"
    );

    private static byte[] SkinPackage(string? radText = null)
    {
        var rad = radText is null
            ? RadParser.ParseRad(File.ReadAllText(SkinRadPath), "2000tornados")
            : RadParser.ParseRad(radText, "skin");
        var writer = new ArrayBufferWriter<byte>();

        RadpackSerializer.Serialize(
            new RadpackRad3d
            {
                Metadata = new RadpackMetadata
                {
                    Name = "Tornado skin",
                    CreationDate = DateTimeOffset.UnixEpoch,
                    Type = RadpackType.Skin
                },
                Rad = rad
            },
            writer
        );

        return [.. writer.WrittenSpan];
    }

    private static async Task<(HttpClient Client, string Token)> SignedInAsync(
        ArchiveAppFactory factory,
        string username = "artist"
    )
    {
        var client = factory.CreateClient();
        var register = await client.PostAsJsonAsync("/auth/register", ArchiveAppFactory.Registration(username));
        var token = (await register.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("token").GetString()!;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        return (client, token);
    }

    private static async Task PromoteAsync(ArchiveAppFactory factory, string username, UserRole role)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ArchiveDbContext>();
        await db.Users.Where(user => user.UsernameNormalized == username)
            .ExecuteUpdateAsync(set => set.SetProperty(user => user.Role, role));
    }

    private static async Task<HttpResponseMessage> UploadAsync(
        HttpClient client,
        byte[] bytes,
        string fileName,
        string name,
        string type
    )
    {
        using var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(bytes);
        file.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        form.Add(file, "file", fileName);
        form.Add(new StringContent(name), "name");
        form.Add(new StringContent("published from a test"), "description");
        form.Add(new StringContent(type), "type");

        return await client.PostAsync("/assets/upload", form);
    }

    private static async Task SeedStockCarAsync(
        ArchiveAppFactory factory,
        string hash = "cccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccc"
    )
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ArchiveDbContext>();
        db.StockAssets.Add(
            new StockAsset
            {
                ContentHash = hash,
                GameId = StockCarId,
                Name = StockCarName,
                Type = AssetType.Car,
                StoragePath = "x"
            }
        );
        await db.SaveChangesAsync();
    }

    private static async Task<int> SeedAssetAsync(
        ArchiveAppFactory factory,
        string hash,
        AssetType type = AssetType.Skin,
        string name = "Custom Skin",
        bool validated = true,
        bool takedown = false,
        AssetReviewStatus review = AssetReviewStatus.Verified,
        string storagePath = "x"
    )
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ArchiveDbContext>();
        var asset = new Asset
        {
            Type = type,
            Name = name,
            ContentHash = hash,
            StoragePath = storagePath,
            SizeBytes = 10,
            IsPublic = true,
            IsValidated = validated,
            IsTakedown = takedown,
            ReviewStatus = review
        };
        db.Assets.Add(asset);
        await db.SaveChangesAsync();

        return asset.Id;
    }

    private static CosmeticForm SkinForm(string value) => new()
    {
        Name = "Custom Tornado",
        Kind = CosmeticKind.Skin,
        Value = value,
        Rarity = nameof(ItemRarity.Rare),
        Source = CosmeticSource.Drop,
        Enabled = true
    };

    private static async Task<(string? Error, CosmeticDefinition Item)> ApplyAsync(
        ArchiveAppFactory factory,
        CosmeticForm form
    )
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ArchiveDbContext>();
        var item = new CosmeticDefinition { Name = "" };
        var error = await form.ApplyAsync(item, db, CancellationToken.None);

        return (error, item);
    }

    [TestMethod]
    public async Task Upload_WithTheRealValidator_StoresASkinRadpackAsPendingSkin()
    {
        if (ArchiveAppFactory.ValidatorPath is null)
            Assert.Inconclusive("The validator executable was not built beside the tests.");

        using var factory = new ArchiveAppFactory();
        var (client, _) = await SignedInAsync(factory);
        var bytes = SkinPackage();
        var hash = ContentHashes.OfAsset(bytes);

        var response = await UploadAsync(client, bytes, "skin.radpack", "Tornado skin", "Skin");
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, await response.Content.ReadAsStringAsync());

        var asset = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("asset");
        Assert.AreEqual(hash, asset.GetProperty("contentHash").GetString());
        Assert.AreEqual("Skin", asset.GetProperty("type").GetString());
        Assert.AreEqual("Pending", asset.GetProperty("reviewStatus").GetString());
        Assert.AreEqual(HttpStatusCode.NotFound, (await client.GetAsync($"/assets/meta/{hash}")).StatusCode);
    }

    [TestMethod]
    public async Task Upload_WithTheRealValidator_AcceptsALegacyRadSkin()
    {
        if (ArchiveAppFactory.ValidatorPath is null)
            Assert.Inconclusive("The validator executable was not built beside the tests.");

        using var factory = new ArchiveAppFactory();
        var (client, _) = await SignedInAsync(factory);

        var response = await UploadAsync(client, File.ReadAllBytes(SkinRadPath), "legacy.rad", "legacy skin", "Skin");
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, await response.Content.ReadAsStringAsync());
        Assert.AreEqual(
            "Skin",
            (await response.Content.ReadFromJsonAsync<JsonElement>())
                .GetProperty("asset").GetProperty("type").GetString()
        );
    }

    [TestMethod]
    public async Task Upload_WithTheRealValidator_RejectsASkinWithoutPolygons()
    {
        if (ArchiveAppFactory.ValidatorPath is null)
            Assert.Inconclusive("The validator executable was not built beside the tests.");

        using var factory = new ArchiveAppFactory();
        var (client, _) = await SignedInAsync(factory);
        var bytes = SkinPackage(
            """
            name(Empty)
            w(-42,2,72,11,17,12)
            w(42,2,72,11,-17,12)
            w(-42,2,-84,0,17,12)
            w(42,2,-84,0,-17,12)
            """
        );

        var response = await UploadAsync(client, bytes, "empty.radpack", "empty skin", "Skin");
        Assert.AreEqual(HttpStatusCode.BadRequest, response.StatusCode, await response.Content.ReadAsStringAsync());
        StringAssert.Contains(
            (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString(),
            "at least one polygon"
        );
    }

    [TestMethod]
    public async Task CosmeticForm_ArchiveSkin_AcceptsValidatedUploadOnStockCar()
    {
        using var factory = new ArchiveAppFactory();
        await SeedStockCarAsync(factory);
        await SeedAssetAsync(factory, Hash('a'));
        var value = $"{StockCarId}|archive/{Hash('a')}";

        var (error, item) = await ApplyAsync(factory, SkinForm(value));

        Assert.IsNull(error);
        Assert.AreEqual(value, item.Value);
        Assert.AreEqual(CosmeticKind.Skin, item.Kind);

        // The car identity is normalized like every other skin value.
        (error, item) = await ApplyAsync(factory, SkinForm($"NFMM/2000tornados|archive/{Hash('a')}"));
        Assert.IsNull(error);
        Assert.AreEqual(value, item.Value);
    }

    [TestMethod]
    public async Task CosmeticForm_ArchiveSkin_AcceptsArchiveCarTarget()
    {
        using var factory = new ArchiveAppFactory();
        await SeedAssetAsync(factory, Hash('d'), AssetType.Car, "Uploaded Car");
        await SeedAssetAsync(factory, Hash('a'));
        var value = $"archive/{Hash('d')}|archive/{Hash('a')}";

        var (error, item) = await ApplyAsync(factory, SkinForm(value));

        Assert.IsNull(error);
        Assert.AreEqual(value, item.Value);
    }

    [TestMethod]
    public async Task CosmeticForm_ArchiveSkin_RejectsMissingTakedownOrWrongKindUpload()
    {
        using var factory = new ArchiveAppFactory();
        await SeedStockCarAsync(factory);
        await SeedAssetAsync(factory, Hash('a'));
        await SeedAssetAsync(factory, Hash('b'), takedown: true);
        await SeedAssetAsync(factory, Hash('e'), AssetType.Wheel, "Wheel");

        Assert.IsNotNull((await ApplyAsync(factory, SkinForm($"{StockCarId}|archive/{Hash('f')}"))).Error);
        Assert.IsNotNull((await ApplyAsync(factory, SkinForm($"{StockCarId}|archive/{Hash('b')}"))).Error);
        Assert.IsNotNull((await ApplyAsync(factory, SkinForm($"{StockCarId}|archive/{Hash('e')}"))).Error);
        Assert.IsNotNull((await ApplyAsync(factory, SkinForm(StockCarId))).Error);
        StringAssert.Contains(
            (await ApplyAsync(factory, SkinForm($"nfmm/not-a-car|archive/{Hash('a')}"))).Error,
            "stock car"
        );
    }

    [TestMethod]
    public async Task CosmeticForm_BundledSkin_RemainsAccepted()
    {
        using var factory = new ArchiveAppFactory();

        var (error, item) = await ApplyAsync(factory, SkinForm("nfmm/king|NFM 1"));

        Assert.IsNull(error);
        Assert.AreEqual("nfmm/king|NFM 1", item.Value);
    }

    [TestMethod]
    public async Task Options_OfferUploadedSkinsForStockCars_AlongsideBundledSkins()
    {
        using var factory = new ArchiveAppFactory();
        await SeedStockCarAsync(factory);
        await SeedAssetAsync(factory, Hash('a'), name: "Custom Skin");
        await SeedAssetAsync(factory, Hash('b'), name: "Hidden Skin", takedown: true);
        await SeedAssetAsync(factory, Hash('d'), name: "Unvalidated Skin", validated: false);
        await SeedAssetAsync(factory, Hash('e'), AssetType.Car, "Uploaded Car");

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ArchiveDbContext>();
        var options = await CosmeticFormOptions.LoadAsync(db, new ArchiveOptions(), CancellationToken.None);

        var uploaded = options.Values.Single(option =>
            option.Group == nameof(CosmeticKind.Skin)
            && option.Value == $"{StockCarId}|archive/{Hash('a')}"
        );
        StringAssert.Contains(uploaded.Label, "Custom Skin by unknown on Tornado Shark");
        Assert.IsTrue(
            options.Values.Any(option => option.Group == nameof(CosmeticKind.Skin)
                                         && option.Value == $"archive/{Hash('e')}|archive/{Hash('a')}"
            )
        );
        Assert.IsFalse(options.Values.Any(option => option.Value.Contains("archive/" + Hash('b'), StringComparison.Ordinal)));
        Assert.IsFalse(options.Values.Any(option => option.Value.Contains("archive/" + Hash('d'), StringComparison.Ordinal)));
        Assert.IsTrue(
            options.Values.Any(option => option.Group == nameof(CosmeticKind.Skin) && option.Value == "nfmm/king|NFM 1")
        );
        Assert.IsTrue(options.Cars.Any(car => car.Group == StockCarId));
        Assert.IsTrue(options.Cars.Any(car => car.Group == "archive/" + Hash('e')));
    }

    [TestMethod]
    public async Task AdminPage_ListsSkinUploadsAwaitingApproval_AndPrefillsCreateForm()
    {
        using var factory = new ArchiveAppFactory();
        factory.GamePreviewUrl = "https://play.example/preview";
        using var client = factory.CreateClient();
        var register = await client.PostAsJsonAsync("/auth/register", ArchiveAppFactory.Registration("boss"));
        var token = (await register.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("token").GetString();
        await PromoteAsync(factory, "boss", UserRole.Admin);
        await SeedStockCarAsync(factory);
        var skinId = await SeedAssetAsync(factory, Hash('a'), name: "Custom Skin");

        async Task<string> PageAsync(string query)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "/admin/cosmetics" + query);
            request.Headers.Add("Cookie", "nfmw_session=" + token);
            var response = await client.SendAsync(request);
            Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);

            return WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
        }

        var html = await PageAsync("?skin=" + skinId);
        StringAssert.Contains(html, "Skin uploads awaiting approval");
        StringAssert.Contains(html, $"/admin/cosmetics?skin={skinId}#create");
        StringAssert.Contains(html, "Custom Skin by unknown on Tornado Shark");
        StringAssert.Contains(html, "name=\"Form.Name\" value=\"Custom Skin\"");
        StringAssert.Contains(
            html,
            $"value=\"{StockCarId}|archive/{Hash('a')}\" selected=\"selected\""
        );
        StringAssert.Contains(html, "data-frame=\"https://play.example/preview/index.html?preview=cosmetic&archive=");

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ArchiveDbContext>();
            db.CosmeticItems.Add(
                new CosmeticDefinition
                {
                    Name = "Custom Tornado",
                    Kind = CosmeticKind.Skin,
                    Value = $"{StockCarId}|archive/{Hash('a')}",
                    Enabled = true
                }
            );
            await db.SaveChangesAsync();
        }

        var approved = await PageAsync("");
        Assert.IsFalse(approved.Contains($"/admin/cosmetics?skin={skinId}#create", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task SkinFile_IsForAdministratorsOnly()
    {
        using var factory = new ArchiveAppFactory();
        using var anonymous = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var hash = Hash('e');

        Assert.AreEqual(
            HttpStatusCode.Redirect,
            (await anonymous.GetAsync($"/admin/cosmetics?handler=Skin&hash={hash}")).StatusCode
        );

        var (player, playerToken) = await SignedInAsync(factory, "player");
        using var playerRequest = new HttpRequestMessage(HttpMethod.Get, $"/admin/cosmetics?handler=Skin&hash={hash}");
        playerRequest.Headers.Add("Cookie", "nfmw_session=" + playerToken);
        Assert.AreEqual(HttpStatusCode.NotFound, (await player.SendAsync(playerRequest)).StatusCode);

        var bytes = SkinPackage();
        string storedHash;

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ArchiveDbContext>();
            var storage = scope.ServiceProvider.GetRequiredService<FileStorage>();
            var stored = await storage.PutAsync(bytes, CancellationToken.None);
            storedHash = stored.Hash;
            db.Assets.Add(
                new Asset
                {
                    Type = AssetType.Skin,
                    Name = "Pending skin",
                    ContentHash = stored.Hash,
                    StoragePath = stored.RelativePath,
                    SizeBytes = stored.Size,
                    IsPublic = true,
                    IsValidated = true,
                    ReviewStatus = AssetReviewStatus.Pending
                }
            );
            await db.SaveChangesAsync();
        }

        var (admin, adminToken) = await SignedInAsync(factory, "boss");
        await PromoteAsync(factory, "boss", UserRole.Admin);
        using var adminRequest = new HttpRequestMessage(HttpMethod.Get, $"/admin/cosmetics?handler=Skin&hash={storedHash}");
        adminRequest.Headers.Add("Cookie", "nfmw_session=" + adminToken);
        using var served = await admin.SendAsync(adminRequest);
        Assert.AreEqual(HttpStatusCode.OK, served.StatusCode);
        CollectionAssert.AreEqual(bytes, await served.Content.ReadAsByteArrayAsync());
    }

    [TestMethod]
    public async Task ModerationReviewQueue_IncludesPendingSkinUpload()
    {
        using var factory = new ArchiveAppFactory();
        var (moderator, _) = await SignedInAsync(factory, "moderator");
        await PromoteAsync(factory, "moderator", UserRole.Moderator);

        var bytes = SkinPackage();
        string hash;
        int id;

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ArchiveDbContext>();
            var storage = scope.ServiceProvider.GetRequiredService<FileStorage>();
            var stored = await storage.PutAsync(bytes, CancellationToken.None);
            hash = stored.Hash;
            var asset = new Asset
            {
                Type = AssetType.Skin,
                Name = "Pending skin",
                ContentHash = stored.Hash,
                StoragePath = stored.RelativePath,
                SizeBytes = stored.Size,
                IsPublic = true,
                IsValidated = true,
                ReviewStatus = AssetReviewStatus.Pending
            };
            db.Assets.Add(asset);
            await db.SaveChangesAsync();
            id = asset.Id;
        }

        var page = await moderator.GetFromJsonAsync<JsonElement>("/moderation/asset-previews");
        var item = page.GetProperty("items").EnumerateArray()
            .Single(row => row.GetProperty("contentHash").GetString() == hash);
        Assert.AreEqual("Skin", item.GetProperty("type").GetString());
        Assert.AreEqual(id, item.GetProperty("id").GetInt32());
        CollectionAssert.AreEqual(bytes, await moderator.GetByteArrayAsync($"/moderation/asset-previews/{id}/{hash}"));
    }

    [TestMethod]
    public async Task UploadPage_OffersSkinType()
    {
        using var factory = new ArchiveAppFactory();
        var (client, token) = await SignedInAsync(factory);
        using var request = new HttpRequestMessage(HttpMethod.Get, "/upload");
        request.Headers.Add("Cookie", "nfmw_session=" + token);
        var response = await client.SendAsync(request);
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        StringAssert.Contains(await response.Content.ReadAsStringAsync(), "<option value=\"Skin\">Skin</option>");
    }

    [TestMethod]
    public void AssetPreview_MapsSkinToModel()
        => Assert.AreEqual("model", AssetPreview.Mode(AssetType.Skin));
}
