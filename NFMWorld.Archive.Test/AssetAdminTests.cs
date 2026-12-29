using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NFMWorld.Archive.Data;
using NFMWorldLibrary.Multiplayer;

namespace NFMWorld.Archive.Test;

/// <summary>
/// Administrator tools on an upload: ownership transfer, the content lock and the AI
/// declaration. The transfer and lock forms are website-only; the lock's delete and review
/// rules are enforced on the JSON API too, because that is what the game calls.
/// </summary>
[TestClass]
public class AssetAdminTests
{
    private static string Hash(char c) => new(c, 64);

    private static HttpClient Browser(ArchiveAppFactory factory) => factory.CreateClient(
        new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions
        {
            HandleCookies = true,
            AllowAutoRedirect = false
        }
    );

    private static async Task SignUpAsync(HttpClient client, string username)
    {
        var token = ExtractAntiforgery(await client.GetStringAsync("/account/login?flow=register"));
        await client.PostAsync(
            "/account/login?handler=Register",
            new FormUrlEncodedContent(
                new Dictionary<string, string>
                {
                    ["Username"] = username,
                    ["RegisterPassword"] = "password123",
                    ["cf-turnstile-response"] = ArchiveAppFactory.Challenge("register"),
                    ["__RequestVerificationToken"] = token
                }
            )
        );
    }

    private static async Task<(HttpClient Client, string Token)> BearerAsync(ArchiveAppFactory factory, string username)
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
        db.Users.Single(user => user.UsernameNormalized == username).Role = role;
        await db.SaveChangesAsync();
    }

    private static async Task<int> SeedAssetAsync(
        ArchiveAppFactory factory,
        string? owner,
        string hash,
        bool locked = false,
        bool ai = false
    )
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ArchiveDbContext>();
        int? ownerId = null;

        if (owner is not null)
            ownerId = db.Users.Single(user => user.UsernameNormalized == owner).Id;

        var asset = new Asset
        {
            OwnerId = ownerId,
            Type = AssetType.Stage,
            Name = "asset " + hash[..4],
            ContentHash = hash,
            StoragePath = $"{hash[..2]}/{hash}",
            SizeBytes = 10,
            IsPublic = true,
            IsValidated = true,
            ReviewStatus = AssetReviewStatus.Legacy,
            IsContentLocked = locked,
            IsAiGenerated = ai
        };
        db.Assets.Add(asset);
        await db.SaveChangesAsync();

        return asset.Id;
    }

    [TestMethod]
    public async Task Transfer_MovesOwnershipAndLogsIt()
    {
        using var factory = new ArchiveAppFactory();
        using var admin = Browser(factory);
        await SignUpAsync(admin, "boss");
        await PromoteAsync(factory, "boss", UserRole.Admin);
        using var owner = Browser(factory);
        await SignUpAsync(owner, "artist");
        using var successor = Browser(factory);
        await SignUpAsync(successor, "successor");

        var id = await SeedAssetAsync(factory, "artist", Hash('a'));
        var page = await admin.GetStringAsync($"/asset/{id}/edit");
        StringAssert.Contains(page, "Transfer ownership");

        var response = await admin.PostAsync(
            $"/asset/{id}/edit?handler=Transfer",
            new FormUrlEncodedContent(
                new Dictionary<string, string>
                {
                    ["TransferUsername"] = "successor",
                    ["__RequestVerificationToken"] = ExtractAntiforgery(page)
                }
            )
        );
        Assert.AreEqual(HttpStatusCode.Redirect, response.StatusCode);

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ArchiveDbContext>();
            var successorId = db.Users.Single(user => user.UsernameNormalized == "successor").Id;
            Assert.AreEqual(successorId, db.Assets.Single(asset => asset.Id == id).OwnerId);

            var action = db.ModerationActions.Single(row => row.Action == ModerationActionKind.TransferAsset);
            Assert.AreEqual(successorId, action.TargetUserId);
            Assert.AreEqual("boss", action.ActorName);
            StringAssert.Contains(action.Reason!, "artist");
        }

        // The public byline follows the new owner.
        var detail = await factory.CreateClient().GetStringAsync($"/asset/{id}");
        StringAssert.Contains(detail, "successor");
        Assert.IsFalse(detail.Contains("artist", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task Transfer_IsAdministratorsOnlyAndNeedsALiveTarget()
    {
        using var factory = new ArchiveAppFactory();
        using var owner = Browser(factory);
        await SignUpAsync(owner, "artist");
        using var admin = Browser(factory);
        await SignUpAsync(admin, "boss");
        await PromoteAsync(factory, "boss", UserRole.Admin);
        var id = await SeedAssetAsync(factory, "artist", Hash('a'));

        var ownerPage = await owner.GetStringAsync($"/asset/{id}/edit");
        Assert.IsFalse(ownerPage.Contains("Transfer ownership"));
        var refused = await owner.PostAsync(
            $"/asset/{id}/edit?handler=Transfer",
            new FormUrlEncodedContent(
                new Dictionary<string, string>
                {
                    ["TransferUsername"] = "boss",
                    ["__RequestVerificationToken"] = ExtractAntiforgery(ownerPage)
                }
            )
        );
        Assert.AreEqual(HttpStatusCode.OK, refused.StatusCode);
        StringAssert.Contains(await refused.Content.ReadAsStringAsync(), "Only an administrator");

        var adminPage = await admin.GetStringAsync($"/asset/{id}/edit");
        var unknown = await admin.PostAsync(
            $"/asset/{id}/edit?handler=Transfer",
            new FormUrlEncodedContent(
                new Dictionary<string, string>
                {
                    ["TransferUsername"] = "nobody",
                    ["__RequestVerificationToken"] = ExtractAntiforgery(adminPage)
                }
            )
        );
        Assert.AreEqual(HttpStatusCode.OK, unknown.StatusCode);
        StringAssert.Contains(await unknown.Content.ReadAsStringAsync(), "No account has that username");

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ArchiveDbContext>();
        Assert.AreEqual(
            "artist",
            db.Users.Single(user => user.Id == db.Assets.Single(a => a.Id == id).OwnerId)
                .Username
        );
    }

    [TestMethod]
    public async Task ContentLock_IsAnAdministratorToggleThatIsLogged()
    {
        using var factory = new ArchiveAppFactory();
        using var admin = Browser(factory);
        await SignUpAsync(admin, "boss");
        await PromoteAsync(factory, "boss", UserRole.Admin);
        var id = await SeedAssetAsync(factory, null, Hash('a'));

        var page = await admin.GetStringAsync($"/asset/{id}/edit");
        StringAssert.Contains(page, "Content lock");
        StringAssert.Contains(page, "handler=Lock");
        Assert.IsFalse(page.Contains("Remove content lock"));

        var locked = await admin.PostAsync(
            $"/asset/{id}/edit?handler=Lock",
            new FormUrlEncodedContent(
                new Dictionary<string, string> { ["__RequestVerificationToken"] = ExtractAntiforgery(page) }
            )
        );
        Assert.AreEqual(HttpStatusCode.Redirect, locked.StatusCode);

        page = await admin.GetStringAsync($"/asset/{id}/edit");
        StringAssert.Contains(page, "Remove content lock");

        var unlocked = await admin.PostAsync(
            $"/asset/{id}/edit?handler=Unlock",
            new FormUrlEncodedContent(
                new Dictionary<string, string> { ["__RequestVerificationToken"] = ExtractAntiforgery(page) }
            )
        );
        Assert.AreEqual(HttpStatusCode.Redirect, unlocked.StatusCode);

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ArchiveDbContext>();
        Assert.IsFalse(db.Assets.Single(asset => asset.Id == id).IsContentLocked);
        CollectionAssert.AreEquivalent(
            new[] { ModerationActionKind.LockAsset, ModerationActionKind.UnlockAsset },
            db.ModerationActions.Select(action => action.Action).AsEnumerable().ToArray()
        );
    }

    [TestMethod]
    public async Task ContentLock_BlocksOwnerAndModeratorDeleteButNotAdmin()
    {
        using var factory = new ArchiveAppFactory();
        var (owner, _) = await BearerAsync(factory, "artist");
        var (moderator, _) = await BearerAsync(factory, "mod");
        await PromoteAsync(factory, "mod", UserRole.Moderator);
        var (admin, _) = await BearerAsync(factory, "boss");
        await PromoteAsync(factory, "boss", UserRole.Admin);
        var id = await SeedAssetAsync(factory, "artist", Hash('a'), locked: true);

        Assert.AreEqual(HttpStatusCode.Forbidden, (await owner.DeleteAsync($"/assets/{id}")).StatusCode);
        Assert.AreEqual(HttpStatusCode.Forbidden, (await moderator.DeleteAsync($"/assets/{id}")).StatusCode);

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ArchiveDbContext>();
            Assert.IsTrue(db.Assets.Any(asset => asset.Id == id));
        }

        Assert.AreEqual(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/assets/{id}")).StatusCode);
    }

    [TestMethod]
    public async Task ContentLock_HidesTheOwnersDeleteFormsAndRefusesThePost()
    {
        using var factory = new ArchiveAppFactory();
        using var owner = Browser(factory);
        await SignUpAsync(owner, "artist");
        var id = await SeedAssetAsync(factory, "artist", Hash('a'), locked: true);

        var editPage = await owner.GetStringAsync($"/asset/{id}/edit");
        StringAssert.Contains(editPage, "content-locked by staff");
        Assert.IsFalse(editPage.Contains("handler=Delete"));

        var account = await owner.GetStringAsync("/");
        StringAssert.Contains(account, "title=\"Protected\"");
        Assert.IsFalse(account.Contains("handler=Delete"));

        var response = await owner.PostAsync(
            $"/asset/{id}/edit?handler=Delete",
            new FormUrlEncodedContent(
                new Dictionary<string, string> { ["__RequestVerificationToken"] = ExtractAntiforgery(editPage) }
            )
        );
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        StringAssert.Contains(await response.Content.ReadAsStringAsync(), "content-locked");

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ArchiveDbContext>();
        Assert.IsTrue(db.Assets.Any(asset => asset.Id == id));
    }

    /// <summary>Stores real bytes and seeds a listed, verified row over them.</summary>
    private static async Task<(int Id, string Hash)> SeedStoredAssetAsync(
        ArchiveAppFactory factory,
        string owner,
        byte[] bytes,
        bool locked
    )
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ArchiveDbContext>();
        var storage = scope.ServiceProvider.GetRequiredService<FileStorage>();
        var stored = await storage.PutAsync(bytes, CancellationToken.None);
        var asset = new Asset
        {
            OwnerId = db.Users.Single(user => user.UsernameNormalized == owner).Id,
            Type = AssetType.Stage,
            Name = "published",
            ContentHash = stored.Hash,
            StoragePath = stored.RelativePath,
            SizeBytes = stored.Size,
            IsPublic = true,
            IsValidated = true,
            ReviewStatus = AssetReviewStatus.Verified,
            IsContentLocked = locked
        };
        db.Assets.Add(asset);
        await db.SaveChangesAsync();

        return (asset.Id, stored.Hash);
    }

    [TestMethod]
    public async Task StaffPreview_UsesOnlyThePendingVersion()
    {
        using var factory = new ArchiveAppFactory();
        factory.GamePreviewUrl = "https://game.example/preview";
        using var anonymous = factory.CreateClient();
        using var owner = (await BearerAsync(factory, "artist")).Client;
        using var moderator = (await BearerAsync(factory, "moderator")).Client;
        using var browser = Browser(factory);
        await SignUpAsync(browser, "chief");
        await PromoteAsync(factory, "chief", UserRole.Admin);
        await PromoteAsync(factory, "moderator", UserRole.Moderator);

        var published = AssetCrudTests.StagePackage("published");
        var replacement = AssetCrudTests.StagePackage("replacement");
        var newUpload = AssetCrudTests.StagePackage("first-time upload");
        var (id, publishedHash) = await SeedStoredAssetAsync(factory, "artist", published, locked: true);
        var (newId, newHash) = await SeedStoredAssetAsync(factory, "artist", newUpload, locked: false);
        string pendingHash;

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ArchiveDbContext>();
            var storage = scope.ServiceProvider.GetRequiredService<FileStorage>();
            var stored = await storage.PutAsync(replacement, CancellationToken.None);
            pendingHash = stored.Hash;
            db.Assets.Single(asset => asset.Id == newId).ReviewStatus = AssetReviewStatus.Pending;
            db.Add(new AssetPendingVersion
            {
                AssetId = id,
                ContentHash = pendingHash,
                StoragePath = stored.RelativePath,
                SizeBytes = stored.Size
            });
            await db.SaveChangesAsync();
        }

        const string listPath = "/moderation/asset-previews";
        var reviewPath = $"{listPath}/{id}/{pendingHash}";
        using var preflight = new HttpRequestMessage(HttpMethod.Options, listPath);
        preflight.Headers.Add("Origin", "https://game.example");
        preflight.Headers.Add("Access-Control-Request-Method", "GET");
        preflight.Headers.Add("Access-Control-Request-Headers", "authorization");
        using var preflightResponse = await anonymous.SendAsync(preflight);
        Assert.AreEqual(HttpStatusCode.NoContent, preflightResponse.StatusCode);
        Assert.AreEqual(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(listPath)).StatusCode);
        Assert.AreEqual(HttpStatusCode.Forbidden, (await owner.GetAsync(listPath)).StatusCode);

        foreach (var client in new[] { anonymous, owner })
        {
            Assert.AreEqual(HttpStatusCode.NotFound, (await client.GetAsync(reviewPath)).StatusCode);
        }

        var page = await moderator.GetFromJsonAsync<JsonElement>(listPath + "?query=artist");
        var items = page.GetProperty("items").EnumerateArray().ToArray();
        Assert.AreEqual(2, items.Length);
        var firstUpload = items.Single(row => row.GetProperty("id").GetInt32() == newId);
        Assert.AreEqual(newHash, firstUpload.GetProperty("contentHash").GetString());
        var staged = items.Single(row => row.GetProperty("id").GetInt32() == id);
        Assert.AreEqual(pendingHash, staged.GetProperty("contentHash").GetString());
        Assert.IsTrue(staged.GetProperty("isReplacement").GetBoolean());
        Assert.AreEqual("Stage", staged.GetProperty("type").GetString());
        CollectionAssert.AreEqual(newUpload, await moderator.GetByteArrayAsync($"{listPath}/{newId}/{newHash}"));

        var queue = await browser.GetStringAsync("/moderation/assets?pending=true");
        StringAssert.Contains(queue, "Preview in 3D");
        StringAssert.Contains(queue, $"data-review-source=\"{reviewPath}\"");
        CollectionAssert.AreEqual(replacement, await browser.GetByteArrayAsync(reviewPath));
        using var request = new HttpRequestMessage(HttpMethod.Get, reviewPath);
        request.Headers.Add("Origin", "https://game.example");
        using var response = await moderator.SendAsync(request);
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        Assert.IsTrue(response.Headers.Contains("Access-Control-Allow-Origin"));
        Assert.IsTrue(response.Headers.CacheControl is { Private: true, NoStore: true });
        CollectionAssert.AreEqual(replacement, await response.Content.ReadAsByteArrayAsync());
        Assert.AreEqual(HttpStatusCode.NotFound, (await moderator.GetAsync($"{listPath}/{id}/{publishedHash}")).StatusCode);
        Assert.AreEqual(HttpStatusCode.NotFound, (await anonymous.GetAsync($"/assets/{pendingHash}")).StatusCode);
        CollectionAssert.AreEqual(published, await anonymous.GetByteArrayAsync($"/assets/{publishedHash}"));

        await PromoteAsync(factory, "moderator", UserRole.User);
        Assert.AreEqual(HttpStatusCode.NotFound, (await moderator.GetAsync(reviewPath)).StatusCode);

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ArchiveDbContext>();
            await db.Set<AssetPendingVersion>().Where(row => row.AssetId == id).ExecuteDeleteAsync();
        }

        Assert.AreEqual(HttpStatusCode.NotFound, (await browser.GetAsync(reviewPath)).StatusCode);
    }

    [TestMethod]
    public async Task LockedReplacement_KeepsThePublishedVersionWhilePending()
    {
        if (ArchiveAppFactory.ValidatorPath is null)
            Assert.Inconclusive("The validator executable was not built beside the tests.");

        using var factory = new ArchiveAppFactory();
        var (client, _) = await BearerAsync(factory, "artist");

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ArchiveDbContext>();
            db.Users.Single(user => user.UsernameNormalized == "artist").IsVerifiedUploader = true;
            await db.SaveChangesAsync();
        }

        var published = AssetCrudTests.StagePackage("published");
        var (id, publishedHash) = await SeedStoredAssetAsync(factory, "artist", published, locked: true);
        var replacement = AssetCrudTests.StagePackage("replacement");

        using var staged = await AssetCrudTests.ReplaceAsync(client, id, replacement, "stage.radpack");
        Assert.AreEqual(HttpStatusCode.OK, staged.StatusCode, await staged.Content.ReadAsStringAsync());
        var asset = (await staged.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("asset");
        var pendingHash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(replacement));

        Assert.AreEqual("Verified", asset.GetProperty("reviewStatus").GetString());
        Assert.AreEqual(publishedHash, asset.GetProperty("contentHash").GetString());
        Assert.AreEqual(pendingHash, asset.GetProperty("pendingContentHash").GetString());

        // The live version never left, and the staged bytes are not published.
        using var download = await factory.CreateClient().GetAsync($"/assets/{publishedHash}");
        Assert.AreEqual(HttpStatusCode.OK, download.StatusCode);
        CollectionAssert.AreEqual(published, await download.Content.ReadAsByteArrayAsync());
        Assert.AreEqual(HttpStatusCode.NotFound, (await factory.CreateClient().GetAsync($"/assets/{pendingHash}")).StatusCode);
        Assert.AreEqual(
            HttpStatusCode.NotFound,
            (await factory.CreateClient().GetAsync($"/assets/meta/{pendingHash}")).StatusCode
        );

        var mine = await client.GetFromJsonAsync<JsonElement>("/assets/mine");
        Assert.AreEqual(pendingHash, mine.GetProperty("items")[0].GetProperty("pendingContentHash").GetString());
    }

    [TestMethod]
    public async Task PendingReplacement_PromotesOnVerifyAndIsDroppedOnReject()
    {
        if (ArchiveAppFactory.ValidatorPath is null)
            Assert.Inconclusive("The validator executable was not built beside the tests.");

        using var factory = new ArchiveAppFactory();
        factory.BakeNavigation = true;
        var (owner, _) = await BearerAsync(factory, "artist");
        using var admin = Browser(factory);
        await SignUpAsync(admin, "boss");
        await PromoteAsync(factory, "boss", UserRole.Admin);

        var published = AssetCrudTests.StagePackage("published");
        var (id, publishedHash) = await SeedStoredAssetAsync(factory, "artist", published, locked: true);

        var approved = AssetCrudTests.StagePackage("approved");
        using var staged = await AssetCrudTests.ReplaceAsync(owner, id, approved, "stage.radpack");
        Assert.AreEqual(HttpStatusCode.OK, staged.StatusCode, await staged.Content.ReadAsStringAsync());
        var pendingHash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(approved));

        var queue = await admin.GetStringAsync("/moderation/assets?pending=true");
        StringAssert.Contains(queue, "Pending replacement");
        StringAssert.Contains(queue, pendingHash);

        var verify = await admin.PostAsync(
            $"/moderation/assets?handler=Verify&id={id}",
            new FormUrlEncodedContent(
                new Dictionary<string, string>
                {
                    ["hash"] = pendingHash,
                    ["__RequestVerificationToken"] = ExtractAntiforgery(queue)
                }
            )
        );
        Assert.AreEqual(HttpStatusCode.Redirect, verify.StatusCode);

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ArchiveDbContext>();
            var asset = db.Assets.Include(row => row.PendingVersion).Single(row => row.Id == id);
            Assert.AreEqual(pendingHash, asset.ContentHash);
            Assert.AreEqual(AssetReviewStatus.Verified, asset.ReviewStatus);
            Assert.IsNull(asset.PendingVersion);
        }

        await StageNavigationTests.WaitForFileAsync(admin, pendingHash);

        using var promotedDownload = await factory.CreateClient().GetAsync($"/assets/{pendingHash}");
        Assert.AreEqual(HttpStatusCode.OK, promotedDownload.StatusCode);
        CollectionAssert.AreEqual(approved, await promotedDownload.Content.ReadAsByteArrayAsync());
        Assert.AreEqual(HttpStatusCode.NotFound, (await factory.CreateClient().GetAsync($"/assets/{publishedHash}")).StatusCode);

        // Staging another replacement and rejecting it leaves the promoted bytes alone.
        var rejected = AssetCrudTests.StagePackage("rejected");
        using var restaged = await AssetCrudTests.ReplaceAsync(owner, id, rejected, "stage.radpack");
        Assert.AreEqual(HttpStatusCode.OK, restaged.StatusCode, await restaged.Content.ReadAsStringAsync());
        var rejectedHash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(rejected));

        queue = await admin.GetStringAsync("/moderation/assets?pending=true");
        var reject = await admin.PostAsync(
            $"/moderation/assets?handler=Reject&id={id}",
            new FormUrlEncodedContent(
                new Dictionary<string, string>
                {
                    ["hash"] = rejectedHash,
                    ["__RequestVerificationToken"] = ExtractAntiforgery(queue)
                }
            )
        );
        Assert.AreEqual(HttpStatusCode.Redirect, reject.StatusCode);

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ArchiveDbContext>();
            var asset = db.Assets.Include(row => row.PendingVersion).Single(row => row.Id == id);
            Assert.AreEqual(pendingHash, asset.ContentHash);
            Assert.IsNull(asset.PendingVersion);
        }

        Assert.AreEqual(HttpStatusCode.NotFound, (await factory.CreateClient().GetAsync($"/assets/{rejectedHash}")).StatusCode);
        using var stillLive = await factory.CreateClient().GetAsync($"/assets/{pendingHash}");
        Assert.AreEqual(HttpStatusCode.OK, stillLive.StatusCode);
    }

    [TestMethod]
    public async Task AiDeclaration_IsExposedToClientsAndOnlyTheAuthorSetsIt()
    {
        using var factory = new ArchiveAppFactory();
        var (client, _) = await BearerAsync(factory, "artist");
        var (stranger, _) = await BearerAsync(factory, "intruder");
        var id = await SeedAssetAsync(factory, "artist", Hash('a'));

        var refused = await stranger.PatchAsJsonAsync($"/assets/{id}", new { IsAiGenerated = true });
        Assert.AreEqual(HttpStatusCode.Forbidden, refused.StatusCode);

        var updated = await client.PatchAsJsonAsync($"/assets/{id}", new { IsAiGenerated = true });
        Assert.AreEqual(HttpStatusCode.OK, updated.StatusCode);
        var asset = (await updated.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("asset");
        Assert.IsTrue(asset.GetProperty("isAiGenerated").GetBoolean());

        var meta = await factory.CreateClient().GetFromJsonAsync<JsonElement>($"/assets/meta/{Hash('a')}");
        Assert.IsTrue(meta.GetProperty("isAiGenerated").GetBoolean());
        var mine = await client.GetFromJsonAsync<JsonElement>("/assets/mine");
        Assert.IsTrue(mine.GetProperty("items")[0].GetProperty("isAiGenerated").GetBoolean());

        var page = await factory.CreateClient().GetStringAsync($"/asset/{id}");
        StringAssert.Contains(page, "asset-badge-ai");
        StringAssert.Contains(page, "Made with generative AI");
    }

    [TestMethod]
    public async Task AiDeclaration_IsAcceptedOnUpload()
    {
        if (ArchiveAppFactory.ValidatorPath is null)
            Assert.Inconclusive("The validator executable was not built beside the tests.");

        using var factory = new ArchiveAppFactory();
        var (client, _) = await BearerAsync(factory, "artist");

        using var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(AssetCrudTests.StagePackage("generated"));
        file.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        form.Add(file, "file", "stage.radpack");
        form.Add(new StringContent("generated stage"), "name");
        form.Add(new StringContent("Stage"), "type");
        form.Add(new StringContent("true"), "isAiGenerated");

        var response = await client.PostAsync("/assets/upload", form);
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, await response.Content.ReadAsStringAsync());
        var asset = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("asset");
        Assert.IsTrue(asset.GetProperty("isAiGenerated").GetBoolean());
    }

    [TestMethod]
    public void ModerationKinds_AreAppended()
    {
        Assert.AreEqual((byte)20, (byte)ModerationActionKind.TransferAsset);
        Assert.AreEqual((byte)21, (byte)ModerationActionKind.LockAsset);
        Assert.AreEqual((byte)22, (byte)ModerationActionKind.UnlockAsset);
    }

    private static string ExtractAntiforgery(string html)
    {
        var tag = Regex.Match(html, "<input[^>]*__RequestVerificationToken[^>]*>");
        Assert.IsTrue(tag.Success, "the page has no antiforgery token");
        var value = Regex.Match(tag.Value, "value=\"([^\"]+)\"");
        Assert.IsTrue(value.Success, "the antiforgery input has no value");

        return value.Groups[1].Value;
    }
}
