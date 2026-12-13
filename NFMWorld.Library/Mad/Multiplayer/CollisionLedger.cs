using NFMWorldLibrary.Backend;
using NFMWorldLibrary.Backend.Gamemodes;
using NFMWorldLibrary.Multiplayer.Packets.C2S;
using NFMWorldLibrary.Multiplayer.Packets.S2C;

namespace NFMWorldLibrary.Multiplayer;

/// <summary>One race, including the driver's locally owned bots. Times are on the GM clock.</summary>
public sealed class CollisionLedger
{
    public const int ToleranceMs = 48;
    public const int MaxAgeMs = 1000;

    private readonly List<C2S_CollisionReport> _local = [];
    private readonly HashSet<ulong> _processed = [];
    private readonly Queue<(ulong Id, long Received)> _expiry = new();
    private ulong _sequence;

    public static void Attach(BaseClientGamemode mode, Action<BackendCar, BackendCar, bool> report, Action drain)
    {
        mode.CollisionReported = report;
        mode.BeforeCollisionPass = drain;
    }

    public bool TryApply(
        BaseClientGamemode mode,
        BackendCar local,
        BackendCar remote,
        in S2C_CollisionResolution resolution,
        long now
    )
        => ShouldApply(resolution, now)
           && mode.ApplyCollisionCorrection(
               local,
               remote,
               resolution.LocalFrame,
               resolution.OtherFrame,
               resolution.LocalDominant
           );

    public void Record(ref C2S_CollisionReport report)
    {
        report.Sequence = ++_sequence;
        Expire(report.ServerTimeMs);
        _local.Add(report);
    }

    private void Expire(long now)
    {
        while (_expiry.TryPeek(out var item) && item.Received < now - MaxAgeMs - ToleranceMs)
            _processed.Remove(_expiry.Dequeue().Id);

        for (var i = _local.Count - 1; i >= 0; --i)
            if (_local[i].ServerTimeMs < now - MaxAgeMs - ToleranceMs)
                _local.RemoveAt(i);
    }

    // Confirmations consume their exact prediction. For a missed or delayed report, consume
    // only the nearest still-unmatched prediction, never a whole window of sustained contact.
    public bool ShouldApply(in S2C_CollisionResolution resolution, long now)
    {
        if (resolution.EncounterId == 0
            || resolution.ServerTimeMs < now - MaxAgeMs
            || resolution.ServerTimeMs > now + ToleranceMs)
            return false;

        Expire(now);

        if (!_processed.Add(resolution.EncounterId))
            return false;
        _expiry.Enqueue((resolution.EncounterId, now));

        var best = -1;
        long distance = ToleranceMs + 1;

        for (var i = 0; i < _local.Count; i++)
        {
            var hit = _local[i];

            if (hit.PlayerId != resolution.PlayerId
                || hit.OtherId != resolution.OtherId
                || hit.Generation != resolution.Generation
                || hit.OtherGeneration != resolution.OtherGeneration
                || hit.Reset != resolution.Reset
                || hit.OtherReset != resolution.OtherReset)
                continue;

            if (resolution.MatchedSequence != 0)
            {
                if (hit.Sequence != resolution.MatchedSequence)
                    continue;
                best = i;

                break;
            }

            var delta = Math.Abs(hit.ServerTimeMs - resolution.ServerTimeMs);

            if (delta < distance)
            {
                best = i;
                distance = delta;
            }
        }

        if (best >= 0)
            _local.RemoveAt(best);

        return best < 0 && resolution.MatchedSequence == 0;
    }
}
