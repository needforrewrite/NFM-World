using System.Globalization;
using NFMWorldLibrary.Collision;
using NFMWorldLibrary.FixedMath;
using Vector4 = System.Numerics.Vector4;

namespace NFMWorldLibrary;

public enum TerrainBrush
{
    Raise,
    Lower,
    Smooth,
    Flatten,
    Lake,
    Sand,
    Ground,
    Reset
}

public sealed class StageTerrain
{
    public const int Cell = 500;
    private const int MaxPoints = 131072;
    private const int ChunkShift = 5;
    private const int ChunkDim = 128;
    private const int PointOffset = 2048;
    private readonly Dictionary<(int X, int Z), int> _points = [];
    private readonly int[] _chunkCounts = new int[ChunkDim * ChunkDim];
    public int Count => _points.Count;
    public IEnumerable<(int X, int Z)> Nodes => _points.Keys;
    public int Revision { get; private set; }

    private static int Chunk(int coordinate) => (coordinate + PointOffset) >> ChunkShift;

    private int ChunkCount(int x, int z)
    {
        int cx = Chunk(x), cz = Chunk(z);

        return (uint)cx < ChunkDim && (uint)cz < ChunkDim ? _chunkCounts[cx * ChunkDim + cz] : 0;
    }

    private bool EmptyAround(int i, int j) =>
        ChunkCount(i, j) == 0
        && ChunkCount(i + 1, j) == 0
        && ChunkCount(i, j + 1) == 0
        && ChunkCount(i + 1, j + 1) == 0;

    public int Height(int x, int z) => _points.GetValueOrDefault((x, z));

    private int RawHeight(int x, int z) => _points.GetValueOrDefault((x, z));

    public StageTerrain Clone()
    {
        var clone = new StageTerrain { Revision = Revision };
        foreach (var (key, height) in _points)
            clone._points[key] = height;
        Array.Copy(_chunkCounts, clone._chunkCounts, _chunkCounts.Length);

        return clone;
    }

    private void Set(int x, int z, int height)
    {
        if (x is < -2000 or > 2000 || z is < -2000 or > 2000)
            throw new ArgumentOutOfRangeException(nameof(x), "Terrain is outside the stage range.");
        height = Math.Clamp(height, -32000, 32000);

        if (height == 0)
        {
            if (_points.Remove((x, z)))
            {
                _chunkCounts[Chunk(x) * ChunkDim + Chunk(z)]--;
                Revision++;
            }
        }
        else
        {
            if (_points.TryGetValue((x, z), out var existing))
            {
                if (existing == height)
                    return;
            }
            else if (_points.Count >= MaxPoints)
                throw new InvalidDataException($"Terrain exceeds {MaxPoints} edited points.");

            if (existing == 0)
                _chunkCounts[Chunk(x) * ChunkDim + Chunk(z)]++;
            _points[(x, z)] = height;
            Revision++;
        }
    }

    public int[] Snapshot()
    {
        if (_points.Count == 0)
            return [];
        var data = new int[_points.Count * 3];
        int i = 0;

        foreach (var (key, height) in _points)
        {
            data[i++] = key.X;
            data[i++] = key.Z;
            data[i++] = height;
        }

        return data;
    }

    public int[] Pack()
    {
        if (_points.Count == 0)
            return [];
        var keys = new (int X, int Z)[_points.Count];
        var k = 0;
        foreach (var key in _points.Keys)
            keys[k++] = key;
        Array.Sort(keys, static (a, b) => a.Z != b.Z ? a.Z.CompareTo(b.Z) : a.X.CompareTo(b.X));
        var data = new int[keys.Length * 3];

        for (int i = 0; i < keys.Length; i++)
        {
            var (x, z) = keys[i];
            data[i * 3] = x;
            data[i * 3 + 1] = z;
            data[i * 3 + 2] = _points[(x, z)];
        }

        return data;
    }

    public static StageTerrain Unpack(int[]? data)
    {
        var terrain = new StageTerrain();

        if (data == null)
            return terrain;

        if (data.Length % 3 != 0 || data.Length > MaxPoints * 3)
            throw new InvalidDataException("Invalid terrain data.");
        for (int i = 0; i < data.Length; i += 3)
            terrain.Set(data[i], data[i + 1], data[i + 2]);

        return terrain;
    }

    internal void ReadRow(string line)
    {
        var fields = line[(line.IndexOf('(') + 1)..line.IndexOf(')')].Split(',');

        if (fields.Length < 3 || fields.Length > 4003)
            throw new FormatException("Expected terrain(column,row,height,...)");
        int Read(int i) => int.Parse(fields[i], CultureInfo.InvariantCulture);
        int x = Read(0), z = Read(1);
        for (int i = 2; i < fields.Length; i++)
            Set(x + i - 2, z, Read(i));
    }

    public void Write(TextWriter writer, string directive = "terrain")
    {
        var data = Pack();

        for (int i = 0; i < data.Length;)
        {
            int x = data[i], z = data[i + 1];
            writer.Write($"{directive}({x},{z}");

            while (i < data.Length && data[i] == x && data[i + 1] == z)
            {
                writer.Write($",{data[i + 2]}");
                i += 3;
                x++;
            }

            writer.WriteLine(")");
        }
    }

    public bool Sculpt(
        TerrainBrush brush,
        float x,
        float z,
        int radius,
        int strength,
        int target,
        Func<float, float, float>? surface = null
    )
    {
        radius = Math.Clamp(radius, Cell, 12000);
        strength = Math.Clamp(strength, 1, 2000);
        var changes = new List<(int X, int Z, int Height)>();
        int Elevation(int i, int j) => surface == null ? Height(i, j)
            : (int)MathF.Round(250 - surface(i * Cell, j * Cell));

        for (int j = Math.Max(-2000, (int)MathF.Floor((z - radius) / Cell)); j <= Math.Min(2000, (z + radius) / Cell); j++)

        for (int i = Math.Max(-2000, (int)MathF.Floor((x - radius) / Cell)); i <= Math.Min(2000, (x + radius) / Cell); i++)
        {
            float dx = i * Cell - x, dz = j * Cell - z;
            var t = 1 - MathF.Sqrt(dx * dx + dz * dz) / radius;

            if (t <= 0)
                continue;
            var weight = t * t * (3 - 2 * t);
            int stored = Height(i, j);
            int h = brush is TerrainBrush.Raise or TerrainBrush.Lower ? stored : Elevation(i, j);
            int goal = brush switch
            {
                TerrainBrush.Raise => h + strength,
                TerrainBrush.Lower => h - strength,
                TerrainBrush.Smooth => (Elevation(i - 1, j) + Elevation(i + 1, j) + Elevation(i, j - 1) + Elevation(i, j + 1)) / 4,
                TerrainBrush.Lake => Math.Min(h, target),
                TerrainBrush.Sand => 100,
                TerrainBrush.Ground => -100,
                TerrainBrush.Reset => 0,
                _ => target
            };
            var step = brush == TerrainBrush.Lake ? goal - h : Math.Clamp(goal - h, -strength, strength);
            int next = Math.Clamp(stored + (int)MathF.Round(weight * step), -32000, 32000);
            if (next != stored)
                changes.Add((i, j, next));
        }

        if (_points.Count + changes.Count(c => c.Height != 0 && Height(c.X, c.Z) == 0) > MaxPoints)
            return false;
        foreach (var change in changes)
            Set(change.X, change.Z, change.Height);

        return changes.Count > 0;
    }

    internal fix64 SurfaceYWithoutNormal(fix64 x, fix64 z)
    {
        int i = (int)fix64.Floor(x / Cell), j = (int)fix64.Floor(z / Cell);

        if (EmptyAround(i, j))
            return 250;
        fix64 u = x - i * Cell, v = z - j * Cell;
        int a = RawHeight(i, j), b = RawHeight(i + 1, j), c = RawHeight(i, j + 1), d = RawHeight(i + 1, j + 1);
        bool first = u + v <= Cell;

        if (first)
        {
            fix64 dx = (fix64)(b - a) / Cell, dz = (fix64)(c - a) / Cell;

            return 250 - a - dx * u - dz * v;
        }
        else
        {
            fix64 dx = (fix64)(d - c) / Cell, dz = (fix64)(d - b) / Cell;

            return 250 - d + dx * (Cell - u) + dz * (Cell - v);
        }
    }

    public fix64 SurfaceY(fix64 x, fix64 z, out f64Vector3 normal)
    {
        int i = (int)fix64.Floor(x / Cell), j = (int)fix64.Floor(z / Cell);

        if (EmptyAround(i, j))
        {
            normal = new f64Vector3(0, -1, 0);

            return 250;
        }

        fix64 u = x - i * Cell, v = z - j * Cell;
        int a = RawHeight(i, j), b = RawHeight(i + 1, j), c = RawHeight(i, j + 1), d = RawHeight(i + 1, j + 1);

        if (a == b && b == c && c == d)
        {
            normal = new f64Vector3(0, -1, 0);

            return 250 - a;
        }

        bool first = u + v <= Cell;
        fix64 dx = (fix64)(first ? b - a : d - c) / Cell;
        fix64 dz = (fix64)(first ? c - a : d - b) / Cell;
        var n = new f64Vector3(-dx, -1, -dz);
        normal = n / n.Length();

        return first ? 250 - a - dx * u - dz * v : 250 - d + dx * (Cell - u) + dz * (Cell - v);
    }

    public float SurfaceY(float x, float z)
    {
        int i = (int)MathF.Floor(x / Cell), j = (int)MathF.Floor(z / Cell);

        if (EmptyAround(i, j))
            return 250f;
        float u = x - i * Cell, v = z - j * Cell;
        int a = RawHeight(i, j), b = RawHeight(i + 1, j), c = RawHeight(i, j + 1), d = RawHeight(i + 1, j + 1);

        if (u + v <= Cell)
            return 250 - a - (b - a) * (u / Cell) - (c - a) * (v / Cell);

        return 250 - d + (d - c) * ((Cell - u) / Cell) + (d - b) * ((Cell - v) / Cell);
    }

    public byte PaintAlpha(Vector3 point, int original = 128)
    {
        float weight = Math.Clamp((250 - SurfaceY(point.X, point.Z)) / 100, -1, 1);
        float target = weight < 0 ? 0 : 255;

        return (byte)MathF.Round(original + (target - original) * Math.Abs(weight));
    }

    // Unedited runs share a single flat quad. Each changed cell uses the same diagonal as SurfaceY.
    public IEnumerable<(Vector3 A, Vector3 B, Vector3 C, Vector3 D)> Quads(Vector4 bounds, StageTerrain? paint = null)
    {
        if (bounds == default)
            bounds = new Vector4(-1000000, -1000000, 1000000, 1000000);
        var rows = new SortedDictionary<int, SortedSet<int>>();

        foreach (var (x, z) in paint == null ? Nodes : Nodes.Concat(paint.Nodes))

            for (int j = z - 1; j <= z; j++)

            for (int i = x - 1; i <= x; i++)
            {
                if (i * Cell >= bounds.Z
                    || (i + 1) * Cell <= bounds.X
                    || j * Cell >= bounds.W
                    || (j + 1) * Cell <= bounds.Y)
                    continue;
                if (!rows.TryGetValue(j, out var row))
                    rows[j] = row = [];
                row.Add(i);
            }

        static (Vector3, Vector3, Vector3, Vector3) Flat(float x, float z, float r, float t)
            => (new(x, 250, z), new(r, 250, z), new(x, 250, t), new(r, 250, t));

        Vector3 Point(int i, int j) => new(i * Cell, 250 - Height(i, j), j * Cell);
        float bottom = bounds.Y;

        foreach (var (j, row) in rows)
        {
            if (j * Cell > bottom)
                yield return Flat(bounds.X, bottom, bounds.Z, j * Cell);
            float left = bounds.X;

            foreach (var i in row)
            {
                if (i * Cell > left)
                    yield return Flat(left, j * Cell, i * Cell, (j + 1) * Cell);

                yield return (Point(i, j), Point(i + 1, j), Point(i, j + 1), Point(i + 1, j + 1));
                left = (i + 1) * Cell;
            }

            bottom = (j + 1) * Cell;

            if (left < bounds.Z)
                yield return Flat(left, j * Cell, bounds.Z, bottom);
        }

        if (bottom < bounds.W)
            yield return Flat(bounds.X, bottom, bounds.Z, bounds.W);
    }

    public bool Raycast(
        Vector3 origin,
        Vector3 direction,
        Vector4 bounds,
        out Vector3 hit,
        Func<float, float, float>? surface = null,
        int? waterY = null
    )
    {
        hit = default;
        bool InBounds(Vector3 p) => bounds == default
                                    || (p.X >= bounds.X && p.X <= bounds.Z && p.Z >= bounds.Y && p.Z <= bounds.W);

        bool pickWater = waterY is { } level
                         && origin.Y < level
                         && direction.Y > 0
                         && InBounds(origin + direction * ((level - origin.Y) / direction.Y));

        float Depth(float t)
        {
            var p = origin + direction * t;
            float ground = surface?.Invoke(p.X, p.Z) ?? SurfaceY(p.X, p.Z);

            return p.Y - (pickWater ? Math.Min(ground, waterY.GetValueOrDefault()) : ground);
        }

        float start = 0, end = 1000000;

        if (MathF.Abs(direction.Y) > 0.00001f)
        {
            float limit = surface == null ? 32250 : 32250 + Math.Max(0, (waterY ?? 600) - 250) + 1000;
            float a = (-31750 - origin.Y) / direction.Y, b = (limit - origin.Y) / direction.Y;
            start = MathF.Max(0, MathF.Min(a, b));
            end = MathF.Min(end, MathF.Max(a, b));
        }

        float last = Depth(start);

        for (float t = start; t < end;)
        {
            var p = origin + direction * t;

            static float Next(float coord, float dir)
            {
                if (Math.Abs(dir) < 0.000001f)
                    return float.PositiveInfinity;
                var cell = dir > 0 ? MathF.Floor(coord / Cell) + 1 : MathF.Ceiling(coord / Cell) - 1;

                return (cell * Cell - coord) / dir;
            }

            float step = MathF.Min(Next(p.X, direction.X), Next(p.Z, direction.Z));
            step = MathF.Min(step, Next(p.X + p.Z, direction.X + direction.Z));
            float next = MathF.Min(end, t + MathF.Max(0.125f, step));
            float depth = Depth(next);

            if (last <= 0 && depth >= 0 && depth > last)
            {
                float at = t + (next - t) * (-last / (depth - last));

                if (surface != null || pickWater)
                {
                    float lo = t, hi = next;

                    for (int i = 0; i < 22 && hi - lo > 0.05f; i++)
                    {
                        float delta = Depth(at);

                        if (MathF.Abs(delta) < 0.01f)
                            break;
                        if (delta < 0)
                            lo = at;
                        else
                            hi = at;
                        at = (lo + hi) / 2;
                    }
                }

                hit = origin + direction * at;

                if (InBounds(hit))
                    return true;
            }

            t = next;
            last = depth;
        }

        return false;
    }

    public static bool Submerged(f64Vector3 center, f64Euler rotation, f64Vector3 low, f64Vector3 high, fix64 waterY)
    {
        var half = (high - low) / (fix64)2;
        var middle = PlacedSurface.Tilt((low + high) / (fix64)2, rotation);
        var extent = fix64.Abs(PlacedSurface.Tilt(new(half.X, 0, 0), rotation).Y)
                     + fix64.Abs(PlacedSurface.Tilt(new(0, half.Y, 0), rotation).Y)
                     + fix64.Abs(PlacedSurface.Tilt(new(0, 0, half.Z), rotation).Y);

        return extent > 0 && center.Y + middle.Y - extent / 2 >= waterY;
    }
}
