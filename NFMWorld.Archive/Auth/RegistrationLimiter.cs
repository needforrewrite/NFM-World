using System.Globalization;

namespace NFMWorld.Archive.Auth;

/// <summary>Per-IP sliding window of successful account creations.</summary>
public sealed class RegistrationLimiter
{
    public const int MaxAttempts = 5;
    public static readonly TimeSpan Window = TimeSpan.FromHours(1);

    internal sealed class Bucket
    {
        public readonly SemaphoreSlim Gate = new(1, 1);
        public readonly Queue<long> Creations = new();
        public int Users;
    }

    private readonly TimeProvider _clock;
    private readonly Lock _lock = new();
    private readonly Dictionary<string, Bucket> _buckets = new(StringComparer.Ordinal);
    private int _callsSincePrune;

    public RegistrationLimiter() : this(TimeProvider.System)
    {
    }

    public RegistrationLimiter(TimeProvider clock) => _clock = clock;

    public async Task<Lease?> AcquireAsync(HttpContext context)
    {
        var address = context.Connection.RemoteIpAddress;
        var key = address is null ? "unknown" :
            (address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address).ToString();
        Bucket bucket;

        lock (_lock)
        {
            if (++_callsSincePrune >= 256)
            {
                _callsSincePrune = 0;
                Prune(_clock.GetTimestamp());
            }

            if (!_buckets.TryGetValue(key, out bucket!))
                _buckets[key] = bucket = new Bucket();
            bucket.Users++;
        }

        try
        {
            await bucket.Gate.WaitAsync(context.RequestAborted);
        }
        catch
        {
            ReleaseReference(bucket);

            throw;
        }

        var now = _clock.GetTimestamp();
        RemoveExpired(bucket.Creations, now);

        if (bucket.Creations.Count >= MaxAttempts)
        {
            var retry = Window - _clock.GetElapsedTime(bucket.Creations.Peek(), now);
            context.Response.Headers.RetryAfter = Math.Ceiling(retry.TotalSeconds).ToString(CultureInfo.InvariantCulture);
            bucket.Gate.Release();
            ReleaseReference(bucket);

            return null;
        }

        return new Lease(this, bucket);
    }

    private void ReleaseReference(Bucket bucket)
    {
        lock (_lock)
            bucket.Users--;
    }

    private void RemoveExpired(Queue<long> queue, long now)
    {
        while (queue.Count > 0 && _clock.GetElapsedTime(queue.Peek(), now) >= Window)
            queue.Dequeue();
    }

    private void Prune(long now)
    {
        foreach (var (key, bucket) in _buckets)
        {
            if (bucket.Users != 0)

                continue;
            RemoveExpired(bucket.Creations, now);
            if (bucket.Creations.Count == 0)
                _buckets.Remove(key);
        }
    }

    public sealed class Lease : IDisposable
    {
        private readonly RegistrationLimiter _owner;
        private Bucket? _bucket;

        internal Lease(RegistrationLimiter owner, Bucket bucket) => (_owner, _bucket) = (owner, bucket);

        public void Commit()
        {
            var bucket = _bucket ?? throw new ObjectDisposedException(nameof(Lease));
            bucket.Creations.Enqueue(_owner._clock.GetTimestamp());
            Dispose();
        }

        public void Dispose()
        {
            var bucket = Interlocked.Exchange(ref _bucket, null);

            if (bucket is null)

                return;
            bucket.Gate.Release();
            _owner.ReleaseReference(bucket);
        }
    }
}
