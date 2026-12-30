extern alias SDL3New;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using Hexa.NET.ImGui;
using Maxine.Extensions.Mathematics;
using NFMWorld.DriverInterface;
using NFMWorld.Gameplay;
using NFMWorld.Graphics;
using NFMWorld.Graphics.D3D11;
using NFMWorld.Graphics.WebGPU;
#if ANGLE
using NFMWorld.Graphics.OpenGL;
using Silk.NET.Core.Contexts;
#endif
// Aliased because both GL backends declare a `GlGraphicsDevice` in their own namespace, and this
// class names one type from the DesktopGL one. The ANGLE type keeps its bare name so the code
// already written against it does not move.
using GlGraphicsDeviceDesktop = NFMWorld.Graphics.DesktopGL.GlGraphicsDevice;
using NFMWorld.Platform.SDL3;
using NFMWorld.UI;
using NFMWorldLibrary;
using NFMWorldLibrary.Gamemodes.DotNet;
using NFMWorldLibrary.Plugins;
using NFMWorldLibrary.Util;
using Keys = NFMWorld.DriverInterface.Keys;
using Logging = NFMWorldLibrary.Logging;
using NFMWorld.Sentry;
using WorldXaml.UI.Yoga;
using ClearOptions = NFMWorld.Graphics.ClearOptions;
using Font = NFMWorld.DriverInterface.DriverInterface.Font;
using FontFamily = NFMWorld.DriverInterface.DriverInterface.FontFamily;
using FontStyle = NFMWorld.DriverInterface.DriverInterface.FontStyle;
using SDL = SDL3New::SDL3.SDL;

namespace NFMWorld;

/// <summary>
/// This sample demonstrates how to load a Direct2D1 bitmap from a file.
/// This method will be part of a future version of SharpDX API.
/// </summary>
/// <remarks>
/// Milestone 5 Stage A: window/input/device ownership moved off FNA's <c>Game</c>/
/// <c>GraphicsDeviceManager</c> onto <see cref="SdlWindow"/> and a device from the graphics
/// abstraction, following the pattern proven in <c>NFMWorld.Graphics.FNA3D.Smoke/Program.cs</c>.
///
/// <para>
/// The device is sokol_gfx on D3D11. SDL still owns the window, and sokol_gfx is deliberately never
/// told about it - its D3D11 backend wants an <c>ID3D11Device</c> and an <c>ID3D11DeviceContext</c>
/// and nothing else (<c>sokol_gfx.h:5361-5364</c>), which
/// <see cref="SokolD3D11Platform"/> builds over SDL's <c>HWND</c>. That is why input, ImGui's
/// backend and NanoVG are all untouched by the change.
/// </para>
///
/// <para>
/// Which device it is comes from <c>--backend=</c> (<see cref="Renderer"/>), and within sokol from
/// <c>--sokol-backend=</c> as well. Both are runtime choices so the same binary can be run through
/// each backend in turn, which is what the comparison this harness exists for needs: numbers from
/// different builds would not be comparable. See the constructor for the switch.
/// </para>
///
/// <para>
/// The exception is the <c>ANGLE</c> renderer, which stays behind its define (see
/// NFMWorld.csproj) because it is the one path that needs a native ANGLE package. It can be named
/// on the command line only when the define is on; <see cref="ParseRenderer"/> says so by name
/// rather than reporting it as a typo.
/// </para>
/// </remarks>
public partial class WorldGame : IDisposable, IGameHost
{
    /// <summary>
    /// Runs the Sx visual harness and returns. Only the desktop head compiles
    /// <c>WorldGame.SxHarness.cs</c>; the browser head shares this file but not that one, and a
    /// declaration with no implementation makes the compiler drop the call there.
    /// </summary>
    static partial void RunSxHarness(string[] args);
    static partial void AcquireUpdateLease(ref IDisposable? lease, ref bool blockStartup);
    partial void InitializeUpdates(string[] args);
    partial void FinishUpdates(bool cleanShutdown, ref bool updaterOwnsRestart);
    partial void SetDesktopIcon();
    partial void InitializeDiscordPresence();
    partial void UpdateDiscordPresence();
    partial void DisposeDiscordPresence();

#if NFMW_PREVIEW
    // The asset preview ships no telemetry client.
    private readonly struct NoTransaction
    {
        public void Finish()
        {
        }
    }

    private static NoTransaction StartTransaction(string name, string operation) => default;
#else
    private static SentrySdk.SentryTransaction StartTransaction(string name, string operation)
        => SentrySdk.StartTransaction(name, operation);
#endif

    /// <summary>Compatibility shim for <c>Mad/UI/SettingsMenu.cs</c>'s existing settings-application logic. See <see cref="GraphicsSettingsShim"/>.</summary>
    public GraphicsSettingsShim Graphics { get; }

    /// <summary>The SDL3 window this game owns.</summary>
    public SdlWindow Window { get; }

    /// <summary>
    /// The device, whichever backend is running - a GL one under <c>--backend=desktopgl</c> or the
    /// ANGLE renderer, a <see cref="SokolGraphicsDevice"/> otherwise. Nothing outside the
    /// constructor needs to know which, which is the point of the abstraction; the choice is made
    /// at launch by <see cref="ParseRenderer"/> and, within the sokol half, by
    /// <c>--sokol-backend=</c> as well (see <see cref="Main"/>).
    /// </summary>
    private readonly IGraphicsDevice _device;

    /// <summary>
    /// The GL context SDL created for that window, owned and destroyed by this class - or zero on
    /// every other backend, because SDL never made one.
    ///
    /// It is not owned by the device: on that path <c>GlGraphicsDevice.Create</c> attaches to a
    /// context somebody else made current and never creates or destroys one, which is why the
    /// destroy below is here rather than in the backend's own Dispose.
    /// </summary>
#pragma warning disable CS0649 // only assigned on the two GL renderers; see the constructor
    private readonly IntPtr _glContext;
#pragma warning restore CS0649

    /// <summary>
    /// Which rendering backend this process was launched with, from <c>--backend=</c>.
    /// </summary>
    private static Renderer _renderer = Renderer.Angle;

#if ANGLE
    /// <summary>
    /// Which ANGLE backend and device this process was launched with, from
    /// <c>--angle-backend=</c>/<c>--angle-device=</c>.
    ///
    /// Static and settled before the constructor for the same reason as its two siblings: it
    /// describes the platform display the GL context is created on, so it is consumed by the very
    /// first step of the ANGLE arm and cannot be revisited afterwards - an EGL display's platform is
    /// fixed when it is requested.
    ///
    /// Inside the define along with the EGL fields below, because the type it is typed with lives in
    /// NFMWorld.Graphics.OpenGL and the exe only references that assembly when the define is on.
    /// Every reader of it is inside an <c>#if ANGLE</c> block for the same reason.
    /// </summary>
    private static AngleSelection _angleSelection = AngleSelection.Default;

    /// <summary>
    /// The EGL platform-attribute array handed to SDL, allocated with <c>SDL_malloc</c> and never
    /// freed by us.
    ///
    /// Static, and deliberately never disposed. SDL frees the pointer itself immediately after
    /// <c>eglGetPlatformDisplay</c> returns, and the callback contract is that the array must come
    /// from <c>SDL_malloc</c> so that this is safe - so the allocation is not leaked, it is
    /// transferred. It has to be a field rather than a local because the delegate that returns it
    /// outlives the call that installs it, and a captured local would be a dangling pointer into a
    /// moved or collected object.
    /// </summary>
    private static IntPtr _eglPlatformAttribs;

    /// <summary>
    /// Keeps the platform-attribute callback delegate alive.
    ///
    /// SDL stores the raw function pointer, not a managed reference, so a lambda passed inline would
    /// be collectable the moment the installing call returned - and the fault would be a native
    /// access violation at context creation, arbitrarily far from the cause.
    /// </summary>
    private static SDL.SDL_EGLAttribArrayCallback? _eglPlatformAttribCallback;
#endif

    /// <summary>
    /// Where <see cref="SyncBackendVSync"/> sends the setting on the two GL renderers, which have no
    /// platform object: <c>SDL_GL_SetSwapInterval(0|1)</c>, or null on the sokol path.
    ///
    /// A callback rather than a stored context handle because the SDL calls here all take the window
    /// or nothing at all, and because it is the same shape <c>SokolGlPlatform</c> already receives
    /// for this exact call (see the glcore arm below).
    /// </summary>
    private Action<int>? _setSwapInterval;

    /// <summary>
    /// What the window's multisample request actually got, read back from SDL after the context was
    /// created; 0 when MSAA is off or SDL refused the request.
    ///
    /// Static for the same reason as <see cref="_angleSelection"/>: it is consumed while the
    /// constructor is still building the device, and the constructor is the only reader.
    /// </summary>
    private static int _glGrantedMultiSampleCount;

    /// <summary>The <c>--backend=</c> argument. See <see cref="ParseRenderer"/>.</summary>
    private const string RendererArgumentPrefix = "--backend=";

    /// <summary>
    /// Which renderer <paramref name="args"/> names, defaulting to <see cref="Renderer.Sokol"/>.
    ///
    /// An unknown value throws rather than falling back, for the same reason
    /// <see cref="SokolBackendSelection.Parse"/> does: the default is a working backend, so a typo
    /// would otherwise produce an entirely normal-looking run that measured the wrong thing.
    /// </summary>
    /// <exception cref="ArgumentException">On an unknown renderer name.</exception>
    private static Renderer ParseRenderer(string[] args)
    {
        foreach (var arg in args)
        {
            if (!arg.StartsWith(RendererArgumentPrefix, StringComparison.OrdinalIgnoreCase))
                continue;

            var value = arg[RendererArgumentPrefix.Length..];

            if (value.Equals("d3d11", StringComparison.OrdinalIgnoreCase))
            {
                // Named on every platform but only usable on one, and the message says which rather
                // than letting device creation produce a PlatformNotSupportedException several
                // hundred lines later, after SDL has already brought a window up.

                if (!OperatingSystem.IsWindows())
                {
                    throw new ArgumentException(
                        $"{RendererArgumentPrefix}d3d11 needs Windows: the backend binds Direct3D 11 "
                        + "and DXGI through TerraFX.Interop.Windows, which P/Invokes those DLLs directly."
                    );
                }

                return Renderer.D3d11;
            }

            // Named but not built in: the message has to say so, because the generic "unknown"
            // below would send someone looking for a typo in a name that is spelled correctly.

            if (value.Equals("angle", StringComparison.OrdinalIgnoreCase))
            {
#if ANGLE

                return Renderer.Angle;
#else

                throw new ArgumentException(
                    $"{RendererArgumentPrefix}angle needs this build to include the ANGLE backend, "
                    + "which is behind the NfmWorldAngle property - rebuild with "
                    + "-p:NfmWorldAngle=true to use it."
                );
#endif
            }

            if (value.Equals("desktopgl", StringComparison.OrdinalIgnoreCase))
                return Renderer.DesktopGl;

            if (value.Equals("webgpu", StringComparison.OrdinalIgnoreCase))
            {
                // One surface source per system: a Win32 HWND, an X11 Display and XID, a Wayland
                // display and surface, the CAMetalLayer SDL creates over a Cocoa window, or the
                // page's canvas by selector on the browser's own emdawnwebgpu path. Reported here
                // rather than at device creation so the window is never brought up for a run that
                // cannot present.

                if (!OperatingSystem.IsWindows()
                    && !OperatingSystem.IsMacOS()
                    && !OperatingSystem.IsLinux()
                    && !OperatingSystem.IsBrowser())
                {
                    throw new ArgumentException(
                        $"{RendererArgumentPrefix}webgpu needs Windows, macOS, Linux or the browser: the "
                        + "backend builds its surface from the window's native handle, and SDL exposes "
                        + "none of them on this platform."
                    );
                }

                return Renderer.WebGpu;
            }

            throw new ArgumentException(
                $"Unknown {RendererArgumentPrefix}{value}. Valid renderers: sokol, desktopgl, d3d11, webgpu"
                +
#if ANGLE
                ", angle"
                +
#endif
                "."
            );
        }

        return Renderer.Auto;
    }

#if ANGLE
    /// <summary>
    /// Hands SDL the platform-attribute list that selects <paramref name="selection"/>'s ANGLE
    /// backend, and the <c>SDL_GL_EGL_PLATFORM</c> attribute that makes SDL ask for that platform at
    /// all.
    ///
    /// Both halves are required, which is worth stating because neither is obvious and each is
    /// useless alone. SDL's <c>eglGetPlatformDisplay</c> call is guarded by <c>if (platform)</c>
    /// (<c>SDL_egl.c</c>, <c>SDL_EGL_LoadLibrary</c>), and <c>platform</c> is
    /// <c>gl_config.egl_platform</c> - zero unless this attribute is set, in which case SDL skips
    /// platform-display creation entirely and the attributes below are never consulted. Conversely
    /// the attributes only exist if a callback is installed: SDL passes a literal <c>NULL</c> when
    /// <c>egl_platformattrib_callback</c> is unset, which is the "default platform" request.
    ///
    /// There is no SDL3 hint or environment variable that does any of this - ANGLE_DEFAULT_PLATFORM
    /// is not honoured, and SDL contains no ANGLE backend logic at all - which is why it is the
    /// application's job.
    /// </summary>
    /// <remarks>
    /// <b>Deliberately not called for the default selection.</b> Asking for D3D11 explicitly is not
    /// a no-op here: it moves SDL from <c>eglGetDisplay</c> onto the platform-display path, and this
    /// backend has already been bitten by the config that path produces - see the long note on
    /// <see cref="CreateAngleDevice"/>, where the symptom was every <c>gl*</c> call returning
    /// <c>GL_INVALID_OPERATION</c> with no GL error raised. ANGLE's default on Windows <em>is</em>
    /// D3D11, so a default run loses nothing by staying on the display it has always used, and only
    /// an explicit <c>--angle-backend=</c>/<c>--angle-device=</c> takes the new path. That also
    /// keeps this change from silently altering the path every earlier measurement was taken on.
    ///
    /// The two managed fields holding the delegate and the buffer are static and never freed on
    /// purpose; see each one's own remarks for why that is the correct lifetime rather than a leak.
    /// </remarks>
    private static unsafe void InstallAnglePlatformAttributes(AngleSelection selection)
    {
        // The order of these two does not matter to SDL (the attribute is read when the EGL library
        // is loaded, the callback when the display is requested - both later than this), but both
        // have to happen before the window exists, because SDL builds the window's surface out of
        // the config it chooses for the display.
        SDL.SDL_GL_SetAttribute(SDL.SDL_GLAttr.SDL_GL_EGL_PLATFORM, AngleSelection.PlatformAttribute);

        // Built from AngleSelection rather than spelled out, so this list and the one
        // Egl.GetAngleDisplay hands to EGL directly cannot drift apart. That is the failure this
        // whole change exists to repair: the two paths used to spell the tokens separately and one
        // of them passed 0x33AE, ANGLE's null renderer, for the whole life of the ANGLE backend.
        //
        // Already EGLAttrib-width, so it is copied into the SDL allocation verbatim - SDL passes the
        // pointer straight to eglGetPlatformDisplay, which reads 64-bit entries, so handing it a
        // 32-bit array would make it read every token and value as one shifted word.
        var attributes = selection.PlatformAttributes();

        // SDL_malloc, not a managed allocation: SDL frees this with SDL_free as soon as
        // eglGetPlatformDisplay returns, and freeing a pointer the GC also owns would corrupt the
        // heap. The allocation is therefore transferred rather than leaked - see _eglPlatformAttribs.
        _eglPlatformAttribs = SDL.SDL_malloc((UIntPtr)(attributes.Length * sizeof(nint)));

        if (_eglPlatformAttribs == IntPtr.Zero)
            throw new OutOfMemoryException("SDL_malloc failed for the EGL platform attribute list.");

        var target = (nint*)_eglPlatformAttribs;
        for (var i = 0; i < attributes.Length; i++)
            target[i] = attributes[i];

        // Static, and assigned rather than passed inline: SDL keeps the raw function pointer, so a
        // temporary delegate would be collectable the moment this method returned and the fault
        // would be a native crash at context creation with nothing pointing back here.
        _eglPlatformAttribCallback = () => _eglPlatformAttribs;
        SDL.SDL_EGL_SetAttributeCallbacks(_eglPlatformAttribCallback, null, null, IntPtr.Zero);
    }

    /// <summary>
    /// What the window's multisample request actually got, read back from the live context - or 0
    /// when multisampling was not asked for, SDL refused, or the query is not answerable yet.
    ///
    /// This is a GL query rather than a bookkeeping read: SDL answers
    /// <c>SDL_GL_MULTISAMPLESAMPLES</c> with <c>glGetIntegerv(GL_SAMPLES)</c> on the current context
    /// (<c>SDL_video.c</c>, <c>SDL_GL_GetAttribute</c>), so the number is the driver's allocation and
    /// not the request echoed back. That is the whole reason to call it rather than trusting
    /// <see cref="RequestedMultiSampleCount"/>: a driver may clamp or refuse, and reporting a request
    /// as an allocation is precisely the class of bug this change is repairing elsewhere.
    ///
    /// Zero on failure rather than throwing. The two GL arms run this immediately after creating the
    /// context, and a machine that cannot answer the query should render without multisampling, not
    /// refuse to start - the count only feeds a settings display and a restart prompt.
    /// </summary>
    private static int ReadGrantedMultiSampleCount()
    {
        if (SDL.SDL_GL_GetAttribute(SDL.SDL_GLAttr.SDL_GL_MULTISAMPLESAMPLES, out var granted))
            return granted;

        Logging.Warning($"Could not read the granted multisample count back from SDL: {SDL.SDL_GetError()}");

        return 0;
    }

    /// <summary>
    /// The multisample count the persisted settings ask for, normalized the way the rest of the
    /// application means it: 0 when multisampling is off, and 0 for a requested count of 1, which the
    /// settings UI's "MSAA 1x" entry uses to mean off.
    ///
    /// Read from <c>SettingsMenu</c> directly rather than through
    /// <see cref="GraphicsSettingsShim.DesiredMultiSampleCount"/>, because of ordering: this is
    /// called from <see cref="CreateGlContext"/>, which runs in the constructor, and the shim does
    /// not exist until the device it wraps does. The config values behind it are parsed before
    /// construction (see <c>Main</c>), so the answer is already known.
    ///
    /// The normalization is duplicated from the shim rather than shared, which is a deliberate
    /// narrow trade: the shim's copy is a property of a live graphics device and this one has to
    /// exist before any device does. They are kept identical by <c>SettingsMenu</c> being the single
    /// source of both the flag and the count.
    /// </summary>
    private static int RequestedMultiSampleCount() =>
        SettingsMenu.RequestedMultiSampleCount;

    /// <summary>
    /// Logs which renderer the GL context actually came up on, and what it did with the multisample
    /// request.
    ///
    /// This is the only honest confirmation that the platform attributes were honoured. ANGLE's
    /// renderer string names its own backend (<c>… Direct3D11 vs_5_0 ps_5_0, D3D11</c>), so a request
    /// for <c>vulkan</c> that reports D3D11 is visible here and nowhere else - as is the case where
    /// SDL took its <c>eglGetPlatformDisplayEXT(platform, native, NULL)</c> fallback branch, which
    /// drops the attributes entirely and looks identical from the outside.
    ///
    /// Queried through <c>glGetString</c> rather than the device: the device is not built yet at the
    /// point the ANGLE arm calls this, and the strings are a property of the context anyway.
    /// </summary>
    /// <summary>
    /// Warns, before the window is created, when the Vulkan loader ANGLE loads at run time is not
    /// beside this executable.
    ///
    /// Called before <see cref="CreateGlContext"/> rather than after it throws, because the throw it
    /// would otherwise produce is the reason this exists: ANGLE turns the missing loader into
    /// <c>VK_ERROR_INITIALIZATION_FAILED</c> and the caller sees a driver-flavoured "Internal Vulkan
    /// error (-3)" naming <c>vk_renderer.cpp</c>, which sends a reader off to check their Vulkan
    /// driver installation for a file that was simply never copied. See
    /// <see cref="AngleVulkanLoader"/> for the mechanism and for why this warns instead of refusing.
    /// </summary>
    private static void ReportMissingVulkanLoader()
    {
        if (!AngleVulkanLoader.MayBeMissing(_angleSelection) || AngleVulkanLoader.IsPresent)
            return;

        Logging.Warning(
            $"Asked for the {_angleSelection.Describe()} ANGLE backend, but "
            + $"{AngleVulkanLoader.ExpectedPath} does not exist. ANGLE loads its Vulkan loader from its "
            + "own directory rather than from the system path, so the Vulkan backend will fail to "
            + "initialize even when Vulkan itself works on this machine - and it reports that as "
            + "'Internal Vulkan error (-3) ... vk_renderer.cpp', which names the driver rather than the "
            + "missing file. If it does fail, this is why."
        );
    }

    private static unsafe void ReportGlRenderer(AngleSelection selection)
    {
        const int glVendor = 0x1F00;
        const int glRenderer = 0x1F01;
        const int glVersion = 0x1F02;

        var getString = SDL.SDL_GL_GetProcAddress("glGetString");

        if (getString == IntPtr.Zero)
        {
            // Modern core profiles make glGetString unusable for anything but a handful of names, so
            // this is a real case rather than a defensive one. Nothing else here depends on the
            // strings, so it is reported and skipped.
            Logging.Warning("glGetString is unavailable, so the GL renderer could not be reported.");

            return;
        }

        var function = (delegate* unmanaged [Cdecl]<int, byte*>)getString;

        string Read(int name)
        {
            var value = function(name);

            // GL's strings are only valid until the next GL call on the context, so they are
            // marshalled here rather than handed out as pointers.
            return value is null ? "(null)" : Marshal.PtrToStringUTF8((nint)value) ?? "(unreadable)";
        }

        Logging.Info(
            $"GL renderer: requested {selection.Describe()}, got '{Read(glRenderer)}' "
            + $"(vendor '{Read(glVendor)}', version '{Read(glVersion)}')"
        );
        Logging.Info(
            $"GL multisampling: requested {RequestedMultiSampleCount()}x, granted " + $"{_glGrantedMultiSampleCount}x"
        );
    }
#endif

    /// <summary><c>SDL_GL_CONTEXT_PROFILE_CORE</c>, from <c>SDL_video.h</c>.</summary>
    private const int CoreProfile = 0x0001;

    /// <summary><c>SDL_GL_CONTEXT_PROFILE_ES</c>, from <c>SDL_video.h</c> - the EGL/ES profile, as opposed to Core or Compatibility. Only the GL path asks for a profile.</summary>
    private const int EsProfile = 0x0004;

    /// <summary>
    /// The multisample count most recently asked of the swapchain, so
    /// <see cref="EnsureSwapchainMatchesWindow"/> can tell "the setting changed" from "the backend
    /// allocated something else". See that method for why the allocated count is the wrong thing to
    /// compare against.
    /// </summary>
    private int _appliedMultiSampleRequest;

    public SdlImGuiRenderer? ImguiRenderer { get; private set; }

    // Compile-time false in the asset-preview head, which creates no ImGui renderer: the
    // ahead-of-time compiler cannot prove that from a null check, and keeps all of ImGui for it.
#if NFMW_PREVIEW
    private static bool ImguiWantsKeyboard => false;
    private static bool ImguiWantsMouse => false;
#else
    private bool ImguiWantsKeyboard => ImguiRenderer is not null && ImGui.GetIO().WantCaptureKeyboard;
    private bool ImguiWantsMouse => ImguiRenderer is not null && ImGui.GetIO().WantCaptureMouse;
#endif
    private UiRenderer? _uiRenderer;

    internal static long LastFrameTime;
    internal static long LastTickTime;
    internal static double LastAsyncTime;
    internal static int LastTickCount;
    private Keys _oldKeyState;
    private readonly HashSet<Key> _virtualPrevKeys = [];
    private readonly Dictionary<Key, (long HeldSince, long LastRepeat)> _virtualHeld = [];
    private readonly HashSet<Key> _virtualKeys = [];
    private readonly HashSet<Key> _padNavKeys = [];
    private MouseButtons _oldMouseState;
    private Int2 _oldMousePosition;
    private readonly NFMWorld.Reactor.MouseCursorState _mouseCursor = new();

    private int _oldScrollValue;

    // UI drag state: the renderer only receives pressed/moved/released today, so
    // mouse-drag events (needed by the Sx Slider) are synthesized here from a held
    // primary button + pointer movement since the press.
    private bool _mouseDragging;
    private Int2 _mouseDragStart;
    private AposRenderer? _nvg;
    private TimeStep _tickTimeStep = new((1000f / Physics.TargetTps) / 1000f);

    private static bool _loaded;
    private const int FrameDelay = (int)(1000 / 21.3f);

    private int _yogaDebugPage = -1;

    /// <summary>Whether the window currently has input focus. Replaces FNA's <c>Game.IsActive</c>.</summary>
    public bool IsActive => _ignoreFocus || Window.HasFocus;

    // Set by the harness, whose window is never focused.
    private bool _ignoreFocus = false;

    /// <summary>
    /// Pushes <see cref="GraphicsSettingsShim.SynchronizeWithVerticalRetrace"/> onto whichever
    /// backend is in play: the sokol platform's present interval, the D3D11 swapchain's own present
    /// interval, or <c>SDL_GL_SetSwapInterval</c> on the two GL renderers.
    ///
    /// The interval is an argument to the present call rather than a property of the drawable, which
    /// is why it can be changed at any time and is read per frame here. Both sinks take the same
    /// 0/1 value, and the GL one is literally the callback the glcore arm already hands to
    /// <c>SokolGlPlatform</c> - so this is a sink that was missing, not a mechanism that was missing.
    ///
    /// Called every frame from the loop rather than from wherever the setting is written, because the
    /// setting is written from an ImGui callback that runs with a command buffer already live: the
    /// same reason <see cref="EnsureSwapchainMatchesWindow"/> defers its rebuild to here.
    /// </summary>
    /// <remarks>
    /// Worth knowing before reading anything into a frame rate: on both GL renderers, on this
    /// machine's driver, the swap interval has been measured to have no effect on the paced frame
    /// rate at all - which is why VSync reads as "the setting does nothing" there even though the
    /// call is now made. That is the driver ignoring the request, not a missing call, and no amount
    /// of work in this class would change it.
    /// </remarks>
    private void SyncBackendVSync()
    {
        var vsync = Graphics.SynchronizeWithVerticalRetrace;

        _device.Swapchain.VSync = vsync;
        _setSwapInterval?.Invoke(vsync ? 1 : 0);
    }

    /// <summary>Replaces FNA's <c>Game.IsFixedTimeStep</c> - read by the manual loop in <see cref="Main"/>.</summary>
    public bool IsFixedTimeStep { get; set; } = false;

    /// <summary>Replaces FNA's <c>Game.TargetElapsedTime</c> - read by the manual loop in <see cref="Main"/> and by <see cref="Draw"/>'s alpha calculation.</summary>
    public TimeSpan TargetElapsedTime { get; set; } = TimeSpan.FromMilliseconds(1000 / Physics.TargetTps);

    /// <summary>All real key codes in <see cref="Key"/> (excludes the <c>KeyCode</c>/<c>Modifiers</c>/<c>Shift</c>/<c>Control</c>/<c>Alt</c> bitmask sentinels), for <see cref="UpdateInput"/>'s per-frame diff. Replaces enumerating <c>Microsoft.Xna.Framework.Input.Keys</c>.</summary>
    private static readonly Key[] AllKeys = Enum.GetValues<Key>().Where(k => (uint)k <= 0xFE).Distinct().ToArray();

    private bool _disposed;
    private const string ServerEnvironmentArgumentPrefix = "--server-environment=";
    private bool _restartRequested;
    private string? _restartServerEnvironment;
    private readonly Queue<(MouseButtons Button, bool Down, int X, int Y)> _mouseButtonEvents = new();

    public void Restart(string? serverEnvironment = null)
    {
        _restartServerEnvironment = serverEnvironment;
        _restartRequested = true;
        Window.RequestClose();
    }

    /// <summary>
    /// The browser's context, for the arm below. Null on every desktop path, which is what keeps
    /// the SDL arms untouched - see <see cref="CreateForBrowser"/>.
    /// </summary>
    private readonly INativeContext? _browserContext;

    private WorldGame(
        INativeContext? browserContext = null,
        int browserWidth = 0,
        int browserHeight = 0,
        Action? browserPresent = null,
        Action<int>? browserSetSwapInterval = null,
        Action<int, int>? browserResizeDrawable = null,
        nint browserWebGpuDevice = 0
    )
    {
        _browserContext = browserContext;
        GameThreadContext.EnsureInstalled();

        // The context belongs to SDL, so there is no GL library to load and no context to create
        // here - this only has to bring up the one SDL makes current. The order around it is not
        // free, though, and every step below is load-bearing.

        // SDL_GL_LoadLibrary refuses to run before the video subsystem is up ("Video subsystem has
        // not been initialized"), and SdlWindow.Create is what brings the subsystem up - so it has
        // to run first, here, explicitly. Its result is checked rather than ignored: it was the
        // ignored failure that made the original ordering look harmless.

        if (!SDL.SDL_Init(SDL.SDL_InitFlags.SDL_INIT_VIDEO))
            throw new InvalidOperationException($"SDL_Init failed: {SDL.SDL_GetError()}");

        // Which device this process runs on. Three arms, and what they actually differ in is who
        // creates the GL context - SDL for both GL paths, nobody for D3D11.

        switch (_renderer)
        {
#if !NFMW_PREVIEW
            case Renderer.Angle when _browserContext is not null:
            {
                // The browser: SDL still owns the window and the events (its emscripten backend
                // works unchanged), but the GL context is WebGL2 on the page's canvas and the
                // entry points come from NFMWorld.Platform.WebGL rather than SDL's loader.
                Window = SdlWindow.Create("NFM World", browserWidth, browserHeight);

                _setSwapInterval = browserSetSwapInterval;
                // The canvas's backing store only follows its CSS size if something writes it, and
                // the game's resize path has no idea the canvas exists - so a resize would leave
                // WebGL rasterising at the old size into a stretched canvas. See GlSwapchain.
                _device = GlGraphicsDevice.Create(
                    _browserContext,
                    browserWidth,
                    browserHeight,
                    browserPresent,
                    resizeDrawable: browserResizeDrawable
                );

                break;
            }

            case Renderer.Angle:
#if ANGLE
            {
                // ANGLE only exists under its define, so this arm is compiled out with it. The
                // switch's default arm below reports that rather than this failing to build.
                //
                // The platform display's attributes have to be installed before the window is
                // created, because SDL asks EGL for that display while it builds the window's
                // surface. See InstallAnglePlatformAttributes for why this is the only way to choose
                // an ANGLE backend at all - and for why a default run deliberately does not, leaving
                // it on the display and config every earlier measurement of this path was taken on.
                if (!_angleSelection.IsDefault)
                    InstallAnglePlatformAttributes(_angleSelection);

                ReportMissingVulkanLoader();

                var (angleContext, angleWindow) = CreateGlContext(
                    profileMask: EsProfile,
                    major: 3,
                    minor: 0,
                    // Forces SDL down its EGL path rather than WGL, so the context is ANGLE's.
                    hint: (SDL.SDL_HINT_OPENGL_ES_DRIVER, "1")
                );

                _glContext = angleContext;
                Window = angleWindow;

                // Read back what SDL actually gave us rather than assuming the request was honoured.
                // Two things can go wrong silently here: the driver clamps the count, and - the case
                // this whole mechanism exists to avoid - SDL never asked ANGLE for the platform at
                // all, so our attributes were dropped on the floor.
                _glGrantedMultiSampleCount = ReadGrantedMultiSampleCount();

                // SDL owns this context, so the interval is SDL's call - and it can be changed at any
                // time, which is what makes VSync work here at all.
                _setSwapInterval = interval => SDL.SDL_GL_SetSwapInterval(interval);

                _device = GlGraphicsDevice.Create(
                    SDL.SDL_GL_GetProcAddress,
                    angleWindow.Width,
                    angleWindow.Height,
                    () => SDL.SDL_GL_SwapWindow(angleWindow.Handle),
                    _glGrantedMultiSampleCount
                );
                ReportGlRenderer(_angleSelection);

                break;
            }
#else

            throw new NotSupportedException(
                "The ANGLE renderer needs a build with the ANGLE backend enabled - rebuild with "
                + "-p:DefineConstants=ANGLE."
            );
#endif

            case Renderer.D3d11:
            {
                // Our own backend. The window creation is the sokol D3D11 arm's, verbatim, and for
                // the same reason: nothing here asks SDL for a 3D API. DXGI is handed the HWND and
                // builds its swapchain on it, and SDL's only remaining job is to own the window and
                // feed this app its input.
                //
                // SDL_INIT_VIDEO is up already (the top of this constructor) and has to stay up for
                // the window's lifetime - the HWND is SDL's, so tearing SDL down would take the
                // drawable with it. That is why SdlWindow is disposed at the end of Dispose rather
                // than anywhere near the device.
                Window = SdlWindow.Create("NFM World", 1280, 720);

                var d3d11Device = D3D11GraphicsDevice.Create(
                    new D3D11DeviceDescription(
                        WindowHandle: Window.NativeWindowHandle,
                        Width: Window.Width,
                        Height: Window.Height,
                        // From the settings menu, not from the shim: Graphics is only assigned after this
                        // whole switch, so it is null here. This is the same source the GL arms reach
                        // through the window's pixel format, which is why the property exists.
                        MultiSampleCount: SettingsMenu.RequestedMultiSampleCount
                    )
                );
                _device = d3d11Device;

                break;
            }
#endif

            case Renderer.WebGpu when _browserContext is not null:
            {
                // The browser's WebGPU arm. `_browserContext` is the WGPU entry-point source rather
                // than GL's here - the device is wgpu's, and the page created it before boot - but
                // it plays the same role, which is why this test is the same one the GL arm uses.
                //
                // SDL still owns the canvas and the events. It re-sizes the canvas element from the
                // window, and the surface then picks that up when the swapchain reconfigures on the
                // resize event, so the present and swap-interval callbacks have nothing to do.
                Window = SdlWindow.Create("NFM World", browserWidth, browserHeight);

                _device = WebGpuGraphicsDevice.CreateForBrowser(
                    _browserContext,
                    browserWebGpuDevice,
                    browserWidth,
                    browserHeight,
                    SettingsMenu.RequestedMultiSampleCount
                );

                break;
            }

#if !NFMW_PREVIEW
            case Renderer.WebGpu:
            {
                // Like D3D11, nothing here asks SDL for a graphics API: SDL owns the window and the
                // input, and wgpu-native builds its surface on whatever the windowing system
                // exposes - the HWND, an X11 Display and XID, a Wayland display and surface, or the
                // CAMetalLayer SDL places over a Cocoa window.
                Window = SdlWindow.Create("NFM World", 1280, 720);

                _device = WebGpuGraphicsDevice.Create(
                    new WebGpuDeviceDescription(
                        Window: ToWebGpuWindow(Window.NativeHandles),
                        Width: Window.Width,
                        Height: Window.Height,
                        MultiSampleCount: SettingsMenu.RequestedMultiSampleCount
                    )
                );

                break;
            }

            case Renderer.DesktopGl:
            {
                // Desktop GL 3.3 core. Same shape as the ANGLE arm - SDL owns the context - but no
                // ES hint, a core profile, and a device that compiles the bundles' Glsl330 form
                // rather than their GlslEs one.
                var (desktopContext, desktopWindow) = CreateGlContext(
                    profileMask: CoreProfile,
                    major: 3,
                    minor: 3,
                    hint: null
                );

                _glContext = desktopContext;
                Window = desktopWindow;

                _glGrantedMultiSampleCount = ReadGrantedMultiSampleCount();
                _setSwapInterval = interval => SDL.SDL_GL_SetSwapInterval(interval);

                var desktopDevice = GlGraphicsDeviceDesktop.Create(
                    SDL.SDL_GL_GetProcAddress,
                    desktopWindow.Width,
                    desktopWindow.Height,
                    () => SDL.SDL_GL_SwapWindow(desktopWindow.Handle),
                    _glGrantedMultiSampleCount
                );
                _device = desktopDevice;

                break;
            }
#endif

#if NFMW_PREVIEW
            default:

            throw new NotSupportedException("The asset preview renders through WebGPU only.");
#else
            default:
            {
                if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))

                    goto case Renderer.D3d11;
                else

                    goto case Renderer.Angle;
            }
#endif
        }

        SetDesktopIcon();
        Graphics = new GraphicsSettingsShim(Window, _device.Swapchain, SettingsMenu.RequestedMultiSampleCount);

        // VSync is applied per present rather than at creation (the present interval is an argument
        // to IDXGISwapChain::Present), so unlike the GL path it can follow the setting - the frame
        // loop re-syncs it every frame, and this only seeds it so the very first frame is not
        // presented with the wrong interval.
        SyncBackendVSync();

        if (_graphicsRecoveryMode)
            return;

        Window.Resized += OnWindowResized;
        Window.MouseButtonDown += (button, x, y) => _mouseButtonEvents.Enqueue((button, true, x, y));
        Window.MouseButtonUp += (button, x, y) => _mouseButtonEvents.Enqueue((button, false, x, y));

        Window.KeyChanged += (key, down, repeat) =>
        {
            if (!down || !repeat)
                return;

            var imguiWantsKeyboard = ImguiWantsKeyboard;
            GameSparker.KeyRepeated(key, SdlWindow.GetKeyboardState(), imguiWantsKeyboard);
        };

        Window.TextInput += character =>
        {
            if (GameSparker.devConsole.IsOpen() || GameSparker.MessageWindow.IsOpen)
                return;
            var imguiWantsKeyboard = ImguiWantsKeyboard;

            if (!imguiWantsKeyboard)
            {
                GameSparker.UiRenderer?.HandleKeyTyped(character);
            }

            if (GameSparker.UiRenderer?.ArchiveBrowserOpen != true)
                GameSparker.CurrentPhase.KeyTyped(character, imguiWantsKeyboard);
        };
    }

    /// <summary>
    /// The SDL window's native handles as the WebGPU backend wants them.
    ///
    /// Kept here rather than in either project because neither can see the other: the graphics
    /// backend references no windowing stack, and the platform layer knows nothing about graphics
    /// APIs. A driver SDL does not implement a surface source for reports
    /// <see cref="WebGpuWindowKind.None"/>, which makes the device render offscreen instead of
    /// failing to start - the backend's message names whatever was wrong.
    /// </summary>
    private static WebGpuWindow ToWebGpuWindow(NativeWindowHandles handles) => handles.System switch
    {
        NativeWindowSystem.Win32 => new WebGpuWindow(WebGpuWindowKind.Win32, handles.Window),
        NativeWindowSystem.X11 => new WebGpuWindow(WebGpuWindowKind.X11, handles.Window, handles.Display),
        NativeWindowSystem.Wayland => new WebGpuWindow(WebGpuWindowKind.Wayland, handles.Window, handles.Display),
        NativeWindowSystem.Cocoa => new WebGpuWindow(WebGpuWindowKind.Metal, handles.MetalLayer),
        _ => WebGpuWindow.None,
    };

    /// <summary>
    /// Creates the SDL window and the GL context the two GL renderers run on, and returns both.
    ///
    /// Shared by the ANGLE and DesktopGL arms because the sequence is identical and the ordering is
    /// load-bearing in a way that is easy to lose by duplicating it: SDL_GL_LoadLibrary refuses to
    /// run before the video subsystem is up, the attributes have to be set before the window because
    /// SDL builds the window's surface during creation and reads the profile from them at that point,
    /// and the context has to exist before the device attaches to it.
    ///
    /// The two callers differ only in what they ask for, which is why that is the parameter list:
    /// ANGLE wants an ES 3.0 profile and SDL's EGL hint, desktop GL wants a 3.3 core profile and no
    /// hint at all.
    /// </summary>
    /// <param name="profileMask">
    /// <c>SDL_GL_CONTEXT_PROFILE_MASK</c>: <see cref="EsProfile"/> or <see cref="CoreProfile"/>.
    /// </param>
    /// <param name="hint">
    /// A hint to set before anything else, or null for none. Tuple rather than two parameters so the
    /// null case cannot be half-specified.
    /// </param>
    private static (IntPtr Context, SdlWindow Window) CreateGlContext(
        int profileMask,
        int major,
        int minor,
        (string Name, string Value)? hint
    )
    {
        if (hint is { } h)
            SDL.SDL_SetHint(h.Name, h.Value);

        SDL.SDL_GL_SetAttribute(SDL.SDL_GLAttr.SDL_GL_CONTEXT_MAJOR_VERSION, major);
        SDL.SDL_GL_SetAttribute(SDL.SDL_GLAttr.SDL_GL_CONTEXT_MINOR_VERSION, minor);
        SDL.SDL_GL_SetAttribute(SDL.SDL_GLAttr.SDL_GL_CONTEXT_PROFILE_MASK, profileMask);

        // A stencil buffer is not optional: every one of NanoVG's nine pipelines is a stencil pass
        // (AbstractionNvgRenderer's StencilFill1/2/3 descriptions), and the UI is drawn straight into
        // the default framebuffer - there is no separate depth-stencil attachment the way the sokol
        // path allocated one for NVG. Without asking for one SDL picks a config with stencil=0
        // (measured on this machine: stencil=0 depth=16), and glStencilFunc/glStencilOp against a
        // buffer that does not exist fail silently - no GL error, no draw. The visible result is the
        // UI's coverage/blend maths running against a stencil that reads as a constant, which shows
        // up as fills that do not accumulate alpha over one another.
        //
        // 8 is the smallest depth every driver here offers; ANGLE's D3D11 backend maps the request
        // onto a D24S8 depth-stencil surface, so this does not cost a separate buffer.
        SDL.SDL_GL_SetAttribute(SDL.SDL_GLAttr.SDL_GL_STENCIL_SIZE, 8);

        // MSAA, and this is the whole of the mechanism on both GL renderers.
        //
        // It has to be requested here, before the window exists, because the sample count is a
        // property of the window's pixel format - which is fixed when the context is created. There
        // is no call that could change it afterwards, which is why a mid-session MSAA change on a GL
        // renderer reports that it needs a restart rather than pretending to apply.
        //
        // SDL forwards these two attributes to EGL as EGL_SAMPLE_BUFFERS/EGL_SAMPLES when choosing a
        // window config, and to the WGL pixel format on the desktop path, so one request covers both
        // renderers. Both draw straight into the default framebuffer, so there is no resolve pass
        // involved and nothing further to wire up.
        //
        // Only asked for when multisampling is actually wanted: a config with EGL_SAMPLE_BUFFERS=1
        // and a count of 0 is not a way to say "off", and some drivers treat it as unsatisfiable.
        //
        // macOS's ES profile only ever reaches the shipped ANGLE build, which is Metal-only and
        // generates exactly {0, 4} sample configs. EGL matches EGL_SAMPLES as a minimum, so the
        // default 8x request matches nothing there and the window fails with SDL's "Could not create
        // GLES window surface" - its own message, overwriting the "Couldn't find matching EGL config"
        // that named the cause.

        if (RequestedMultiSampleCount() is var samples and > 1)
        {
            if (profileMask == EsProfile && OperatingSystem.IsMacOS())
                samples = Math.Min(samples, 4);

            SDL.SDL_GL_SetAttribute(SDL.SDL_GLAttr.SDL_GL_MULTISAMPLEBUFFERS, 1);
            SDL.SDL_GL_SetAttribute(SDL.SDL_GLAttr.SDL_GL_MULTISAMPLESAMPLES, samples);
        }

        // SDL asks dyld for the ANGLE libraries by leaf name, and a leaf-name dlopen searches the
        // working directory, not the executable's folder. Launched from anywhere else (Finder,
        // Spotlight, a wrapper) that fails as "Could not initialize OpenGL / GLES library" even
        // though both dylibs sit beside the binary. The hints make the loads absolute. The desktop
        // arm clears them again: there the same hint names the system OpenGL library.

        if (OperatingSystem.IsMacOS())
        {
            if (profileMask == EsProfile)
            {
                var eglPath = Path.Combine(AppContext.BaseDirectory, "libEGL.dylib");
                var glesPath = Path.Combine(AppContext.BaseDirectory, "libGLESv2.dylib");
                if (!File.Exists(eglPath) || !File.Exists(glesPath))
                    Logging.Warning($"ANGLE libraries are missing beside the executable ({eglPath}, {glesPath}).");

                SDL.SDL_SetHint(SDL.SDL_HINT_EGL_LIBRARY, eglPath);
                SDL.SDL_SetHint(SDL.SDL_HINT_OPENGL_LIBRARY, glesPath);
            }
            else
            {
                SDL.SDL_ResetHint(SDL.SDL_HINT_EGL_LIBRARY);
                SDL.SDL_ResetHint(SDL.SDL_HINT_OPENGL_LIBRARY);
            }
        }

        if (!SDL.SDL_GL_LoadLibrary(null))
            throw new InvalidOperationException($"SDL_GL_LoadLibrary failed: {SDL.SDL_GetError()}");

        var window = SdlWindow.Create(
            "NFM World",
            1280,
            720,
            extraFlags: SDL.SDL_WindowFlags.SDL_WINDOW_OPENGL
        );

        var context = SDL.SDL_GL_CreateContext(window.Handle);

        if (context == IntPtr.Zero)
            throw new InvalidOperationException($"SDL_GL_CreateContext failed: {SDL.SDL_GetError()}");

        return (context, window);
    }

    private void Update(GameTime gameTime)
    {
        FPSCounter.Update(gameTime, LastTickTime, LastFrameTime, LastAsyncTime);

        using (FrameProfile.Measure(FrameProfilePhase.Input))
        {
            UpdateInput();
            UpdateMouseCursor();
            UpdateMouse();
        }

        using (FrameProfile.Measure(FrameProfilePhase.UiUpdate))
            _uiRenderer?.Update(gameTime);

        if (!_loaded)
        {
            _loaded = true;
        }

        var timesToTick = _tickTimeStep.Update(gameTime);

        if (timesToTick > 0)
        {
            LastTickTime = 0;

            for (var i = 0; i < timesToTick; i++)
            {
                using var simulationProfile = FrameProfile.Measure(FrameProfilePhase.Simulation);
                var tick = new MicroStopwatch();
                tick.Start();

                var transaction = StartTransaction("GameTick", "gameloop.tick");
                GameSparker.CurrentPhase.BeginGameTick();
                GameSparker.GameTick();
                GameSparker.CurrentPhase.GameTick();
                GameSparker.CurrentPhase.EndGameTick();
                transaction.Finish();

                LastTickTime += tick.ElapsedMicroseconds;
            }

            LastTickCount = timesToTick;
        }

        {
            using var asyncProfile = FrameProfile.Measure(FrameProfilePhase.AsyncWork);
            var transaction = StartTransaction("GameThreadContext", "gameloop.gamethread");
            var t = new MicroStopwatch();
            t.Start();
            if (GameThreadContext.EnsureInstalled().ExecutePendingTasks())
                LastAsyncTime = t.ElapsedTicks * (1000000D / Stopwatch.Frequency);
            transaction.Finish();
        }

        // Dispose any phases that were popped/replaced this frame.
        // Must happen after all game logic to avoid disposal during event handlers.
        GameSparker.Phases.FlushDisposals();

        // A disposed race phase may have released a gamemode plugin. Checked here rather
        // than where the release happens: that frame's stack is gone by now, so a forced
        // collection can actually see whether the assembly was let go.
#if !NFMW_PREVIEW
        PluginUnloadVerifier.Verify();
#endif
        UpdateDiscordPresence();
        UpdateMouseCursor();
    }

    /// <summary>Brings the renderer, UI and input state up. Public so the browser head can boot the
    /// game itself - see <see cref="CreateForBrowser"/>.</summary>
    public void Initialize()
    {
#if !NFMW_PREVIEW
        // The asset-preview head ships no cimgui archive; every use below is null-guarded.
        ImguiRenderer = new SdlImGuiRenderer(_device, Window);
#endif

        // A cold launch spends minutes here, because constructing the Apos renderer links the shape
        // shader and ANGLE takes that long to translate it. Nothing has been presented at this point
        // - the game loop that would do so has not started - so without this the window is blank for
        // the whole wait. The frame is drawn first so the message is on screen before the compile
        // begins; a cached launch costs a frame nobody notices.
        DrawBootMessage(ShaderCompileMessage);

        _nvg = new AposRenderer(_device);

        // Must be constructed (and GameSparker.UiRenderer assigned) before GameSparker.Load()
        // (called from LoadContent(), which runs after Initialize()) pushes MainMenuPhase - phases
        // register their PhaseBridge with GameSparker.UiRenderer from BasePhase.Enter(), which
        // no-ops silently if it's still null at that point.
        _uiRenderer = new UiRenderer();
        GameSparker.UiRenderer = _uiRenderer;

        // One process-wide clipboard, so no field has to be wired individually. Both heads run
        // through here, and the emscripten backend's own clipboard is what SDL falls back to.
        NFMWorld.Reactor.TextInput.DefaultGetClipboardText = SdlWindow.GetClipboardText;
        NFMWorld.Reactor.TextInput.DefaultSetClipboardText = SdlWindow.SetClipboardText;

        _oldKeyState = SdlWindow.GetKeyboardState();
        var (mouseButtons, mouseX, mouseY) = SdlWindow.GetMouseState();
        _oldMouseState = mouseButtons;
        _oldMousePosition = new Int2(mouseX, mouseY);
        _oldScrollValue = 0;
        InitializeDiscordPresence();
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        DisposeDiscordPresence();

        // Dispose all phases before tearing down CEF and graphics.
        GameSparker.Phases.Shutdown();
        ContentCacheMaintenance.Shutdown();

        if (!OperatingSystem.IsBrowser())
        {
            NFMWorld.Accounts.TimeTrialUploader.FlushPendingSaves();
            NFMWorldLibrary.Files.RaceReplayStore.WhenIdle().GetAwaiter().GetResult();
        }

        _uiRenderer?.Dispose();
        ShadowMapDebugView.Dispose();

        foreach (var shadowRenderTarget in GameSparker.ShadowRenderTargets)
        {
            shadowRenderTarget?.Dispose();
        }

#if !NFMW_PREVIEW
        ImguiRenderer?.Dispose();
#endif
        _nvg?.Dispose();

        // Device before window, and context before either: the device holds GL objects created
        // against the context, and the next two lines destroy the thing they live in. Currently
        // GlGraphicsDevice.Dispose is a no-op on this path (it owns nothing without an EGL context of
        // its own), but the ordering is the contract its own Dispose documents, so it is kept.
        //
        // Disposing the device also tears down the platform behind it (SokolSwapchain owns the
        // platform, and SokolGraphicsDevice.Dispose disposes the swapchain) - which is why the
        // D3D11 device and swapchain go before the window they were created against.
        _device.Dispose();

        // Zero on every backend that did not create a GL context, which SDL_GL_DestroyContext treats
        // as a no-op rather than an error.
        SDL.SDL_GL_DestroyContext(_glContext);
        Window.Dispose();

        // FNA's own FAudio device is cleaned up via FAudioContext.Dispose() on app domain
        // exit, and the direct-FAudio engine (FaudioEngine) lives for the process lifetime.
    }

    /// <summary>Loads effects and content and hands control to GameSparker. Public for the same
    /// reason as <see cref="Initialize"/>.</summary>
    public void LoadContent()
    {
        LoadContentCore(null);
    }

    /// <summary>
    /// Loads effects and content for a single-asset preview instead of the game. The device, the
    /// effects and the cascades come up identically; only what owns the screen differs.
    /// </summary>
    public void LoadContentPreview(ArchivePreviewRequest request)
    {
        LoadContentCore(request);
    }

    private void LoadContentCore(ArchivePreviewRequest? preview)
    {
#if !NFMW_PREVIEW
        ImguiRenderer?.RebuildFontAtlas();
        // Theme lives in the ImGui context the renderer above owns, so it goes where that does.
        if (ImguiRenderer is not null)
            ImGuiTheme.Apply();
#endif

        // NanoVGRenderer (constructed in Initialize(), before this runs) already set
        // IBackend.Backend to the real WorldClientBackend - no DummyBackend stand-in needed anymore.

        // GameSparker.NewGraphicsDevice must be set before Effects.Initialize/GameSparker.Load,
        // since both transitively construct render elements (Ground/Sky/meshes/...) that read it
        // directly (see that field's doc comment).
        GameSparker.GraphicsDevice = _device;
        Effects.Initialize(_device);
        GameSparker.RebuildCascades();

#if NFMW_PREVIEW
        // The preview head only ever shows one asset, so the menus GameSparker.Load builds are not
        // reachable from it.
        GameSparker.LoadPreview(this, preview!);
#else
        if (preview is null)
            GameSparker.Load(this);
        else
            GameSparker.LoadPreview(this, preview);
#endif

        // Only the application half - the config was parsed in Main, before the window existed. See
        // ApplyLoadedSettings, and Main for why the two halves have to happen where they do.
        SettingsMenu.ApplyLoadedSettings();

        // The size the window already has, applied once. The Resized event only fires on a change,
        // and the browser creates its window at the page's size and never resizes it, so without
        // this the UI scale would stay at its initial value there. See OnWindowResized.
        OnWindowResized(Window.Width, Window.Height);
    }

    private void UpdateInput()
    {
        var keys = SdlWindow.GetKeyboardState();
        var imguiWantsKeyboard = ImguiWantsKeyboard;

        // Gamepad and touch deliver through the same key edges as the keyboard: bound pad
        // inputs resolve to their action's key (or a pad-virtual key when unbound on the
        // keyboard), plus a fixed menu mapping (d-pad/stick to arrows, A to Enter, B to
        // Escape) so menus are pad-navigable with any binding set.
        var virtualKeys = _virtualKeys;
        virtualKeys.Clear();
        virtualKeys.UnionWith(GameSparker.TouchPressedKeys);
        var pad = SdlWindow.GetGamepadState();
        SettingsMenu.Bindings.CollectPadKeys(pad, virtualKeys);
        _padNavKeys.Clear();

        // The fixed mapping is menu-only: in an unpaused race South/East are the player's
        // Handbrake/AerialStrafe bindings, and delivering Enter/Escape there would pause the
        // race. Where it does fire it replaces that input's bound delivery for the frame, so
        // South is Enter xor Handbrake's Space, never both on the same press.
        if (pad.IsConnected && GameSparker.CurrentPhase is not RacePhase { IsPaused: false })
        {
            void Fixed(GamepadInput input, Key key)
            {
                if (!pad.IsPressed(input))
                    return;
                foreach (var boundKey in SettingsMenu.Bindings.KeysForPadInput(input))
                    virtualKeys.Remove(boundKey);
                virtualKeys.Add(key);
                _padNavKeys.Add(key);
            }

            Fixed(GamepadInput.DPadUp, Key.Up);
            Fixed(GamepadInput.DPadDown, Key.Down);
            Fixed(GamepadInput.DPadLeft, Key.Left);
            Fixed(GamepadInput.DPadRight, Key.Right);
            Fixed(GamepadInput.South, Key.Enter);
            Fixed(GamepadInput.East, Key.Escape);
        }

        // Real keys merge into the snapshot every consumer polls; pad-virtual keys (>= 0x100000)
        // stay out of the Keys bitfield and travel on the edge events alone.
        var merged = keys;

        foreach (var virtualKey in virtualKeys)
        {
            if ((uint)virtualKey <= 0xFE)
                merged |= virtualKey;
        }

        foreach (var key in AllKeys)
        {
            if (keys[key] && !_oldKeyState[key])
            {
                GameSparker.KeyPressed(key, merged, imguiWantsKeyboard);

                if (key == Key.F9 && !GameSparker.devConsole.IsOpen() && !imguiWantsKeyboard)
                {
                    _yogaDebugPage++;
                    if (_yogaDebugPage > YogaDebugger.MaxPages)
                        _yogaDebugPage = -1;
                }
            }
            else if (!keys[key] && _oldKeyState[key])
            {
                GameSparker.KeyReleased(key, merged, imguiWantsKeyboard);
            }
        }

        // Update saved state. Physical only: virtual keys are diffed against their own set
        // below, and folding them in here would read as phantom keyboard releases next frame.
        _oldKeyState = keys;

        var now = Stopwatch.GetTimestamp();

        foreach (var key in virtualKeys)
        {
            if (!_virtualPrevKeys.Contains(key))
            {
                _virtualHeld[key] = (now, now);

                // The keyboard edge for the same key may have fired just above; deliver once.
                if (!keys[key])
                {
                    GameSparker.PadNavigationDispatch = _padNavKeys.Contains(key);

                    try
                    {
                        GameSparker.KeyPressed(key, merged, imguiWantsKeyboard);
                    }
                    finally
                    {
                        GameSparker.PadNavigationDispatch = false;
                    }
                }
            }
            else if (key is Key.Up or Key.Down or Key.Left or Key.Right
                     && _virtualHeld.TryGetValue(key, out var held)
                     && Stopwatch.GetElapsedTime(held.HeldSince).TotalSeconds >= 0.4
                     && Stopwatch.GetElapsedTime(held.LastRepeat).TotalSeconds >= 0.12)
            {
                // Held pad directions repeat like held SDL keys do, for menu scrolling.
                _virtualHeld[key] = (held.HeldSince, now);
                GameSparker.PadNavigationDispatch = _padNavKeys.Contains(key);

                try
                {
                    GameSparker.KeyRepeated(key, merged, imguiWantsKeyboard);
                }
                finally
                {
                    GameSparker.PadNavigationDispatch = false;
                }
            }
        }

        foreach (var key in _virtualPrevKeys)
        {
            if (virtualKeys.Contains(key))
                continue;
            _virtualHeld.Remove(key);

            if (!keys[key])
                GameSparker.KeyReleased(key, merged, imguiWantsKeyboard);
        }

        _virtualPrevKeys.Clear();
        _virtualPrevKeys.UnionWith(virtualKeys);

        // Edge events alone can drop a key that is still held; let the phase re-assert the
        // physical state before the frame's game tick.
        GameSparker.CurrentPhase.KeyHeld(
            imguiWantsKeyboard || GameSparker.MessageWindow.IsOpen || GameSparker.UiRenderer?.ArchiveBrowserOpen == true,
            merged
        );
    }

    private void UpdateMouseCursor()
    {
        var menuVisible = GameSparker.CurrentPhase is not RacePhase { WantsMouseCursor: false }
                          || GameSparker.devConsole.IsOpen()
                          || GameSparker.MessageWindow.IsOpen;
        var (_, x, y) = SdlWindow.GetMouseState();
        var (visible, warpTo) = _mouseCursor.Update(
            menuVisible,
            Window.HasFocus,
            new System.Numerics.Vector2(x, y),
            new System.Numerics.Vector2(Window.Width, Window.Height),
            lockDuringGameplay: SettingsMenu.LockMouseInGame
        );
        Window.SetRelativeMouseMode(_mouseCursor.Locked);
        if (!visible)
            _mouseDragging = false;

        if (warpTo is { } position)
        {
            Window.WarpMouse(position.X, position.Y);
            _oldMousePosition = new Int2((int)MathF.Round(position.X), (int)MathF.Round(position.Y));
        }

        Window.CursorVisible = visible;
    }

    private static readonly MouseButtons[] MouseButtonsArray = Enum.GetValues<MouseButtons>();

    private void UpdateMouse()
    {
        var (buttons, mouseX, mouseY) = SdlWindow.GetMouseState();
        var mousePosition = new Int2(mouseX, mouseY);
        var scrollValue = SdlWindow.GetScrollWheelValue();

        var ctrlKey = _oldKeyState[Key.LControlKey] || _oldKeyState[Key.RControlKey];
        var shiftKey = _oldKeyState[Key.LShiftKey] || _oldKeyState[Key.RShiftKey];
        var altKey = _oldKeyState[Key.Alt];
        var wantCaptureMouse = GameSparker.devConsole.IsOpen() || ImguiWantsMouse;
        if (GameSparker.devConsole.IsOpen())
            _mouseDragging = false;

        void DispatchButton(MouseButtons button, bool down, int x, int y, MouseButtons state)
        {
            var nfmButton = button switch
            {
                MouseButtons.None => MouseButton.Primary,
                MouseButtons.Primary => MouseButton.Primary,
                MouseButtons.Secondary => MouseButton.Secondary,
                MouseButtons.Middle => MouseButton.Middle,
                MouseButtons.XButton1 => MouseButton.XButton1,
                MouseButtons.XButton2 => MouseButton.XButton2,
                _ => throw new ArgumentOutOfRangeException()
            };

            if (down)
            {
                GameSparker.MousePressed(x, y, wantCaptureMouse, nfmButton, state, ctrlKey, shiftKey, altKey);

                if (!wantCaptureMouse && nfmButton == MouseButton.Primary)
                {
                    _mouseDragging = true;
                    _mouseDragStart = new Int2(x, y);
                }
            }
            else
            {
                GameSparker.MouseReleased(x, y, wantCaptureMouse, nfmButton, state, ctrlKey, shiftKey, altKey);

                if (nfmButton == MouseButton.Primary)
                {
                    _mouseDragging = false;
                }
            }
        }

        while (_mouseButtonEvents.TryDequeue(out var mouseEvent))
        {
            _oldMouseState = mouseEvent.Down
                ? _oldMouseState | mouseEvent.Button
                : _oldMouseState & ~mouseEvent.Button;
            DispatchButton(mouseEvent.Button, mouseEvent.Down, mouseEvent.X, mouseEvent.Y, _oldMouseState);
        }

        foreach (var button in MouseButtonsArray)
        {
            if (buttons.HasFlag(button) != _oldMouseState.HasFlag(button))
                DispatchButton(button, buttons.HasFlag(button), mouseX, mouseY, buttons);
        }

        if (mousePosition.X != _oldMousePosition.X || mousePosition.Y != _oldMousePosition.Y)
        {
            GameSparker.MouseMoved(mouseX, mouseY, wantCaptureMouse, buttons, ctrlKey, shiftKey, altKey);

            if (!wantCaptureMouse && _mouseDragging)
            {
                GameSparker.MouseDragged(
                    mouseX,
                    mouseY,
                    _mouseDragStart.X,
                    _mouseDragStart.Y,
                    MouseButton.Primary,
                    buttons,
                    ctrlKey,
                    shiftKey,
                    altKey
                );
            }

            YogaDebugger.MouseMove(mousePosition.X, mousePosition.Y);
        }

        if (scrollValue != _oldScrollValue)
        {
            var delta = scrollValue - _oldScrollValue;
            GameSparker.MouseScrolled(mouseX, mouseY, delta, wantCaptureMouse, buttons, ctrlKey, shiftKey, altKey);
        }

        _oldMouseState = buttons;
        _oldMousePosition = mousePosition;
        _oldScrollValue = scrollValue;
    }

    /// <summary>
    /// Binds the scissor rect to the whole window. This is the invariant that goes with every
    /// pipeline having scissor testing enabled (<see cref="Effects.ScissorRasterizer"/>): wherever a
    /// render target or viewport is bound, a scissor rect is bound too. A full-target rect is a
    /// no-op, but it has to be *set* rather than left alone, because the ImGui renderer binds one
    /// rect per draw command and never restores it - without this the first 3D draws of the next
    /// frame would be clipped to whatever rectangle ImGui's last widget occupied.
    /// </summary>
    public void SetFullScreenScissor(ICommandBuffer cb)
    {
        cb.SetScissorRect(new ScissorRect(0, 0, Window.Width, Window.Height));
    }

    /// <summary>
    /// Keeps the device's drawable in step with the OS window and the video settings. FNA's
    /// GraphicsDeviceManager did the size half of this on every ApplyChanges; without it the device
    /// keeps rendering into the size it was created at while <see cref="SdlWindow.Width"/>/<see cref="SdlWindow.Height"/>
    /// - and every SDL mouse coordinate - follow the real window. Everything laid out from
    /// <c>Swapchain.Width/Height</c> (the NanoVG canvas and its ortho transform, <c>Scene.Render</c>'s
    /// viewport, the particle/line "Resolution" uniforms) then stays at the old size, so the 2D UI
    /// occupies that corner of the window and input only lands inside it.
    /// <para>
    /// This is also the only place the multisample count can change: it is a backbuffer property, so
    /// it needs a drawable rebuild, and the settings screen requests it from an ImGui callback that
    /// runs with the frame's command buffer already acquired - the one moment a rebuild must not
    /// happen. Requested here, applied here, before anything is drawn.
    /// </para>
    /// </summary>
    /// <summary>
    /// Everything that follows from the window being a new size.
    /// </summary>
    /// <remarks>
    /// Named and shared rather than left inline in the event subscription because it also has to run
    /// once at startup. It was a closure on <see cref="SdlWindow.Resized"/> alone, which is fine on a
    /// desktop where the window is created small and then resized by the settings - but the browser
    /// creates its window at the page's size and then asks for that same size, so SDL sees no change,
    /// sends no event, and the UI scale stayed at its initial 1. That made every screen at any height
    /// lay out as though it were 720 tall: the same pixel-sized menu on a 720p and a 900p page.
    ///
    /// <para>Being idempotent is why calling it unconditionally at startup is safe - every step is a
    /// compare-then-set, and the two calls into the game are cheap.</para>
    /// </remarks>
    private void OnWindowResized(int w, int h)
    {
        EnsureSwapchainMatchesWindow();
        GameSparker.WindowSizeChanged(w, h);
        GameSparker.CurrentPhase.WindowSizeChanged(w, h);
        G.Scale = h / 720f;
    }

    private void EnsureSwapchainMatchesWindow()
    {
        var swapchain = _device.Swapchain;
        var multiSampleCount = Graphics.DesiredMultiSampleCount;

        // The multisample half of this comparison is against AppliedMultiSampleCount rather than
        // MultiSampleCount, and that is not a rename. ISwapchain documents MultiSampleCount as what
        // the device *actually allocated* - the honest answer after clamping - which is exactly what
        // the settings UI wants to display (and does, via AppliedMultiSampleCount). But comparing a
        // *request* against an *allocation* never converges when they differ: the GL backend cannot
        // multisample the default framebuffer at all, so it allocates 0 whatever it is asked for, and
        // `desired != allocated` would rebuild the drawable on every frame forever. Resize is not
        // free (it is a backbuffer rebuild), and on the GL path it would not even help.
        //
        // So the comparison is against the last count actually *requested*, which is what makes it
        // converge: FNA3DSwapchain already tracks this internally and documents the same trap. Here
        // the request is recoverable from the shim, because Resize only ever writes back what it was
        // asked for - so a mismatch means the setting changed, or the window did, and one rebuild is
        // enough. Note a request the backend cannot honour does not loop; it simply takes effect as 0.

        if (Window.Width != swapchain.Width
            || Window.Height != swapchain.Height
            || multiSampleCount != _appliedMultiSampleRequest)
        {
            swapchain.Resize(Window.Width, Window.Height, multiSampleCount == 0 ? 1 : multiSampleCount);
            _appliedMultiSampleRequest = multiSampleCount;
        }
    }

    private void Draw(GameTime gameTime)
    {
        var transaction = StartTransaction("GameDraw", "gameloop.draw");

        var alpha = GameSparker.LowLatency ? 1f : (float)((double)gameTime.ElapsedGameTime.Ticks / TargetElapsedTime.Ticks);

        var t = Stopwatch.StartNew();

        // Before the command buffer, never between AcquireCommandBuffer and Submit: resetting the
        // backbuffer rebuilds the driver's swapchain, which can't happen with a recording (even an
        // immediate-mode one) live. This is the second call site on purpose - the Resized handler
        // covers the common case, this covers anything that changes the window size without one
        // (a fullscreen/borderless toggle that emits no resize event, say) so no frame can render
        // into a drawable that no longer matches the window.
        EnsureSwapchainMatchesWindow();

        // Beside the swapchain check rather than inside it: that method is about the drawable, and
        // this is about the present call. Both are here, before the command buffer, so nothing
        // reaches the device while the frame is being recorded.
        SyncBackendVSync();

        var cb = _device.AcquireCommandBuffer();
        var submitted = false;

        try
        {
            cb.Clear(
                ClearOptions.Color | ClearOptions.Depth | ClearOptions.Stencil,
                new ColorRgba(Color.CornflowerBlue.R / 255f, Color.CornflowerBlue.G / 255f, Color.CornflowerBlue.B / 255f)
            );
            cb.SetViewport(new Graphics.Viewport(0, 0, Window.Width, Window.Height));
            SetFullScreenScissor(cb);

            // Started before the phases render, not after: phases draw their HUD text through
            // TheGraphics (the same NvgContext), and rasterizing a glyph uploads its atlas rectangle
            // through this renderer straight away. Deferred updates still work (the renderer queues
            // them), but starting the frame here means the common case uploads immediately.
            _nvg!.BeginFrame(cb);

            // The frame's render phases, in order: the 3D scene, its overlays, the UI, then NanoVG's
            // flush. Deferred NVG updates still work (the renderer queues them), but BeginFrame above
            // means the common case - a phase drawing HUD text through TheGraphics, which uploads a
            // glyph atlas rectangle straight away - happens immediately.
            using (FrameProfile.Measure(FrameProfilePhase.Scene))
            {
                GameSparker.Render(cb, alpha);
                GameSparker.Render3DOverlays(cb);
            }

            using (FrameProfile.Measure(FrameProfilePhase.UiRender))
                _uiRenderer?.Render();
            if (_yogaDebugPage >= 0)
                YogaDebugger.Render(_yogaDebugPage);

            if (BaseStageRenderingPhase.DebugDisplay)
            {
                FPSCounter.Render();

                if (FrameTrace.IsEnabled)
                {
                    const int x = 250;

                    var messageString = FrameTrace.GetMessageString();

                    G.SetFont(new Font(FontFamily.NotoSans, FontStyle.Plain, 16));
                    G.SetColor(Color.White);
                    G.DrawStringOutlined(messageString, 10, x, Color.Black, 1f);
                }
            }

            using (FrameProfile.Measure(FrameProfilePhase.ShapeFlush))
                _nvg.Render();

#if !NFMW_PREVIEW

            using (FrameProfile.Measure(FrameProfilePhase.ImGui))
            {
                ImguiRenderer?.BeginLayout(gameTime);

                if (ImguiRenderer is not null)
                {
                    GameSparker.RenderImgui();
                    ImguiRenderer.EndLayout(cb);
                }
            }

#endif

            using (FrameProfile.Measure(FrameProfilePhase.Submit))
                _device.Submit(cb);
            submitted = true;
        }
        finally
        {
            // A throw between the acquire and the submit leaves the backend holding its one live
            // command buffer, so every later frame fails in AcquireCommandBuffer and that error
            // hides whatever actually broke this one.
            if (!submitted)
                AbandonFrame(cb);
        }

        using (FrameProfile.Measure(FrameProfilePhase.Present))
            _device.Swapchain.Present();

        LastFrameTime = t.ElapsedMilliseconds;

        transaction.Finish();
    }

    /// <summary>
    /// Hands a command buffer back after a frame that threw, logging whatever refuses to be
    /// released: a failure here must not replace the exception that abandoned the frame.
    /// </summary>
    private void AbandonFrame(ICommandBuffer cb)
    {
        try
        {
            _device.AbandonCommandBuffer(cb);
        }
        catch (Exception ex)
        {
            Logging.Warning($"Could not release the failed frame's command buffer: {ex.Message}");
        }
    }

    /// <summary>
    /// What the boot frame says while the shape shader is being linked.
    /// </summary>
    private const string ShaderCompileMessage =
        "Compiling shaders...";

    /// <summary>
    /// Presents a frame carrying <paramref name="message"/>, for the waits that happen before the
    /// game loop starts.
    ///
    /// This is the frame prologue out of <see cref="Draw"/> and nothing else - no phases, no NVG, no
    /// game state - because it exists to run before any of that is alive. It is kept separate rather
    /// than extracted from Draw because the two genuinely differ: this one draws its own text through
    /// ImGui and has no <c>_nvg</c>, no <c>_uiRenderer</c> and no phases to call.
    ///
    /// Presented repeatedly rather than once, up to a small cap, because the first frame ImGui
    /// produces can carry no geometry at all - the font atlas it needs is built as a texture the
    /// backend creates on that same frame - and a single frame would then present the clear colour
    /// and nothing else. The loop stops as soon as there is something to draw, so the normal case
    /// costs one frame.
    /// </summary>
    private void DrawBootMessage(string message)
    {
        // Nothing to draw the message with when there is no ImGui.
#if NFMW_PREVIEW

        return;
#else

        if (ImguiRenderer is null)
            return;

        var vertices = 0;

        for (var attempt = 0; attempt < BootMessageFrameLimit; attempt++)
        {
            vertices = DrawBootFrame(message);

            if (vertices > 0)
                return;
        }

        // The two numbers that separate the ways this can come out blank: no vertices means ImGui had
        // nothing to draw, a zero display size means it drew geometry that the projection then scaled
        // to nothing. Reported together because the symptom on screen is identical either way.
        Logging.Warning(
            $"The boot message drew no geometry in {BootMessageFrameLimit} frames "
            + $"({vertices} vertices, display size {ImGui.GetIO().DisplaySize})."
        );
#endif
    }

    private const int BootMessageFrameLimit = 5;

    /// <summary>Presents one frame of <paramref name="message"/>; returns its vertex count.</summary>
    private int DrawBootFrame(string message)
    {
        EnsureSwapchainMatchesWindow();

        var cb = _device.AcquireCommandBuffer();
        var submitted = false;

        try
        {
            cb.Clear(
                ClearOptions.Color | ClearOptions.Depth | ClearOptions.Stencil,
                new ColorRgba(Color.CornflowerBlue.R / 255f, Color.CornflowerBlue.G / 255f, Color.CornflowerBlue.B / 255f)
            );
            cb.SetViewport(new Viewport(0, 0, Window.Width, Window.Height));
            SetFullScreenScissor(cb);

            ImguiRenderer!.BeginLayout(new GameTime(TimeSpan.Zero, TimeSpan.Zero));

            if (ImGui.Begin(
                "##boot",
                ImGuiWindowFlags.NoTitleBar
                | ImGuiWindowFlags.NoResize
                | ImGuiWindowFlags.NoMove
                | ImGuiWindowFlags.NoSavedSettings
                | ImGuiWindowFlags.NoInputs
                | ImGuiWindowFlags.AlwaysAutoResize
            ))
            {
                ImGui.TextUnformatted(message);
            }

            ImGui.End();
            ImguiRenderer.EndLayout(cb);

            _device.Submit(cb);
            submitted = true;
        }
        finally
        {
            if (!submitted)
                AbandonFrame(cb);
        }

        _device.Swapchain.Present();

        return ImGui.GetDrawData().TotalVtxCount;
    }

    // Ported from FNA/src/Game.cs's Tick()/AdvanceElapsedTime()/UpdateEstimatedSleepPrecision() -
    // the manual loop below previously reset its elapsed-time tracking to `now` every iteration
    // instead of carrying the accumulator's remainder into the next frame, and assumed a fixed
    // 1ms Thread.Sleep precision instead of measuring it - both cause a fixed-timestep cap (e.g.
    // 63fps) to systematically undershoot (61-62fps) since every frame's sleep/spin overshoot past
    // TargetElapsedTime was silently discarded rather than subtracted back out of the next frame's
    // budget. This is independent of vsync (matches the report that toggling vsync didn't help).
    private const int PreviousSleepTimeCount = 128; // must be a power of 2 for the bitmask below
    private const int SleepTimeMask = PreviousSleepTimeCount - 1;

    private static readonly TimeSpan[] previousSleepTimes =
        Enumerable.Repeat(TimeSpan.FromMilliseconds(1), PreviousSleepTimeCount).ToArray();

    private static int sleepTimeIndex;
    private static TimeSpan worstCaseSleepPrecision = TimeSpan.FromMilliseconds(1);
    private static TimeSpan accumulatedElapsedTime;
    private static long previousTicks;

    private static TimeSpan AdvanceElapsedTime(Stopwatch stopwatch)
    {
        var currentTicks = stopwatch.Elapsed.Ticks;
        var timeAdvanced = TimeSpan.FromTicks(currentTicks - previousTicks);
        accumulatedElapsedTime += timeAdvanced;
        previousTicks = currentTicks;

        return timeAdvanced;
    }

    private static void UpdateEstimatedSleepPrecision(TimeSpan timeSpentSleeping)
    {
        var upperTimeBound = TimeSpan.FromMilliseconds(4);

        if (timeSpentSleeping > upperTimeBound)
        {
            timeSpentSleeping = upperTimeBound;
        }

        if (timeSpentSleeping >= worstCaseSleepPrecision)
        {
            worstCaseSleepPrecision = timeSpentSleeping;
        }
        else if (previousSleepTimes[sleepTimeIndex] == worstCaseSleepPrecision)
        {
            var maxSleepTime = TimeSpan.MinValue;

            foreach (var t in previousSleepTimes)
            {
                if (t > maxSleepTime)
                    maxSleepTime = t;
            }

            worstCaseSleepPrecision = maxSleepTime;
        }

        previousSleepTimes[sleepTimeIndex] = timeSpentSleeping;
        sleepTimeIndex = (sleepTimeIndex + 1) & SleepTimeMask;
    }

    /// <summary>
    /// Builds the game for the browser head in NFMWorld.Browser.
    ///
    /// The constructor is private because <see cref="Main"/> is the only desktop entry point, and
    /// this is the second one: on browser the host is a page rather than a process, so the context,
    /// the present callback and the swap interval all come from the platform layer and the frame
    /// loop is requestAnimationFrame's. Everything after the device exists is the same code either
    /// way, which is why this delegates to the constructor rather than reimplementing it.
    /// </summary>
    /// <param name="renderer">
    /// Which backend the head chose. <see cref="Renderer.WebGpu"/> needs
    /// <paramref name="webGpuDevice"/>; <see cref="Renderer.Angle"/> is WebGL2 on this path.
    /// </param>
    /// <param name="getProcAddress">
    /// The browser's entry-point source: <c>WebGlContext.Create</c> for WebGL2, or
    /// <c>WgpuNativeContext.Instance</c> for WebGPU.
    /// </param>
    /// <param name="webGpuDevice">
    /// The page's <c>GPUDevice</c>, from <c>WgpuNativeContext.AcquireDevice</c>. The page has to
    /// create it: adapter and device requests answer through promises, which a synchronous boot
    /// never runs.
    /// </param>
    public static WorldGame CreateForBrowser(
        Renderer renderer,
        INativeContext getProcAddress,
        int width,
        int height,
        Action? present = null,
        Action<int>? setSwapInterval = null,
        Action<int, int>? resizeDrawable = null,
        nint webGpuDevice = 0
    )
    {
        ArgumentNullException.ThrowIfNull(getProcAddress);
        _renderer = renderer;

        return new WorldGame(getProcAddress, width, height, present, setSwapInterval, resizeDrawable, webGpuDevice);
    }

    /// <summary>
    /// One frame: pump input, advance the clock, then update and draw.
    ///
    /// Split out of <see cref="Main"/>'s loop because a browser cannot run that loop - sleeping and
    /// spinning on the main thread would block the page. The browser head calls this once per
    /// requestAnimationFrame instead, with the same stopwatch, so the timing state
    /// (<see cref="AdvanceElapsedTime"/>'s accumulator) is shared rather than duplicated.
    /// </summary>
    /// <param name="stopwatch">
    /// The loop's clock, started before the first frame. Passed in rather than owned here so both
    /// callers measure from the same origin and a frame's delta is the time since the last call.
    /// </param>
    public void Tick(Stopwatch stopwatch)
    {
        FrameProfile.BeginFrame();

        try
        {
            // The browser's ThreadPool can leave the ambient context null between frames.
            GameThreadContext.EnsureInstalled();

            Window.PumpEvents();

            AdvanceElapsedTime(stopwatch);

            TimeSpan frameElapsed;

            if (IsFixedTimeStep)
            {
                // Carry overshoot into the next frame rather than losing elapsed time.
                frameElapsed = TargetElapsedTime;
                accumulatedElapsedTime -= TargetElapsedTime;
            }
            else
            {
                frameElapsed = accumulatedElapsedTime;
                accumulatedElapsedTime = TimeSpan.Zero;
            }

            var gameTime = new GameTime(stopwatch.Elapsed, frameElapsed);
            Update(gameTime);
            Draw(gameTime);
        }
        finally
        {
            FrameProfile.EndFrame();
        }
    }

    /// <summary>The desktop entry point. The browser head has its own in NFMWorld.Browser.</summary>
    public static void Main(string[] args)
    {
        if (args.Contains(NFMWorld.Discord.DiscordLaunch.Argument))
            System.Environment.CurrentDirectory = AppContext.BaseDirectory;

        // Before anything else: the runtime only reads its dump settings as it starts. Returns
        // the child's exit code when it relaunched us, -1 when it did not.
        if (RelaunchForCrashDumps(args) is var dumpExit and >= 0)
            System.Environment.Exit(dumpExit);

        // The graphics layer below this app references no logging stack of its own - see
        // GraphicsDiagnostics - so this is where its diagnostics reach the log rather than being
        // dropped. Wired before anything creates a device, because the first message the D3D11 backend
        // raises is the shader cache's location, from the device's own constructor.
        GraphicsDiagnostics.Warning = message => Logging.Debug(message);

        // The level above it, parsed before the sokol backend is validated because that validation
        // only applies to the arm that will use it. The check used to run unconditionally, which made
        // it a gate on the whole process rather than on sokol: on Linux it reported that
        // "D3d11 is only vendored for Windows (see native/ in NFMWorld.Graphics.Sokol)" while
        // --backend=desktopgl was starting, naming a subsystem that renderer never touches. Nothing
        // about the check's message is wrong for the case it was written for - it was simply being
        // asked about a backend that is not in play.
        _renderer = ParseRenderer(args);

#if ANGLE
        // Only meaningful on the ANGLE arm, but parsed unconditionally for the same reason
        // --sokol-backend is: a typo is reported on every path rather than only the one it was meant
        // for, and the message naming the valid values is the whole point of the loud throw in
        // AngleSelection.Parse. AngleSelection lives in NFMWorld.Graphics.OpenGL, which the exe only
        // references under the define, so this has to be inside it as well.
        _angleSelection = AngleSelection.Parse(args);
#endif

        // NativeLibrary.SetDllImportResolver is scoped to the assembly that DECLARES the
        // [DllImport], not the assembly that calls it - so every project with its own P/Invoke
        // declarations against a "libs/<arch>/..." deployment layout needs its own registration.
        // NFMWorld.Audio.FAudioBindings.FAudio's assembly registers its own resolver in
        // FaudioEngine's static ctor (a resolver can only be set once per assembly) - not
        // registered again here.
        NativeLibrary.SetDllImportResolver(typeof(WorldGame).Assembly, ImportResolver);
        NativeLibrary.SetDllImportResolver(typeof(SDL).Assembly, ImportResolver);

        if (args.Any(arg => arg.StartsWith("--sx-harness=", StringComparison.Ordinal)))
        {
            RunSxHarness(args);

            return;
        }

        IDisposable? updateLease = null;
        var blockStartup = false;
        AcquireUpdateLease(ref updateLease, ref blockStartup);
        using var heldUpdateLease = updateLease;

        if (blockStartup)
            return;

        var serverEnvironmentArgument = args.LastOrDefault(arg =>
            arg.StartsWith(ServerEnvironmentArgumentPrefix, StringComparison.Ordinal));
        ArchiveEndpoint.SetClientEnvironment(serverEnvironmentArgument?[ServerEnvironmentArgumentPrefix.Length..]);
        BackendGameSparker.Load(isHeadless: false);

        // todo

        if (SettingsMenu.TrySelectRenderer(ref _renderer, ref _angleSelection))
        {
            Logging.Info($"Overriden renderer: {_renderer} (ANGLE: {_angleSelection})");
        }

        // The persisted settings, parsed here rather than in LoadContent where they used to be - and
        // the ordering is the entire point of the split. The two GL renderers bake the multisample
        // count into the window's pixel format when the context is created, which the constructor
        // below does, so the value has to be known before it runs or the MSAA setting can never reach
        // the context. Application still happens in LoadContent (ApplyLoadedSettings), because
        // ApplySettings needs the game that does not exist yet.
        //
        // Must follow LoadFnaRenderer: that is what writes the FNA3D_FORCE_DRIVER hint GetFna3DRenderer
        // reads back for _selectedRenderer, and this parses the same keys.
        SettingsMenu.LoadConfigValues();

        if (args.Contains(GraphicsRecoveryArgument) || !string.IsNullOrEmpty(ReadStartupStatus()))
        {
            RunGraphicsRecovery(args);

            return;
        }

        WriteStartupStatus($"Starting {SettingsMenu.SelectedRendererName}. The previous launch did not finish initializing.");
        WorldGame? program = null;

        try
        {
            program = new WorldGame();
            GameSparker.Game = program;
            program.Initialize();
            program.InitializeUpdates(args);
            program.LoadContent();
        }
        catch (Exception ex)
        {
            RecoverFailedStartup(program, args, ex);

            return;
        }

        if (program is null)
            return;
        var firstFrame = true;

        // Set after loading, which is better served by the default mode.
        System.Runtime.GCSettings.LatencyMode = System.Runtime.GCLatencyMode.SustainedLowLatency;

        // Manual game loop replacing XNA's Game.Run() - timing algorithm ported from FNA's own
        // Game.Tick() (see AdvanceElapsedTime/UpdateEstimatedSleepPrecision above) so a fixed-cap
        // target (e.g. 63fps) holds precisely instead of drifting.
        var stopwatch = Stopwatch.StartNew();

        while (!program.Window.ShouldQuit)
        {
            // Pacing only: the browser head has no sleep or spin available on the main thread,
            // and requestAnimationFrame already paces it, so it drives Tick directly instead.

            if (program.IsFixedTimeStep)
            {
                // Coarse-sleep down to the estimated OS sleep precision, then spin-wait the rest -
                // avoids oversleeping past the target on platforms where Sleep(1) isn't accurate.

                while (accumulatedElapsedTime + worstCaseSleepPrecision < program.TargetElapsedTime)
                {
                    Thread.Sleep(1);
                    UpdateEstimatedSleepPrecision(AdvanceElapsedTime(stopwatch));
                }

                while (accumulatedElapsedTime < program.TargetElapsedTime)
                {
                    Thread.SpinWait(1);
                    AdvanceElapsedTime(stopwatch);
                }
            }

            try
            {
                program.Tick(stopwatch);
            }
            catch (Exception ex) when (firstFrame)
            {
                RecoverFailedStartup(program, args, ex);

                return;
            }

            if (firstFrame)
            {
                WriteStartupStatus("");
                firstFrame = false;
            }
        }

        var updaterOwnsRestart = false;
        var cleanShutdown = false;

        try
        {
            program.Dispose();
            cleanShutdown = true;
        }
        finally
        {
            program.FinishUpdates(cleanShutdown, ref updaterOwnsRestart);
        }

        if (!updaterOwnsRestart && program._restartRequested)
        {
            if (program._restartServerEnvironment is { } environment)
            {
                var restartArgs = args.Where(arg =>
                    !arg.StartsWith(ServerEnvironmentArgumentPrefix, StringComparison.Ordinal));
                args = environment == "default"
                    ? restartArgs.ToArray()
                    : restartArgs.Append(ServerEnvironmentArgumentPrefix + environment).ToArray();
            }

            Relaunch(args);
        }
    }

    private static IntPtr ImportResolver(string libraryName, Assembly assembly, DllImportSearchPath? searchPath)
    {
        static string GetPlatformName()
        {
            if (OperatingSystem.IsWindows())
            {
                return "windows";
            }

            if (OperatingSystem.IsMacOS())
            {
                return "osx";
            }

            if (OperatingSystem.IsLinux())
            {
                return "linux";
            }

            if (OperatingSystem.IsFreeBSD())
            {
                return "freebsd";
            }

            if (OperatingSystem.IsAndroid())
            {
                return "android";
            }

            // What is this platform??
            return "unknown";
        }

        if (OperatingSystem.IsIOS() || OperatingSystem.IsTvOS() || OperatingSystem.IsBrowser())
        {
            return NativeLibrary.GetMainProgramHandle(); // statically linked
        }

        string os = GetPlatformName();
        string cpu = RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant();
        string wordsize = (IntPtr.Size * 8).ToString();

        var newLibraryName = libraryName switch
        {
            "SDL3" => os switch
            {
                "windows" => "SDL3.dll",
                "osx" => "libSDL3.0.dylib",
                "linux" or "freebsd" or "netbsd" => "libSDL3.so.0",
                _ => throw new PlatformNotSupportedException(
                    $"Unsupported platform: {os}, please update {nameof(ImportResolver)}"
                )
            },
            "FNA3D" => os switch
            {
                "windows" => "FNA3D.dll",
                "osx" => "libFNA3D.0.dylib",
                "linux" or "freebsd" or "netbsd" => "libFNA3D.so.0",
                _ => throw new PlatformNotSupportedException(
                    $"Unsupported platform: {os}, please update {nameof(ImportResolver)}"
                )
            },
            "FAudio" => os switch
            {
                "windows" => "FAudio.dll",
                "osx" => "libFAudio.0.dylib",
                "linux" or "freebsd" or "netbsd" => "libFAudio.so.0",
                _ => throw new PlatformNotSupportedException(
                    $"Unsupported platform: {os}, please update {nameof(ImportResolver)}"
                )
            },
            "dav1dfile" => os switch
            {
                "windows" => "dav1dfile.dll",
                "osx" => "dav1dfile.1.dylib",
                "linux" or "freebsd" or "netbsd" => "dav1dfile.so.0",
                _ => throw new PlatformNotSupportedException(
                    $"Unsupported platform: {os}, please update {nameof(ImportResolver)}"
                )
            },
            "SDL2" => os switch
            {
                "windows" => "SDL2.dll",
                "osx" => "libSDL2-2.0.0.dylib",
                "linux" or "freebsd" or "netbsd" => "libSDL2-2.0.so.0",
                _ => throw new PlatformNotSupportedException(
                    $"Unsupported platform: {os}, please update {nameof(ImportResolver)}"
                )
            },
            "steam_api" or "steam_api64" => os switch
            {
                "windows" => wordsize is "64" ? "steam_api64.dll" : "steam_api.dll",
                "osx" => "libsteam_api.dylib",
                "linux" or "freebsd" or "netbsd" => "libsteam_api.so",
                _ => throw new PlatformNotSupportedException(
                    $"Unsupported platform: {os}, please update {nameof(ImportResolver)}"
                )
            },
            _ => os switch
            {
                "windows" => $"{libraryName}.dll",
                "osx" => $"lib{libraryName}.dylib",
                "linux" or "freebsd" or "netbsd" => $"lib{libraryName}.so",
                _ => throw new PlatformNotSupportedException(
                    $"Unsupported platform: {os}, please update {nameof(ImportResolver)}"
                )
            }
        };

        var dir = os switch
        {
            "windows" => cpu switch
            {
                "arm64" or "armv8" or "armv8-a" or "aarch64" or "arm64-v8a" => "arm64",
                "x64" or "x86_64" or "amd64" => "x64",
                "x86" or "x86_32" or "i386" => "x86",
                _ => throw new PlatformNotSupportedException(
                    $"Unsupported CPU architecture: {cpu}, please update {nameof(ImportResolver)}"
                )
            },
            "osx" => "osx",
            "linux" or "freebsd" or "netbsd" => cpu switch
            {
                "arm32" or "armv7" or "aarch32" or "armeabi-v7a" => "libarmhf",
                "arm64" or "armv8" or "armv8-a" or "aarch64" or "arm64-v8a" => "libaarch64",
                "x64" or "x86_64" or "amd64" => "lib64",
                "x86" or "x86_32" or "i386" => "lib32",
                _ => throw new PlatformNotSupportedException(
                    $"Unsupported CPU architecture: {cpu}, please update {nameof(ImportResolver)}"
                )
            },
            "android" => cpu switch
            {
                "arm32" or "armv7" or "aarch32" or "armeabi-v7a" => "android-armeabi-v7a",
                "arm64" or "armv8" or "armv8-a" or "aarch64" or "arm64-v8a" => "android-arm64-v8a",
                "x64" or "x86_64" or "amd64" => "android-x86_64",
                "x86" or "x86_32" or "i386" => "android-x86",
                _ => throw new PlatformNotSupportedException(
                    $"Unsupported CPU architecture: {cpu}, please update {nameof(ImportResolver)}"
                )
            },
            _ => throw new PlatformNotSupportedException($"Unsupported platform: {os}, please update {nameof(ImportResolver)}")
        };

        // Anchor to the app base directory rather than the process working directory:
        // dlopen treats a slash-containing name as a path relative to the CWD (ignoring
        // LD_LIBRARY_PATH), so a relative "libs/..." only resolves when launched from the
        // output folder. AppContext.BaseDirectory is always the output folder.
        return NativeLibrary.Load(Path.Combine(AppContext.BaseDirectory, "libs", dir, newLibraryName));
    }
}
