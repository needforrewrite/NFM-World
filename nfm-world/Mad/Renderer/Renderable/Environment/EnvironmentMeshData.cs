using NFMWorldLibrary.Rad;
using NFMWorldLibrary;

namespace NFMWorld;

internal sealed record EnvironmentMeshData(PositionColorVertex[] Vertices, uint[] Indices)
{
    /// <summary>Triangles in the bottom layer after draping, or -1 when unknown.</summary>
    public int LayerSplitTriangles { get; init; } = -1;

    internal sealed class BeachCells
    {
        private readonly Dictionary<(int, int), List<(Vector4 A, Vector4 B, Vector4 C, Vector4 D)>> _cells = [];
        private static int Cell(float x) => (int)MathF.Floor(x / StageTerrain.Cell);

        public void Add(PositionColorVertex a, PositionColorVertex b, PositionColorVertex c, PositionColorVertex d)
        {
            if (a.Color.A == 255 && b.Color.A == 255 && c.Color.A == 255 && d.Color.A == 255)
                return;
            var key = (Cell(a.Position.X), Cell(a.Position.Z));
            if (!_cells.TryGetValue(key, out var cells))
                _cells[key] = cells = [];
            static Vector4 Point(PositionColorVertex p) => new(p.Position, p.Color.A);
            cells.Add((Point(a), Point(b), Point(c), Point(d)));
        }

        public EnvironmentMeshData? Drape(EnvironmentMeshData source)
        {
            var vertices = new List<PositionColorVertex>();
            var indices = new List<uint>();
            var points = new List<Vector4>();
            var local = new List<(Vector4 Point, uint Index)>();

            for (int i = 0; i < source.Indices.Length; i += 3)
            {
                var vertex = source.Vertices[source.Indices[i]];
                var a = vertex.Position;
                var b = source.Vertices[source.Indices[i + 1]].Position;
                var c = source.Vertices[source.Indices[i + 2]].Position;
                var min = Vector3.Min(a, Vector3.Min(b, c));
                var max = Vector3.Max(a, Vector3.Max(b, c));
                points.Clear();

                for (int z = Cell(min.Z); z <= Cell(max.Z); z++)

                for (int x = Cell(min.X); x <= Cell(max.X); x++)
                {
                    if (!_cells.TryGetValue((x, z), out var cells))
                        continue;

                    foreach (var q in cells)
                    {
                        if (q.D.X <= min.X || q.D.Z <= min.Z || q.A.X >= max.X || q.A.Z >= max.Z)
                            continue;
                        TerrainDrape.ProjectBeach(a, b, c, q.A, q.B, q.C, points);
                        TerrainDrape.ProjectBeach(a, b, c, q.D, q.C, q.B, points);
                    }
                }

                if (points.Count > 0)
                {
                    local.Clear();

                    foreach (var p in points)
                    {
                        int found = -1;

                        for (int k = 0; k < local.Count; k++)

                            if (local[k].Point == p)
                            {
                                found = k;

                                break;
                            }

                        if (found < 0)
                        {
                            found = local.Count;
                            local.Add((p, (uint)vertices.Count));
                            vertices.Add(
                                new(
                                    new Vector3(p.X, p.Y, p.Z),
                                    vertex.Color with { A = (byte)Math.Clamp(MathF.Round(p.W), 0, 255) }
                                )
                            );
                        }

                        indices.Add(local[found].Index);
                    }
                }
            }

            return vertices.Count == 0 ? null : new(vertices.ToArray(), indices.ToArray());
        }
    }

    public EnvironmentMeshData Drape(StageTerrain terrain, StageTerrain? paint)
    {
        var vertices = new List<PositionColorVertex>();
        var indices = new List<uint>(Indices.Length);
        var remap = new int[Vertices.Length];
        Array.Fill(remap, -1);

        uint MapOriginal(int index)
        {
            if (remap[index] >= 0)
                return (uint)remap[index];
            var vertex = Vertices[index];
            int mapped = vertices.Count;
            vertices.Add(paint == null ? vertex : new(vertex.Position, vertex.Color with { A = 128 }));
            remap[index] = mapped;

            return (uint)mapped;
        }

        var points = new List<Vector3>();
        var local = new List<(Vector3 Point, uint Index)>();
        var half = Indices.Length / 2;
        var split = -1;

        for (int i = 0; i < Indices.Length; i += 3)
        {
            if (i == half)
                split = indices.Count / 3;
            var a = Vertices[Indices[i]];
            var b = Vertices[Indices[i + 1]];
            var c = Vertices[Indices[i + 2]];
            points.Clear();

            if (!TerrainDrape.Project(terrain, a.Position, b.Position, c.Position, points, paint))
            {
                indices.Add(MapOriginal((int)Indices[i]));
                indices.Add(MapOriginal((int)Indices[i + 1]));
                indices.Add(MapOriginal((int)Indices[i + 2]));

                continue;
            }

            local.Clear();

            foreach (var point in points)
            {
                int found = -1;

                for (int k = 0; k < local.Count; k++)

                    if (local[k].Point == point)
                    {
                        found = k;

                        break;
                    }

                if (found < 0)
                {
                    found = local.Count;
                    local.Add((point, (uint)vertices.Count));
                    vertices.Add(new(point, paint == null ? a.Color : a.Color with { A = paint.PaintAlpha(point) }));
                }

                indices.Add(local[found].Index);
            }
        }

        return new(vertices.ToArray(), indices.ToArray()) { LayerSplitTriangles = split };
    }

    public static EnvironmentMeshData Prepare(Rad3dPoly[] polygons, CancellationToken token = default)
    {
        var vertices = new List<PositionColorVertex>();
        var indices = new List<uint>();

        foreach (var polygon in polygons)
        {
            token.ThrowIfCancellationRequested();
            var offset = (uint)vertices.Count;
            foreach (var point in polygon.Points)
                vertices.Add(new(point, (Color)polygon.Color));
            foreach (var index in polygon.Triangles)
                indices.Add(index + offset);
        }

        return new(vertices.ToArray(), indices.ToArray());
    }
}
