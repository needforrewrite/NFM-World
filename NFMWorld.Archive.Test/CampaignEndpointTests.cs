using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NFMWorld.Archive.Data;
using NFMWorld.Archive.Inventory;
using NFMWorldLibrary.Cosmetics;

namespace NFMWorld.Archive.Test;

public sealed class NoCooldownCampaignFactory : ArchiveAppFactory
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.UseSetting("Archive:CampaignCooldown", "00:00:00");
    }
}

[TestClass]
public class CampaignEndpointTests
{
    private static async Task<HttpClient> RegisterAsync(ArchiveAppFactory factory)
    {
        var client = factory.CreateClient();
        var response = await client.PostAsJsonAsync("/auth/register", ArchiveAppFactory.Registration("racer"));
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        var token = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("token").GetString();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        return client;
    }

    private static async Task<HttpStatusCode> CompleteAsync(HttpClient client, string campaign, Guid runId)
        => (await client.PostAsJsonAsync("/campaign/complete", new { campaign, runId })).StatusCode;

    private static async Task<T> WithDb<T>(ArchiveAppFactory factory, Func<ArchiveDbContext, Task<T>> read)
    {
        using var scope = factory.Services.CreateScope();

        return await read(scope.ServiceProvider.GetRequiredService<ArchiveDbContext>());
    }

    [TestMethod]
    public async Task Complete_SignedOut_IsUnauthorized()
    {
        using var factory = new ArchiveAppFactory();

        Assert.AreEqual(HttpStatusCode.Unauthorized, await CompleteAsync(factory.CreateClient(), "nfm1", Guid.NewGuid()));
    }

    [TestMethod]
    public async Task Complete_BothCampaigns_RewardsOnceAndCoolsDown()
    {
        using var factory = new ArchiveAppFactory();
        var client = await RegisterAsync(factory);
        var first = Guid.NewGuid();

        Assert.AreEqual(HttpStatusCode.BadRequest, await CompleteAsync(client, "nfm3", first));
        Assert.AreEqual(HttpStatusCode.OK, await CompleteAsync(client, "nfm1", first));
        Assert.AreEqual(HttpStatusCode.OK, await CompleteAsync(client, "nfm2", Guid.NewGuid()));

        var stonecold = await WithDb(
            factory,
            db => db.InventoryItems.CountAsync(e => db.CosmeticItems.Any(
                    i => i.Id == e.ItemId && i.CampaignKey == CampaignRewards.Both
                )
            )
        );
        Assert.AreEqual(1, stonecold);

        Assert.AreEqual(HttpStatusCode.OK, await CompleteAsync(client, "nfm1", first));
        Assert.AreEqual(HttpStatusCode.TooManyRequests, await CompleteAsync(client, "nfm1", Guid.NewGuid()));
        Assert.AreEqual(
            1L,
            await WithDb(factory, db => db.UserStats.Where(s => s.Key == "campaign:nfm1").Select(s => s.Value).SingleAsync())
        );
    }

    [TestMethod]
    public async Task Complete_Nfm1_DropsOneNewSkinEachTime()
    {
        using var factory = new NoCooldownCampaignFactory();
        var client = await RegisterAsync(factory);

        // One more than there are skins: the last completion has nothing left to give.
        for (var run = 1; run <= 11; run++)
        {
            Assert.AreEqual(HttpStatusCode.OK, await CompleteAsync(client, "nfm1", Guid.NewGuid()));
            Assert.AreEqual(Math.Min(run, 10), await SkinsAsync());
        }

        Task<int> SkinsAsync() => WithDb(
            factory,
            db => db.InventoryItems.CountAsync(e => db.CosmeticItems.Any(
                    i => i.Id == e.ItemId && i.Kind == CosmeticKind.Skin && i.CampaignKey == CampaignRewards.Nfm1
                )
            )
        );
    }

    [TestMethod]
    public async Task Complete_Nfm2_DropsNoNfm1Skin()
    {
        using var factory = new ArchiveAppFactory();
        var client = await RegisterAsync(factory);
        Assert.AreEqual(HttpStatusCode.OK, await CompleteAsync(client, "nfm2", Guid.NewGuid()));
        Assert.IsFalse(
            await WithDb(
                factory,
                db => db.InventoryItems.AnyAsync(e => db.CosmeticItems.Any(
                        i => i.Id == e.ItemId && i.CampaignKey == CampaignRewards.Nfm1
                    )
                )
            )
        );
    }
}
