using FixedMathSharp;
using System.Collections.Concurrent;
using NFMWorldLibrary.Backend;
using NFMWorldLibrary.Collision;
using NFMWorldLibrary.Util;
using TightPack;

namespace NFMWorldLibrary.Navigation;

public readonly record struct NavSupport(fix64 Y, int OwnerIndex, fix64 Grip, bool Blocked, double HazardPerSec);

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
    public int LaunchOwner = -1;
    public int ExpectedLandingOwner = -1;
    public int SearchStarts;
}

public sealed class StageNavigation
{
    public const int CellSize = 100;
    public const int TileCells = 32;

    private readonly BackendStage _stage;
    private readonly ConcurrentDictionary<long, List<NavSupport>> _cells = new();
    private readonly ConcurrentDictionary<StageObject, int> _owners = new(ReferenceEqualityComparer.Instance);
    private readonly ConcurrentQueue<(int Cx, int Cz)> _pending = new();
    private readonly ConcurrentDictionary<long, byte> _pendingSet = new();
    public readonly Dictionary<int, NavigationSnapshotData> Snapshots = new();
    internal readonly Dictionary<string, AirLinkResult> AirCache = new();
    private NavigationRegions? _regions;
    internal NavigationRegions Regions => _regions ??= new NavigationRegions(this);
    public bool PrepareStarted { get; private set; }
    public bool PreparationComplete => !PrepareStarted || _pending.Count == 0;
    public static bool IsMeasured(BackendCar car) => NavigationProbe.IsMeasured(car);

    public static void WarmProfile(BackendCar car) => NavigationProbe.ProfileFor(car);
    internal List<NavigationDriver.LaunchCandidate>? LaunchCandidates;
    private int _launchScanIndex = -1;
    private List<NavigationDriver.LaunchCandidate>? _launchScanList;
    internal long LaunchRevision = -1;
    public long Revision { get; private set; }
    private long _cellsBuilt;
    private readonly Queue<long> _cellOrder = new();
    private readonly List<CollisionShapeRef> _probeScratch = [];
    private readonly List<NavSupport> _probeResultScratch = [];
    private static readonly f64Vector3[] BlockDirs = [new f64Vector3(1, 0, 0), new f64Vector3(-1, 0, 0), new f64Vector3(0, 0, 1),
        new f64Vector3(0, 0, -1)];

    public long CellsBuilt => Interlocked.Read(ref _cellsBuilt);
    public long WorkUnits;
    public BackendStage Stage => _stage;

    public StageNavigation(BackendStage stage)
    {
        _stage = stage;
        ComputeBounds();
        if (_stage.StageLoader.NavigationCache is { } cacheBytes)
            ImportCache(cacheBytes);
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
    public static int CellOf(fix64 v) => (int)fix64.Floor(v / CellSize);
    public static fix64 CellCenter(int c) => c * CellSize + CellSize / 2;

    public bool HasCell(int cx, int cz) => _cells.ContainsKey(CellKey(cx, cz));

    public List<NavSupport> GetSupports(int cx, int cz)
    {
        var key = CellKey(cx, cz);

        if (_cells.TryGetValue(key, out var list))
            return list;
        list = ProbeSupports(CellCenter(cx), CellCenter(cz));
        _cellOrder.Enqueue(key);
        if (_cells.TryAdd(key, list))
            Interlocked.Increment(ref _cellsBuilt);
        else
            list = _cells[key];

        if (_cells.Count > 120000)
        {
            for (var e = 0; e < 10000 && _cellOrder.TryDequeue(out var oldKey); e++)
                _cells.TryRemove(oldKey, out _);
        }

        return list;
    }

    public List<NavSupport>? TryGetCachedSupports(int cx, int cz)
        => _cells.TryGetValue(CellKey(cx, cz), out var list) ? list : null;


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
        var ya = (int)(y1 / 50);
        var yb = (int)(y2 / 50);
        var key = ca <= cb ? (ca, cb, ya, yb) : (cb, ca, yb, ya);

        if (_edgeCache.TryGetValue(key, out var ok))
            return ok;
        var mx = (x1 + x2) / 2;
        var mz = (z1 + z2) / 2;
        var my = (y1 + y2) / 2;
        ok = false;
        var savedWork = WorkUnits;

        foreach (var s in ProbeSupportsAt(mx, mz))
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
        _pending.Clear();
        _pendingSet.Clear();
        _regions?.Clear();
        AirCache.Clear();
        Revision++;
    }

    public void InvalidateAround(fix64 x, fix64 z)
    {
        var cx = CellOf(x);
        var cz = CellOf(z);

        for (var dx = -1; dx <= 1; dx++)

        for (var dz = -1; dz <= 1; dz++)
        {
            _cells.TryRemove(CellKey(cx + dx, cz + dz), out _);
        }

        _regions?.InvalidateAround(x, z);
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

    private readonly Dictionary<object, (Dictionary<long, List<int>> Cells, List<int> Big)> _meshGrids = new();

    private (Dictionary<long, List<int>> Cells, List<int> Big) MeshGrid(object key, ShapeMesh mesh)
    {
        if (_meshGrids.TryGetValue(key, out var g))
            return g;
        var cm = mesh.CollisionMesh;
        var cells = new Dictionary<long, List<int>>();
        var big = new List<int>();
        var triCount = cm.Indices.Length / 3;

        for (var t = 0; t < triCount; t++)
        {
            var aabb = cm.Aabb[t];
            var minCx = CellOf(aabb.min.X);
            var maxCx = CellOf(aabb.max.X);
            var minCz = CellOf(aabb.min.Z);
            var maxCz = CellOf(aabb.max.Z);
            var span = (maxCx - minCx + 1) * (maxCz - minCz + 1);

            if (span > 64)
            {
                big.Add(t);

                continue;
            }

            for (var cx = minCx; cx <= maxCx; cx++)

            for (var cz = minCz; cz <= maxCz; cz++)
            {
                var k = ((long)cx << 32) | (uint)cz;

                if (!cells.TryGetValue(k, out var list))
                {
                    list = [];
                    cells[k] = list;
                }

                list.Add(t);
            }
        }

        g = (cells, big);
        _meshGrids[key] = g;

        return g;
    }

    private static IEnumerable<int> MeshTrisFor(
        (Dictionary<long, List<int>> Cells, List<int> Big) grid,
        fix64 localX,
        fix64 localZ
    )
    {
        var k = ((long)CellOf(localX) << 32) | (uint)CellOf(localZ);

        if (grid.Cells.TryGetValue(k, out var list))
            foreach (var t in list)
                yield return t;

        foreach (var t in grid.Big)
            yield return t;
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
        result.Add(new NavSupport((fix64)World.Ground, -1, (fix64)0.55f, false, HazardAt(x, z, (fix64)World.Ground)));

        foreach (var c in collidables)
        {
            WorkUnits += 5;

            if (c.Owner is { IsDestroyed: true })
                continue;
            var ownerIdx = OwnerIndexOf(c.Owner);

            if (c.TryGetValue(out ShapeRoad road))
            {
                var local = (new f64Vector3(x, 0, z) - road.GameObjectPosition).RotateXz(-road.GameObjectXz)
                            - road
                    .TrackersPosition;

                if (fix64.Abs(local.X) <= road.Radius.X && fix64.Abs(local.Z) <= road.Radius.Z)
                {
                    var surfY = (road.TrackersPosition.RotateXz(road.GameObjectXz) + road.GameObjectPosition).Y;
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
                var centre = ramp.TrackersPosition.RotateXz(ramp.GameObjectXz) + ramp.GameObjectPosition;

                for (var k = 0; k <= 60; k++)
                {
                    var py = centre.Y + (k - 30) * 100;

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

        foreach (var c in collidables)
        {
            WorkUnits += 5;

            if (c.Owner is { IsDestroyed: true })
                continue;
            if (!c.TryGetValue(out ShapeMesh mesh))
                continue;
            var ownerIdx = OwnerIndexOf(c.Owner);
            var localPos = (new f64Vector3(x, 0, z) - mesh.GameObjectPosition).RotateXz(-mesh.GameObjectXz);
            var cm = mesh.CollisionMesh;

            foreach (var t in MeshTrisFor(MeshGrid(mesh, mesh), localPos.X, localPos.Z))
            {
                WorkUnits++;
                var i = t * 3;
                var aabb = cm.Aabb[i / 3];

                if (localPos.X < aabb.min.X || localPos.X > aabb.max.X || localPos.Z < aabb.min.Z || localPos.Z > aabb.max.Z)
                    continue;
                var p0 = cm.Vertices[cm.Indices[i]];
                var p1 = cm.Vertices[cm.Indices[i + 1]];
                var p2 = cm.Vertices[cm.Indices[i + 2]];
                var e1 = p1 - p0;
                var e2 = p2 - p0;
                var normal = f64Vector3.Cross(e1, e2);
                var len = normal.LengthNoOverflow();

                if (len < (fix64)0.001f)
                    continue;
                var nn = new f64Vector3(normal.X / len, normal.Y / len, normal.Z / len);
                var groundness = -nn.Y;

                if (groundness <= (fix64)0.55f)
                    continue;
                if (fix64.Abs(nn.Y) < (fix64)0.000001f)
                    continue;
                var surfLocalY = p0.Y - (nn.X * (localPos.X - p0.X) + nn.Z * (localPos.Z - p0.Z)) / nn.Y;
                var toPoint = new f64Vector3(localPos.X, surfLocalY, localPos.Z) - p0;
                var tri = new TriangleMesh.TriangleData(e1, e2, nn, groundness, toPoint);
                var posAtSurf = new f64Vector3(localPos.X, surfLocalY, localPos.Z);

                if (TriangleMesh.ResolveGround(p0, p1, p2, posAtSurf, tri) is { } gh)
                {
                    var surfY = gh.newY + mesh.GameObjectPosition.Y;
                    AddSupport(result, new NavSupport(surfY, ownerIdx, c.TractionMultiplier, false, HazardAt(x, z, surfY)));
                }
            }
        }

        MarkBlocked(result, collidables, x, z);
        RemoveShadowedGround(result);
        result.Sort(static (a, b) => a.Y != b.Y ? a.Y.CompareTo(b.Y) : a.OwnerIndex.CompareTo(b.OwnerIndex));
    }

    private static void RemoveShadowedGround(List<NavSupport> result)
    {
        for (var i = result.Count - 1; i >= 0; i--)
        {
            if (result[i].OwnerIndex >= 0)
                continue;

            for (var j = 0; j < result.Count; j++)
            {
                if (j == i || result[j].OwnerIndex < 0 || fix64.Abs(result[j].Y - result[i].Y) > 25)
                    continue;
                result.RemoveAt(i);

                break;
            }
        }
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

            foreach (var c in collidables)
            {
                WorkUnits += 5;

                if (blocked)
                    break;

                if (c.TryGetValue(out ShapeWall wall))
                {
                    foreach (var d in BlockDirs)
                    {
                        if (wall.ResolveCollision(new f64Vector3(x, s.Y, z), d) is not null)
                        {
                            blocked = true;

                            break;
                        }
                    }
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

                    foreach (var t in MeshTrisFor(MeshGrid(mesh, mesh), localPos.X, localPos.Z))
                    {
                        if (blocked)
                            break;
                        WorkUnits++;
                        var i = t * 3;
                        var aabb2 = cm.Aabb[i / 3];

                        if (localPos.X < aabb2.min.X
                            || localPos.X > aabb2.max.X
                            || localPos.Z < aabb2.min.Z
                            || localPos.Z
                            > aabb2
                            .max.Z)
                            continue;
                        var p0 = cm.Vertices[cm.Indices[i]];
                        var p1 = cm.Vertices[cm.Indices[i + 1]];
                        var p2 = cm.Vertices[cm.Indices[i + 2]];
                        var e1 = p1 - p0;
                        var e2 = p2 - p0;
                        var normal = f64Vector3.Cross(e1, e2);
                        var len = normal.LengthNoOverflow();

                        if (len < (fix64)0.001f)
                            continue;
                        var nn = new f64Vector3(normal.X / len, normal.Y / len, normal.Z / len);
                        var groundness = -nn.Y;

                        if (groundness > (fix64)0.3f)
                            continue;
                        var toPoint = localPos - p0;
                        var tri = new TriangleMesh.TriangleData(e1, e2, nn, groundness, toPoint);
                        if (TriangleMesh.ResolveWall(p0, p1, p2, localPos, lv0, tri) is not null)
                            blocked = true;
                    }
                }
            }

            if (blocked)
                supports[si] = s with { Blocked = true };
        }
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

            if (_cells.ContainsKey(key) || !_pendingSet.TryAdd(key, (byte)0))
                continue;
            _pending.Enqueue((cx + dx, cz + dz));
        }
    }

    public void AdvanceWork(int budget)
    {
        var built = 0;

        while (built < budget && _pending.TryDequeue(out var cell))
        {
            _pendingSet.TryRemove(CellKey(cell.Cx, cell.Cz), out _);

            if (_cells.ContainsKey(CellKey(cell.Cx, cell.Cz)))
                continue;
            GetSupports(cell.Cx, cell.Cz);
            built++;
        }
    }

    internal List<NavigationDriver.LaunchCandidate> ComputeLaunchCandidates()
    {
        while (!AdvanceLaunchScan(64))
        {
        }

        return LaunchCandidates!;
    }

    public bool AdvanceLaunchScan(int maxPieces)
    {
        if (LaunchCandidates is not null && LaunchRevision == Revision)
            return true;
        _launchScanList ??= new List<NavigationDriver.LaunchCandidate>();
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
                (fix64 X, fix64 Y, fix64 Z) groundPt = default;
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
                            groundPt = (x, s.Y, z);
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

    private string CacheKey() => $"{MinX},{MaxX},{MinZ},{MaxZ},{_stage.Pieces.Count}";

    public NavCacheData? ExportCache()
    {
        if (_cells.Count > 250000)
            return null;
        var data = new NavCacheData { Key = CacheKey() };

        foreach (var (key, supports) in _cells)
        {
            var cell = new NavCacheCell { Cx = (int)(key >> 32), Cz = (int)(key & 0xffffffff) };
            foreach (var s in supports)
                cell.Supports.Add(
                    new NavCacheSupport
                    {
                        Y = s.Y, OwnerIndex = s.OwnerIndex, Grip = s.Grip, Blocked = s.Blocked, HazardPerSec = s.HazardPerSec
                    }
                );
            data.Cells.Add(cell);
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
                    list.Add(new NavSupport(s.Y, s.OwnerIndex, s.Grip, s.Blocked, s.HazardPerSec));
                RemoveShadowedGround(list);
                _cells[CellKey(cell.Cx, cell.Cz)] = list;
            }

            Interlocked.Add(ref _cellsBuilt, data.Cells.Count);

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

    public void WarmUpBlocking()
    {
        Prepare();
        var guard = 0;
        while (!PreparationComplete && guard++ < 200000)
            AdvanceWork(int.MaxValue);
        ComputeLaunchCandidates();
    }
}
