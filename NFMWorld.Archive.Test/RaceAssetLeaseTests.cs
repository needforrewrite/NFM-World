using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NFMWorld.Archive.Data;
using NFMWorldLibrary.Multiplayer;

namespace NFMWorld.Archive.Test;

[TestClass]
public class RaceAssetLeaseTests
{
    [TestMethod]
    public async Task PublishingAnAssetSignalsTheConnectedLobby()
    {
        using var factory = new TrustedArchiveAppFactory();
        using var http = factory.CreateClient();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var ct = deadline.Token;
        using var registration = await http.PostAsJsonAsync("/auth/register", ArchiveAppFactory.Registration("assetowner"), ct);
        Assert.AreEqual(HttpStatusCode.OK, registration.StatusCode);
        var account = await registration.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: ct);

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ArchiveDbContext>();
        var owner = await db.Users.SingleAsync(user => user.UsernameNormalized == "assetowner", ct);
        var hash = new string('a', 64);
        var asset = new Asset
        {
            OwnerId = owner.Id,
            Type = AssetType.Stage,
            Name = "Stage revision",
            ContentHash = hash,
            StoragePath = $"aa/{hash}",
            ReviewStatus = AssetReviewStatus.Verified
        };
        db.Assets.Add(asset);
        await db.SaveChangesAsync(ct);

        const string route = "/assets/changes";
        using var unsigned = await http.GetAsync(route, ct);
        Assert.AreEqual(HttpStatusCode.Unauthorized, unsigned.StatusCode);

        using var subscribe = new HttpRequestMessage(HttpMethod.Get, route);
        var authorization = HmacAuth.SignWithNonce(
            "GET",
            route,
            [],
            TrustedArchiveAppFactory.KeyId,
            TrustedArchiveAppFactory.Secret,
            Guid.NewGuid().ToString("N")
        );
        subscribe.Headers.Authorization = AuthenticationHeaderValue.Parse(authorization);
        using var subscription = await http.SendAsync(subscribe, HttpCompletionOption.ResponseHeadersRead, ct);
        Assert.AreEqual(HttpStatusCode.OK, subscription.StatusCode);
        using var events = new StreamReader(await subscription.Content.ReadAsStreamAsync(ct));
        Assert.AreEqual("data: replacements", await events.ReadLineAsync(ct));
        Assert.AreEqual("", await events.ReadLineAsync(ct));

        using var publish = new HttpRequestMessage(HttpMethod.Patch, $"/assets/{asset.Id}");
        publish.Content = JsonContent.Create(new { IsPublic = true });
        publish.Headers.Authorization = new AuthenticationHeaderValue("Bearer", account.GetProperty("token").GetString());
        using var published = await http.SendAsync(publish, ct);
        Assert.AreEqual(HttpStatusCode.OK, published.StatusCode);
        Assert.AreEqual("data: replacements", await events.ReadLineAsync(ct));
    }

    [TestMethod]
    public async Task ReplacedAssetRemainsDownloadableUntilTheLastRaceLeaseExpires()
    {
        using var factory = new TrustedArchiveAppFactory();
        using var http = factory.CreateClient();
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ArchiveDbContext>();
        var storage = scope.ServiceProvider.GetRequiredService<FileStorage>();
        var firstRace = Guid.NewGuid();
        var secondRace = Guid.NewGuid();

        async Task<HttpStatusCode> Lease(Guid matchKey, string[]? hashes = null, bool release = false)
        {
            const string route = "/assets/race-lease";
            var body = JsonSerializer.SerializeToUtf8Bytes(new { matchKey, hashes, release }, JsonSerializerOptions.Web);
            using var request = new HttpRequestMessage(HttpMethod.Post, route);
            request.Content = new ByteArrayContent(body);
            var authorization = HmacAuth.SignWithNonce(
                "POST",
                route,
                body,
                TrustedArchiveAppFactory.KeyId,
                TrustedArchiveAppFactory.Secret,
                Guid.NewGuid().ToString("N")
            );
            request.Headers.Authorization = AuthenticationHeaderValue.Parse(authorization);
            using var reply = await http.SendAsync(request);

            return reply.StatusCode;
        }

        byte[] originalBytes = [1, 2, 3];
        var original = await storage.PutAsync(originalBytes, default);
        var replacement = await storage.PutAsync(new byte[] { 4, 5, 6 }, default);
        var asset = new Asset
        {
            Type = AssetType.Car,
            Name = "Race car",
            ContentHash = original.Hash,
            StoragePath = original.RelativePath,
            SizeBytes = original.Size,
            ReviewStatus = AssetReviewStatus.Verified,
            IsPublic = true
        };
        db.Assets.Add(asset);
        await db.SaveChangesAsync();

        Assert.AreEqual(HttpStatusCode.NoContent, await Lease(firstRace, [original.Hash]));
        // An unlisted car can be raced by its hash.
        asset.IsPublic = false;
        await db.SaveChangesAsync();
        Assert.AreEqual(HttpStatusCode.NoContent, await Lease(secondRace, [original.Hash]));
        asset.IsPublic = true;
        await db.SaveChangesAsync();
        asset.ContentHash = replacement.Hash;
        asset.StoragePath = replacement.RelativePath;
        asset.SizeBytes = replacement.Size;
        await db.SaveChangesAsync();
        await storage.DeleteIfUnreferencedAsync(original.RelativePath, db, default);

        asset.IsPublic = false;
        await db.SaveChangesAsync();
        using (var unlisted = await http.PostAsJsonAsync("/assets/replacements", new[] { original.Hash }))
            Assert.AreEqual("{}", await unlisted.Content.ReadAsStringAsync(), "the new hash is not public");
        Assert.AreEqual(HttpStatusCode.OK, (await http.GetAsync($"/assets/{original.Hash}")).StatusCode);
        asset.IsPublic = true;
        await db.SaveChangesAsync();

        using var updates = await http.PostAsJsonAsync("/assets/replacements", new[] { original.Hash, replacement.Hash });
        Assert.AreEqual(HttpStatusCode.OK, updates.StatusCode);
        var latest = await updates.Content.ReadFromJsonAsync<Dictionary<string, string>>();
        Assert.IsNotNull(latest);
        Assert.AreEqual(1, latest.Count);
        Assert.AreEqual(replacement.Hash, latest[original.Hash]);

        var url = $"/assets/{original.Hash}";
        using var response = await http.GetAsync(url);
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        Assert.IsTrue(response.Headers.CacheControl?.NoStore == true);
        CollectionAssert.AreEqual(originalBytes, await response.Content.ReadAsByteArrayAsync());

        Assert.AreEqual(HttpStatusCode.NoContent, await Lease(firstRace, release: true));
        Assert.AreEqual(HttpStatusCode.NotFound, await Lease(firstRace));
        Assert.AreEqual(HttpStatusCode.NoContent, await Lease(secondRace));
        var afterGrace = DateTimeOffset.UtcNow.AddMinutes(3);
        await RaceAssetLeaseSweeper.SweepAsync(db, storage, afterGrace, default);
        Assert.AreEqual(1, await db.RaceAssetLeases.CountAsync());
        Assert.IsTrue(storage.Exists(original.RelativePath));

        Assert.AreEqual(HttpStatusCode.NoContent, await Lease(secondRace, release: true));
        await RaceAssetLeaseSweeper.SweepAsync(db, storage, afterGrace, default);
        Assert.IsFalse(storage.Exists(original.RelativePath));
        Assert.IsTrue(storage.Exists(replacement.RelativePath));
        using var expired = await http.GetAsync(url);
        Assert.AreEqual(HttpStatusCode.NotFound, expired.StatusCode);
    }
}
