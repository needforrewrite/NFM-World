using System.Collections.ObjectModel;
using Maxine.Extensions;
using Maxine.Extensions.Collections;
using NFMWorld.Discord;
using NFMWorld.Gameplay;
using NFMWorldLibrary;
using NFMWorldLibrary.Backend;
using NFMWorldLibrary.Content;
using NFMWorldLibrary.FixedMath;
using NFMWorldLibrary.Rad;
using SignalsDotnet;

namespace NFMWorld.UI;

// Custom Stage class for the editor that doesn't require loading from file
public class EditorStage : BackendStage
{
    public EditorStage()
    {
        // Initialize with default settings for an empty stage
        World.ResetValues();
    }
}

// Class to represent a stage piece instance in the scene
public class StagePieceInstance
{
    public PiecePlacement PiecePlacement
    {
        get;
        set
        {
            field = value;
            Obj.OriginalPlacement = value;
            Obj.Position = value.Position;
            Obj.Rotation = value.Rotation;
            Obj.IsSpecial = value.Type == PiecePlacementType.FixHoop && value.IsSpecial;
            Obj.Kind = value.Type switch
            {
                PiecePlacementType.CheckPoint => AiNodeKind.CheckPoint,
                PiecePlacementType.FixHoop => AiNodeKind.FixHoop,
                _ => value.NodeKind ?? AiNodeKind.Auto
            };
        }
    }

    public string Name => PiecePlacement.Object.FileName;
    public StageObject Obj { get; private set; }

    public Rad3d Rad => PiecePlacement.Object;

    /// <summary>Swaps the rendered stage object, e.g. after a part replacement.</summary>
    public void ReplaceObject(StageObject obj)
    {
        Obj = obj;
        var source = PiecePlacement.TextSource;
        if (source is { } original && !ReferenceEquals(Rad.PaintSource ?? Rad, obj.Rad.PaintSource ?? obj.Rad))
            source = original with { NumericId = null };
        PiecePlacement = PiecePlacement with { Object = obj.Rad, TextSource = source };
    }

    public f64Vector3 Position
    {
        get => PiecePlacement.Position;
        set
        {
            PiecePlacement = PiecePlacement with { Position = value };
            Obj.Position = PiecePlacement.Position;
        }
    }

    public f64Euler Rotation
    {
        get => PiecePlacement.Rotation;
        set
        {
            PiecePlacement = PiecePlacement with { Rotation = value };
            Obj.Rotation = PiecePlacement.Rotation;
        }
    }

    public int Id { get; set; }

    public StagePieceInstance(StageObject obj, int id)
    {
        Obj = obj;
        PiecePlacement = obj.OriginalPlacement;
        Id = id;
    }
}

// Class to represent stage wall borders
public class EditorStageWall(WallDirection direction, int count, int position, int offset, int id)
{
    private StageWall wallDef = new(direction, count, position, offset);

    public WallDirection Direction
    {
        get => wallDef.Direction;
        set => wallDef = wallDef with { Direction = value };
    }

    public int Count
    {
        get => wallDef.Count;
        set => wallDef = wallDef with { Count = value };
    }

    public int Position
    {
        get => wallDef.Position;
        set => wallDef = wallDef with { Position = value };
    }

    public int Offset
    {
        get => wallDef.Offset;
        set => wallDef = wallDef with { Offset = value };
    }

    public int Id { get; set; } = id;

    public string GetDisplayName()
    {
        return Direction switch
        {
            WallDirection.Right => "Border Right",
            WallDirection.Left => "Border Left",
            WallDirection.Top => "Border Top",
            WallDirection.Bottom => "Border Bottom",
            _ => "Border"
        };
    }
}

// Editor-only group for organizing pieces in the hierarchy — no gameplay effect
public class HierarchyGroup
{
    public int Id { get; set; }
    public string Name { get; set; } = "Group";
    public List<int> PieceIds { get; set; } = new(); // editor-assigned piece IDs
    public bool IsExpanded { get; set; } = true;
}

// Main viewport tab for the stage editor
public class StageEditorTab
{
    public string TabName { get; set; } = "Stage";
    internal Dictionary<string, (string Model, string Paint)> Prefabs { get; } = new(StringComparer.OrdinalIgnoreCase);
    internal Rad3d? PendingPart { get; set; }

    public KeyedCollection<int, StagePieceInstance> ScenePieces { get; set; } =
        KeyedCollection.From<int, StagePieceInstance>(p => p.Id);

    public KeyedCollection<int, EditorStageWall> StageWalls { get; set; } = KeyedCollection.From<int, EditorStageWall>(p => p.Id);
    public List<MeshedGameObject> WallMeshes { get; set; } = []; // Visual representation of walls

    public List<string> UnknownParameters { get; set; } = []; // Unknown/unhandled stage parameters to preserve

    // Known directives the editor does not currently expose; keep raw lines for round-trip safety.
    public List<string> PreservedDirectives { get; set; } = [];

    // Editor-only groups for hierarchy organisation (saved as metadata comments in stage file)
    public KeyedCollection<int, HierarchyGroup> HierarchyGroups { get; set; } =
        KeyedCollection.From<int, HierarchyGroup>(g => g.Id);

    private int _nextGroupId = 0;

    public int GetNextGroupId() => _nextGroupId++;

    // Where the "Ungrouped" section appears relative to the group list (-1 = after all groups)
    public int UngroupedOrderIndex { get; set; } = -1;

    // Camera/view controls
    public Vector3 CameraPosition { get; set; } = new Vector3(0, -300, -1500);
    public float CameraYaw { get; set; } = 0f;
    public float CameraPitch { get; set; } = -10f;
    public float CameraDistance { get; set; } = 1000f;
    public float TopDownHeight { get; set; } = 2000f;
    public Vector3 TopDownPanPosition { get; set; } = Vector3.Zero;
    public bool TopDownOrtho { get; set; } = false;

    // Mouse drag state for camera control
    public bool IsDragging { get; set; } = false;
    public int DragStartX { get; set; } = 0;
    public int DragStartY { get; set; } = 0;
    public float DragStartCameraYaw { get; set; } = 0f;
    public float DragStartCameraPitch { get; set; } = 0f;

    // Selection state
    public int ActivePieceId { get; set; } = -1;
    public int SelectedWallId { get; set; } = -1;
    public HashSet<int> SelectedPieceIds { get; set; } = new(); // multi-selection set

    // View mode
    public enum ViewModeEnum
    {
        Scene,
        TopDown
    }

    public ViewModeEnum ViewMode { get; set; } = ViewModeEnum.Scene;

    // Associated stage and scene
    public BackendStage? Stage { get; set; }
    public ClientStageRenderer? StageRenderer { get; set; }
    internal (int X, int Width, int Z, int Depth, int BeachExtension)? PolyBounds;
    internal StageTerrain? PackedTerrainSource;
    internal int PackedTerrainRevision = -1;
    internal int[]? PackedTerrainData;
    internal StageTerrain? PackedSandSource;
    internal int PackedSandRevision = -1;
    internal int[]? PackedSandData;
    public Scene? Scene { get; set; }
    public string? StageFileName { get; set; }
    public bool HasUnsavedChanges { get; set; } = false;
    internal string? SourceText { get; set; }
    internal string? SourceBaseline { get; set; }
    internal string? CodeDraft { get; set; }
    internal string? CodeDraftBaseline { get; set; }
    internal bool IsDirty => HasUnsavedChanges || CodeDraft is not null;

    // Placement mirror, for this session only. The origin is a world X and Z.
    internal bool MirrorX { get; set; }
    internal bool MirrorZ { get; set; }
    internal Vector2 MirrorOrigin { get; set; }

    // Stage properties (stored per tab)
    public Color3 SkyColor { get; set; } = new(135, 206, 235);
    public Color3 FogColor { get; set; } = new(135, 206, 235);
    public Color3 GroundColor { get; set; } = new(100, 200, 100);
    public Color3 PolysColor { get; set; } = new(215, 210, 210);
    public bool PolysEnabled { get; set; } = false;
    internal int EditingIsland { get; set; }
    public bool CloudsEnabled { get; set; } = false;
    public Color3 CloudsColor { get; set; } = new(210, 210, 210);
    public int CloudsParam4 { get; set; } = 1;
    public int CloudsHeight { get; set; } = -1000;
    public float CloudCoverage { get; set; } = 1.0f;
    public bool MountainsEnabled { get; set; } = false;
    public int MountainsSeed { get; set; } = 0;
    public int SnapA { get; set; } = 0;
    public int SnapB { get; set; } = 0;
    public int SnapC { get; set; } = 0;
    public int FadeFrom { get; set; } = 10000;

    // The rest of the stage format. These mirror the loader fields one-for-one so a save
    // round-trips everything the runtime understands.
    public bool Aerial { get; set; }
    public string MusicPath { get; set; } = "";
    public string RemasteredMusicPath { get; set; } = "";
    public double MusicFreqMul { get; set; } = 1.0d;
    public double MusicTempoMul { get; set; } = 1.0d;
    public double MusicLoopStart { get; set; }
    public double MusicLoopEnd { get; set; }
    public MusicLoop? MusicLoop => NFMWorldLibrary.MusicLoop.Create(MusicLoopStart, MusicLoopEnd);

    /// <summary>Argument of <c>density()</c>; null when the stage has no fog directive.</summary>
    public int? FogDensity { get; set; }

    public bool LightsOn { get; set; }
    public bool SpeedColors { get; set; }
    public bool StarsEnabled { get; set; }
    public bool RainEnabled { get; set; }
    public Color3 RainColor { get; set; } = StageLoader.DefaultRainColor;
    public bool SnowEnabled { get; set; }
    public Color3 SnowColor { get; set; } = StageLoader.DefaultSnowColor;
    public Vector3 LightDirection { get; set; } = new(0, 1, 0);
    public float? MountainCoverage { get; set; }

    /// <summary>Arguments of <c>texture(a,b,c,d)</c>; null when the stage has no texture directive.</summary>
    public int[]? Texture { get; set; }

    public StagePhysics Physics { get; set; } = new();

    /// <summary>Stage <c>deathzone</c> hazards, in file order.</summary>
    public List<EditorDeathZone> DeathZones { get; set; } = [];

    /// <summary>Selected death zone in the inspector, or -1. Any change also deselects the camp spot.</summary>
    public int ActiveDeathZoneId
    {
        get;
        set
        {
            field = value;
            ActiveCampSpot = null;
        }
    } = -1;

    /// <summary>AI <c>campspot</c>s, in file order.</summary>
    public List<EditorCampSpot> CampSpots { get; set; } = [];

    public EditorCampSpot? ActiveCampSpot { get; private set; }

    /// <summary>The gizmo moves the selected spot's trigger area instead of the spot itself.</summary>
    public bool CampAreaSelected { get; private set; }

    public void SelectCampSpot(EditorCampSpot spot, bool area = false)
    {
        ActiveDeathZoneId = -1;
        ActivePieceId = -1;
        SelectedWallId = -1;
        SelectedPieceIds.Clear();
        ActiveCampSpot = spot;
        CampAreaSelected = area;
    }

    private int _nextDeathZoneId;

    public int GetNextDeathZoneId() => _nextDeathZoneId++;

    /// <summary>Spawn overrides, in file order (later lines win, as phy applies them).</summary>
    public List<StageStart> Starts { get; set; } = [];
    internal readonly Signal<int> StartingGridSize = new(0);
    internal readonly Signal<int> StartingGridRevision = new(0);
    internal readonly Signal<int> SelectedStartSlot = new(-1);
    internal bool MoveWholeStartingGrid;

    /// <summary>The <c>pulsegrnd</c> directive, or null when the ground is static.</summary>
    public GroundPulse? Pulse { get; set; }

    /// <summary>The <c>flameColor1/2/3</c> palette, or null for the stock fire.</summary>
    public FlamePalette? FlameColors { get; set; }

    /// <summary>The <c>desc()</c> briefing lines, in order; empty when the stage has none.</summary>
    public List<string> DescriptionLines { get; set; } = [];

    public int GetNextPieceId()
    {
        int maxId = -1;

        foreach (var piece in ScenePieces)
        {
            if (piece.Id > maxId)
                maxId = piece.Id;
        }

        foreach (var wall in StageWalls)
        {
            if (wall.Id > maxId)
                maxId = wall.Id;
        }

        return maxId + 1;
    }
}

/// <summary>One death-zone row in the editor. Kept as a class so <c>Sx.For</c> can key its row by identity.</summary>
public sealed class EditorDeathZone
{
    public int Id { get; set; }
    public int X { get; set; }
    public int Y { get; set; } = World.Ground;
    public int Z { get; set; }
    public int Radius { get; set; } = 600;
    public int Height { get; set; } = 600;
    public int Damage { get; set; } = 25;
    public int IntervalTicks { get; set; } = 30;
    public bool Fire { get; set; } = true;
    public int FireParticles { get; set; } = DeathZone.DefaultFireParticles;
    public Color3? FireColor { get; set; }

    public EditorDeathZone()
    {
    }

    public EditorDeathZone(DeathZone zone)
    {
        X = zone.X;
        Y = zone.Y;
        Z = zone.Z;
        Radius = zone.Radius;
        Height = zone.Height;
        Damage = zone.Damage;
        IntervalTicks = zone.IntervalTicks;
        Fire = zone.Fire;
        FireParticles = zone.FireParticles;
        FireColor = zone.FireColor;
    }

    public DeathZone ToDeathZone()
        => new(X, Y, Z, Radius, Height, Damage, IntervalTicks, Fire, FireParticles, FireColor);
}

/// <summary>One <c>campspot</c>, edited in place.</summary>
public sealed class EditorCampSpot(CampSpot spot)
{
    public CampSpot Spot { get; set; } = spot;
}

public partial class StageEditorPhase : BasePhase
{
    private bool _editorDisposed;
    private readonly CancellationTokenSource _editorLoading = new();
    private readonly NFMWorld.Graphics.IGraphicsDevice _graphicsDevice;
    private bool _isOpen = false;

    /// <summary>Set while a garage or race runs above the editor (test drive), so Exit keeps the tabs.</summary>
    private bool _preserveTabsOnExit;

    // Tab management
    private List<StageEditorTab> _tabs = new();
    private int _activeTabIndex = -1;

    // Available stage parts
    private KeyedCollection<string, Rad3d> _availableParts = KeyedCollection.From<string, Rad3d>(p => p.FileName);

    // Active tab property
    private StageEditorTab? ActiveTab => _activeTabIndex >= 0 && _activeTabIndex < _tabs.Count ? _tabs[_activeTabIndex] : null;
    private bool HasActiveStage => ActiveTab?.Stage is not null;

    public override DiscordPresence? Presence
    {
        get
        {
            var path = ActiveTab?.StageFileName;
            var name = ActiveTab?.Stage?.Name;

            if (string.IsNullOrWhiteSpace(name))
                name = string.IsNullOrWhiteSpace(path) ? "New stage" : DiscordPresenceBuilder.DisplayName(path);

            return DiscordPresenceBuilder.Stage(
                "stage-editor:" + (path ?? ""),
                "Stage Editor",
                name,
                path,
                name
            );
        }
    }

    // Viewport bounds for scissor testing
    private Vector2 _viewportMin;
    private Vector2 _viewportMax;

    // Mouse state
    private int _mouseX;
    private int _mouseY;
    private bool _isLeftButtonDown = false;
    private bool _isRightButtonDown = false;
    private bool _isShiftPressed = false;
    private bool _isRightDragging = false;
    private int _rightDragStartX = 0;
    private int _rightDragStartY = 0;
    private float _rightDragStartYaw = 0f;
    private float _rightDragStartPitch = 0f;

    // Camera movement state
    private bool _moveForward = false;
    private bool _moveBackward = false;
    private bool _moveLeft = false;
    private bool _moveRight = false;
    private bool _moveUp = false;
    private bool _moveDown = false;
    private const float CAMERA_MOVE_SPEED = 50f;

    // 3D Camera
    public static OrthoCamera orthoCamera = new();
    public static PerspectiveCamera perspectiveCamera = new();
    public static Camera activeCamera = perspectiveCamera;

    // Placement mode: user selects a part from the library then clicks in the viewport to place it
    private Rad3d? PendingPart
    {
        get => ActiveTab?.PendingPart;
        set
        {
            if (ActiveTab is { } tab)
                tab.PendingPart = value;
        }
    }

    private SpecialPlacementKind _pendingSpecialPlacement;
    private Rad3d? _pendingSpecialPreview;
    private const int DefaultPileSeed = 1;
    private bool _randomizePileSeed = true;
    private int _pendingPileSeed = DefaultPileSeed;

    private enum SpecialPlacementKind
    {
        None,
        DeathZone,
        CampSpot,
        CampArea,
        Pile
    }

    private f64Vector3 _pendingPlacementPos = f64Vector3.Zero;
    private bool _hasValidPlacementPos = false;
    private float _pendingPlacementYaw = 0f; // degrees, modified by Q/E while in placement mode
    private int _pendingPlacementYOff = 0;

    // Auto-update stage walls when pieces are placed/moved
    private bool _autoUpdateWalls = false;

    // Snapping
    private bool _snapEnabled = false;

    // Grid Snapping
    private bool _gridSnapEnabled = false;

    private float _gridSnapSize = 100f; // world units; standard road spacing is 5600

    // Preset snap sizes (shown as labels in the UI)
    private static readonly float[] SnapPresets = [50f, 100f, 200f, 400f, 560f, 1000f, 2800f, 5600f];
    private int _snapPresetIndex = 0;

    // New stage dialog state
    private bool _showNewStageDialog = false;
    private string _newStageName = "";
    private int _newStageStartPartIndex = 0; // index into _newStageStartPartOptions

    private static readonly string[] _newStageStartPartOptions =
    {
        "(none)",
        "nfmm/road",
        "nfmm/offroad",
    };

    // Unsaved changes warning dialogs
    private bool _showExitWarningDialog = false;
    private bool _showCloseTabWarningDialog = false;
    private int _tabToClose = -1;

    // Export top-down image
    private bool _showExportDialog = false;

    // Stage publication; the snapshot is serialized from the live document, never reread

    // Export asked for from the export dialog, performed at the top of the next Render(cb, ...)
    // - binding a render target needs the frame's command buffer.
    private bool _exportRequested;

    private int _exportWidth = 1024;
    private int _exportHeight = 1024;
    private int _exportPadding = 500;
    private string _exportResultMessage = "";

    // Hierarchy panel search
    private string _hierarchySearch = "";

    // Parts library state
    private const int OnlinePartsCategory = 4;
    private const int ModifiedPartsCategory = 5;
    private const int PrefabsCategory = 6;
    private const int FavoritePartsCategory = 7;
    private string _partsSearch = "";
    private int _partsCategory = 0; // 0=All, 1=nfmm, 2=vendor, 3=user, then the constants above
    private readonly StageEditorPreferences _preferences = StageEditorPreferences.Load();

    // Online parts: archive search results, the parts they downloaded into, and their names.
    private List<RemoteAsset> _onlinePartResults = [];
    private readonly Dictionary<string, string> _onlinePartNames = new(StringComparer.Ordinal);
    private readonly HashSet<string> _onlinePartDownloads = new(StringComparer.Ordinal);
    private readonly HashSet<string> _onlinePartPlacementRequests = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _onlinePartSlowDownloads = new(StringComparer.Ordinal);
    private string _onlinePartStatus = "";
    private int _onlinePartSearchGeneration;
    private CancellationTokenSource? _onlinePartSearch;
    private string? _onlinePartAccountToken;

    // Swap piece mode
    private bool _isSwapMode = false;

    // Part preview thumbnails: FileName -> (RenderTarget, wrapped UI image)
    private readonly Dictionary<string, (NFMWorld.Graphics.IRenderTarget RT, NFMWorld.DriverInterface.DriverInterface
        .IImage Image)> _partPreviews = new();

    private readonly Dictionary<string, Signal<bool>> _partPreviewSignals = new();

    private readonly Queue<(string Name, Rad3d Rad)> _previewQueue = new();
    private readonly HashSet<string> _previewQueued = new();

    // Gizmo state
    private GizmoAxis _gizmoHovered = GizmoAxis.None;
    private GizmoAxis _gizmoDragging = GizmoAxis.None;
    private int _gizmoDragStartX;
    private int _gizmoDragStartY;
    private f64Vector3 _gizmoPivot;
    private (int X, int Y, int Z)? _gizmoTriggerStart;
    private readonly Dictionary<int, PiecePlacement> _gizmoDragStarts = new();
    private const float WALL_SEGMENT_SPACING = 4800f;
    private const float WALL_SEGMENT_HALF_LENGTH = WALL_SEGMENT_SPACING * 0.5f;
    private const float WALL_SEGMENT_HALF_WIDTH = 450f;
    private const float WALL_SEGMENT_HALF_HEIGHT = 700f;

    // Undo / Redo
    private readonly record struct PieceSnapshot(PiecePlacement Piece, StageObject Obj, int Id);

    private readonly record struct GroupSnapshot(int Id, string Name, int[] PieceIds, bool IsExpanded)
    {
        public GroupSnapshot(HierarchyGroup group)
            : this(group.Id, group.Name, group.PieceIds.ToArray(), group.IsExpanded)
        {
        }
    }


    private readonly record struct WallSnapshot(int Id, WallDirection Direction, int Count, int Position, int Offset);

    private readonly record struct DeathZoneSnapshot(int Id, DeathZone Zone);

    private abstract record EditorSnapshot;

    private sealed record GeometrySnapshot(
        List<PieceSnapshot> Pieces,
        List<WallSnapshot> Walls,
        List<DeathZoneSnapshot> DeathZones,
        CampSpot[] CampSpots,
        GroupSnapshot[] Groups,
        int UngroupedOrderIndex
    ) : EditorSnapshot;

    private sealed record StartingGridSnapshot(StageStart[] Starts) : EditorSnapshot;

    private bool _isCtrlPressed = false;

    // Inspector drag state tracking for undo/redo
    private bool _inspectorPosDragging = false;
    private bool _inspectorRotDragging = false;
    private bool _inspectorWallDragging = false;

    // Rectangle selection state (viewport LMB drag)
    private bool _isRectSelecting = false;
    private int _rectSelectStartX, _rectSelectStartY;
    private int _rectSelectEndX, _rectSelectEndY;

    // Hierarchy group context menu state
    private int _groupContextMenuGroupId = -1;
    private string _renameGroupBuffer = "";
    private bool _showRenameGroupDialog = false;

    // Directives the editor does not expose but must not drop on save. Everything the
    // properties tabs write is deliberately absent from this list.
    private static readonly string[] _preservedDirectivePrefixes =
    [
        "stagemaker(",
        "publish(",
        "amodel("
    ];

    private (int Id, PiecePlacement Placement, WeakReference<StagePieceInstance>? Source)[] _clipboardPieces = [];
    private GroupSnapshot[] _clipboardGroups = [];

    public StageEditorPhase(NFMWorld.Graphics.IGraphicsDevice graphicsDevice)
    {
        _graphicsDevice = graphicsDevice;
        RefreshAvailableParts();
    }

    private void RefreshAvailableParts()
    {
        _availableParts.Clear();

        // Add all stage parts from the loaded collections

        foreach (var part in BackendGameSparker.stage_parts)
        {
            _availableParts.TryAdd(part);
        }

        foreach (var part in BackendGameSparker.vendor_stage_parts)
        {
            _availableParts.TryAdd(part);
        }

        foreach (var part in BackendGameSparker.user_stage_parts)
        {
            _availableParts.TryAdd(part);
        }
    }

    public bool IsOpen => _isOpen;

    private void CloseTab(int index)
    {
        if (index < 0 || index >= _tabs.Count)
            return;

        var tab = _tabs[index];

        if (tab.IsDirty)
        {
            _tabToClose = index;
            _showCloseTabWarningDialog = true;
        }
        else
        {
            PerformCloseTab(index);
        }
    }

    private void PerformCloseTab(int index)
    {
        if (index < 0 || index >= _tabs.Count)
            return;

        var tab = _tabs[index];
        var wasActive = index == _activeTabIndex;
        if (wasActive)
            StopMusicPreview(notify: false);
        if (_rendererRequests.Remove(tab, out var request))
            request.Cancel();
        _tabs.RemoveAt(index);
        DisposeStageTab(tab);

        if (wasActive)
        {
            _activeTabIndex = -1;

            if (_tabs.Count > 0)
            {
                SelectTab(Math.Min(index, _tabs.Count - 1));
            }
            else
            {
                CancelPlacement();
                _isSwapMode = false;
                _isRectSelecting = false;
                _onlinePartPlacementRequests.Clear();
                CloseHierarchyContextMenu();
            }
        }
        else if (index < _activeTabIndex)
        {
            _activeTabIndex--;
        }
    }

    private void DisposeStageTab(StageEditorTab tab)
    {
        foreach (var part in Enum.GetValues<EnvironmentPart>())
        {
            if (_environmentRequests.Remove((tab, part), out var request))
                request.Cancel();
        }

        foreach (var wall in tab.WallMeshes)
            wall.Mesh.Dispose();

        tab.WallMeshes.Clear();
        tab.StageRenderer?.Dispose();
        tab.StageRenderer = null;
        tab.Scene?.Dispose();
        tab.Scene = null;
        _editorHistories.Remove(tab);
    }

    public override void Enter()
    {
        base.Enter();

        _isOpen = true;

        var returningFromTestDrive = _preserveTabsOnExit;
        _preserveTabsOnExit = false;
        _testDriveLaunched = false;

        // The garage and race reset World for their own copy of the stage; put this document back.
        // The preserved renderer still holds this document's baked meshes, so only the world values
        // (and any terrain refresh deferred while buried) need restoring.
        if (returningFromTestDrive && ActiveTab is not null)
        {
            ApplyTabWorldValuesToWorld();
            if (_needsDrape || _groundRefreshPending is not null)
                QueueGroundRefresh();
        }

        // Wipe the shadow cascades, as the pre-migration editor did on entry: the editor's own Scene
        // renders with useShadowMapping: false (and no light cameras), so it never re-renders or
        // clears them - without this the last gameplay frame's cascades linger for the shadow-map
        // debug overlay and anything else that samples them.
        var cascadeCb = _graphicsDevice.AcquireCommandBuffer();

        foreach (var shadowTarget in GameSparker.ShadowRenderTargets)
        {
            if (shadowTarget is null)
                continue;
            cascadeCb.SetRenderTarget(shadowTarget);
            cascadeCb.SetViewport(
                new NFMWorld.Graphics.Viewport(0, 0, GameSparker.ShadowResolution, GameSparker.ShadowResolution)
            );
            cascadeCb.Clear(
                NFMWorld.Graphics.ClearOptions.Color | NFMWorld.Graphics.ClearOptions.Depth,
                new NFMWorld.Graphics.ColorRgba(1f, 1f, 1f, 1f)
            );
        }

        cascadeCb.SetRenderTarget(null);
        _graphicsDevice.Submit(cascadeCb);

        // Initialize camera
        perspectiveCamera.Fov = 60f;
        perspectiveCamera.Width = GameSparker.Game.Window.Width;
        perspectiveCamera.Height = GameSparker.Game.Window.Height;

        orthoCamera.Width = GameSparker.Game.Window.Width;
        orthoCamera.Height = GameSparker.Game.Window.Height;

        UpdateCameraPosition();

        Logging.Debug("Stage Editor opened");
    }

    public override void WindowSizeChanged(int width, int height)
    {
        base.WindowSizeChanged(width, height);

        perspectiveCamera.Width = width;
        perspectiveCamera.Height = height;

        orthoCamera.Width = width;
        orthoCamera.Height = height;

        UpdateCameraPosition();
    }

    public override void Exit()
    {
        _publish.CancelSignIn();
        base.Exit();
        _isOpen = false;
        CancelStartingGridDrag();
        _middlePan = null;
        StopMusicPreview(notify: false);

        // A test drive pushed the garage/race above us; the documents have to survive that.

        if (_preserveTabsOnExit)
            return;

        // Restore walls to all stages before exiting so they appear in gameplay

        foreach (var tab in _tabs)
        {
            if (tab.Stage != null && tab.StageWalls.Count > 0)
            {
                var wallPart = BackendGameSparker.GetStagePart("nfmm/thewall");

                if (wallPart.Rad != null)
                {
                    foreach (var wall in tab.StageWalls)
                    {
                        var n = wall.Count;
                        var o = wall.Position;
                        var p = wall.Offset;

                        for (int q = 0; q < n; q++)
                        {
                            f64Vector3 position;
                            f64Euler rotation;

                            switch (wall.Direction)
                            {
                                case WallDirection.Right:
                                    position = new f64Vector3(o, World.Ground, q * 4800 + p);
                                    rotation = f64Euler.Identity;

                                    break;
                                case WallDirection.Left:
                                    position = new f64Vector3(o, World.Ground, q * 4800 + p);
                                    rotation = new f64Euler(
                                        f64AngleSingle.FromDegrees(180),
                                        f64AngleSingle.ZeroAngle,
                                        f64AngleSingle.ZeroAngle
                                    );

                                    break;
                                case WallDirection.Top:
                                    position = new f64Vector3(q * 4800 + p, World.Ground, o);
                                    rotation = new f64Euler(
                                        f64AngleSingle.FromDegrees(90),
                                        f64AngleSingle.ZeroAngle,
                                        f64AngleSingle.ZeroAngle
                                    );

                                    break;
                                case WallDirection.Bottom:
                                    position = new f64Vector3(q * 4800 + p, World.Ground, o);
                                    rotation = new f64Euler(
                                        f64AngleSingle.FromDegrees(-90),
                                        f64AngleSingle.ZeroAngle,
                                        f64AngleSingle.ZeroAngle
                                    );

                                    break;
                                default:
                                    position = f64Vector3.Zero;
                                    rotation = f64Euler.Identity;

                                    break;
                            }

                            tab.Stage.Pieces.Add(StageObject.CreateDefaultObject(wallPart.Rad, position, rotation, isWall: true));
                        }
                    }
                }
            }

            // Clear wall meshes to prevent them from appearing when re-entering the editor
            tab.WallMeshes.Clear();
        }

        _tabs.Clear();
        _activeTabIndex = -1;
        Logging.Debug("Stage Editor closed");
    }

    /// <summary>
    /// Releases the per-tab GPU resources this editor owns. The pre-migration editor never disposed
    /// any of this (it also never ran); now that it does, leaving it to the GC would both leak the
    /// buffers each Scene's RenderQueue holds and flood the DEBUG log with TrackLeaks warnings,
    /// burying real ones.
    /// </summary>
    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);

        if (!disposing)
            return;

        _editorDisposed = true;
        _editorLoading.Cancel();
        _editorLoading.Dispose();
        StopMusicPreview(notify: false);
        _onlinePartSearch?.Cancel();
        _onlinePartSearch?.Dispose();
        _onlinePartSearch = null;

        foreach (var tab in _tabs)
            DisposeStageTab(tab);

        _tabs.Clear();

        foreach (var (_, preview) in _partPreviews)
            preview.RT.Dispose();

        _partPreviews.Clear();
        _partPreviewSignals.Clear();
        _previewQueue.Clear();
        _previewQueued.Clear();
    }
}
