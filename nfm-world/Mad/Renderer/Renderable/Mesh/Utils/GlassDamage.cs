using NFMWorldLibrary.Rad;

namespace NFMWorld;

/// <summary>
/// Shards a car's window polygons as its damage fraction rises. The shards keep their perimeter
/// vertices anchored to the frame. Visual-only state: the pristine polygons are rebuilt from
/// <see cref="Mesh.OriginalPolys"/> when the car is repaired.
/// </summary>
internal sealed class GlassDamage
{
    private readonly CarVisual _visual;
    private readonly List<Window> _windows = [];

    /// <summary>
    /// Upper bound on <see cref="Mesh.Polys"/> after any shatter stage. Render effects that index
    /// polygons keep arrays this large so a rebuild never reallocates a GPU buffer mid-race.
    /// </summary>
    public int MaxPolyCount { get; }

    public GlassDamage(CarVisual visual)
    {
        _visual = visual;

        var mesh = visual.Mesh;
        var maxPolys = mesh.Polys.Length;

        for (var i = 0; i < mesh.Polys.Length; i++)
        {
            if (mesh.Polys[i].PolyType != PolyType.Glass || mesh.Polys[i].Points.Length < 3)
                continue;

            var source = mesh.OriginalPolys[i];
            var seed = Seed(source, i);

            _windows.Add(
                Window.Create(
                    i,
                    source,
                    mesh.Polys[i].Points,
                    seed
                )
            );

            maxPolys += GlassShatter.MaxPolygonCount(source) - 1;
        }

        MaxPolyCount = maxPolys;
    }

    /// <summary>Applies any newly crossed crack stages. Returns true when the mesh changed.</summary>
    public bool Tick(float damageFraction)
    {
        if (_windows.Count == 0)
            return false;

        var changed = false;

        foreach (var window in _windows)
        {
            var stage = window.StageAt(damageFraction);

            if (stage <= window.Stage)
                continue;

            window.Stage = stage;
            Replace(window, GlassShatter.Build(window.Source, stage, window.Seed));
            changed = true;
        }

        return changed;
    }

    /// <summary>Called after <see cref="MeshDamage.NewCar"/> has restored the pristine polygons.</summary>
    public void ResetAfterRepair()
    {
        foreach (var window in _windows)
        {
            window.Stage = 0;
            window.PointsInMesh = [_visual.Mesh.Polys[window.OriginalIndex].Points];
        }
    }

    private void Replace(Window window, Rad3dPoly[] replacement)
    {
        var polys = _visual.Mesh.Polys;
        var bfase = _visual.Bfase;

        var newPolys = new List<Rad3dPoly>(polys.Length + replacement.Length);
        var newBfase = new List<float>(polys.Length + replacement.Length);
        var inserted = false;

        for (var i = 0; i < polys.Length; i++)
        {
            if (!Contains(window.PointsInMesh, polys[i].Points))
            {
                newPolys.Add(polys[i]);
                newBfase.Add(bfase[i]);

                continue;
            }

            if (inserted)
                continue;

            newPolys.AddRange(replacement);
            newBfase.AddRange(new float[replacement.Length]);
            inserted = true;
        }

        if (!inserted)
        {
            newPolys.AddRange(replacement);
            newBfase.AddRange(new float[replacement.Length]);
        }

        window.PointsInMesh = Array.ConvertAll(replacement, static poly => poly.Points);
        _visual.Mesh.Polys = newPolys.ToArray();
        _visual.Bfase = newBfase.ToArray();
    }

    private static bool Contains(Vector3[][] points, Vector3[] candidate)
    {
        foreach (var entry in points)
        {
            if (ReferenceEquals(entry, candidate))
                return true;
        }

        return false;
    }

    private static int Seed(Rad3dPoly source, int index)
    {
        var hash = new HashCode();
        hash.Add(index);

        foreach (var point in source.Points)
            hash.Add(point);

        return hash.ToHashCode();
    }

    private sealed class Window
    {
        public required int OriginalIndex;
        public required Rad3dPoly Source;
        public required Vector3[][] PointsInMesh;
        public required int Seed;
        public required float CrackAt;
        public required float ShatterAt;
        public required float HeavyAt;
        public required float WreckedAt;
        public int Stage;

        public static Window Create(int index, Rad3dPoly source, Vector3[] points, int seed)
        {
            var rng = new NFMWorldLibrary.Util.Random(seed);

            var crackAt = 0.10f + (float)rng.NextDouble() * 0.22f;
            var shatterAt = MathF.Min(0.90f, crackAt + 0.12f + (float)rng.NextDouble() * 0.12f);
            var heavyAt = MathF.Min(0.97f, shatterAt + 0.10f + (float)rng.NextDouble() * 0.10f);
            var wreckedAt = MathF.Min(0.995f, heavyAt + 0.06f + (float)rng.NextDouble() * 0.06f);

            return new Window
            {
                OriginalIndex = index,
                Source = source,
                PointsInMesh = [points],
                Seed = seed,
                CrackAt = crackAt,
                ShatterAt = shatterAt,
                HeavyAt = heavyAt,
                WreckedAt = wreckedAt
            };
        }

        public int StageAt(float damage)
        {
            if (damage >= WreckedAt)
                return 4;

            if (damage >= HeavyAt)
                return 3;

            if (damage >= ShatterAt)
                return 2;

            return damage >= CrackAt ? 1 : 0;
        }
    }
}
