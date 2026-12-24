namespace NFMWorldLibrary.Rad;

/// <summary>
/// Whether a model can be fitted onto another car as wheel art: its first custom wheel mesh,
/// preferring a right-side one, else its body polygons.
/// </summary>
public static class WheelModelValidator
{
    public const int MaxPolys = 2_000;
    public const int MaxPoints = 20_000;

    /// <summary>The wheel whose custom mesh is the art, or null when the body polygons are.</summary>
    public static Rad3dWheelDef? CustomWheel(Rad3d rad)
    {
        Rad3dWheelDef? found = null;

        foreach (var wheel in rad.Wheels ?? [])
        {
            if (wheel.Polys is not { Length: > 0 })
                continue;

            if (wheel.Position.X > 0)
                return wheel;

            found ??= wheel;
        }

        return found;
    }

    public static string? Validate(Rad3d rad)
    {
        var polys = CustomWheel(rad)?.Polys ?? rad.Polys;

        if (polys is not { Length: > 0 })
            return "A wheel needs a custom wheel mesh or polygons.";
        if (polys.Length > MaxPolys)
            return $"A wheel cannot have more than {MaxPolys} polygons.";

        var points = 0;
        var min = new Vector3(float.MaxValue);
        var max = new Vector3(float.MinValue);

        for (var i = 0; i < polys.Length; i++)
        {
            if (CarModelValidator.ValidatePoly(polys[i]) is { } error)
                return $"Polygon {i + 1} {error}";

            points += polys[i].Points.Length;

            if (points > MaxPoints)
                return $"A wheel cannot have more than {MaxPoints} points.";

            foreach (var point in polys[i].Points)
            {
                min = Vector3.Min(min, point);
                max = Vector3.Max(max, point);
            }
        }

        // Y and one horizontal axis span the disc, whichever way the axle points.
        var size = max - min;

        return size.Y <= 0 && Math.Max(size.X, size.Z) <= 0 ? "The wheel has no size." : null;
    }
}
