using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace NFMWorld.Archive.Test;

[TestClass]
public class DiscordClientIdTests
{
    [TestMethod]
    public async Task ClientId_IsPublicWhenConfiguredAndMissingOtherwise()
    {
        using var factory = new ArchiveAppFactory();
        using var configured = factory.WithWebHostBuilder(
            builder => builder.UseSetting("Archive:DiscordClientId", "123456789012345678")
        );
        using var client = configured.CreateClient();
        var response = await client.GetAsync("/auth/discord/client-id");
        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.AreEqual("123456789012345678", body.GetProperty("clientId").GetString());

        using var empty = new ArchiveAppFactory();
        using var emptyClient = empty.CreateClient();
        Assert.AreEqual(HttpStatusCode.NotFound, (await emptyClient.GetAsync("/auth/discord/client-id")).StatusCode);
    }
}
