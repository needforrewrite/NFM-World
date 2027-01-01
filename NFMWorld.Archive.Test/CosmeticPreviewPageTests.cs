using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NFMWorld.Archive.Data;
using NFMWorldLibrary.Multiplayer;

namespace NFMWorld.Archive.Test;

[TestClass]
public class CosmeticPreviewPageTests
{
    private static async Task<string> AdminPage(string previewUrl)
    {
        using var factory = new ArchiveAppFactory();
        factory.GamePreviewUrl = previewUrl;
        using var client = factory.CreateClient();
        var register = await client.PostAsJsonAsync("/auth/register", ArchiveAppFactory.Registration("boss"));
        var token = (await register.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("token").GetString();

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ArchiveDbContext>();
            await db.Users.ExecuteUpdateAsync(set => set.SetProperty(user => user.Role, UserRole.Admin));
            db.StockAssets.Add(new StockAsset
            {
                ContentHash = new string('c', 64), GameId = "nfmm/2000tornados", Name = "Tornado Shark",
                Type = AssetType.Car, StoragePath = "x"
            });
            db.StockAssets.Add(new StockAsset
            {
                ContentHash = new string('d', 64), GameId = "nfmm/gone", Name = "Withdrawn", Type = AssetType.Car,
                StoragePath = "y", IsListed = false
            });
            await db.SaveChangesAsync();
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, "/admin/cosmetics");
        request.Headers.Add("Cookie", "nfmw_session=" + token);
        var response = await client.SendAsync(request);
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);

        return WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
    }

    [TestMethod]
    public async Task CreateForm_OffersListedStockCarsToPreviewOn()
    {
        var html = await AdminPage("https://play.example/preview");

        StringAssert.Contains(html, "data-frame=\"https://play.example/preview/index.html?preview=cosmetic&archive=");
        StringAssert.Contains(html, new string('c', 64));
        Assert.IsFalse(html.Contains(new string('d', 64)));
    }

    [TestMethod]
    public async Task CreateForm_WithoutAPreviewHost_HasNoFrame()
        => Assert.IsFalse((await AdminPage("")).Contains("data-viewer"));

    [TestMethod]
    public async Task WheelFile_IsForAdministratorsOnly()
    {
        using var factory = new ArchiveAppFactory();
        using var client = factory.CreateClient(new() { AllowAutoRedirect = false });
        var hash = new string('e', 64);

        Assert.AreEqual(
            HttpStatusCode.Redirect,
            (await client.GetAsync($"/admin/cosmetics?handler=Wheel&hash={hash}")).StatusCode
        );

        var register = await client.PostAsJsonAsync("/auth/register", ArchiveAppFactory.Registration("player"));
        var token = (await register.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("token").GetString();
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/admin/cosmetics?handler=Wheel&hash={hash}");
        request.Headers.Add("Cookie", "nfmw_session=" + token);
        Assert.AreEqual(HttpStatusCode.NotFound, (await client.SendAsync(request)).StatusCode);
    }

    [TestMethod]
    public async Task StockSkin_ServesEverySeededSkin()
    {
        using var factory = new ArchiveAppFactory();
        using var client = factory.CreateClient();
        using var scope = factory.Services.CreateScope();
        var skins = await scope.ServiceProvider.GetRequiredService<ArchiveDbContext>().CosmeticItems
            .Where(i => i.Kind == NFMWorldLibrary.Cosmetics.CosmeticKind.Skin).Select(i => i.Value).ToListAsync();
        Assert.HasCount(10, skins);

        foreach (var skin in skins)
        {
            var parts = skin.Split('|');
            var response = await client.GetAsync(
                $"/assets/stock-skin?car={Uri.EscapeDataString(parts[0])}&name={Uri.EscapeDataString(parts[1])}"
            );
            Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, skin);
        }
    }

    [TestMethod]
    [DataRow("nfmm/2000tornados", "NoSuchSkin")]
    [DataRow("nfmm/../../../appsettings", "x")]
    [DataRow("user/thing", "x")]
    public async Task StockSkin_ServesOnlyDeclaredSkins(string car, string name)
    {
        using var factory = new ArchiveAppFactory();
        using var client = factory.CreateClient();

        var response = await client.GetAsync(
            $"/assets/stock-skin?car={Uri.EscapeDataString(car)}&name={Uri.EscapeDataString(name)}"
        );

        Assert.AreEqual(HttpStatusCode.NotFound, response.StatusCode);
    }
}
