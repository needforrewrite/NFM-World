using NFMWorld.ClayDom.Events;
using NFMWorld;
using NFMWorld.DriverInterface;
using NFMWorld.DriverInterface.DriverInterface;
using NFMWorld.Reactor;
using NFMWorld.Reactor.Sx;
using NFMWorld.Gameplay;
using NFMWorld.UI;
using NFMWorld.UI.Components;
using NFMWorld.UI.ViewModels;
using Sx = NFMWorld.Reactor.Sx.Sx;

namespace WorldXaml.UI.Yoga;

/// <summary>
/// Owns the mounted UI tree and forwards input to it.
/// </summary>
/// <remarks>
/// Was the Luau host and then a router over hard-coded routes. Since phases are C# too,
/// a phase simply builds its own tree (<see cref="Gameplay.BasePhase.BuildUi"/>) and the
/// phase stack decides which one is on screen - the router was only ever a lookup table
/// standing in for that, so it is gone.
/// </remarks>
public class UiRenderer : IDisposable
{
    private MountedUi? _mounted;
    private object? _owner;
    private Node? _phaseRoot;
#if !NFMW_PREVIEW
    private readonly SignalsDotnet.Signal<ArchiveBrowser?> _archiveBrowser = new(null);
#endif
    private readonly HashSet<MouseButton> _consumedMouseButtons = [];

    public View? ActiveRoot { get; private set; }
    internal NotificationCenter Notifications { get; } =
        new(() => GameSparker.Game?.Window.RequestAttention());

    /// <summary>
    /// Whether the mounted tree has a focused control (a text field, a slider), i.e.
    /// whether key input belongs to the UI rather than to the phase.
    /// </summary>
    public bool WantsKeyboard => FocusManager.FocusedNode is not null;

#if NFMW_PREVIEW
    internal bool ArchiveBrowserOpen => false;
#else
    internal bool ArchiveBrowserOpen => _archiveBrowser.Value is not null;

    internal void OpenArchiveBrowser(ArchiveBrowser browser)
    {
        CloseArchiveBrowser();
        FocusManager.ClearFocus();
        FocusManager.ClearHover();
        _archiveBrowser.Value = browser;
        browser.Start();
    }

    internal void CloseArchiveBrowser()
    {
        if (_archiveBrowser.Value is not { } browser)
            return;

        _archiveBrowser.Value = null;
        FocusManager.ClearFocus();
        FocusManager.ClearHover();
        browser.Dispose();
    }

    internal void HandleArchiveBrowserKey(Key key, in Keys keys)
    {
        if (_archiveBrowser.Value is not { } browser)
            return;

        if (key == Key.Escape)
            browser.Close();
        else if (key == Key.Tab && browser.Root is { } root)
        {
            if (keys.ShiftKey)
                FocusManager.FocusPrev(root);
            else
                FocusManager.FocusNext(root);
            (FocusManager.FocusedNode as Component)?.ScrollIntoView();
        }
        else
            HandleKeyPressed(key, keys);
    }
#endif

    /// <summary>
    /// Whether the mounted tree contains an element under this point. Phases use it to
    /// keep viewport input (camera drags, picking) from firing through the UI.
    /// </summary>
    public bool WantsMouse(int x, int y)
    {
        if (GameSparker.MessageWindow.IsOpen)
            return true;
        if (ActiveRoot is not { } root)
            return false;

        var chain = FocusManager.HitTestChain(root, new Vector2(x, y));

        // The root is the full-window host so its absolutely positioned panels can
        // resolve against it; a hit on the root alone is empty viewport, not UI.
        return chain.Any(node => !ReferenceEquals(node, root) && !ReferenceEquals(node, _phaseRoot));
    }

    public UiRenderer()
    {
        // Effects run once per frame rather than once per write.
        _ = UiScheduler.Instance;
    }

    /// <summary>
    /// Mounts the entering phase's tree, replacing whatever was on screen. A phase with
    /// no UI clears the screen.
    /// </summary>
    public void ShowPhase(object phase)
    {
        if (ReferenceEquals(_owner, phase) && _mounted is not null)
            return;

        Unmount();
        _owner = phase;

        if (phase is not BasePhase basePhase)
            return;

        // Build INSIDE Mount: BuildUi creates the whole tree, and every effect it makes
        // must register against the mount scope. Building it first would leave each
        // node's effects in a per-node pending scope that only the root's is adopted
        // from, so the rest would never be disposed - and would keep re-running for a
        // tree that is no longer on screen.
        _mounted = NFMWorld.Reactor.Sx.Renderer.Mount(() => UiTheme.Provide(
                basePhase.UiTheme,
                () =>
                {
                    _phaseRoot = basePhase.BuildUi() ?? new View();

                    return Sx.View(
                        style: () => Sx.Styles(width: 100.Percent(), height: 100.Percent()),
                        children:
                [
                    Sx.View(
                        style: () => Sx.Styles(
                            display: Display.Contents,
                            pointerEvents: !GameSparker.MessageWindow.IsOpen && !ArchiveBrowserOpen
                        ),
                        children: _phaseRoot
                    ),
#if !NFMW_PREVIEW
                    Sx.For(
                        () => _archiveBrowser.Value is { } browser ? new[] { browser } : [],
                        (browser, _) => browser.Build()
                    ),
#endif
                    GameSparker.MessageWindow.BuildUi(),
                    LoadingOverlay.Build(
                        () => phase is StageSelectPhase stageSelect && stageSelect.ShowingLoadingOverlay
                    ),
                    Notifications.BuildUi()
                ]
                    );
                }
            )
        );
        ActiveRoot = (View)_mounted.Root;
    }

    /// <summary>Releases the tree if <paramref name="phase"/> is the one showing.</summary>
    public void HidePhase(object phase)
    {
        if (!ReferenceEquals(_owner, phase))
            return;

        Unmount();
        _owner = null;
    }

    /// <summary>Rebuilds the current tree, e.g. after a hot reload.</summary>
    public void Reload()
    {
        var owner = _owner;
        Unmount();
        _owner = null;

        if (owner is not null)
            ShowPhase(owner);
    }

    private void Unmount()
    {
#if !NFMW_PREVIEW
        CloseArchiveBrowser();
#endif
        FocusManager.ClearFocus();
        FocusManager.ClearHover();

        _mounted?.Dispose();
        _mounted = null;
        ActiveRoot = null;
        _phaseRoot = null;
    }

    public void Update(GameTime gameTime)
    {
        ContentCacheMaintenance.Update();
        LoadingWork.Update();
        foreach (var (phase, _) in GameSparker.Phases.Stack)
            if (phase is LobbyPhase lobby && !ReferenceEquals(phase, _owner))
                lobby.ReadBackgroundNotifications();
#if !NFMW_PREVIEW
        NFMWorld.Accounts.CosmeticInventory.Update(GameSparker.AccountManager);
#endif
        Notifications.Update();
        // Effects queued during the frame run here, so a frame's writes coalesce.
        UiScheduler.Instance.Flush();
        CarThumbnails.ReleaseRetired();

        // Drives per-node per-frame logic (the text cursor's blink); nothing else calls it.
        ActiveRoot?.Update((float)gameTime.ElapsedGameTime.TotalMilliseconds);
    }

    public void Render()
    {
        NodeDebugger.YogaRoot = ActiveRoot;
        ActiveRoot?.LayoutAndRender(G.Viewport);
    }

    public void Dispose()
    {
        Unmount();
        _owner = null;
        Notifications.Dispose();
    }

    public void HandleKeyPressed(Key key, in Keys keys)
    {
        ActiveRoot?.DispatchKeyPressed(new KeyboardEvent(key, IBackend.Backend.GetKeyFromScancode(key), keys));
    }

    public void HandleKeyReleased(Key key, in Keys keys)
    {
        ActiveRoot?.DispatchKeyReleased(new KeyboardEvent(key, IBackend.Backend.GetKeyFromScancode(key), keys));
    }

    public void HandleKeyTyped(char character)
    {
        if (_owner is RacePhase race && race.ConsumeChatOpeningText())
            return;
        ActiveRoot?.DispatchKeyTyped(new KeyboardTypingEvent(character));
    }

    public void HandleMouseMoved(int x, int y, MouseButtons buttons, bool ctrlKey, bool shiftKey, bool altKey)
    {
        if (ActiveRoot is not { } root)
            return;
        FocusManager.DispatchMouseMove(
            root,
            new BaseMouseMoveEvent(new Vector2(x, y), buttons, ctrlKey, altKey, shiftKey)
        );
    }

    public void HandleMouseDragged(
        int x,
        int y,
        int dragStartX,
        int dragStartY,
        MouseButton button,
        MouseButtons buttons,
        bool ctrlKey,
        bool shiftKey,
        bool altKey
    )
    {
        if (_consumedMouseButtons.Contains(button) || ActiveRoot is not { } root)
            return;
        root.DispatchMouseDragged(
            new BaseMouseDragEvent(
                new Vector2(dragStartX, dragStartY),
                new Vector2(x, y),
                (byte)button,
                buttons,
                ctrlKey,
                altKey,
                shiftKey
            )
        );
    }

    public bool HandleMousePressed(
        int x,
        int y,
        MouseButton button,
        MouseButtons buttons,
        bool ctrlKey,
        bool shiftKey,
        bool altKey
    )
    {
        _consumedMouseButtons.Remove(button);

        if (ActiveRoot == null)
            return false;
        UiScheduler.Instance.Flush();
        Controls.DismissDropdowns(ActiveRoot, new Vector2(x, y));
        UiScheduler.Instance.Flush();

        if (ActiveRoot is not { } root)
            return false;
        var @event = new BaseMouseEvent(new Vector2(x, y), button, buttons, ctrlKey, altKey, shiftKey);
        // Focus handling lives in FocusManager: it focuses the focusable element
        // under the cursor, or clears focus when the clicked tree has none.
        FocusManager.HandleMousePressed(root, @event);
        var archiveOpen = ArchiveBrowserOpen;
        var consumed = root.DispatchMousePressed(@event);
        consumed |= archiveOpen && !ArchiveBrowserOpen;
        if (consumed)
            _consumedMouseButtons.Add(button);
        UiScheduler.Instance.Flush();

        return consumed;
    }

    public bool HandleMouseReleased(
        int x,
        int y,
        MouseButton button,
        MouseButtons buttons,
        bool ctrlKey,
        bool shiftKey,
        bool altKey,
        bool dispatchToUi = true
    )
    {
        if (_consumedMouseButtons.Remove(button))
        {
            FocusManager.HandleMouseReleased();

            return true;
        }

        if (!dispatchToUi || ActiveRoot is not { } root)
            return false;
        var @event = new BaseMouseEvent(new Vector2(x, y), button, buttons, ctrlKey, altKey, shiftKey);
        FocusManager.HandleMouseReleased();
        root.DispatchMouseReleased(@event);

        return false;
    }

    public void HandleMouseScrolled(int x, int y, int delta, MouseButtons buttons, bool ctrlKey, bool shiftKey, bool altKey)
    {
        ActiveRoot?.DispatchMouseScrolled(
            new BaseMouseWheelEvent(
                new System.Numerics.Vector3(0, delta, 0),
                new Vector2(x, y),
                buttons,
                ctrlKey,
                altKey,
                shiftKey
            )
        );
    }
}
