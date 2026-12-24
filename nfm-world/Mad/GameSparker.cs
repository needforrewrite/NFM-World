using System.Reflection;
using System.Runtime.InteropServices;
using NFMWorld.Accounts;
using NFMWorld.DriverInterface;
using NFMWorld.DriverInterface.DriverInterface;
using NFMWorld.Gameplay;
using NFMWorld.Graphics;
using NFMWorld.Reactor;
using NFMWorld.Sfx;
using NFMWorld.UI;
using NFMWorldLibrary;
using NFMWorldLibrary.Rad;
using NFMWorldLibrary.Util;
using Path = System.IO.Path;
using NFMWorld.Sentry;
using WorldXaml.UI.Yoga;

namespace NFMWorld;

public static partial class GameSparker
{
    public static readonly UnlimitedArray<IRenderTarget?> ShadowRenderTargets = [];
    public static bool LowLatency = false;
    public static int NumCascades = 3;
    public static int ShadowResolution = 2048;

    public static IGameHost Game = null!;

    public static IGraphicsDevice GraphicsDevice = null!;
    public static readonly string version = GetVersionString();
    public const string ApplicationVersion = "v0.8.0"; // PLEASE DON'T FORGET TO BUMP THIS OR FIND A WAY TO AUTOMATE IT.
    public static readonly string ExeVersion = ApplicationVersion
                                               + "."
                                               + (BuildInformation.Read(
                                                   Assembly.GetEntryAssembly() ?? typeof(GameSparker).Assembly
                                               )
                                                   .BuildNumber?.ToString(System.Globalization.CultureInfo.InvariantCulture)
                                                  ?? "unknown");

    private static AccountManager? _accountManager;

    /// <summary>
    /// Use remastered music (soundtrackremaster in stage files) where available.
    /// </summary>
    public static bool UseRemasteredMusic = false;

    /// <summary>
    /// Set by the browser head from <c>?attract=1</c> (the archive landing page's hero): the main
    /// menu stays on its attract shots and never advances, whatever input arrives.
    /// </summary>
    public static bool AttractOnly;

    public static MessageWindow MessageWindow = new();
    public static Action? CheckForDesktopUpdates;
    public static Action? PumpDesktopUpdates;

    public static Mesh error_mesh = null!;

    public static bool devRenderTrackers = false;
    public static int AiNavSelection = -1;

    public static DevConsole devConsole = new();

    public static SettingsMenu SettingsMenu;

    public static Dictionary<Key, bool> DebugKeyStates = new();
    private static readonly HashSet<Key> PhaseKeys = [];
    public static MainMenuPhase MainMenuPhase;

    /// <summary>
    /// Keys held by the web touch overlay, merged into the keyboard snapshot by the host's
    /// input pump. Same delivery as a physical key, so bindings apply unchanged.
    /// </summary>
    public static readonly HashSet<Key> TouchPressedKeys = [];

    /// <summary>
    /// Set by the host around a d-pad dispatch (<see cref="KeyPressed"/>/<see cref="KeyRepeated"/>).
    /// Pad navigation falls back to focus movement on screens whose phase leaves arrows to the UI
    /// (the lobby has no key handling of its own), without changing physical-keyboard behaviour.
    /// </summary>
    public static bool PadNavigationDispatch;

    private static readonly KeyboardNavigation PadNavigation = new();

    public static AccountManager AccountManager
    {
        get => _accountManager ??= new AccountManager();
        set => _accountManager = value;
    }

    /// <summary>
    /// The shared UI renderer. Set by WorldGame.Initialize(). Phases access
    /// this to register/unregister their <see cref="PhaseBridge"/> instances.
    /// </summary>
    public static UiRenderer? UiRenderer { get; set; }

    public static void RebuildCascades()
    {
        foreach (var target in ShadowRenderTargets)
        {
            target?.Dispose();
        }

        ShadowRenderTargets.Clear();

        for (var i = 0; i < NumCascades; i++)
        {
            ShadowRenderTargets.Add(
                GraphicsDevice.CreateRenderTarget(
                    new RenderTargetDesc(
                        ShadowResolution,
                        ShadowResolution,
                        TextureFormat.Single,
                        HasDepthStencil: true,
                        TextureFormat.Depth24Stencil8
                    )
                )
            );
        }
    }

    private static string GetVersionString()
    {
        var assembly = Assembly.GetExecutingAssembly();
        var attributes = assembly.GetCustomAttributes(typeof(AssemblyInformationalVersionAttribute), false);

        if (attributes.Length > 0 && attributes[0] is AssemblyInformationalVersionAttribute infoVersion)
        {
            var version = infoVersion.InformationalVersion;
            // clip the commit hash
            var parts = version.Split('-');

            if (parts.Length >= 3)
            {
                var hash = parts[^1];

                if (hash.Length > 8)
                {
                    parts[^1] = hash.Substring(0, 8);

                    return string.Join("-", parts);
                }
            }

            return version;
        }

        return "NFM-World dev";
    }

    public static BasePhase CurrentPhase
    {
        get => Phases.Current;
    }

    /// <summary>
    /// The phase stack manager. Handles navigation (Push, Pop, Replace)
    /// and deferred disposal of popped phases.
    /// </summary>
    public static PhaseManager Phases { get; } = new();

    /// <summary>
    /// Replaces the current phase with a new one. The old phase is disposed
    /// at end-of-frame via <see cref="PhaseManager.FlushDisposals"/>.
    /// For navigation with back-support, use <see cref="PushPhase"/> instead.
    /// </summary>
    public static void SetPhase(BasePhase phase, bool keepGroup = true, PhaseManager.Group? group = null)
    {
        Phases.Replace(phase, keepGroup, group);
    }

    /// <summary>
    /// Pushes a new phase onto the stack, keeping the current phase alive.
    /// Use <see cref="PopPhase"/> to return to the previous phase.
    /// </summary>
    public static void PushPhase(BasePhase phase, PhaseManager.Group? group = null)
    {
        Phases.Push(phase, group);
    }

    /// <summary>
    /// Pops the current phase and returns to the previous phase on the stack.
    /// The popped phase is disposed at end-of-frame.
    /// </summary>
    public static void PopPhase()
    {
        Phases.Pop();
    }

    /// <summary>
    /// Pops a phase group and returns to the phase preceding the group on the stack.
    /// If the phase group is not on the top of the phase stack, nothing is popped.
    /// The popped phases are disposed at end-of-frame.
    /// </summary>
    public static void PopGroup(PhaseManager.Group group)
    {
        Phases.PopGroup(group);
    }

    /// <summary>
    /// Pops all phases above the root, returning to the root phase (typically MainMenu).
    /// All intermediate phases are disposed at end-of-frame.
    /// </summary>
    public static void PopToRoot()
    {
        Phases.PopToRoot();
    }

    public static IRadicalMusic? CurrentMusic
    {
        get;
        set
        {
            field?.SetPaused(true);

            field = value;

            if (field != null)
            {
                field.SetVolume(IRadicalMusic.CurrentVolume);
                field.Play();
            }
        }
    }

    /////////////////////////////////

    /// <summary>Holds or releases the key bound to a named action (<see cref="SettingsMenu.KeyBindings"/> property name).</summary>
    public static void SetTouchAction(string action, bool down)
    {
        var bindings = SettingsMenu.Bindings;
        var key = bindings.KeyboardBindingFor(action);

        if (key == Key.None)
        {
            var pad = bindings.PadBindingFor(action);

            if (pad == GamepadInput.None)
                return;
            key = SettingsMenu.KeyBindings.PadVirtualKey(pad);
        }

        if (down)
            TouchPressedKeys.Add(key);
        else
            TouchPressedKeys.Remove(key);
    }

    /// <summary>Releases every touch-held key (page blur/hide).</summary>
    public static void ClearTouchActions() => TouchPressedKeys.Clear();

    private static void PadNavigateFallback(Key key, bool imguiWantsKeyboard)
    {
        if (!PadNavigationDispatch || imguiWantsKeyboard || MessageWindow.IsOpen)
            return;
        if (key is not (Key.Up or Key.Down or Key.Left or Key.Right or Key.Enter or Key.Space))
            return;

        var type = CurrentPhase.GetType();
        var handlesKeys =
            type.GetMethod(nameof(KeyPressed), [typeof(Key), typeof(bool), typeof(Keys)])?.DeclaringType != typeof(BasePhase)
            || type.GetMethod(nameof(KeyRepeated), [typeof(Key), typeof(bool), typeof(Keys)])?.DeclaringType
            != typeof(BasePhase);
        var freePlayPanel = CurrentPhase is StageSelectPhase { FreePlayPanelOpen: true };

        // Phases that handle keys themselves (main menu, garage, race, stage select) already
        // acted on this press; focus movement after them only steals focus — in the garage it
        // lands on the category strip and the next Right changes category instead of car. The
        // free-play rules panel is the exception: its phase ignores arrows, so focus must move.
        if (handlesKeys && !freePlayPanel)
            return;

        // Enter activates through the fallback only where the phase didn't already: a phase with
        // no key handling (the lobby), or the rules panel with focus on a control other than
        // RACE (the phase starts the race itself from RACE, or with nothing focused).
        if (key is Key.Enter or Key.Space
            && freePlayPanel
            && (FocusManager.FocusedNode is not Component focusedNode
                || focusedNode.Name is null or NFMWorld.UI.Routes.FreePlaySetupView.StartButtonName))
            return;

        if (UiRenderer?.ActiveRoot is { } root)
            PadNavigation.HandleKey(root, key);
    }

    public static void KeyPressed(Key key, Keys keys, bool imguiWantsKeyboard)
    {
        DebugKeyStates[key] = true;

        if (devConsole.IsOpen())
        {
            if (SettingsMenu.KeyBindings.KeyMatches(
                key,
                SettingsMenu.Bindings.ToggleDevConsole,
                SettingsMenu.Bindings.PadToggleDevConsole
            )
                || key == Key.Escape)
                devConsole.Toggle();

            return;
        }

        if (MessageWindow.IsOpen
            && SettingsMenu.KeyBindings.KeyMatches(
                key,
                SettingsMenu.Bindings.ToggleDevConsole,
                SettingsMenu.Bindings.PadToggleDevConsole
            ))
        {
            devConsole.Toggle();

            return;
        }

        if (!imguiWantsKeyboard && MessageWindow.HandleKey(key))
            return;

#if !NFMW_PREVIEW

        if (UiRenderer?.ArchiveBrowserOpen == true)
        {
            if (TryOpenDevConsole(key))
                return;

            if (!imguiWantsKeyboard)
                UiRenderer.HandleArchiveBrowserKey(key, keys);

            return;
        }

        if (!imguiWantsKeyboard && NFMWorld.UI.Components.SettingsView.HandleKeyPressed(UiRenderer?.ActiveRoot, key))
            return;

        if (!imguiWantsKeyboard && NFMWorld.UI.Routes.AccountView.HandleKeyPressed(UiRenderer?.ActiveRoot, key))
            return;

        var bindings = SettingsMenu.Bindings;

        if (!imguiWantsKeyboard
            && CurrentPhase is RacePhase race
            && (race.HandleChatKey(key) || race.HandleRaceFinishKey(key)))
        {
            PhaseKeys.Add(key);

            return;
        }

        // Global so the toggle works in menus too; a focused text field owns its keys.
        if (!imguiWantsKeyboard
            && FocusManager.FocusedNode is not TextInput
            && SettingsMenu.KeyBindings.KeyMatches(key, bindings.ToggleMusic, bindings.PadToggleMusic))
            SettingsMenu.ToggleMusicMute();

        if (TryOpenDevConsole(key))
            return;

#endif

        if (!imguiWantsKeyboard)
        {
            UiRenderer?.HandleKeyPressed(key, keys);
        }

        PhaseKeys.Add(key);
        CurrentPhase.KeyPressed(key, imguiWantsKeyboard, keys);
        PadNavigateFallback(key, imguiWantsKeyboard);
    }

#if !NFMW_PREVIEW
    private static bool TryOpenDevConsole(Key key)
    {
        if (!SettingsMenu.KeyBindings.KeyMatches(
            key,
            SettingsMenu.Bindings.ToggleDevConsole,
            SettingsMenu.Bindings.PadToggleDevConsole
        )
            || FocusManager.FocusedNode is TextInput or TextArea)
            return false;

        devConsole.Toggle();
        var phase = CurrentPhase;
        var heldKeys = PhaseKeys.ToArray();
        PhaseKeys.Clear();

        foreach (var heldKey in heldKeys)
        {
            DebugKeyStates[heldKey] = false;
            phase.KeyReleased(heldKey, true, default);
        }

        return true;
    }
#endif

    public static void KeyRepeated(Key key, Keys keys, bool imguiWantsKeyboard)
    {
        if (imguiWantsKeyboard || devConsole.IsOpen())
            return;

        if (MessageWindow.IsOpen)
        {
            if (key is Key.Up or Key.Down or Key.Left or Key.Right)
                MessageWindow.HandleKey(key);

            return;
        }

#if !NFMW_PREVIEW

        if (UiRenderer?.ArchiveBrowserOpen == true)
        {
            if (key is Key.Up or Key.Down or Key.Left or Key.Right
                || (FocusManager.FocusedNode is TextInput or TextArea && key is Key.Back or Key.Delete))
                UiRenderer.HandleKeyPressed(key, keys);

            return;
        }

#endif

        if (key is Key.Up or Key.Down or Key.Left or Key.Right)
        {
#if !NFMW_PREVIEW

            if (NFMWorld.UI.Components.SettingsView.HandleKeyRepeated(UiRenderer?.ActiveRoot, key, keys))
                return;
            if (NFMWorld.UI.Routes.AccountView.HandleKeyRepeated(UiRenderer?.ActiveRoot, key))
                return;
            if (CurrentPhase is MainMenuPhase menu)
                menu.NavigationKeyRepeated(key);
#endif
            CurrentPhase.KeyRepeated(key, false, keys);
            PadNavigateFallback(key, imguiWantsKeyboard);
        }

        // SDL reports a held key as repeated key events only, so without this a focused
        // editor sees a single Backspace however long it is held.
        if (FocusManager.FocusedNode is TextInput or TextArea)
            UiRenderer?.HandleKeyPressed(key, keys);
    }

    public static void KeyReleased(Key key, Keys keys, bool imguiWantsKeyboard)
    {
        DebugKeyStates[key] = false;

        if (!PhaseKeys.Remove(key) || devConsole.IsOpen())
            return;

        if (!imguiWantsKeyboard)
        {
            UiRenderer?.HandleKeyReleased(key, keys);
        }

        CurrentPhase.KeyReleased(key, imguiWantsKeyboard, keys);
    }

    /// <summary>
    /// Every playable stage, including radpacks. The select screen and the lobby's create
    /// dialog both read this, so they cannot disagree about what exists.
    /// </summary>
    public static List<string> GetAvailableStages()
        => [.. NFMWorldLibrary.Util.MenuPreferences.GetStages(VFS)];

    /// <summary>
    /// The display name each stage declares, keyed by the id <see cref="GetAvailableStages"/>
    /// returns. Packed stages are absent and keep their file name.
    /// </summary>
    public static IReadOnlyDictionary<string, string> GetAvailableStageNames()
        => NFMWorldLibrary.Util.MenuPreferences.GetStageNames(VFS);


    public static void Load(IGameHost game)
    {
        Game = game;

        error_mesh = new Mesh(BackendGameSparker.error_mesh);

        SfxLibrary.LoadSounds();

        // init menu
        SettingsMenu = new SettingsMenu();
        MenuHistory.Load();
        PhaseSharedState.SelectedStageName = MenuHistory.Stage;
        MainMenuPhase = new MainMenuPhase(PhaseSharedState.SelectedStageName);

        Phases.SetRoot(MainMenuPhase);
    }

    /// <summary>
    /// Boots one archive radpack on its own instead of the game: no menus, no model directories,
    /// no plugins. The browser's preview page is the only caller.
    /// </summary>
    public static void LoadPreview(IGameHost game, ArchivePreviewRequest request)
    {
        Game = game;

        SfxLibrary.LoadSounds();
        SettingsMenu = new SettingsMenu();
        ShowPreview(request);
    }

    /// <summary>
    /// Swaps the asset a running preview shows. The archive page keeps one frame alive across its
    /// own navigations and asks for this rather than reloading: the runtime, the device and the
    /// compiled shaders all survive, and only the radpack is loaded again.
    /// </summary>
    public static void ShowPreview(ArchivePreviewRequest request)
    {
        // A failure dialog belongs to the asset that is going away.
        MessageWindow.Close();

        // Changing what a previewed car wears keeps the car and the camera.
        if (Phases.Root is ArchivePreviewPhase running && running.TryWear(request))
            return;
        Phases.SetRoot(new ArchivePreviewPhase(request));
    }

    public static void StartModelViewer()
    {
        PushPhase(new ModelEditorPhase(GraphicsDevice));
    }

    public static void ExitEditor()
    {
        PopPhase();
        devRenderTrackers = false;
    }

    public static void StartStageEditor()
    {
        BackendGameSparker.ReloadUserStageParts();
        PushPhase(new StageEditorPhase(GraphicsDevice));
    }

    public static void StartCampaignEditor()
    {
        PushPhase(new CampaignEditorPhase());
    }

    public static void ReturnToMainMenu()
    {
        PopPhase();
    }

    public static void GameTick()
    {
        World.GameTick();
        FrameTrace.ClearMessages();
    }

    public static void Render(ICommandBuffer cb, float alpha)
    {
        CarThumbnails.RenderNotices(cb);
        CurrentPhase.Render(cb, alpha);
    }

    public static void Render3DOverlays(ICommandBuffer cb)
    {
        CurrentPhase.Render3DOverlays(cb);
    }

    public static void RenderImgui()
    {
#if !NFMW_PREVIEW
        devConsole.Render();
        CurrentPhase.RenderImgui();
#endif
    }

    public static void WindowSizeChanged(int width, int height)
    {
        SettingsMenu.RegisterResolution(width, height);
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"(\d+)")]
    private static partial System.Text.RegularExpressions.Regex DigitSplit { get; }

    public static void MousePressed(
        int mouseX,
        int mouseY,
        bool wantCaptureMouse,
        MouseButton nfmButton,
        MouseButtons buttons,
        bool ctrlKey,
        bool shiftKey,
        bool altKey
    )
    {
        if (devConsole.IsOpen())
            return;
        var modalOpen = MessageWindow.IsOpen || UiRenderer?.ArchiveBrowserOpen == true;

        if (!wantCaptureMouse && UiRenderer?.HandleMousePressed(mouseX, mouseY, nfmButton, buttons, ctrlKey, shiftKey, altKey)
            == true)
            return;

        if (!modalOpen)
            CurrentPhase.MousePressed(mouseX, mouseY, wantCaptureMouse, nfmButton, buttons, ctrlKey, shiftKey, altKey);
    }

    public static void MouseReleased(
        int mouseX,
        int mouseY,
        bool wantCaptureMouse,
        MouseButton nfmButton,
        MouseButtons buttons,
        bool ctrlKey,
        bool shiftKey,
        bool altKey
    )
    {
        if (devConsole.IsOpen())
            return;
        if (UiRenderer?.HandleMouseReleased(
            mouseX,
            mouseY,
            nfmButton,
            buttons,
            ctrlKey,
            shiftKey,
            altKey,
            dispatchToUi: !wantCaptureMouse
        )
            == true)
            return;

        if (!MessageWindow.IsOpen && UiRenderer?.ArchiveBrowserOpen != true)
            CurrentPhase.MouseReleased(mouseX, mouseY, wantCaptureMouse, nfmButton, buttons, ctrlKey, shiftKey, altKey);
    }

    public static void MouseMoved(
        int mouseX,
        int mouseY,
        bool wantCaptureMouse,
        MouseButtons buttons,
        bool ctrlKey,
        bool shiftKey,
        bool altKey
    )
    {
        if (devConsole.IsOpen())
            return;

        if (!wantCaptureMouse)
        {
            UiRenderer?.HandleMouseMoved(mouseX, mouseY, buttons, ctrlKey, shiftKey, altKey);
        }
        else
        {
            // The pointer is over an ImGui window, so nothing in the Yoga tree is hovered.
            // Without this the last hovered button keeps its hover style while the pointer
            // is somewhere else entirely.
            FocusManager.ClearHover();
        }

        if (!MessageWindow.IsOpen && UiRenderer?.ArchiveBrowserOpen != true)
            CurrentPhase.MouseMoved(mouseX, mouseY, wantCaptureMouse, buttons, ctrlKey, shiftKey, altKey);
    }

    public static void MouseDragged(
        int mouseX,
        int mouseY,
        int mouseDragStartX,
        int mouseDragStartY,
        MouseButton button,
        MouseButtons buttons,
        bool ctrlKey,
        bool shiftKey,
        bool altKey
    )
    {
        if (devConsole.IsOpen())
            return;
        UiRenderer?.HandleMouseDragged(
            mouseX,
            mouseY,
            mouseDragStartX,
            mouseDragStartY,
            button,
            buttons,
            ctrlKey,
            shiftKey,
            altKey
        );
    }

    public static void MouseScrolled(
        int mouseX,
        int mouseY,
        int delta,
        bool wantCaptureMouse,
        MouseButtons buttons,
        bool ctrlKey,
        bool shiftKey,
        bool altKey
    )
    {
        if (devConsole.IsOpen())
            return;

        if (!wantCaptureMouse)
        {
            UiRenderer?.HandleMouseScrolled(mouseX, mouseY, delta, buttons, ctrlKey, shiftKey, altKey);
        }

        if (!MessageWindow.IsOpen && UiRenderer?.ArchiveBrowserOpen != true)
            CurrentPhase.MouseScrolled(mouseX, mouseY, delta, wantCaptureMouse, buttons, ctrlKey, shiftKey, altKey);
    }
}
