using System.Globalization;
using Maxine.Extensions;
using Maxine.Extensions.Collections;
using NFMWorld.Accounts;
using NFMWorld.ClayDom.Events;
using NFMWorld.DriverInterface;
using NFMWorld.DriverInterface.DriverInterface;
using NFMWorld.Reactor;
using NFMWorld.Reactor.CodeEditing;
using NFMWorld.Reactor.Sx;
using NFMWorld.UI.Components;
using NFMWorldLibrary;
using NFMWorldLibrary.Backend;
using NFMWorldLibrary.Content;
using NFMWorldLibrary.FixedMath;
using NFMWorldLibrary.Rad;
using NFMWorldLibrary.Radpack;
using NFMWorldLibrary.Util;
using SignalsDotnet;
using static NFMWorld.UI.Components.EditorPalette;
using static NFMWorld.UI.Components.EditorControls;

namespace NFMWorld.UI;

public partial class StageEditorPhase
{
    private readonly ArchivePublishDialog _publish = new();

    // Chrome metrics. Kept compact so the viewport, not the panels, owns the window.
    private const float MenuBarHeight = 32;
    private const float TabStripHeight = 30;
    private const float ChromeTop = MenuBarHeight + TabStripHeight;
    private const float HierarchyWidth = 200;
    private const float InspectorWidth = 240;
    private const float BottomPanelHeight = 224;
    private const float PartTileWidth = 106;
    private const float PartTileHeight = 86;
    private const float PartPreviewWidth = 96;
    private const float PartPreviewHeight = 54;

    // Built once. Slots read the live editor fields; Touch() republishes them after an action.
    private readonly Signal<int> _uiRevision = new(0);
    private readonly Signal<(int X, int Y)> _cursorPosition = new((0, 0));
    private View? _viewportView;
    private long _lastInspectorEditAt;
    private int _lastSelectionStamp;
    private readonly Signal<string?> _stageCode = new(null);
    private readonly Signal<string?> _stageCodeError = new(null);
    private readonly Signal<bool> _savingStageCode = new(false);
    private readonly Signal<bool> _showLoadStageDialog = new(false);
    private readonly Signal<bool> _openStageInNewTab = new(true);
    private readonly Signal<IReadOnlyList<string>> _availableStages = new([]);
    private StageEditorTab? _codeDocument;
    private CodeEditor? _stageCodeArea;

    // Hierarchy drag/context state. Rows are rebuilt from _uiRevision, so plain fields are enough.
    private readonly List<int> _hierDragPieceIds = [];
    private int _hierDragGroupId = -1;
    private bool _hierDragging;
    private float _hierDragStartX;
    private float _hierDragStartY;
    private HierarchyRowVm? _hierDropRow;
    private bool _hierDropAbove;
    private bool _contextMenuOpen;
    private HierarchyRowVm? _contextRow;
    private float _contextMenuX;
    private float _contextMenuY;

    private readonly Signal<string?> _openEditorMenu = new(null);
    private readonly Signal<bool> _showHotkeys = new(false);
    private bool _dismissedEditorOverlay;
    private readonly Dictionary<string, View> _editorMenuTriggers = new();

    private int _newStageSession;
    private bool _importingStageFile;
    private string _stageFileImportError = "";

    private readonly Signal<StagePieceInstance?> _paintTarget = new(null);

    private static readonly Styles PartTileStyle = Sx.Styles(
        position: Position.Relative,
        width: PartTileWidth,
        height: PartTileHeight,
        flexShrink: 0,
        flexDirection: FlexDirection.Column,
        alignItems: Align.Center,
        gapRow: 2,
        paddingTop: 4,
        paddingBottom: 2,
        paddingLeft: 3,
        paddingRight: 3,
        borderRadius: 4,
        overflow: Overflow.Hidden,
        backgroundColor: new Color(22, 42, 80, 120)
    );

    private readonly record struct PartKey(Rad3d Part, string? Label = null, string? Paint = null);

    private bool CommandMenuOpen
    {
        get
        {
            _ = _uiRevision.Value;

            return _openEditorMenu.Value is not null || _contextMenuOpen;
        }
    }

    private void DismissPropertyDropdowns()
    {
        if (GameSparker.UiRenderer?.ActiveRoot is { } root)
            Controls.DismissDropdowns(root, new Vector2(-1, -1));
    }

    private void Touch() => _uiRevision.Value = _uiRevision.Value + 1;

    private StageEditorTab? _renameStageTab;
    private string _renameStagePath = "";

    private bool EditorDialogOpen() => _showNewStageDialog
                                       || _showStageGeneration
                                       || _renameStageTab != null
                                       || _showMusicFolderWarning
                                       || _showLoadStageDialog.Value
                                       || _showExportDialog
                                       || _publish.IsOpen
                                       || _showExitWarningDialog
                                       || _showCloseTabWarningDialog
                                       || _showRenameGroupDialog
                                       || _showSavePrefabDialog
                                       || _showTestDriveSaveDialog
                                       || _stageCode.Value is not null;

    private bool EditorModalOpen() => EditorDialogOpen() || _contextMenuOpen || _openEditorMenu.Value is not null;

    private int SelectionStamp()
    {
        var tab = ActiveTab;

        return HashCode.Combine(tab?.ActivePieceId ?? -1, tab?.SelectedWallId ?? -1, tab?.SelectedPieceIds.Count ?? 0);
    }

    public override UiTheme UiTheme => UiThemes.Editor;

    public override Node? BuildUi() => Sx.View(
        style: () => Sx.Styles(width: 100.Percent(), height: 100.Percent(), flexDirection: FlexDirection.Column),
        onmount: view => view.MouseReleased = _ => CommitHierarchyDrag(),
        children:
        [
            Sx.View(
                name: () => "Stage editor workspace",
                style: () =>
                {
                    _ = _uiRevision.Value;

                    return Sx.Styles(
                        position: Position.Absolute,
                        left: 0,
                        top: 0,
                        right: 0,
                        bottom: 0,
                        zIndex: 1,
                        backgroundColor: HasActiveStage ? null : new Color(7, 14, 28),
                        pointerEvents: !EditorDialogOpen()
                    );
                },
                children:
                [
                    TopBar(),
                    TabStrip(),
                    EditorShow(
                        () => HasActiveStage,
                        () => new[]
                        {
                            LeftPanel(),
                            CenterViewport(),
                            RightPanel(),
                            BottomPanel(),
                            Sx.For<StagePieceInstance>(
                                () => _paintTarget.Value is { } target
                                      && ReferenceEquals(target, SelectedPiece())
                                      && target.PiecePlacement.Type != PiecePlacementType.Pile ? [target] : [],
                                (target, _) => PiecePaintWindow(target)
                            ),
                            RouteOrderBar(),
                            EditorShow(() => TerrainEditing && !_showHotkeys.Value, SculptPalette),
                            EditorShow(() => _showHotkeys.Value, HotkeysOverlay)
                        },
                        () =>
                        {
                            _viewportView = null;

                            return null;
                        }
                    )
                ]
            ),
            Dialogs(),
            MenuOverlay(),
            EditorShow(() => HasActiveStage, () => new[] { RectSelectionOverlay(), ContextMenuOverlay() })
        ]
    );


    private Node RevisionButton(Func<string> label, Action action)
        => CompactButton(Observe(label), action);

    private Func<T> Observe<T>(Func<T> read) => () =>
    {
        _ = _uiRevision.Value;

        return read();
    };

    private Node EditorText(Func<TextStyles>? style = null, Func<string?>? text = null, Func<Styles>? layout = null)
        => Sx.Text(
            style: style is null ? null : Observe(style),
            text: text is null ? null : Observe(text),
            layout: layout is null ? null : Observe(layout)
        );

    private Node EditorShow(Func<bool> when, Func<object?> then, Func<object?>? otherwise = null)
        => Sx.Show(Observe(when), then, otherwise);

    private Node EditorField(
        Func<string> value,
        Action<string> onChange,
        Func<string?>? placeholder = null,
        float minWidth = 160,
        Action? onSubmit = null
    )
        => Field(
            Observe(value),
            onChange,
            placeholder is null ? null : Observe(placeholder),
            minWidth,
            onSubmit
        );

    private Node EditorCheckbox(Func<bool> value, Action toggle, Func<string?>? label = null)
        => Controls.Checkbox(Observe(value), toggle, label);

    private string ShortName(string name, string? radName = null)
    {
        if (_onlinePartNames.TryGetValue(name, out var onlineName))
            return onlineName;

        if (!string.IsNullOrWhiteSpace(radName)
            && !string.Equals(radName, RadParser.DefaultName, StringComparison.OrdinalIgnoreCase))
            return radName;

        if (RadpackReader.IsArchiveId(name))
            return "part " + name[RadpackReader.ArchivePrefix.Length..][..8];

        var slash = name.LastIndexOf('/');

        return slash < 0 ? name : name[(slash + 1)..];
    }

    private Node TopBar()
        => Sx.View(
            name: () => "Stage editor menu bar",
            style: () => Sx.Styles(
                position: Position.Absolute,
                left: 0,
                right: 0,
                top: 0,
                height: MenuBarHeight,
                flexDirection: FlexDirection.Row,
                alignItems: Align.Center,
                gapColumn: 4,
                paddingLeft: 12,
                paddingRight: 12,
                backgroundColor: Bar,
                borderBottom: 1,
                borderColor: Border,
                zIndex: 20
            ),
            children:
            [
                EditorText(
                    style: () => Sx.TextStyles(
                        fontSize: 11,
                        fontFamily: FontFamily.Adventure,
                        fontStyle: FontStyle.Bold,
                        foregroundColor: Blue
                    ),
                    layout: () => Sx.Styles(marginRight: 16, flexShrink: 0),
                    text: () => "STAGE EDITOR"
                ),
                MenuTrigger("File"),
                EditorShow(
                    () => HasActiveStage,
                    () => new[]
                    {
                        MenuTrigger("Edit"),
                        MenuTrigger("View"),
                        Sx.View(style: () => Sx.Styles(width: 10, flexShrink: 0)),
                        ModeButton(
                            () => "3D SCENE",
                            () => ActiveTab?.ViewMode == StageEditorTab.ViewModeEnum.Scene,
                            () => SetViewMode(StageEditorTab.ViewModeEnum.Scene)
                        ),
                        ModeButton(
                            () => "TOP DOWN",
                            () => ActiveTab?.ViewMode == StageEditorTab.ViewModeEnum.TopDown,
                            () => SetViewMode(StageEditorTab.ViewModeEnum.TopDown)
                        ),
                        ModeButton(
                            () => ActiveTab?.TopDownOrtho == true ? "ORTHO" : "PERSPECTIVE",
                            () => ActiveTab?.TopDownOrtho == true,
                            () =>
                            {
                                if (ActiveTab is { } tab)
                                {
                                    tab.TopDownOrtho = !tab.TopDownOrtho;
                                    UpdateCameraPosition();
                                }

                                Touch();
                            }
                        )
                    }
                ),
                Sx.View(style: () => Sx.Styles(flexGrow: 1, pointerEvents: false)),
                EditorShow(
                    () => HasActiveStage,
                    () => ActionButton("CODE", OpenStageCode)
                ),
                EditorText(
                    style: () => Sx.TextStyles(fontSize: 10, foregroundColor: new Color(140, 166, 202)),
                    layout: () => Sx.Styles(flexShrink: 0),
                    text: () => ActiveTab is { Stage: { } stage } tab
                        ? $"{tab.ScenePieces.Count} pieces  /  {stage.Nlaps} laps" : "No document"
                )
            ]
        );

    private Node MenuTrigger(string label)
    {
        var trigger = Button.Create(
            label: () => label + " ▾",
            onPress: () =>
            {
                DismissPropertyDropdowns();
                _contextMenuOpen = false;
                _openEditorMenu.Value = _openEditorMenu.Value == label ? null : label;
                Touch();
            },
            active: () => _openEditorMenu.Value == label,
            variant: ButtonVariant.Ghost,
            size: ButtonSize.Sm,
            style: CompactStyle(minWidth: 56),
            textStyle: () => Sx.TextStyles(fontSize: 11, fontStyle: FontStyle.Bold)
        );
        trigger.Name = "Editor menu " + label;
        _editorMenuTriggers[label] = trigger;

        return trigger;
    }

    private Node ModeButton(Func<string> label, Func<bool> active, Action onPress)
        => CompactButton(
            label,
            onPress,
            Observe(active),
            textStyle: () => Sx.TextStyles(fontSize: 10, fontStyle: FontStyle.Bold),
            name: () => "Parts category " + label()
        );

    private Node MenuOverlay()
        => Sx.Show(
            when: () => _openEditorMenu.Value is not null,
            then: () => Sx.View(
                name: () => "Editor menu overlay",
                style: () => Sx.Styles(
                    position: Position.Absolute,
                    left: 0,
                    right: 0,
                    top: MenuBarHeight,
                    bottom: 0,
                    zIndex: 40
                ),
                onmousedown: e => { _dismissedEditorOverlay = true; _openEditorMenu.Value = null; e.StopPropagation(); },
                children: Sx.View(
                    name: () => "Editor menu popup",
                    style: () => Sx.Styles(
                        position: Position.Absolute,
                        left: _editorMenuTriggers[_openEditorMenu.Value!].LayoutBorderPosition.X / TheGraphics.G.Scale,
                        top: 0,
                        width: 220,
                        flexDirection: FlexDirection.Column,
                        paddingTop: 6,
                        paddingBottom: 6,
                        backgroundColor: new Color(12, 22, 42, 255),
                        borderTop: 1,
                        borderBottom: 1,
                        borderLeft: 1,
                        borderRight: 1,
                        borderColor: Border,
                        borderRadius: 6
                    ),
                    onmousedown: e => e.StopPropagation(),
                    children: Sx.For(
                        each: () => new[] { _openEditorMenu.Value! },
                        row: (menu, _) => Sx.View(
                            style: () => Sx.Styles(flexDirection: FlexDirection.Column),
                            children: menu switch
                    {
                        "File" => new object[]
                        {
                            MenuAction("New stage…", "", OpenNewStage),
                            MenuAction("Generate stage…", "", OpenStageGeneration),
                            MenuAction("Open stage…", "", OpenStagePicker),
                            EditorShow(
                                () => HasActiveStage,
                                () => new[]
                                {
                                    MenuAction("Save", "Ctrl+S", () => { if (HasActiveStage) SaveStage(); }),
                                    MenuAction(
                                        "Rename / move stage file…",
                                        "",
                                        () =>
                                        {
                                            if (ActiveTab is not { StageFileName: { } file } tab)
                                                return;

                                            _renameStagePath = file;
                                            _renameStageTab = tab;
                                            Touch();
                                        }
                                    ),
                                    MenuAction("Publish / export pack…", "", OpenStagePublishing),
                                    MenuAction(
                                        "Export top-down image…",
                                        "",
                                        () => { _exportResultMessage = ""; _showExportDialog = true; }
                                    ),
                                    EditorShow(
                                        () => GetLocalStageFile(ActiveTab) is not null,
                                        () => MenuAction("Delete local stage…", "", RequestDeleteStage)
                                    )
                                }
                            ),
                            MenuAction("Exit editor", "Esc", RequestExit)
                        },
                        "Edit" => new object[]
                        {
                            MenuAction("Undo", "Ctrl+Z", PerformUndo),
                            MenuAction("Redo", "Ctrl+Y", PerformRedo),
                            MenuAction("Delete selection", "Delete", DeleteSelection),
                            MenuAction("Group selection", "", CreateGroupFromSelection),
                            MenuAction("Copy selection as code", "Ctrl+Shift+C", CopySelectionAsCode),
                            MenuAction("Save selection as prefab…", "", OpenSavePrefab),
                            MenuAction("Set driving order…", "", BeginRouteOrder)
                        },
                        _ => new object[]
                        {
                            MenuAction(
                                _showHotkeys.Value ? "Hide Hotkeys" : "Show Hotkeys",
                                "",
                                () => _showHotkeys.Value = !_showHotkeys.Value
                            ),
                            MenuAction(_showAiPaths ? "Hide AI paths" : "Show AI paths", "", () => _showAiPaths = !_showAiPaths),
                            MenuAction(_preferences.ShowGizmo ? "Hide gizmo" : "Show gizmo", "H", ToggleGizmo),
                            MenuAction("Frame selection", "F", FrameSelection),
                            MenuAction("Go to start line", "Home", GoToStartLine),
                            MenuAction("Go to last checkpoint", "End", GoToLastCheckpoint)
                        }
                    }
                        )
                    )
                )
            )
        );

    private Node MenuAction(string label, string shortcut, Action action)
    {
        var hovered = new Signal<bool>(false);

        return KeyboardNavigation.Bind(
            Sx.View(
                name: () => "Editor menu item " + label,
                style: () => Sx.Styles(
                    flexDirection: FlexDirection.Row,
                    justifyContent: Justify.SpaceBetween,
                    paddingTop: 8,
                    paddingBottom: 8,
                    paddingLeft: 12,
                    paddingRight: 12,
                    backgroundColor: hovered.Value ? new Color(39, 66, 108) : new Color(0, 0, 0, 0)
                ),
                onmouseenter: _ => hovered.Value = true,
                onmouseleave: _ => hovered.Value = false,
                onmousedown: e =>
                {
                    if (e.Button != MouseButton.Primary)
                        return;
                    _dismissedEditorOverlay = true;
                    _openEditorMenu.Value = null;
                    action();
                    Touch();
                    e.StopPropagation();
                },
                children:
                [
                    EditorText(
                        style: () => Sx.TextStyles(fontSize: 11, foregroundColor: new Color(211, 228, 252)),
                        text: () => label
                    ),
                    EditorText(
                        style: () => Sx.TextStyles(fontSize: 10, foregroundColor: new Color(128, 155, 190)),
                        text: () => shortcut
                    )
                ]
            ),
            key =>
            {
                if (key is not (Key.Enter or Key.Space))
                    return false;
                _openEditorMenu.Value = null;
                action();
                Touch();

                return true;
            },
            focused => hovered.Value = focused
        );
    }

    private void OpenNewStage()
    {
        _newStageSession++;
        _newStageName = "";
        _stageFileImportError = "";
        _importingStageFile = false;
        _showNewStageDialog = true;
        Touch();
    }

    private void CloseNewStageDialog()
    {
        _showNewStageDialog = false;
        Touch();
    }

    private Node TabStrip()
        => KeyboardNavigation.Row(
            Sx.View(
                name: () => "Stage document tabs",
                style: () => Sx.Styles(
                    position: Position.Absolute,
                    pointerEvents: !CommandMenuOpen,
                    left: 0,
                    right: 0,
                    top: MenuBarHeight,
                    height: TabStripHeight,
                    flexDirection: FlexDirection.Row,
                    alignItems: Align.Stretch,
                    paddingLeft: 8,
                    backgroundColor: new Color(7, 14, 28),
                    borderBottom: 1,
                    borderColor: new Color(128, 170, 255, 45)
                ),
                children:
            [
                ScrollableDocumentTabs(Sx.For(each: Observe(() => _tabs.ToArray()), row: (tab, _) => TabChip(tab))),
                ActionButton("+", OpenNewStage)
            ]
            )
        );

    private Node TabChip(StageEditorTab tab) => DocumentTab(
        Observe(() => tab.TabName + (tab.IsDirty ? " •" : "")),
        Observe(() => ReferenceEquals(ActiveTab, tab)),
        () => SelectTab(_tabs.IndexOf(tab)),
        () => { CloseTab(_tabs.IndexOf(tab)); Touch(); }
    );

    private void SelectTab(int index)
    {
        if (index == _activeTabIndex || index < 0 || index >= _tabs.Count)
            return;

        CancelStartingGridDrag();
        _islandDrag = null;
        CancelPlacement();
        _middlePan = null;
        _isSwapMode = false;
        _activeTabIndex = index;
        StopMusicPreview(notify: false);
        UpdateCameraPosition();
        ApplyTabWorldValuesToWorld();
        RecreateEnvironment();
        RebuildAllWalls();
        RecreateScene();
        Touch();
    }

    private void RequestDeleteStage()
    {
        if (ActiveTab is not { } tab || GetLocalStageFile(tab) is not { } path)
            return;

        GameSparker.MessageWindow.ShowYesNo(
            "Delete local stage?",
            $"Permanently delete '{Path.GetFileName(path)}' from your local files? Unsaved edits will be lost.",
            result =>
            {
                if (result == MessageWindow.MessageResult.Yes)
                    DeleteLocalStage(tab, path);
            }
        );
    }

    private void RequestExit()
    {
        if (_tabs.Any(t => t.IsDirty))
            _showExitWarningDialog = true;
        else
            GameSparker.ReturnToMainMenu();
        Touch();
    }

    private Node LeftPanel()
        => Sx.View(
            style: () => Sx.Styles(
                position: Position.Absolute,
                pointerEvents: !CommandMenuOpen,
                left: 0,
                top: ChromeTop,
                bottom: BottomPanelHeight,
                width: HierarchyWidth,
                flexDirection: FlexDirection.Column,
                paddingTop: 8,
                paddingBottom: 8,
                paddingLeft: 8,
                paddingRight: 8,
                gapRow: 6,
                backgroundColor: Panel,
                borderRight: 1,
                borderColor: Border
            ),
            children:
            [
                Sx.View(
                    style: () => Sx.Styles(flexDirection: FlexDirection.Column, gapRow: 6, flexShrink: 0),
                    children:
                    [
                        EditorText(
                            style: () => Sx.TextStyles(
                                fontSize: 11,
                                fontStyle: FontStyle.Bold,
                                fontFamily: FontFamily.Adventure,
                                foregroundColor: Blue
                            ),
                            text: () => "Hierarchy"
                        ),
                        EditorField(
                            () => _hierarchySearch,
                            value => { _hierarchySearch = value; Touch(); },
                            () => "Search pieces"
                        )
                    ]
                ),
                Sx.View(
                    style: () => Sx.Styles(
                        flexDirection: FlexDirection.Column,
                        flexGrow: 1,
                        flexShrink: 1,
                        minHeight: 0,
                        overflow: Overflow.Scroll,
                        // Keep rows and their buttons out from under the scrollbar.
                        paddingRight: 8,
                        gapRow: 2
                    ),
                    children:
                    [
                        Sx.For(each: HierarchyRows, row: (row, _) => HierarchyRow(row)),
                        EditorShow(
                            when: () => !ActiveTabHasPieces(),
                            then: () => EditorText(
                                style: () => Sx.TextStyles(fontSize: 12, foregroundColor: new Color(255, 255, 255, 90)),
                                text: () => "No pieces yet."
                            )
                        )
                    ]
                ),
                EditorShow(
                    when: () =>
                    {
                        _ = _uiRevision.Value;

                        return ActiveTab is { } tab && tab.SelectedPieceIds.Count > 0;
                    },
                    then: () => ActionButton("+ GROUP FROM SELECTION", CreateGroupFromSelection)
                )
            ]
        );

    private enum HierarchyRowKind
    {
        Borders,
        Wall,
        TriggerHeader,
        DeathZone,
        CampSpot,
        Group,
        Ungrouped,
        Piece
    }

    private readonly record struct HierarchyRowVm(
        HierarchyRowKind Kind,
        string Label,
        int PieceId,
        int WallId,
        int GroupId,
        int GroupIndex,
        int DeathZoneId,
        EditorCampSpot? Camp = null
    );

    private IReadOnlyList<HierarchyRowVm> HierarchyRows()
    {
        _ = _uiRevision.Value;

        if (ActiveTab is not { } tab)
            return [];

        var query = _hierarchySearch.Trim();
        var rows = new List<HierarchyRowVm> { new(HierarchyRowKind.Borders, "STAGE BORDERS", -1, -1, -1, -1, -1) };

        foreach (var wall in tab.StageWalls)
        {
            if (Matches(wall.GetDisplayName(), query))
                rows.Add(
                    new HierarchyRowVm(HierarchyRowKind.Wall, $"{wall.GetDisplayName()} ({wall.Count})", -1, wall.Id, -1, -1, -1)
                );
        }

        if (tab.DeathZones.Count + tab.CampSpots.Count > 0)
        {
            rows.Add(
                new HierarchyRowVm(
                    HierarchyRowKind.TriggerHeader,
                    $"TRIGGERS ({tab.DeathZones.Count + tab.CampSpots.Count})",
                    -1,
                    -1,
                    -1,
                    -1,
                    -1
                )
            );

            foreach (var zone in tab.DeathZones)
            {
                var label = $"Death Zone ({zone.X},{zone.Z})";

                if (Matches(label, query) || Matches("Death Zone", query))
                    rows.Add(new HierarchyRowVm(HierarchyRowKind.DeathZone, label, -1, -1, -1, -1, zone.Id));
            }

            foreach (var camp in tab.CampSpots)
            {
                var label = $"Camp Spot {camp.Spot.Id} (gate {camp.Spot.Checkpoint})";

                if (Matches(label, query))
                    rows.Add(new HierarchyRowVm(HierarchyRowKind.CampSpot, label, -1, -1, -1, -1, -1, camp));
            }
        }

        var groupedIds = new HashSet<int>(tab.HierarchyGroups.SelectMany(g => g.PieceIds));
        var ungroupedSlot = tab.UngroupedOrderIndex >= 0
            ? Math.Clamp(tab.UngroupedOrderIndex, 0, tab.HierarchyGroups.Count)
            : tab.HierarchyGroups.Count;

        for (var index = 0; index <= tab.HierarchyGroups.Count; index++)
        {
            if (index == ungroupedSlot)
            {
                var ungrouped = tab.ScenePieces
                    .Where(p => !p.PiecePlacement.IsWall && !groupedIds.Contains(p.Id) && Matches(p, query))
                    .ToArray();
                rows.Add(new HierarchyRowVm(HierarchyRowKind.Ungrouped, $"UNGROUPED ({ungrouped.Length})", -1, -1, -1, -1, -1));
                rows.AddRange(ungrouped.Select(piece => PieceRow(piece, -1, -1)));
            }

            if (index == tab.HierarchyGroups.Count)
                break;

            var group = tab.HierarchyGroups.ByIndex(index);
            var members = group.PieceIds
                .Select(id => tab.ScenePieces.GetValueOrDefault(id))
                .Where(piece => piece is not null && Matches(piece, query))
                .ToArray();
            rows.Add(
                new HierarchyRowVm(
                    HierarchyRowKind.Group,
                    $"[G] {group.Name} ({group.PieceIds.Count})",
                    -1,
                    -1,
                    group.Id,
                    index,
                    -1
                )
            );
            rows.AddRange(members.Select(piece => PieceRow(piece!, group.Id, index)));
        }

        return rows;
    }

    private HierarchyRowVm PieceRow(StagePieceInstance piece, int groupId, int groupIndex)
    {
        var tag = piece.PiecePlacement.Type switch
        {
            PiecePlacementType.CheckPoint => " [Chk]",
            PiecePlacementType.FixHoop => " [Fix]",
            PiecePlacementType.Pile => " [Pile]",
            _ => " [Set]"
        };

        return new HierarchyRowVm(
            HierarchyRowKind.Piece,
            $"{ShortName(piece.Name, piece.Rad.Stats.Name)}{tag} (ID: {piece.Id})",
            piece.Id,
            -1,
            groupId,
            groupIndex,
            -1
        );
    }

    private static bool Matches(string text, string query)
        => query.Length == 0 || text.Contains(query, StringComparison.OrdinalIgnoreCase);

    private static bool Matches(StagePieceInstance piece, string query)
        => Matches(piece.Name, query);

    private bool ActiveTabHasPieces()
    {
        _ = _uiRevision.Value;

        return ActiveTab is { } tab
               && (tab.ScenePieces.Count > 0 || tab.StageWalls.Count > 0 || tab.DeathZones.Count > 0 || tab.CampSpots.Count > 0);
    }

    private Node HierarchyRow(HierarchyRowVm row)
    {
        if (row.Kind == HierarchyRowKind.Borders)
            return BordersHeader();

        var heading = row.Kind is HierarchyRowKind.Group or HierarchyRowKind.Ungrouped or HierarchyRowKind.TriggerHeader;
        var wall = row.Kind == HierarchyRowKind.Wall;
        var view = Sx.View(
            style: () =>
            {
                _ = _uiRevision.Value;
                var selected = IsRowSelected(row);
                var dropTarget = _hierDropRow == row;

                return Sx.Styles(
                    position: Position.Relative,
                    flexShrink: 0,
                    marginTop: heading ? 4 : 0,
                    paddingTop: 3,
                    paddingBottom: 3,
                    paddingLeft: heading ? 6 : 12,
                    paddingRight: 8,
                    borderRadius: 4,
                    // A band behind group headers: pieces must not read as siblings.
                    backgroundColor: selected ? new Color(55, 90, 150, 180)
                        : dropTarget ? new Color(55, 90, 150, ShowDropLine(row) ? 70 : 150)
                        : heading ? new Color(128, 170, 255, 24)
                        : new Color(0, 0, 0, 0)
                );
            },
            children:
            [
                EditorText(
                    style: () =>
                    {
                        _ = _uiRevision.Value;

                        return Sx.TextStyles(
                            fontSize: 10,
                            fontStyle: heading ? FontStyle.Bold : FontStyle.Plain,
                            foregroundColor: heading ? new Color(128, 170, 255)
                                : IsRowSelected(row) ? new Color(170, 210, 255)
                                : wall ? new Color(150, 185, 225)
                                : new Color(211, 228, 252)
                        );
                    },
                    text: () => row.Label
                ),
                DropIndicatorLine(row)
            ]
        );

        // The handlers need the row's own bounds to tell the insertion half.
        view.MousePressed = e => OnHierarchyRowPressed(row, e);
        view.MouseEntered = e => OnHierarchyRowHovered(row, e, view);
        view.MouseMoved = e => OnHierarchyRowHovered(row, e, view);

        return view;
    }

    /// <summary>An insertion line rather than a row highlight when the drop is an ordering change.</summary>
    private bool ShowDropLine(HierarchyRowVm row)
        => _hierDropRow == row && (row.Kind == HierarchyRowKind.Piece || _hierDragGroupId >= 0);

    private Node DropIndicatorLine(HierarchyRowVm row)
        => Sx.View(
            style: () =>
            {
                _ = _uiRevision.Value;
                var styles = Sx.Styles(
                    position: Position.Absolute,
                    left: 0,
                    right: 0,
                    height: 2,
                    backgroundColor: new Color(128, 200, 255),
                    borderRadius: 1,
                    pointerEvents: false,
                    display: ShowDropLine(row) ? Display.Flex : Display.None
                );

                // Top edge means "insert before", bottom edge means "insert after".
                if (_hierDropAbove)
                    styles.Top = 0;
                else
                    styles.Bottom = 0;

                return styles;
            }
        );

    private bool _pickingBorderModel;

    private void SetBorderModel(Rad3d? part)
    {
        CancelPlacement();

        if (ActiveTab is not { Stage: { } stage } tab || stage.StageLoader.BorderModel == part)
            return;

        PushUndoSnapshot();
        stage.StageLoader.BorderModel = part;
        tab.HasUnsavedChanges = true;
        RebuildAllWalls();
        Touch();
    }

    private Node BordersHeader()
        => Sx.View(
            style: () => Sx.Styles(
                flexDirection: FlexDirection.Column,
                gapRow: 3,
                paddingTop: 2,
                paddingBottom: 4,
                flexShrink: 0
            ),
            children:
            [
                EditorText(
                    style: () => Sx.TextStyles(
                        fontSize: 10,
                        fontStyle: FontStyle.Bold,
                        foregroundColor: new Color(
                            128,
                            170,
                            255
                        )
                    ),
                    text: () => "STAGE BORDERS"
                ),
                RevisionButton(
                    () => _pickingBorderModel ? "CANCEL WALL PICK" :
                        "WALL: " + Clip(ActiveTab?.Stage?.StageLoader.BorderModel?.FileName ?? "nfmm/thewall", 24),
                    () =>
                    {
                        var start = !_pickingBorderModel;
                        CancelPlacement();
                        _isSwapMode = false;
                        _pickingBorderModel = start;

                        if (start)
                        {
                            _paintTarget.Value = null;
                            SelectBottomTab(BottomTab.Parts);
                        }

                        Touch();
                    }
                ),
                EditorShow(
                    () => ActiveTab?.Stage?.StageLoader.BorderModel != null,
                    () => ActionButton("RESET WALL MODEL", () => SetBorderModel(null))
                ),
                PropertyCheckbox(
                    "Auto-update walls",
                    () => _autoUpdateWalls,
                    () => { _autoUpdateWalls = !_autoUpdateWalls; Touch(); }
                ),
                ActionButton(
                    "AUTO-GENERATE BORDERS",
                    () =>
                    {
                        if (!HasPlaceableStageGeometry())
                            return;
                        PushUndoSnapshot();
                        AutoGenerateStageBordersFromGeometry();
                        Touch();
                    }
                )
            ]
        );

    private bool IsRowSelected(HierarchyRowVm row)
    {
        if (ActiveTab is not { } tab)
            return false;

        return row.Kind switch
        {
            HierarchyRowKind.Wall => tab.SelectedWallId == row.WallId,
            HierarchyRowKind.Piece => tab.SelectedPieceIds.Contains(row.PieceId),
            HierarchyRowKind.DeathZone => tab.ActiveDeathZoneId == row.DeathZoneId,
            HierarchyRowKind.CampSpot => ReferenceEquals(tab.ActiveCampSpot, row.Camp),
            _ => false
        };
    }

    private void OnHierarchyRowPressed(HierarchyRowVm row, MouseEvent e)
    {
        if (ActiveTab is not { } tab)
            return;

        if (e.Button == MouseButton.Secondary)
        {
            OpenHierarchyContextMenu(row);
            e.StopPropagation();

            return;
        }

        if (e.Button != MouseButton.Primary)
            return;

        switch (row.Kind)
        {
            case HierarchyRowKind.Piece:
                tab.ActiveDeathZoneId = -1;

                // Pressing a row that is already part of a multi-selection drags the whole
                // selection; shift adds the visible range.
                if (e.ShiftKey)
                {
                    var visible = HierarchyRows().Where(r => r.Kind == HierarchyRowKind.Piece).Select(r => r.PieceId).ToList();
                    HierarchyOrder.AddRange(visible, tab.SelectedPieceIds, tab.ActivePieceId, row.PieceId);
                    tab.ActivePieceId = row.PieceId;
                    tab.SelectedWallId = -1;
                }
                else if (e.CtrlKey || !tab.SelectedPieceIds.Contains(row.PieceId) || tab.SelectedPieceIds.Count <= 1)
                    SelectHierarchyPiece(tab, row.PieceId, e.CtrlKey);
                else
                    tab.ActivePieceId = row.PieceId;

                _hierDragPieceIds.Clear();

                if (tab.SelectedPieceIds.Contains(row.PieceId))
                {
                    _hierDragPieceIds.AddRange(tab.SelectedPieceIds.OrderBy(id => tab.ScenePieces.FindIndex(p => p.Id == id)));
                }

                _hierDragStartX = e.Position.X;
                _hierDragStartY = e.Position.Y;

                break;
            case HierarchyRowKind.Group:
                tab.ActiveDeathZoneId = -1;
                SelectGroup(tab, row.GroupId);
                _hierDragGroupId = row.GroupId;
                _hierDragStartX = e.Position.X;
                _hierDragStartY = e.Position.Y;

                break;
            case HierarchyRowKind.Wall:
                tab.SelectedWallId = row.WallId;
                tab.ActivePieceId = -1;
                tab.SelectedPieceIds.Clear();
                tab.ActiveDeathZoneId = -1;

                break;
            case HierarchyRowKind.DeathZone:
                tab.ActiveDeathZoneId = row.DeathZoneId;
                tab.ActivePieceId = -1;
                tab.SelectedWallId = -1;
                tab.SelectedPieceIds.Clear();

                break;
            case HierarchyRowKind.CampSpot:
                tab.SelectCampSpot(row.Camp!);

                break;
        }

        Touch();
    }

    private static void SelectHierarchyPiece(StageEditorTab tab, int pieceId, bool ctrl)
    {
        if (ctrl)
        {
            if (!tab.SelectedPieceIds.Remove(pieceId))
                tab.SelectedPieceIds.Add(pieceId);
        }
        else
        {
            tab.SelectedPieceIds.Clear();
            tab.SelectedPieceIds.Add(pieceId);
        }

        // Ctrl-clicking a selected row unselects it; the primary piece must stay in the set.
        tab.ActivePieceId = tab.SelectedPieceIds.Contains(pieceId)
            ? pieceId
            : tab.SelectedPieceIds.Count > 0 ? tab.SelectedPieceIds.First() : -1;
        tab.SelectedWallId = -1;
        tab.ActiveDeathZoneId = -1;
    }

    private static void SelectGroup(StageEditorTab tab, int groupId)
    {
        if (tab.HierarchyGroups.GetValueOrDefault(groupId) is not { } group)
            return;

        tab.SelectedPieceIds.Clear();
        foreach (var id in group.PieceIds)
            tab.SelectedPieceIds.Add(id);

        tab.ActivePieceId = group.PieceIds.Count > 0 ? group.PieceIds[^1] : -1;
        tab.SelectedWallId = -1;
        tab.ActiveDeathZoneId = -1;
    }

    /// <summary>Hover only counts as a drop target once the pressed row has actually moved.</summary>
    private void OnHierarchyRowHovered(HierarchyRowVm row, MouseMoveEvent e, Component rowView)
    {
        if (_hierDragPieceIds.Count == 0 && _hierDragGroupId < 0)
            return;

        if (!_hierDragging)
        {
            if (Math.Abs(e.Position.X - _hierDragStartX) < 4 && Math.Abs(e.Position.Y - _hierDragStartY) < 4)
                return;
            _hierDragging = true;
        }

        if (!IsValidHierarchyDrop(row))
        {
            if (_hierDropRow is null)
                return;

            _hierDropRow = null;
            Touch();

            return;
        }

        // Top or bottom half decides insert-before vs insert-after.
        var above = e.Position.Y < rowView.LayoutBorderPosition.Y + (rowView.LayoutBorderSize.Y / 2f);

        if (_hierDropRow == row && _hierDropAbove == above)
            return;

        _hierDropRow = row;
        _hierDropAbove = above;
        Touch();
    }

    private bool IsValidHierarchyDrop(HierarchyRowVm row)
    {
        if (_hierDragGroupId >= 0)
            return row.Kind == HierarchyRowKind.Group;

        return row.Kind is HierarchyRowKind.Piece or HierarchyRowKind.Group or HierarchyRowKind.Ungrouped;
    }

    private void CommitHierarchyDrag()
    {
        var target = _hierDropRow;
        var pieceIds = _hierDragPieceIds.ToArray();
        var groupId = _hierDragGroupId;
        var dragging = _hierDragging;
        var dropAbove = _hierDropAbove;

        _hierDragPieceIds.Clear();
        _hierDragGroupId = -1;
        _hierDragging = false;
        _hierDropRow = null;
        _hierDropAbove = false;

        if (!dragging || target is not { } destination || ActiveTab is not { } tab)
        {
            if (dragging)
                Touch();

            return;
        }

        if (pieceIds.Length > 0)
        {
            if (destination.Kind == HierarchyRowKind.Piece)
            {
                if (pieceIds.Contains(destination.PieceId))
                {
                    Touch();

                    return;
                }

                PushUndoSnapshot();
                ReorderPieces(pieceIds, destination.PieceId, after: !dropAbove);
                tab.HasUnsavedChanges = true;
            }
            else if (destination.Kind is HierarchyRowKind.Group or HierarchyRowKind.Ungrouped)
            {
                MovePiecesToGroup(
                    pieceIds,
                    destination.Kind == HierarchyRowKind.Group ? destination.GroupId : -1
                );
            }
        }
        else if (groupId >= 0 && destination.Kind == HierarchyRowKind.Group)
        {
            // ReorderGroup inserts before the given index; +1 makes a bottom-half drop land after.
            ReorderGroup(groupId, destination.GroupIndex + (dropAbove ? 0 : 1));
        }

        Touch();
    }

    private static int HierarchyGroupIndex(StageEditorTab tab, int groupId)
    {
        for (var i = 0; i < tab.HierarchyGroups.Count; i++)
            if (tab.HierarchyGroups.ByIndex(i).Id == groupId)
                return i;

        return -1;
    }

    private void ReorderGroup(int groupId, int targetIndex)
    {
        if (ActiveTab is not { } tab)
            return;

        var from = HierarchyGroupIndex(tab, groupId);

        if (from < 0 || from == targetIndex)
            return;

        PushUndoSnapshot();
        var group = tab.HierarchyGroups.ByIndex(from);
        tab.HierarchyGroups.RemoveAt(from);
        var insert = targetIndex > from ? targetIndex - 1 : targetIndex;
        tab.HierarchyGroups.Insert(Math.Clamp(insert, 0, tab.HierarchyGroups.Count), group);
        if (tab.UngroupedOrderIndex >= 0)
            tab.UngroupedOrderIndex = Math.Clamp(tab.UngroupedOrderIndex, 0, tab.HierarchyGroups.Count);
        ReorderScenePiecesForGroupOrder();
        tab.HasUnsavedChanges = true;
    }

    private void CreateGroupFromSelection()
    {
        if (ActiveTab is not { } tab)
            return;

        PushUndoSnapshot();
        var group = new HierarchyGroup { Id = tab.GetNextGroupId(), Name = "Group" };

        foreach (var id in tab.SelectedPieceIds)
        {
            foreach (var existing in tab.HierarchyGroups)
                existing.PieceIds.Remove(id);
            group.PieceIds.Add(id);
        }

        tab.HierarchyGroups.Add(group);
        tab.HasUnsavedChanges = true;

        _groupContextMenuGroupId = group.Id;
        _renameGroupBuffer = group.Name;
        _showRenameGroupDialog = true;
        Touch();
    }

    private readonly record struct MenuRowVm(string Label, string Command, int PieceId, int GroupId);

    private IReadOnlyList<MenuRowVm> ContextMenuRows()
    {
        _ = _uiRevision.Value;

        if (_contextRow is not { } row || ActiveTab is not { } tab)
            return [];

        var rows = new List<MenuRowVm>();

        switch (row.Kind)
        {
            case HierarchyRowKind.Piece:
                rows.Add(new MenuRowVm("FIND IN CODE", "findcode", row.PieceId, -1));
                if (row.GroupId >= 0)
                    rows.Add(new MenuRowVm("REMOVE FROM GROUP", "ungroup", row.PieceId, -1));
                foreach (var group in tab.HierarchyGroups)
                    if (group.Id != row.GroupId)
                        rows.Add(new MenuRowVm($"MOVE TO {group.Name}", "move", row.PieceId, group.Id));

                break;
            case HierarchyRowKind.Group:
                rows.Add(new MenuRowVm("RENAME…", "rename", -1, row.GroupId));
                rows.Add(new MenuRowVm("SELECT ALL IN GROUP", "selectall", -1, row.GroupId));
                rows.Add(new MenuRowVm("DELETE GROUP (KEEP PIECES)", "delete", -1, row.GroupId));

                break;
            case HierarchyRowKind.DeathZone:
                rows.Add(new MenuRowVm("DELETE DEATH ZONE", "deletezone", -1, row.DeathZoneId));

                break;
            case HierarchyRowKind.CampSpot:
                rows.Add(new MenuRowVm("DELETE CAMP SPOT", "deletecamp", -1, tab.CampSpots.IndexOf(row.Camp!)));

                break;
        }

        return rows;
    }

    private Node ContextMenuItem(MenuRowVm row)
    {
        var hovered = new Signal<bool>(false);

        return Sx.View(
            name: () => $"Hierarchy menu item {row.Label}",
            style: () => Sx.Styles(
                paddingTop: 5,
                paddingBottom: 5,
                paddingLeft: 10,
                paddingRight: 10,
                backgroundColor: hovered.Value ? new Color(22, 42, 80, 220) : new Color(0, 0, 0, 0)
            ),
            onmouseenter: _ => hovered.Value = true,
            onmouseleave: _ => hovered.Value = false,
            onmousedown: e =>
            {
                if (e.Button != MouseButton.Primary)
                    return;
                _dismissedEditorOverlay = true;
                RunMenuCommand(row);
                e.StopPropagation();
            },
            children: EditorText(
                style: () => Sx.TextStyles(fontSize: 12, foregroundColor: new Color(185, 211, 255)),
                text: () => row.Label
            )
        );
    }

    private void RunMenuCommand(MenuRowVm row)
    {
        CloseHierarchyContextMenu();

        if (ActiveTab is not { } tab)
            return;

        switch (row.Command)
        {
            case "ungroup":
            case "move":
                // Acts on the whole selection when the clicked row is part of one.
                MovePiecesToGroup(
                    tab.SelectedPieceIds.Contains(row.PieceId) && tab.SelectedPieceIds.Count > 1
                        ? tab.SelectedPieceIds.ToArray()
                        : [row.PieceId],
                    row.Command == "ungroup" ? -1 : row.GroupId
                );

                break;
            case "selectall":
                SelectGroup(tab, row.GroupId);

                break;
            case "findcode":
                if (tab.ScenePieces.GetValueOrDefault(row.PieceId) is { } piece)
                    FindInCode(piece);

                break;
            case "rename":
                _groupContextMenuGroupId = row.GroupId;
                _renameGroupBuffer = tab.HierarchyGroups.GetValueOrDefault(row.GroupId)?.Name ?? "";
                _showRenameGroupDialog = true;

                break;
            case "delete":
                PushUndoSnapshot();
                tab.HierarchyGroups.RemoveAll(g => g.Id == row.GroupId);
                if (tab.UngroupedOrderIndex >= 0)
                    tab.UngroupedOrderIndex = Math.Clamp(tab.UngroupedOrderIndex, 0, tab.HierarchyGroups.Count);
                tab.HasUnsavedChanges = true;

                break;
            case "deletecamp":
                if (row.GroupId >= 0 && row.GroupId < tab.CampSpots.Count)
                    DeleteCampSpot(tab.CampSpots[row.GroupId]);

                break;
            case "deletezone":
                PushUndoSnapshot();
                tab.DeathZones.RemoveAll(zone => zone.Id == row.GroupId);
                if (tab.ActiveDeathZoneId == row.GroupId)
                    tab.ActiveDeathZoneId = -1;
                SyncTriggers();

                break;
        }

        Touch();
    }

    private void OpenHierarchyContextMenu(HierarchyRowVm row)
    {
        DismissPropertyDropdowns();
        _openEditorMenu.Value = null;

        if (row.Kind is not (HierarchyRowKind.Piece or HierarchyRowKind.Group))
            return;

        _contextRow = row;
        _contextMenuOpen = true;
        _contextMenuX = _mouseX;
        _contextMenuY = _mouseY;
        Touch();
    }

    private void CloseHierarchyContextMenu()
    {
        _contextMenuOpen = false;
        _contextRow = null;
    }

    private Node ContextMenuOverlay()
        => Sx.View(
            name: () => "Hierarchy context overlay",
            style: () =>
            {
                _ = _uiRevision.Value;

                return Sx.Styles(
                    position: Position.Absolute,
                    left: 0,
                    top: 0,
                    right: 0,
                    bottom: 0,
                    display: _contextMenuOpen ? Display.Flex : Display.None,
                    zIndex: 50
                );
            },
            onmousedown: e =>
            {
                if (!_contextMenuOpen)
                    return;
                _dismissedEditorOverlay = true;
                CloseHierarchyContextMenu();
                Touch();
                e.StopPropagation();
            },
            children: Sx.View(
                style: () =>
                {
                    // The menu is placed from mouse pixels, so convert into the scaled unit space.
                    var scale = Math.Max(TheGraphics.G.Scale, 0.01f);
                    var maxLeft = GameSparker.Game.Window.Width / scale - 218;
                    var maxTop = GameSparker.Game.Window.Height / scale - 40;

                    return Sx.Styles(
                        position: Position.Absolute,
                        left: Math.Clamp(_contextMenuX / scale, 0, Math.Max(0, maxLeft)),
                        top: Math.Clamp(_contextMenuY / scale, 0, Math.Max(0, maxTop)),
                        width: 210,
                        flexDirection: FlexDirection.Column,
                        paddingTop: 4,
                        paddingBottom: 4,
                        backgroundColor: new Color(12, 22, 42, 255),
                        borderTop: 1,
                        borderBottom: 1,
                        borderLeft: 1,
                        borderRight: 1,
                        borderColor: Border,
                        borderRadius: 6,
                        zIndex: 20
                    );
                },
                onmousedown: e => e.StopPropagation(),
                children: [Sx.For(each: ContextMenuRows, row: (row, _) => ContextMenuItem(row))]
            )
        );

    private Node CenterViewport()
    {
        var surface = Sx.View(
            name: () => "Stage viewport",
            style: () => Sx.Styles(
                position: Position.Absolute,
                left: HierarchyWidth,
                right: InspectorWidth,
                top: ChromeTop,
                bottom: BottomPanelHeight,
                pointerEvents: false
            ),
            children:
            [
                EditorText(
                    style: () => Sx.TextStyles(fontSize: 10, foregroundColor: new Color(255, 255, 255, 140)),
                    layout: () => Sx.Styles(position: Position.Absolute, top: 8, left: 12),
                    text: StatusText
                ),
                EditorShow(() => _showAiPaths, AiPathLegend)
            ]
        );
        _viewportView = surface;

        return surface;
    }

    private Node HotkeysOverlay()
        => Sx.View(
            name: () => "Stage editor hotkeys overlay",
            style: () => Sx.Styles(
                position: Position.Absolute,
                top: ChromeTop + 12,
                right: InspectorWidth + 12,
                height: 360,
                width: 330,
                flexDirection: FlexDirection.Column,
                backgroundColor: new Color(8, 16, 32, 248),
                borderTop: 1,
                borderBottom: 1,
                borderLeft: 1,
                borderRight: 1,
                borderColor: Border,
                borderRadius: 8
            ),
            children:
            [
                Sx.View(
                    style: () => Sx.Styles(
                        flexDirection: FlexDirection.Row,
                        alignItems: Align.Center,
                        paddingTop: 10,
                        paddingBottom: 10,
                        paddingLeft: 14,
                        paddingRight: 14,
                        flexShrink: 0,
                        backgroundColor: new Color(22, 42, 80, 190),
                        borderBottom: 1,
                        borderColor: Border
                    ),
                    children:
                    [
                        EditorText(
                            style: () => Sx.TextStyles(
                                fontSize: 13,
                                fontFamily: FontFamily.Adventure,
                                fontStyle: FontStyle.Bold,
                                foregroundColor: TextBlue
                            ),
                            text: () => ActiveTab?.ViewMode == StageEditorTab.ViewModeEnum.TopDown
                                ? "TOP-DOWN VIEW HOTKEYS"
                                : "3D VIEW HOTKEYS"
                        ),
                        Sx.View(style: () => Sx.Styles(flexGrow: 1)),
                        CompactButton(
                            () => "×",
                            () => _showHotkeys.Value = false,
                            style: () => Sx.Styles(
                                width: 24,
                                height: 24,
                                minWidth: 24,
                                minHeight: 24,
                                paddingTop: 0,
                                paddingBottom: 0,
                                paddingLeft: 0,
                                paddingRight: 0,
                                flexShrink: 0
                            ),
                            textStyle: () => Sx.TextStyles(fontSize: 14, foregroundColor: TextBlue),
                            name: () => "Stage editor hide hotkeys"
                        )
                    ]
                ),
                HotkeysScrollContent()
            ]
        );

    private Node HotkeysScrollContent()
    {
        var scroll = new ScrollView
        {
            Name = "Stage editor hotkeys scroll",
            Styles = Sx.Styles(
                flexGrow: 1,
                flexShrink: 1,
                minHeight: 0,
                flexDirection: FlexDirection.Column,
                overflow: Overflow.Scroll,
                paddingTop: 10,
                paddingBottom: 10,
                paddingLeft: 12,
                paddingRight: 12
            )
        };
        scroll.AddChild(
            Sx.View(
                style: () => Sx.Styles(
                    width: 100.Percent(),
                    flexShrink: 0,
                    flexDirection: FlexDirection.Column,
                    gapRow: 8
                ),
                children:
            [
                EditorShow(
                    () => ActiveTab?.ViewMode == StageEditorTab.ViewModeEnum.TopDown,
                    () => HotkeySections(topDown: true),
                    () => HotkeySections(topDown: false)
                )
            ]
            )
        );

        return scroll;
    }

    private Node HotkeySections(bool topDown)
        => Sx.View(
            style: () => Sx.Styles(
                width: 100.Percent(),
                flexDirection: FlexDirection.Column,
                gapRow: 8
            ),
            children: topDown
                ?
                [
                    HotkeySection(
                        "CAMERA",
                        [
                            ("W A S D", "Pan"),
                            ("Shift + W A S D", "Pan 3× faster"),
                            ("Middle mouse drag", "Pan"),
                            ("Mouse wheel", "Zoom in / out"),
                            ("Shift + mouse wheel", "Zoom 3× faster"),
                            ..NavigationHotkeys
                        ]
                    ),
                    SharedSelectionHotkeys(),
                    SharedEditHotkeys(),
                    SharedPlacementHotkeys()
                ]
                :
                [
                    HotkeySection(
                        "CAMERA",
                        [
                            ("W A S D", "Move"),
                            ("Shift + W A S D", "Move 3× faster"),
                            ("Space / Q", "Move up / down"),
                            ("Right mouse drag", "Look around"),
                            ("Mouse wheel", "Move closer / farther"),
                            ("Shift + mouse wheel", "Move 3× faster"),
                            ..NavigationHotkeys
                        ]
                    ),
                    SharedSelectionHotkeys(),
                    SharedEditHotkeys(),
                    SharedPlacementHotkeys()
                ]
        );

    private static readonly (string Key, string Action)[] NavigationHotkeys =
    [
        ("F", "Frame selection / whole stage"),
        ("Home", "Go to start line"),
        ("End", "Go to last checkpoint")
    ];

    private Node SharedSelectionHotkeys()
        => HotkeySection(
            "SELECTION",
            [
                ("Left mouse", "Select / box select"),
                ("Ctrl + left mouse", "Toggle selection"),
                ("Shift + box select", "Add to selection"),
                ("H", "Show / hide gizmo"),
                ("Drag gizmo", "Move / rotate selection"),
                ("Shift + gizmo", "Snap rotate 15° / toggle grid")
            ]
        );

    private Node SharedEditHotkeys()
        => HotkeySection(
            "EDIT",
            [
                ("Ctrl + C", "Copy selection"),
                ("Ctrl + V", "Carry a copy"),
                ("Ctrl + Shift + V", "Paste in place"),
                ("Ctrl + Shift + C", "Copy selection as code"),
                ("Shift + LMB", "Add hierarchy range to selection"),
                ("Ctrl + Z", "Undo"),
                ("Ctrl + Y / Ctrl + Shift + Z", "Redo"),
                ("Delete", "Delete selection"),
                ("Ctrl + S", "Save stage")
            ]
        );

    private Node SharedPlacementHotkeys()
        => HotkeySection(
            "PLACEMENT",
            [
                ("Left mouse", "Place part"),
                ("Q / E", "Rotate −45° / +45°"),
                ("Middle mouse", "Rotate +90°"),
                ("Ctrl + mouse wheel", "Rotate 15°"),
                ("Shift + mouse wheel", "Adjust height"),
                ("R", "Reset rotation"),
                ("G", "Toggle grid snap"),
                ("Esc / right-click", "Cancel placement"),
                ("Esc", "Exit editor when idle")
            ]
        );

    private Node HotkeySection(string title, (string Key, string Action)[] rows)
        => Sx.View(
            style: () => Sx.Styles(
                width: 100.Percent(),
                flexShrink: 0,
                flexDirection: FlexDirection.Column,
                gapRow: 3,
                paddingTop: 7,
                paddingBottom: 7,
                paddingLeft: 8,
                paddingRight: 8,
                backgroundColor: new Color(255, 255, 255, 9),
                borderRadius: 4
            ),
            children:
            [
                EditorText(
                    style: () => Sx.TextStyles(
                        fontSize: 9,
                        fontStyle: FontStyle.Bold,
                        foregroundColor: Blue
                    ),
                    text: () => title
                ),
                Sx.For(
                    each: () => rows,
                    row: (row, _) => HotkeyRow(row.Key, row.Action)
                )
            ]
        );

    private static Node HotkeyRow(string key, string action)
        => Sx.View(
            style: () => Sx.Styles(
                width: 100.Percent(),
                flexShrink: 0,
                flexDirection: FlexDirection.Row,
                alignItems: Align.Center,
                gapColumn: 8
            ),
            children:
            [
                Sx.Text(
                    style: () => Sx.TextStyles(
                        fontSize: 10,
                        fontStyle: FontStyle.Bold,
                        foregroundColor: TextBlue
                    ),
                    layout: () => Sx.Styles(
                        width: 142,
                        flexShrink: 0,
                        paddingTop: 3,
                        paddingBottom: 3,
                        paddingLeft: 5,
                        paddingRight: 5,
                        backgroundColor: new Color(22, 42, 80, 180),
                        borderRadius: 3
                    ),
                    text: () => key
                ),
                Sx.Text(
                    style: () => Sx.TextStyles(fontSize: 10, foregroundColor: new Color(210, 220, 235)),
                    layout: () => Sx.Styles(flexGrow: 1, minWidth: 0),
                    text: () => action
                )
            ]
        );

    private void SetViewMode(StageEditorTab.ViewModeEnum mode)
    {
        if (ActiveTab is not { } tab || tab.ViewMode == mode)
            return;
        tab.ViewMode = mode;
        UpdateCameraPosition();
        Touch();
    }

    private string StatusText()
    {
        _ = _uiRevision.Value;

        if (ActiveTab is not { })
            return "";

        var snap = _snapEnabled ? "Snap: ON" : "Snap: OFF";
        var grid = _gridSnapEnabled ? $"Grid: {_gridSnapSize:0}" : "Grid: OFF";
        var gizmo = _preferences.ShowGizmo ? "Gizmo: ON" : "Gizmo: OFF";
        var placement = _pickingBorderModel
            ? "  ·  Pick a border wall model from Parts  [Esc] cancel"
            : PendingPart is not null
            ? $"  ·  Placing {ShortName(PendingPart!.FileName, PendingPart!.Stats.Name)}  [Q/E] rotate  [LMB] place  [Esc] cancel"
            : _carried is { } carried
                ? $"  ·  Placing {carried.Pieces.Length} {(carried.Pieces.Length == 1 ? "piece" : "pieces")}  [Q/E] rotate  [LMB] place  [Esc] cancel"
            : _pickingMirrorPoint
                ? "  ·  Click a piece to mirror around it  [Esc] cancel"
            : _routeOrder is not null
                ? "  ·  Click pieces in driving order  [Backspace] undo last  [Enter] apply  [Esc] cancel"
            : _pendingSpecialPlacement == SpecialPlacementKind.DeathZone
                ? "  ·  Placing Death Zone  [LMB] place  [Esc] cancel"
                : _pendingSpecialPlacement == SpecialPlacementKind.CampSpot
                ? "  ·  Placing Camp Spot: where the opponent waits  [LMB] place  [Esc] cancel"
                : _pendingSpecialPlacement == SpecialPlacementKind.CampArea
                ? "  ·  Placing Camp Spot: area the player springs it from  [LMB] place  [Esc] keep here"
                : _pendingSpecialPlacement == SpecialPlacementKind.Pile
                    ? "  ·  Placing Pile  [LMB] place  [Esc] cancel"
                    : "";
        var cursor = _cursorPosition.Value;

        var island = _bottomTab == BottomTab.Ground && ActiveTab.Stage?.StageLoader.FlatIsland == true
            ? $"  ·  Island {IslandIndex(ActiveTab) + 1} (cyan outline)" : "";

        return $"Cursor {cursor.X},{cursor.Y}  ·  {ActiveTab.ViewMode}  ·  {snap}  ·  {grid}  ·  {gizmo}{placement}{island}";
    }

    private Node RightPanel()
        => Sx.View(
            style: () => Sx.Styles(
                position: Position.Absolute,
                pointerEvents: !CommandMenuOpen,
                right: 0,
                top: ChromeTop,
                bottom: BottomPanelHeight,
                width: InspectorWidth,
                flexDirection: FlexDirection.Column,
                paddingTop: 8,
                paddingBottom: 8,
                paddingLeft: 10,
                paddingRight: 10,
                gapRow: 6,
                backgroundColor: Panel,
                borderLeft: 1,
                borderColor: Border
            ),
            children:
            [
                EditorText(
                    style: () => Sx.TextStyles(
                        fontSize: 11,
                        fontStyle: FontStyle.Bold,
                        fontFamily: FontFamily.Adventure,
                        foregroundColor: Blue
                    ),
                    text: () => "Inspector"
                ),
                Sx.View(
                    style: () => Sx.Styles(
                        flexGrow: 1,
                        flexShrink: 1,
                        overflow: Overflow.Scroll,
                        flexDirection: FlexDirection.Column,
                        paddingRight: 8,
                        gapRow: 6
                    ),
                    children: Sx.For(
                        each: () => SelectedPiece() is { } piece ? new object[] { piece }
                            : SelectedDeathZone() is { } zone ? new object[] { zone }
                            : SelectedCampSpot() is { } camp ? new object[] { camp }
                            : SelectedWall() is { } wall ? new object[] { wall } : [],
                        row: (selected, _) => selected switch
                        {
                            StagePieceInstance => PieceInspector(),
                            EditorDeathZone => DeathZoneInspector(),
                            EditorCampSpot camp => CampSpotInspector(camp),
                            _ => WallInspector()
                        }
                    )
                )
            ]
        );

    private StagePieceInstance? SelectedPiece()
    {
        _ = _uiRevision.Value;

        return ActiveTab is { } tab && tab.ActivePieceId >= 0 ? tab.ScenePieces.GetValueOrDefault(tab.ActivePieceId) : null;
    }

    private EditorStageWall? SelectedWall()
    {
        _ = _uiRevision.Value;

        return ActiveTab is { } tab && tab.SelectedWallId >= 0 ? tab.StageWalls.GetValueOrDefault(tab.SelectedWallId) : null;
    }

    private EditorDeathZone? SelectedDeathZone()
    {
        _ = _uiRevision.Value;

        return ActiveTab is { } tab && tab.ActiveDeathZoneId >= 0
            ? tab.DeathZones.FirstOrDefault(zone => zone.Id == tab.ActiveDeathZoneId)
            : null;
    }

    private Node PieceInspector()
    {
        var piece = SelectedPiece()!;

        return Sx.View(
            style: () => Sx.Styles(flexDirection: FlexDirection.Column, gapRow: 4, flexShrink: 0),
            children:
            [
                EditorText(
                    style: () => Sx.TextStyles(
                        fontSize: 12,
                        fontStyle: FontStyle.Bold,
                        foregroundColor: new Color(
                            170,
                            255,
                            170
                        )
                    ),
                    text: () =>
                    {
                        _ = _uiRevision.Value;
                        var name = piece.PiecePlacement.Type == PiecePlacementType.Pile
                            ? "Procedural pile" : ShortName(piece.Name, piece.Rad.Stats.Name);
                        var count = ActiveTab?.SelectedPieceIds.Count ?? 0;

                        return count > 1 ? $"{count} selected · {name}" : name;
                    }
                ),
                TransformField(piece, "X", GizmoAxis.X, () => (float)piece.Position.X),
                TransformField(piece, "Y", GizmoAxis.Y, () => (float)piece.Position.Y - 250, "(0 = ground)"),
                TransformField(piece, "Z", GizmoAxis.Z, () => (float)piece.Position.Z),
                TransformField(piece, "Yaw", GizmoAxis.RotY, () => (float)piece.Rotation.Yaw.Degrees),
                EditorShow(
                    () => ActiveTab is { } tab && PieceGizmoFrame(tab).HasValue,
                    () => Sx.View(
                        style: () => Sx.Styles(flexDirection: FlexDirection.Column, gapRow: 4, flexShrink: 0),
                        children:
                        [
                            TransformField(piece, "Pitch", GizmoAxis.RotX, () => (float)piece.Rotation.Pitch.Degrees),
                            TransformField(piece, "Roll", GizmoAxis.RotZ, () => (float)piece.Rotation.Roll.Degrees),
                            TransformField(piece, "Scale", GizmoAxis.Scale, () => piece.PiecePlacement.Scale),
                            ActionButton("SNAP TO NEAREST", SnapSelection)
                        ]
                    )
                ),
                EditorShow(
                    () => piece.PiecePlacement.Type == PiecePlacementType.Pile,
                    () => PileInspectorFields(piece)
                ),
                EditorShow(
                    () => piece.PiecePlacement.Type != PiecePlacementType.Pile,
                    () => Sx.View(
                        style: () => Sx.Styles(flexDirection: FlexDirection.Column, gapRow: 4, flexShrink: 0),
                        children:
                        [
                            EditorText(
                                style: () => Sx.TextStyles(
                                    fontSize: 10,
                                    foregroundColor: new Color(255, 255, 255, 110)
                                ),
                                text: () => "Type"
                            ),
                            Controls.Dropdown(
                                options: () => ["Object", "Checkpoint", "Fix Hoop"],
                                value: Observe(() => (int)piece.PiecePlacement.Type),
                                onSelect: index =>
                                {
                                    EditPieceProperties(piece, current =>
                                        current.Type == PiecePlacementType.Pile || (int)current.Type == index
                                            ? current
                                            : current with { Type = (PiecePlacementType)index, TriggerBounds = null });
                                },
                                width: 210,
                                compact: true,
                                name: "Inspector piece type",
                                compactOptions: true
                            )
                        ]
                    )
                ),
                EditorShow(
                    () => CanEditAiTag(piece),
                    () => AiTagInspector(piece)
                ),
                EditorShow(
                    () => piece.PiecePlacement.HasTrigger,
                    () => TriggerBoundsInspector(piece)
                ),
                EditorShow(
                    () => DetailPieces(piece).Any(),
                    () => EditorCheckbox(
                        () => DetailPieces(piece).All(p => !p.Rad.DetailHidden),
                        () => ToggleDetail(piece),
                        () => "Show markings and lights"
                    )
                ),
                RevisionButton(
                    () => ActiveTab?.SelectedPieceIds.Count > 1 ? "DELETE ALL SELECTED" : "DELETE PIECE",
                    DeleteSelection
                ),
                ActionButton("FIND IN CODE", () => FindInCode(piece)),
                EditorShow(CanSavePrefab, () => ActionButton("SAVE AS PREFAB…", OpenSavePrefab)),
                EditorShow(
                    () => piece.PiecePlacement.Type != PiecePlacementType.Pile,
                    () => Sx.View(
                        style: () => Sx.Styles(flexDirection: FlexDirection.Column, gapRow: 4, flexShrink: 0),
                        children: [
                            RevisionButton(
                                () => "SELECT ALL OF SAME MODEL",
                                () =>
                                {
                                    if (ActiveTab is not { } tab)
                                        return;
                                    tab.SelectedPieceIds.Clear();
                                    foreach (var other in tab.ScenePieces)
                                        if (SamePart(piece, other))
                                            tab.SelectedPieceIds.Add(other.Id);
                                    Touch();
                                }
                            ),
                            RevisionButton(
                                () => _isSwapMode ? "CANCEL SWAP" : "SWAP PIECE…",
                                () =>
                                {
                                    _isSwapMode = !_isSwapMode;
                                    CancelPlacement();

                                    if (_isSwapMode)
                                    {
                                        _paintTarget.Value = null;
                                        SelectBottomTab(BottomTab.Parts);
                                    }

                                    Touch();
                                }
                            ),
                            RevisionButton(
                                () => ReferenceEquals(_paintTarget.Value, piece) ? "HIDE PIECE COLORS" : "PIECE COLORS…",
                                () => _paintTarget.Value = ReferenceEquals(_paintTarget.Value, piece) ? null : piece
                            )
                        ]
                    )
                )
            ]
        );
    }

    private static bool SamePart(StagePieceInstance a, StagePieceInstance b)
        => b.PiecePlacement.Type != PiecePlacementType.Pile && string.Equals(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);

    private Node PiecePaintWindow(StagePieceInstance piece)
    {
        var tab = ActiveTab!;
        var name = "";

        void Save()
        {
            var key = name.Trim();

            if (key.Length == 0 || key.IndexOfAny(['\n', '\r', '=']) >= 0 || piece.Rad.StagePaint is not { } paint)
            {
                GameSparker.MessageWindow.ShowMessage("Save palette", "Change a color and enter a palette name without '='.");

                return;
            }

            if (!ReferenceEquals(tab, ActiveTab))
                return;
            tab.Prefabs[key] = (piece.Name, paint);
            tab.HasUnsavedChanges = true;
            _partsCategory = ModifiedPartsCategory;
            _partsSearch = "";
            SelectBottomTab(BottomTab.Parts);
        }

        void Apply(string? paint)
        {
            PushUndoSnapshot();
            PaintSelection(piece, paint);
        }

        return Sx.View(
            name: () => "Stage piece colors",
            style: () =>
            {
                _ = _uiRevision.Value;
                var scale = Math.Max(TheGraphics.G.Scale, 0.01f);
                var width = GameSparker.Game.Window.Width / scale;
                var right = width >= InspectorWidth + 328 ? InspectorWidth + 8 : 8;

                return Sx.Styles(
                    position: Position.Absolute,
                    right: right,
                    top: ChromeTop + 8,
                    width: Math.Min(360, Math.Max(0, width - right - 8)),
                    bottom: BottomPanelHeight + 8,
                    maxHeight: 560,
                    flexDirection: FlexDirection.Column,
                    gapRow: 8,
                    paddingTop: 10,
                    paddingBottom: 10,
                    paddingLeft: 12,
                    paddingRight: 12,
                    backgroundColor: Panel,
                    borderColor: Border,
                    borderRadius: 8,
                    borderTop: 1,
                    borderBottom: 1,
                    borderLeft: 1,
                    borderRight: 1,
                    pointerEvents: !CommandMenuOpen
                );
            },
            children: [
                Sx.View(
                    style: () => Sx.Styles(alignItems: Align.Center, flexShrink: 0, gapColumn: 8),
                    children: [
                        EditorText(
                            style: () => Sx.TextStyles(fontSize: 14, foregroundColor: Blue),
                            text: () => "PIECE COLORS",
                            layout: () => Sx.Styles(flexGrow: 1)
                        ),
                        CompactButton(() => "CLOSE", () => _paintTarget.Value = null)
                    ]
                ),
                EditorText(
                    text: () => $"{ShortName(piece.Name, piece.Rad.Stats.Name)} · {InspectedPieces(piece).Count(p => SamePart(piece, p))} selected"
                ),
                RevisionButton(() => "RESET COLORS", () => Apply(null)),
                Sx.View(
                    name: () => "Piece color controls",
                    style: () => Sx.Styles(
                        flexDirection: FlexDirection.Column,
                        flexGrow: 1,
                        minHeight: 0,
                        overflow: Overflow.Scroll,
                        paddingRight: 8,
                        paddingBottom: 8
                    ),
                    children: Sx.View(
                        style: () => Sx.Styles(
                            width: 100.Percent(),
                            flexDirection: FlexDirection.Column,
                            flexShrink: 0,
                            gapRow: 8
                        ),
                        children: [
                            Sx.For<Color3>(Observe(() => piece.Rad.PaintColors().ToArray()), (source, _) =>
                        PieceColorField(piece, source)),
                            EditorField(() => name, value => name = value, () => "Palette name"),
                            RevisionButton(() => "SAVE / UPDATE PALETTE", Save),
                            Sx.For<string>(
                                Observe(() => tab.Prefabs.Keys.Order().ToArray()),
                                (key, _) =>
                        Sx.View(
                            name: () => "Piece prefab " + key,
                            style: () => Sx.Styles(flexDirection: FlexDirection.Column, flexShrink: 0),
                            children: RevisionButton(() => "APPLY COLORS · " + key, () => Apply(tab.Prefabs[key].Paint))
                        )
                            )
                        ]
                    )
                )
            ]
        );
    }

    private Node PieceColorField(StagePieceInstance piece, Color3 source)
    {
        string? lastPaint = null;
        var current = source;

        Color3 Read()
        {
            if (lastPaint != piece.Rad.StagePaint)
            {
                lastPaint = piece.Rad.StagePaint;
                current = Rad3d.DecodePaint(lastPaint).GetValueOrDefault(source, source);
            }

            return current;
        }

        void Write(Color3 color)
        {
            var map = Rad3d.DecodePaint(piece.Rad.StagePaint);
            map[source] = color;
            PaintSelection(piece, Rad3d.EncodePaint(map));
        }

        string? draft = null;

        return Sx.View(
            style: () => Sx.Styles(flexDirection: FlexDirection.Column, gapRow: 2, flexShrink: 0),
            children: [
                EditorField(
                    () => draft ?? HexOf(Read()),
                    value =>
                    {
                        draft = value;
                        var hex = value.Trim().TrimStart('#');

                        if (hex.Length != 6 || !hex.All(char.IsAsciiHexDigit))
                            return;
                        var rgb = Convert.FromHexString(hex);
                        var color = new Color3(rgb[0], rgb[1], rgb[2]);
                        draft = null;

                        if (color == Read())
                            return;
                        PushUndoSnapshot();
                        Write(color);
                    }
                ),
                ColorField(
                    HexOf(source),
                    Read,
                    color =>
                    {
                        draft = null;
                        Write(color);
                    },
                    () => PushUndoSnapshot()
                )
            ]
        );
    }

    private void PaintSelection(StagePieceInstance primary, string? paint)
        => ReplaceModels(
            InspectedPieces(primary).Where(piece => SamePart(primary, piece)),
            rad => rad.WithStagePaint(paint),
            colorsOnly: true
        );

    private IEnumerable<StagePieceInstance> DetailPieces(StagePieceInstance primary)
        => InspectedPieces(primary).Where(piece => piece.Rad.HasDetail());

    private void ToggleDetail(StagePieceInstance primary)
    {
        var pieces = DetailPieces(primary).ToArray();

        if (pieces.Length == 0)
            return;
        var visible = pieces.Any(piece => piece.Rad.DetailHidden);
        PushUndoSnapshot();
        ReplaceModels(pieces, rad => rad.WithDetail(visible), colorsOnly: false);
    }

    private void ReplaceModels(IEnumerable<StagePieceInstance> pieces, Func<Rad3d, Rad3d> edit, bool colorsOnly)
    {
        if (ActiveTab is not { Stage: { } stage } tab)
            return;
        var models = new Dictionary<(Rad3d Source, string? Paint, bool DetailHidden), Rad3d>();

        foreach (var piece in pieces)
        {
            var edited = edit(piece.Rad);
            var key = (edited.PaintSource ?? edited, edited.StagePaint, edited.DetailHidden);
            if (!models.TryAdd(key, edited))
                edited = models[key];
            var index = stage.Pieces.IndexOf(piece.Obj);
            var placement = piece.PiecePlacement with { Object = edited };
            piece.ReplaceObject(new StageObject(edited, placement.Position, placement.Rotation, placement));
            if (index >= 0)
                stage.Pieces[index] = piece.Obj;
        }

        if (models.Count == 0)
            return;

        tab.HasUnsavedChanges = true;
        if (tab.StageRenderer is { } renderer && !_rendererRequests.ContainsKey(tab))
            renderer.SyncPieceVisuals(colorsOnly);
        else
            RebuildClientRenderer();
        Touch();
    }

    private Node DeathZoneInspector()
    {
        var zone = SelectedDeathZone()!;

        return Sx.View(
            style: () => Sx.Styles(flexDirection: FlexDirection.Column, gapRow: 4, flexShrink: 0),
            children:
            [
                EditorText(
                    style: () => Sx.TextStyles(
                        fontSize: 12,
                        fontStyle: FontStyle.Bold,
                        foregroundColor: new Color(255, 190, 120)
                    ),
                    text: () => "DEATH ZONE"
                ),
                NumberField("X", () => zone.X, value => SetDeathZoneX(zone, value)),
                NumberField("Y", () => zone.Y - 250, value => SetDeathZoneY(zone, value), "(0 = ground)"),
                NumberField("Z", () => zone.Z, value => SetDeathZoneZ(zone, value)),
                NumberField("Radius", () => zone.Radius, value => SetDeathZoneRadius(zone, value)),
                NumberField("Height", () => zone.Height, value => SetDeathZoneHeight(zone, value)),
                NumberField("Damage", () => zone.Damage, value => SetDeathZoneDamage(zone, value)),
                NumberField("Every", () => zone.IntervalTicks, value => SetDeathZoneInterval(zone, value)),
                Controls.Checkbox(
                    Observe(() => zone.Fire),
                    () =>
                    {
                        BeginInspectorEdit();
                        zone.Fire = !zone.Fire;
                        SyncTriggers();
                    },
                    () => "Burning fire"
                ),
                NumberField("Particles", () => zone.FireParticles, value => SetDeathZoneParticles(zone, value)),
                ColorField(
                    "Fire",
                    () => zone.FireColor ?? World.FlameOuter,
                    color =>
                    {
                        BeginInspectorEdit();
                        zone.FireColor = color;
                        SyncTriggers();
                    }
                ),
                ActionButton(
                    "USE STAGE FIRE",
                    () =>
                    {
                        BeginInspectorEdit();
                        zone.FireColor = null;
                        SyncTriggers();
                    }
                ),
                ActionButton(
                    "DELETE DEATH ZONE",
                    () =>
                    {
                        PushUndoSnapshot();
                        ActiveTab!.DeathZones.Remove(zone);
                        ActiveTab.ActiveDeathZoneId = -1;
                        SyncTriggers();
                    }
                )
            ]
        );
    }

    private Node PileInspectorFields(StagePieceInstance piece)
        => Sx.View(
            style: () => Sx.Styles(flexDirection: FlexDirection.Column, gapRow: 4, flexShrink: 0),
            children:
            [
                NumberField(
                    "Seed",
                    () => piece.PiecePlacement.PileSeed,
                    value =>
                    {
                        BeginInspectorEdit();
                        UpdatePile(piece, seed: (int)value);
                    }
                ),
                NumberField(
                    "Width",
                    () => piece.PiecePlacement.PileWidth,
                    value =>
                    {
                        BeginInspectorEdit();
                        UpdatePile(piece, width: (int)value);
                    }
                ),
                NumberField(
                    "Height",
                    () => piece.PiecePlacement.PileHeight,
                    value =>
                    {
                        BeginInspectorEdit();
                        UpdatePile(piece, height: (int)value);
                    }
                )
            ]
        );

    private Node WallInspector()
    {
        var wall = SelectedWall()!;

        return Sx.View(
            style: () => Sx.Styles(flexDirection: FlexDirection.Column, gapRow: 4, flexShrink: 0),
            children:
            [
                EditorText(
                    style: () => Sx.TextStyles(fontSize: 12, fontStyle: FontStyle.Bold),
                    text: () => wall
                        .GetDisplayName()
                ),
                NumberField(
                    "Count",
                    () => wall.Count,
                    value =>
                    {
                        BeginInspectorEdit();
                        wall.Count = Math.Clamp((int)value, 1, 100);
                        ActiveTab!.HasUnsavedChanges = true;
                        RebuildAllWalls();
                        Touch();
                    }
                ),
                NumberField(
                    "Position",
                    () => wall.Position,
                    value =>
                    {
                        BeginInspectorEdit();
                        wall.Position = (int)value;
                        ActiveTab!.HasUnsavedChanges = true;
                        RebuildAllWalls();
                        Touch();
                    }
                ),
                NumberField(
                    "Offset",
                    () => wall.Offset,
                    value =>
                    {
                        BeginInspectorEdit();
                        wall.Offset = (int)value;
                        ActiveTab!.HasUnsavedChanges = true;
                        RebuildAllWalls();
                        Touch();
                    }
                ),
                ActionButton(
                    "DELETE BORDER",
                    () =>
                    {
                        PushUndoSnapshot();
                        ActiveTab!.StageWalls.Remove(wall);
                        ActiveTab.SelectedWallId = -1;
                        ActiveTab.HasUnsavedChanges = true;
                        RebuildAllWalls();
                        Touch();
                    }
                )
            ]
        );
    }

    private Node NumberField(
        string label,
        Func<float> value,
        Action<float> set,
        string? hint = null,
        Action? endEdit = null,
        bool commitOnBlur = false
    )
    {
        // Holds the text while the field is edited; null means "mirror the model", which is what
        // makes a gizmo drag show its new position without reselecting the piece.
        var draft = new Signal<string?>(null);
        var coordinate = label is "X" or "Y" or "Z";
        TextInput? input = null;
        input = Field(
            value: Observe(() => input is { IsFocused: true } && draft.Value is { } typed
                ? typed
                : value().ToString("0.##", CultureInfo.InvariantCulture)),
            onChange: text =>
            {
                draft.Value = text;

                if (commitOnBlur)
                    return;
                if (!float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)
                    || !float
                    .IsFinite(parsed))
                    return;
                set(parsed);
                Touch();
            },
            minWidth: 0,
            style: () => Sx.Styles(flexGrow: 1, width: 0)
        );

        if (commitOnBlur)
            input.Unfocused += () =>
            {
                var text = draft.Value;
                draft.Value = null;
                if (float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)
                    && float.IsFinite(parsed))
                    set(parsed);
                Touch();
            };
        if (endEdit != null)
            input.Unfocused += endEdit;

        return FieldRow(
            () => label,
            coordinate ? 22 : 60,
            [
                input,
                coordinate ? EditorText(
                    style: () => Sx.TextStyles(fontSize: 9, foregroundColor: new Color(255, 255, 255, 110)),
                    layout: () => Sx.Styles(width: 68, flexShrink: 0),
                    text: () => hint ?? ""
                ) : null
            ],
            labelStyle: () => Sx.TextStyles(fontSize: 10, foregroundColor: new Color(255, 255, 255, 130)),
            name: () => "Inspector field " + label
        );
    }

    private void BeginInspectorEdit()
    {
        var now = System.Environment.TickCount64;
        if (now - _lastInspectorEditAt > 700)
            PushUndoSnapshot();
        _lastInspectorEditAt = now;
    }

    private IEnumerable<StagePieceInstance> InspectedPieces(StagePieceInstance primary)
    {
        if (ActiveTab is not { } tab || !ReferenceEquals(SelectedPiece(), primary))
            yield break;

        yield return primary;

        foreach (var id in tab.SelectedPieceIds)
            if (id != primary.Id && tab.ScenePieces.GetValueOrDefault(id) is { } piece)
                yield return piece;
    }

    private Node TransformField(
        StagePieceInstance primary,
        string label,
        GizmoAxis axis,
        Func<float> read,
        string? hint = null
    )
    {
        (StagePieceInstance Piece, PiecePlacement Start)[]? starts = null;
        PiecePlacement[]? edits = null;
        var pivot = f64Vector3.Zero;

        void Apply(float value)
        {
            if (ActiveTab is not { } tab
                || !ReferenceEquals(SelectedPiece(), primary)
                || (axis == GizmoAxis.Scale && value <= 0))
                return;

            if (starts == null
                || starts.Length != Math.Max(1, tab.SelectedPieceIds.Count)
                || starts.Any(entry => entry.Piece != primary && !tab.SelectedPieceIds.Contains(entry.Piece.Id)))
            {
                starts = [.. InspectedPieces(primary).Select(p => (p, p.PiecePlacement))];
                pivot = starts.Length == 1 ? primary.Position : ComputeSelectionCentroid();
                edits = null;
            }

            var reference = starts[0].Start;
            var pending = edits ?? new PiecePlacement[starts.Length];

            for (var i = 0; i < starts.Length; i++)
                if (!PieceGizmo.TryEditField(starts[i].Start, reference, pivot, axis, value, out pending[i]))
                    return;

            if (edits == null)
                PushUndoSnapshot();
            edits = pending;
            for (var i = 0; i < starts.Length; i++)
                starts[i].Piece.PiecePlacement = pending[i];
            tab.HasUnsavedChanges = true;
            RecreatePolys(boundsOnly: true);
        }

        return NumberField(label, read, Apply, hint, () => starts = null);
    }

    private void EditPieceProperties(
        StagePieceInstance primary,
        Func<PiecePlacement, PiecePlacement> edit,
        bool typing = false
    )
    {
        bool changed = false;

        foreach (var piece in InspectedPieces(primary))
        {
            var next = edit(piece.PiecePlacement);

            if (next == piece.PiecePlacement)
                continue;

            if (!changed)
            {
                if (typing)
                    BeginInspectorEdit();
                else
                    PushUndoSnapshot();
                changed = true;
            }

            piece.PiecePlacement = next;
        }

        if (changed)
        {
            ActiveTab!.HasUnsavedChanges = true;
            Touch();
        }
    }

    private void SetDeathZoneX(EditorDeathZone zone, float x)
    {
        BeginInspectorEdit();
        zone.X = (int)x;
        SyncTriggers();
    }

    private void SetDeathZoneY(EditorDeathZone zone, float y)
    {
        BeginInspectorEdit();
        zone.Y = (int)(y + 250);
        SyncTriggers();
    }

    private void SetDeathZoneZ(EditorDeathZone zone, float z)
    {
        BeginInspectorEdit();
        zone.Z = (int)z;
        SyncTriggers();
    }

    private void SetDeathZoneRadius(EditorDeathZone zone, float radius)
    {
        BeginInspectorEdit();
        zone.Radius = Math.Max((int)radius, 0);
        SyncTriggers();
    }

    private void SetDeathZoneHeight(EditorDeathZone zone, float height)
    {
        BeginInspectorEdit();
        zone.Height = Math.Max((int)height, 0);
        SyncTriggers();
    }

    private void SetDeathZoneDamage(EditorDeathZone zone, float damage)
    {
        BeginInspectorEdit();
        zone.Damage = Math.Max((int)damage, 0);
        SyncTriggers();
    }

    private void SetDeathZoneInterval(EditorDeathZone zone, float interval)
    {
        BeginInspectorEdit();
        zone.IntervalTicks = Math.Max((int)interval, 1);
        SyncTriggers();
    }

    private void SetDeathZoneParticles(EditorDeathZone zone, float particles)
    {
        BeginInspectorEdit();
        zone.FireParticles = Math.Clamp((int)particles, 0, DeathZone.MaxFireParticles);
        SyncTriggers();
    }

    private void DeleteSelection()
    {
        if (ActiveTab is not { } tab || tab.Stage is null)
            return;

        PushUndoSnapshot();

        if (tab.SelectedPieceIds.Count > 1)
        {
            foreach (var id in tab.SelectedPieceIds.ToArray())
            {
                var piece = tab.ScenePieces.GetValueOrDefault(id);

                if (piece is null)
                    continue;
                tab.Stage.Pieces.Remove(piece.Obj);
                tab.ScenePieces.Remove(piece);
                foreach (var group in tab.HierarchyGroups)
                    group.PieceIds.Remove(id);
            }

            tab.SelectedPieceIds.Clear();
            tab.ActivePieceId = -1;
        }
        else if (tab.ScenePieces.GetValueOrDefault(tab.ActivePieceId) is { } piece)
        {
            tab.Stage.Pieces.Remove(piece.Obj);
            tab.ScenePieces.Remove(piece);
            tab.SelectedPieceIds.Remove(piece.Id);
            foreach (var group in tab.HierarchyGroups)
                group.PieceIds.Remove(piece.Id);
            tab.ActivePieceId = -1;
        }

        tab.HasUnsavedChanges = true;
        RebuildClientRenderer();
        Touch();
    }

    private Node PartsContent()
        => Sx.View(
            style: () => Sx.Styles(flexDirection: FlexDirection.Column, flexGrow: 1, minHeight: 0, gapRow: 6),
            children:
            [
                PartsToolbar(),
                EditorShow(
                    () => _partsCategory == PrefabsCategory && PrefabNames().Length == 0,
                    () => PartsHint("No prefabs yet. Select two or more pieces and use Edit > Save selection as prefab.")
                ),
                EditorShow(
                    () => _partsCategory == FavoritePartsCategory && _preferences.FavoriteParts.Count == 0,
                    () => PartsHint("No favorites yet. Point at a part and click its star.")
                ),
                EditorShow(
                    when: () => { _ = _uiRevision.Value; return _partsCategory == OnlinePartsCategory; },
                    then: SavedPartsContent,
                    otherwise: () => PartsGrid(includeLocal: true)
                )
            ]
        );

    private Node PartsHint(string text) => EditorText(
        style: () => Sx.TextStyles(fontSize: 10, foregroundColor: new Color(185, 211, 255, 180)),
        layout: () => Sx.Styles(flexShrink: 0, marginLeft: 2),
        text: () => text
    );

    private Node[] MirrorControls() =>
    [
        ModeButton(
            () => "MIRROR X",
            () => ActiveTab?.MirrorX == true,
            () => { if (ActiveTab is { } tab) tab.MirrorX = !tab.MirrorX; StopMirrorPick(); }
        ),
        ModeButton(
            () => "MIRROR Z",
            () => ActiveTab?.MirrorZ == true,
            () => { if (ActiveTab is { } tab) tab.MirrorZ = !tab.MirrorZ; StopMirrorPick(); }
        ),
        EditorShow(
            () => ActiveTab is { } tab && (tab.MirrorX || tab.MirrorZ),
            () => ModeButton(
                () => "SET MIRROR POINT",
                () => _pickingMirrorPoint,
                () =>
                {
                    CancelPlacement();
                    _pickingMirrorPoint = true;
                    Touch();
                }
            )
        ),
        EditorShow(
            () => ActiveTab is { } tab && (tab.MirrorX || tab.MirrorZ) && tab.MirrorOrigin != Vector2.Zero,
            () => ModeButton(
                () => "RESET POINT",
                () => false,
                () =>
                {
                    if (ActiveTab is { } tab)
                        tab.MirrorOrigin = Vector2.Zero;
                    Touch();
                }
            )
        )
    ];

    private void StopMirrorPick()
    {
        if (ActiveTab is not ( { MirrorX: true } or { MirrorZ: true }))
            _pickingMirrorPoint = false;
        Touch();
    }

    private Node PartsToolbar()
        => Sx.View(
            style: () => Sx.Styles(
                flexDirection: FlexDirection.Row,
                alignItems: Align.Center,
                flexShrink: 0,
                minHeight: 26,
                gapRow: 6,
                gapColumn: 6,
                flexWrap: Wrap.Wrap
            ),
            children:
            [
                ModeButton(() => "ALL", () => _partsCategory == 0, () => { _partsCategory = 0; Touch(); }),
                ModeButton(
                    () => "FAVORITES",
                    () => _partsCategory == FavoritePartsCategory,
                    () => { _partsCategory = FavoritePartsCategory; Touch(); }
                ),
                ModeButton(() => "NFMM", () => _partsCategory == 1, () => { _partsCategory = 1; Touch(); }),
                ModeButton(() => "USER", () => _partsCategory == 3, () => { _partsCategory = 3; Touch(); }),
                ModeButton(
                    () => "MODIFIED",
                    () => _partsCategory == ModifiedPartsCategory,
                    () => { _partsCategory = ModifiedPartsCategory; Touch(); }
                ),
                ModeButton(
                    () => "PREFABS",
                    () => _partsCategory == PrefabsCategory,
                    () =>
                    {
                        _partsCategory = PrefabsCategory;
                        _prefabNames = null;
                        Touch();
                    }
                ),
                ModeButton(
                    () => "SAVED",
                    () => _partsCategory == OnlinePartsCategory,
                    () =>
                    {
                        _partsCategory = OnlinePartsCategory;
                        LoadSavedParts();
                    }
                ),
                Field(
                    Observe(() => _partsSearch),
                    value => { _partsSearch = value; Touch(); },
                    () => "Search parts",
                    minWidth: 124,
                    style: () => Sx.Styles(width: 196)
                ),
                EditorShow(
                    when: () => { _ = _uiRevision.Value; return _partsCategory == OnlinePartsCategory; },
                    then: () => ActionButton("BROWSE ARCHIVE", () => ArchiveBrowser.Open(AssetKind.StagePiece, LoadSavedParts))
                ),
                RevisionButton(
                    () => _snapEnabled ? "SNAP ON" : "SNAP OFF",
                    () => { _snapEnabled = !_snapEnabled; Touch(); }
                ),
                RevisionButton(
                    () => _gridSnapEnabled ? $"GRID {_gridSnapSize:0}" : "GRID OFF",
                    () => { _gridSnapEnabled = !_gridSnapEnabled; Touch(); }
                ),
                EditorShow(
                    when: () => { _ = _uiRevision.Value; return _gridSnapEnabled; },
                    then: () => Controls.Dropdown(
                        options: () => SnapPresets.Select(size => size.ToString("0")).ToArray(),
                        value: Observe(() => _snapPresetIndex),
                        onSelect: index =>
                        {
                            _snapPresetIndex = index;
                            _gridSnapSize = SnapPresets[index];
                            Touch();
                        },
                        width: 90
                    )
                ),
                MirrorControls(),
                EditorShow(
                    when: () => { _ = _uiRevision.Value; return IsPlacingPieces; },
                    then: () => Sx.View(
                        style: () => Sx.Styles(flexDirection: FlexDirection.Row, alignItems: Align.Center, gapColumn: 4),
                        children:
                                [
                                    EditorText(
                                        style: () => Sx.TextStyles(fontSize: 11, foregroundColor: new Color(26, 230, 255)),
                                        text: () => $"Yaw {_pendingPlacementYaw:0}°"
                                    ),
                                    ActionButton(
                                        "-45",
                                        () =>
                                        {
                                            _pendingPlacementYaw = ((_pendingPlacementYaw - 45f) % 360f + 360f) % 360f;
                                            Touch();
                                        }
                                    ),
                                    ActionButton(
                                        "+45",
                                        () =>
                                        {
                                            _pendingPlacementYaw = (_pendingPlacementYaw + 45f) % 360f;
                                            Touch();
                                        }
                                    ),
                                    ActionButton("RESET", () => { _pendingPlacementYaw = 0f; Touch(); })
                                ]
                    )
                )
            ]
        );

    private Node PartsGrid(bool includeLocal)
        => Sx.View(
            style: () => Sx.Styles(
                flexDirection: FlexDirection.Row,
                flexWrap: Wrap.Wrap,
                gapColumn: 4,
                gapRow: 4,
                overflow: Overflow.Scroll,
                flexGrow: 1,
                minHeight: 0,
                alignContent: Align.FlexStart,
                alignItems: Align.FlexStart,
                paddingTop: 4,
                paddingBottom: 4,
                paddingRight: 8
            ),
            children:
            [
                includeLocal ? Sx.For(each: FilteredParts, row: (part, _) => PartButton(part)) : null,
                Sx.For(each: FilteredSavedParts, row: (asset, _) => OnlinePartTile(asset)),
                includeLocal ? Sx.For(each: FilteredPrefabs, row: (prefab, _) => PrefabTile(prefab)) : null
            ]
        );

    private IReadOnlyList<PartKey> FilteredParts()
    {
        _ = _uiRevision.Value;
        var query = _partsSearch.Trim();
        var result = new List<PartKey>();

        if (_partsCategory == PrefabsCategory)
            return result;

        var favorites = _partsCategory == FavoritePartsCategory;

        if (_partsCategory == ModifiedPartsCategory)
        {
            if (ActiveTab is not { } tab)
                return result;

            foreach (var (label, prefab) in tab.Prefabs.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase))
            {
                var part = _availableParts.GetValueOrDefault(prefab.Model)
                           ?? tab.ScenePieces.FirstOrDefault(p => p.Name == prefab.Model)?.Rad;

                if (part is null)
                    continue;
                if (query.Length > 0
                    && !label.Contains(query, StringComparison.OrdinalIgnoreCase)
                    && !prefab.Model.Contains(query, StringComparison.OrdinalIgnoreCase)
                    && !ShortName(prefab.Model, part.Stats.Name).Contains(query, StringComparison.OrdinalIgnoreCase))
                    continue;
                result.Add(new PartKey(part.PaintSource ?? part, label, prefab.Paint));
            }

            return result;
        }

        for (var i = 0; i < _availableParts.Count; i++)
        {
            var part = _availableParts[i];
            var name = part.FileName;

            if (favorites ? !_preferences.IsFavorite(name) : RadpackReader.IsArchiveId(name))
                continue;
            var displayName = ShortName(name, part.Stats.Name);

            if (query.Length > 0
                && !name.Contains(query, StringComparison.OrdinalIgnoreCase)
                && !displayName.Contains(query, StringComparison.OrdinalIgnoreCase))
                continue;

            var category = name.StartsWith("nfmm/", StringComparison.OrdinalIgnoreCase) ? 1
                : name.StartsWith("nfmw/", StringComparison.OrdinalIgnoreCase)
                  || name.StartsWith("vendor/", StringComparison.OrdinalIgnoreCase) ? 2 : 3;

            if (_partsCategory != 0 && !favorites && category != _partsCategory)
                continue;

            result.Add(new PartKey(part));
        }

        return result;
    }

    private Node PartButton(PartKey key)
    {
        var part = key.Paint is null ? key.Part : key.Part.WithStagePaint(key.Paint);
        var name = key.Label ?? ShortName(part.FileName, part.Stats.Name);
        var previewKey = key.Paint is null ? part.FileName : $"{part.FileName}\0{key.Paint}";
        var hovered = new Signal<bool>(false);
        var active = () => { _ = _uiRevision.Value; return ReferenceEquals(PendingPart, part); };
        var swapTarget = () =>
        {
            _ = _uiRevision.Value;

            return _isSwapMode
                   && ActiveTab is { ActivePieceId: >= 0 } tab
                   && tab.ScenePieces.GetValueOrDefault(tab.ActivePieceId) is { } selected
                   && selected.Name == part.FileName
                   && selected.Rad.StagePaint == part.StagePaint;
        };
        var previewReady = PartPreviewSignal(previewKey);
        var preview = () =>
        {
            _ = previewReady.Value;

            return _partPreviews.TryGetValue(previewKey, out var stored) ? stored.Image : null;
        };

        return Sx.View(
            name: () => $"Stage part {name}",
            style: () =>
            {
                // DrawVariableBorderRect strokes whenever a colour is set, so the swap
                // outline has to be absent rather than zero-width.
                var swapping = swapTarget();

                return PartTileStyle.Over(
                    Sx.Styles(
                        backgroundColor: active() ? new Color(55, 90, 150, 220)
                        : hovered.Value ? new Color(39, 66, 108) : PartTileStyle.BackgroundColor,
                        borderTop: swapping ? 2 : 0,
                        borderBottom: swapping ? 2 : 0,
                        borderLeft: swapping ? 2 : 0,
                        borderRight: swapping ? 2 : 0,
                        borderColor: swapping ? new Color(255, 190, 30) : null
                    )
                );
            },
            onmouseenter: _ => hovered.Value = true,
            onmouseleave: _ => hovered.Value = false,
            onmousedown: e =>
            {
                if (e.Button != MouseButton.Primary)
                    return;

                if (_isSwapMode)
                {
                    SwapSelection(part);

                    return;
                }

                BeginPlacement(part);
            },
            children:
            [
                new VisiblePartTileView(() => QueuePartPreview(previewKey, part))
                {
                    Styles = Sx.Styles(
                        position: Position.Absolute,
                        top: 0,
                        right: 0,
                        bottom: 0,
                        left: 0,
                        pointerEvents: false
                    )
                },
                EditorShow(
                    when: () => preview() is not null,
                    then: () => new NFMWorld.DriverInterface.UI.Image
                    {
                        ImageData = preview(),
                        Styles = Sx.Styles(
                            width: PartPreviewWidth,
                            height: PartPreviewHeight,
                            flexShrink: 0,
                            pointerEvents: false
                        )
                    },
                    otherwise: () => Sx.View(
                        style: () => Sx.Styles(
                            width: PartPreviewWidth,
                            height: PartPreviewHeight,
                            flexShrink: 0,
                            pointerEvents: false
                        )
                    )
                ),
                PartTileLabel(name, active),
                key.Paint is null ? FavoriteStar(part.FileName, hovered) : null
            ]
        );
    }

    private Node FavoriteStar(string part, Signal<bool> tileHovered) => EditorShow(
        () => tileHovered.Value || _preferences.IsFavorite(part),
        () => new StarView(() => _preferences.IsFavorite(part))
        {
            Name = $"Favorite stage part {part}",
            Styles = Sx.Styles(position: Position.Absolute, top: 2, right: 2, width: 14, height: 14),
            MousePressed = e =>
        {
            if (e.Button != MouseButton.Primary)
                return;

            e.StopPropagation();
            _preferences.Toggle(part);
            SavePreferences();
            Touch();
        }
        }
    );

    private void ToggleGizmo()
    {
        if (_gizmoDragging != GizmoAxis.None || _startingGridDrag != null)
            return;

        _preferences.ShowGizmo = !_preferences.ShowGizmo;
        _gizmoHovered = _startingGridHovered = GizmoAxis.None;
        SavePreferences();
        Touch();
    }

    private void SavePreferences()
    {
        try
        {
            _preferences.Save();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Logging.Warning($"Could not save the stage editor preferences: {ex.Message}");
        }
    }

    private sealed class StarView(Func<bool> filled) : View
    {
        protected override void RenderContent(System.Numerics.Vector2 position, System.Numerics.Vector2 size)
        {
            Span<int> x = stackalloc int[10];
            Span<int> y = stackalloc int[10];
            var center = position + size / 2;

            for (var i = 0; i < 10; i++)
            {
                var radius = size.X / 2 * (i % 2 == 0 ? 1f : 0.45f);
                var (sin, cos) = MathF.SinCos(i * MathF.PI / 5);
                x[i] = (int)MathF.Round(center.X + sin * radius);
                y[i] = (int)MathF.Round(center.Y - cos * radius);
            }

            G.SetColor(filled() ? new Color(255, 200, 60) : new Color(150, 160, 180));
            G.FillPolygon(x, y, 10);
        }
    }

    private static Node PartTileLabel(string name, Func<bool> active) => Sx.Text(
        style: () => Sx.WrappingText(
            fontSize: 9,
            horizontalAlignment: TextHorizontalAlignment.Center,
            foregroundColor: active() ? new Color(128, 170, 255) : new Color(185, 211, 255)
        ),
        layout: () => Sx.Styles(width: 100.Percent(), pointerEvents: false),
        text: () => Clip(name, 36)
    );

    private void BeginPlacement(Rad3d part)
    {
        if (!HasActiveStage)
            return;

        if (_pickingBorderModel)
        {
            SetBorderModel(part.FileName == "nfmm/thewall" ? null : part.PaintSource ?? part);

            return;
        }

        CancelPlacement();
        PendingPart = part;
        _pendingPlacementYaw = 0;
        _pendingPlacementYOff = 0;
        Touch();
    }

    private Node SavedPartsContent()
        => Sx.View(
            style: () => Sx.Styles(flexDirection: FlexDirection.Column, flexGrow: 1, minHeight: 0, gapRow: 4),
            children:
            [
                EditorShow(
                    when: () => CurrentOnlinePartStatus().Length > 0,
                    then: () => EditorText(
                        style: () => Sx.TextStyles(fontSize: 10, foregroundColor: new Color(185, 211, 255, 180)),
                        layout: () => Sx.Styles(flexShrink: 0),
                        text: () => CurrentOnlinePartStatus()
                    )
                ),
                PartsGrid(includeLocal: false)
            ]
        );

    private IReadOnlyList<RemoteAsset> FilteredSavedParts()
    {
        _ = _uiRevision.Value;

        if (_partsCategory is not (0 or OnlinePartsCategory))
            return [];

        var query = _partsSearch.Trim();
        var tagQuery = query.TrimStart('#');

        return _onlinePartResults.Where(
            asset => asset.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
                     || asset.Tags?.Any(tag => tag.Contains(tagQuery, StringComparison.OrdinalIgnoreCase))
                     == true
        ).ToArray();
    }

    private Node OnlinePartTile(RemoteAsset asset)
    {
        var reference = OnlinePartReference(asset);

        return EditorShow(
            when: () => _availableParts.Contains(reference),
            then: () =>
            {
                var part = _availableParts.GetValueOrDefault(reference)!;

                return PartButton(new PartKey(part));
            },
            otherwise: () => RemotePartTile(asset, reference)
        );
    }

    private Signal<bool> PartPreviewSignal(string name)
    {
        if (!_partPreviewSignals.TryGetValue(name, out var ready))
        {
            ready = new Signal<bool>(_partPreviews.ContainsKey(name));
            _partPreviewSignals[name] = ready;
        }

        return ready;
    }

    /// <summary>Starts preparation when the scrolled grid actually paints this tile.</summary>
    private Node RemotePartTile(RemoteAsset asset, string reference)
    {
        var downloading = () =>
        {
            _ = _uiRevision.Value;

            return _onlinePartDownloads.Contains(reference);
        };
        var tile = new VisiblePartTileView(() => DownloadOnlinePart(asset, placeWhenReady: false))
        {
            Name = $"Saved stage part {reference}",
            Styles = PartTileStyle,
            MousePressed = e => { if (e.Button == MouseButton.Primary) DownloadOnlinePart(asset); }
        };
        tile.Children.Add(
            Sx.View(
                style: () => Sx.Styles(
                    width: PartPreviewWidth,
                    height: PartPreviewHeight,
                    flexShrink: 0,
                    alignItems: Align.Center,
                    justifyContent: Justify.Center,
                    pointerEvents: false
                ),
                children: Sx.Text(
                    style: () => Sx.TextStyles(fontSize: 9, foregroundColor: new Color(150, 190, 255)),
                    text: () => downloading() ? "Loading…" : "Archive"
                )
            )
        );
        tile.Children.Add(PartTileLabel(asset.Name, downloading));

        return tile;
    }

    private sealed class VisiblePartTileView(Action onVisible) : View
    {
        private bool _requested;

        protected override void RenderContent(System.Numerics.Vector2 position, System.Numerics.Vector2 size)
        {
            if (_requested)
                return;

            _requested = true;
            onVisible();
        }
    }

    private static string Clip(string text, int length)
        => text.Length <= length ? text : text[..(length - 1)] + "…";


    private void SwapSelection(Rad3d replacement)
    {
        if (ActiveTab is not { } tab || tab.ActivePieceId < 0)
            return;

        PushUndoSnapshot();

        foreach (var piece in tab.ScenePieces.Where(p => tab.SelectedPieceIds.Contains(p.Id)).ToArray())
        {
            // StageObject.Rad is immutable and the renderer caches by object, so the piece's
            // stage object has to be replaced, not just its placement record.
            var old = piece.Obj;
            var placement = piece.PiecePlacement with { Object = replacement };
            var replaced = new StageObject(
                replacement,
                piece.Position,
                piece.Rotation,
                placement
            ) { Kind = old.Kind, IsSpecial = old.IsSpecial };

            if (tab.Stage is { } stage)
            {
                var index = stage.Pieces.IndexOf(old);
                if (index >= 0)
                    stage.Pieces[index] = replaced;
            }

            piece.ReplaceObject(replaced);
        }

        tab.HasUnsavedChanges = true;
        _isSwapMode = false;
        RebuildClientRenderer();
        Touch();
    }

    private Node Dialogs()
        => Sx.View(
            style: () => Sx.Styles(display: Display.Contents),
            children:
            [
                NewStageDialog(),
                StageGenerationDialog(),
                Dialog(
                    () => _renameStageTab != null,
                    "RENAME / MOVE STAGE FILE",
                    () => [
                        EditorText(
                            style: () => Sx.TextStyles(fontSize: 12),
                            text: () => "Enter a path relative to user stages, e.g. rar1/dragrace."
                        ),
                        EditorField(
                            () => _renameStagePath,
                            value => { _renameStagePath = value; Touch(); },
                            () => "Folder and filename without .txt"
                        ),
                        DialogButtons("RENAME", RenameLocalStage, () => { _renameStageTab = null; Touch(); })
                    ]
                ),
                LoadStageDialog(),
                ExportDialog(),
                Dialog(
                    () => _showMusicFolderWarning,
                    "SHOW IN FOLDER",
                    () => [
                        EditorText(
                            style: () => Sx.TextStyles(fontSize: 12),
                            text: () => "Opening the music folder may minimize the game. Continue?"
                        ),
                        PropertyCheckbox(
                            "Don't show again",
                            () => _skipMusicFolderWarning,
                            () => { _skipMusicFolderWarning = !_skipMusicFolderWarning; Touch(); }
                        ),
                        DialogButtons(
                            "OPEN FOLDER",
                            () =>
                            {
                                _showMusicFolderWarning = false;

                                if (_skipMusicFolderWarning)
                                {
                                    _preferences.SkipMusicFolderWarning = true;
                                    SavePreferences();
                                }

                                Touch();
                                ShowMusicFolder();
                            },
                            () => { _showMusicFolderWarning = false; Touch(); }
                        )
                    ]
                ),
                ExitDialog(),
                CloseTabDialog(),
                StageCodeDialog(),
                RenameGroupDialog(),
                SavePrefabDialog(),
                _publish.Build(),
                TestDriveSaveDialog()
            ]
        );

    private void OpenStageCode()
    {
        if (_stageCode.Value is not null || ActiveTab is not { } tab || BuildStageText() is not { } serialized)
            return;

        _codeDocument = tab;
        _stageCodeError.Value = null;

        if (tab.CodeDraft is null)
            tab.CodeDraftBaseline = serialized;
        else if (tab.CodeDraftBaseline is { } baseline && baseline != serialized)
        {
            if (StageSourceMerge.TrySyncTerrain(
                tab.CodeDraft,
                GetStageSource(tab, baseline),
                baseline,
                serialized,
                out var updated
            ))
            {
                tab.CodeDraft = updated;
                tab.CodeDraftBaseline = serialized;
            }
            else
                _stageCodeError.Value = "This draft conflicts with visual edits. Discard it to view the current stage.";
        }

        _stageCode.Value = tab.CodeDraft ?? GetStageSource(tab, serialized);
        Touch();
    }

    private void HideStageCode()
    {
        if (_savingStageCode.Value)
            return;

        FocusManager.ClearFocus();
        _stageCode.Value = null;
        _codeDocument = null;
        _stageCodeArea = null;
        Touch();
    }

    private Node StageCodeDialog() => Modal(
        () => _stageCode.Value is not null,
        () => DialogPanel(
            () =>
            {
                GameCodeLanguages.Register(() => _availableParts.Select(part => part.FileName));
                var editor = _stageCodeArea = CodeEditorSx.CodeEditor(
                    style: () => Sx.Styles(flexGrow: 1, height: 0, minHeight: 0),
                    text: () => _stageCode.Value,
                    language: StageLanguage.Id,
                    theme: () => CodeEditorTheme.Nfmw
                );
                editor.Analyzer = rope => DirectiveDiagnostics.Analyze(rope, StageLanguage.Catalog);
                editor.TextChanged = text =>
            {
                if (_codeDocument is not { } tab)
                    return;
                tab.CodeDraft = text;
                _stageCode.Value = text;
                _stageCodeError.Value = null;
                editor.SetMarkers("load", []);
            };
                editor.ReadOnly = _savingStageCode.Value;

                return [
                    Sx.View(
                        style: () => Sx.Styles(
                            alignItems: Align.Center,
                            flexWrap: Wrap.Wrap,
                            flexShrink: 0,
                            gapColumn: 8,
                            gapRow: 6
                        ),
                        children: [
                            Sx.Text(
                                style: () => Sx.TextStyles(fontSize: 16, fontStyle: FontStyle.Bold, foregroundColor: Blue),
                                text: () => "STAGE CODE",
                                layout: () => Sx.Styles(flexGrow: 1)
                            ),
                            ActionButton("FIND", () => editor.ExecuteCommand(EditorCommand.StartFind)),
                            ActionButton("FIND & REPLACE", () => editor.ExecuteCommand(EditorCommand.StartFindReplace)),
                            Sx.Text(
                                style: () => Sx.TextStyles(fontSize: 11, foregroundColor: new Color(255, 200, 100)),
                                text: () =>
                                {
                                    _ = _stageCode.Value;

                                    return _savingStageCode.Value ? "SAVING…" : _codeDocument
                                        ?.CodeDraft is not null ? "MODIFIED" : "";
                                }
                            ),
                            ActionButton("SAVE", () => SaveStageCode(preview: false)),
                            ActionButton("SAVE & PREVIEW", () => SaveStageCode(preview: true)),
                            Sx.Show(
                                () => !OperatingSystem.IsBrowser(),
                                () => ActionButton("EXTERNAL", OpenStageCodeExternally)
                            ),
                            Sx.Show(
                                () =>
                                {
                                    _ = _stageCode.Value;

                                    return _codeDocument?.CodeDraft is not null;
                                },
                                () => ActionButton("DISCARD DRAFT", RequestDiscardStageCode)
                            ),
                            ActionButton("HIDE", HideStageCode)
                        ]
                    ),
                    Sx.Show(
                        () => _stageCodeError.Value is not null,
                        () => Sx.Text(
                            style: () => Sx.WrappingText(fontSize: 12, foregroundColor: new Color(255, 160, 160)),
                            layout: () => Sx.Styles(flexShrink: 0),
                            text: () => _stageCodeError.Value
                        )
                    ),
                    editor
                ];
            },
            style: () => Sx.Styles(width: 86.Percent(), maxWidth: 1050, height: 78.Percent())
        ),
        style: () => Sx.Styles(backgroundColor: new Color(3, 8, 20, 200), zIndex: 60),
        name: () => "Stage code editor"
    );

    private Node NewStageDialog()
        => Dialog(
            () => _showNewStageDialog,
            "NEW STAGE",
            () => [
                EditorField(
                    () => _newStageName,
                    value => { _newStageName = value; Touch(); },
                    () => "Stage name (optional for imports)"
                ),
                Sx.Show(
                    Observe(() => !string.IsNullOrWhiteSpace(_newStageName)),
                    () => EditorText(
                        style: () => Sx.TextStyles(fontSize: 11),
                        text: () => $"File: {ConvertStageNameToFilename(_newStageName)}.txt"
                    )
                ),
                EditorText(
                    style: () => Sx.TextStyles(fontSize: 12, foregroundColor: new Color(140, 166, 202)),
                    text: () => "Starting road"
                ),
                Controls.Dropdown(
                    options: () => _newStageStartPartOptions,
                    value: Observe(() => _newStageStartPartIndex),
                    onSelect: index => { _newStageStartPartIndex = index; Touch(); },
                    width: 370
                ),
                EditorShow(
                    () => _stageFileImportError.Length > 0,
                    () => EditorText(style: () => Sx.WrappingText(fontSize: 12), text: () => _stageFileImportError)
                ),
                EditorShow(
                    () => !_importingStageFile,
                    () => new[]
                    {
                        OperatingSystem.IsBrowser() ? null : Button.Create(() => "IMPORT STAGE .TXT", OpenStageFilePicker),
                        OwnedAssetImport.Build(
                            () => _showNewStageDialog && !_editorDisposed && !_importingStageFile,
                            () => _newStageSession,
                            () => "Stage",
                            () => _newStageName,
                            ImportOwnedStageAsync,
                            CloseNewStageDialog,
                            () =>
                            {
                                if (_importingStageFile || string.IsNullOrWhiteSpace(_newStageName))
                                    return;
                                var start = _newStageStartPartIndex
                                            > 0 ? _newStageStartPartOptions[_newStageStartPartIndex] : null;
                                var name = _newStageName.Trim().Replace('\\', '/');

                                if (!EditorAssetPath.IsValid(name))
                                {
                                    GameSparker.MessageWindow.ShowMessage(
                                        "New Stage",
                                        "Enter a relative stage path such as nfm1/ts."
                                    );

                                    return;
                                }

                                CreateEmptyStage(name, start);
                                CloseNewStageDialog();
                            },
                            (label, submit) => Sx.View(
                                style: () => Sx.Styles(flexDirection: FlexDirection.Row, gapColumn: 8),
                                children: [
                                    CompactButton(label, submit, style: CompactStyle(minHeight: 26)),
                                    ActionButton("CANCEL", CloseNewStageDialog)
                                ]
                            )
                        )
                    },
                    () => ActionButton("CANCEL", CloseNewStageDialog)
                )
            ]
        );

    private void OpenStagePicker()
    {
        RefreshAvailableStages();
        _showLoadStageDialog.Value = true;
    }

    private Node LoadStageDialog() => EditorFilePicker.Build(
        "stage",
        "data/stages/user",
        () => _showLoadStageDialog.Value,
        () => _showLoadStageDialog.Value = false,
        () => _availableStages.Value,
        RefreshAvailableStages,
        _openStageInNewTab,
        OpenSelectedStage,
        file =>
        {
            var slash = file.IndexOf('/');

            return slash < 0 ? "" : file[..slash];
        },
        file => file,
        modalStyle: () => Sx.Styles(backgroundColor: new Color(3, 8, 20, 200), zIndex: 60)
    );

    private void OpenSelectedStage(string file)
    {
        var target = _openStageInNewTab.Value || FindOpenStageTab(file) >= 0 ? null : ActiveTab;

        void Open()
        {
            var replacement = target is null ? null : new StageTabReplacement(
                target,
                target.IsDirty ? BuildStageText() : null,
                target.CodeDraft
            );
            _showLoadStageDialog.Value = false;
            _ = LoadStageAsync(file, replacement: replacement);
        }

        if (target is not { IsDirty: true })
        {
            Open();

            return;
        }

        var hasDraft = target.CodeDraft is not null;
        GameSparker.MessageWindow.ShowCustom(
            "Unsaved changes",
            $"'{target.TabName}' has unsaved changes.",
            [hasDraft ? "Review Draft" : "Save and Open", "Discard and Open", "Cancel"],
            result =>
            {
                if (!_showLoadStageDialog.Value || !ReferenceEquals(ActiveTab, target))
                    return;

                if (result == MessageWindow.MessageResult.Custom2)
                    Open();
                else if (result == MessageWindow.MessageResult.Custom1)
                {
                    if (hasDraft)
                    {
                        _showLoadStageDialog.Value = false;
                        OpenStageCode();
                    }
                    else if (SaveVisualStage(target))
                        Open();
                }
            }
        );
    }

    private Node ExportDialog()
        => Dialog(
            () => _showExportDialog,
            "EXPORT TOP-DOWN",
            () => [
                NumberField("Width", () => _exportWidth, value => _exportWidth = (int)value),
                NumberField("Height", () => _exportHeight, value => _exportHeight = (int)value),
                NumberField("Padding", () => _exportPadding, value => _exportPadding = (int)value),
                EditorText(
                    style: () => Sx.TextStyles(fontSize: 11, foregroundColor: new Color(255, 255, 255, 110)),
                    text: () => _exportResultMessage
                ),
                DialogButtons(
                    "EXPORT",
                    () => { _exportRequested = true; Touch(); },
                    () => { _showExportDialog = false; Touch(); }
                )
            ]
        );

    private void OpenStagePublishing()
    {
        if (ActiveTab is not { } tab)
            return;

        if (tab.CodeDraft is not null)
        {
            OpenStageCode();
            _stageCodeError.Value = "Save the code draft before publishing or exporting the stage.";
            Touch();

            return;
        }

        if (BuildStageText() is null)
        {
            GameSparker.MessageWindow.ShowMessage("Publish unavailable", "The stage could not be prepared.");

            return;
        }

        _publish.Open(
            AssetKind.Stage,
            tab.TabName,
            publication => PublishStageAsync(tab, publication),
            name => ReferenceEquals(ActiveTab, tab)
                    && tab.CodeDraft is null
                    && BuildStageText() is { } serialized
                    && SnapshotStage(tab, GetStageSource(tab, serialized)) is { } stage
                        ? ArchivePublisher.ExportLocalStage(stage, name)
                : null
        );
    }

    private async Task<AssetUploadResult> PublishStageAsync(StageEditorTab tab, ArchivePublication publication)
    {
        if (!ReferenceEquals(ActiveTab, tab) || tab.CodeDraft is not null || BuildStageText() is not { } serialized)
            return new(false, "The stage could not be prepared.", null);

        var source = GetStageSource(tab, serialized);
        var publishedSource = StageSourceMerge.WithDefaultName(source, publication.Name);
        var addedName = source != publishedSource;

        if (addedName && publication.Name.IndexOfAny([')', '|', '\r', '\n']) >= 0)
            return new(false, "The stage name cannot contain a closing parenthesis, a vertical bar, or a line break.", null);
        if (SnapshotStage(tab, publishedSource) is not { } stage)
            return new(false, "The stage could not be prepared.", null);

        var result = await ArchivePublisher.PublishStageAsync(stage, publication);

        if (!result.Success || !addedName)
            return result;

        await LoadingWork.NextFrame;

        if (!_editorDisposed
            && ReferenceEquals(ActiveTab, tab)
            && tab.CodeDraft is null
            && BuildStageText() == serialized
            && GetStageSource(tab, serialized) == source
            && tab.Stage is { } liveStage)
        {
            tab.TabName = liveStage.Name = liveStage.StageLoader.Name = stage.Name;
            tab.SourceText = publishedSource;
            tab.SourceBaseline = BuildStageText();
            tab.HasUnsavedChanges = true;
            Touch();
        }

        return result;
    }

    private StageLoader? SnapshotStage(StageEditorTab tab, string source)
    {
        var id = "user/" + (tab.StageFileName ?? ConvertStageNameToFilename(tab.TabName));

        try
        {
            var stage = StageLoader.FromLines(id, source.Split('\n'));
            stage.EmbeddedMusic = tab.Stage?.StageLoader.EmbeddedMusic;

            return stage;
        }
        catch (Exception ex)
        {
            Logging.Warning($"Could not snapshot the stage: {ex.Message}");

            return null;
        }
    }

    private Node ExitDialog()
        => Dialog(
            () => _showExitWarningDialog,
            "UNSAVED CHANGES",
            () => [
                EditorText(style: () => Sx.TextStyles(fontSize: 12), text: () => "One or more stages have unsaved changes."),
                DialogButtons(
                    "EXIT WITHOUT SAVING",
                    () => { _showExitWarningDialog = false; GameSparker.ReturnToMainMenu(); },
                    () => { _showExitWarningDialog = false; Touch(); }
                )
            ]
        );

    private Node CloseTabDialog()
        => Dialog(
            () => _showCloseTabWarningDialog,
            "CLOSE TAB?",
            () => [
                EditorText(style: () => Sx.TextStyles(fontSize: 12), text: () => "This stage has unsaved changes."),
                DialogButtons(
                    "CLOSE WITHOUT SAVING",
                    () =>
                    {
                        if (_tabToClose >= 0)
                            PerformCloseTab(_tabToClose);
                        _tabToClose = -1;
                        _showCloseTabWarningDialog = false;
                        Touch();
                    },
                    () => { _tabToClose = -1; _showCloseTabWarningDialog = false; Touch(); }
                )
            ]
        );

    private Node RenameGroupDialog()
        => Dialog(
            () => _showRenameGroupDialog,
            "RENAME GROUP",
            () => [
                EditorField(
                    () => _renameGroupBuffer,
                    value => { _renameGroupBuffer = value; Touch(); },
                    () => "Group name"
                ),
                DialogButtons(
                    "RENAME",
                    () =>
                    {
                        if (ActiveTab is { } tab && tab.HierarchyGroups.GetValueOrDefault(_groupContextMenuGroupId) is { } group)
                        {
                            if (!string.IsNullOrWhiteSpace(_renameGroupBuffer))
                                group.Name = _renameGroupBuffer;
                            tab.HasUnsavedChanges = true;
                        }

                        _showRenameGroupDialog = false;
                        Touch();
                    },
                    () => { _showRenameGroupDialog = false; Touch(); }
                )
            ]
        );

    private Node Dialog(Func<bool> open, string title, Func<Node[]> content)
        => Modal(
            Observe(open),
            () => DialogPanel(
                () => [
                    Sx.Text(
                        style: () => Sx.TextStyles(fontSize: 16, fontStyle: FontStyle.Bold, foregroundColor: Blue),
                        text: () => title
                    ),
                    .. content()
                ],
                style: () => Sx.Styles(
                    maxHeight: 90.Percent(),
                    overflow: Overflow.Hidden,
                    gapRow: 8,
                    paddingTop: 16,
                    paddingBottom: 16,
                    paddingLeft: 18,
                    paddingRight: 18,
                    backgroundColor: new Color(12, 22, 42, 250),
                    borderColor: new Color(128, 170, 255, 90),
                    borderRadius: 10
                )
            ),
            style: () => Sx.Styles(backgroundColor: new Color(3, 8, 20, 200), zIndex: 60),
            name: () => $"Stage dialog {title}"
        );

    private Node DialogButtons(string confirm, Action onConfirm, Action onCancel)
        => Sx.View(
            style: () => Sx.Styles(flexDirection: FlexDirection.Row, gapColumn: 8),
            children: [ActionButton(confirm, onConfirm), ActionButton("CANCEL", onCancel)]
        );

    private Node RectSelectionOverlay()
        => Sx.View(
            style: () =>
            {
                _ = _uiRevision.Value;
                var (minX, minY, maxX, maxY) = RectSelectionBounds();

                // Mouse coordinates are window pixels; style lengths are multiplied by G.Scale.
                var scale = Math.Max(TheGraphics.G.Scale, 0.01f);

                return Sx.Styles(
                    position: Position.Absolute,
                    left: minX / scale,
                    top: minY / scale,
                    width: (maxX - minX) / scale,
                    height: (maxY - minY) / scale,
                    display: _isRectSelecting && maxX > minX && maxY > minY ? Display.Flex : Display.None,
                    pointerEvents: false,
                    backgroundColor: new Color(66, 150, 250, 40),
                    borderTop: 1,
                    borderBottom: 1,
                    borderLeft: 1,
                    borderRight: 1,
                    borderColor: new Color(66, 150, 250, 230)
                );
            }
        );
}
