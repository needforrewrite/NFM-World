using NFMWorld.PluginSystem;
using NFMWorldLibrary.Gamemodes;
using NFMWorldLibrary.Util;

namespace NFMWorldLibrary.Backend.Gamemodes;

[PluginVisible]
[method: PluginVisible]
public partial class PhysicsController(IReadOnlyList<ClientSidePlayer> players, BackendStage stage)
{
    private int _newTick = 0;

    [PluginVisible] public bool CarCollisionsEnabled { get; set; } = true;

    // When true, cars this client does not simulate locally are not speculatively
    // driven: no AI, no BackendCar.Drive, and no collisions with a remote car as
    // the subject (Collide mutates its left car).
    // Their authoritative state arrives over the network and is applied by the host,
    // and lag prediction (when enabled) extrapolates only the drawn pose, so simulating
    // the underlying cars here would only fire the sounds, damage and fix-ups of a
    // position nobody is drawing. The local player's own car, bots this client owns and
    // gamemode-created fake cars simulate locally. A locally simulated car as the
    // collision subject still resolves against a remote car subject-only, so the
    // local player keeps their collision feedback while the remote car is untouched.
    // Hosts enable this only alongside lag prediction; false keeps the full simulation.
    [PluginVisible] public bool SuppressRemoteSimulation { get; set; }

    // Whether this client simulates the player's car itself: its own car, a bot it
    // owns (including an ownerless bot, which this build drives itself), or a
    // gamemode-created fake. While spectating nothing counts as local: every
    // roster car is remote, matching the enabled receive path, which applies
    // authoritative state for all of them, so the two never disagree.
    [PluginVisible]
    public static bool IsLocallySimulated(ClientSidePlayer player, Guid localPlayerId, bool spectating)
    {
        if (spectating)
            return false;

        if (player.IsFake || player.Info.IsClientPlayer)
            return true;

        if (!player.Info.IsBot)
            return false;

        return player.Info.OwnerId == Guid.Empty || player.Info.OwnerId == localPlayerId;
    }

    // IsLocallySimulated for this controller's roster: the local player is its
    // first client player, and a roster without one is a spectator's.
    [PluginVisible]
    public bool IsLocallySimulated(ClientSidePlayer player)
    {
        var (localPlayerId, spectating) = LocalIdentity();

        return IsLocallySimulated(player, localPlayerId, spectating);
    }

    private (Guid LocalPlayerId, bool Spectating) LocalIdentity()
    {
        foreach (var player in players)
        {
            if (player.Info.IsClientPlayer)
                return (player.Info.Id, false);
        }

        return (Guid.Empty, true);
    }

    [PluginVisible]
    public void GameTick()
    {
        var suppress = SuppressRemoteSimulation;
        var (localPlayerId, spectating) = suppress ? LocalIdentity() : (Guid.Empty, false);

        // AI first, then collisions, then drives.
        foreach (var player in players)
        {
            if (suppress && !IsLocallySimulated(player, localPlayerId, spectating))
                continue;

            if (player.Car is not { HasLeftRace: true } && player.Bot is { } bot)
            {
                using var aiProfile = FrameProfile.Measure(FrameProfilePhase.Ai);
                bot.RunAi();
            }
        }

        using var physicsProfile = FrameProfile.Measure(FrameProfilePhase.Physics);

        // Inter-car collision at original tickrate (21.4 TPS)
        if (CarCollisionsEnabled && ++_newTick == Physics.OriginalTicksPerNewTick)
        {
            foreach (var left in players)

            foreach (var right in players)
            {
                // Collide mutates its left car, so a remote left is always
                // skipped under suppression. A local left against a remote
                // right resolves subject-only: the local car takes its full
                // response, the remote car stays authoritative and untouched.
                if (ReferenceEquals(left, right)
                    || (suppress && !IsLocallySimulated(left, localPlayerId, spectating)))
                    continue;

                if (left.Car is { } leftCar && right.Car is { } rightCar)
                {
                    if (suppress && !IsLocallySimulated(right, localPlayerId, spectating))
                        leftCar.CollideSubjectOnly(rightCar, stage);
                    else
                        leftCar.Collide(rightCar, stage);
                }
            }

            _newTick = 0;
        }

        foreach (var player in players)
        {
            if (suppress && !IsLocallySimulated(player, localPlayerId, spectating))
                continue;

            player.Car?.Drive(stage);
        }
    }
}
