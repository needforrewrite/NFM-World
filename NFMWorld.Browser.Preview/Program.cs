// The asset-preview head's entry point. Same shape as NFMWorld.Browser's: the head brings the game
// up and returns to JavaScript, which drives one frame per requestAnimationFrame through Tick.
//
// What it leaves out is the point: no music archive, no audio, no plugins, no ImGui, no menus, and
// WebGPU is the only renderer. The page falls back to the full build when the browser has no WebGPU.


using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.JavaScript;
using NFMWorld.Gameplay;
using NFMWorld.Graphics;
using NFMWorld.Platform;
using NFMWorld.Platform.WebGPU;
using NFMWorldLibrary;

namespace NFMWorld.Browser.Preview;

public static partial class Program
{
    private static WorldGame? _game;
    private static Stopwatch? _clock;
    private static (int Width, int Height) _bootSize = (1280, 720);
    private static ArchivePreviewRequest? _preview;
    private static ArchivePreviewRequest? _next;
    private static bool _frameFailureLogged;
    private static bool _thumbnailMode;
    private static byte[]? _previewSource;
    private static bool _thumbnailEditor;

    /// <summary>Mounts the data archive. The page fetched it; a browser has no install directory.</summary>
    [JSExport]
    public static void MountAssets(byte[] zip) => BrowserBoot.Mount(zip);

    /// <summary>The page's size in CSS pixels, before <see cref="Main"/>: the window is created at it.</summary>
    [JSExport]
    public static void SetBootSize(int width, int height)
    {
        if (width > 0 && height > 0)
            _bootSize = (width, height);
    }

    /// <summary>
    /// The archive's thumbnail capture and editor modes: the page keeps ticking the phase and
    /// reads the frame count and layout back out.
    /// </summary>
    [JSExport]
    public static void SetThumbnailMode(bool enabled) => _thumbnailMode = enabled;

    [JSExport]
    public static void SetPreviewSource(byte[] source, bool thumbnailEditor)
    {
        _previewSource = source;
        _thumbnailEditor = thumbnailEditor;
    }

    [JSExport]
    public static void MoveThumbnailCamera(float forward, float strafe, float rise, float dx, float dy, float elapsed, bool boost)
        => (GameSparker.Phases.Root as ArchivePreviewPhase)
            ?.MoveThumbnailCamera(forward, strafe, rise, dx, dy, elapsed, boost);

    [JSExport]
    public static void ResetThumbnailCamera()
        => (GameSparker.Phases.Root as ArchivePreviewPhase)?.ResetThumbnailCamera();

    [JSExport]
    public static int ThumbnailStatus()
        => GameSparker.Phases.Root is ArchivePreviewPhase preview
            ? preview.ThumbnailFailed ? -1 : preview.ThumbnailReady ? 1 : 0
            : 0;

    [JSExport]
    public static string ThumbnailLayout()
        => (GameSparker.Phases.Root as ArchivePreviewPhase)?.ThumbnailLayout() ?? "[]";

    [JSExport]
    public static bool PreviewFailed()
        => GameSparker.Phases.Root is ArchivePreviewPhase preview && preview.Failed;

    /// <summary>The asset to show. Called immediately before <see cref="Main"/>, which takes no arguments.</summary>
    [JSExport]
    public static void SetPreview(string? mode, string? hash, string? archiveUrl, string? replayId = null, string? item = null)
    {
        _preview = ArchivePreviewRequest.Parse(mode, hash, archiveUrl, replayId, item);
        if (_preview is not null)
            _preview = _preview with { Thumbnail = _thumbnailMode };
    }

    /// <summary>
    /// Points the running preview at another upload: only the radpack is loaded again, the runtime,
    /// the device and the compiled pipelines survive. Applied at the start of the next frame.
    /// </summary>
    [JSExport]
    public static void SetPreviewAsset(
        string? mode,
        string? hash,
        string? archiveUrl,
        string? replayId = null,
        string? item = null
    )
    {
        if (_game is not null && ArchivePreviewRequest.Parse(mode, hash, archiveUrl, replayId, item) is { } request)
            _next = request with { Thumbnail = _thumbnailMode };
    }

    [JSExport]
    public static void Main()
    {
        // Everything native is statically linked; a non-zero handle lets the P/Invoke fall through
        // to the build-time table. See NFMWorld.Browser.
        NativeLibrary.SetDllImportResolver(typeof(Program).Assembly, (_, _, _) => IntPtr.Zero);

        try
        {
            if (_preview is null)

                throw new InvalidOperationException("No asset was requested.");

            GraphicsDiagnostics.Warning = message => Logging.Info(message);
            ArchivePreviewPhase.Downloader = PreviewFetch.DownloadAsync;

            // The page imported the device before boot: adapter and device requests answer through
            // promises, which a synchronous boot never runs.
            NFMWorld.UI.SettingsMenu.BrowserWebGpuAvailable = true;

            var device = WgpuNativeContext.AcquireDevice();

            if (device == 0)

                throw new InvalidOperationException("The page parked no WebGPU device for the module.");

            _game = WorldGame.CreateForBrowser(
                Renderer.WebGpu,
                WgpuNativeContext.Instance,
                width: _bootSize.Width,
                height: _bootSize.Height,
                webGpuDevice: device
            );

            GameSparker.Game = _game;
            BackendGameSparker.LoadForPreview(mountContentCache: false);
            _game.Initialize();
            var source = _previewSource;
            _previewSource = null;
            _game.LoadContentPreview(_preview with { Source = source, ThumbnailEditor = _thumbnailEditor });
            _clock = Stopwatch.StartNew();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[nfmw] boot failed: {Describe(ex)}");

            throw;
        }
    }

    /// <summary>One frame, from the page's requestAnimationFrame loop.</summary>
    [JSExport]
    public static void Tick()
    {
        try
        {
            if (_next is { } next)
            {
                _next = null;
                GameSparker.ShowPreview(next);
            }

            if (_game is null || _clock is null)
                throw new InvalidOperationException("The game is not booted.");

            _game.Tick(_clock);
        }
        catch (Exception ex)
        {
            // Once, in full: the page calls this every frame and would repeat the dump.

            if (!_frameFailureLogged)
            {
                _frameFailureLogged = true;
                Console.WriteLine($"[nfmw] frame failed: {Describe(ex)}");
            }

            throw;
        }
    }

    /// <summary>Tells the game the page is now this size in CSS pixels; SDL resizes the canvas from it.</summary>
    [JSExport]
    public static void Resize(int width, int height)
    {
        if (width > 0 && height > 0)
            _game?.Window.SetSize(width, height);
    }

    /// <summary>
    /// Type, message and frames, formatted by hand: the build runs without ICU, so
    /// <c>Exception.ToString</c> would format through culture code that is not there.
    /// </summary>
    private static string Describe(Exception ex)
    {
        var text = new System.Text.StringBuilder().Append(ex.GetType().FullName).Append(": ").Append(ex.Message);

        for (var frame = ex.StackTrace; frame != null;)
        {
            var newline = frame.IndexOf('\n');
            text.Append("\n[nfmw]   ").Append((newline < 0 ? frame : frame[..newline]).TrimEnd('\r'));

            if (newline < 0)

                break;
            frame = frame[(newline + 1)..];
        }

        return text.ToString();
    }
}
