using NFMWorld.DriverInterface;
using NFMWorld.PluginSystem;
using NFMWorldLibrary.Backend;
using NFMWorldLibrary.Backend.Gamemodes;
using NFMWorldLibrary.Gamemodes.DotNet;
using NFMWorldLibrary.Helpers;
using NFMWorldLibrary.Hud;
using TightPack;

namespace NFMWorldLibrary.Gamemodes.Match;

/// <summary>
/// The client side of a match: it drives the cars, reports what happened to its own and shows the state
/// <see cref="MatchServerGamemode"/> sends. The rules stay on the server.
/// </summary>
[ClientOnly]
[PluginVisible(Visible.IncludingAllMembersOfType)]
public abstract class MatchGamemode : PluginGamemode
{
    private readonly PhysicsController _physics;
    private int[] _carRevisions = [];
    private int[] _grid = [];
    private bool[] _wasWasted = [];
    private int[] _respawnTicks = [];
    private uint[] _stunts = [];
    private int[] _damage = [];
    private int[,] _damageBy = new int[0, 0];
    private int _highlighted;
    private bool _finished;
    private IReadOnlyList<GamemodeHudWidget>? _widgets;

    protected MatchGamemode(
        ClientGamemodeParameters parameters,
        IGamemodeContext context,
        string gamemodeId,
        Dictionary<string, object>? config = null
    ) : base(parameters, context, gamemodeId, config)
    {
        _physics = new PhysicsController(Players, CurrentStage);
        RegisterPhysicsController(_physics);
    }

    /// <summary>The last state received, or null before the first.</summary>
    public MatchState? State { get; private set; }

    /// <summary>Checkpoints count. Has to match the server side.</summary>
    public virtual bool Racing => false;

    /// <summary>Whether this player's checkpoints count, in a race where not everybody races.</summary>
    public virtual bool Races(int slot) => true;

    /// <summary>Scores belong beside the names in the standings.</summary>
    public virtual bool ShowsScores => !Racing;

    /// <summary>The colour that sets a car apart from the rest, or null.</summary>
    public virtual Color3? HighlightFor(int slot) => null;

    /// <summary>Whether this player lines up ahead of the others at the start.</summary>
    public virtual bool StartsInFront(int slot) => false;

    public virtual bool FixHoopsEnabled => true;

    /// <summary>Whether a racer is a dead car still driving: on fire, silent, off the radar and untargetable.</summary>
    public virtual bool IsUndead(int slot) => false;

    public MatchRacerState? StateOf(int slot)
        => State is { } state && (uint)slot < (uint)state.Racers.Length ? state.Racers[slot] : null;

    /// <summary>The local player's state; null for a spectator.</summary>
    public MatchRacerState? Own => ClientPlayer is { } player ? StateOf(player.Index) : null;

    public int RoleOf(int slot) => StateOf(slot)?.Role ?? 0;

    public string NameOf(int slot) => (uint)slot < (uint)Players.Count ? Players[slot].Info.PlayerName : "";

    public override bool UsesStandardRaceCompletion => true;

    // The server may still give a wasted car back; only it knows who is out.
    public override bool RespawnsWastedCars => Own is not { Out: true };

    public override bool CheckpointsEnabled => Racing && (ClientPlayer is not { } player || Races(player.Index));

    public override IReadOnlyList<GamemodeHudWidget> GetHudWidgets()
        => _widgets ??= ShowsClock
            ? [Readout("TIME LEFT", () => Clock(State?.SecondsLeft ?? -1)), .. BuildWidgets()]
            : [.. BuildWidgets()];

    /// <summary>The match has a time limit.</summary>
    public virtual bool ShowsClock => false;

    /// <summary>Extra lines for the HUD. Called once; the readouts are read every frame.</summary>
    public virtual IEnumerable<GamemodeHudWidget> BuildWidgets() => [];

    /// <summary>A line of text in the HUD, for <see cref="BuildWidgets"/>.</summary>
    public static GamemodeHudWidget Readout(string label, Func<string> text, Func<Color3?>? tint = null)
        => new(GamemodeHudAnchor.TopLeft, label, static () => 0) { Readout = text, Tint = tint };

    /// <summary>A readout about the local player, in the colour of their side.</summary>
    public GamemodeHudWidget OwnReadout(string label, Func<string> text)
        => Readout(label, text, () => ClientPlayer is { } player ? TeamFor(player)?.Color : null);

    /// <summary>Counts down while the server side holds cars back.</summary>
    public GamemodeHudWidget HeadStartReadout()
        => Readout(
            "HEAD START",
            () => State is { } state && state.Racers.Any(racer => racer.HeldSeconds > 0)
                ? $"{state.Racers.Max(racer => racer.HeldSeconds)} s"
                : "-"
        );

    /// <summary>How many of a side are still in, in its colour.</summary>
    public GamemodeHudWidget CountReadout(HudTeam team)
        => Readout(
            team.Name.ToUpperInvariant(),
            () => $"{Players.Count(player => TeamFor(player) == team && StateOf(player.Index) is { Out: false })}",
            () => team.Color
        );

    public static string Clock(int seconds) => seconds < 0 ? "" : $"{seconds / 60}:{seconds % 60:00}";

    public override void Begin()
    {
        base.Begin();
        var count = Players.Count;
        _carRevisions = new int[count];
        _grid = [.. Enumerable.Range(0, count)];
        _wasWasted = new bool[count];
        _respawnTicks = new int[count];
        _stunts = new uint[count];
        _damage = new int[count];
        _damageBy = new int[count, count];
        _highlighted = 0;
        _finished = false;

        foreach (var player in Players)
        {
            var start = CurrentStage.GetStartTransform(player.Index, count);
            var car = new BackendCar(player.Info, player.Index, start.Position.X, start.Position.Z)
            {
                Placement = player.Index
            };
            car.PlaceAt(start);
            player.Car = car;

            if (player.Info.IsBot && IsLocallySimulated(player))
                AttachBot("classic", player);
        }

        if (Racing)
            _physics.PrepareAirchecks(allShippedCars: true);
        HudState.StateText = null;
        HudState.ResultTitle = null;
        HudState.StateTextEndsAt = null;
        HudState.Finished = false;
        HudState.ClientWon = false;
        HudState.ClientLost = false;
        HudState.RespawnSeconds = -1;
        HudState.TotalRacers = count;
        HudState.CountdownTimer = 3;

        // A restarted server has already sent the new match by the time the cars are rebuilt.
        if (State is { } state)
            Apply(state);
    }

    public override void Reset()
    {
        State = null;
        base.Reset();
        Begin();
    }

    public override void End()
    {
        CurrentStage.Nlaps = CurrentStage.StageLoader.nlaps;
        base.End();
    }

    public override void Forfeit() => Report(new MatchForfeitReport());

    private void Report(MatchReport report) => SendServerEvent((ReadOnlySpan<byte>)TightPackSerializer.Serialize(report));

    public override void OnServerEvent(ReadOnlySpan<byte> payload)
    {
        base.OnServerEvent(payload);
        Receive(payload);
    }

    public override void OnServerState(ReadOnlySpan<byte> payload)
    {
        base.OnServerState(payload);
        Receive(payload);
    }

    private void Receive(ReadOnlySpan<byte> payload)
    {
        switch (TightPackSerializer.Deserialize<MatchMessage>(payload))
        {
            case MatchStateMessage message:
                Apply(message.State);

                break;
            case MatchNoticeMessage notice:
                AnnounceRaceNotice(
                    notice.OwnText is { } own && ClientPlayer?.Index == notice.Slot ? own : notice.Text,
                    notice.Kind,
                    notice.Seconds
                );
                if (notice.Alarm)
                    PlayWallTimerNotification();

                break;
        }
    }

    private void Apply(MatchState state)
    {
        State = state;
        if (Racing)
            CurrentStage.Nlaps = state.Laps;

        for (var slot = 0; slot < Math.Min(Players.Count, state.Racers.Length); slot++)
            ApplyRacer(Players[slot], state.Racers[slot]);
        if (state.Phase is MatchPhase.Waiting or MatchPhase.Countdown)
            LineUp();

        if (state.ArenaRadius > 0)
            CurrentStage.CollapseArena(state.ArenaRadius);
        CurrentStage.WarnArena(state.ArenaWarningRadius);

        HudState.CountdownTimer = state.Phase is MatchPhase.Waiting or MatchPhase.Countdown ? state.Countdown : 0;
        if (state.Phase == MatchPhase.Finished)
            Finish(state);
    }

    /// <summary>Gives the front of the grid to whoever <see cref="StartsInFront"/>.</summary>
    private void LineUp()
    {
        var count = Players.Count;

        if (_grid.Length != count || !Enumerable.Range(0, count).Any(StartsInFront))
            return;

        var starts = Enumerable.Range(0, count).Select(place => CurrentStage.GetStartTransform(place, count)).ToArray();
        // How far ahead a place is depends on where the stage's grid faces, not on its number.
        var yaw = (double)starts[0].Rotation.Yaw.Radians;
        var (x, z) = (-Math.Sin(yaw), Math.Cos(yaw));
        int[] places =
        [
            .. Enumerable.Range(0, count)
            .OrderByDescending(place => (double)starts[place].Position.X * x + (double)starts[place].Position.Z * z)
        ];
        var next = 0;

        foreach (var slot in places.OrderByDescending(StartsInFront))
        {
            var place = places[next++];

            if (_grid[slot] == place || Players[slot].Car is not { } car)
                continue;
            _grid[slot] = place;
            car.PlaceAt(starts[place]);
        }
    }

    private void ApplyRacer(ClientSidePlayer player, MatchRacerState racer)
    {
        if (player.Car is not { HasLeftRace: false } old)
            return;

        var slot = player.Index;
        var modifiers = racer.Out ? CarModifiers.None : racer.Modifiers ?? CarModifiers.None;

        if (_carRevisions[slot] == racer.CarRevision)
        {
            old.SetModifiers(modifiers);
            old.Undead = IsUndead(slot);
            ApplyHalt(old, slot);
            Highlight(old, slot, created: false);

            return;
        }

        _carRevisions[slot] = racer.CarRevision;
        var car = new BackendCar(
            player.Info.Dressed(racer.Car ?? player.Info.CarName, racer.Paint ?? player.Info.Livery),
            slot,
            old.Position.X,
            old.Position.Z
        );
        car.SetModifiers(modifiers);
        car.TakeOver(old, racer.Repaired);
        car.Undead = IsUndead(slot);
        ApplyHalt(car, slot);

        if (racer.Repaired)
        {
            _wasWasted[slot] = false;
            _respawnTicks[slot] = 0;
            ClearDamage(slot);
        }
        else
            _damage[slot] = car.CarPhysics.DamagePoints;

        Highlight(car, slot, created: true);
        player.Car = car;
    }

    private void ApplyHalt(BackendCar car, int slot)
        => car.CarPhysics.Halted = State is { } state
                                   && (state.Phase == MatchPhase.Finished
                                       || (uint)slot < (uint)state.Racers.Length
                                       && state.Racers[slot].HeldSeconds > 0);

    private void Highlight(BackendCar car, int slot, bool created)
    {
        var bit = 1 << slot;
        var shown = !created && (_highlighted & bit) != 0;

        if (HighlightFor(slot) is { } color)
        {
            _highlighted |= bit;

            if (shown)
                return;
            car.Cosmetics = CarLivery.Highlight(car.Cosmetics, color);
        }
        else
        {
            _highlighted &= ~bit;

            if (!shown)
                return;
            // The same dress as before, so the highlight leaves nothing behind.
            car.Cosmetics = Util.CarCosmetics.Normalize(car.Player.Cosmetics);
        }

        if (!created)
            ClientCallbacks.GetClientCarCallbacks(car).RefreshCosmetics();
    }

    public override void GameTick()
    {
        base.GameTick();

        if (State is not { } state)
            return;

        switch (state.Phase)
        {
            case MatchPhase.InProgress:
                _physics.GameTick();
                // A span, because enumerating the collection itself costs more than the loop.
                ReadOnlySpan<ClientSidePlayer> players = Players;
                foreach (var player in players)
                    if (player.Car is { } car)
                        TickCar(player, car);

                foreach (var (first, second) in _physics.Contacts)
                    if (StateOf(first) is { Out: false } && StateOf(second) is { Out: false })
                        OnLocalContact(first, second);
                UpdateHud(state);

                break;
            case MatchPhase.Finished:
                _physics.GameTick();

                break;
        }
    }

    /// <summary>Whether the server side has any use for this contact. Touching cars repeat it many times a second.</summary>
    public virtual bool ReportsContact(int first, int second) => false;

    /// <summary>The server side counts stunts.</summary>
    public virtual bool ReportsStunts => false;

    private void OnLocalContact(int first, int second)
    {
        if (ReportsContact(first, second))
            Report(new MatchContactReport(first, second));
    }

    private void TickCar(ClientSidePlayer player, BackendCar car)
    {
        var slot = player.Index;
        var local = IsLocallySimulated(player);

        if (car.HasLeftRace || StateOf(slot) is not { } racer)
            return;

        if (racer.HeldSeconds > 0)
        {
            // Held at the start: physics freezes the car in place, and the speed it built up is dropped so it
            // does not leave at full throttle the moment it is let go.
            car.CarPhysics.Halted = true;
            car.CarPhysics.Speed = 0;
            car.CarPhysics.Mxz = 0;
            car.CarPhysics.Cxz = 0;

            return;
        }

        if (racer.Out)
        {
            // Physics turns this into a proper wreck over the next ticks.
            if (local && !car.Wasted)
                car.CarPhysics.DamagePoints = Math.Max(car.CarPhysics.DamagePoints, car.Stats.Maxmag);

            return;
        }

        if (FixHoopsEnabled && !car.Wasted && (local || !SuppressRemoteSimulation))
            FixHoopHelper.HandleFixHoops(CurrentStage, car);

        if (!local)
            return;

        TickDamage(slot, car);
        TickWasted(slot, car, racer);

        // A bot steers by checkpoints even where they do not count.
        if (!car.Wasted
            && (Racing && Races(slot) || player.Info.IsBot)
            && CheckPointHelper.HandleCheckPoint(CurrentStage, car)
            && Racing
            && Races(slot))
            Report(new MatchCheckpointReport(slot, car.CurrentCheckpoint, car.CurrentLap));

        var stunt = car.CarPhysics.LatestStunt;

        if (!ReportsStunts || stunt.Sequence == _stunts[slot])
            return;
        _stunts[slot] = stunt.Sequence;
        if ((int)stunt.Powerup > 0)
            Report(new MatchStuntReport(slot, (int)stunt.Powerup));
    }

    private void TickDamage(int slot, BackendCar car)
    {
        var damage = car.CarPhysics.DamagePoints;
        var source = car.CarPhysics.LastDamageFrom;

        if (damage > _damage[slot] && source != slot && (uint)source < (uint)Players.Count)
            _damageBy[slot, source] += damage - _damage[slot];
        // A repair wipes the slate for whoever caused the damage, too.
        else if (damage == 0 && _damage[slot] > 0)
            ClearDamage(slot);

        _damage[slot] = damage;
    }

    private void ClearDamage(int slot)
    {
        _damage[slot] = 0;
        for (var i = 0; i < Players.Count; i++)
            _damageBy[slot, i] = 0;
    }

    private void TickWasted(int slot, BackendCar car, MatchRacerState racer)
    {
        if (!car.Wasted)
        {
            _wasWasted[slot] = false;
            _respawnTicks[slot] = 0;

            return;
        }

        if (!_wasWasted[slot])
        {
            _wasWasted[slot] = true;
            var damageBy = new int[Players.Count];
            for (var i = 0; i < damageBy.Length; i++)
                damageBy[i] = _damageBy[slot, i];
            Report(new MatchWastedReport(slot, car.CarPhysics.LastDamageFrom, damageBy));

            return;
        }

        if (racer.RespawnSeconds < 0 || ++_respawnTicks[slot] < RespawnTicks(racer))
            return;

        _respawnTicks[slot] = 0;
        ClearDamage(slot);
        car.RespawnInPlace();
        // In a race the car goes on from where it stopped.
        if (!Racing)
            car.PlaceAt(SpawnPicker.Pick(CurrentStage, Players, car));
    }

    private static int RespawnTicks(MatchRacerState racer)
        => Math.Max(1, (int)Math.Ceiling(racer.RespawnSeconds * Physics.TargetTps));

    private void UpdateHud(MatchState state)
    {
        // Checkpoints say nothing about the place of somebody who does not race.
        if (Racing && Players.All(player => Races(player.Index)))
            CheckPointHelper.CalculatePositions(CurrentStage, Players);
        else
            foreach (var player in Players)
                if (player.Car is { } car && StateOf(player.Index) is { } racer)
                    car.Placement = racer.Place;

        HudState.RacerFrags.Clear();
        if (ShowsScores)
            foreach (var racer in state.Racers)
                HudState.RacerFrags.Add(racer.Score);

        HudState.TotalRacers = Players.Count;
        HudState.TotalLaps = Racing ? CurrentStage.Nlaps : 0;
        HudState.RespawnSeconds = -1;

        if (ClientPlayer is not { Car: { } own } client)
            return;

        HudState.Position = own.Placement + 1;
        HudState.Lap = CheckpointsEnabled ? Math.Min(own.CurrentLap + 1, CurrentStage.Nlaps) : 0;
        if (own.Wasted && Own is { Out: false, RespawnSeconds: >= 0 } waiting)
            HudState.RespawnSeconds = Math.Max(
                1,
                (int)Math.Ceiling((RespawnTicks(waiting) - _respawnTicks[client.Index]) / (double)Physics.TargetTps)
            );
        UpdateHudAndSounds(own);
    }

    private void Finish(MatchState state)
    {
        if (_finished)
            return;
        _finished = true;
        HudState.RespawnSeconds = -1;
        foreach (var player in Players)
            if (player.Car is { } car)
                car.CarPhysics.Halted = true;

        var won = ClientPlayer is { } client && state.Winners.Contains(client.Index);
        HudState.StateText = state.Result;
        HudState.ClientWon = won;
        HudState.ClientLost = ClientPlayer is not null && !won;
        HudState.ResultTitle = ClientPlayer is null ? "RACE OVER!" : won ? "YOU WON!" : "YOU LOST!";
        HudState.StateTextEndsAt = null;
        HudState.StatusMessage = null;
        HudState.StuntMessage = null;
        HudState.Finished = true;
    }
}
