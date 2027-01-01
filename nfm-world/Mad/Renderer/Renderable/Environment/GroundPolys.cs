using System.Runtime.InteropServices;
using NFMWorld.Graphics;
using NFMWorld.Shaders.Generated;
using NFMWorldLibrary;
using NFMWorldLibrary.Rad;
using BoundingSphere = Maxine.Extensions.Mathematics.BoundingSphere;

namespace NFMWorld;

public class GroundPolys : Transform, IRenderable, IImmediateRenderElement, IDisposable
{
    private readonly record struct RegionDraw(
        Vector4 Region,
        BoundingSphere Bounds,
        IBuffer IndexBuffer,
        int TriangleCount
    );

    private readonly IGraphicsDevice _graphicsDevice;
    private readonly IBuffer _vertexBuffer;
    private readonly IBuffer _indexBuffer;
    private readonly int _triangleCount;
    private readonly bool _applyFog;
    private readonly BoundingSphere _bounds;
    private readonly float _minY;
    private readonly float _maxY;
    private readonly List<RegionDraw> _regionDraws = [];
    private readonly List<(int StartIndex, int TriangleCount)> _visible = [];
    private Vector4[]? _regions;
    private GroundChunks? _chunks;
    private IBuffer? _chunkIndexBuffer;
    private readonly EnvironmentMeshData? _chunkSource;
    private readonly int _chunkLayerTriangles;
    internal Vector4 LandBounds { get; set; }

    /// <summary>Whether these lie on a <see cref="Ground.IsFlat"/> ground, which is then drawn after them.</summary>
    internal bool IsFlat { get; set; }

    internal Vector4[]? Regions
    {
        get => _regions;
        set
        {
            if (ReferenceEquals(_regions, value))
                return;
            _regions = value;
            RebuildRegionDraws();
        }
    }

    internal EnvironmentMeshData? Source { get; }
    private readonly int? _terrainWater;
    private readonly bool _beach;
    private readonly bool _painted;

    public override IReadOnlyList<ITransform> ChildTransforms => [];

    public GroundPolys(IGraphicsDevice graphicsDevice, Rad3dPoly[] polys, bool applyFog = true)
        : this(graphicsDevice, EnvironmentMeshData.Prepare(polys), applyFog)
    {
    }

    internal GroundPolys(
        IGraphicsDevice graphicsDevice,
        EnvironmentMeshData prepared,
        bool applyFog = true,
        int? terrainWater = null,
        bool beach = false,
        bool painted = false,
        Vector4[]? regions = null
    )
    {
        int vertexCount = default;
        _graphicsDevice = graphicsDevice;
        _applyFog = applyFog;
        _terrainWater = terrainWater;
        _beach = beach;
        _painted = painted;
        if (applyFog && terrainWater == null)
            Source = prepared;

        if (!beach && terrainWater != null && prepared.LayerSplitTriangles > 0)
        {
            _chunkSource = prepared;
            _chunkLayerTriangles = prepared.LayerSplitTriangles;
        }
        else if (!beach && applyFog && terrainWater == null && prepared.Indices.Length > 0)
        {
            _chunkSource = prepared;
            _chunkLayerTriangles = prepared.Indices.Length / 3 / Environment.GroundPolyLayers;
        }

        var vertexBytes = MemoryMarshal.AsBytes(prepared.Vertices.AsSpan());
        _vertexBuffer = graphicsDevice.CreateBuffer(
            new BufferDesc(BufferKind.Vertex, BufferUsage.Immutable, vertexBytes.Length),
            vertexBytes
        );

        var indexBytes = MemoryMarshal.AsBytes(prepared.Indices.AsSpan());
        _indexBuffer = graphicsDevice.CreateBuffer(
            new BufferDesc(BufferKind.Index, BufferUsage.Immutable, indexBytes.Length, IndexFormat.UInt32),
            indexBytes
        );

        _triangleCount = prepared.Indices.Length / 3;
        vertexCount = prepared.Vertices.Length;
        (_bounds, _minY, _maxY) = ComputeBounds(prepared.Vertices);

        if (regions is not null)
        {
            _regions = regions;
            BuildRegionDraws(prepared, regions);
        }
    }

    ~GroundPolys()
    {
        Dispose(false);
    }

    public void SubmitDraws(RenderQueue queue, Camera camera, Lighting? lighting, RenderPass pass)
    {
        if (pass.IsShadow || !HasVisibleGeometry(camera))
            return;

        queue.AddImmediate(
            SortKey.Create(RenderBucket.GroundPolys, _applyFog ? (ushort)0 : SortKey.Clouds),
            this
        );
    }

    private bool HasVisibleGeometry(Camera camera)
    {
        if (_regions is null)
            return IsVisible(camera, _bounds);

        if (_regionDraws.Count > 0)
        {
            foreach (var region in _regionDraws)
                if (IsVisible(camera, region.Bounds))
                    return true;

            return false;
        }

        foreach (var region in _regions)
            if (IsVisible(camera, RegionSphere(region)))
                return true;

        return false;
    }

    private bool IsVisible(Camera camera, in BoundingSphere sphere)
    {
        if (!camera.Frustum.Intersects(in sphere))
            return false;

        if (!_applyFog)
            return true;

        return Vector3.DistanceSquared(camera.Position, sphere.Center)
               <= CameraSettings.RenderDistanceSqr + sphere.Radius * sphere.Radius;
    }

    private BoundingSphere RegionSphere(Vector4 region)
    {
        var center = new Vector3(
            (region.X + region.Z) * 0.5f,
            (_minY + _maxY) * 0.5f,
            (region.Y + region.W) * 0.5f
        );
        float halfX = (region.Z - region.X) * 0.5f;
        float halfZ = (region.W - region.Y) * 0.5f;
        float halfY = (_maxY - _minY) * 0.5f;

        return new BoundingSphere(center, MathF.Sqrt(halfX * halfX + halfZ * halfZ + halfY * halfY));
    }

    private void RenderFlat(ICommandBuffer cb, Camera camera, Lighting? lighting, EnvironmentMeshData source)
    {
        if (_chunks is null)
        {
            _chunks = new GroundChunks(
                source.Vertices,
                source.Indices,
                Environment.GroundPolyLayers,
                Environment.GroundPolyIndices
            );
            var bytes = MemoryMarshal.AsBytes(_chunks.Indices.AsSpan());
            _chunkIndexBuffer = _graphicsDevice.CreateBuffer(
                new BufferDesc(BufferKind.Index, BufferUsage.Immutable, bytes.Length, IndexFormat.UInt32),
                bytes
            );
        }

        _chunks.GetVisible(camera, _visible);

        if (_visible.Count == 0)
            return;

        Ground.BindFlat(cb, camera, lighting, orthographic: false, polys: true);
        cb.SetVertexBuffer(0, _vertexBuffer, PositionColorVertex.Stride);
        cb.SetIndexBuffer(_chunkIndexBuffer!);

        foreach (var (startIndex, triangleCount) in _visible)
            cb.DrawIndexed(baseVertex: 0, startIndex: startIndex, primitiveCount: triangleCount);
    }

    public void Render(ICommandBuffer cb, Camera camera, Lighting? lighting)
    {
        if (IsFlat && Source is { Indices.Length: > 0 } source)
        {
            RenderFlat(cb, camera, lighting, source);

            return;
        }

        var p = Effects.GroundParameters;

        if (_regions is null && _chunkSource is { } chunkSource)
        {
            if (_chunks is null)
            {
                _chunks = new GroundChunks(chunkSource.Vertices, chunkSource.Indices, _chunkLayerTriangles);
                var bytes = MemoryMarshal.AsBytes(_chunks.Indices.AsSpan());
                _chunkIndexBuffer = _graphicsDevice.CreateBuffer(
                    new BufferDesc(BufferKind.Index, BufferUsage.Immutable, bytes.Length, IndexFormat.UInt32),
                    bytes
                );
            }

            _chunks.GetVisible(camera, _visible);

            if (_visible.Count == 0)
                return;

            var drape = _terrainWater == 1000000 && !_painted && LandBounds == default;
            cb.SetPipeline(drape ? Effects.GroundDrapePipeline : Effects.GroundPolysPipeline);
            cb.SetVertexBuffer(0, _vertexBuffer, PositionColorVertex.Stride);
            cb.SetIndexBuffer(_chunkIndexBuffer!);

            if (drape)
                BindDrapeParameters(cb, camera, lighting);
            else
                BindGroundParameters(cb, camera, lighting, p);

            foreach (var (startIndex, triangleCount) in _visible)
                cb.DrawIndexed(baseVertex: 0, startIndex: startIndex, primitiveCount: triangleCount);

            return;
        }

        cb.SetPipeline(Effects.GroundPipeline);
        cb.SetVertexBuffer(0, _vertexBuffer, PositionColorVertex.Stride);
        cb.SetIndexBuffer(_indexBuffer);
        BindGroundParameters(cb, camera, lighting, p);

        if (_regions is null)
        {
            cb.DrawIndexed(baseVertex: 0, startIndex: 0, primitiveCount: _triangleCount);

            return;
        }

        if (_regionDraws.Count > 0)
        {
            foreach (var region in _regionDraws)
            {
                if (!IsVisible(camera, region.Bounds))
                    continue;

                p.LandBounds.SetValue(cb, region.Region);
                cb.SetIndexBuffer(region.IndexBuffer);
                cb.DrawIndexed(baseVertex: 0, startIndex: 0, primitiveCount: region.TriangleCount);
            }

            return;
        }

        foreach (var region in _regions)
        {
            if (!IsVisible(camera, RegionSphere(region)))
                continue;

            p.LandBounds.SetValue(cb, region);
            cb.SetIndexBuffer(_indexBuffer);
            cb.DrawIndexed(baseVertex: 0, startIndex: 0, primitiveCount: _triangleCount);
        }
    }

    private static void BindDrapeParameters(ICommandBuffer cb, Camera camera, Lighting? lighting)
    {
        var p = Effects.GroundDrapeParameters;
        p.WorldView.SetValue(cb, camera.ViewMatrix);
        p.WorldViewProj.SetValue(cb, camera.ViewMatrix * camera.ProjectionMatrix);
        p.FogColor.SetValue(cb, World.Fog.Snap(World.Snap));
        p.FogDistance.SetValue(cb, World.FadeFrom);
        p.FogLogDensity.SetValue(cb, World.FogLogDensity);
        p.Tint.SetValue(cb, World.GroundPulseTint);
        lighting?.SetShadowMapParameters(cb, Effects.GroundDrapeShadowMapParameters);
    }

    private void BindGroundParameters(
        ICommandBuffer cb,
        Camera camera,
        Lighting? lighting,
        GroundFullbrightParameters p
    )
    {
        p.WorldView.SetValue(cb, camera.ViewMatrix);
        p.WorldViewProj.SetValue(cb, camera.ViewMatrix * camera.ProjectionMatrix);
        p.FogColor.SetValue(cb, World.Fog.Snap(World.Snap));
        p.FogDistance.SetValue(cb, _applyFog ? World.FadeFrom : 1f);
        p.FogLogDensity.SetValue(cb, _applyFog ? World.FogLogDensity : 0f);
        p.Tint.SetValue(cb, World.GroundPulseTint);
        p.WaterAlpha.SetValue(cb, 1f);
        p.LandBounds.SetValue(cb, LandBounds);
        p.TerrainStyle.SetValue(cb, _painted ? -5 : _beach ? -3 : _terrainWater.HasValue ? -1 : 0, _terrainWater ?? 0, 0, 0);

        // See Submesh.Render: the shader default (0.0005) is too large for this camera's depth
        // range and leaves the terrain lit almost everywhere. Pre-migration GroundPolys set 0.00005 too.
        p.DepthBias.SetValue(cb, 0.00005f);

        lighting?.SetShadowMapParameters(cb, Effects.GroundShadowMapParameters);
    }

    private static (BoundingSphere Bounds, float MinY, float MaxY) ComputeBounds(PositionColorVertex[] vertices)
    {
        if (vertices.Length == 0)
            return (new BoundingSphere(Vector3.Zero, 0f), 0f, 0f);

        var min = vertices[0].Position;
        var max = min;

        foreach (var vertex in vertices)
        {
            var position = vertex.Position;
            min = Vector3.Min(min, position);
            max = Vector3.Max(max, position);
        }

        var center = (min + max) * 0.5f;

        return (new BoundingSphere(center, (max - min).Length() * 0.5f), min.Y, max.Y);
    }

    private void RebuildRegionDraws()
    {
        if (_regions is null || _regions.Length == 0)
        {
            ClearRegionDraws();

            return;
        }

        if (Source is not { } source)
        {
            ClearRegionDraws();

            return;
        }

        BuildRegionDraws(source, _regions);
    }

    private void ClearRegionDraws()
    {
        foreach (var region in _regionDraws)
            region.IndexBuffer.Dispose();
        _regionDraws.Clear();
    }

    private void BuildRegionDraws(EnvironmentMeshData prepared, Vector4[] regions)
    {
        ClearRegionDraws();

        if (prepared.Indices.Length == 0)
            return;

        var lists = new List<uint> ?[regions.Length];
        var bounds = new (Vector3 Min, Vector3 Max)?[regions.Length];

        for (int i = 0; i < prepared.Indices.Length; i += 3)
        {
            uint ia = prepared.Indices[i];
            uint ib = prepared.Indices[i + 1];
            uint ic = prepared.Indices[i + 2];
            var a = prepared.Vertices[ia].Position;
            var b = prepared.Vertices[ib].Position;
            var c = prepared.Vertices[ic].Position;
            var min = Vector3.Min(a, Vector3.Min(b, c));
            var max = Vector3.Max(a, Vector3.Max(b, c));

            for (int r = 0; r < regions.Length; r++)
            {
                var region = regions[r];

                if (max.X < region.X || min.X > region.Z || max.Z < region.Y || min.Z > region.W)
                    continue;

                (lists[r] ??= []).Add(ia);
                lists[r]!.Add(ib);
                lists[r]!.Add(ic);
                bounds[r] = bounds[r] is { } current
                    ? (Vector3.Min(current.Min, min), Vector3.Max(current.Max, max))
                    : (min, max);
            }
        }

        for (int r = 0; r < regions.Length; r++)
        {
            if (lists[r] is not { Count: > 0 } indices)
                continue;

            var data = indices.ToArray();
            var bytes = MemoryMarshal.AsBytes(data.AsSpan());
            var buffer = _graphicsDevice.CreateBuffer(
                new BufferDesc(BufferKind.Index, BufferUsage.Immutable, bytes.Length, IndexFormat.UInt32),
                bytes
            );
            var b = bounds[r]!.Value;
            var center = (b.Min + b.Max) * 0.5f;
            var sphere = new BoundingSphere(center, (b.Max - b.Min).Length() * 0.5f);
            _regionDraws.Add(new RegionDraw(regions[r], sphere, buffer, indices.Count / 3));
        }
    }

    private static void ReleaseUnmanagedResources()
    {
    }

    private void Dispose(bool disposing)
    {
        ReleaseUnmanagedResources();

        if (disposing)
        {
            ClearRegionDraws();
            _chunkIndexBuffer?.Dispose();
            _vertexBuffer.Dispose();
            _indexBuffer.Dispose();
        }
    }

    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }
}
