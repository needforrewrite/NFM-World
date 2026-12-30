using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using NFMWorld.Archive.Data;
using NFMWorldLibrary;
using NFMWorldLibrary.Content;
using NFMWorldLibrary.Multiplayer;
using NFMWorldLibrary.Rad;
using NFMWorldLibrary.Radpack;

namespace NFMWorld.Archive.Test;

/// <summary>
/// The browser frontend. These go through the real Razor pipeline with a cookie container, so
/// the form posts and the redirect that follows are exercised as a browser would drive them.
/// </summary>
[TestClass]
public class WebPageTests
{
    private static HttpClient Browser(ArchiveAppFactory factory)
    {
        var client = factory.CreateClient(
            new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions
            {
                HandleCookies = true,
                AllowAutoRedirect = false
            }
        );

        return client;
    }

    [TestMethod]
    public async Task Root_RedirectsASignedOutVisitorToSignIn()
    {
        using var factory = new ArchiveAppFactory();
        using var client = Browser(factory);

        var response = await client.GetAsync("/");
        Assert.AreEqual(HttpStatusCode.Redirect, response.StatusCode);
        StringAssert.Contains(response.Headers.Location!.ToString(), "/account/login");
    }

    [TestMethod]
    public async Task RegisterForm_SignsInAndReturnsToTheAccountPage()
    {
        using var factory = new ArchiveAppFactory();
        using var client = Browser(factory);

        var page = await client.GetAsync("/account/login?flow=register");
        var token = ExtractAntiforgery(await page.Content.ReadAsStringAsync());

        var form = new FormUrlEncodedContent(
            new Dictionary<string, string>
            {
                ["Username"] = "websiteuser",
                ["RegisterPassword"] = "password123",
                ["cf-turnstile-response"] = ArchiveAppFactory.Challenge("register"), ["__RequestVerificationToken"] = token
            }
        );

        var register = await client.PostAsync("/account/login?handler=Register", form);
        Assert.AreEqual(HttpStatusCode.Redirect, register.StatusCode);

        var account = await client.GetAsync("/");
        Assert.AreEqual(HttpStatusCode.OK, account.StatusCode);
        var html = await account.Content.ReadAsStringAsync();
        StringAssert.Contains(html, "websiteuser");
        StringAssert.Contains(html, "Sign out");
    }

    [TestMethod]
    public async Task LoginForm_RejectsAWrongPasswordWithoutSigningIn()
    {
        using var factory = new ArchiveAppFactory();
        using var client = Browser(factory);

        var page = await client.GetAsync("/account/login?flow=register");
        var token = ExtractAntiforgery(await page.Content.ReadAsStringAsync());

        await client.PostAsync(
            "/account/login?handler=Register",
            new FormUrlEncodedContent(
                new Dictionary<string, string>
                {
                    ["Username"] = "someone", ["RegisterPassword"] = "password123",
                    ["cf-turnstile-response"] = ArchiveAppFactory.Challenge("register"), ["__RequestVerificationToken"] = token
                }
            )
        );

        using var other = Browser(factory);
        var loginPage = await other.GetAsync("/account/login");
        var loginToken = ExtractAntiforgery(await loginPage.Content.ReadAsStringAsync());

        var login = await other.PostAsync(
            "/account/login?handler=SignIn",
            new FormUrlEncodedContent(
                new Dictionary<string, string>
                {
                    ["Username"] = "someone", ["Password"] = "wrong",
                    ["cf-turnstile-response"] = ArchiveAppFactory.Challenge("signin"), ["__RequestVerificationToken"] = loginToken
                }
            )
        );

        Assert.AreEqual(HttpStatusCode.OK, login.StatusCode);
        StringAssert.Contains(await login.Content.ReadAsStringAsync(), "Wrong username or password");

        var account = await other.GetAsync("/");
        Assert.AreEqual(HttpStatusCode.Redirect, account.StatusCode);
    }

    [TestMethod]
    public async Task LoginForm_DoesNotRedirectOffSite()
    {
        using var factory = new ArchiveAppFactory();
        using var client = Browser(factory);

        var page = await client.GetAsync("/account/login?flow=register");
        var token = ExtractAntiforgery(await page.Content.ReadAsStringAsync());

        await client.PostAsync(
            "/account/login?handler=Register",
            new FormUrlEncodedContent(
                new Dictionary<string, string>
                {
                    ["Username"] = "redirector", ["RegisterPassword"] = "password123",
                    ["cf-turnstile-response"] = ArchiveAppFactory.Challenge("register"), ["__RequestVerificationToken"] = token
                }
            )
        );

        using var other = Browser(factory);
        var loginPage = await other.GetAsync("/account/login");
        var loginToken = ExtractAntiforgery(await loginPage.Content.ReadAsStringAsync());

        var login = await other.PostAsync(
            "/account/login?handler=SignIn",
            new FormUrlEncodedContent(
                new Dictionary<string, string>
                {
                    ["Username"] = "redirector",
                    ["Password"] = "password123",
                    ["ReturnUrl"] = "https://evil.example/",
                    ["cf-turnstile-response"] = ArchiveAppFactory.Challenge("signin"), ["__RequestVerificationToken"] = loginToken
                }
            )
        );

        Assert.AreEqual(HttpStatusCode.Redirect, login.StatusCode);
        Assert.AreEqual("/", login.Headers.Location!.ToString());
    }

    [TestMethod]
    public async Task LoginPage_IsReachableWhenSignedOut()
    {
        using var factory = new ArchiveAppFactory();
        using var client = Browser(factory);

        var response = await client.GetAsync("/account/login");
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
    }

    [TestMethod]
    public async Task LoginPage_ServesVersionedStylesAndFaviconLocally()
    {
        using var factory = new ArchiveAppFactory();
        using var client = Browser(factory);
        var html = await client.GetStringAsync("/account/login");
        StringAssert.Contains(html, "data-theme=\"dark\"");
        StringAssert.Contains(html, "class=\"account-form\"");
        var styles = Regex.Matches(html, "<link(?=[^>]*\\brel=\"stylesheet\")[^>]*href=\"([^\"]+)\"")
            .Select(match => WebUtility.HtmlDecode(match.Groups[1].Value)).ToArray();
        Assert.HasCount(2, styles);
        StringAssert.StartsWith(styles[0], "/lib/blades/blades.min.css?v=");
        StringAssert.StartsWith(styles[1], "/css/archive.css?v=");

        foreach (var url in styles)
        {
            using var response = await client.GetAsync(url);
            Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, url);
            Assert.AreEqual("text/css", response.Content.Headers.ContentType?.MediaType);
            Assert.AreEqual("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
            var css = await response.Content.ReadAsStringAsync();
            StringAssert.Contains(css, "--pico-");
        }

        var favicon = Regex.Match(html, "<link(?=[^>]*\\brel=\"icon\")[^>]*href=\"([^\"]+)\"");
        Assert.IsTrue(favicon.Success);
        var iconUrl = WebUtility.HtmlDecode(favicon.Groups[1].Value);
        StringAssert.StartsWith(iconUrl, "/favicon.ico?v=");
        using var iconResponse = await client.GetAsync(iconUrl);
        Assert.AreEqual(HttpStatusCode.OK, iconResponse.StatusCode);
        Assert.AreEqual("image/x-icon", iconResponse.Content.Headers.ContentType?.MediaType);
    }

    /// <summary>
    /// The landing page is public (the web menu's DOWNLOAD GAME chip links here) and carries the
    /// stable and dev GitHub links plus the web build at the preview head's origin. Its hero frames
    /// the full game in attract-only mode, so it needs no asset hash to fetch.
    /// </summary>
    [TestMethod]
    public async Task DownloadPage_LinksStableDevAndWebBuilds()
    {
        using var factory = new ArchiveAppFactory { GamePreviewUrl = "https://play.example/preview" };
        using var client = Browser(factory);

        var page = await client.GetAsync("/download");
        var html = await page.Content.ReadAsStringAsync();

        Assert.AreEqual(HttpStatusCode.OK, page.StatusCode, html);
        StringAssert.Contains(html, "https://github.com/needforrewrite/NFM-World/releases/latest");
        StringAssert.Contains(html, "https://github.com/needforrewrite/NFM-World/releases\"");
        StringAssert.Contains(html, "https://play.example/\"");
        // The hero is the full game in its attract-only mode, not the asset preview head.
        StringAssert.Contains(html, "download-hero");
        StringAssert.Contains(html, "https://play.example/?attract=1");
        StringAssert.DoesNotMatch(html, new Regex("hash=[0-9a-f]{64}"));
    }

    /// <summary>
    /// The browse page used to order assets by CreatedAt, which SQLite refuses to sort
    /// (DateTimeOffset is stored as TEXT), so the page failed with a 500 as soon as it loaded.
    /// </summary>
    [TestMethod]
    public async Task BrowsePage_LoadsWithAssetsTheDatabaseCanOrder()
    {
        using var factory = new ArchiveAppFactory();
        using var client = Browser(factory);

        var page = await client.GetAsync("/account/login?flow=register");
        var token = ExtractAntiforgery(await page.Content.ReadAsStringAsync());
        await client.PostAsync(
            "/account/login?handler=Register",
            new FormUrlEncodedContent(
                new Dictionary<string, string>
                {
                    ["Username"] = "browser", ["RegisterPassword"] = "password123",
                    ["cf-turnstile-response"] = ArchiveAppFactory.Challenge("register"), ["__RequestVerificationToken"] = token
                }
            )
        );

        var browse = await client.GetAsync("/browse");
        Assert.AreEqual(
            HttpStatusCode.OK,
            browse.StatusCode,
            await browse.Content.ReadAsStringAsync()
        );
    }

    /// <summary>
    /// After browsing, an upload opens its own page rather than downloading at once, so the
    /// description, creator and metadata are readable before anything is fetched.
    /// </summary>
    [TestMethod]
    public async Task AssetPage_ShowsMetadataAndLinksToTheDownload()
    {
        using var factory = new ArchiveAppFactory();
        using var client = Browser(factory);

        var hash = new string('a', 64);
        int id, otherId;

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ArchiveDbContext>();
            var owner = new User { Username = "artist", UsernameNormalized = "artist" };
            var asset = new Asset
            {
                ReviewStatus = AssetReviewStatus.Legacy,
                Owner = owner,
                Type = AssetType.Stage,
                Name = "Prolific Dryland",
                Description = "A long downhill\nwith a shortcut.",
                ContentHash = hash,
                StoragePath = "aa/" + hash,
                SizeBytes = 54 * 1024,
                IsPublic = true,
                IsValidated = true,
                DownloadCount = 3
            };
            var other = new Asset
            {
                ReviewStatus = AssetReviewStatus.Legacy,
                Owner = owner,
                Type = AssetType.Car,
                Name = "Other upload",
                ContentHash = new string('b', 64),
                StoragePath = "bb/" + new string('b', 64),
                SizeBytes = 1024,
                IsPublic = true,
                IsValidated = true
            };
            db.Assets.AddRange(asset, other);
            await db.SaveChangesAsync();
            id = asset.Id;
            otherId = other.Id;
        }

        var response = await client.GetAsync($"/asset/{id}");
        var html = await response.Content.ReadAsStringAsync();
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, html);

        StringAssert.Contains(html, "Prolific Dryland");
        StringAssert.Contains(html, "A long downhill");
        StringAssert.Contains(html, "artist");
        StringAssert.Contains(html, "54 KB");
        StringAssert.Contains(html, "<dd>3</dd>");
        StringAssert.Contains(html, $"data-copy=\"archive/{hash}\"");
        Assert.IsFalse(
            html.Contains($"/assets/{hash}"),
            "a signed-out visitor should be offered the library save, not a direct download"
        );
        StringAssert.Contains(html, "Save Stage");
        StringAssert.Contains(html, $"/asset/{otherId}");

        var browse = await client.GetStringAsync("/browse");
        StringAssert.Contains(browse, $"/asset/{id}");
    }

    /// <summary>The raw file stays with the uploader and staff; a visitor gets the library save instead.</summary>
    [TestMethod]
    public async Task AssetPage_DownloadIsForTheUploaderAndStaffOnly()
    {
        using var factory = new ArchiveAppFactory();
        using var owner = Browser(factory);
        using var visitor = Browser(factory);
        using var moderator = Browser(factory);
        await SignUpAsync(owner, "courseowner");
        await SignUpAsync(visitor, "coursevisitor");
        await SignUpAsync(moderator, "coursemod");

        var id = await SeedOwnedAsync(factory, "courseowner", "Owned course");
        string hash;

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ArchiveDbContext>();
            db.Users.Single(user => user.UsernameNormalized == "coursemod").Role = UserRole.Moderator;
            await db.SaveChangesAsync();
            hash = db.Assets.Single(asset => asset.Id == id).ContentHash;
        }

        var ownerPage = await owner.GetStringAsync($"/asset/{id}");
        StringAssert.Contains(ownerPage, $"href=\"/assets/{hash}\"");
        StringAssert.Contains(ownerPage, "Download Stage");
        StringAssert.Contains(ownerPage, "Save Stage");

        var visitorPage = await visitor.GetStringAsync($"/asset/{id}");
        Assert.IsFalse(visitorPage.Contains($"/assets/{hash}"));
        StringAssert.Contains(visitorPage, "Save Stage");

        var moderatorPage = await moderator.GetStringAsync($"/asset/{id}");
        StringAssert.Contains(moderatorPage, $"href=\"/assets/{hash}\"");
        StringAssert.Contains(moderatorPage, "Save Stage");
    }

    /// <summary>Saving toggles the viewer's library the way the game's SAVE button does.</summary>
    [TestMethod]
    public async Task AssetPage_SaveTogglesTheViewersLibrary()
    {
        using var factory = new ArchiveAppFactory();
        using var owner = Browser(factory);
        using var viewer = Browser(factory);
        await SignUpAsync(owner, "saveowner");
        await SignUpAsync(viewer, "saveviewer");
        var id = await SeedOwnedAsync(factory, "saveowner", "Save me");

        var page = await viewer.GetStringAsync($"/asset/{id}");
        StringAssert.Contains(page, "Save Stage");
        StringAssert.Contains(page, "<dd>0 players</dd>");

        var save = await viewer.PostAsync(
            $"/asset/{id}?handler=Save",
            new FormUrlEncodedContent(
                new Dictionary<string, string> { ["__RequestVerificationToken"] = ExtractAntiforgery(page) }
            )
        );
        Assert.AreEqual(HttpStatusCode.Redirect, save.StatusCode);
        Assert.AreEqual($"/asset/{id}", save.Headers.Location!.ToString());

        var savedPage = await viewer.GetStringAsync($"/asset/{id}");
        StringAssert.Contains(savedPage, "Unsave");
        StringAssert.Contains(savedPage, "<dd>1 player</dd>");
        StringAssert.Contains(savedPage, "Saved. This Stage is now in your library.");

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ArchiveDbContext>();
            var viewerId = db.Users.Single(user => user.UsernameNormalized == "saveviewer").Id;
            Assert.IsTrue(db.SavedAssets.Any(entry => entry.UserId == viewerId && entry.AssetId == id));
        }

        var unsave = await viewer.PostAsync(
            $"/asset/{id}?handler=Save",
            new FormUrlEncodedContent(
                new Dictionary<string, string> { ["__RequestVerificationToken"] = ExtractAntiforgery(savedPage) }
            )
        );
        Assert.AreEqual(HttpStatusCode.Redirect, unsave.StatusCode);

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ArchiveDbContext>();
            Assert.IsFalse(db.SavedAssets.Any(entry => entry.AssetId == id));
        }

        var removed = await viewer.GetStringAsync($"/asset/{id}");
        StringAssert.Contains(removed, "Removed from your library.");
        StringAssert.Contains(removed, "<dd>0 players</dd>");
    }

    /// <summary>A visitor only gets a page for a listed row.</summary>
    [TestMethod]
    public async Task AssetPage_IsNotFoundForAHiddenOrMissingRow()
    {
        using var factory = new ArchiveAppFactory();
        using var client = Browser(factory);

        int privateId, takedownId;

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ArchiveDbContext>();
            var owner = new User { Username = "artist", UsernameNormalized = "artist" };
            var hidden = new Asset
            {
                ReviewStatus = AssetReviewStatus.Legacy,
                Owner = owner, Type = AssetType.Stage, Name = "Private", ContentHash = new string('c', 64),
                StoragePath = "cc/" + new string('c', 64), IsPublic = false
            };
            var takedown = new Asset
            {
                ReviewStatus = AssetReviewStatus.Legacy,
                Owner = owner, Type = AssetType.Stage, Name = "Removed", ContentHash = new string('d', 64),
                StoragePath = "dd/" + new string('d', 64), IsPublic = true, IsTakedown = true
            };
            db.Assets.AddRange(hidden, takedown);
            await db.SaveChangesAsync();
            privateId = hidden.Id;
            takedownId = takedown.Id;
        }

        Assert.AreEqual(HttpStatusCode.NotFound, (await client.GetAsync($"/asset/{privateId}")).StatusCode);
        Assert.AreEqual(HttpStatusCode.NotFound, (await client.GetAsync($"/asset/{takedownId}")).StatusCode);
        Assert.AreEqual(HttpStatusCode.NotFound, (await client.GetAsync("/asset/999999")).StatusCode);
    }

    /// <summary>
    /// The publish form has to refuse the same uploads the JSON API refuses. It used to check only
    /// that a <c>.rad</c> claimed a model kind, so a <c>.txt</c> or a <c>.radpack</c> that was not a
    /// radpack got stored with no validation at all.
    /// </summary>
    [TestMethod]
    public async Task UploadPage_RefusesAnExtensionTheApiRefuses()
    {
        using var factory = new ArchiveAppFactory();
        using var client = Browser(factory);

        var token = ExtractAntiforgery(
            await (await client.GetAsync("/account/login?flow=register"))
                .Content.ReadAsStringAsync()
        );
        await client.PostAsync(
            "/account/login?handler=Register",
            new FormUrlEncodedContent(
                new Dictionary<string, string>
                {
                    ["Username"] = "uploader", ["RegisterPassword"] = "password123",
                    ["cf-turnstile-response"] = ArchiveAppFactory.Challenge("register"),
                    ["__RequestVerificationToken"] = token
                }
            )
        );

        var page = await client.GetStringAsync("/upload");
        var uploadToken = ExtractAntiforgery(page);

        using var form = new MultipartFormDataContent();
        form.Add(new ByteArrayContent("not a model"u8.ToArray()), "File", "notes.txt");
        form.Add(new StringContent("notes"), "Name");
        form.Add(new StringContent("Car"), "Type");
        form.Add(new StringContent(uploadToken), "__RequestVerificationToken");

        var response = await client.PostAsync("/upload", form);
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);

        // The page answers 200 with the error rendered, so the refusal is the message.
        var html = await response.Content.ReadAsStringAsync();
        StringAssert.Contains(html, "Only .radpack and .rad files are accepted");
    }

    /// <summary>
    /// The edit page is the website's half of the same CRUD the game drives through the JSON API:
    /// only the owner (or an administrator) may reach it, and a rename is applied in place.
    /// </summary>
    [TestMethod]
    public async Task EditPage_RenamesTheOwnersUpload()
    {
        using var factory = new ArchiveAppFactory();
        using var client = Browser(factory);
        await SignUpAsync(client, "artist");
        var id = await SeedOwnedAsync(factory, "artist", "old name");

        var page = await client.GetStringAsync($"/asset/{id}/edit");
        StringAssert.Contains(page, "old name");

        var token = ExtractAntiforgery(page);
        var response = await client.PostAsync(
            $"/asset/{id}/edit?handler=Update",
            new FormUrlEncodedContent(
                new Dictionary<string, string>
                {
                    ["Name"] = "new name",
                    ["Description"] = "edited on the website",
                    ["IsPublic"] = "true",
                    ["__RequestVerificationToken"] = token
                }
            )
        );
        Assert.AreEqual(HttpStatusCode.Redirect, response.StatusCode);

        var detail = await client.GetStringAsync($"/asset/{id}");
        StringAssert.Contains(detail, "new name");
        StringAssert.Contains(detail, "edited on the website");
        StringAssert.Contains(detail, "<dt>Last updated</dt>");
    }

    [TestMethod]
    [DataRow(NFMWorldLibrary.Multiplayer.UserRole.Moderator)]
    [DataRow(NFMWorldLibrary.Multiplayer.UserRole.Admin)]
    public async Task PublishedCarStats_RequireStaffAndPublishAValidatedVersion(NFMWorldLibrary.Multiplayer.UserRole role)
    {
        if (ArchiveAppFactory.ValidatorPath is null)
            Assert.Inconclusive("The validator executable was not built beside the tests.");

        var source = Path.Combine(
            Path.GetDirectoryName(ArchiveAppFactory.ValidatorPath)!,
            "data",
            "models",
            "nfmm",
            "cars",
            "radicalone.rad"
        );
        if (!File.Exists(source))
            Assert.Inconclusive("The validator's data tree is missing.");

        using var factory = new ArchiveAppFactory();
        using var owner = Browser(factory);
        using var staff = Browser(factory);
        await SignUpAsync(owner, "artist");
        await SignUpAsync(staff, "reviewer");
        var id = await SeedOwnedAsync(factory, "artist", "Published car");
        string previousHash;

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ArchiveDbContext>();
            var storage = scope.ServiceProvider.GetRequiredService<FileStorage>();
            var stored = await storage.PutAsync(await File.ReadAllBytesAsync(source), CancellationToken.None);
            var asset = db.Assets.Single(row => row.Id == id);
            asset.Type = AssetType.Car;
            asset.ReviewStatus = AssetReviewStatus.Verified;
            asset.ContentHash = previousHash = stored.Hash;
            asset.StoragePath = stored.RelativePath;
            asset.SizeBytes = stored.Size;
            db.Users.Single(user => user.UsernameNormalized == "reviewer").Role = role;
            await db.SaveChangesAsync();
        }

        var editUrl = $"/asset/{id}/edit";
        var ownerPage = await owner.GetStringAsync(editUrl);
        Assert.IsFalse(ownerPage.Contains("Apply car stats"));
        var denied = await Submit(owner, ownerPage, "120");
        Assert.AreEqual(HttpStatusCode.NotFound, denied.StatusCode);

        var staffPage = await staff.GetStringAsync(editUrl);
        StringAssert.Contains(staffPage, "Apply car stats");
        var invalid = await Submit(staff, staffPage, "0");
        Assert.AreEqual(HttpStatusCode.OK, invalid.StatusCode);
        StringAssert.Contains(await invalid.Content.ReadAsStringAsync(), "The model is missing its Powerloss stat.");
        var beforeSave = DateTimeOffset.UtcNow;
        var saved = await Submit(staff, staffPage, "4200000");
        Assert.AreEqual(HttpStatusCode.Redirect, saved.StatusCode, await saved.Content.ReadAsStringAsync());

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ArchiveDbContext>();
            var asset = db.Assets.Single(row => row.Id == id);
            Assert.AreNotEqual(previousHash, asset.ContentHash);
            Assert.AreEqual(AssetReviewStatus.Verified, asset.ReviewStatus);
            Assert.IsTrue(asset.UpdatedAt >= beforeSave);
            Assert.AreEqual(asset.UpdatedAt!.Value.ToUnixTimeMilliseconds(), asset.UpdatedAtUnixMs);
            var bytes = await owner.GetByteArrayAsync($"/assets/{asset.ContentHash}");
            var model = (RadpackRad3d)RadpackSerializer.Deserialize(bytes);
            Assert.AreEqual(4200000, model.Rad.Stats.Powerloss);
            var original = NFMWorldLibrary.Rad.RadParser.ParseRad(await File.ReadAllTextAsync(source), "original");
            Assert.AreEqual(original.Stats with { Powerloss = 4200000 }, model.Rad.Stats);
            Assert.AreEqual(original.Polys.Length, model.Rad.Polys.Length);
        }

        var stale = await Submit(staff, staffPage, "4500000");
        StringAssert.Contains(await stale.Content.ReadAsStringAsync(), "The published car has changed");

        Task<HttpResponseMessage> Submit(HttpClient client, string page, string value) => client.PostAsync(
            editUrl + "?handler=Stats",
            new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["__RequestVerificationToken"] = ExtractAntiforgery(page),
                ["StatsVersion"] = previousHash,
                ["StatsValues[powerloss]"] = value
            })
        );
    }

    [TestMethod]
    public async Task PublishedStageCode_RequiresAdminAndPublishesAValidatedStage()
    {
        if (ArchiveAppFactory.ValidatorPath is null)
            Assert.Inconclusive("The validator executable was not built beside the tests.");

        using var factory = new ArchiveAppFactory();
        using var owner = Browser(factory);
        using var moderator = Browser(factory);
        using var admin = Browser(factory);
        await SignUpAsync(owner, "artist");
        await SignUpAsync(moderator, "reviewer");
        await SignUpAsync(admin, "admin");
        var id = await SeedOwnedAsync(factory, "artist", "Published stage");
        const string track = "test/music.wav";
        var model = RadParser.ParseRad("", "custom/road");
        var stage = StageLoader.FromLines(
            "course",
            ["name(Course)", "nlaps(3)", "soundtrack(test,music.wav)", "set(custom/road,100,200,90)"],
            (name, _) => name == model.FileName ? model : null
        );
        var music = new byte[] { 1, 2, 3 };
        var packed = StockCatalog.PackageStage(
            "course",
            stage,
            new Dictionary<string, StageMusic> { [track] = new(track, music) }
        );
        string previousHash;
        string pendingHash;

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ArchiveDbContext>();
            var storage = scope.ServiceProvider.GetRequiredService<FileStorage>();
            var stored = await storage.PutAsync(packed, default);
            var asset = db.Assets.Single(row => row.Id == id);
            asset.ReviewStatus = AssetReviewStatus.Verified;
            asset.IsContentLocked = true;
            asset.ContentHash = previousHash = stored.Hash;
            asset.StoragePath = stored.RelativePath;
            asset.SizeBytes = stored.Size;
            var pending = await storage.PutAsync(StockCatalog.PackageStage("course", new StageLoader { nlaps = 6 }), default);
            pendingHash = pending.Hash;
            db.AssetPendingVersions.Add(new AssetPendingVersion
            {
                AssetId = id, ContentHash = pending.Hash, StoragePath = pending.RelativePath, SizeBytes = pending.Size
            });
            db.Users.Single(user => user.UsernameNormalized == "reviewer").Role = UserRole.Moderator;
            db.Users.Single(user => user.UsernameNormalized == "admin").Role = UserRole.Admin;
            var stageKey = GameplayIdentity.Stage(stage);
            GameplayKeyFixtures.AddKey(db, previousHash, AssetType.Stage, stageKey);
            GameplayKeyFixtures.AddKeyedStock(db, AssetType.Car, new string('c', 64), new string('b', 64));
            db.TimeTrials.Add(new TimeTrial
            {
                UserId = asset.OwnerId!.Value, StageHash = previousHash, CarHash = new string('c', 64),
                StageKey = stageKey, CarKey = new string('b', 64),
                StageName = "Course", CarName = "Car", StoragePath = "00/fixture"
            });
            await db.SaveChangesAsync();
        }

        var editUrl = $"/asset/{id}/edit";

        foreach (var client in new[] { owner, moderator })
        {
            var page = await client.GetStringAsync(editUrl);
            Assert.IsFalse(page.Contains("Apply stage code", StringComparison.Ordinal));
            using var denied = await Submit(client, page, "nlaps(4)");
            Assert.AreEqual(HttpStatusCode.NotFound, denied.StatusCode);
        }

        var editor = await admin.GetStringAsync(editUrl);
        StringAssert.Contains(editor, "Apply stage code");
        var textarea = Regex.Match(
            editor,
            """<textarea\b[^>]*\bname="StageSource"[^>]*>(.*?)</textarea>""",
            RegexOptions.Singleline
        );
        Assert.IsTrue(textarea.Success);
        var code = WebUtility.HtmlDecode(textarea.Groups[1].Value).Trim();
        StringAssert.Contains(code, "nlaps(3)");
        StringAssert.Contains(code, "set(custom/road,100,200,");
        using var invalid = await Submit(admin, editor, code.Replace("nlaps(3)", "nlaps(bad)", StringComparison.Ordinal));
        Assert.AreEqual(HttpStatusCode.OK, invalid.StatusCode);
        var failure = await invalid.Content.ReadAsStringAsync();
        StringAssert.Contains(failure, "Line 2");
        StringAssert.Contains(failure, "nlaps(bad)");
        CollectionAssert.AreEqual(packed, await owner.GetByteArrayAsync($"/assets/{previousHash}"));

        var updatedCode = code.Replace("nlaps(3)", "nlaps(5)", StringComparison.Ordinal)
            .Replace("set(custom/road,100,200,", "set(custom/road,300,200,", StringComparison.Ordinal)
                          + "\nlava(0.75)\n";
        using var saved = await Submit(admin, editor, updatedCode);
        Assert.AreEqual(HttpStatusCode.Redirect, saved.StatusCode, await saved.Content.ReadAsStringAsync());

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ArchiveDbContext>();
            var asset = db.Assets.Single(row => row.Id == id);
            Assert.AreNotEqual(previousHash, asset.ContentHash);
            Assert.AreEqual(AssetReviewStatus.Verified, asset.ReviewStatus);
            Assert.IsTrue(asset.IsContentLocked);
            Assert.AreEqual(pendingHash, db.AssetPendingVersions.Single().ContentHash);
            Assert.IsTrue(db.TimeTrials.Single().IsValid, "a replacement leaves the old board as an Old board");
            var bytes = await owner.GetByteArrayAsync($"/assets/{asset.ContentHash}");
            var updated = (RadpackStage)RadpackSerializer.Deserialize(bytes);
            Assert.AreEqual((ushort)5, updated.Stage.nlaps);
            Assert.AreEqual(0.75f, updated.Stage.Physics.Lava);
            Assert.AreEqual("custom/road", updated.Stage.pieces.Single().Object.FileName);
            Assert.AreEqual(300, (int)updated.Stage.pieces.Single().Position.X);
            CollectionAssert.AreEqual(music, updated.Stage.EmbeddedMusic?[track]);
        }

        using var stale = await Submit(admin, editor, updatedCode);
        StringAssert.Contains(await stale.Content.ReadAsStringAsync(), "The published stage has changed");

        Task<HttpResponseMessage> Submit(HttpClient client, string page, string source) => client.PostAsync(
            editUrl + "?handler=StageCode",
            new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["__RequestVerificationToken"] = ExtractAntiforgery(page),
                ["StageCodeVersion"] = previousHash,
                ["StageSource"] = source
            })
        );
    }

    [TestMethod]
    public async Task EditPage_IsNotFoundForAStranger()
    {
        using var factory = new ArchiveAppFactory();
        using var client = Browser(factory);
        await SignUpAsync(client, "artist");
        var id = await SeedOwnedAsync(factory, "artist", "mine");

        using var stranger = Browser(factory);
        await SignUpAsync(stranger, "intruder");

        Assert.AreEqual(HttpStatusCode.NotFound, (await stranger.GetAsync($"/asset/{id}/edit")).StatusCode);
    }

    /// <summary>An unlisted upload keeps its page for the owner and staff, and for nobody else.</summary>
    [TestMethod]
    public async Task EditPage_CanUnlistAnUploadAndStillReachIt()
    {
        using var factory = new ArchiveAppFactory();
        using var client = Browser(factory);
        using var stranger = Browser(factory);
        using var moderator = Browser(factory);
        await SignUpAsync(client, "artist");
        await SignUpAsync(stranger, "intruder");
        await SignUpAsync(moderator, "reviewer");
        var id = await SeedOwnedAsync(factory, "artist", "visible");
        string hash;

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ArchiveDbContext>();
            db.Users.Single(user => user.UsernameNormalized == "reviewer").Role = UserRole.Moderator;
            await db.SaveChangesAsync();
            hash = db.Assets.Single(asset => asset.Id == id).ContentHash;
        }

        var token = ExtractAntiforgery(await client.GetStringAsync($"/asset/{id}/edit"));
        await client.PostAsync(
            $"/asset/{id}/edit?handler=Update",
            new FormUrlEncodedContent(
                new Dictionary<string, string>
                {
                    ["Name"] = "visible",
                    ["IsPublic"] = "false",
                    ["__RequestVerificationToken"] = token
                }
            )
        );

        Assert.AreEqual(HttpStatusCode.NotFound, (await stranger.GetAsync($"/asset/{id}")).StatusCode);
        Assert.AreEqual(HttpStatusCode.OK, (await client.GetAsync($"/asset/{id}/edit")).StatusCode);

        foreach (var viewer in new[] { client, moderator })
        {
            var page = await viewer.GetStringAsync($"/asset/{id}");
            StringAssert.Contains(page, $"archive/{hash}");
            StringAssert.Contains(page, "Download Stage");
            Assert.IsFalse(page.Contains("Save Stage"));
            Assert.IsFalse(page.Contains("Report this upload"));
        }

        StringAssert.Contains(await moderator.GetStringAsync("/moderation/assets?listed=false"), $"/asset/{id}/edit");
        Assert.IsFalse((await moderator.GetStringAsync("/moderation/assets?listed=true")).Contains($"/asset/{id}/edit"));

        var account = await client.GetStringAsync("/");
        StringAssert.Contains(account, "Unlisted");
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task OwnerDeleteFormsPromptForConfirmationAndDeleteTheUpload(bool editPage)
    {
        using var factory = new ArchiveAppFactory();
        using var client = Browser(factory);
        await SignUpAsync(client, "artist");
        var id = await SeedOwnedAsync(factory, "artist", "doomed");

        var path = editPage ? $"/asset/{id}/edit" : "/";
        var page = await client.GetStringAsync(path);
        StringAssert.Contains(page, "data-asset-confirmation=\"delete\" data-asset-name=\"doomed\"");
        var token = ExtractAntiforgery(page);
        var response = await client.PostAsync(
            $"{path}?handler=Delete&id={id}",
            new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = token })
        );
        Assert.AreEqual(HttpStatusCode.Redirect, response.StatusCode);

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ArchiveDbContext>();
        Assert.IsFalse(db.Assets.Any(a => a.Id == id));
    }

    [TestMethod]
    public async Task EditPage_RefusesAReplacementFileTheApiRefuses()
    {
        using var factory = new ArchiveAppFactory();
        using var client = Browser(factory);
        await SignUpAsync(client, "artist");
        var id = await SeedOwnedAsync(factory, "artist", "course");

        var token = ExtractAntiforgery(await client.GetStringAsync($"/asset/{id}/edit"));
        using var form = new MultipartFormDataContent();
        form.Add(new ByteArrayContent("not a model"u8.ToArray()), "Replacement", "notes.txt");
        form.Add(new StringContent(token), "__RequestVerificationToken");

        var response = await client.PostAsync($"/asset/{id}/edit?handler=Replace", form);
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        StringAssert.Contains(await response.Content.ReadAsStringAsync(), "Only .radpack and .rad files are accepted");
    }

    /// <summary>Registers a browser session and returns the signed-in client.</summary>
    private static async Task SignUpAsync(HttpClient client, string username)
    {
        var token = ExtractAntiforgery(
            await (await client.GetAsync("/account/login?flow=register")).Content.ReadAsStringAsync()
        );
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

    /// <summary>Seeds a row owned by <paramref name="owner"/>, creating the account when absent.</summary>
    private static async Task<int> SeedOwnedAsync(ArchiveAppFactory factory, string owner, string name)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ArchiveDbContext>();
        var user = db.Users.FirstOrDefault(u => u.UsernameNormalized == owner);

        if (user is null)
        {
            user = new User { Username = owner, UsernameNormalized = owner };
            db.Users.Add(user);
            await db.SaveChangesAsync();
        }

        var hash = new string((char)('a' + db.Assets.Count() % 26), 64);
        var asset = new Asset
        {
            ReviewStatus = AssetReviewStatus.Legacy,
            OwnerId = user.Id,
            Type = AssetType.Stage,
            Name = name,
            ContentHash = hash,
            StoragePath = $"{hash[..2]}/{hash}",
            SizeBytes = 1024,
            IsPublic = true,
            IsValidated = true
        };
        db.Assets.Add(asset);
        await db.SaveChangesAsync();

        return asset.Id;
    }

    [TestMethod]
    public async Task Administration_OnlyAdminsCanSetTheLimitUsedByWebUploads()
    {
        using var factory = new ArchiveAppFactory();
        using var admin = Browser(factory);
        using var moderator = Browser(factory);
        using var anonymous = Browser(factory);
        await SignUpAsync(admin, "adminuser");
        await SignUpAsync(moderator, "moduser");

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ArchiveDbContext>();
            db.Users.Single(user => user.UsernameNormalized == "adminuser").Role = NFMWorldLibrary.Multiplayer.UserRole.Admin;
            db.Users.Single(user => user.UsernameNormalized == "moduser").Role = NFMWorldLibrary.Multiplayer.UserRole.Moderator;
            await db.SaveChangesAsync();
        }

        Assert.AreEqual(HttpStatusCode.NotFound, (await moderator.GetAsync("/administration")).StatusCode);
        var modToken = ExtractAntiforgery(await moderator.GetStringAsync("/upload"));
        using var forbidden = await moderator.PostAsync("/administration", LimitForm(modToken, "1"));
        Assert.AreEqual(HttpStatusCode.NotFound, forbidden.StatusCode);

        using var initialResponse = await anonymous.GetAsync("/assets/limits");
        Assert.AreEqual(HttpStatusCode.OK, initialResponse.StatusCode);
        Assert.IsTrue(initialResponse.Headers.CacheControl?.NoStore == true);
        var initial = await initialResponse.Content.ReadFromJsonAsync<JsonElement>();
        Assert.AreEqual(
            ArchiveSettings.DefaultUploadMiB * ArchiveSettings.BytesPerMiB,
            initial.GetProperty("maxUploadBytes").GetInt32()
        );
        var page = await admin.GetStringAsync("/administration");
        var token = ExtractAntiforgery(page);
        StringAssert.Contains(page, "Maximum upload size (MiB)");
        using var invalid = await admin.PostAsync("/administration", LimitForm(token, "65"));
        StringAssert.Contains(await invalid.Content.ReadAsStringAsync(), "Enter a whole number between 1 and 64 MiB.");

        using var saved = await admin.PostAsync("/administration", LimitForm(token, "1"));
        Assert.AreEqual(HttpStatusCode.Redirect, saved.StatusCode);
        var limits = await admin.GetFromJsonAsync<JsonElement>("/assets/limits");
        Assert.AreEqual(ArchiveSettings.BytesPerMiB, limits.GetProperty("maxUploadBytes").GetInt32());

        var uploadPage = await moderator.GetStringAsync("/upload");
        StringAssert.Contains(uploadPage, "Maximum upload size: 1 MiB.");
        using var upload = new MultipartFormDataContent();
        upload.Add(new ByteArrayContent(new byte[ArchiveSettings.BytesPerMiB + 1]), "File", "large.radpack");
        upload.Add(new StringContent("Large asset"), "Name");
        upload.Add(new StringContent("Stage"), "Type");
        upload.Add(new StringContent(ExtractAntiforgery(uploadPage)), "__RequestVerificationToken");
        using var uploadResponse = await moderator.PostAsync("/upload", upload);
        Assert.AreEqual(HttpStatusCode.RequestEntityTooLarge, uploadResponse.StatusCode);

        var assetId = await SeedOwnedAsync(factory, "moduser", "old stage");
        var editPage = await moderator.GetStringAsync($"/asset/{assetId}/edit");
        StringAssert.Contains(editPage, "Maximum replacement size: 1 MiB.");
        using var replacement = new MultipartFormDataContent();
        replacement.Add(new ByteArrayContent(new byte[ArchiveSettings.BytesPerMiB + 1]), "Replacement", "large.radpack");
        replacement.Add(new StringContent(ExtractAntiforgery(editPage)), "__RequestVerificationToken");
        using var replacementResponse = await moderator.PostAsync($"/asset/{assetId}/edit?handler=Replace", replacement);
        Assert.AreEqual(HttpStatusCode.RequestEntityTooLarge, replacementResponse.StatusCode);
    }

    private static FormUrlEncodedContent LimitForm(string token, string limit) => new(
        new Dictionary<string, string> { ["__RequestVerificationToken"] = token, ["UploadLimitMiB"] = limit }
    );

    [TestMethod]
    public async Task AssetReview_BlocksPublicAccessUntilModeratorVerifiesTheCurrentFile()
    {
        using var factory = new ArchiveAppFactory();
        using var owner = Browser(factory);
        using var moderator = Browser(factory);
        await SignUpAsync(owner, "artist");
        await SignUpAsync(moderator, "reviewer");
        var id = await SeedOwnedAsync(factory, "artist", "Pending course");
        string hash;

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ArchiveDbContext>();
            var storage = scope.ServiceProvider.GetRequiredService<FileStorage>();
            var stored = await storage.PutAsync("RAD-test"u8.ToArray(), CancellationToken.None);
            var asset = db.Assets.Single(row => row.Id == id);
            asset.ReviewStatus = AssetReviewStatus.Pending;
            asset.StoragePath = stored.RelativePath;
            asset.ContentHash = hash = stored.Hash;
            db.Users.Single(user => user.UsernameNormalized == "reviewer").Role = NFMWorldLibrary.Multiplayer.UserRole.Moderator;
            await db.SaveChangesAsync();
        }

        Assert.AreEqual(HttpStatusCode.NotFound, (await owner.GetAsync($"/asset/{id}")).StatusCode);
        Assert.AreEqual(HttpStatusCode.NotFound, (await owner.GetAsync($"/assets/meta/{hash}")).StatusCode);
        Assert.AreEqual(HttpStatusCode.NotFound, (await owner.GetAsync($"/assets/{hash}")).StatusCode);
        Assert.IsFalse((await owner.GetStringAsync("/browse")).Contains("Pending course"));
        Assert.IsFalse((await owner.GetStringAsync("/assets/search?query=Pending")).Contains(hash));

        var reviewLink = $"/moderation/assets?handler=ReviewFile&id={id}&hash={hash}";
        Assert.AreEqual(HttpStatusCode.NotFound, (await owner.GetAsync(reviewLink)).StatusCode);
        using var downloaded = await moderator.GetAsync(reviewLink);
        Assert.AreEqual(HttpStatusCode.OK, downloaded.StatusCode);
        Assert.IsTrue(downloaded.Headers.CacheControl?.NoStore == true);
        Assert.AreEqual("RAD-test", await downloaded.Content.ReadAsStringAsync());

        var page = await moderator.GetStringAsync("/moderation/assets?pending=true");
        StringAssert.Contains(page, "Pending course");
        const string rejectPrompt = "data-asset-confirmation=\"reject\" data-asset-name=\"Pending course\"";
        const string takedownPrompt = "data-asset-confirmation=\"takedown\" data-asset-name=\"Pending course\"";
        StringAssert.Contains(page, rejectPrompt);
        StringAssert.Contains(page, takedownPrompt);
        var editPage = await moderator.GetStringAsync($"/asset/{id}/edit");
        StringAssert.Contains(editPage, takedownPrompt);
        var moderatorToken = ExtractAntiforgery(page);
        var ownerToken = ExtractAntiforgery(await owner.GetStringAsync($"/asset/{id}/edit"));
        Assert.AreEqual(HttpStatusCode.NotFound, (await Review(owner, ownerToken, "Verify", hash)).StatusCode);

        Assert.AreEqual(
            HttpStatusCode.Redirect,
            (await Review(moderator, moderatorToken, "Verify", new string('0', 64))).StatusCode
        );
        Assert.AreEqual(HttpStatusCode.NotFound, (await owner.GetAsync($"/asset/{id}")).StatusCode);

        Assert.AreEqual(HttpStatusCode.Redirect, (await Review(moderator, moderatorToken, "Verify", hash)).StatusCode);
        Assert.AreEqual(HttpStatusCode.OK, (await owner.GetAsync($"/asset/{id}")).StatusCode);
        Assert.AreEqual(HttpStatusCode.OK, (await owner.GetAsync($"/assets/{hash}")).StatusCode);
        StringAssert.Contains(await owner.GetStringAsync("/assets/search?query=Pending"), hash);

        var moderatorPage = await moderator.GetStringAsync($"/asset/{id}");
        StringAssert.Contains(moderatorPage, "Verified by");
        StringAssert.Contains(moderatorPage, "reviewer");
        var ownerAssetPage = await owner.GetStringAsync($"/asset/{id}");
        Assert.IsFalse(ownerAssetPage.Contains("Verified by", StringComparison.Ordinal));
        Assert.IsFalse(ownerAssetPage.Contains("reviewer", StringComparison.Ordinal));

        Assert.AreEqual(HttpStatusCode.Redirect, (await Review(moderator, moderatorToken, "Reject", hash)).StatusCode);
        Assert.AreEqual(HttpStatusCode.NotFound, (await owner.GetAsync($"/assets/{hash}")).StatusCode);
        Assert.IsFalse((await owner.GetStringAsync("/assets/search?query=Pending")).Contains(hash));
        StringAssert.Contains(await owner.GetStringAsync($"/asset/{id}/edit"), "Rejected");

        Task<HttpResponseMessage> Review(HttpClient client, string token, string action, string version)
            => client.PostAsync(
                $"/moderation/assets?handler={action}&id={id}",
                new FormUrlEncodedContent(
                    new Dictionary<string, string> { ["__RequestVerificationToken"] = token, ["hash"] = version }
                )
            );
    }

    [TestMethod]
    public async Task ModerationAssetFiltersApplyAcrossPagesAndSurviveActions()
    {
        using var factory = new ArchiveAppFactory();
        using var moderator = Browser(factory);
        await SignUpAsync(moderator, "reviewer");
        var matchingId = await SeedOwnedAsync(factory, "track_author", "First % course");
        var otherOwnerId = await SeedOwnedAsync(factory, "other_author", "Other creator");
        string hash;

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ArchiveDbContext>();
            db.Users.Single(u => u.UsernameNormalized == "reviewer").Role = NFMWorldLibrary.Multiplayer.UserRole.Moderator;
            var match = db.Assets.Single(a => a.Id == matchingId);
            var otherOwner = db.Assets.Single(a => a.Id == otherOwnerId);
            match.ReviewStatus = otherOwner.ReviewStatus = AssetReviewStatus.Verified;
            match.TagsSearch = "#ÖPN";
            match.IsPublic = false;
            hash = match.ContentHash;

            for (int i = 0; i < 50; i++)
                db.Assets.Add(NewAsset($"Newer course {i}"));
            db.Assets.Add(NewAsset("Wrong type", type: AssetType.Car));
            db.Assets.Add(NewAsset("Wrong verification", status: AssetReviewStatus.Pending));
            db.Assets.Add(NewAsset("Wrong takedown", takenDown: true));
            await db.SaveChangesAsync();

            Asset NewAsset(
                string name,
                AssetType type = AssetType.Stage,
                AssetReviewStatus status = AssetReviewStatus.Verified,
                bool takenDown = false
            ) => new()
            {
                Name = name,
                Type = type,
                OwnerId = match.OwnerId,
                ContentHash = Guid.NewGuid().ToString("N").PadLeft(64, '0'),
                StoragePath = match.StoragePath,
                ReviewStatus = status,
                IsTakedown = takenDown
            };
        }

        const string path = "/moderation/assets";
        const string filters = "query=TRACK_AUTHOR&type=Stage&status=Verified&takedown=false";
        var first = await moderator.GetStringAsync($"{path}?{filters}");
        StringAssert.Contains(first, "Newer course 49");
        Assert.IsFalse(first.Contains($"href=\"/asset/{matchingId}/edit\""));
        Assert.IsFalse(first.Contains("Wrong "));
        Assert.IsFalse(first.Contains("Other creator"));

        var nextHref = LinkAttribute(first, "href=\"([^\"]+)\">Next page");
        var second = await moderator.GetStringAsync(nextHref);
        StringAssert.Contains(second, $"href=\"/asset/{matchingId}/edit\"");
        Assert.IsFalse(second.Contains("Newer course"));
        Assert.IsFalse(second.Contains("Other creator"));

        foreach (var query in new[] { matchingId.ToString(), hash.ToUpperInvariant(), "%25", "%23%C3%B6pn" })
        {
            var search = await moderator.GetStringAsync($"{path}?query={query}");
            StringAssert.Contains(search, $"href=\"/asset/{matchingId}/edit\"");
            Assert.IsFalse(search.Contains("Newer course"));
        }

        var rejectUrl = LinkAttribute(second, "action=\"([^\"]*handler=Reject[^\"]*)\"");
        using var rejected = await moderator.PostAsync(
            rejectUrl,
            new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = ExtractAntiforgery(second),
            ["hash"] = hash
        })
        );
        Assert.AreEqual(HttpStatusCode.Redirect, rejected.StatusCode);
        var location = rejected.Headers.Location!.OriginalString;
        foreach (var filter in filters.Split('&'))
            StringAssert.Contains(location, filter);
        StringAssert.Contains(location, "after=");
        StringAssert.Contains(await moderator.GetStringAsync(location), "No assets match your search and filters.");

        static string LinkAttribute(string html, string pattern)
        {
            var match = Regex.Match(html, pattern);
            Assert.IsTrue(match.Success, pattern);

            return WebUtility.HtmlDecode(match.Groups[1].Value);
        }
    }

    [TestMethod]
    public async Task ModerationViewsShareNavigationOrderAndHighlightTheCurrentView()
    {
        using var factory = new ArchiveAppFactory();
        using var moderator = Browser(factory);
        await SignUpAsync(moderator, "reviewer");

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ArchiveDbContext>();
            db.Users.Single(u => u.UsernameNormalized == "reviewer").Role = NFMWorldLibrary.Multiplayer.UserRole.Moderator;
            await db.SaveChangesAsync();
        }

        string[] links =
        [
            "/moderation", "/moderation/assets?pending=true", "/moderation/assets?removed=true",
            "/moderation/assets", "/moderation/reports", "/moderation/timetrials", "/moderation/stock-stages"
        ];
        string[] labels =
        [
            "Users", "Pending verification", "Rejected and taken down", "All assets", "Reports", "Time trials",
            "Retired stock stages"
        ];

        foreach (var active in links)
        {
            var html = await moderator.GetStringAsync(active);
            var nav = Regex.Match(html, "<nav class=\"moderation-nav\"[^>]*>(.*?)</nav>", RegexOptions.Singleline);
            Assert.IsTrue(nav.Success, active);
            var tabs = Regex.Matches(nav.Groups[1].Value, "<a([^>]*)>([^<]*)</a>").ToArray();

            CollectionAssert.AreEqual(
                links,
                tabs.Select(tab =>
                WebUtility.HtmlDecode(Regex.Match(tab.Groups[1].Value, "href=\"([^\"]*)\"").Groups[1].Value)).ToArray()
            );
            CollectionAssert.AreEqual(labels, tabs.Select(tab => tab.Groups[2].Value).ToArray());
            Assert.AreEqual(
                Array.IndexOf(links, active),
                Array.FindIndex(tabs, tab =>
                tab.Groups[1].Value.Contains("aria-current=\"page\"", StringComparison.Ordinal))
            );
            Assert.AreEqual(
                1,
                tabs.Count(tab => tab.Groups[1].Value.Contains(
                        "aria-current=\"page\"",
                        StringComparison
                            .Ordinal
                    )
            )
            );
        }
    }

    [TestMethod]
    public async Task ModerationRemovedViewIncludesEitherStatusAndKeepsTheViewAfterRestore()
    {
        using var factory = new ArchiveAppFactory();
        using var moderator = Browser(factory);
        using var owner = Browser(factory);
        await SignUpAsync(moderator, "reviewer");
        await SignUpAsync(owner, "artist");
        var rejectedId = await SeedOwnedAsync(factory, "artist", "Rejected course");
        var takenDownId = await SeedOwnedAsync(factory, "artist", "Taken down course");
        var bothId = await SeedOwnedAsync(factory, "artist", "Rejected and hidden course");
        var listedId = await SeedOwnedAsync(factory, "artist", "Listed course");

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ArchiveDbContext>();
            db.Users.Single(u => u.UsernameNormalized == "reviewer").Role = NFMWorldLibrary.Multiplayer.UserRole.Moderator;
            db.Assets.Single(a => a.Id == rejectedId).ReviewStatus = AssetReviewStatus.Rejected;
            db.Assets.Single(a => a.Id == takenDownId).IsTakedown = true;
            var both = db.Assets.Single(a => a.Id == bothId);
            both.ReviewStatus = AssetReviewStatus.Rejected;
            both.IsTakedown = true;
            await db.SaveChangesAsync();
        }

        const string url = "/moderation/assets?removed=true";
        Assert.AreEqual(HttpStatusCode.NotFound, (await owner.GetAsync(url)).StatusCode);
        var pending = await moderator.GetStringAsync("/moderation/assets?pending=true");
        StringAssert.Contains(pending, $"href=\"{url}\"");
        var page = await moderator.GetStringAsync(url);
        StringAssert.Contains(page, "<h1>Rejected and taken down</h1>");
        StringAssert.Contains(page, EditLink(rejectedId));
        StringAssert.Contains(page, EditLink(takenDownId));
        StringAssert.Contains(page, EditLink(bothId));
        Assert.AreEqual(
            page.IndexOf(EditLink(bothId), StringComparison.Ordinal),
            page.LastIndexOf(EditLink(bothId), StringComparison.Ordinal)
        );
        Assert.IsFalse(page.Contains(EditLink(listedId)));

        var filtered = await moderator.GetStringAsync(url + "&status=Rejected");
        StringAssert.Contains(filtered, EditLink(rejectedId));
        Assert.IsFalse(filtered.Contains(EditLink(takenDownId)));

        var action = Regex.Matches(page, "action=\"([^\"]*handler=Restore[^\"]*)\"")
            .Select(form => WebUtility.HtmlDecode(form.Groups[1].Value))
            .Single(link => Regex.IsMatch(link, $"[?&]id={takenDownId}(&|$)"));
        StringAssert.Contains(action, "removed=true");
        using var restored = await moderator.PostAsync(
            action,
            new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = ExtractAntiforgery(page)
        })
        );
        Assert.AreEqual(HttpStatusCode.Redirect, restored.StatusCode);
        StringAssert.Contains(restored.Headers.Location!.OriginalString, "removed=true");
        var updated = await moderator.GetStringAsync(restored.Headers.Location);
        Assert.IsFalse(updated.Contains(EditLink(takenDownId)));
        StringAssert.Contains(updated, EditLink(rejectedId));

        static string EditLink(int id) => $"href=\"/asset/{id}/edit\"";
    }

    [TestMethod]
    public async Task VerifiedUploader_OnlyAdministratorsCanGrantOrRevoke()
    {
        using var factory = new ArchiveAppFactory();
        using var admin = Browser(factory);
        using var moderator = Browser(factory);
        using var artist = Browser(factory);
        await SignUpAsync(admin, "adminuser");
        await SignUpAsync(moderator, "moduser");
        await SignUpAsync(artist, "artist");
        int id;

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ArchiveDbContext>();
            db.Users.Single(u => u.UsernameNormalized == "adminuser").Role = NFMWorldLibrary.Multiplayer.UserRole.Admin;
            db.Users.Single(u => u.UsernameNormalized == "moduser").Role = NFMWorldLibrary.Multiplayer.UserRole.Moderator;
            id = db.Users.Single(u => u.UsernameNormalized == "artist").Id;
            await db.SaveChangesAsync();
        }

        var url = $"/moderation/user/{id}";
        var modToken = ExtractAntiforgery(await moderator.GetStringAsync(url));
        using var denied = await SetVerification(moderator, modToken, "VerifyUploader");
        StringAssert.Contains(await denied.Content.ReadAsStringAsync(), "This needs an administrator.");
        var adminToken = ExtractAntiforgery(await admin.GetStringAsync(url));
        using var granted = await SetVerification(admin, adminToken, "VerifyUploader");
        StringAssert.Contains(await granted.Content.ReadAsStringAsync(), "VerifyUploader applied.");
        using var revoked = await SetVerification(admin, adminToken, "RevokeUploaderVerification");
        StringAssert.Contains(await revoked.Content.ReadAsStringAsync(), "RevokeUploaderVerification applied.");

        using var verifyScope = factory.Services.CreateScope();
        var saved = verifyScope.ServiceProvider.GetRequiredService<ArchiveDbContext>();
        Assert.IsFalse(saved.Users.Single(user => user.Id == id).IsVerifiedUploader);
        Assert.AreEqual(2, saved.ModerationActions.Count(action => action.TargetUserId == id));

        Task<HttpResponseMessage> SetVerification(HttpClient client, string token, string handler)
            => client.PostAsync(
                $"{url}?handler={handler}",
                new FormUrlEncodedContent(
                    new Dictionary<string, string> { ["__RequestVerificationToken"] = token }
                )
            );
    }

    [TestMethod]
    public async Task PublicProfiles_LinkVerifiedCreatorsAndListOnlyPublicUploads()
    {
        using var factory = new ArchiveAppFactory();
        using var visitor = Browser(factory);
        var publicId = await SeedOwnedAsync(factory, "artist", "Visible course");
        var privateId = await SeedOwnedAsync(factory, "artist", "Hidden course");
        var pendingId = await SeedOwnedAsync(factory, "artist", "Pending course");
        var deletedAssetId = await SeedOwnedAsync(factory, "erased", "Old course");
        var ordinaryAssetId = await SeedOwnedAsync(factory, "ordinary", "Ordinary course");
        int profileId, deletedId, ordinaryId;
        string hash;

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ArchiveDbContext>();
            var creator = db.Users.Single(user => user.UsernameNormalized == "artist");
            creator.IsVerifiedUploader = true;
            profileId = creator.Id;
            var deleted = db.Users.Single(user => user.UsernameNormalized == "erased");
            deleted.DeletedAt = DateTimeOffset.UtcNow;
            deleted.IsVerifiedUploader = true;
            deletedId = deleted.Id;
            ordinaryId = db.Users.Single(user => user.UsernameNormalized == "ordinary").Id;
            hash = db.Assets.Single(asset => asset.Id == publicId).ContentHash;
            db.Assets.Single(asset => asset.Id == privateId).IsPublic = false;
            db.Assets.Single(asset => asset.Id == pendingId).ReviewStatus = AssetReviewStatus.Pending;
            await db.SaveChangesAsync();
        }

        var profile = await visitor.GetStringAsync($"/profile/{profileId}");
        StringAssert.Contains(profile, """<span aria-hidden="true">Verified</span>""");
        const string verifiedBadge = "aria-label=\"Verified\"";
        StringAssert.Contains(profile, verifiedBadge);
        StringAssert.Contains(profile, "View assets");
        StringAssert.Contains(profile, "1 published asset");
        Assert.IsFalse(profile.Contains("Visible course"));
        var authoredBrowse = await visitor.GetStringAsync("/browse?query=%40artist");
        StringAssert.Contains(authoredBrowse, "Visible course");
        Assert.IsFalse(authoredBrowse.Contains("Hidden course"));
        Assert.IsFalse(authoredBrowse.Contains("Pending course"));
        Assert.IsFalse(authoredBrowse.Contains("Ordinary course"));

        var detail = await visitor.GetStringAsync($"/asset/{publicId}");
        StringAssert.Contains(detail, $"href=\"/profile/{profileId}\"");
        StringAssert.Contains(detail, verifiedBadge);
        var browse = await visitor.GetStringAsync("/browse?query=Visible");
        StringAssert.Contains(browse, $"href=\"/profile/{profileId}\"");
        StringAssert.Contains(browse, verifiedBadge);

        var directory = await visitor.GetStringAsync("/profiles?query=ARTIST");
        StringAssert.Contains(directory, $"href=\"/profile/{profileId}\"");
        Assert.IsFalse(directory.Contains($"href=\"/profile/{ordinaryId}\""));
        Assert.AreEqual(HttpStatusCode.NotFound, (await visitor.GetAsync($"/profile/{deletedId}")).StatusCode);
        var deletedDetail = await visitor.GetStringAsync($"/asset/{deletedAssetId}");
        StringAssert.Contains(deletedDetail, "Deleted account");
        Assert.IsFalse(deletedDetail.Contains($"href=\"/profile/{deletedId}\""));
        Assert.IsFalse((await visitor.GetStringAsync($"/asset/{ordinaryAssetId}")).Contains("class=\"verified-uploader\""));

        var assetInfo = await visitor.GetFromJsonAsync<JsonElement>($"/assets/meta/{hash}");
        Assert.IsTrue(assetInfo.GetProperty("authorVerified").GetBoolean());
        var search = await visitor.GetFromJsonAsync<JsonElement>("/assets/search?query=Visible");
        Assert.IsTrue(search.GetProperty("items")[0].GetProperty("authorVerified").GetBoolean());
    }

    [TestMethod]
    public async Task StageThumbnail_OwnerAndAdminCanPublishAndResetAnAuthorizedCapture()
    {
        using var factory = new ArchiveAppFactory { GamePreviewUrl = "https://game.example" };
        using var owner = Browser(factory);
        using var moderator = Browser(factory);
        using var admin = Browser(factory);
        using var visitor = Browser(factory);
        await SignUpAsync(owner, "artist");
        await SignUpAsync(moderator, "moduser");
        await SignUpAsync(admin, "adminuser");
        var id = await SeedOwnedAsync(factory, "artist", "Course");
        var carId = await SeedOwnedAsync(factory, "artist", "Car");

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ArchiveDbContext>();
        db.Users.Single(user => user.UsernameNormalized == "adminuser").Role = NFMWorldLibrary.Multiplayer.UserRole.Admin;
        db.Users.Single(user => user.UsernameNormalized == "moduser").Role = NFMWorldLibrary.Multiplayer.UserRole.Moderator;
        db.Assets.Single(asset => asset.Id == carId).Type = AssetType.Car;
        await db.SaveChangesAsync();

        var stage = db.Assets.Single(asset => asset.Id == id);
        var path = Path.Combine(scope.ServiceProvider.GetRequiredService<FileStorage>().Root, stage.StoragePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        byte[] source = [1, 2, 3];
        await File.WriteAllBytesAsync(path, source);
        await File.WriteAllBytesAsync(path + ".thumb-2.webp", [1]);

        var url = $"/asset/{id}/thumbnail";
        var sourceUrl = $"{url}?handler=Source&version={stage.ContentHash}";
        var customUrl = $"/browse/thumbnails/{id}/{stage.ContentHash}/3.webp";
        StringAssert.Contains(await owner.GetStringAsync($"/asset/{id}"), "Edit thumbnail");
        Assert.IsFalse((await moderator.GetStringAsync($"/asset/{id}")).Contains("Edit thumbnail"));
        Assert.AreEqual(HttpStatusCode.Redirect, (await visitor.GetAsync(url)).StatusCode);
        Assert.AreEqual(HttpStatusCode.NotFound, (await visitor.GetAsync(sourceUrl)).StatusCode);
        Assert.AreEqual(HttpStatusCode.NotFound, (await moderator.GetAsync(url)).StatusCode);
        Assert.AreEqual(HttpStatusCode.NotFound, (await admin.GetAsync($"/asset/{carId}/thumbnail")).StatusCode);
        CollectionAssert.AreEqual(source, await owner.GetByteArrayAsync(sourceUrl));
        Assert.AreEqual(0, stage.DownloadCount);

        var ownerToken = ExtractAntiforgery(await owner.GetStringAsync(url));
        var adminToken = ExtractAntiforgery(await admin.GetStringAsync(url));
        var moderatorToken = ExtractAntiforgery(await moderator.GetStringAsync("/upload"));
        byte[] image = Convert.FromBase64String(
            "UklGRkYBAABXRUJQVlA4IDoBAABwHwCdASrgAQ4BPxGIwVosKSckICgBgCIJaW7hd2EbQAnsSmimimimimimimimimQ+28ykykykykykykykykw99snIe+2TkPfbJyHwH6Xa8XJyHvtk5D32ygZeLk5D32ych77ZOQ+hfS7Xi5OQ99snIe+2Yy09snIe+2TkPfbJyIgeTkPfbJyHvtk5D325l+ntk5D32ych77ZOR/zych77ZOQ99snIe/AEA99snIe+2TkPfbJziIuTkPfbJyHvtk5D4D9LteLk5D32ych77ZQMvFych77ZOQ99snIfQvpdrxcnIe+2TkPfbMZae2TkPfbJyHvtk5EQPJyHvtk5D32ych70gAD+/oU//WuVq0q3/wbJFNfU6ABoAGgAaABoAGgAaABoAGgARWQIAAAAAAAAAAAAAAAAAAAAAA=="
        );
        Assert.AreEqual(HttpStatusCode.NotFound, await Save(moderator, moderatorToken, stage.ContentHash, image));
        Assert.AreEqual(HttpStatusCode.Conflict, await Save(owner, ownerToken, "old", image));
        Assert.AreEqual(HttpStatusCode.BadRequest, await Save(owner, ownerToken, stage.ContentHash, new byte[40]));
        Assert.AreEqual(HttpStatusCode.NoContent, await Save(owner, ownerToken, stage.ContentHash, image));

        var browse = await visitor.GetStringAsync("/browse");
        StringAssert.Contains(browse, customUrl);
        Assert.IsFalse(browse.Contains("browse-stage-title"));
        using var original = await visitor.GetAsync(customUrl);
        CollectionAssert.AreEqual(image, await original.Content.ReadAsByteArrayAsync());
        var updated = image.ToArray();
        updated[^1] ^= 1;
        Assert.AreEqual(HttpStatusCode.NoContent, await Save(admin, adminToken, stage.ContentHash, updated));
        using var conditional = new HttpRequestMessage(HttpMethod.Get, customUrl);
        conditional.Headers.IfNoneMatch.Add(original.Headers.ETag!);
        using var replacement = await visitor.SendAsync(conditional);
        Assert.AreEqual(HttpStatusCode.OK, replacement.StatusCode);
        Assert.AreNotEqual(original.Headers.ETag, replacement.Headers.ETag);

        stage.IsPublic = false;
        await db.SaveChangesAsync();
        Assert.AreEqual(HttpStatusCode.NotFound, (await visitor.GetAsync(customUrl)).StatusCode);
        CollectionAssert.AreEqual(source, await admin.GetByteArrayAsync(sourceUrl));
        stage.IsPublic = true;
        await db.SaveChangesAsync();

        using var reset = await owner.PostAsync(
            $"{url}?handler=Reset",
            new FormUrlEncodedContent(
                new Dictionary<string, string> { ["__RequestVerificationToken"] = ownerToken, ["Version"] = stage.ContentHash }
            )
        );
        Assert.AreEqual(HttpStatusCode.NoContent, reset.StatusCode);
        Assert.AreEqual(HttpStatusCode.NotFound, (await visitor.GetAsync(customUrl)).StatusCode);
        var automatic = await visitor.GetStringAsync("/browse");
        StringAssert.Contains(automatic, $"/{stage.ContentHash}/2.webp");
        StringAssert.Contains(automatic, "browse-stage-title");

        async Task<HttpStatusCode> Save(HttpClient client, string token, string version, byte[] bytes)
        {
            using var form = new MultipartFormDataContent();
            form.Add(new StringContent(token), "__RequestVerificationToken");
            form.Add(new StringContent(version), "Version");
            form.Add(new ByteArrayContent(bytes), "Image", "thumbnail.webp");
            using var response = await client.PostAsync($"{url}?handler=Save", form);

            return response.StatusCode;
        }
    }

    [TestMethod]
    public async Task ModerationTimeTrials_DeleteRemovesTheRowAndItsFile()
    {
        using var factory = new ArchiveAppFactory();
        using var moderator = Browser(factory);
        await SignUpAsync(moderator, "ttreviewer");

        var (id, path) = await SeedTimeTrialAsync(factory, "ttoffender", "1st");

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ArchiveDbContext>();
            db.Users.Single(user => user.UsernameNormalized == "ttreviewer").Role =
                NFMWorldLibrary.Multiplayer.UserRole.Moderator;
            await db.SaveChangesAsync();
        }

        var page = await moderator.GetStringAsync("/moderation/timetrials");
        StringAssert.Contains(page, "ttoffender");
        StringAssert.Contains(page, "1st");
        var token = ExtractAntiforgery(page);

        var response = await moderator.PostAsync(
            $"/moderation/timetrials?handler=Delete&id={id}",
            new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = token })
        );
        Assert.AreEqual(HttpStatusCode.Redirect, response.StatusCode);

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ArchiveDbContext>();
            Assert.IsFalse(db.TimeTrials.Any(entry => entry.Id == id));
        }

        var storage = factory.Services.GetRequiredService<FileStorage>();
        Assert.IsFalse(storage.Exists(path));
    }

    [TestMethod]
    public async Task ModerationTimeTrials_ClearAllIsAdministratorOnly()
    {
        using var factory = new ArchiveAppFactory();
        using var moderator = Browser(factory);
        await SignUpAsync(moderator, "ttmod");
        var (_, _) = await SeedTimeTrialAsync(factory, "racer-a", "2nd");
        var (_, _) = await SeedTimeTrialAsync(factory, "racer-b", "3rd");

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ArchiveDbContext>();
            db.Users.Single(user => user.UsernameNormalized == "ttmod").Role =
                NFMWorldLibrary.Multiplayer.UserRole.Moderator;
            await db.SaveChangesAsync();
        }

        var page = await moderator.GetStringAsync("/moderation/timetrials");
        var token = ExtractAntiforgery(page);
        var denied = await moderator.PostAsync(
            "/moderation/timetrials?handler=DeleteAll",
            new FormUrlEncodedContent(
                new Dictionary<string, string> { ["__RequestVerificationToken"] = token, ["confirm"] = "DELETE" }
            )
        );
        Assert.AreEqual(HttpStatusCode.NotFound, denied.StatusCode);

        using var admin = Browser(factory);
        await SignUpAsync(admin, "ttadmin");

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ArchiveDbContext>();
            db.Users.Single(user => user.UsernameNormalized == "ttadmin").Role =
                NFMWorldLibrary.Multiplayer.UserRole.Admin;
            await db.SaveChangesAsync();
        }

        var adminPage = await admin.GetStringAsync("/moderation/timetrials");
        StringAssert.Contains(adminPage, "Start from a clean slate");
        var clear = await admin.PostAsync(
            "/moderation/timetrials?handler=DeleteAll",
            new FormUrlEncodedContent(
                new Dictionary<string, string>
                {
                    ["__RequestVerificationToken"] = ExtractAntiforgery(adminPage), ["confirm"] = "DELETE"
                }
            )
        );
        Assert.AreEqual(HttpStatusCode.Redirect, clear.StatusCode);

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ArchiveDbContext>();
            Assert.AreEqual(0, db.TimeTrials.Count());
        }
    }

    private static async Task<(int Id, string Path)> SeedTimeTrialAsync(
        ArchiveAppFactory factory,
        string username,
        string stageName
    )
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ArchiveDbContext>();
        var storage = scope.ServiceProvider.GetRequiredService<FileStorage>();
        var stored = await storage.PutAsync(
            System.Text.Encoding.UTF8.GetBytes($"replay-{username}"),
            CancellationToken.None
        );
        var entry = new TimeTrial
        {
            User = new User { Username = username, UsernameNormalized = username },
            StageHash = new string('a', 64),
            CarHash = new string('b', 64),
            StageName = stageName,
            CarName = "nfmm/radicalone",
            StoragePath = stored.RelativePath,
            TotalTicks = 1234,
            ReplayVersion = NFMWorldLibrary.Files.SavedTimeTrial.CURRENT_VERSION
        };
        db.TimeTrials.Add(entry);
        await db.SaveChangesAsync();

        return (entry.Id, stored.RelativePath);
    }

    private static string ExtractAntiforgery(string html)
    {
        // Attribute order is Razor's business; match the input element and pull value out of it.
        var tag = Regex.Match(html, "<input[^>]*__RequestVerificationToken[^>]*>");
        Assert.IsTrue(tag.Success, "the sign-in page has no antiforgery token");

        var value = Regex.Match(tag.Value, "value=\"([^\"]+)\"");
        Assert.IsTrue(value.Success, "the antiforgery input has no value");

        return value.Groups[1].Value;
    }
}
