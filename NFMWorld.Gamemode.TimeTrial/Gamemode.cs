using System.Diagnostics;
using JetBrains.Annotations;
using TightPack;
using NFMWorld.DriverInterface;
using NFMWorldLibrary;
using NFMWorldLibrary.Backend;
using NFMWorldLibrary.Backend.Gamemodes;
using NFMWorldLibrary.Files;
using NFMWorldLibrary.Gamemodes;
using NFMWorldLibrary.Gamemodes.DotNet;
using NFMWorldLibrary.Helpers;
using NFMWorldLibrary.Hud;
using NFMWorldLibrary.Util;
using f64Vector3 = FixedMathSharp.Vector3d;

[assembly: Gamemode(
    Name = "Time Trial",
    Description = "Race a time trial against ghosts."
)]

namespace NFMWorld.Gamemode.TimeTrial;

internal enum TimeTrialState
{
    NotStarted,
    Unavailable,
    Countdown,
    InProgress,
    Finished
}

/// <summary>
/// Client-side time trial. Drives the player car, replays the saved best run as a
/// translucent ghost, and records the run so it can be saved if it sets a new best.
/// </summary>
[UsedImplicitly]
public class TimeTrialGamemode : PluginGamemode
{
    private readonly Stopwatch _timer = new();
    private readonly bool _simulation;
    private readonly bool _multiplayer;

    private readonly List<GhostRunner> _ghosts = [];
    private readonly SavedTimeTrial[]? _configuredGhosts;
    private readonly string[]? _configuredGhostNames;

    private sealed class GhostRunner(string name, SavedTimeTrial replay)
    {
        public string Name { get; } = name;
        public SavedTimeTrial Replay { get; } = replay;
        public List<int> SplitTimes { get; } = [];
        public int Index { get; set; }
        public int? FinishTick { get; set; }
    }

    private TimeTrialState _state;
    private int _countdown;
    private int _inner;
    private int _tick;
    private int? _playerFinishTick;
    private bool _written;

    private SavedTimeTrial? _best;
    private SavedTimeTrial? _current;
    private readonly bool _localBestGhost;

    // Late enough that a restart held down or pressed twice asks the Archive only once.
    private const int RankedRequestDelay = 15;
    private const int MaxRankedWait = (int)(2 * Physics.TargetTps);
    private RankedRunTicket? _ticket;
    private int _countdownTicks;
    private int _rankedWait;
    private bool _showPausedNote;

    public TimeTrialGamemode(
        ClientGamemodeParameters clientGamemodeParameters,
        IGamemodeContext gamemodeContext,
        string gamemodeId,
        Dictionary<string, object>? config = null
    )
        : base(clientGamemodeParameters, gamemodeContext, gamemodeId, config)
    {
        _simulation = Config is not null && Config.TryGetValue("simulation", out var value) && value is true;
        _multiplayer = IsMultiplayer;

        // A caller that selected ghosts passes the exact set to race. The key being present
        // (even empty) means "only these"; otherwise the local best run is replayed as before.

        if (Config is not null && Config.TryGetValue("ghosts", out var ghosts))
        {
            _configuredGhosts = ghosts switch
            {
                SavedTimeTrial[] array => array,
                IReadOnlyList<SavedTimeTrial> list => [.. list],
                _ => []
            };
            _configuredGhostNames = Config.TryGetValue("ghostNames", out var names) && names is string[] strings
                ? strings
                : null;
        }

        // The local best is re-read every run rather than passed as one more replay, so a restart
        // after a finish shows the improved run instead of the snapshot taken when the race began.
        _localBestGhost = Config is not null && Config.TryGetValue("localBest", out var localBest)
                          && localBest is true;
    }

    /// <summary>A time trial still ends in a scored finish, so the standard completion UI applies.</summary>
    public override bool UsesStandardRaceCompletion => true;

    public override void Begin()
    {
        if (!ValidateStage())
            return;
        base.Begin();
        SetupRun();
    }

    public override void Reset()
    {
        if (_multiplayer || !ValidateStage())
            return;
        base.Reset();
        SetupRun();
    }

    private void SetupRun()
    {
        _tick = 0;
        _playerFinishTick = null;
        _written = false;
        _ticket = null;
        _countdownTicks = 0;
        _rankedWait = 0;
        _showPausedNote = false;
        _timer.Reset();

        if (_simulation)
        {
            _state = TimeTrialState.InProgress;
        }
        else
        {
            _state = TimeTrialState.Countdown;
            _countdown = 3;
            _inner = GamemodeUtils.CountdownInterval;
        }

        RemoveFakePlayers();

        for (var i = 0; i < Players.Count; i++)
        {
            var player = Players[i];
            var start = CurrentStage.GetStartTransform(i, Players.Count);
            var car = new BackendCar(player.Info, i, start.Position.X, start.Position.Z);
            car.PlaceAt(start);
            player.Car = car;
            if (player != ClientPlayer)
                ClientCallbacks.GetClientCarCallbacks(car).AlphaOverride = 0.5f;
        }

        SetupPlayer();
        SetupGhosts();
        UpdatePosition();
    }

    public override void GameTick()
    {
        if (_state == TimeTrialState.Unavailable)
            return;
        base.GameTick();

        switch (_state)
        {
            case TimeTrialState.Countdown:
                TickCountdown();
                break;
            case TimeTrialState.InProgress:
                TickInProgress();
                break;
            case TimeTrialState.Finished:
                TickFinished();
                break;
            default:
                throw new ArgumentOutOfRangeException();
        }
    }

    public override void KeyPressed(Key key, in Keys keys)
    {
        base.KeyPressed(key, keys);
        if (key == Key.R)
            Reset();
    }

    private bool ValidateStage()
    {
        if (CurrentStage.Checkpoints.Count > 0)
            return true;
        _state = TimeTrialState.Unavailable;
        _timer.Reset();
        HudState.CompletedLapSplits.Clear();
        HudState.CountdownTimer = 0;
        HudState.LapTime = 0;
        HudState.Position = 0;
        HudState.TotalRacers = 0;
        HudState.StateText = "Time trial unavailable: this stage has no checkpoints.";
        HudState.StateTextEndsAt = null;
        return false;
    }

    private void TickCountdown()
    {
        if (++_countdownTicks == RankedRequestDelay && !_multiplayer && _current is { StageData: { } stage, CarData: { } carData })
            _ticket = ClientCallbacks.RequestRankedRun(stage, carData);

        // The seed changes the car, so the run cannot start and pick it up later.
        if (_countdown == 0 && _ticket is { IsCompleted: false } && _rankedWait++ < MaxRankedWait)
            return;

        if (_countdown == 0 && !_multiplayer)
        {
            StartRun();

            return;
        }

        _inner--;
        HudState.CountdownTimer = _countdown;

        if (_inner > 0)
            return;

        _inner = GamemodeUtils.CountdownInterval;
        _countdown = Math.Max(_multiplayer ? 1 : 0, _countdown - 1);

        if (_countdown > 0)
            return;

        HudState.CountdownTimer = 0;
        if (_ticket is not { IsCompleted: false })
            StartRun();
    }

    private void StartRun()
    {
        _state = TimeTrialState.InProgress;

        if (_ticket is not { } ticket || _current is null)
            return;

        if (ticket is { IsCompleted: true, RunId: { } runId })
        {
            _current.RunId = runId;
            _current.RunSeed = ticket.Seed;
            ClientPlayer?.Car?.CarPhysics.VaryStats(ticket.Seed);

            return;
        }

        var reason = ticket.IsCompleted ? ticket.Error ?? "the Archive refused it" : "the Archive did not answer in time";
        ShowNote($"This run will not be ranked: {reason.TrimEnd('.')}.");
    }

    /// <summary>A pause stops the clock, so the run no longer matches real time. Its seed stays: the car still drives on it.</summary>
    public override void LocalPaused()
    {
        if (_state != TimeTrialState.InProgress || _current?.RunId is null)
            return;

        _current.RunId = null;
        _showPausedNote = true;
    }

    private void ShowNote(string text)
    {
        HudState.StateText = text;
        HudState.StateTextEndsAt = DateTime.UtcNow.AddSeconds(5);
    }

    public override void Forfeit()
    {
        if (ClientPlayer is not null)
            SendServerEvent<ClientToServerEvent>(new ForfeitEvent());
    }

    public override void OnServerEvent(ReadOnlySpan<byte> payload) => ApplyServerState(payload);

    public override void OnServerState(ReadOnlySpan<byte> payload) => ApplyServerState(payload);

    private void ApplyServerState(ReadOnlySpan<byte> payload)
    {
        if (!_multiplayer
            || _simulation
            || _state == TimeTrialState.Unavailable
            || TightPackSerializer.Deserialize<RaceStateEvent>(payload) is not { } state)
            return;

        _countdown = state.Countdown;
        _inner = GamemodeUtils.CountdownInterval;
        HudState.CountdownTimer = state.Countdown;

        if (state.InProgress && _state != TimeTrialState.Finished)
        {
            _state = TimeTrialState.InProgress;
            _timer.Start();
        }
        else if (!state.InProgress)
        {
            _state = TimeTrialState.Countdown;
        }
    }

    public override void OnServerRaceFinished(RaceResults results)
    {
        if (_state == TimeTrialState.Unavailable)
            return;
        _state = TimeTrialState.Finished;
        _timer.Stop();
        HudState.Finished = true;

        foreach (var player in Players)
        {
            if (player.Car is { } car)
                car.CarPhysics.Halted = true;
        }

        if (ClientPlayer?.Car is { } own && own.CurrentLap >= CurrentStage.Nlaps)
            RenderFinishedText();
        else
            HudState.StateText = "Finished!";
    }

    private void TickRemoteCars()
    {
        foreach (var player in Players)
        {
            if (player == ClientPlayer || player.IsFake || player.Car is not { } car)
                continue;
            if (SuppressRemoteSimulation && !IsLocallySimulated(player))
                continue;

            FixHoopHelper.HandleFixHoops(CurrentStage, car);
            // Ghosts still drive against the stage, but never collide with another car.
            car.Drive(CurrentStage);
        }
    }

    private void TickInProgress()
    {
        // The pause menu covers the HUD, so the note waits until the player drives again.
        if (_showPausedNote)
        {
            _showPausedNote = false;
            ShowNote("Paused: this run will not be ranked.");
        }

        TickRemoteCars();

        if (ClientPlayer?.Car is { } car)
        {
            // The finish tick is recorded too, so count it in the displayed time.
            var tickTime = TicksToMilliseconds(_tick + 1);
            FixHoopHelper.HandleFixHoops(CurrentStage, car);

            if (CheckPointHelper.HandleCheckPoint(CurrentStage, car))
            {
                var elapsed = _multiplayer ? (int)_timer.Elapsed.TotalMilliseconds : tickTime;
                _current?.RecordSplit(elapsed);
                if (car.CurrentCheckpoint == 0 && car.CurrentLap <= CurrentStage.Nlaps)
                    HudState.CompletedLapSplits.Add(elapsed);
            }

            car.Drive(CurrentStage);

            UpdateHudAndSounds(car);
            HudState.Lap = Math.Min(car.CurrentLap + 1, CurrentStage.Nlaps);
            HudState.LapTime = !_multiplayer ? tickTime
                : car.CurrentLap >= CurrentStage.Nlaps && HudState.CompletedLapSplits.Count > 0
                    ? HudState.CompletedLapSplits[^1] : (int)_timer.Elapsed.TotalMilliseconds;

            _current?.RecordTick(car);
            ApplyGhosts();

            if (car.CurrentLap >= CurrentStage.Nlaps)
            {
                _state = TimeTrialState.Finished;
                _playerFinishTick = _tick;
                car.CarPhysics.Halted = true;
                SendServerEvent<ClientToServerEvent>(new FinishedEvent());
                _timer.Stop();
            }
        }

        UpdatePosition();
        _tick++;
    }

    private void TickFinished()
    {
        TickRemoteCars();
        UpdatePosition();

        if (ClientPlayer?.Car is not { } car)
            return;
        car.Drive(CurrentStage);

        if (_written || car.CurrentLap < CurrentStage.Nlaps)
            return;

        _written = true;
        NotifyCompleted();
        RenderFinishedText();
    }

    /// <summary>
    /// Opens the local player's best-run and current-run recordings.
    /// </summary>
    private void SetupPlayer()
    {
        var previousBest = _best;
        _best = null;
        _current = null;
        HudState.Finished = false;
        HudState.ClientWon = false;
        HudState.ClientLost = false;

        HudState.Lap = 1;
        HudState.TotalLaps = CurrentStage.Nlaps;
        HudState.LapTime = 0;
        HudState.CompletedLapSplits.Clear();
        HudState.Speed = 0;
        HudState.CountdownTimer = _simulation ? 0 : _countdown;
        HudState.Position = 1;
        HudState.TotalRacers = 1;
        HudState.StateText = "";
        HudState.StateTextEndsAt = null;
        HudState.Ghosts.Clear();
        _ghosts.Clear();
        ClientCallbacks.ResetCheckpointGlow();

        if (_simulation || ClientPlayer?.Car is not { } car)
            return;

        var best = previousBest is not null
                   && previousBest.CarName == car.Player.CarName
                   && previousBest.StageName == CurrentStage.Path
                   && IsCurrentPhysics(previousBest)
            ? previousBest
            : SavedTimeTrial.Load(car.Player.CarName, CurrentStage.Path);
        _best = best is not null && IsCurrentPhysics(best) ? best : null;
        _current = new SavedTimeTrial(car.Player.CarName, CurrentStage.Path, CurrentStage.StageLoader, CarSkins.Recorded(car))
        {
            Cosmetics = car.Cosmetics
        };
    }

    /// <summary>
    /// Adds a translucent car from each selected recording. A caller that passed
    /// a ghost list gets exactly that list, plus the live local best when it asked for it
    /// (<c>localBest</c>); otherwise the local best run is the only ghost.
    /// </summary>
    private void SetupGhosts()
    {
        if (_multiplayer || _simulation || ClientPlayer?.Car is not { } source)
            return;

        var runs = new List<(string Name, SavedTimeTrial Replay)>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        // The player's own upload shows up on the leaderboard as a row beside the local best. It is
        // the same run, so racing it twice would draw an identical car in the same place.
        void Add(string name, SavedTimeTrial replay)
        {
            if (replay.TickCount > 0 && seen.Add(replay.Digest()))
                runs.Add((name, replay));
        }

        if (_localBestGhost && _best is not null)
            Add("Your best", _best);

        if (_configuredGhosts is { } configured)
        {
            for (var i = 0; i < configured.Length; i++)
            {
                var name = _configuredGhostNames is { } names && i < names.Length && names[i].Length > 0
                    ? names[i]
                    : $"Ghost {i + 1}";

                Add(name, configured[i]);
            }
        }
        else if (!_localBestGhost && _best is not null)
        {
            Add("Best", _best);
        }

        foreach (var (name, replay) in runs)
        {
            var rad = replay.CarData ?? BackendGameSparker.GetCar(replay.CarName).Rad;
            if (rad is not { Wheels.Length: >= 4 })
                continue;

            rad = CarSkins.Dress(rad, replay.Cosmetics);

            var ghostIndex = Players.Count;
            var position = source.Position;
            var ghostCar = new BackendCar(rad, ghostIndex, position.X, position.Z, false)
            {
                DamagesStageObjects = false
            };
            ghostCar.Position = new f64Vector3(position.X, position.Y + source.GroundAt - ghostCar.GroundAt, position.Z);
            ghostCar.Rotation = source.Rotation;
            if (replay.Cosmetics is { } cosmetics)
                ghostCar.Cosmetics = cosmetics;
            // A ghost is driven again from its inputs, so it needs the car those inputs were given to.
            if (replay.RunSeed is { } seed)
                ghostCar.CarPhysics.VaryStats(seed);
            var info = new ClientSidePlayerInfo(name, replay.CarName, ghostCar.Player.Color, false, false);
            Players.Add(new ClientSidePlayer(info, ghostIndex, isFake: true) { Car = ghostCar });
            _ghosts.Add(new GhostRunner(name, replay) { Index = ghostIndex });

            ClientCallbacks.GetClientCarCallbacks(ghostCar).AlphaOverride = 0.5f;
        }
    }

    private void ApplyGhosts()
    {
        if (_simulation)
            return;

        foreach (var ghost in _ghosts)
        {
            if (ghost.FinishTick is not null
                || ghost.Index >= Players.Count
                || Players[ghost.Index].Car is not { } ghostCar)
                continue;

            if (ghost.Replay.GetTick(_tick) is { } controls)
                ghostCar.Control.Decode(controls);

            FixHoopHelper.HandleFixHoops(CurrentStage, ghostCar);
            if (CheckPointHelper.HandleCheckPoint(CurrentStage, ghostCar))
                ghost.SplitTimes.Add(TicksToMilliseconds(_tick + 1));
            ghostCar.Drive(CurrentStage);

            if (ghostCar.CurrentLap >= CurrentStage.Nlaps)
            {
                ghost.FinishTick = _tick;
                ghostCar.CarPhysics.Halted = true;
            }
        }
    }

    private void UpdatePosition()
    {
        if (_multiplayer)
        {
            if (Players.Count > 1)
                CheckPointHelper.CalculatePositions(CurrentStage, Players);
            HudState.TotalRacers = Players.Count;
            HudState.Position = ClientPlayer?.Car is { } own ? own.Placement + 1 : 0;
            HudState.Ghosts.Clear();
            return;
        }

        HudState.Position = 0;
        HudState.TotalRacers = 1;
        HudState.Ghosts.Clear();

        if (ClientPlayer?.Car is not { } car)
            return;

        var racers = new List<(BackendCar Car, int? Finish)>
        {
            (car, _playerFinishTick)
        };

        foreach (var ghost in _ghosts)
        {
            if (ghost.Index < Players.Count && Players[ghost.Index].Car is { } ghostCar)
                racers.Add((ghostCar, ghost.FinishTick));
        }

        foreach (var racer in racers)
        {
            var ahead = 0;

            foreach (var other in racers)
            {
                if (!ReferenceEquals(other.Car, racer.Car) && AheadOf(other.Car, other.Finish, racer.Car, racer.Finish))
                    ahead++;
            }

            racer.Car.Placement = ahead;
        }

        HudState.TotalRacers = racers.Count;
        HudState.Position = car.Placement + 1;

        // A delta is only meaningful at a split both runs have reached; before the first
        // checkpoint the rows still show the ghost and its recorded time.
        var playerSplits = _current?.SplitCount ?? 0;
        var playerSplit = playerSplits > 0 ? _current!.GetSplit(playerSplits - 1) : 0;

        foreach (var ghost in _ghosts)
        {
            if (ghost.Index >= Players.Count || Players[ghost.Index].Car is not { } ghostCar)
                continue;

            int? delta = null;

            if (_playerFinishTick is { } playerFinish && ghost.FinishTick is { } ghostFinish)
                delta = TicksToMilliseconds(playerFinish - ghostFinish);
            else if (playerSplits > 0 && ghost.SplitTimes.Count >= playerSplits)
                delta = (int)(playerSplit - ghost.SplitTimes[playerSplits - 1]);

            HudState.Ghosts.Add(
                new HudGhostStanding(
                    ghost.Name,
                    ghostCar.Placement + 1,
                    ghost.Replay.TickCount,
                    delta,
                    ghost.FinishTick is not null
                )
            );
        }
    }

    /// <summary>Race order for a time trial: finished first by time, then distance to the next gate.</summary>
    private bool AheadOf(BackendCar a, int? aFinish, BackendCar b, int? bFinish)
    {
        if (aFinish is { } aTicks && bFinish is { } bTicks)
            return aTicks < bTicks;
        if (aFinish is not null)
            return true;
        if (bFinish is not null)
            return false;
        if (a.CurrentLap != b.CurrentLap)
            return a.CurrentLap > b.CurrentLap;
        if (a.TotalCheckpoint != b.TotalCheckpoint)
            return a.TotalCheckpoint > b.TotalCheckpoint;
        if (a.CurrentCheckpoint >= CurrentStage.Checkpoints.Count
            || b.CurrentCheckpoint >= CurrentStage.Checkpoints.Count)
            return false;

        var next = CurrentStage.Checkpoints[a.CurrentCheckpoint].Position;
        var ax = (double)(a.Position.X - next.X);
        var az = (double)(a.Position.Z - next.Z);
        var bx = (double)(b.Position.X - next.X);
        var bz = (double)(b.Position.Z - next.Z);
        return ax * ax + az * az <= bx * bx + bz * bz;
    }

    /// <summary>
    /// Transfers the completed run to the host. This is every finish, not only a personal
    /// best: the archive wants a ranking, and the host decides what may be submitted.
    /// </summary>
    private void NotifyCompleted()
    {
        if (_simulation || _current is null)
            return;

        var completed = _current;
        _current = null;
        var saveBest = _best is null || !IsCurrentPhysics(_best) || completed.IsFasterThan(_best);
        if (saveBest)
            _best = completed;
        ClientCallbacks.TimeTrialCompleted(completed, saveBest);
    }

    /// <summary>
    /// An older recording's inputs no longer reproduce on this build, so it cannot play as the
    /// local best: a current run replaces it even when it is slower.
    /// </summary>
    private static bool IsCurrentPhysics(SavedTimeTrial recording)
        => SavedTimeTrial.IsRanked(recording.Version ?? 0);

    private static int TicksToMilliseconds(int ticks) => (int)(ticks * 1000.0 / Physics.TargetTps);

    private void RenderFinishedText()
    {
        var totalMs = _multiplayer ? (long)_timer.Elapsed.TotalMilliseconds : HudState.LapTime;

        var next = !_multiplayer ? "\nPress R to restart"
            : HudState.Finished ? "" : "\nWaiting for other players...";
        HudState.StateText =
            $"Finished! Time: {totalMs / 60000:D2}:{totalMs % 60000 / 1000:D2}.{totalMs % 1000:D3}{next}";
        HudState.StateTextEndsAt = null;
    }

    private void RemoveFakePlayers()
    {
        for (var i = Players.Count - 1; i >= 0; i--)
        {
            if (Players[i].IsFake)
                Players.RemoveAt(i);
        }
    }
}

/// <summary>Each participant finishes their own trial; the session waits for everyone.</summary>
[UsedImplicitly]
public class TimeTrialServerGamemode(
    ServerGamemodeParameters parameters,
    IServerGamemodeContext context,
    string gamemodeId,
    Dictionary<string, object>? config = null
)
    : PluginServerGamemode(parameters, context, gamemodeId, config)
{
    private readonly Dictionary<Guid, TimeSpan?> _finishes = [];
    private readonly HashSet<Guid> _left = [];
    private readonly Stopwatch _timer = new();
    private TimeTrialState _state;
    private int _countdown;
    private int _inner;

    public override void Begin()
    {
        base.Begin();
        _state = TimeTrialState.NotStarted;
        _finishes.Clear();
        _left.Clear();
        _timer.Reset();
        foreach (var player in Players)
            _finishes[player.Id] = null;
    }

    public override void StartRace()
    {
        base.StartRace();
        _state = TimeTrialState.Countdown;
        _countdown = 3;
        _inner = GamemodeUtils.ServerCountdownInterval;
        if (Config is not null && Config.TryGetValue("simulation", out var value) && value is true)
            StartDriving();
    }

    public override ReadOnlyMemory<byte>? CaptureState()
    {
        if (_state == TimeTrialState.NotStarted)
            return null;
        return TightPackSerializer.Serialize(
            new RaceStateEvent(_state != TimeTrialState.Countdown, _state == TimeTrialState.Countdown ? _countdown : 0)
        );
    }

    public override void GameTick()
    {
        base.GameTick();

        if (_state != TimeTrialState.Countdown || --_inner > 0)
            return;

        _inner = GamemodeUtils.ServerCountdownInterval;
        if (--_countdown <= 0)
            StartDriving();
    }

    private void StartDriving()
    {
        _state = TimeTrialState.InProgress;
        _timer.Start();
        BroadcastEvent(new RaceStateEvent(true, 0));
    }

    public override void OnClientEvent(Guid clientId, ReadOnlySpan<byte> payload)
    {
        base.OnClientEvent(clientId, payload);

        switch (TightPackSerializer.Deserialize<ClientToServerEvent>(payload))
        {
            case ForfeitEvent:
                OnClientDisconnected(clientId);
                break;
            case FinishedEvent when _state == TimeTrialState.InProgress && CurrentStage.Checkpoints.Count > 0:

                if (!_finishes.TryGetValue(clientId, out var finish) || finish is not null || _left.Contains(clientId))
                    return;
                _finishes[clientId] = _timer.Elapsed;
                CompleteIfDone();
                break;
        }
    }

    public override void OnClientDisconnected(Guid clientId)
    {
        if (!_finishes.ContainsKey(clientId) || _state == TimeTrialState.Finished)
            return;
        _left.Add(clientId);
        CompleteIfDone();
    }

    private void CompleteIfDone()
    {
        if (_finishes.Any(p => p.Value is null && !_left.Contains(p.Key)))
            return;

        _state = TimeTrialState.Finished;
        _timer.Stop();
        FinishRace(
            _timer.Elapsed,
            _finishes.OrderBy(p => p.Value is null).ThenBy(p => p.Value)
                .Select((p, index) => new RaceStanding
                    {
                        PlayerId = p.Key,
                        FinishPosition = index,
                        FinishTime = p.Value
                    }
                ).ToArray()
        );
    }
}

[TightPackable]
[TightPackUnion(0, typeof(FinishedEvent))]
[TightPackUnion(1, typeof(ForfeitEvent))]
public abstract partial record ClientToServerEvent;

[TightPackable]
public partial record FinishedEvent() : ClientToServerEvent;

[TightPackable]
public partial record ForfeitEvent() : ClientToServerEvent;

[TightPackable]
public partial record RaceStateEvent(bool InProgress, int Countdown);
