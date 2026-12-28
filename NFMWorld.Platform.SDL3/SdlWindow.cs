extern alias SDL3New;
using System.Runtime.InteropServices;
using NFMWorld.DriverInterface;
using SDL3New::SDL3;

namespace NFMWorld.Platform.SDL3;

/// <summary>
/// SDL3-backed window/event-pump layer: window creation/resize/fullscreen, an event pump
/// translating SDL_EVENT_WINDOW_RESIZED/SDL_EVENT_TEXT_INPUT/keyboard/mouse events into
/// NFMWorld.DriverInterface.Key/Keys/MouseButtons, and the raw native window handle so
/// NFMWorld.Graphics.FNA3D (or another backend) can create its device against the same window.
/// Replaces FNA's Game/GraphicsDeviceManager window ownership (see WorldGame.cs).
/// </summary>
public sealed class SdlWindow : IDisposable
{
    private readonly IntPtr _window;
    private bool _disposed;
    private bool _relativeMouseModeRequested;
    private bool _fullscreenPending;
    private bool _fullscreenRetryOnFocus;
    private int _fullscreenWidth;
    private int _fullscreenHeight;
    private int _windowedWidth;
    private int _windowedHeight;
    private bool _windowedSizePending;
    private int _logicalWidth;

    private int _logicalHeight;

    // The Metal view SDL_Metal_CreateView added over the window, or zero until a backend asks for
    // its layer. Nothing destroys it with the window, so Dispose does.
    private IntPtr _metalView;

    // SDL input uses window coordinates; the game uses drawable pixels.
    private static float _mouseScaleX = 1;
    private static float _mouseScaleY = 1;
    private bool _borderlessDesktop;
    private bool _borderlessPending;

    // Cumulative scroll accumulator, mirroring XNA's MouseState.ScrollWheelValue (120 units per
    // notch, i.e. WHEEL_DELTA) - static since there is only ever one live SdlWindow per process,
    // matching GetKeyboardState/GetMouseState's existing static-polling pattern. Only the vertical
    // axis accumulates here (XNA's legacy MouseState has no horizontal scroll value); consumers
    // that want the raw per-event x/y delta (e.g. ImGui) should subscribe to MouseWheel directly.
    private static int _scrollWheelValue;


    // First connected gamepad, opened on ADDED (or on the first poll that finds one) and polled
    // once per PumpEvents; the snapshot is static for the same reason _scrollWheelValue is.
    private IntPtr _gamepad;
    private uint _gamepadId;
    private static GamepadState _gamepadState;

    public bool BorderlessDesktop
    {
        get => _borderlessDesktop;
        set
        {
            if (_borderlessDesktop == value)
                return;
            _borderlessDesktop = value;
            _borderlessPending = value;
            if (value)
                _windowedSizePending = false;
        }
    }

    public void RefreshBorderlessDesktop() => _borderlessPending = _borderlessDesktop;

    public bool RequestedFullscreen { get; private set; }

    public IntPtr Handle => _window;

    /// <summary>Drawable dimensions in pixels, including Retina pixel density.</summary>
    public int Width { get; private set; }

    public int Height { get; private set; }
    public bool ShouldQuit { get; private set; }

    public void RequestClose() => ShouldQuit = true;

    public void SetFullscreenResolution(int width, int height)
    {
        if (_fullscreenWidth == width && _fullscreenHeight == height)
            return;
        _fullscreenWidth = width;
        _fullscreenHeight = height;
        _fullscreenPending = true;
    }

    /// <summary>Raised when the drawable dimensions change, in pixels.</summary>
    public event Action<int, int>? Resized;

    /// <summary>Raised on SDL_EVENT_KEY_DOWN/SDL_EVENT_KEY_UP.</summary>
    public event Action<Key, bool /* down */, bool /* repeat */>? KeyChanged;

    /// <summary>Raised on SDL_EVENT_TEXT_INPUT, once per decoded character.</summary>
    public event Action<char>? TextInput;

    public event Action<MouseButtons, int, int>? MouseButtonDown;
    public event Action<MouseButtons, int, int>? MouseButtonUp;
    public event Action<int, int>? MouseMoved;

    /// <summary>Raised on SDL_EVENT_MOUSE_WHEEL with (x, y) scroll amounts.</summary>
    public event Action<float, float>? MouseWheel;

    private SdlWindow(IntPtr window, int width, int height)
    {
        _window = window;
        Width = width;
        Height = height;
        _logicalWidth = width;
        _logicalHeight = height;
        RefreshSize();
        RequestedFullscreen = Fullscreen;
        MouseWheel += (_, y) => _scrollWheelValue += (int)(y * 120);
    }

    /// <summary>
    /// Creates an SDL3 window. <paramref name="extraFlags"/> lets a graphics backend inject the
    /// window flags it needs at creation time (e.g. SDL_WINDOW_OPENGL) without SdlWindow itself
    /// depending on any particular graphics backend.
    /// </summary>
    public static SdlWindow Create(
        string title,
        int width,
        int height,
        bool resizable = true,
        bool highPixelDensity = true,
        SDL.SDL_WindowFlags extraFlags = default
    )
    {
        if (!SDL.SDL_Init(SDL.SDL_InitFlags.SDL_INIT_VIDEO | SDL.SDL_InitFlags.SDL_INIT_GAMEPAD))
            throw new InvalidOperationException($"SDL_Init failed: {SDL.SDL_GetError()}");

        var flags = extraFlags;

        return CreateCore(title, width, height, resizable, highPixelDensity, flags);
    }

    /// <summary>
    /// Same as <see cref="Create(string,int,int,bool,bool,SDL.SDL_WindowFlags)"/>, but takes the
    /// extra window flags as a raw bitmask instead of <c>SDL3.Core</c>'s <c>SDL.SDL_WindowFlags</c>
    /// enum, so a graphics backend can forward what the native library hands it without this
    /// project's SDL3 types leaking into that backend's public API. See
    /// <c>NFMWorld.Graphics.FNA3D.FNA3DInterop.PrepareWindowAttributes</c>'s callers.
    /// </summary>
    public static SdlWindow Create(
        string title,
        int width,
        int height,
        ulong extraFlagsRaw,
        bool resizable = true,
        bool highPixelDensity = true
    )
    {
        if (!SDL.SDL_Init(SDL.SDL_InitFlags.SDL_INIT_VIDEO | SDL.SDL_InitFlags.SDL_INIT_GAMEPAD))
            throw new InvalidOperationException($"SDL_Init failed: {SDL.SDL_GetError()}");

        return CreateCore(title, width, height, resizable, highPixelDensity, (SDL.SDL_WindowFlags)extraFlagsRaw);
    }

    /// <summary>Creates windows that are never shown, for scripted runs that only draw offscreen.</summary>
    public static bool Headless { get; set; }

    private static SdlWindow CreateCore(
        string title,
        int width,
        int height,
        bool resizable,
        bool highPixelDensity,
        SDL.SDL_WindowFlags flags
    )
    {
        if (resizable)
            flags |= SDL.SDL_WindowFlags.SDL_WINDOW_RESIZABLE;
        if (highPixelDensity)
            flags |= SDL.SDL_WindowFlags.SDL_WINDOW_HIGH_PIXEL_DENSITY;
        if (Headless)
            flags |= SDL.SDL_WindowFlags.SDL_WINDOW_HIDDEN;

        var window = SDL.SDL_CreateWindow(title, width, height, flags);

        if (window == IntPtr.Zero)
            throw new InvalidOperationException($"SDL_CreateWindow failed: {SDL.SDL_GetError()}");

        SDL.SDL_StartTextInput(window);

        return new SdlWindow(window, width, height);
    }

    /// <summary>Whether the window currently has input focus. Replaces FNA's <c>Game.IsActive</c>.</summary>
    public bool HasFocus => (SDL.SDL_GetWindowFlags(_window) & SDL.SDL_WindowFlags.SDL_WINDOW_INPUT_FOCUS) != 0;

    public void RequestAttention()
    {
        if (_disposed || OperatingSystem.IsBrowser() || HasFocus)
            return;

        _ = SDL.SDL_FlashWindow(_window, OperatingSystem.IsWindows()
            ? SDL.SDL_FlashOperation.SDL_FLASH_UNTIL_FOCUSED
            : SDL.SDL_FlashOperation.SDL_FLASH_BRIEFLY);
    }

    public bool CursorVisible
    {
        get;
        set
        {
            if (field == value)
                return;
            if (value)
                SDL.SDL_ShowCursor();
            else
                SDL.SDL_HideCursor();
            field = value;
        }
    } = true;

    public void WarpMouse(float x, float y)
        => SDL.SDL_WarpMouseInWindow(_window, x / _mouseScaleX, y / _mouseScaleY);

    public void SetRelativeMouseMode(bool enabled)
    {
        if (_relativeMouseModeRequested == enabled)
            return;
        _relativeMouseModeRequested = enabled;
        if (enabled)
            SDL.SDL_SetHint(SDL.SDL_HINT_MOUSE_RELATIVE_MODE_CENTER, "1");
        if (!SDL.SDL_SetWindowRelativeMouseMode(_window, enabled))
            NFMWorldLibrary.Logging.Warning($"Could not {(enabled ? "capture" : "release")} mouse: {SDL.SDL_GetError()}");
    }

    public bool Fullscreen
    {
        get => (SDL.SDL_GetWindowFlags(_window) & SDL.SDL_WindowFlags.SDL_WINDOW_FULLSCREEN) != 0;
        set
        {
            RequestedFullscreen = value;
            if (value)
                _windowedSizePending = false;

            if (OperatingSystem.IsBrowser())
            {
                if (!SDL.SDL_SetWindowFullscreen(_window, value))
                    throw new InvalidOperationException($"SDL_SetWindowFullscreen failed: {SDL.SDL_GetError()}");

                return;
            }

            // Apply after sizing and event processing, once focus permits fullscreen entry.
            _fullscreenPending = true;
            _fullscreenRetryOnFocus = false;
        }
    }

    private void ApplyPendingFullscreen()
    {
        if (OperatingSystem.IsBrowser() || !_fullscreenPending || (RequestedFullscreen && !HasFocus))
            return;

        _fullscreenPending = false;

        if (RequestedFullscreen && _fullscreenWidth > 0 && _fullscreenHeight > 0)
        {
            var display = SDL.SDL_GetDisplayForWindow(_window);
            if (display == 0)
                display = SDL.SDL_GetPrimaryDisplay();

            if (!SDL.SDL_GetClosestFullscreenDisplayMode(
                display,
                _fullscreenWidth,
                _fullscreenHeight,
                0,
                true,
                out var mode
            ))
            {
                RejectFullscreenChange(
                    $"Cannot select fullscreen resolution {_fullscreenWidth} x {_fullscreenHeight}: {SDL.SDL_GetError()}"
                );

                return;
            }

            if (!SDL.SDL_SetWindowFullscreenMode(_window, ref mode))
            {
                RejectFullscreenChange($"SDL_SetWindowFullscreenMode failed: {SDL.SDL_GetError()}");

                return;
            }
        }

        if (!SDL.SDL_SetWindowFullscreen(_window, RequestedFullscreen))
        {
            RejectFullscreenChange($"SDL_SetWindowFullscreen failed: {SDL.SDL_GetError()}");

            return;
        }

        var synchronized = SDL.SDL_SyncWindow(_window);
        _fullscreenRetryOnFocus = !synchronized || Fullscreen != RequestedFullscreen;
        RefreshSize();
    }

    private void RejectFullscreenChange(string error)
    {
        NFMWorldLibrary.Logging.Warning(error);
        RequestedFullscreen = Fullscreen;
        _fullscreenRetryOnFocus = false;
    }

    private void RefreshSize()
    {
        if (!SDL.SDL_GetWindowSize(_window, out var logicalWidth, out var logicalHeight)
            || logicalWidth <= 0
            || logicalHeight <= 0)
            return;
        var width = logicalWidth;
        var height = logicalHeight;

        // SDL's emscripten backend scales the canvas by the device pixel ratio, so the drawable is
        // larger than the CSS size there too; reporting the CSS size leaves the viewport short.

        if (!SDL.SDL_GetWindowSizeInPixels(_window, out width, out height) || width <= 0 || height <= 0)
            return;
        _logicalWidth = logicalWidth;
        _logicalHeight = logicalHeight;
        _mouseScaleX = width / (float)logicalWidth;
        _mouseScaleY = height / (float)logicalHeight;

        if (Width == width && Height == height)
            return;
        Width = width;
        Height = height;
        Resized?.Invoke(Width, Height);
    }

    private void ApplyPendingBorderless()
    {
        if (OperatingSystem.IsBrowser() || !_borderlessDesktop || !_borderlessPending || Fullscreen)
            return;
        var flags = SDL.SDL_GetWindowFlags(_window);

        if ((flags & SDL.SDL_WindowFlags.SDL_WINDOW_MINIMIZED) != 0)
            return;
        _borderlessPending = false;

        if (!SDL.SDL_GetDisplayBounds(SDL.SDL_GetPrimaryDisplay(), out var bounds))
            throw new InvalidOperationException($"SDL_GetDisplayBounds failed: {SDL.SDL_GetError()}");

        if ((flags & SDL.SDL_WindowFlags.SDL_WINDOW_MAXIMIZED) != 0)
        {
            if (!SDL.SDL_RestoreWindow(_window))
                throw new InvalidOperationException($"SDL_RestoreWindow failed: {SDL.SDL_GetError()}");
            SDL.SDL_SyncWindow(_window);
        }

        if (!SDL.SDL_GetWindowPosition(_window, out var x, out var y)
            || !SDL.SDL_GetWindowSize(_window, out var width, out var height))
            throw new InvalidOperationException($"Cannot query window bounds: {SDL.SDL_GetError()}");

        if (x == bounds.x && y == bounds.y && width == bounds.w && height == bounds.h)
            return;

        if (!SDL.SDL_SetWindowPosition(_window, bounds.x, bounds.y)
            || !SDL.SDL_SetWindowSize(_window, bounds.w, bounds.h))
            throw new InvalidOperationException($"Cannot fit borderless window to primary display: {SDL.SDL_GetError()}");
        SDL.SDL_SyncWindow(_window);
        RefreshSize();
    }

    /// <summary>Whether the window has no title bar/border. Replaces FNA's <c>GameWindow.IsBorderlessEXT</c>.</summary>
    public bool IsBorderlessEXT
    {
        get => (SDL.SDL_GetWindowFlags(_window) & SDL.SDL_WindowFlags.SDL_WINDOW_BORDERLESS) != 0;
        set { if (!SDL.SDL_SetWindowBordered(_window, !value))
            throw new InvalidOperationException($"SDL_SetWindowBordered failed: {SDL.SDL_GetError()}"); }
    }

    public void SetSize(int width, int height)
    {
        if (OperatingSystem.IsBrowser())
        {
            if (!SDL.SDL_SetWindowSize(_window, width, height))
                throw new InvalidOperationException($"SDL_SetWindowSize failed: {SDL.SDL_GetError()}");

            return;
        }

        _windowedWidth = width;
        _windowedHeight = height;
        _windowedSizePending = true;
    }

    private void ApplyPendingWindowedSize()
    {
        if (!_windowedSizePending || RequestedFullscreen || Fullscreen || _borderlessDesktop)
            return;
        _windowedSizePending = false;

        if ((SDL.SDL_GetWindowFlags(_window) & SDL.SDL_WindowFlags.SDL_WINDOW_MAXIMIZED) != 0)
        {
            if (!SDL.SDL_RestoreWindow(_window))
                throw new InvalidOperationException($"SDL_RestoreWindow failed: {SDL.SDL_GetError()}");
            SDL.SDL_SyncWindow(_window);
        }

        RefreshSize();
        var width = Math.Max(1, (int)Math.Round(_windowedWidth * (_logicalWidth / (double)Width)));
        var height = Math.Max(1, (int)Math.Round(_windowedHeight * (_logicalHeight / (double)Height)));

        if (!SDL.SDL_SetWindowSize(_window, width, height))
            throw new InvalidOperationException($"SDL_SetWindowSize failed: {SDL.SDL_GetError()}");
        SDL.SDL_SyncWindow(_window);
        RefreshSize();
    }

    public void SetTitle(string title) => SDL.SDL_SetWindowTitle(_window, title);

    /// <summary>Polls all pending SDL events and dispatches them; sets <see cref="ShouldQuit"/> on quit/close.</summary>
    public unsafe void PumpEvents()
    {
        while (SDL.SDL_PollEvent(out var e))
        {
            switch (e.type)
            {
                case (uint)SDL.SDL_EventType.SDL_EVENT_QUIT:
                case (uint)SDL.SDL_EventType.SDL_EVENT_WINDOW_CLOSE_REQUESTED:
                    ShouldQuit = true;

                    break;

                case (uint)SDL.SDL_EventType.SDL_EVENT_WINDOW_RESIZED:
                case (uint)SDL.SDL_EventType.SDL_EVENT_WINDOW_PIXEL_SIZE_CHANGED:
                case (uint)SDL.SDL_EventType.SDL_EVENT_WINDOW_DISPLAY_SCALE_CHANGED:
                    RefreshSize();
                    RefreshBorderlessDesktop();

                    break;

                case (uint)SDL.SDL_EventType.SDL_EVENT_WINDOW_MOVED:
                case (uint)SDL.SDL_EventType.SDL_EVENT_WINDOW_DISPLAY_CHANGED:
                    RefreshBorderlessDesktop();

                    break;

                case (uint)SDL.SDL_EventType.SDL_EVENT_WINDOW_FOCUS_GAINED:
                    if (!OperatingSystem.IsBrowser() && (_fullscreenRetryOnFocus || RequestedFullscreen != Fullscreen))
                        _fullscreenPending = true;
                    RefreshBorderlessDesktop();

                    break;

                case (uint)SDL.SDL_EventType.SDL_EVENT_KEY_DOWN:
                    KeyChanged?.Invoke(SdlKeyMap.FromScancode(e.key.scancode), true, e.key.repeat);

                    break;

                case (uint)SDL.SDL_EventType.SDL_EVENT_KEY_UP:
                    KeyChanged?.Invoke(SdlKeyMap.FromScancode(e.key.scancode), false, false);

                    break;

                case (uint)SDL.SDL_EventType.SDL_EVENT_TEXT_INPUT:

                    if (TextInput is not null && e.text.text is not null)
                    {
                        var text = Marshal.PtrToStringUTF8((IntPtr)e.text.text);

                        if (text is not null)
                        {
                            foreach (var c in text)
                                TextInput(c);
                        }
                    }

                    break;

                case (uint)SDL.SDL_EventType.SDL_EVENT_MOUSE_MOTION:
                    MouseMoved?.Invoke((int)MathF.Round(e.motion.x * _mouseScaleX), (int)MathF.Round(e.motion.y * _mouseScaleY));

                    break;

                case (uint)SDL.SDL_EventType.SDL_EVENT_MOUSE_BUTTON_DOWN:
                    MouseButtonDown?.Invoke(
                        SdlKeyMap.FromButtonIndex(e.button.button),
                        (int)MathF.Round(e.button.x * _mouseScaleX),
                        (int)MathF.Round(e.button.y * _mouseScaleY)
                    );

                    break;

                case (uint)SDL.SDL_EventType.SDL_EVENT_MOUSE_BUTTON_UP:
                    MouseButtonUp?.Invoke(
                        SdlKeyMap.FromButtonIndex(e.button.button),
                        (int)MathF.Round(e.button.x * _mouseScaleX),
                        (int)MathF.Round(e.button.y * _mouseScaleY)
                    );

                    break;

                case (uint)SDL.SDL_EventType.SDL_EVENT_MOUSE_WHEEL:
                    MouseWheel?.Invoke(e.wheel.x, e.wheel.y);

                    break;

                case (uint)SDL.SDL_EventType.SDL_EVENT_GAMEPAD_ADDED:
                    if (_gamepad == IntPtr.Zero)
                        OpenGamepad(e.gdevice.which);

                    break;

                case (uint)SDL.SDL_EventType.SDL_EVENT_GAMEPAD_REMOVED:
                    if (e.gdevice.which == _gamepadId)
                        CloseGamepad();

                    break;
            }
        }

        ApplyPendingFullscreen();
        ApplyPendingWindowedSize();
        ApplyPendingBorderless();
        RefreshSize();
        PollGamepad();
    }

    /// <summary>The most recent poll of the first connected gamepad; refreshed by <see cref="PumpEvents"/>.</summary>
    public static GamepadState GetGamepadState() => _gamepadState;

    private void OpenGamepad(uint instanceId)
    {
        _gamepad = SDL.SDL_OpenGamepad(instanceId);
        _gamepadId = _gamepad == IntPtr.Zero ? 0 : SDL.SDL_GetGamepadID(_gamepad);
    }

    private void CloseGamepad()
    {
        if (_gamepad != IntPtr.Zero)
            SDL.SDL_CloseGamepad(_gamepad);
        _gamepad = IntPtr.Zero;
        _gamepadId = 0;
        _gamepadState = default;
    }

    private unsafe void PollGamepad()
    {
        if (_gamepad == IntPtr.Zero)
        {
            var ids = (uint*)SDL.SDL_GetGamepads(out var count);

            try
            {
                if (count > 0)
                    OpenGamepad(ids[0]);
            }
            finally
            {
                SDL.SDL_free((IntPtr)ids);
            }
        }

        if (_gamepad == IntPtr.Zero)
        {
            _gamepadState = default;

            return;
        }

        // SDL button ordinals 0..14 are our GamepadInput 1..15, so bit i is SDL button i;
        // the touchpad is SDL 20 but our bit 15.
        var buttons = 0u;

        for (var i = 0; i <= (int)SDL.SDL_GamepadButton.SDL_GAMEPAD_BUTTON_DPAD_RIGHT; i++)
        {
            if (SDL.SDL_GetGamepadButton(_gamepad, (SDL.SDL_GamepadButton)i))
                buttons |= 1u << i;
        }

        if (SDL.SDL_GetGamepadButton(_gamepad, SDL.SDL_GamepadButton.SDL_GAMEPAD_BUTTON_TOUCHPAD))
            buttons |= 1u << (int)(GamepadInput.Touchpad - 1);

        float Axis(SDL.SDL_GamepadAxis axis) =>
            Math.Clamp(SDL.SDL_GetGamepadAxis(_gamepad, axis) / 32767f, -1f, 1f);

        _gamepadState = new GamepadState
        {
            IsConnected = true,
            Buttons = buttons,
            LeftX = Axis(SDL.SDL_GamepadAxis.SDL_GAMEPAD_AXIS_LEFTX),
            LeftY = Axis(SDL.SDL_GamepadAxis.SDL_GAMEPAD_AXIS_LEFTY),
            RightX = Axis(SDL.SDL_GamepadAxis.SDL_GAMEPAD_AXIS_RIGHTX),
            RightY = Axis(SDL.SDL_GamepadAxis.SDL_GAMEPAD_AXIS_RIGHTY),
            LeftTrigger = Math.Max(0f, Axis(SDL.SDL_GamepadAxis.SDL_GAMEPAD_AXIS_LEFT_TRIGGER)),
            RightTrigger = Math.Max(0f, Axis(SDL.SDL_GamepadAxis.SDL_GAMEPAD_AXIS_RIGHT_TRIGGER)),
        };
    }

    /// <summary>Polling-style full keyboard state, replacing FNA's Keyboard.GetState().</summary>
    public static Keys GetKeyboardState()
    {
        var state = SDL.SDL_GetKeyboardState();
        var keys = default(Keys);

        for (var i = 0; i < state.Length; i++)
        {
            if (state[i])
            {
                var key = SdlKeyMap.FromScancode((SDL.SDL_Scancode)i);
                if (key != Key.None)
                    keys |= key;
            }
        }

        return keys;
    }

    /// <summary>Polling-style mouse state, replacing FNA's Mouse.GetState().</summary>
    public static (MouseButtons Buttons, int X, int Y) GetMouseState()
    {
        var flags = SDL.SDL_GetMouseState(out var x, out var y);

        return (SdlKeyMap.FromButtonFlags(flags),
            (int)MathF.Round(x * _mouseScaleX), (int)MathF.Round(y * _mouseScaleY));
    }

    /// <summary>Cumulative scroll value, replacing FNA's <c>MouseState.ScrollWheelValue</c>.</summary>
    public static int GetScrollWheelValue() => _scrollWheelValue;

    /// <summary>The primary display's desktop resolution in pixels.</summary>
    public static unsafe (int Width, int Height) GetPrimaryDesktopResolution()
    {
        var mode = SDL.SDL_GetDesktopDisplayMode(SDL.SDL_GetPrimaryDisplay());

        if (mode == null)
            throw new InvalidOperationException($"SDL_GetDesktopDisplayMode failed: {SDL.SDL_GetError()}");

        return (mode->w, mode->h);
    }

    /// <summary>
    /// Supported fullscreen modes for the window's display, or the primary display without a window.
    /// Sizes are in pixels and deduplicated across refresh rates.
    /// </summary>
    public static unsafe IReadOnlyList<(int Width, int Height)> GetFullscreenDisplayModes(IntPtr window = default)
    {
        // FNA's GraphicsAdapter only worked because touching it ran its platform class's static
        // ctor, which initializes SDL video; do the same here since the settings menu builds its
        // resolution list from a static field initializer that can run before Create(). SDL_Init
        // is idempotent, and Create() re-initializes anyway.

        if (!SDL.SDL_Init(SDL.SDL_InitFlags.SDL_INIT_VIDEO))
            throw new InvalidOperationException($"SDL_Init failed: {SDL.SDL_GetError()}");

        var display = window == IntPtr.Zero ? SDL.SDL_GetPrimaryDisplay() : SDL.SDL_GetDisplayForWindow(window);
        if (display == 0)
            display = SDL.SDL_GetPrimaryDisplay();
        var modes = (SDL.SDL_DisplayMode**)SDL.SDL_GetFullscreenDisplayModes(display, out var count);

        try
        {
            if (modes == null || count <= 0)
            {
                NFMWorldLibrary.Logging.Warning($"Cannot enumerate fullscreen display modes: {SDL.SDL_GetError()}");

                return [];
            }

            var seen = new HashSet<(int Width, int Height)>();
            var result = new List<(int Width, int Height)>(count);

            for (var i = 0; i < count; i++)
            {
                var mode = modes[i];

                if (mode == null || mode->w <= 0 || mode->h <= 0)
                    continue;
                if (seen.Add((mode->w, mode->h)))
                    result.Add((mode->w, mode->h));
            }

            return result;
        }
        finally
        {
            SDL.SDL_free((IntPtr)modes);
        }
    }

    /// <summary>
    /// <c>SDL_SetHint</c>. The renderer-selection code sets FNA3D's driver hints before the window
    /// (and therefore the device) exists, and this project is the one that owns the SDL3-CS extern
    /// alias - so hint access is exposed here rather than making every caller alias the assembly
    /// itself. See this project's csproj for why the alias exists at all.
    /// </summary>
    public static void SetHint(string name, string value) => SDL.SDL_SetHint(name, value);

    /// <summary><c>SDL_GetHint</c> - null when the hint has never been set.</summary>
    public static string? GetHint(string name) => SDL.SDL_GetHint(name);

    /// <summary>
    /// <c>SDL_GetClipboardText</c>. Wrapped for the same reason as <see cref="SetHint"/>: the UI
    /// framework is backend-neutral and cannot alias this project's SDL3-CS references.
    /// </summary>
    /// <remarks>
    /// The emscripten video backend implements no clipboard, so SDL falls back to its own
    /// in-process clipboard there: copy and paste work within the game, but not against the
    /// browser's system clipboard.
    /// </remarks>
    public static string GetClipboardText() => SDL.SDL_GetClipboardText();

    /// <summary><c>SDL_SetClipboardText</c>. See <see cref="GetClipboardText"/>.</summary>
    public static void SetClipboardText(string text) => SDL.SDL_SetClipboardText(text);

    /// <summary>
    /// The window's Win32 <c>HWND</c>, or <see cref="IntPtr.Zero"/> when it has none (a non-Windows
    /// build, or a window SDL did not create through the Win32 video driver).
    ///
    /// This is <c>SDL_GetWindowProperties</c> + <c>SDL_GetPointerProperty</c> for
    /// <c>SDL_PROP_WINDOW_WIN32_HWND_POINTER</c>, wrapped here for the same reason
    /// <see cref="Create(string,int,int,ulong,bool,bool)"/> takes a raw bitmask: a graphics backend
    /// that needs a native window handle should not have to alias this project's SDL3-CS references
    /// to get it. The return is a raw <see cref="IntPtr"/>, so nothing SDL-shaped leaks out.
    ///
    /// A backend that creates its own device against the window needs this; the GL path does not,
    /// because <c>SDL_GL_CreateContext</c> takes the <see cref="Handle"/> directly.
    /// </summary>
    public IntPtr NativeWindowHandle => SDL.SDL_GetPointerProperty(
        SDL.SDL_GetWindowProperties(_window),
        SDL.SDL_PROP_WINDOW_WIN32_HWND_POINTER,
        IntPtr.Zero
    );

    /// <summary>
    /// Every native handle this window has, tagged with the video driver that created it, for a
    /// backend that builds its own device against the window.
    /// </summary>
    /// <remarks>
    /// Which handles a window has, and which ones a device needs, depends entirely on the driver:
    /// Win32 wants the <c>HWND</c>, X11 a <c>Display*</c> and an XID, Wayland a <c>wl_display*</c> and
    /// a <c>wl_surface*</c>, macOS a <c>CAMetalLayer</c> and nothing else. A driver sets only its own
    /// properties, so their presence identifies the system - <c>SDL_GetCurrentVideoDriver</c> would
    /// answer the same question as a name, but this needs the handles anyway.
    ///
    /// The macOS branch creates the window's Metal view on first use (see <see cref="MetalLayer"/>);
    /// every other branch only reads what SDL already set.
    /// </remarks>
    public NativeWindowHandles NativeHandles
    {
        get
        {
            var properties = SDL.SDL_GetWindowProperties(_window);

            var hwnd = NativeWindowHandle;

            if (hwnd != IntPtr.Zero)
                return new NativeWindowHandles(NativeWindowSystem.Win32, hwnd);

            var x11Display = SDL.SDL_GetPointerProperty(
                properties,
                SDL.SDL_PROP_WINDOW_X11_DISPLAY_POINTER,
                IntPtr.Zero
            );

            if (x11Display != IntPtr.Zero)
            {
                return new NativeWindowHandles(
                    NativeWindowSystem.X11,
                    new IntPtr(SDL.SDL_GetNumberProperty(properties, SDL.SDL_PROP_WINDOW_X11_WINDOW_NUMBER, 0)),
                    x11Display
                );
            }

            var waylandDisplay = SDL.SDL_GetPointerProperty(
                properties,
                SDL.SDL_PROP_WINDOW_WAYLAND_DISPLAY_POINTER,
                IntPtr.Zero
            );

            if (waylandDisplay != IntPtr.Zero)
            {
                return new NativeWindowHandles(
                    NativeWindowSystem.Wayland,
                    SDL.SDL_GetPointerProperty(
                        properties,
                        SDL.SDL_PROP_WINDOW_WAYLAND_SURFACE_POINTER,
                        IntPtr.Zero
                    ),
                    waylandDisplay
                );
            }

            var cocoaWindow = SDL.SDL_GetPointerProperty(
                properties,
                SDL.SDL_PROP_WINDOW_COCOA_WINDOW_POINTER,
                IntPtr.Zero
            );

            if (cocoaWindow != IntPtr.Zero)
            {
                return new NativeWindowHandles(NativeWindowSystem.Cocoa, cocoaWindow, default, MetalLayer);
            }

            return default;
        }
    }

    /// <summary>
    /// The <c>CAMetalLayer*</c> of the Metal view SDL places over this window, created on first use.
    /// </summary>
    /// <remarks>
    /// <c>SDL_Metal_CreateView</c> adds the view as a subview of the window and returns a retained
    /// handle; SDL never destroys it with the window, so this class keeps it and releases it in
    /// <see cref="Dispose"/>. Creating it also converts the window to <c>SDL_WINDOW_METAL</c> and drops
    /// whichever GL context it had, which is why it happens only when a caller asks for the layer and
    /// not at window creation - the GL arms share this class.
    ///
    /// The layer is empty-handed on a driver that does not implement Metal (anything but Cocoa), and
    /// that is reported by returning zero rather than by throwing.
    /// </remarks>
    private IntPtr MetalLayer
    {
        get
        {
            if (_metalView == IntPtr.Zero)
            {
                _metalView = SDL.SDL_Metal_CreateView(_window);

                if (_metalView == IntPtr.Zero)
                    return IntPtr.Zero;
            }

            return SDL.SDL_Metal_GetLayer(_metalView);
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        SetRelativeMouseMode(false);
        CursorVisible = true;
        CloseGamepad();

        if (_metalView != IntPtr.Zero)
        {
            SDL.SDL_Metal_DestroyView(_metalView);
            _metalView = IntPtr.Zero;
        }

        SDL.SDL_DestroyWindow(_window);
        SDL.SDL_Quit();
    }
}
