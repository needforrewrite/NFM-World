using System.Runtime.InteropServices;
using NFMWorld.Graphics;
using NFMWorldLibrary;
using NFMWorldLibrary.Rad;

namespace NFMWorld;

public class GroundPolys : Transform, IRenderable, IImmediateRenderElement, IDisposable
{
    private readonly IGraphicsDevice _graphicsDevice;
    private readonly IBuffer _vertexBuffer;
    private readonly IBuffer _indexBuffer;
    private readonly int _triangleCount;
    private readonly int _vertexCount;
    private readonly bool _applyFog;
    internal Vector4 LandBounds { get; set; }
    internal Vector4[]? Regions { get; set; }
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
        bool painted = false
    )
    {
        _graphicsDevice = graphicsDevice;
        _applyFog = applyFog;
        _terrainWater = terrainWater;
        _beach = beach;
        _painted = painted;
        if (applyFog && terrainWater == null)
            Source = prepared;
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
        _vertexCount = prepared.Vertices.Length;
    }

    ~GroundPolys()
    {
        Dispose(false);
    }

    public void SubmitDraws(RenderQueue queue, Camera camera, Lighting? lighting, RenderPass pass)
    {
        if (pass.IsShadow)
            return;

        queue.AddImmediate(SortKey.Create(RenderBucket.GroundPolys), this);
    }

    public void Render(ICommandBuffer cb, Camera camera, Lighting? lighting)
    {
        var p = Effects.GroundParameters;

        cb.SetPipeline(Effects.GroundPipeline);
        cb.SetVertexBuffer(0, _vertexBuffer, PositionColorVertex.Stride);
        cb.SetIndexBuffer(_indexBuffer);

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

        if (Regions == null)
            cb.DrawIndexed(baseVertex: 0, startIndex: 0, primitiveCount: _triangleCount);
        else

            foreach (var region in Regions)
            {
                p.LandBounds.SetValue(cb, region);
                cb.DrawIndexed(baseVertex: 0, startIndex: 0, primitiveCount: _triangleCount);
            }
    }

    private void ReleaseUnmanagedResources()
    {
    }

    private void Dispose(bool disposing)
    {
        ReleaseUnmanagedResources();

        if (disposing)
        {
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
