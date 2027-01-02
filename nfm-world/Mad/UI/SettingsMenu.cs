using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Hexa.NET.ImGui;
using NFMWorld.DriverInterface;
using NFMWorld.DriverInterface.DriverInterface;
using NFMWorld.Graphics.OpenGL;
using NFMWorld.Platform.SDL3;
using NFMWorld.UI.Settings;
using NFMWorld.Audio.Voice;
using NFMWorldLibrary;
using NFMWorldLibrary.Util;
using NFMWorld.Sentry;
using NFMWorld.UI.Hud;
using NFMWorldLibrary.Hud;

namespace NFMWorld.UI;

/// <summary>
/// Settings menu with tabs, similar to Half-Life 1 style.
/// Also serves as the static settings backend used by SettingsHandler for CEF-based settings.
/// </summary>
public class SettingsMenu()
{
    private bool _isOpen;
    private int _selectedTab = 0;

    private readonly string[] _tabNames = ["Keyboard", "Video", "Audio", "Game"];

    // Keyboard bindings
    public class KeyBindings
    {
        public Key Accelerate { get; set; } = Key.Up;
        public Key Brake { get; set; } = Key.Down;
        public Key TurnLeft { get; set; } = Key.Left;
        public Key TurnRight { get; set; } = Key.Right;
        public Key Handbrake { get; set; } = Key.Space;
        public Key Enter { get; set; } = Key.Enter;
        public Key AerialBounce { get; set; } = Key.Q;
        public Key AerialStrafe { get; set; } = Key.E;
        public Key LookLeft { get; set; } = Key.Z;
        public Key LookBack { get; set; } = Key.X;
        public Key LookRight { get; set; } = Key.C;
        public Key ToggleMusic { get; set; } = Key.M;
        public Key ToggleSFX { get; set; } = Key.N;
        public Key ToggleArrace { get; set; } = Key.A;
        public Key ToggleRadar { get; set; } = Key.S;
        public Key ToggleHud { get; set; } = Key.H;
        public Key ToggleDevConsole { get; set; } = Key.Oemtilde;
        public Key CycleView { get; set; } = Key.V;
        public Key CarCam { get; set; } = Key.W;
        public Key OpenChat { get; set; } = Key.Y;
        public Key PushToTalk { get; set; } = Key.B;
        public Key RadarZoomIn { get; set; } = Key.Oemplus;
        public Key RadarZoomOut { get; set; } = Key.OemMinus;

        /// <summary>
        /// Locks the guidance arrow (and the car cam) onto the opponent in that sidebar slot.
        /// Slot 9 is 0 and slot 10 is the OemMinus key, as in the original game's number row.
        /// </summary>
        public Key LockSlot1 { get; set; } = Key.D1;

        public Key LockSlot2 { get; set; } = Key.D2;
        public Key LockSlot3 { get; set; } = Key.D3;
        public Key LockSlot4 { get; set; } = Key.D4;
        public Key LockSlot5 { get; set; } = Key.D5;
        public Key LockSlot6 { get; set; } = Key.D6;
        public Key LockSlot7 { get; set; } = Key.D7;
        public Key LockSlot8 { get; set; } = Key.D8;
        public Key LockSlot9 { get; set; } = Key.D9;
        public Key LockSlot10 { get; set; } = Key.D0;

        // Declared last so the settings UI lists them below the lock-arrow rows.
        public Key GamemodeAction1 { get; set; } = Key.F;
        public Key GamemodeAction2 { get; set; } = Key.LShiftKey;
        public Key GamemodeAction3 { get; set; } = Key.Q;
        public Key GamemodeAction4 { get; set; } = Key.E;
        public Key GamemodeAction5 { get; set; } = Key.None;
        public Key GamemodeAction6 { get; set; } = Key.None;
        public Key GamemodeAction7 { get; set; } = Key.None;
        public Key GamemodeAction8 { get; set; } = Key.None;
        public Key GamemodeAction9 { get; set; } = Key.None;
        public Key GamemodeAction10 { get; set; } = Key.None;

        // Gamepad bindings, one per keyboard binding above (Pad<same name>). An action fires
        // from either device; the keyboard binding stays untouched when a pad binding is set.
        public GamepadInput PadAccelerate { get; set; } = GamepadInput.RightTrigger;
        public GamepadInput PadBrake { get; set; } = GamepadInput.LeftTrigger;
        public GamepadInput PadTurnLeft { get; set; } = GamepadInput.LeftStickLeft;
        public GamepadInput PadTurnRight { get; set; } = GamepadInput.LeftStickRight;
        public GamepadInput PadHandbrake { get; set; } = GamepadInput.South;
        public GamepadInput PadEnter { get; set; } = GamepadInput.Start;
        public GamepadInput PadAerialBounce { get; set; } = GamepadInput.West;
        public GamepadInput PadAerialStrafe { get; set; } = GamepadInput.East;
        public GamepadInput PadLookLeft { get; set; } = GamepadInput.LeftShoulder;
        public GamepadInput PadLookBack { get; set; } = GamepadInput.North;
        public GamepadInput PadLookRight { get; set; } = GamepadInput.RightShoulder;
        public GamepadInput PadToggleMusic { get; set; } = GamepadInput.None;
        public GamepadInput PadToggleSFX { get; set; } = GamepadInput.None;
        public GamepadInput PadToggleArrace { get; set; } = GamepadInput.None;
        public GamepadInput PadToggleRadar { get; set; } = GamepadInput.None;
        public GamepadInput PadToggleHud { get; set; } = GamepadInput.Back;
        public GamepadInput PadToggleDevConsole { get; set; } = GamepadInput.None;
        public GamepadInput PadCycleView { get; set; } = GamepadInput.RightStick;
        public GamepadInput PadCarCam { get; set; } = GamepadInput.LeftStick;
        public GamepadInput PadOpenChat { get; set; } = GamepadInput.None;
        public GamepadInput PadPushToTalk { get; set; } = GamepadInput.None;
        public GamepadInput PadRadarZoomIn { get; set; } = GamepadInput.None;
        public GamepadInput PadRadarZoomOut { get; set; } = GamepadInput.None;
        public GamepadInput PadLockSlot1 { get; set; } = GamepadInput.None;
        public GamepadInput PadLockSlot2 { get; set; } = GamepadInput.None;
        public GamepadInput PadLockSlot3 { get; set; } = GamepadInput.None;
        public GamepadInput PadLockSlot4 { get; set; } = GamepadInput.None;
        public GamepadInput PadLockSlot5 { get; set; } = GamepadInput.None;
        public GamepadInput PadLockSlot6 { get; set; } = GamepadInput.None;
        public GamepadInput PadLockSlot7 { get; set; } = GamepadInput.None;
        public GamepadInput PadLockSlot8 { get; set; } = GamepadInput.None;
        public GamepadInput PadLockSlot9 { get; set; } = GamepadInput.None;
        public GamepadInput PadLockSlot10 { get; set; } = GamepadInput.None;
        public GamepadInput PadGamemodeAction1 { get; set; } = GamepadInput.None;
        public GamepadInput PadGamemodeAction2 { get; set; } = GamepadInput.None;
        public GamepadInput PadGamemodeAction3 { get; set; } = GamepadInput.None;
        public GamepadInput PadGamemodeAction4 { get; set; } = GamepadInput.None;
        public GamepadInput PadGamemodeAction5 { get; set; } = GamepadInput.None;
        public GamepadInput PadGamemodeAction6 { get; set; } = GamepadInput.None;
        public GamepadInput PadGamemodeAction7 { get; set; } = GamepadInput.None;
        public GamepadInput PadGamemodeAction8 { get; set; } = GamepadInput.None;
        public GamepadInput PadGamemodeAction9 { get; set; } = GamepadInput.None;
        public GamepadInput PadGamemodeAction10 { get; set; } = GamepadInput.None;

        /// <summary>The ten lock keys, in slot order.</summary>
        public Key[] LockSlots =>
        [
            LockSlot1, LockSlot2, LockSlot3, LockSlot4, LockSlot5,
            LockSlot6, LockSlot7, LockSlot8, LockSlot9, LockSlot10
        ];

        /// <summary>The ten generic gamemode action keys, index 0 is action 1.</summary>
        public Key[] GamemodeActionKeys =>
        [
            GamemodeAction1, GamemodeAction2, GamemodeAction3, GamemodeAction4, GamemodeAction5,
            GamemodeAction6, GamemodeAction7, GamemodeAction8, GamemodeAction9, GamemodeAction10
        ];

        /// <summary>Sets one gamemode action key by zero-based index; out-of-range is ignored.</summary>
        public void SetGamemodeActionKey(int index, Key key)
        {
            switch (index)
            {
                case 0: GamemodeAction1 = key; break;
                case 1: GamemodeAction2 = key; break;
                case 2: GamemodeAction3 = key; break;
                case 3: GamemodeAction4 = key; break;
                case 4: GamemodeAction5 = key; break;
                case 5: GamemodeAction6 = key; break;
                case 6: GamemodeAction7 = key; break;
                case 7: GamemodeAction8 = key; break;
                case 8: GamemodeAction9 = key; break;
                case 9: GamemodeAction10 = key; break;
            }
        }

        /// <summary>The ten lock slots' gamepad inputs, in slot order.</summary>
        public GamepadInput[] PadLockSlots =>
        [
            PadLockSlot1, PadLockSlot2, PadLockSlot3, PadLockSlot4, PadLockSlot5,
            PadLockSlot6, PadLockSlot7, PadLockSlot8, PadLockSlot9, PadLockSlot10
        ];

        /// <summary>The ten generic gamemode actions' gamepad inputs, index 0 is action 1.</summary>
        public GamepadInput[] PadGamemodeActionKeys =>
        [
            PadGamemodeAction1, PadGamemodeAction2, PadGamemodeAction3, PadGamemodeAction4, PadGamemodeAction5,
            PadGamemodeAction6, PadGamemodeAction7, PadGamemodeAction8, PadGamemodeAction9, PadGamemodeAction10
        ];

        /// <summary>Sets one gamemode action's gamepad input by zero-based index; out-of-range is ignored.</summary>
        public void SetGamemodeActionPadKey(int index, GamepadInput input)
        {
            switch (index)
            {
                case 0: PadGamemodeAction1 = input; break;
                case 1: PadGamemodeAction2 = input; break;
                case 2: PadGamemodeAction3 = input; break;
                case 3: PadGamemodeAction4 = input; break;
                case 4: PadGamemodeAction5 = input; break;
                case 5: PadGamemodeAction6 = input; break;
                case 6: PadGamemodeAction7 = input; break;
                case 7: PadGamemodeAction8 = input; break;
                case 8: PadGamemodeAction9 = input; break;
                case 9: PadGamemodeAction10 = input; break;
            }
        }

        /// <summary>Sets one lock slot's gamepad input by zero-based index; out-of-range is ignored.</summary>
        public void SetLockSlotPadKey(int index, GamepadInput input)
        {
            switch (index)
            {
                case 0: PadLockSlot1 = input; break;
                case 1: PadLockSlot2 = input; break;
                case 2: PadLockSlot3 = input; break;
                case 3: PadLockSlot4 = input; break;
                case 4: PadLockSlot5 = input; break;
                case 5: PadLockSlot6 = input; break;
                case 6: PadLockSlot7 = input; break;
                case 7: PadLockSlot8 = input; break;
                case 8: PadLockSlot9 = input; break;
                case 9: PadLockSlot10 = input; break;
            }
        }

        /// <summary>
        /// The synthetic key a pad press is delivered as when its action has no keyboard binding.
        /// Values sit clear of every real <see cref="Key"/> (and of the Keys bitfield, which this
        /// never enters); pressed-state tracking keeps them in hash sets only.
        /// </summary>
        public static Key PadVirtualKey(GamepadInput input) => (Key)(0x100000 + (int)input);

        /// <summary>True when <paramref name="key"/> is the press for an action, from either device.</summary>
        public static bool KeyMatches(Key key, Key keyboard, GamepadInput pad) =>
            (keyboard != Key.None && key == keyboard)
            || (pad != GamepadInput.None && key == PadVirtualKey(pad));

        private static readonly (System.Reflection.PropertyInfo Key, System.Reflection.PropertyInfo Pad)[] BindingPairs =
            [.. typeof(KeyBindings).GetProperties()
                .Where(p => p.PropertyType == typeof(Key))
                .Select(p => (p, typeof(KeyBindings).GetProperty("Pad" + p.Name)))
                .Where(pair => pair.Item2 is not null)
                .Select(pair => (pair.Item1, pair.Item2!))];

        /// <summary>
        /// The keys a pad input delivers: each bound action's keyboard key, or its pad-virtual
        /// key when that action has no keyboard binding. Empty when nothing is bound to it.
        /// </summary>
        public IReadOnlyList<Key> KeysForPadInput(GamepadInput pad)
        {
            List<Key>? result = null;

            foreach (var (keyProp, padProp) in BindingPairs)
            {
                if (padProp.GetValue(this) is not GamepadInput bound || bound != pad)
                    continue;
                result ??= [];
                result.Add(keyProp.GetValue(this) is Key keyboard && keyboard != Key.None
                    ? keyboard
                    : PadVirtualKey(pad));
            }

            return result ?? [];
        }

        /// <summary>The gamepad input bound to a named action (<c>Pad&lt;name&gt;</c>), or None.</summary>
        public GamepadInput PadBindingFor(string actionName) =>
            typeof(KeyBindings).GetProperty("Pad" + actionName)?.GetValue(this) as GamepadInput? ?? GamepadInput.None;

        /// <summary>
        /// Sets one action's gamepad input by action name, clearing any other action bound to
        /// the same input (one pad input drives one action, as one key does).
        /// </summary>
        public void SetPadBinding(string actionName, GamepadInput input)
        {
            foreach (var (_, padProp) in BindingPairs)
            {
                if (padProp.Name != "Pad" + actionName
                    && input != GamepadInput.None
                    && padProp.GetValue(this) is GamepadInput bound
                    && bound == input)
                    padProp.SetValue(this, GamepadInput.None);
            }

            typeof(KeyBindings).GetProperty("Pad" + actionName)?.SetValue(this, input);
        }

        /// <summary>The keyboard key bound to a named action, or None.</summary>
        public Key KeyboardBindingFor(string actionName) =>
            typeof(KeyBindings).GetProperty(actionName)?.GetValue(this) as Key? ?? Key.None;

        /// <summary>Adds the delivered key for every pad binding currently pressed in <paramref name="state"/>.</summary>
        public void CollectPadKeys(GamepadState state, HashSet<Key> into)
        {
            if (!state.IsConnected)
                return;

            foreach (var (keyProp, padProp) in BindingPairs)
            {
                if (padProp.GetValue(this) is not GamepadInput bound || bound == GamepadInput.None || !state.IsPressed(bound))
                    continue;
                into.Add(keyProp.GetValue(this) is Key keyboard && keyboard != Key.None
                    ? keyboard
                    : PadVirtualKey(bound));
            }
        }
    }

    public static KeyBindings Bindings = new();
    private string? _capturingAction;
    private int _selectedBindingIndex = -1;

    // Video settings
    /// <summary>
    /// Whether the page could hand the game a WebGPU device. Written by the browser head before
    /// anything reads a setting; the desktop never sets it, and <see cref="Renderers"/> is a
    /// property rather than a field for exactly this reason - the type initialiser runs on the
    /// first touch of any member, which is before the page has answered.
    /// </summary>
    public static bool BrowserWebGpuAvailable { get; set; }

    private static string[]? _renderers;

    public static string[] Renderers => _renderers ??= BuildRenderers();

    private static string[] BuildRenderers() => false switch
    {
        // Two renderers on the browser, and the page decides which is on offer: it requests a WebGPU
        // device before boot, and a browser without navigator.gpu (or one that refuses the request)
        // has only WebGL2. Listing both regardless would offer a choice that can only fall back.
        _ when OperatingSystem.IsBrowser() && BrowserWebGpuAvailable => ["WebGPU", "OpenGL ES"],
        _ when OperatingSystem.IsBrowser() => ["OpenGL ES"],
        // Windows has no Metal and no GLES; Linux has no Metal. WebGPU is on offer on all three,
        // because wgpu-native builds its surface from whichever handle the windowing system
        // exposes - an HWND, an X11 Display and XID, a Wayland display and surface, or the
        // CAMetalLayer SDL creates over a Cocoa window.
        _ when RuntimeInformation.IsOSPlatform(OSPlatform.OSX) =>
            ["Auto", "Metal via ANGLE", "WebGPU", "OpenGL", "Vulkan via ANGLE", "OpenGL via ANGLE", "OpenGL ES via ANGLE"],
        _ when RuntimeInformation.IsOSPlatform(OSPlatform.Windows) =>
            ["Auto", "DirectX 11", "WebGPU", "OpenGL", "Vulkan via ANGLE", "DirectX 11 via ANGLE", "OpenGL via ANGLE"],
        _ => ["Auto", "WebGPU", "OpenGL", "Vulkan via ANGLE", "OpenGL via ANGLE", "OpenGL ES via ANGLE"]
    };

    private static int _selectedRenderer;
    public static string SelectedRendererName => Renderers[_selectedRenderer];

    /// <summary>
    /// The renderer the browser head builds, from the saved choice. Only ever the two names its
    /// list can hold, so the mapping is total - <see cref="TrySelectRenderer"/> is the desktop's
    /// resolver and does not know either browser entry.
    /// </summary>
    public static Renderer BrowserRenderer => SelectedRendererName == "WebGPU" ? Renderer.WebGpu : Renderer.Angle;
    public static void PrepareStartupRecovery() => _antialias = 0;
    private static int _originalRenderer = _selectedRenderer;
    private static string[] _resolutions = GetSupportedResolutions();
    public static string[] Resolutions => _resolutions;
    private static int _selectedResolution = Math.Max(0, Array.FindIndex(_resolutions, e => e == "1280 x 720"));
    public static readonly string[] DisplayModes = ["Fullscreen", "Windowed", "Borderless"];
    private static int _selectedDisplayMode = 1;
    private static bool _vsync = true;
    public static readonly string[] AntialiasModes = ["Off", "MSAA 1x", "MSAA 2x", "MSAA 4x", "MSAA 8x"]; // must be powers of 2

    /// <summary>
    /// The dropdown entry for a multisample count, and its inverse. Index 0 is "Off" and index *n*
    /// requests 2^(n-1) samples, so index 1 ("MSAA 1x") means off too - the list is an 8x ladder
    /// with an explicit "Off" in front of it, which is what the "// must be powers of 2" above is
    /// about.
    /// </summary>
    private static readonly int[] AntialiasSampleCounts = [0, 1, 2, 4, 8];

    private static int AntialiasToSampleCount(int index) =>
        index >= 0 && index < AntialiasSampleCounts.Length ? AntialiasSampleCounts[index] : 0;

    private static int SampleCountToAntialias(int sampleCount) =>
        Array.IndexOf(AntialiasSampleCounts, sampleCount) is var i and >= 0 ? i : 0;

    private static int _antialias = 4; // 8x
    private static int _shadowCascadeLevel = 3;
    public static readonly string[] ShadowCascadeLevelNames = ["Off", "Close", "Far", "Further"];
    private static int _shadowResolution = 2; // 2048x

    public static readonly string[]
        ShadowResolutionNames = ["512", "1024", "2048", "4096", "8192"]; // must be powers of 2 starting at 2^9

    private static int _fpsLimit = 63;
    private static float _lineWidth = 1;
    private static readonly DistantOutlineBehavior[] DistantOutlineBehaviors = Enum.GetValues<DistantOutlineBehavior>();
    private static DistantOutlineBehavior _distantOutlineBehavior = DistantOutlineBehavior.DistanceFalloffWithCutoff;
    private static bool _lowLatency;
    private static bool _pixelOutlines;
    private static bool _transparentGlass = true;
    private static bool _weatherEffects = true;

    public static readonly string[] RenderDistanceNames = ["Tiny", "Short", "Medium", "Far", "Very Far", "Unlimited"];

    // Squared by ApplySettings before being stored, so the "Unlimited" entry has to be the
    // float sentinel - int.MaxValue would square into a real ~46 341-unit cut-off. See
    // CameraSettings.RenderDistanceSqr.
    private static readonly float[] RenderDistances = [22500, 45000, 90000, 180000, 360000, float.MaxValue];
    private static int _renderDistance = 5; // default to max distance

    // Audio settings (static)
    private static float _masterVolume = 1.0f;
    private static float _musicVolume = 0.8f;
    private static float _effectsVolume = 0.9f;
    private static bool _muteAll;
    private static bool _musicMuted;
    private static bool _effectsMuted;
    private static bool _remasteredMusic;

    public static bool VoiceEnabled { get; private set; } = true;
    public static VoiceActivationMode VoiceMode { get; private set; } = VoiceActivationMode.PushToTalk;
    public static string VoiceDevice { get; private set; } = "Default microphone";
    public static float VoiceGain { get; private set; } = 1.0f;
    public static float VoiceVolume { get; private set; } = 1.0f;
    public static bool VoiceDenoise { get; private set; } = true;
    public static float VoiceVadThreshold { get; private set; } = 0.03f;
    public static HashSet<int> MutedVoiceAccounts { get; } = [];
    public static HashSet<Guid> MutedVoiceGuests { get; } = [];
    public static Func<string[]>? VoiceCaptureDevices;

    private static string[]? _voiceDevicesCache;
    private static long _voiceDevicesCacheMs;

    /// <summary>
    /// Recording devices right now: the live race capture when one exists, otherwise a
    /// transient capture used only for enumeration (the provider is only wired while a
    /// race VoiceService lives, so menu settings must not depend on it). Cached for a
    /// second because dropdown label slots re-read it.
    /// </summary>
    public static string[] GetVoiceDevices()
    {
        var now = System.Environment.TickCount64;

        if (_voiceDevicesCache is { } cached && now - _voiceDevicesCacheMs < 1000)
            return cached;
        string[] devices;
        var fromProvider = VoiceCaptureDevices?.Invoke();

        if (fromProvider is { Length: > 0 })
        {
            devices = fromProvider;
        }
        else
        {
            var capture = VoiceCaptureFactory.Create();

            try
            {
                devices = capture.Devices();
            }
            finally
            {
                (capture as IDisposable)?.Dispose();
            }
        }

        if (devices.Length == 0)
            devices = ["Default microphone"];
        _voiceDevicesCache = devices;
        _voiceDevicesCacheMs = now;

        return devices;
    }

    static SettingsMenu()
    {
        NFMWorld.UI.Components.VoiceMuteHook.IsMuted = VoiceService.IsMutedByMe;
        NFMWorld.UI.Components.VoiceMuteHook.Toggle = VoiceService.ToggleMuteStatic;
    }

    // Game settings — Camera (static)
    private static float _fov = CameraPreset.NFMW.Fov;
    private static int _followY = CameraPreset.NFMW.FollowY;
    private static int _followZ = CameraPreset.NFMW.FollowZ;
    private static bool _smoothFov = CameraPreset.NFMW.SmoothFov;
    private static List<CameraPreset> _cameraPresets = [];
    private static CameraPreset? _modifiedCameraPreset;
    private static string _cameraPresetName = CameraPreset.NFMW.Name;

    public static string HudSkin { get; private set; } = HudSkinId.Default;
    public static bool LockMouseInGame { get; private set; } = true;
    public static float HudScale { get; private set; } = HudScaleSettings.Default;
    public static float HudSafeZoneHorizontal { get; private set; } = HudSafeZoneSettings.Default;
    public static float HudSafeZoneVertical { get; private set; } = HudSafeZoneSettings.Default;
    public static bool HudClassicMeters { get; private set; } = true;
    public static bool HudRadar { get; private set; } = true;
    public static bool HudOpponents { get; private set; } = true;
    public static bool HudNameTags { get; private set; } = true;
    public static bool ShowOtherCosmetics { get; private set; } = true;

    /// <summary>Keeps a replay of every online race on this device.</summary>
    public static bool RecordOnlineRaces { get; private set; } = true;

    /// <summary>Shows the current stage and screen on the player's Discord profile.</summary>
    public static bool DiscordRichPresence { get; private set; } = true;

    /// <summary>Blinking HUD text and warning flashes; off for motion/photosensitivity safety.</summary>
    public static bool HudFlash { get; private set; } = true;

    /// <summary>Whether the World HUD shows power and damage as bars or around the radar.</summary>
    public static WorldMeterStyle WorldMeters { get; private set; }

    public static string MenuStage { get; private set; } = MenuPreferences.LastPlayedStage;
    public static string MenuMusic { get; private set; } = MenuPreferences.StageSoundtrack;
    public static bool EarlyBuildWarningDismissed { get; private set; }
    public static bool ArchiveBrowserWarningDismissed { get; private set; }

    // Keyboard settings
    private string _settingMessage = "";

    /// <summary>Fired when the resolutions list changes (window resize, fullscreen toggle).</summary>
    public static event Action? ResolutionsChanged;

    private static Vector4 RGB(int r, int g, int b, float a = 1.0f) => new(r / 255f, g / 255f, b / 255f, a);

    private static string[] GetSupportedResolutions(IntPtr window = default)
    {
        if (OperatingSystem.IsBrowser())
            return
            [
                "640 x 480", "800 x 600", "1024 x 768", "1280 x 720", "1280 x 1024", "1920 x 1080", "2560 x 1440",
                "3840 x 2160"
            ];
        var resolutions = SdlWindow.GetFullscreenDisplayModes(window)
            .OrderBy(mode => (long)mode.Width * mode.Height)
            .ThenBy(mode => mode.Width)
            .ThenBy(mode => mode.Height)
            .Select(mode => $"{mode.Width} x {mode.Height}")
            .ToArray();

        return resolutions.Length > 0 ? resolutions : ["1280 x 720"];
    }

    public static void RefreshSupportedResolutions()
    {
        if (OperatingSystem.IsBrowser())
            return;
        var selected = _resolutions[Math.Clamp(_selectedResolution, 0, _resolutions.Length - 1)];
        var resolutions = GetSupportedResolutions(GameSparker.Game.Window.Handle);

        if (_selectedDisplayMode == 1)
        {
            var window = GameSparker.Game.Window;
            var current = $"{window.Width} x {window.Height}";
            if (!resolutions.Contains(current))
                resolutions = [.. resolutions, current];
        }

        if (_resolutions.SequenceEqual(resolutions))
            return;
        _resolutions = resolutions;
        _selectedResolution = Array.IndexOf(resolutions, selected);
        if (_selectedResolution < 0)
            _selectedResolution = resolutions.Length - 1;
        ResolutionsChanged?.Invoke();
    }

    /// <summary>
    /// Register a new resolution and select it. Called automatically when the
    /// window is resized or fullscreen is toggled. Adds the resolution to the
    /// list if it doesn't already exist.
    /// </summary>
    public static void RegisterResolution(int width, int height)
    {
        if (!OperatingSystem.IsBrowser() && _selectedDisplayMode == 2)
            return;
        var res = $"{width} x {height}";

        // Already exists — just select it
        var idx = Array.IndexOf(_resolutions, res);

        if (idx >= 0)
        {
            _selectedResolution = idx;

            return;
        }

        // Add and sort by total pixels
        var list = new List<string>(_resolutions) { res };
        list.Sort((a, b) =>
            {
                var aParts = a.Split('x', StringSplitOptions.TrimEntries).Select(int.Parse).ToArray();
                var bParts = b.Split('x', StringSplitOptions.TrimEntries).Select(int.Parse).ToArray();
                var aPixels = aParts[0] * aParts[1];
                var bPixels = bParts[0] * bParts[1];

                return aPixels.CompareTo(bPixels);
            }
        );
        _resolutions = [.. list];
        _selectedResolution = Array.IndexOf(_resolutions, res);
        ResolutionsChanged?.Invoke();
    }

    public void HandleKeyCapture(Key key)
    {
        if (_capturingAction == null || !_isOpen)
            return;

        // Cancel capture on ESC

        if (key == Key.Escape)
        {
            _capturingAction = null;
            _selectedBindingIndex = -1;

            return;
        }

        // Clear any existing binding that uses this key
        var allProperties = typeof(KeyBindings).GetProperties();

        foreach (var prop in allProperties)
        {
            if (prop.Name != _capturingAction && prop.GetValue(Bindings) is Key existingKey && existingKey == key)
            {
                // Clear the conflicting binding by setting it to None
                prop.SetValue(Bindings, Key.None);
                Logging.Debug($"Cleared {prop.Name} (was {key})");
            }
        }

        // Set the new binding
        var property = typeof(KeyBindings).GetProperty(_capturingAction);

        if (property != null)
        {
            property.SetValue(Bindings, key);
            Logging.Debug($"Bound {_capturingAction} to {key}");
        }

        _capturingAction = null;
        _selectedBindingIndex = -1;
    }

    private void ResetKeyBindings()
    {
        Bindings = new KeyBindings();
        _capturingAction = null;
        _selectedBindingIndex = -1;
    }

    public bool IsCapturingKey() => _capturingAction != null;

    private void DrawBottomButtons()
    {
        var buttonWidth = 100f;
        var spacing = 10f;
        var totalWidth = buttonWidth * 3 + spacing * 2;

        ImGui.SetCursorPosX((ImGui.GetWindowWidth() - totalWidth) * 0.5f);

        if (ImGui.Button("OK", new Vector2(buttonWidth, 30)))
        {
            ApplySettingsAndSave();
            _isOpen = false;
        }

        ImGui.SameLine(0, spacing);

        if (ImGui.Button("Cancel", new Vector2(buttonWidth, 30)))
        {
            _isOpen = false;
        }

        ImGui.SameLine(0, spacing);

        if (ImGui.Button("Apply", new Vector2(buttonWidth, 30)))
        {
            ApplySettingsAndSave();
        }

        if (_capturingAction != null)
        {
            if (!string.IsNullOrEmpty(_settingMessage))
            {
                _settingMessage = "";
            }

            ImGui.Spacing();
            ImGui.TextColored(
                new Vector4(1.0f, 0.7f, 0.2f, 1.0f),
                "Press any key to bind, or ESC to cancel..."
            );
        }

        // Show message if settings were applied

        if (!string.IsNullOrEmpty(_settingMessage))
        {
            ImGui.Spacing();
            ImGui.TextColored(new Vector4(0.2f, 1.0f, 0.2f, 1.0f), _settingMessage);
        }
    }

    private void ApplySettingsAndSave()
    {
        _settingMessage = "Settings applied successfully!";

        ApplySettings(out var _);

        // Save config to file
        SaveConfig();
    }

    public static void ToggleMusicMute()
    {
        _musicMuted = !_musicMuted;
        ApplyAudioSettings();
    }

    public static void ToggleSfxMute()
    {
        _effectsMuted = !_effectsMuted;
        ApplyAudioSettings();
    }

    private static void ApplyAudioSettings()
    {
        IBackend.Backend.SetAllVolumes(_muteAll || _effectsMuted ? 0 : _effectsVolume * _masterVolume);
        var musicVolume = _muteAll || _musicMuted ? 0 : _musicVolume * _masterVolume;
        GameSparker.CurrentMusic?.SetVolume(musicVolume);
        IRadicalMusic.CurrentVolume = musicVolume;
    }

    public static void ApplySettings(out bool requireRestart)
    {
        var game = GameSparker.Game;

        // Apply audio settings
        ApplyAudioSettings();
        if (!_muteAll)
            GameSparker.UseRemasteredMusic = _remasteredMusic;

        // Apply camera settings
        CameraSettings.Fov = _fov;
        CameraSettings.SmoothFov = _smoothFov;
        FollowCamera.FollowYOffset = _followY;
        FollowCamera.FollowZOffset = _followZ;
        var renderDistance = Math.Clamp(_renderDistance, 0, RenderDistances.Length - 1);
        CameraSettings.RenderDistanceSqr = RenderDistances[renderDistance] * RenderDistances[renderDistance];

        GameSparker.LowLatency = _lowLatency;

        var graphicsChanged = false;
        requireRestart = false;

        if (game.Graphics.SynchronizeWithVerticalRetrace != _vsync)
        {
            game.Graphics.SynchronizeWithVerticalRetrace = _vsync;
            graphicsChanged = true;
        }

        var antialias = Math.Clamp(_antialias, 0, AntialiasSampleCounts.Length - 1);

        if (antialias > 0)
        {
            if (!game.Graphics.PreferMultiSampling)
            {
                game.Graphics.PreferMultiSampling = true;
                graphicsChanged = true;
            }

            var msaaCount = AntialiasToSampleCount(antialias);

            if (game.Graphics.GraphicsDevice.PresentationParameters.MultiSampleCount != msaaCount)
            {
                game.Graphics.GraphicsDevice.PresentationParameters.MultiSampleCount = msaaCount;
                graphicsChanged = true;
            }
        }
        else if (game.Graphics.PreferMultiSampling)
        {
            game.Graphics.PreferMultiSampling = false;
            graphicsChanged = true;
        }
        else
        {
            if (game.Graphics.PreferMultiSampling)
            {
                game.Graphics.PreferMultiSampling = false;
                graphicsChanged = true;
            }
        }

        game.Window.BorderlessDesktop = !OperatingSystem.IsBrowser() && _selectedDisplayMode == 2;

        if (_selectedDisplayMode == 0) // fullscreen
        {
            if (!game.Graphics.IsFullScreen)
            {
                game.Graphics.IsFullScreen = true;
                graphicsChanged = true;
            }

            if (game.Window.IsBorderlessEXT)
            {
                game.Window.IsBorderlessEXT = false;
                graphicsChanged = true;
            }
        }
        else if (_selectedDisplayMode == 1) // windowed
        {
            if (game.Graphics.IsFullScreen)
            {
                game.Graphics.IsFullScreen = false;
                graphicsChanged = true;
            }

            if (game.Window.IsBorderlessEXT)
            {
                game.Window.IsBorderlessEXT = false;
                graphicsChanged = true;
            }
        }
        else // borderless
        {
            if (game.Graphics.IsFullScreen)
            {
                game.Graphics.IsFullScreen = false;
                graphicsChanged = true;
            }

            if (!game.Window.IsBorderlessEXT)
            {
                game.Window.IsBorderlessEXT = true;
                graphicsChanged = true;
            }
        }

        // The page owns the drawing size on the browser: the canvas is laid out by CSS and the
        // window is created at the page's own size, so applying a stored resolution here would
        // resize the window away from the page and leave the first camera built for that aspect
        // until something resized the page. The stored value stays as the last desktop size.

        if (!OperatingSystem.IsBrowser())
        {
            var widthHeight = Resolutions[_selectedResolution].Split('x', StringSplitOptions.TrimEntries);
            var (width, height) = (int.Parse(widthHeight[0]), int.Parse(widthHeight[1]));

            if (game.Graphics.PreferredBackBufferWidth != width || game.Graphics.PreferredBackBufferHeight != height)
            {
                game.Graphics.PreferredBackBufferWidth = width;
                game.Graphics.PreferredBackBufferHeight = height;
                graphicsChanged = true;
            }
        }

        if (GameSparker.NumCascades != _shadowCascadeLevel
            || GameSparker.ShadowResolution != (int)MathF.Round(MathF.Pow(2, _shadowResolution + 9)))
        {
            GameSparker.NumCascades = _shadowCascadeLevel;
            GameSparker.ShadowResolution = (int)MathF.Round(MathF.Pow(2, _shadowResolution + 9));
            GameSparker.RebuildCascades();
        }

        // Never on the browser: there is one renderer there, so a difference can only be a stale
        // config value naming a desktop entry, and offering a restart over it would be advice that
        // cannot change anything. Silent rather than merely unprompted - the stored value is
        // rewritten from the list the page actually has.

        if (!OperatingSystem.IsBrowser() && _selectedRenderer != _originalRenderer)
        {
            requireRestart = true;
        }

        // A second, independent reason to restart, and the one the multisample settings need on the
        // two GL renderers. The check above cannot cover it: the renderer has not changed, but the
        // sample count is baked into the window's pixel format, so nothing a resize could do would
        // apply the new one - without this the setting would appear to take effect and silently keep
        // rendering with the old count.
        //
        // Asked of the shim rather than recomputed, because the answer needs both halves: whether
        // this backend can apply it live at all (sokol and FNA3D can, the GL renderers cannot), and
        // whether there is actually a pending difference - a backend that clamped the request reports
        // a permanent difference with nothing left to apply, and prompting for a restart over that
        // would be advice the user could follow forever. See RequiresRestartForMultiSampling.

        if (game.Graphics.RequiresRestartForMultiSampling)
        {
            requireRestart = true;
        }

        if (graphicsChanged)
        {
            game.Graphics.ApplyChanges();
        }

        if (_fpsLimit != 0)
        {
            game.TargetElapsedTime = TimeSpan.FromMilliseconds(1000d / _fpsLimit);
            game.IsFixedTimeStep = true;
        }
        else
        {
            game.IsFixedTimeStep = false;
        }

        World.OutlineThickness = _lineWidth;
        World.PixelOutlines = _pixelOutlines;

        if (World.TransparentGlass != _transparentGlass)
        {
            World.TransparentGlass = _transparentGlass;
            CarThumbnails.InvalidateAll();
        }

        World.WeatherEffects = _weatherEffects;

        World.DistantOutlineBehavior = _distantOutlineBehavior;
    }

    /// <summary>
    /// Saves config and returns whether a restart is required (e.g., renderer change).
    /// Call from SettingsHandler when the user clicks OK or Apply.
    /// </summary>
    public static bool SaveConfigAndCheckRestart()
    {
        return SaveConfigAndCheckRestart(out var requireRestart) && requireRestart;
    }

    public static bool SaveConfigAndCheckRestart(out bool requireRestart)
    {
        ApplySettings(out requireRestart);

        return SaveConfig();
    }

    public static bool SaveConfig()
    {
        var content = SaveConfigToString();

        try
        {
            // Through the VFS: the browser has no writable install directory, so the write root is
            // the in-memory filesystem there.
            const string configPath = "data/cfg/config.cfg";
            TheVFS.VFS.WriteAllBytesAtomic(configPath, Encoding.UTF8.GetBytes(content));
            Logging.Debug($"Config saved to {configPath}");

            return true;
        }
        catch (Exception ex)
        {
            SentrySdk.CaptureException(ex);
            Logging.Error($"Error saving config: {ex.Message}");

            return false;
        }
    }

    internal static bool DismissEarlyBuildWarning()
    {
        EarlyBuildWarningDismissed = true;

        return SaveConfig();
    }

    internal static bool DismissArchiveBrowserWarning()
    {
        ArchiveBrowserWarningDismissed = true;

        return SaveConfig();
    }

    /// <summary>
    /// Serialize current settings to the config.cfg format as a string.
    /// Used to snapshot state before editing so Cancel can revert.
    /// </summary>
    public static string SaveConfigToString()
    {
        SyncRuntimeOutlineSettings();
        RememberModifiedCamera();

        using var sw = new StringWriter();
        sw.WriteLine("// NFM-World Configuration File");
        sw.WriteLine();
        sw.WriteLine("// Video Settings");
        sw.WriteLine($"video_renderer3 {Renderers[_selectedRenderer]}");
        sw.WriteLine($"video_resolution3 {Resolutions[_selectedResolution]}");
        sw.WriteLine($"video_displaymode {_selectedDisplayMode}");
        sw.WriteLine($"video_vsync {(_vsync ? 1 : 0)}");
        sw.WriteLine($"video_antialias {_antialias}");
        sw.WriteLine($"video_fps {_fpsLimit}");
        sw.WriteLine($"video_linewidth2 {_lineWidth.ToString("F4", CultureInfo.InvariantCulture)}");
        sw.WriteLine($"video_distant_outline_behavior {GetDistantOutlineBehaviorConfigValue()}");
        sw.WriteLine($"video_shadow_cascade {_shadowCascadeLevel}");
        sw.WriteLine($"video_shadow_res {_shadowResolution}");
        sw.WriteLine($"video_low_latency {(_lowLatency ? 1 : 0)}");
        sw.WriteLine($"video_pixel_outlines {(_pixelOutlines ? 1 : 0)}");
        sw.WriteLine($"video_transparent_glass {(_transparentGlass ? 1 : 0)}");
        sw.WriteLine($"video_render_distance {_renderDistance}");
        sw.WriteLine($"video_weather_effects {(_weatherEffects ? 1 : 0)}");
        sw.WriteLine();
        sw.WriteLine("// Audio Settings");
        sw.WriteLine($"audio_mute {(_muteAll ? 1 : 0)}");
        sw.WriteLine($"audio_master {_masterVolume.ToString("F2", CultureInfo.InvariantCulture)}");
        sw.WriteLine($"audio_music {_musicVolume.ToString("F2", CultureInfo.InvariantCulture)}");
        sw.WriteLine($"audio_effects {_effectsVolume.ToString("F2", CultureInfo.InvariantCulture)}");
        sw.WriteLine($"audio_remaster {(_remasteredMusic ? 1 : 0)}");
        sw.WriteLine($"voice_enabled {(VoiceEnabled ? 1 : 0)}");
        sw.WriteLine($"voice_mode {(int)VoiceMode}");
        sw.WriteLine($"voice_device {VoiceDevice}");
        sw.WriteLine($"voice_gain {VoiceGain.ToString("R", CultureInfo.InvariantCulture)}");
        sw.WriteLine($"voice_volume {VoiceVolume.ToString("R", CultureInfo.InvariantCulture)}");
        sw.WriteLine($"voice_denoise {(VoiceDenoise ? 1 : 0)}");
        sw.WriteLine($"voice_vad {VoiceVadThreshold.ToString("R", CultureInfo.InvariantCulture)}");
        sw.WriteLine($"voice_muted_accounts {string.Join(",", MutedVoiceAccounts.OrderBy(id => id))}");
        sw.WriteLine();
        sw.WriteLine("// Camera Settings");
        sw.WriteLine($"camera_fov {_fov.ToString("R", CultureInfo.InvariantCulture)}");
        sw.WriteLine($"camera_follow_y {_followY}");
        sw.WriteLine($"camera_follow_z {_followZ}");
        sw.WriteLine($"camera_smooth_fov {(_smoothFov ? 1 : 0)}");
        sw.WriteLine($"camera_preset_name {_cameraPresetName}");
        sw.WriteLine($"camera_presets {CameraPresetConfig.WritePresets(_cameraPresets)}");
        sw.WriteLine(
            $"camera_modified_preset {CameraPresetConfig.WritePresets(_modifiedCameraPreset is { } modified ? [modified] : [])}"
        );
        sw.WriteLine();
        sw.WriteLine("// Menu");
        sw.WriteLine($"lock_mouse_in_game {(LockMouseInGame ? 1 : 0)}");
        sw.WriteLine($"hud_skin {HudSkin}");
        sw.WriteLine($"hud_scale {HudScale.ToString("R", CultureInfo.InvariantCulture)}");
        sw.WriteLine($"hud_safezone_x {HudSafeZoneHorizontal.ToString("R", CultureInfo.InvariantCulture)}");
        sw.WriteLine($"hud_safezone_y {HudSafeZoneVertical.ToString("R", CultureInfo.InvariantCulture)}");
        sw.WriteLine($"hud_classic_meters {(HudClassicMeters ? 1 : 0)}");
        sw.WriteLine($"hud_radar {(HudRadar ? 1 : 0)}");
        sw.WriteLine($"hud_opponents {(HudOpponents ? 1 : 0)}");
        sw.WriteLine($"hud_nametags {(HudNameTags ? 1 : 0)}");
        sw.WriteLine($"show_other_cosmetics {(ShowOtherCosmetics ? 1 : 0)}");
        sw.WriteLine($"record_online_races {(RecordOnlineRaces ? 1 : 0)}");
        sw.WriteLine($"discord_rich_presence {(DiscordRichPresence ? 1 : 0)}");
        sw.WriteLine($"hud_flash {(HudFlash ? 1 : 0)}");
        sw.WriteLine($"hud_world_meters {(WorldMeters == WorldMeterStyle.Radial ? "radial" : "bars")}");
        sw.WriteLine($"menu_stage {MenuStage}");
        sw.WriteLine($"menu_music {MenuMusic}");
        sw.WriteLine($"menu_early_build_warning_dismissed {(EarlyBuildWarningDismissed ? 1 : 0)}");
        sw.WriteLine($"menu_archive_browser_warning_dismissed {(ArchiveBrowserWarningDismissed ? 1 : 0)}");
        sw.WriteLine();
        sw.WriteLine("// Key Bindings");
        sw.WriteLine($"key_accelerate {(int)Bindings.Accelerate}");
        sw.WriteLine($"key_ab {(int)Bindings.AerialBounce}");
        sw.WriteLine($"key_smoothturn {(int)Bindings.AerialStrafe}");
        for (var i = 0; i < Bindings.GamemodeActionKeys.Length; i++)
            sw.WriteLine($"key_gamemode{i + 1} {(int)Bindings.GamemodeActionKeys[i]}");
        sw.WriteLine($"key_brake {(int)Bindings.Brake}");
        sw.WriteLine($"key_turnleft {(int)Bindings.TurnLeft}");
        sw.WriteLine($"key_turnright {(int)Bindings.TurnRight}");
        sw.WriteLine($"key_handbrake {(int)Bindings.Handbrake}");
        sw.WriteLine($"key_lookback {(int)Bindings.LookBack}");
        sw.WriteLine($"key_lookleft {(int)Bindings.LookLeft}");
        sw.WriteLine($"key_lookright {(int)Bindings.LookRight}");
        sw.WriteLine($"key_togglemusic {(int)Bindings.ToggleMusic}");
        sw.WriteLine($"key_togglesfx {(int)Bindings.ToggleSFX}");
        sw.WriteLine($"key_togglearrace {(int)Bindings.ToggleArrace}");
        sw.WriteLine($"key_toggleradar {(int)Bindings.ToggleRadar}");
        sw.WriteLine($"key_togglehud {(int)Bindings.ToggleHud}");
        sw.WriteLine($"key_cycleview {(int)Bindings.CycleView}");
        sw.WriteLine($"key_carcam {(int)Bindings.CarCam}");
        sw.WriteLine($"key_chat {(int)Bindings.OpenChat}");
        sw.WriteLine($"key_ptt {(int)Bindings.PushToTalk}");
        sw.WriteLine($"key_enter {(int)Bindings.Enter}");
        sw.WriteLine($"key_radarzoomin {(int)Bindings.RadarZoomIn}");
        sw.WriteLine($"key_radarzoomout {(int)Bindings.RadarZoomOut}");
        sw.WriteLine($"key_console {(int)Bindings.ToggleDevConsole}");
        for (var i = 0; i < 10; i++)
            sw.WriteLine($"key_lockslot{i + 1} {(int)Bindings.LockSlots[i]}");
        sw.WriteLine();
        sw.WriteLine("// Gamepad Bindings");
        sw.WriteLine($"pad_accelerate {(int)Bindings.PadAccelerate}");
        sw.WriteLine($"pad_ab {(int)Bindings.PadAerialBounce}");
        sw.WriteLine($"pad_smoothturn {(int)Bindings.PadAerialStrafe}");
        for (var i = 0; i < Bindings.PadGamemodeActionKeys.Length; i++)
            sw.WriteLine($"pad_gamemode{i + 1} {(int)Bindings.PadGamemodeActionKeys[i]}");
        sw.WriteLine($"pad_brake {(int)Bindings.PadBrake}");
        sw.WriteLine($"pad_turnleft {(int)Bindings.PadTurnLeft}");
        sw.WriteLine($"pad_turnright {(int)Bindings.PadTurnRight}");
        sw.WriteLine($"pad_handbrake {(int)Bindings.PadHandbrake}");
        sw.WriteLine($"pad_enter {(int)Bindings.PadEnter}");
        sw.WriteLine($"pad_lookback {(int)Bindings.PadLookBack}");
        sw.WriteLine($"pad_lookleft {(int)Bindings.PadLookLeft}");
        sw.WriteLine($"pad_lookright {(int)Bindings.PadLookRight}");
        sw.WriteLine($"pad_togglemusic {(int)Bindings.PadToggleMusic}");
        sw.WriteLine($"pad_togglesfx {(int)Bindings.PadToggleSFX}");
        sw.WriteLine($"pad_togglearrace {(int)Bindings.PadToggleArrace}");
        sw.WriteLine($"pad_toggleradar {(int)Bindings.PadToggleRadar}");
        sw.WriteLine($"pad_togglehud {(int)Bindings.PadToggleHud}");
        sw.WriteLine($"pad_cycleview {(int)Bindings.PadCycleView}");
        sw.WriteLine($"pad_carcam {(int)Bindings.PadCarCam}");
        sw.WriteLine($"pad_chat {(int)Bindings.PadOpenChat}");
        sw.WriteLine($"pad_ptt {(int)Bindings.PadPushToTalk}");
        sw.WriteLine($"pad_radarzoomin {(int)Bindings.PadRadarZoomIn}");
        sw.WriteLine($"pad_radarzoomout {(int)Bindings.PadRadarZoomOut}");
        sw.WriteLine($"pad_console {(int)Bindings.PadToggleDevConsole}");
        for (var i = 0; i < 10; i++)
            sw.WriteLine($"pad_lockslot{i + 1} {(int)Bindings.PadLockSlots[i]}");

        return sw.ToString();
    }

    /// <summary>
    /// Restore settings from a previously-saved config string.
    /// Used to revert changes when Cancel is clicked.
    /// </summary>
    public static void LoadConfigFromSnapshot(string configString)
    {
        Bindings = new KeyBindings();
        LockMouseInGame = true;
        HudSkin = HudSkinId.Default;
        HudScale = HudScaleSettings.Default;
        HudSafeZoneHorizontal = HudSafeZoneSettings.Default;
        HudSafeZoneVertical = HudSafeZoneSettings.Default;
        HudRadar = true;
        HudClassicMeters = true;
        HudOpponents = true;
        HudNameTags = true;
        HudFlash = true;
        RecordOnlineRaces = true;
        DiscordRichPresence = true;
        WorldMeters = WorldMeterStyle.Bars;
        MenuStage = MenuPreferences.LastPlayedStage;
        MenuMusic = MenuPreferences.StageSoundtrack;
        EarlyBuildWarningDismissed = false;
        ArchiveBrowserWarningDismissed = false;
        VoiceEnabled = true;
        VoiceMode = VoiceActivationMode.PushToTalk;
        VoiceDevice = "Default microphone";
        VoiceGain = 1.0f;
        VoiceVolume = 1.0f;
        VoiceDenoise = true;
        VoiceVadThreshold = 0.03f;
        MutedVoiceAccounts.Clear();
        InitializeCameraConfig(configString);
        using var sr = new StringReader(configString);

        while (sr.ReadLine() is { } line)
        {
            var trimmed = line.Trim();

            if (string.IsNullOrEmpty(trimmed) || trimmed.StartsWith("//"))
                continue;

            var parts = trimmed.Split(' ', 2, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

            if (parts.Length != 2)
                continue;

            ParseConfigLine(parts[0], parts[1]);
        }

        ApplySettings(out _);
    }

    /// <summary>
    /// Parse a single "key value" config line and update the corresponding static field.
    /// </summary>
    private static void ParseConfigLine(string key, string value)
    {
        try
        {
            switch (key)
            {
                // Video settings
                case "video_renderer3":
                    _selectedRenderer = Renderers.IndexOf(value) is var rend and > -1 ? rend : _selectedRenderer;
                    _originalRenderer = _selectedRenderer;

                    break;
                case "video_resolution3":
                    _selectedResolution = Resolutions.IndexOf(value) is var res and > -1 ? res : _selectedResolution;

                    break;
                case "video_displaymode":
                    _selectedDisplayMode = int.Parse(value, CultureInfo.InvariantCulture);

                    break;
                case "video_vsync":
                    _vsync = int.Parse(value) != 0;

                    break;
                case "video_antialias":
                    _antialias = Math.Clamp(
                        int.Parse(value, CultureInfo.InvariantCulture),
                        0,
                        AntialiasSampleCounts.Length - 1
                    );

                    break;
                case "video_fps":
                    _fpsLimit = int.Parse(value, CultureInfo.InvariantCulture);

                    break;
                case "video_linewidth2":
                    _lineWidth = float.Parse(value, CultureInfo.InvariantCulture);

                    break;
                case "video_distant_outline_behavior":
                    _distantOutlineBehavior = ParseDistantOutlineBehavior(value, _distantOutlineBehavior);

                    break;
                case "video_shadow_cascade":
                    _shadowCascadeLevel = int.Parse(value, CultureInfo.InvariantCulture);

                    break;
                case "video_shadow_res":
                    _shadowResolution = int.Parse(value, CultureInfo.InvariantCulture);

                    break;
                case "video_low_latency":
                    _lowLatency = int.Parse(value) != 0;

                    break;
                case "video_pixel_outlines":
                    _pixelOutlines = int.Parse(value) != 0;

                    break;
                case "video_transparent_glass":
                    _transparentGlass = int.Parse(value) != 0;

                    break;
                case "video_render_distance":
                    _renderDistance = Math.Clamp(
                        int.Parse(value, CultureInfo.InvariantCulture),
                        0,
                        RenderDistances.Length - 1
                    );

                    break;
                case "video_weather_effects":
                    _weatherEffects = int.Parse(value) != 0;

                    break;

                // Audio settings
                case "audio_mute":
                    _muteAll = int.Parse(value) != 0;

                    break;
                case "audio_master":
                    _masterVolume = float.Parse(value, CultureInfo.InvariantCulture);

                    break;
                case "audio_music":
                    _musicVolume = float.Parse(value, CultureInfo.InvariantCulture);

                    break;
                case "audio_effects":
                    _effectsVolume = float.Parse(value, CultureInfo.InvariantCulture);

                    break;
                case "audio_remaster":
                    _remasteredMusic = int.Parse(value) != 0;

                    break;

                case "voice_enabled":
                    VoiceEnabled = int.Parse(value) != 0;

                    break;
                case "voice_mode":
                    if (Enum.IsDefined(typeof(VoiceActivationMode), int.Parse(value)))
                        VoiceMode = (VoiceActivationMode)int.Parse(value);

                    break;
                case "voice_device":
                    VoiceDevice = value;

                    break;
                case "voice_gain":
                    VoiceGain = Math.Clamp(float.Parse(value, CultureInfo.InvariantCulture), 0.25f, 4.0f);

                    break;
                case "voice_volume":
                    VoiceVolume = Math.Clamp(float.Parse(value, CultureInfo.InvariantCulture), 0f, 1.0f);

                    break;
                case "voice_denoise":
                    VoiceDenoise = int.Parse(value) != 0;

                    break;
                case "voice_vad":
                    VoiceVadThreshold = Math.Clamp(float.Parse(value, CultureInfo.InvariantCulture), 0.005f, 0.3f);

                    break;
                case "voice_muted_accounts":
                    MutedVoiceAccounts.Clear();

                    foreach (var part in value.Split(',', StringSplitOptions.RemoveEmptyEntries))
                    {
                        if (int.TryParse(part, out var mutedId))
                            MutedVoiceAccounts.Add(mutedId);
                    }

                    break;
                case "hud_skin":
                    HudSkin = HudSkinId.Normalize(value);

                    break;
                case "hud_scale":
                    HudScale = HudScaleSettings.Parse(value);

                    break;
                case "hud_safezone_x":
                    HudSafeZoneHorizontal = HudSafeZoneSettings.Parse(value);

                    break;
                case "hud_safezone_y":
                    HudSafeZoneVertical = HudSafeZoneSettings.Parse(value);

                    break;
                case "hud_classic_meters":
                    HudClassicMeters = int.Parse(value) != 0;

                    break;
                case "hud_radar":
                    HudRadar = int.Parse(value) != 0;

                    break;
                case "hud_opponents":
                    HudOpponents = int.Parse(value) != 0;

                    break;
                case "hud_nametags":
                    HudNameTags = int.Parse(value) != 0;

                    break;
                case "show_other_cosmetics":
                    ShowOtherCosmetics = int.Parse(value) != 0;

                    break;
                case "record_online_races":
                    RecordOnlineRaces = int.Parse(value) != 0;

                    break;
                case "discord_rich_presence":
                    DiscordRichPresence = int.Parse(value) != 0;

                    break;
                case "hud_flash":
                    HudFlash = int.Parse(value) != 0;

                    break;
                case "hud_world_meters":
                    WorldMeters = value == "radial" ? WorldMeterStyle.Radial : WorldMeterStyle.Bars;

                    break;
                case "lock_mouse_in_game":
                    LockMouseInGame = int.Parse(value) != 0;

                    break;
                case "menu_stage":
                    MenuStage = MenuPreferences.NormalizeStage(value);

                    break;
                case "menu_music":
                    MenuMusic = MenuPreferences.NormalizeMusic(value);

                    break;
                case "menu_early_build_warning_dismissed":
                    EarlyBuildWarningDismissed = value == "1";

                    break;
                case "menu_archive_browser_warning_dismissed":
                    ArchiveBrowserWarningDismissed = value == "1";

                    break;

                // Camera settings
                case "camera_preset_name":
                    _cameraPresetName = value;

                    break;
                case "camera_presets":
                    _cameraPresets = CameraPresetConfig.ReadPresets(value);

                    break;
                case "camera_modified_preset":
                    _modifiedCameraPreset = CameraPresetConfig.ReadPresets(value).FirstOrDefault();

                    break;

                // Key bindings
                case "key_accelerate":
                    Bindings.Accelerate = (Key)int.Parse(value, CultureInfo.InvariantCulture);

                    break;
                case "key_ab":
                    Bindings.AerialBounce = (Key)int.Parse(value, CultureInfo.InvariantCulture);

                    break;
                case "key_smoothturn":
                    Bindings.AerialStrafe = (Key)int.Parse(value, CultureInfo.InvariantCulture);

                    break;
                case string s when s.StartsWith("key_gamemode", StringComparison.Ordinal)
                        && int.TryParse(
                            s["key_gamemode".Length..],
                            out var actionIndex
                        )
                        && actionIndex is >= 1 and <= 10:
                    Bindings.SetGamemodeActionKey(actionIndex - 1, (Key)int.Parse(value, CultureInfo.InvariantCulture));

                    break;
                case "key_turnleft":
                    Bindings.TurnLeft = (Key)int.Parse(value, CultureInfo.InvariantCulture);

                    break;
                case "key_turnright":
                    Bindings.TurnRight = (Key)int.Parse(value, CultureInfo.InvariantCulture);

                    break;
                case "key_handbrake":
                    Bindings.Handbrake = (Key)int.Parse(value, CultureInfo.InvariantCulture);

                    break;
                case "key_lookback":
                    Bindings.LookBack = (Key)int.Parse(value, CultureInfo.InvariantCulture);

                    break;
                case "key_lookleft":
                    Bindings.LookLeft = (Key)int.Parse(value, CultureInfo.InvariantCulture);

                    break;
                case "key_lookright":
                    Bindings.LookRight = (Key)int.Parse(value, CultureInfo.InvariantCulture);

                    break;
                case "key_togglemusic":
                    Bindings.ToggleMusic = (Key)int.Parse(value, CultureInfo.InvariantCulture);

                    break;
                case "key_togglesfx":
                    Bindings.ToggleSFX = (Key)int.Parse(value, CultureInfo.InvariantCulture);

                    break;
                case "key_togglearrace":
                    Bindings.ToggleArrace = (Key)int.Parse(value, CultureInfo.InvariantCulture);

                    break;
                case "key_console":
                    Bindings.ToggleDevConsole = (Key)int.Parse(value, CultureInfo.InvariantCulture);

                    break;
                case "key_toggleradar":
                    Bindings.ToggleRadar = (Key)int.Parse(value, CultureInfo.InvariantCulture);

                    break;
                case "key_radarzoomin":
                    Bindings.RadarZoomIn = (Key)int.Parse(value, CultureInfo.InvariantCulture);

                    break;
                case "key_radarzoomout":
                    Bindings.RadarZoomOut = (Key)int.Parse(value, CultureInfo.InvariantCulture);

                    break;
                case "key_togglehud":
                    Bindings.ToggleHud = (Key)int.Parse(value, CultureInfo.InvariantCulture);

                    break;
                case "key_cycleview":
                    Bindings.CycleView = (Key)int.Parse(value, CultureInfo.InvariantCulture);

                    break;
                case "key_carcam":
                    Bindings.CarCam = (Key)int.Parse(value, CultureInfo.InvariantCulture);

                    break;
                case "key_chat":
                    Bindings.OpenChat = (Key)int.Parse(value, CultureInfo.InvariantCulture);

                    break;
                case "key_ptt":
                    Bindings.PushToTalk = (Key)int.Parse(value, CultureInfo.InvariantCulture);

                    break;
                case "key_enter":
                    Bindings.Enter = (Key)int.Parse(value, CultureInfo.InvariantCulture);

                    break;
                case "key_lockslot1": Bindings.LockSlot1 = (Key)int.Parse(value, CultureInfo.InvariantCulture); break;
                case "key_lockslot2": Bindings.LockSlot2 = (Key)int.Parse(value, CultureInfo.InvariantCulture); break;
                case "key_lockslot3": Bindings.LockSlot3 = (Key)int.Parse(value, CultureInfo.InvariantCulture); break;
                case "key_lockslot4": Bindings.LockSlot4 = (Key)int.Parse(value, CultureInfo.InvariantCulture); break;
                case "key_lockslot5": Bindings.LockSlot5 = (Key)int.Parse(value, CultureInfo.InvariantCulture); break;
                case "key_lockslot6": Bindings.LockSlot6 = (Key)int.Parse(value, CultureInfo.InvariantCulture); break;
                case "key_lockslot7": Bindings.LockSlot7 = (Key)int.Parse(value, CultureInfo.InvariantCulture); break;
                case "key_lockslot8": Bindings.LockSlot8 = (Key)int.Parse(value, CultureInfo.InvariantCulture); break;
                case "key_lockslot9": Bindings.LockSlot9 = (Key)int.Parse(value, CultureInfo.InvariantCulture); break;
                case "key_lockslot10": Bindings.LockSlot10 = (Key)int.Parse(value, CultureInfo.InvariantCulture); break;
                case "pad_accelerate": Bindings.PadAccelerate = (GamepadInput)int.Parse(value, CultureInfo.InvariantCulture); break;
                case "pad_ab": Bindings.PadAerialBounce = (GamepadInput)int.Parse(value, CultureInfo.InvariantCulture); break;
                case "pad_smoothturn": Bindings.PadAerialStrafe = (GamepadInput)int.Parse(value, CultureInfo.InvariantCulture); break;
                case string s when s.StartsWith("pad_gamemode", StringComparison.Ordinal)
                        && int.TryParse(
                            s["pad_gamemode".Length..],
                            out var padActionIndex
                        )
                        && padActionIndex is >= 1 and <= 10:
                    Bindings.SetGamemodeActionPadKey(
                        padActionIndex - 1,
                        (GamepadInput)int.Parse(value, CultureInfo.InvariantCulture)
                    );

                    break;
                case string s2 when s2.StartsWith("pad_lockslot", StringComparison.Ordinal)
                        && int.TryParse(
                            s2["pad_lockslot".Length..],
                            out var padLockIndex
                        )
                        && padLockIndex is >= 1 and <= 10:
                    Bindings.SetLockSlotPadKey(padLockIndex - 1, (GamepadInput)int.Parse(value, CultureInfo.InvariantCulture));

                    break;
                case "pad_brake": Bindings.PadBrake = (GamepadInput)int.Parse(value, CultureInfo.InvariantCulture); break;
                case "pad_turnleft": Bindings.PadTurnLeft = (GamepadInput)int.Parse(value, CultureInfo.InvariantCulture); break;
                case "pad_turnright": Bindings.PadTurnRight = (GamepadInput)int.Parse(value, CultureInfo.InvariantCulture); break;
                case "pad_handbrake": Bindings.PadHandbrake = (GamepadInput)int.Parse(value, CultureInfo.InvariantCulture); break;
                case "pad_enter": Bindings.PadEnter = (GamepadInput)int.Parse(value, CultureInfo.InvariantCulture); break;
                case "pad_lookback": Bindings.PadLookBack = (GamepadInput)int.Parse(value, CultureInfo.InvariantCulture); break;
                case "pad_lookleft": Bindings.PadLookLeft = (GamepadInput)int.Parse(value, CultureInfo.InvariantCulture); break;
                case "pad_lookright": Bindings.PadLookRight = (GamepadInput)int.Parse(value, CultureInfo.InvariantCulture); break;
                case "pad_togglemusic": Bindings.PadToggleMusic = (GamepadInput)int.Parse(value, CultureInfo.InvariantCulture); break;
                case "pad_togglesfx": Bindings.PadToggleSFX = (GamepadInput)int.Parse(value, CultureInfo.InvariantCulture); break;
                case "pad_togglearrace": Bindings.PadToggleArrace = (GamepadInput)int.Parse(value, CultureInfo.InvariantCulture); break;
                case "pad_toggleradar": Bindings.PadToggleRadar = (GamepadInput)int.Parse(value, CultureInfo.InvariantCulture); break;
                case "pad_togglehud": Bindings.PadToggleHud = (GamepadInput)int.Parse(value, CultureInfo.InvariantCulture); break;
                case "pad_cycleview": Bindings.PadCycleView = (GamepadInput)int.Parse(value, CultureInfo.InvariantCulture); break;
                case "pad_carcam": Bindings.PadCarCam = (GamepadInput)int.Parse(value, CultureInfo.InvariantCulture); break;
                case "pad_chat": Bindings.PadOpenChat = (GamepadInput)int.Parse(value, CultureInfo.InvariantCulture); break;
                case "pad_ptt": Bindings.PadPushToTalk = (GamepadInput)int.Parse(value, CultureInfo.InvariantCulture); break;
                case "pad_radarzoomin": Bindings.PadRadarZoomIn = (GamepadInput)int.Parse(value, CultureInfo.InvariantCulture); break;
                case "pad_radarzoomout": Bindings.PadRadarZoomOut = (GamepadInput)int.Parse(value, CultureInfo.InvariantCulture); break;
                case "pad_console": Bindings.PadToggleDevConsole = (GamepadInput)int.Parse(value, CultureInfo.InvariantCulture); break;
            }
        }
        catch
        {
            /* skip malformed lines */
        }
    }

    public static bool TrySelectRenderer(ref Renderer renderer, ref AngleSelection angleSelection)
    {
        const string configPath = "data/cfg/config.cfg";

        string? selectedRenderer = null;

        if (TheVFS.VFS.FileExists(configPath))
        {
            foreach (var line in TheVFS.VFS.ReadAllLines(configPath))
            {
                var trimmed = line.Trim();

                if (string.IsNullOrEmpty(trimmed) || trimmed.StartsWith("//"))
                    continue;

                var parts = trimmed.Split(' ', 2, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

                if (parts.Length != 2)
                    continue;

                var key = parts[0];
                var value = parts[1];

                try
                {
                    switch (key)
                    {
                        // Video settings
                        case "video_renderer3":
                            selectedRenderer = value;

                            break;
                    }
                }
                catch
                {
                    // ignored
                }
            }
        }

        if (selectedRenderer != null && Renderers.Contains(selectedRenderer))
        {
            switch (selectedRenderer)
            {
                case "Auto":

                    return true;
                case "Metal via ANGLE":
                    renderer = Renderer.Angle;
                    angleSelection = new AngleSelection(AnglePlatformType.Metal, AngleDeviceType.Hardware);

                    return true;
                case "OpenGL":
                    renderer = Renderer.DesktopGl;

                    return true;
                case "WebGPU":
                    renderer = Renderer.WebGpu;

                    return true;
                // Deliberately NOT the entry above it. "DirectX 11 via ANGLE" goes through ANGLE's
                // D3D11 backend and is spelled the same way to the user, which is why both exist -
                // this one is our own backend over TerraFX, with no translation layer in between.
                case "DirectX 11":
                    renderer = Renderer.D3d11;

                    return true;
                case "Vulkan via ANGLE":
                    renderer = Renderer.Angle;
                    angleSelection = new AngleSelection(AnglePlatformType.Vulkan, AngleDeviceType.Hardware);

                    return true;
                case "DirectX 11 via ANGLE":
                    renderer = Renderer.Angle;
                    angleSelection = new AngleSelection(AnglePlatformType.D3d11, AngleDeviceType.Hardware);

                    return true;
                case "OpenGL via ANGLE":
                    renderer = Renderer.Angle;
                    angleSelection = new AngleSelection(AnglePlatformType.Gl, AngleDeviceType.Hardware);

                    return true;
                case "OpenGL ES via ANGLE":
                    renderer = Renderer.Angle;
                    angleSelection = new AngleSelection(AnglePlatformType.Gles, AngleDeviceType.Hardware);

                    return true;
            }
        }

        return false;
    }

    private static string GetDistantOutlineBehaviorConfigValue()
    {
        return _distantOutlineBehavior switch
        {
            DistantOutlineBehavior.DistanceFalloff => "distance_falloff",
            DistantOutlineBehavior.DistanceFalloffWithCutoff => "distance_falloff_with_cutoff",
            DistantOutlineBehavior.ClassicCutoff => "classic_cutoff",
            DistantOutlineBehavior.AlwaysRender => "always_render",
            DistantOutlineBehavior.HideOutlines => "hide_outlines",
            _ => "distance_falloff_with_cutoff"
        };
    }

    private static string GetDistantOutlineBehaviorDisplayName(DistantOutlineBehavior behavior)
    {
        return behavior switch
        {
            DistantOutlineBehavior.DistanceFalloff => "Distance Falloff",
            DistantOutlineBehavior.DistanceFalloffWithCutoff => "Distance Falloff (With Cutoff)",
            DistantOutlineBehavior.ClassicCutoff => "Classic Cutoff (NFM)",
            DistantOutlineBehavior.AlwaysRender => "Always Render",
            DistantOutlineBehavior.HideOutlines => "Hide Outlines",
            _ => behavior.ToString()
        };
    }

    private static DistantOutlineBehavior ParseDistantOutlineBehavior(
        string value,
        DistantOutlineBehavior fallback
    )
    {
        return value.ToLowerInvariant() switch
        {
            "distance_falloff" => DistantOutlineBehavior.DistanceFalloff,
            "distance_falloff_with_cutoff" => DistantOutlineBehavior.DistanceFalloffWithCutoff,
            "classic_cutoff" => DistantOutlineBehavior.ClassicCutoff,
            "always_render" => DistantOutlineBehavior.AlwaysRender,
            "hide_outlines" => DistantOutlineBehavior.HideOutlines,
            _ => fallback
        };
    }

    /// <summary>
    /// The multisample count the persisted settings ask for, normalized: 0 when the "Off" entry is
    /// selected, 0 for "MSAA 1x" (which the list uses to mean off as well), and the ladder's count
    /// otherwise.
    ///
    /// A property rather than a field on purpose - it is derived, and a field could disagree with
    /// <see cref="_antialias"/>. Its sibling on the graphics side is
    /// <c>GraphicsSettingsShim.DesiredMultiSampleCount</c>, which says the same thing for callers
    /// that have a device; this one exists because <c>WorldGame</c> has to ask the window for the
    /// sample count in the constructor, before any device and therefore before that shim exists.
    ///
    /// Composed from <see cref="AntialiasToSampleCount"/> rather than restating the ladder, so the
    /// "// must be powers of 2" rule above stays written down once.
    /// </summary>
    public static int RequestedMultiSampleCount =>
        _antialias > 0 ? AntialiasToSampleCount(_antialias) : 0;

    /// <summary>
    /// Parses <c>data/cfg/config.cfg</c> into the settings fields, touching no game instance and
    /// applying nothing.
    ///
    /// Split out of <see cref="LoadConfig"/> so that <c>Main</c> can read the persisted settings
    /// <em>before</em> it constructs <c>WorldGame</c>. That ordering is not cosmetic: the GL
    /// renderers bake the multisample count into the window's pixel format, so the value has to be
    /// known before the constructor creates the window and the context, and this used to run from
    /// <c>LoadContent</c> - after all of that - which is why the MSAA setting could not reach the
    /// context at all.
    ///
    /// Deliberately does not call <see cref="ApplySettings"/>, which needs a live
    /// <c>GameSparker.Game</c> and so cannot run this early. See <see cref="ApplyLoadedSettings"/>.
    /// </summary>
    public static void LoadConfigValues()
    {
        LockMouseInGame = true;
        HudSkin = HudSkinId.Default;
        HudScale = HudScaleSettings.Default;
        HudSafeZoneHorizontal = HudSafeZoneSettings.Default;
        HudSafeZoneVertical = HudSafeZoneSettings.Default;
        HudRadar = true;
        HudClassicMeters = true;
        HudOpponents = true;
        HudNameTags = true;
        HudFlash = true;
        RecordOnlineRaces = true;
        DiscordRichPresence = true;
        WorldMeters = WorldMeterStyle.Bars;
        MenuStage = MenuPreferences.LastPlayedStage;
        MenuMusic = MenuPreferences.StageSoundtrack;
        EarlyBuildWarningDismissed = false;
        ArchiveBrowserWarningDismissed = false;

        try
        {
            const string configPath = "data/cfg/config.cfg";

            if (!TheVFS.VFS.FileExists(configPath))
            {
                Logging.Warning("No config file found, using defaults.");
                InitializeCameraConfig("");

                return;
            }

            var content = TheVFS.VFS.ReadAllText(configPath);
            InitializeCameraConfig(content);

            foreach (var line in content.Split('\n'))
            {
                var trimmed = line.Trim();

                if (string.IsNullOrEmpty(trimmed) || trimmed.StartsWith("//"))
                    continue;

                var parts = trimmed.Split(' ', 2, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

                if (parts.Length != 2)
                    continue;

                var key = parts[0];
                var value = parts[1];
                ParseConfigLine(key, value);
            }

            Logging.Debug($"Config loaded from {configPath}");
        }
        catch (Exception ex)
        {
            SentrySdk.CaptureException(ex);
            Logging.Error($"Error loading config: {ex.Message}");
        }
    }

    /// <summary>
    /// Pushes the values <see cref="LoadConfigValues"/> parsed onto the live game.
    ///
    /// Separate from the parse because of <em>when</em> it can run: <see cref="ApplySettings"/>
    /// dereferences <c>GameSparker.Game</c>, so this cannot be called until the game has been
    /// constructed and installed - which is strictly later than
    /// <see cref="LoadConfigValues"/> has to run. Splitting them is what lets the persisted MSAA
    /// count be known before the window is created while leaving every other setting applied at the
    /// original moment.
    ///
    /// The failure mode this preserves is subtle, so it is spelled out: <c>GraphicsSettingsShim</c>
    /// holds <c>PreferMultiSampling</c>/<c>MultiSampleCount</c> as its own state, and
    /// <see cref="ApplySettings"/> only assigns them when they differ from what it reads back. Before
    /// the constructor consumed <see cref="RequestedMultiSampleCount"/>, that state started at the
    /// default and the config's value reached it here; the constructor now seeds the window from the
    /// config, and this call then finds the shim already holding those values. Both halves therefore
    /// agree, and the "waiting to be applied" state the restart prompt depends on is not created for
    /// a setting that was granted at startup.
    /// </summary>
    public static void ApplyLoadedSettings()
    {
        try
        {
            ApplySettings(out _);
        }
        catch (Exception ex)
        {
            SentrySdk.CaptureException(ex);
            Logging.Error($"Error applying loaded config: {ex.Message}");
        }
    }

    /// <summary>
    /// Reads the config and applies it, for callers that have a live game and want both.
    ///
    /// Kept because the split is an implementation detail of the startup ordering rather than a new
    /// contract: this is still the whole operation, in the order it always ran in.
    /// </summary>
    public static void LoadConfig()
    {
        LoadConfigValues();
        ApplyLoadedSettings();
    }

    // ── Static API for CEF SettingsHandler ──────────────────────────

    /// <summary>
    /// Snapshot of all current settings for serialization to JS.
    /// </summary>
    public static SettingsSnapshot GetCurrentSnapshot()
    {
        SyncRuntimeOutlineSettings();
        RememberModifiedCamera();
        var borderlessResolution = "";

        if (!OperatingSystem.IsBrowser() && _selectedDisplayMode == 2)
        {
            var (width, height) = SdlWindow.GetPrimaryDesktopResolution();
            borderlessResolution = $"{width} x {height}";
        }

        // Only Key-typed properties are bindings. Everything else on KeyBindings (such as the
        // LockSlots view) is derived and must not appear, but a new Key property shows up here
        // automatically - so the filter is by type, not by a name list to keep in step.
        var bindingProps = typeof(KeyBindings).GetProperties()
            .Where(p => p.PropertyType == typeof(Key)).ToArray();
        var keyBindings = new KeyBindingData[bindingProps.Length];

        for (var i = 0; i < bindingProps.Length; i++)
        {
            var prop = bindingProps[i];
            keyBindings[i] = new KeyBindingData
            {
                Action = prop.Name,
                DisplayName = prop.Name.StartsWith("LockSlot", StringComparison.Ordinal)
                    ? $"Lock Arrow on Car {prop.Name["LockSlot".Length..]}"
                    : prop.Name switch
                    {
                        nameof(KeyBindings.OpenChat) => "Open Chat",
                        nameof(KeyBindings.PushToTalk) => "Push to Talk",
                        nameof(KeyBindings.RadarZoomIn) => "Radar Zoom In",
                        nameof(KeyBindings.RadarZoomOut) => "Radar Zoom Out",
                        nameof(KeyBindings.ToggleHud) => "Toggle HUD",
                        nameof(KeyBindings.CarCam) => "Car Cam",
                        string n when n.StartsWith("GamemodeAction") => $"Gamemode Action {n["GamemodeAction".Length..]}",
                        _ => prop.Name
                    },
                KeyCode = (int)(prop.GetValue(Bindings) as Key? ?? Key.None),
                GamepadCode = (int)Bindings.PadBindingFor(prop.Name),
                GamepadName = Bindings.PadBindingFor(prop.Name).DisplayName()
            };
        }

        return new SettingsSnapshot
        {
            SelectedRenderer = _selectedRenderer,
            SelectedResolution = _selectedResolution,
            BorderlessResolution = borderlessResolution,
            SelectedDisplayMode = _selectedDisplayMode,
            Vsync = _vsync,
            FpsLimit = _fpsLimit,
            Antialias = _antialias,
            AppliedAntialias = SampleCountToAntialias(GameSparker.Game.Graphics.AppliedMultiSampleCount),
            AntialiasRequiresRestart = GameSparker.Game.Graphics.RequiresRestartForMultiSampling,
            ShadowCascadeLevel = _shadowCascadeLevel,
            ShadowResolution = _shadowResolution,
            RenderDistance = _renderDistance,
            LowLatency = _lowLatency,
            PixelOutlines = _pixelOutlines,
            TransparentGlass = _transparentGlass,
            WeatherEffects = _weatherEffects,
            LineWidth = _lineWidth,
            DistantOutlineBehavior = (int)_distantOutlineBehavior,
            MasterVolume = _masterVolume,
            MusicVolume = _musicVolume,
            EffectsVolume = _effectsVolume,
            MuteAll = _muteAll,
            RemasteredMusic = _remasteredMusic,
            VoiceEnabled = VoiceEnabled,
            VoiceMode = (int)VoiceMode,
            VoiceDevice = VoiceDevice,
            VoiceGain = VoiceGain,
            VoiceVolume = VoiceVolume,
            VoiceDenoise = VoiceDenoise,
            VoiceVadThreshold = VoiceVadThreshold,
            Fov = _fov,
            FollowY = _followY,
            FollowZ = _followZ,
            SmoothFov = _smoothFov,
            CameraPresets = [CameraPreset.NFMW, CameraPreset.Classic, .. _cameraPresets],
            ModifiedCameraPreset = _modifiedCameraPreset,
            CameraPresetName = _cameraPresetName,
            SelectedCameraPreset = SelectedCameraPreset(),
            MenuStage = MenuStage,
            HudSkin = HudSkin,
            LockMouseInGame = LockMouseInGame,
            HudScale = HudScale,
            HudSafeZoneHorizontal = HudSafeZoneHorizontal,
            HudSafeZoneVertical = HudSafeZoneVertical,
            HudClassicMeters = HudClassicMeters,
            HudRadar = HudRadar,
            HudOpponents = HudOpponents,
            HudNameTags = HudNameTags,
            ShowOtherCosmetics = ShowOtherCosmetics,
            HudFlash = HudFlash,
            RecordOnlineRaces = RecordOnlineRaces,
            DiscordRichPresence = DiscordRichPresence,
            WorldMeters = WorldMeters,
            MenuMusic = MenuMusic,
            KeyBindings = keyBindings
        };
    }

    private static void SyncRuntimeOutlineSettings()
    {
        // Console commands can change these directly, so refresh the model before snapshotting or saving it.
        _lineWidth = World.OutlineThickness;
        _pixelOutlines = World.PixelOutlines;
        _transparentGlass = World.TransparentGlass;
        _distantOutlineBehavior = World.DistantOutlineBehavior;
    }

    /// <summary>
    /// Lists of valid choices for dropdowns, for the current OS platform.
    /// </summary>
    public static AvailableOptions GetAvailableOptions()
    {
        HudSkinRegistry.Refresh();

        return new AvailableOptions
        {
            HudSkins = HudSkinRegistry.Options,
            Renderers = Renderers,
            Resolutions = Resolutions,
            DisplayModes = DisplayModes,
            AntialiasModes = AntialiasModes,
            ShadowCascadeLevels = ShadowCascadeLevelNames,
            ShadowResolutions = ShadowResolutionNames,
            RenderDistanceNames = RenderDistanceNames,
            MenuStages = MenuPreferences.GetStages(TheVFS.VFS),
            MenuTracks = MenuPreferences.GetMusic(TheVFS.VFS)
,
            VoiceDevices = GetVoiceDevices()
        };
    }

    /// <summary>
    /// Apply a single setting change from JS. Key is the setting name,
    /// value is parsed from the JsonElement.
    /// </summary>
    /// <summary>
    /// Applies a single setting change. <paramref name="value"/> is an <see cref="int"/>,
    /// <see cref="float"/> or <see cref="bool"/>; a key binding additionally carries an
    /// action name via <paramref name="action"/>.
    /// </summary>
    public static void ApplySetting(string key, object? value, string? action = null)
    {
        switch (key)
        {
            // Video
            case "selectedRenderer":
                // Bounded by the list: the UI sends an index, and an out-of-range one would leave
                // SaveConfig indexing past the end when it writes the name back.
                if (AsInt(value) is { } renderer && renderer >= 0 && renderer < Renderers.Length)
                    _selectedRenderer = renderer;

                break;
            case "selectedResolution":
                if (AsInt(value) is { } resolution && resolution >= 0 && resolution < _resolutions.Length)
                    _selectedResolution = resolution;

                break;
            case "selectedDisplayMode":

                if (AsInt(value) is { } displayMode && displayMode >= 0 && displayMode < DisplayModes.Length)
                {
                    _selectedDisplayMode = displayMode;
                    RefreshSupportedResolutions();
                }

                break;
            case "vsync":
                if (value is bool vsync)
                    _vsync = vsync;

                break;
            case "fpsLimit":
                if (AsInt(value) is { } fpsLimit)
                    _fpsLimit = fpsLimit;

                break;
            case "antialias":
                if (AsInt(value) is { } antialias)
                    _antialias = Math.Clamp(antialias, 0, AntialiasSampleCounts.Length - 1);

                break;
            case "shadowCascadeLevel":
                if (AsInt(value) is { } cascade)
                    _shadowCascadeLevel = cascade;

                break;
            case "shadowResolution":
                if (AsInt(value) is { } shadowResolution)
                    _shadowResolution = shadowResolution;

                break;
            case "renderDistance":
                if (AsInt(value) is { } renderDistance)
                    _renderDistance = Math.Clamp(renderDistance, 0, RenderDistances.Length - 1);

                break;
            case "lowLatency":
                if (value is bool lowLatency)
                    _lowLatency = lowLatency;

                break;
            case "pixelOutlines":
                if (value is bool pixelOutlines)
                    _pixelOutlines = pixelOutlines;

                break;
            case "transparentGlass":
                if (value is bool transparentGlass)
                    _transparentGlass = transparentGlass;

                break;
            case "weatherEffects":
                if (value is bool weatherEffects)
                    _weatherEffects = weatherEffects;

                break;
            case "lineWidth":
                if (AsFloat(value) is { } lineWidth)
                    _lineWidth = lineWidth;

                break;
            case "distantOutlineBehavior":
                if (AsInt(value) is { } outline && Enum.IsDefined(typeof(DistantOutlineBehavior), outline))
                    _distantOutlineBehavior = (DistantOutlineBehavior)outline;

                break;

            // Audio
            case "masterVolume":
                if (AsFloat(value) is { } masterVolume)
                    _masterVolume = masterVolume;

                break;
            case "musicVolume":
                if (AsFloat(value) is { } musicVolume)
                    _musicVolume = musicVolume;

                break;
            case "effectsVolume":
                if (AsFloat(value) is { } effectsVolume)
                    _effectsVolume = effectsVolume;

                break;
            case "muteAll":
                if (value is bool muteAll)
                    _muteAll = muteAll;

                break;
            case "remasteredMusic":
                if (value is bool remasteredMusic)
                    _remasteredMusic = remasteredMusic;

                break;

            case "voiceEnabled":
                if (value is bool voiceEnabled)
                    VoiceEnabled = voiceEnabled;

                break;
            case "voiceMode":
                if (AsInt(value) is { } voiceModeInt && Enum.IsDefined(typeof(VoiceActivationMode), voiceModeInt))
                    VoiceMode = (VoiceActivationMode)voiceModeInt;

                break;
            case "voiceDevice":
                if (value is string voiceDevice)
                    VoiceDevice = voiceDevice;

                break;
            case "voiceGain":
                if (AsFloat(value) is { } voiceGain)
                    VoiceGain = Math.Clamp(voiceGain, 0.25f, 4.0f);

                break;
            case "voiceVolume":
                if (AsFloat(value) is { } voiceVolume)
                    VoiceVolume = Math.Clamp(voiceVolume, 0f, 1.0f);

                break;
            case "voiceDenoise":
                if (value is bool voiceDenoise)
                    VoiceDenoise = voiceDenoise;

                break;
            case "voiceVadThreshold":
                if (AsFloat(value) is { } voiceVad)
                    VoiceVadThreshold = Math.Clamp(voiceVad, 0.005f, 0.3f);

                break;

            case "hudSkin":
                if (value is string skin)
                    HudSkin = HudSkinId.Normalize(skin);

                break;
            case "lockMouseInGame":
                if (value is bool lockMouse)
                    LockMouseInGame = lockMouse;

                break;
            case "hudScale":
                if (AsFloat(value) is { } hudScale)
                    HudScale = HudScaleSettings.Normalize(hudScale);

                break;
            case "hudSafeZoneHorizontal":
                if (AsFloat(value) is { } hudSafeZoneHorizontal)
                    HudSafeZoneHorizontal = HudSafeZoneSettings.Normalize(hudSafeZoneHorizontal);

                break;
            case "hudSafeZoneVertical":
                if (AsFloat(value) is { } hudSafeZoneVertical)
                    HudSafeZoneVertical = HudSafeZoneSettings.Normalize(hudSafeZoneVertical);

                break;
            case "hudClassicMeters":
                if (value is bool classicMeters)
                    HudClassicMeters = classicMeters;

                break;
            case "hudRadar":
                if (value is bool radar)
                    HudRadar = radar;

                break;
            case "hudOpponents":
                if (value is bool opponents)
                    HudOpponents = opponents;

                break;
            case "hudNameTags":
                if (value is bool nameTags)
                    HudNameTags = nameTags;

                break;
            case "showOtherCosmetics":
                if (value is bool otherCosmetics)
                    ShowOtherCosmetics = otherCosmetics;

                break;
            case "recordOnlineRaces":
                if (value is bool record)
                    RecordOnlineRaces = record;

                break;
            case "discordRichPresence":
                if (value is bool presence)
                    DiscordRichPresence = presence;

                break;
            case "hudFlash":
                if (value is bool flash)
                    HudFlash = flash;

                break;
            case "worldMeters":
                if (value is WorldMeterStyle meters)
                    WorldMeters = meters;

                break;
            case "menuStage":
                if (value is string stage)
                    MenuStage = MenuPreferences.NormalizeStage(stage);

                break;
            case "menuMusic":
                if (value is string music)
                    MenuMusic = MenuPreferences.NormalizeMusic(music);

                break;

            // Camera
            case "fov":
                if (AsFloat(value) is { } fov)
                    _fov = fov;

                break;
            case "followY":
                if (AsInt(value) is { } followY)
                    _followY = followY;

                break;
            case "followZ":
                if (AsInt(value) is { } followZ)
                    _followZ = followZ;

                break;
            case "smoothFov":
                if (value is bool smoothFov)
                    _smoothFov = smoothFov;

                break;

            // Key binding
            case "keyBinding":
                if (action is { } actionName && AsInt(value) is { } keyCode)
                    typeof(KeyBindings).GetProperty(actionName)?.SetValue(Bindings, (Key)keyCode);

                break;

            // Gamepad binding (paired with the keyboard binding above)
            case "gamepadBinding":
                if (action is { } padActionName && AsInt(value) is { } padCode)
                    Bindings.SetPadBinding(padActionName, (GamepadInput)padCode);

                break;
        }

        if (key is "fov" or "followY" or "followZ" or "smoothFov")
        {
            SetCamera(CurrentCamera(_cameraPresetName));
            RememberModifiedCamera();
        }

        // Apply immediately for live preview
        ApplySettings(out _);
    }

    private static int? AsInt(object? value) => value switch
    {
        int i => i,
        float f => (int)f,
        double d => (int)d,
        _ => null
    };

    private static float? AsFloat(object? value) => value switch
    {
        float f => f,
        int i => i,
        double d => (float)d,
        _ => null
    };

    /// <summary>
    /// Reset every key binding to its default.
    /// </summary>
    public static void ResetKeyBindingDefaults()
    {
        Bindings = new KeyBindings();
        ApplySettings(out _);
    }

    /// <summary>
    /// Reset camera settings to defaults.
    /// </summary>
    public static void ResetCameraDefaults()
    {
        SelectCameraPreset(CameraPreset.NFMW.Name);
    }

    private static CameraPreset CurrentCamera(string name) => new(name, _fov, _followY, _followZ, _smoothFov);

    private static void SetCamera(CameraPreset preset)
    {
        preset = preset.Clamp();
        _fov = preset.Fov;
        _followY = preset.FollowY;
        _followZ = preset.FollowZ;
        _smoothFov = preset.SmoothFov;
    }

    private static void InitializeCameraConfig(string content)
    {
        SetCamera(CameraPresetConfig.ReadCamera(content));
        _cameraPresets = [];
        _modifiedCameraPreset = null;
        _cameraPresetName = "";
    }

    private static void RememberModifiedCamera()
    {
        if (SelectedCameraPreset() < 0)
            _modifiedCameraPreset = CurrentCamera("Modified");
    }

    public static void SelectModifiedCameraPreset()
    {
        if (_modifiedCameraPreset is not { } modified)
            return;
        SetCamera(modified);
        _cameraPresetName = "";
        ApplySettings(out _);
    }

    private static int SelectedCameraPreset()
    {
        CameraPreset[] presets = [CameraPreset.NFMW, CameraPreset.Classic, .. _cameraPresets];
        var current = CurrentCamera("");
        var index = Array.FindIndex(presets, p => p.Name == _cameraPresetName && p.Matches(current));
        if (index < 0)
            index = Array.FindIndex(presets, p => p.Matches(current));

        return index;
    }

    public static void SelectCameraPreset(string name)
    {
        CameraPreset[] presets = [CameraPreset.NFMW, CameraPreset.Classic, .. _cameraPresets];
        var preset = presets.Single(p => p.Name == name);
        SetCamera(preset);
        _cameraPresetName = preset.Name;
        ApplySettings(out _);
    }

    public static void SaveCameraPreset(string name, string? replaceName = null)
    {
        name = CameraPreset.ValidateCustomName(name);

        if (_cameraPresets.Any(p => p.Name != replaceName && p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException("A camera preset with this name already exists.");
        var preset = CurrentCamera(name);

        if (replaceName is null)
            _cameraPresets.Add(preset);
        else
        {
            var index = _cameraPresets.FindIndex(p => p.Name == replaceName);

            if (index < 0)
                throw new ArgumentException("Choose a custom preset to update.");
            _cameraPresets[index] = preset;
        }

        _cameraPresetName = name;
        if (_modifiedCameraPreset?.Matches(preset) == true)
            _modifiedCameraPreset = null;
    }

    public static void RemoveCameraPreset(string name)
    {
        if (_cameraPresets.RemoveAll(p => p.Name == name) == 0)
            throw new ArgumentException("Only custom presets can be removed.");
        if (_cameraPresetName == name)
            _cameraPresetName = "";
    }
}
