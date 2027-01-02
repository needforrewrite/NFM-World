using NFMWorld.DriverInterface;
using NFMWorld.UI.Routes;
using NFMWorldLibrary.Backend;
using NFMWorldLibrary.Files;

namespace NFMWorld.Gameplay;

/// <summary>Plays a recorded online race back, from the view of any racer in it.</summary>
public sealed class RaceReplayViewerPhase : ReplayPlaybackPhase
{
    private readonly RaceReplayPlayback? _playback;

    /// <summary>The next hit of each racer, crash sound and broken piece while playing forwards.</summary>
    private readonly int[] _nextHit = [];
    private int _nextCrash;
    private int _nextPiece;

    private int _shown = -1;
    private int _watched = -1;

    protected override BackendCar? WatchedCar => _playback is { Racers.Count: > 0 } playback
                                                 && _watched >= 0
                                                 && _watched < playback.Racers.Count
        ? playback.Racers[_watched].Car
        : null;

    protected override Action<int>? Watch => index => _watched = index;

    protected override string PresenceMode => "Watching a race replay";

    public RaceReplayViewerPhase(RaceReplay replay, Action? onBack = null) : base(onBack)
    {
        StageName = replay.Header.Stage;

        try
        {
            _playback = new RaceReplayPlayback(replay);
        }
        catch (Exception ex)
        {
            SetMissing($"This race replay could not be opened: {ex.Message}");

            return;
        }

        TotalFrames = _playback.Ticks;
        _nextHit = new int[_playback.Racers.Count];

        for (var i = 0; i < _playback.Racers.Count; i++)
        {
            var racer = _playback.Racers[i];
            CarsInRace.Add(racer.Car);
            if (racer.IsLocal)
                _watched = i;
        }

        if (_watched < 0)
        {
            var firstVisible = -1;

            for (var i = 0; i < _playback.Racers.Count; i++)
            {
                if (_playback.Racers[i].IsFake)
                    continue;

                firstVisible = i;

                break;
            }

            _watched = firstVisible >= 0 ? firstVisible : 0;
        }

        // A published stage is downloaded again if it is no longer cached.
        BeginStageLoad(StageName, stageData: replay.Body.Stage);
    }

    protected override void ShowFrame(int frame, bool seek)
    {
        if (_playback is not { } playback || CurrentStage is not { } stage)
            return;

        if (seek)
            Seek(playback, stage, frame);
        else
            Advance(playback, stage, frame);

        playback.Apply(frame, stage.Backend);
        _shown = frame;
    }

    private void Advance(RaceReplayPlayback playback, ClientStage stage, int frame)
    {
        for (var i = 0; i < playback.Racers.Count; i++)
        {
            var racer = playback.Racers[i];
            if (racer.SelectCar(frame))
                CarsInRace[i] = racer.Car;
            for (ref var next = ref _nextHit[i]; next < racer.Damage.Length && racer.Damage[next].Tick <= frame; next++)
                RaceReplayPlayback.Hit(racer, racer.Damage[next]);
        }

        for (; _nextCrash < playback.Crashes.Length && playback.Crashes[_nextCrash].Tick <= frame; _nextCrash++)
            playback.Crash(playback.Crashes[_nextCrash]);
        for (; _nextPiece < playback.Pieces.Length && playback.Pieces[_nextPiece].Tick <= frame; _nextPiece++)
            stage.Backend.ApplyPieceState(playback.Pieces[_nextPiece].State);
    }

    /// <summary>Damage only adds up, so whatever changed between the two frames is redone from the start.</summary>
    private void Seek(RaceReplayPlayback playback, ClientStage stage, int frame)
    {
        for (var i = 0; i < playback.Racers.Count; i++)
        {
            var racer = playback.Racers[i];
            var swapped = racer.SelectCar(frame);
            if (swapped)
                CarsInRace[i] = racer.Car;
            var visual = stage.GetCarVisual(racer.Car);
            var hits = CountUntil(racer.Damage, static hit => hit.Tick, frame);

            if (swapped
                || hits != _nextHit[i]
                || (_shown >= 0
                    && (racer.DamageAt(frame) < racer.DamageAt(_shown) || racer.WastedAt(frame) != racer.WastedAt(_shown))))
            {
                var first = hits;
                while (first > 0 && racer.Damage[first - 1].Kind != RaceReplayDamageKind.Repair)
                    first--;
                visual.Rebuild(() =>
                    {
                        for (var hit = first; hit < hits; hit++)
                        {
                            // A dent points the way the car was facing.
                            visual.RotationWithoutInterpolation = racer.RotationAt(racer.Damage[hit].Tick);
                            RaceReplayPlayback.Hit(racer, racer.Damage[hit]);
                        }
                    }
                );
                _nextHit[i] = hits;
            }

            visual.SnapPresentation = true;
        }

        _nextCrash = CountUntil(playback.Crashes, static crash => crash.Tick, frame);
        var pieces = CountUntil(playback.Pieces, static piece => piece.Tick, frame);

        if (pieces < _nextPiece)
        {
            stage.Backend.ResetDestruction();
            _nextPiece = 0;
        }

        for (; _nextPiece < pieces; _nextPiece++)
            stage.Backend.ApplyPieceState(playback.Pieces[_nextPiece].State, shatter: false);
    }

    /// <summary>How many of these, which are in order, happened up to and including this tick.</summary>
    private static int CountUntil<T>(T[] events, Func<T, int> tickOf, int tick)
    {
        var (low, high) = (0, events.Length);

        while (low < high)
        {
            var middle = (low + high) / 2;
            if (tickOf(events[middle]) <= tick)
                low = middle + 1;
            else
                high = middle;
        }

        return low;
    }

    public override void GameTick()
    {
        base.GameTick();
        UpdateRacers();
    }

    private void UpdateRacers()
    {
        if (_playback is null || CurrentStage is null)
            return;
        var laps = CurrentStage.Backend.Nlaps;
        var racers = _playback.Racers
            .Select((racer, index) => (racer, index))
            .Where(entry => !entry.racer.IsFake)
            .OrderBy(entry => entry.racer.Car.Placement)
            .Select(entry =>
                {
                    var car = entry.racer.Car;
                    var damage = car.Stats.Maxmag > 0 ? 100L * car.CarPhysics.DamagePoints / car.Stats.Maxmag : 0;

                    return new ReplayRacer(
                        entry.index,
                        entry.racer.Player,
                        laps > 0 ? $"{Math.Min(car.CurrentLap + 1, laps)}/{laps}" : "",
                        (int)Math.Clamp(damage, 0, 100),
                        car.Wasted,
                        entry.index == _watched
                    );
                }
            )
            .ToArray();
        if (!racers.AsSpan().SequenceEqual(State.Racers.Value))
            State.Racers.Value = racers;
    }

    public override void KeyPressed(Key key, bool imguiWantsKeyboard, in Keys keys)
    {
        base.KeyPressed(key, imguiWantsKeyboard, keys);

        if (imguiWantsKeyboard || key is not (Key.Up or Key.Down) || State.Racers.Value is not { Length: > 0 } racers)
            return;
        var row = Array.FindIndex(racers, static racer => racer.Watched) + (key == Key.Up ? -1 : 1);
        _watched = racers[(row + racers.Length) % racers.Length].Index;
    }
}
