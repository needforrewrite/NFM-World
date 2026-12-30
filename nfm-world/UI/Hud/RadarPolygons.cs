using System.Numerics;
using System.Runtime.CompilerServices;
using NFMWorld.DriverInterface.DriverInterface;
using NFMWorldLibrary.Hud;

namespace NFMWorld.UI.Hud;

internal static class RadarPolygons
{
    private static readonly ConditionalWeakTable<IReadOnlyList<MinimapPolygon>, Batch> Batches = new();

    public static bool Draw(
        IReadOnlyList<MinimapPolygon> polygons,
        float clientX,
        float clientZ,
        float sin,
        float cos,
        float centerX,
        float centerY,
        float size,
        float range,
        Color? tint = null
    )
    {
        if (polygons.Count == 0)
            return false;

        var extent = range * (MathF.Abs(sin) + MathF.Abs(cos));
        var batch = Batches.GetValue(polygons, static polygons => new Batch(polygons));
        var count = 0;
        var half = size / 2;

        foreach (var i in batch.Index.Query(clientX - extent, clientZ - extent, clientX + extent, clientZ + extent))
        {
            var polygon = polygons[i];
            var vertices = polygon.Vertices;

            batch.EnsureCapacity(count + 3);
            var minX = float.PositiveInfinity;
            var maxX = float.NegativeInfinity;
            var minY = float.PositiveInfinity;
            var maxY = float.NegativeInfinity;

            for (var j = 0; j < 3; j++)
            {
                var vertex = vertices[j];
                var p = RadarMap.ToRadar(vertex.X, vertex.Y, clientX, clientZ, sin, cos, centerX, centerY, size, range);
                minX = MathF.Min(minX, p.X);
                maxX = MathF.Max(maxX, p.X);
                minY = MathF.Min(minY, p.Y);
                maxY = MathF.Max(maxY, p.Y);
                batch.Positions[count + j] = p;
            }

            if (maxX < centerX - half
                || minX > centerX + half
                || maxY < centerY - half
                || minY > centerY + half)
                continue;

            var color = new Color(polygon.R, polygon.G, polygon.B, 255);

            if (tint is { } flat)
            {
                // One colour, with just enough of the surface's own brightness left to tell them apart.
                var shade = 0.82f + 0.18f * (polygon.R + polygon.G + polygon.B) / 765f;
                color = new Color((byte)(flat.R * shade), (byte)(flat.G * shade), (byte)(flat.B * shade), (byte)255);
            }

            batch.Colors.AsSpan(count, 3).Fill(color);
            count += 3;
        }

        if (count != 0)
            TheGraphics.G.FillTriangles(batch.Positions.AsSpan(0, count), batch.Colors.AsSpan(0, count));

        return true;
    }

    private sealed class Batch
    {
        public readonly RadarPolygonIndex Index;

        public Vector2[] Positions = [];
        public Color[] Colors = [];

        public Batch(IReadOnlyList<MinimapPolygon> polygons)
        {
            Index = new RadarPolygonIndex(polygons);
        }

        public void EnsureCapacity(int count)
        {
            if (Positions.Length >= count)
                return;
            var capacity = Math.Max(count, Math.Max(Positions.Length * 2, 256));
            Array.Resize(ref Positions, capacity);
            Array.Resize(ref Colors, capacity);
        }
    }
}
