using Vector4 = System.Numerics.Vector4;

namespace NFMWorldLibrary.Rad;

/// <summary>How a polygon turns its angle to the light into brightness, as NFMM's Plane does.</summary>
public enum PolyShade : byte
{
    /// <summary>Not known, as in every packaged model; <see cref="PolyShading.Resolve"/> infers it.</summary>
    Unspecified,

    /// <summary>Outlined models, <c>noOutline</c> polygons and <c>newstone</c> trees.</summary>
    Plain,

    /// <summary><c>stonecold</c> models: darker, and darkest from below.</summary>
    Stone,

    // The rest only apply in stonecold models.
    /// <summary><c>gr(-7)</c>: not darkened from below.</summary>
    StoneTwoSided,

    /// <summary><c>gr(-8)</c>, <c>gr(-14)</c>, <c>gr(-15)</c>.</summary>
    Marking,

    /// <summary><c>gr(-4)</c>.</summary>
    Gr4,

    /// <summary><c>gr(-5)</c>.</summary>
    Gr5,

    /// <summary><c>gr(-6)</c>.</summary>
    Gr6,

    /// <summary><c>gr(-9)</c>.</summary>
    Gr9,

    /// <summary><c>gr(-11)</c>: checkpoint text.</summary>
    Gr11,

    /// <summary>Custom wheels, fixed so they do not flicker as they spin.</summary>
    WheelTread,
    WheelFace
}

public static class PolyShading
{
    // Matches PolygonShade in Mad.fxh.
    private const float Plain = 0, Stone = 1, TwoSided = 2, Unshadowed = 3;

    public static PolyShade Resolve(in Rad3dPoly poly, bool outlinedModel)
    {
        // c(g) has to blend into the ground around it, which is not shaded.
        if (poly.PolyType == PolyType.CGround)
            return PolyShade.Plain;
        if (poly.Shade != PolyShade.Unspecified)
            return poly.Shade;

        return outlinedModel && poly.LineType != LineType.Colored ? PolyShade.Plain : PolyShade.Stone;
    }

    /// <summary>The shader's inputs: two edges of the shading triangle, then the mode and fixed brightness (0: none).</summary>
    public static (Vector4 Edge0, Vector4 Edge1) Encode(in Rad3dPoly poly)
    {
        var (mode, brightness) = poly.Shade switch
        {
            PolyShade.Stone => (Stone, 0f),
            PolyShade.StoneTwoSided => (TwoSided, 0f),
            PolyShade.Marking => (TwoSided, 1f),
            PolyShade.Gr4 => (Stone, 0.74f),
            PolyShade.Gr5 => (TwoSided, 0.55f),
            PolyShade.Gr6 => (TwoSided, 0.62f),
            PolyShade.Gr9 => (Stone, 0.7f),
            PolyShade.Gr11 => (TwoSided, 0.67f),
            PolyShade.WheelTread => (Plain, 0.85f),
            PolyShade.WheelFace => (Unshadowed, 0.6f),
            _ => (Plain, 0f)
        };
        var (first, second) = poly.ShadeEdges ?? Edges(poly.Points);

        return (new Vector4(first, mode), new Vector4(second, brightness));
    }

    /// <summary>
    /// NFMM shades from the first three vertices only. When two of those coincide, the largest
    /// well-shaped run of three vertices is used instead; zero edges shade fully bright.
    /// </summary>
    public static (Vector3 First, Vector3 Second) Edges(ReadOnlySpan<Vector3> points)
    {
        if (points.Length < 3)
            return default;

        if (points[0] != points[1] && points[1] != points[2] && points[0] != points[2])
            return (points[1] - points[0], points[2] - points[0]);

        const float minimumEdgeSquared = 9;
        (Vector3, Vector3) best = default;
        var bestArea = 0f;

        for (var i = 1; i < points.Length; i++)
        {
            var first = points[(i + 1) % points.Length] - points[i];
            var second = points[(i + 2) % points.Length] - points[i];
            var area = Vector3.Cross(first, second).LengthSquared();

            if (area <= bestArea
                || first.LengthSquared() < minimumEdgeSquared
                || second.LengthSquared() < minimumEdgeSquared
                || (second - first).LengthSquared() < minimumEdgeSquared)
                continue;
            best = (first, second);
            bestArea = area;
        }

        return best;
    }

    /// <summary>A custom wheel's quads facing away from the axle are tread, everything else is its face.</summary>
    public static PolyShade Wheel(ReadOnlySpan<Vector3> points)
    {
        if (points.Length != 4)
            return PolyShade.WheelFace;
        var normal = Vector3.Cross(points[1] - points[0], points[2] - points[0]);

        return normal.X * normal.X < 0.5f * normal.LengthSquared() ? PolyShade.WheelTread : PolyShade.WheelFace;
    }
}
