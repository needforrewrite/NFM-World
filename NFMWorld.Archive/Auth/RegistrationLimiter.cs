using System.Globalization;
using System.Net;

namespace NFMWorld.Archive.Auth;

/// <summary>
/// A single-node, per-IP sliding window for account creation attempts. Each admitted attempt
/// consumes a slot immediately, including failed validation and failed database writes. Register
/// one instance as a singleton and use it for every account-creation path.
/// </summary>
public sealed class RegistrationLimiter
{
    public const int MaxAttempts = 5;
    public static readonly TimeSpan Window = TimeSpan.FromHours(1);

    private readonly TimeProvider _clock;
    private readonly Lock _lock = new();
    private readonly Dictionary<string, Queue<long>> _attempts = new(StringComparer.Ordinal);
    private int _callsSincePrune;

    public RegistrationLimiter() : this(TimeProvider.System)
    {
    }

    public RegistrationLimiter(TimeProvider clock) => _clock = clock;

    /// <summary>
    /// Atomically consumes an attempt, or sets Retry-After and returns false. The address must
    /// already have been resolved by the trusted forwarded-headers middleware.
    /// </summary>
    public bool TryAcquire(HttpContext context)
    {
        if (TryAcquire(context.Connection.RemoteIpAddress, out var retryAfter))

            return true;

        context.Response.Headers.RetryAfter = Math.Ceiling(retryAfter.TotalSeconds)
            .ToString(CultureInfo.InvariantCulture);

        return false;
    }

    /// <summary>Atomically consumes an attempt for an IP, or returns the remaining wait.</summary>
    public bool TryAcquire(IPAddress? address, out TimeSpan retryAfter)
    {
        // IPv4-mapped IPv6 and IPv4 representations must share a bucket. Missing addresses
        // deliberately share one bucket rather than bypassing the limit.
        var key = address is null ? "unknown" :
            (address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address).ToString();

        lock (_lock)
        {
            var now = _clock.GetTimestamp();

            if (++_callsSincePrune >= 256)
            {
                _callsSincePrune = 0;
                Prune(now);
            }

            if (!_attempts.TryGetValue(key, out var queue))
                _attempts[key] = queue = new Queue<long>();

            RemoveExpired(queue, now);

            if (queue.Count >= MaxAttempts)
            {
                retryAfter = Window - _clock.GetElapsedTime(queue.Peek(), now);

                return false;
            }

            queue.Enqueue(now);
            retryAfter = TimeSpan.Zero;

            return true;
        }
    }

    private void RemoveExpired(Queue<long> queue, long now)
    {
        while (queue.Count > 0 && _clock.GetElapsedTime(queue.Peek(), now) >= Window)
            queue.Dequeue();
    }

    private void Prune(long now)
    {
        foreach (var (key, queue) in _attempts)
        {
            RemoveExpired(queue, now);
            if (queue.Count == 0)
                _attempts.Remove(key);
        }
    }
}
