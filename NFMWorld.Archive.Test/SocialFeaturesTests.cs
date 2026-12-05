using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using NFMWorld.Archive.Data;
using NFMWorldLibrary.Multiplayer;

namespace NFMWorld.Archive.Test;

[TestClass]
public class SocialFeaturesTests
{
    private static readonly byte[] TinyPng =
        [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 0, 0, 0, 0, 0];

    private static HttpClient Browser(ArchiveAppFactory factory)
        => factory.CreateClient(
            new WebApplicationFactoryClientOptions { HandleCookies = true, AllowAutoRedirect = false }
        );

    private static string ExtractAntiforgery(string html)
    {
        var tag = Regex.Match(html, "<input[^>]*__RequestVerificationToken[^>]*>");
        Assert.IsTrue(tag.Success, "page has no antiforgery token");
        var value = Regex.Match(tag.Value, "value=\"([^\"]+)\"");

        return value.Groups[1].Value;
    }

    private static async Task SignUpAsync(HttpClient client, string username)
    {
        var page = await client.GetAsync("/account/login?flow=register");
        var token = ExtractAntiforgery(await page.Content.ReadAsStringAsync());
        var response = await client.PostAsync(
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
        Assert.AreEqual(HttpStatusCode.Redirect, response.StatusCode);
    }

    private static async Task<int> SeedAssetAsync(
        ArchiveAppFactory factory,
        string owner,
        string name,
        AssetType type = AssetType.Stage,
        DateTimeOffset? createdAt = null
    )
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ArchiveDbContext>();
        var user = db.Users.FirstOrDefault(row => row.UsernameNormalized == owner);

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
            Type = type,
            Name = name,
            ContentHash = hash,
            StoragePath = $"{hash[..2]}/{hash}",
            SizeBytes = 1024,
            IsPublic = true,
            IsValidated = true,
            CreatedAt = createdAt ?? DateTimeOffset.UtcNow
        };
        db.Assets.Add(asset);
        await db.SaveChangesAsync();

        return asset.Id;
    }

    private static async Task<int> UserIdAsync(ArchiveAppFactory factory, string username)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ArchiveDbContext>();

        return db.Users.Single(row => row.UsernameNormalized == username).Id;
    }

    private static async Task SetRoleAsync(ArchiveAppFactory factory, string username, UserRole role)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ArchiveDbContext>();
        db.Users.Single(row => row.UsernameNormalized == username).Role = role;
        await db.SaveChangesAsync();
    }

    private static async Task<HttpResponseMessage> PostFormAsync(
        HttpClient client,
        string url,
        string pageUrl,
        Dictionary<string, string> fields
    )
    {
        var page = await client.GetStringAsync(pageUrl);
        fields["__RequestVerificationToken"] = ExtractAntiforgery(page);

        return await client.PostAsync(url, new FormUrlEncodedContent(fields));
    }

    [TestMethod]
    public async Task SocialMigrationBackfill_ParsesStoredDateTimeOffsetText()
    {
        var path = Path.Combine(Path.GetTempPath(), "nfmw-social-" + Guid.NewGuid().ToString("N") + ".db");

        try
        {
            await using var connection = new SqliteConnection($"Data Source={path}");
            await connection.OpenAsync();
            var command = connection.CreateCommand();
            command.CommandText =
                """
                CREATE TABLE "Assets" (
                    "CreatedAt" TEXT NOT NULL,
                    "UpdatedAt" TEXT NULL,
                    "CreatedAtUnixMs" INTEGER NOT NULL DEFAULT 0,
                    "UpdatedAtUnixMs" INTEGER NOT NULL DEFAULT 0
                );
                INSERT INTO "Assets" VALUES ('2026-12-04 19:13:57.5517389+00:00', NULL, 0, 0);
                UPDATE "Assets"
                SET "CreatedAtUnixMs" = COALESCE(CAST(strftime('%s', "CreatedAt") AS INTEGER) * 1000, 0),
                    "UpdatedAtUnixMs" = COALESCE(
                        CAST(strftime('%s', COALESCE("UpdatedAt", "CreatedAt")) AS INTEGER) * 1000,
                        0
                    );
                """;
            await command.ExecuteNonQueryAsync();
            command.CommandText = """SELECT "CreatedAtUnixMs", "UpdatedAtUnixMs" FROM "Assets";""";
            await using var reader = await command.ExecuteReaderAsync();
            Assert.IsTrue(await reader.ReadAsync());
            var expected = new DateTimeOffset(2026, 12, 4, 19, 13, 57, TimeSpan.Zero).ToUnixTimeMilliseconds();
            Assert.AreEqual(expected, reader.GetInt64(0));
            Assert.AreEqual(expected, reader.GetInt64(1));
        }
        finally
        {
            SqliteConnection.ClearAllPools();

            if (File.Exists(path))
                File.Delete(path);
        }
    }

    [TestMethod]
    public async Task ProfileEdit_SavesBioAndAvatar_AndProfileLinksToOwnedAssets()
    {
        using var factory = new ArchiveAppFactory();
        using var client = Browser(factory);
        await SignUpAsync(client, "artist");
        var assetId = await SeedAssetAsync(factory, "artist", "Owned course");
        var userId = await UserIdAsync(factory, "artist");

        var edit = await client.GetStringAsync("/profile/edit");
        var token = ExtractAntiforgery(edit);
        using var form = new MultipartFormDataContent();
        form.Add(new StringContent("I build stages."), "Bio");
        form.Add(new StringContent(token), "__RequestVerificationToken");
        var image = new ByteArrayContent(TinyPng);
        image.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        form.Add(image, "Avatar", "avatar.png");

        var saved = await client.PostAsync("/profile/edit", form);
        Assert.AreEqual(HttpStatusCode.Redirect, saved.StatusCode, await saved.Content.ReadAsStringAsync());

        var profile = await client.GetStringAsync($"/profile/{userId}");
        StringAssert.Contains(profile, "I build stages.");
        StringAssert.Contains(profile, $"/profile/{userId}/avatar?v=");
        StringAssert.Contains(profile, "View assets");
        StringAssert.Matches(profile, new Regex("href=\"/Browse\\?query=(%40|@)artist\""));
        Assert.IsFalse(profile.Contains("Owned course"));

        var avatar = await client.GetAsync($"/profile/{userId}/avatar");
        Assert.AreEqual(HttpStatusCode.OK, avatar.StatusCode);
        Assert.AreEqual("image/png", avatar.Content.Headers.ContentType?.MediaType);
        CollectionAssert.AreEqual(TinyPng, await avatar.Content.ReadAsByteArrayAsync());

        var browse = await client.GetStringAsync("/browse?query=%40artist");
        StringAssert.Contains(browse, $"href=\"/asset/{assetId}\"");
    }

    [TestMethod]
    public async Task ProfileEdit_RejectsNonImageAvatar()
    {
        using var factory = new ArchiveAppFactory();
        using var client = Browser(factory);
        await SignUpAsync(client, "artist");
        var userId = await UserIdAsync(factory, "artist");

        var edit = await client.GetStringAsync("/profile/edit");
        var token = ExtractAntiforgery(edit);
        using var form = new MultipartFormDataContent();
        form.Add(new StringContent(token), "__RequestVerificationToken");
        form.Add(new ByteArrayContent("<script>"u8.ToArray()), "Avatar", "avatar.png");

        var response = await client.PostAsync("/profile/edit", form);
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        StringAssert.Contains(await response.Content.ReadAsStringAsync(), "Choose a PNG, JPEG or WebP image.");

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ArchiveDbContext>();
        Assert.IsNull(db.Users.Single(user => user.Id == userId).AvatarHash);
    }

    [TestMethod]
    public async Task ModeratorsCanRemoveAProfilePicture_WithoutDeletingSharedBytes()
    {
        using var factory = new ArchiveAppFactory();
        using var moderator = Browser(factory);
        using var visitor = Browser(factory);
        await SignUpAsync(moderator, "reviewer");
        await SignUpAsync(visitor, "visitor");
        await SetRoleAsync(factory, "reviewer", UserRole.Moderator);

        var storage = factory.Services.GetRequiredService<FileStorage>();
        var stored = await storage.PutAsync(TinyPng, CancellationToken.None);

        User WithAvatar(string name, UserRole role) => new()
        {
            Username = name,
            UsernameNormalized = name,
            Role = role,
            AvatarHash = stored.Hash,
            AvatarStoragePath = stored.RelativePath,
            AvatarContentType = "image/png",
            AvatarUpdatedAt = DateTimeOffset.UtcNow
        };

        var target = WithAvatar("target", UserRole.Admin);
        var other = WithAvatar("other", UserRole.User);

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ArchiveDbContext>();
            db.Users.AddRange(target, other);
            await db.SaveChangesAsync();
        }

        var profile = $"/profile/{target.Id}";
        var avatarUrl = $"{profile}/avatar?v={stored.Hash}";
        var moderatorPage = await moderator.GetStringAsync(profile);
        StringAssert.Contains(moderatorPage, "Remove profile picture");
        Assert.IsFalse((await visitor.GetStringAsync(profile)).Contains("Remove profile picture", StringComparison.Ordinal));
        using var original = await visitor.GetAsync(avatarUrl);
        Assert.AreEqual(HttpStatusCode.OK, original.StatusCode);
        Assert.IsTrue(original.Headers.CacheControl?.NoCache == true);
        Assert.IsNotNull(original.Headers.ETag);

        var denied = await PostFormAsync(
            visitor,
            $"{profile}?handler=RemoveAvatar",
            "/profile/edit",
            new() { ["avatarHash"] = stored.Hash }
        );
        Assert.AreEqual(HttpStatusCode.NotFound, denied.StatusCode);
        var stale = await PostFormAsync(
            moderator,
            $"{profile}?handler=RemoveAvatar",
            profile,
            new() { ["avatarHash"] = new string('0', 64) }
        );
        Assert.AreEqual(HttpStatusCode.Redirect, stale.StatusCode);
        StringAssert.Contains(await moderator.GetStringAsync(profile), "The profile picture changed.");
        Assert.AreEqual(HttpStatusCode.OK, (await visitor.GetAsync(avatarUrl)).StatusCode);

        var removed = await PostFormAsync(
            moderator,
            $"{profile}?handler=RemoveAvatar",
            profile,
            new() { ["avatarHash"] = stored.Hash }
        );
        Assert.AreEqual(HttpStatusCode.Redirect, removed.StatusCode);
        var cleared = await moderator.GetStringAsync(profile);
        StringAssert.Contains(cleared, "Profile picture removed.");
        StringAssert.Contains(cleared, "avatar-placeholder");
        Assert.IsFalse(cleared.Contains("Remove profile picture", StringComparison.Ordinal));
        using var revalidate = new HttpRequestMessage(HttpMethod.Get, avatarUrl);
        revalidate.Headers.IfNoneMatch.Add(original.Headers.ETag!);
        Assert.AreEqual(HttpStatusCode.NotFound, (await visitor.SendAsync(revalidate)).StatusCode);
        Assert.AreEqual(HttpStatusCode.OK, (await visitor.GetAsync($"/profile/{other.Id}/avatar")).StatusCode);
        Assert.IsTrue(storage.Exists(stored.RelativePath));

        var otherProfile = $"/profile/{other.Id}";
        var lastRemoved = await PostFormAsync(
            moderator,
            $"{otherProfile}?handler=RemoveAvatar",
            otherProfile,
            new() { ["avatarHash"] = stored.Hash }
        );
        Assert.AreEqual(HttpStatusCode.Redirect, lastRemoved.StatusCode);
        Assert.IsFalse(storage.Exists(stored.RelativePath));

        using var auditScope = factory.Services.CreateScope();
        var auditDb = auditScope.ServiceProvider.GetRequiredService<ArchiveDbContext>();
        var action = auditDb.ModerationActions.Single(row => row.TargetUserId == target.Id);
        Assert.AreEqual(ModerationActionKind.RemoveAvatar, action.Action);
        Assert.AreEqual("reviewer", action.ActorName);
        Assert.AreEqual(UserRole.Admin, auditDb.Users.Single(user => user.Id == target.Id).Role);
    }

    [TestMethod]
    public async Task Votes_AreOnePerAccount_AndStarsAppearAtFiveVotes()
    {
        using var factory = new ArchiveAppFactory { GamePreviewUrl = "https://game.example" };
        using var owner = Browser(factory);
        using var first = Browser(factory);
        using var second = Browser(factory);
        await SignUpAsync(owner, "artist");
        await SignUpAsync(first, "voterone");
        await SignUpAsync(second, "votertwo");
        var assetId = await SeedAssetAsync(factory, "artist", "Rated course");

        var ownerVote = await PostFormAsync(
            owner,
            $"/asset/{assetId}?handler=Vote&value=1",
            "/profile/edit",
            []
        );
        Assert.AreEqual(HttpStatusCode.Redirect, ownerVote.StatusCode);
        var ownerPage = await owner.GetStringAsync($"/asset/{assetId}");
        StringAssert.Contains(ownerPage, "You cannot rate your own upload.");
        StringAssert.Contains(ownerPage, ">0 votes</span>");

        var firstVote = await PostFormAsync(
            first,
            $"/asset/{assetId}?handler=Vote",
            $"/asset/{assetId}",
            new()
            {
                ["value"] = "1"
            }
        );
        Assert.AreEqual(HttpStatusCode.Redirect, firstVote.StatusCode, await firstVote.Content.ReadAsStringAsync());

        using (var voteScope = factory.Services.CreateScope())
        {
            var voteDb = voteScope.ServiceProvider.GetRequiredService<ArchiveDbContext>();
            Assert.AreEqual(1, voteDb.AssetVotes.Count(vote => vote.AssetId == assetId));
            Assert.AreEqual(1, voteDb.Assets.Single(asset => asset.Id == assetId).UpvoteCount);
        }

        var afterUp = await first.GetStringAsync($"/asset/{assetId}");
        StringAssert.Contains(afterUp, ">1 vote</span>");
        Assert.IsFalse(afterUp.Contains("of 5 votes", StringComparison.Ordinal));
        StringAssert.Contains(afterUp, "style=\"width: 0%\"");
        var detailStars = afterUp.IndexOf("class=\"asset-rating-stars\"", StringComparison.Ordinal);
        var detailTitle = afterUp.IndexOf("<h1>Rated course</h1>", StringComparison.Ordinal);
        Assert.IsTrue(detailStars >= 0 && detailTitle > detailStars);
        var voteForm = Regex.Match(afterUp, """<form\b[^>]*class="rating-actions"[^>]*>([\s\S]*?)</form>""");
        Assert.IsTrue(voteForm.Success);
        StringAssert.Contains(voteForm.Value, "data-asset-rating");
        StringAssert.Contains(voteForm.Value, "aria-pressed=\"true\" aria-label=\"Thumbs up\"");
        StringAssert.Contains(voteForm.Value, "aria-label=\"Thumbs down\"");
        await AssertBrowseStarsAsync("0%");

        using (var seedScope = factory.Services.CreateScope())
        {
            var db = seedScope.ServiceProvider.GetRequiredService<ArchiveDbContext>();
            db.AssetVotes.AddRange(
                new AssetVote
                {
                    AssetId = assetId, Value = 1, User = new User { Username = "third", UsernameNormalized = "third" }
                },
                new AssetVote
                {
                    AssetId = assetId, Value = 1, User = new User
                    {
                        Username = "fourth", UsernameNormalized = "fourth"
                    }
                },
                new AssetVote
                {
                    AssetId = assetId, Value = -1, User = new User
                    {
                        Username = "fifth", UsernameNormalized = "fifth"
                    }
                }
            );
            await db.SaveChangesAsync();
            await AssetSocial.RecountVotesAsync(db, assetId, CancellationToken.None);
        }

        var afterFourthVote = await first.GetStringAsync($"/asset/{assetId}");
        StringAssert.Contains(afterFourthVote, ">4 votes</span>");
        StringAssert.Contains(afterFourthVote, "style=\"width: 0%\"");

        await PostFormAsync(second, $"/asset/{assetId}?handler=Vote&value=1", $"/asset/{assetId}", []);
        var afterFifthVote = await second.GetStringAsync($"/asset/{assetId}");
        StringAssert.Contains(afterFifthVote, "4.0 out of 5 stars");
        StringAssert.Contains(afterFifthVote, "style=\"width: 80%\"");
        await AssertBrowseStarsAsync("80%");

        // Switching thumbs updates the existing vote and returns the rating for the page.
        await AssertVoteInPlaceAsync(-1, -1, "5 votes", "3.0 out of 5 stars", 60, "Rating saved.");
        var changed = await first.GetStringAsync($"/asset/{assetId}");
        StringAssert.Contains(changed, "3.0 out of 5 stars");

        // Pressing the same thumb removes the vote.
        await AssertVoteInPlaceAsync(-1, null, "4 votes", "Unrated", 0, "Rating removed.");
        var removed = await first.GetStringAsync($"/asset/{assetId}");
        StringAssert.Contains(removed, ">4 votes</span>");
        StringAssert.Contains(removed, "style=\"width: 0%\"");

        using var finalScope = factory.Services.CreateScope();
        var finalDb = finalScope.ServiceProvider.GetRequiredService<ArchiveDbContext>();
        Assert.AreEqual(4, finalDb.AssetVotes.Count(vote => vote.AssetId == assetId));
        Assert.AreEqual(3, finalDb.Assets.Single(asset => asset.Id == assetId).UpvoteCount);
        Assert.AreEqual(1, finalDb.Assets.Single(asset => asset.Id == assetId).DownvoteCount);

        async Task AssertVoteInPlaceAsync(int value, int? viewerVote, string count, string label, int percent, string message)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, $"/asset/{assetId}?handler=Vote");
            request.Headers.Accept.ParseAdd("application/json");
            request.Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["value"] = value.ToString(),
                ["__RequestVerificationToken"] = ExtractAntiforgery(afterFourthVote)
            });
            using var response = await first.SendAsync(request);
            Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
            var rating = await response.Content.ReadFromJsonAsync<JsonElement>();
            Assert.AreEqual(viewerVote, rating.GetProperty("viewerVote").Deserialize<int?>());
            Assert.AreEqual(count, rating.GetProperty("countLabel").GetString());
            Assert.AreEqual(label, rating.GetProperty("ratingLabel").GetString());
            Assert.AreEqual(percent, rating.GetProperty("ratingPercent").GetInt32());
            Assert.AreEqual(message, rating.GetProperty("message").GetString());
        }

        async Task AssertBrowseStarsAsync(string width)
        {
            var browse = await first.GetStringAsync("/browse");
            var stars = browse.IndexOf("class=\"asset-rating-stars\"", StringComparison.Ordinal);
            var title = browse.IndexOf("class=\"browse-name\">Rated course", StringComparison.Ordinal);
            Assert.IsTrue(stars >= 0 && title > stars);
            StringAssert.Contains(browse[stars..title], $"style=\"width: {width}\"");
        }
    }

    [TestMethod]
    public async Task Administration_PausesTheCommentSystemAndRestoresExistingThreads()
    {
        using var factory = new ArchiveAppFactory();
        using var admin = Browser(factory);
        using var moderator = Browser(factory);
        using var guest = Browser(factory);
        await SignUpAsync(admin, "adminuser");
        await SignUpAsync(moderator, "moduser");
        await SetRoleAsync(factory, "adminuser", UserRole.Admin);
        await SetRoleAsync(factory, "moduser", UserRole.Moderator);
        var assetId = await SeedAssetAsync(factory, "adminuser", "Discussion");
        var otherId = await SeedAssetAsync(factory, "adminuser", "Quiet upload");
        var page = $"/asset/{assetId}";
        var otherPage = $"/asset/{otherId}";
        const string administration = "/administration";
        const string setting = "/administration?handler=Comments";

        StringAssert.Contains(await admin.GetStringAsync(administration), "Comments are paused across the Archive.");
        Assert.IsFalse((await guest.GetStringAsync(page)).Contains("id=\"comments\"", StringComparison.Ordinal));
        var denied = await PostFormAsync(moderator, setting, "/profile/edit", new() { ["enabled"] = "true" });
        Assert.AreEqual(HttpStatusCode.NotFound, denied.StatusCode);

        await SetCommentsAsync(true);
        await PostFormAsync(admin, $"{otherPage}?handler=ToggleComments", otherPage, []);
        await PostFormAsync(admin, $"{page}?handler=Comment", page, new() { ["CommentBody"] = "Existing thread." });

        int commentId;

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ArchiveDbContext>();
            commentId = db.AssetComments.Single().Id;
        }

        var replyFields = new Dictionary<string, string>
        {
            ["CommentBody"] = "A stored reply.",
            ["parentCommentId"] = commentId.ToString()
        };
        await PostFormAsync(moderator, $"{page}?handler=Comment", page, replyFields);
        var reportPage = $"/report?kind=Comment&id={commentId}";
        var reportFields = new Dictionary<string, string>
        {
            ["Kind"] = "Comment", ["Id"] = commentId.ToString(), ["Reason"] = "Harassment"
        };
        await PostFormAsync(moderator, reportPage, reportPage, reportFields);
        int reportId;
        string hash;

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ArchiveDbContext>();
            reportId = db.Reports.Single().Id;
            hash = db.Assets.Single(asset => asset.Id == assetId).ContentHash;
        }

        await SetCommentsAsync(false);
        var hidden = await moderator.GetStringAsync(AssetSocial.CommentUrl(assetId, commentId));
        Assert.IsFalse(hidden.Contains("id=\"comments\"", StringComparison.Ordinal));
        Assert.IsFalse(hidden.Contains("Existing thread.", StringComparison.Ordinal));
        Assert.IsFalse(
            (await admin.GetStringAsync($"{page}/edit")).Contains("name=\"CommentsEnabled\"", StringComparison.Ordinal)
        );
        Assert.AreEqual(HttpStatusCode.NotFound, (await moderator.GetAsync(reportPage)).StatusCode);
        StringAssert.Contains(await moderator.GetStringAsync("/moderation/reports"), "No reports in this view.");
        Assert.IsFalse(await MetadataCommentsEnabledAsync());

        await AssertUnavailableAsync($"{page}?handler=Comment", new() { ["CommentBody"] = "Too soon." });
        await AssertUnavailableAsync($"{page}?handler=Comment", replyFields);
        await AssertUnavailableAsync($"{page}?handler=ToggleComments", []);
        await AssertUnavailableAsync($"{page}?handler=DeleteComment&commentId={commentId}", []);
        await AssertUnavailableAsync("/report", reportFields);
        await AssertUnavailableAsync($"/moderation/reports?handler=Resolve&id={reportId}", []);
        var patch = await admin.PatchAsJsonAsync($"/assets/{assetId}", new { commentsEnabled = false });
        Assert.AreEqual(HttpStatusCode.Conflict, patch.StatusCode);

        await SetCommentsAsync(true);
        var restored = await guest.GetStringAsync(page);
        StringAssert.Contains(restored, "Existing thread.");
        StringAssert.Contains(restored, "A stored reply.");
        Assert.IsFalse(restored.Contains("Too soon.", StringComparison.Ordinal));
        Assert.IsTrue(await MetadataCommentsEnabledAsync());
        StringAssert.Contains(await guest.GetStringAsync(otherPage), "Comments are disabled.");
        StringAssert.Contains(await moderator.GetStringAsync("/moderation/reports"), "Existing thread.");

        async Task SetCommentsAsync(bool enabled)
        {
            var response = await PostFormAsync(admin, setting, administration, new() { ["enabled"] = enabled.ToString() });
            Assert.AreEqual(HttpStatusCode.Redirect, response.StatusCode);
        }

        async Task AssertUnavailableAsync(string url, Dictionary<string, string> fields)
        {
            var response = await PostFormAsync(moderator, url, "/profile/edit", fields);
            Assert.AreEqual(HttpStatusCode.NotFound, response.StatusCode);
        }

        async Task<bool> MetadataCommentsEnabledAsync()
        {
            var metadata = await guest.GetFromJsonAsync<JsonElement>($"/assets/meta/{hash}");

            return metadata.GetProperty("commentsEnabled").GetBoolean();
        }
    }

    [TestMethod]
    public async Task Comments_RespectTheToggle_AndAuthorsAndStaffCanDelete()
    {
        using var factory = new ArchiveAppFactory();
        await factory.EnableCommentsAsync();
        using var owner = Browser(factory);
        using var visitor = Browser(factory);
        using var moderator = Browser(factory);
        await SignUpAsync(owner, "artist");
        await SignUpAsync(visitor, "visitor");
        await SignUpAsync(moderator, "reviewer");
        await SetRoleAsync(factory, "reviewer", UserRole.Moderator);
        var assetId = await SeedAssetAsync(factory, "artist", "Commented course");

        await PostFormAsync(
            visitor,
            $"/asset/{assetId}?handler=Comment",
            $"/asset/{assetId}",
            new() { ["CommentBody"] = "Nice course." }
        );
        var withComment = await visitor.GetStringAsync($"/asset/{assetId}");
        StringAssert.Contains(withComment, "Nice course.");
        StringAssert.Contains(withComment, "comment-");

        var disabled = await PostFormAsync(
            owner,
            $"/asset/{assetId}?handler=ToggleComments",
            $"/asset/{assetId}",
            []
        );
        Assert.AreEqual(HttpStatusCode.Redirect, disabled.StatusCode);
        var ownerDisabledPage = await owner.GetStringAsync($"/asset/{assetId}");
        StringAssert.Contains(ownerDisabledPage, "Enable comments");
        StringAssert.Contains(ownerDisabledPage, "Comments are disabled.");
        Assert.IsFalse(ownerDisabledPage.Contains("Comments disabled.", StringComparison.Ordinal));

        var disabledPage = await visitor.GetStringAsync($"/asset/{assetId}");
        StringAssert.Contains(disabledPage, "Comments are disabled.");
        Assert.IsFalse(disabledPage.Contains("Nice course.", StringComparison.Ordinal));

        await PostFormAsync(
            visitor,
            $"/asset/{assetId}?handler=Comment",
            $"/asset/{assetId}",
            new() { ["CommentBody"] = "Blocked." }
        );
        var blockedPage = await visitor.GetStringAsync($"/asset/{assetId}");
        Assert.AreEqual(1, Regex.Matches(blockedPage, "Comments are disabled\\.").Count);
        Assert.IsFalse(blockedPage.Contains("Blocked.", StringComparison.Ordinal));

        // Staff may turn comments back on.
        await PostFormAsync(
            moderator,
            $"/asset/{assetId}?handler=ToggleComments",
            $"/asset/{assetId}",
            []
        );
        var enabledPage = await moderator.GetStringAsync($"/asset/{assetId}");
        StringAssert.Contains(enabledPage, "Nice course.");

        var commentId = Regex.Match(enabledPage, "id=\"comment-(\\d+)\"").Groups[1].Value;
        Assert.IsFalse(string.IsNullOrEmpty(commentId));

        await PostFormAsync(
            visitor,
            $"/asset/{assetId}?handler=DeleteComment&commentId={commentId}",
            $"/asset/{assetId}",
            []
        );
        Assert.IsFalse((await visitor.GetStringAsync($"/asset/{assetId}")).Contains("Nice course."));
    }

    [TestMethod]
    public async Task Replies_StayWithTheirThreadAndCanBeReachedPastThePreview()
    {
        using var factory = new ArchiveAppFactory();
        await factory.EnableCommentsAsync();
        using var owner = Browser(factory);
        using var reader = Browser(factory);
        await SignUpAsync(owner, "artist");
        await SignUpAsync(reader, "reader");
        var assetId = await SeedAssetAsync(factory, "artist", "Discussion");
        var otherId = await SeedAssetAsync(factory, "artist", "Other upload");
        var pageUrl = $"/asset/{assetId}";

        await PostFormAsync(owner, $"{pageUrl}?handler=Comment", pageUrl, new() { ["CommentBody"] = "Original comment." });
        int rootId;

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ArchiveDbContext>();
            var root = db.AssetComments.Single();
            Assert.IsNull(root.ParentCommentId);
            rootId = root.Id;
        }

        var reply = await PostFormAsync(reader, $"{pageUrl}?handler=Comment", pageUrl, new()
        {
            ["CommentBody"] = "First reply.",
            ["parentCommentId"] = rootId.ToString()
        });
        Assert.AreEqual(HttpStatusCode.Redirect, reply.StatusCode);

        int replyId;

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ArchiveDbContext>();
            var saved = db.AssetComments.Single(comment => comment.ParentCommentId == rootId);
            replyId = saved.Id;
            db.AssetComments.AddRange(Enumerable.Range(1, AssetSocial.CommentPageSize + 1).Select(index => new AssetComment
            {
                AssetId = assetId,
                ParentCommentId = rootId,
                UserId = saved.UserId,
                Body = $"Later reply {index:D2}."
            }));
            await db.SaveChangesAsync();
        }

        Assert.AreEqual(AssetSocial.CommentUrl(assetId, replyId), reply.Headers.Location?.OriginalString);

        var discussion = await reader.GetStringAsync(pageUrl);
        StringAssert.Contains(discussion, "Original comment.");
        StringAssert.Contains(discussion, "View all replies");
        StringAssert.Contains(discussion, $"Later reply {AssetSocial.CommentPageSize + 1:D2}.");
        Assert.IsFalse(discussion.Contains("First reply.", StringComparison.Ordinal));

        var fullThread = await reader.GetStringAsync($"{pageUrl}?thread={rootId}");
        var earlier = Regex.Match(fullThread, """href="([^"]+)"\s*>Earlier replies</a>""");
        Assert.IsTrue(earlier.Success);
        var earlierPage = await reader.GetStringAsync(WebUtility.HtmlDecode(earlier.Groups[1].Value));
        StringAssert.Contains(earlierPage, "First reply.");

        await PostFormAsync(reader, $"/asset/{otherId}?handler=Comment", $"/asset/{otherId}", new()
        {
            ["CommentBody"] = "Cross-asset reply.",
            ["parentCommentId"] = rootId.ToString()
        });
        var otherPage = await reader.GetStringAsync($"/asset/{otherId}");
        StringAssert.Contains(otherPage, "This comment is no longer available for replies.");
        Assert.IsFalse(otherPage.Contains("Cross-asset reply.", StringComparison.Ordinal));

        await PostFormAsync(owner, $"{pageUrl}?handler=DeleteComment&commentId={rootId}", pageUrl, []);
        var permalink = await reader.GetStringAsync(AssetSocial.CommentUrl(assetId, replyId));
        StringAssert.Contains(permalink, "Comment deleted.");
        StringAssert.Contains(permalink, "First reply.");
        Assert.IsFalse(permalink.Contains("Original comment.", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task Reports_DeduplicateOpenReports_AndStaffResolveThem()
    {
        using var factory = new ArchiveAppFactory();
        using var owner = Browser(factory);
        using var reporter = Browser(factory);
        using var moderator = Browser(factory);
        await SignUpAsync(owner, "artist");
        await SignUpAsync(reporter, "reporter");
        await SignUpAsync(moderator, "reviewer");
        await SetRoleAsync(factory, "reviewer", UserRole.Moderator);
        var assetId = await SeedAssetAsync(factory, "artist", "Reported course");

        var ownerToken = ExtractAntiforgery(await owner.GetStringAsync("/profile/edit"));
        var ownReport = await owner.PostAsync(
            "/report?kind=Asset&id=" + assetId,
            new FormUrlEncodedContent(
                new Dictionary<string, string>
                {
                    ["Kind"] = "Asset",
                    ["Id"] = assetId.ToString(),
                    ["Reason"] = "Spam",
                    ["__RequestVerificationToken"] = ownerToken
                }
            )
        );
        StringAssert.Contains(await ownReport.Content.ReadAsStringAsync(), "You cannot report your own content.");

        var reported = await PostFormAsync(
            reporter,
            "/report?kind=Asset&id=" + assetId,
            "/report?kind=Asset&id=" + assetId,
            new() { ["Kind"] = "Asset", ["Id"] = assetId.ToString(), ["Reason"] = "Spam", ["Details"] = "Promoting" }
        );
        StringAssert.Contains(await reported.Content.ReadAsStringAsync(), "Thanks. Staff will review this report.");

        var duplicate = await PostFormAsync(
            reporter,
            "/report?kind=Asset&id=" + assetId,
            "/report?kind=Asset&id=" + assetId,
            new() { ["Kind"] = "Asset", ["Id"] = assetId.ToString(), ["Reason"] = "Spam" }
        );
        StringAssert.Contains(await duplicate.Content.ReadAsStringAsync(), "You already have an open report");

        int reportId;

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ArchiveDbContext>();
            reportId = db.Reports.Single().Id;
        }

        var queue = await moderator.GetStringAsync("/moderation/reports");
        StringAssert.Contains(queue, "Reported course");
        StringAssert.Contains(queue, "Promoting");

        var resolved = await PostFormAsync(
            moderator,
            $"/moderation/reports?handler=Resolve&id={reportId}",
            "/moderation/reports",
            new() { ["Note"] = "Handled" }
        );
        Assert.AreEqual(HttpStatusCode.Redirect, resolved.StatusCode);
        var resolvedQueue = await moderator.GetStringAsync("/moderation/reports?status=resolved");
        StringAssert.Contains(resolvedQueue, "Reported course");
        StringAssert.Contains(resolvedQueue, "Handled");
        StringAssert.Contains(await moderator.GetStringAsync("/moderation/reports?status=open"), "No reports in this view.");

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ArchiveDbContext>();
            var report = db.Reports.Single();
            Assert.AreEqual(ReportStatus.Resolved, report.Status);
            Assert.AreEqual("Handled", report.ResolutionNote);
        }
    }

    [TestMethod]
    public async Task Reports_SupportCommentsAndProfiles()
    {
        using var factory = new ArchiveAppFactory();
        await factory.EnableCommentsAsync();
        using var commenter = Browser(factory);
        using var reporter = Browser(factory);
        using var moderator = Browser(factory);
        await SignUpAsync(commenter, "commenter");
        await SignUpAsync(reporter, "reporter");
        await SignUpAsync(moderator, "reviewer");
        await SetRoleAsync(factory, "reviewer", UserRole.Moderator);
        var artistId = await UserIdAsync(factory, "commenter");
        var assetId = await SeedAssetAsync(factory, "commenter", "Commented course");

        await PostFormAsync(
            commenter,
            $"/asset/{assetId}?handler=Comment",
            $"/asset/{assetId}",
            new() { ["CommentBody"] = "A comment to report." }
        );
        int commentId;

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ArchiveDbContext>();
            commentId = db.AssetComments.Single().Id;
        }

        var commentReport = await PostFormAsync(
            reporter,
            $"/report?kind=Comment&id={commentId}",
            $"/report?kind=Comment&id={commentId}",
            new() { ["Kind"] = "Comment", ["Id"] = commentId.ToString(), ["Reason"] = "Harassment" }
        );
        StringAssert.Contains(await commentReport.Content.ReadAsStringAsync(), "Thanks. Staff will review");

        var profileReport = await PostFormAsync(
            reporter,
            $"/report?kind=Profile&id={artistId}",
            $"/report?kind=Profile&id={artistId}",
            new() { ["Kind"] = "Profile", ["Id"] = artistId.ToString(), ["Reason"] = "Other" }
        );
        StringAssert.Contains(await profileReport.Content.ReadAsStringAsync(), "Thanks. Staff will review");

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ArchiveDbContext>();
            CollectionAssert.AreEquivalent(
                new[] { ReportTargetKind.Comment, ReportTargetKind.Profile },
                db.Reports.Select(report => report.TargetKind).ToArray()
            );
        }

        var queue = await moderator.GetStringAsync("/moderation/reports");
        StringAssert.Contains(queue, "A comment to report.");
        StringAssert.Contains(queue, "commenter");
    }

    [TestMethod]
    public async Task Browse_SortsByPopularityRatingRecencyAndWindow()
    {
        using var factory = new ArchiveAppFactory();
        using var client = Browser(factory);
        var now = DateTimeOffset.UtcNow;
        var newest = await SeedAssetAsync(factory, "artist", "Newest", createdAt: now);
        var middle = await SeedAssetAsync(factory, "artist", "Middle", createdAt: now.AddDays(-1));
        var oldest = await SeedAssetAsync(factory, "artist", "Oldest", createdAt: now.AddDays(-2));
        var ancient = await SeedAssetAsync(factory, "artist", "Ancient", createdAt: now.AddDays(-400));

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ArchiveDbContext>();
            var newRow = db.Assets.Single(asset => asset.Id == newest);

            newRow.UpvoteCount = 10;
            newRow.DownloadCount = 2;
            newRow.UpdatedAt = now.AddDays(-3);
            db.Assets.Single(asset => asset.Id == middle).UpvoteCount = 1;
            db.Assets.Single(asset => asset.Id == middle).DownloadCount = 100;
            db.Assets.Single(asset => asset.Id == middle).UpdatedAt = now.AddDays(-2);
            db.Assets.Single(asset => asset.Id == oldest).DownvoteCount = 5;
            db.Assets.Single(asset => asset.Id == oldest).DownloadCount = 1000;
            db.Assets.Single(asset => asset.Id == oldest).UpdatedAt = now.AddDays(-1);
            var ancientRow = db.Assets.Single(asset => asset.Id == ancient);
            ancientRow.UpvoteCount = 200;
            ancientRow.DownloadCount = 5000;
            ancientRow.UpdatedAt = now;
            await db.SaveChangesAsync();
        }

        static int[] CardIds(string html) => Regex.Matches(html, "href=\"/asset/(\\d+)\"")
            .Select(match => int.Parse(match.Groups[1].Value)).ToArray();

        CollectionAssert.AreEqual(
            new[] { oldest, middle, newest },
            CardIds(await client.GetStringAsync("/browse?sort=popular&time=week"))
        );
        CollectionAssert.AreEqual(
            new[] { ancient, newest, middle, oldest },
            CardIds(await client.GetStringAsync("/browse?sort=rated&time=today"))
        );
        CollectionAssert.AreEqual(
            new[] { newest, middle, oldest, ancient },
            CardIds(await client.GetStringAsync("/browse?sort=recent&time=all"))
        );
        CollectionAssert.AreEqual(
            new[] { ancient, oldest, middle, newest },
            CardIds(await client.GetStringAsync("/browse?sort=updated&time=all"))
        );
        CollectionAssert.AreEqual(
            new[] { newest, oldest, middle },
            CardIds(await client.GetStringAsync("/browse?sort=votes&time=week"))
        );
    }
}
