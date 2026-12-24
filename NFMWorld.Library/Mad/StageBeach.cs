using System.Collections.Concurrent;
using NFMWorldLibrary.FixedMath;
using NFMWorldLibrary.Util;
using Vector4 = System.Numerics.Vector4;

namespace NFMWorldLibrary;

public readonly struct StageBeach(StageTerrain terrain, Vector4 bounds, int sea, int extension = 0, int angle = 0)
{
    private const int Step = StageTerrain.Cell;
    public const int MaxExtension = 10000;
    private int Extension => Math.Clamp(extension, 0, MaxExtension);
    private const int DefaultRun = 2800;
    private const int MaxRun = 20000;
    private static readonly ConcurrentDictionary<(int Sea, int Angle), fix64> RunCache = new();
    private readonly fix64 _run = RunCache.GetOrAdd((sea, angle), static key => SlopeRun(key.Sea, key.Angle));
    public int Width => (2200 + Extension + (int)fix64.Ceiling(_run) + Step - 1) / Step * Step;

    private static int Drop(int sea) => Math.Max(sea - 250, 0) + 1000;
    public static int FloorY(int sea) => 250 + Drop(sea);
    public static float DefaultAngle(int sea) => (float)(fix64.Atan2(Drop(sea), DefaultRun) * fix64.RadToDeg);

    public static int ClampAngle(int sea, int angle)
    {
        if (angle <= 0)
            return 0;
        int minimum = (int)fix64.Ceiling(fix64.Atan2(Drop(sea), MaxRun) * fix64.RadToDeg);

        return Math.Clamp(angle, minimum, 75);
    }

    private static fix64 SlopeRun(int sea, int angle)
    {
        int degrees = ClampAngle(sea, angle);

        return degrees == 0 ? DefaultRun : Drop(sea) * UMath.Cos(degrees) / UMath.Sin(degrees);
    }

    // Include both world grid lines and the triangle diagonals crossing either border.
    private (int, int) Interval(fix64 p, int low, int high, int sideA, int sideB)
    {
        int point = (int)fix64.Floor(p);
        static int Grid(int value) => (value < 0 ? value - Step + 1 : value) / Step * Step;
        int start = Grid(point);

        if (p < low)
            return (Math.Max(low - Width, start), Math.Min(low, start + Step));
        if (p >= high)
            return p >= high + Width ? (high + Width, high + Width + Step)
                : (Math.Max(high, start), Math.Min(high + Width, start + Step));
        int l = low, r = high;

        void Split(int offset)
        {
            int cut = Grid(point + offset) - offset;
            l = Math.Max(l, cut);
            r = Math.Min(r, cut + Step);
        }

        Split(0);
        Split(sideA);
        Split(sideB);

        return (l, r);
    }

    private (int, int) IntervalF(float p, int low, int high, int sideA, int sideB)
    {
        int point = (int)MathF.Floor(p);
        static int Grid(int value) => (value < 0 ? value - Step + 1 : value) / Step * Step;
        int start = Grid(point);

        if (p < low)
            return (Math.Max(low - Width, start), Math.Min(low, start + Step));
        if (p >= high)
            return p >= high + Width ? (high + Width, high + Width + Step)
                : (Math.Max(high, start), Math.Min(high + Width, start + Step));
        int l = low, r = high;

        void Split(int offset)
        {
            int cut = Grid(point + offset) - offset;
            l = Math.Max(l, cut);
            r = Math.Min(r, cut + Step);
        }

        Split(0);
        Split(sideA);
        Split(sideB);

        return (l, r);
    }

    public IEnumerable<(Vector3 A, Vector3 B)> Border()
    {
        int l = (int)bounds.X, r = (int)bounds.Z, b = (int)bounds.Y, t = (int)bounds.W;

        for (int x = l; x < r;)
        {
            int next = Interval(x, l, r, b, t).Item2;

            yield return (new(x, 250, b), new(next, 250, b));
            yield return (new(next, 250, t), new(x, 250, t));
            x = next;
        }

        for (int z = b; z < t;)
        {
            int next = Interval(z, b, t, l, r).Item2;

            yield return (new(l, 250, next), new(l, 250, z));
            yield return (new(r, 250, z), new(r, 250, next));
            z = next;
        }
    }

    private static fix64 OuterBlend(fix64 t)
    {
        if (t <= (fix64)0.75f)
            return fix64.Zero;
        var u = fix64.Clamp((t - (fix64)0.75f) / (fix64)0.25f, 0, 1);

        return u * u * ((fix64)3 - (fix64)2 * u);
    }

    private static float OuterBlend(float t)
    {
        if (t <= 0.75f)
            return 0f;
        var u = Math.Clamp((t - 0.75f) / 0.25f, 0, 1);

        return u * u * (3 - 2 * u);
    }

    private fix64 Height(int x, int z, fix64? seabedFloor = null)
    {
        int edgeX = Math.Clamp(x, (int)bounds.X, (int)bounds.Z);
        int edgeZ = Math.Clamp(z, (int)bounds.Y, (int)bounds.W);
        int dx = x - edgeX, dz = z - edgeZ;
        var floor = seabedFloor ?? (fix64)FloorY(sea);
        var soil = terrain.Count == 0 ? (fix64)250 : terrain.SurfaceYWithoutNormal((fix64)x, (fix64)z);

        if (dx == 0 && dz == 0)
            return soil;
        int start = SlopeStart(edgeX + edgeZ);
        long squared = (long)dx * dx + (long)dz * dz;

        if (squared <= (long)start * start)
            return soil;
        var distance = fix64.Sqrt((fix64)squared);
        var slope = fix64.Max(0, distance - start);
        var t = fix64.Min(1, slope / _run);
        var drop = (fix64)Drop(sea);
        var y = soil + drop * t;

        return y + (floor - soil - drop) * OuterBlend(t);
    }

    private float HeightFloat(float x, float z, float? seabedFloor = null)
    {
        float edgeX = Math.Clamp(x, (int)bounds.X, (int)bounds.Z);
        float edgeZ = Math.Clamp(z, (int)bounds.Y, (int)bounds.W);
        float dx = x - edgeX, dz = z - edgeZ;
        float floor = seabedFloor ?? FloorY(sea);
        float soil = terrain.Count == 0 ? 250f : terrain.SurfaceY(x, z);

        if (dx == 0 && dz == 0)
            return soil;
        int start = SlopeStart((int)(edgeX + edgeZ));
        float squared = dx * dx + dz * dz;

        if (squared <= (float)start * start)
            return soil;
        float slope = MathF.Sqrt(squared) - start;
        var t = MathF.Min(1, slope / (float)_run);
        var drop = (float)Drop(sea);
        var y = soil + drop * t;

        return y + (floor - soil - drop) * OuterBlend(t);
    }

    internal bool ContainsFloat(float x, float z) =>
        x >= (int)bounds.X - Width
        && x <= (int)bounds.Z + Width
        && z >= (int)bounds.Y - Width
        && z <= (int)bounds.W + Width;

    internal float SurfaceYFloat(float x, float z, float? seabedFloor = null)
    {
        if (!ContainsFloat(x, z))
            return seabedFloor ?? sea + 2000;
        var (l, r) = IntervalF(x, (int)bounds.X, (int)bounds.Z, (int)bounds.Y, (int)bounds.W);
        var (b, t) = IntervalF(z, (int)bounds.Y, (int)bounds.W, (int)bounds.X, (int)bounds.Z);
        float left = l, right = r, bottom = b, top = t;
        float u = (x - left) / (right - left);
        float v = (z - bottom) / (top - bottom);
        float y1 = HeightFloat(right, bottom, seabedFloor);
        float y2 = HeightFloat(left, top, seabedFloor);
        bool first = u + v <= 1;
        float y = first ? HeightFloat(left, bottom, seabedFloor) : HeightFloat(right, top, seabedFloor);
        float sx = first ? y1 - y : y - y2;
        float sz = first ? y2 - y : y - y1;

        return first ? y + sx * u + sz * v : y - sx * (1 - u) - sz * (1 - v);
    }

    private int SlopeStart(int along)
    {
        int variation = Math.Abs(Math.Abs(along % 7800) - 3900) / 5
                        + Math.Abs(Math.Abs(along % 3400) - 1700) / 5;

        return 1000 + Extension + variation;
    }

    public byte SandWeight(Vector3 p)
    {
        float x = Math.Clamp(p.X, bounds.X, bounds.Z), z = Math.Clamp(p.Z, bounds.Y, bounds.W);
        float distance = MathF.Sqrt((p.X - x) * (p.X - x) + (p.Z - z) * (p.Z - z));

        return (byte)Math.Clamp(128 + (distance - SlopeStart((int)(x + z))) * 0.16f, 0, 255);
    }

    private IEnumerable<int> Cuts(bool horizontal)
    {
        int l = (int)bounds.X, r = (int)bounds.Z, b = (int)bounds.Y, t = (int)bounds.W;
        if (!horizontal)
            (l, r, b, t) = (b, t, l, r);

        for (int p = l - Width; p <= r + Width; p = Interval(p, l, r, b, t).Item2)
            yield return p;
    }

    private Vector4 Footprint => bounds + new Vector4(-1, -1, 1, 1) * Width;
    private Vector4 Core => bounds;

    private (SortedSet<int> X, SortedSet<int> Z, List<(StageBeach Beach, bool Earlier)> Neighbors) Grid(StageLoader? stage)
    {
        var area = Footprint;
        var xs = new SortedSet<int>(Cuts(true));
        var zs = new SortedSet<int>(Cuts(false));
        var neighbors = new List<(StageBeach Beach, bool Earlier)>();
        bool earlier = true;

        for (int i = 0; i < (stage?.IslandCount ?? 0); i++)
        {
            var other = stage!.IslandAt(i);

            if (other == bounds)
            {
                earlier = false;

                continue;
            }

            var beach = new StageBeach(terrain, other, sea, extension, angle);
            var f = beach.Footprint;

            if (f.X >= area.Z || f.Z <= area.X || f.Y >= area.W || f.W <= area.Y)
                continue;
            neighbors.Add((beach, earlier));
            foreach (int x in beach.Cuts(true))
                if (x > area.X && x < area.Z)
                    xs.Add(x);
            foreach (int z in beach.Cuts(false))
                if (z > area.Y && z < area.W)
                    zs.Add(z);
        }

        return (xs, zs, neighbors);
    }

    // Clip on the CPU so the land and its flattened water pass share the shore's exact edges.
    public IEnumerable<(Vector3 A, Vector3 B, Vector3 C)> LandTriangles(StageLoader? stage, StageTerrain? paint)
    {
        var (xs, zs, _) = Grid(stage);
        var box = bounds;
        var land = terrain;
        var polygon = new List<Vector3>(8);
        var scratch = new List<Vector3>(8);
        var ring = new List<Vector3>();

        void Clip(int axis, float limit, int sign)
        {
            if (polygon.Count == 0)
                return;
            scratch.Clear();
            var a = polygon[^1];

            foreach (var b in polygon)
            {
                float da = (a[axis] - limit) * sign, db = (b[axis] - limit) * sign;

                if (da * db < 0)
                {
                    var p = a + (b - a) * (da / (da - db));
                    p[axis] = limit;
                    p.X = MathF.Round(p.X);
                    p.Z = MathF.Round(p.Z);
                    scratch.Add(p);
                }

                if (db >= 0)
                    scratch.Add(b);
                a = b;
            }

            (polygon, scratch) = (scratch, polygon);
        }

        void Split(Vector3 a, Vector3 b)
        {
            bool vertical = a.X == b.X && (a.X == box.X || a.X == box.Z);
            bool horizontal = a.Z == b.Z && (a.Z == box.Y || a.Z == box.W);

            if (!vertical && !horizontal)
                return;
            int from = (int)(vertical ? a.Z : a.X), to = (int)(vertical ? b.Z : b.X);

            if (Math.Abs(to - from) <= 1)
                return;
            var cuts = (vertical ? zs : xs).GetViewBetween(Math.Min(from, to) + 1, Math.Max(from, to) - 1);
            foreach (int cut in from < to ? cuts.AsEnumerable() : cuts.Reverse())
                ring.Add(vertical ? new(a.X, 250, cut) : new(cut, 250, a.Z));
        }

        foreach (var (a, b, c, d) in land.Quads(box, paint))
        {
            if (a.X > box.X && a.Z > box.Y && d.X < box.Z && d.Z < box.W)
            {
                yield return (a, b, c);
                yield return (b, c, d);

                continue;
            }

            // A merged flat run has no terrain diagonal to preserve.
            bool flat = d.X - a.X != Step || d.Z - a.Z != Step || a.X % Step != 0 || a.Z % Step != 0;

            for (int half = 0; half < (flat ? 1 : 2); half++)
            {
                polygon.Clear();
                polygon.Add(half == 0 ? a : d);
                polygon.Add(b);
                if (flat)
                    polygon.Add(d);
                polygon.Add(c);
                Clip(0, box.X, 1);
                Clip(0, box.Z, -1);
                Clip(2, box.Y, 1);
                Clip(2, box.W, -1);

                if (polygon.Count < 3)
                    continue;
                ring.Clear();
                var center = Vector3.Zero;

                for (int i = 0; i < polygon.Count; i++)
                {
                    var p = polygon[i];
                    center += p;
                    ring.Add(p);
                    Split(p, polygon[(i + 1) % polygon.Count]);
                }

                for (int i = 0; i < ring.Count; i++)
                {
                    var p = ring[i];
                    ring[i] = p with { Y = land.SurfaceY(p.X, p.Z) };
                }

                if (ring.Count == 3)
                    yield return (ring[0], ring[1], ring[2]);
                else
                {
                    center /= polygon.Count;

                    for (int i = 0; i < ring.Count; i++)
                        yield return (center, ring[i], ring[(i + 1) % ring.Count]);
                }
            }
        }
    }

    public IEnumerable<(Vector3 A, Vector3 B, Vector3 C, Vector3 D)> Quads(StageLoader? stage = null, float? seabedFloor = null)
    {
        var (xs, zs, neighbors) = Grid(stage);
        // Give overlapping shores one sheet of water over the highest seabed.
        var self = this;
        var land = terrain;
        var columns = xs.ToArray();
        var rows = zs.ToArray();
        var own = bounds;
        var cacheA = new Vector3[columns.Length];
        var cacheB = new Vector3[columns.Length];
        var validA = new bool[columns.Length];
        var validB = new bool[columns.Length];

        Vector3 Sample(int ci, int z)
        {
            int x = columns[ci];

            if (self.OnBorder(x, z))
                return new(x, land.SurfaceY((float)x, z), z);
            bool core = x >= own.X && x <= own.Z && z >= own.Y && z <= own.W;
            float y = core || neighbors.Count == 0 ? self.HeightFloat(x, z, seabedFloor) : self.SurfaceYFloat(x, z, seabedFloor);

            foreach (var (other, _) in neighbors)
            {
                if (other.OnBorder(x, z))
                    return new(x, land.SurfaceY((float)x, z), z);

                if (other.Contains(x, z))
                {
                    var ob = other.Core;
                    bool otherCore = x >= ob.X && x <= ob.Z && z >= ob.Y && z <= ob.W;
                    y = MathF.Min(y, otherCore ? other.HeightFloat(x, z, seabedFloor) : other.SurfaceYFloat(x, z, seabedFloor));
                }
            }

            return new(x, y, z);
        }

        static bool Inside(Vector4 rect, int x, int z) =>
            x >= rect.X && x < rect.Z && z >= rect.Y && z < rect.W;

        int right = Array.BinarySearch(columns, (int)bounds.Z);
        var prev = cacheA;
        var curr = cacheB;
        var prevValid = validA;
        var currValid = validB;

        for (int zi = 1; zi < rows.Length; zi++)
        {
            int z = rows[zi - 1], nextZ = rows[zi];

            if (z == nextZ)
                continue;
            Array.Clear(currValid);

            for (int i = 0; i < columns.Length - 1; i++)
            {
                if (Inside(bounds, columns[i], z))
                    i = right;
                int x = columns[i];
                bool skip = false;

                foreach (var (other, prior) in neighbors)

                    if (Inside(prior ? other.Footprint : other.Core, x, z))
                    {
                        skip = true;

                        break;
                    }

                if (skip)
                    continue;

                if (!prevValid[i])
                {
                    prev[i] = Sample(i, z);
                    prevValid[i] = true;
                }

                if (!prevValid[i + 1])
                {
                    prev[i + 1] = Sample(i + 1, z);
                    prevValid[i + 1] = true;
                }

                if (!currValid[i])
                {
                    curr[i] = Sample(i, nextZ);
                    currValid[i] = true;
                }

                if (!currValid[i + 1])
                {
                    curr[i + 1] = Sample(i + 1, nextZ);
                    currValid[i + 1] = true;
                }

                yield return (prev[i], prev[i + 1], curr[i], curr[i + 1]);
            }

            (prev, curr) = (curr, prev);
            (prevValid, currValid) = (currValid, prevValid);
        }
    }

    private bool OnBorder(int x, int z) =>
        ((x == bounds.X || x == bounds.Z) && z >= bounds.Y && z <= bounds.W)
        || ((z == bounds.Y || z == bounds.W) && x >= bounds.X && x <= bounds.Z);

    public bool Contains(fix64 x, fix64 z) =>
        x >= (int)bounds.X - Width
        && x <= (int)bounds.Z + Width
        && z >= (int)bounds.Y - Width
        && z <= (int)bounds.W + Width;

    public fix64 SurfaceY(fix64 x, fix64 z, out f64Vector3 normal, fix64? seabedFloor = null)
    {
        normal = new(0, -1, 0);

        if (!Contains(x, z))
            return seabedFloor ?? sea + 2000;

        var (l, r) = Interval(x, (int)bounds.X, (int)bounds.Z, (int)bounds.Y, (int)bounds.W);
        var (b, t) = Interval(z, (int)bounds.Y, (int)bounds.W, (int)bounds.X, (int)bounds.Z);
        var u = (x - l) / (r - l);
        var v = (z - b) / (t - b);
        var y1 = Height(r, b, seabedFloor);
        var y2 = Height(l, t, seabedFloor);
        bool first = u + v <= 1;
        var y = first ? Height(l, b, seabedFloor) : Height(r, t, seabedFloor);
        var sx = first ? y1 - y : y - y2;
        var sz = first ? y2 - y : y - y1;
        normal = new f64Vector3(sx / (r - l), -1, sz / (t - b)).Normalized;

        return first ? y + sx * u + sz * v : y - sx * (1 - u) - sz * (1 - v);
    }
}
