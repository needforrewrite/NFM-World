using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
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

    [TestMethod]
    public void SlidingWindow_ExpiresAtBoundaryAndSeparatesAddresses()
    {
        var clock = new ManualClock();
        var limiter = new RegistrationLimiter(clock);
        var first = IPAddress.Parse("192.0.2.1");
        var second = IPAddress.Parse("192.0.2.2");

        for (var i = 0; i < RegistrationLimiter.MaxAttempts; i++)
            Assert.IsTrue(limiter.TryAcquire(first, out _));

        Assert.IsFalse(limiter.TryAcquire(first, out var retry));
        Assert.AreEqual(RegistrationLimiter.Window, retry);
        Assert.IsTrue(limiter.TryAcquire(second, out _));
        clock.Advance(RegistrationLimiter.Window - TimeSpan.FromTicks(1));
        Assert.IsFalse(limiter.TryAcquire(first, out retry));
        Assert.AreEqual(TimeSpan.FromTicks(1), retry);
        clock.Advance(TimeSpan.FromTicks(1));
        Assert.IsTrue(limiter.TryAcquire(first, out _));
    }

    [TestMethod]
    public void AddressAliasesAndMissingAddressesShareTheirBuckets()
    {
        var limiter = new RegistrationLimiter();
        var ip = IPAddress.Parse("192.0.2.10");

        for (var i = 0; i < RegistrationLimiter.MaxAttempts; i++)
        {
            Assert.IsTrue(limiter.TryAcquire(ip, out _));
            Assert.IsTrue(limiter.TryAcquire(null, out _));
        }

        Assert.IsFalse(limiter.TryAcquire(ip.MapToIPv6(), out _));
        Assert.IsFalse(limiter.TryAcquire(null, out _));
    }

    [TestMethod]
    public void ConcurrentAttemptsCannotOverbookTheWindow()
    {
        var limiter = new RegistrationLimiter();
        var ip = IPAddress.Parse("192.0.2.20");
        var admitted = 0;
        Parallel.For(0, 500, index =>
            {
                if (limiter.TryAcquire(ip, out _))
                    Interlocked.Increment(ref admitted);
            }
        );
        Assert.AreEqual(RegistrationLimiter.MaxAttempts, admitted);
    }

    [TestMethod]
    public async Task HttpHandlers_ShareAttemptsAndReturnRetryAfter()
    {
        using var factory = new ArchiveAppFactory();
        using var client = factory.CreateClient();
        var html = await client.GetStringAsync("/account/login?flow=register");
        var token = Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value;
        for (var i = 0; i < 4; i++)
            Assert.AreEqual(
                HttpStatusCode.BadRequest,
                (await client.PostAsJsonAsync("/auth/register", new
                {
                    username = "invalid"
                }
                )).StatusCode
            );
        var form = new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = token });
        Assert.AreEqual(HttpStatusCode.OK, (await client.PostAsync("/account/login?handler=Register", form)).StatusCode);
        using var rejected = await client.PostAsJsonAsync("/auth/register", new { username = "blocked" });
        Assert.AreEqual(HttpStatusCode.TooManyRequests, rejected.StatusCode);
        Assert.IsTrue(rejected.Headers.RetryAfter!.Delta > TimeSpan.Zero);
    }
}
