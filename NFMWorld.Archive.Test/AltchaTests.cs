using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Altcha;
using Altcha.AspNetCore;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;

namespace NFMWorld.Archive.Test;

public sealed class AltchaArchiveAppFactory : ArchiveAppFactory
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.UseSetting("HUMAN_VERIFICATION", "altcha");
        builder.UseSetting("ALTCHA_SECRET", "test-secret-for-altcha-not-production");
        builder.ConfigureServices(services => services.PostConfigure<AltchaOptions>(options =>
                {
                    options.Challenge.Algorithm = "SHA-256";
                    options.Challenge.Cost = 1;
                    options.Challenge.CounterMin = 1;
                    options.Challenge.CounterMax = 3;
                }
            )
        );
    }
}

[TestClass]
public class AltchaTests
{
    private static async Task<string> Solve(HttpClient client, string action)
    {
        var json = await client.GetStringAsync("/altcha/challenge?action=" + action);
        var challenge = JsonSerializer.Deserialize<Challenge>(json, AltchaJson.SerializerOptions)!;
        var solution = AltchaPow.SolveChallenge(new SolveChallengeOptions { Challenge = challenge });

        return Convert.ToBase64String(
            Encoding.UTF8.GetBytes(
                JsonSerializer.Serialize(
                    new Payload { Challenge = challenge, Solution = solution },
                    AltchaJson.SerializerOptions
                )
            )
        );
    }

    [TestMethod]
    public async Task Registration_RequiresCorrectActionAndSingleUseSolution()
    {
        using var factory = new AltchaArchiveAppFactory();
        using var client = factory.CreateClient();
        var wrong = await Solve(client, "signin");
        var rejected = await client.PostAsJsonAsync(
            "/auth/register",
            new
            {
                username = "alice", password = "password123", altcha = wrong
            }
        );
        Assert.AreEqual(HttpStatusCode.BadRequest, rejected.StatusCode);
        var proof = await Solve(client, "register");
        var accepted = await client.PostAsJsonAsync(
            "/auth/register",
            new
            {
                username = "alice", password = "password123", altcha = proof
            }
        );
        Assert.AreEqual(HttpStatusCode.OK, accepted.StatusCode, await accepted.Content.ReadAsStringAsync());
        var replay = await client.PostAsJsonAsync(
            "/auth/register",
            new
            {
                username = "bobby", password = "password123", altcha = proof
            }
        );
        Assert.AreEqual(HttpStatusCode.BadRequest, replay.StatusCode);
    }

    [TestMethod]
    public async Task LoginPage_ShowsAltchaAndRejectsMissingProof()
    {
        using var factory = new AltchaArchiveAppFactory();
        using var client = factory.CreateClient();
        var html = await client.GetStringAsync("/account/login?flow=register");
        StringAssert.Contains(html, "<altcha-widget");
        Assert.IsFalse(html.Contains("cf-turnstile"));
        var rejected = await client.PostAsJsonAsync("/auth/register", new { username = "alice", password = "password123" });
        Assert.AreEqual(HttpStatusCode.BadRequest, rejected.StatusCode);
        Assert.AreEqual(0, factory.Siteverify.Calls);
    }
}
