using System.Buffers.Binary;
using System.Buffers.Text;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NFMWorld.Archive.Data;
using NFMWorld.Archive.Moderation;
using NFMWorld.Library.Test.Anticheat;
using NFMWorldLibrary.Anticheat;
using NFMWorldLibrary.Multiplayer;

namespace NFMWorld.Archive.Test;

/// <summary>
/// Hardware fingerprints, shared-hardware lookup and hardware bans. Uses the real archive app and
/// SQLite migrations; the fuzzy matcher comes from <see cref="FakeGuard"/>.
/// </summary>
[TestClass]
public class HwidModerationTests
{
    private static async Task<(HttpClient Client, string Token, int Id)> RegisterAsync(
        ArchiveAppFactory factory,
        string username
    )
    {
        var client = factory.CreateClient();
        var response = await client.PostAsJsonAsync("/auth/register", ArchiveAppFactory.Registration(username));
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, await response.Content.ReadAsStringAsync());
        var token = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("token").GetString()!;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ArchiveDbContext>();
        var id = db.Users.Single(u => u.UsernameNormalized == username).Id;

        return (client, token, id);
    }

    private static async Task<HttpResponseMessage> LoginAsync(ArchiveAppFactory factory, string username, string? hwid)
    {
        var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/auth/login");
        request.Content = JsonContent.Create(new { Username = username, Password = "password123" });
        if (hwid is not null)
            request.Headers.Add(HwidHeader.Name, hwid);

        return await client.SendAsync(request);
    }

    private static HttpClient Browser(ArchiveAppFactory factory)
        => factory.CreateClient(
            new WebApplicationFactoryClientOptions
            {
                HandleCookies = true,
                AllowAutoRedirect = false
            }
        );

    private static async Task SignInBrowserAsync(HttpClient browser, string username)
    {
        var response = await browser.PostAsJsonAsync("/auth/login", new { Username = username, Password = "password123" });
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    private static string ExtractAntiforgery(string html)
    {
        var tag = Regex.Match(html, "<input[^>]*__RequestVerificationToken[^>]*>");
        Assert.IsTrue(tag.Success, "the page has no antiforgery token");
        var value = Regex.Match(tag.Value, "value=\"([^\"]+)\"");
        Assert.IsTrue(value.Success, "the antiforgery input has no value");

        return value.Groups[1].Value;
    }

    private static string MakeHwid(uint cpu, uint host, uint mac, uint hdd)
    {
        Span<byte> bytes = stackalloc byte[16];
        BinaryPrimitives.WriteUInt32BigEndian(bytes[..4], (cpu & ~3u) | 0);
        BinaryPrimitives.WriteUInt32BigEndian(bytes[4..8], (host & ~3u) | 1);
        BinaryPrimitives.WriteUInt32BigEndian(bytes[8..12], (mac & ~3u) | 2);
        BinaryPrimitives.WriteUInt32BigEndian(bytes[12..16], (hdd & ~3u) | 3);

        return Base64Url.EncodeToString(bytes);
    }

    private static async Task PromoteAsync(ArchiveAppFactory factory, string username, UserRole role)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ArchiveDbContext>();
        db.Users.Single(u => u.UsernameNormalized == username).Role = role;
        await db.SaveChangesAsync();
    }

    private static User Reload(ArchiveAppFactory factory, string username)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ArchiveDbContext>();

        return db.Users.AsNoTracking().Single(u => u.UsernameNormalized == username);
    }

    [TestMethod]
    public async Task Login_RecordsHwid_AndAdminPageListsFuzzyMatches()
    {
        using var factory = new ArchiveAppFactory();
        factory.Guard = new FakeGuard();
        await RegisterAsync(factory, "alice");
        await RegisterAsync(factory, "bob");
        await RegisterAsync(factory, "carol");
        await RegisterAsync(factory, "admin1");
        await PromoteAsync(factory, "admin1", UserRole.Admin);

        var cpu = 0x11223340u;
        var aliceHwid = MakeHwid(cpu, 0x22222220, 0x33333330, 0x44444440);
        var bobHwid = MakeHwid(cpu, 0x22222224, 0x33333330, 0x44444440); // one category differs
        var carolHwid = MakeHwid(0x55555550, 0x22222220, 0x33333330, 0x44444440);

        Assert.AreEqual(HttpStatusCode.OK, (await LoginAsync(factory, "alice", aliceHwid)).StatusCode);
        Assert.AreEqual(HttpStatusCode.OK, (await LoginAsync(factory, "bob", bobHwid)).StatusCode);
        Assert.AreEqual(HttpStatusCode.OK, (await LoginAsync(factory, "carol", carolHwid)).StatusCode);

        var alice = Reload(factory, "alice");
        Assert.AreEqual(aliceHwid, alice.Hwid);
        Assert.AreEqual(aliceHwid[..HwidPolicy.CpuLength], alice.HwidCpu);
        Assert.IsNotNull(alice.HwidUpdatedAt);

        using var browser = Browser(factory);
        await SignInBrowserAsync(browser, "admin1");

        var page = await browser.GetStringAsync($"/moderation/hwid/{alice.Id}");
        StringAssert.Contains(page, "Accounts with this hardware (2)");
        StringAssert.Contains(page, "bob");
        Assert.IsFalse(page.Contains("carol", StringComparison.Ordinal));
        StringAssert.Contains(await browser.GetStringAsync($"/moderation/user/{alice.Id}"), $"/moderation/hwid/{alice.Id}");
        StringAssert.Contains(await browser.GetStringAsync("/moderation"), $"/moderation/hwid/{alice.Id}");
    }

    [TestMethod]
    public async Task HwidBan_BlocksMatchingLoginsAndLobby_AndUnbanRestores()
    {
        using var factory = new ArchiveAppFactory();
        factory.Guard = new FakeGuard();
        var (_, bobToken, _) = await RegisterAsync(factory, "bob");
        await RegisterAsync(factory, "alice");
        await RegisterAsync(factory, "carol");
        await RegisterAsync(factory, "admin2");
        await PromoteAsync(factory, "admin2", UserRole.Admin);

        var cpu = 0x11223340u;
        var aliceHwid = MakeHwid(cpu, 0x22222220, 0x33333330, 0x44444440);
        var bobHwid = MakeHwid(cpu, 0x22222224, 0x33333330, 0x44444440);
        var carolHwid = MakeHwid(0x55555550, 0x22222220, 0x33333330, 0x44444440);

        Assert.AreEqual(HttpStatusCode.OK, (await LoginAsync(factory, "alice", aliceHwid)).StatusCode);
        Assert.AreEqual(HttpStatusCode.OK, (await LoginAsync(factory, "bob", bobHwid)).StatusCode);
        Assert.AreEqual(HttpStatusCode.OK, (await LoginAsync(factory, "carol", carolHwid)).StatusCode);
        var aliceId = Reload(factory, "alice").Id;
        var aliceRevision = Reload(factory, "alice").ModerationRevision;
        var bobRevision = Reload(factory, "bob").ModerationRevision;
        var carolRevision = Reload(factory, "carol").ModerationRevision;

        using var browser = Browser(factory);
        await SignInBrowserAsync(browser, "admin2");
        var page = await browser.GetStringAsync($"/moderation/hwid/{aliceId}");
        var token = ExtractAntiforgery(page);
        using var ban = await browser.PostAsync(
            $"/moderation/hwid/{aliceId}?handler=Ban",
            new FormUrlEncodedContent(
                new Dictionary<string, string>
                {
                    ["Reason"] = "ban evasion",
                    ["__RequestVerificationToken"] = token
                }
            )
        );
        var banPage = await ban.Content.ReadAsStringAsync();
        Assert.AreEqual(HttpStatusCode.OK, ban.StatusCode);
        StringAssert.Contains(banPage, "Hardware ban applied.");

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ArchiveDbContext>();
            Assert.AreEqual(1, db.HwidBans.Count());
            Assert.AreEqual("ban evasion", db.HwidBans.Single().Reason);
        }

        Assert.AreEqual(aliceRevision + 1, Reload(factory, "alice").ModerationRevision);
        Assert.AreEqual(bobRevision + 1, Reload(factory, "bob").ModerationRevision);
        Assert.AreEqual(carolRevision, Reload(factory, "carol").ModerationRevision);

        // A matching login is refused, a different machine still signs in.
        using (var refused = await LoginAsync(factory, "bob", bobHwid))
        {
            Assert.AreEqual(HttpStatusCode.Forbidden, refused.StatusCode);
            StringAssert.Contains(await refused.Content.ReadAsStringAsync(), "This computer is banned.");
        }

        Assert.AreEqual(HttpStatusCode.OK, (await LoginAsync(factory, "carol", carolHwid)).StatusCode);

        // The lobby's verify answer reports the hardware ban for a live session.
        using (var verifyClient = factory.CreateClient())
        {
            verifyClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", bobToken);
            var verify = await verifyClient.GetFromJsonAsync<JsonElement>("/auth/verify");
            Assert.IsTrue(verify.GetProperty("banned").GetBoolean());
            Assert.AreEqual("ban evasion", verify.GetProperty("banReason").GetString());
        }

        // Registering from the banned machine is refused too.
        using (var registerRequest = new HttpRequestMessage(HttpMethod.Post, "/auth/register"))
        {
            registerRequest.Content = JsonContent.Create(ArchiveAppFactory.Registration("newbie"));
            registerRequest.Headers.Add(HwidHeader.Name, aliceHwid);
            using var registerClient = factory.CreateClient();
            using var register = await registerClient.SendAsync(registerRequest);
            Assert.AreEqual(HttpStatusCode.Forbidden, register.StatusCode);
        }

        var refreshed = await browser.GetStringAsync($"/moderation/hwid/{aliceId}");
        var unbanToken = ExtractAntiforgery(refreshed);
        using var unban = await browser.PostAsync(
            $"/moderation/hwid/{aliceId}?handler=Unban",
            new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = unbanToken })
        );
        StringAssert.Contains(await unban.Content.ReadAsStringAsync(), "Hardware ban removed.");

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ArchiveDbContext>();
            Assert.AreEqual(0, db.HwidBans.Count());
        }

        Assert.AreEqual(HttpStatusCode.OK, (await LoginAsync(factory, "bob", bobHwid)).StatusCode);

        using (var verifyClient = factory.CreateClient())
        {
            verifyClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", bobToken);
            var verify = await verifyClient.GetFromJsonAsync<JsonElement>("/auth/verify");
            Assert.IsFalse(verify.GetProperty("banned").GetBoolean());
        }
    }

    [TestMethod]
    public async Task Moderator_CannotApplyHwidBan()
    {
        using var factory = new ArchiveAppFactory();
        factory.Guard = new FakeGuard();
        await RegisterAsync(factory, "target");
        var (_, modToken, _) = await RegisterAsync(factory, "mod1");
        await PromoteAsync(factory, "mod1", UserRole.Moderator);
        var hwid = MakeHwid(0x11223340u, 0x22222220, 0x33333330, 0x44444440);
        Assert.AreEqual(HttpStatusCode.OK, (await LoginAsync(factory, "target", hwid)).StatusCode);
        var targetId = Reload(factory, "target").Id;

        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", modToken);
        using var response = await client.PostAsJsonAsync(
            "/moderation/actions",
            new
            {
                action = (int)ModerationActionKind.HwidBan,
                targetUserId = targetId,
                reason = "not allowed"
            }
        );

        Assert.AreEqual(HttpStatusCode.Forbidden, response.StatusCode);
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ArchiveDbContext>();
        Assert.AreEqual(0, db.HwidBans.Count());
    }
}
