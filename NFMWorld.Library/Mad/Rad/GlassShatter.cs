using System.Collections.Immutable;
using NFMWorldLibrary.Util;

namespace NFMWorldLibrary.Rad;

/// <summary>
/// Breaks a car window as its health drops. The first stage cracks the intact pane; later stages
/// replace it with jagged fragments that stay attached along the window perimeter, leaving the
/// centre open. Pure geometry, rebuilt from the pristine polygon on repair.
/// </summary>
public static class GlassShatter
{
    public const int LastStage = 4;

    /// <summary>Upper bound on the polygons this window can become at any stage.</summary>
    public static int MaxPolygonCount(Rad3dPoly source)
    {
        if (source.Points.Length < 3)
            return 1;

        var cracks = 1 + source.Triangles.Length;
        var fragments = EdgeFragmentCount(source);

        // +1 because the last stage can also keep the pane if the source is too degenerate to shatter.
        return Math.Max(cracks, fragments + 1);
    }

    public static Rad3dPoly[] Build(Rad3dPoly source, int stage, int seed)
    {
        if (stage <= 0 || source.Points.Length < 3)
            return [source.SafeClone()];

        return stage == 1
            ? BuildCracks(source, seed)
            : BuildEdgeFragments(source, stage, seed);
    }

    private static Rad3dPoly[] BuildCracks(Rad3dPoly source, int seed)
    {
        var result = new List<Rad3dPoly> { source.SafeClone() };

        if (source.Triangles.Length < 3)
            return result.ToArray();

        var rng = new URandom(seed);

        for (var i = 0; i < source.Triangles.Length; i += 3)
        {
            var triangle = i / 3;

            if (Share(seed, triangle) > 0.35f)
                continue;

            var i0 = (int)source.Triangles[i];
            var i1 = (int)source.Triangles[i + 1];
            var i2 = (int)source.Triangles[i + 2];

            if ((uint)i0 >= (uint)source.Points.Length
                || (uint)i1 >= (uint)source.Points.Length
                || (uint)i2 >= (uint)source.Points.Length)
                continue;

            var a = source.Points[i0];
            var b = source.Points[i1];
            var c = source.Points[i2];

            var wa = 0.3333f + (float)(rng.NextDouble() - 0.5) * 0.24f;
            var wb = 0.3333f + (float)(rng.NextDouble() - 0.5) * 0.24f;
            var hub = a * wa + b * wb + c * (1f - wa - wb);

            AddLine(result, source, hub, a);
            AddLine(result, source, hub, b);
            AddLine(result, source, hub, c);
        }

        return result.ToArray();
    }

    private static Rad3dPoly[] BuildEdgeFragments(Rad3dPoly source, int stage, int seed)
    {
        var factor = stage switch
        {
            2 => 0.70f,
            3 => 0.50f,
            _ => 0.30f
        };
        var drop = stage switch
        {
            2 => 0f,
            3 => 0.08f,
            _ => 0.16f
        };

        var perimeter = Perimeter(source);

        if (perimeter <= 0f)
            return [source.SafeClone()];

        var segmentLength = Math.Clamp(perimeter / 14f, 6f, 24f);
        var centroid = source.Centroid;
        var normal = source.Normal;

        if (normal.LengthSquared() < 0.000001f)
            normal = Vector3.UnitY;
        else
            normal = Vector3.Normalize(normal);

        var rng = new URandom(seed);
        var dropRng = new URandom(seed ^ 0x51ED270B);
        var fragments = new List<Rad3dPoly>(source.Points.Length * 3);

        for (var i = 0; i < source.Points.Length; i++)
        {
            var a = source.Points[i];
            var b = source.Points[(i + 1) % source.Points.Length];
            var length = Vector3.Distance(a, b);

            if (length <= 0.001f)
                continue;

            var baseStep = segmentLength / length;
            var t = 0f;

            while (t < 1f - 0.0001f)
            {
                // Uneven split points: some teeth are wide, some are narrow splinters.
                var step = baseStep * (0.55f + (float)rng.NextDouble() * 1.0f);
                var end = Math.Min(1f, t + step);

                if (end - t < 0.0001f)
                    break;

                var p0 = Vector3.Lerp(a, b, t);
                var p1 = Vector3.Lerp(a, b, end);
                t = end;

                var edgePoint = Vector3.Lerp(p0, p1, 0.25f + (float)rng.NextDouble() * 0.5f);
                var inward = centroid - edgePoint;

                if (inward.LengthSquared() < 0.0001f)
                    continue;

                var side = Vector3.Cross(normal, inward);
                if (side.LengthSquared() > 0.000001f)
                    side = Vector3.Normalize(side);

                var sideways = ((float)rng.NextDouble() - 0.5f) * 0.5f;
                var direction = Vector3.Normalize(inward + side * (inward.Length() * sideways));
                var depth = Math.Clamp(factor * (0.35f + (float)rng.NextDouble() * 1.1f), 0.15f, 0.85f);
                var tip = edgePoint + direction * (inward.Length() * depth);

                // Drop after the layout RNG is consumed, so later fragments keep their positions.
                if (drop > 0f && dropRng.NextDouble() < drop)
                    continue;

                if (Vector3.Cross(p1 - p0, tip - p0).LengthSquared() < 0.0001f)
                    continue;

                fragments.Add(
                    new Rad3dPoly(
                        source.Color,
                        source.ColNum,
                        source.PolyType,
                        LineType.Flat,
                        source.DecalOffset,
                        [p0, p1, tip],
                        Triangles: null,
                        Centroid: (p0 + p1 + tip) / 3f,
                        Normal: source.Normal
                    ) { Shade = source.Shade, ShadeEdges = PolyShading.Edges(source.Points) }
                );
            }
        }

        return fragments.Count >= 3 ? fragments.ToArray() : [source.SafeClone()];
    }

    private static void AddLine(List<Rad3dPoly> result, Rad3dPoly source, Vector3 a, Vector3 b)
    {
        if (Vector3.DistanceSquared(a, b) < 0.01f)
            return;

        result.Add(
            new Rad3dPoly(
                source.Color,
                source.ColNum,
                source.PolyType,
                LineType.Flat,
                source.DecalOffset,
                [a, b],
                ImmutableArray<uint>.Empty,
                (a + b) * 0.5f,
                source.Normal
            )
        );
    }

    private static int EdgeFragmentCount(Rad3dPoly source)
    {
        var perimeter = Perimeter(source);

        if (perimeter <= 0f)
            return 1;

        var segmentLength = Math.Clamp(perimeter / 14f, 6f, 24f);
        var count = 0;

        for (var i = 0; i < source.Points.Length; i++)
        {
            var length = Vector3.Distance(source.Points[i], source.Points[(i + 1) % source.Points.Length]);

            if (length <= 0.001f)
                continue;

            var baseCount = Math.Max(1, (int)MathF.Ceiling(length / segmentLength));

            // Steps can be as short as 0.55× the nominal segment, so allow up to ~2× the count.
            count += 2 * baseCount + 1;
        }

        return Math.Max(1, count);
    }

    private static float Perimeter(Rad3dPoly source)
    {
        var perimeter = 0f;

        for (var i = 0; i < source.Points.Length; i++)
            perimeter += Vector3.Distance(source.Points[i], source.Points[(i + 1) % source.Points.Length]);

        return perimeter;
    }

    /// <summary>Stable 0..1 share per (window seed, triangle), so higher stages keep earlier cracks.</summary>
    private static float Share(int seed, int triangle)
    {
        var hash = (uint)(seed * 0x9E3779B1) ^ (uint)(triangle * 0x85EBCA77);
        hash ^= hash >> 16;
        hash *= 0x7FEB352D;
        hash ^= hash >> 15;

        return (hash & 0xFFFFFF) / (float)0x1000000;
    }
}
