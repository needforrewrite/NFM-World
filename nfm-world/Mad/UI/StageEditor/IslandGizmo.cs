using System.Numerics;

namespace NFMWorld.UI;

internal static class IslandGizmo
{
    internal static Vector3 Center(Vector4 bounds, int edge)
    {
        var center = new Vector3((bounds.X + bounds.Z) / 2, 250, (bounds.Y + bounds.W) / 2);
        center[edge % 2 * 2] = bounds[edge];

        return center;
    }

    internal static Vector4 Resize(Vector4 bounds, int edge, Vector2 delta, Vector2 pixelsPerUnit, int grid)
    {
        float length = pixelsPerUnit.LengthSquared();

        if (length <= 0 || delta.LengthSquared() < 4)
            return bounds;
        float value = bounds[edge] + Vector2.Dot(delta, pixelsPerUnit) / length;
        grid = Math.Max(1, grid);
        value = MathF.Round(value / grid) * grid;
        bounds[edge] = edge < 2 ? Math.Clamp(value, -900000, bounds[edge + 2] - 1)
            : Math.Clamp(value, bounds[edge - 2] + 1, 900000);

        return bounds;
    }
}
