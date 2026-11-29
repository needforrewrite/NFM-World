using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using NFMWorld.Archive.Data;
using NFMWorldLibrary.Multiplayer;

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
            "/lists",
            new { name, description = "A test list", kind, isPublic }
        );
        Assert.AreEqual(HttpStatusCode.Created, response.StatusCode, await response.Content.ReadAsStringAsync());

        return await response.Content.ReadFromJsonAsync<JsonElement>();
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
            (await admin.PutAsync($"/lists/{publishedId}/assets/{hidden}", null)).StatusCode,
            "A list must not expose an asset the public archive does not list."
        );
        Assert.AreEqual(
            HttpStatusCode.OK,
            (await admin.PutAsync($"/lists/{publishedId}/assets/{listed}", null)).StatusCode
        );

        using var anonymous = factory.CreateClient();
        var index = await anonymous.GetFromJsonAsync<JsonElement>("/lists");
        var items = index.GetProperty("items").EnumerateArray().ToArray();
        Assert.AreEqual(1, items.Length);
        Assert.AreEqual(publishedId, items[0].GetProperty("publicId").GetString());
        Assert.AreEqual(1, items[0].GetProperty("count").GetInt32());

        Assert.AreEqual(HttpStatusCode.NotFound, (await anonymous.GetAsync($"/lists/{draftId}")).StatusCode);

        var detail = await anonymous.GetFromJsonAsync<JsonElement>($"/lists/{publishedId}");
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
            (await anonymous.PostAsJsonAsync("/lists", body)).StatusCode
        );
        Assert.AreEqual(
            HttpStatusCode.Forbidden,
            (await user.PostAsJsonAsync("/lists", body)).StatusCode
        );
    }

    [TestMethod]
    public async Task ListKind_RefusesMembersOfAnotherKind()
    {
        using var factory = new ArchiveAppFactory();
        var (admin, _) = await SignedInClient(factory, "kindadmin", UserRole.Admin);
        var stage = await SeedAssetAsync(factory, "A stage", AssetType.Stage);
        var list = await CreateListAsync(admin, "Car pool", "Car");
        var id = list.GetProperty("publicId").GetString()!;

        var response = await admin.PutAsync($"/lists/{id}/assets/{stage}", null);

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

        Assert.AreEqual(HttpStatusCode.OK, (await admin.PutAsync($"/lists/{id}/assets/{first}", null)).StatusCode);
        Assert.AreEqual(HttpStatusCode.OK, (await admin.PutAsync($"/lists/{id}/assets/{second}", null)).StatusCode);

        using var anonymous = factory.CreateClient();
        var detail = await anonymous.GetFromJsonAsync<JsonElement>($"/lists/{id}");
        var names = detail.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("name").GetString()).ToArray();
        CollectionAssert.AreEqual(new[] { "First car", "Second car" }, names);

        Assert.AreEqual(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/lists/{id}/assets/{first}")).StatusCode);

        detail = await anonymous.GetFromJsonAsync<JsonElement>($"/lists/{id}");
        names = detail.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("name").GetString()).ToArray();
        CollectionAssert.AreEqual(new[] { "Second car" }, names);
    }

    [TestMethod]
    public async Task AssetPage_ShowsThePublishedListsItBelongsTo()
    {
        using var factory = new ArchiveAppFactory();
        var (admin, _) = await SignedInClient(factory, "membershipadmin", UserRole.Admin);
        var asset = await SeedAssetAsync(factory, "Pooled car");
        var list = await CreateListAsync(admin, "Elo Class A");
        var id = list.GetProperty("publicId").GetString()!;
        await admin.PutAsync($"/lists/{id}/assets/{asset}", null);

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
                    ["Name"] = "Page cars", ["Kind"] = "Car", ["IsPublic"] = "true",
                    ["__RequestVerificationToken"] = adminToken
                }
            )
        );

        Assert.AreEqual(HttpStatusCode.Redirect, create.StatusCode);
        var edit = await browser.GetAsync(create.Headers.Location!.ToString());
        Assert.AreEqual(HttpStatusCode.OK, edit.StatusCode);

        var html = await edit.Content.ReadAsStringAsync();
        StringAssert.Contains(html, "Page cars");
        StringAssert.Contains(html, "list:");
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
