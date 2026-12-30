using NFMWorld.PluginSystem;
using NFMWorldLibrary.Backend.Gamemodes;
using NFMWorldLibrary.Gamemodes.DotNet;
using NFMWorldLibrary.Hud;
using NFMWorldLibrary.Multiplayer;
using TightPack;

namespace NFMWorldLibrary.Gamemodes.Match;

/// <summary>
/// The rules of a match: countdown, clock, who is still in, who drives what and who won. A gamemode
/// overrides the <c>On…</c> hooks; <see cref="MatchGamemode"/> on every client applies the result.
/// </summary>
/// <remarks>
/// Clients report what happened to the cars they simulate. The server decides what it means, so a
/// gamemode keeps all of its rules here.
/// </remarks>
[PluginVisible(Visible.IncludingAllMembersOfType)]
public abstract class MatchServerGamemode(
    ServerGamemodeParameters parameters,
    IServerGamemodeContext context,
    string gamemodeId,
    Dictionary<string, object>? config = null
)
    : PluginServerGamemode(parameters, context, gamemodeId, config)
{
    /// <summary>Two cars cannot touch when their last known positions are farther apart than this.</summary>
    private const double MaxContactDistance = 5000;

    /// <summary>Far above any stunt that can be landed.</summary>
    private const int MaxStuntPower = 1000;

    private int _countdown;
    private int _countdownTicks;
    private bool _changed;
    private int[] _winners = [];
    private string? _result;
    private MatchRacer[] _held = [];
    private int _holdEndsAt = -1;

    /// <summary>Everyone who started, in slot order.</summary>
    public MatchRacer[] Racers { get; private set; } = [];

    public MatchPhase Phase { get; private set; }

    /// <summary>Server ticks since the countdown ended.</summary>
    public int Tick { get; private set; }

    public int TicksInSecond => Math.Max(1, (int)Math.Round(TicksPerSecond));

    /// <summary>The slot everyone is shown, or -1. See <see cref="MatchState.Focus"/>.</summary>
    public int Focus { get; private set; } = -1;

    /// <summary>Tick at which the fuse shown to everyone runs out, or -1.</summary>
    public int FuseEndsAt { get; private set; } = -1;

    public int ArenaRadius { get; private set; }

    /// <summary>See <see cref="MatchState.ArenaWarningRadius"/>.</summary>
    public int ArenaWarningRadius { get; private set; }

    /// <summary>Somebody is still waiting for a <see cref="Hold"/> to end.</summary>
    public bool Holding => _holdEndsAt >= 0;

    /// <summary>Checkpoints count, and completing <see cref="Laps"/> wins.</summary>
    public virtual bool Racing => false;

    public virtual int Laps => CurrentStage.StageLoader.nlaps;

    /// <summary>Whether this player's checkpoints count, in a race where not everybody races.</summary>
    public virtual bool Races(MatchRacer racer) => true;

    /// <summary>Time limit in seconds, or 0 for none.</summary>
    public virtual int DurationSeconds => 0;

    /// <summary>The match ends once a single player or team is left in it.</summary>
    public virtual bool EndsWithLastStanding => true;

    // ── Hooks ───────────────────────────────────────────────────────

    /// <summary>Before the countdown. Hand out cars and roles here.</summary>
    public virtual void OnPrepare()
    {
    }

    /// <summary>The countdown is over.</summary>
    public virtual void OnStart()
    {
    }

    public virtual void OnTick()
    {
    }

    /// <summary>The cars held by <see cref="Hold"/> may drive again.</summary>
    public virtual void OnReleased()
    {
    }

    /// <summary>A car was wasted.</summary>
    /// <param name="killer">Who gets the credit, or null.</param>
    /// <param name="damageBy">Damage by slot since the car was last whole; empty when unknown.</param>
    public virtual void OnWasted(MatchRacer victim, MatchRacer? killer, int[] damageBy)
    {
        if (victim.RespawnSeconds < 0)
            Eliminate(victim);
    }

    /// <summary>Two cars hit each other. It repeats for as long as they touch.</summary>
    public virtual void OnContact(MatchRacer first, MatchRacer second)
    {
    }

    /// <summary>A player landed a stunt worth this much power.</summary>
    public virtual void OnStunt(MatchRacer racer, int power)
    {
    }

    /// <summary>A player passed a checkpoint.</summary>
    /// <param name="lapCompleted">It was the last one of a lap.</param>
    public virtual void OnCheckpoint(MatchRacer racer, bool lapCompleted)
    {
    }

    /// <summary>The first car to complete every lap wins.</summary>
    public virtual void OnFinished(MatchRacer racer) => EndMatch([racer], $"{racer.Name} finished first!");

    /// <summary>A player quit or lost the connection. They are already out.</summary>
    public virtual void OnLeft(MatchRacer racer)
    {
    }

    /// <summary>The time limit was reached. The best ranked player wins unless overridden.</summary>
    public virtual void OnTimeUp()
    {
        var best = Ranked()[0];
        EndMatch([best], $"{best.Name} won!");
    }

    /// <summary>One player or team is left, or nobody.</summary>
    public virtual void OnLastStanding(MatchRacer[] standing)
    {
        if (standing.Length == 0)
        {
            // Everyone went at once: whoever held on longest takes it.
            var last = Racers.Where(racer => !racer.Forfeited).OrderByDescending(racer => racer.OutAt).FirstOrDefault();
            standing = last is null || Racers.Length == 1 ? [] : last.Team > 0 ? TeamOf(last.Team) : [last];
        }

        EndMatch(
            standing,
            standing.Length == 0
                ? "Nobody is left!"
                : standing[0].Team > 0
                    ? $"{GamemodeTeams.Name(standing[0].Team)} team won!"
                    : $"{standing[0].Name} is the last one standing!"
        );
    }

    /// <summary>
    /// Orders two players who are both still in: negative when <paramref name="first"/> is ahead.
    /// </summary>
    public virtual int Compare(MatchRacer first, MatchRacer second)
    {
        if (!Racing)
            return second.Score.CompareTo(first.Score);

        var progress = Progress(second).CompareTo(Progress(first));

        return progress != 0 ? progress : GateDistance(first).CompareTo(GateDistance(second));
    }

    // ── What a gamemode can do ──────────────────────────────────────

    public string? Option(string name) => Config?.GetValueOrDefault(name)?.ToString();

    public int Option(string name, int fallback, int minimum, int maximum)
        => int.TryParse(Option(name), out var value) && value >= minimum && value <= maximum ? value : fallback;

    /// <summary>
    /// A car for a role: the player's own when it suits the pool, otherwise one from the game's car list
    /// or the pool.
    /// </summary>
    /// <param name="pool">A <see cref="GamemodeCars"/> pool.</param>
    public string PickCar(string pool, MatchRacer racer)
        => GamemodeCars.Pick(pool, racer.Info.CarName, Option(CarPoolRule.RuleName));

    /// <summary>
    /// Gives a player a car and role. The car takes over where the old one is.
    /// </summary>
    /// <param name="car">From <see cref="PickCar"/>, a shipped car, or the player's own <c>Info.CarName</c>.</param>
    /// <param name="paint">Covers the player's own paint, or null to keep it.</param>
    /// <param name="repaired">Start whole, even from a wreck. Otherwise the damage carries over.</param>
    public void Assign(
        MatchRacer racer,
        string car,
        CarModifiers? modifiers = null,
        int role = 0,
        Color3? paint = null,
        bool repaired = false
    )
    {
        racer.Car = car;
        racer.Modifiers = modifiers ?? CarModifiers.None;
        racer.Role = role;
        racer.Paint = paint;
        racer.Repaired = repaired;
        racer.CarRevision++;
        ReportPlayerCar(racer.Info.Id, car, racer.Modifiers);
        Changed();
    }

    /// <summary>Changes what a player's car can take without giving them another one.</summary>
    public void SetModifiers(MatchRacer racer, CarModifiers modifiers)
    {
        racer.Modifiers = modifiers;
        ReportPlayerCar(racer.Info.Id, racer.Car, modifiers);
        Changed();
    }

    /// <summary>
    /// Holds these cars in place to give everybody else a head start, then calls <see cref="OnReleased"/>.
    /// It replaces an earlier hold; 0 seconds or no cars holds nobody.
    /// </summary>
    public void Hold(MatchRacer[] racers, int seconds)
    {
        foreach (var racer in _held)
            racer.HeldSeconds = 0;
        _held = seconds > 0 ? racers : [];
        _holdEndsAt = _held.Length > 0 ? Tick + seconds * TicksInSecond : -1;
        foreach (var racer in _held)
            racer.HeldSeconds = seconds;
        Changed();
    }

    private void TickHold()
    {
        if (!Holding)
            return;

        if (_held.All(racer => racer.Out))
        {
            Hold([], 0);

            return;
        }

        var remaining = Math.Max(0, SecondsUntil(_holdEndsAt));

        foreach (var racer in _held)
        {
            if (racer.Out || racer.HeldSeconds == remaining)
                continue;
            racer.HeldSeconds = remaining;
            Changed();
        }

        if (remaining > 0)
            return;
        Hold([], 0);
        OnReleased();
    }

    /// <summary>Puts a player out of the match and wrecks their car.</summary>
    public void Eliminate(MatchRacer racer)
    {
        if (racer.Out)
            return;
        racer.Out = true;
        racer.OutAt = Tick;
        racer.HeldSeconds = 0;
        if (Focus == racer.Slot)
            Focus = -1;
        Changed();
    }

    /// <summary>Points everyone at a player, or at nobody with null.</summary>
    /// <param name="fuseSeconds">Shown counting down; 0 leaves the running fuse alone.</param>
    public void SetFocus(MatchRacer? racer, int fuseSeconds = 0)
    {
        Focus = racer?.Slot ?? -1;
        if (fuseSeconds > 0)
            SetFuse(fuseSeconds);
        Changed();
    }

    public void SetFuse(int seconds)
    {
        FuseEndsAt = seconds <= 0 ? -1 : Tick + seconds * TicksInSecond;
        Changed();
    }

    /// <summary>True on the tick the fuse runs out, which also clears it.</summary>
    public bool TakeBurntFuse()
    {
        if (FuseEndsAt < 0 || Tick < FuseEndsAt)
            return false;
        FuseEndsAt = -1;
        Changed();

        return true;
    }

    /// <summary>Drops every arena tile beyond this distance from the centre.</summary>
    public void ShrinkArena(int radius)
    {
        ArenaRadius = radius;
        ArenaWarningRadius = 0;
        Changed();
    }

    /// <summary>Blinks every arena tile beyond this distance, until <see cref="ShrinkArena"/> drops them.</summary>
    public void WarnArena(int radius)
    {
        ArenaWarningRadius = radius;
        Changed();
    }

    /// <summary>Shows everyone a line of text.</summary>
    /// <param name="racer">Reads <paramref name="ownText"/> instead.</param>
    /// <param name="alarm">Also plays the warning sound.</param>
    public void Notice(
        string text,
        HudMessageKind kind = HudMessageKind.Info,
        float seconds = 3,
        MatchRacer? racer = null,
        string? ownText = null,
        bool alarm = false
    )
        => Send(new MatchNoticeMessage(text, kind, seconds, racer?.Slot ?? -1, ownText, alarm));

    /// <summary>Has the clients told about a change made outside these methods, such as a score.</summary>
    public void Changed() => _changed = true;

    public MatchRacer? PickRandom(Func<MatchRacer, bool> from)
    {
        var candidates = Racers.Where(from).ToArray();

        return candidates.Length == 0 ? null : candidates[Random.Shared.Next(candidates.Length)];
    }

    public MatchRacer[] StillIn() => [.. Racers.Where(racer => !racer.Out)];

    public MatchRacer[] TeamOf(int team) => [.. Racers.Where(racer => racer.Team == team)];

    /// <summary>Everyone, best first: those still in by <see cref="Compare"/>, then whoever went out last.</summary>
    public MatchRacer[] Ranked()
        =>
        [
            .. Racers.OrderBy(racer => _winners.Contains(racer.Slot) ? 0 : 1)
            .ThenBy(racer => racer.Forfeited ? 2 : racer.Out ? 1 : 0)
            .ThenByDescending(racer => racer.OutAt)
            .ThenBy(racer => racer, Comparer<MatchRacer>.Create(Compare))
            .ThenBy(racer => racer.Slot)
        ];

    public void EndMatch(IReadOnlyList<MatchRacer> winners, string result)
    {
        if (Phase == MatchPhase.Finished)
            return;

        Phase = MatchPhase.Finished;
        _winners = [.. winners.Select(racer => racer.Slot)];
        _result = result;
        Focus = -1;
        FuseEndsAt = -1;
        SendState();
        FinishRace(
            TimeSpan.FromSeconds(Tick / TicksPerSecond),
            [
                .. Ranked()
                .Select((racer, position) => new RaceStanding
                        {
                            PlayerId = racer.Info.Id,
                            FinishPosition = position,
                            FinishTime = racer.Out && !_winners.Contains(racer.Slot) ? null : TimeSpan.Zero
                        }
                    )
            ]
        );
    }

    // ── Host contract ───────────────────────────────────────────────

    public override void Begin()
    {
        base.Begin();
        Racers = [.. Players.Select((player, slot) => new MatchRacer(slot, player))];
        Phase = MatchPhase.Waiting;
        Tick = 0;
        Focus = -1;
        FuseEndsAt = -1;
        ArenaRadius = 0;
        ArenaWarningRadius = 0;
        _held = [];
        _holdEndsAt = -1;
        _countdown = 3;
        _countdownTicks = CountdownInterval;
        _winners = [];
        _result = null;
        if (Racing)
            CurrentStage.Nlaps = (ushort)Laps;
        OnPrepare();
        _changed = false;
    }

    // The game master ticks slower than a local race.
    private int CountdownInterval => (int)Math.Round(10f / Physics.OriginalTps * TicksPerSecond);

    public override void StartRace()
    {
        base.StartRace();
        Phase = MatchPhase.Countdown;
        SendState();
    }

    public override ReadOnlyMemory<byte>? CaptureState()
        => TightPackSerializer.Serialize<MatchMessage>(new MatchStateMessage(Capture()));

    public override void GameTick()
    {
        base.GameTick();

        switch (Phase)
        {
            case MatchPhase.Countdown:
                var shown = _countdown;

                if (StandardRace.TickCountdown(ref _countdownTicks, ref _countdown, CountdownInterval))
                {
                    Phase = MatchPhase.InProgress;
                    OnStart();
                    SendState();
                }
                else if (shown != _countdown)
                    SendState();

                break;
            case MatchPhase.InProgress:
                Tick++;
                TickHold();
                OnTick();
                if (DurationSeconds > 0 && Tick >= DurationSeconds * TicksInSecond && Phase == MatchPhase.InProgress)
                    OnTimeUp();
                CheckLastStanding();
                if (Phase == MatchPhase.InProgress && (_changed || Tick % TicksInSecond == 0))
                    SendState();

                break;
        }
    }

    private void CheckLastStanding()
    {
        if (Phase != MatchPhase.InProgress)
            return;
        var standing = StillIn();

        if (standing.Length == 0)
        {
            OnLastStanding(standing);

            return;
        }

        if (!EndsWithLastStanding || Racers.Length < 2)
            return;

        var team = standing[0].Team;
        var decided = team > 0
            ? standing.All(racer => racer.Team == team) && Racers.Any(racer => racer.Team != team)
            : standing.Length == 1;
        if (decided)
            OnLastStanding(team > 0 ? TeamOf(team) : standing);
    }

    public override void OnClientEvent(Guid clientId, ReadOnlySpan<byte> payload)
    {
        base.OnClientEvent(clientId, payload);

        switch (TightPackSerializer.Deserialize<MatchReport>(payload))
        {
            case MatchForfeitReport:
                Leave(clientId);

                break;
            case MatchCheckpointReport report when Owned(clientId, report.Slot) is { } racer:
                PassCheckpoint(racer, report.Checkpoint, report.Lap);

                break;
            case MatchWastedReport report when Owned(clientId, report.Slot) is { } victim:
                OnWasted(
                    victim,
                    report.Killer != victim.Slot && (uint)report.Killer < (uint)Racers.Length ? Racers[report.Killer] : null,
                    report.DamageBy is { } damage && damage.Length == Racers.Length ? damage : []
                );

                break;
            case MatchContactReport report
                when (uint)report.First < (uint)Racers.Length
                     && (uint)report.Second < (uint)Racers.Length
                     && report.First != report.Second
                     && (Owned(clientId, report.First) ?? Owned(clientId, report.Second)) is not null:
                var (first, second) = (Racers[report.First], Racers[report.Second]);
                if (!first.Out && !second.Out && AreClose(first, second))
                    OnContact(first, second);

                break;
            case MatchStuntReport { Power: > 0 } report when Owned(clientId, report.Slot) is { } racer:

                // A stunt needs a flight, so two this close together cannot both be real.
                if (racer.LastStuntTick >= 0 && Tick - racer.LastStuntTick < TicksInSecond / 2)
                    break;
                racer.LastStuntTick = Tick;
                OnStunt(racer, Math.Min(report.Power, MaxStuntPower));

                break;
        }
    }

    public override void OnClientDisconnected(Guid clientId) => Leave(clientId);

    private void Leave(Guid clientId)
    {
        foreach (var racer in Racers)
        {
            if (racer.Forfeited || racer.Info.Id != clientId && !(racer.Info.IsBot && racer.Info.OwnerId == clientId))
                continue;
            racer.Forfeited = true;
            Eliminate(racer);
            if (Phase == MatchPhase.InProgress)
                OnLeft(racer);
        }

        // Before the start nothing ticks the check, and an empty race would never end.
        if (Phase != MatchPhase.Finished && Racers.All(racer => racer.Forfeited))
            EndMatch([], "Nobody is left!");
    }

    /// <summary>The racer a client may report about while the match runs, or null.</summary>
    private MatchRacer? Owned(Guid clientId, int slot)
    {
        if (Phase != MatchPhase.InProgress || (uint)slot >= (uint)Racers.Length)
            return null;
        var racer = Racers[slot];

        return !racer.Out
               && (racer.Info.Id == clientId
                   || racer.Info.IsBot && (racer.Info.OwnerId == clientId || racer.Info.OwnerId == Guid.Empty))
            ? racer
            : null;
    }

    private void PassCheckpoint(MatchRacer racer, ushort checkpoint, byte lap)
    {
        if (!Racing
            || !Races(racer)
            || !StandardRace.IsPlausibleCheckpoint(
                checkpoint,
                lap,
                racer.Checkpoint,
                racer.Lap,
                CurrentStage.Checkpoints.Count,
                (ushort)Laps,
                GetPlayerPosition(racer.Info.Id),
                CurrentStage.Checkpoints
            ))
            return;

        var lapCompleted = lap > racer.Lap;
        racer.Lap = lap;
        racer.Checkpoint = checkpoint;
        Changed();
        OnCheckpoint(racer, lapCompleted);
        if (racer is { Out: false } && racer.Lap >= Laps)
            OnFinished(racer);
    }

    private bool AreClose(MatchRacer first, MatchRacer second)
    {
        if (GetPlayerPosition(first.Info.Id) is not { } a || GetPlayerPosition(second.Info.Id) is not { } b)
            return false;
        var x = (double)(a.X - b.X);
        var z = (double)(a.Z - b.Z);

        return x * x + z * z <= MaxContactDistance * MaxContactDistance;
    }

    private int Progress(MatchRacer racer) => racer.Lap * CurrentStage.Checkpoints.Count + racer.Checkpoint;

    private double GateDistance(MatchRacer racer)
    {
        if (racer.Checkpoint >= CurrentStage.Checkpoints.Count || GetPlayerPosition(racer.Info.Id) is not { } position)
            return double.MaxValue;
        var gate = CurrentStage.Checkpoints[racer.Checkpoint].Position;
        var x = (double)(position.X - gate.X);
        var z = (double)(position.Z - gate.Z);

        return x * x + z * z;
    }

    private MatchState Capture()
    {
        var racers = new MatchRacerState[Racers.Length];
        var ranked = Ranked();

        for (var place = 0; place < ranked.Length; place++)
        {
            var racer = ranked[place];
            racers[racer.Slot] = new MatchRacerState
            {
                Out = racer.Out,
                Score = racer.Score,
                Place = (byte)place,
                Role = (byte)racer.Role,
                Car = racer.Car == racer.Info.CarName ? null : racer.Car,
                CarRevision = racer.CarRevision,
                Repaired = racer.Repaired,
                Modifiers = racer.Modifiers == CarModifiers.None ? null : racer.Modifiers,
                Paint = racer.Paint,
                RespawnSeconds = racer.RespawnSeconds,
                HeldSeconds = racer.HeldSeconds
            };
        }

        return new MatchState
        {
            Phase = Phase,
            Countdown = Phase is MatchPhase.Waiting or MatchPhase.Countdown ? _countdown : 0,
            SecondsLeft = DurationSeconds > 0 ? Math.Max(0, SecondsUntil(DurationSeconds * TicksInSecond)) : -1,
            Racers = racers,
            Focus = Focus,
            FuseSeconds = FuseEndsAt < 0 ? -1 : Math.Max(0, SecondsUntil(FuseEndsAt)),
            ArenaRadius = ArenaRadius,
            ArenaWarningRadius = ArenaWarningRadius,
            Laps = Racing ? (ushort)Laps : (ushort)0,
            Winners = _winners,
            Result = _result
        };
    }

    private int SecondsUntil(int tick) => (int)Math.Ceiling((tick - Tick) / (double)TicksInSecond);

    private void SendState()
    {
        _changed = false;
        Send(new MatchStateMessage(Capture()));
    }

    private void Send(MatchMessage message)
        => BroadcastEvent((ReadOnlyMemory<byte>)TightPackSerializer.Serialize(message));

    public override RaceLiveState? GetLiveState()
    {
        if (Phase is MatchPhase.Waiting or MatchPhase.Countdown)
            return null;

        return new RaceLiveState
        {
            Standings =
            [
                .. Ranked().Select((racer, position) => new RaceLiveStanding
                    {
                        PlayerId = racer.Info.Id,
                        PlayerName = racer.Name,
                        CarName = racer.Car,
                        Color = racer.Team > 0 ? GamemodeTeams.Color(racer.Team) : racer.Info.Color,
                        IsBot = racer.Info.IsBot,
                        Position = position,
                        Lap = racer.Lap,
                        Checkpoint = racer.Checkpoint,
                        Wasted = racer.Out || IsPlayerWasted(racer.Info.Id) == true,
                        Forfeited = racer.Forfeited,
                        TotalLaps = Racing ? (ushort)Laps : (ushort)0
                    }
                )
            ]
        };
    }
}
