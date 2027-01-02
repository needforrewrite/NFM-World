using System.Collections.Immutable;
using NFMWorldLibrary.Rad;

namespace NFMWorld;

/// <summary>
/// Shards a car's window polygons as its damage fraction rises. A hidden outline polygon follows the
/// body deformation, so rebuilt shards stay attached to the deforming window frame. Visual-only state:
/// the pristine polygons are rebuilt from <see cref="Mesh.OriginalPolys"/> when the car is repaired.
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

            maxPolys += GlassShatter.MaxPolygonCount(source);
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
            window.TrackerPoints ??= window.PointsInMesh[0];

            var output = GlassShatter.Build(CurrentSource(window), stage, window.Seed);
            var hasTracker = stage >= 2;

            // The stage-1 pane becomes the outline carrier; from stage 2 it is replaced by a hidden
            // tracker so the same point array is never deformed twice in one hit.
            if (stage == 1 && output.Length > 0)
                window.TrackerPoints = output[0].Points;

            var replacement = new Rad3dPoly[output.Length + (hasTracker ? 1 : 0)];
            output.CopyTo(replacement, 0);

            if (hasTracker)
                replacement[^1] = TrackerPoly(window);

            Replace(window, replacement);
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
            window.TrackerPoints = null;
            window.PointsInMesh = [_visual.Mesh.Polys[window.OriginalIndex].Points];
        }
    }

    private static Rad3dPoly CurrentSource(Window window)
    {
        var points = window.TrackerPoints!;
        var centroid = Vector3.Zero;

        foreach (var point in points)
            centroid += point;

        centroid /= points.Length;

        return new Rad3dPoly(
            window.Source.Color,
            window.Source.ColNum,
            window.Source.PolyType,
            window.Source.LineType,
            window.Source.DecalOffset,
            points,
            window.Source.Triangles,
            centroid,
            window.Source.Normal,
            BlinkOn: window.Source.BlinkOn,
            BlinkOff: window.Source.BlinkOff,
            BlinkPhase: window.Source.BlinkPhase,
            BlinkOn2: window.Source.BlinkOn2,
            BlinkOff2: window.Source.BlinkOff2
        ) { Shade = window.Source.Shade };
    }

    // Invisible polygon that carries the window outline through body deformation. No triangles and
    // no LineType means nothing renders, but MeshDamage still moves its points with the body.
    private static Rad3dPoly TrackerPoly(Window window) => new(
        window.Source.Color,
        window.Source.ColNum,
        PolyType.Glass,
        null,
        window.Source.DecalOffset,
        window.TrackerPoints!,
        ImmutableArray<uint>.Empty,
        window.Source.Centroid,
        window.Source.Normal
    );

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
        _visual.Mesh.Polys = [.. newPolys];
        _visual.Bfase = [.. newBfase];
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
        public Vector3[]? TrackerPoints;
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
