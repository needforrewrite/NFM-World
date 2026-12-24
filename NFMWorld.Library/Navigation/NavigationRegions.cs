using FixedMathSharp;
using NFMWorldLibrary.Backend;
using NFMWorldLibrary.Util;

namespace NFMWorldLibrary.Navigation;

internal sealed class NavigationRegions
{
    private readonly StageNavigation _map;
    private readonly Dictionary<(int Tx, int Tz), Tile> _tiles = new();
    private readonly Dictionary<(int, int, int, int, bool), List<Portal>> _portalCache = new();

    internal NavigationRegions(StageNavigation map)
    {
        _map = map;
    }

    private sealed class Tile
    {
        public int Tx, Tz;
        public List<(fix64 X, fix64 Z)> Centroids = [];

        // The nodes of cell i are Nodes[CellStart[i]..CellStart[i + 1]].
        public required int[] CellStart;
        public required List<Node> Nodes;
        public required int[] NodeComp;

        public bool TryGetComp(int cx, int cz, int owner, int yq, out int comp)
        {
            var cell = (cz - Tz * StageNavigation.TileCells) * StageNavigation.TileCells + cx - Tx * StageNavigation.TileCells;

            for (var i = CellStart[cell]; i < CellStart[cell + 1]; i++)
            {
                if (Nodes[i].Owner == owner && Nodes[i].HeightStep == yq)
                {
                    comp = NodeComp[i];

                    return true;
                }
            }

            comp = 0;

            return false;
        }
    }

    private readonly record struct Node(int Cx, int Cz, int Owner, fix64 Y, int HeightStep);

    private readonly record struct Portal(int CompA, int CompB, fix64 MidX, fix64 MidY, fix64 MidZ);

    internal void Clear()
    {
        _tiles.Clear();
        _portalCache.Clear();
    }

    internal void InvalidateAround(fix64 x, fix64 z)
    {
        var tx = FloorDiv(StageNavigation.CellOf(x), StageNavigation.TileCells);
        var tz = FloorDiv(StageNavigation.CellOf(z), StageNavigation.TileCells);
        for (var dx = -1; dx <= 1; dx++)
        for (var dz = -1; dz <= 1; dz++)
            _tiles.Remove((tx + dx, tz + dz));
        var dead = new List<(int, int, int, int, bool)>();

        foreach (var k in _portalCache.Keys)
        {
            if (Math.Abs(k.Item1 - tx) <= 1
                && Math.Abs(k.Item3 - tx) <= 1
                && Math.Abs(k.Item2 - tz) <= 1
                && Math.Abs(
                    k.Item4 - tz
                )
                <= 1)
                dead.Add(k);
        }

        foreach (var k in dead)
            _portalCache.Remove(k);
    }

    private static readonly (int, int)[] Directions = [(1, 0), (-1, 0), (0, 1), (0, -1)];

    private static int FloorDiv(int a, int b)
    {
        var q = a / b;

        return a % b != 0 && ((a < 0) != (b < 0)) ? q - 1 : q;
    }

    private Tile? BuildTile(int tx, int tz, bool allowUncached)
    {
        if (_tiles.TryGetValue((tx, tz), out var cached))
            return cached;
        var x0 = tx * StageNavigation.TileCells;
        var z0 = tz * StageNavigation.TileCells;
        var size = StageNavigation.TileCells;

        if (!allowUncached && !_map.MayHaveCells(x0, z0, size))
            return null;
        var nodes = new List<Node>();
        var cellStart = new int[size * size + 1];
        var cell = 0;

        for (var cz = z0; cz < z0 + size; cz++)

        for (var cx = x0; cx < x0 + size; cx++)
        {
            cellStart[cell++] = nodes.Count;
            var sups = allowUncached ? _map.GetSupports(cx, cz) : _map.TryGetCachedSupports(cx, cz);

            if (sups is null)
                continue;
            var anyOwned = false;
            foreach (var s2 in sups)
                if (!s2.Blocked && s2.OwnerIndex >= 0)
                    anyOwned = true;

            foreach (var s in sups)
            {
                if (s.Blocked)
                    continue;
                if (anyOwned && 0 > s.OwnerIndex)
                    continue;
                nodes.Add(new Node(cx, cz, s.OwnerIndex, s.Y, s.HeightStep));
            }
        }

        cellStart[cell] = nodes.Count;

        if (nodes.Count == 0)
            return null;
        var compOf = new int[nodes.Count];
        Array.Fill(compOf, -1);
        // Two supports of one cell can share an owner and height step; both then report the component visited last.
        var lookupComp = new int[nodes.Count];
        var centroids = new List<(double X, double Z)>();
        var stack = new Stack<int>();

        for (var i = 0; i < nodes.Count; i++)
        {
            if (compOf[i] >= 0)
                continue;
            var comp = centroids.Count;
            stack.Push(i);
            compOf[i] = comp;
            double sx = 0, sz = 0;
            var n = 0;

            while (stack.Count > 0)
            {
                var cur = stack.Pop();
                var nd = nodes[cur];
                var at = (nd.Cz - z0) * size + nd.Cx - x0;
                for (var k = cellStart[at]; k < cellStart[at + 1]; k++)
                    if (k == cur || nodes[k].Owner == nd.Owner && nodes[k].HeightStep == nd.HeightStep)
                        lookupComp[k] = comp;
                sx += (double)StageNavigation.CellCenter(nd.Cx);
                sz += (double)StageNavigation.CellCenter(nd.Cz);
                n++;

                foreach (var (dcx, dcz) in Directions)
                {
                    var ncx = nd.Cx + dcx;
                    var ncz = nd.Cz + dcz;

                    if (ncx < x0 || ncx >= x0 + size || ncz < z0 || ncz >= z0 + size)
                        continue;
                    var next = (ncz - z0) * size + ncx - x0;

                    for (var ni = cellStart[next]; ni < cellStart[next + 1]; ni++)
                    {
                        if (compOf[ni] >= 0)
                            continue;
                        var nn = nodes[ni];

                        if (Math.Abs((double)(nn.Y - nd.Y)) > 300)
                            continue;
                        if (nn.Owner != nd.Owner
                            && !_map.StepClear(
                                StageNavigation.CellCenter(nd.Cx),
                                StageNavigation.CellCenter(nd.Cz),
                                nd.Y,
                                StageNavigation.CellCenter(ncx),
                                StageNavigation.CellCenter(ncz),
                                nn.Y
                            ))
                            continue;
                        compOf[ni] = comp;
                        stack.Push(ni);
                    }
                }
            }

            centroids.Add((sx / Math.Max(n, 1), sz / Math.Max(n, 1)));
        }

        var tile = new Tile
        {
            Tx = tx, Tz = tz, CellStart = cellStart, Nodes = nodes, NodeComp = lookupComp,
            Centroids = centroids.ConvertAll(c => ((fix64)c.X, (fix64)c.Z))
        };
        _tiles[(tx, tz)] = tile;

        return tile;
    }

    private List<Portal> PortalsBetween(Tile a, Tile b, double carRadius, bool allowUncached)
    {
        var ordered = (a.Tx, a.Tz).CompareTo((b.Tx, b.Tz)) <= 0;
        var t1 = ordered ? a : b;
        var t2 = ordered ? b : a;
        var key = (t1.Tx, t1.Tz, t2.Tx, t2.Tz, allowUncached);

        if (_portalCache.TryGetValue(key, out var cached))
            return cached;
        var portals = new List<Portal>();
        var size = StageNavigation.TileCells;
        var eastWest = t2.Tx == t1.Tx + 1;
        var northSouth = t2.Tz == t1.Tz + 1 && !eastWest;

        if (eastWest || northSouth)
        {
            var groups = new Dictionary<(int, int), (double X, double Y, double Z, int N)>();
            var order = new List<(int, int)>();

            for (var i = 0; i < size; i++)
            {
                int cax, caz, cbx, cbz;

                if (eastWest)
                {
                    cax = t1.Tx * size + size - 1;
                    caz = t1.Tz * size + i;
                    cbx = cax + 1;
                    cbz = caz;
                }
                else
                {
                    caz = t1.Tz * size + size - 1;
                    cax = t1.Tx * size + i;
                    cbz = caz + 1;
                    cbx = cax;
                }

                var sa = allowUncached ? _map.GetSupports(cax, caz) : _map.TryGetCachedSupports(cax, caz);
                var sb = allowUncached ? _map.GetSupports(cbx, cbz) : _map.TryGetCachedSupports(cbx, cbz);

                if (sa is null || sb is null)
                    continue;

                foreach (var x in sa)
                {
                    if (x.Blocked)
                        continue;
                    if (!t1.TryGetComp(cax, caz, x.OwnerIndex, x.HeightStep, out var compA))
                        continue;

                    foreach (var y in sb)
                    {
                        if (y.Blocked)
                            continue;
                        if (!t2.TryGetComp(cbx, cbz, y.OwnerIndex, y.HeightStep, out var compB))
                            continue;
                        if (Math.Abs((double)(y.Y - x.Y)) > 300)
                            continue;
                        if (y.OwnerIndex != x.OwnerIndex
                            && !_map.StepClear(
                                StageNavigation.CellCenter(cax),
                                StageNavigation.CellCenter(caz),
                                x.Y,
                                StageNavigation.CellCenter(cbx),
                                StageNavigation.CellCenter(cbz),
                                y.Y
                            ))
                            continue;
                        var mx = (StageNavigation.CellCenter(cax) + StageNavigation.CellCenter(cbx)) / 2;
                        var mz = (StageNavigation.CellCenter(caz) + StageNavigation.CellCenter(cbz)) / 2;
                        var gk = (compA, compB);

                        if (!groups.TryGetValue(gk, out var g))
                        {
                            g = ((double)mx, (double)((x.Y + y.Y) / 2), (double)mz, 0);
                            order.Add(gk);
                        }

                        g.Item1 += (double)mx;
                        g.Item2 += (double)((x.Y + y.Y) / 2);
                        g.Item3 += (double)mz;
                        g.Item4++;
                        groups[gk] = g;
                    }
                }
            }

            foreach (var gk in order)
            {
                var g = groups[gk];

                if (g.Item4 * StageNavigation.CellSize <= carRadius)
                    continue;
                portals.Add(
                    new Portal(
                        gk.Item1,
                        gk.Item2,
                        (fix64)(g.Item1 / g.Item4),
                        (fix64)(g.Item2 / g.Item4),
                        (fix64)(g.Item3 / g.Item4)
                    )
                );
            }
        }

        _portalCache[key] = portals;

        return portals;
    }

    private bool TryCompAt(double x, double z, double y, out int tx, out int tz, out int comp, bool allowUncached)
    {
        var cx = StageNavigation.CellOf((fix64)x);
        var cz = StageNavigation.CellOf((fix64)z);
        tx = FloorDiv(cx, StageNavigation.TileCells);
        tz = FloorDiv(cz, StageNavigation.TileCells);
        comp = -1;
        var sups = allowUncached ? _map.GetSupports(cx, cz) : _map.TryGetCachedSupports(cx, cz);

        if (sups is null)
            return false;
        int? bestOwner = null;
        var bestD = double.MaxValue;
        var bestY = fix64.Zero;

        foreach (var s in sups)
        {
            if (s.Blocked)
                continue;
            var d = Math.Abs((double)s.Y - y);

            if (d < bestD || (d == bestD && s.OwnerIndex >= 0 && (bestOwner is null || bestOwner < 0)))
            {
                bestD = d;
                bestY = s.Y;
                bestOwner = s.OwnerIndex;
            }
        }

        if (bestOwner is null)
            return false;
        var tile = BuildTile(tx, tz, allowUncached);

        if (tile is null)
            return false;

        return tile.TryGetComp(cx, cz, bestOwner.Value, (int)(bestY / 50), out comp);
    }

    internal bool FindPath(
        double sx,
        double sz,
        double sy,
        double gx,
        double gz,
        double gy,
        double carRadius,
        int tileBudget,
        out List<(fix64 X, fix64 Y, fix64 Z)> waypoints,
        bool allowUncached = true
    )
    {
        waypoints = [];
        var startTiles = _tiles.Count;

        if (!TryCompAt(sx, sz, sy, out var stx, out var stz, out var scomp, allowUncached))
            return false;
        if (!TryCompAt(gx, gz, gy, out var gtx, out var gtz, out var gcomp, allowUncached))
            return false;
        var start = (stx, stz, scomp);
        var goal = (gtx, gtz, gcomp);
        var goalTile = _tiles[(gtx, gtz)];
        var goalCX = (double)goalTile.Centroids[gcomp].X;
        var goalCZ = (double)goalTile.Centroids[gcomp].Z;
        var closed = new System.Collections.Hashtable();
        var dist = new Dictionary<(int, int, int), double>();
        var came = new Dictionary<(int, int, int), ((int, int, int) Prev, (fix64 X, fix64 Y, fix64 Z) Via)>();
        var open = new PriorityQueue<(int, int, int), double>();
        dist[start] = 0;
        open.Enqueue(
            start,
            Math.Sqrt(
                Math.Pow((double)_tiles[(stx, stz)].Centroids[scomp].X - goalCX, 2)
                + Math.Pow(
                    (double)_tiles[(stx, stz)].Centroids[scomp].Z - goalCZ,
                    2
                )
            )
        );
        var dirs = new[] { (1, 0), (-1, 0), (0, 1), (0, -1) };

        while (open.Count > 0)
        {
            if (!open.TryDequeue(out var cur, out var curG))
                break;
            if (cur == goal)
                break;

            if (closed.ContainsKey(cur))
                continue;
            closed[cur] = true;
            var tile = BuildTile(cur.Item1, cur.Item2, allowUncached);

            if (tile is null || cur.Item3 < 0 || cur.Item3 >= tile.Centroids.Count)
                continue;
            var fromC = tile.Centroids[cur.Item3];

            foreach (var (dx, dz) in dirs)
            {
                var ntx = cur.Item1 + dx;
                var ntz = cur.Item2 + dz;
                var built = _tiles.TryGetValue((ntx, ntz), out var ntile);

                if (!built)
                {
                    if (_tiles.Count - startTiles >= tileBudget)
                        continue;
                    ntile = BuildTile(ntx, ntz, allowUncached);

                    if (ntile is null)
                        continue;
                }

                if (ntile is null)
                    continue;
                var portals = PortalsBetween(tile, ntile, 0, allowUncached);
                var ordered = (tile.Tx, tile.Tz).CompareTo((ntile!.Tx, ntile!.Tz)) <= 0;

                foreach (var p in portals)
                {
                    int nextComp;

                    if (ordered)
                    {
                        if (p.CompA != cur.Item3)
                            continue;
                        nextComp = p.CompB;
                    }
                    else
                    {
                        if (p.CompB != cur.Item3)
                            continue;
                        nextComp = p.CompA;
                    }

                    if (nextComp >= ntile.Centroids.Count)
                        continue;
                    var toC = ntile.Centroids[nextComp];
                    var viaX = (double)p.MidX;
                    var viaZ = (double)p.MidZ;
                    var cost = Math.Sqrt(Math.Pow(viaX - (double)fromC.X, 2) + Math.Pow(viaZ - (double)fromC.Z, 2))
                               + Math.Sqrt(Math.Pow((double)toC.X - viaX, 2) + Math.Pow((double)toC.Z - viaZ, 2));
                    var ng = curG + cost;
                    var nkey = (ntx, ntz, nextComp);

                    if (dist.TryGetValue(nkey, out var old) && old <= ng)
                        continue;
                    dist[nkey] = ng;
                    came[nkey] = (cur, (p.MidX, p.MidY, p.MidZ));
                    open.Enqueue(nkey, ng + Math.Sqrt(Math.Pow((double)toC.X - goalCX, 2) + Math.Pow((double)toC.Z - goalCZ, 2)));
                }
            }
        }

        if (!came.ContainsKey(goal) && goal != start)
            return false;
        var mids = new List<(fix64 X, fix64 Y, fix64 Z)>();
        var node = goal;

        while (node != start)
        {
            if (!came.TryGetValue(node, out var step))
                return false;
            mids.Add(step.Via);
            node = step.Prev;
        }

        mids.Reverse();
        waypoints.Add(((fix64)sx, (fix64)sy, (fix64)sz));
        waypoints.AddRange(mids);
        waypoints.Add(((fix64)gx, (fix64)gy, (fix64)gz));

        return true;
    }
}
