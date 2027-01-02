using System.Globalization;
using NFMWorld.DriverInterface;
using NFMWorld.DriverInterface.DriverInterface;
using NFMWorld.Platform.SDL3;
using NFMWorld.Reactor;
using NFMWorld.Reactor.CodeEditing;
using NFMWorld.Reactor.Sx;
using NFMWorld.UI.Components;
using NFMWorld.Accounts;
using NFMWorldLibrary;
using NFMWorldLibrary.FixedMath;
using NFMWorldLibrary.Rad;
using NFMWorldLibrary.Radpack;
using NFMWorldLibrary.Util;
using SignalsDotnet;
using static NFMWorld.UI.Components.EditorPalette;
using static NFMWorld.UI.Components.EditorControls;

namespace NFMWorld.UI.Routes;

/// <summary>
/// The model editor's 2D chrome: file actions, open-model tabs, the code and polygon
/// editors, and the viewport control panel. The 3D viewport and picking stay in
/// <see cref="ModelEditorPhase"/>.
/// </summary>
public sealed partial class ModelEditorView
{
    private readonly ModelEditorPhase _phase;

    // The renderer only re-reads an accessor when a signal it read changes, so every
    // accessor that depends on the phase's mutable tab state reads this first.
    private readonly Signal<int> _revision = new(0);
    private readonly Signal<ModelEditorTab?> _activeTab = new(null);
    private readonly Signal<int> _contentVersion = new(0);
    private readonly Signal<int> _polygonVersion = new(0);

    private readonly Signal<BottomTab> _bottomTab = new(BottomTab.Controls);
    private readonly Signal<ModelEditorTab?> _renameModel = new(null);
    private readonly Signal<string> _renamePath = new("");
    private readonly Signal<bool> _newModelOpen = new(false);
    private readonly Signal<bool> _loadOpen = new(false);
    private readonly Signal<bool> _copyStatsOpen = new(false);
    private readonly Signal<bool> _copyOnlyMissing = new(false);
    private readonly ArchivePublishDialog _publish = new();
    private readonly Signal<ModelEditorTab.ModelTypeEnum> _newType = new(ModelEditorTab.ModelTypeEnum.Car);
    private readonly Signal<string> _newName = new("");
    private int _newModelSession;
    private readonly Signal<bool> _newModelFileImporting = new(false);
    private readonly Signal<bool> _newOpenInTab = new(true);
    private readonly Signal<bool> _newImport = new(false);
    private readonly Signal<int> _newReference = new(0);
    private readonly Signal<bool> _loadOpenInTab = new(true);
    private readonly Signal<IReadOnlyList<string>> _loadFiles = new([]);
    private readonly Signal<string> _scaleXField = new("100");
    private readonly Signal<string> _scaleYField = new("100");
    private readonly Signal<string> _scaleZField = new("100");
    private readonly Signal<string> _scaleDivField = new("10");
    private readonly Signal<bool> _divIsIdiv = new(false);
    private readonly Signal<int> _scaleStateVersion = new(0);
    private readonly Signal<int> _selectedWheelIndex = new(0);
    private readonly Signal<int> _wheelStateVersion = new(0);
    private readonly Signal<string> _wheelX = new("0");
    private readonly Signal<string> _wheelY = new("0");
    private readonly Signal<string> _wheelZ = new("0");
    private readonly Signal<string> _wheelWidth = new("10");
    private readonly Signal<string> _wheelHeight = new("10");
    private readonly Signal<string> _wheelRotates = new("0");
    private readonly Signal<string> _wheelCamber = new("0");
    private readonly Signal<string> _wheelToe = new("0");
    private readonly Signal<string> _rimR = new("140");
    private readonly Signal<string> _rimG = new("140");
    private readonly Signal<string> _rimB = new("140");
    private readonly Signal<string> _rimSize = new("20");
    private readonly Signal<string> _rimDepth = new("20");
    private readonly Signal<bool> _rimShiny = new(false);
    private readonly Signal<int> _statsStateVersion = new(0);
    private readonly Dictionary<string, Signal<string>> _statFields = CreateStatSignals();

    private bool _statsApplyPending;
    private long _statsApplyDue;
    private ModelEditorTab? _statsApplyTab;
    private bool _statsApplying;

    private readonly Signal<int> _testDriveMode = new(1);
    private readonly Signal<bool> _mirrorWheelEdit = new(true);
    private readonly Signal<bool> _gizmoVisible = new(false);
    private readonly Signal<Vector2> _gizmoOrigin = new(Vector2.Zero);
    private readonly Signal<Vector2> _gizmoX = new(Vector2.Zero);
    private readonly Signal<Vector2> _gizmoY = new(Vector2.Zero);
    private readonly Signal<Vector2> _gizmoZ = new(Vector2.Zero);

    /// <summary>Box face centres on screen: -X, +X, -Y, +Y, -Z, +Z. Null while hidden.</summary>
    private readonly Signal<Vector2?>[] _gizmoFaces =
        [.. Enumerable.Range(0, 6).Select(_ => new Signal<Vector2?>(null))];

    private readonly Signal<GizmoTarget> _gizmoTarget = new(GizmoTarget.Wheel);
    private int _gizmoAxis = -1;

    /// <summary>The dragged box face, -1 or 1, or 0 while an arrow is dragged.</summary>
    private int _gizmoFace;
    private Vector2 _gizmoDragStart;
    private Vector2 _gizmoAxisVector;
    private ModelEditorPhase.WheelSpec _gizmoStartSpec;
    private int _gizmoStartRadius;
    private int _gizmoStartOffset;
    private (int Radius, int Offset) _gizmoBoxValue;

    private readonly Signal<Color3> _paintColor = new(new Color3(200, 30, 30));
    private readonly Signal<bool> _paintMode = new(false);
    private (int Line, string Message)? _pendingErrorLine;

    private bool _rimApplyPending;
    private long _rimApplyDue;
    private ModelEditorTab? _rimApplyTab;

    private readonly List<TextSnapshot> _undoHistory = [];
    private readonly List<TextSnapshot> _redoHistory = [];
    private bool _historySuspended;
    private bool _lastHistoryCoalesced;
    private long _lastHistoryAt;
    private CodeEditor? _codeEditor;
    private CodeEditor? _polygonEditor;

    private const int MaxHistoryEntries = 200;
    private const long HistoryCoalesceMs = 700;

    private readonly Signal<ConfirmRequest?> _confirm = new(null);
    private readonly Signal<ErrorRequest?> _error = new(null);


    private static readonly Styles BarStyle = new()
    {
        Position = Position.Absolute,
        Left = 0,
        Right = 0,
        Top = 0,
        Height = 46,
        FlexDirection = FlexDirection.Row,
        AlignItems = Align.Center,
        PaddingLeft = 14,
        PaddingRight = 14,
        GapColumn = 8,
        GapRow = 8,
        BackgroundColor = Bar,
        BorderBottom = 1,
        BorderColor = Border,
        ZIndex = 10,
    };

    private static readonly Styles TabStripStyle = new()
    {
        Position = Position.Absolute,
        Left = 0,
        Right = 0,
        Top = 46,
        Height = 32,
        Overflow = Overflow.Scroll,
        FlexDirection = FlexDirection.Row,
        AlignItems = Align.Stretch,
        PaddingLeft = 8,
        PaddingRight = 8,
        PaddingBottom = 6,
        GapColumn = 4,
        GapRow = 4,
        BackgroundColor = new Color(6, 12, 24, 220),
        BorderBottom = 1,
        BorderColor = new Color(128, 170, 255, 45),
        ZIndex = 10,
    };

    private const float BottomPanelHeight = 172;

    private static readonly string[] TestDriveModes = ["Alone", "With other cars"];

    private static readonly string[] EngineOptions =
    [
        "Normal Engine", "V8 Engine", "Retro Engine", "Power Engine",
        "Diesel Engine", "Track Engine", "Rocket Engine"
    ];

    private static readonly string[] StatKeys =
    [
        "class", "name", "enginesignature",
        "switsX", "switsY", "switsZ", "acelfX", "acelfY", "acelfZ",
        "handb", "airs", "airc", "turn", "grip", "bounce", "simag", "moment",
        "comprad", "push", "revpush", "lift", "revlift", "powerloss", "flipy",
        "msquash", "clrad", "dammult", "maxmag", "dishandle", "outdam",
        "turnradius", "roadgrip", "offroadgrip", "offtrackgrip"
    ];

    private const float GizmoAxisLength = 64f;
    private const float GizmoFaceSize = 10f;

    private static readonly Color[] GizmoColors = [new(235, 80, 80), new(80, 210, 120), new(80, 140, 255)];
    private static readonly string[] GizmoAxisNames = ["x", "y", "z"];

    public enum GizmoTarget
    {
        Wheel,
        Box,
        Attachment
    }

    private sealed class LiveEditorTicker(ModelEditorView view) : View
    {
        protected override void GameTick()
        {
            base.GameTick();
            view.TickLiveEdits();
        }
    }

    private sealed record TextSnapshot(string Text, IReadOnlyList<Selection> Selections);

    private enum BottomTab
    {
        Controls,
        Render,
        Color,
        Scale,
        Wheels,
        Stats,
        Physics,
        TestDrive
    }

    private sealed record ConfirmRequest(string Title, string Message, IReadOnlyList<ConfirmAction> Actions);

    private sealed record ConfirmAction(string Label, Action Run);

    private sealed record ErrorRequest(string Title, string Message, int? Line = null);

    /// <summary>The editor panels that dock over the left of the viewport (code and polygon).</summary>
    private Styles LeftPanelStyle => new()
    {
        Position = Position.Absolute,
        Top = 86,
        Left = 10,
        Bottom = BottomPanelHeight + 10,
        Width = MeasurementWidthHeight.Percent(40),
        MinWidth = 340,
        MaxWidth = 600,
        FlexDirection = FlexDirection.Column,
        BackgroundColor = Panel,
        BorderTop = 1,
        BorderBottom = 1,
        BorderLeft = 1,
        BorderRight = 1,
        BorderColor = Border,
        BorderRadius = 10,
        ZIndex = 10,
    };

    public ModelEditorView(ModelEditorPhase phase)
    {
        _phase = phase;
    }

    /// <summary>Any modal or the polygon editor has the screen, so the viewport must not.</summary>
    public bool ModalOpen => _newModelOpen.Value
                             || _renameModel.Value is not null
                             || _loadOpen.Value
                             || _copyStatsOpen.Value
                             || _publish.IsOpen
                             || _confirm.Value is not null
                             || _error.Value is not null;

    /// <summary>Whether the left dock (code or polygon editor) is covering part of the viewport.</summary>
    public bool LeftPanelOpen => _phase.ActiveTab is { } tab && (tab.TextEditorExpanded || tab.ShowPolygonEditor);

    private bool HasDocument => _activeTab.Value is not null;

    /// <summary>Whether the Wheels tab is showing, for the 3D wheel highlight.</summary>
    public bool WheelsTabActive => _bottomTab.Value == BottomTab.Wheels;

    public int HighlightedWheelIndex => _selectedWheelIndex.Value;

    /// <summary>Clicks in the viewport paint polygons instead of selecting them.</summary>
    public bool PaintModeActive => _paintMode.Value && _bottomTab.Value == BottomTab.Color;

    public void Refresh() => _revision.Value = _revision.Value + 1;

    /// <summary>Screen-space gizmo update from the 3D pass. Axis vectors are per raw source unit.</summary>
    public void UpdateTransformGizmo(GizmoTarget target, Vector2 origin, Vector2 axisX, Vector2 axisY, Vector2 axisZ)
    {
        if (_gizmoTarget.Value != target)
        {
            _gizmoTarget.Value = target;
            _gizmoAxis = -1;
            HideGizmoFaces();
        }

        _gizmoVisible.Value = true;
        _gizmoOrigin.Value = origin;
        _gizmoX.Value = axisX;
        _gizmoY.Value = axisY;
        _gizmoZ.Value = axisZ;
    }

    public void SetGizmoFace(int axis, int side, Vector2? position)
        => _gizmoFaces[FaceIndex(axis, side)].Value = position;

    public void HideTransformGizmo()
    {
        _gizmoVisible.Value = false;
        HideGizmoFaces();
    }

    private void HideGizmoFaces()
    {
        foreach (var face in _gizmoFaces)
            face.Value = null;
    }

    private static int FaceIndex(int axis, int side) => axis * 2 + (side > 0 ? 1 : 0);

    /// <summary>Applies debounced edits that outlive the Wheels tab being unmounted.</summary>
    private void TickLiveEdits()
    {
        SelectPendingErrorLine();
        var now = System.Environment.TickCount64;

        if (_statsApplyPending && now >= _statsApplyDue)
        {
            _statsApplyPending = false;
            if (ReferenceEquals(_phase.ActiveTab, _statsApplyTab))
                ApplyStats(reportErrors: false, coalesce: true);
        }

        if (!_rimApplyPending || now < _rimApplyDue)
            return;

        _rimApplyPending = false;

        if (!ReferenceEquals(_phase.ActiveTab, _rimApplyTab))
            return;

        ApplyRims(live: true);
    }

    private void ScheduleRimApply()
    {
        _rimApplyPending = true;
        _rimApplyTab = _phase.ActiveTab;
        _rimApplyDue = System.Environment.TickCount64 + 180;
    }

    private void ClearHistory()
    {
        _undoHistory.Clear();
        _redoHistory.Clear();
        _lastHistoryCoalesced = false;
    }

    /// <summary>Snapshots the active tab before a change. Coalesces bursts of typing/dragging.</summary>
    private void PushHistory(bool coalesce)
    {
        if (_historySuspended || _phase.ActiveTab is not { })
            return;

        var now = System.Environment.TickCount64;

        if (coalesce && _lastHistoryCoalesced && now - _lastHistoryAt <= HistoryCoalesceMs)
        {
            _lastHistoryAt = now;

            return;
        }

        _undoHistory.Add(CaptureSnapshot());
        if (_undoHistory.Count > MaxHistoryEntries)
            _undoHistory.RemoveAt(0);
        _redoHistory.Clear();
        _lastHistoryCoalesced = coalesce;
        _lastHistoryAt = now;
    }

    private TextSnapshot CaptureSnapshot()
    {
        var text = _phase.ActiveTab?.TextContent ?? "";
        var editor = LiveCodeEditor();

        return new TextSnapshot(text, editor?.Selections.ToArray() ?? []);
    }

    private void ScrollCodeToStart()
        => LiveCodeEditor()?.SetSelections([new Selection(default, default)], reveal: true);

    /// <summary>The code editor only exists while its panel is mounted.</summary>
    private CodeEditor? LiveCodeEditor()
    {
        var tab = _phase.ActiveTab;

        return tab is { TextEditorExpanded: true, ShowPolygonEditor: false } ? _codeEditor : null;
    }

    public void UndoDocument()
    {
        if (_historySuspended || _phase.ActiveTab is not { } tab || _undoHistory.Count == 0)
            return;

        _redoHistory.Add(CaptureSnapshot());
        var entry = _undoHistory[^1];
        _undoHistory.RemoveAt(_undoHistory.Count - 1);
        ApplySnapshot(tab, entry);
        _lastHistoryCoalesced = false;
    }

    public void RedoDocument()
    {
        if (_historySuspended || _phase.ActiveTab is not { } tab || _redoHistory.Count == 0)
            return;

        _undoHistory.Add(CaptureSnapshot());
        var entry = _redoHistory[^1];
        _redoHistory.RemoveAt(_redoHistory.Count - 1);
        ApplySnapshot(tab, entry);
        _lastHistoryCoalesced = false;
    }

    private void ApplySnapshot(ModelEditorTab tab, TextSnapshot entry)
    {
        _historySuspended = true;

        try
        {
            tab.TextContent = entry.Text;

            if (LiveCodeEditor() is { } editor)
            {
                editor.SetTextExternal(entry.Text, preserveScroll: true);
                if (entry.Selections.Count > 0)
                    editor.SetSelections(entry.Selections);
            }

            if (_phase.ReloadActiveTabFromText() is { } error)
                ShowError("Undo", error, tab.ParseErrorLine);

            tab.TextEditorDirty = !string.Equals(tab.TextContent, tab.SavedText, StringComparison.Ordinal);

            // Rebuild the docks so their local edit fields re-read the restored source.
            _scaleStateVersion.Value++;
            _wheelStateVersion.Value++;
            _statsStateVersion.Value++;
            Refresh();
        }
        finally
        {
            _historySuspended = false;
        }
    }

    /// <summary>The active tab changed identity: reload the editors' external text.</summary>
    public void OnActiveTabChanged()
    {
        ClearHistory();
        _copyStatsOpen.Value = false;
        _pendingErrorLine = null;
        _activeTab.Value = _phase.ActiveTab;
        if (_phase.ActiveTab is { } active
            && (active.ModelType == ModelEditorTab.ModelTypeEnum.Wheel
                && _bottomTab.Value is BottomTab.Wheels or BottomTab.Stats or BottomTab.Physics or BottomTab.TestDrive
                || active.ModelType == ModelEditorTab.ModelTypeEnum.Skin
                && _bottomTab.Value is BottomTab.Stats or BottomTab.Physics or BottomTab.TestDrive))
            _bottomTab.Value = BottomTab.Controls;
        _contentVersion.Value++;
        _polygonVersion.Value++;
        _scaleStateVersion.Value++;
        _wheelStateVersion.Value++;
        _statsStateVersion.Value++;
        _statsApplyPending = false;
        _statsApplyTab = null;
        Refresh();
    }

    public void OnPolygonContentChanged() => _polygonVersion.Value++;

    /// <summary>The model's source text changed outside the code editor (polygon apply).</summary>
    public void OnContentChanged()
    {
        _contentVersion.Value++;
        if (!_statsApplying)
            _statsStateVersion.Value++;
    }

    internal void CancelPublishSignIn() => _publish.CancelSignIn();

    /// <summary>Escape: close the topmost dialog, else report false so the phase can exit.</summary>
    public bool HandleEscape()
    {
        if (_codeEditor?.ConsumeHandledKey(Key.Escape) == true
            || _polygonEditor?.ConsumeHandledKey(Key.Escape)
            == true)
            return true;

        if (_error.Value is not null)
        {
            _error.Value = null;

            return true;
        }

        if (_confirm.Value is not null)
        {
            _confirm.Value = null;

            return true;
        }

        if (_renameModel.Value is not null)
        {
            _renameModel.Value = null;

            return true;
        }

        if (_newModelOpen.Value)
        {
            _newModelOpen.Value = false;

            return true;
        }

        if (_loadOpen.Value)
        {
            _loadOpen.Value = false;

            return true;
        }

        if (_copyStatsOpen.Value)
        {
            _copyStatsOpen.Value = false;

            return true;
        }

        if (_publish.IsOpen)
        {
            _publish.Close();

            return true;
        }

        if (_phase.ActiveTab is { ShowPolygonEditor: true })
        {
            RequestClosePolygonEditor();

            return true;
        }

        return false;
    }

    public Node Build()
    {
        ClearHistory();
        _activeTab.Value = _phase.ActiveTab;
        _contentVersion.Value++;
        _polygonVersion.Value++;
        _statsStateVersion.Value++;

        return Sx.View(
            style: () => Sx.Styles(
                position: Position.Absolute,
                left: 0,
                top: 0,
                right: 0,
                bottom: 0,
                backgroundColor: HasDocument ? null : new Color(7, 14, 28)
            ),
            children:
            [
                TopBar(),
                TabStrip(),
                Sx.Show(
                    () => HasDocument,
                    () => new object?[]
                    {
                        SelectionPanel(),
                        CodePanel(),
                        BottomPanel(),
                        PolygonEditorDialog(),
                        TransformGizmoOverlay(),
                        TransformGizmoHandles()
                    }
            ),
            NewModelDialog(),
            RenameModelDialog(),
            LoadModelDialog(),
            CopyStatsDialog(),
            _publish.Build(),
            ConfirmDialog(),
            ErrorDialog(),
            new LiveEditorTicker(this)
            {
                Styles = Sx.Styles(
                    position: Position.Absolute,
                    width: 0,
                    height: 0,
                    pointerEvents: false
                )
                }
        ]
            );
    }

    // ── Chrome ─────────────────────────────────────────────────────────

    private Node TopBar() => Sx.View(
        style: () => BarStyle,
        children:
        [
            Sx.Text(
                style: () => Sx.TextStyles(
                    fontSize: 18,
                    fontFamily: FontFamily.Adventure,
                    fontStyle: FontStyle.Bold,
                    foregroundColor: Blue
                ),
                layout: () => Sx.Styles(flexShrink: 0),
                text: () => "MODEL EDITOR"
            ),
            Sx.View(style: () => Sx.Styles(flexGrow: 1)),
            Sx.Show(
                () => HasDocument,
                () => Button.Create(
                    () => "CODE",
                    ToggleCodeEditor,
                    active: () =>
                    {
                        _ = _revision.Value;

                        return _phase.ActiveTab is { TextEditorExpanded: true, ShowPolygonEditor: false };
                    },
                    size: ButtonSize.Sm,
                    style: () => Sx.Styles(minWidth: 68, flexShrink: 0)
                )
            ),
            ToolbarButton("NEW", OpenNewModelDialog, ButtonVariant.Primary, name: "Model editor NEW"),
            ToolbarButton("OPEN", OpenLoadDialog, name: "Model editor OPEN"),
            Sx.Show(
                () =>
                {
                    _ = _revision.Value;

                    return !OperatingSystem.IsBrowser() && _phase.ActiveTab?.Object is not null;
                },
                () => ToolbarButton("EXPORT .OBJ", ExportObj, name: "Model editor EXPORT OBJ")
            ),
            Sx.Show(() => HasDocument, () => ToolbarButton("PUBLISH", PublishActiveModel, name: "Model editor PUBLISH")),
            Sx.Show(
                () => { _ = _revision.Value; return ModelEditorPhase.GetLocalModelFile(_phase.ActiveTab) is not null; },
                () => new object?[]
                {
                    ToolbarButton("RENAME / MOVE", OpenRenameModel, name: "Model editor RENAME"),
                    ToolbarButton("DELETE MODEL", RequestDeleteModel, ButtonVariant.Danger)
                }
        ),
        ToolbarButton("BACK TO MENU", RequestExit, name: "Model editor BACK TO MENU")
    ]
        );


    private Node TabStrip() => Sx.View(
        style: () => TabStripStyle,
        onmount: view => view.MouseScrolled = e => view.TryScroll(e.Delta.Y, 0),
        // Snapshot: RenderScope.Bind compares the computed value by equality, and the
        // phase's tab list keeps its identity, so returning it directly would never
        // rebuild the rows after a tab was opened.
        children: Sx.For(
            each: () =>
            {
                _ = _revision.Value;

                return _phase.Tabs.ToList();
            },
            row: (tab, _) => TabChip(tab)
        )
    );

    private Node TabChip(ModelEditorTab tab) => DocumentTab(
        () => { _ = _revision.Value; return tab.GetDisplayName(); },
        () => { _ = _revision.Value; return _phase.ActiveTab == tab; },
        () => _phase.SetActiveTab(IndexOfTab(tab)),
        () => RequestCloseTab(IndexOfTab(tab)),
        appearance: EditorTabAppearance.Rounded,
        keyboardNavigation: false
    );

    private int IndexOfTab(ModelEditorTab tab)
    {
        for (var i = 0; i < _phase.Tabs.Count; i++)

            if (ReferenceEquals(_phase.Tabs[i], tab))
                return i;

        return -1;
    }

    // ── Selection / edit mode ──────────────────────────────────────────

    private Node SelectionPanel() => Sx.Show(
        when: () =>
        {
            _ = _revision.Value;

            return _phase.ActiveTab?.Object != null;
        },
        then: () => Sx.View(
            style: () => Sx.Styles(
                position: Position.Absolute,
                top: 86,
                right: 10,
                width: 380,
                flexDirection: FlexDirection.Column,
                gapRow: 6,
                paddingTop: 10,
                paddingBottom: 10,
                paddingLeft: 12,
                paddingRight: 12,
                backgroundColor: Panel,
                borderTop: 1,
                borderBottom: 1,
                borderLeft: 1,
                borderRight: 1,
                borderColor: Border,
                borderRadius: 10,
                zIndex: 10
            ),
            children:
            [
                Sx.Show(
                    when: () =>
                    {
                        _ = _revision.Value;

                        return _phase.ActiveTab?.ModelType == ModelEditorTab.ModelTypeEnum.Stage;
                    },
                    then: () => Sx.View(
                        style: () => Sx.Styles(
                            flexDirection: FlexDirection.Row,
                            alignItems: Align.Center,
                            gapColumn: 8,
                            gapRow: 8
                        ),
                        children:
                        [
                            Sx.Text(
                                style: () => Sx.TextStyles(fontSize: 12, foregroundColor: TextBlue),
                                text: () => "EDIT MODE"
                            ),
                            ModeButton("POLYGON", ModelEditorTab.EditModeEnum.Polygon),
                            ModeButton("COLLISION", ModelEditorTab.EditModeEnum.Collision),
                            ModeButton("ATTACHMENTS", ModelEditorTab.EditModeEnum.Attachment)
                        ]
                    )
                ),
                Sx.Text(
                    style: () => Sx.TextStyles(
                        fontSize: 12,
                        foregroundColor: TextBlue,
                        breakType: BreakType.Word,
                        overflowBehavior: OverflowBehavior.ContinueVertically
                    ),
                    layout: () => Sx.Styles(width: "100%"),
                    text: SelectionText
                ),
                AttachmentControls(),
                Sx.View(
                    style: () => Sx.Styles(flexDirection: FlexDirection.Row, flexWrap: Wrap.Wrap, gapColumn: 8, gapRow: 8),
                    children:
                    [
                        Sx.Show(
                            () => HasSelection() && SelectedBodyCount() < 2 && !AttachmentMode(),
                            then: () => Button.Create(
                                () => _phase.ActiveTab?.EditMode == ModelEditorTab.EditModeEnum.Collision
                                    ? "EDIT COLLISION"
                                    : "EDIT PIECE",
                                EditSelectedPiece,
                                ButtonVariant.Primary,
                                size: ButtonSize.Sm
                            )
                        ),
                        Sx.Show(
                            () => SelectedBodyCount() > 0,
                            then: () => new[]
                            {
                                PieceButton("DELETE", DeleteSelectedPolygons),
                                PieceButton("MIRROR X", () => MirrorSelectedPolygons(0)),
                                PieceButton("MIRROR Y", () => MirrorSelectedPolygons(1)),
                                PieceButton("MIRROR Z", () => MirrorSelectedPolygons(2))
                            }
                        ),
                        Sx.Show(
                            () => HasSelection(),
                            then: () => Button.Create(
                                () => "DESELECT",
                                _phase.ClearSelection,
                                variant: ButtonVariant.Ghost,
                                size: ButtonSize.Sm
                            )
                        )
                    ]
                )
            ]
        )
    );

    private static Node PieceButton(string label, Action action)
        => Button.Create(() => label, action, size: ButtonSize.Sm, name: () => "Model piece " + label);

    private int SelectedBodyCount()
    {
        _ = _revision.Value;

        return _phase.ActiveTab is { Object: not null, EditMode: ModelEditorTab.EditModeEnum.Polygon } tab
            ? tab.SelectedPolygons.Count
            : 0;
    }

    public void DeleteSelectedPolygons()
    {
        if (SelectedBodyCount() == 0)
            return;
        PushHistory(coalesce: false);
        if (_phase.DeleteSelectedPolygons() is { } error)
            ShowError("Delete", error);
    }

    private void MirrorSelectedPolygons(int axis)
    {
        PushHistory(coalesce: false);
        if (_phase.MirrorSelectedPolygons(axis) is { } error)
            ShowError("Mirror", error);
    }

    private void PaintPolygons(IReadOnlySet<int> polygons)
    {
        var color = _paintColor.Value;

        if (_phase.ActiveTab?.Object is not { } model
            || polygons.All(index => index < model.Mesh.Polys.Length
                                     && model.Mesh.Polys[index] is { PolyType: not PolyType.CGround } poly
                                     && poly.Color == color
            ))
            return;

        PushHistory(coalesce: false);
        if (_phase.RecolorPolygons(polygons, color) is { } error)
            ShowError("Paint", error);
    }

    public void PaintPolygon(int index, bool pickColor)
    {
        if (pickColor)
            PickPaintColor(index);
        else
            PaintPolygons(new HashSet<int> { index });
    }

    private void PickPaintColor(int index)
    {
        if (_phase.ActiveTab?.Object is { } model && index >= 0 && index < model.Mesh.Polys.Length)
            _paintColor.Value = model.Mesh.Polys[index].Color;
    }

    private bool HasSelection()
    {
        _ = _revision.Value;

        if (_phase.ActiveTab is not { } tab || tab.Object is null)
            return false;

        if (tab.EditMode == ModelEditorTab.EditModeEnum.Attachment)
            return SelectedAttachment() is not null;

        return tab.EditMode == ModelEditorTab.EditModeEnum.Collision
            ? tab.SelectedCollisionIndex >= 0
            : tab.SelectedPolygonIndex >= 0 || (tab.SelectedWheelIndex >= 0 && tab.SelectedWheelPolygonIndex >= 0);
    }

    private string SelectionText()
    {
        _ = _revision.Value;

        if (_phase.ActiveTab is not { } tab || tab.Object is null)
            return "";

        if (tab.EditMode == ModelEditorTab.EditModeEnum.Collision)
        {
            if (tab.SelectedCollisionIndex >= 0 && tab.SelectedCollisionIndex < tab.Object.Boxes.Count)
            {
                var box = tab.Object.Boxes[tab.SelectedCollisionIndex];

                return $"[ Collision {tab.SelectedCollisionIndex + 1} of {tab.Object.Boxes.Count} selected ]\n"
                       + $"Angle: xy={box.Xy:F0}° zy={box.Zy:F0}°   Radius: [{box.Radius.X:F0}, {box.Radius.Y:F0}, {box.Radius.Z:F0}]   Offset: [{box.Translation.X:F0}, {box.Translation.Y:F0}, {box.Translation.Z:F0}]\n"
                       + "Drag arrows to move, squares to resize. Ctrl: both sides. Shift: steps of 10.";
            }

            return "Click a collision box in the 3D view to select it.";
        }

        if (tab.EditMode == ModelEditorTab.EditModeEnum.Attachment)
            return AttachmentText(tab);

        if (PaintModeActive)
            return "Paint mode: click a polygon to paint it. Ctrl+click picks its color.";

        if (tab.SelectedWheelIndex >= 0
            && tab.SelectedWheelPolygonIndex >= 0
            && tab.SelectedWheelIndex < tab.Object.WheelObjects.Count)
        {
            var wheel = tab.Object.WheelObjects[tab.SelectedWheelIndex];

            return
                $"[ Wheel {tab.SelectedWheelIndex + 1} of {tab.Object.WheelObjects.Count}, Piece {tab.SelectedWheelPolygonIndex + 1} of {wheel.Mesh.Polys.Length} selected ]";
        }

        if (tab.SelectedPolygons.Count > 1)
            return $"[ {tab.SelectedPolygons.Count} pieces selected ]\nCtrl+click adds more.";

        if (tab.SelectedPolygonIndex >= 0 && tab.SelectedPolygonIndex < tab.Object.Mesh.Polys.Length)
            return $"[ Piece {tab.SelectedPolygonIndex + 1} of {tab.Object.Mesh.Polys.Length} selected ]\nCtrl+click adds more.";

        return "Click a polygon in the 3D view to select it.";
    }

    private Node ModeButton(string label, ModelEditorTab.EditModeEnum mode)
    {
        bool Active()
        {
            _ = _revision.Value;

            return _phase.ActiveTab?.EditMode == mode;
        }

        return Button.Create(() => label, () => _phase.SetEditMode(mode), active: Active, size: ButtonSize.Sm);
    }

    private void EditSelectedPiece()
    {
        _ = _revision.Value;

        if (_phase.ActiveTab is not { } tab)
            return;

        if (tab.EditMode == ModelEditorTab.EditModeEnum.Collision)
            _phase.JumpToSelectedCollisionInText();
        else if (tab.SelectedWheelIndex >= 0 && tab.SelectedWheelPolygonIndex >= 0)
            _phase.JumpToSelectedWheelPolygonInText();
        else
            _phase.JumpToSelectedPolygonInText();
    }

    // ── Code editor ────────────────────────────────────────────────────

    private Node CodePanel() => Sx.Show(
        when: () =>
        {
            _ = _revision.Value;

            return _phase.ActiveTab is { TextEditorExpanded: true, ShowPolygonEditor: false };
        },
        then: () => Sx.View(
            style: () => LeftPanelStyle,
            children:
            [
                Sx.View(
                    style: () => Sx.Styles(
                        flexDirection: FlexDirection.Row,
                        alignItems: Align.Center,
                        gapColumn: 6,
                        gapRow: 6,
                        paddingTop: 8,
                        paddingBottom: 8,
                        paddingLeft: 10,
                        paddingRight: 10,
                        flexShrink: 0
                    ),
                    children:
                    [
                        Sx.Text(
                            style: () => Sx.TextStyles(
                                fontSize: 13,
                                fontFamily: FontFamily.Adventure,
                                fontStyle: FontStyle.Bold,
                                foregroundColor: Blue
                            ),
                            text: () => "CODE"
                        ),
                        Sx.Text(
                            style: () => Sx.TextStyles(fontSize: 11, foregroundColor: new Color(255, 200, 100)),
                            layout: () => Sx.Styles(flexShrink: 0),
                            text: () =>
                            {
                                _ = _revision.Value;

                                return _phase.ActiveTab?.TextEditorDirty == true ? "MODIFIED" : "";
                            }
                        ),
                        Sx.View(style: () => Sx.Styles(flexGrow: 1)),
                        CodeAction("SAVE", () => SaveActiveCode(false)),
                        CodeAction("SAVE & PREVIEW", () => SaveActiveCode(true)),
                        CodeAction("EXTERNAL", OpenActiveCodeExternally),
                        CodeAction(
                            "HIDE",
                            () =>
                            {
                                if (_phase.ActiveTab is { } tab)
                                {
                                    tab.TextEditorExpanded = false;
                                    Refresh();
                                }
                            }
                        )
                    ]
                ),
                Sx.View(
                    style: () => Sx.Styles(
                        flexGrow: 1,
                        minHeight: 0,
                        paddingLeft: 8,
                        paddingRight: 8,
                        paddingBottom: 8
                    ),
                    children: CreateCodeEditor(
                        () => Sx.Styles(flexGrow: 1, minHeight: 0),
                        () =>
                        {
                            _ = _contentVersion.Value;

                            return _activeTab.Value?.TextContent ?? "";
                        },
                        value =>
                        {
                            if (_activeTab.Value is not { } tab)
                                return;
                            tab.TextContent = value;
                            tab.TextEditorDirty = true;
                            _codeEditor?.SetMarkers("load", []);
                            Refresh();
                        },
                        localHistory: false
                    )
                )
            ]
        )
    );

    private CodeEditor CreateCodeEditor(
        Func<Styles> style,
        Func<string?> text,
        Action<string> onchange,
        bool localHistory = true
    )
    {
        GameCodeLanguages.Register();
        var editor = CodeEditorSx.CodeEditor(
            style: style,
            text: text,
            onchange: onchange,
            language: RadLanguage.Id,
            theme: () => CodeEditorTheme.Nfmw
        );
        editor.Analyzer = rope => DirectiveDiagnostics.Analyze(rope, RadLanguage.Catalog);
        editor.UseLocalHistory = localHistory;

        if (localHistory)
            _polygonEditor = editor;
        else
        {
            _codeEditor = editor;
            editor.EditStarted = () => PushHistory(coalesce: true);
        }

        return editor;
    }

    private static View CodeAction(string label, Action action)
        => Button.Create(
            () => label,
            action,
            size: ButtonSize.Sm,
            style: () => Sx.Styles(flexShrink: 0)
        );

    private void ToggleCodeEditor()
    {
        _ = _revision.Value;

        if (_phase.ActiveTab is not { } tab)
            return;

        if (tab.ShowPolygonEditor)
        {
            RequestClosePolygonEditor();

            return;
        }

        tab.TextEditorExpanded = !tab.TextEditorExpanded;
        Refresh();
    }

    /// <summary>Ctrl+S: commit any debounced field edits, then save/reload the model.</summary>
    public void SaveActiveDocument()
    {
        if (_phase.ActiveTab is not { } tab)
            return;

        if (_statsApplyPending && ReferenceEquals(tab, _statsApplyTab))
        {
            _statsApplyPending = false;
            ApplyStats(reportErrors: false, coalesce: true);
        }

        if (_rimApplyPending && ReferenceEquals(tab, _rimApplyTab))
        {
            _rimApplyPending = false;
            ApplyRims(live: true);
        }

        SaveActiveCode(false);
    }

    private void SaveActiveCode(bool preview)
    {
        _ = _revision.Value;

        if (_phase.ActiveTab is not { } tab)
            return;

        if (_phase.SaveTab(tab, preview) is { } error)
        {
            ShowSaveError(tab, error);

            return;
        }

        // A save reparses after hand edits, so re-read the source-backed docks.
        _scaleStateVersion.Value++;
        _wheelStateVersion.Value++;
        _statsStateVersion.Value++;
        Refresh();
    }

    private void OpenActiveCodeExternally()
    {
        _ = _revision.Value;
        if (_phase.ActiveTab is { } tab && _phase.OpenInExternalEditor(tab) is { } error)
            ShowError("External Editor", error);
    }

    // ── Bottom controls ────────────────────────────────────────────────

    private Node BottomPanel() => Sx.View(
        style: () => new Styles
        {
            Position = Position.Absolute,
            Left = 0,
            Right = 0,
            Bottom = 0,
            Height = BottomPanelHeight,
            FlexDirection = FlexDirection.Column,
            BackgroundColor = Bar,
            BorderTop = 1,
            BorderColor = Border,
            ZIndex = 10,
        },
        children:
        [
            Sx.View(
                style: () => Sx.Styles(
                    flexDirection: FlexDirection.Row,
                    alignItems: Align.Stretch,
                    paddingLeft: 10,
                    paddingRight: 10,
                    gapColumn: 2,
                    gapRow: 2,
                    backgroundColor: new Color(7, 14, 28, 180),
                    borderBottom: 1,
                    borderColor: new Color(128, 170, 255, 45),
                    flexShrink: 0
                ),
                children:
                [
                    BottomTabButton("3D CONTROLS", BottomTab.Controls),
                    BottomTabButton("RENDER", BottomTab.Render),
                    BottomTabButton("COLOR EDIT", BottomTab.Color),
                    BottomTabButton("SCALE & ALIGN", BottomTab.Scale),
                    Sx.Show(IsNotWheelDocument, () => BottomTabButton("WHEELS", BottomTab.Wheels)),
                    Sx.Show(ShowsCarStatsTabs, () => BottomTabButton("STATS & CLASS", BottomTab.Stats)),
                    Sx.Show(ShowsCarStatsTabs, () => BottomTabButton("PHYSICS", BottomTab.Physics)),
                    Sx.Show(ShowsCarStatsTabs, () => BottomTabButton("TEST DRIVE", BottomTab.TestDrive)),
                    Sx.View(style: () => Sx.Styles(flexGrow: 1)),
                    Sx.View(
                        style: () => Sx.Styles(alignSelf: Align.Center),
                        children: StepButton("SAVE MODEL", () => SaveActiveCode(false), minWidth: 78)
                    )
                ]
            ),
            Sx.Switch(
                _bottomTab,
                new Dictionary<BottomTab, Func<Node>>
                {
                    [BottomTab.Controls] = ControlsTab,
                    [BottomTab.Render] = RenderTab,
                    [BottomTab.Color] = ColorTab,
                    [BottomTab.Scale] = ScaleTab,
                    [BottomTab.Wheels] = WheelsTab,
                    [BottomTab.Stats] = StatsTab,
                    [BottomTab.Physics] = PhysicsTab,
                    [BottomTab.TestDrive] = TestDriveTab
                }
            )
        ]
    );

    private bool IsNotWheelDocument()
    {
        _ = _revision.Value;

        return _phase.ActiveTab is not { ModelType: ModelEditorTab.ModelTypeEnum.Wheel };
    }

    private bool ShowsCarStatsTabs()
    {
        _ = _revision.Value;

        return _phase.ActiveTab is not { ModelType: ModelEditorTab.ModelTypeEnum.Wheel or ModelEditorTab.ModelTypeEnum.Skin };
    }

    private Node BottomTabButton(string label, BottomTab tab)
    {
        var hovered = new Signal<bool>(false);

        return Sx.View(
            name: () => "Model editor tab " + label,
            style: () => Sx.Styles(
                position: Position.Relative,
                paddingTop: 6,
                paddingBottom: 6,
                paddingLeft: 10,
                paddingRight: 10,
                alignItems: Align.Center,
                justifyContent: Justify.Center,
                backgroundColor: _bottomTab.Value == tab ? PanelSoft
                : hovered.Value ? new Color(22, 42, 80, 110) : Theme.Transparent
            ),
            onmouseenter: _ => hovered.Value = true,
            onmouseleave: _ => hovered.Value = false,
            onmousedown: _ => _bottomTab.Value = tab,
            children: Sx.Text(
                style: () => Sx.TextStyles(
                    fontSize: 10,
                    fontStyle: FontStyle.Bold,
                    foregroundColor: _bottomTab.Value == tab ? TextBlue : new Color(255, 255, 255, 150)
                ),
                text: () => label
            )
        );
    }

    private Node ControlsTab() => Sx.View(
        style: () => Sx.Styles(
            flexDirection: FlexDirection.Row,
            flexGrow: 1,
            gapColumn: 16,
            gapRow: 8,
            paddingTop: 8,
            paddingBottom: 8,
            paddingLeft: 12,
            paddingRight: 12,
            overflow: Overflow.Scroll
        ),
        children:
        [
            HelpColumn(
                "KEYBOARD",
                [
                    "W/S: Zoom In/Out", "A/D: Orbit Left/Right", "Shift+W/S: Pan Up/Down",
                    "Shift+A/D: Pan Left/Right", "Arrows: Orbit Camera", "+/-: Zoom In/Out"
                ]
            ),
            HelpColumn(
                "MOUSE",
                [
                    "Drag: Orbit camera", "Shift+Drag: Pan model", "Scroll: Zoom in/out",
                    "Click: Select polygon", "Ctrl+Click: Select more"
                ]
            ),
            Sx.View(
                style: () => Sx.Styles(
                    flexGrow: 1,
                    minWidth: 280,
                    flexDirection: FlexDirection.Column,
                    gapRow: 1
                ),
                children:
                [
                    SliderRow(
                        "X (Pitch)",
                        () =>
                        {
                            var tab = ActiveTabValue();

                            return tab is null ? 0 : (float)tab.ModelRotation.X;
                        },
                        v => _phase.SetModelRotation(0, v),
                        -180,
                        180,
                        1,
                        v => $"{v:F0}°"
                    ),
                    SliderRow(
                        "Y (Yaw)",
                        () =>
                        {
                            var tab = ActiveTabValue();

                            return tab is null ? 0 : (float)tab.ModelRotation.Y;
                        },
                        v => _phase.SetModelRotation(1, v),
                        -180,
                        180,
                        1,
                        v => $"{v:F0}°"
                    ),
                    SliderRow(
                        "Z (Roll)",
                        () =>
                        {
                            var tab = ActiveTabValue();

                            return tab is null ? 0 : (float)tab.ModelRotation.Z;
                        },
                        v => _phase.SetModelRotation(2, v),
                        -180,
                        180,
                        1,
                        v => $"{v:F0}°"
                    ),
                    SliderRow(
                        "Height",
                        () =>
                        {
                            var tab = ActiveTabValue();

                            return tab is null ? 0 : (float)tab.ModelPosition.Y;
                        },
                        _phase.SetModelHeight,
                        -500,
                        500,
                        1,
                        v => $"{v:F0}"
                    ),
                    SliderRow(
                        "Camera Distance",
                        () => ActiveTabValue()?.CameraDistance ?? 800,
                        _phase.SetCameraDistance,
                        300,
                        5000,
                        10,
                        v => $"{v:F0}"
                    ),
                    Sx.View(
                        style: () => Sx.Styles(flexDirection: FlexDirection.Row, marginTop: 2),
                        children: Button.Create(() => "RESET VIEW", _phase.ResetActiveView, size: ButtonSize.Sm)
                    )
                ]
            )
        ]
    );

    private ModelEditorTab? ActiveTabValue()
    {
        _ = _revision.Value;

        return _phase.ActiveTab;
    }

    private static Node HelpColumn(string title, IReadOnlyList<string> lines) => Sx.View(
        style: () => Sx.Styles(flexDirection: FlexDirection.Column, gapRow: 1, flexShrink: 0),
        children:
        [
            Sx.Text(
                style: () => Sx.TextStyles(
                    fontSize: 10,
                    fontStyle: FontStyle.Bold,
                    foregroundColor: Blue
                ),
                text: () => title
            ),
            .. lines.Select(line => Sx.Text(
                    style: () => Sx.TextStyles(
                        fontSize: 10,
                        foregroundColor: TextBlue
                    ),
                    text: () => line
                )
            )
        ]
    );

    private Node SliderRow(
        string label,
        Func<double> value,
        Action<double> set,
        double min,
        double max,
        double step,
        Func<double, string> display
    ) => Sx.View(
        style: () => Sx.Styles(
            flexDirection: FlexDirection.Row,
            alignItems: Align.Center,
            gapColumn: 8,
            gapRow: 8,
            height: 21,
            flexShrink: 0
        ),
        children:
        [
            Sx.Text(
                style: () => Sx.TextStyles(fontSize: 10, foregroundColor: TextBlue),
                layout: () => Sx.Styles(width: 96, flexShrink: 0),
                text: () => label
            ),
            Controls.Slider(
                () =>
                {
                    _ = _revision.Value;

                    return value();
                },
                v =>
                {
                    set(v);
                    Refresh();
                },
                min,
                max,
                step
            ),
            Sx.Text(
                style: () => Sx.TextStyles(fontSize: 10, foregroundColor: new Color(255, 255, 255, 160)),
                layout: () => Sx.Styles(width: 58, flexShrink: 0),
                text: () =>
                {
                    _ = _revision.Value;

                    return display(value());
                }
            )
        ]
    );

    // ── Polygon colours ────────────────────────────────────────────────

    private Node ColorTab() => Sx.View(
        style: () => Sx.Styles(flexGrow: 1, minHeight: 0, flexDirection: FlexDirection.Row),
        children:
        [
            PaintCard(),
            Sx.Show(
                when: () =>
                {
                    _ = _revision.Value;

                    return _phase
                        .ActiveTab is { ModelType: ModelEditorTab.ModelTypeEnum.Car or ModelEditorTab.ModelTypeEnum.Skin };
                },
                then: ColorSlots
            )
        ]
    );

    private Node PaintCard() => Sx.View(
        name: () => "Model paint card",
        style: () => new Styles
        {
            Width = 430,
            FlexShrink = 0,
            AlignSelf = Align.FlexStart,
            FlexDirection = FlexDirection.Row,
            GapColumn = 10,
            MarginTop = 6,
            MarginLeft = 10,
            PaddingTop = 6,
            PaddingBottom = 6,
            PaddingLeft = 8,
            PaddingRight = 8,
            BackgroundColor = PanelSoft,
            BorderTop = 1,
            BorderBottom = 1,
            BorderLeft = 1,
            BorderRight = 1,
            BorderColor = Border,
            BorderRadius = 8,
        },
        children:
        [
            Sx.View(
                style: () => Sx.Styles(flexDirection: FlexDirection.Column, gapRow: 4, width: 254, flexShrink: 0),
                children:
                [
                    Sx.View(
                        style: () => Sx.Styles(alignItems: Align.Center, gapColumn: 8, height: 16),
                        children:
                        [
                            Sx.Text(
                                style: () => Sx.TextStyles(
                                    fontSize: 12,
                                    fontFamily: FontFamily.Adventure,
                                    fontStyle: FontStyle.Bold,
                                    foregroundColor: Blue
                                ),
                                text: () => "PAINT"
                            ),
                            Sx.View(
                                style: () => Sx.Styles(
                                    width: 28,
                                    height: 12,
                                    flexShrink: 0,
                                    borderRadius: 3,
                                    borderTop: 1,
                                    borderBottom: 1,
                                    borderLeft: 1,
                                    borderRight: 1,
                                    borderColor: new Color(255, 255, 255, 70),
                                    backgroundColor: _paintColor.Value
                                )
                            )
                        ]
                    ),
                    new HsbColorPicker(() => _paintColor.Value, color => _paintColor.Value = color)
                ]
            ),
            Sx.View(
                style: () => Sx.Styles(flexDirection: FlexDirection.Column, gapRow: 4, flexGrow: 1, minWidth: 0),
                children:
                [
                    CompactButton(
                        () => _paintMode.Value ? "PAINT MODE: ON" : "PAINT MODE: OFF",
                        () => { _paintMode.Value = !_paintMode.Value; Refresh(); },
                        active: () => _paintMode.Value,
                        name: () => "Model paint mode"
                    ),
                    PaintAction(
                        "PICK FROM SELECTED",
                        () => SelectedBodyCount() == 1,
                        () => PickPaintColor(_phase.ActiveTab?.SelectedPolygonIndex ?? -1)
                    ),
                    PaintAction(
                        "PAINT SELECTED",
                        () => SelectedBodyCount() > 0,
                        () => { if (_phase.ActiveTab is { } tab) PaintPolygons(tab.SelectedPolygons); }
                    )
                ]
            )
        ]
    );

    private static View PaintAction(string label, Func<bool> enabled, Action action) => CompactButton(
        () => label,
        () => { if (enabled()) action(); },
        textStyle: () => Sx.TextStyles(
            fontSize: 10,
            fontStyle: FontStyle.Bold,
            foregroundColor: enabled() ? TextBlue : new Color(255, 255, 255, 70)
        ),
        name: () => "Model " + label
    );

    private Node ColorSlots() => Sx.View(
        style: () => Sx.Styles(
            flexGrow: 1,
            minWidth: 0,
            flexDirection: FlexDirection.Column,
            gapRow: 4,
            paddingTop: 6,
            paddingBottom: 6,
            paddingLeft: 10,
            paddingRight: 10,
            overflow: Overflow.Scroll
        ),
        children:
            [
                Sx.View(
                    style: () => Sx.Styles(
                        flexDirection: FlexDirection.Row,
                        alignItems: Align.Center,
                        gapColumn: 8,
                        gapRow: 8
                    ),
                    children:
                    [
                        Sx.Text(
                            style: () => Sx.TextStyles(
                                fontSize: 10,
                                fontStyle: FontStyle.Bold,
                                foregroundColor: Blue
                            ),
                            text: () => "COLOR SLOTS"
                        )
                    ]
                ),
                Sx.Show(
                    when: () => !BothPrimaryColorsDefined(),
                    then: DefineColorsPrompt
                ),
                Sx.Show(
                    when: () => DefinedColorSlots().Count > 0,
                    then: () => Sx.View(
                        style: () => Sx.Styles(
                            flexDirection: FlexDirection.Row,
                            flexWrap: Wrap.Wrap,
                            gapColumn: 10,
                            gapRow: 6,
                            alignItems: Align.FlexStart
                        ),
                        children: Sx.For(
                            each: DefinedColorSlots,
                            row: (slot, _) => ColorCard(slot)
                        )
                    )
                )
            ]
    );

    private List<int> DefinedColorSlots()
    {
        _ = _revision.Value;

        return _phase.ActiveTab is { } tab
            ? _phase.GetColorDefinitions(tab).Select(definition => definition.Slot).ToList()
            : [];
    }

    private Color3? SlotColor(int slot)
    {
        _ = _revision.Value;

        return _phase.ActiveTab is { } tab ? _phase.GetSlotColor(tab, slot) : null;
    }

    private bool BothPrimaryColorsDefined()
    {
        _ = _revision.Value;

        return _phase.ActiveTab is { } tab
               && _phase.GetSlotColor(tab, 0) is not null
               && _phase.GetSlotColor(tab, 1) is not null;
    }

    private string MissingPrimaryColorsText()
    {
        _ = _revision.Value;
        var tab = _phase.ActiveTab;

        if (tab is null)
            return "[ No model open ]";

        var first = _phase.GetSlotColor(tab, 0) is not null;
        var second = _phase.GetSlotColor(tab, 1) is not null;

        return (first, second) switch
        {
            (false, false) => "[ First & Second Color not defined yet ]",
            (false, true) => "[ First Color not defined yet ]",
            (true, false) => "[ Second Color not defined yet ]",
            _ => ""
        };
    }

    private string DefineColorsButtonLabel()
    {
        _ = _revision.Value;
        var tab = _phase.ActiveTab;

        if (tab is null)
            return "DEFINE COLORS";

        var first = _phase.GetSlotColor(tab, 0) is not null;
        var second = _phase.GetSlotColor(tab, 1) is not null;

        return (first, second) switch
        {
            (false, false) => "DEFINE 1ST AND 2ND COLOR",
            (false, true) => "DEFINE 1ST COLOR",
            (true, false) => "DEFINE 2ND COLOR",
            _ => "DEFINE COLORS"
        };
    }

    private Node DefineColorsPrompt() => Sx.View(
        style: () => Sx.Styles(
            flexGrow: 1,
            flexDirection: FlexDirection.Column,
            alignItems: Align.Center,
            justifyContent: Justify.Center,
            gapRow: 8
        ),
        children:
        [
            Sx.Text(
                style: () => Sx.TextStyles(
                    fontSize: 13,
                    foregroundColor: TextBlue,
                    horizontalAlignment: TextHorizontalAlignment.Center
                ),
                text: MissingPrimaryColorsText
            ),
            Button.Create(
                DefineColorsButtonLabel,
                ConfirmDefineColors,
                ButtonVariant.Primary,
                style: () => Sx.Styles(minWidth: 190)
            )
        ]
    );

    private void ConfirmDefineColors()
    {
        ShowConfirm(
            "Define Colors",
            "The editor will now find the first and second colors automatically. Make sure they are the correct colors!\n\nThese are also the colors that will be editable in the multiplayer game.",
            [
                new ConfirmAction(
                    "OK",
                    () =>
                    {
                        PushHistory(coalesce: false);
                        if (_phase.DefineDefaultColors() is { } error)
                            ShowError("Define Colors", error);
                    }
                )
            ]
        );
    }

    private Node ColorCard(int slot) => Sx.View(
        style: () => new Styles
        {
            Width = 250,
            FlexShrink = 0,
            FlexDirection = FlexDirection.Column,
            GapRow = 2,
            PaddingTop = 6,
            PaddingBottom = 6,
            PaddingLeft = 8,
            PaddingRight = 8,
            BackgroundColor = PanelSoft,
            BorderTop = 1,
            BorderBottom = 1,
            BorderLeft = 1,
            BorderRight = 1,
            BorderColor = Border,
            BorderRadius = 8,
        },
        children:
        [
            Sx.View(
                style: () => Sx.Styles(
                    flexDirection: FlexDirection.Row,
                    alignItems: Align.Center,
                    gapColumn: 8,
                    gapRow: 8,
                    height: 16
                ),
                children:
                [
                    Sx.Text(
                        style: () => Sx.TextStyles(
                            fontSize: 12,
                            fontFamily: FontFamily.Adventure,
                            fontStyle: FontStyle.Bold,
                            foregroundColor: Blue
                        ),
                        text: () => ModelEditorPhase.ColorSlotName(slot)
                    ),
                    Sx.View(
                        style: () => Sx.Styles(
                            width: 28,
                            height: 12,
                            flexShrink: 0,
                            borderRadius: 3,
                            borderTop: 1,
                            borderBottom: 1,
                            borderLeft: 1,
                            borderRight: 1,
                            borderColor: new Color(255, 255, 255, 70),
                            backgroundColor: SlotColor(slot) is { } color
                                ? new Color((byte)color.R, (byte)color.G, (byte)color.B)
                                : Theme.Transparent
                        )
                    )
                ]
            ),
            new HsbColorPicker(
                () => SlotColor(slot) ?? default,
                color =>
                {
                    PushHistory(coalesce: true);
                    if (_phase.SetSlotColor(slot, color) is { } error)
                        ShowError("Color", error);
                }
            )
        ]
    );

    private Node RenderTab() => Sx.View(
        style: () => Sx.Styles(
            flexDirection: FlexDirection.Column,
            gapRow: 8,
            flexGrow: 1,
            paddingTop: 14,
            paddingBottom: 14,
            paddingLeft: 16,
            paddingRight: 16
        ),
        children:
        [
            Controls.Checkbox(
                () =>
                {
                    _ = _revision.Value;

                    return GameSparker.devRenderTrackers;
                },
                () =>
                {
                    GameSparker.devRenderTrackers = !GameSparker.devRenderTrackers;
                    Refresh();
                },
                () => "Display collision boxes"
            ),
            Sx.Text(
                style: () => Sx.TextStyles(fontSize: 11, foregroundColor: new Color(255, 255, 255, 120)),
                text: () => "Shows the collision volumes of stage scenery."
            ),
            Controls.Checkbox(
                () =>
                {
                    _ = _revision.Value;

                    return _phase.ReverseCameraDrag;
                },
                () => _phase.ToggleReverseCameraDrag(),
                () => "Reverse camera drag"
            ),
            Sx.Text(
                style: () => Sx.TextStyles(fontSize: 11, foregroundColor: new Color(255, 255, 255, 120)),
                text: () => "Inverts the orbit direction when dragging the viewport."
            )
        ]
    );

    private Node ScaleTab() => Sx.Switch<(ModelEditorTab? Tab, int Version)
                               >(
        Sx.Computed(() => (_phase.ActiveTab, _scaleStateVersion.Value)),
        new Dictionary<(ModelEditorTab? Tab, int Version), Func<Node>>(),
        () =>
        {
            if (_phase.ActiveTab is { } tab)
                LoadScaleFields(tab);

            return BuildScaleTab();
        }
                               );

    private Node BuildScaleTab()
    {
        if (_phase.ActiveTab is null)
            return PlaceholderTab("Open a model to scale or align it.");

        return Sx.View(
            style: () => Sx.Styles(
                flexDirection: FlexDirection.Row,
                alignItems: Align.FlexStart,
                gapColumn: 16,
                gapRow: 6,
                flexGrow: 1,
                paddingTop: 6,
                paddingBottom: 6,
                paddingLeft: 8,
                paddingRight: 8,
                overflow: Overflow.Scroll
            ),
            children:
            [
                ScaleGroup(),
                AlignGroup(),
                CompareGroup()
            ]
        );
    }

    private void LoadScaleFields(ModelEditorTab tab)
    {
        var settings = _phase.GetScaleSettings(tab);
        _scaleXField.Value = settings.X.ToString();
        _scaleYField.Value = settings.Y.ToString();
        _scaleZField.Value = settings.Z.ToString();
        _scaleDivField.Value = settings.DivValue.ToString();
        _divIsIdiv.Value = settings.IsIdiv;
    }

    private ModelEditorPhase.ScaleMode CurrentScaleMode()
    {
        _ = _revision.Value;

        return _phase.ActiveTab is { } tab
            ? _phase.GetScaleSettings(tab).Mode
            : ModelEditorPhase.ScaleMode.None;
    }

    private Node ScaleGroup() => Sx.View(
        style: () => Sx.Styles(width: 300, flexShrink: 0, flexDirection: FlexDirection.Column, gapRow: 2),
        children:
        [
            Sx.View(
                style: () => Sx.Styles(
                    flexDirection: FlexDirection.Row,
                    alignItems: Align.Center,
                    gapColumn: 4,
                    gapRow: 4
                ),
                children:
                [
                    Sx.Text(
                        style: () => Sx.TextStyles(fontSize: 10, fontStyle: FontStyle.Bold, foregroundColor: Blue),
                        layout: () => Sx.Styles(marginRight: 4, flexShrink: 0),
                        text: () => "SCALE"
                    ),
                    ScaleModeButton("SCALE X/Y/Z", true),
                    ScaleModeButton("DIV / IDIV", false)
                ]
            ),
            Sx.Show(
                when: () => CurrentScaleMode() is ModelEditorPhase.ScaleMode.Percent
                    or ModelEditorPhase.ScaleMode.Mixed or ModelEditorPhase.ScaleMode.None,
                then: () => Sx.View(
                    style: () => Sx.Styles(flexDirection: FlexDirection.Column, gapRow: 2),
                    children:
                    [
                        ScaleAxisRow("X", _scaleXField),
                        ScaleAxisRow("Y", _scaleYField),
                        ScaleAxisRow("Z", _scaleZField),
                        Sx.View(
                            style: () => Sx.Styles(flexDirection: FlexDirection.Row, gapColumn: 4, gapRow: 4),
                            children:
                            [
                                StepButton("APPLY", ApplyPercentScale),
                                StepButton("SCALE ALL", ScaleAllAxes),
                                StepButton("RESET", ResetPercentScale)
                            ]
                        )
                    ]
                )
            ),
            Sx.Show(
                when: () => CurrentScaleMode() is ModelEditorPhase.ScaleMode.Div
                    or ModelEditorPhase.ScaleMode.Mixed,
                then: () => Sx.View(
                    style: () => Sx.Styles(flexDirection: FlexDirection.Column, gapRow: 2),
                    children:
                    [
                        Sx.View(
                            style: () => Sx.Styles(
                                flexDirection: FlexDirection.Row,
                                alignItems: Align.Center,
                                gapColumn: 4,
                                gapRow: 4
                            ),
                            children:
                            [
                                DivKindButton("DIV", false),
                                DivKindButton("IDIV", true),
                                ScaleNumberField(_scaleDivField),
                                StepButton("APPLY", ApplyDivScale),
                                StepButton("RESET", ResetDivScale)
                            ]
                        ),
                        Sx.Text(
                            style: () => Sx.TextStyles(fontSize: 10, foregroundColor: new Color(255, 255, 255, 120)),
                            text: () => "div: size × n/10 · idiv: size × n/100"
                        )
                    ]
                )
            ),
            Sx.Show(
                when: () => CurrentScaleMode() == ModelEditorPhase.ScaleMode.Mixed,
                then: () => Sx.Text(
                    style: () => Sx.TextStyles(
                        fontSize: 10,
                        foregroundColor: new Color(255, 190, 90),
                        breakType: BreakType.Word,
                        overflowBehavior: OverflowBehavior.ContinueVertically
                    ),
                    layout: () => Sx.Styles(width: "100%"),
                    text: () => "ScaleX/Y/Z and div/idiv are both present; choosing a mode removes the other."
                )
            )
        ]
    );

    private Node ScaleModeButton(string label, bool percent)
    {
        bool Active()
        {
            _ = _revision.Value;
            var mode = _phase.ActiveTab is { } tab ? _phase.GetScaleSettings(tab).Mode : ModelEditorPhase.ScaleMode.None;

            return percent
                ? mode is ModelEditorPhase.ScaleMode.Percent or ModelEditorPhase.ScaleMode.Mixed
                    or ModelEditorPhase.ScaleMode.None
                : mode is ModelEditorPhase.ScaleMode.Div or ModelEditorPhase.ScaleMode.Mixed;
        }

        return Button.Create(
            () => label,
            () =>
            {
                _ = _revision.Value;

                if (_phase.ActiveTab is not { } tab)
                    return;
                PushHistory(coalesce: false);

                if (_phase.UseScaleMode(percent) is { } error)
                    ShowError("Scale", error);
                else
                {
                    LoadScaleFields(tab);
                    ScrollCodeToStart();
                    Refresh();
                }
            },
            active: Active,
            size: ButtonSize.Sm
        );
    }

    private Node ScaleAxisRow(string label, Signal<string> field) => FieldRow(
        () => label,
        10,
        [
            ScaleNumberField(field),
            StepButton("-", () => StepScale(field, -5)),
            StepButton("+", () => StepScale(field, 5))
        ],
        style: () => Sx.Styles(gapColumn: 4, gapRow: 4, height: 20, flexShrink: 1)
    );

    private static Node ScaleNumberField(Signal<string> field, Action? onChanged = null, string? name = null)
    {
        var input = NumberField(
            () => field.Value,
            value => { field.Value = value; onChanged?.Invoke(); }
        );
        input.Name = name;

        return input;
    }

    private void StepScale(Signal<string> field, int delta)
    {
        if (!int.TryParse(field.Value, out var value))
            return;

        field.Value = Math.Clamp(value + delta, 1, 1000).ToString();
        ApplyPercentScale();
    }

    private void ApplyPercentScale()
    {
        if (!TryParseScaleField(_scaleXField, out var x)
            || !TryParseScaleField(_scaleYField, out var y)
            || !TryParseScaleField(_scaleZField, out var z))
        {
            ShowError("Scale", "Scale values must be whole numbers.");

            return;
        }

        PushHistory(coalesce: false);

        if (_phase.SetScalePercent(x, y, z) is { } error)
            ShowError("Scale", error);
        else if (_phase.ActiveTab is { } tab)
        {
            LoadScaleFields(tab);
            ScrollCodeToStart();
        }
    }

    private void ScaleAllAxes()
    {
        if (!TryParseScaleField(_scaleXField, out var x))
        {
            ShowError("Scale", "Scale X must be a whole number.");

            return;
        }

        _scaleYField.Value = x.ToString();
        _scaleZField.Value = x.ToString();
        ApplyPercentScale();
    }

    private void ResetPercentScale()
    {
        _scaleXField.Value = "100";
        _scaleYField.Value = "100";
        _scaleZField.Value = "100";
        ApplyPercentScale();
    }

    private void ApplyDivScale()
    {
        if (!int.TryParse(_scaleDivField.Value, out var value))
        {
            ShowError("Scale", "Divider must be a whole number.");

            return;
        }

        PushHistory(coalesce: false);

        if (_phase.SetScaleDiv(_divIsIdiv.Value, value) is { } error)
            ShowError("Scale", error);
        else if (_phase.ActiveTab is { } tab)
        {
            LoadScaleFields(tab);
            ScrollCodeToStart();
        }
    }

    private static bool TryParseScaleField(Signal<string> field, out int value)
        => int.TryParse(field.Value, out value);

    private Node DivKindButton(string label, bool idiv) => Button.Create(
        () => label,
        () =>
        {
            if (_divIsIdiv.Value != idiv && int.TryParse(_scaleDivField.Value, out var value))
            {
                // div(n) scales by n/10, idiv(n) by n/100; convert so the size stays the same.
                var converted = idiv ? value * 10 : Math.Max(1, value / 10);
                _scaleDivField.Value = Math.Clamp(converted, 1, 1000).ToString();
            }

            _divIsIdiv.Value = idiv;
        },
        active: () => _divIsIdiv.Value == idiv,
        size: ButtonSize.Sm
    );

    private void ResetDivScale()
    {
        _scaleDivField.Value = (_divIsIdiv.Value ? 100 : 10).ToString();
        ApplyDivScale();
    }

    private Node AlignGroup() => Sx.View(
        style: () => Sx.Styles(width: 260, flexShrink: 0, flexDirection: FlexDirection.Column, gapRow: 2),
        children:
        [
            Sx.Text(
                style: () => Sx.TextStyles(fontSize: 10, fontStyle: FontStyle.Bold, foregroundColor: Blue),
                layout: () => Sx.Styles(height: 14, flexShrink: 0),
                text: () => SelectedBodyCount() is > 0 and var count ? $"ALIGN · {count} SELECTED" : "ALIGN"
            ),
            AlignRow("X", 0),
            AlignRow("Y", 1),
            AlignRow("Z", 2),
            Sx.View(
                style: () => Sx.Styles(flexDirection: FlexDirection.Row, gapColumn: 4, gapRow: 4),
                children:
                [
                    StepButton("RESET ALIGN", ResetAlign)
                ]
            )
        ]
    );

    private Node AlignRow(string label, int axis) => Sx.View(
        style: () => Sx.Styles(
            flexDirection: FlexDirection.Row,
            alignItems: Align.Center,
            gapColumn: 4,
            gapRow: 4,
            height: 20
        ),
        children:
        [
            Sx.Text(
                style: () => Sx.TextStyles(fontSize: 10, foregroundColor: TextBlue),
                layout: () => Sx.Styles(width: 10, flexShrink: 0),
                text: () => label
            ),
            StepButton("ROT 90°", () => TransformAlign(axis, 0, rotate: true), minWidth: 64),
            StepButton("-10", () => TransformAlign(axis, -10, rotate: false)),
            StepButton("+10", () => TransformAlign(axis, 10, rotate: false))
        ]
    );

    private void TransformAlign(int axis, int delta, bool rotate)
    {
        _ = _revision.Value;

        if (_phase.ActiveTab is null)
            return;

        PushHistory(coalesce: false);
        var error = rotate ? _phase.RotateModel(axis) : _phase.OffsetModel(axis, delta);
        if (error is not null)
            ShowError("Align", error);
    }

    private void ResetAlign()
    {
        _ = _revision.Value;
        PushHistory(coalesce: false);
        if (_phase.ResetAlignment() is { } error)
            ShowError("Align", error);
        Refresh();
    }

    private Node CompareGroup() => Sx.View(
        style: () => Sx.Styles(width: 285, flexShrink: 0, flexDirection: FlexDirection.Column, gapRow: 3),
        children:
        [
            Sx.Text(
                style: () => Sx.TextStyles(fontSize: 10, fontStyle: FontStyle.Bold, foregroundColor: Blue),
                layout: () => Sx.Styles(height: 14, flexShrink: 0),
                text: () => "COMPARE"
            ),
            Controls.Checkbox(
                () =>
                {
                    _ = _revision.Value;

                    return _phase.ActiveTab?.ShowReferenceOverlay == true;
                },
                () =>
                {
                    _ = _revision.Value;
                    _phase.SetReferenceOverlay(_phase.ActiveTab?.ShowReferenceOverlay != true);
                },
                () => "Show reference car"
            ),
            Sx.Show(
                when: () =>
                {
                    _ = _revision.Value;

                    return _phase.ActiveTab?.ShowReferenceOverlay == true;
                },
                then: () => Sx.View(
                    style: () => Sx.Styles(flexDirection: FlexDirection.Column, gapRow: 4),
                    children:
                    [
                        Controls.Dropdown(
                            options: () =>
                            {
                                _ = _revision.Value;

                                return BackendGameSparker.CarRads;
                            },
                            value: () =>
                            {
                                _ = _revision.Value;

                                return _phase.ActiveTab?.ReferenceCarIndex ?? 0;
                            },
                            onSelect: _phase.SetReferenceCar
                        ),
                        Sx.View(
                            style: () => Sx.Styles(
                                flexDirection: FlexDirection.Row,
                                alignItems: Align.Center,
                                gapColumn: 6,
                                gapRow: 6
                            ),
                            children:
                            [
                                Sx.Text(
                                    style: () => Sx.TextStyles(fontSize: 10, foregroundColor: TextBlue),
                                    layout: () => Sx.Styles(width: 54, flexShrink: 0),
                                    text: () => "OPACITY"
                                ),
                                Controls.Slider(
                                    () =>
                                    {
                                        _ = _revision.Value;

                                        return _phase.ActiveTab?.ReferenceOpacity ?? 0.5f;
                                    },
                                    v =>
                                    {
                                        _phase.SetReferenceOpacity(v);
                                        Refresh();
                                    },
                                    0.1,
                                    1.0,
                                    0.05
                                ),
                                Sx.Text(
                                    style: () => Sx.TextStyles(
                                        fontSize: 10,
                                        foregroundColor: new Color(255, 255, 255, 160)
                                    ),
                                    layout: () => Sx.Styles(width: 34, flexShrink: 0),
                                    text: () =>
                                    {
                                        _ = _revision.Value;

                                        return $"{(_phase.ActiveTab?.ReferenceOpacity ?? 0.5f) * 100:F0}%";
                                    }
                                )
                            ]
                        )
                    ]
                )
            )
        ]
    );


    private Node TestDriveTab() => Sx.Show(
        when: () =>
        {
            _ = _revision.Value;

            return _phase.ActiveTab is { ModelType: ModelEditorTab.ModelTypeEnum.Car };
        },
        then: () => Sx.View(
            style: () => Sx.Styles(
                flexGrow: 1,
                flexDirection: FlexDirection.Column,
                gapRow: 10,
                paddingTop: 16,
                paddingBottom: 16,
                paddingLeft: 20,
                paddingRight: 20
            ),
            children:
            [
                Sx.Text(
                    style: () => Sx.TextStyles(
                        fontSize: 13,
                        fontStyle: FontStyle.Bold,
                        foregroundColor: Blue
                    ),
                    text: () => "TEST DRIVE THE CAR"
                ),
                Sx.View(
                    style: () => Sx.Styles(width: 230),
                    children: Controls.Dropdown(
                        () => TestDriveModes,
                        () => _testDriveMode.Value,
                        index => _testDriveMode.Value = index,
                        width: 230
                    )
                ),
                Sx.View(
                    style: () => Sx.Styles(flexDirection: FlexDirection.Row),
                    children: Button.Create(
                        () => "TEST DRIVE!",
                        BeginTestDrive,
                        ButtonVariant.Primary,
                        size: ButtonSize.Md
                    )
                ),
                Sx.Text(
                    style: () => Sx.TextStyles(
                        fontSize: 10,
                        foregroundColor: new Color(255, 255, 255, 120),
                        breakType: BreakType.Word,
                        overflowBehavior: OverflowBehavior.ContinueVertically
                    ),
                    layout: () => Sx.Styles(width: 460)
                )
            ]
        ),
        otherwise: () => PlaceholderTab("Test drive is available for car models.")
    );

    private void BeginTestDrive()
    {
        if (_statsApplyPending && ReferenceEquals(_phase.ActiveTab, _statsApplyTab))
        {
            _statsApplyPending = false;
            ApplyStats(reportErrors: false, coalesce: true);
        }

        if (_rimApplyPending && ReferenceEquals(_phase.ActiveTab, _rimApplyTab))
        {
            _rimApplyPending = false;
            ApplyRims(live: true);
        }

        if (_phase.StartTestDrive(_testDriveMode.Value == 1) is { } error)
            ShowError("Test Drive", error);
    }

    // ── Stats & physics ────────────────────────────────────────────────

    private static Dictionary<string, Signal<string>> CreateStatSignals()
    {
        var fields = new Dictionary<string, Signal<string>>(StringComparer.Ordinal);
        foreach (var key in StatKeys)
            fields[key] = new Signal<string>("");

        return fields;
    }

    private Node StatsTab() => Sx.Switch<(ModelEditorTab? Tab, int Version)
                               >(
        Sx.Computed(() => (_phase.ActiveTab, _statsStateVersion.Value)),
        new Dictionary<(ModelEditorTab? Tab, int Version), Func<Node>>(),
        () =>
        {
            var tab = _phase.ActiveTab;

            if (tab is not { ModelType: ModelEditorTab.ModelTypeEnum.Car })
                return PlaceholderTab("Stats editing is available for car models.");
            if (tab.Object is null)
                return PlaceholderTab("The model must parse before stats can be edited.");

            LoadStatFields(tab);

            return Sx.View(
                style: () => Sx.Styles(
                    flexDirection: FlexDirection.Row,
                    flexGrow: 1,
                    gapColumn: 14,
                    gapRow: 6,
                    paddingTop: 3,
                    paddingBottom: 3,
                    paddingLeft: 10,
                    paddingRight: 10,
                    overflow: Overflow.Visible
                ),
                children:
                [
                    Section(
                        "CAR",
                        [
                            StatRow("Class (class)", "class", 80, 150),
                            StatRow("Name (name)", "name", 80, 150),
                            StatEngineRow(),
                            StatRow("Strength (moment)", "moment", 50, 150),
                            StatRow("Durability (maxmag)", "maxmag", 60, 150),
                            StatRow("Damage Mult (dammult)", "dammult", 50, 150)
                        ],
                        width: 300
                    ),
                    Section(
                        "PERFORMANCE",
                        [
                            StatTripleRow("Speed 1/2/3 (swits)", "switsX", "switsY", "switsZ"),
                            StatTripleRow("Accel 1/2/3 (acelf)", "acelfX", "acelfY", "acelfZ"),
                            Sx.Text(
                                style: () => Sx.TextStyles(
                                    fontSize: 9,
                                    foregroundColor: new Color(255, 255, 255, 110)
                                ),
                                text: () => "Values are 1st, 2nd and 3rd gear."
                            )
                        ]
                    ),
                    Section(
                        "COMBAT",
                        [
                            StatRow("Pushes Others (push)", "push", 50, 160),
                            StatRow("Gets Pushed (revpush)", "revpush", 50, 160),
                            StatRow("Lifts Others (lift)", "lift", 50, 160),
                            StatRow("Gets Lifted (revlift)", "revlift", 50, 160)
                        ]
                    ),
                    Section(
                        "STAT BARS (UI)",
                        [
                            StatRow("Endurance (outdam)", "outdam", 50, 160),
                            StatRow("Steering Rating (dishandle)", "dishandle", 50, 160),
                            Sx.Text(
                                style: () => Sx.TextStyles(
                                    fontSize: 9,
                                    foregroundColor: new Color(255, 255, 255, 110),
                                    breakType: BreakType.Word,
                                    overflowBehavior: OverflowBehavior.ContinueVertically
                                ),
                                layout: () => Sx.Styles(width: 210),
                                text: () => "Used by the car-select meters only; no physics effect."
                            )
                        ]
                    ),
                    StatActions()
                ]
            );
        }
                               );

    private Node PhysicsTab() => Sx.Switch<(ModelEditorTab? Tab, int Version)
                                 >(
        Sx.Computed(() => (_phase.ActiveTab, _statsStateVersion.Value)),
        new Dictionary<(ModelEditorTab? Tab, int Version), Func<Node>>(),
        () =>
        {
            var tab = _phase.ActiveTab;

            if (tab is not { ModelType: ModelEditorTab.ModelTypeEnum.Car })
                return PlaceholderTab("Physics editing is available for car models.");
            if (tab.Object is null)
                return PlaceholderTab("The model must parse before physics can be edited.");

            LoadStatFields(tab);

            return Sx.View(
                style: () => Sx.Styles(
                    flexDirection: FlexDirection.Row,
                    flexGrow: 1,
                    gapColumn: 14,
                    gapRow: 6,
                    paddingTop: 3,
                    paddingBottom: 3,
                    paddingLeft: 10,
                    paddingRight: 10,
                    overflow: Overflow.Visible
                ),
                children:
                [
                    Section(
                        "HANDLING",
                        [
                            StatRow("Handbrake (handb)", "handb", 50, 150),
                            StatRow("Turn Sens (turn)", "turn", 50, 150),
                            StatRow("Tire Grip (grip)", "grip", 50, 150),
                            StatRow("Bouncing (bounce)", "bounce", 50, 150)
                        ]
                    ),
                    Section(
                        "AIR & MOTION",
                        [
                            StatRow("Aerial Rotation (airs)", "airs", 50, 170),
                            StatRow("Aerial Control (airc)", "airc", 50, 170),
                            StatRow("Power Loss (powerloss)", "powerloss", 60, 170),
                            StatRow("Turn Radius (turnradius)", "turnradius", 60, 170),
                            StatRow("Dust (simag, visual)", "simag", 50, 170),
                            StatRow("Roof Height (flipy)", "flipy", 50, 170),
                            StepButton("DETECT ROOF HEIGHT", DetectRoofHeight)
                        ]
                    ),
                    Section(
                        "COLLISION",
                        [
                            StatRow("Hitbox Radius (comprad)", "comprad", 50, 170),
                            StatRow("Collision Radius (clrad)", "clrad", 60, 170),
                            StatRow("Roof Damage (msquash)", "msquash", 60, 170)
                        ]
                    ),
                    Section(
                        "SURFACES",
                        [
                            StatRow("Road Grip (roadgrip)", "roadgrip", 50, 170),
                            StatRow("Offroad Grip (offroadgrip)", "offroadgrip", 50, 170),
                            StatRow("Offtrack Grip (offtrackgrip)", "offtrackgrip", 50, 170),
                            Sx.Text(
                                style: () => Sx.TextStyles(
                                    fontSize: 10,
                                    foregroundColor: new Color(255, 255, 255, 110)
                                ),
                                text: () => "Optional surface-specific grip overrides"
                            )
                        ]
                    ),
                    StatActions()
                ]
            );
        }
                                 );


    private Node StatRow(string label, string key, float inputWidth, float labelWidth) => FieldRow(
        () => label,
        labelWidth,
        [StatInput(key, inputWidth)],
        style: () => Sx.Styles(gapRow: 2, height: 17)
    );

    private Node StatEngineRow() => Sx.View(
        style: () => Sx.Styles(
            flexDirection: FlexDirection.Row,
            alignItems: Align.Center,
            gapColumn: 6,
            gapRow: 2,
            height: 20,
            flexShrink: 0
        ),
        children:
        [
            Sx.Text(
                style: () => Sx.TextStyles(fontSize: 10, foregroundColor: TextBlue),
                layout: () => Sx.Styles(width: 150, flexShrink: 0),
                text: () => "Engine (enginsignature)"
            ),
            Sx.View(
                style: () => Sx.Styles(width: 144, flexShrink: 0),
                children: Controls.Dropdown(
                    () => EngineOptions,
                    EngineIndex,
                    index =>
                    {
                        _statFields["enginesignature"].Value = index.ToString(CultureInfo.InvariantCulture);
                        ScheduleStatsApply();
                    },
                    width: 144,
                    compact: true
                )
            )
        ]
    );

    private int EngineIndex()
    {
        var value = _statFields["enginesignature"].Value;

        return int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var index)
            ? Math.Clamp(index, 0, EngineOptions.Length - 1)
            : 0;
    }

    private Node StatTripleRow(string label, string key1, string key2, string key3) => FieldRow(
        () => label,
        116,
        [StatInput(key1, 34), StatInput(key2, 34), StatInput(key3, 34)],
        style: () => Sx.Styles(gapRow: 2, height: 17)
    );

    private Node StatInput(string key, float width) => NumberField(
        () => _statFields[key].Value,
        value => { _statFields[key].Value = value; ScheduleStatsApply(); },
        width: width,
        height: 16
    );

    private Node StatActions() => Sx.View(
        style: () => Sx.Styles(
            width: 112,
            flexShrink: 0,
            flexDirection: FlexDirection.Column,
            gapRow: 4,
            alignSelf: Align.Center
        ),
        children:
        [
            StepButton("COPY FROM NFMM", () => { _copyOnlyMissing.Value = false; _copyStatsOpen.Value = true; }),
            StepButton("APPLY", ApplyStatsNow, minWidth: 72),
            StepButton("REVERT", RevertStats, minWidth: 72),
            Sx.Text(
                style: () => Sx.TextStyles(
                    fontSize: 9,
                    foregroundColor: new Color(255, 255, 255, 110),
                    breakType: BreakType.Word,
                    overflowBehavior: OverflowBehavior.ContinueVertically
                ),
                layout: () => Sx.Styles(width: 100),
                text: () => "Changes apply automatically"
            )
        ]
    );

    private Node CopyStatsDialog() => Modal(
        () => _copyStatsOpen.Value,
        () =>
        {
            var cars = BackendGameSparker.cars[Collection.NFMM]
                .OrderBy(car => car.Stats.Name, StringComparer.OrdinalIgnoreCase)
                .ToArray();

            return DialogPanel(
                () => [
                    DialogTitle("COPY NFMM STATS", "Choose a car to replace this model's stats and physics settings."),
                    Controls.Checkbox(
                        () => _copyOnlyMissing.Value,
                        () => _copyOnlyMissing.Value = !_copyOnlyMissing.Value,
                        () => "Only fill in missing stats"
                    ),
                    Sx.View(
                        style: () => Sx.Styles(
                            flexGrow: 1,
                            height: 0,
                            minHeight: 0,
                            overflow: Overflow.Scroll,
                            flexDirection: FlexDirection.Column,
                            gapRow: 4,
                            paddingRight: 8
                        ),
                        children: cars.Select(car => Button.Create(
                                () => car.Stats.Name,
                                () => CopyStats(car.Stats),
                                size: ButtonSize.Sm,
                                style: () => Sx.Styles(flexShrink: 0, justifyContent: Justify.FlexStart)
                            )
                            ).ToArray()
                    ),
                    Button.Create(
                        () => "CANCEL",
                        () => _copyStatsOpen.Value = false,
                        variant: ButtonVariant.Ghost,
                        style: () => Sx.Styles(flexShrink: 0, alignSelf: Align.FlexEnd)
                    )
                ],
                style: () => Sx.Styles(
                    width: 420,
                    maxWidth: "94%",
                    height: "76%",
                    maxHeight: 640,
                    gapRow: 10,
                    paddingTop: 18,
                    paddingBottom: 18,
                    paddingLeft: 18,
                    paddingRight: 18
                )
            );
        },
        () => _copyStatsOpen.Value = false
    );

    private void CopyStats(CarStats source)
    {
        _copyStatsOpen.Value = false;

        if (_phase.ActiveTab is not { ModelType: ModelEditorTab.ModelTypeEnum.Car, Object: not null } tab)
            return;

        var name = _statFields["name"].Value.Trim();
        if (name.Length == 0 || name == RadParser.DefaultName)
            name = Path.GetFileNameWithoutExtension(tab.ModelPath) ?? name;

        var before = _copyOnlyMissing.Value
            ? _statFields.Where(field => field.Key != "name" && field.Value.Value.Trim().Length > 0)
                .ToDictionary(field => field.Key, field => field.Value.Value)
            : [];
        SetStatFields(source with { Name = name });
        foreach (var (key, value) in before)
            SetStat(key, value);
        ApplyStatsNow();
        _statsStateVersion.Value++;
    }

    private void ScheduleStatsApply()
    {
        _statsApplyPending = true;
        _statsApplyTab = _phase.ActiveTab;
        _statsApplyDue = System.Environment.TickCount64 + 350;
    }

    private void ApplyStatsNow()
    {
        _statsApplyPending = false;
        ApplyStats(reportErrors: true, coalesce: false);
    }

    private void DetectRoofHeight()
    {
        if (_phase.ActiveTab?.Object?.Rad is not { } model || CarModelMeasurements.DetectFlipy(model) is not { } flipy)
        {
            ShowError("Roof height", "Add body geometry before detecting the roof height.");

            return;
        }

        SetStat("flipy", FormatStatInt(flipy));
        ApplyStatsNow();
    }

    private void RevertStats()
    {
        _statsApplyPending = false;
        if (_phase.ActiveTab is { ModelType: ModelEditorTab.ModelTypeEnum.Car, Object: not null } tab)
            LoadStatFields(tab);
    }

    private void ApplyStats(bool reportErrors, bool coalesce)
    {
        var tab = _phase.ActiveTab;

        if (tab is not { ModelType: ModelEditorTab.ModelTypeEnum.Car } || tab.Object is null)
            return;

        var (definitions, error) = BuildStatDefinitions();

        if (error is not null)
        {
            if (reportErrors)
                ShowError("Stats", error);

            return;
        }

        if (definitions.Count == 0)
            return;

        PushHistory(coalesce);
        _statsApplying = true;

        try
        {
            if (_phase.SetStats(definitions) is { } message && reportErrors)
                ShowError("Stats", message);
        }
        finally
        {
            _statsApplying = false;
        }
    }

    private (List<string> Definitions, string? Error) BuildStatDefinitions()
    {
        var definitions = new List<string>();
        string? error = null;
        var invariant = CultureInfo.InvariantCulture;

        string? Field(string key)
        {
            var value = _statFields[key].Value.Trim();

            return value.Length == 0 ? null : value;
        }

        void AddInt(string key, string directive, string label)
        {
            var value = Field(key);

            if (value is null)
                _ = true;

            if (!int.TryParse(value, NumberStyles.Integer, invariant, out var parsed))
            {
                error = $"{label} must be a whole number.";

                _ = false;
            }

            definitions.Add($"{directive}({parsed})");

            _ = true;
        }

        void AddSByte(string key, string directive, string label)
        {
            var value = Field(key);

            if (value is null)
                _ = true;

            if (!sbyte.TryParse(value, NumberStyles.Integer, invariant, out var parsed))
            {
                error = $"{label} must be a whole number between -128 and 127.";

                _ = false;
            }

            definitions.Add($"{directive}({parsed})");

            _ = true;
        }

        void AddFixed(string key, string directive, string label)
        {
            var value = Field(key);

            if (value is null)
                _ = true;

            if (!double.TryParse(value, NumberStyles.Float, invariant, out var parsed))
            {
                error = $"{label} must be a number.";

                _ = false;
            }

            definitions.Add($"{directive}({parsed.ToString("0.######", invariant)})");

            _ = true;
        }

        var className = Field("class");
        if (className is not null)
            definitions.Add($"class({className})");

        var name = Field("name");
        if (name is not null)
            definitions.Add($"name({name})");

        AddSByte("enginesignature", "enginsignature", "Engine");

        var speedLow = Field("switsX");
        var speedMed = Field("switsY");
        var speedHigh = Field("switsZ");

        if (speedLow is not null || speedMed is not null || speedHigh is not null)
        {
            if (speedLow is null
                || speedMed is null
                || speedHigh is null
                || !int.TryParse(speedLow, NumberStyles.Integer, invariant, out var low)
                || !int.TryParse(speedMed, NumberStyles.Integer, invariant, out var med)
                || !int.TryParse(speedHigh, NumberStyles.Integer, invariant, out var high))
            {
                error = "Speed needs all three whole-number values.";
            }
            else
            {
                definitions.Add($"swits({low},{med},{high})");
            }
        }

        var accelHigh = Field("acelfX");
        var accelMed = Field("acelfY");
        var accelLow = Field("acelfZ");

        if (accelHigh is not null || accelMed is not null || accelLow is not null)
        {
            if (accelHigh is null
                || accelMed is null
                || accelLow is null
                || !double.TryParse(accelHigh, NumberStyles.Float, invariant, out var high)
                || !double.TryParse(accelMed, NumberStyles.Float, invariant, out var med)
                || !double.TryParse(accelLow, NumberStyles.Float, invariant, out var low))
            {
                error = "Acceleration needs all three numeric values.";
            }
            else
            {
                definitions.Add(
                    $"acelf({high.ToString("0.######", invariant)},"
                    + $"{med.ToString("0.######", invariant)},"
                    + $"{low.ToString("0.######", invariant)})"
                );
            }
        }

        AddInt("handb", "handb", "Handbrake");
        AddFixed("airs", "airs", "Aerial rotation");
        AddInt("airc", "airc", "Aerial control");
        AddInt("turn", "turn", "Turn sensitivity");
        AddFixed("grip", "grip", "Tire grip");
        AddFixed("bounce", "bounce", "Bouncing");
        AddFixed("simag", "simag", "Dust");
        AddFixed("moment", "moment", "Strength");
        AddFixed("comprad", "comprad", "Comp radius");
        AddFixed("push", "push", "Push");
        AddFixed("revpush", "revpush", "Rev push");
        AddInt("lift", "lift", "Lift");
        AddInt("revlift", "revlift", "Rev lift");
        AddInt("powerloss", "powerloss", "Power loss");
        AddInt("flipy", "flipy", "Roof height");
        AddInt("msquash", "msquash", "Roof damage");
        AddInt("clrad", "clrad", "Crash radius");
        AddFixed("dammult", "dammult", "Damage multiplier");
        AddInt("maxmag", "maxmag", "Durability");
        AddFixed("dishandle", "dishandle", "Visual steering");
        AddFixed("outdam", "outdam", "Out damage");
        AddInt("turnradius", "turnradius", "Turn radius");
        AddFixed("roadgrip", "roadgrip", "Road grip");
        AddFixed("offroadgrip", "offroadgrip", "Offroad grip");
        AddFixed("offtrackgrip", "offtrackgrip", "Offtrack grip");

        return (definitions, error);
    }

    private void LoadStatFields(ModelEditorTab tab)
    {
        // If the tab is being remounted while an edit is still debounced, commit it
        // before reading the source back, or the rebuild would discard it.

        if (_statsApplyPending && ReferenceEquals(tab, _statsApplyTab))
        {
            _statsApplyPending = false;
            ApplyStats(reportErrors: false, coalesce: true);
        }

        if (tab.Object?.Rad.Stats is not { } stats)
            return;

        SetStatFields(stats);
    }

    private void SetStatFields(CarStats stats)
    {
        SetStat("class", stats.Class ?? "");
        SetStat("name", stats.Name);
        SetStat("enginesignature", stats.Enginsignature.ToString(CultureInfo.InvariantCulture));
        SetStat("switsX", FormatStatInt(stats.Swits.X));
        SetStat("switsY", FormatStatInt(stats.Swits.Y));
        SetStat("switsZ", FormatStatInt(stats.Swits.Z));
        SetStat("acelfX", FormatStatFixed(stats.Acelf.X));
        SetStat("acelfY", FormatStatFixed(stats.Acelf.Y));
        SetStat("acelfZ", FormatStatFixed(stats.Acelf.Z));
        SetStat("handb", FormatStatInt(stats.Handb));
        SetStat("airs", FormatStatFixed(stats.Airs));
        SetStat("airc", FormatStatInt(stats.Airc));
        SetStat("turn", stats.Turn == fix64.MinValue ? "" : ((int)stats.Turn).ToString(CultureInfo.InvariantCulture));
        SetStat("grip", FormatStatFixed(stats.Grip));
        SetStat("bounce", FormatStatFixed(stats.Bounce));
        SetStat("simag", FormatStatFixed(stats.Simag));
        SetStat("moment", FormatStatFixed(stats.Moment));
        SetStat("comprad", FormatStatFixed(stats.Comprad));
        SetStat("push", FormatStatFixed(stats.Push));
        SetStat("revpush", FormatStatFixed(stats.Revpush));
        SetStat("lift", FormatStatInt(stats.Lift));
        SetStat("revlift", FormatStatInt(stats.Revlift));
        SetStat("powerloss", FormatStatInt(stats.Powerloss));
        SetStat("flipy", FormatStatInt(stats.Flipy));
        SetStat("msquash", FormatStatInt(stats.Msquash));
        SetStat("clrad", FormatStatInt(stats.Clrad));
        SetStat("dammult", FormatStatFixed(stats.Dammult));
        SetStat("maxmag", FormatStatInt(stats.Maxmag));
        SetStat("dishandle", FormatStatFixed(stats.Dishandle));
        SetStat("outdam", FormatStatFixed(stats.Outdam));
        SetStat("turnradius", FormatStatInt(stats.TurnRadius));
        SetStat("roadgrip", FormatStatNullableFixed(stats.RoadGrip));
        SetStat("offroadgrip", FormatStatNullableFixed(stats.OffRoadGrip));
        SetStat("offtrackgrip", FormatStatNullableFixed(stats.OffTrackGrip));
    }

    private void SetStat(string key, string value)
    {
        if (_statFields[key].Value != value)
            _statFields[key].Value = value;
    }

    private static string FormatStatInt(int value)
        => value == int.MinValue ? "" : value.ToString(CultureInfo.InvariantCulture);

    private static string FormatStatFixed(fix64 value)
        => value == fix64.MinValue ? "" : ((float)value).ToString("0.######", CultureInfo.InvariantCulture);

    private static string FormatStatNullableFixed(fix64? value)
        => value is { } fixedValue ? FormatStatFixed(fixedValue) : "";

    // ── Wheels ─────────────────────────────────────────────────────────

    private Node WheelsTab() => Sx.Switch<(ModelEditorTab? Tab, int Wheel, int Version)
                                >(
        Sx.Computed(() => (_phase.ActiveTab, _selectedWheelIndex.Value, _wheelStateVersion.Value)),
        new Dictionary<(ModelEditorTab? Tab, int Wheel, int Version), Func<Node>>(),
        () =>
        {
            if (_phase.ActiveTab is { } tab)
            {
                LoadWheelFields(tab);
                LoadRimsFields(tab);
            }

            return BuildWheelsTab();
        }
                                );

    private Node BuildWheelsTab()
    {
        var tab = _phase.ActiveTab;

        if (tab is null)
            return PlaceholderTab("Open a car or skin model to edit its wheels.");
        if (tab.ModelType is not (ModelEditorTab.ModelTypeEnum.Car or ModelEditorTab.ModelTypeEnum.Skin))
            return PlaceholderTab("Wheel editing is available for car and skin models.");

        var specs = _phase.GetWheelSpecs(tab);

        if (specs.Count == 0)
        {
            return Sx.View(
                style: () => Sx.Styles(
                    flexGrow: 1,
                    flexDirection: FlexDirection.Column,
                    alignItems: Align.Center,
                    justifyContent: Justify.Center,
                    gapRow: 10
                ),
                children:
                [
                    Sx.Text(
                        style: () => Sx.TextStyles(
                            fontSize: 13,
                            foregroundColor: TextBlue,
                            horizontalAlignment: TextHorizontalAlignment.Center
                        ),
                        text: () => "No wheel definitions (w(...)) found in this model."
                    ),
                    Button.Create(
                        () => "CREATE 4 BASIC WHEELS",
                        AddBasicWheels,
                        ButtonVariant.Primary,
                        style: () => Sx.Styles(minWidth: 220)
                    ),
                    Sx.Text(
                        style: () => Sx.TextStyles(
                            fontSize: 10,
                            foregroundColor: new Color(255, 255, 255, 120)
                        ),
                        text: () => "Creates front and rear pairs; adjust them in this tab."
                    )
                ]
            );
        }

        var selected = Math.Clamp(_selectedWheelIndex.Value, 0, specs.Count - 1);

        return Sx.View(
            style: () => Sx.Styles(
                flexDirection: FlexDirection.Row,
                alignItems: Align.FlexStart,
                gapColumn: 14,
                gapRow: 6,
                flexGrow: 1,
                paddingTop: 2,
                paddingBottom: 2,
                paddingLeft: 8,
                paddingRight: 8,
                overflow: Overflow.Scroll
            ),
            children:
            [
                WheelList(specs),
                WheelEditor(specs[selected], selected),
                RimsEditor()
            ]
        );
    }

    private void AddBasicWheels()
    {
        PushHistory(coalesce: false);

        if (_phase.CreateBasicWheels() is { } error)
        {
            ShowError("Wheels", error);

            return;
        }

        _selectedWheelIndex.Value = 0;
        _wheelStateVersion.Value++;
        Refresh();
    }

    private void LoadWheelFields(ModelEditorTab tab)
    {
        var specs = _phase.GetWheelSpecs(tab);

        if (specs.Count == 0)
            return;

        var index = Math.Clamp(_selectedWheelIndex.Value, 0, specs.Count - 1);
        _selectedWheelIndex.Value = index;
        var spec = specs[index];
        _wheelX.Value = spec.X.ToString();
        _wheelY.Value = spec.Y.ToString();
        _wheelZ.Value = spec.Z.ToString();
        _wheelWidth.Value = spec.Width.ToString();
        _wheelHeight.Value = spec.Height.ToString();
        _wheelRotates.Value = spec.Rotates.ToString();
        _wheelCamber.Value = spec.Camber.ToString(CultureInfo.InvariantCulture);
        _wheelToe.Value = spec.Toe.ToString(CultureInfo.InvariantCulture);
    }

    private void LoadRimsFields(ModelEditorTab tab)
    {
        var rims = _phase.GetRimsSpec(tab, _selectedWheelIndex.Value);
        _rimR.Value = rims.R.ToString();
        _rimG.Value = rims.G.ToString();
        _rimB.Value = rims.B.ToString();
        _rimSize.Value = rims.Size.ToString();
        _rimDepth.Value = rims.Depth.ToString();
        _rimShiny.Value = rims.Shiny;
    }

    private static List<int> WheelIndices(int count)
    {
        var result = new List<int>(count);
        for (var i = 0; i < count; i++)
            result.Add(i);

        return result;
    }

    private Node WheelList(IReadOnlyList<ModelEditorPhase.WheelSpec> specs) => Sx.View(
        style: () => Sx.Styles(
            width: 180,
            flexShrink: 0,
            flexDirection: FlexDirection.Column,
            gapRow: 3
        ),
        children:
        [
            Sx.Text(
                style: () => Sx.TextStyles(fontSize: 10, fontStyle: FontStyle.Bold, foregroundColor: Blue),
                text: () => $"WHEELS · {specs.Count}"
            ),
            Sx.View(
                style: () => Sx.Styles(
                    flexDirection: FlexDirection.Row,
                    flexWrap: Wrap.Wrap,
                    gapColumn: 4,
                    gapRow: 4
                ),
                children: Sx.For(
                    each: () => WheelIndices(specs.Count),
                    row: (index, _) => WheelListButton(specs[index], index)
                )
            ),
            Sx.Text(
                style: () => Sx.TextStyles(fontSize: 9, foregroundColor: new Color(255, 255, 255, 110)),
                text: () => "* custom mesh"
            )
        ]
    );

    private Node WheelListButton(ModelEditorPhase.WheelSpec spec, int index) => Button.Create(
        () => spec.Custom ? $"W{index + 1}*" : $"W{index + 1}",
        () =>
        {
            if (_rimApplyPending && ReferenceEquals(_phase.ActiveTab, _rimApplyTab))
                ApplyRims(live: true);
            _selectedWheelIndex.Value = index;
        },
        active: () => _selectedWheelIndex.Value == index,
        size: ButtonSize.Sm,
        style: () => Sx.Styles(
            width: 40,
            minWidth: 40,
            paddingLeft: 0,
            paddingRight: 0,
            justifyContent: Justify.Center
        )
    );

    private Node WheelEditor(ModelEditorPhase.WheelSpec spec, int index) => Sx.View(
        style: () => Sx.Styles(width: 390, flexShrink: 0, flexDirection: FlexDirection.Column, gapRow: 2),
        children:
        [
            Sx.View(
                style: () => Sx.Styles(
                    flexDirection: FlexDirection.Row,
                    alignItems: Align.Center,
                    gapColumn: 6,
                    gapRow: 6
                ),
                children:
                [
                    Sx.Text(
                        style: () => Sx.TextStyles(fontSize: 10, fontStyle: FontStyle.Bold, foregroundColor: Blue),
                        text: () => $"WHEEL {index + 1}"
                    ),
                    Sx.Show(
                        when: () => spec.Custom,
                        then: () => Sx.Text(
                            style: () => Sx.TextStyles(
                                fontSize: 10,
                                foregroundColor: new Color(120, 220, 160)
                            ),
                            text: () => "CUSTOM MESH"
                        )
                    ),
                    Sx.View(style: () => Sx.Styles(flexGrow: 1)),
                    StepButton("APPLY", () => ApplyWheel(index), minWidth: 50)
                ]
            ),
            Sx.View(
                style: () => Sx.Styles(
                    flexDirection: FlexDirection.Row,
                    alignItems: Align.Center,
                    gapColumn: 6,
                    gapRow: 6,
                    height: 20
                ),
                children:
                [
                    WheelField("X", _wheelX, onChanged: () => ApplyWheel(index, live: true)),
                    WheelField("Y", _wheelY, onChanged: () => ApplyWheel(index, live: true)),
                    WheelField("Z", _wheelZ, onChanged: () => ApplyWheel(index, live: true))
                ]
            ),
            Sx.View(
                style: () => Sx.Styles(
                    flexDirection: FlexDirection.Row,
                    alignItems: Align.Center,
                    gapColumn: 6,
                    gapRow: 6,
                    height: 20
                ),
                children:
                [
                    WheelField("W", _wheelWidth, onChanged: () => ApplyWheel(index, live: true)),
                    WheelField("H", _wheelHeight, onChanged: () => ApplyWheel(index, live: true)),
                    WheelField("ROT", _wheelRotates, onChanged: () => ApplyWheel(index, live: true))
                ]
            ),
            Sx.View(
                style: () => Sx.Styles(flexDirection: FlexDirection.Row, alignItems: Align.Center, gapColumn: 8, height: 20),
                children:
                [
                    WheelField("CAMBER", _wheelCamber, labelWidth: 48, onChanged: () => ApplyWheel(index, live: true)),
                    WheelField("TOE", _wheelToe, labelWidth: 24, onChanged: () => ApplyWheel(index, live: true))
                ]
            ),
            Sx.View(
                style: () => Sx.Styles(
                    flexDirection: FlexDirection.Row,
                    flexWrap: Wrap.Wrap,
                    alignItems: Align.Center,
                    gapColumn: 6,
                    gapRow: 4
                ),
                children:
                [
                    Button.Create(
                        () => "STEER",
                        () => ToggleSteer(index),
                        active: () => _wheelRotates.Value == "11",
                        size: ButtonSize.Sm,
                        style: () => Sx.Styles(flexShrink: 0)
                    ),
                    StepButton("FLIP SIDE", () => FlipWheelSide(index), minWidth: 72),
                    StepButton("PUBLISH THIS WHEEL", () => PublishWheel(index), minWidth: 128),
                    Button.Create(
                        () => "MIRROR",
                        () => _mirrorWheelEdit.Value = !_mirrorWheelEdit.Value,
                        active: () => _mirrorWheelEdit.Value,
                        size: ButtonSize.Sm,
                        style: () => Sx.Styles(flexShrink: 0)
                    )
                ]
            ),
            Sx.Text(
                style: () => Sx.TextStyles(fontSize: 10, foregroundColor: new Color(255, 255, 255, 120)),
                text: () => "ROT 11 = steering · angles in degrees; MIRROR flips angle signs"
            )
        ]
    );

    private static Node WheelField(
        string label,
        Signal<string> field,
        float labelWidth = 22,
        Action? onChanged = null
    ) => Sx.View(
        name: () => "Model wheel field " + label,
        style: () => Sx.Styles(
            flexDirection: FlexDirection.Row,
            alignItems: Align.Center,
            gapColumn: 4,
            gapRow: 4
        ),
        children:
        [
            Sx.Text(
                style: () => Sx.TextStyles(fontSize: 10, foregroundColor: TextBlue),
                layout: () => Sx.Styles(width: labelWidth, flexShrink: 0),
                text: () => label
            ),
            ScaleNumberField(field, onChanged, "Model wheel " + label + " input")
        ]
    );

    private void ToggleSteer(int index)
    {
        _wheelRotates.Value = _wheelRotates.Value == "11" ? "0" : "11";
        ApplyWheel(index, live: true);
    }

    private void ApplyWheel(int index, bool live = false)
    {
        if (!int.TryParse(_wheelX.Value, out var x)
            || !int.TryParse(_wheelY.Value, out var y)
            || !int.TryParse(_wheelZ.Value, out var z)
            || !int.TryParse(_wheelWidth.Value, out var width)
            || !int.TryParse(_wheelHeight.Value, out var height)
            || !int.TryParse(_wheelRotates.Value, out var rotates))
        {
            if (!live)
                ShowError("Wheel", "Wheel values must be whole numbers.");

            return;
        }

        if (!float.TryParse(_wheelCamber.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var camber)
            || !float.IsFinite(camber)
            || !float.TryParse(_wheelToe.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var toe)
            || !float.IsFinite(toe))
        {
            if (!live)
                ShowError("Wheel", "Camber and toe must be finite angles in degrees.");

            return;
        }

        PushHistory(coalesce: live);

        if (_phase.SetWheels(BuildWheelEdits(index, x, y, z, rotates, width, height, camber, toe)) is { } error)
        {
            if (!live)
                ShowError("Wheel", error);
        }
        else if (!live && _phase.ActiveTab is { } tab)
        {
            LoadWheelFields(tab);
        }
    }

    private List<ModelEditorPhase.WheelEdit> BuildWheelEdits(
        int index,
        int x,
        int y,
        int z,
        int rotates,
        int width,
        int height,
        float camber,
        float toe
    )
    {
        var edits = new List<ModelEditorPhase.WheelEdit>(2)
        {
            new(index, x, y, z, rotates, width, height, camber, toe)
        };

        if (!_mirrorWheelEdit.Value || _phase.ActiveTab is not { } tab)
            return edits;

        var partner = _phase.FindMirrorPartner(tab, index);

        if (partner < 0 || partner == index)
            return edits;

        var specs = _phase.GetWheelSpecs(tab);

        if (partner >= specs.Count)
            return edits;

        var partnerSpec = specs[partner];
        edits.Add(
            new ModelEditorPhase.WheelEdit(
                partner,
                -x,
                y,
                z,
                partnerSpec.Rotates,
                partnerSpec.Width,
                partnerSpec.Height,
                -camber,
                -toe
            )
        );

        return edits;
    }

    // ── Wheel, collision box and attachment gizmo ──────────────────────

    private Node TransformGizmoOverlay() => Sx.View(
        style: () => Sx.Styles(
            position: Position.Absolute,
            left: 0,
            top: 0,
            width: "100%",
            height: "100%",
            pointerEvents: false,
            zIndex: 5
        ),
        children: new TransformGizmoCanvas(this)
    );

    private IEnumerable<object?> TransformGizmoHandles() =>
    [
        FaceHandle(0, -1),
        FaceHandle(0, 1),
        FaceHandle(1, -1),
        FaceHandle(1, 1),
        FaceHandle(2, -1),
        FaceHandle(2, 1),
        GizmoHandle(0, _gizmoX, 0.55f),
        GizmoHandle(0, _gizmoX, 1f),
        GizmoHandle(1, _gizmoY, 0.55f),
        GizmoHandle(1, _gizmoY, 1f),
        GizmoHandle(2, _gizmoZ, 0.55f),
        GizmoHandle(2, _gizmoZ, 1f)
    ];

    private Node GizmoHandle(int axis, Signal<Vector2> vector, float along) => Sx.View(
        name: () => along < 1 ? null : "Model gizmo handle " + GizmoAxisNames[axis],
        style: () => new Styles
        {
            Position = Position.Absolute,
            Left = GizmoHandlePosition(vector.Value, along).X,
            Top = GizmoHandlePosition(vector.Value, along).Y,
            Width = 26f / UiScale,
            Height = 26f / UiScale,
            BackgroundColor = Color.Transparent,
            ZIndex = 7,
            Display = GizmoHandleVisible(vector.Value) ? Display.Flex : Display.None,
        },
        onmousedown: e =>
        {
            e.StopPropagation();
            BeginGizmoDrag(axis, 0, e.Position, vector.Value);
        }
    );

    private Signal<Vector2> GizmoAxisSignal(int axis) => axis switch { 0 => _gizmoX, 1 => _gizmoY, _ => _gizmoZ };

    private Vector2? GizmoFacePosition(int axis, int side)
        => _gizmoFaces[FaceIndex(axis, side)].Value is { } position && GizmoHandleVisible(GizmoAxisSignal(axis).Value)
            ? position
            : null;

    private Node FaceHandle(int axis, int side) => Sx.View(
        style: () =>
        {
            var position = GizmoFacePosition(axis, side);
            const float size = GizmoFaceSize + 4;

            return new Styles
            {
                Position = Position.Absolute,
                Left = ((position?.X ?? 0) - size / 2) / UiScale,
                Top = ((position?.Y ?? 0) - size / 2) / UiScale,
                Width = size / UiScale,
                Height = size / UiScale,
                BackgroundColor = Color.Transparent,
                // Above the arrows, which would otherwise cover the squares of a box about their own length.
                ZIndex = 8,
                Display = position is null ? Display.None : Display.Flex,
            };
        },
        onmousedown: e =>
        {
            e.StopPropagation();
            BeginGizmoDrag(axis, side, e.Position, GizmoAxisSignal(axis).Value);
        }
    );

    private static float UiScale => Math.Max(G.Scale, 0.01f);

    private bool GizmoHandleVisible(Vector2 axisVector)
        // A stage piece is edited from far away, where a unit is a fraction of a pixel.
        => _gizmoVisible.Value
           && (_gizmoTarget.Value == GizmoTarget.Attachment
               ? axisVector != Vector2.Zero
               : axisVector.LengthSquared() > 0.25f);

    private Vector2 GizmoHandlePosition(Vector2 axisVector, float along)
    {
        var origin = _gizmoOrigin.Value;
        var position = axisVector == Vector2.Zero
            ? origin
            : origin + Vector2.Normalize(axisVector) * (GizmoAxisLength * along);

        return (position - new Vector2(13f, 13f)) / UiScale;
    }

    private sealed class TransformGizmoCanvas : Component
    {
        private readonly ModelEditorView _view;

        public TransformGizmoCanvas(ModelEditorView view)
        {
            _view = view;
            Styles = Sx.Styles(width: "100%", height: "100%", pointerEvents: false);
        }

        protected override void RenderContent(Vector2 position, Vector2 size)
        {
            _view.DrawAttachments();

            if (!_view._gizmoVisible.Value)
                return;

            var origin = _view._gizmoOrigin.Value;

            for (var axis = 0; axis < 3; axis++)
            {
                var vector = _view.GizmoAxisSignal(axis).Value;
                if (_view.GizmoHandleVisible(vector))
                    DrawAxis(origin, vector, GizmoColors[axis]);
            }

            var left = (int)MathF.Round(origin.X - 7f);
            var top = (int)MathF.Round(origin.Y - 7f);
            G.SetColor(new Color(235, 238, 245));
            G.FillRect(left, top, 14, 14);
            G.SetColor(new Color(20, 25, 35));
            G.DrawRect(left, top, 14, 14);

            for (var axis = 0; axis < 3; axis++)
            {
                DrawFace(_view.GizmoFacePosition(axis, -1), GizmoColors[axis]);
                DrawFace(_view.GizmoFacePosition(axis, 1), GizmoColors[axis]);
            }
        }

        private static void DrawFace(Vector2? position, Color color)
        {
            if (position is not { } center)
                return;

            var left = (int)MathF.Round(center.X - GizmoFaceSize / 2);
            var top = (int)MathF.Round(center.Y - GizmoFaceSize / 2);
            G.SetColor(color);
            G.FillRect(left, top, (int)GizmoFaceSize, (int)GizmoFaceSize);
            G.SetColor(new Color(20, 25, 35));
            G.DrawRect(left, top, (int)GizmoFaceSize, (int)GizmoFaceSize);
        }

        private static void DrawAxis(Vector2 origin, Vector2 axis, Color color)
        {
            var direction = Vector2.Normalize(axis);
            var perpendicular = new Vector2(-direction.Y, direction.X);
            var start = origin + direction * 10f;
            var shaftEnd = origin + direction * 52f;
            var tip = origin + direction * GizmoAxisLength;
            const float halfWidth = 1.5f;

            Span<int> xs = stackalloc int[4];
            Span<int> ys = stackalloc int[4];
            xs[0] = (int)MathF.Round(start.X + perpendicular.X * halfWidth);
            ys[0] = (int)MathF.Round(start.Y + perpendicular.Y * halfWidth);
            xs[1] = (int)MathF.Round(shaftEnd.X + perpendicular.X * halfWidth);
            ys[1] = (int)MathF.Round(shaftEnd.Y + perpendicular.Y * halfWidth);
            xs[2] = (int)MathF.Round(shaftEnd.X - perpendicular.X * halfWidth);
            ys[2] = (int)MathF.Round(shaftEnd.Y - perpendicular.Y * halfWidth);
            xs[3] = (int)MathF.Round(start.X - perpendicular.X * halfWidth);
            ys[3] = (int)MathF.Round(start.Y - perpendicular.Y * halfWidth);

            G.SetColor(color);
            G.FillPolygon(xs, ys, 4);

            xs[0] = (int)MathF.Round(tip.X);
            ys[0] = (int)MathF.Round(tip.Y);
            xs[1] = (int)MathF.Round(shaftEnd.X + perpendicular.X * 6f);
            ys[1] = (int)MathF.Round(shaftEnd.Y + perpendicular.Y * 6f);
            xs[2] = (int)MathF.Round(shaftEnd.X - perpendicular.X * 6f);
            ys[2] = (int)MathF.Round(shaftEnd.Y - perpendicular.Y * 6f);
            G.FillPolygon(xs, ys, 3);
        }
    }

    private void BeginGizmoDrag(int axis, int face, Vector2 position, Vector2 axisVector)
    {
        _ = _revision.Value;

        if (_phase.ActiveTab is not { } tab)
            return;

        if (_gizmoTarget.Value == GizmoTarget.Attachment)
        {
            if (SelectedAttachment() is not { } attachment || !ModelEditorPhase.AttachmentSourceMatches(tab))
                return;

            _gizmoAxis = axis;
            _gizmoDragStart = position;
            _gizmoAxisVector = axisVector;
            _gizmoStartAttachment = attachment;

            return;
        }

        if (_gizmoTarget.Value == GizmoTarget.Box)
        {
            var box = tab.SelectedCollisionIndex;

            if (!ModelEditorPhase.CollisionSourceMatches(tab, box))
                return;

            _gizmoAxis = axis;
            _gizmoFace = face;
            _gizmoDragStart = position;
            _gizmoAxisVector = axisVector;
            _gizmoStartRadius = RadPolygonSource.TrackValue(tab.TextContent, box, "rad" + GizmoAxisNames[axis]);
            _gizmoStartOffset = RadPolygonSource.TrackValue(tab.TextContent, box, "t" + GizmoAxisNames[axis]);
            _gizmoBoxValue = (_gizmoStartRadius, _gizmoStartOffset);

            return;
        }

        var specs = _phase.GetWheelSpecs(tab);
        var index = _selectedWheelIndex.Value;

        if (index < 0 || index >= specs.Count)
            return;

        _gizmoAxis = axis;
        _gizmoDragStart = position;
        _gizmoAxisVector = axisVector;
        _gizmoStartSpec = specs[index];
    }

    public void TransformGizmoMouseMoved(int x, int y, bool ctrl, bool shift)
    {
        if (_gizmoTarget.Value == GizmoTarget.Attachment)
            UpdateAttachmentDrag(new Vector2(x, y), ctrl, shift);
        else if (_gizmoTarget.Value == GizmoTarget.Box)
            UpdateBoxDrag(new Vector2(x, y), ctrl, shift);
        else
            UpdateWheelDrag(new Vector2(x, y));
    }

    public void EndTransformGizmoDrag() => _gizmoAxis = -1;

    private void UpdateBoxDrag(Vector2 position, bool ctrl, bool shift)
    {
        if (_gizmoAxis < 0 || _phase.ActiveTab is not { } tab || _gizmoAxisVector.LengthSquared() < 0.0001f)
            return;

        var raw = Vector2.Dot(position - _gizmoDragStart, _gizmoAxisVector) / _gizmoAxisVector.LengthSquared();
        var delta = shift ? (int)MathF.Round(raw / 10) * 10 : (int)MathF.Round(raw);
        var (radius, offset) = (_gizmoStartRadius, _gizmoStartOffset);

        if (_gizmoFace == 0)
            offset += delta;
        else
        {
            var outward = delta * _gizmoFace;

            if (ctrl)
                radius = Math.Max(0, radius + outward);
            else
            {
                // The opposite face stays where it is, so the centre moves half as far as the dragged one.
                var half = Math.Max((int)MathF.Round(outward / 2f), -radius);
                radius += half;
                offset += half * _gizmoFace;
            }
        }

        if (_gizmoBoxValue == (radius, offset))
            return;

        _gizmoBoxValue = (radius, offset);
        PushHistory(coalesce: true);
        var axis = GizmoAxisNames[_gizmoAxis];
        _phase.SetCollisionBox(
            tab.SelectedCollisionIndex,
            new Dictionary<string, int> { ["rad" + axis] = radius, ["t" + axis] = offset }
        );
    }

    private void UpdateWheelDrag(Vector2 position)
    {
        if (_gizmoAxis < 0 || _phase.ActiveTab is not { } tab)
            return;

        var lengthSquared = _gizmoAxisVector.LengthSquared();

        if (lengthSquared < 0.0001f)
            return;

        var index = _selectedWheelIndex.Value;
        var specs = _phase.GetWheelSpecs(tab);

        if (index < 0 || index >= specs.Count)
            return;

        var rawDelta = Vector2.Dot(position - _gizmoDragStart, _gizmoAxisVector) / lengthSquared;
        var delta = (int)Math.Round(rawDelta);
        var spec = _gizmoStartSpec;
        var x = spec.X;
        var y = spec.Y;
        var z = spec.Z;

        switch (_gizmoAxis)
        {
            case 0: x += delta; break;
            case 1: y += delta; break;
            default: z += delta; break;
        }

        PushHistory(coalesce: true);
        var edits = BuildWheelEdits(index, x, y, z, spec.Rotates, spec.Width, spec.Height, spec.Camber, spec.Toe);
        _phase.SetWheels(edits);

        _wheelX.Value = x.ToString();
        _wheelY.Value = y.ToString();
        _wheelZ.Value = z.ToString();
    }

    private void FlipWheelSide(int index)
    {
        if (!int.TryParse(_wheelWidth.Value, out var width))
            return;

        _wheelWidth.Value = (-width).ToString();
        ApplyWheel(index, live: true);
    }

    private Node RimsEditor() => Sx.View(
        style: () => Sx.Styles(width: 340, flexShrink: 0, flexDirection: FlexDirection.Column, gapRow: 2),
        children:
        [
            Sx.View(
                style: () => Sx.Styles(
                    flexDirection: FlexDirection.Row,
                    alignItems: Align.Center,
                    gapColumn: 6,
                    gapRow: 6
                ),
                children:
                [
                    Sx.Text(
                        style: () => Sx.TextStyles(fontSize: 10, fontStyle: FontStyle.Bold, foregroundColor: Blue),
                        text: () => $"WHEEL {_selectedWheelIndex.Value + 1} RIMS"
                    ),
                    Sx.View(
                        style: () => Sx.Styles(
                            width: 28,
                            height: 14,
                            flexShrink: 0,
                            borderRadius: 3,
                            borderTop: 1,
                            borderBottom: 1,
                            borderLeft: 1,
                            borderRight: 1,
                            borderColor: new Color(255, 255, 255, 70),
                            backgroundColor: RimSwatchColor()
                        )
                    ),
                    Sx.View(style: () => Sx.Styles(flexGrow: 1)),
                    StepButton("APPLY", () => ApplyRims(), minWidth: 50)
                ]
            ),
            new HsbColorPicker(
                () => new Color3(
                    RimChannel(_rimR),
                    RimChannel(_rimG),
                    RimChannel(_rimB)
                ),
                color =>
                {
                    _rimR.Value = color.R.ToString();
                    _rimG.Value = color.G.ToString();
                    _rimB.Value = color.B.ToString();
                    ScheduleRimApply();
                }
            ),
            Sx.View(
                style: () => Sx.Styles(
                    flexDirection: FlexDirection.Row,
                    alignItems: Align.Center,
                    gapColumn: 6,
                    gapRow: 6,
                    height: 20
                ),
                children:
                [
                    WheelField("SIZE", _rimSize, 30, ScheduleRimApply),
                    WheelField("DEPTH", _rimDepth, 34, ScheduleRimApply),
                    Controls.Checkbox(
                        () => _rimShiny.Value,
                        () =>
                        {
                            _rimShiny.Value = !_rimShiny.Value;
                            ScheduleRimApply();
                        },
                        () => "SHINY"
                    )
                ]
            )
        ]
    );

    private static short RimChannel(Signal<string> signal)
        => BracketParser.TryParseColorChannel(signal.Value, out var value) ? value : (short)0;

    private Color RimSwatchColor()
        => new((byte)RimChannel(_rimR), (byte)RimChannel(_rimG), (byte)RimChannel(_rimB));

    private void ApplyRims(bool live = false)
    {
        _rimApplyPending = false;

        if (!BracketParser.TryParseColorChannel(_rimR.Value, out var r)
            || !BracketParser.TryParseColorChannel(_rimG.Value, out var g)
            || !BracketParser.TryParseColorChannel(_rimB.Value, out var b)
            || !int.TryParse(_rimSize.Value, out var size)
            || !int.TryParse(_rimDepth.Value, out var depth))
        {
            if (!live)
                ShowError("Rims", "Rim values must be whole numbers.");

            return;
        }

        PushHistory(coalesce: live);

        if (_phase.SetRims(_selectedWheelIndex.Value, r, g, b, size, depth, _rimShiny.Value) is { } error)
        {
            if (!live)
                ShowError("Rims", error);
        }
        else if (!live && _phase.ActiveTab is { } tab)
        {
            LoadRimsFields(tab);
        }
    }

    private Node PlaceholderTab(string message) => Sx.View(
        style: () => Sx.Styles(flexGrow: 1, paddingTop: 16, paddingBottom: 16, paddingLeft: 16, paddingRight: 16),
        children: Sx.Text(
            style: () => Sx.TextStyles(fontSize: 13, foregroundColor: TextBlue),
            text: () => message
        )
    );

    // ── Tabs / files ───────────────────────────────────────────────────

    private void OpenRenameModel()
    {
        if (_phase.ActiveTab is not { } tab || ModelEditorPhase.GetLocalModelFile(tab) is not { } path)
            return;

        var root = $"./data/models/user/{ModelEditorPhase.CategoryFor(tab.ModelType)}";
        _renamePath.Value = Path.GetRelativePath(root, path)[..^4].Replace('\\', '/');
        _renameModel.Value = tab;
    }

    private Node RenameModelDialog() => Modal(
        () => _renameModel.Value is not null,
        () => DialogPanel(() => [
            DialogTitle("RENAME / MOVE MODEL FILE", "Enter a path within the current model category, e.g. rar1/dragrace."),
            Controls.TextField(
                () => _renamePath.Value,
                value => _renamePath.Value = value,
                () => "Folder and filename without .rad"
            ),
            Sx.View(
                style: () => Sx.Styles(justifyContent: Justify.FlexEnd, gapColumn: 10),
                children: [
                    Button.Create(
                        () => "RENAME",
                        () =>
                        {
                            if (_renameModel.Value is not { } tab)
                                return;
                            if (_phase.RenameLocalModel(tab, _renamePath.Value) is { } error)
                                ShowError("Could not rename model", error);
                            else
                                _renameModel.Value = null;
                        },
                        ButtonVariant.Primary
                    ),
                    Button.Create(() => "CANCEL", () => _renameModel.Value = null)
                ]
            )
        ]
        ),
        () => _renameModel.Value = null
    );

    private void RequestDeleteModel()
    {
        if (_phase.ActiveTab is not { } tab || ModelEditorPhase.GetLocalModelFile(tab) is not { } path)
            return;

        GameSparker.MessageWindow.ShowYesNo(
            "Delete local model?",
            $"Permanently delete '{Path.GetFileName(path)}' from your local files? Unsaved edits will be lost.",
            result =>
            {
                if (result == MessageWindow.MessageResult.Yes)
                    _phase.DeleteLocalModel(tab, path);
            }
        );
    }

    private void RequestCloseTab(int index)
    {
        if (index < 0)
            return;

        if (!_phase.TabHasUnsavedChanges(index))
        {
            _phase.PerformCloseTab(index);

            return;
        }

        var tab = _phase.Tabs[index];
        ShowConfirm(
            "Unsaved Changes",
            $"Save changes to {Path.GetFileName(tab.ModelPath)}?",
            [
                new ConfirmAction(
                    "Save",
                    () =>
                    {
                        if (_phase.SaveTab(tab) is { } error)
                        {
                            ShowSaveError(tab, error);

                            return;
                        }

                        _phase.PerformCloseTab(IndexOfTab(tab));
                    }
                ),
                new ConfirmAction("Don't Save", () => _phase.PerformCloseTab(IndexOfTab(tab))),
                new ConfirmAction("Cancel", () => { })
            ]
        );
    }

    public void RequestExit()
    {
        var dirty = _phase.Tabs.Where(tab => tab.TextEditorDirty && tab.ModelPath != null).ToList();

        if (dirty.Count == 0)
        {
            _phase.ExitModelViewer();

            return;
        }

        var names = string.Join(", ", dirty.Select(tab => Path.GetFileName(tab.ModelPath)));
        ShowConfirm(
            "Unsaved Changes",
            $"Save changes to: {names}?",
            [
                new ConfirmAction(
                    "Save All",
                    () =>
                    {
                        foreach (var tab in dirty)

                            if (_phase.SaveTab(tab) is { } error)
                            {
                                ShowSaveError(tab, error);

                                return;
                            }

                        _phase.ExitModelViewer();
                    }
                ),
                new ConfirmAction("Don't Save", _phase.ExitModelViewer),
                new ConfirmAction("Cancel", () => { })
            ]
        );
    }

    private void OpenNewModelDialog()
    {
        _newModelSession++;
        _newName.Value = "";
        _newModelFileImporting.Value = false;
        _newImport.Value = false;
        _newReference.Value = 0;
        _newModelOpen.Value = true;
    }

    private void PublishWheel(int index)
    {
        if (_phase.ActiveTab is not { } tab)
            return;

        if (_rimApplyPending && ReferenceEquals(tab, _rimApplyTab))
        {
            _rimApplyPending = false;
            ApplyRims(live: true);
        }

        Rad3d wheel;
        string name;

        try
        {
            var car = ModelEditorPhase.ParseEditedModel(tab.TextContent, tab.ModelType, tab.ModelPath ?? "editing");

            if (index >= car.Wheels.Length)
            {
                ShowError("Publish", "Wheel not found.");

                return;
            }

            name = $"{Path.GetFileNameWithoutExtension(tab.ModelPath) ?? tab.GetDisplayName()} wheel";
            wheel = ModelEditorPhase.ExtractWheel(car, index, name);
        }
        catch (Exception ex)
        {
            ShowError("Publish", $"The model could not be read: {ex.Message}");

            return;
        }

        OpenPublishDialog(wheel, AssetKind.Wheel, name);
    }

    private bool IsNewModelSession(int session) => _phase.IsOpen && _newModelOpen.Value && _newModelSession == session;

    private void OpenModelFilePicker()
    {
        if (OperatingSystem.IsBrowser() || _newModelFileImporting.Value)
            return;

        var session = _newModelSession;

        try
        {
            SdlFileDialog.OpenFile(
                GameSparker.Game.Window.Handle,
                [("Model files", "rad;obj")],
                null,
                files =>
                {
                    if (files.Count > 0 && IsNewModelSession(session))
                        ImportSelectedModelFile(files[0]);
                }
            );
        }
        catch (InvalidOperationException ex)
        {
            ShowError("Import Model", ex.Message);
        }
    }

    private void ImportSelectedModelFile(string sourcePath)
    {
        var name = _newName.Value.Trim();
        if (name.Length == 0)
            name = Path.GetFileNameWithoutExtension(sourcePath).Trim();

        name = name.Replace('\\', '/');

        if (!EditorAssetPath.IsValid(name))
        {
            ShowError("Import Model", "Enter a valid local model name.");

            return;
        }

        var session = ++_newModelSession;
        var type = _newType.Value;
        var openInNewTab = _newOpenInTab.Value;
        ConfirmModelReplacement(openInNewTab, () => _ = ImportModelFileAsync(sourcePath, name, type, openInNewTab, session));
    }

    private async Task ImportModelFileAsync(
        string sourcePath,
        string name,
        ModelEditorTab.ModelTypeEnum type,
        bool openInNewTab,
        int session
    )
    {
        bool IsCurrent() => IsNewModelSession(session);

        if (!IsCurrent())
            return;

        _newModelFileImporting.Value = true;
        using var loading = LoadingWork.Begin("Importing model file...");

        try
        {
            await _phase.ImportModelFileAsync(sourcePath, name, type, openInNewTab, IsCurrent);
            if (IsCurrent())
                _newModelOpen.Value = false;
        }
        catch (Exception ex)
        {
            await LoadingWork.NextFrame;
            if (IsCurrent())
                ShowError("Import Model", ex.Message);
        }
        finally
        {
            if (_newModelSession == session)
                _newModelFileImporting.Value = false;
        }
    }

    private void OpenLoadDialog()
    {
        RefreshLoadFiles();
        _loadOpen.Value = true;
    }

    private void RefreshLoadFiles()
    {
        _phase.RefreshUserModels();
        _loadFiles.Value = _phase.UserModelNames;
        Refresh();
    }

    private void LoadSelectedModel(string path)
    {
        var openInNewTab = _loadOpenInTab.Value;

        async void Load()
        {
            _loadOpen.Value = false;
            var error = await _phase.LoadModelAsync(path, openInNewTab);
            await LoadingWork.NextFrame;
            if (_phase.IsOpen && error is not null)
                ShowError("Parse Error", error, _phase.ActiveTab is { } tab && tab.ModelPath == path ? tab.ParseErrorLine : null);
        }

        ConfirmModelReplacement(openInNewTab, Load);
    }

    private void ConfirmModelReplacement(bool openInNewTab, Action proceed)
    {
        if (openInNewTab || _phase.ActiveTab is not { TextEditorDirty: true, ModelPath: { } path } tab)
        {
            proceed();

            return;
        }

        ShowConfirm(
            "Unsaved Changes",
            $"Save changes to {Path.GetFileName(path)}?",
            [
                new ConfirmAction(
                    "Save",
                    () =>
                    {
                        if (_phase.SaveTab(tab) is { } error)
                        {
                            ShowSaveError(tab, error);

                            return;
                        }

                        proceed();
                    }
                ),
                new ConfirmAction("Don't Save", proceed),
                new ConfirmAction("Cancel", () => { })
            ]
        );
    }

    // ── Dialogs ────────────────────────────────────────────────────────

    private Node NewModelDialog() => Modal(
        () => _newModelOpen.Value,
        () => DialogPanel(
            () => [
                DialogTitle("NEW MODEL", "Create a model in data/models/user."),
                Sx.Text(
                    style: () => Sx.TextStyles(fontSize: 11, foregroundColor: TextBlue),
                    text: () => "MODEL TYPE"
                ),
                Sx.View(
                    style: () => Sx.Styles(flexDirection: FlexDirection.Row, gapColumn: 8),
                    children:
                        [
                            TypeButton("CAR", ModelEditorTab.ModelTypeEnum.Car, "Model type Car"),
                            TypeButton("SKIN", ModelEditorTab.ModelTypeEnum.Skin, "Model type Skin"),
                            TypeButton("STAGE SCENERY", ModelEditorTab.ModelTypeEnum.Stage, "Model type Scenery"),
                            TypeButton("WHEEL", ModelEditorTab.ModelTypeEnum.Wheel, "Model type Wheel")
                        ]
                ),
                Sx.Text(
                    style: () => Sx.TextStyles(fontSize: 11, foregroundColor: TextBlue),
                    text: () => "MODEL NAME"
                ),
                Controls.TextField(
                    () => _newName.Value,
                    value => _newName.Value = value,
                    () => "Optional for file or Archive imports"
                ),
                Controls.Checkbox(
                    () => _newOpenInTab.Value,
                    () => _newOpenInTab.Value = !_newOpenInTab.Value,
                    () => "Open in new tab"
                ),
                Sx.Show(
                    () => _newType.Value != ModelEditorTab.ModelTypeEnum.Wheel,
                    () => Controls.Checkbox(
                        () => _newImport.Value,
                        () => _newImport.Value = !_newImport.Value,
                        () => "Import reference model"
                    )
                ),
                Sx.Show(
                    when: () => _newImport.Value && _newType.Value != ModelEditorTab.ModelTypeEnum.Wheel,
                    then: () => Sx.View(
                        style: () => Sx.Styles(flexDirection: FlexDirection.Column, gapRow: 6),
                        children:
                            [
                                Sx.Text(
                                    style: () => Sx.TextStyles(fontSize: 11, foregroundColor: TextBlue),
                                    text: () => "REFERENCE"
                                ),
                                Controls.Dropdown(
                                    options: () => _newType.Value is ModelEditorTab.ModelTypeEnum.Car or ModelEditorTab
                                        .ModelTypeEnum.Skin
                                            ? BackendGameSparker.CarRads
                                        : BackendGameSparker.StageRads,
                                    value: () => _newReference.Value,
                                    onSelect: index => _newReference.Value = index
                                )
                            ]
                    )
                ),
                Sx.Show(
                    () => !_newModelFileImporting.Value,
                    () => new[]
                    {
                        OperatingSystem.IsBrowser() ? null : Button.Create(() => "IMPORT .RAD / .OBJ", OpenModelFilePicker),
                        OwnedAssetImport.Build(
                            () => _newModelOpen.Value && _phase.IsOpen && !_newModelFileImporting.Value,
                            () => _newModelSession,
                            () => _newType.Value switch
                            {
                                ModelEditorTab.ModelTypeEnum.Car => "Car",
                                ModelEditorTab.ModelTypeEnum.Wheel => "Wheel",
                                ModelEditorTab.ModelTypeEnum.Skin => "Skin",
                                _ => "StagePiece"
                            },
                            () => _newName.Value,
                            _phase.ImportOwnedModelAsync,
                            () => { _newModelOpen.Value = false; Refresh(); },
                            CreateModel,
                            (label, submit) => Sx.View(
                                style: () => Sx.Styles(
                                    flexDirection: FlexDirection.Row,
                                    justifyContent: Justify.FlexEnd,
                                    gapColumn: 10,
                                    gapRow: 10,
                                    marginTop: 4
                                ),
                                children:
                                [
                                    NewModelCancelButton(),
                                    Button.Create(
                                        label,
                                        submit,
                                        ButtonVariant.Primary,
                                        style: () => Sx.Styles(minWidth: 120)
                                    )
                                ]
                            )
                        )
                    },
                    NewModelCancelButton
                )
            ],
            style: () => Sx.Styles(width: 520, paddingTop: 22, paddingBottom: 22, paddingLeft: 24, paddingRight: 24)
        ),
        () => _newModelOpen.Value = false,
        name: () => "Model editor new dialog"
    );

    private Node NewModelCancelButton() => Button.Create(
        () => "CANCEL",
        () => _newModelOpen.Value = false,
        variant: ButtonVariant.Ghost,
        style: () => Sx.Styles(minWidth: 100),
        name: () => "Model editor new cancel"
    );

    private Node TypeButton(string label, ModelEditorTab.ModelTypeEnum type, string name)
    {
        return Button.Create(
            () => label,
            () =>
            {
                _newType.Value = type;
                _newReference.Value = 0;
                if (type == ModelEditorTab.ModelTypeEnum.Skin)
                    _newImport.Value = true;
            },
            active: () => _newType.Value == type,
            size: ButtonSize.Sm,
            style: () => Sx.Styles(minWidth: 100),
            name: () => name
        );
    }

    private void CreateModel()
    {
        if (_newModelFileImporting.Value)
            return;

        if (_phase.CreateNewModel(
            _newName.Value,
            _newType.Value,
            _newImport.Value,
            _newReference.Value,
            _newOpenInTab.Value
        ) is { } error)
        {
            ShowError("Create Model", error);

            return;
        }

        _newModelOpen.Value = false;
        _newName.Value = "";
        _newImport.Value = false;
    }

    private Node LoadModelDialog() => EditorFilePicker.Build(
        "model",
        "data/models/user",
        () => _loadOpen.Value,
        () => _loadOpen.Value = false,
        () => _loadFiles.Value,
        RefreshLoadFiles,
        _loadOpenInTab,
        file => LoadSelectedModel("./data/models/user/" + file),
        file => file[..file.IndexOf('/')],
        file => file[(file.IndexOf('/') + 1)..]
    );

    private Node PolygonEditorDialog() => Sx.Show(
        when: () =>
        {
            _ = _revision.Value;

            return _phase.ActiveTab is { ShowPolygonEditor: true };
        },
        then: () => Sx.View(
            style: () => LeftPanelStyle with { ZIndex = 20 },
            children:
            [
                Sx.View(
                    style: () => Sx.Styles(
                        flexDirection: FlexDirection.Row,
                        alignItems: Align.Center,
                        gapColumn: 6,
                        gapRow: 6,
                        paddingTop: 8,
                        paddingBottom: 8,
                        paddingLeft: 10,
                        paddingRight: 10,
                        flexShrink: 0
                    ),
                    children:
                    [
                        Sx.Text(
                            style: () => Sx.TextStyles(
                                fontSize: 13,
                                fontFamily: FontFamily.Adventure,
                                fontStyle: FontStyle.Bold,
                                foregroundColor: Blue
                            ),
                            text: PolygonTitle
                        ),
                        Sx.Text(
                            style: () => Sx.TextStyles(
                                fontSize: 11,
                                foregroundColor: new Color(255, 200, 100)
                            ),
                            layout: () => Sx.Styles(flexShrink: 0),
                            text: () =>
                            {
                                _ = _revision.Value;

                                return _phase.ActiveTab?.PolygonEditorDirty == true ? "MODIFIED" : "";
                            }
                        ),
                        Sx.View(style: () => Sx.Styles(flexGrow: 1)),
                        CodeAction("APPLY", ApplyPolygonEditor),
                        CodeAction("CANCEL", RequestClosePolygonEditor)
                    ]
                ),
                Sx.Text(
                    style: () => Sx.TextStyles(fontSize: 11, foregroundColor: TextBlue),
                    layout: () => Sx.Styles(
                        paddingLeft: 10,
                        paddingRight: 10,
                        paddingBottom: 4,
                        flexShrink: 0
                    ),
                    text: PolygonInfo
                ),
                Sx.View(
                    style: () => Sx.Styles(
                        flexGrow: 1,
                        minHeight: 0,
                        paddingLeft: 8,
                        paddingRight: 8
                    ),
                    children: CreateCodeEditor(
                        () => Sx.Styles(flexGrow: 1, minHeight: 0),
                        () =>
                        {
                            _ = _polygonVersion.Value;

                            return _phase.ActiveTab?.PolygonEditorContent ?? "";
                        },
                        value =>
                        {
                            if (_phase.ActiveTab is not { } tab)
                                return;
                            tab.PolygonEditorContent = value;
                            tab.PolygonEditorDirty = true;
                            Refresh();
                        }
                    )
                ),
                Sx.View(
                    style: () => Sx.Styles(
                        flexDirection: FlexDirection.Row,
                        alignItems: Align.Center,
                        gapColumn: 6,
                        gapRow: 6,
                        flexWrap: Wrap.Wrap,
                        paddingTop: 6,
                        paddingBottom: 8,
                        paddingLeft: 10,
                        paddingRight: 10
                    ),
                    children:
                    [
                        Sx.Text(
                            style: () => Sx.TextStyles(fontSize: 10, foregroundColor: TextBlue),
                            text: () => "SPECIAL FLAGS"
                        ),
                        .. PolygonFlagButtons()
                    ]
                )
            ]
        )
    );

    private IEnumerable<object?> PolygonFlagButtons()
    {
        _ = _revision.Value;
        var collision = _phase.ActiveTab?.PolygonEditorIsCollision == true;
        var flags = collision ? new[] { "dam()", "notwall()" } : ["gr(-18)", "decal", "shiny", "noOutline()"];

        return flags.Select(flag => (object?)Button.Create(
                () => flag,
                () => _phase.InsertPolygonFlag(flag),
                size: ButtonSize.Sm
            )
        );
    }

    private string PolygonTitle()
    {
        _ = _revision.Value;

        if (_phase.ActiveTab is not { } tab)
            return "EDIT POLYGON";

        if (tab.PolygonEditorIsCollision)
            return "EDIT COLLISION";

        return tab.PolygonEditorIsWheel
            ? $"EDIT WHEEL {tab.PolygonEditorWheelIndex + 1} POLYGON"
            : "EDIT POLYGON";
    }

    private string PolygonInfo()
    {
        _ = _revision.Value;

        if (_phase.ActiveTab is not { } tab)
            return "";

        if (tab.PolygonEditorIsCollision)
            return $"Editing collision {tab.SelectedCollisionIndex + 1} of {tab.Object?.Boxes.Count ?? 0}";

        if (tab.PolygonEditorIsWheel)
        {
            var wheelIndex = tab.PolygonEditorWheelIndex;

            if (tab.Object is not null && wheelIndex >= 0 && wheelIndex < tab.Object.WheelObjects.Count)
                return
                    $"Editing wheel {wheelIndex + 1}, polygon {tab.PolygonEditorLastSelectedIndex + 1} of {tab.Object.WheelObjects[wheelIndex].Mesh.Polys.Length}";

            return $"Editing wheel polygon {tab.PolygonEditorLastSelectedIndex + 1}";
        }

        return $"Editing polygon {tab.PolygonEditorLastSelectedIndex + 1} of {tab.Object?.Mesh.Polys.Length ?? 0}";
    }

    private void ApplyPolygonEditor()
    {
        _ = _revision.Value;

        if (_phase.ActiveTab is not { } tab)
            return;

        if (string.IsNullOrWhiteSpace(tab.PolygonEditorContent))
        {
            var itemType = tab.PolygonEditorIsCollision ? "collision"
                : tab.PolygonEditorIsWheel ? "wheel polygon" : "polygon";
            var index = tab.PolygonEditorIsCollision ? tab.SelectedCollisionIndex
                : tab.PolygonEditorIsWheel ? tab.SelectedWheelPolygonIndex
                : tab.SelectedPolygonIndex;
            ShowConfirm(
                "Remove Element",
                $"Are you sure you want to remove this {itemType}?\n\nThis will delete {itemType} {index + 1} from the model.",
                [new ConfirmAction("Remove", () => ApplyPolygonEditor(removeElement: true))]
            );

            return;
        }

        ApplyPolygonEditor(removeElement: false);
    }

    private void ApplyPolygonEditor(bool removeElement)
    {
        PushHistory(coalesce: false);
        if (_phase.ApplyPolygonEditorChanges(removeElement) is { } error)
            ShowError("Parse Error", error, _phase.ActiveTab?.ParseErrorLine);
    }

    private void RequestClosePolygonEditor()
    {
        _ = _revision.Value;

        if (_phase.ActiveTab is not { } tab)
            return;

        if (!tab.PolygonEditorDirty)
        {
            tab.ShowPolygonEditor = false;
            Refresh();

            return;
        }

        ShowConfirm(
            "Unsaved Changes",
            "Apply changes to the polygon before closing?",
            [
                new ConfirmAction(
                    "Apply",
                    () =>
                    {
                        ApplyPolygonEditor();
                        if (_phase.ActiveTab is { PolygonEditorDirty: false })
                            _phase.ActiveTab.ShowPolygonEditor = false;
                        Refresh();
                    }
                ),
                new ConfirmAction(
                    "Discard",
                    () =>
                    {
                        tab.ShowPolygonEditor = false;
                        tab.PolygonEditorDirty = false;
                        Refresh();
                    }
                ),
                new ConfirmAction("Cancel", () => { })
            ]
        );
    }

    private Node ConfirmDialog() => Modal(
        () => _confirm.Value is not null,
        () => DialogPanel(() => [
            Sx.Text(
                style: () => Sx.TextStyles(
                    fontSize: 18,
                    fontFamily: FontFamily.Adventure,
                    fontStyle: FontStyle.Bold,
                    foregroundColor: Blue
                ),
                text: () => _confirm.Value?.Title ?? ""
            ),
            Sx.Text(
                style: () => Sx.TextStyles(
                    fontSize: 13,
                    foregroundColor: TextBlue,
                    breakType: BreakType.Word,
                    overflowBehavior: OverflowBehavior.ContinueVertically
                ),
                layout: () => Sx.Styles(width: "100%"),
                text: () => _confirm.Value?.Message ?? ""
            ),
            Sx.View(
                style: () => Sx.Styles(
                    flexDirection: FlexDirection.Row,
                    justifyContent: Justify.FlexEnd,
                    gapColumn: 10,
                    gapRow: 10
                ),
                children: Sx.For(
                    each: () => _confirm.Value?.Actions ?? (IReadOnlyList<ConfirmAction>)[],
                    row: (action, index) => Button.Create(
                        () => action.Label,
                        () => { _confirm.Value = null; action.Run(); },
                        index == 0 ? ButtonVariant.Primary : ButtonVariant.Default
                    )
                )
            )
        ]
        ),
        () => _confirm.Value = null,
        style: () => Sx.Styles(backgroundColor: new Color(3, 8, 20, 190), zIndex: 40)
    );

    private Node ErrorDialog() => Modal(
        () => _error.Value is not null,
        () => DialogPanel(
            () => [
                Sx.Text(
                    style: () => Sx.TextStyles(
                        fontSize: 18,
                        fontFamily: FontFamily.Adventure,
                        fontStyle: FontStyle.Bold,
                        foregroundColor: new Color(255, 140, 140)
                    ),
                    text: () => _error.Value?.Title ?? ""
                ),
                Sx.Text(
                    style: () => Sx.TextStyles(
                        fontSize: 13,
                        foregroundColor: TextBlue,
                        breakType: BreakType.Word,
                        overflowBehavior: OverflowBehavior.ContinueVertically
                    ),
                    layout: () => Sx.Styles(width: "100%"),
                    text: () => _error.Value?.Message ?? ""
                ),
                Sx.View(
                    style: () => Sx.Styles(
                        flexDirection: FlexDirection.Row,
                        justifyContent: Justify.FlexEnd,
                        gapColumn: 10
                    ),
                    children:
                    [
                        Sx.Show(
                            () => _error.Value?.Line is not null,
                            () => Button.Create(
                                () => $"GO TO LINE {_error.Value?.Line}",
                                GoToErrorLine,
                                name: () => "Model editor go to error line"
                            )
                        ),
                        Button.Create(
                            () => "OK",
                            () => _error.Value = null,
                            ButtonVariant.Primary,
                            style: () => Sx.Styles(minWidth: 100)
                        )
                    ]
                )
            ],
            style: () => Sx.Styles(width: 500, borderColor: new Color(255, 120, 120, 160))
        ),
        () => _error.Value = null,
        style: () => Sx.Styles(backgroundColor: new Color(3, 8, 20, 190), zIndex: 50)
    );

    private void ShowConfirm(string title, string message, IReadOnlyList<ConfirmAction> actions)
        => _confirm.Value = new ConfirmRequest(title, message, actions);

    /// <summary>
    /// Opens the publication dialog for the editor's live text, not the file on disk, so unsaved
    /// edits are included. The document, its dirty flag and its history are not touched.
    /// </summary>
    private void PublishActiveModel()
    {
        if (_phase.ActiveTab is not { } tab)
        {
            ShowError("Publish", "There is no model open.");

            return;
        }

        if (_statsApplyPending && ReferenceEquals(tab, _statsApplyTab))
        {
            _statsApplyPending = false;
            ApplyStats(reportErrors: false, coalesce: true);
        }

        if (_rimApplyPending && ReferenceEquals(tab, _rimApplyTab))
        {
            _rimApplyPending = false;
            ApplyRims(live: true);
        }

        Rad3d parsed;

        try
        {
            parsed = ModelEditorPhase.ParseEditedModel(tab.TextContent, tab.ModelType, tab.ModelPath ?? "editing");
        }
        catch (Exception ex)
        {
            ShowError("Publish", $"The model could not be read: {ex.Message}", (ex as RadParseException)?.LineNumber);

            return;
        }

        var kind = tab.ModelType switch
        {
            ModelEditorTab.ModelTypeEnum.Car => AssetKind.Car,
            ModelEditorTab.ModelTypeEnum.Wheel => AssetKind.Wheel,
            ModelEditorTab.ModelTypeEnum.Skin => AssetKind.Skin,
            _ => AssetKind.StagePiece
        };

        if (kind == AssetKind.Wheel
            && parsed.Polys.Length == 0
            && !parsed.Wheels.Any(wheel => wheel.Polys is { Length: > 0 }))
        {
            ShowError("Publish", "This wheel has no polygons.");

            return;
        }

        if (kind == AssetKind.Skin && SkinModelValidator.Validate(parsed) is { } invalid)
        {
            ShowError("Publish", $"This skin cannot be published: {invalid}");

            return;
        }

        var statsName = parsed.Stats.Name?.Trim();
        var name = kind == AssetKind.Car && statsName is { Length: > 0 } && statsName != RadParser.DefaultName
            ? statsName
            : Path.GetFileNameWithoutExtension(tab.ModelPath) ?? tab.GetDisplayName();
        OpenPublishDialog(parsed, kind, name);
    }

    private void OpenPublishDialog(Rad3d model, AssetKind kind, string name)
        => _publish.Open(
            kind,
            name,
            publication => ArchivePublisher.PublishModelAsync(model, kind, publication),
            exportName => ArchivePublisher.ExportLocalModel(model, kind, exportName)
        );

    internal void ShowError(string title, string message, int? line = null)
        => _error.Value = new ErrorRequest(title, message, line);

    private void ShowSaveError(ModelEditorTab tab, string error)
        => ShowError("Save Failed", error, ReferenceEquals(tab, _phase.ActiveTab) ? tab.ParseErrorLine : null);

    private void GoToErrorLine()
    {
        if (_error.Value is not { Line: { } line, Message: var message })
            return;

        _error.Value = null;

        if (_phase.ActiveTab is not { } tab)
            return;

        // A closed panel leaves its old editor behind; the selection must wait for the new one.
        if (LiveCodeEditor() is null)
            _codeEditor = null;
        tab.ShowPolygonEditor = false;
        tab.TextEditorExpanded = true;
        _pendingErrorLine = (line, message);
        Refresh();
    }

    private void SelectPendingErrorLine()
    {
        if (_pendingErrorLine is not { } pending
            || _phase.ActiveTab is not { } tab
            || LiveCodeEditor() is not { } editor
            || editor.Value != tab.TextContent)
            return;

        _pendingErrorLine = null;
        var rope = editor.Model.Rope;
        var row = Math.Clamp(pending.Line - 1, 0, rope.LineCount - 1);
        var range = (Start: new TextPosition(row, 0), End: new TextPosition(row, rope.LineLength(row)));
        editor.SetSelections([new Selection(range.Start, range.End)]);
        editor.SetMarkers(
            "load",
            [
                new Marker
                {
                    Severity = MarkerSeverity.Error,
                    Message = pending.Message,
                    Range = new TextRange(range.Start, range.End)
                }
            ]
        );
    }

    private void ExportObj()
    {
        if (OperatingSystem.IsBrowser() || _phase.ActiveTab is not { Object: { } model } tab)
            return;

        var polys = model.Mesh.Polys;

        try
        {
            SdlFileDialog.SaveFile(
                GameSparker.Game.Window.Handle,
                [("Wavefront OBJ", "obj")],
                (Path.GetFileNameWithoutExtension(tab.ModelPath) ?? "model") + ".obj",
                path =>
                {
                    if (path is not null)
                        WriteObj(path, polys);
                }
            );
        }
        catch (InvalidOperationException ex)
        {
            ShowError("Export OBJ", ex.Message);
        }
    }

    private void WriteObj(string path, Rad3dPoly[] polys)
    {
        if (!path.EndsWith(".obj", StringComparison.OrdinalIgnoreCase))
            path += ".obj";

        try
        {
            var materialPath = Path.ChangeExtension(path, ".mtl");
            var (obj, mtl) = WavefrontObj.Export(polys, Path.GetFileName(materialPath));
            File.WriteAllText(path, obj);
            File.WriteAllText(materialPath, mtl);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ShowError("Export OBJ", ex.Message);
        }
    }
}
