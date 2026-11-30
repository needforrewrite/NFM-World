using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using NFMWorld.Archive.Auth;

namespace NFMWorld.Archive.Test;

[TestClass]
public class RegistrationLimiterTests
{
    private sealed class ManualClock : TimeProvider
    {
        private long _timestamp;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => _timestamp;
        public void Advance(TimeSpan duration) => _timestamp += duration.Ticks;
    }

    private static DefaultHttpContext Context(string address = "192.0.2.1")
        => new() { Connection = { RemoteIpAddress = IPAddress.Parse(address) } };

    [TestMethod]
    public async Task SlidingWindow_CountsOnlyCommittedCreationsAndExpires()
    {
        var clock = new ManualClock();
        var limiter = new RegistrationLimiter(clock);
        var context = Context();
        for (var i = 0; i < 10; i++)
            (await limiter.AcquireAsync(context))!.Dispose();
        for (var i = 0; i < RegistrationLimiter.MaxAttempts; i++)
            (await limiter.AcquireAsync(context))!.Commit();

        Assert.IsNull(await limiter.AcquireAsync(context));
        Assert.AreEqual("3600", context.Response.Headers.RetryAfter.ToString());
        (await limiter.AcquireAsync(Context("192.0.2.2")))!.Commit();
        clock.Advance(RegistrationLimiter.Window);
        using var next = await limiter.AcquireAsync(context);
        Assert.IsNotNull(next);
    }

    [TestMethod]
    public async Task ConcurrentCreations_WaitForFailureAndCannotOverbook()
    {
        var limiter = new RegistrationLimiter();
        using var pending = await limiter.AcquireAsync(Context());
        Assert.IsNotNull(pending);
        var waiting = limiter.AcquireAsync(Context("::ffff:192.0.2.1"));
        Assert.IsFalse(waiting.IsCompleted);
        pending.Dispose();
        (await waiting)!.Commit();

        var tasks = Enumerable.Range(0, 20).Select(async _ =>
            {
                using var lease = await limiter.AcquireAsync(Context());

                if (lease is null)

                    return false;
                lease.Commit();

                return true;
            }
        );
        Assert.AreEqual(RegistrationLimiter.MaxAttempts - 1, (await Task.WhenAll(tasks)).Count(x => x));
    }

    [TestMethod]
    public async Task HttpHandlers_ShareSuccessfulCreationsButNotFailures()
    {
        using var factory = new ArchiveAppFactory();
        using var client = factory.CreateClient();
        for (var i = 0; i < 8; i++)
            Assert.AreEqual(
                HttpStatusCode.BadRequest,
                (await client.PostAsJsonAsync("/auth/register", new { username = "invalid" })).StatusCode
            );
        for (var i = 0; i < RegistrationLimiter.MaxAttempts; i++)
            Assert.AreEqual(
                HttpStatusCode.OK,
                (await client.PostAsJsonAsync("/auth/register", ArchiveAppFactory.Registration("user" + i))).StatusCode
            );

        var html = await client.GetStringAsync("/account/login?flow=register");
        var token = Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value;
        var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = token, ["Username"] = "another",
            ["RegisterPassword"] = "password123", ["cf-turnstile-response"] = ArchiveAppFactory.Challenge("register")
        });
        using var rejected = await client.PostAsync("/account/login?handler=Register", form);
        Assert.AreEqual(HttpStatusCode.TooManyRequests, rejected.StatusCode);
        Assert.IsTrue(rejected.Headers.RetryAfter!.Delta > TimeSpan.Zero);
    }
}
