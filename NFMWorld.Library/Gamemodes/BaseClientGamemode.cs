using System.Diagnostics.CodeAnalysis;
using NFMWorldLibrary.Radpack;
using TightPack;
using NFMWorld.DriverInterface;
using NFMWorld.DriverInterface.DriverInterface;
using NFMWorld.PluginSystem;
using NFMWorld.Sfx;
using NFMWorldLibrary.Backend.AI;
using NFMWorldLibrary.Gamemodes;
using NFMWorldLibrary.Hud;
using NFMWorldLibrary.Plugins;
using NFMWorldLibrary.Util;

namespace NFMWorldLibrary.Backend.Gamemodes;

[PluginVisible(Visible.IncludingAllMembersOfType)]
public abstract class BaseClientGamemode : IGamemode
{
    /// <summary>Gamemode identifier (e.g., "nfmm/pvp").</summary>
    public abstract string GamemodeId { get; }

    [PluginVisible] public ClientGamemodeParameters Parameters { get; }

    /// <summary>The gamemode's config, available to bots that need to read its rules.</summary>
    [PluginVisible]
    public virtual Dictionary<string, object>? GamemodeConfig => null;

    internal IGamemodeContext GamemodeContext { get; }

    [PluginVisible] public ObservableUnlimitedArray<ClientSidePlayer> Players { get; }
    [PluginVisible] public BackendStage CurrentStage => GamemodeContext.CurrentStage;
    [PluginVisible] public bool IsMultiplayer => GamemodeContext.IsMultiplayer;
    [PluginVisible] public int NumPlayers => Players.Count;

    /// <summary>False for modes that race without checkpoint gates, such as Deathmatch.</summary>
    [PluginVisible]
    public virtual bool CheckpointsEnabled => true;

    /// <summary>
    /// Returns the race results if the race has finished, or null otherwise.
    /// </summary>
    [PluginVisible]
    public RaceResults? Results { get; protected internal set; }

    /// <summary>Per-frame HUD state for the client player.</summary>
    [PluginVisible]
    public HudStateData HudState { get; protected internal set; } = new();

    /// <summary>
    /// The player this client drives. Team modes can field more than one; a spectator drives
    /// none, which is why this is the first client player rather than a hard requirement.
    /// </summary>
    [PluginVisible]
    public ClientSidePlayer? ClientPlayer { get; }

    private PhysicsController? _physicsController;
    private bool _deferAirchecks;

    public bool DeferAircheckPreparation
    {
        get => _deferAirchecks;
        set
        {
            _deferAirchecks = value;
            if (_physicsController is { } physics)
                physics.DeferAirchecks = value;
        }
    }

    public void PrepareDeferredAirchecks() => _physicsController?.PrepareDeferredAirchecks();
    private bool _suppressRemoteSimulation;
    private Action<BackendCar, BackendCar, bool, PhysicsController.PredictedImpact>? _collisionReported;
    private Action? _beforeCollisionPass;

    private readonly IClientCallbacks _clientCallbacks;

    // One entry per attached AI: its plugin (which owns the load context) and the
    // instances it created, so End() can drop both in the right order.
    private readonly List<(AiPlugin Plugin, List<PluginAi> Instances)> _bots = [];

    private readonly RaceAnnouncer Announcer = new();
    private int _raceNoticeTicks;

    private int _lastClientCheckpoint;
    private int _lastCountdownTime;
    private fix64 _lcarx;
    private fix64 _lcarz;

    // Host-set for lag-prediction races: the registered PhysicsController skips
// speculative simulation of remote cars, and gamemode loops that drive or fix
// up cars themselves gate on IsLocallySimulated the same way. Setting this before
// the gamemode creates its controller (some create it in Begin) is fine; the
// value is applied when the controller registers. False keeps full simulation.
    [PluginVisible]
    public bool SuppressRemoteSimulation
    {
        get => _suppressRemoteSimulation;
        set
        {
            _suppressRemoteSimulation = value;
            if (_physicsController is { } physics)
                physics.SuppressRemoteSimulation = value;
        }
    }

    // Hands this gamemode's physics controller to the SuppressRemoteSimulation
    // switch. Call it right after constructing the controller; a gamemode that
    // replaces its controller registers the replacement the same way.
    [PluginVisible]
    protected void RegisterPhysicsController(PhysicsController physics)
    {
        _physicsController = physics;
        physics.DeferAirchecks = _deferAirchecks;
        physics.SuppressRemoteSimulation = _suppressRemoteSimulation;
        physics.CollisionReported = _collisionReported;
        physics.BeforeCollisionPass = _beforeCollisionPass;
    }

    // Host-only hooks. Reconciliation must not be callable from a plugin.
    internal Action<BackendCar, BackendCar, bool, PhysicsController.PredictedImpact>? CollisionReported
    {
        get => _physicsController?.CollisionReported ?? _collisionReported;
        set
        {
            _collisionReported = value;
            if (_physicsController is { } physics)
                physics.CollisionReported = value;
        }
    }

    internal Action? BeforeCollisionPass
    {
        get => _physicsController?.BeforeCollisionPass ?? _beforeCollisionPass;
        set
        {
            _beforeCollisionPass = value;
            if (_physicsController is { } physics)
                physics.BeforeCollisionPass = value;
        }
    }

    internal bool ApplyCollisionCorrection(
        BackendCar local,
        BackendCar remote,
        in CarFrame localFrame,
        in CarFrame remoteFrame,
        bool localDominant,
        PhysicsController.PredictedImpact? prediction = null
    )
        => _physicsController?.ApplyCollisionCorrection(local, remote, localFrame, remoteFrame, localDominant, prediction)
           ?? false;

    /// <summary>The side the HUD shows a player on, or null. The lobby's teams unless the gamemode has its own.</summary>
    [PluginVisible]
    public virtual HudTeam? TeamFor(ClientSidePlayer player) => GamemodeTeams.Hud(player.Info.Team);

    // Whether this client simulates the player's car itself, by the same rule
    // as PhysicsController.IsLocallySimulated: own car and owned (including
    // ownerless) bots are local, no bot is local for a spectator.
    [PluginVisible]
    public bool IsLocallySimulated(ClientSidePlayer player)
        => PhysicsController.IsLocallySimulated(player, ClientPlayer?.Info.Id ?? Guid.Empty, ClientPlayer is null);

    /// <summary>
    /// The player this client drives, or null for a spectator whose roster has none. A team
    /// mode could legitimately hold several, which is why this is the first rather than a
    /// requirement that there be exactly one.
    /// </summary>
    public static ClientSidePlayer? FirstClientPlayer(IReadOnlyList<ClientSidePlayer> players)
    {
        foreach (var player in players)
        {
            if (player.Info.IsClientPlayer)
                return player;
        }

        return null;
    }

    protected BaseClientGamemode(ClientGamemodeParameters clientGamemodeParameters, IGamemodeContext gamemodeContext)
    {
        Parameters = clientGamemodeParameters;
        GamemodeContext = gamemodeContext;
        Players = new ObservableUnlimitedArray<ClientSidePlayer>();
        foreach (var (parameters, idx) in clientGamemodeParameters.Players.Select((p, idx) => (p, idx)))
            Players.Add(
                new ClientSidePlayer(
                    parameters.Team > 0
                        ? parameters.Dressed(parameters.CarName, GamemodeTeams.Color(parameters.Team))
                        : parameters,
                    idx
                )
            );
        // A spectator roster has no client player, so this cannot be Single: it was, and a
        // spectator threw on construction before it could watch anything.
        ClientPlayer = FirstClientPlayer(Players.ToArray());
        _clientCallbacks = new PluginClientCallbacks(gamemodeContext.ClientCallbacks);
    }

    /// <summary>
    /// Called when an event is received from the server.
    /// The payload is a TightPack-serialized gamemode-specific event.
    /// </summary>
    public virtual void OnServerEvent(ReadOnlySpan<byte> payload)
    {
    }

    /// <summary>
    /// The gamemode's whole state, sent once after this client attached. Replaces rather than
    /// merges: it is a baseline, not a delta.
    /// </summary>
    public virtual void OnServerState(ReadOnlySpan<byte> payload)
    {
    }

    /// <summary>
    /// Called when the race is finished server-side.
    /// </summary>
    public virtual void OnServerRaceFinished(RaceResults results)
    {
    }

    /// <inheritdoc />
    public virtual void SetServerResults(RaceResults results)
    {
        Results = results;
        OnServerRaceFinished(results);
    }

    /// <summary>
    /// Sends a gamemode-specific event to the server using the sender injected
    /// by the host, falling back to <see cref="IGamemodeContext.SendServerEvent"/>.
    /// </summary>
    [PluginVisible]
    protected internal void SendServerEvent(ReadOnlySpan<byte> payload)
    {
        GamemodeContext.SendServerEvent(payload);
    }

    /// <summary>
    /// Sends a gamemode-specific event to the server using the sender injected
    /// by the host, falling back to <see cref="IGamemodeContext.SendServerEvent"/>.
    /// </summary>
    [PluginVisible]
    protected internal void SendServerEvent<T>(T payload)
        where T : ITightPackable<T>
    {
        SendServerEvent((ReadOnlySpan<byte>)TightPackSerializer.Serialize(payload));
    }

    /// <summary>
    /// Called to awake the gamemode.
    /// </summary>
    public virtual void Begin()
    {
    }

    /// <summary>
    /// Called to deinitialize the gamemode.
    /// </summary>
    /// <remarks>
    /// Overrides must call the base implementation, which releases any AI plugins this
    /// gamemode attached - those hold a collectible load context each.
    /// </remarks>
    public virtual void End()
    {
        ReleaseBots();
    }

    /// <summary>
    /// Called every game tick to update the gamemode as long as all players have loaded.
    /// </summary>
    public virtual void GameTick()
    {
        if (_raceNoticeTicks > 0 && --_raceNoticeTicks == 0)
            RaceNotice = null;
    }

    /// <summary>
    /// HUD widgets this gamemode wants mounted by the default HUD skins. Null or empty mounts
    /// nothing; the widget is data (anchor, label, 0..1 accessor) and the host draws it, which
    /// keeps a plugin's custom UI within the sandbox.
    /// </summary>
    public virtual IReadOnlyList<GamemodeHudWidget>? GetHudWidgets() => null;

    /// <summary>
    /// Whether this gamemode is a scored race that uses the host's standard completion UI
    /// (finish banner, the wasted-you're-out screen, the restart gate). True for competitive
    /// gamemodes; an unscored sandbox or attract drive returns false so the host does not
    /// hardcode which ids qualify.
    /// </summary>
    public virtual bool UsesStandardRaceCompletion => false;

    public virtual bool RespawnsWastedCars => false;

    /// <summary>What a bot of this gamemode should be doing at the moment.</summary>
    public virtual BotObjective BotObjectiveFor(ClientSidePlayer player) => BotObjective.Default;

    /// <summary>Whether a bot may pick the other player as a target. Players of one team never attack each other.</summary>
    public virtual bool BotMayAttack(ClientSidePlayer player, ClientSidePlayer target)
        => player.Info.Team == 0 || player.Info.Team != target.Info.Team;

    /// <summary>
    /// User-callable reset function that can be used to reset the gamemode state.
    /// </summary>
    /// <remarks>
    /// Releases any AI plugins first: overrides commonly call <see cref="Begin"/>, which
    /// re-attaches a bot per player, and an attach without a release leaks a load context
    /// per reset.
    /// </remarks>
    public virtual void Reset()
    {
        RaceNotice = null;
        _raceNoticeTicks = 0;
        ReleaseBots();
        Results = null;
        GamemodeContext.ClientCallbacks.RaceRestarted();
    }

    /// <summary>
    /// Called when the player pauses a local race. The default does nothing.
    /// </summary>
    public virtual void LocalPaused()
    {
    }

    /// <summary>
    /// Called when the player leaves the race before finishing. Gamemodes that tell the host
    /// about it override this; the default does nothing.
    /// </summary>
    public virtual void Forfeit()
    {
    }

    [PluginVisible]
    public virtual void ConfirmFinish()
    {
    }

    /// <summary>
    /// Invoked when a key is pressed.
    /// </summary>
    /// <param name="key">The key.</param>
    /// <param name="keys">The state of all keys.</param>
    public virtual void KeyPressed(Key key, in Keys keys)
    {
    }

    /// <summary>
    /// Invoked when a key is released.
    /// </summary>
    /// <param name="key">The key.</param>
    /// <param name="keys">The state of all keys.</param>
    public virtual void KeyReleased(Key key, in Keys keys)
    {
    }

    /// <summary>
    /// Invoked when a key character is typed.
    /// </summary>
    /// <param name="character">The character that was typed.</param>
    public virtual void KeyTyped(char character)
    {
    }

    /// <summary>
    /// Invoked when a mouse button is pressed.
    /// </summary>
    /// <param name="x">The X mouse position.</param>
    /// <param name="y">The Y mouse position.</param>
    /// <param name="button">The button that was pressed.</param>
    /// <param name="buttons">The state of all buttons.</param>
    /// <param name="ctrlKey">Whether the Control key is being held.</param>
    /// <param name="shiftKey">Whether the Shift key is being held.</param>
    /// <param name="altKey">Whether the Alt key is being held.</param>
    public virtual void MousePressed(
        int x,
        int y,
        MouseButton button,
        MouseButtons buttons,
        bool ctrlKey,
        bool shiftKey,
        bool altKey
    )
    {
    }

    /// <summary>
    /// Invoked when a mouse button is released.
    /// </summary>
    /// <param name="x">The X mouse position.</param>
    /// <param name="y">The Y mouse position.</param>
    /// <param name="button">The button that was released.</param>
    /// <param name="buttons">The state of all buttons.</param>
    /// <param name="ctrlKey">Whether the Control key is being held.</param>
    /// <param name="shiftKey">Whether the Shift key is being held.</param>
    /// <param name="altKey">Whether the Alt key is being held.</param>
    public virtual void MouseReleased(
        int x,
        int y,
        MouseButton button,
        MouseButtons buttons,
        bool ctrlKey,
        bool shiftKey,
        bool altKey
    )
    {
    }

    /// <summary>
    /// Invoked when a mouse button is released.
    /// </summary>
    /// <param name="x">The X mouse position.</param>
    /// <param name="y">The Y mouse position.</param>
    /// <param name="delta">The delta Y change.</param>
    /// <param name="buttons">The state of all buttons.</param>
    /// <param name="ctrlKey">Whether the Control key is being held.</param>
    /// <param name="shiftKey">Whether the Shift key is being held.</param>
    /// <param name="altKey">Whether the Alt key is being held.</param>
    public virtual void MouseScrolled(int x, int y, int delta, MouseButtons buttons, bool ctrlKey, bool shiftKey, bool altKey)
    {
    }

    /// <summary>
    /// Invoked when the mouse is moved.
    /// </summary>
    /// <param name="x">The X mouse position.</param>
    /// <param name="y">The Y mouse position.</param>
    /// <param name="buttons">The state of all buttons.</param>
    /// <param name="ctrlKey">Whether the Control key is being held.</param>
    /// <param name="shiftKey">Whether the Shift key is being held.</param>
    /// <param name="altKey">Whether the Alt key is being held.</param>
    public virtual void MouseMoved(int x, int y, MouseButtons buttons, bool ctrlKey, bool shiftKey, bool altKey)
    {
    }

    public virtual void Render()
    {
    }

    /// <summary>
    /// Rendering callbacks for client cars, such as ghost opacity and
    /// checkpoint glow.
    /// </summary>
    [PluginVisible]
    protected IClientCallbacks ClientCallbacks => _clientCallbacks;

    /// <summary>
    /// Attaches an AI from <c>data/ais/&lt;aiId&gt;/ai.dll</c> to <paramref name="player"/>,
    /// which drives it from then on via <see cref="PhysicsController.GameTick"/>.
    /// </summary>
    /// <remarks>
    /// The plugin is loaded per gamemode instance and released in <see cref="End"/>, so it
    /// is resident only for this race - never share one between runs. Returns null if no
    /// plugin is present, which leaves the player driven by nothing rather than failing
    /// the race. Bots of one race share the assembly: a copy each would be compiled and
    /// sandbox-checked again for every bot, in the middle of the race.
    /// </remarks>
    [RequiresUnreferencedCode("Loads a plugin assembly at run time.")]
    [PluginVisible]
    protected PluginAi? AttachBot(string aiId, ClientSidePlayer player)
    {
        aiId = player.Info.Ai?.Id ?? aiId;
        var (plugin, instances) = _bots.Find(bot => bot.Plugin.Id == aiId);

        if (plugin is null)
        {
            // An archive AI is its own package; the race host downloads it beforehand.
            plugin = RadpackReader.IsArchiveId(aiId)
                ? AiPlugin.Load(aiId, PluginPaths.For("ais", aiId, "ai.dll"), aiId)
                : AiPlugin.Load(aiId, PluginPaths.For("ais", aiId, "ai.dll"));

            if (plugin is null)
            {
                Logging.Warning($"No AI plugin '{aiId}'; '{player.Info.PlayerName}' will not be driven.");

                return null;
            }

            plugin.Precompile();
            instances = [];
            _bots.Add((plugin, instances));
        }

        var instance = plugin.Create(player, this);
        player.Bot = instance;
        instances.Add(instance);

        return instance;
    }

    /// <summary>
    /// Drops every bot and releases the plugin assemblies that provided them.
    /// </summary>
    private void ReleaseBots()
    {
        if (_bots.Count == 0)
            return;

        // Drop the references the gamemode holds before releasing the assemblies: an
        // instance's type lives in the plugin's context, so anything still pointing at
        // one keeps the whole context resident.

        foreach (var (_, instances) in _bots)
        {
            foreach (var instance in instances)
            {
                foreach (var player in Players)
                {
                    if (ReferenceEquals(player.Bot, instance))
                        player.Bot = null;
                }
            }

            instances.Clear();
        }

        foreach (var (plugin, _) in _bots)
            plugin.Unload();

        _bots.Clear();
    }

    public HudMessage? RaceNotice { get; private set; }
    public virtual string? ActiveRaceWarning => null;

    [PluginVisible]
    [ClientOnly]
    protected void AnnounceRaceNotice(string text)
        => AnnounceRaceNotice(text, HudMessageKind.Info, 3f);

    [PluginVisible]
    [ClientOnly]
    protected void AnnounceRaceNotice(string text, HudMessageKind kind, float seconds)
    {
        RaceNotice = new HudMessage(text, kind);
        _raceNoticeTicks = Math.Max(1, (int)Math.Ceiling(seconds * Physics.TargetTps));
    }

    [PluginVisible]
    [ClientOnly]
    protected void PlayWallTimerNotification() => SfxLibrary.wallTimer?.Play();

    [PluginVisible]
    [ClientOnly]
    protected void PlayFinishCheckpointSound(ushort checkpoint)
        => GamemodeContext.ClientCallbacks.PlayFinishCheckpointSound(checkpoint);

    /// <summary>Posts the race's status line; a gamemode uses it for its own warnings.</summary>
    [PluginVisible]
    [ClientOnly]
    protected void Announce(string text, HudMessageKind kind = HudMessageKind.Info, float seconds = 3f)
        => Announcer.Announce(text, kind, seconds);

    /// <summary>
    /// Convenience function to reset HUD state, visual FX and sounds.
    /// </summary>
    [PluginVisible]
    [ClientOnly]
    protected internal void ClientReset()
    {
        GamemodeContext.ClientCallbacks.ResetCheckpointGlow();

        HudState = new HudStateData { Lap = 1, TotalLaps = CurrentStage.Nlaps };
        Announcer.Reset();
        IBackend.Backend.StopAllSounds();
    }

    /// <summary>
    /// Convenience function to update HUD state and play sounds based on the given car's state.
    /// </summary>
    /// <param name="car">The client car</param>
    [PluginVisible]
    [ClientOnly]
    protected internal void UpdateHudAndSounds(BackendCar car)
    {
        var diffx = (float)(car.Position.X - _lcarx);
        var diffz = (float)(car.Position.Z - _lcarz);
        _lcarx = car.Position.X;
        _lcarz = car.Position.Z;

        HudState.Speed = MathF.Sqrt(diffx * diffx + diffz * diffz);
        HudState.Damage = ClientPlayer?.Car is { } own
            ? (float)car.CarPhysics.DamagePoints / own.Stats.Maxmag
            : 0f;
        HudState.WaterDamage = car.CarPhysics.WaterDamageFraction;
        HudState.Power = (float)car.CarPhysics.Power / 100f;

        if (CheckpointsEnabled && car.CurrentCheckpoint != _lastClientCheckpoint)
        {
            _lastClientCheckpoint = car.CurrentCheckpoint;
            if (!GamemodeContext.IsSpectating)
                SfxLibrary.checkpoint?.Play();
        }

        // A stage can declare laps and no checkpoint gates at all (football/stadium does), and
        // there is then nothing to highlight.
        if (CheckpointsEnabled && CurrentStage.Nlaps > 0 && CurrentStage.Checkpoints.Count > 0)
            GamemodeContext.ClientCallbacks.UpdateCheckpointGlow(
                car.CurrentCheckpoint,
                car.CurrentCheckpoint == CurrentStage.Checkpoints.Count - 1 && car.CurrentLap == CurrentStage.Nlaps - 1
            );

        Announcer.Tick(car, this);
        HudState.StatusMessage = Announcer.Status;
        HudState.StuntMessage = Announcer.Stunt;
    }

    /// <summary>
    /// Updates the countdown timer and plays the corresponding sound.
    /// </summary>
    /// <param name="countdownTime">The current countdown time.</param>
    [PluginVisible]
    [ClientOnly]
    protected void UpdateCountdown(int countdownTime)
    {
        if (countdownTime != _lastCountdownTime)
        {
            _lastCountdownTime = countdownTime;
            SfxLibrary.countdown[countdownTime].Play();
        }

        HudState.CountdownTimer = countdownTime;
    }
}
