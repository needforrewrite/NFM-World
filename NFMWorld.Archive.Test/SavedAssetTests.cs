using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NFMWorld.Archive.Data;
using NFMWorldLibrary.Multiplayer;

namespace NFMWorld.Archive.Test;

[TestClass]
public sealed class SavedAssetTests
{
    [TestMethod]
    public async Task SavedAssets_ArePrivateAndFollowThePublicUpload()
    {
        using var factory = new ArchiveAppFactory();
        using var alice = await AccountAsync(factory, "savedalice");
        using var bob = await AccountAsync(factory, "savedbob");
        using var anonymous = factory.CreateClient();
        var (car, stage) = await SeedAsync(factory);

        Assert.AreEqual(HttpStatusCode.Unauthorized, (await anonymous.PutAsync($"/assets/saved/{car}", null)).StatusCode);
        Assert.AreEqual(HttpStatusCode.NoContent, (await alice.PutAsync($"/assets/saved/{car}", null)).StatusCode);
        Assert.AreEqual(
            HttpStatusCode.NoContent,
            (await alice.PatchAsync($"/assets/saved/{car}?category=Time%20attack", null)).StatusCode
        );
        Assert.AreEqual(HttpStatusCode.NoContent, (await alice.PutAsync($"/assets/saved/{car}", null)).StatusCode);
        Assert.AreEqual(
            "Time attack",
            (await ItemsAsync(alice, "/assets/saved?type=Car")).Single()
                .GetProperty("category").GetString()
        );
        Assert.AreEqual(0, (await ItemsAsync(bob, "/assets/saved")).Length);
        Assert.AreEqual(HttpStatusCode.NotFound, (await bob.PatchAsync($"/assets/saved/{car}?category=Other", null)).StatusCode);
        Assert.AreEqual(0, (await ItemsAsync(alice, "/assets/saved?type=Stage")).Length);
        Assert.AreEqual(HttpStatusCode.NoContent, (await alice.PutAsync($"/assets/saved/{stage}", null)).StatusCode);
        Assert.AreEqual(
            HttpStatusCode.NotFound,
            (await alice.PatchAsync($"/assets/saved/{stage}?category=Other", null)).StatusCode
        );

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ArchiveDbContext>();
        var asset = await db.Assets.SingleAsync(row => row.Id == car);
        asset.ContentHash = new string('c', 64);
        await db.SaveChangesAsync();
        var result = (await ItemsAsync(alice, "/assets/browse?query=%23dirt&type=Car")).Single();
        Assert.AreEqual(asset.ContentHash, result.GetProperty("asset").GetProperty("contentHash").GetString());
        Assert.AreEqual("Time attack", result.GetProperty("category").GetString());
        Assert.AreEqual(
            JsonValueKind.Null,
            (await ItemsAsync(bob, "/assets/browse?query=%23dirt&type=Car")).Single()
                .GetProperty("category").ValueKind
        );

        asset.IsPublic = false;
        await db.SaveChangesAsync();
        Assert.AreEqual(0, (await ItemsAsync(alice, "/assets/saved?type=Car")).Length);
        Assert.AreEqual(HttpStatusCode.NotFound, (await bob.PutAsync($"/assets/saved/{car}", null)).StatusCode);
        Assert.AreEqual(HttpStatusCode.NoContent, (await alice.DeleteAsync($"/assets/saved/{car}")).StatusCode);
        Assert.IsFalse(await db.SavedAssets.AnyAsync(entry => entry.AssetId == car));
    }

    [TestMethod]
    public async Task BrowseSaveCount_TracksCurrentUniqueSavers()
    {
        using var factory = new ArchiveAppFactory();
        using var alice = await AccountAsync(factory, "savedalice");
        using var bob = await AccountAsync(factory, "savedbob");
        using var anonymous = factory.CreateClient();
        var (car, stage) = await SeedAsync(factory);

        Assert.AreEqual(0, await BrowseSaveCountAsync(anonymous, "Car"));
        Assert.AreEqual(0, await BrowseSaveCountAsync(anonymous, "Stage"));
        using var firstSave = await alice.PutAsync($"/assets/saved/{car}", null);
        Assert.AreEqual(HttpStatusCode.NoContent, firstSave.StatusCode);
        Assert.AreEqual("1", firstSave.Headers.GetValues("X-Asset-Save-Count").Single());
        using var duplicate = await alice.PutAsync($"/assets/saved/{car}", null);
        Assert.AreEqual("1", duplicate.Headers.GetValues("X-Asset-Save-Count").Single());
        using var secondSave = await bob.PutAsync($"/assets/saved/{car}", null);
        Assert.AreEqual("2", secondSave.Headers.GetValues("X-Asset-Save-Count").Single());
        Assert.AreEqual(2, await BrowseSaveCountAsync(anonymous, "Car"));

        using var stageSave = await alice.PutAsync($"/assets/saved/{stage}", null);
        Assert.AreEqual("1", stageSave.Headers.GetValues("X-Asset-Save-Count").Single());
        using var unsave = await alice.DeleteAsync($"/assets/saved/{car}");
        Assert.AreEqual(HttpStatusCode.NoContent, unsave.StatusCode);
        Assert.AreEqual("1", unsave.Headers.GetValues("X-Asset-Save-Count").Single());
        Assert.AreEqual(1, await BrowseSaveCountAsync(anonymous, "Car"));
        Assert.AreEqual(1, await BrowseSaveCountAsync(anonymous, "Stage"));
    }

    private static async Task<int> BrowseSaveCountAsync(HttpClient client, string type)
        => (await ItemsAsync(client, $"/assets/browse?type={type}")).Single().GetProperty("saveCount").GetInt32();

    [TestMethod]
    public async Task Browse_CanReachOlderPagesAndApplyTheArchiveSort()
    {
        using var factory = new ArchiveAppFactory();
        using var client = factory.CreateClient();
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ArchiveDbContext>();
        var now = DateTimeOffset.UtcNow;
        var cars = Enumerable.Range(1, 31).Select(index =>
            {
                var asset = Asset($"Car {index}", AssetType.Car, 'a');
                asset.CreatedAt = now.AddDays(-index);
                asset.DownloadCount = index;

                return asset;
            }
        ).ToArray();
        db.Assets.AddRange(cars);
        db.Assets.Add(Asset("Stage", AssetType.Stage, 'b'));
        await db.SaveChangesAsync();

        var page = await client.GetFromJsonAsync<JsonElement>("/assets/browse?type=Car&page=2");
        Assert.AreEqual(31, page.GetProperty("count").GetInt32());
        Assert.AreEqual(2, page.GetProperty("pages").GetInt32());
        var items = page.GetProperty("items").EnumerateArray().ToArray();
        Assert.AreEqual(7, items.Length);
        Assert.AreEqual(cars[^1].Id, items[^1].GetProperty("asset").GetProperty("id").GetInt32());

        var popular = await ItemsAsync(client, "/assets/browse?type=Car&sort=popular");
        Assert.AreEqual(cars[^1].Id, popular[0].GetProperty("asset").GetProperty("id").GetInt32());
        var recent = await ItemsAsync(client, "/assets/browse?type=Car&time=week");
        Assert.AreEqual(6, recent.Length);
    }

    [TestMethod]
    public async Task AdminClear_RemovesOnlyTheRequestedTypeAndScope()
    {
        using var factory = new ArchiveAppFactory();
        using var alice = await AccountAsync(factory, "savedalice");
        using var bob = await AccountAsync(factory, "savedbob");
        using var admin = await AccountAsync(factory, "savedadmin", UserRole.Admin);
        var (car, stage) = await SeedAsync(factory);

        foreach (var client in new[] { alice, bob })
        {
            Assert.AreEqual(HttpStatusCode.NoContent, (await client.PutAsync($"/assets/saved/{car}", null)).StatusCode);
            Assert.AreEqual(HttpStatusCode.NoContent, (await client.PutAsync($"/assets/saved/{stage}", null)).StatusCode);
        }

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ArchiveDbContext>();
        var accountId = await db.Users.Where(user => user.Username == "savedalice").Select(user => user.Id).SingleAsync();
        Assert.AreEqual(HttpStatusCode.NotFound, (await bob.GetAsync($"/admin/saved-assets?userId={accountId}")).StatusCode);
        var accountRoute = $"/admin/saved-assets?userId={accountId}";
        var page = await admin.GetStringAsync(accountRoute);
        StringAssert.Contains(page, "Rally Car");
        var token = Antiforgery(page);
        Assert.AreEqual(
            HttpStatusCode.BadRequest,
            (await ClearAsync(admin, accountRoute + "&handler=Clear", "all", token)).StatusCode
        );
        Assert.AreEqual(
            HttpStatusCode.Redirect,
            (await ClearAsync(admin, accountRoute + "&handler=Clear", "account", token)).StatusCode
        );
        Assert.AreEqual(0, (await ItemsAsync(alice, "/assets/saved?type=Car")).Length);
        Assert.AreEqual(1, (await ItemsAsync(bob, "/assets/saved?type=Car")).Length);

        token = Antiforgery(await admin.GetStringAsync("/admin/saved-assets"));
        Assert.AreEqual(
            HttpStatusCode.Redirect,
            (await ClearAsync(admin, "/admin/saved-assets?handler=Clear", "all", token)).StatusCode
        );
        Assert.AreEqual(0, (await ItemsAsync(bob, "/assets/saved?type=Car")).Length);
        Assert.AreEqual(1, (await ItemsAsync(alice, "/assets/saved?type=Stage")).Length);
        Assert.AreEqual(1, (await ItemsAsync(bob, "/assets/saved?type=Stage")).Length);
        Assert.IsTrue(await db.Assets.AnyAsync(asset => asset.Id == car));
        Assert.AreEqual(2, await db.AuthAudit.CountAsync(audit => audit.Event == "saved_assets_removed"));
    }

    private static async Task<HttpClient> AccountAsync(ArchiveAppFactory factory, string username, UserRole role = UserRole.User)
    {
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var response = await client.PostAsJsonAsync("/auth/register", ArchiveAppFactory.Registration(username));
        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            body.GetProperty("token").GetString()
        );

        if (role != UserRole.User)
        {
            using var scope = factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ArchiveDbContext>();
            var user = await db.Users.SingleAsync(candidate => candidate.Username == username);
            user.Role = role;
            await db.SaveChangesAsync();
        }

        return client;
    }

    private static async Task<(int Car, int Stage)> SeedAsync(ArchiveAppFactory factory)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ArchiveDbContext>();
        var car = Asset("Rally Car", AssetType.Car, 'a');
        var stage = Asset("Test Stage", AssetType.Stage, 'b');
        db.Assets.AddRange(car, stage);
        await db.SaveChangesAsync();

        return (car.Id, stage.Id);
    }

    private static Asset Asset(string name, AssetType type, char hash) => new()
    {
        Name = name,
        Type = type,
        ContentHash = new string(hash, 64),
        StoragePath = new string(hash, 64),
        Description = "#dirt",
        SizeBytes = 10,
        IsPublic = true,
        IsValidated = true,
        ReviewStatus = AssetReviewStatus.Verified
    };

    private static async Task<JsonElement[]> ItemsAsync(HttpClient client, string path)
        => (await client.GetFromJsonAsync<JsonElement>(path)).GetProperty("items").EnumerateArray().ToArray();

    private static string Antiforgery(string html)
        => Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value;

    private static Task<HttpResponseMessage> ClearAsync(HttpClient client, string path, string scope, string token)
        => client.PostAsync(
            path,
            new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["scope"] = scope,
            ["type"] = "Car",
            ["confirmed"] = "true",
            ["__RequestVerificationToken"] = token
        })
        );
}
