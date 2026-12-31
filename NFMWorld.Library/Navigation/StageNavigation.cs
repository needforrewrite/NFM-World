using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using NFMWorldLibrary.Backend;
using NFMWorldLibrary.Collision;
using NFMWorldLibrary.Util;

namespace NFMWorldLibrary.Navigation;

public readonly record struct NavSupport(fix64 Y, int OwnerIndex, fix64 Grip, bool Blocked, double HazardPerSec)
{
    /// <summary>The height step search nodes are keyed by.</summary>
    internal int HeightStep { get; } = StageNavigation.HeightStepOf(Y);
    internal bool Bumpy { get; init; }
    internal double TravelCost => (Bumpy ? 6.0 : 1.0) + HazardPerSec / 100.0;
}

public sealed class NavigationSnapshotData
{
    public NavigationStatus Status;
    public string Target = "";
    public long RouteCost;
    public double TargetSpeed;
    public string RejectionReason = "";
    public (float X, float Y, float Z)[] Route = [];
    public (float X, float Y, float Z)[] JumpArc = [];
    public (float X, float Y, float Z)[] RejectedArc = [];
    public (float X, float Y, float Z)[] Supports = [];
    public (float X, float Y, float Z)[] Portals = [];
    public (float X, float Y, float Z) GateCross;
    public (float X, float Y, float Z) InterceptCross;
    public (float X, float Y, float Z) LandingRing;
    public (float X, float Y, float Z) JumpLip;
    public float SpeedFraction;
    public long Revision;
    public float JumpSpeedMin;
    public float JumpSpeedMax;
    public bool JumpBoost;
    public bool JumpSustainBoost;
    public int LaunchOwner = -1;
    public int ExpectedLandingOwner = -1;
    public int SearchStarts;
}

public sealed class StageNavigation
{
    public const int CellSize = 100;
    public const int TileCells = 32;

    private readonly BackendStage _stage;
    private readonly CellTiles<List<NavSupport>> _cells = new();
    private readonly ConcurrentDictionary<StageObject, int> _owners = new(ReferenceEqualityComparer.Instance);
    private readonly ConcurrentQueue<(int Cx, int Cz)> _pending = new();
    private readonly ConcurrentDictionary<long, byte> _pendingSet = new();
    public readonly Dictionary<int, NavigationSnapshotData> Snapshots = new();
    internal readonly Dictionary<JumpCacheKey, AirLinkResult> AirCache = new();

    // The same results by lane, under the key with power 0, then by power / 5.
    internal readonly Dictionary<JumpCacheKey, AirLinkResult?[]> AirLanes = new();
    private readonly Dictionary<Rad.Rad3d, string> _airModels = new(ReferenceEqualityComparer.Instance);
    internal List<AircheckBank>? BakedAirchecks { get; private set; }

    internal string AirModelKey(Rad.Rad3d model)
    {
        if (!_airModels.TryGetValue(model, out var key))
            _airModels.Add(model, key = Content.GameplayIdentity.Model(model));

        return key;
    }

    private NavigationRegions? _regions;
    internal NavigationRegions Regions => _regions ??= new NavigationRegions(this);
    public bool PrepareStarted { get; private set; }
    public bool PreparationComplete => !PrepareStarted || _pending.IsEmpty;
    internal List<(fix64 X, fix64 Y, fix64 Z)>[]? GateRoutes { get; private set; }

    /// <summary>Per gate, the authored segments kept as straight lines because the ground search could not link them (jumps).</summary>
    internal List<GateRouteGap>[]? GateRouteGaps { get; private set; }

    internal readonly record struct GateRouteGap(AiNodeKind From, AiNodeKind To, fix64 Ax, fix64 Az, fix64 Bx, fix64 Bz)
    {
        public double Length => RouteDist(Ax, Az, Bx, Bz);
    }

    private bool _gateRoutesBuilding;
    public static bool IsMeasured(BackendCar car) => NavigationProbe.IsMeasured(car);

    public static void WarmProfile(BackendCar car) => NavigationProbe.ProfileFor(car);
    internal List<NavigationDriver.LaunchCandidate>? LaunchCandidates;
    private int _launchScanIndex = -1;
    private List<NavigationDriver.LaunchCandidate>? _launchScanList;
    internal long LaunchRevision = -1;
    public long Revision { get; private set; }
    private long _cellsBuilt;
    private int _liveCells;
    private readonly Queue<(int Cx, int Cz)> _cellOrder = new();
    private readonly List<CollisionShapeRef> _probeScratch = [];
    private readonly List<NavSupport> _probeResultScratch = [];
    private static readonly f64Vector3[] BlockDirs = [new f64Vector3(1, 0, 0), new f64Vector3(-1, 0, 0), new f64Vector3(0, 0, 1),
        new f64Vector3(0, 0, -1)];

    public long CellsBuilt => _cellsBuilt;
    public long WorkUnits;
    public BackendStage Stage => _stage;

    public StageNavigation(BackendStage stage)
    {
        _stage = stage;
        ComputeBounds();

        // A baked file comes from this very navigation code; the package's own cache may be older.
        if (StockNavigation.Find(_stage.Path) is { } baked && ImportCache(baked))
            return;
        if (_stage.StageLoader.NavigationCache is { } packaged)
            ImportCache(packaged);
    }

    public fix64 MinX { get; private set; }
    public fix64 MaxX { get; private set; }
    public fix64 MinZ { get; private set; }
    public fix64 MaxZ { get; private set; }
    public bool HasWallBounds { get; private set; }
    public fix64 WallMinX { get; private set; }
    public fix64 WallMaxX { get; private set; }
    public fix64 WallMinZ { get; private set; }
    public fix64 WallMaxZ { get; private set; }

    private void ComputeBounds()
    {
        if (_stage.Ncx > 1 || _stage.Ncz > 1)
        {
            MinX = _stage.Sx;
            MaxX = _stage.Sx + _stage.Ncx;
            MinZ = _stage.Sz;
            MaxZ = _stage.Sz + _stage.Ncz;
            HasWallBounds = true;
            WallMinX = MinX;
            WallMaxX = MaxX;
            WallMinZ = MinZ;
            WallMaxZ = MaxZ;

            return;
        }

        fix64 minX = 20000, maxX = -20000, minZ = 20000, maxZ = -20000;
        fix64 wallMinX = 20000, wallMaxX = -20000, wallMinZ = 20000, wallMaxZ = -20000;

        void Include(fix64 x, fix64 z)
        {
            if (x < minX)
                minX = x;
            if (x > maxX)
                maxX = x;
            if (z < minZ)
                minZ = z;
            if (z > maxZ)
                maxZ = z;
        }

        foreach (var p in _stage.Pieces)
        {
            Include(p.Position.X, p.Position.Z);

            if (p is StageObject { OriginalPlacement.IsWall: true })
            {
                if (p.Position.X < wallMinX)
                    wallMinX = p.Position.X;
                if (p.Position.X > wallMaxX)
                    wallMaxX = p.Position.X;
                if (p.Position.Z < wallMinZ)
                    wallMinZ = p.Position.Z;
                if (p.Position.Z > wallMaxZ)
                    wallMaxZ = p.Position.Z;
            }
        }

        foreach (var p in _stage.Checkpoints)
            Include(p.Position.X, p.Position.Z);
        foreach (var p in _stage.FixHoops)
            Include(p.Position.X, p.Position.Z);

        if (maxX < minX)
        {
            minX = -20000;
            maxX = 20000;
            minZ = -20000;
            maxZ = 20000;
        }

        if (wallMaxX >= wallMinX)
        {
            HasWallBounds = true;
            WallMinX = wallMinX;
            WallMaxX = wallMaxX;
            MinX = wallMinX - 2500;
            MaxX = wallMaxX + 2500;
        }
        else
        {
            MinX = minX - 20000;
            MaxX = maxX + 20000;
        }

        if (wallMaxZ >= wallMinZ)
        {
            WallMinZ = wallMinZ;
            WallMaxZ = wallMaxZ;
            MinZ = wallMinZ - 2500;
            MaxZ = wallMaxZ + 2500;
        }
        else
        {
            MinZ = minZ - 20000;
            MaxZ = maxZ + 20000;
        }
    }

    public static long CellKey(int cx, int cz) => ((long)cx << 32) ^ (uint)cz;

    // Exactly (int)Floor(v / CellSize) and (int)(y / 50), without a general fixed-point division.
    public static int CellOf(fix64 v)
        => (int)((v.rawValue < 0 ? -(long)DivideRaw(v, CellSize) : (long)DivideRaw(v, CellSize)) >> 32);

    internal static int HeightStepOf(fix64 y) => DivideToInt(y, 50);

    private static int DivideToInt(fix64 v, uint by)
    {
        var whole = (int)(DivideRaw(v, by) >> 32);

        return v.rawValue < 0 ? -whole : whole;
    }

    // The magnitude of v / by, rounded as fix64 division does: half away from zero.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ulong DivideRaw(fix64 v, uint by) => ((ulong)Math.Abs(v.rawValue) * 2 + by) / (by * 2);

    public static fix64 CellCenter(int c) => c * CellSize + CellSize / 2;

    public bool HasCell(int cx, int cz) => _cells.Find(cx, cz) is not null;
    internal bool MayHaveCells(int cx, int cz, int size) => _cells.MayHaveCells(cx, cz, size);

    public List<NavSupport> GetSupports(int cx, int cz)
    {
        if (_cells.Find(cx, cz) is { } cached)
            return cached;
        var list = ProbeSupports(CellCenter(cx), CellCenter(cz));
        _cellOrder.Enqueue((cx, cz));
        _cells.Slot(cx, cz) = list;
        _cellsBuilt++;
        _liveCells++;

        if (_liveCells > 120000)
        {
            for (var e = 0; e < 10000 && _cellOrder.TryDequeue(out var old); e++)
                RemoveCell(old.Cx, old.Cz);
        }

        return list;
    }

    private void RemoveCell(int cx, int cz)
    {
        if (_cells.Find(cx, cz) is null)
            return;
        _cells.Slot(cx, cz) = null;
        _liveCells--;
    }

    public List<NavSupport>? TryGetCachedSupports(int cx, int cz) => _cells.Find(cx, cz);

    public List<NavSupport> ProbeSupportsAt(fix64 x, fix64 z) => ProbeSupports(x, z);
    private readonly Dictionary<(long, long, int, int), bool> _edgeCache = new();
    private long _edgeCacheRevision = -1;

    public bool StepClear(fix64 x1, fix64 z1, fix64 y1, fix64 x2, fix64 z2, fix64 y2)
    {
        if (_edgeCacheRevision != Revision)
        {
            _edgeCache.Clear();
            _edgeCacheRevision = Revision;
        }

        var ca = ((long)CellOf(x1) << 32) | (uint)CellOf(z1);
        var cb = ((long)CellOf(x2) << 32) | (uint)CellOf(z2);
        var ya = HeightStepOf(y1);
        var yb = HeightStepOf(y2);
        var key = ca <= cb ? (ca, cb, ya, yb) : (cb, ca, yb, ya);

        if (_edgeCache.TryGetValue(key, out var ok))
            return ok;
        var mx = (x1 + x2) / 2;
        var mz = (z1 + z2) / 2;
        var my = (y1 + y2) / 2;
        ok = false;
        var savedWork = WorkUnits;

        var probe = _probeResultScratch;
        probe.Clear();
        ProbeSupportsInto(probe, mx, mz);

        foreach (var s in probe)
        {
            if (!s.Blocked && fix64.Abs(s.Y - my) <= 300)
            {
                ok = true;

                break;
            }
        }

        _edgeCache[key] = ok;
        WorkUnits = savedWork;

        return ok;
    }

    private readonly ConcurrentDictionary<(long, long, int, int), bool> _faceCache = new();
    private long _faceCacheRevision = -1;

    // Neighbouring cells can differ in height because of a slope or because of the side of a ramp. Only a slope has
    // heights in between. Y grows downward; going down is always possible.
    public bool ClimbsFace(fix64 x1, fix64 z1, fix64 y1, fix64 x2, fix64 z2, fix64 y2)
    {
        if (y1 - y2 <= 125)
            return false;

        if (_faceCacheRevision != Revision)
        {
            _faceCache.Clear();
            _faceCacheRevision = Revision;
        }

        var key = (((long)DivideToInt(x1, 25) << 32) | (uint)DivideToInt(z1, 25),
            ((long)DivideToInt(x2, 25) << 32) | (uint)DivideToInt(z2, 25), HeightStepOf(y1), HeightStepOf(y2));

        if (_faceCache.TryGetValue(key, out var face))
            return face;
        var savedWork = WorkUnits;
        var steps = Math.Max(4, (int)Math.Ceiling(RouteDist(x1, z1, x2, z2) / 25));
        var y = y1;
        var probe = _probeResultScratch;

        for (var i = 1; i < steps; i++)
        {
            var highest = fix64.MaxValue;
            probe.Clear();
            ProbeSupportsInto(probe, x1 + (x2 - x1) * i / steps, z1 + (z2 - z1) * i / steps);

            foreach (var s in probe)
                if (y - s.Y <= 100 && s.Y < highest)
                    highest = s.Y;
            if (highest < fix64.MaxValue)
                y = highest;
        }

        face = y - y2 > 100;
        _faceCache[key] = face;
        WorkUnits = savedWork;

        return face;
    }

    public int OwnerIndexOf(StageObject? owner)
    {
        if (owner is null)
            return -1;
        if (_owners.TryGetValue(owner, out var idx))
            return idx;
        idx = _stage.Pieces.IndexOf(owner);
        _owners[owner] = idx;

        return idx;
    }

    public void InvalidateAll()
    {
        _cells.Clear();
        _liveCells = 0;
        _pending.Clear();
        _pendingSet.Clear();
        _regions?.Clear();
        AirCache.Clear();
        AirLanes.Clear();
        BakedAirchecks = null;
        GateRoutes = null;
        GateRouteGaps = null;
        Revision++;
    }

    public void InvalidateAround(fix64 x, fix64 z)
    {
        var cx = CellOf(x);
        var cz = CellOf(z);

        for (var dx = -1; dx <= 1; dx++)

        for (var dz = -1; dz <= 1; dz++)
        {
            RemoveCell(cx + dx, cz + dz);
        }

        _regions?.InvalidateAround(x, z);
        AirCache.Clear();
        AirLanes.Clear();
        BakedAirchecks = null;
        Revision++;
    }

    public bool TryGetSupportNear(fix64 x, fix64 z, fix64 nearY, out NavSupport support)
    {
        support = default;
        var best = fix64.MaxValue;
        var found = false;
        var probe = _probeResultScratch;
        probe.Clear();
        ProbeSupportsInto(probe, x, z);

        foreach (var s in probe)
        {
            if (s.Blocked)
                continue;
            var d = fix64.Abs(s.Y - nearY);

            if (d < best || (d == best && s.OwnerIndex >= 0 && support.OwnerIndex < 0))
            {
                best = d;
                support = s;
                found = true;
            }
        }

        return found;
    }

    /// <summary>Whether there is nothing above deep water at this point.</summary>
    public bool IsWaterAt(fix64 x, fix64 z)
    {
        GroundAt(x, z, out var drowns);

        if (!drowns)
            return false;
        var probe = _probeResultScratch;
        probe.Clear();
        ProbeSupportsInto(probe, x, z);

        foreach (var support in probe)
            if (support.OwnerIndex >= 0)
                return false;

        return true;
    }

    private struct MeshTriangle
    {
        public f64Vector3 P0;
        public f64Vector3 Edge1;
        public f64Vector3 Edge2;
        public f64Vector3 Normal;
        public fix64 Groundness;
        public bool Valid;
    }

    private sealed class MeshGridData
    {
        public required Dictionary<long, List<int>> Cells;
        public required List<int> Big;
        public required MeshTriangle[] Triangles;
    }

    private readonly Dictionary<(f64Vector3[] Vertices, ushort[] Indices), MeshGridData> _meshGrids = new();

    private MeshGridData MeshGrid(in ShapeMesh mesh)
    {
        var cm = mesh.CollisionMesh;
        var key = (cm.Vertices, cm.Indices);

        if (_meshGrids.TryGetValue(key, out var grid))
            return grid;

        var cells = new Dictionary<long, List<int>>();
        var big = new List<int>();
        var triCount = cm.Indices.Length / 3;
        var triangles = new MeshTriangle[triCount];

        for (var t = 0; t < triCount; t++)
        {
            var aabb = cm.Aabb[t];
            var minCx = CellOf(aabb.min.X);
            var maxCx = CellOf(aabb.max.X);
            var minCz = CellOf(aabb.min.Z);
            var maxCz = CellOf(aabb.max.Z);
            var span = (maxCx - minCx + 1) * (maxCz - minCz + 1);

            if (span > 64)
                big.Add(t);
            else

                for (var cx = minCx; cx <= maxCx; cx++)

                for (var cz = minCz; cz <= maxCz; cz++)
                {
                    var k = CellKey(cx, cz);

                    if (!cells.TryGetValue(k, out var list))
                    {
                        list = [];
                        cells[k] = list;
                    }

                    list.Add(t);
                }

            var i = t * 3;
            var p0 = cm.Vertices[cm.Indices[i]];
            var p1 = cm.Vertices[cm.Indices[i + 1]];
            var p2 = cm.Vertices[cm.Indices[i + 2]];
            var e1 = p1 - p0;
            var e2 = p2 - p0;
            var normal = f64Vector3.Cross(e1, e2);
            var len = normal.LengthNoOverflow();

            if (len < (fix64)0.001f)
            {
                triangles[t] = new MeshTriangle { P0 = p0, Edge1 = e1, Edge2 = e2 };

                continue;
            }

            var nn = new f64Vector3(normal.X / len, normal.Y / len, normal.Z / len);
            triangles[t] = new MeshTriangle
            {
                P0 = p0,
                Edge1 = e1,
                Edge2 = e2,
                Normal = nn,
                Groundness = -nn.Y,
                Valid = true
            };
        }

        grid = new MeshGridData { Cells = cells, Big = big, Triangles = triangles };
        _meshGrids[key] = grid;

        return grid;
    }

    private readonly struct MeshTriEnumerable(
        List<int>? cellTriangles,
        List<int> bigTriangles
    )
    {
        public Enumerator GetEnumerator() => new(cellTriangles, bigTriangles);

        public struct Enumerator(
            List<int>? cellTriangles,
            List<int> bigTriangles
        )
        {
            private int _cellIndex;
            private int _bigIndex;
            private bool _onBig;

            public int Current => _onBig ? bigTriangles[_bigIndex - 1] : cellTriangles![_cellIndex - 1];

            public bool MoveNext()
            {
                if (!_onBig)
                {
                    if (cellTriangles is not null && _cellIndex < cellTriangles.Count)
                    {
                        _cellIndex++;

                        return true;
                    }

                    _onBig = true;
                }

                if (_bigIndex < bigTriangles.Count)
                {
                    _bigIndex++;

                    return true;
                }

                return false;
            }

            public void Dispose()
            {
            }
        }
    }

    private static MeshTriEnumerable MeshTrisFor(MeshGridData grid, fix64 localX, fix64 localZ)
    {
        grid.Cells.TryGetValue(CellKey(CellOf(localX), CellOf(localZ)), out var list);

        return new MeshTriEnumerable(list, grid.Big);
    }

    private List<NavSupport> ProbeSupports(fix64 x, fix64 z)
    {
        var result = new List<NavSupport>();
        ProbeSupportsInto(result, x, z);

        return result;
    }

    private void ProbeSupportsInto(List<NavSupport> result, fix64 x, fix64 z)
    {
        WorkUnits += 10;
        var collidables = _probeScratch;
        collidables.Clear();
        _stage.RetrieveStaticCollidables(collidables, x, z);
        var grip = fix64.One;
        var bumpy = false;
        var ground = GroundAt(x, z, out var drowns);
        result.Add(new NavSupport(ground, -1, (fix64)0.55f, false, HazardAt(x, z, ground)));

        var collidableSpan = CollectionsMarshal.AsSpan(collidables);

        for (var ci = 0; ci < collidableSpan.Length; ci++)
        {
            ref var c = ref collidableSpan[ci];
            WorkUnits += 5;

            if (c.Owner is { IsDestroyed: true })
                continue;
            var ownerIdx = OwnerIndexOf(c.Owner);

            if (c.TryGetValue(out ShapeRoad road))
            {
                if (road.CoversXz(new f64Vector3(x, 0, z)))
                {
                    // CarPhysics uses the last matching road box in XZ, regardless of support height.
                    bumpy = c.SurfaceType is SurfaceType.Bump or SurfaceType.BumpySides;
                    var surfY = road.SurfaceY;
                    AddSupport(
                        result,
                        new NavSupport(
                            surfY,
                            ownerIdx,
                            c.TractionMultiplier * grip,
                            false,
                            HazardAt(
                                x,
                                z,
                                surfY
                            )
                        )
                    );
                }
            }
            else if (c.TryGetValue(out ShapeRamp ramp))
            {
                if (ramp.Surface is { } tilted)
                {
                    if (tilted.SurfaceY(x, z) is { } y)
                        AddSupport(result, new NavSupport(y, ownerIdx, c.TractionMultiplier * grip, false, HazardAt(x, z, y)));

                    continue;
                }

                if (!ramp.CoversXz(new f64Vector3(x, 0, z)))
                    continue;
                var centreY = ramp.TrackersPosition.Y + ramp.GameObjectPosition.Y;
                var maxOffset = (int)fix64.Floor(ramp.RadiusY / (fix64)100);
                if (maxOffset > 30)
                    maxOffset = 30;
                else if (maxOffset < 0)
                    maxOffset = 0;

                for (var k = 30 - maxOffset; k <= 30 + maxOffset; k++)
                {
                    var py = centreY + (k - 30) * 100;

                    if (ramp.ResolveCollision(new f64Vector3(x, py, z)) is { } hit && hit.SupportsWheel)
                    {
                        AddSupport(
                            result,
                            new NavSupport(
                                hit.newPosition.Y,
                                ownerIdx,
                                c.TractionMultiplier * grip,
                                false,
                                HazardAt(x, z, hit.newPosition.Y)
                            )
                        );

                        break;
                    }
                }
            }
        }

        for (var ci = 0; ci < collidableSpan.Length; ci++)
        {
            ref var c = ref collidableSpan[ci];
            WorkUnits += 5;

            if (c.Owner is { IsDestroyed: true })
                continue;
            if (!c.TryGetValue(out ShapeMesh mesh))
                continue;
            var ownerIdx = OwnerIndexOf(c.Owner);
            var localPos = (new f64Vector3(x, 0, z) - mesh.GameObjectPosition).RotateXz(-mesh.GameObjectXz);
            var cm = mesh.CollisionMesh;
            var grid = MeshGrid(mesh);

            foreach (var t in MeshTrisFor(grid, localPos.X, localPos.Z))
            {
                WorkUnits++;
                var aabb = cm.Aabb[t];

                if (localPos.X < aabb.min.X || localPos.X > aabb.max.X || localPos.Z < aabb.min.Z || localPos.Z > aabb.max.Z)
                    continue;
                ref readonly var cachedTri = ref grid.Triangles[t];

                if (!cachedTri.Valid)
                    continue;
                var p0 = cachedTri.P0;
                var e1 = cachedTri.Edge1;
                var e2 = cachedTri.Edge2;
                var nn = cachedTri.Normal;
                var groundness = cachedTri.Groundness;

                if (groundness <= (fix64)0.55f)
                    continue;
                if (fix64.Abs(nn.Y) < (fix64)0.000001f)
                    continue;
                var surfLocalY = p0.Y - (nn.X * (localPos.X - p0.X) + nn.Z * (localPos.Z - p0.Z)) / nn.Y;
                var toPoint = new f64Vector3(localPos.X, surfLocalY, localPos.Z) - p0;
                var tri = new TriangleMesh.TriangleData(e1, e2, nn, groundness, toPoint);
                var posAtSurf = new f64Vector3(localPos.X, surfLocalY, localPos.Z);

                if (TriangleMesh.ResolveGround(p0, p0, p0, posAtSurf, tri) is { } gh)
                {
                    var surfY = gh.newY + mesh.GameObjectPosition.Y;
                    AddSupport(result, new NavSupport(surfY, ownerIdx, c.TractionMultiplier, false, HazardAt(x, z, surfY)));
                }
            }
        }

        MarkBlocked(result, collidables, x, z);
        if (drowns)
            result[0] = result[0] with { Blocked = true };
        RemoveShadowedGround(result);
        if (bumpy)
            for (var i = 0; i < result.Count; i++)
                result[i] = result[i] with { Bumpy = true };
        result.Sort(static (a, b) => a.Y != b.Y ? a.Y.CompareTo(b.Y) : a.OwnerIndex.CompareTo(b.OwnerIndex));
    }

    // Sculpted land, or the sea bed around an island; a car drowns on ground below the water line.
    private fix64 GroundAt(fix64 x, fix64 z, out bool drowns)
    {
        var land = _stage.StageLoader;
        fix64 y = land.OutsideIsland(x, z) ? land.OffshoreY(x, z, out _)
            : land.Terrain.Count > 0 ? land.Terrain.SurfaceYWithoutNormal(x, z)
            : World.Ground;
        drowns = land.WaterY is { } water && y >= land.DrowningYFor(water);

        return y;
    }

    private static void RemoveShadowedGround(List<NavSupport> result)
    {
        var write = 0;

        for (var read = 0; read < result.Count; read++)
        {
            var s = result[read];

            if (s.OwnerIndex < 0)
            {
                var shadowed = false;

                for (var j = 0; j < result.Count; j++)
                {
                    if (j != read && result[j].OwnerIndex >= 0 && fix64.Abs(result[j].Y - s.Y) <= 25)
                    {
                        shadowed = true;

                        break;
                    }
                }

                if (shadowed)
                    continue;
            }

            result[write++] = s;
        }

        if (write < result.Count)
            result.RemoveRange(write, result.Count - write);
    }

    private static void AddSupport(List<NavSupport> list, NavSupport s)
    {
        foreach (var e in list)
        {
            if (e.OwnerIndex == s.OwnerIndex && fix64.Abs(e.Y - s.Y) < 25)
                return;
        }

        list.Add(s);
    }

    private double HazardAt(fix64 x, fix64 z, fix64 surfY)
    {
        var zones = _stage.StageLoader.DeathZones;

        if (zones is null || zones.Count == 0)
            return 0;
        var carY = (double)surfY - 200;
        var total = 0.0;

        foreach (var zone in zones)
        {
            if (zone.Damage <= 0 || zone.Radius <= 0)
                continue;
            var dx = (double)x - zone.X;
            var dz = (double)z - zone.Z;

            if (dx * dx + dz * dz > (double)zone.Radius * zone.Radius)
                continue;
            if (carY > zone.Y + 200 || carY < zone.Y - zone.Height)
                continue;
            var perHit = zone.Damage;
            var hitsPerSec = 63.0 / Math.Max(zone.IntervalTicks, 1);
            total += perHit * hitsPerSec;
        }

        return total;
    }

    private void MarkBlocked(List<NavSupport> supports, List<CollisionShapeRef> collidables, fix64 x, fix64 z)
    {
        if (supports.Count == 0)
            return;

        for (var si = 0; si < supports.Count; si++)
        {
            var s = supports[si];
            var blocked = false;
            var supportPoint = new f64Vector3(x, s.Y, z);
            var collidableSpan = CollectionsMarshal.AsSpan(collidables);

            for (var ci = 0; ci < collidableSpan.Length; ci++)
            {
                ref var c = ref collidableSpan[ci];
                WorkUnits += 5;

                if (blocked)
                    break;

                if (c.TryGetValue(out ShapeWall wall))
                {
                    if (wall.BlocksPoint(supportPoint))
                        blocked = true;
                }
                else if (c.TryGetValue(out ShapeMesh mesh))
                {
                    if (blocked)
                        break;
                    var cm = mesh.CollisionMesh;
                    var localPos = new f64Vector3(x, s.Y, z) - mesh.GameObjectPosition;
                    localPos = new f64Vector3(localPos.X, s.Y - mesh.GameObjectPosition.Y, localPos.Z).RotateXz(
                        -mesh.GameObjectXz
                    );
                    var lv0 = BlockDirs[0].RotateXz(-mesh.GameObjectXz);
                    var grid = MeshGrid(mesh);

                    foreach (var t in MeshTrisFor(grid, localPos.X, localPos.Z))
                    {
                        if (blocked)
                            break;
                        WorkUnits++;
                        var aabb2 = cm.Aabb[t];

                        if (localPos.X < aabb2.min.X
                            || localPos.X > aabb2.max.X
                            || localPos.Z < aabb2.min.Z
                            || localPos.Z
                            > aabb2
                            .max.Z)
                            continue;
                        ref readonly var cachedTri = ref grid.Triangles[t];

                        if (!cachedTri.Valid)
                            continue;
                        var p0 = cachedTri.P0;
                        var e1 = cachedTri.Edge1;
                        var e2 = cachedTri.Edge2;
                        var nn = cachedTri.Normal;
                        var groundness = cachedTri.Groundness;

                        if (groundness > (fix64)0.3f)
                            continue;
                        var toPoint = localPos - p0;
                        var tri = new TriangleMesh.TriangleData(e1, e2, nn, groundness, toPoint);
                        if (TriangleMesh.ResolveWall(p0, p0, p0, localPos, lv0, tri) is not null)
                            blocked = true;
                    }
                }
            }

            if (blocked)
                supports[si] = s with { Blocked = true };
        }
    }

    internal bool IsLaunchRampWall(fix64 x, fix64 y, fix64 z)
    {
        _probeScratch.Clear();
        _stage.RetrieveStaticCollidables(_probeScratch, x, z);
        var point = new f64Vector3(x, y, z);

        foreach (var shape in _probeScratch)
        {
            if (shape.Owner is not { IsDestroyed: false } piece || !shape.TryGetValue(out ShapeWall wall))
                continue;

            foreach (var direction in BlockDirs)
            {
                if (wall.ResolveCollision(point, direction) is null)
                    continue;

                // Cross-slopes belong to banked road edges, not launch ramps.
                foreach (var box in piece.Boxes)
                    if (box.Zy != 0 && fix64.Abs(box.Zy) < 90)
                        return true;

                break;
            }
        }

        return false;
    }

    public bool IsBlockedAt(fix64 x, fix64 y, fix64 z)
    {
        var collidables = _probeScratch;
        collidables.Clear();
        _stage.RetrieveStaticCollidables(collidables, x, z);
        var probe = new List<NavSupport> { new(y, -1, fix64.One, false, 0) };
        MarkBlocked(probe, collidables, x, z);

        return probe[0].Blocked;
    }

    private readonly Dictionary<(long X, long Y, long Z), bool> _besideSlider = new();
    private long _besideSliderRevision = -1;

    /// <summary>Whether a slider blocks one of the four neighbouring cells; drivers ask about the same route corners every tick.</summary>
    internal bool BesideSlider((fix64 X, fix64 Y, fix64 Z) point)
    {
        if (_besideSliderRevision != Revision || _besideSlider.Count > 4096)
        {
            _besideSlider.Clear();
            _besideSliderRevision = Revision;
        }

        var key = (point.X.rawValue, point.Y.rawValue, point.Z.rawValue);

        if (!_besideSlider.TryGetValue(key, out var beside))
        {
            beside = IsSliderBlockAt(point.X + CellSize, point.Y, point.Z)
                     || IsSliderBlockAt(point.X - CellSize, point.Y, point.Z)
                     || IsSliderBlockAt(point.X, point.Y, point.Z + CellSize)
                     || IsSliderBlockAt(point.X, point.Y, point.Z - CellSize);
            _besideSlider.Add(key, beside);
        }

        return beside;
    }

    public bool IsSliderBlockAt(fix64 x, fix64 y, fix64 z)
    {
        _probeScratch.Clear();
        _stage.RetrieveStaticCollidables(_probeScratch, x, z);

        foreach (var c in _probeScratch)
            if (c.Owner is { } so && so.FileName.EndsWith("/slider", StringComparison.OrdinalIgnoreCase))
                return IsBlockedAt(x, y, z);

        return false;
    }

    private readonly Dictionary<int, bool> _hoopStates = new();

    public void PollHoopChanges()
    {
        for (var i = 0; i < _stage.FixHoops.Count; i++)
        {
            var active = _stage.FixHoops[i].IsFixHoopActive;
            if (_hoopStates.TryGetValue(i, out var prev) && prev != active)
                InvalidateAround(_stage.FixHoops[i].Position.X, _stage.FixHoops[i].Position.Z);
            _hoopStates[i] = active;
        }
    }

    public void EnsureAround(fix64 x, fix64 z, int radiusCells)
    {
        var cx = CellOf(x);
        var cz = CellOf(z);

        for (var dx = -radiusCells; dx <= radiusCells; dx++)

        for (var dz = -radiusCells; dz <= radiusCells; dz++)
        {
            var key = CellKey(cx + dx, cz + dz);

            if (HasCell(cx + dx, cz + dz) || !_pendingSet.TryAdd(key, (byte)0))
                continue;
            _pending.Enqueue((cx + dx, cz + dz));
        }
    }

    private const int ProbeStepsPerTick = 48;
    private int _probing, _probingLastTick;

    /// <summary>A session's share of this tick's jump simulation, so many bots probing at once cannot pile up.</summary>
    internal int TakeProbeSteps(int wanted)
    {
        _probing++;

        return Math.Min(wanted, Math.Max(4, ProbeStepsPerTick / Math.Max(1, _probingLastTick)));
    }

    public void AdvanceWork(int budget)
    {
        (_probingLastTick, _probing) = (_probing, 0);
        var built = 0;

        while (built < budget && _pending.TryDequeue(out var cell))
        {
            _pendingSet.TryRemove(CellKey(cell.Cx, cell.Cz), out _);

            if (HasCell(cell.Cx, cell.Cz))
                continue;
            GetSupports(cell.Cx, cell.Cz);
            built++;
        }

        if (PrepareStarted && PreparationComplete && GateRoutes is null && !_gateRoutesBuilding)
            BuildGateRoutes();
    }

    internal List<NavigationDriver.LaunchCandidate> ComputeLaunchCandidates()
    {
        while (!AdvanceLaunchScan(64))
        {
        }

        return LaunchCandidates!;
    }

    private readonly Dictionary<(string Model, int Lane), HoopProbe> _hoopProbes = new();
    private List<HoopRamp>? _hoopRamps;
    private long _hoopRampRevision = -1;

    /// <summary>Ramps whose flight line passes through a fix hoop in the air; empty until the ramp scan is done.</summary>
    internal List<HoopRamp>? HoopRamps
    {
        get
        {
            if (LaunchCandidates is not { } ramps || LaunchRevision != Revision)
                return null;

            if (_hoopRamps is not null && _hoopRampRevision == Revision)
                return _hoopRamps;
            var found = new List<HoopRamp>();

            foreach (var ramp in ramps)
            {
                double dx = (double)ramp.DX, dz = (double)ramp.DZ;

                if (World.Ground - ramp.Lip.Y < 100)
                    continue;

                for (var i = 0; i < _stage.FixHoops.Count; i++)
                {
                    var hoop = _stage.FixHoops[i].Position;
                    var rx = (double)(hoop.X - ramp.Lip.X);
                    var rz = (double)(hoop.Z - ramp.Lip.Z);
                    var along = rx * dx + rz * dz;

                    if (along is > 0 and < 12000
                        && hoop.Y < ramp.Lip.Y
                        && Math.Abs(rx * dz - rz * dx) < HoopFlight.Reach)
                        found.Add(new HoopRamp(ramp, i, along, ClearRunUp(ramp)));
                }
            }

            _hoopRampRevision = Revision;
            _hoopProbes.Clear();

            return _hoopRamps = found;
        }
    }

    private double ClearRunUp(NavigationDriver.LaunchCandidate ramp)
    {
        const double longest = 10000;
        var last = (double)ramp.Lip.Y;

        for (var back = 200.0; back <= longest; back += 200)
        {
            for (var side = -1; side <= 1; side++)
            {
                var x = ramp.Lip.X - ramp.DX * (fix64)back + ramp.DZ * (side * 250);
                var z = ramp.Lip.Z - ramp.DZ * (fix64)back - ramp.DX * (side * 250);
                var open = false;

                foreach (var support in ProbeSupportsAt(x, z))
                {
                    if (support.Blocked || Math.Abs((double)support.Y - last) > 400)
                        continue;
                    open = true;
                    if (side == 0)
                        last = (double)support.Y;

                    break;
                }

                if (!open)
                    return back - 200;
            }
        }

        return longest;
    }

    /// <summary>The shared jump simulation of one car model over one entry of <see cref="HoopRamps"/>.</summary>
    internal HoopProbe HoopProbeFor(BackendCar car, int lane)
    {
        var key = (AirModelKey(car.Rad), lane);
        if (!_hoopProbes.TryGetValue(key, out var probe))
            _hoopProbes[key] = probe = new HoopProbe(_stage, car, _hoopRamps![lane]);

        return probe;
    }

    public bool AdvanceLaunchScan(int maxPieces)
    {
        if (LaunchCandidates is not null && LaunchRevision == Revision)
            return true;
        _launchScanList ??= [];
        var list = _launchScanList;
        if (_launchScanIndex < 0)
            _launchScanIndex = 0;
        var processed = 0;

        for (; _launchScanIndex < _stage.Pieces.Count && processed < maxPieces; _launchScanIndex++)
        {
            var i = _launchScanIndex;
            processed++;

            if (_stage.Pieces[i] is not StageObject piece)
                continue;
            if (piece.IsDestroyed)
                continue;
            var isRamp = false;

            foreach (var box in piece.Boxes)
            {
                if ((box.Zy != 0 && box.Zy != 90 && box.Zy != -90) || (box.Xy != 0 && box.Xy != 90 && box.Xy != -90))
                    isRamp = true;
            }

            double fwdX, fwdZ;
            double exitTan = 0.466;

            if (isRamp)
            {
                var yaw = (double)piece.Rotation.Xz.Degrees * Math.PI / 180;
                fwdX = -Math.Sin(yaw);
                fwdZ = Math.Cos(yaw);
                var pitch = 0.0;
                foreach (var box in piece.Boxes)
                    pitch = Math.Max(pitch, Math.Max(Math.Abs((double)box.Zy), Math.Abs((double)box.Xy)));
                exitTan = Math.Clamp(Math.Tan(pitch * Math.PI / 180), 0.05, 1.5);
            }
            else
            {
                var cm2 = piece.Rad.CollisionMesh;

                if (cm2 is null || cm2.Value.Indices.Length == 0)
                    continue;
                var cmv = cm2.Value;
                var stride = Math.Max(1, cmv.Indices.Length / 12000);
                var sumX = 0.0;
                var sumZ = 0.0;
                var sumY = 0.0;
                var tiltCount = 0;

                for (var ti = 0; ti + 2 < cmv.Indices.Length; ti += 3 * stride)
                {
                    var p0 = cmv.Vertices[cmv.Indices[ti]];
                    var p1 = cmv.Vertices[cmv.Indices[ti + 1]];
                    var p2 = cmv.Vertices[cmv.Indices[ti + 2]];
                    var e1 = p1 - p0;
                    var e2 = p2 - p0;
                    var normal = f64Vector3.Cross(e1, e2);
                    var len = normal.LengthNoOverflow();

                    if (len < (fix64)0.001f)
                        continue;
                    var nnx = (double)(normal.X / len);
                    var nny = (double)(normal.Y / len);
                    var nnz = (double)(normal.Z / len);
                    var g = -nny;

                    if (g <= 0.35 || g >= 0.92)
                        continue;
                    var horiz = Math.Sqrt(nnx * nnx + nnz * nnz);

                    if (horiz < 0.35)
                        continue;
                    sumX += -nnx;
                    sumZ += -nnz;
                    sumY += g;
                    tiltCount++;
                }

                if (tiltCount < 3)
                    continue;
                if (Math.Sqrt(sumX * sumX + sumZ * sumZ) / tiltCount < 0.35)
                    continue;
                exitTan = Math.Clamp(Math.Sqrt(sumX * sumX + sumZ * sumZ) / Math.Max(sumY, 1e-6), 0.05, 1.5);
                var localDir = new f64Vector3((fix64)(sumX / tiltCount), 0, (fix64)(sumZ / tiltCount)).RotateXz(
                    piece.Rotation.Xz.Degrees
                );
                var ll = Math.Sqrt((double)localDir.X * (double)localDir.X + (double)localDir.Z * (double)localDir.Z);

                if (ll < 1e-6)
                    continue;
                fwdX = (double)localDir.X / ll;
                fwdZ = (double)localDir.Z / ll;
            }

            for (var sign = 1; sign >= -1; sign -= 2)
            {
                var dirX = fwdX * sign;
                var dirZ = fwdZ * sign;
                (fix64 X, fix64 Y, fix64 Z) lastLip = (piece.Position.X, piece.Position.Y, piece.Position.Z);
                var hasLip = false;

                for (var d = 0; d <= 4000; d += 100)
                {
                    var x = piece.Position.X + (fix64)(dirX * d);
                    var z = piece.Position.Z + (fix64)(dirZ * d);

                    foreach (var s in ProbeSupportsAt(x, z))
                    {
                        if (s.OwnerIndex == i && !s.Blocked && (!hasLip || s.Y < lastLip.Y))
                        {
                            lastLip = (x, s.Y, z);
                            hasLip = true;
                        }
                    }
                }

                if (!hasLip)
                    continue;
                (fix64 X, fix64 Y, fix64 Z) landPt = default;
                var landOwner = -1;
                var hasLand = false;
                var hasGround = false;
                (fix64 X, fix64 Y, fix64 Z) firstForeign = default;
                var firstForeignOwner = -1;
                var hasFirstForeign = false;

                for (var d = 200; d <= 16000; d += 100)
                {
                    var x = lastLip.X + (fix64)(dirX * d);
                    var z = lastLip.Z + (fix64)(dirZ * d);

                    foreach (var s in ProbeSupportsAt(x, z))
                    {
                        if (s.Blocked || s.OwnerIndex == i)
                            continue;

                        if (s.OwnerIndex >= 0)
                        {
                            if (!hasFirstForeign)
                            {
                                firstForeign = (x, s.Y, z);
                                firstForeignOwner = s.OwnerIndex;
                                hasFirstForeign = true;
                            }

                            if (!hasLand && s.Y <= lastLip.Y + 400)
                            {
                                landPt = (x, s.Y, z);
                                landOwner = s.OwnerIndex;
                                hasLand = true;
                            }
                        }
                        else if (!hasGround)
                        {
                            (fix64 X, fix64 Y, fix64 Z) groundPt = (x, s.Y, z);
                            hasGround = true;
                        }
                    }

                    if (hasLand)
                        break;
                }

                if (!hasLand && hasFirstForeign)
                {
                    landPt = firstForeign;
                    landOwner = firstForeignOwner;
                    hasLand = true;
                }

                if (!hasLand)
                    continue;
                list.Add(new NavigationDriver.LaunchCandidate(lastLip, landPt, (fix64)dirX, (fix64)dirZ, i, landOwner));
            }
        }

        if (_launchScanIndex >= _stage.Pieces.Count)
        {
            LaunchCandidates = list;
            LaunchRevision = Revision;
            _launchScanList = null;
            _launchScanIndex = -1;

            return true;
        }

        return false;
    }

    // Covers everything the map and the gate routes are derived from: piece placements, AI nodes, checkpoints and laps.
    private string CacheKey()
    {
        var h = 14695981039346656037UL;

        void Mix(long v)
        {
            for (var b = 0; b < 8; b++)
            {
                h ^= (byte)(v >> (b * 8));
                h *= 1099511628211UL;
            }
        }

        void MixFix(fix64 v) => Mix(BitConverter.DoubleToInt64Bits((double)v));

        void MixObject(BackendGameObject o)
        {
            MixFix(o.Position.X);
            MixFix(o.Position.Y);
            MixFix(o.Position.Z);
            MixFix(o.Rotation.Yaw.Degrees);
            MixFix(o.Rotation.Pitch.Degrees);
            MixFix(o.Rotation.Roll.Degrees);

            if (o is StageObject so)
            {
                Mix((int)so.Kind);
                if (so.Scale != 1)
                    Mix(BitConverter.SingleToInt32Bits(so.Scale));
                foreach (var box in so.Rad.Boxes)
                    Mix((int)box.SurfaceType);
                foreach (var c in so.FileName ?? "")
                    Mix(c);
            }
        }

        foreach (var p in _stage.Pieces)
            MixObject(p);
        Mix(-1);
        foreach (var n in _stage.Nodes)
            MixObject(n);
        Mix(-2);
        foreach (var c in _stage.Checkpoints)
            MixObject(c);
        Mix(_stage.Nlaps);
        var land = _stage.StageLoader;

        if (land.WaterY is not null || land.Terrain.Count > 0)
        {
            using var terrain = new StringWriter();
            land.WriteTerrain(terrain);
            foreach (var c in terrain.ToString())
                Mix(c);
        }

        return $"{NavigationVersion.CURRENT_VERSION}|{MinX},{MaxX},{MinZ},{MaxZ}|{_stage.Pieces.Count},{_stage.Nodes.Count},{_stage.Checkpoints.Count}|{h:x16}";
    }

    public NavCacheData? ExportCache()
    {
        // The route search probes cells of its own, so it runs before the cells are copied.
        if (GateRoutes is null && PreparationComplete)
            BuildGateRoutes();

        if (_liveCells > 250000)
            return null;
        var data = new NavCacheData { Key = CacheKey() };

        foreach (var (cx, cz, supports) in _cells.Cells())
        {
            var cell = new NavCacheCell { Cx = cx, Cz = cz };
            foreach (var s in supports)
                cell.Supports.Add(
                    new NavCacheSupport
                    {
                        Y = s.Y, OwnerIndex = s.OwnerIndex, Grip = s.Grip, Blocked = s.Blocked,
                        HazardPerSec = s.HazardPerSec, Bumpy = s.Bumpy
                    }
                );
            data.Cells.Add(cell);
        }

        if (GateRoutes is not null && GateRouteGaps is not null)
        {
            for (var g = 0; g < GateRoutes.Length; g++)
            {
                var entry = new NavCacheGateRoute();
                foreach (var p in GateRoutes[g])
                    entry.Points.Add(new NavCachePoint { X = p.X, Y = p.Y, Z = p.Z });
                foreach (var gap in GateRouteGaps[g])
                    entry.Gaps.Add(
                        new NavCacheGap
                        {
                            From = (int)gap.From, To = (int)gap.To, Ax = gap.Ax, Az = gap.Az, Bx = gap.Bx, Bz = gap.Bz
                        }
                    );
                data.GateRoutes.Add(entry);
            }
        }

        if (LaunchCandidates is not null)
        {
            foreach (var l in LaunchCandidates)
                data.Launches.Add(
                    new NavCacheLaunch
                    {
                        LipX = l.Lip.X, LipY = l.Lip.Y, LipZ = l.Lip.Z, LandX = l.Point.X, LandY = l.Point.Y, LandZ = l.Point.Z,
                        DirX = l.DX, DirZ = l.DZ, OwnerIndex = l.OwnerIndex, LandingOwnerIndex = l.LandingOwnerIndex
                    }
                );
        }

        return data;
    }

    public bool ImportCache(NavCacheData data)
    {
        try
        {
            if (data is null || data.Key != CacheKey())
                return false;

            foreach (var cell in data.Cells)
            {
                var list = new List<NavSupport>(cell.Supports.Count);
                foreach (var s in cell.Supports)
                    list.Add(new NavSupport(s.Y, s.OwnerIndex, s.Grip, s.Blocked, s.HazardPerSec) { Bumpy = s.Bumpy });
                RemoveShadowedGround(list);
                _cells.Slot(cell.Cx, cell.Cz) = list;
            }

            _cellsBuilt += data.Cells.Count;
            _liveCells += data.Cells.Count;

            if (data.GateRoutes.Count > 0 && data.GateRoutes.Count == _stage.Checkpoints.Count)
            {
                GateRoutes = [.. data.GateRoutes.ConvertAll(r => r.Points.ConvertAll(p => (p.X, p.Y, p.Z)))];
                GateRouteGaps = [.. data.GateRoutes.ConvertAll(
                    r => r.Gaps.ConvertAll(x => new GateRouteGap((AiNodeKind)x.From, (AiNodeKind)x.To, x.Ax, x.Az, x.Bx, x.Bz))
                )];
            }

            if (data.Launches.Count > 0)
            {
                LaunchCandidates = data.Launches.ConvertAll(
                    l => new NavigationDriver.LaunchCandidate(
                        (l.LipX, l.LipY, l.LipZ),
                        (l.LandX, l.LandY, l.LandZ),
                        l.DirX,
                        l.DirZ,
                        l.OwnerIndex,
                        l.LandingOwnerIndex
                    )
                );
                LaunchRevision = Revision;
                BakedAirchecks = data.Airchecks;
            }

            return true;
        }
        catch
        {
            return false;
        }
    }

    public void Prepare()
    {
        if (PrepareStarted)
            return;
        PrepareStarted = true;
        var gates = _stage.Checkpoints;

        for (var g = 0; g < gates.Count; g++)
        {
            var gate = gates[g];
            EnsureAround(gate.Position.X, gate.Position.Z, 6);

            if (g == 0)
                continue;
            var prev = gates[g - 1];
            var dx = (double)(gate.Position.X - prev.Position.X);
            var dz = (double)(gate.Position.Z - prev.Position.Z);
            var len = Math.Sqrt(dx * dx + dz * dz);
            var steps = Math.Max(1, (int)(len / 400));

            for (var s = 0; s <= steps; s++)
            {
                var t = (double)s / steps;
                EnsureAround(prev.Position.X + (fix64)(dx * t), prev.Position.Z + (fix64)(dz * t), 1);
            }
        }

        if (LaunchCandidates is null)
            _launchScanIndex = 0;
    }

    // Compiles the planner once per process, or the first route search of the first race stutters.
    private static readonly Lazy<bool> CodeReady = new(
        static () =>
        {
            JitWarmUp.Prepare(typeof(StageNavigation));
            JitWarmUp.Prepare(typeof(NavigationRegions));
            JitWarmUp.Prepare(typeof(NavigationDriver));
            JitWarmUp.Prepare(typeof(NavigationProbe.VJumpSession));

            return true;
        }
    );

    public void WarmUpBlocking()
    {
        _ = CodeReady.Value;
        Prepare();
        var guard = 0;
        while (!PreparationComplete && guard++ < 200000)
            AdvanceWork(int.MaxValue);
        if (GateRoutes is null && !_gateRoutesBuilding)
            BuildGateRoutes();
        ComputeLaunchCandidates();
        _ = HoopRamps;
    }

    private void BuildGateRoutes()
    {
        _gateRoutesBuilding = true;

        try
        {
            var gates = _stage.Checkpoints;
            var nodes = _stage.Nodes;
            var nodeWalks = TryBuildNodeGateRoutes();
            var routes = new List<(fix64 X, fix64 Y, fix64 Z)>[gates.Count];
            var gaps = new List<GateRouteGap>[gates.Count];

            for (var g = 0; g < gates.Count; g++)
            {
                routes[g] = [];
                gaps[g] = [];
            }

            if (nodeWalks is not null)
            {
                for (var g = 0; g < gates.Count; g++)
                {
                    if (nodeWalks[g] is { } walk)
                    {
                        routes[g] = RefineNodeWalk(nodes, walk, gaps[g]);

                        continue;
                    }

                    var prev = gates[(g - 1 + gates.Count) % gates.Count];
                    var goal = gates[g];
                    routes[g] = FindGateRoute(
                        prev.Position.X,
                        prev.Position.Z,
                        prev.Position.Y,
                        goal.Position.X,
                        goal.Position.Z,
                        goal.Position.Y,
                        null
                    );
                }
            }

            GateRouteGaps = gaps;
            GateRoutes = routes;
        }
        finally
        {
            _gateRoutesBuilding = false;
        }
    }

    // Each authored segment is searched on its own, so a jump only costs its own straight line.
    private List<(fix64 X, fix64 Y, fix64 Z)> RefineNodeWalk(
        UnlimitedArray<StageObject> nodes,
        List<int> walk,
        List<GateRouteGap> gaps
    )
    {
        var route = new List<(fix64 X, fix64 Y, fix64 Z)>();
        var afterGap = true;

        for (var i = 1; i < walk.Count; i++)
        {
            var a = nodes[walk[i - 1]];
            // A corner is part of the way on, so a loop is cut from the corner rather than across it.
            if (!afterGap
                && a.Kind is AiNodeKind.Road or AiNodeKind.Turn
                && nodes[walk[i]].Kind != AiNodeKind.Turn
                && fix64.Abs(route[^1].Y - World.Ground) <= 100)
                i = SkipRoadLoop(nodes, walk, i);
            var b = nodes[walk[i]];
            var pa = (a.Position.X, a.Position.Y, a.Position.Z);
            var pb = (b.Position.X, b.Position.Y, b.Position.Z);
            if (i > 1 && route.Count > 0 && a.Kind == AiNodeKind.Road && IsBumpy(pa.X, pa.Z))
                pa = route[^1];
            if (i + 1 < walk.Count && b.Kind == AiNodeKind.Road && IsBumpy(pb.X, pb.Z))
                pb = ShoulderTarget(pa, pb);

            if (RouteDist(pa.X, pa.Z, pb.X, pb.Z) <= CellSize * 3)
                continue;
            // Stock nodes sit at ground height even on decks, so heights come from the route itself;
            // after a jump (or at the start) any height in the start cell may be the one the car lands on.
            var startY = route.Count > 0 ? route[^1].Y : pa.Y;
            // Checkpoints carry their real height; a long authored step is searched without the corridor.
            var goalY = b.Kind == AiNodeKind.CheckPoint ? pb.Y : (fix64?)null;
            var corridor = RouteDist(pa.X, pa.Z, pb.X, pb.Z) > MaxNodeStep ? null : BuildRouteCorridor([pa, pb]);
            var seg = FindGateRoute(pa.X, pa.Z, startY, pb.X, pb.Z, goalY, corridor, afterGap);
            // A detour can leave the authored corridor. Ramps, and gates raised above the start, are jumps and stay straight.
            if (seg.Count < 2
                && corridor is not null
                && !IsJumpNode(a.Kind)
                && !IsJumpNode(b.Kind)
                && (goalY is not { } raised || (double)(startY - raised) <= 300))
                seg = FindGateRoute(pa.X, pa.Z, startY, pb.X, pb.Z, goalY, null, afterGap, DetourExpansions);
            afterGap = seg.Count < 2;

            if (seg.Count < 2)
            {
                gaps.Add(new GateRouteGap(a.Kind, b.Kind, pa.X, pa.Z, pb.X, pb.Z));
                seg = [pa, pb];
            }

            var skip = route.Count > 0 && RouteDist(route[^1].X, route[^1].Z, seg[0].X, seg[0].Z) < CellSize ? 1 : 0;
            for (var k = skip; k < seg.Count; k++)
                route.Add(seg[k]);
        }

        return route;
    }

    // Nearby parallel roads can be separated by a long out-and-back between gates.
    private int SkipRoadLoop(UnlimitedArray<StageObject> nodes, List<int> walk, int next)
    {
        var start = nodes[walk[next - 1]].Position;
        var distance = 0.0;
        var best = next;
        var jumped = false;

        for (var j = next; j < walk.Count - 1 && j < next + 24; j++)
        {
            var node = nodes[walk[j]];

            if (node.Kind == AiNodeKind.CheckPoint)
                break;
            jumped |= IsJumpNode(node.Kind);
            var prev = nodes[walk[j - 1]].Position;
            var end = node.Position;
            distance += RouteDist(prev.X, prev.Z, end.X, end.Z);

            if (node.Kind != AiNodeKind.Road || distance < MaxNodeStep)
                continue;
            var direct = RouteDist(start.X, start.Z, end.X, end.Z);

            if (direct is < 500 or > 8000 || direct * 4 > distance)
                continue;

            // A ramp recharges the car, which outweighs a short detour. Past one, the road may also be on a deck,
            // and nodes under a deck sit at ground height.
            if (jumped && (distance < 60000 || !OnlyGroundAt(end.X, end.Z)))
                continue;
            if (FlatCrossing(start.X, start.Z, end.X, end.Z, direct))
                best = j;
        }

        return best;
    }

    private bool OnlyGroundAt(fix64 x, fix64 z)
    {
        foreach (var s in ProbeSupportsAt(CellCenter(CellOf(x)), CellCenter(CellOf(z))))
            if (fix64.Abs(s.Y - World.Ground) > 100)
                return false;

        return true;
    }

    private bool FlatCrossing(fix64 x, fix64 z, fix64 endX, fix64 endZ, double length)
    {
        var dx = (double)(endX - x);
        var dz = (double)(endZ - z);
        var steps = (int)Math.Ceiling(length / CellSize);

        for (var i = 0; i <= steps; i++)

        for (var side = -3; side <= 3; side++)
        {
            var sx = x + (fix64)(dx * i / steps - side * CellSize * dz / length);
            var sz = z + (fix64)(dz * i / steps + side * CellSize * dx / length);
            var clear = false;

            // Building cells here would change how much of the budget later route searches have left.
            foreach (var s in ProbeSupportsAt(CellCenter(CellOf(sx)), CellCenter(CellOf(sz))))
            {
                if (fix64.Abs(s.Y - World.Ground) > 100)
                    continue;

                if (s.Blocked || s.Bumpy || s.HazardPerSec > 0)
                    return false;
                clear = true;
            }

            if (!clear)
                return false;
        }

        return true;
    }

    private bool IsBumpy(fix64 x, fix64 z) => GetSupports(CellOf(x), CellOf(z)) is [ { Bumpy: true }, ..];

    private (fix64 X, fix64 Y, fix64 Z) ShoulderTarget(
        (fix64 X, fix64 Y, fix64 Z) from,
        (fix64 X, fix64 Y, fix64 Z) node
    )
    {
        var length = RouteDist(from.X, from.Z, node.X, node.Z);

        if (length < CellSize)
            return node;
        var dx = (double)(node.Z - from.Z) / length;
        var dz = (double)(from.X - node.X) / length;

        for (var offset = CellSize; offset <= 1400; offset += CellSize)

        for (var side = -1; side <= 1; side += 2)
        {
            var x = node.X + (fix64)(side * dx * offset);
            var z = node.Z + (fix64)(side * dz * offset);

            foreach (var s in GetSupports(CellOf(x), CellOf(z)))
                if (!s.Bumpy && !s.Blocked && s.OwnerIndex >= 0 && s.HazardPerSec == 0 && fix64.Abs(s.Y - node.Y) <= 100)
                    return (x, s.Y, z);
        }

        return node;
    }

    private static bool IsJumpNode(AiNodeKind kind) => kind is AiNodeKind.Ramp or AiNodeKind.Halfpipe or AiNodeKind.FixRamp;

    private HashSet<long> BuildRouteCorridor(List<(fix64 X, fix64 Y, fix64 Z)> route)
    {
        var cells = new HashSet<long>();

        for (var i = 1; i < route.Count; i++)
        {
            var a = route[i - 1];
            var b = route[i];
            var dist = RouteDist(a.X, a.Z, b.X, b.Z);
            var steps = Math.Max(1, (int)Math.Ceiling(dist / CellSize));

            for (var s = 0; s <= steps; s++)
            {
                var t = (double)s / steps;
                var cx = CellOf(a.X + (fix64)((double)(b.X - a.X) * t));
                var cz = CellOf(a.Z + (fix64)((double)(b.Z - a.Z) * t));
                var radius = GetSupports(cx, cz) is [ { Bumpy: true }, ..] ? 14 : 3;
                for (var dx = -radius; dx <= radius; dx++)
                for (var dz = -radius; dz <= radius; dz++)
                    cells.Add(CellKey(cx + dx, cz + dz));
            }
        }

        return cells;
    }

    private List<int> ?[]? TryBuildNodeGateRoutes()
    {
        var gates = _stage.Checkpoints;
        var nodes = _stage.Nodes;

        if (gates.Count == 0 || nodes.Count == 0)
            return null;
        var cpIdx = new List<int>();
        for (var i = 0; i < nodes.Count; i++)
            if (nodes[i].Kind == AiNodeKind.CheckPoint)
                cpIdx.Add(i);

        if (cpIdx.Count != gates.Count)
            return null;

        for (var k = 0; k < cpIdx.Count; k++)
        {
            var n = nodes[cpIdx[k]];

            if (RouteDist(n.Position.X, n.Position.Z, gates[k].Position.X, gates[k].Position.Z) > 200)
                return null;
        }

        var routes = new List<int> ?[gates.Count];

        for (var k = 0; k < cpIdx.Count; k++)
        {
            // A single lap never drives from the last gate back to the first; gate 0 is reached from the grid.
            var from = k == 0 && _stage.Nlaps <= 1 ? 0 : cpIdx[(k - 1 + cpIdx.Count) % cpIdx.Count];
            routes[k] = from == cpIdx[k] ? null : NodeWalk(nodes, from, cpIdx[k]);
        }

        return routes;
    }

    private static List<int>? NodeWalk(UnlimitedArray<StageObject> nodes, int start, int end)
    {
        {
            var route = new List<int> { start };
            var i = start;
            var walked = 0;

            while (i != end && walked <= nodes.Count)
            {
                i = (i + 1) % nodes.Count;
                walked++;

                if (i == end)
                    break;
                var n = nodes[i];

                if (n.Kind == AiNodeKind.FixHoop)
                    continue;

                if (n.Kind == AiNodeKind.FixRoadStart)
                {
                    // Skip the repair branch up to its FixRoadEnd; a start with no end before the gate is just dropped.
                    var j = (i + 1) % nodes.Count;
                    var skipped = 0;
                    while (j != end
                           && j != start
                           && skipped++ <= nodes.Count
                           && nodes[j].Kind is not (AiNodeKind
                               .FixRoadEnd or AiNodeKind.FixRoadStart))
                        j = (j + 1) % nodes.Count;
                    if (nodes[j].Kind == AiNodeKind.FixRoadEnd)
                        i = j;

                    continue;
                }

                route.Add(i);
            }

            route.Add(end);

            // A ramp node listed after its checkpoint can sit behind it against the next node and
            // make the route double back across the checkpoint.
            while (route.Count > 3
                   && nodes[route[0]].Kind == AiNodeKind.CheckPoint
                   && nodes[route[1]].Kind == AiNodeKind.Ramp)
            {
                var a = nodes[route[0]].Position;
                var b = nodes[route[1]].Position;
                var c = nodes[route[2]].Position;
                var abx = (double)(b.X - a.X);
                var abz = (double)(b.Z - a.Z);
                var acx = (double)(c.X - a.X);
                var acz = (double)(c.Z - a.Z);

                if (abx * acx + abz * acz >= 0)
                    break;
                route.RemoveAt(1);
            }

            return route.Count < 2 ? null : route;
        }
    }

    private readonly record struct RouteKey(int Cx, int Cz, int Yq);

    // Authored steps longer than this are not followed as a corridor.
    private const double MaxNodeStep = 30000;

    // Search budget for leaving a segment's corridor around an obstacle.
    private const int DetourExpansions = 100000;

    private static double RouteDist(fix64 ax, fix64 az, fix64 bx, fix64 bz)
    {
        var dx = (double)(ax - bx);
        var dz = (double)(az - bz);

        return Math.Sqrt(dx * dx + dz * dz);
    }

    private List<(fix64 X, fix64 Y, fix64 Z)> FindGateRoute(
        fix64 sx,
        fix64 sz,
        fix64 sy,
        fix64 gx,
        fix64 gz,
        fix64? gy,
        HashSet<long>? corridor,
        bool anyStartHeight = false,
        int maxExpansions = 250000
    )
    {
        var result = new List<(fix64 X, fix64 Y, fix64 Z)>();
        var scx = CellOf(sx);
        var scz = CellOf(sz);
        var gcx = CellOf(gx);
        var gcz = CellOf(gz);

        NavSupport? PickSupport(int cx, int cz, fix64 y, fix64 tol)
        {
            NavSupport? best = null;
            NavSupport? owned = null;
            var bestD = fix64.MaxValue;
            var ownedD = fix64.MaxValue;

            foreach (var s in GetSupports(cx, cz))
            {
                if (s.Blocked)
                    continue;
                var d = fix64.Abs(s.Y - y);

                if (d > tol)
                    continue;

                if (s.OwnerIndex >= 0 && d < ownedD)
                {
                    owned = s;
                    ownedD = d;
                }

                if (d < bestD)
                {
                    best = s;
                    bestD = d;
                }
            }

            return owned ?? best;
        }

        var startSup = PickSupport(scx, scz, sy, 700);
        // A node on a wall edge or a deck lip: first try further along the segment, then the nearest usable support around it.
        var segLen = RouteDist(sx, sz, gx, gz);

        for (var along = 100.0; startSup is null && along <= Math.Min(800.0, segLen / 2); along += 100.0)
        {
            var t = along / segLen;
            var acx = CellOf(sx + (fix64)((double)(gx - sx) * t));
            var acz = CellOf(sz + (fix64)((double)(gz - sz) * t));
            startSup = PickSupport(acx, acz, sy, 700);
            if (startSup is not null)
                (scx, scz) = (acx, acz);
        }

        for (var r = 1; startSup is null && r <= 3; r++)
        {
            var bestD = double.MaxValue;
            var (bcx, bcz) = (scx, scz);

            for (var dx = -r; dx <= r; dx++)

            for (var dz = -r; dz <= r; dz++)
            {
                if (Math.Max(Math.Abs(dx), Math.Abs(dz)) != r)
                    continue;

                foreach (var s in GetSupports(scx + dx, scz + dz))
                {
                    if (s.Blocked)
                        continue;
                    var d = Math.Abs((double)(s.Y - sy));

                    if (d < bestD)
                    {
                        bestD = d;
                        startSup = s;
                        (bcx, bcz) = (scx + dx, scz + dz);
                    }
                }
            }

            (scx, scz) = (bcx, bcz);
        }

        if (startSup is null)
            return result;

        bool NearY(int cx, int cz, fix64 y, fix64 tol)
        {
            foreach (var s in GetSupports(cx, cz))
                if (!s.Blocked && fix64.Abs(s.Y - y) <= tol)
                    return true;

            return false;
        }

        var reached = new Dictionary<RouteKey, (double Cost, RouteKey Previous, bool HasPrevious)>();
        var open = new PriorityQueue<RouteKey, double>();
        // Without a corridor most of the way may be off-road ground (21x cost); a road-scaled heuristic floods the budget.
        var hWeight = corridor is null ? 21.0 : 1.8;
        double H(int cx, int cz) => RouteDist(CellCenter(cx), CellCenter(cz), gx, gz) * hWeight;

        void Seed(NavSupport s)
        {
            var key = new RouteKey(scx, scz, (int)(s.Y / 50));
            if (reached.TryAdd(key, default))
                open.Enqueue(key, H(scx, scz));
        }

        Seed(startSup.Value);
        if (anyStartHeight)
            foreach (var s in GetSupports(scx, scz))
                if (!s.Blocked)
                    Seed(s);
        RouteKey? found = null;
        var expansions = 0;
        const double goalTol = 500;

        while (expansions < maxExpansions && open.TryDequeue(out var cur, out var curP))
        {
            var curG = reached[cur].Cost;

            if (curP > curG + H(cur.Cx, cur.Cz) + 0.01)
                continue;
            expansions++;
            var curX = CellCenter(cur.Cx);
            var curZ = CellCenter(cur.Cz);
            var curY = cur.Yq * 50;

            if (RouteDist(curX, curZ, gx, gz) <= goalTol && (gy is not { } goalY || Math.Abs((double)(curY - goalY)) <= 700))
            {
                found = cur;

                break;
            }

            var curOwner = -999;

            foreach (var cs in GetSupports(cur.Cx, cur.Cz))

                if (!cs.Blocked && cs.HeightStep == cur.Yq)
                {
                    curOwner = cs.OwnerIndex;

                    break;
                }

            for (var dx = -1; dx <= 1; dx++)

            for (var dz = -1; dz <= 1; dz++)
            {
                if (dx == 0 && dz == 0)
                    continue;
                var ncx = cur.Cx + dx;
                var ncz = cur.Cz + dz;

                if (corridor is not null && !corridor.Contains(CellKey(ncx, ncz)))
                    continue;
                if (dx != 0 && dz != 0 && (!NearY(cur.Cx + dx, cur.Cz, curY, 420) || !NearY(cur.Cx, cur.Cz + dz, curY, 420)))
                    continue;

                foreach (var ns in GetSupports(ncx, ncz))
                {
                    if (ns.Blocked)
                        continue;
                    // Y grows downward: driving off an edge onto lower ground is always possible.
                    var drop = (double)(ns.Y - curY) > 300 && (double)(ns.Y - curY) <= 3000;

                    if (!drop && fix64.Abs(ns.Y - curY) > 300)
                        continue;
                    var nKey = new RouteKey(ncx, ncz, ns.HeightStep);
                    var stepLen = dx != 0 && dz != 0 ? 141.4 : 100.0;
                    var slope = (double)fix64.Abs(ns.Y - curY);
                    var slopeCost = slope > 250 ? 1.0 + (slope / 250.0) * (slope / 250.0) * 0.6 : 1.0 + slope / 2000.0;
                    var ng = curG + stepLen * ns.TravelCost * slopeCost / Math.Max((double)ns.Grip, 0.05);
                    if (ns.OwnerIndex < 0)
                        ng += stepLen * 20.0;
                    if (drop)
                        ng += stepLen * 30.0;

                    ref var known = ref CollectionsMarshal.GetValueRefOrNullRef(reached, nKey);

                    if (!Unsafe.IsNullRef(ref known) && known.Cost <= ng)
                        continue;

                    // Probed last: most neighbours are already reached more cheaply.
                    if (ClimbsFace(curX, curZ, curY, CellCenter(ncx), CellCenter(ncz), ns.Y))
                        continue;
                    if (!drop
                        && ns.OwnerIndex != curOwner
                        && !StepClear(curX, curZ, curY, CellCenter(ncx), CellCenter(ncz), ns.Y))
                        continue;

                    if (Unsafe.IsNullRef(ref known))
                        reached.Add(nKey, (ng, cur, true));
                    else
                        known = (ng, cur, true);
                    open.Enqueue(nKey, ng + H(ncx, ncz));
                }
            }
        }

        if (found is null)
            return result;
        var path = new List<RouteKey>();
        var node = found.Value;
        path.Add(node);

        while (reached[node] is { HasPrevious: true, Previous: var previous })
        {
            node = previous;
            path.Add(node);
        }

        path.Reverse();

        for (var i = 0; i < path.Count; i++)
        {
            if (i > 0 && i < path.Count - 1)
            {
                var a = path[i - 1];
                var b = path[i];
                var c = path[i + 1];

                if (b.Cx - a.Cx == c.Cx - b.Cx && b.Cz - a.Cz == c.Cz - b.Cz && b.Yq - a.Yq == c.Yq - b.Yq)
                    continue;
            }

            var n = path[i];
            result.Add((CellCenter(n.Cx), n.Yq * 50, CellCenter(n.Cz)));
        }

        return result;
    }
}
