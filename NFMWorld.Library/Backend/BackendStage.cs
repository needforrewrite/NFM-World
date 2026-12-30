using System.Runtime.InteropServices;
using NFMWorld.PluginSystem;
using NFMWorldLibrary.Collision;
using NFMWorldLibrary.FixedMath;
using NFMWorldLibrary.Rad;
using NFMWorldLibrary.Util;
using NFMWorld.Sentry;
using NFMWorldLibrary.Radpack;
using NFMWorldLibrary.Navigation;

namespace NFMWorldLibrary.Backend;

[PluginVisible]
public partial class BackendStage
{
    [PluginVisible] public UnlimitedArray<BackendGameObject> Pieces { get; } = [];
    [PluginVisible] public UnlimitedArray<StageObject> Nodes { get; } = [];
    [PluginVisible] public UnlimitedArray<StageObject> Checkpoints { get; } = [];
    [PluginVisible] public UnlimitedArray<StageObject> FixHoops { get; } = [];

    [PluginVisible]
    public void SetFixHoopActive(int index, bool active)
    {
        FixHoops[index].IsFixHoopActive = active;
        if (_navigation is not null)
            _navigation.InvalidateAround(FixHoops[index].Position.X, FixHoops[index].Position.Z);
    }

    [PluginVisible] public ushort Nlaps { get; set; }

    [PluginVisible] public StagePhysics Physics { get; private set; }

    private StageNavigation? _navigation;

    public StageNavigation Navigation => _navigation ??= new StageNavigation(this);

    public bool NavigationCreated => _navigation is not null;


    /// <summary>The stage's boundary walls; a converging-wall race drives them from the gamemode.</summary>
    [PluginVisible]
    public ClosingWalls Walls { get; private set; } = new();

    [PluginVisible] public string Name = "hogan rewish";

    [PluginVisible] public readonly string Path;

    // left
    [PluginVisible] public int Sx;

    // top
    [PluginVisible] public int Sz;

    // width
    [PluginVisible] public int Ncx;

    // height
    [PluginVisible] public int Ncz;

    [PluginVisible] public int StagePartCount => Pieces.Count;

    [PluginVisible] public readonly StageLoader StageLoader;

    [PluginVisible]
    protected BackendStage()
    {
        // Creates an empty stage for inheritance
        Path = "~empty~";
        StageLoader = new StageLoader();
        Nlaps = StageLoader.nlaps;
    }

    [PluginVisible]
    public BackendStage(string stageName, StageLoader? stageLoader = null) : this(stageName, stageLoader, false)
    {
    }

    public BackendStage(string stageName, StageLoader? stageLoader, bool throwOnError) : this()
    {
        Path = stageName;

        try
        {
            if (stageLoader == null)
            {
                if (RadpackReader.IsArchiveId(stageName) || VFS.FileExists($"data/stages/{stageName}.radpack"))
                {
                    // The header type is checked, so a car radpack in the stages folder is an
                    // error rather than an empty track.
                    StageLoader = RadpackReader.TryReadTrack(stageName, out var stageError)
                                  ?? throw new InvalidDataException(
                                      stageError ?? $"Stage '{stageName}' is not a readable track."
                                  );
                }
                else
                {
                    StageLoader = new StageLoader(stageName);
                }
            }
            else
            {
                StageLoader = stageLoader;
            }

            LoadStageInternal(StageLoader);
        }
        catch (StageLoadException exception)
        {
            if (throwOnError)
                throw;
            SentrySdk.CaptureException(exception);
            Logging.Error(
                $"Error in stage: {stageName}\nAt line: {exception.Line} (number {exception.LineNumber})\n{exception.ToString()}"
            );
        }
        catch (Exception exception)
        {
            if (throwOnError)
                throw;
            SentrySdk.CaptureException(exception);
            Logging.Error($"Error in stage: {stageName}\n{exception.ToString()}");
        }
    }

    private void LoadStageInternal(StageLoader stageLoader)
    {
        foreach (var piece in stageLoader.pieces)
        {
            switch (piece.Type)
            {
                case PiecePlacementType.CollisionObject:
                case PiecePlacementType.Pile:
                {
                    var obj = new StageObject(
                        piece.Object,
                        piece.Position,
                        piece.Rotation,
                        piece
                    );
                    Pieces[StagePartCount] = obj;

                    if (piece.NodeKind is { } nodeKind)
                    {
                        Nodes[Nodes.Count] = obj;
                        obj.Kind = nodeKind;
                    }

                    break;
                }
                case PiecePlacementType.CheckPoint:
                {
                    var obj = new StageObject(
                        piece.Object,
                        piece.Position,
                        piece.Rotation,
                        piece
                    )
                    {
                        Kind = AiNodeKind.CheckPoint
                    };
                    Pieces[StagePartCount] = obj;
                    Nodes[Nodes.Count] = obj;
                    Checkpoints[Checkpoints.Count] = obj;

                    break;
                }
                case PiecePlacementType.FixHoop:
                {
                    var fix = new StageObject(
                        piece.Object,
                        piece.Position,
                        piece.Rotation,
                        piece
                    )
                    {
                        Kind = AiNodeKind.FixHoop
                    };
                    Pieces[StagePartCount] = fix;

                    FixHoops[FixHoops.Count] = fix;
                    Nodes[Nodes.Count] = fix;

                    if (piece.IsSpecial)
                    {
                        fix.IsSpecial = true;
                    }

                    break;
                }
                default:
                {
                    throw new ArgumentOutOfRangeException(nameof(piece.Type), piece.Type, null);
                }
            }
        }

        Nlaps = stageLoader.nlaps;
        Name = stageLoader.Name;
        Physics = stageLoader.Physics;

        // stage walls

        if (stageLoader.walls.Count > 0)
        {
            Pieces[StagePartCount] = new WallCollision([.. stageLoader.walls]);
        }

        SetBounds(stageLoader.maxl, stageLoader.maxr - stageLoader.maxl, stageLoader.maxb, stageLoader.maxt - stageLoader.maxb);
        Walls = new ClosingWalls(stageLoader, Pieces);
        InitializeDestructibles();
    }

    private void SetBounds(int sx, int ncx, int sz, int ncz)
    {
        Sx = sx;
        Sz = sz;
        Ncx = ncx;

        if (Ncx <= 0)
        {
            Ncx = 1;
        }

        Ncz = ncz;

        if (Ncz <= 0)
        {
            Ncz = 1;
        }

        _collisionQuadTree = new QuadTree<CollisionShapeRef>(sx, sz, ncx, ncz);

        foreach (var piece in Pieces)
        {
            if (piece is ICollidable collidable)
            {
                AddToQuadTree(collidable);
            }
        }

        _collisionQuadTree.TrimExcess();
    }

    [PluginVisible]
    public ITransform CreateObject(string objectName, int x, int y, int z, int r)
    {
        var part = BackendGameSparker.GetStagePart(objectName);

        if (part.Rad == null)
        {
            Logging.Info($"Object '{objectName}' not found.");
            part = (-1, BackendGameSparker.error_mesh);
        }

        var position = new f64Vector3(x, 250 - y, z);
        var rotation = new f64Euler(f64AngleSingle.FromDegrees(r), f64AngleSingle.ZeroAngle, f64AngleSingle.ZeroAngle);
        var mesh = StageObject.CreateDefaultObject(part.Rad, position, rotation);
        Pieces[StagePartCount] = mesh;

        Logging.Info($"Created {objectName} at ({x}, {y}, {z}), rotation: {r}");

        AddToQuadTree(mesh);
        _navigation?.InvalidateAround(x, z);

        return mesh;
    }

    private QuadTree<CollisionShapeRef> _collisionQuadTree = new(0, 0, 0, 0);
    private int _quadTreeInsertionIndex;

    private void AddToQuadTree(ICollidable mesh)
    {
        fix64 x = 0;
        fix64 y = 0;
        fix64 z = 0;
        fix64 xz = 0;

        if (mesh is { } transform)
        {
            x = transform.Position.X;
            y = transform.Position.Y;
            z = transform.Position.Z;
            xz = transform.Rotation.Xz.Degrees;
        }

        var placement = mesh as StageObject;
        var scale = placement?.Scale ?? 1;
        var rotation = placement?.OriginalPlacement is { Type: PiecePlacementType.CollisionObject, LegacyModel: false }
            ? placement.Rotation : f64Euler.Identity;
        bool transformVertices = scale != 1 || rotation.Pitch.Degrees != 0 || rotation.Roll.Degrees != 0;
        f64Vector3 TransformVertex(f64Vector3 vertex) => PlacedSurface.Tilt(vertex * (fix64)scale, rotation);

        foreach (var box in mesh.Boxes)
        {
            _collisionQuadTree.Insert(
                new CollisionShapeRef(
                    gameObjectX: x,
                    gameObjectY: y,
                    gameObjectZ: z,
                    gameObjectRotXz: xz,
                    box: box,
                    radius: 0, // bounds are now computed from world-space box position inside the constructor
                    index: _quadTreeInsertionIndex++,
                    rotation: rotation,
                    scale: scale
                ) { Owner = mesh as StageObject }
            );
        }

        if (mesh.CollisionMesh is { } colMesh)
        {
            if (transformVertices)
                colMesh = new Rad3dCollisionMesh(colMesh.Vertices.Select(TransformVertex).ToArray(), colMesh.Indices);
            var maxR = mesh.MaxRadius;
            _collisionQuadTree.Insert(
                new CollisionShapeRef(
                    gameObjectX: x,
                    gameObjectY: y,
                    gameObjectZ: z,
                    gameObjectRotXz: xz,
                    colMesh: colMesh,
                    maxR,
                    index: _quadTreeInsertionIndex++
                ) { Owner = mesh as StageObject }
            );
        }

        if (mesh.CollisionHull is { } colHull)
        {
            if (transformVertices)
                colHull = new Rad3dCollisionHull(colHull.Vertices.Select(TransformVertex).ToArray(), colHull.Indices);
            var maxR = mesh.MaxRadius;
            _collisionQuadTree.Insert(
                new CollisionShapeRef(
                    gameObjectX: x,
                    gameObjectY: y,
                    gameObjectZ: z,
                    gameObjectRotXz: xz,
                    colHull: colHull,
                    maxR,
                    index: _quadTreeInsertionIndex++
                ) { Owner = mesh as StageObject }
            );
        }
    }

    private readonly List<CollisionShapeRef> _tempTrackers = [];
    private readonly List<CollisionShapeRef>[] _wheelTrackers = [[], [], [], []];
    private readonly List<CollisionShapeRef> _halfpipeEndTrackers = [];

    internal bool IsJoinedHalfpipeEnd(StageObject? owner, in ShapeWall wall)
    {
        // this is dirty as shit BUT IDC FUCKKKKKKKKKKKKKKKKKKKK
        if (owner?.FileName != "nfmm/halfpipe" || (wall.TrackersXz != 90 && wall.TrackersXz != -90))
            return false;

        const int alignmentTolerance = 2;
        var side = wall.TrackersXz == 90 ? -1 : 1;
        var endReach = fix64.Abs(wall.TrackersPosition.X) + wall.NormalRadius;
        var yaw = wall.GameObjectXz;
        var origin = wall.GameObjectPosition;
        var end = origin + new f64Vector3(side * endReach, 0, 0).RotateXz(yaw);

        // The end can be covered even when the neighboring end box is outside this wheel's query.
        _halfpipeEndTrackers.Clear();
        _collisionQuadTree.RetrievePoint(_halfpipeEndTrackers, end.X, end.Z);

        foreach (var shape in _halfpipeEndTrackers)
        {
            if (shape.Owner is not { FileName: "nfmm/halfpipe", IsDestroyed: false, IsFixHoopActive: true } neighbor
                || ReferenceEquals(owner, neighbor)
                || (neighbor.Rotation.Xz.Degrees - yaw) % 360 != 0)
                continue;

            var offset = (neighbor.Position - origin).RotateXz(-yaw);
            var distance = side * offset.X;

            if (distance > alignmentTolerance
                && distance <= 2 * endReach + alignmentTolerance
                && fix64.Abs(offset.Y) <= alignmentTolerance
                && fix64.Abs(offset.Z) <= alignmentTolerance)
                return true;
        }

        return false;
    }

    [PluginVisible]
    public ReadOnlySpan<CollisionShapeRef> RetrievePointCollidables(fix64 x, fix64 z)
    {
        _tempTrackers.Clear();
        _collisionQuadTree.RetrievePoint(_tempTrackers, x, z);

        return ActiveCollidables(_tempTrackers);
    }

    internal void QueryWheels(ReadOnlySpan<fix64> x, ReadOnlySpan<fix64> z)
        => _collisionQuadTree.RetrieveFour(_wheelTrackers, x, z);

    internal ReadOnlySpan<CollisionShapeRef> WheelCollidables(int wheel)
        => ActiveCollidables(_wheelTrackers[wheel]);

    private ReadOnlySpan<CollisionShapeRef> ActiveCollidables(List<CollisionShapeRef> target)
    {
        FilterAndSort(target);
        // The walls' indices follow every static one, so the list stays in order.
        Walls.AppendCollidables(target, 0);

        return CollectionsMarshal.AsSpan(target);
    }

    internal void RetrieveStaticCollidables(List<CollisionShapeRef> target, fix64 x, fix64 z)
    {
        _collisionQuadTree.RetrievePoint(target, x, z);
        FilterAndSort(target);
    }

    private static void FilterAndSort(List<CollisionShapeRef> target)
    {
        if (target.Count == 0)
            return;

        target.RemoveAll(static shape => shape.Owner is { IsDestroyed: true } or { IsFixHoopActive: false });
        if (target.Count > 1)
            CollectionsMarshal.AsSpan(target).Sort(static (a, b) => a.Index.CompareTo(b.Index));
    }

    /// <summary>
    /// Where and facing which way a car starts. The stock grid is the original game's, and a
    /// stage's <c>xstart</c>/<c>ystart</c>/<c>xzstart</c> lines override it (a count of zero is
    /// <c>startheight</c>'s "everyone"). An exact player-count layout wins; otherwise the smallest
    /// layout larger than the race is used, or the largest layout when every layout is smaller.
    /// An index past that layout's values keeps the stock grid on that axis.
    /// The y is the stage's spawn plane; a caller subtracts the car's own <c>GroundAt</c>.
    /// </summary>
    [PluginVisible]
    public StartTransform GetStartTransform(int index, int playerCount)
    {
        var start = ResolveStartTransform(StageLoader.Starts, index, playerCount);
        var pos = start.Position;

        if (StageLoader.Terrain.Count == 0 || pos.Y != World.Ground || StageLoader.OutsideIsland(pos.X, pos.Z))
            return start;
        var y = StageLoader.Terrain.SurfaceYWithoutNormal(pos.X, pos.Z);

        return start with { Position = pos with { Y = fix64.Min(y, pos.Y) } };
    }

    public static StartTransform ResolveStartTransform(IReadOnlyList<StageStart> starts, int index, int playerCount)
    {
        var layoutCount = ResolveStartLayoutCount(starts, playerCount);
        double x, z;
        var column = index % 3;

        if (column == 0)
        {
            x = 0;
            z = -760 + index / 3 * 760;
        }
        else if (column == 1)
        {
            x = -350;
            z = -380 + index / 3 * 760;
        }
        else
        {
            x = 350;
            z = -380 + index / 3 * 760;
        }

        double y = World.Ground;
        double yaw = 0, pitch = 0, roll = 0;

        foreach (var start in starts)
        {
            if (start.PlayerCount != 0 && start.PlayerCount != layoutCount)
                continue;

            double value;

            if (start.PlayerCount == 0)
            {
                value = start.Values[0];
            }
            else
            {
                if (index >= start.Values.Length)
                    continue;
                value = start.Values[index];
            }

            switch (start.Axis)
            {
                case StartAxis.X: x = value; break;
                case StartAxis.Z: z = value; break;
                case StartAxis.Y: y = value; break;
                case StartAxis.Yaw: yaw = value; break;
                case StartAxis.Pitch: pitch = value; break;
                case StartAxis.Roll: roll = value; break;
                default: throw new ArgumentOutOfRangeException(nameof(start.Axis), start.Axis, null);
            }
        }

        return new StartTransform(
            f64Vector3.FromDouble(x, y, z),
            new f64Euler(
                f64AngleSingle.FromDegrees((fix64)yaw),
                f64AngleSingle.FromDegrees((fix64)pitch),
                f64AngleSingle.FromDegrees((fix64)roll)
            )
        );
    }

    private static int ResolveStartLayoutCount(IReadOnlyList<StageStart> starts, int playerCount)
    {
        var nextAbove = int.MaxValue;
        var largest = 0;

        for (var i = 0; i < starts.Count; i++)
        {
            var count = starts[i].PlayerCount;

            if (count <= 0)
                continue;

            if (count == playerCount)
                return playerCount;
            if (count > playerCount && count < nextAbove)
                nextAbove = count;
            if (count > largest)
                largest = count;
        }

        if (nextAbove != int.MaxValue)
            return nextAbove;

        return largest > 0 ? largest : playerCount;
    }
}

/// <summary>A car's spawn: the stage's y is a ground plane, not the car's wheel contact height.</summary>
[PluginVisible(Visible.IncludingAllMembersOfType)]
public readonly record struct StartTransform(f64Vector3 Position, f64Euler Rotation);

[PluginVisible]
public partial class WallCollision : BackendGameObject, ICollidable
{
    [PluginVisible] public IReadOnlyList<Rad3dBoxDef> Boxes { get; }

    IReadOnlyList<Rad3dBoxDef> ICollidable.Boxes => Boxes;

    [PluginVisible] public int MaxRadius { get; }

    public Rad3dCollisionMesh? CollisionMesh => null;
    public Rad3dCollisionHull? CollisionHull => null;

    public WallCollision(Rad3dBoxDef[] boxes)
    {
        Boxes = boxes;

        int maxRadius = 0;

        foreach (var box in Boxes)
        {
            int boxMax = (int)fix64.Ceiling(fix64.Max(box.Radius.X, fix64.Max(box.Radius.Y, box.Radius.Z)));

            if (boxMax > maxRadius)
            {
                maxRadius = boxMax;
            }
        }

        MaxRadius = maxRadius;
    }
}

[PluginVisible]
public partial class StageObject(Rad3d rad) : BackendGameObject, IAiNode, ICollidable
{
    [PluginVisible] public bool IsFixHoopActive { get; internal set; } = true;
    public int DestructionId { get; internal set; } = -1;
    public int Damage { get; internal set; }
    public f64Vector3 Deformation { get; internal set; }

    /// <summary>Blinks red; see <see cref="BackendStage.WarnArena"/>.</summary>
    public bool AboutToCollapse { get; internal set; }

    // Undamaged first: every collision probe asks, and reading the durability copies the model's whole stats.
    public bool IsDestroyed => Damage > 0 && Durability is > 0 and var durability && Damage >= durability;
    public int Durability => OriginalPlacement.Type == PiecePlacementType.CollisionObject && Rad.Stats.HasMaxmag
        ? Math.Max(0, Rad.Stats.Maxmag) : 0;

    [PluginVisible] public PiecePlacement OriginalPlacement { get; set; }

    [PluginVisible] public Rad3d Rad { get; } = rad;

    [PluginVisible] public AiNodeKind Kind { get; set; } = AiNodeKind.Auto;

    [PluginVisible] public bool IsSpecial { get; set; }

    [PluginVisible] public IReadOnlyList<Rad3dBoxDef> Boxes { get; } = rad.Boxes;

    [PluginVisible] IReadOnlyList<Rad3dBoxDef> ICollidable.Boxes => Boxes;

    public float Scale => OriginalPlacement.Scale;
    public Matrix LocalTransform => Matrix.CreateScale(Scale) * Matrix.CreateFromEuler((Euler)Rotation);
    [PluginVisible] public int MaxRadius => (int)Math.Ceiling(Rad.MaxRadius * (double)Scale);

    [PluginVisible] public string FileName => Rad.FileName;

    [PluginVisible] public Rad3dCollisionMesh? CollisionMesh { get; set; } = rad.CollisionMesh;

    [PluginVisible] public Rad3dCollisionHull? CollisionHull { get; set; } = rad.CollisionHull;

    [PluginVisible]
    public StageObject(Rad3d rad, f64Vector3 position, f64Euler rotation, PiecePlacement originalPlacement) : this(rad)
    {
        Position = position;
        Rotation = rotation;
        OriginalPlacement = originalPlacement;
    }

    [PluginVisible]
    public static StageObject CreateDefaultObject(
        Rad3d rad,
        f64Vector3 position,
        f64Euler rotation,
        PiecePlacementType placementType = PiecePlacementType.CollisionObject,
        AiNodeKind? aiNodeKind = null,
        bool isSpecial = false,
        bool isWall = false
    )
    {
        return new StageObject(
            rad,
            position,
            rotation,
            new PiecePlacement(placementType, rad, position, rotation, aiNodeKind, isSpecial, isWall)
        );
    }
}
