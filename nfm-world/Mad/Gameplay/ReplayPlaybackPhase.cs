using NFMWorld.Discord;
using NFMWorld.DriverInterface;
using NFMWorld.Reactor;
using NFMWorld.UI.Routes;
using NFMWorldLibrary;
using NFMWorldLibrary.Backend;

namespace NFMWorld.Gameplay;

/// <summary>
/// The player for any recording: play, pause, seek, speed and cameras. What a frame looks like is
/// the derived phase's business.
/// </summary>
public abstract class ReplayPlaybackPhase(Action? onBack) : BaseStageRenderingPhase
{
    /// <summary>The client tick rate the frames were recorded at.</summary>
    private const double TicksPerSecond = 63.0;

    protected readonly ReplayViewState State = new();
    private readonly RaceCameraDirector _cameraDirector = new();
    private readonly Action _back = onBack ?? GameSparker.PopPhase;

    private int _totalFrames;
    private int _frame;
    private bool _playing;
    private double _speed = 1;
    private double _accumulator;

    protected int TotalFrames
    {
        get => _totalFrames;
        set
        {
            _totalFrames = value;
            State.TotalFrames.Value = value;
        }
    }

    /// <summary>The car the cameras follow.</summary>
    protected abstract BackendCar? WatchedCar { get; }

    /// <param name="seek">False when this is simply the frame after the last one.</param>
    protected abstract void ShowFrame(int frame, bool seek);

    /// <summary>Chooses the car to watch, where there is more than one.</summary>
    protected virtual Action<int>? Watch => null;

    protected virtual string PresenceMode => "Replay";

    public override DiscordPresence? Presence
    {
        get
        {
            var stageId = StageName ?? CurrentStage?.Backend.Path ?? "";
            var stageName = DiscordPresenceBuilder.StageName(this);

            return DiscordPresenceBuilder.Stage(
                $"replay:{PresenceMode}:{stageId}",
                stageName,
                PresenceMode,
                stageId,
                stageName
            );
        }
    }

    private bool Ready => !State.MissingContent.Value && CurrentStage is not null && _totalFrames > 0;

    protected override void OnStageLoaded()
    {
        if (State.MissingContent.Value)
            return;
        CurrentStage!.SetCars(CarsInRace);
        ApplyFrame(0, seek: true);
        SetPlaying(true);
    }

    protected override void OnStageLoadFailed(Exception error)
        => SetMissing($"This recording's stage could not be loaded: {error.Message}");

    protected void SetMissing(string message)
    {
        State.MissingContent.Value = true;
        State.Info.Value = message;
    }

    public override Node? BuildUi() => ReplayView.Build(
        State,
        new ReplayView.Actions(
            TogglePlay: TogglePlay,
            Restart: Restart,
            Step: Step,
            Seek: Seek,
            SetSpeed: SetSpeed,
            CycleCamera: () => _cameraDirector.CycleViewMode(),
            Back: _back,
            Watch: Watch
        )
    );

    private void SetPlaying(bool playing)
    {
        _playing = playing;
        _accumulator = 0;
        State.Playing.Value = playing;
    }

    private void TogglePlay()
    {
        if (!Ready)
            return;

        if (!_playing && _frame >= _totalFrames - 1)
            ApplyFrame(0, seek: true);
        SetPlaying(!_playing);
    }

    private void Restart()
    {
        if (!Ready)
            return;

        ApplyFrame(0, seek: true);
        SetPlaying(true);
    }

    private void Step(int delta)
    {
        if (!Ready)
            return;

        SetPlaying(false);
        Seek(_frame + delta);
    }

    private void Seek(double frame)
    {
        if (!Ready)
            return;

        _accumulator = 0;
        ApplyFrame((int)Math.Clamp(frame, 0, _totalFrames - 1), seek: true);
        if (_frame >= _totalFrames - 1)
            SetPlaying(false);

        // A seek jumps the camera; swallowing the smoothing from the old frame keeps it from
        // dragging the view across the course for the next second.
        CurrentStage?.OnBeforeGameTick();
    }

    private void SetSpeed(double speed)
    {
        _speed = speed;
        State.Speed.Value = speed;
    }

    private void ApplyFrame(int frame, bool seek)
    {
        ShowFrame(frame, seek);
        _frame = frame;
        State.Frame.Value = frame;
        State.TimeText.Value = FormatTime(frame / TicksPerSecond);
    }

    private static string FormatTime(double seconds)
    {
        var minutes = (int)(seconds / 60);
        var rest = seconds - minutes * 60;

        return $"{minutes}:{rest:00.000}";
    }

    public override void GameTick()
    {
        if (CurrentStage is null || State.MissingContent.Value)
            return;

        if (_playing && _totalFrames > 0)
        {
            _accumulator += _speed;

            while (_accumulator >= 1)
            {
                _accumulator -= 1;

                if (_frame >= _totalFrames - 1)
                {
                    SetPlaying(false);

                    break;
                }

                ApplyFrame(_frame + 1, seek: false);
            }
        }

        if (WatchedCar is { } car)
            _cameraDirector.Update(Camera, car, stage: CurrentStage.Backend);

        base.GameTick();
    }

    public override void KeyPressed(Key key, bool imguiWantsKeyboard, in Keys keys)
    {
        base.KeyPressed(key, imguiWantsKeyboard, keys);

        if (imguiWantsKeyboard)
            return;

        switch (key)
        {
            case Key.Space:
                TogglePlay();

                break;
            case Key.Home:
                Seek(0);

                break;
            case Key.End:
                Seek(_totalFrames - 1);

                break;
            case Key.Left:
                Seek(_frame - 10);

                break;
            case Key.Right:
                Seek(_frame + 10);

                break;
            case Key.Oemcomma:
                Step(-1);

                break;
            case Key.OemPeriod:
                Step(1);

                break;
            case Key.C:
                _cameraDirector.CycleViewMode();

                break;
            case Key.D1:
                SetSpeed(1);

                break;
            case Key.D2:
                SetSpeed(2);

                break;
            case Key.D3:
                SetSpeed(4);

                break;
            case Key.D4:
                SetSpeed(0.5);

                break;
            case Key.Escape:
                _back();

                break;
        }
    }
}
