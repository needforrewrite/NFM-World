using NFMWorld.Gameplay.RaceHost;
using NFMWorldLibrary;
using NFMWorldLibrary.Backend;
using NFMWorldLibrary.Backend.Gamemodes;
using NFMWorldLibrary.Multiplayer;
using NFMWorldLibrary.Multiplayer.Packets.C2S;
using NFMWorldLibrary.Multiplayer.Packets.S2C;

namespace NFMWorld.Gameplay;

public partial class RacePhase
{
    private CollisionLedger? _collisionLedger;
    private Queue<(int Local, int Remote, S2C_CollisionResolution Resolution)>? _pendingCollisions;

    private void ReportCollision(BackendCar local, BackendCar other, bool localDominant, PhysicsController.PredictedDamage damage)
    {
        if (RaceState != RaceState.InProgress
            || _host is not NetworkRaceHost { IsConnected: true } network
            || GamemodeInstance is not BaseClientGamemode gm
            || local.HasLeftRace
            || other.HasLeftRace
            || !_remotePredictions.TryGetValue(other.CarPhysics.Im, out var remote)
            || remote.Car != other)
            return;

        var player = gm.Players[local.CarPhysics.Im];
        var opponent = gm.Players[other.CarPhysics.Im];

        if (player.IsFake || player.Car != local || !IsLocallySimulated(player) || opponent.Car != other)
            return;

        // The last sent state is the pre-Drive frame for this collision pass.
        var key = player.Info.IsBot ? player.Info.Id : Guid.Empty;

        if (!_sentPlacements.TryGetValue(key, out var sent)
            || sent.ServerMs == 0
            || sent.Car != local
            || sent.Revision != local.PlacementRevision
            || sent.Generation != network.SenderGeneration)
            return;

        var report = new C2S_CollisionReport
        {
            PlayerId = player.Info.Id, OtherId = opponent.Info.Id,
            Tick = sent.Tick, OtherTick = remote.LastTick, ServerTimeMs = sent.ServerMs,
            Generation = sent.Generation, OtherGeneration = remote.SenderGeneration,
            Reset = network.ResetSequence(key), OtherReset = remote.ResetSequence,
            LocalDominant = localDominant
        };
        _collisionLedger!.Record(ref report, damage);
        network.SendCollision(report);
    }

    private void ReceiveCollision(int local, int remote, S2C_CollisionResolution resolution)
    {
        if (RaceState != RaceState.InProgress || _host is not NetworkRaceHost { HasClockEstimate: true } network)
            return;

        (_pendingCollisions ??= new()).Enqueue((local, remote, resolution));
    }

    private void ApplyPendingCollisions()
    {
        if (_pendingCollisions is not { Count: > 0 } pending
            || _host is not NetworkRaceHost network
            || GamemodeInstance is not BaseClientGamemode gm)
            return;

        var now = network.ServerNowMs;

        // Claim exact sequences before matching unreported impacts by proximity.
        var remaining = pending.Count;

        while (pending.TryDequeue(out var item))
        {
            ref readonly var result = ref item.Resolution;

            if (remaining-- > 0 && result.MatchedSequence == 0)
            {
                pending.Enqueue(item);

                continue;
            }

            var player = gm.Players[item.Local];
            var opponent = gm.Players[item.Remote];
            var key = player.Info.IsBot ? player.Info.Id : Guid.Empty;

            if (RaceState != RaceState.InProgress
                || !IsLocallySimulated(player)
                || player.IsFake
                || player.Car is not { HasLeftRace: false, Wasted: false } local
                || opponent.Car is not { HasLeftRace: false } other
                || !_sentPlacements.TryGetValue(key, out var sent)
                || sent.Car != local
                || sent.Revision != local.PlacementRevision
                || result.Generation != network.SenderGeneration
                || result.Reset != network.ResetSequence(key)
                || !_remotePredictions.TryGetValue(item.Remote, out var remote)
                || remote.Car != other
                || result.OtherGeneration != remote.SenderGeneration
                || result.OtherReset != remote.ResetSequence)
                continue;

            _collisionLedger!.TryApply(gm, local, other, result, now);
        }
    }
}
