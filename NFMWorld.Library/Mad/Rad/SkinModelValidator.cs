namespace NFMWorldLibrary.Rad;

/// <summary>
/// Whether a model can be worn as a car's skin art. A skin replaces only looks — its polygons,
/// colours, rims and visual wheel geometry are combined onto another car — so it needs no
/// drivable stats or collision geometry, but everything the renderer builds must be bounded and
/// well formed. The source car keeps its own wheels, boxes, collision and stats, so a skin can
/// never change gameplay.
/// </summary>
public static class SkinModelValidator
{
    public const int MaxPolys = 5_000;
    public const int MaxPoints = 100_000;

    /// <summary>Model and wheel coordinates. A car is a few hundred units across.</summary>
    private const double MaxGeometryMagnitude = 100_000;

    /// <summary>Returns the reason the model cannot be worn as a skin, or null when it can.</summary>
    public static string? Validate(Rad3d rad)
    {
        if (rad.Polys is not { Length: > 0 } polys)
            return "A skin needs at least one polygon.";

        if (polys.Length > MaxPolys)
            return $"A skin cannot have more than {MaxPolys} polygons.";

        var points = 0;

        for (var i = 0; i < polys.Length; i++)
        {
            if (CarModelValidator.ValidatePoly(polys[i]) is { } error)
                return $"Polygon {i + 1} {error}";

            points += polys[i].Points.Length;

            if (points > MaxPoints)
                return $"A skin cannot have more than {MaxPoints} points.";
        }

        if (ValidateRims(rad.Rims, "The skin") is { } rimError)
            return rimError;

        if (rad.Wheels is not { Length: >= 4 } wheels)
            return "A skin needs at least four wheels.";

        for (var i = 0; i < wheels.Length; i++)
        {
            var wheel = wheels[i];

            if (OutOfRange(wheel.Position.X) || OutOfRange(wheel.Position.Y) || OutOfRange(wheel.Position.Z))
                return $"Wheel {i + 1} is positioned outside the model.";
            if (OutOfRange(wheel.Width) || OutOfRange(wheel.Height))
                return $"Wheel {i + 1} has an unusable size.";
            if (!float.IsFinite(wheel.Camber) || !float.IsFinite(wheel.Toe))
                return $"Wheel {i + 1} has unusable alignment angles.";
            if (ValidateRims(wheel.Rims, $"Wheel {i + 1}") is { } wheelRimError)
                return wheelRimError;

            if (wheel.Polys is { Length: > 0 } wheelPolys)
            {
                if (wheelPolys.Length > MaxPolys)
                    return $"Wheel {i + 1} cannot have more than {MaxPolys} polygons.";

                var wheelPoints = 0;

                for (var j = 0; j < wheelPolys.Length; j++)
                {
                    if (CarModelValidator.ValidatePoly(wheelPolys[j]) is { } wheelError)
                        return $"Wheel {i + 1} polygon {j + 1} {wheelError}";

                    wheelPoints += wheelPolys[j].Points.Length;

                    if (wheelPoints > MaxPoints)
                        return $"Wheel {i + 1} cannot have more than {MaxPoints} points.";
                }
            }
        }

        return null;
    }

    private static string? ValidateRims(Rad3dRimsDef? rims, string owner)
    {
        if (rims is not { } def)
            return null;

        return !float.IsFinite(def.Size)
               || !float.IsFinite(def.Depth)
               || Math.Abs(def.Size) > MaxGeometryMagnitude
               || Math.Abs(def.Depth) > MaxGeometryMagnitude
            ? $"{owner} has unusable rim dimensions."
            : null;
    }

    private static bool OutOfRange(fix64 value)
        => Math.Abs((double)value) > MaxGeometryMagnitude;
}
