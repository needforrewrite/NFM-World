using System.Runtime.InteropServices;
using NFMWorldLibrary.Navigation;
using NFMWorldLibrary.Content;
using NFMWorld.Accounts;
using NFMWorld.Interp;
using NFMWorld.Discord;
using NFMWorld.DriverInterface;
using NFMWorld.DriverInterface.DriverInterface;
using NFMWorld.Audio;
using NFMWorld.Audio.Voice;
using NFMWorld.Sfx;
using NFMWorld.Gameplay.RaceHost;
using NFMWorld.Reactor;
using NFMWorld.UI;
using NFMWorld.UI.Components;
using NFMWorld.UI.Hud;
using NFMWorld.UI.Routes;
using NFMWorld.UI.ViewModels;
using NFMWorldLibrary;
using NFMWorldLibrary.Backend;
using NFMWorldLibrary.Backend.Gamemodes;
using NFMWorldLibrary.Gamemodes;
using NFMWorldLibrary.Gamemodes.RaceHost;
using NFMWorldLibrary.Plugins;
using NFMWorldLibrary.Helpers;
using NFMWorldLibrary.Multiplayer;
using NFMWorldLibrary.FixedMath;
using NFMWorldLibrary.Util;
using NFMWorldLibrary.Hud;
using SignalsDotnet;

namespace NFMWorld.Gameplay;

/// <summary>
/// The single in-race phase for both singleplayer and multiplayer.
/// A gamemode (from <see cref="BaseGamemodeFactory"/>) drives gameplay while an
/// <see cref="IRaceHost"/> connects it to a host: in-process
/// (<see cref="LocalRaceHost"/>) for singleplayer, remote for multiplayer.
/// </summary>
public partial class RacePhase : BaseStageRenderingPhase, IGamemodeContext, IClientCallbacks
{
    public override DiscordPresence? Presence
    {
        get
        {
            var stageId = StageName ?? CurrentStage?.Backend.Path ?? "";
            var stageName = DiscordPresenceBuilder.StageName(this);
            var modeId = Gamemode.GamemodeId;
            var mode = GamemodeCatalog.DisplayName(modeId);
            var online = _host is NetworkRaceHost;
            string state;

            if (RaceState == NFMWorldLibrary.RaceState.Finished)
                state = $"{mode} · Finished";
            else if (RaceState == NFMWorldLibrary.RaceState.WaitingToStart)
                state = $"{mode} · Starting";
            else if (modeId == "nfmm/timetrial")
                state = "Time Trial";
            else
            {
                state = online ? $"{mode} · {Players.Count} players" : $"{mode} · {Players.Count} cars";

                if (online
                    && RaceState == NFMWorldLibrary.RaceState.InProgress
                    && UiState.Race.TotalRacers.Value > 1)
                    state += $" · {UiState.Race.Position.Value}/{UiState.Race.TotalRacers.Value}";

                var laps = UiState.Race.TotalLaps.Value;

                if (laps > 1)
                    state += $" · Lap {UiState.Race.Lap.Value}/{laps}";
            }

            return DiscordPresenceBuilder.Stage(
                $"race:{stageId}:{modeId}:{(online ? "online" : "local")}",
                stageName,
                state,
                stageId,
                stageName
            );
        }
    }

    /// <summary>The in-race HUD, with its pause menu wired to this phase.</summary>
    public override Node BuildUi() => RaceHudView.Build(
        new RaceHudView.Actions(
            Resume: ResumeRace,
            Restart: _host is LocalRaceHost ? RestartRace : null,
            Quit: QuitRace,
            Chat: _host is NetworkRaceHost ? _chat : null,
            SendChat: SendChat,
            CloseChat: CloseChat,
            Finish: _finish,
            ContinueFinish: ContinueRaceFinish,
            HudVisible: _hudVisible
        )
    );

    public readonly BaseGamemodeFactory Gamemode;
    public readonly IReadOnlyList<ClientSidePlayerInfo> Players;

    private readonly IRaceHost _host;
    private VoiceService? _voiceService;
    private bool _raceDisposed;

    // Gamemode teardown can still query the stage after the menu takes the scene.
    private BackendStage? _transferredStage;
    private bool _initializingRace;
    private Task? _navigationPreparation;
    private uint _ticks;
    private readonly UnlimitedArray<uint> _lastTick = [];
    private readonly Dictionary<int, RemotePrediction> _remotePredictions = [];
    private readonly Dictionary<Guid, (BackendCar Car, ulong Revision, uint Tick, long ServerMs,
        ulong Generation)> _sentPlacements = [];

    private readonly RaceInputController _input = new();
    private readonly RaceCameraDirector _cameraDirector = new();
    private readonly Signal<bool> _hudVisible = new(true);
    private readonly SettingsCameraPreview _settingsCamera = new();
    private BackendCar? _carCamOpponent;

    /// <summary>This client's player id in the match, so it can tell which bots it simulates.</summary>
    private readonly Guid _localPlayerId;

    /// <summary>
    /// Watching a race this client has no car in. There is no client player, so input drives
    /// nothing and the camera rides the watched car.
    /// </summary>
    private readonly bool _spectating;

    /// <summary>Player index explicitly selected by a spectator, or -1 if unlocked.</summary>
    private int _spectateLock = -1;
    private int _spectateTarget = -1;

    /// <summary>
    /// When an online race started waiting for the other players to load, or null if it never
    /// had to. A client that never reaches the Game Master gets no failure packet from anyone -
    /// the GM only knows connections it received - so this screen has to time out here too.
    /// </summary>
    private long? _waitingSince;

    /// <summary>How long a race waits to start before it gives up. Matches the server's own deadline.</summary>
    private const int LoadTimeoutMs = 20_000;

    // Both orderings are rebuilt at most once per tick: the HUD push and the camera tick each ask
    // for them, and sorting the roster several times a tick is wasted work.
    private ClientSidePlayer[]? _orderedPlayers;
    private ClientSidePlayer[]? _orderedOpponents;
    private BackendCar? _watchedHudCar;
    private Vector3 _watchedHudPosition;
    private float _watchedHudSpeed;
    private readonly SpectatorRaceFeedback _spectatorFeedback = new();
    private bool _spectatorFeedbackActive;

    // The chronometer and speedometer gadgets read a race clock and per-lap splits that no
    // gamemode tracks; the phase keeps them from its own tick cadence.
    private long _raceClockStart;
    private long _raceClockMs;
    private long _lapSplitStartMs;
    private int _trackedLap = -1;
    private readonly List<int> _lapSplits = [];

    // "Now listening" is an announcement, not a permanent label: it appears when a track starts
    // and retracts, and stays hidden while nothing is playing.
    private const long MusicAnnounceMs = 6000;
    private IRadicalMusic? _announcedMusic;
    private long _musicAnnounceUntilTick;

    private readonly List<PositionColorVertex> _aiNavVertices = [];
    private readonly Dictionary<int, NavigationStatus> _aiNavLastStatus = [];

    private bool _clientWonRaised;

    private readonly KillCounter _kills = new();
    internal bool RememberStage { get; init; } = true;

    private sealed class RemotePrediction(BackendCar car)
    {
        public readonly BackendCar Car = car;
        public readonly RemotePosePredictor Predictor = new();
        public ulong Generation;
        public ulong SenderGeneration;
        public ulong ResetSequence;
        public uint LastTick;
        public TimeSpan SimulationTime;
        public bool HasTick;
        public bool Snap;
    }

    public IGamemode? GamemodeInstance { get; protected set; }

    private bool CheckpointsEnabled => GamemodeInstance is not BaseClientGamemode gamemode
                                       || gamemode.CheckpointsEnabled;

    BackendStage IGamemodeContext.CurrentStage => CurrentStage?.Backend ?? _transferredStage!;
    bool IGamemodeContext.IsMultiplayer => _host is NetworkRaceHost;
    bool IGamemodeContext.IsSpectating => WatchingPlayers;

    public RacePhase(
        string stageName,
        BaseGamemodeFactory gamemode,
        IReadOnlyList<ClientSidePlayerInfo> players,
        IRaceHost host,
        bool spectating = false,
        BaseStageRenderingPhase? stageSource = null
    ) : base(stageName, stageSource)
    {
        Gamemode = gamemode;
        Players = players;
        _host = host;
        _spectating = spectating;
        _localPlayerId = players.FirstOrDefault(p => p.IsClientPlayer)?.Id ?? Guid.Empty;

        if (host is NetworkRaceHost network)
        {
            network.ChatReceived += ReceiveChat;
            network.PlayerLeft += ReceivePlayerLeft;
            network.VoiceReceived += ReceiveVoiceFrame;
            network.VoiceServerMuteReceived += ReceiveVoiceServerMute;
            _voiceService = new VoiceService(VoiceSpeakerPosition, VoiceAccountId) { LocalPlayerId = _localPlayerId };
            VoiceService.ToggleMuteRequested = _voiceService.ToggleMute;
        }

        try
        {
            if (CurrentStage is not null)
            {
                LoadStageMusic();
                _ = InitializeRaceAsync();
            }
        }
        catch
        {
            _host.Dispose();
            CurrentStage?.SetPlayers(null);
            // Same pin as Dispose: the widgets' accessors capture the gamemode.
            UiState.Race.GamemodeWidgets = [];
            GamemodeInstance?.End();
            GamemodeInstance = null;

            if (stageSource != null)
            {
                var takeMusic = stageSource is not StageSelectionPhase;
                stageSource.TakeStageFrom(this, takeMusic);
                if (!takeMusic)
                    UnloadStageMusic();
            }
            else
                base.Dispose(true);

            Gamemode.End();

            throw;
        }
    }

    protected override void OnStageLoaded() => _ = InitializeRaceAsync();

    private async Task InitializeRaceAsync()
    {
        if (_initializingRace)
            return;
        _initializingRace = true;
        using var loading = LoadingWork.Begin("Preparing race...");

        try
        {
            if (CurrentStage is { } current)
                await ContentCache.PrepareNavigationAsync(GarageController.ContentClient, current.Backend.Path);

            if (_raceDisposed || CurrentStage is null)
                return;

            if (_host is LocalRaceHost local)
            {
                var stage = CurrentStage!.Backend;
                var serverStage = await Task.Run(() => new BackendStage(stage.Path, stage.StageLoader, throwOnError: true));
                await LoadingWork.NextFrame;

                if (_raceDisposed || CurrentStage is null)
                    return;
                local.InitializeStage(serverStage);
            }
            else
                await LoadingWork.NextFrame;

            if (_raceDisposed || CurrentStage is null)
                return;

            // Race cars are built by the gamemode below, so their archive skins must be cached first.
            await SkinPrefetch.PrepareAsync(Players.Select(player => player.Cosmetics));
            await LoadingWork.NextFrame;

            if (_raceDisposed || CurrentStage is null)
                return;

            loading.Report("Generating navigation...");
            await LoadingWork.NextFrame;

            if (_raceDisposed || CurrentStage is null)
                return;

            GamemodeInstance = ReloadGamemode();
            if (GamemodeInstance is BaseClientGamemode predictionGamemode
                && _host is NetworkRaceHost { LagPredictionEnabled: true })
                predictionGamemode.SuppressRemoteSimulation = true;
            var client = GamemodeInstance as BaseClientGamemode;
            if (client is not null && !OperatingSystem.IsBrowser())
                client.DeferAircheckPreparation = true;
            GamemodeInstance?.Begin();

            var nav = CurrentStage.Backend.Navigation;

            if (OperatingSystem.IsBrowser())
            {
                nav.WarmUpBlocking();
            }
            else
            {
                _navigationPreparation = Task.Run(() =>
                    {
                        nav.WarmUpBlocking();
                        client?.PrepareDeferredAirchecks();
                    }
                );
                await _navigationPreparation;
                await LoadingWork.NextFrame;

                if (_raceDisposed || CurrentStage is null)
                    return;
            }

            InitializeRace(_host);
        }
        catch (Exception ex)
        {
            await LoadingWork.NextFrame;

            if (_raceDisposed || CurrentStage is null)
                return;
            Logging.Error($"Could not load stage '{CurrentStage?.Backend.Path}': {ex.Message}\n{ex.StackTrace}");
            OnStageLoadFailed(ex);
        }
    }

    protected override void OnStageLoadFailed(Exception error)
    {
        RaceState = RaceState.FailedToStart;
        base.OnStageLoadFailed(error);
    }

    private void InitializeRace(IRaceHost host)
    {
        if (GamemodeInstance is BaseClientGamemode warmGamemode)
        {
            foreach (var p in warmGamemode.Players)
            {
                if (p.Info.IsBot && p.Car is { } botCar)
                    StageNavigation.WarmProfile(botCar);

                if (p.Bot is NFMWorldLibrary.Backend.AI.PluginAi bot)
                {
                    var guard = 0;

                    while (!bot.WarmUp() && guard++ < 2000)
                    {
                    }
                }
            }
        }

        // The gamemode's Players array is the single source of truth for cars.
        // Point the client stage at it so CarVisuals are created per player.
        if (GamemodeInstance is BaseClientGamemode clientGamemode)
            CurrentStage.SetPlayers(clientGamemode.Players);

        // Host wiring: identical for local and network hosts.
        RaceState = RaceState.WaitingToStart;
        // Only an online race can wait on other people; a local one starts below.
        _waitingSince = host is LocalRaceHost ? null : System.Environment.TickCount64;
        host.RaceCanStart += () => RaceState = RaceState.InProgress;
        host.RaceFailedToStart += () => RaceState = RaceState.FailedToStart;

        if (host is NetworkRaceHost { LagPredictionEnabled: true } predictionHost)
        {
            predictionHost.PredictionStateReceived += ApplyPredictedPlayerState;

            if (!_spectating && GamemodeInstance is BaseClientGamemode racing)
            {
                _collisionLedger = new CollisionLedger();
                CollisionLedger.Attach(racing, ReportCollision, ApplyPendingCollisions);
                predictionHost.CollisionResolved += ReceiveCollision;
            }
        }
        else
            host.PlayerStateReceived += ApplyPlayerState;

        if (host is NetworkRaceHost network)
        {
            network.StagePieceStateReceived += CurrentStage.Backend.ApplyPieceState;
            CurrentStage.Backend.ObjectHit += SendStageImpact;
        }

        host.ServerEventReceived += payload =>
        {
            GamemodeInstance?.OnServerEvent(payload.Span);
            ResetWithdrawnFinish();
        };
        host.ServerStateReceived += payload =>
        {
            GamemodeInstance?.OnServerState(payload.Span);
            ResetWithdrawnFinish();
        };
        host.GameFinished += results =>
        {
            GamemodeInstance?.SetServerResults(results);
            RaceResults = results;
            RaceState = RaceState.Finished;

            if (_host is NetworkRaceHost)
                _ = CosmeticInventory.CheckAfterRaceAsync(GameSparker.AccountManager);

            if (_finishRequested)
            {
                _finishRequested = false;
                CloseChat();
                _input.Reset(ClientCar?.Control);
                _finish.TryShowSummary();
            }
        };

        StartReplayRecording();

        // Singleplayer has no loading sync — start immediately.
        if (host is LocalRaceHost localHost)
            localHost.Start();
    }

    /// <summary>
    /// The local client player's car, or null if the gamemode hasn't assigned one yet - or if
    /// there is no client player at all, which is every spectator.
    /// </summary>
    public BackendCar? ClientCar => (GamemodeInstance as BaseClientGamemode)?.ClientPlayer?.Car;

    private void SendStageImpact(int carIndex, StageImpact impact)
    {
        if (_spectating
            || RaceState != RaceState.InProgress
            || _host is not NetworkRaceHost network
            || GamemodeInstance is not BaseClientGamemode gm)
            return;

        foreach (var player in gm.Players)

            if (player.Index == carIndex
                && !player.IsFake
                && (player.Info.Id == _localPlayerId || player.Info.IsBot && player.Info.OwnerId == _localPlayerId))
            {
                network.SendStageImpact(player.Info.Id, impact);

                return;
            }
    }

    public RaceState RaceState
    {
        get;
        set
        {
            field = value;
            RaceStateChanged?.Invoke(this, value);
        }
    } = RaceState.WaitingToStart;

    public RaceResults? RaceResults { get; private set; }

    IClientCallbacks IGamemodeContext.ClientCallbacks => this;

    public event EventHandler<RaceState>? RaceStateChanged;

    /// <summary>
    /// Called when the race is exited, to pop the phase.
    /// </summary>
    public event EventHandler? Exited;

    /// <summary>Raised once per run when the local player wins a scored race.</summary>
    public event Action? ClientWon;

    /// <summary>Opponents the local player wasted this run. Local races only.</summary>
    public int ClientKills => _kills.Kills;

    /// <summary>
    /// Whether gameplay is paused and the pause menu is visible.
    /// </summary>
    public bool IsPaused { get; private set; }
    public bool WantsMouseCursor => IsPaused || _chat.Open.Value || _finish.ShowSummary.Value;

    /// <summary>
    /// Writes this frame's HUD values into the race view's signals.
    /// Skipped while paused - the pause menu shows its own snapshot.
    /// </summary>
    public override void PushUiState()
    {
        base.PushUiState();

        if (GamemodeInstance is not BaseClientGamemode gm)
            return;

        UiState.Race.Update(gm.HudState, IsPaused);
        UiState.Race.GamemodeWidgets = gm.GetHudWidgets() ?? [];
        var defeated = ShowingDeathResult;

        if (defeated)
        {
            UiState.Race.Finished.Value = true;
            UiState.Race.ClientWon.Value = false;
            UiState.Race.ClientLost.Value = true;
            UiState.Race.ResultTitle.Value = "YOU'RE WASTED";
            UiState.Race.StateText.Value = "";
            UiState.Race.StateTextEndsAt.Value = null;
            UiState.Race.StatusMessage = null;
            UiState.Race.StuntMessage = null;
        }

        _finish.Observe(
            UsesStandardRaceCompletion && (gm.HudState.Finished || defeated),
            System.Environment.TickCount64,
            !defeated && gm.HudState.ClientWon,
            CurrentStage?.Backend.Name ?? StageName,
            defeated ? "" : gm.HudState.StateText ?? "",
            lost: defeated || gm.HudState.ClientLost
        );
        _finish.ContinueSpectating.Value = defeated && _host is NetworkRaceHost;

        if (!gm.HudState.Finished)
            _clientWonRaised = false;
        else if (!_clientWonRaised && UsesStandardRaceCompletion && !defeated && gm.HudState.ClientWon)
        {
            _clientWonRaised = true;
            ClientWon?.Invoke();
        }

        UpdateHudPresentation(gm);
        UiState.Race.PresentationRevision.Value++;
    }

    private void UpdateHudPresentation(BaseClientGamemode gm)
    {
        var hud = UiState.Race;
        hud.IsPreview = SettingsView.HudPreviewActive;
        hud.Skin.Value = SettingsMenu.HudSkin;
        hud.Wasted = 0;
        hud.Opponents = 0;
        hud.Racers.Clear();
        hud.Markers.Clear();
        hud.Ghosts.Clear();

        if (gm.GamemodeId == "nfmm/timetrial")
            hud.Ghosts.AddRange(gm.HudState.Ghosts);
        hud.ClientPosition = null;
        hud.ClientHeading = 0;
        hud.TargetCheckpoint = null;
        hud.Checkpoints.Clear();
        foreach (var checkpoint in CurrentStage.Backend.Checkpoints)
            hud.Checkpoints.Add(((float)checkpoint.Position.X, (float)checkpoint.Position.Z));
        hud.TrackCenter = default;
        hud.ViewProjection = Camera.ViewProjectionMatrix;
        hud.MapPolygons = SettingsMenu.HudRadar ? CurrentStage.Minimap : [];

        hud.ArrowAngle = null;
        hud.ArrowTarget = "";
        hud.ArrowTargetPlayerIndex = null;
        hud.ArrowAtCars = false;
        hud.ArrowLocked = false;
        hud.ArrowDistanceMeters = null;
        hud.Spectating = WatchingPlayers;
        if (WatchingPlayers && SpectateCar() is { } watched)
            hud.ArrowTarget = OrderedPlayers(gm).FirstOrDefault(p => ReferenceEquals(p.Car, watched))?.Info.PlayerName ?? "";
        hud.TimeTrial = gm.GamemodeId == "nfmm/timetrial";
        var client = WatchingPlayers ? SpectateCar() : ClientCar;

        if (WatchingPlayers && client is not null)
        {
            hud.Speed.Value = _watchedHudSpeed;
            hud.Power.Value = (float)client.CarPhysics.Power / 100f;
            hud.Damage.Value = client.Stats.Maxmag > 0 ? (float)client.CarPhysics.DamagePoints / client.Stats.Maxmag : 0;
            hud.WaterDamage.Value = client.CarPhysics.WaterDamageFraction;
            hud.Position.Value = client.Placement + 1;
            hud.Lap.Value = Math.Min(client.CurrentLap + 1, CurrentStage.Backend.Nlaps);
            hud.TotalLaps.Value = CurrentStage.Backend.Nlaps;
            hud.TotalRacers.Value = gm.Players.Count;
        }

        // The gadget skins read data no gamemode tracks: the viewed car's speed over its own top
        // speed (the analogue needles), the phase's race clock and lap splits (the chronometer),
        // and the stage's music track (the visor).
        hud.SpeedFraction = client is { } needleCar && needleCar.Stats.Swits.Z > 0
            ? (float)needleCar.CarPhysics.Speed / needleCar.Stats.Swits.Z
            : null;
        hud.TopSpeed = client is { } speedCar && speedCar.Stats.Swits.Z > 0 ? speedCar.Stats.Swits.Z : null;
        hud.LapSplits.Clear();

        if (hud.TimeTrial)
        {
            var previous = 0;

            foreach (var split in gm.HudState.CompletedLapSplits)
            {
                hud.LapSplits.Add(split - previous);
                previous = split;
            }

            hud.LapSplits.Add(gm.HudState.LapTime - previous);
        }
        else
        {
            hud.LapSplits.AddRange(_lapSplits);
            hud.LapSplits.Add((int)(_raceClockMs - _lapSplitStartMs));
        }

        // The visor announces whichever soundtrack is playing right now: it shows for a few
        // seconds when a track starts (or is replaced) and then retracts. Reading the stage's
        // configured track instead left "Now listening" on screen for the whole race, and on
        // screen even when no music was playing at all.
        var playing = GameSparker.CurrentMusic;

        if (!ReferenceEquals(playing, _announcedMusic))
        {
            _announcedMusic = playing;
            _musicAnnounceUntilTick = System.Environment.TickCount64 + MusicAnnounceMs;
        }

        hud.MusicTrack = playing is not null
                         && System.Environment.TickCount64 < _musicAnnounceUntilTick
                         && GetMusicTrack() is { } musicTrack
            ? Path.GetFileNameWithoutExtension(musicTrack.Path)
            : null;

        if (WatchingPlayers)
        {
            hud.StatusMessage = _spectatorFeedback.Status;
            hud.StuntMessage = _spectatorFeedback.Stunt;
        }
        else if (gm.ActiveRaceWarning is { } warning)
        {
            hud.StatusMessage = new HudMessage(warning, HudMessageKind.Danger);
        }

        hud.StatusMessage = gm.RaceNotice ?? hud.StatusMessage;

        InvalidateOrdering();
        // One ordering for the sidebar and the lock keys, so the digit printed on a row is the
        // slot that locks that row's car. Every car is listed here (wasted ones included) so the
        // two never disagree about which index a car occupies.
        var lockSlot = 0;

        foreach (var player in OrderedPlayers(gm))
        {
            var car = player.Car!;
            var isViewed = ReferenceEquals(car, client);
            var damage = car.Stats.Maxmag > 0 ? (float)car.CarPhysics.DamagePoints / car.Stats.Maxmag : 0;
            // Opponents are numbered in listing order; that is what the lock keys address.
            var slot = player.Info.IsClientPlayer ? 0 : ++lockSlot;
            // An undead car cannot be locked on, so it has no digit to press.
            var shownSlot = car.Undead ? 0 : slot;
            // The player's name, not the car's: every car in a race can be the same model.
            var name = player.Info.PlayerName;
            var team = gm.TeamFor(player);
            var racerFrags = player.Index < gm.HudState.RacerFrags.Count
                ? gm.HudState.RacerFrags[player.Index]
                : -1;
            hud.Racers.Add(
                new HudRacer(
                    car.Placement + 1,
                    name,
                    damage,
                    isViewed,
                    car.Wasted,
                    shownSlot,
                    racerFrags,
                    PlayerId: player.Info.Id,
                    AccountId: player.Info.AccountId,
                    Speaking: _voiceService?.IsSpeaking(player.Info.Id) ?? false,
                    VoiceMutedByMe: VoiceService.IsMutedByMe(player.Info.Id, player.Info.AccountId),
                    ServerMuted: player.Info.Muted
                    || (player.Info.IsClientPlayer && _voiceService?.ServerMuted == true),
                    Team: team
                )
            );
            var bodyColors = CarPaint.BodyColors(car.Rad);
            var markerPosition = HasRemotePrediction(car) ? CurrentStage.GetCarVisual(car).Position : car.Position;
            hud.Markers.Add(
                new HudRacerMarker(
                    name,
                    (float)markerPosition.X,
                    (float)markerPosition.Y,
                    (float)markerPosition.Z,
                    car.Placement + 1,
                    isViewed,
                    car.Wasted,
                    RadarMap.Heading(
                        (float)car.Rotation.Xz.Degrees * MathF.PI / 180f,
                        (float)car.Rotation.Zy.Degrees * MathF.PI / 180f
                    ),
                    bodyColors.First,
                    bodyColors.Second,
                    team,
                    car.Undead
                )
            );

            if (isViewed)
                continue;
            hud.Opponents++;
            if (car.Wasted)
                hud.Wasted++;
        }

        hud.Racers.Sort(static (a, b) => a.Position.CompareTo(b.Position));
        var targetCar = client is null
            ? null
            : _input.CarCamHeld && !IsPaused && client.Control.Arrace
                ? _carCamOpponent
                : TargetCarFor(client);

        if (client is not null)
        {
            var position = HasRemotePrediction(client) ? CurrentStage.GetCarVisual(client).Position : client.Position;
            hud.ClientPosition = ((float)position.X, (float)position.Y, (float)position.Z);
            hud.ClientHeading = RadarMap.Heading(
                (float)client.Rotation.Xz.Degrees * MathF.PI / 180f,
                (float)client.Rotation.Zy.Degrees * MathF.PI / 180f
            );
            // Centre the minimap on the average checkpoint, so stages whose pieces sit away
            // from the declared bounds still map sensibly. Falls back to the stage bounds.
            var checkpoints = CurrentStage.Backend.Checkpoints;
            hud.TrackCenter = checkpoints.Count > 0 ? AverageCheckpoint(checkpoints) : StageCenter();

            if (CheckpointsEnabled && CurrentStage.Backend.Nlaps > 0 && checkpoints.Count > 0)
            {
                var next = checkpoints[Math.Clamp((int)client.CurrentCheckpoint, 0, checkpoints.Count - 1)];
                hud.TargetCheckpoint = ((float)next.Position.X, (float)next.Position.Z);
            }
        }

        if (WatchingPlayers)
            return;

        // If the client is out, or there is no car left to chase, car targeting ends. Losing the
        // locked car alone is not enough - TargetCarFor then falls back to the nearest opponent,
        // and toggling the arrow off/on should start from that fallback rather than a dead lock.
        if (client is not null && (targetCar is null || client.Wasted))
            client.Control.Arrace = false;
        if (client is not null
            && client.Control.ArrowLock >= 0
            && !OrderedOpponents(gm).Any(
                p => p.Index == client.Control.ArrowLock && p.Car is { Wasted: false, Undead: false }
            ))
            client.Control.ArrowLock = -1;
        hud.ArrowAtCars = client?.Control.Arrace ?? false;
        hud.ArrowLocked = hud.ArrowAtCars && (client?.Control.ArrowLock ?? -1) >= 0;

        if (hud.ArrowAtCars && targetCar is not null)
        {
            var opponent = OrderedOpponents(gm).FirstOrDefault(p => ReferenceEquals(p.Car, targetCar));
            hud.ArrowTarget = opponent?.Info.PlayerName ?? "";
            hud.ArrowTargetPlayerIndex = opponent?.Index;
        }

        if (ArrowTarget(client, targetCar) is not { } target)
            return;

        var direction = target - new Vector3((float)client.Position.X, (float)client.Position.Y, (float)client.Position.Z);
        var forward = Camera.LookAt - Camera.Position;

        if (direction.X * direction.X + direction.Z * direction.Z < 1
            || forward.X * forward.X + forward.Z * forward.Z < 1)
            return;
        var angle = MathF.Atan2(
            forward.Z * direction.X - forward.X * direction.Z,
            forward.X * direction.X + forward.Z * direction.Z
        )
                    * (180 / MathF.PI);
        hud.ArrowAngle = Math.Clamp(angle, hud.ArrowAtCars ? -100 : -130, hud.ArrowAtCars ? 100 : 130);
        // phy's arrow readout divides world units by 100, so the gadget shows the same number.
        hud.ArrowDistanceMeters = MathF.Sqrt(direction.X * direction.X + direction.Z * direction.Z) / 100f;
    }

    /// <summary>
    /// The phase-side race clock the chronometer and speedometer gadgets read: one clock for the
    /// whole race, plus a per-lap split that rolls over as the viewed car's lap advances. A local
    /// restart starts a fresh clock; online the clock just keeps running, which is what the
    /// spectator sees too.
    /// </summary>
    private void TickRaceClock()
    {
        if (_raceClockStart == 0)
        {
            _raceClockStart = System.Environment.TickCount64;
            _lapSplitStartMs = 0;
            _trackedLap = -1;
            _lapSplits.Clear();
        }

        _raceClockMs = System.Environment.TickCount64 - _raceClockStart;

        if (GamemodeInstance is not BaseClientGamemode gm)
            return;

        var lap = gm.HudState.Lap;

        if (lap < 1)
            return;

        if (lap != _trackedLap)
        {
            if (_trackedLap > 0)
                _lapSplits.Add((int)(_raceClockMs - _lapSplitStartMs));
            _trackedLap = lap;
            _lapSplitStartMs = _raceClockMs;
        }
    }


    /// <summary>
    /// What the guidance arrow points at: the targeted car in arrace mode, else the next
    /// checkpoint. Null when there is nothing to aim at, or the stage turned the arrow off with
    /// <c>noarrow()</c>. Shared with the car camera so it cannot aim somewhere the arrow doesn't.
    /// </summary>
    private Vector3? ArrowTarget(BackendCar? client, BackendCar? targetCar)
    {
        if (client is null || client.Wasted)
            return null;
        if (CurrentStage.Backend.Physics.NoArrow)
            return null;

        // A watched car's Arrace is not relayed, so a spectator's car camera always aims at cars.
        if ((WatchingPlayers || client.Control.Arrace) && targetCar is not null)
        {
            var position = HasRemotePrediction(targetCar)
                ? CurrentStage.GetCarVisual(targetCar).Position : targetCar.Position;

            return new Vector3((float)position.X, (float)position.Y, (float)position.Z);
        }

        if (!CheckpointsEnabled || CurrentStage.Backend.Nlaps == 0)
            return null;
        var checkpoints = CurrentStage.Backend.Checkpoints;

        if (checkpoints.Count == 0)
            return null;
        var checkpoint = checkpoints[Math.Clamp((int)client.CurrentCheckpoint, 0, checkpoints.Count - 1)];

        return new Vector3((float)checkpoint.Position.X, (float)checkpoint.Position.Y, (float)checkpoint.Position.Z);
    }

    private void UpdateWatchedFeedback()
    {
        var car = WatchingPlayers ? SpectateCar() : null;
        var target = car is not null && HasRemotePrediction(car)
            ? CurrentStage.GetCarVisual(car).Position : car?.Position;
        var position = target is { } p ? new Vector3((float)p.X, (float)p.Y, (float)p.Z) : Vector3.Zero;
        var delta = position - _watchedHudPosition;
        _watchedHudSpeed = car is not null && ReferenceEquals(car, _watchedHudCar)
            ? MathF.Sqrt(delta.X * delta.X + delta.Z * delta.Z) : 0;
        _watchedHudCar = car;
        _watchedHudPosition = position;

        if (WatchingPlayers && GamemodeInstance is BaseClientGamemode gamemode)
        {
            _spectatorFeedbackActive = true;
            _spectatorFeedback.Tick(car, gamemode);
            if (CheckpointsEnabled && _spectatorFeedback.PassedCheckpoint)
                SfxLibrary.checkpoint?.Play();
            if (_spectatorFeedback.PlayPowerUp && CurrentStage.CarSoundsEnabled)
                SfxLibrary.powerup?.Play();
            if (CheckpointsEnabled && _spectatorFeedback.NextCheckpoint is { } checkpoint)
                CurrentStage.Renderer.UpdateCheckpointGlow(checkpoint, _spectatorFeedback.FinishCheckpoint);
            else
                CurrentStage.Renderer.ResetCheckpointGlow();
        }
        else if (_spectatorFeedbackActive)
        {
            _spectatorFeedback.Reset();
            _spectatorFeedbackActive = false;
            _spectateTarget = -1;
            _spectateLock = -1;
        }
    }

    private void InvalidateOrdering()
    {
        _orderedPlayers = null;
        _orderedOpponents = null;
    }

    /// <summary>
    /// Players with a car, in the one order the sidebar and the lock keys agree on: the client
    /// first, then opponents by race position, ties broken by roster index. The tie-break matters
    /// because every car has <c>Placement = 0</c> before the first checkpoint, and a stable sort
    /// over an unordered roster would otherwise pick a different order each frame.
    /// </summary>
    private ClientSidePlayer[] OrderedPlayers(BaseClientGamemode gm)
        => _orderedPlayers ??= [.. gm.Players
            .Where(p => !p.IsFake && p.Car is not null)
            .OrderByDescending(p => p.Info.IsClientPlayer)
            .ThenBy(p => p.Car!.Placement)
            .ThenBy(p => p.Index)];

    /// <summary>The opponents in sidebar order: everyone in <see cref="OrderedPlayers"/> but the client.</summary>
    private ClientSidePlayer[] OrderedOpponents(BaseClientGamemode gm)
        => _orderedOpponents ??= [.. OrderedPlayers(gm).Where(p => !p.Info.IsClientPlayer)];

    /// <summary>
    /// The car the arrow targets: the car locked by <see cref="Control.ArrowLock"/> when it is
    /// still a live opponent, otherwise the nearest live opponent. Shared with the car camera.
    /// </summary>
    private BackendCar? TargetCarFor(BackendCar client)
    {
        if (GamemodeInstance is not BaseClientGamemode gm)
            return null;
        var opponents = OrderedOpponents(gm);

        if (opponents.Length == 0)
            return null;

        // ArrowLock is a player index, so other cars dying cannot shift it onto a different car.

        if (LockTargetHelper.LockedCar(opponents, client.Control.ArrowLock) is { } locked)
            return locked;

        return LockTargetHelper.NearestCar(opponents, client);
    }

    /// <summary>Opponent count in sidebar order, the number of lockable slots.</summary>
    private int LockableOpponents()
        => GamemodeInstance is BaseClientGamemode gm ? OrderedOpponents(gm).Length : 0;

    /// <summary>Sidebar slot → player index, for whichever list is being locked.</summary>
    private int LockTargetAt(int slot)
        => WatchingPlayers ? SpectateTargetAt(slot) : OpponentTargetAt(slot);

    private int SpectateTargetAt(int slot)
    {
        if (GamemodeInstance is not BaseClientGamemode gm)
            return -1;
        var players = _spectating ? OrderedPlayers(gm) : OrderedOpponents(gm);

        return slot >= 0 && slot < players.Length && players[slot].Car is { Wasted: false, Undead: false }
            ? players[slot].Index
            : -1;
    }

    /// <summary>
    /// Picks the leading living car when a target is needed, then keeps following it.
    /// </summary>
    private BackendCar? SpectateCar()
    {
        if (GamemodeInstance is not BaseClientGamemode gm)
            return null;
        var players = OrderedPlayers(gm);

        if (LockTargetHelper.LockedCar(players, _spectateTarget) is { } current)
            return current;

        _spectateTarget = -1;
        _spectateLock = -1;

        foreach (var player in players)
        {
            if (player.Car is { Wasted: false, Undead: false } car)
            {
                _spectateTarget = player.Index;

                return car;
            }
        }

        return null;
    }

    /// <summary>
    /// Resolves a lock slot (0-based, sidebar order) to that opponent's stable player index, or -1
    /// when the slot holds no live opponent. The digit prints from <see cref="HudRacer.LockSlot"/>
    /// using the same ordering, so a key always locks the car whose row shows it.
    /// </summary>
    private int OpponentTargetAt(int slot)
    {
        if (GamemodeInstance is not BaseClientGamemode gm)
            return -1;
        var opponents = OrderedOpponents(gm);

        return slot >= 0 && slot < opponents.Length && opponents[slot].Car is { Wasted: false, Undead: false }
            ? opponents[slot].Index
            : -1;
    }

    private (float X, float Z) StageCenter()
    {
        var stage = CurrentStage.Backend;

        return (stage.Sx + (float)stage.Ncx / 2, stage.Sz + (float)stage.Ncz / 2);
    }

    private static (float X, float Z) AverageCheckpoint(IReadOnlyList<StageObject> checkpoints)
    {
        var x = 0f;
        var z = 0f;

        foreach (var checkpoint in checkpoints)
        {
            x += (float)checkpoint.Position.X;
            z += (float)checkpoint.Position.Z;
        }

        return (x / checkpoints.Count, z / checkpoints.Count);
    }

    // ── Pause / Resume / Quit ─────────────────────────────────────

    /// <summary>
    /// Show the pause menu. Online this only stops this client driving - the race keeps
    /// running for everyone else, so <see cref="RaceState"/> is left alone.
    /// </summary>
    private void PauseRace()
    {
        if (IsPaused)
            return;
        CloseChat();
        _input.Reset(ClientCar?.Control);
        IsPaused = true;
        SoundEffects.SetPaused(true);
        if (_host is LocalRaceHost)
            GamemodeInstance?.LocalPaused();

        // The pause menu reads the same signals the HUD does, so one write is enough.
        if (GamemodeInstance is BaseClientGamemode gm)
            UiState.Race.Update(gm.HudState, true);
        else
            UiState.Race.Paused.Value = true;
    }

    /// <summary>
    /// Hide the pause menu.
    /// </summary>
    private void ResumeRace()
    {
        if (!IsPaused)
            return;
        IsPaused = false;
        SoundEffects.SetPaused(false);
        UiState.Race.Paused.Value = false;
    }

    private void RestartRace()
    {
        if (_host is not LocalRaceHost)
            return;
        GamemodeInstance?.Reset();
    }

    void IClientCallbacks.RaceRestarted()
    {
        if (_host is not LocalRaceHost localHost)
            return;
        CurrentStage!.Backend.ResetDestruction();
        localHost.Restart();
        _kills.Reset();
        RaceResults = null;
        _finish.Reset();
        RaceState = RaceState.InProgress;
        IsPaused = false;
        _input.Reset(ClientCar?.Control);
        _ticks = 0;
        _raceClockStart = 0;
        _raceClockMs = 0;
        _lapSplitStartMs = 0;
        _trackedLap = -1;
        _lapSplits.Clear();
        SoundEffects.SetPaused(false);
        UiState.Race.Paused.Value = false;
    }

    /// <summary>
    /// Quit the race entirely. Fires the <see cref="Exited"/> event,
    /// which the caller (e.g., MainMenuPhase) uses to pop the phase group.
    /// </summary>
    private void QuitRace()
    {
        ResumeRace();
        _input.Reset(ClientCar?.Control);

        // Online, leaving mid-race is a forfeit: the Game Master keeps the race going for
        // everyone else, and the transport is dropped by Dispose as if the game had closed.
        // A spectator is racing nothing, so it has nothing to forfeit - and a forfeit packet
        // from it would be read as one of the players walking out.
        if (!_spectating && _host is NetworkRaceHost && RaceState == RaceState.InProgress)
            GamemodeInstance?.Forfeit();

        SaveReplay();
        Exited?.Invoke(this, EventArgs.Empty);
    }

    public override void Enter()
    {
        base.Enter();
        var player = Players.FirstOrDefault(p => p.IsClientPlayer);
        if (RememberStage && player != null)
            MenuHistory.Remember(stage: StageName);
    }

    protected IGamemode ReloadGamemode()
    {
        return Gamemode.CreateGameMode(
            new ClientGamemodeParameters
            {
                Players = Players
            },
            this
        );
    }

    public override void Exit() => ExitRace(keepMusicPlaying: false);

    private void ExitRace(bool keepMusicPlaying)
    {
        CloseChat();
        ExitStage(keepMusicPlaying);
    }

    internal void ExitForMenu(bool keepMusicPlaying)
    {
        SaveReplay();
        ExitRace(keepMusicPlaying);
        var stage = CurrentStage!;
        _transferredStage = stage.Backend;
        _host.PlayerStateReceived -= ApplyPlayerState;
        DetachStageEvents(stage.Backend);
        stage.SetPlayers(null);
        stage.Backend.ResetDestruction();
        stage.Renderer.ResetCheckpointGlow();
    }

    private void DetachStageEvents(BackendStage stage)
    {
        if (_host is not NetworkRaceHost network)
            return;
        network.CollisionResolved -= ReceiveCollision;
        network.PredictionStateReceived -= ApplyPredictedPlayerState;
        network.StagePieceStateReceived -= stage.ApplyPieceState;
        stage.ObjectHit -= SendStageImpact;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _raceDisposed = true;

            if (_navigationPreparation is { IsCompleted: false } preparation)
            {
                try
                {
                    preparation.GetAwaiter().GetResult();
                }
                catch (Exception)
                {
                }
            }

            SaveReplay();
            _finish.Reset();

            if (_host is NetworkRaceHost network)
            {
                network.ChatReceived -= ReceiveChat;
                network.PlayerLeft -= ReceivePlayerLeft;
                network.VoiceReceived -= ReceiveVoiceFrame;
                network.VoiceServerMuteReceived -= ReceiveVoiceServerMute;
                if (CurrentStage is { } stage)
                    DetachStageEvents(stage.Backend);
            }

            _chat.Clear();
            VoiceService.ToggleMuteRequested = null;
            _voiceService?.Dispose();
            _voiceService = null;
            _host.Dispose();

            CurrentStage?.SetPlayers(null); // tears down visuals holding the gamemode's cars

            // The widgets hold the gamemode's value accessors, which capture the gamemode
            // itself: leaving them here pins the plugin's assembly for the process lifetime,
            // which the unload verifier reports as a leak.
            UiState.Race.GamemodeWidgets = [];

            GamemodeInstance?.End();
            GamemodeInstance = null;
            _transferredStage = null;
        }

        base.Dispose(disposing);
    }

    public override void KeyPressed(Key key, bool imguiWantsKeyboard, in Keys keys)
    {
        base.KeyPressed(key, imguiWantsKeyboard, keys);

        if (imguiWantsKeyboard || _chat.Open.Value || _finish.ShowSummary.Value)
            return;

        if (IsPaused && PauseMenuView.HandleKeyPressed(GameSparker.UiRenderer?.ActiveRoot, key))
            return;

        // Enter opens pause during gameplay and selects an item once the menu is open.

        if (key == Key.Escape || (!IsPaused && key == Key.Enter))
        {
            if (IsPaused)
                ResumeRace();
            // FailedToStart is always escapable: it is the only way out of a race whose Game
            // Master went away, and the pause menu's Quit is outside the host.
            else if (RaceState is RaceState.FailedToStart or RaceState.InProgress or RaceState.Finished)
                PauseRace();

            return;
        }

        // ── While paused, the UI owns input ────────────────────────

        if (IsPaused)
            return;

        if (key != Key.None
            && SettingsMenu.KeyBindings.KeyMatches(
                key,
                SettingsMenu.Bindings.ToggleHud,
                SettingsMenu.Bindings.PadToggleHud
            ))
        {
            _hudVisible.Value = !_hudVisible.Value;

            return;
        }

        if (SettingsMenu.KeyBindings.KeyMatches(key, SettingsMenu.Bindings.CycleView, SettingsMenu.Bindings.PadCycleView))
        {
            _cameraDirector.CycleViewMode();
            _input.SetFreelook(_cameraDirector.CurrentViewMode == RaceCameraDirector.ViewMode.Freelook, ClientCar?.Control);
        }

        // Spectate keys select a living player without changing anyone's car controls.

        if (WatchingPlayers)
        {
            if (SettingsMenu.KeyBindings.KeyMatches(
                key,
                SettingsMenu.Bindings.ToggleArrace,
                SettingsMenu.Bindings.PadToggleArrace
            ))
                return;
            var slots = SettingsMenu.Bindings.LockSlots;

            for (var slot = 0; slot < slots.Length; slot++)
            {
                if (!SettingsMenu.KeyBindings.KeyMatches(key, slots[slot], SettingsMenu.Bindings.PadLockSlots[slot]))
                    continue;
                var target = SpectateTargetAt(slot);

                if (target < 0)
                    break;
                // Releasing the lock picks a default target again.
                _spectateLock = _spectateLock == target ? -1 : target;
                _spectateTarget = _spectateLock;

                break;
            }

            GamemodeInstance?.KeyPressed(key, in keys);

            return;
        }

        // The arrow can only target cars while there is one to target.
        var lockable = LockableOpponents();
        _input.KeyPressed(key, ClientCar?.Control, lockable > 0, LockTargetAt);

        GamemodeInstance?.KeyPressed(key, in keys);
    }

    public override void KeyTyped(char character, bool imguiWantsKeyboard)
    {
        base.KeyTyped(character, imguiWantsKeyboard);

        if (imguiWantsKeyboard || IsPaused || _chat.Open.Value || _finish.ShowSummary.Value)
            return;

        GamemodeInstance?.KeyTyped(character);
    }

    public override void KeyHeld(bool imguiWantsKeyboard, in Keys keys)
    {
        base.KeyHeld(imguiWantsKeyboard, keys);

        var car = ClientCar;
        var watchingPlayers = WatchingPlayers;
        var inputBlocked = _chat.Open.Value || _finish.ShowSummary.Value || ShowingDeathResult;
        if (inputBlocked || watchingPlayers)
            _input.Reset(car?.Control);

        if (inputBlocked)
            return;

        var control = watchingPlayers ? null : car?.Control;

        if (imguiWantsKeyboard || IsPaused || GameSparker.devConsole.IsOpen())
        {
            _input.RefreshCamera(default, control);

            return;
        }

        var pad = GameSparker.Game.IsActive ? NFMWorld.Platform.SDL3.SdlWindow.GetGamepadState() : default;
        _input.RefreshCamera(GameSparker.Game.IsActive ? keys : default, control, pad);
        if (!watchingPlayers)
            _input.Refresh(in keys, control, car?.CarPhysics.Mtouch == false, pad);
    }

    public override void KeyReleased(Key key, bool imguiWantsKeyboard, in Keys keys)
    {
        base.KeyReleased(key, imguiWantsKeyboard, keys);
        if (_chatOpeningKey == key)
            _chatOpeningKey = null;

        _input.KeyReleased(key, ClientCar?.Control);

        if (IsPaused || _chat.Open.Value || _finish.ShowSummary.Value)
            return;

        GamemodeInstance?.KeyReleased(key, keys);
    }

    public override void MousePressed(
        int x,
        int y,
        bool imguiWantsMouse,
        MouseButton button,
        MouseButtons buttons,
        bool ctrlKey,
        bool shiftKey,
        bool altKey
    )
    {
        base.MousePressed(x, y, imguiWantsMouse, button, buttons, ctrlKey, shiftKey, altKey);

        if (IsPaused || _chat.Open.Value || _finish.ShowSummary.Value)
            return;

        GamemodeInstance?.MousePressed(x, y, button, buttons, ctrlKey, shiftKey, altKey);
    }

    public override void MouseReleased(
        int x,
        int y,
        bool imguiWantsMouse,
        MouseButton button,
        MouseButtons buttons,
        bool ctrlKey,
        bool shiftKey,
        bool altKey
    )
    {
        base.MouseReleased(x, y, imguiWantsMouse, button, buttons, ctrlKey, shiftKey, altKey);

        if (IsPaused || _chat.Open.Value || _finish.ShowSummary.Value)
            return;

        GamemodeInstance?.MouseReleased(x, y, button, buttons, ctrlKey, shiftKey, altKey);
    }

    public override void MouseScrolled(
        int x,
        int y,
        int delta,
        bool imguiWantsMouse,
        MouseButtons buttons,
        bool ctrlKey,
        bool shiftKey,
        bool altKey
    )
    {
        base.MouseScrolled(x, y, delta, imguiWantsMouse, buttons, ctrlKey, shiftKey, altKey);

        if (IsPaused || _chat.Open.Value || _finish.ShowSummary.Value)
            return;

        GamemodeInstance?.MouseScrolled(x, y, delta, buttons, ctrlKey, shiftKey, altKey);
    }

    public override void MouseMoved(
        int x,
        int y,
        bool imguiWantsMouse,
        MouseButtons buttons,
        bool ctrlKey,
        bool shiftKey,
        bool altKey
    )
    {
        base.MouseMoved(x, y, imguiWantsMouse, buttons, ctrlKey, shiftKey, altKey);

        if (IsPaused || _chat.Open.Value || _finish.ShowSummary.Value)
            return;

        GamemodeInstance?.MouseMoved(x, y, buttons, ctrlKey, shiftKey, altKey);
    }

    public override void WindowSizeChanged(int width, int height)
    {
        base.WindowSizeChanged(width, height);

        Camera.Width = width;
        Camera.Height = height;
    }

    public override void Render3DOverlays(NFMWorld.Graphics.ICommandBuffer cb)
    {
        base.Render3DOverlays(cb);

        if (GameSparker.AiNavSelection == -1 || CurrentStage is null)
            return;
        var backend = CurrentStage.Backend;

        if (!backend.NavigationCreated)
            return;
        if (GamemodeInstance is not BaseClientGamemode gm)
            return;

        _aiNavVertices.Clear();
        var nav = backend.Navigation;

        for (var slot = 0; slot < gm.Players.Count; slot++)
        {
            if (GameSparker.AiNavSelection >= 0 && slot != GameSparker.AiNavSelection)
                continue;
            var player = gm.Players[slot];

            if (!player.Info.IsBot || player.Bot is null || player.Car is null)
                continue;
            if (!nav.Snapshots.TryGetValue(slot, out var snap))
                continue;
            if (_aiNavLastStatus.TryGetValue(slot, out var prev) && prev != snap.Status)
                Logging
                    .Info(
                        $"[ainav] slot {slot} {snap.Status} target={snap.Target} cost={snap.RouteCost} tspeed={snap.TargetSpeed:0} reason={snap.RejectionReason}"
                    );
            _aiNavLastStatus[slot] = snap.Status;
            DrawAiNavSnapshot(snap, player.Car);

            if (_aiNavVertices.Count >= 16384)
                break;
        }

        if (_aiNavVertices.Count == 0)
            return;
        Debug.DrawLines(
            cb,
            GameSparker.GraphicsDevice,
            CollectionsMarshal.AsSpan(_aiNavVertices),
            Matrix.Identity,
            Camera.ViewMatrix,
            Camera.ProjectionMatrix
        );
    }

    private void DrawAiNavSnapshot(NavigationSnapshotData snap, BackendCar car)
    {
        var routeColor = new Color(0, 220, 255);
        var grey = new Color(128, 128, 128);
        var green = new Color(0, 255, 0);
        var blue = new Color(0, 80, 255);
        var yellow = new Color(255, 255, 0);
        var red = new Color(255, 0, 0);
        var purple = new Color(200, 0, 255);
        var white = new Color(255, 255, 255);
        var carLen = Math.Max((float)car.MaxRadius * 2, 1200f);
        var near = snap.Route.Length > 0 ? V3(snap.Route[0]) : (Vector3)car.Position;

        foreach (var s in snap.Supports)
        {
            var p = V3(s);

            if (Vector3.Distance(p, (Vector3)car.Position) > carLen * 12)
                continue;
            AiNavCross(p, 150, grey);
        }

        if (snap.Supports.Length > 0)
            AiNavCross(V3(snap.Supports[0]), 200, green);
        foreach (var s in snap.Portals)
            AiNavCross(V3(s), 250, blue);

        for (var i = 0; i + 1 < snap.Route.Length; i++)
        {
            var a = V3(snap.Route[i]);
            var b = V3(snap.Route[i + 1]);
            AiNavSeg(a, b, routeColor);
            var dir = b - a;
            dir.Y = 0;

            if (dir.LengthSquared() > 1)
            {
                dir = Vector3.Normalize(dir);
                var side = new Vector3(dir.Z, 0, -dir.X) * (snap.SpeedFraction * 1500);
                AiNavSeg(a - side, a + side, routeColor);
            }

            if (_aiNavVertices.Count >= 16384)
                return;
        }

        AiNavPolyline(snap.RejectedArc, red);
        AiNavPolyline(snap.JumpArc, purple);
        if (snap.GateCross != default)
            AiNavCross(V3(snap.GateCross), 400, yellow);
        if (snap.InterceptCross != default)
            AiNavCross(V3(snap.InterceptCross), 400, yellow);

        if (snap.LandingRing != default)
        {
            var c = V3(snap.LandingRing);

            for (var k = 0; k < 8; k++)
            {
                var a1 = k * MathF.PI / 4;
                var a2 = (k + 1) * MathF.PI / 4;
                AiNavSeg(
                    c + new Vector3(MathF.Cos(a1) * 500, 0, MathF.Sin(a1) * 500),
                    c + new Vector3(MathF.Cos(a2) * 500, 0, MathF.Sin(a2) * 500),
                    white
                );
            }
        }
    }

    private static Vector3 V3((float X, float Y, float Z) p) => new(p.X, p.Y, p.Z);

    private void AiNavSeg(Vector3 a, Vector3 b, Color c)
    {
        if (_aiNavVertices.Count >= 16384)
            return;
        _aiNavVertices.Add(new(a, c));
        _aiNavVertices.Add(new(b, c));
    }

    private void AiNavCross(Vector3 p, float r, Color c)
    {
        AiNavSeg(p - new Vector3(r, 0, 0), p + new Vector3(r, 0, 0), c);
        AiNavSeg(p - new Vector3(0, 0, r), p + new Vector3(0, 0, r), c);
        AiNavSeg(p - new Vector3(0, r, 0), p + new Vector3(0, r, 0), c);
    }

    private void AiNavPolyline((float X, float Y, float Z)[] pts, Color c)
    {
        for (var i = 0; i + 1 < pts.Length; i++)
            AiNavSeg(V3(pts[i]), V3(pts[i + 1]), c);
    }

    public override void Render(NFMWorld.Graphics.ICommandBuffer cb, float alpha)
    {
        if (CurrentStage is null)
            return;
        base.Render(cb, alpha);
        SyncRadarHeadings(alpha);

        if (RaceState == RaceState.WaitingToStart)
        {
            G.SetFont(new Font(FontFamily.NotoSans, FontStyle.Plain, 26));
            G.SetColor(new Color(255, 255, 255));
            G.DrawStringOutlinedAligned(
                _navigationPreparation is { IsCompleted: false }
                    ? "Generating navigation..."
                    : GamemodeInstance is null ? "Preparing race..." : "Waiting for other players to load...",
                0,
                150,
                (int)G.Viewport.X,
                (int)G.Viewport.Y,
                new Color(0, 0, 0),
                1f,
                TextHorizontalAlignment.Center
            );
        }
        else if (RaceState == RaceState.FailedToStart)
        {
            // Nothing else says anything when the Game Master is unreachable, so the player
            // was left on a dead screen. The pause menu's Quit is the way out.
            var refused = (_host as NetworkRaceHost)?.VersionError is { Length: > 0 };
            G.SetFont(new Font(FontFamily.NotoSans, FontStyle.Plain, 26));
            G.SetColor(new Color(255, 180, 180));
            G.DrawStringOutlinedAligned(
                refused
                    ? "This build does not match the Game Master. Update the game."
                    : "Lost connection to the Game Master.",
                0,
                130,
                (int)G.Viewport.X,
                (int)G.Viewport.Y,
                new Color(0, 0, 0),
                1f,
                TextHorizontalAlignment.Center
            );
            G.SetFont(new Font(FontFamily.NotoSans, FontStyle.Plain, 16));
            G.SetColor(new Color(230, 230, 230));
            G.DrawStringOutlinedAligned(
                "Press Escape to quit the race.",
                0,
                170,
                (int)G.Viewport.X,
                (int)G.Viewport.Y,
                new Color(0, 0, 0),
                1f,
                TextHorizontalAlignment.Center
            );
        }

        GamemodeInstance?.Render();

        (G3D as ImmediateBatch3D)?.Flush(cb, Camera);
    }

    /// <summary>
    /// The HUD is pushed at the end of the tick, while the cars render interpolated towards the
    /// next one. Sampling the same interpolated rotation here keeps a radar blip's nose on the
    /// car it belongs to during a fast spin, instead of up to a tick ahead of the drawn body.
    /// </summary>
    private void SyncRadarHeadings(float alpha)
    {
        if (GamemodeInstance is not BaseClientGamemode gm || CurrentStage is null)
            return;

        var hud = UiState.Race;
        var players = OrderedPlayers(gm);

        if (players.Length != hud.Markers.Count)
            return;

        for (var i = 0; i < players.Length; i++)
        {
            if (players[i].Car is { } car)
                hud.Markers[i] = hud.Markers[i] with { Heading = RenderedHeading(car, alpha) };
        }

        if ((WatchingPlayers ? SpectateCar() : ClientCar) is { } viewed)
            hud.ClientHeading = RenderedHeading(viewed, alpha);
    }

    private float RenderedHeading(BackendCar car, float alpha)
    {
        var visual = CurrentStage!.GetCarVisual(car);
        var euler = Interpolation.InterpolateEuler(
            (Euler)visual.Rotation,
            (Euler)visual.PreviousState.Rotation,
            alpha
        );

        return RadarMap.Heading(euler.Yaw.Radians, euler.Pitch.Radians);
    }

    private void ApplyPlayerState(int carIndex, PlayerState state)
    {
        if (GamemodeInstance is not BaseClientGamemode gm)
            return;

        // A car this client simulates is authoritative here; relaying it back would fight
        // the local physics with its own history.

        if (IsLocallySimulated(gm.Players[carIndex]))
            return;

        if (state.Ticks <= _lastTick[carIndex])
            return;

        _lastTick[carIndex] = state.Ticks;

        if (gm.Players[carIndex].Car is { } car)
            PlayerState.ApplyTo(state, car, CurrentStage.Backend.Checkpoints.Count);
    }

    private void ApplyPredictedPlayerState(int carIndex, PlayerState state, SnapshotReceiveMetadata metadata)
    {
        if (GamemodeInstance is not BaseClientGamemode gm || carIndex < 0 || carIndex >= gm.Players.Count)
            return;
        var player = gm.Players[carIndex];

        if ((!_spectating && (IsLocallySimulated(player) || player.Info.IsBot && player.Info.OwnerId == Guid.Empty))
            || player.Car is not { HasLeftRace: false } car)
            return;

        if (!_remotePredictions.TryGetValue(carIndex, out var remote) || remote.Car != car)
        {
            _remotePredictions[carIndex] = remote = new RemotePrediction(car);
            if (_spectating)
                remote.Predictor.InterpolationDelay = TimeSpan.FromMilliseconds(100);
        }

        if (remote.HasTick && metadata.StreamGeneration < remote.Generation)
            return;
        var newStream = !remote.HasTick || metadata.StreamGeneration != remote.Generation;

        if (newStream)
        {
            remote.Predictor.Reset();
            remote.Generation = metadata.StreamGeneration;
            remote.SenderGeneration = metadata.SenderStreamGeneration;
            remote.HasTick = false;
            remote.Snap = true;
        }
        else if (!TickSequence.IsAfter(metadata.SenderTick, remote.LastTick))
            return;

        var reset = !newStream && remote.ResetSequence != metadata.SenderResetSequence;
        remote.ResetSequence = metadata.SenderResetSequence;

        remote.SimulationTime = newStream || reset
            ? TimeSpan.Zero
            : remote.SimulationTime + RemotePoseSnapshot.SimulationInterval(metadata.SenderTick, remote.LastTick);
        remote.LastTick = metadata.SenderTick;
        remote.HasTick = true;

        var snapshot = RemotePoseSnapshot.FromCarFrame(
            state.CarFrame,
            remote.SimulationTime,
            TimeSpan.FromMilliseconds(MonotonicClock.NowMilliseconds()),
            metadata.EstimatedAge ?? TimeSpan.Zero
        );

        if (newStream || reset || car.CarPhysics.Wasted && !state.CarFrame.TheBitFlags.Wasted)
        {
            remote.Predictor.SnapTo(snapshot);
            remote.Snap = true;
        }
        else if (remote.Predictor.Push(snapshot) == RemotePosePushResult.Snapped)
            remote.Snap = true;

        if (remote.Snap)
            car.RemoteCollisionPose = null;

        PlayerState.ApplyTo(state, car, CurrentStage.Backend.Checkpoints.Count);
    }

    /// <summary>True for the client's own car and any bot it fielded.</summary>
    private bool IsLocallySimulated(ClientSidePlayer player)
        => player.Info.IsClientPlayer
           || player.Info.IsBot && player.Info.OwnerId == _localPlayerId;

    public override void GameTick()
    {
        if (CurrentStage is null || GamemodeInstance is null)
            return;
        _settingsCamera.RestoreNormal(Camera);

        if (IsPaused && _host is LocalRaceHost)
        {
            InvalidateOrdering();

            if ((WatchingPlayers ? SpectateCar() : ClientCar) is { } pausedCar
                && _cameraDirector.CurrentViewMode is RaceCameraDirector.ViewMode.Follow
                    or RaceCameraDirector.ViewMode.FollowStatic)
            {
                _cameraDirector.Update(Camera, pausedCar, stage: CurrentStage.Backend);
            }

            if (ClientCar is { } previewCar)
                _settingsCamera.Update(Camera, previewCar, SettingsView.CameraPreviewActive);

            return;
        }

        _host.Update();

        if (_host is NetworkRaceHost { FatalError: { Length: > 0 } fatal })
        {
            QuitRace();
            GameSparker.MessageWindow.ShowMessage("Connection stopped", fatal);

            return;
        }

        ResetWithdrawnFinish();

        if (_finish.ShowSummary.Value)
            return;

        // The Game Master is gone and reconnection gave up. WaitingToStart used to sit on the
        // "waiting for other players" screen forever in this case.

        if (!_host.IsConnected
            && _host is NetworkRaceHost { ReconnectFailed: true }
            && RaceState is RaceState.WaitingToStart or RaceState.InProgress)
        {
            RaceState = RaceState.FailedToStart;

            return;
        }

        // Still waiting on other players, and the deadline has passed. The GM abandons the race
        // from its side, but a client that never reached the GM hears nothing, so this is what
        // stops "waiting for other players to load" from being permanent.

        if (RaceState == RaceState.WaitingToStart
            && _waitingSince is { } waitingSince
            && System.Environment.TickCount64 - waitingSince >= LoadTimeoutMs)
        {
            RaceState = RaceState.FailedToStart;

            return;
        }

        _settingsCamera.Reset();
        // Positions and placement just changed; the camera below reads them first.
        InvalidateOrdering();

        if (RaceState is RaceState.InProgress or RaceState.Finished)
        {
            GamemodeInstance?.GameTick();
            TickRaceClock();
            if (_host is LocalRaceHost && GamemodeInstance is BaseClientGamemode local && ClientCar is { } own)
                _kills.Tick(local.Players, own);
        }

        if (_host is NetworkRaceHost { LagPredictionEnabled: true })
        {
            UpdateRemotePresentation();
            base.GameTick();
        }

        if (ClientCar is { Wasted: false })
            _deathSpectating = false;
        UpdateWatchedFeedback();
        _carCamOpponent = null;

        var watchingPlayers = WatchingPlayers;

        if ((watchingPlayers ? SpectateCar() : ClientCar) is { } car)
        {
            var carCamHeld = !IsPaused && _input.CarCamHeld;
            if (carCamHeld && (watchingPlayers || car.Control.Arrace))
                _carCamOpponent = TargetCarFor(car);
            _cameraDirector.Navigation = _input.Navigation;
            _cameraDirector.Update(
                Camera,
                car,
                carCamHeld,
                carCamHeld ? ArrowTarget(car, _carCamOpponent) : null,
                lookback: watchingPlayers ? _input.CameraLookback : null,
                presentationTarget: watchingPlayers && HasRemotePrediction(car)
                    ? CurrentStage.GetCarVisual(car) : null,
                stage: CurrentStage.Backend
            );
        }

        if (RaceState == RaceState.InProgress)
        {
            // The cars this client simulates: its own, and any bot it fielded. Each reports
            // under its own player id, because the sender alone does not say which car it is.
            var tick = _ticks++;
            if (ClientCar is { } myCar)
                SendCarState(tick, myCar);

            if (_host is LocalRaceHost local && GamemodeInstance is BaseClientGamemode localGamemode)
                foreach (var player in localGamemode.Players)
                    if (player.Info.IsBot && !player.IsFake && player.Car is { } localCar)
                        local.SendPlayerStateForSlot(player.Index, PlayerState.CreateFrom(tick, localCar));

            // Online bots use player ids; local bots use the roster slots above.
            // A spectator owns nothing; with no client id, an ownerless bot would look like one
            // it fielded, and relaying it would fight the client that really drives it.

            if (!_spectating && GamemodeInstance is BaseClientGamemode gm && _host is NetworkRaceHost)
            {
                foreach (var player in gm.Players)
                {
                    if (!player.Info.IsBot || player.Car is not { } botCar)
                        continue;

                    // An empty owner is a bot this build drives itself (singleplayer roster
                    // reused online); treat it as ours rather than leaving it undriven.

                    if (player.Info.OwnerId != Guid.Empty && player.Info.OwnerId != _localPlayerId)
                        continue;
                    SendCarState(tick, botCar, player.Info.Id);
                }
            }
        }

        if (_voiceService is not null && _host is NetworkRaceHost voiceHost)
        {
            while (_voiceService.Processor.TryDequeue(out var voiceFrame))
            {
                voiceHost.SendVoiceFrame(voiceFrame.Sequence, voiceFrame.Opus);
                _voiceService.NoteSent();
            }

            _voiceService.Processor.PushToTalkHeld = !IsPaused
                                                     && !_chat.Open.Value
                                                     && !FocusManager.IsEditingText
                                                     && _input.PushToTalkHeld;
            _voiceService.Pump();
        }

        if (_host is not NetworkRaceHost { LagPredictionEnabled: true })
            base.GameTick();
        RecordReplayTick();
    }

    private void SendCarState(uint tick, BackendCar car, Guid? playerId = null)
    {
        if (_host is NetworkRaceHost { LagPredictionEnabled: true } network)
        {
            var id = playerId ?? Guid.Empty;
            if (_sentPlacements.TryGetValue(id, out var previous)
                && (previous.Car != car || previous.Revision != car.PlacementRevision))
                network.NotifyStateReset(playerId);
            _sentPlacements[id] = (car, car.PlacementRevision, tick, network.ServerNowMs, network.SenderGeneration);
        }

        _host.SendPlayerState(PlayerState.CreateFrom(tick, car), playerId);
    }

    private void ReceiveVoiceFrame(NFMWorldLibrary.Multiplayer.Packets.S2C.S2C_VoiceFrame frame)
        => _voiceService?.OnVoiceFrame(frame);

    private void ReceiveVoiceServerMute(bool muted)
    {
        _voiceService?.SetServerMuted(muted);
        if (muted)
            Logging.Warning("[Voice] A moderator has muted your microphone for this race.");
    }

    private Vector3? VoiceSpeakerPosition(Guid playerId)
    {
        if (GamemodeInstance is not BaseClientGamemode gm)
            return null;

        foreach (var player in gm.Players)
        {
            if (player.Info.Id == playerId && player.Car is { } car)
                return new Vector3((float)car.Position.X, (float)car.Position.Y, (float)car.Position.Z);
        }

        return null;
    }

    private int VoiceAccountId(Guid playerId)
    {
        if (GamemodeInstance is BaseClientGamemode gm)
        {
            foreach (var player in gm.Players)
            {
                if (player.Info.Id == playerId)
                    return player.Info.AccountId;
            }
        }

        return 0;
    }

    private bool HasRemotePrediction(BackendCar car)
    {
        foreach (var remote in _remotePredictions.Values)
            if (remote.Car == car)
                return true;

        return false;
    }

    private void UpdateRemotePresentation()
    {
        if (CurrentStage is null || _remotePredictions.Count == 0)
            return;

        var now = TimeSpan.FromMilliseconds(MonotonicClock.NowMilliseconds());

        foreach (var remote in _remotePredictions.Values)
        {
            if (remote.Car.HasLeftRace)
            {
                remote.Car.RemoteCollisionPose = null;
                CurrentStage.GetCarVisual(remote.Car).PresentationOverride = null;

                continue;
            }

            if (!remote.Predictor.TrySampleTick(remote.Car, now, out var pose, out var kind))
                continue;

            var visual = CurrentStage.GetCarVisual(remote.Car);
            var position = new FixedMathSharp.Vector3d(pose.X, pose.Y, pose.Z);
            var rotation = new f64Euler(
                f64AngleSingle.FromDegrees(pose.Xz),
                f64AngleSingle.FromDegrees(pose.Pzy),
                f64AngleSingle.FromDegrees(pose.Pxy)
            );
            visual.PresentationOverride = new Transform.TransformState(position, rotation);
            visual.SnapPresentation = remote.Snap || kind == RemotePoseSampleKind.Snapped;
            remote.Snap = false;
        }
    }

    void IClientCallbacks.ResetCheckpointGlow()
    {
        if (!WatchingPlayers)
            CurrentStage.Renderer.ResetCheckpointGlow();
    }

    RankedRunTicket? IClientCallbacks.RequestRankedRun(StageLoader stage, NFMWorldLibrary.Rad.Rad3d car) => RankedRuns
        .Request(stage, car);

    void IClientCallbacks.TimeTrialCompleted(TimeTrialCompletion completion) =>
        TimeTrialUploader.Enqueue(completion);

    void IClientCallbacks.TimeTrialCompleted(NFMWorldLibrary.Files.SavedTimeTrial recording, bool saveBest) =>
        TimeTrialUploader.Enqueue(recording, saveBest);

    void IClientCallbacks.UpdateCheckpointGlow(ushort currentCheckpoint, bool isFinish)
    {
        if (!WatchingPlayers)
            CurrentStage.Renderer.UpdateCheckpointGlow(currentCheckpoint, isFinish);
    }

    void IClientCallbacks.PlayFinishCheckpointSound(ushort checkpoint)
    {
        if (CurrentStage is { } stage && checkpoint < stage.Backend.Checkpoints.Count)
            stage.Renderer.PlayStageSound(SfxLibrary.finished, stage.Backend.Checkpoints[checkpoint]);
    }

    IClientCarCallbacks IClientCallbacks.GetClientCarCallbacks(BackendCar car)
    {
        return GetCarVisual(car);
    }

    void IGamemodeContext.SendServerEvent(ReadOnlySpan<byte> payload)
    {
        _host.SendServerEvent(payload.ToArray());
    }

    void IGamemodeContext.UpdatePlayers(IReadOnlyList<ClientSidePlayer> players)
    {
        // Server-driven player roster updates; wired up when the server can
        // change rosters mid-race.
    }
}
