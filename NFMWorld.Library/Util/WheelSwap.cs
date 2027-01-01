using NFMWorldLibrary.Content;
using NFMWorldLibrary.Rad;
using NFMWorldLibrary.Radpack;

namespace NFMWorldLibrary.Util;

/// <summary>Draws an archive wheel asset in place of a car's wheel meshes. Purely visual.</summary>
public static class WheelSwap
{
    // Extents of the generated tyre, per unit of wheel width and height (see WheelMeshBuilder).
    private const float HalfThicknessPerWidth = 0.4f;
    private const float RadiusPerHeight = 1.3f;

    /// <summary>Centred on the origin, axle along X, outer face towards +X.</summary>
    private sealed record Art(Rad3dPoly[] Polys, float HalfThickness, float Radius);

    private static readonly Dictionary<string, Art?> Decoded = new();
    private static readonly Dictionary<(string Id, float Width, float Height), Rad3dPoly[]> Fitted = new();
    private static readonly Lock Gate = new();

    /// <summary>
    /// Replaces the wheel meshes of <paramref name="rad"/> with a cached wheel asset, or does nothing
    /// when it is not available. <see cref="CarWheels.Apply"/> restores the stock wheels, so this runs after it.
    /// </summary>
    public static void Apply(Rad3d rad, string? wheelAsset, IReadOnlyList<Color3?>? colors = null)
    {
        if (wheelAsset is null || !RadpackReader.IsArchiveId(wheelAsset))
            return;

        var id = RadpackReader.Identity(wheelAsset);

        lock (Gate)
        {
            if (Load(id) is not { } art)
                return;

            CarWheels.Stock(rad);
            var paint = CarPaint.NormalizeColors(colors, bodyPaint: false);
            var wheels = rad.RenderWheels
                .Select(wheel => wheel with { Polys = Paint(Fit(id, art, (float)wheel.Width, (float)wheel.Height), paint) })
                .ToArray();
            if (rad.SkinWheels is not null)
                rad.SkinWheels = wheels;
            else
                rad.Wheels = wheels;
        }
    }

    /// <summary>Supplies a wheel that was downloaded without the content cache.</summary>
    public static bool Preload(string wheelAsset, Rad3d wheel)
    {
        if (WheelModelValidator.Validate(wheel) is not null)
            return false;

        lock (Gate)
            Decoded[RadpackReader.Identity(wheelAsset)] = Canonicalize(wheel);

        return true;
    }

    private static Art? Load(string id)
    {
        if (Decoded.TryGetValue(id, out var cached))
            return cached;

        // Not remembered as missing: it may be downloaded later.
        if (!ContentCache.IsPrepared(id))
            return null;

        if (RadpackReader.TryRead(id, RadpackType.Wheel, out var error) is not RadpackRad3d asset)
        {
            Logging.Warning($"Could not read wheel '{id}': {error}");

            return null;
        }

        if (WheelModelValidator.Validate(asset.Rad) is { } invalid)
        {
            Logging.Warning($"Unusable wheel '{id}': {invalid}");

            return Decoded[id] = null;
        }

        return Decoded[id] = Canonicalize(asset.Rad);
    }

    private static Art Canonicalize(Rad3d rad)
    {
        var custom = WheelModelValidator.CustomWheel(rad);
        var polys = custom?.Polys ?? rad.Polys;
        var min = new Vector3(float.MaxValue);
        var max = new Vector3(float.MinValue);

        foreach (var poly in polys)

        foreach (var point in poly.Points)
        {
            min = Vector3.Min(min, point);
            max = Vector3.Max(max, point);
        }

        var center = (min + max) / 2;
        var half = (max - min) / 2;

        // A custom mesh already has its axle along X; body polygons use the thinnest horizontal axis.
        var turn = custom is null && half.Z < half.X;
        var mirror = custom is { } wheel && wheel.Position.X <= 0 && wheel.Width > 0;

        var canonical = Transform(
            polys,
            point =>
            {
                var p = point - center;
                if (turn)
                    p = new Vector3(p.Z, p.Y, -p.X);

                return mirror ? p with { X = -p.X } : p;
            }
        );

        return new Art(canonical, turn ? half.Z : half.X, Math.Max(half.Y, turn ? half.X : half.Z));
    }

    private static Rad3dPoly[] Fit(string id, Art art, float width, float height)
    {
        if (Fitted.TryGetValue((id, width, height), out var fitted))
            return fitted;

        // A zero-height wheel is a rim layer over another wheel; the swapped art already covers it.
        if (height == 0)
            return Fitted[(id, width, height)] = [];

        var thickness = art.HalfThickness > 0 ? HalfThicknessPerWidth * Math.Abs(width) / art.HalfThickness : 0;
        // Positive width is a left-side wheel, whose outer face points towards -X.
        if (width > 0)
            thickness = -thickness;
        var radial = art.Radius > 0 ? RadiusPerHeight * Math.Abs(height) / art.Radius : 0;

        return Fitted[(id, width, height)] = Transform(
            art.Polys,
            point => new Vector3(point.X * thickness, point.Y * radial, point.Z * radial)
        );
    }

    private static Rad3dPoly[] Transform(Rad3dPoly[] polys, Func<Vector3, Vector3> map)
        => Array.ConvertAll(polys, poly => poly.WithPoints(Array.ConvertAll(poly.Points, p => map(p)), poly.Triangles));

    private static Rad3dPoly[] Paint(Rad3dPoly[] polys, Color3?[] colors)
        => Array.ConvertAll(polys, poly =>
            poly.ColNum is { } slot && slot >= 0 && slot < colors.Length && colors[slot] is { } color
                ? poly with { Color = color }
                : poly);
}
