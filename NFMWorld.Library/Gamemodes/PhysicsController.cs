using NFMWorld.PluginSystem;
using NFMWorldLibrary.Gamemodes;
using Maxine.Extensions.Collections;
using NFMWorldLibrary.Util;
using NFMWorldLibrary.Navigation;

namespace NFMWorldLibrary.Backend.Gamemodes;

[PluginVisible]
[method: PluginVisible]
public partial class PhysicsController(IReadOnlyList<ClientSidePlayer> players, BackendStage stage)
{
    private int _newTick;
    private HashSet<(int, int)>? _reportedPairs;

    private bool _applyingCorrection;
    private bool _inBeforeCollisionPass;
    internal bool DeferAirchecks { get; set; }
    private bool _airchecksPending;
    private bool _allShippedCarsPending;

    [PluginVisible] public bool CarCollisionsEnabled { get; set; } = true;

    private readonly List<(int First, int Second)> _contacts = [];

    /// <summary>
    /// Player indices, smaller first, of every two cars that hit each other in the last <see cref="GameTick"/>
    /// and of which this client simulates at least one.
    /// </summary>
    [PluginVisible]
    public IReadOnlyList<(int First, int Second)> Contacts => _contacts;

    private void AddContact(ClientSidePlayer left, ClientSidePlayer right)
    {
        var pair = (Math.Min(left.Index, right.Index), Math.Max(left.Index, right.Index));
        _contacts.Add(pair);
    }

    // Remote cars supply contact geometry but never take speculative damage or drive locally.
    [PluginVisible] public bool SuppressRemoteSimulation { get; set; }

    public struct WheelImpulse
    {
        public SafeInlineArray4<fix64> X, Z;

        internal static WheelImpulse Since(CarPhysics car, SafeInlineArray4<fix64> x, SafeInlineArray4<fix64> z)
        {
            for (var i = 0; i < 4; i++)
            {
                x[i] = car.Scx[i] - x[i];
                z[i] = car.Scz[i] - z[i];
            }

            return new WheelImpulse { X = x, Z = z };
        }
    }

    public readonly record struct PredictedImpact(int Points, uint RepairRevision, WheelImpulse? Impulse = null)
    {
        internal bool TranslationOnly { get; init; }
        internal int? CreditBefore { get; init; }
    }

    public Action<BackendCar, BackendCar, bool, PredictedImpact>? CollisionReported { get; set; }
    public Action? BeforeCollisionPass { get; set; }

    private readonly struct PlayerEnumerable(IReadOnlyList<ClientSidePlayer> players)
    {
        public Enumerator GetEnumerator() => new(players);
    }

    private struct Enumerator(IReadOnlyList<ClientSidePlayer> players)
    {
        private readonly IReadOnlyList<ClientSidePlayer> _players = players;
        private readonly ObservableUnlimitedArray<ClientSidePlayer>? _array =
            players as ObservableUnlimitedArray<ClientSidePlayer>;

        private readonly int _count = players.Count;
        private int _index = -1;

        public readonly ClientSidePlayer Current => _array is not null ? _array[_index] : _players[_index];

        public bool MoveNext() => ++_index < _count;

        public void Dispose()
        {
        }
    }

    private PlayerEnumerable PlayerList => new(players);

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
        foreach (var player in PlayerList)
        {
            if (player.Info.IsClientPlayer)
                return (player.Info.Id, false);
        }

        return (Guid.Empty, true);
    }

    [PluginVisible]
    public void PrepareAirchecks() => PrepareAirchecks(allShippedCars: false);

    /// <param name="allShippedCars">Bots may be given other cars during the race.</param>
    internal void PrepareAirchecks(bool allShippedCars)
    {
        if (DeferAirchecks)
        {
            _airchecksPending = true;
            _allShippedCarsPending |= allShippedCars;

            return;
        }

        if (!players.Any(p => p.Bot is not null && p.Car is not null))
            return;

        AircheckBank.Prepare(stage, players.Where(p => p.Bot is not null).Select(p => p.Car).OfType<BackendCar>());
        if (allShippedCars)
            AircheckBank.LoadBaked(stage);
    }

    internal void PrepareDeferredAirchecks()
    {
        DeferAirchecks = false;

        if (!_airchecksPending)
            return;
        _airchecksPending = false;
        PrepareAirchecks(_allShippedCarsPending);
        _allShippedCarsPending = false;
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

            foreach (var p in PlayerList)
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
        foreach (var player in PlayerList)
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
        _contacts.Clear();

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

            foreach (var left in PlayerList)

            foreach (var right in PlayerList)
            {
                if (ReferenceEquals(left, right) || left.Car is not { } leftCar || right.Car is not { } rightCar)
                    continue;

                var localLeft = !suppress || IsLocallySimulated(left, localPlayerId, spectating);
                var localRight = !suppress || IsLocallySimulated(right, localPlayerId, spectating);

                if (localLeft && localRight)
                {
                    if (leftCar.CollideWith(rightCar, stage))
                        AddContact(left, right);
                }
                else if (localLeft || localRight)
                {
                    var localCar = localLeft ? leftCar : rightCar;
                    var damageBefore = localCar.CarPhysics.DamagePoints;
                    var creditBefore = localCar.CarPhysics.LastDamageFrom;
                    var xBefore = localCar.CarPhysics.Scx;
                    var zBefore = localCar.CarPhysics.Scz;
                    var contact = leftCar.CarPhysics.CollideLocalSide(leftCar, rightCar, stage, localLeft);
                    if (contact)
                        AddContact(left, right);

                    if (contact && CollisionReported is { } handler)
                    {
                        var remoteCar = localLeft ? rightCar : leftCar;

                        if ((_reportedPairs ??= []).Add((localCar.CarPhysics.Im, remoteCar.CarPhysics.Im)))
                        {
                            handler(
                                localCar,
                                remoteCar,
                                localLeft,
                                new PredictedImpact(
                                    localCar.CarPhysics.DamagePoints - damageBefore,
                                    localCar.CarPhysics.RepairRevision,
                                    WheelImpulse.Since(localCar.CarPhysics, xBefore, zBefore)
                                )
                                {
                                    CreditBefore = creditBefore
                                }
                            );
                        }
                    }
                }
            }
        }

        foreach (var player in PlayerList)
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
        PredictedImpact? prediction = null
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
                prediction
            );
        }
        finally
        {
            _applyingCorrection = false;
        }
    }
}
