using NFMWorld.PluginSystem;
using NFMWorldLibrary.Gamemodes;
using NFMWorldLibrary.Util;
using NFMWorldLibrary.Navigation;

namespace NFMWorldLibrary.Backend.Gamemodes;

[PluginVisible]
[method: PluginVisible]
public partial class PhysicsController(IReadOnlyList<ClientSidePlayer> players, BackendStage stage)
{
    private int _newTick = 0;

    [PluginVisible] public bool CarCollisionsEnabled { get; set; } = true;

    // Remote cars supply contact geometry but never take speculative damage or drive locally.
    [PluginVisible] public bool SuppressRemoteSimulation { get; set; }

    public Action<BackendCar, BackendCar, bool, bool>? CollisionReported { get; set; }
    public Action? BeforeCollisionPass { get; set; }
    private HashSet<(int, int)>? _reportedPairs;

    private bool _applyingCorrection;
    private bool _inBeforeCollisionPass;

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

    private Queue<(BackendCar Car, NavigationDriver.LaunchCandidate Lane, int Power)>? _launches;
    private NavigationProbe.VJumpSession? _probe;
    private long _launchRevision = -1;

    [PluginVisible]
    public void PrepareAirchecks()
    {
        if (!stage.NavigationCreated || !stage.Navigation.AdvanceLaunchScan(32))
            return;

        var nav = stage.Navigation;

        if (_launchRevision != nav.Revision)
        {
            _launchRevision = nav.Revision;
            _probe = null;
            _launches = new();
            var models = new HashSet<Rad.Rad3d>(ReferenceEqualityComparer.Instance);

            for (var g = 0; g < stage.Checkpoints.Count; g++)
            {
                var gate = stage.Checkpoints[g].Position;

                if (World.Ground - gate.Y <= 1200)
                    continue;

                foreach (var lane in nav.ComputeLaunchCandidates())
                {
                    if (!NavigationDriver.ServesGate(stage, lane, g))
                        continue;
                    var along = (double)(gate.X - lane.Lip.X) * (double)lane.DX
                                + (double)(gate.Z - lane.Lip.Z) * (double)lane.DZ;

                    if (along > 12000)
                        continue;
                    models.Clear();
                    foreach (var p in players)
                        if (p.Bot is not null && p.Car is { } car && models.Add(car.Rad))
                            _launches.Enqueue((car, lane, 95));
                }
            }
        }

        // One budget for the roster. Try every lane at full power before the lower bands.
        AdvanceAirchecks(256);
    }

    private void AdvanceAirchecks(int budget)
    {
        if (_launches is null || _launchRevision != stage.Navigation.Revision)
            return;

        while (budget > 0 && _launches.TryPeek(out var job))
        {
            var (car, lane, power) = job;
            _probe ??= new NavigationProbe.VJumpSession(stage, car, lane.Lip, lane, power);
            _probe.Advance(32);
            budget -= 32;

            if (!_probe.Done)
                continue;
            _launches.Dequeue();
            if (power > 60)
                _launches.Enqueue((car, lane, power - 5));
            _probe = null;
        }
    }

    [PluginVisible]
    public void GameTick()
    {
        if (stage.NavigationCreated)
        {
            stage.Navigation.PollHoopChanges();
            if (!stage.Navigation.PrepareStarted)
                stage.Navigation.Prepare();
            stage.Navigation.AdvanceWork(stage.Navigation.PreparationComplete ? 32 : 96);
            stage.Navigation.AdvanceLaunchScan(4);
            if (_launches is { Count: > 0 })
                AdvanceAirchecks(32);

            foreach (var p in players)
            {
                if (p.Info.IsBot && p.Car is { } botCar && !NavigationProbe.IsMeasured(botCar))
                {
                    NavigationProbe.ProfileFor(botCar);

                    break;
                }
            }
        }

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

        // Contact depth and dominance must be sampled on the same tick for every pair.
        if (CarCollisionsEnabled && ++_newTick == Physics.OriginalTicksPerNewTick)
        {
            _newTick = 0;

            if (suppress && !_applyingCorrection && BeforeCollisionPass is { } beforePass)
            {
                _inBeforeCollisionPass = true;

                try
                {
                    beforePass();
                }
                finally
                {
                    _inBeforeCollisionPass = false;
                }
            }

            _reportedPairs?.Clear();

            foreach (var left in players)

            foreach (var right in players)
            {
                if (ReferenceEquals(left, right) || left.Car is not { } leftCar || right.Car is not { } rightCar)
                    continue;

                var localLeft = !suppress || IsLocallySimulated(left, localPlayerId, spectating);
                var localRight = !suppress || IsLocallySimulated(right, localPlayerId, spectating);

                if (localLeft && localRight)
                    leftCar.Collide(rightCar, stage);
                else if (localLeft || localRight)
                {
                    var localCar = localLeft ? leftCar : rightCar;
                    var damageBefore = localCar.CarPhysics.DamagePoints;
                    var contact = leftCar.CarPhysics.CollideLocalSide(leftCar, rightCar, stage, localLeft);

                    if (contact && CollisionReported is { } handler)
                    {
                        var remoteCar = localLeft ? rightCar : leftCar;
                        if ((_reportedPairs ??= []).Add((localCar.CarPhysics.Im, remoteCar.CarPhysics.Im)))
                            handler(localCar, remoteCar, localLeft, localCar.CarPhysics.DamagePoints > damageBefore);
                    }
                }
            }
        }

        foreach (var player in players)
        {
            if (suppress && !IsLocallySimulated(player, localPlayerId, spectating))
                continue;

            player.Car?.Drive(stage);
        }
    }

    /// <summary>
    /// Applies an arbiter correction computed from historical pre-impact
    /// frames. Only accepted inside <see cref="BeforeCollisionPass"/> on the
    /// scheduled collision pass, with collisions enabled and suppression on;
    /// the solver re-runs at the historical frames with the supplied
    /// dominance and only the local car's deltas are kept (its current
    /// position and the remote car are preserved exactly). Never emits
    /// <see cref="CollisionReported"/>.
    /// </summary>
    internal bool ApplyCollisionCorrection(
        BackendCar? local,
        BackendCar? remote,
        in CarFrame localFrame,
        in CarFrame remoteFrame,
        bool localDominant,
        bool damageOnly = false
    )
    {
        if (!CarCollisionsEnabled || !SuppressRemoteSimulation || !_inBeforeCollisionPass || _applyingCorrection)
            return false;

        if (local is null || remote is null || ReferenceEquals(local, remote))
            return false;

        _applyingCorrection = true;

        try
        {
            return local.CarPhysics.ApplyHistoricalCollisionDelta(
                local,
                remote,
                localFrame,
                remoteFrame,
                localDominant,
                stage,
                damageOnly
            );
        }
        finally
        {
            _applyingCorrection = false;
        }
    }
}
