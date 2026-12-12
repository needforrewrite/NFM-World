using JetBrains.Annotations;
using TightPack;
using NFMWorldLibrary;
using NFMWorldLibrary.Backend;
using NFMWorldLibrary.Backend.Gamemodes;
using NFMWorldLibrary.Gamemodes;
using NFMWorldLibrary.Gamemodes.DotNet;
using NFMWorldLibrary.Helpers;
using NFMWorldLibrary.Multiplayer;
using f64Vector3 = FixedMathSharp.Vector3d;

[assembly: Gamemode(
    Name = "Deathmatch",
    Description = "A timed free-for-all. Most frags wins; wasted cars respawn."
)]

[assembly: GamemodeConfigProperty(
    Name = "minutes",
    Type = typeof(int),
    Label = "Time limit (minutes)",
    Description = "How long the match runs."
)]

[assembly: GamemodeConfigPropertyOption("minutes", Label = "5", Value = "5")]
[assembly: GamemodeConfigPropertyOption("minutes", Label = "1", Value = "1")]
[assembly: GamemodeConfigPropertyOption("minutes", Label = "2", Value = "2")]
[assembly: GamemodeConfigPropertyOption("minutes", Label = "3", Value = "3")]
[assembly: GamemodeConfigPropertyOption("minutes", Label = "4", Value = "4")]
[assembly: GamemodeConfigPropertyOption("minutes", Label = "6", Value = "6")]
[assembly: GamemodeConfigPropertyOption("minutes", Label = "7", Value = "7")]
[assembly: GamemodeConfigPropertyOption("minutes", Label = "8", Value = "8")]
[assembly: GamemodeConfigPropertyOption("minutes", Label = "9", Value = "9")]
[assembly: GamemodeConfigPropertyOption("minutes", Label = "10", Value = "10")]
[assembly: GamemodeConfigPropertyOption("minutes", Label = "12", Value = "12")]
[assembly: GamemodeConfigPropertyOption("minutes", Label = "15", Value = "15")]
[assembly: GamemodeConfigPropertyOption("minutes", Label = "20", Value = "20")]
[assembly: GamemodeConfigPropertyOption("minutes", Label = "30", Value = "30")]

[assembly: GamemodeConfigProperty(
    Name = "respawn",
    Type = typeof(int),
    Label = "Respawn delay (seconds)",
    Description = "How long a wasted car waits before respawning."
)]

[assembly: GamemodeConfigPropertyOption("respawn", Label = "5", Value = "5")]
[assembly: GamemodeConfigPropertyOption("respawn", Label = "1", Value = "1")]
[assembly: GamemodeConfigPropertyOption("respawn", Label = "2", Value = "2")]
[assembly: GamemodeConfigPropertyOption("respawn", Label = "3", Value = "3")]
[assembly: GamemodeConfigPropertyOption("respawn", Label = "4", Value = "4")]
[assembly: GamemodeConfigPropertyOption("respawn", Label = "6", Value = "6")]
[assembly: GamemodeConfigPropertyOption("respawn", Label = "7", Value = "7")]
[assembly: GamemodeConfigPropertyOption("respawn", Label = "8", Value = "8")]
[assembly: GamemodeConfigPropertyOption("respawn", Label = "9", Value = "9")]
[assembly: GamemodeConfigPropertyOption("respawn", Label = "10", Value = "10")]
[assembly: GamemodeConfigPropertyOption("respawn", Label = "15", Value = "15")]
[assembly: GamemodeConfigPropertyOption("respawn", Label = "20", Value = "20")]

namespace NFMWorld.Gamemode.Deathmatch;

internal static class DeathmatchRules
{
    public static int Minutes(IReadOnlyDictionary<string, object>? config) => Value(config, "minutes", 1, 30, 5);

    public static int RespawnSeconds(IReadOnlyDictionary<string, object>? config) =>
        Value(config, "respawn", 1, 20, 5);

    private static int Value(
        IReadOnlyDictionary<string, object>? config,
        string name,
        int minimum,
        int maximum,
        int fallback
    )
    {
        if (config is null || !config.TryGetValue(name, out var raw))
            return fallback;

        return int.TryParse(raw?.ToString(), out var value) && value >= minimum && value <= maximum
            ? value
            : fallback;
    }
}

internal enum DeathmatchState
{
    Countdown,
    InProgress,
    Finished
}

[UsedImplicitly]
public class DeathmatchGamemode : PluginGamemode
{
    private readonly PhysicsController _physics;
    private DeathmatchState _state;
    private int _countdown;
    private int _inner;
    private int _clientTick;
    private int _secondsRemaining;
    private int _respawnTicksRequired;
    private int[] _respawnTicks = [];
    private bool[] _wasWasted = [];
    private int[] _frags = [];
    private int[] _deaths = [];
    private bool _finishedHud;

    public DeathmatchGamemode(
        ClientGamemodeParameters parameters,
        IGamemodeContext context,
        string gamemodeId,
        Dictionary<string, object>? config = null
    ) : base(parameters, context, gamemodeId, config)
    {
        _physics = new PhysicsController(Players, CurrentStage);
        RegisterPhysicsController(_physics);
    }

    public override bool UsesStandardRaceCompletion => true;
    public override bool RespawnsWastedCars => true;
    public override bool CheckpointsEnabled => false;

    private int LocalFrags => ClientPlayer is { } player && (uint)player.Index < (uint)_frags.Length
        ? _frags[player.Index]
        : 0;

    private void SetupCars()
    {
        for (var i = 0; i < Players.Count; i++)
        {
            var player = Players[i];
            var start = CurrentStage.GetStartTransform(i, Players.Count);
            var car = new BackendCar(player.Info, i, start.Position.X, start.Position.Z)
            {
                CurrentCheckpoint = 0,
                CurrentLap = 0,
                Placement = i
            };
            car.PlaceAt(start);
            player.Car = car;

            if (!_physics.CarCollisionsEnabled && player != ClientPlayer)
                ClientCallbacks.GetClientCarCallbacks(car).AlphaOverride = 0.5f;

            var localId = ClientPlayer?.Info.Id;
            if (player.Info.IsBot
                && (player.Info.OwnerId == Guid.Empty || player.Info.OwnerId == localId))
                AttachBot("classic", player);
        }
    }

    public override void Begin()
    {
        base.Begin();
        _physics.CarCollisionsEnabled = true;
        _respawnTicksRequired = Math.Max(1, (int)Math.Ceiling(DeathmatchRules.RespawnSeconds(Config) * Physics.TargetTps));
        _respawnTicks = new int[Players.Count];
        _wasWasted = new bool[Players.Count];
        _frags = new int[Players.Count];
        _deaths = new int[Players.Count];
        SetupCars();
        _state = DeathmatchState.Countdown;
        _countdown = 3;
        _inner = GamemodeUtils.CountdownInterval;
        _clientTick = 0;
        _secondsRemaining = DeathmatchRules.Minutes(Config) * 60;
        _finishedHud = false;
        HudState.StateText = null;
        HudState.ResultTitle = null;
        HudState.StateTextEndsAt = null;
        HudState.Finished = false;
        HudState.ClientWon = false;
        HudState.ClientLost = false;
        HudState.Lap = 0;
        HudState.TotalLaps = 0;
        HudState.CountdownTimer = _countdown;
        HudState.Position = 0;
        HudState.Frags = 0;
        HudState.RacerFrags.Clear();
        HudState.MatchTimeMs = _secondsRemaining * 1000;
        HudState.RespawnSeconds = -1;
        HudState.TotalRacers = Players.Count;
        HudState.LapTime = _secondsRemaining * 1000;
    }

    public override void Reset()
    {
        base.Reset();
        Begin();
    }

    public override void Forfeit() => SendServerEvent<ClientToServerEvent>(new ForfeitEvent());

    private bool Owns(ClientSidePlayer player)
        => ClientPlayer is { } client
           && (player == client
               || player.Info.IsBot
               && (player.Info.OwnerId == client.Info.Id
                   || !IsMultiplayer
                   && player.Info.OwnerId == Guid.Empty));

    /// <summary>
    /// The car's owner reports each alive-to-wasted transition. The killer is the existing
    /// <see cref="CarPhysics.LastDamageFrom"/> credit, so no second damage-source relay is needed.
    /// </summary>
    private void ReportDeaths()
    {
        for (var slot = 0; slot < Players.Count; slot++)
        {
            var player = Players[slot];

            if (!Owns(player) || player.Car is not { } car || car.HasLeftRace)
            {
                _wasWasted[slot] = false;

                continue;
            }

            if (!car.Wasted)
            {
                _wasWasted[slot] = false;

                continue;
            }

            if (_wasWasted[slot])
                continue;

            _wasWasted[slot] = true;
            var killer = car.CarPhysics.LastDamageFrom;
            if (killer < 0 || killer >= Players.Count || killer == slot)
                killer = -1;
            SendServerEvent<ClientToServerEvent>(new DeathEvent(slot, killer));
        }
    }

    private void TickRespawns()
    {
        for (var slot = 0; slot < Players.Count; slot++)
        {
            var player = Players[slot];

            if (!Owns(player) || player.Car is not { } car || car.HasLeftRace)
            {
                _respawnTicks[slot] = 0;

                continue;
            }

            if (!car.Wasted)
            {
                _respawnTicks[slot] = 0;

                continue;
            }

            if (++_respawnTicks[slot] < _respawnTicksRequired)
                continue;

            _respawnTicks[slot] = 0;
            Respawn(car);
        }
    }

    private void Respawn(BackendCar car)
    {
        var slots = Math.Max(1, Players.Count);
        var start = PickRespawnStart(car, slots);
        car.RespawnInPlace();
        car.PlaceAt(start);
        car.CurrentCheckpoint = 0;
        car.CurrentLap = 0;
    }

    private StartTransform PickRespawnStart(BackendCar respawning, int slots)
    {
        var offset = System.Random.Shared.Next(slots);
        var fallback = CurrentStage.GetStartTransform(offset, slots);
        var fallbackDistance = -1d;

        for (var i = 0; i < slots; i++)
        {
            var start = CurrentStage.GetStartTransform((offset + i) % slots, slots);
            var nearest = double.MaxValue;
            var clearance = 0d;

            foreach (var player in Players)
            {
                if (player.Car is not { } other
                    || ReferenceEquals(other, respawning)
                    || other.Wasted
                    || other.HasLeftRace)
                    continue;

                var dx = (double)start.Position.X - (double)other.Position.X;
                var dz = (double)start.Position.Z - (double)other.Position.Z;
                var distance = (dx * dx) + (dz * dz);
                nearest = Math.Min(nearest, distance);

                var required = respawning.MaxRadius + other.MaxRadius + 250;
                clearance = Math.Max(clearance, required * required);
            }

            if (nearest >= clearance)
                return start;

            if (nearest > fallbackDistance)
            {
                fallbackDistance = nearest;
                fallback = start;
            }
        }

        return fallback;
    }

    private void ApplyScores(int[] frags, int[] deaths)
    {
        if (frags.Length == Players.Count)
            _frags = frags;
        if (deaths.Length == Players.Count)
            _deaths = deaths;
    }

    /// <summary>The winner by the same frag/death/slot order the server ranks by.</summary>
    private ClientSidePlayer? BestScorer()
    {
        var best = -1;

        for (var slot = 0; slot < Players.Count; slot++)
        {
            if (best < 0)
            {
                best = slot;

                continue;
            }

            if (_frags[slot] != _frags[best])
            {
                if (_frags[slot] > _frags[best])
                    best = slot;

                continue;
            }

            if (_deaths[slot] != _deaths[best])
            {
                if (_deaths[slot] < _deaths[best])
                    best = slot;

                continue;
            }

            if (slot < best)
                best = slot;
        }

        return best >= 0 ? Players[best] : null;
    }

    private void UpdateHud()
    {
        var order = Enumerable.Range(0, Players.Count)
            .OrderByDescending(slot => _frags[slot])
            .ThenBy(slot => _deaths[slot])
            .ThenBy(slot => slot)
            .ToArray();

        for (var rank = 0; rank < order.Length; rank++)
            if (Players[order[rank]].Car is { } ranked)
                ranked.Placement = rank;

        HudState.Position = ClientPlayer is { } client
            ? Array.IndexOf(order, client.Index) + 1
            : 0;
        HudState.TotalRacers = Players.Count;
        HudState.Lap = 0;
        HudState.TotalLaps = 0;
        HudState.LapTime = _secondsRemaining * 1000;
        HudState.MatchTimeMs = _secondsRemaining * 1000;
        HudState.Frags = LocalFrags;
        HudState.RacerFrags.Clear();
        foreach (var frags in _frags)
            HudState.RacerFrags.Add(frags);

        HudState.RespawnSeconds = -1;

        if (ClientPlayer is { Car: { Wasted: true } } respawning)
        {
            var remaining = _respawnTicksRequired - _respawnTicks[respawning.Index];
            if (remaining > 0)
                HudState.RespawnSeconds = (int)Math.Ceiling(remaining / (double)Physics.TargetTps);
        }

        if (ClientPlayer?.Car is { } own)
            UpdateHudAndSounds(own);
    }

    public override void GameTick()
    {
        base.GameTick();

        switch (_state)
        {
            case DeathmatchState.Countdown:

                if (_countdown > 0)
                {
                    _inner--;
                    HudState.CountdownTimer = _countdown;

                    if (_inner <= 0)
                    {
                        _inner = GamemodeUtils.CountdownInterval;
                        _countdown--;
                    }
                }

                break;
            case DeathmatchState.InProgress:
                _physics.GameTick();
                ReportDeaths();
                foreach (var player in Players)
                    if (player.Car is { } car
                        && !(SuppressRemoteSimulation && !IsLocallySimulated(player)))
                        FixHoopHelper.HandleFixHoops(CurrentStage, car);
                TickRespawns();
                _clientTick++;
                if (_secondsRemaining > 0 && _clientTick % Math.Max(1, (int)Physics.TargetTps) == 0)
                    _secondsRemaining--;
                UpdateHud();

                break;
            case DeathmatchState.Finished:
                _physics.GameTick();

                break;
            default:

                throw new ArgumentOutOfRangeException();
        }
    }

    public override void OnServerEvent(ReadOnlySpan<byte> payload)
    {
        base.OnServerEvent(payload);
        Apply(TightPackSerializer.Deserialize<ServerToClientEvent>(payload));
    }

    public override void OnServerState(ReadOnlySpan<byte> payload)
    {
        base.OnServerState(payload);
        Apply(TightPackSerializer.Deserialize<ServerToClientEvent>(payload));
    }

    private void Apply(ServerToClientEvent? message)
    {
        switch (message)
        {
            case CountdownGoEvent:
                _state = DeathmatchState.InProgress;
                _countdown = 0;
                HudState.CountdownTimer = 0;

                break;
            case MatchStateEvent state:
                _secondsRemaining = Math.Max(0, state.SecondsRemaining);
                ApplyScores(state.Frags, state.Deaths);
                HudState.CountdownTimer = state.InProgress || state.Finished ? 0 : state.Countdown;

                if (state.Finished)
                {
                    _state = DeathmatchState.Finished;
                    foreach (var player in Players)
                        if (player.Car is { } car)
                            car.CarPhysics.Halted = true;

                    Finish(BestScorer());
                }
                else
                {
                    _state = state.InProgress ? DeathmatchState.InProgress : DeathmatchState.Countdown;
                    _countdown = state.Countdown;
                }

                HudState.LapTime = _secondsRemaining * 1000;

                break;
        }
    }

    public override void OnServerRaceFinished(RaceResults results)
    {
        base.OnServerRaceFinished(results);

        var first = results.Standings.OrderBy(standing => standing.FinishPosition).FirstOrDefault();
        var winner = first.FinishTime.HasValue
            ? Players.FirstOrDefault(player => player.Info.Id == first.PlayerId)
            : null;
        Finish(winner ?? BestScorer());
    }

    private void Finish(ClientSidePlayer? winner)
    {
        if (_finishedHud)
            return;
        _finishedHud = true;
        _state = DeathmatchState.Finished;
        HudState.CountdownTimer = 0;
        HudState.LapTime = 0;
        HudState.MatchTimeMs = 0;
        HudState.RespawnSeconds = -1;

        foreach (var player in Players)
            if (player.Car is { } car)
                car.CarPhysics.Halted = true;

        var winnerFrags = winner is { } won && (uint)won.Index < (uint)_frags.Length ? _frags[won.Index] : 0;
        StandardRace.FinishHud(
            HudState,
            ClientPlayer,
            winner,
            wonMessage: winner is null ? null : $"You won with {winnerFrags} frags!",
            lostMessage: winner is null ? null : $"{winner.Info.PlayerName} won with {winnerFrags} frags!",
            wonTitle: "YOU WON!"
        );
    }
}

internal enum ServerDeathmatchState
{
    WaitingToStart,
    Countdown,
    InProgress,
    Finished
}

[UsedImplicitly]
public class DeathmatchServerGamemode(
    ServerGamemodeParameters parameters,
    IServerGamemodeContext context,
    string gamemodeId,
    Dictionary<string, object>? config = null
)
    : PluginServerGamemode(parameters, context, gamemodeId, config)
{
    private sealed class PlayerScore
    {
        public int Frags;
        public int Deaths;
        public bool Forfeited;
    }

    private readonly Dictionary<Guid, PlayerScore> _scores = [];
    private ServerDeathmatchState _state;
    private int _countdown;
    private int _inner;
    private int _matchTicks;
    private int _durationTicks;
    private int _ticksPerSecond;

    public override void Begin()
    {
        base.Begin();
        _scores.Clear();
        for (var slot = 0; slot < Players.Count; slot++)
            _scores[Players[slot].Id] = new PlayerScore();
        _state = ServerDeathmatchState.WaitingToStart;
        _countdown = 3;
        _inner = GamemodeUtils.ServerCountdownInterval;
        _matchTicks = 0;
        _ticksPerSecond = Math.Max(1, (int)Math.Round(TicksPerSecond));
        _durationTicks = DeathmatchRules.Minutes(Config) * 60 * _ticksPerSecond;
    }

    public override void StartRace()
    {
        base.StartRace();
        _state = ServerDeathmatchState.Countdown;
        _countdown = 3;
        _inner = GamemodeUtils.ServerCountdownInterval;
        _matchTicks = 0;
        BroadcastState();
    }

    public override ReadOnlyMemory<byte>? CaptureState()
    {
        if (_state == ServerDeathmatchState.WaitingToStart)
            return null;

        return TightPackSerializer.Serialize<ServerToClientEvent>(
            new MatchStateEvent(
                InProgress: _state == ServerDeathmatchState.InProgress,
                Finished: _state == ServerDeathmatchState.Finished,
                Countdown: _state == ServerDeathmatchState.Countdown ? _countdown : 0,
                SecondsRemaining: SecondsRemaining,
                Frags: ScoreArray(score => score.Frags),
                Deaths: ScoreArray(score => score.Deaths)
            )
        );
    }

    public override void GameTick()
    {
        base.GameTick();

        switch (_state)
        {
            case ServerDeathmatchState.Countdown:
                _inner--;

                if (_inner <= 0)
                {
                    _inner = GamemodeUtils.ServerCountdownInterval;
                    _countdown--;

                    if (_countdown <= 0)
                    {
                        _state = ServerDeathmatchState.InProgress;
                        _matchTicks = 0;
                        BroadcastEvent<ServerToClientEvent>(new CountdownGoEvent());
                        BroadcastState();
                    }
                }

                break;
            case ServerDeathmatchState.InProgress:
                _matchTicks++;
                if (_matchTicks % _ticksPerSecond == 0)
                    BroadcastState();
                if (_matchTicks >= _durationTicks)
                    FinishMatch();

                break;
        }
    }

    private int SecondsRemaining => _state switch
    {
        ServerDeathmatchState.Countdown => DeathmatchRules.Minutes(Config) * 60,
        ServerDeathmatchState.InProgress => Math.Max(
            0,
            (int)Math.Ceiling(
                (_durationTicks - _matchTicks) / (double)_ticksPerSecond
            )
        ),
        _ => 0
    };

    private int[] ScoreArray(Func<PlayerScore, int> select)
    {
        var values = new int[Players.Count];
        for (var slot = 0; slot < Players.Count; slot++)
            values[slot] = select(_scores[Players[slot].Id]);

        return values;
    }

    private void BroadcastState()
    {
        if (_state == ServerDeathmatchState.WaitingToStart)
            return;

        BroadcastEvent<ServerToClientEvent>(
            new MatchStateEvent(
                InProgress: _state == ServerDeathmatchState.InProgress,
                Finished: _state == ServerDeathmatchState.Finished,
                Countdown: _state == ServerDeathmatchState.Countdown ? _countdown : 0,
                SecondsRemaining: SecondsRemaining,
                Frags: ScoreArray(score => score.Frags),
                Deaths: ScoreArray(score => score.Deaths)
            )
        );
    }

    private void FinishMatch()
    {
        if (_state == ServerDeathmatchState.Finished)
            return;

        _state = ServerDeathmatchState.Finished;
        var order = RankedPlayers();
        BroadcastState();
        var standings = new RaceStanding[order.Length];
        for (var i = 0; i < order.Length; i++)
            standings[i] = new RaceStanding
            {
                PlayerId = order[i].Player.Id,
                FinishPosition = i,
                FinishTime = _scores[order[i].Player.Id].Forfeited ? null : TimeSpan.Zero
            };
        FinishRace(TimeSpan.FromSeconds(_matchTicks / (double)_ticksPerSecond), standings);
    }

    private (ServerSidePlayerInfo Player, int Slot, PlayerScore Score)[] RankedPlayers()
    {
        var entries = new (ServerSidePlayerInfo Player, int Slot, PlayerScore Score)[Players.Count];
        for (var slot = 0; slot < Players.Count; slot++)
            entries[slot] = (Players[slot], slot, _scores[Players[slot].Id]);

        for (var i = 1; i < entries.Length; i++)
        {
            var entry = entries[i];
            var j = i - 1;

            while (j >= 0 && CompareRank(entries[j], entry) > 0)
            {
                entries[j + 1] = entries[j];
                j--;
            }

            entries[j + 1] = entry;
        }

        return entries;
    }

    private static int CompareRank(
        (ServerSidePlayerInfo Player, int Slot, PlayerScore Score) a,
        (ServerSidePlayerInfo Player, int Slot, PlayerScore Score) b
    )
    {
        var forfeited = (a.Score.Forfeited ? 1 : 0).CompareTo(b.Score.Forfeited ? 1 : 0);

        if (forfeited != 0)
            return forfeited;

        var frags = b.Score.Frags.CompareTo(a.Score.Frags);

        if (frags != 0)
            return frags;

        var deaths = a.Score.Deaths.CompareTo(b.Score.Deaths);

        return deaths != 0 ? deaths : a.Slot.CompareTo(b.Slot);
    }

    public override RaceLiveState? GetLiveState()
    {
        if (_state is ServerDeathmatchState.WaitingToStart or ServerDeathmatchState.Countdown)
            return null;

        var order = RankedPlayers();
        var standings = new RaceLiveStanding[order.Length];
        for (var i = 0; i < order.Length; i++)
            standings[i] = new RaceLiveStanding
            {
                PlayerId = order[i].Player.Id,
                PlayerName = order[i].Player.PlayerName,
                CarName = order[i].Player.CarName,
                Color = order[i].Player.Color,
                IsBot = order[i].Player.IsBot,
                Position = i,
                Lap = 0,
                Checkpoint = 0,
                Wasted = false,
                Forfeited = order[i].Score.Forfeited,
                TotalLaps = 0
            };

        return new RaceLiveState { Standings = standings };
    }

    public override void OnClientEvent(Guid clientId, ReadOnlySpan<byte> payload)
    {
        base.OnClientEvent(clientId, payload);
        var message = TightPackSerializer.Deserialize<ClientToServerEvent>(payload);

        if (message is ForfeitEvent)
        {
            Forfeit(clientId);

            return;
        }

        if (message is not DeathEvent death || _state != ServerDeathmatchState.InProgress)
            return;

        var victim = OwnedRacer(clientId, death.VictimSlot);

        if (victim == Guid.Empty || !_scores.TryGetValue(victim, out var victimScore) || victimScore.Forfeited)
            return;

        victimScore.Deaths++;
        if (death.KillerSlot >= 0
            && death.KillerSlot < Players.Count
            && death.KillerSlot != death.VictimSlot
            && _scores.TryGetValue(Players[death.KillerSlot].Id, out var killerScore)
            && !killerScore.Forfeited)
            killerScore.Frags++;
        BroadcastState();
    }

    private Guid OwnedRacer(Guid sender, int slot)
    {
        if ((uint)slot >= (uint)Players.Count)
            return Guid.Empty;
        var racer = Players[slot];

        return racer.Id == sender
               || racer.IsBot
               && (racer.OwnerId == sender
                   || racer.OwnerId == Guid.Empty)
            ? racer.Id
            : Guid.Empty;
    }

    public override void OnClientDisconnected(Guid clientId)
    {
        Forfeit(clientId);
        for (var slot = 0; slot < Players.Count; slot++)
            if (Players[slot].IsBot && Players[slot].OwnerId == clientId)
                Forfeit(Players[slot].Id);
    }

    private void Forfeit(Guid playerId)
    {
        if (!_scores.TryGetValue(playerId, out var score) || score.Forfeited)
            return;

        score.Forfeited = true;
        BroadcastState();

        var active = 0;
        for (var slot = 0; slot < Players.Count; slot++)
            if (!_scores[Players[slot].Id].Forfeited)
                active++;

        if (active == 0 || _scores.Count > 1 && active <= 1)
            FinishMatch();
    }
}

[TightPackable]
[TightPackUnion(0, typeof(ForfeitEvent))]
[TightPackUnion(1, typeof(DeathEvent))]
public abstract partial record ClientToServerEvent;

[TightPackable]
public partial record ForfeitEvent : ClientToServerEvent;

/// <summary>Owner report of one alive-to-wasted transition; killer is the existing credit.</summary>
[TightPackable]
public partial record DeathEvent(int VictimSlot, int KillerSlot) : ClientToServerEvent;

[TightPackable]
[TightPackUnion(0, typeof(CountdownGoEvent))]
[TightPackUnion(1, typeof(MatchStateEvent))]
public abstract partial record ServerToClientEvent;

[TightPackable]
public partial record CountdownGoEvent : ServerToClientEvent;

[TightPackable]
public partial record MatchStateEvent(
    bool InProgress,
    bool Finished,
    int Countdown,
    int SecondsRemaining,
    int[] Frags,
    int[] Deaths
) : ServerToClientEvent;
