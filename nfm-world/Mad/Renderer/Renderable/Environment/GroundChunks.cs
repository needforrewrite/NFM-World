using BoundingSphere = Maxine.Extensions.Mathematics.BoundingSphere;

namespace NFMWorld;

/// <summary>
/// Ground polys reordered for drawing front to back: the last layer first and each layer's polys in reverse, grouped
/// into square chunks that can be culled.
/// </summary>
internal sealed class GroundChunks
{
    private const float MinChunkSize = 9600;

    // Bounds the number of draws on a very large stage.
    private const int MaxChunksPerAxis = 16;

    private readonly record struct Chunk(BoundingSphere Bounds, int StartIndex, int TriangleCount);

    private readonly List<Chunk> _chunks = [];

    public uint[] Indices { get; }

    /// <param name="vertices">The vertices, which stay as they are.</param>
    /// <param name="indices">Equally sized layers from bottom to top.</param>
    /// <param name="layers">The number of layers.</param>
    /// <param name="polyIndices">The number of indices each poly has.</param>
    public GroundChunks(PositionColorVertex[] vertices, uint[] indices, int layers, int polyIndices)
    {
        Indices = new uint[indices.Length];

        if (indices.Length == 0)
            return;

        var min = new Vector3(float.MaxValue);
        var max = new Vector3(float.MinValue);

        foreach (var vertex in vertices)
        {
            min = Vector3.Min(min, vertex.Position);
            max = Vector3.Max(max, vertex.Position);
        }

        var size = MathF.Max(MinChunkSize, MathF.Max(max.X - min.X, max.Z - min.Z) / MaxChunksPerAxis);
        var columns = (int)((max.X - min.X) / size) + 1;
        var rows = (int)((max.Z - min.Z) / size) + 1;
        var polys = new List<int>[columns * rows];
        var layerIndices = indices.Length / layers;
        var next = 0;

        for (var layer = layers - 1; layer >= 0; layer--)
        {
            foreach (var list in polys)
                list?.Clear();

            for (var i = (layer + 1) * layerIndices - polyIndices; i >= layer * layerIndices; i -= polyIndices)
            {
                var corner = vertices[indices[i]].Position - min;
                (polys[(int)(corner.Z / size) * columns + (int)(corner.X / size)] ??= []).Add(i);
            }

            for (var c = polys.Length - 1; c >= 0; c--)
            {
                if (polys[c] is not { Count: > 0 } list)
                    continue;

                var start = next;
                var chunkMin = new Vector3(float.MaxValue);
                var chunkMax = new Vector3(float.MinValue);

                foreach (var poly in list)
                {
                    for (var i = poly; i < poly + polyIndices; i++)
                    {
                        var position = vertices[indices[i]].Position;
                        chunkMin = Vector3.Min(chunkMin, position);
                        chunkMax = Vector3.Max(chunkMax, position);
                        Indices[next++] = indices[i];
                    }
                }

                var bounds = new BoundingSphere((chunkMin + chunkMax) * 0.5f, (chunkMax - chunkMin).Length() * 0.5f);
                _chunks.Add(new Chunk(bounds, start, (next - start) / 3));
            }
        }
    }

    /// <summary>
    /// For a draped mesh, whose layers have different triangle counts: <paramref name="bottomLayerTriangles"/>
    /// triangles bottom first, the rest on top. Triangles are chunked individually.
    /// </summary>
    public GroundChunks(PositionColorVertex[] vertices, uint[] indices, int bottomLayerTriangles)
    {
        Indices = new uint[indices.Length];

        if (indices.Length == 0)
            return;

        var total = indices.Length / 3;
        bottomLayerTriangles = Math.Clamp(bottomLayerTriangles, 0, total);
        var min = new Vector3(float.MaxValue);
        var max = new Vector3(float.MinValue);

        foreach (var vertex in vertices)
        {
            min = Vector3.Min(min, vertex.Position);
            max = Vector3.Max(max, vertex.Position);
        }

        var size = MathF.Max(MinChunkSize, MathF.Max(max.X - min.X, max.Z - min.Z) / MaxChunksPerAxis);
        var columns = (int)((max.X - min.X) / size) + 1;
        var rows = (int)((max.Z - min.Z) / size) + 1;
        var triangles = new List<int>[columns * rows];
        var next = 0;

        for (var layer = 1; layer >= 0; layer--)
        {
            foreach (var list in triangles)
                list?.Clear();

            var from = layer == 0 ? 0 : bottomLayerTriangles;
            var to = layer == 0 ? bottomLayerTriangles : total;

            for (var t = to - 1; t >= from; t--)
            {
                var corner = vertices[indices[t * 3]].Position - min;
                (triangles[(int)(corner.Z / size) * columns + (int)(corner.X / size)] ??= []).Add(t);
            }

            for (var c = triangles.Length - 1; c >= 0; c--)
            {
                if (triangles[c] is not { Count: > 0 } list)
                    continue;

                var start = next;
                var chunkMin = new Vector3(float.MaxValue);
                var chunkMax = new Vector3(float.MinValue);

                foreach (var t in list)
                {
                    for (var k = 0; k < 3; k++)
                    {
                        var index = indices[t * 3 + k];
                        Indices[next++] = index;
                        var position = vertices[index].Position;
                        chunkMin = Vector3.Min(chunkMin, position);
                        chunkMax = Vector3.Max(chunkMax, position);
                    }
                }

                var bounds = new BoundingSphere((chunkMin + chunkMax) * 0.5f, (chunkMax - chunkMin).Length() * 0.5f);
                _chunks.Add(new Chunk(bounds, start, (next - start) / 3));
            }
        }
    }

    /// <summary>Lists the index ranges to draw, in order.</summary>
    public void GetVisible(Camera camera, List<(int StartIndex, int TriangleCount)> ranges)
    {
        ranges.Clear();
        var frustum = camera.Frustum;
        var renderDistance = MathF.Sqrt(CameraSettings.RenderDistanceSqr);

        foreach (var chunk in _chunks)
        {
            if (!frustum.Intersects(chunk.Bounds)
                || Vector3.Distance(camera.Position, chunk.Bounds.Center) > renderDistance + chunk.Bounds.Radius)
                continue;

            if (ranges.Count > 0 && ranges[^1] is var (start, count) && start + count * 3 == chunk.StartIndex)
                ranges[^1] = (start, count + chunk.TriangleCount);
            else
                ranges.Add((chunk.StartIndex, chunk.TriangleCount));
        }
    }
}
