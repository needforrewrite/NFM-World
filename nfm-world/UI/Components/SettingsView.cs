using NFMWorld.DriverInterface;
using NFMWorld.DriverInterface.DriverInterface;
using NFMWorld.UI;
using NFMWorld.Reactor;
using NFMWorld.Reactor.Sx;
using NFMWorld.UI.Settings;
using NFMWorld.UI.Hud;
using NFMWorld.Audio.Voice;
using System.Numerics;
using NFMWorld.UI.ViewModels;
using NFMWorldLibrary.Hud;
using SignalsDotnet;
using NFMWorldLibrary.Util;

namespace NFMWorld.UI.Components;

/// <summary>
/// The settings screen, shown by the main menu and the pause menu.
/// Port of <c>data/uis/components/settings.luau</c>.
/// </summary>
/// <remarks>
/// The live config lives here rather than in <c>UiState</c>: the screen is either open
/// or not, and it reloads from <see cref="SettingsMenu"/> each time it mounts.
/// </remarks>
public static class SettingsView
{
    private sealed class FeedbackView : View
    {
        public Signal<bool> Pressed { get; } = new(false);
        private long _releasedAt;
        private bool _held;

        public void Press()
        {
            _held = true;
            Pressed.Value = true;
        }

        public void Release()
        {
            if (!_held)
                return;
            _held = false;
            _releasedAt = System.Diagnostics.Stopwatch.GetTimestamp();
        }

        protected override void OnMouseReleased(ClayDom.Events.MouseEvent @event)
        {
            base.OnMouseReleased(@event);
            Release();
        }

        protected override bool OnPostLayout()
        {
            if (Pressed.Value
                && !_held
                && System.Diagnostics.Stopwatch.GetElapsedTime(_releasedAt).TotalSeconds >= 0.14)
                Pressed.Value = false;

            return base.OnPostLayout();
        }
    }

    private sealed class InputView(
        KeyboardNavigation navigation,
        Func<Key, bool> handleKey,
        Func<bool> capturing,
        Func<bool> previewActive,
        Func<bool> menuPreviewActive,
        Func<bool> stagePickerActive,
        Action tickPadCapture,
        Action tickStagePicker,
        Func<UiState.RaceState?> menuHudPreview,
        Func<bool> hudPreviewActive
    ) : View
    {
        public bool HandleKey(Key key) => handleKey(key);

        public void HandleRepeatedKey(Key key, in Keys keys)
        {
            if (capturing())
                return;
            if (!handleKey(key))
                GameSparker.UiRenderer?.HandleKeyPressed(key, keys);
        }

        public bool PreviewActive => previewActive();
        public bool ScenePreviewActive => previewActive() || menuPreviewActive();
        public UiState.RaceState? MenuHudPreview => menuHudPreview();
        public bool HudPreviewActive => hudPreviewActive();

        protected override void GameTick()
        {
            base.GameTick();
            tickPadCapture();
            tickStagePicker();
        }

        protected override bool OnPostLayout()
        {
            var changed = base.OnPostLayout();
            if (!stagePickerActive() && !GameSparker.devConsole.IsOpen())
                navigation.UpdateFocus(this, scrollIntoView: false);

            return changed;
        }
    }

    public static bool CameraPreviewActive => FindPreview(GameSparker.UiRenderer?.ActiveRoot);
    public static bool ScenePreviewActive => FindPreview(GameSparker.UiRenderer?.ActiveRoot, scene: true);
    public static bool HudPreviewActive => FindPreview(GameSparker.UiRenderer?.ActiveRoot, hud: true);
    public static UiState.RaceState? MenuHudPreviewData => FindMenuHudPreview(GameSparker.UiRenderer?.ActiveRoot);

    private static UiState.RaceState? FindMenuHudPreview(Node? node)
    {
        if (node is null || node is Component { IsDisplayed: false })
            return null;
        if (node is InputView settings)
            return settings.MenuHudPreview;

        foreach (var child in node.VisualChildren)

            if (FindMenuHudPreview(child) is { } preview)
                return preview;

        return null;
    }

    private static bool FindPreview(Node? node, bool scene = false, bool hud = false)
    {
        if (node is null || node is Component { IsDisplayed: false })
            return false;
        if (node is InputView settings)
            return hud ? settings.HudPreviewActive : scene ? settings.ScenePreviewActive : settings.PreviewActive;

        return node.VisualChildren.Any(child => FindPreview(child, scene, hud));
    }

    public static bool HandleKeyPressed(Node? node, Key key)
    {
        if (node is null || node is Component { IsDisplayed: false })
            return false;
        if (node is InputView settings)
            return settings.HandleKey(key);

        foreach (var child in node.VisualChildren)

            if (HandleKeyPressed(child, key))
                return true;

        return false;
    }

    public static bool HandleKeyRepeated(Node? node, Key key, in Keys keys)
    {
        if (node is null || node is Component { IsDisplayed: false })
            return false;

        if (node is InputView settings)
        {
            settings.HandleRepeatedKey(key, keys);

            return true;
        }

        foreach (var child in node.VisualChildren)

            if (HandleKeyRepeated(child, key, keys))
                return true;

        return false;
    }

    private static readonly Color Blue = new(128, 170, 255);
    private static readonly Color TextBlue = new(185, 211, 255);
    private static readonly Color Panel = new(12, 22, 42, 245);
    private static readonly Color Border = new(128, 170, 255, 100);

    private static readonly string[] DistantOutlineBehaviours =
    [
        "Distance Falloff (With Cutoff)",
        "Distance Falloff",
        "Classic Cutoff (NFM)",
        "Always Render",
        "Hide Outlines"
    ];

    private enum Tab
    {
        Keyboard,
        Video,
        Audio,
        Game
    }

    public static Node Build(Action onClose, bool menuPreviewAvailable = false)
    {
        SettingsMenu.RefreshSupportedResolutions();
        var tab = new Signal<Tab>(Tab.Video);
        var config = new Signal<SettingsSnapshot?>(SettingsMenu.GetCurrentSnapshot());
        var options = new Signal<AvailableOptions?>(SettingsMenu.GetAvailableOptions());
        var capturing = new Signal<string?>(null);
        var padCaptureBaseline = new HashSet<GamepadInput>();

        void TickPadCapture()
        {
            if (capturing.Value is not { } cap || !cap.StartsWith("pad:", StringComparison.Ordinal))
                return;
            var state = Platform.SDL3.SdlWindow.GetGamepadState();

            if (!state.IsConnected)
                return;

            foreach (var input in GamepadInputExtensions.All)
            {
                if (state.IsPressed(input) && !padCaptureBaseline.Contains(input))
                {
                    capturing.Value = null;
                    Set("gamepadBinding", (int)input, cap["pad:".Length..]);

                    return;
                }
            }
        }

        void StartPadCapture(string action)
        {
            padCaptureBaseline.Clear();
            var state = Platform.SDL3.SdlWindow.GetGamepadState();

            foreach (var input in GamepadInputExtensions.All)
            {
                if (state.IsPressed(input))
                    padCaptureBaseline.Add(input);
            }

            capturing.Value = "pad:" + action;
        }

        var confirm = new Signal<(string Title, string Message, Action OnConfirm)?>(null);
        var restartRequired = new Signal<bool>(false);
        var cameraPreview = new Signal<bool>(false);
        var menuPreview = new Signal<bool>(false);
        var stagePicker = new Signal<MenuStagePicker?>(null);
        var hudPreview = new Signal<bool>(false);
        var previewData = new UiState.RaceState();
        previewData.IsPreview = true;
        previewData.ArrowAngle = 0;
        previewData.Paused.Value = true;
        previewData.TotalLaps.Value = 1;
        previewData.Racers.Add(new HudRacer(1, "Opponent", 0.2f, false, false, 1));
        previewData.Racers.Add(new HudRacer(2, "You", 0.1f, true, false));
        previewData.ClientPosition = (0, 0, 0);
        previewData.Markers.Add(new HudRacerMarker("Opponent", 1200, 0, 1800, 1, false, false));
        var cameraPresetEditor = new Signal<bool>(false);
        var applied = new Signal<bool>(false);
        var closeAfterRestartPrompt = false;
        var navigation = new KeyboardNavigation();
        InputView? root = null;

        // Cancel restores the last applied settings.
        var original = SettingsMenu.SaveConfigToString();

        void Set(string key, object? value, string? action = null)
        {
            SettingsMenu.ApplySetting(key, value, action);
            Refresh();
        }

        void ChooseMenuStage()
        {
            FocusManager.ClearFocus();
            stagePicker.Value?.Dispose();
            stagePicker.Value = new MenuStagePicker(
                config.Value?.MenuStage ?? MenuPreferences.LastPlayedStage,
                stage => Set("menuStage", stage),
                () => stagePicker.Value = null
            );
        }

        var closeSettings = onClose;
        onClose = () => { stagePicker.Value?.Dispose(); closeSettings(); };

        void Refresh()
        {
            config.Value = SettingsMenu.GetCurrentSnapshot();
            applied.Value = false;
        }

        void ConfirmReset(string title, string message, Action reset)
        {
            capturing.Value = null;
            confirm.Value = (title, message, () =>
            {
                reset();
                confirm.Value = null;
                Refresh();
            });
        }

        bool HandleKey(Key key)
        {
            if (stagePicker.Value is { } picker)
                return picker.HandleKey(key);


            if (capturing.Value is { } padCapture && padCapture.StartsWith("pad:", StringComparison.Ordinal))
            {
                if (key == Key.Escape)
                    capturing.Value = null;

                return true;
            }

            if (capturing.Value is { } action)
            {
                capturing.Value = null;
                if (key != Key.Escape && key != Key.None)
                    Set("keyBinding", (int)key, action);

                return true;
            }

            if (root is not null && navigation.HandleKey(root, key))
                return true;

            if (confirm.Value is not null || restartRequired.Value)
            {
                if (key == Key.Escape)
                {
                    if (restartRequired.Value)
                        DismissRestart();
                    else
                        confirm.Value = null;
                }

                return true;
            }

            if (cameraPresetEditor.Value)
            {
                if (key == Key.Escape)
                    cameraPresetEditor.Value = false;

                return key == Key.Escape;
            }

            if (key != Key.Escape)
                return false;

            if (hudPreview.Value)
            {
                hudPreview.Value = false;

                return true;
            }

            if (menuPreview.Value)
            {
                menuPreview.Value = false;

                return true;
            }

            if (cameraPreview.Value)
            {
                cameraPreview.Value = false;

                return true;
            }

            Cancel();

            return true;
        }

        void Cancel()
        {
            SettingsMenu.LoadConfigFromSnapshot(original);
            SettingsMenu.ApplySettings(out _);
            onClose();
        }

        void DismissRestart()
        {
            restartRequired.Value = false;
            if (closeAfterRestartPrompt)
                onClose();
        }

        void Save(bool close)
        {
            if (!SettingsMenu.SaveConfigAndCheckRestart(out var needsRestart))
            {
                GameSparker.MessageWindow.ShowMessage(
                    "Could not save settings",
                    "The configuration file could not be saved. Check the console for the error and try again."
                );

                return;
            }

            original = SettingsMenu.SaveConfigToString();
            applied.Value = true;

            if (needsRestart)
            {
                closeAfterRestartPrompt = close;
                restartRequired.Value = true;
            }
            else if (close)
                onClose();
        }

        Node Body() => Sx.View(
            style: () => Sx.Styles(
                position: Position.Relative,
                visibility: cameraPreview.Value || menuPreview.Value || hudPreview.Value ? Visibility.Hidden : Visibility.Visible,
                pointerEvents: !cameraPreview.Value && !menuPreview.Value && !hudPreview.Value && stagePicker.Value is null,
                width: 90.Percent(),
                maxWidth: 1000,
                height: 90.Percent(),
                minHeight: 0,
                flexDirection: FlexDirection.Column,
                backgroundColor: Theme.MenuPanel,
                borderTop: 1,
                borderBottom: 1,
                borderLeft: 1,
                borderRight: 1,
                borderColor: Theme.MenuBorder,
                borderRadius: 10
            ),
            children:
            [
                Sx.Text(
                    style: () => Sx.TextStyles(
                        fontSize: 32,
                        fontFamily: FontFamily.Adventure,
                        fontStyle: FontStyle.Bold,
                        foregroundColor: Blue
                    ),
                    layout: () => Sx.Styles(marginTop: 16, marginLeft: 20, marginBottom: 2, flexShrink: 0),
                    text: () => "SETTINGS"
                ),
                Sx.Text(
                    style: () => Sx.TextStyles(fontSize: 11, foregroundColor: TextBlue),
                    layout: () => Sx.Styles(marginLeft: 20, marginBottom: 10, flexShrink: 0),
                    text: () => "Controls, display, audio and gameplay."
                ),
                TabBar(
                    tab,
                    next =>
                    {
                        capturing.Value = null;
                        tab.Value = next;
                    }
                ),
                Sx.Switch(
                    tab,
                    new Dictionary<Tab, Func<Node>>
                    {
                        [Tab.Keyboard] = () => KeyboardTab(
                            config,
                            capturing,
                            Set,
                            StartPadCapture,
                            () => ConfirmReset(
                                "Reset Key Bindings",
                                "Are you sure you want to reset all keyboard and gamepad bindings to their defaults?",
                                SettingsMenu.ResetKeyBindingDefaults
                            )
                        ),
                        [Tab.Video] = () => VideoTab(config, options, Set),
                        [Tab.Audio] = () => AudioTab(config, options, Set),
                        [Tab.Game] = () => GameTab(
                            config,
                            options,
                            Set,
                            () => hudPreview.Value = true,
                            Refresh,
                            () => cameraPresetEditor.Value = true,
                            () => cameraPreview.Value = true,
                            () => ConfirmReset(
                                "Reset Camera",
                                "Are you sure you want to reset all camera settings to their defaults?",
                                SettingsMenu.ResetCameraDefaults
                            ),
                            () => MainMenuSettings(
                                config,
                                options,
                                Set,
                                menuPreviewAvailable,
                                () => menuPreview.Value = true,
                                ChooseMenuStage
                            )
                        )
                    }
                ),
                BottomBar(() => Save(true), () => Save(false), Cancel, () => applied.Value),
                Sx.Show(
                    when: () => confirm.Value is not null,
                    then: () => ConfirmDialog(
                        () => confirm.Value!.Value.Title,
                        () => confirm.Value!.Value.Message,
                        () => confirm.Value!.Value.OnConfirm(),
                        () => confirm.Value = null
                    )
                ),
                Sx.Show(
                    when: () => restartRequired.Value,
                    then: () => ConfirmDialog(
                        () => "Restart Required",
                        () => "Some graphics changes require a restart. Restart now to apply them?",
                        () => GameSparker.Game.Restart(),
                        DismissRestart
                    )
                )
            ]
        );

        root = new InputView(
            navigation,
            HandleKey,
            () => capturing.Value is not null,
            () => cameraPreview.Value || hudPreview.Value,
            () => menuPreview.Value,
            () => stagePicker.Value is not null,
            TickPadCapture,
            () => stagePicker.Value?.Tick(),
            () => menuPreviewAvailable && hudPreview.Value ? previewData : null,
            () => hudPreview.Value
        )
        {
            Styles = Sx.Styles(
                position: Position.Absolute,
                top: 0,
                left: 0,
                right: 0,
                bottom: 0,
                alignItems: Align.Center,
                justifyContent: Justify.Center,
                zIndex: 20
            )
        };
        root.AddChild(Body());
        root.AddChild(
            Sx.Show(
                () => cameraPreview.Value,
                () => KeyboardNavigation.Scope(
                    CameraPreviewPanel(
                        config,
                        Set,
                        Refresh,
                        () => cameraPresetEditor.Value = true,
                        () => cameraPreview.Value = false
                    )
                )
            )
        );
        root.AddChild(
            Sx.Show(
                () => cameraPresetEditor.Value,
                () => KeyboardNavigation.Scope(CameraPresetEditor(config, Refresh, () => cameraPresetEditor.Value = false))
            )
        );
        root.AddChild(
            Sx.Show(
                () => menuPreview.Value,
                () => Sx.View(
                    style: () => Sx.Styles(
                        position: Position.Absolute,
                        top: 0,
                        bottom: 0,
                        left: 0,
                        right: 0,
                        pointerEvents: stagePicker.Value is null
                    ),
                    children: KeyboardNavigation.Scope(
                        MenuPreviewPanel(
                            config,
                            options,
                            Set,
                            ChooseMenuStage,
                            () => menuPreview.Value = false
                        )
                    )
                )
            )
        );
        root.AddChild(Sx.Show(() => stagePicker.Value is not null, () => stagePicker.Value!.Build()));
        root.AddChild(
            Sx.Show(
                () => hudPreview.Value,
                () => Sx.View(
                    style: () => Sx.Styles(position: Position.Absolute, top: 0, left: 0, right: 0, bottom: 0),
                    children:
                    [
                        menuPreviewAvailable
                            ? Sx.Switch(
                                Sx.Computed(() => config.Value?.HudSkin ?? HudSkinId.Default),
                                HudSkinRegistry.Branches(previewData),
                                () => HudSkinRegistry.BuildDefault(previewData)
                            )
                        : null,
                        new HudSafeZoneGuide
                        {
                            Styles = Sx.Styles(
                                width: 100.Percent(),
                                height: 100.Percent(),
                                position: Position.Absolute,
                                left: 0,
                                top: 0,
                                pointerEvents: false
                            )
                        },
                        KeyboardNavigation.Scope(HudPreviewPanel(config, options, Set, () => hudPreview.Value = false))
                    ]
                )
            )
        );

        return root;
    }

    // ── Shell ─────────────────────────────────────────────────────────

    private static Node TabBar(Signal<Tab> tab, Action<Tab> selectTab)
    {
        var tabs = Enum.GetValues<Tab>();
        var nodes = new Dictionary<Tab, View>();

        View CreateTab(Tab value, string label)
        {
            var node = MenuTab.Create(
                () => label,
                () => tab.Value == value,
                () => selectTab(value),
                name: () => $"Settings tab {label}",
                handleKey: key =>
                {
                    if (key is not (Key.Left or Key.Right))
                        return false;

                    var index = Array.IndexOf(tabs, value);
                    var direction = key == Key.Left ? -1 : 1;
                    var next = tabs[(index + direction + tabs.Length) % tabs.Length];
                    selectTab(next);
                    nodes[next].Focus();

                    return true;
                }
            );
            nodes[value] = node;

            return node;
        }

        return KeyboardNavigation.Row(
            Sx.View(
                style: () => Sx.Styles(
                    flexDirection: FlexDirection.Row,
                    justifyContent: Justify.FlexStart,
                    gapColumn: 0,
                    gapRow: 0,
                    paddingLeft: 24,
                    paddingRight: 24,
                    backgroundColor: new Color(7, 14, 28, 180),
                    borderBottom: 1,
                    borderColor: Border,
                    flexShrink: 0
                ),
                children:
                [
                    CreateTab(Tab.Keyboard, "Keyboard"),
                    CreateTab(Tab.Video, "Video"),
                    CreateTab(Tab.Audio, "Audio"),
                    CreateTab(Tab.Game, "Game")
                ]
            )
        );
    }

    /// <summary>Zero-size component whose render heartbeat keeps the mic-test loopback alive only while this tab is mounted.</summary>
    private sealed class MicTestPump : Component
    {
        private readonly Signal<bool> _running;

        public MicTestPump(Signal<bool> running)
        {
            _running = running;
            Styles = Sx.Styles(width: 0, height: 0, flexShrink: 0, pointerEvents: false);
        }

        protected override void RenderContent(Vector2 position, Vector2 size)
        {
            if (!MicLoopback.IsRunning)
            {
                if (_running.Value)
                    _running.Value = false;

                return;
            }

            MicLoopback.Heartbeat();
            if (!_running.Value)
                _running.Value = true;
        }
    }

    private static Node SettingsButton(
        string label,
        Action onPress,
        Func<bool>? isActive = null,
        Func<string>? feedbackLabel = null
    )
    {
        var hovered = new Signal<bool>(false);
        var focused = new Signal<bool>(false);
        var feedback = new FeedbackView { Styles = Sx.Styles(flexDirection: FlexDirection.Column, flexShrink: 0) };
        feedback.AddChild(
            Sx.View(
                style: () => Sx.Styles(
                    paddingTop: feedback.Pressed.Value ? 5 : 4,
                    paddingBottom: feedback.Pressed.Value ? 3 : 4,
                    paddingLeft: 12,
                    paddingRight: 12,
                    minWidth: 80,
                    minHeight: 28,
                    flexShrink: 0,
                    alignItems: Align.Center,
                    justifyContent: Justify.Center,
                    borderTop: 1,
                    borderBottom: 1,
                    borderLeft: 1,
                    borderRight: 1,
                    borderRadius: 6,
                    borderColor: feedback.Pressed.Value ? new Color(230, 240, 255)
                    : hovered.Value || focused.Value ? new Color(205, 227, 255)
                    : isActive?.Invoke() == true ? Blue : Border,
                    backgroundColor: feedback.Pressed.Value ? new Color(80, 125, 205)
                    : hovered.Value || focused.Value ? new Color(55, 90, 150, 190)
                    : isActive?.Invoke() == true ? new Color(42, 68, 115) : new Color(22, 42, 80, 145)
                ),
                onmouseenter: _ => hovered.Value = true,
                onmouseleave: _ =>
                {
                    hovered.Value = false;
                    feedback.Release();
                },
                onmousedown: _ =>
                {
                    feedback.Press();
                    onPress();
                    feedback.Release();
                },
                children: Sx.Text(
                    style: () => Sx.TextStyles(
                        fontSize: 13,
                        fontFamily: FontFamily.NotoSans,
                        fontStyle: FontStyle.Plain,
                        foregroundColor: hovered.Value ? new Color(205, 227, 255) : TextBlue
                    ),
                    text: () => feedbackLabel?.Invoke() ?? label
                )
            )
        );

        return KeyboardNavigation.Bind(
            feedback,
            key =>
            {
                if (key is not (Key.Enter or Key.Space))
                    return false;
                feedback.Press();
                onPress();
                feedback.Release();

                return true;
            },
            value => focused.Value = value
        );
    }

    private static Node BottomBar(Action onSave, Action onApply, Action onClose, Func<bool> applied) => KeyboardNavigation.Row(
        Sx.View(
            style: () => Sx.Styles(
                flexDirection: FlexDirection.Row,
                alignItems: Align.Center,
                justifyContent: Justify.FlexEnd,
                gapColumn: 12,
                gapRow: 12,
                paddingTop: 10,
                paddingBottom: 12,
                paddingLeft: 20,
                paddingRight: 20,
                borderTop: 1,
                borderColor: Border,
                backgroundColor: Theme.Transparent,
                flexShrink: 0
            ),
            children:
            [
                Sx.Text(
                    style: () => Sx.TextStyles(fontSize: 12, foregroundColor: TextBlue),
                    layout: () => Sx.Styles(flexGrow: 1),
                    text: () => applied() ? "✓ Settings applied" : ""
                ),
                SettingsButton("OK", onSave, () => true),
                SettingsButton("Cancel", onClose),
                SettingsButton("Apply", onApply, feedbackLabel: () => applied() ? "Applied" : "Apply")
            ]
        )
    );

    private static Node Content(params object?[] children)
    {
        var scroll = new ScrollView
        {
            Styles = Sx.Styles(
                flexDirection: FlexDirection.Column,
                flexGrow: 1,
                flexShrink: 1,
                minHeight: 0,
                overflow: Overflow.Scroll,
                paddingTop: 12,
                paddingLeft: 20,
                paddingRight: 20,
                paddingBottom: 12
            )
        };
        scroll.AddChild(
            Sx.View(
                style: () => Sx.Styles(flexDirection: FlexDirection.Column, flexShrink: 0, width: 100.Percent()),
                children: children
            )
        );

        return scroll;
    }

    // ── Tabs ──────────────────────────────────────────────────────────

    private static Node VideoTab(
        Signal<SettingsSnapshot?> config,
        Signal<AvailableOptions?> options,
        Action<string, object?, string?> set
    )
    {
        Func<int> value = () => config.Value?.SelectedRenderer ?? 0;

        Action<int> onSelect = v => set("selectedRenderer", v, null);

        Func<int> value2 = () => config.Value?.SelectedDisplayMode ?? 0;

        Action<int> onSelect2 = v => set("selectedDisplayMode", v, null);

        Func<int> value3 = () => config.Value?.Antialias ?? 0;

        Action<int> onSelect3 = v => set("antialias", v, null);

        Func<int> value4 = () => config.Value?.ShadowCascadeLevel ?? 0;

        Action<int> onSelect4 = v => set("shadowCascadeLevel", v, null);

        Func<int> value5 = () => config.Value?.ShadowResolution ?? 0;

        Action<int> onSelect5 = v => set("shadowResolution", v, null);

        Func<int> value6 = () => config.Value?.RenderDistance ?? 0;

        Action<int> onSelect6 = v => set("renderDistance", v, null);

        Func<int> value7 = () => config.Value?.DistantOutlineBehavior ?? 0;

        Action<int> onSelect7 = v => set("distantOutlineBehavior", v, null);

        Action<double> onValue = v => set("fpsLimit", (int)v == 62 ? 0 : (int)v, null);

        Action<double> onValue1 = v => set("lineWidth", (float)v, null);

        Action onToggle = () => set("vsync", !(config.Value?.Vsync ?? false), null);

        Action onToggle1 = () => set("weatherEffects", !(config.Value?.WeatherEffects ?? true), null);

        Action onToggle2 = () => set("lowLatency", !(config.Value?.LowLatency ?? false), null);

        Action onToggle3 = () => set("transparentGlass", !(config.Value?.TransparentGlass ?? true), null);

        Action onToggle4 = () => set("pixelOutlines", !(config.Value?.PixelOutlines ?? false), null);

        return Content(
            Section("Display"),
            Row(
                "Renderer",
                Controls.Dropdown(
                    () => options.Value?.Renderers ?? [],
                    value,
                    onSelect,
                    "",
                    220,
                    compact: true,
                    null
                )
            ),
            Row(
                "Resolution",
                Sx.Show(
                    () => !string.IsNullOrEmpty(config.Value?.BorderlessResolution),
                    () => Sx.View(
                        style: () => Sx.Styles(
                            width: 220,
                            paddingTop: 2,
                            paddingBottom: 2,
                            paddingLeft: 12,
                            paddingRight: 12,
                            borderTop: 1,
                            borderBottom: 1,
                            borderLeft: 1,
                            borderRight: 1,
                            borderColor: new Color(128, 170, 255, 45),
                            borderRadius: 6,
                            backgroundColor: new Color(22, 42, 80, 80),
                            pointerEvents: false
                        ),
                        children: Sx.Text(
                            style: () => Sx.TextStyles(
                                fontSize: 13,
                                foregroundColor: new Color(130, 155, 195)
                            ),
                            text: () => $"{config.Value!.BorderlessResolution} (Native)"
                        )
                    ),
                    () =>
                    {
                        Func<int> value1 = () => config.Value?.SelectedResolution ?? 0;

                        Action<int> onSelect1 = v => set("selectedResolution", v, null);

                        return Controls.Dropdown(
                            () => SettingsMenu.Resolutions,
                            value1,
                            onSelect1,
                            "",
                            220,
                            compact: true,
                            null
                        );
                    }
                )
            ),
            Row(
                "Display Mode",
                Controls.Dropdown(
                    () => options.Value?.DisplayModes ?? [],
                    value2,
                    onSelect2,
                    "",
                    220,
                    compact: true,
                    null
                )
            ),
            Row(
                "VSync",
                Controls.Checkbox(() => config.Value?.Vsync ?? false, onToggle, null)
            ),
            Row(
                "FPS Limit",
                Controls.Slider(() => config.Value?.FpsLimit ?? 0, onValue, 62, 240, 1, compact: true),
                Value(() => (config.Value?.FpsLimit ?? 0) == 0 ? "Unlimited" : $"{config.Value!.FpsLimit} FPS")
            ),
            Divider(),
            Section("Quality"),
            Row(
                "Antialiasing",
                Controls.Dropdown(
                    () => options.Value?.AntialiasModes ?? [],
                    value3,
                    onSelect3,
                    "",
                    220,
                    compact: true,
                    null
                )
            ),
            Sx.Show(
                () => config.Value?.AntialiasRequiresRestart == true,
                () => Sx.Text(
                    style: () => Sx.TextStyles(fontSize: 12, foregroundColor: TextBlue),
                    layout: () => Sx.Styles(marginTop: 4, marginBottom: 12, marginLeft: 12),
                    text: ()
                        => $"Active: {SettingsMenu.AntialiasModes[config.Value!.AppliedAntialias]}. Restart to apply your selection."
                )
            ),
            Row(
                "Shadow Distance",
                Controls.Dropdown(
                    () => options.Value?.ShadowCascadeLevels ?? [],
                    value4,
                    onSelect4,
                    "",
                    220,
                    compact: true,
                    null
                )
            ),
            Row(
                "Shadow Resolution",
                Controls.Dropdown(
                    () => options.Value?.ShadowResolutions ?? [],
                    value5,
                    onSelect5,
                    "",
                    220,
                    compact: true,
                    null
                )
            ),
            Row(
                "Render Distance",
                Controls.Dropdown(
                    () => options.Value?.RenderDistanceNames ?? [],
                    value6,
                    onSelect6,
                    "",
                    220,
                    compact: true,
                    null
                )
            ),
            Row(
                "Weather Effects",
                Controls.Checkbox(() => config.Value?.WeatherEffects ?? true, onToggle1, null)
            ),
            Divider(),
            Section("Advanced"),
            Row(
                "Low Latency",
                Controls.Checkbox(() => config.Value?.LowLatency ?? false, onToggle2, null)
            ),
            Row(
                "Outline Width",
                Controls.Slider(() => config.Value?.LineWidth ?? 1, onValue1, 0.5, 4, 0.1, compact: true),
                Value(() => $"{config.Value?.LineWidth ?? 0:F1}")
            ),
            Row(
                "Transparent Glass",
                Controls.Checkbox(() => config.Value?.TransparentGlass ?? true, onToggle3, null)
            ),
            Row(
                "Pixel Outlines",
                Controls.Checkbox(() => config.Value?.PixelOutlines ?? false, onToggle4, null)
            ),
            Row(
                "Distant Outlines",
                Controls.Dropdown(
                    (Func<IReadOnlyList<string>>)(() => DistantOutlineBehaviours),
                    value7,
                    onSelect7,
                    "",
                    220,
                    compact: true,
                    null
                )
            )
        );
    }

    private static Node AudioTab(
        Signal<SettingsSnapshot?> config,
        Signal<AvailableOptions?> options,
        Action<string, object?, string?> set
    )
    {
        var micTest = new Signal<bool>(false);

        Func<int> value = () => config.Value?.VoiceMode ?? 0;

        Action<int> onSelect = v => set("voiceMode", v, null);

        Func<int> value1 = () =>
        {
            var devices = SettingsMenu.GetVoiceDevices();
            var index = devices.ToList().IndexOf(config.Value?.VoiceDevice ?? "Default microphone");

            return index >= 0 ? index : 0;
        };

        Action<int> onSelect1 = v =>
        {
            var devices = SettingsMenu.GetVoiceDevices();
            if (v >= 0 && v < devices.Length)
                set("voiceDevice", devices[v], null);
        };

        Action<double> onValue = v => set("masterVolume", (float)v, null);

        Action<double> onValue1 = v => set("musicVolume", (float)v, null);

        Action<double> onValue2 = v => set("effectsVolume", (float)v, null);

        Action<double> onValue3 = v => set("voiceGain", (float)v, null);

        Action<double> onValue4 = v => set("voiceVolume", (float)v, null);

        Action<double> onValue5 = v => set("voiceVadThreshold", (float)v, null);

        Action onToggle = () => set("muteAll", !(config.Value?.MuteAll ?? false), null);

        Action onToggle1 = () => set("remasteredMusic", !(config.Value?.RemasteredMusic ?? false), null);

        Action onToggle2 = () => set("voiceEnabled", !(config.Value?.VoiceEnabled ?? true), null);

        Action onToggle3 = () => set("voiceDenoise", !(config.Value?.VoiceDenoise ?? true), null);

        return Content(
            Section("Volume"),
            Row(
                "Mute All",
                Controls.Checkbox(() => config.Value?.MuteAll ?? false, onToggle, null)
            ),
            Row(
                "Master Volume",
                Controls.Slider(() => config.Value?.MasterVolume ?? 0, onValue, 0, 1, 0.01, compact: true),
                Value(() => $"{Math.Floor((config.Value?.MasterVolume ?? 0) * 100 + 0.5)}%")
            ),
            Row(
                "Music Volume",
                Controls.Slider(() => config.Value?.MusicVolume ?? 0, onValue1, 0, 1, 0.01, compact: true),
                Value(() => $"{Math.Floor((config.Value?.MusicVolume ?? 0) * 100 + 0.5)}%")
            ),
            Row(
                "Effects Volume",
                Controls.Slider((Func<double>)(() => config.Value?.EffectsVolume ?? 0), onValue2, 0, 1, 0.01, compact: true),
                Value(() => $"{Math.Floor((config.Value?.EffectsVolume ?? 0) * 100 + 0.5)}%")
            ),
            Divider(),
            Row(
                "Remastered Music",
                Controls.Checkbox(() => config.Value?.RemasteredMusic ?? false, onToggle1, null)
            )
,
            Divider(),
            Section("Voice"),
            Row(
                "Enable Voice",
                Controls.Checkbox(() => config.Value?.VoiceEnabled ?? true, onToggle2, null)
            ),
            Row(
                "Activation Mode",
                Controls.Dropdown(
                    (Func<IReadOnlyList<string>>)(() => new[] { "Push to Talk", "Voice Activity", "Open Mic" }),
                    value,
                    onSelect,
                    "",
                    220,
                    compact: true,
                    null
                )
            ),
            Row(
                "Input Device",
                Controls.Dropdown(
                    (Func<IReadOnlyList<string>>)(() => SettingsMenu.GetVoiceDevices()),
                    value1,
                    onSelect1,
                    "",
                    220,
                    compact: true,
                    null
                )
            ),
            Row(
                "Microphone Gain",
                Controls.Slider((Func<double>)(() => config.Value?.VoiceGain ?? 1), onValue3, 0.25, 4, 0.01, compact: true),
                Value(() => string.Format("{0:0}%", (config.Value?.VoiceGain ?? 1) * 100))
            ),
            Row(
                "Voice Volume",
                Controls.Slider((Func<double>)(() => config.Value?.VoiceVolume ?? 1), onValue4, 0, 1, 0.01, compact: true),
                Value(() => string.Format("{0:0}%", (config.Value?.VoiceVolume ?? 1) * 100))
            ),
            Row(
                "Noise Suppression",
                Controls.Checkbox(() => config.Value?.VoiceDenoise ?? true, onToggle3, null)
            ),
            Row(
                "Voice Activity Threshold",
                Controls.Slider(
                    (Func<double>)(() => config.Value?.VoiceVadThreshold ?? 0.03f),
                    onValue5,
                    0.005,
                    0.3,
                    0.005,
                    compact: true
                ),
                Value(() => string.Format("{0:0.000}", config.Value?.VoiceVadThreshold ?? 0.03f))
            ),
            Row(
                "Microphone Test",
                SettingsButton(
                    "Start Microphone Test",
                    () =>
                    {
                        if (MicLoopback.IsRunning)
                            MicLoopback.Stop();
                        else
                            MicLoopback.Start();
                        micTest.Value = MicLoopback.IsRunning;
                    },
                    isActive: () => micTest.Value,
                    feedbackLabel: () => micTest.Value ? "Stop Microphone Test" : "Start Microphone Test"
                )
            ),
            Description(() => micTest.Value
                ? "Listening... speak into your microphone — you will hear yourself through the selected output, noise suppression included. Use headphones to avoid feedback."
                : "Hear your own microphone processed the way other players hear it (gain and noise suppression included)."),
            new MicTestPump(micTest)
        );
    }

    private static Node GameTab(
        Signal<SettingsSnapshot?> config,
        Signal<AvailableOptions?> options,
        Action<string, object?, string?> set,
        Action previewHud,
        Action refresh,
        Action manage,
        Action preview,
        Action onResetCamera,
        Func<Node> menuSettings
    )
    {
        Action onToggle = () => set("lockMouseInGame", !(config.Value?.LockMouseInGame ?? true), null);

        Action onToggle1 = () => set("hudClassicMeters", !(config.Value?.HudClassicMeters ?? true), null);

        Action onToggle2 = () => set("hudOpponents", !(config.Value?.HudOpponents ?? true), null);

        Action onToggle3 = () => set("hudRadar", !(config.Value?.HudRadar ?? true), null);

        Action onToggle4 = () => set("hudNameTags", !(config.Value?.HudNameTags ?? true), null);

        Action onToggle5 = () => set("hudFlash", !(config.Value?.HudFlash ?? true), null);

        Action onToggle6 = () => set("showOtherCosmetics", !(config.Value?.ShowOtherCosmetics ?? true), null);

        return Content(
            Section("Mouse"),
            Row(
                "Lock mouse during games",
                Controls.Checkbox(() => config.Value?.LockMouseInGame ?? true, onToggle, null)
            ),
            Description(() => "Turn off to keep the pointer visible and unlocked."),
            Divider(),
            Section("HUD"),
            Row("Skin", HudSkinDropdown(config, options, set)),
            Description(() => options.Value?.HudSkins.FirstOrDefault(candidate => candidate.Id == config.Value?.HudSkin) is
                    { } skin
                        ? $"{skin.Description}{(skin.Author.Length > 0 ? $" — {skin.Author}" : "")}"
                    : ""
            ),
            Sx.View(
                style: () => Sx.Styles(alignSelf: Align.FlexStart, flexShrink: 0, marginBottom: 8),
                children: SettingsButton("Preview HUD", previewHud)
            ),
            Row(
                "Speedometer/Chronometer",
                Controls.Checkbox(() => config.Value?.HudClassicMeters ?? true, onToggle1, null)
            ),
            Row(
                "Opponent Panel",
                Controls.Checkbox(() => config.Value?.HudOpponents ?? true, onToggle2, null)
            ),
            Row(
                "Minimap",
                Controls.Checkbox(() => config.Value?.HudRadar ?? true, onToggle3, null)
            ),
            Row(
                "Player Name Tags",
                Controls.Checkbox(() => config.Value?.HudNameTags ?? true, onToggle4, null)
            ),
            Row(
                "Flashing Effects",
                Controls.Checkbox(() => config.Value?.HudFlash ?? true, onToggle5, null)
            ),
            Description(() => "Turns off blinking race messages and warning flashes."),
            Divider(),
            Section("Multiplayer"),
            Row(
                "Show other players' cosmetics",
                Controls.Checkbox(() => config.Value?.ShowOtherCosmetics ?? true, onToggle6, null)
            ),
            Divider(),
            Section("Camera"),
            Row("Camera Preset", CameraPresetDropdown(config, refresh)),
            Description(() => "Adjust your driving camera with a live view from behind the car."),
            KeyboardNavigation.Row(
                Sx.View(
                    style: () => Sx.Styles(
                        flexDirection: FlexDirection.Row,
                        flexShrink: 0,
                        flexWrap: Wrap.Wrap,
                        gapColumn: 12,
                        gapRow: 12
                    ),
                    children: [SettingsButton("Adjust Camera", preview), SettingsButton("Manage Presets", manage)]
                )
            ),
            Divider(),
            ResetLink("Reset Camera Defaults", onResetCamera),
            Divider(),
            menuSettings()
        );
    }

    private static Node HudSkinDropdown(
        Signal<SettingsSnapshot?> config,
        Signal<AvailableOptions?> options,
        Action<string, object?, string?> set
    )
    {
        Func<int> value = () => options.Value?.HudSkins.ToList().FindIndex(skin => skin.Id == config.Value?.HudSkin) ?? -1;

        Action<int> onSelect = index =>
        {
            if (options.Value?.HudSkins is { } skins && index >= 0 && index < skins.Count)
                set("hudSkin", skins[index].Id, null);
        };

        return Controls.Dropdown(
            () => options.Value?.HudSkins.Select(skin => skin.Name).ToArray() ?? [],
            value,
            onSelect,
            "Saved skin unavailable (using Classic)",
            220,
            compact: true,
            null
        );
    }

    private static Node HudPreviewPanel(
        Signal<SettingsSnapshot?> config,
        Signal<AvailableOptions?> options,
        Action<string, object?, string?> set,
        Action back
    ) => Sx.View(
        style: () => Sx.Styles(
            position: Position.Absolute,
            left: "3%",
            bottom: "3%",
            width: "36%",
            minWidth: 280,
            maxWidth: 420,
            flexDirection: FlexDirection.Column,
            flexShrink: 0,
            gapRow: 10,
            paddingTop: 12,
            paddingBottom: 12,
            paddingLeft: 16,
            paddingRight: 16,
            backgroundColor: new Color(12, 22, 42, 220),
            borderColor: Border,
            borderRadius: 10,
            borderTop: 1,
            borderBottom: 1,
            borderLeft: 1,
            borderRight: 1
        ),
        children:
        [
            Sx.Text(
                style: () => Sx.TextStyles(fontSize: 18, fontFamily: FontFamily.Adventure, foregroundColor: Blue),
                text: () => "HUD PREVIEW"
            ),
            HudSkinDropdown(config, options, set),
            HudPreviewSlider(
                "HUD Scale",
                () => config.Value?.HudScale ?? HudScaleSettings.Default,
                value => set("hudScale", (float)value, null),
                HudScaleSettings.Minimum,
                HudScaleSettings.Maximum,
                0.05
            ),
            HudPreviewSlider(
                "Horizontal Safe Zone",
                () => config.Value?.HudSafeZoneHorizontal ?? HudSafeZoneSettings.Default,
                value => set("hudSafeZoneHorizontal", (float)value, null),
                HudSafeZoneSettings.Minimum,
                HudSafeZoneSettings.Maximum,
                0.01
            ),
            HudPreviewSlider(
                "Vertical Safe Zone",
                () => config.Value?.HudSafeZoneVertical ?? HudSafeZoneSettings.Default,
                value => set("hudSafeZoneVertical", (float)value, null),
                HudSafeZoneSettings.Minimum,
                HudSafeZoneSettings.Maximum,
                0.01
            ),
            SettingsButton("Back to Settings", back)
        ]
    );

    private static Node HudPreviewSlider(
        string label,
        Func<double> value,
        Action<double> set,
        double min,
        double max,
        double step
    ) => Sx.View(
        style: () => Sx.Styles(flexDirection: FlexDirection.Column, flexShrink: 0, gapRow: 6),
        children:
        [
            Sx.View(
                style: () => Sx.Styles(justifyContent: Justify.SpaceBetween),
                children:
                [
                    Sx.Text(style: () => Sx.TextStyles(fontSize: 12, foregroundColor: TextBlue), text: () => label),
                    Value(() => $"{Math.Round(value() * 100)}%")
                ]
            ),
            Controls.Slider(value, set, min, max, step, compact: true)
        ]
    );

    private static Node MainMenuSettings(
        Signal<SettingsSnapshot?> config,
        Signal<AvailableOptions?> options,
        Action<string, object?, string?> set,
        bool previewAvailable,
        Action preview,
        Action chooseStage
    ) => Sx.View(
        style: () => Sx.Styles(flexDirection: FlexDirection.Column, flexShrink: 0),
        children:
        [
            Section("Main Menu"),
            Description(() => previewAvailable
                ? "Choose a background stage and soundtrack with a clear view of the menu."
                : "These choices take effect when you return to the main menu. Preview is available there."
            ),
            previewAvailable
                ? Sx.View(
                    style: () => Sx.Styles(alignSelf: Align.FlexStart),
                    children: SettingsButton("Choose Stage & Music", preview)
                )
            : Sx.View(
                style: () => Sx.Styles(flexDirection: FlexDirection.Column),
                children:
                    [
                        Row(
                            "Background Stage",
                            MenuStageButton(config, chooseStage)
                        ),
                        Row(
                            "Menu Music",
                            MenuChoiceDropdown(
                                () => options.Value?.MenuTracks ?? [],
                                () => config.Value?.MenuMusic ?? MenuPreferences.StageSoundtrack,
                                "Stage soundtrack",
                                MenuPreferences.StageSoundtrack,
                                v => set("menuMusic", v, null)
                            )
                        )
                    ]
            )
        ]
    );

    private static Node MenuPreviewPanel(
        Signal<SettingsSnapshot?> config,
        Signal<AvailableOptions?> options,
        Action<string, object?, string?> set,
        Action chooseStage,
        Action back
    ) => Sx.View(
        style: () => Sx.Styles(
            position: Position.Absolute,
            left: "3%",
            right: "3%",
            bottom: "3%",
            flexDirection: FlexDirection.Row,
            alignItems: Align.Center,
            justifyContent: Justify.SpaceBetween,
            flexWrap: Wrap.Wrap,
            gapColumn: 16,
            gapRow: 12,
            paddingTop: 12,
            paddingBottom: 12,
            paddingLeft: 18,
            paddingRight: 18,
            backgroundColor: new Color(12, 22, 42, 220),
            borderTop: 1,
            borderBottom: 1,
            borderLeft: 1,
            borderRight: 1,
            borderColor: Border,
            borderRadius: 10
        ),
        children:
        [
            Sx.Text(
                style: () => Sx.TextStyles(
                    fontSize: 18,
                    fontFamily: FontFamily.Adventure,
                    foregroundColor: Blue
                ),
                text: () => "MENU PREVIEW"
            ),
            Sx.View(
                style: () => Sx.Styles(
                    flexDirection: FlexDirection.Row,
                    flexWrap: Wrap.Wrap,
                    alignItems: Align.Center,
                    gapColumn: 16,
                    gapRow: 12
                ),
                children:
                [
                    Sx.View(
                        style: () => Sx.Styles(flexDirection: FlexDirection.Column, gapRow: 4),
                        children:
                        [
                            Sx.Text(
                                style: () => Sx.TextStyles(fontSize: 12, foregroundColor: TextBlue),
                                text: () => "Background Stage"
                            ),
                            MenuStageButton(config, chooseStage)
                        ]
                    ),
                    Sx.View(
                        style: () => Sx.Styles(flexDirection: FlexDirection.Column, gapRow: 4),
                        children:
                        [
                            Sx.Text(
                                style: () => Sx.TextStyles(fontSize: 12, foregroundColor: TextBlue),
                                text: () => "Menu Music"
                            ),
                            MenuChoiceDropdown(
                                () => options.Value?.MenuTracks ?? [],
                                () => config.Value?.MenuMusic ?? MenuPreferences.StageSoundtrack,
                                "Stage soundtrack",
                                MenuPreferences.StageSoundtrack,
                                v => set("menuMusic", v, null)
                            )
                        ]
                    )
                ]
            ),
            SettingsButton("Back to Settings", back)
        ]
    );

    private static Node MenuStageButton(Signal<SettingsSnapshot?> config, Action chooseStage)
    {
        var names = MenuPreferences.GetStageNames(VFS);

        return Button.Create(
            label: () =>
            {
                var stage = config.Value?.MenuStage ?? MenuPreferences.LastPlayedStage;

                return stage == MenuPreferences.LastPlayedStage ? "Last played stage"
                    : names.GetValueOrDefault(stage)
                      ?? (NFMWorldLibrary.Radpack.RadpackReader.IsArchiveId(stage)
                          ? "Public stage " + stage[^8..] : stage);
            },
            onPress: chooseStage,
            style: () => Sx.Styles(width: 220, minHeight: 32),
            textStyle: () => Sx.WrappingText(
                fontSize: 12,
                horizontalAlignment: TextHorizontalAlignment.Center,
                foregroundColor: TextBlue
            ),
            name: () => "Choose menu background stage"
        );
    }

    private static Node MenuChoiceDropdown(
        Func<IReadOnlyList<string>> choices,
        Func<string> selected,
        string defaultLabel,
        string defaultValue,
        Action<string> select
    )
    {
        Func<int> value = () => selected() == defaultValue ? 0 : Math.Max(0, Array.IndexOf(choices().ToArray(), selected()) + 1);

        Action<int> onSelect = index =>
        {
            var items = choices();
            if (index == 0)
                select(defaultValue);
            else if (index > 0 && index <= items.Count)
                select(items[index - 1]);
        };

        return Controls.Dropdown(
            () => new[] { defaultLabel }.Concat(choices()).ToArray(),
            value,
            onSelect,
            "",
            220,
            compact: true,
            null
        );
    }

    private static Node CameraPreviewPanel(
        Signal<SettingsSnapshot?> config,
        Action<string, object?, string?> set,
        Action refresh,
        Action manage,
        Action back
    )
    {
        Action onToggle = () => set("smoothFov", !(config.Value?.SmoothFov ?? false), null);

        Func<string?>? label = () => "Smooth FOV";

        return Sx.View(
            style: () => Sx.Styles(
                position: Position.Absolute,
                left: "3%",
                right: "3%",
                bottom: "3%",
                flexDirection: FlexDirection.Column,
                gapRow: 12,
                paddingTop: 12,
                paddingBottom: 16,
                paddingLeft: 18,
                paddingRight: 18,
                backgroundColor: new Color(12, 22, 42, 220),
                borderTop: 1,
                borderBottom: 1,
                borderLeft: 1,
                borderRight: 1,
                borderColor: Border,
                borderRadius: 10
            ),
            children:
            [
                Sx.View(
                    style: () => Sx.Styles(
                        flexDirection: FlexDirection.Row,
                        alignItems: Align.Center,
                        justifyContent: Justify.SpaceBetween,
                        gapColumn: 16,
                        flexWrap: Wrap.Wrap,
                        gapRow: 8
                    ),
                    children:
                    [
                        Sx.Text(
                            style: () => Sx.TextStyles(
                                fontSize: 18,
                                fontFamily: FontFamily.Adventure,
                                foregroundColor: Blue
                            ),
                            text: () => "CAMERA PREVIEW"
                        ),
                        Sx.View(
                            style: () => Sx.Styles(
                                flexDirection: FlexDirection.Row,
                                alignItems: Align.Center,
                                gapColumn: 12,
                                flexWrap: Wrap.Wrap,
                                gapRow: 8
                            ),
                            children:
                            [
                                Sx.View(style: () => Sx.Styles(width: 220), children: CameraPresetDropdown(config, refresh)),
                                SettingsButton("Manage Presets", manage),
                                Controls.Checkbox(() => config.Value?.SmoothFov ?? false, onToggle, label),
                                SettingsButton("Back to Settings", back)
                            ]
                        )
                    ]
                ),
                CameraControls(config, set)
            ]
        );
    }

    private static Node CameraPresetDropdown(Signal<SettingsSnapshot?> config, Action refresh)
    {
        Func<int> value = () => config.Value is { } current
            ? current.ModifiedCameraPreset is not null ? current.SelectedCameraPreset + 1 : current.SelectedCameraPreset
            : -1;

        Action<int> onSelect = index =>
        {
            var presets = config.Value?.CameraPresets;

            if (config.Value?.ModifiedCameraPreset is not null)
            {
                if (index == 0)
                {
                    SettingsMenu.SelectModifiedCameraPreset();
                    refresh();

                    return;
                }

                index--;
            }

            if (presets is null || index < 0 || index >= presets.Count)
                return;
            SettingsMenu.SelectCameraPreset(presets[index].Name);
            refresh();
        };

        return Controls.Dropdown(
            () => (config.Value?.ModifiedCameraPreset is not null ? new[] { "Modified" } : Array.Empty<string>())
                .Concat(config.Value?.CameraPresets.Select(p => p.Name) ?? []).ToArray(),
            value,
            onSelect,
            "Modified",
            220,
            compact: true,
            null
        );
    }

    private static Node CameraPresetEditor(Signal<SettingsSnapshot?> config, Action refresh, Action close)
    {
        var custom = config.Value?.CameraPresets.Skip(2).ToArray() ?? [];
        var initial = custom.FirstOrDefault(p => p.Name == config.Value?.CameraPresetName);
        var target = new Signal<string?>(initial?.Name);
        var name = new Signal<string>(initial?.Name ?? "");
        var message = new Signal<string>("");
        var deleting = new Signal<bool>(false);

        void Save(bool update)
        {
            try
            {
                SettingsMenu.SaveCameraPreset(name.Value, update ? target.Value : null);
                refresh();
                target.Value = config.Value!.CameraPresetName;
                name.Value = target.Value!;
                deleting.Value = false;
                message.Value = "Preset saved. Use Apply or OK to keep your changes.";
            }
            catch (ArgumentException ex)
            {
                message.Value = ex.Message;
            }
        }

        Func<int> value1 = () => Math.Max(
            0,
            Array.FindIndex(config.Value?.CameraPresets.Skip(2).ToArray() ?? [], p => p.Name == target.Value) + 1
        );

        Action<int> onSelect = index =>
        {
            var presets = config.Value?.CameraPresets.Skip(2).ToArray() ?? [];
            target.Value = index > 0 && index <= presets.Length ? presets[index - 1].Name : null;
            name.Value = target.Value ?? "";
            message.Value = "";
            deleting.Value = false;
        };

        Action<string> onChange = value => name.Value = value;

        Func<string?>? placeholder = () => "Preset name";

        return Sx.View(
            style: () => Sx.Styles(
                position: Position.Absolute,
                top: 0,
                bottom: 0,
                left: 0,
                right: 0,
                zIndex: 25,
                alignItems: Align.Center,
                justifyContent: Justify.Center,
                backgroundColor: new Color(3, 8, 20, 150)
            ),
            children: Sx.View(
                style: () => Sx.Styles(
                    width: "90%",
                    maxWidth: 520,
                    paddingTop: 24,
                    paddingBottom: 24,
                    paddingLeft: 24,
                    paddingRight: 24,
                    backgroundColor: Panel,
                    borderColor: Border,
                    borderTop: 1,
                    borderBottom: 1,
                    borderLeft: 1,
                    borderRight: 1,
                    borderRadius: 10,
                    flexDirection: FlexDirection.Column,
                    gapRow: 14
                ),
                children:
                [
                    Section("Camera Presets"),
                    Sx.Text(
                        style: () => Sx.TextStyles(fontSize: 13, foregroundColor: TextBlue),
                        text: () => "Save the current camera values, or update and rename a custom preset."
                    ),
                    Controls.Dropdown(
                        () => new[] { "New preset" }.Concat(config.Value?.CameraPresets.Skip(2).Select(p => p.Name) ?? [])
                            .ToArray(),
                        value1,
                        onSelect,
                        "",
                        220,
                        compact: true,
                        null
                    ),
                    Controls.TextField(() => name.Value, onChange, placeholder),
                    Sx.Text(
                        style: () => Sx.TextStyles(fontSize: 12, foregroundColor: TextBlue),
                        text: ()
                            => $"Current: FOV {config.Value?.Fov:F1}° / Y {config.Value?.FollowY} / Z {config.Value?.FollowZ} / Smooth FOV {(config.Value?.SmoothFov == true ? "On" : "Off")}"
                    ),
                    Sx.View(
                        style: () => Sx.Styles(flexDirection: FlexDirection.Row, gapColumn: 10, gapRow: 8, flexWrap: Wrap.Wrap),
                        children:
                        [
                            SettingsButton("Save as New", () => Save(false)),
                            Sx.Show(
                                () => target.Value is not null,
                                () => Sx.View(
                                    style: () => Sx.Styles(flexDirection: FlexDirection.Row, gapColumn: 10),
                                    children:
                                    [
                                        SettingsButton("Update / Rename", () => Save(true)),
                                        SettingsButton("Remove", () => deleting.Value = true)
                                    ]
                                )
                            )
                        ]
                    ),
                    Sx.Show(
                        () => deleting.Value,
                        () => Sx.View(
                            style: () => Sx.Styles(flexDirection: FlexDirection.Column, gapRow: 10),
                            children:
                            [
                                Sx.Text(
                                    style: () => Sx.TextStyles(fontSize: 13, foregroundColor: TextBlue),
                                    text: () => $"Remove '{target.Value}'? Your current camera values will stay unchanged."
                                ),
                                Sx.View(
                                    style: () => Sx.Styles(flexDirection: FlexDirection.Row, gapColumn: 10),
                                    children:
                                    [
                                        SettingsButton(
                                            "Remove Preset",
                                            () =>
                                            {
                                                if (target.Value is not { } preset)
                                                    return;
                                                SettingsMenu.RemoveCameraPreset(preset);
                                                target.Value = null;
                                                name.Value = "";
                                                deleting.Value = false;
                                                refresh();
                                                message.Value = "Preset removed. Use Apply or OK to keep your changes.";
                                            }
                                        ),
                                        SettingsButton("Keep Preset", () => deleting.Value = false)
                                    ]
                                )
                            ]
                        )
                    ),
                    Sx.Text(style: () => Sx.TextStyles(fontSize: 12, foregroundColor: TextBlue), text: () => message.Value),
                    SettingsButton("Done", close)
                ]
            )
        );
    }

    private static Node CameraControls(Signal<SettingsSnapshot?> config, Action<string, object?, string?> set)
    {
        Action<double> onValue = v => set("fov", (float)v, null);

        Action<double> onValue1 = v => set("followY", (int)v, null);

        Action<double> onValue2 = v => set("followZ", (int)v, null);

        return Sx.View(
            style: () => Sx.Styles(
                flexDirection: FlexDirection.Row,
                flexWrap: Wrap.Wrap,
                gapColumn: 16,
                gapRow: 12
            ),
            children:
            [
                CameraRow(
                    "Field of View",
                    Controls.Slider(
                        () => config.Value?.Fov ?? 60,
                        onValue,
                        CameraPreset.MinFov,
                        CameraPreset.MaxFov,
                        0.5,
                        compact: true
                    ),
                    CameraValue(() => $"{config.Value?.Fov ?? 0:F1}°")
                ),
                CameraRow(
                    "Follow Y Offset",
                    Controls.Slider(
                        () => config.Value?.FollowY ?? 0,
                        onValue1,
                        CameraPreset.MinFollowY,
                        CameraPreset.MaxFollowY,
                        1,
                        compact: true
                    ),
                    CameraValue(() => $"{config.Value?.FollowY ?? 0}")
                ),
                CameraRow(
                    "Follow Z Offset",
                    Controls.Slider(
                        (Func<double>)(() => config.Value?.FollowZ ?? 0),
                        onValue2,
                        CameraPreset.MinFollowZ,
                        CameraPreset.MaxFollowZ,
                        1,
                        compact: true
                    ),
                    CameraValue(() => $"{config.Value?.FollowZ ?? 0}")
                )
            ]
        );
    }

    private static Node CameraValue(Func<string> text) => Sx.Text(
        style: () => Sx.TextStyles(
            fontSize: 12,
            foregroundColor: TextBlue,
            horizontalAlignment: TextHorizontalAlignment.Right
        ),
        layout: () => Sx.Styles(minWidth: 44, flexShrink: 0),
        text: text
    );

    private static Node CameraRow(string label, params object?[] controls) => KeyboardNavigation.Row(
        Sx.View(
            style: () => Sx.Styles(
                flexDirection: FlexDirection.Column,
                flexGrow: 1,
                width: 0,
                minWidth: 240,
                gapRow: 6
            ),
            children:
            [
                Sx.Text(style: () => Sx.TextStyles(fontSize: 13, foregroundColor: TextBlue), text: () => label),
                Sx.View(
                    style: () => Sx.Styles(
                        flexDirection: FlexDirection.Row,
                        alignItems: Align.Center,
                        justifyContent: Justify.SpaceBetween,
                        gapColumn: 12
                    ),
                    children: controls
                )
            ]
        )
    );

    private static Node KeyboardTab(
        Signal<SettingsSnapshot?> config,
        Signal<string?> capturing,
        Action<string, object?, string?> set,
        Action<string> startPadCapture,
        Action onReset
    )
        => Content(
            Section("Key & Gamepad Bindings"),
            ResetLink("Reset Key Bindings to Defaults", onReset),
            Description(() => "Right-click a key or gamepad button to unbind it."),
            Divider(),
            Sx.For(
                each: () => config.Value?.KeyBindings ?? [],
                row: (binding, _) => BindingRow(
                    binding.DisplayName.Length > 0 ? binding.DisplayName : binding.Action,
                    $"Settings binding {binding.Action}",
                    CapturingButton(
                        $"Settings key binding {binding.Action}",
                        () => capturing.Value == binding.Action,
                        () => capturing.Value == binding.Action ? "Press any key..." : KeyCodeToName(binding.KeyCode),
                        () => capturing.Value = binding.Action,
                        () =>
                        {
                            capturing.Value = null;
                            set("keyBinding", (int)Key.None, binding.Action);
                        }
                    ),
                    PadCapturingButton(
                        binding,
                        capturing,
                        startPadCapture,
                        () =>
                        {
                            capturing.Value = null;
                            set("gamepadBinding", (int)GamepadInput.None, binding.Action);
                        }
                    )
                )
            ),
            Sx.Show(
                when: () => capturing.Value is not null,
                then: () => Sx.Text(
                    style: () => Sx.TextStyles(
                        fontSize: 12,
                        foregroundColor: Blue,
                        horizontalAlignment: TextHorizontalAlignment.Center
                    ),
                    layout: () => Sx.Styles(marginTop: 10),
                    text: () => capturing.Value?.StartsWith("pad:", StringComparison.Ordinal) == true
                        ? "Press any gamepad button or stick direction, or ESC to cancel..."
                        : "Press any key to bind, or ESC to cancel..."
                )
            )
        );

    private static readonly Dictionary<string, IImage?> PromptImages = [];

    private static IImage? PadPromptImage(int gamepadCode)
    {
        var path = (GamepadInput)gamepadCode switch
        {
            GamepadInput.South => "data/images/prompts/xbox/a.png",
            GamepadInput.East => "data/images/prompts/xbox/b.png",
            GamepadInput.West => "data/images/prompts/xbox/x.png",
            GamepadInput.North => "data/images/prompts/xbox/y.png",
            GamepadInput.Back => "data/images/prompts/xbox/view.png",
            GamepadInput.Start => "data/images/prompts/xbox/menu.png",
            GamepadInput.LeftStick => "data/images/prompts/xbox/left-stick-click.png",
            GamepadInput.RightStick => "data/images/prompts/xbox/right-stick-click.png",
            GamepadInput.LeftShoulder => "data/images/prompts/xbox/lb.png",
            GamepadInput.RightShoulder => "data/images/prompts/xbox/rb.png",
            GamepadInput.DPadUp => "data/images/prompts/xbox/dpad-up.png",
            GamepadInput.DPadDown => "data/images/prompts/xbox/dpad-down.png",
            GamepadInput.DPadLeft => "data/images/prompts/xbox/dpad-left.png",
            GamepadInput.DPadRight => "data/images/prompts/xbox/dpad-right.png",
            GamepadInput.LeftStickLeft or GamepadInput.LeftStickRight or GamepadInput.LeftStickUp or GamepadInput.LeftStickDown => "data/images/prompts/xbox/left-stick.png",
            GamepadInput.RightStickLeft or GamepadInput.RightStickRight or GamepadInput.RightStickUp or GamepadInput.RightStickDown => "data/images/prompts/xbox/right-stick.png",
            GamepadInput.LeftTrigger => "data/images/prompts/xbox/lt.png",
            GamepadInput.RightTrigger => "data/images/prompts/xbox/rt.png",
            _ => null,
        };

        if (path is null)
            return null;
        if (!PromptImages.TryGetValue(path, out var image))
            PromptImages[path] = image = HudImages.TryLoad(path);

        return image;
    }

    private static Node PadCapturingButton(
        KeyBindingData binding,
        Signal<string?> capturing,
        Action<string> startPadCapture,
        Action onClear
    )
    {
        var focused = new Signal<bool>(false);
        var captureKey = "pad:" + binding.Action;
        var image = PadPromptImage(binding.GamepadCode);
        var hovered = new Signal<bool>(false);

        var node = Sx.View(
            name: () => $"Settings pad binding {binding.Action}",
            style: () => Sx.Styles(
                flexDirection: FlexDirection.Row,
                alignItems: Align.Center,
                justifyContent: Justify.Center,
                gapColumn: 6,
                minWidth: 150,
                paddingTop: 8,
                paddingBottom: 8,
                paddingLeft: 12,
                paddingRight: 12,
                borderRadius: 6,
                borderTop: 1,
                borderBottom: 1,
                borderLeft: 1,
                borderRight: 1,
                backgroundColor: capturing.Value == captureKey ? Theme.AccentSoft : hovered.Value ? Theme.SurfaceHover : Theme
                    .Surface,
                borderColor: focused.Value ? Blue : Theme.SurfaceBorder
            ),
            onmousedown: e =>
            {
                e.StopPropagation();
                if (e.Button == MouseButton.Secondary)
                    onClear();
                else
                    startPadCapture(binding.Action);
            },
            onmouseenter: _ => hovered.Value = true,
            onmouseleave: _ => hovered.Value = false,
            children:
            [
                image is null
                    ? null
                : new NFMWorld.DriverInterface.UI.Image
                {
                    ImageData = image,
                    Styles = Sx.Styles(width: 24, aspectRatio: 1f, flexShrink: 0)
                    },
                Sx.Text(
                    style: () => Sx.TextStyles(fontSize: 13, foregroundColor: TextBlue),
                    text: () => capturing.Value == captureKey ? "Press pad..." : binding.GamepadName
                )
            ]
        );

        return KeyboardNavigation.Bind(
            node,
            key =>
            {
                if (key is not (Key.Enter or Key.Space))
                    return false;
                startPadCapture(binding.Action);

                return true;
            },
            value => focused.Value = value
        );
    }

    // ── Primitives ────────────────────────────────────────────────────

    private static Node Description(Func<string> text) => Sx.Text(
        style: () => Sx.TextStyles(fontSize: 11, foregroundColor: TextBlue),
        layout: () => Sx.Styles(flexShrink: 0, marginTop: 4, marginBottom: 8),
        text: text
    );

    private static Node Section(string label) => Sx.Text(
        style: () => Sx.TextStyles(
            fontSize: 14,
            fontFamily: FontFamily.Adventure,
            fontStyle: FontStyle.Bold,
            foregroundColor: Blue
        ),
        layout: () => Sx.Styles(marginBottom: 6, flexShrink: 0),
        text: () => label
    );

    private static Node Row(string label, params object?[] controls) => KeyboardNavigation.Row(
        Sx.View(
            style: () => Sx.Styles(
                flexDirection: FlexDirection.Row,
                alignItems: Align.Center,
                justifyContent: Justify.SpaceBetween,
                gapColumn: 12,
                gapRow: 8,
                paddingTop: 6,
                paddingBottom: 6,
                paddingLeft: 10,
                paddingRight: 10,
                marginBottom: 3,
                backgroundColor: new Color(22, 42, 80, 80),
                borderRadius: 6,
                flexShrink: 0
            ),
            children:
            [
                Sx.Text(
                    style: () => Sx.TextStyles(fontSize: 13, foregroundColor: TextBlue),
                    layout: () => Sx.Styles(minWidth: 145, flexShrink: 0),
                    text: () => label
                ),
                Sx.View(
                    style: () => Sx.Styles(
                        flexDirection: FlexDirection.Row,
                        flexGrow: 1,
                        minWidth: 0,
                        maxWidth: 420,
                        alignItems: Align.Center,
                        justifyContent: Justify.FlexEnd,
                        gapColumn: 12
                    ),
                    children: controls
                )
            ]
        )
    );

    private static Node BindingRow(string label, string name, params object?[] controls) => KeyboardNavigation.Row(
        Sx.View(
            name: () => name,
            style: () => Sx.Styles(
                flexDirection: FlexDirection.Row,
                alignItems: Align.Center,
                justifyContent: Justify.SpaceBetween,
                gapColumn: 12,
                gapRow: 8,
                paddingTop: 6,
                paddingBottom: 6,
                paddingLeft: 10,
                paddingRight: 10,
                marginBottom: 3,
                backgroundColor: new Color(22, 42, 80, 80),
                borderRadius: 6,
                flexShrink: 0
            ),
            children:
            [
                Sx.Text(
                    style: () => Sx.TextStyles(fontSize: 13, foregroundColor: TextBlue),
                    layout: () => Sx.Styles(minWidth: 145, flexShrink: 0),
                    text: () => label
                ),
                Sx.View(
                    style: () => Sx.Styles(
                        flexDirection: FlexDirection.Row,
                        flexGrow: 1,
                        minWidth: 0,
                        maxWidth: 420,
                        alignItems: Align.Center,
                        justifyContent: Justify.FlexEnd,
                        gapColumn: 12
                    ),
                    children: controls
                )
            ]
        )
    );

    private static Node Value(Func<string> text) => Sx.Text(
        style: () => Sx.TextStyles(fontSize: 12, foregroundColor: TextBlue),
        layout: () => Sx.Styles(minWidth: 65, flexShrink: 0, marginLeft: 8),
        text: text
    );

    private static Node Divider() => Sx.View(
        style: () => Sx.Styles(
            height: 1,
            marginTop: 8,
            marginBottom: 8,
            flexShrink: 0,
            backgroundColor: Border
        )
    );

    private static Node ResetLink(string label, Action onPress)
    {
        var hovered = new Signal<bool>(false);
        var focused = new Signal<bool>(false);

        var node = Sx.Text(
            style: () => Sx.TextStyles(
                fontSize: 12,
                foregroundColor: hovered.Value || focused.Value ? new Color(205, 227, 255) : Blue
            ),
            layout: () => Sx.Styles(alignSelf: Align.FlexStart, marginTop: 8, marginBottom: 8, flexShrink: 0),
            text: () => label
        );

        node.MousePressed = _ => onPress();
        node.MouseEntered = _ => hovered.Value = true;
        node.MouseLeft = _ => hovered.Value = false;

        return KeyboardNavigation.Bind(
            node,
            key =>
            {
                if (key is not (Key.Enter or Key.Space))
                    return false;
                onPress();

                return true;
            },
            value => focused.Value = value
        );
    }

    private static Node CapturingButton(string name, Func<bool> capturing, Func<string> label, Action onPress, Action onClear)
    {
        var focused = new Signal<bool>(false);
        var node = Button.Create(
            label: label,
            name: () => name,
            onPress: onPress,
            active: capturing,
            style: () => Sx.Styles(
                minWidth: 160,
                justifyContent: Justify.Center,
                borderColor: focused.Value ? Blue : Theme.SurfaceBorder
            )
        );
        var press = node.MousePressed;
        node.MousePressed = e =>
        {
            if (e.Button == MouseButton.Secondary)
            {
                e.StopPropagation();
                onClear();

                return;
            }

            press?.Invoke(e);
        };

        return KeyboardNavigation.Bind(
            node,
            key =>
            {
                if (key is not (Key.Enter or Key.Space))
                    return false;
                onPress();

                return true;
            },
            value => focused.Value = value
        );
    }

    private static Node ConfirmDialog(
        Func<string> title,
        Func<string> message,
        Action onConfirm,
        Action onCancel
    )
        => KeyboardNavigation.Scope(
            Sx.View(
                style: () => Sx.Styles(
                    position: Position.Absolute,
                    top: 0,
                    left: 0,
                    right: 0,
                    bottom: 0,
                    alignItems: Align.Center,
                    justifyContent: Justify.Center,
                    backgroundColor: new Color(0, 0, 0, 128),
                    zIndex: 30
                ),
                // Presses bubble leaf→root, and the card's buttons stop propagation, so a
                // press inside the dialog never reaches this cancel.
                onmousedown: _ => onCancel(),
                children: Sx.View(
                    style: () => Sx.Styles(
                        backgroundColor: Panel,
                        borderTop: 1,
                        borderBottom: 1,
                        borderLeft: 1,
                        borderRight: 1,
                        borderColor: Border,
                        borderRadius: 10,
                        paddingTop: 24,
                        paddingBottom: 24,
                        paddingLeft: 28,
                        paddingRight: 28,
                        minWidth: 320,
                        alignItems: Align.Center,
                        flexDirection: FlexDirection.Column
                    ),
                    children:
                    [
                        Sx.Text(
                            style: () => Sx.TextStyles(fontSize: 16, fontStyle: FontStyle.Bold, foregroundColor: Blue),
                            layout: () => Sx.Styles(marginBottom: 8),
                            text: title
                        ),
                        Sx.Text(
                            style: () => Sx.TextStyles(
                                fontSize: 13,
                                foregroundColor: TextBlue,
                                horizontalAlignment: TextHorizontalAlignment.Center
                            ),
                            layout: () => Sx.Styles(marginBottom: 20),
                            text: message
                        ),
                        KeyboardNavigation.Row(
                            Sx.View(
                                style: () => Sx.Styles(
                                    flexDirection: FlexDirection.Row,
                                    justifyContent: Justify.Center,
                                    gapColumn: 10,
                                    gapRow: 10
                                ),
                                children:
                                [
                                    SettingsButton("Yes", onConfirm, () => true),
                                    SettingsButton("No", onCancel)
                                ]
                            )
                        )
                    ]
                )
            )
        );

    /// <summary>SDL key code as a readable name, for the key-binding rows.</summary>
    private static string KeyCodeToName(int code)
    {
        if (code == 0)
            return "None";

        var name = code switch
        {
            8 => "Backspace", 9 => "Tab", 13 => "Enter",
            16 => "Shift", 17 => "Ctrl", 18 => "Alt",
            27 => "Escape", 32 => "Space",
            33 => "PageUp", 34 => "PageDown", 35 => "End", 36 => "Home",
            37 => "Left", 38 => "Up", 39 => "Right", 40 => "Down",
            44 => "PrintScreen", 45 => "Insert", 46 => "Delete",
            91 => "LWin", 92 => "RWin",
            112 => "F1", 113 => "F2", 114 => "F3", 115 => "F4",
            116 => "F5", 117 => "F6", 118 => "F7", 119 => "F8",
            120 => "F9", 121 => "F10", 122 => "F11", 123 => "F12",
            144 => "NumLock", 145 => "ScrollLock",
            160 => "LShift", 161 => "RShift", 162 => "LCtrl", 163 => "RCtrl",
            164 => "LAlt", 165 => "RAlt",
            186 => ";", 187 => "=", 188 => ",", 189 => "-", 190 => ".", 191 => "/", 192 => "`",
            219 => "[", 220 => "\\", 221 => "]", 222 => "'",
            106 => "NumPad*", 107 => "NumPad+", 109 => "NumPad-", 110 => "NumPad.", 111 => "NumPad/",
            _ => null
        };

        if (name is not null)
            return name;
        if (code is >= 65 and <= 90)
            return ((char)code).ToString();
        if (code is >= 48 and <= 57)
            return ((char)code).ToString();
        if (code is >= 96 and <= 105)
            return $"NumPad{code - 96}";

        return $"Key(0x{code:x})";
    }
}
