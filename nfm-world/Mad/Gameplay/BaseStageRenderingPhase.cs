using NFMWorld.Audio;
using NFMWorld.DriverInterface;
using NFMWorld.DriverInterface.DriverInterface;
using NFMWorldLibrary;
using NFMWorldLibrary.Backend;
using NFMWorldLibrary.Util;

namespace NFMWorld.Gameplay;

public abstract class BaseStageRenderingPhase : BasePhase
{
    protected int? FovOverride = null;

    public static bool DebugDisplay =
#if DEBUG
            true
#else
            false
#endif
        ;

    public PerspectiveCamera Camera = new();

    public Camera[] LightCameras =
    [
        new OrthoLightCamera { Width = 3000, Height = 3000 },
        new OrthoLightCamera { Width = 16384, Height = 16384 },
        new OrthoLightCamera { Width = 65536, Height = 65536 }
    ];

    public ClientStage? CurrentStage;

    private IRadicalMusic? _stageMusic;
    private CancellationTokenSource? _stageCancellation;
    private MusicRequest? _musicRequest;
    private bool _disposed;
    private bool _active;

    public string? StageName;
    public ObservableUnlimitedArray<BackendCar> CarsInRace { get; protected set; } = [];
    protected IRadicalMusic? StageMusic => _stageMusic;
    protected bool IsStageLoading { get; private set; }

    private sealed class MusicRequest(BaseStageRenderingPhase owner)
    {
        public BaseStageRenderingPhase Owner = owner;
    }

    // please don't pass null stage names except for stage select
    protected BaseStageRenderingPhase(
        string? stageName = null,
        BaseStageRenderingPhase? stageSource = null,
        StageLoader? stageData = null
    )
    {
        StageName = stageName;

        // Re-entering an overlay resumes the same stage and pending loads.
        if (stageSource != null)
            TakeStageFrom(stageSource, takeMusic: stageSource is not StageSelectionPhase);
        else if (StageName != null && stageData != null)
            BeginStageLoad(StageName, stageData: stageData);
        else if (StageName != null)
            LoadStage(StageName);
    }

    internal void TakeStageFrom(BaseStageRenderingPhase source, bool takeMusic = true)
    {
        if (CurrentStage != null || source.CurrentStage == null || source.StageName != StageName)
            throw new InvalidOperationException("Stage handoff requires an empty destination and the same loaded stage.");

        CurrentStage = source.CurrentStage;

        if (takeMusic)
        {
            _stageMusic = source._stageMusic;
            source._stageMusic = null;
            _musicRequest = source._musicRequest;
            if (_musicRequest is not null)
                _musicRequest.Owner = this;
            source._musicRequest = null;
        }

        Camera = source.Camera;
        Camera.Fov = PerspectiveCamera.DefaultFov;
        LightCameras = source.LightCameras;
        source.CurrentStage = null;

        CurrentStage.SetCars(CarsInRace);
        CurrentStage.FadeFromOverride = null;
        CurrentStage.CarSoundsEnabled = true;
    }

    public override void Enter()
    {
        _active = true;
        base.Enter();

        Camera.Width = GameSparker.Game.Window.Width;
        Camera.Height = GameSparker.Game.Window.Height;
        CurrentStage?.Renderer.Activate();

        // Resume stage music that was paused by Exit().
        if (_stageMusic != null && !ReferenceEquals(GameSparker.CurrentMusic, _stageMusic))
            GameSparker.CurrentMusic = _stageMusic;
    }

    public override void Exit() => ExitStage(keepMusicPlaying: false);

    protected void ExitStage(bool keepMusicPlaying)
    {
        _active = false;
        base.Exit();

        CurrentStage?.StopSounds();
        IBackend.Backend.StopAllSounds();

        // Pause music while this phase is not displayed (buried in the stack).
        // Music is resumed in Enter() and unloaded in Dispose().
        if (!keepMusicPlaying && _stageMusic != null && ReferenceEquals(GameSparker.CurrentMusic, _stageMusic))
            GameSparker.CurrentMusic = null;
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);

        if (disposing)
        {
            _disposed = true;
            UnloadStage();
            UnloadStageMusic();
        }
    }

    protected void UnloadStage()
    {
        _stageCancellation?.Cancel();
        _stageCancellation?.Dispose();
        _stageCancellation = null;
        IsStageLoading = false;
        CurrentStage?.Dispose();
        CurrentStage = null;
    }

    protected void UnloadStageMusic()
    {
        _musicRequest = null;
        if (_stageMusic != null && ReferenceEquals(GameSparker.CurrentMusic, _stageMusic))
            GameSparker.CurrentMusic = null;
        _stageMusic?.Dispose();
        _stageMusic = null;
    }

    protected virtual void LoadStage(string stageName, bool loadMusic = true, bool reloadIfLoaded = false)
    {
        BeginStageLoad(stageName, loadMusic, reloadIfLoaded);
    }

    protected void BeginStageLoad(
        string stageName,
        bool loadMusic = true,
        bool reloadIfLoaded = false,
        StageLoader? stageData = null
    )
    {
        _stageCancellation?.Cancel();
        _stageCancellation?.Dispose();
        _stageCancellation = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        StageName = stageName;
        IsStageLoading = true;
        _ = CompleteStageLoadAsync(stageName, loadMusic, reloadIfLoaded, stageData, _stageCancellation.Token);
    }

    private async Task CompleteStageLoadAsync(
        string stageName,
        bool loadMusic,
        bool reloadIfLoaded,
        StageLoader? stageData,
        CancellationToken token
    )
    {
        ClientStage? next = null;

        try
        {
            next = await ClientStage.CreateAsync(stageName, CarsInRace, Camera, LightCameras, token, stageData);
            await LoadingWork.NextFrame;
            token.ThrowIfCancellationRequested();

            if (_disposed)
            {
                next.Dispose();

                return;
            }

            OnStageReplacing();
            CurrentStage?.Dispose();
            CurrentStage = next;
            CurrentStage.Adopt();
            next = null;
            IsStageLoading = false;
            if (_active)
                CurrentStage.Renderer.Activate();
            OnStageLoaded();
            if (loadMusic)
                LoadStageMusic(reloadIfLoaded: reloadIfLoaded);
        }
        catch (OperationCanceledException)
        {
            await LoadingWork.NextFrame;
            next?.Dispose();
        }
        catch (Exception ex)
        {
            await LoadingWork.NextFrame;
            next?.Dispose();

            if (token.IsCancellationRequested || _disposed)
                return;
            IsStageLoading = false;
            Logging.Error($"Could not load stage '{stageName}': {ex.Message}\n{ex.StackTrace}");
            OnStageLoadFailed(ex);
        }
    }

    protected virtual void OnStageLoaded()
    {
    }

    protected virtual void OnStageReplacing()
    {
    }

    protected virtual void OnStageLoadFailed(Exception error)
        => GameSparker.MessageWindow.ShowMessage("Could not load stage", error.Message);

#if NFMW_PREVIEW
    // The preview plays nothing, so no decoder is linked: see NullAudio.
    protected virtual (string Path, double Tempo, double Frequency, MusicLoop? Loop)? GetMusicTrack() => null;

    protected virtual void LoadStageMusic(bool reloadIfLoaded = false)
    {
    }
#else
    protected virtual (string Path, double Tempo, double Frequency, MusicLoop? Loop)? GetMusicTrack()
        => MusicLoader.GetStageTrack(CurrentStage);

    protected virtual void LoadStageMusic(bool reloadIfLoaded = false)
    {
        if (!reloadIfLoaded && (_stageMusic is not null || _musicRequest is not null))
            return;
        _musicRequest = null;

        if (GetMusicTrack() is not { } track)
        {
            UnloadStageMusic();

            return;
        }

        var request = _musicRequest = new MusicRequest(this);
        _ = CompleteMusicLoadAsync(request, track, GetPackagedMusicAsync(track.Path["data/music/".Length..]));
    }

    /// <summary>The bytes of a soundtrack the stage carries itself, or null to read it from the game's music.</summary>
    protected virtual Task<byte[]?> GetPackagedMusicAsync(string path)
        => Task.FromResult(CurrentStage?.Backend.StageLoader.EmbeddedMusic?.GetValueOrDefault(path));

    private static async Task CompleteMusicLoadAsync(
        MusicRequest request,
        (string Path, double Tempo, double Frequency, MusicLoop? Loop) track,
        Task<byte[]?> packaged
    )
    {
        IRadicalMusic? music = null;

        try
        {
            var embedded = await packaged;

            if (request.Owner._disposed || !ReferenceEquals(request.Owner._musicRequest, request))
                return;

            music = await MusicLoader.LoadAsync(track.Path, track.Tempo, embedded, track.Loop);
            await LoadingWork.NextFrame;
            var owner = request.Owner;

            if (owner._disposed || !ReferenceEquals(owner._musicRequest, request))
            {
                music.Dispose();

                return;
            }

            music.SetFreqMultiplier(track.Frequency);
            var previous = owner._stageMusic;
            owner._stageMusic = music;
            owner._musicRequest = null;
            if (owner._active)
                GameSparker.CurrentMusic = music;
            previous?.Dispose();
        }
        catch (Exception ex)
        {
            await LoadingWork.NextFrame;
            music?.Dispose();
            var owner = request.Owner;
            if (ReferenceEquals(owner._musicRequest, request))
                owner._musicRequest = null;
            Logging.Error($"Could not load music '{track.Path}': {ex.Message}");
        }
    }
#endif

    public CarVisual GetCarVisual(int index)
    {
        return CurrentStage!.GetCarVisual(index);
    }

    public CarVisual GetCarVisual(BackendCar car)
    {
        return CurrentStage!.GetCarVisual(car);
    }

    public override void KeyPressed(Key key, bool imguiWantsKeyboard, in Keys keys)
    {
        base.KeyPressed(key, imguiWantsKeyboard, keys);

        if (imguiWantsKeyboard)
            return;
    }

    public override void KeyReleased(Key key, bool imguiWantsKeyboard, in Keys keys)
    {
        base.KeyReleased(key, imguiWantsKeyboard, keys);
    }

    public override void WindowSizeChanged(int width, int height)
    {
        base.WindowSizeChanged(width, height);

        G.Scale = 1280f / width;

        Camera.Width = width;
        Camera.Height = height;
    }

    public override void BeginGameTick()
    {
        CurrentStage?.OnBeforeGameTick();
        base.BeginGameTick();
    }

    public override void GameTick()
    {
        base.GameTick();
        CurrentStage?.GameTick();
    }

    public override void Render(NFMWorld.Graphics.ICommandBuffer cb, float alpha)
    {
        base.Render(cb, alpha);

        if (CurrentStage == null)
            return;

        var center = Interp.Interpolation.InterpolateCoord(Camera.Position, Camera.PreviousState.Position, alpha);

        foreach (var lightCamera in LightCameras)
        {
            lightCamera.Position = center - Vector3.UnitY * 5000;
            lightCamera.LookAt = center;
            lightCamera.Up = Vector3.UnitX;
        }

        Camera.Fov = FovOverride ?? Camera.Fov;

        CurrentStage.Render(cb, alpha, useShadowMapping: true);
        RenderUnderwaterOverlay();

        // Shadow-cascade debug overlay (r_debugdisplay). Restored off the back of the migration onto
        // ICommandBuffer + IGraphicsDevice.ReadTexture - see ShadowMapDebugView for why it is a
        // throttled CPU readback rather than the old SpriteBatch blit.
        if (DebugDisplay)
            ShadowMapDebugView.Capture(cb);
    }

    private void RenderUnderwaterOverlay()
    {
        if (CurrentStage?.Backend.StageLoader is not { } loader
            || loader.WaterY is not { } water
            || Camera.Position.Y <= water)
            return;

        var depth = Math.Clamp((Camera.Position.Y - water) / 320f, 0f, 1f);
        var shallow = loader.ShallowWater ?? StageLoader.DefaultShallowWater;
        var deep = loader.DeepWater ?? StageLoader.DefaultDeepWater;
        var alpha = (byte)Math.Clamp(64f + depth * 110f, 0f, 200f);

        var top = new Color(
            (int)(deep.R * 0.55f + shallow.R * 0.45f),
            (int)(deep.G * 0.55f + shallow.G * 0.45f),
            (int)(deep.B * 0.55f + shallow.B * 0.45f),
            (int)(alpha * 0.72f)
        );
        var bottom = new Color(
            (int)(deep.R * 0.78f + shallow.R * 0.22f),
            (int)(deep.G * 0.78f + shallow.G * 0.22f),
            (int)(deep.B * 0.78f + shallow.B * 0.22f),
            alpha
        );

        var width = Math.Max(1, (int)G.Viewport.X);
        var height = Math.Max(1, (int)G.Viewport.Y);
        G.SaveState();
        G.SetLinearGradient(0, 0, width, height, [top, bottom], null);
        G.FillRect(0, 0, width, height);
        G.RestoreState();
        G.SetColor(new Color(255, 255, 255, 255));
    }

    public override void RenderImgui()
    {
        base.RenderImgui();

        if (DebugDisplay)
            ShadowMapDebugView.DrawImgui();
    }
}
