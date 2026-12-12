using System.Diagnostics;

namespace NFMWorldLibrary.Multiplayer;

public static class MonotonicClock
{
    // Milliseconds from a monotonic high-resolution counter (Stopwatch timestamp).
    public static long NowMilliseconds()
        => (long)(Stopwatch.GetTimestamp() * (1000.0 / Stopwatch.Frequency));
}

public static class TickSequence
{
    public static int SignedDelta(uint candidate, uint last)
        => unchecked((int)(candidate - last));

    public static bool IsAfter(uint candidate, uint last)
        => SignedDelta(candidate, last) > 0;
}

public static class MonotonicBounds
{
    public const long MaxSafeMilliseconds = 31_536_000_000_000L;
    public static long Clamp(long ms) => Math.Clamp(ms, 0, MaxSafeMilliseconds);
}

public sealed class ClockOffsetEstimator
{
    private const int MaxSamples = 32;
    private const long WindowMs = 30_000;
    private const long MaxRttMs = 30_000;

    private struct Sample
    {
        public long Rtt;
        public long Offset;
        public long At;
    }

    private readonly Sample[] _samples = new Sample[MaxSamples];
    private int _count;
    public bool HasEstimate => _count > 0;
    public int SampleCount => _count;
    public void Reset() => _count = 0;

    private bool Best(out long rtt, out long offset)
    {
        rtt = 0;
        offset = 0;
        var found = false;

        for (var i = 0; i != _count; i++)
        {
            var s = _samples[i];

            if (!found || Math.Sign(s.Rtt - rtt) == -1)
            {
                found = true;
                rtt = s.Rtt;
                offset = s.Offset;
            }
        }

        return found;
    }

    public long OffsetMilliseconds => Best(out _, out var o) ? o : 0;
    public long EstimatedRttMilliseconds => Best(out var r, out _) ? r : 0;

    public bool AddSample(long t0, long t1, long t2, long t3)
    {
        if (Math.Sign(t3 - t0) == -1)
            return false;
        var processing = t2 - t1;

        if (Math.Sign(processing) == -1)
            return false;
        var rtt = (t3 - t0) - processing;

        if (Math.Sign(rtt) == -1 || Math.Sign(rtt - MaxRttMs) == 1)
            return false;

        return AddValid(rtt, ((t1 - t0) + (t2 - t3)) / 2, t3);
    }

    private bool AddValid(long rtt, long offset, long at)
    {
        var w = 0;
        for (var i = 0; i != _count; i++)
            if (Math.Sign(at - _samples[i].At - WindowMs) != 1)
                _samples[w++] = _samples[i];
        _count = w;

        if (_count == MaxSamples)
        {
            for (var i = 1; i != _count; i++)
                _samples[i - 1] = _samples[i];
            _count--;
        }

        _samples[_count++] = new Sample { Rtt = rtt, Offset = offset, At = at };

        return true;
    }

    public bool TryEstimateAgeMilliseconds(long localNowMs, long captureServerMs, out long ageMs)
    {
        ageMs = 0;

        if (!Best(out _, out var offset))
            return false;
        ageMs = Math.Clamp(localNowMs + offset - captureServerMs, 0, 60_000);

        return true;
    }
}

public readonly struct SnapshotReceiveMetadata
{
    public readonly long SenderMonotonicMs;
    public readonly TimeSpan? EstimatedAge;
    public readonly ulong StreamGeneration;
    public readonly ulong SenderStreamGeneration;
    public readonly uint SenderTick;
    public readonly long ServerRelayMonotonicMs;
    public readonly ulong SenderResetSequence;

    public SnapshotReceiveMetadata(
        long senderMonotonicMs,
        TimeSpan? estimatedAge,
        ulong streamGeneration,
        ulong senderStreamGeneration,
        uint senderTick,
        long serverRelayMonotonicMs,
        ulong senderResetSequence = 0
    )
    {
        SenderMonotonicMs = MonotonicBounds.Clamp(senderMonotonicMs);
        EstimatedAge = estimatedAge;
        StreamGeneration = streamGeneration;
        SenderStreamGeneration = senderStreamGeneration;
        SenderTick = senderTick;
        ServerRelayMonotonicMs = MonotonicBounds.Clamp(serverRelayMonotonicMs);
        SenderResetSequence = senderResetSequence;
    }
}

public delegate void PredictionStateReceivedHandler(int index, PlayerState state, SnapshotReceiveMetadata metadata);
