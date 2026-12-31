using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NFMWorld.Archive.Data;
using NFMWorldLibrary.Campaigns;
using NFMWorldLibrary.Content;
using NFMWorldLibrary.Radpack;

namespace NFMWorld.Archive.Test;

[TestClass]
public class CampaignAssetTests
{
    private static async Task<HttpClient> VerifiedClient(ArchiveAppFactory factory)
    {
        var client = factory.CreateClient();
        var register = await client.PostAsJsonAsync("/auth/register", ArchiveAppFactory.Registration("artist"));
        var token = (await register.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("token").GetString();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        using var scope = factory.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<ArchiveDbContext>()
            .Users.ExecuteUpdateAsync(set => set.SetProperty(user => user.IsVerifiedUploader, true));

        return client;
    }

    private static async Task<HttpResponseMessage> Upload(HttpClient client, byte[] bytes, string name, string type)
    {
        var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(bytes);
        file.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        form.Add(file, "file", name + ".radpack");
        form.Add(new StringContent(name), "name");
        form.Add(new StringContent(type), "type");

        return await client.PostAsync("/assets/upload", form);
    }

    /// <summary>The archive only checks that a plugin is a managed assembly.</summary>
    private static byte[] Plugin(AssetKind kind)
        => PluginPackage.Serialize(
            kind,
            kind.ToString(),
            null,
            File.ReadAllBytes(typeof(CampaignDefinition).Assembly.Location)
        );

    private static byte[] Campaign(string car, string ai = "classic")
    {
        var stage = new CampaignStage(
            "nfm1/1_introductory",
            "nfmm/pvp",
            [],
            [],
            [],
            new CampaignAi(0, null, null, [], car, car, 1, 10, 10, 0.8f),
            new CampaignDrivers(ai, [], [], [])
        );
        var campaign = new CampaignDefinition(
            CampaignDefinition.CustomPrefix + Guid.NewGuid().ToString("N"),
            "Test",
            [car],
            [],
            [car],
            [stage.Stage],
            [stage]
        )
        {
            Bundled = false
        };

        return CampaignPackage.Serialize(campaign, "Test", null);
    }

    private static async Task<int> CountOf(HttpClient client, string type)
        => (await client.GetFromJsonAsync<JsonElement>($"/assets/search?type={type}")).GetProperty("items").GetArrayLength();

    [TestMethod]
    public async Task Campaign_NeedsPublishedReferences()
    {
        if (ArchiveAppFactory.ValidatorPath is null)
            Assert.Inconclusive("Validator not built.");

        using var factory = new ArchiveAppFactory();
        using var client = await VerifiedClient(factory);

        var local = await Upload(client, Campaign("user/mine"), "local", "Campaign");
        Assert.AreEqual(HttpStatusCode.BadRequest, local.StatusCode);

        var unknown = await Upload(client, Campaign("nfmm/formula7", "archive/" + new string('a', 64)), "unknown", "Campaign");
        Assert.AreEqual(HttpStatusCode.BadRequest, unknown.StatusCode);
        StringAssert.Contains(await unknown.Content.ReadAsStringAsync(), "not published and verified");

        var ai = Plugin(AssetKind.Ai);
        Assert.IsTrue((await Upload(client, ai, "ai", "Ai")).IsSuccessStatusCode);
        var mode = Plugin(AssetKind.Gamemode);
        Assert.IsTrue((await Upload(client, mode, "mode", "Gamemode")).IsSuccessStatusCode);

        var campaign = await Upload(client, Campaign("nfmm/formula7", "archive/" + ContentHashes.OfAsset(ai)), "ok", "Campaign");

        Assert.IsTrue(campaign.IsSuccessStatusCode, await campaign.Content.ReadAsStringAsync());
        Assert.AreEqual(1, await CountOf(client, "Ai"));
        Assert.AreEqual(1, await CountOf(client, "Gamemode"));
        Assert.AreEqual(1, await CountOf(client, "Campaign"));

        using (var scope = factory.Services.CreateScope())
            await scope.ServiceProvider.GetRequiredService<ArchiveDbContext>().Assets
                .Where(asset => asset.Type == AssetType.Ai)
                .ExecuteUpdateAsync(set => set.SetProperty(asset => asset.IsPublic, false));

        var secret = await Upload(
            client,
            Campaign("nfmm/formula7", "archive/" + ContentHashes.OfAsset(ai)),
            "secret",
            "Campaign"
        );
        Assert.IsTrue(secret.IsSuccessStatusCode, await secret.Content.ReadAsStringAsync());
        Assert.AreEqual(0, await CountOf(client, "Ai"));
    }
}
