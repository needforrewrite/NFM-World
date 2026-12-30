using System.Runtime.InteropServices;
using NFMWorld.Graphics;
using NFMWorldLibrary;
using NFMWorldLibrary.Backend;
using NFMWorldLibrary.Rad;

namespace NFMWorld;

/// <summary>
/// Foam ribbons around stage pieces that cross the water plane. The ribbon is built from the
/// mesh's waterline intersections and drawn through Ground.fx's foam mode.
/// </summary>
internal sealed class WaterFoam : IImmediateRenderElement, IDisposable
{
    private const float HalfWidth = 42f;
    private const float Raise = 14f;
    private const float WallHeight = 72f;

    private readonly IBuffer _vertexBuffer;
    private readonly IBuffer _indexBuffer;
    private readonly int _triangleCount;
    private readonly StageLoader _stage;
    private readonly int _waterY;
    private bool _disposed;

    internal WaterFoam(IGraphicsDevice graphicsDevice, EnvironmentMeshData data, StageLoader stage, int waterY)
    {
        _stage = stage;
        _waterY = waterY;
        var vertexBytes = MemoryMarshal.AsBytes(data.Vertices.AsSpan());
        _vertexBuffer = graphicsDevice.CreateBuffer(
            new BufferDesc(BufferKind.Vertex, BufferUsage.Immutable, vertexBytes.Length),
            vertexBytes
        );
        var indexBytes = MemoryMarshal.AsBytes(data.Indices.AsSpan());
        _indexBuffer = graphicsDevice.CreateBuffer(
            new BufferDesc(BufferKind.Index, BufferUsage.Immutable, indexBytes.Length, IndexFormat.UInt32),
            indexBytes
        );
        _triangleCount = data.Indices.Length / 3;
    }

    ~WaterFoam() => Dispose(false);

    internal void SubmitDraws(RenderQueue queue, Camera camera, Lighting? lighting, RenderPass pass)
    {
        if (pass.IsShadow || _disposed || _triangleCount == 0)
            return;
        var bucket = _stage.WaterTransparency is > 0 ? RenderBucket.Water : RenderBucket.GroundPolys;
        queue.AddImmediate(SortKey.Create(bucket, 1), this);
    }

    public void Render(ICommandBuffer cb, Camera camera, Lighting? lighting)
    {
        if (_disposed || _triangleCount == 0)
            return;

        var p = Effects.GroundParameters;
        cb.SetPipeline(Effects.GroundPipeline);
        cb.SetVertexBuffer(0, _vertexBuffer, PositionColorVertex.Stride);
        cb.SetIndexBuffer(_indexBuffer);

        p.WorldView.SetValue(cb, camera.ViewMatrix);
        p.WorldViewProj.SetValue(cb, camera.ViewMatrix * camera.ProjectionMatrix);
        p.FogColor.SetValue(cb, World.Fog.Snap(World.Snap));
        p.FogDistance.SetValue(cb, World.FadeFrom);
        p.FogLogDensity.SetValue(cb, World.FogLogDensity);
        p.Tint.SetValue(cb, World.GroundPulseTint);
        p.WaterAlpha.SetValue(cb, 1f);
        p.LandBounds.SetValue(cb, Vector4.Zero);
        var time = (System.Environment.TickCount64 % 62832) / 1000f;
        var ortho = camera is OrthoCamera ? 1f : 0f;
        p.TerrainStyle.SetValue(cb, 5, _waterY, time, ortho);
        p.ShallowWater.SetValue(cb, (_stage.ShallowWater ?? StageLoader.DefaultShallowWater).Snap(World.Snap));
        p.DepthBias.SetValue(cb, 0.00005f);
        lighting?.SetShadowMapParameters(cb, Effects.GroundShadowMapParameters);

        cb.DrawIndexed(baseVertex: 0, startIndex: 0, primitiveCount: _triangleCount);
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _vertexBuffer.Dispose();
        _indexBuffer.Dispose();
        GC.SuppressFinalize(this);
    }

    private void Dispose(bool disposing)
    {
        if (!disposing || _disposed)
            return;
        _disposed = true;
        _vertexBuffer.Dispose();
        _indexBuffer.Dispose();
    }

    internal static EnvironmentMeshData? Build(int waterY, IEnumerable<StageObject> pieces, CancellationToken token)
    {
        var segments = new List<(Vector2 A, Vector2 B)>();
        var scratch = Array.Empty<Vector3>();
        Span<Vector3> hits = stackalloc Vector3[3];
        float plane = waterY;

        foreach (var obj in pieces)
        {
            token.ThrowIfCancellationRequested();

            if (obj.IsDestroyed)
                continue;
            var rad = obj.Rad;

            if (rad.Polys.Length == 0)
                continue;
            var scale = obj.Scale;

            if (!float.IsFinite(scale) || scale <= 0f)
                continue;
            var radius = rad.MaxRadius * scale;
            var positionY = (float)obj.Position.Y;

            if (MathF.Abs(positionY - plane) > radius)
                continue;

            var world = obj.LocalTransform * Matrix.CreateTranslation((Vector3)obj.Position);

            foreach (var poly in rad.Polys)
            {
                token.ThrowIfCancellationRequested();

                if (poly.PolyType is PolyType.Glass or PolyType.Finish
                    || poly.DecalOffset != 0f
                    || poly.Points.Length < 3
                    || poly.Triangles.IsDefaultOrEmpty)
                    continue;

                if (scratch.Length < poly.Points.Length)
                    scratch = new Vector3[poly.Points.Length];
                for (int i = 0; i < poly.Points.Length; i++)
                    scratch[i] = Vector3.Transform(poly.Points[i], world);

                var triangles = poly.Triangles;

                for (int t = 0; t + 2 < triangles.Length; t += 3)
                {
                    var a = scratch[(int)triangles[t]];
                    var b = scratch[(int)triangles[t + 1]];
                    var c = scratch[(int)triangles[t + 2]];
                    float da = a.Y - plane, db = b.Y - plane, dc = c.Y - plane;
                    bool anyAbove = da < 0f || db < 0f || dc < 0f;
                    bool anyBelow = da > 0f || db > 0f || dc > 0f;

                    if (!anyAbove || !anyBelow)
                        continue;

                    int hitCount = 0;
                    AddHit(a, b, plane, hits, ref hitCount);
                    AddHit(b, c, plane, hits, ref hitCount);
                    AddHit(c, a, plane, hits, ref hitCount);

                    if (hitCount < 2)
                        continue;

                    var p0 = new Vector2(hits[0].X, hits[0].Z);
                    var p1 = new Vector2(hits[1].X, hits[1].Z);
                    var dx = p1.X - p0.X;
                    var dz = p1.Y - p0.Y;

                    if (dx * dx + dz * dz < 1f)
                        continue;
                    segments.Add((p0, p1));
                }
            }
        }

        if (segments.Count == 0)
            return null;

        return BuildRibbons(segments, plane, token);
    }

    private static void AddHit(Vector3 a, Vector3 b, float plane, Span<Vector3> hits, ref int count)
    {
        float da = a.Y - plane, db = b.Y - plane;

        if (!((da <= 0f && db > 0f) || (db <= 0f && da > 0f)))
            return;
        var t = -da / (db - da);
        var p = Vector3.Lerp(a, b, t);
        p.Y = plane;
        var xz = new Vector2(p.X, p.Z);

        for (int i = 0; i < count; i++)
        {
            var existing = new Vector2(hits[i].X, hits[i].Z);

            if (Vector2.DistanceSquared(existing, xz) < 0.01f)
                return;
        }

        if (count < hits.Length)
            hits[count++] = p;
    }

    private sealed class Node
    {
        public Vector2 Position;
        public int Count;
        public readonly List<int> Links = [];
    }

    private static EnvironmentMeshData? BuildRibbons(
        List<(Vector2 A, Vector2 B)> segments,
        float plane,
        CancellationToken token
    )
    {
        var nodes = new List<Node>();
        var lookup = new Dictionary<(long X, long Z), int>();
        var links = new List<(int A, int B)>();

        int GetNode(Vector2 point)
        {
            var key = ((long)MathF.Round(point.X * 4f), (long)MathF.Round(point.Y * 4f));

            if (lookup.TryGetValue(key, out var index))
            {
                var node = nodes[index];
                node.Position = (node.Position * node.Count + point) / (node.Count + 1);
                node.Count++;

                return index;
            }

            index = nodes.Count;
            nodes.Add(new Node { Position = point, Count = 1 });
            lookup.Add(key, index);

            return index;
        }

        foreach (var (a, b) in segments)
        {
            int na = GetNode(a), nb = GetNode(b);

            if (na == nb)
                continue;
            int segment = links.Count;
            links.Add((na, nb));
            nodes[na].Links.Add(segment);
            nodes[nb].Links.Add(segment);
        }

        if (links.Count == 0)
            return null;

        var vertices = new List<PositionColorVertex>();
        var indices = new List<uint>();
        var used = new bool[links.Count];
        var line = new List<int>();

        for (int i = 0; i < links.Count; i++)
        {
            token.ThrowIfCancellationRequested();

            if (used[i])
                continue;
            var startSegment = links[i];
            int start = nodes[startSegment.A].Links.Count != 2 ? startSegment.A : startSegment.B;
            int current = start;
            line.Clear();

            while (true)
            {
                line.Add(current);
                int nextSegment = -1;

                foreach (var link in nodes[current].Links)
                {
                    if (used[link])
                        continue;
                    nextSegment = link;

                    break;
                }

                if (nextSegment < 0)
                    break;
                used[nextSegment] = true;
                var segment = links[nextSegment];
                current = segment.A == current ? segment.B : segment.A;

                if (current == start)
                {
                    line.Add(start);

                    break;
                }
            }

            if (line.Count >= 2)
                EmitLine(line, nodes, vertices, indices, plane, token);
        }

        return vertices.Count == 0 ? null : new EnvironmentMeshData(vertices.ToArray(), indices.ToArray());
    }

    private static void EmitLine(
        List<int> line,
        List<Node> nodes,
        List<PositionColorVertex> vertices,
        List<uint> indices,
        float plane,
        CancellationToken token
    )
    {
        int count = line.Count;
        bool closed = line[0] == line[count - 1];
        var baseVertex = vertices.Count;

        for (int i = 0; i < count; i++)
        {
            token.ThrowIfCancellationRequested();
            int current = line[i];
            var position = nodes[current].Position;
            Vector2 tangent;
            if (closed && (i == 0 || i == count - 1) && count > 2)
                tangent = nodes[line[1]].Position - nodes[line[count - 2]].Position;
            else if (i == 0)
                tangent = nodes[line[1]].Position - position;
            else if (i == count - 1)
                tangent = position - nodes[line[i - 1]].Position;
            else
                tangent = nodes[line[i + 1]].Position - nodes[line[i - 1]].Position;

            if (tangent.LengthSquared() < 1e-6f)
                tangent = Vector2.UnitX;
            else
                tangent = Vector2.Normalize(tangent);

            var perpendicular = new Vector2(-tangent.Y, tangent.X) * HalfWidth;
            var bottom = plane - Raise;
            var top = plane - WallHeight;
            var lx = position.X + perpendicular.X;
            var lz = position.Y + perpendicular.Y;
            var rx = position.X - perpendicular.X;
            var rz = position.Y - perpendicular.Y;
            vertices.Add(new PositionColorVertex(new Vector3(lx, bottom, lz), new Color(255, 255, 255, 0)));
            vertices.Add(new PositionColorVertex(new Vector3(rx, bottom, rz), new Color(255, 255, 255, 255)));
            vertices.Add(new PositionColorVertex(new Vector3(lx, top, lz), new Color(255, 255, 255, 0)));
            vertices.Add(new PositionColorVertex(new Vector3(rx, top, rz), new Color(255, 255, 255, 255)));
        }

        for (int i = 0; i + 1 < count; i++)
        {
            int l0 = baseVertex + i * 4;
            int r0 = l0 + 1;
            int lt0 = l0 + 2;
            int rt0 = l0 + 3;
            int l1 = l0 + 4;
            int r1 = l0 + 5;
            int lt1 = l0 + 6;
            int rt1 = l0 + 7;
            indices.Add((uint)l0);
            indices.Add((uint)r0);
            indices.Add((uint)l1);
            indices.Add((uint)r0);
            indices.Add((uint)r1);
            indices.Add((uint)l1);

            indices.Add((uint)l0);
            indices.Add((uint)lt0);
            indices.Add((uint)l1);
            indices.Add((uint)lt0);
            indices.Add((uint)lt1);
            indices.Add((uint)l1);
            indices.Add((uint)r0);
            indices.Add((uint)r1);
            indices.Add((uint)rt0);
            indices.Add((uint)rt0);
            indices.Add((uint)r1);
            indices.Add((uint)rt1);
        }
    }
}
