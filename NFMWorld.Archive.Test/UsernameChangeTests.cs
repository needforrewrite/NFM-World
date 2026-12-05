using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NFMWorld.Archive.Data;

namespace NFMWorld.Archive.Test;

[TestClass]
public class UsernameChangeTests
{
    private static HttpClient Browser(ArchiveAppFactory factory)
        => factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true, AllowAutoRedirect = false });

    private static string ExtractAntiforgery(string html)
    {
        var tag = Regex.Match(html, "<input[^>]*__RequestVerificationToken[^>]*>");
        Assert.IsTrue(tag.Success, "page has no antiforgery token");

        return Regex.Match(tag.Value, "value=\"([^\"]+)\"").Groups[1].Value;
    }

    private static async Task SignUpAsync(HttpClient client, string username)
    {
        var page = await client.GetAsync("/account/login?flow=register");
        var response = await client.PostAsync(
            "/account/login?handler=Register",
            new FormUrlEncodedContent(
                new Dictionary<string, string>
                {
                    ["Username"] = username,
                    ["RegisterPassword"] = "password123",
                    ["cf-turnstile-response"] = ArchiveAppFactory.Challenge("register"),
                    ["__RequestVerificationToken"] = ExtractAntiforgery(await page.Content.ReadAsStringAsync())
                }
            )
        );
        Assert.AreEqual(HttpStatusCode.Redirect, response.StatusCode);
    }

    /// <summary>Posts the rename form and returns the status text the security page shows next.</summary>
    private static async Task<string> RenameAsync(HttpClient client, string newName)
    {
        var token = ExtractAntiforgery(await client.GetStringAsync("/account/security"));
        var response = await client.PostAsync(
            "/account/security?handler=ChangeUsername",
            new FormUrlEncodedContent(
                new Dictionary<string, string> { ["NewUsername"] = newName, ["__RequestVerificationToken"] = token }
            )
        );
        Assert.AreEqual(HttpStatusCode.Redirect, response.StatusCode);

        var html = await client.GetStringAsync("/account/security");

        return Regex.Match(html, "<p[^>]*role=\"status\"[^>]*>\\s*(.*?)\\s*</p>", RegexOptions.Singleline).Groups[1].Value;
    }

    private static async Task<User> LoadAsync(ArchiveAppFactory factory, string normalized)
    {
        using var scope = factory.Services.CreateScope();

        return await scope.ServiceProvider.GetRequiredService<ArchiveDbContext>()
            .Users.AsNoTracking().SingleAsync(u => u.UsernameNormalized == normalized);
    }

    [TestMethod]
    public async Task Rename_UpdatesNameAndIndex_AndFreesTheOldName()
    {
        using var factory = new ArchiveAppFactory();
        using var client = Browser(factory);
        await SignUpAsync(client, "oldname");

        Assert.AreEqual("Username changed.", await RenameAsync(client, "NewName"));

        var user = await LoadAsync(factory, "newname");
        Assert.AreEqual("NewName", user.Username);
        Assert.IsNotNull(user.UsernameChangedAt);
        Assert.IsFalse(
            await factory.Services.CreateScope().ServiceProvider.GetRequiredService<ArchiveDbContext>()
                .Users.AnyAsync(u => u.UsernameNormalized == "oldname")
        );
    }

    [TestMethod]
    public async Task Rename_IsRefusedDuringCooldown_AndAllowedAfterIt()
    {
        using var factory = new ArchiveAppFactory();
        using var client = Browser(factory);
        await SignUpAsync(client, "cooldown");

        Assert.AreEqual("Username changed.", await RenameAsync(client, "first"));
        StringAssert.Contains(await RenameAsync(client, "second"), "You can change your username again on");
        Assert.AreEqual("first", (await LoadAsync(factory, "first")).UsernameNormalized);

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ArchiveDbContext>();
            var cooldown = scope.ServiceProvider.GetRequiredService<ArchiveOptions>().UsernameChangeCooldown;
            await db.Users.Where(u => u.UsernameNormalized == "first").ExecuteUpdateAsync(
                set => set.SetProperty(u => u.UsernameChangedAt, DateTimeOffset.UtcNow - cooldown - TimeSpan.FromMinutes(1))
            );
        }

        Assert.AreEqual("Username changed.", await RenameAsync(client, "second"));
    }

    [TestMethod]
    public async Task Rename_RefusesTakenNames_WithoutConsumingTheCooldown()
    {
        using var factory = new ArchiveAppFactory();
        using var other = Browser(factory);
        await SignUpAsync(other, "taken");
        using var client = Browser(factory);
        await SignUpAsync(client, "mover");

        Assert.AreEqual("That username is taken.", await RenameAsync(client, "TAKEN"));
        Assert.IsNull((await LoadAsync(factory, "mover")).UsernameChangedAt);
        Assert.AreEqual("Username changed.", await RenameAsync(client, "free"));
    }
}
