using System.Runtime.InteropServices;
using NFMWorld.Graphics;
using NFMWorldLibrary;
using NFMWorldLibrary.Rad;
using NFMWorldLibrary.Util;
using NFMWorld.Shaders.Generated;

namespace NFMWorld;

public class Submesh : IInstancedRenderElement, IDisposable
{
    public readonly PolyType PolyType;

    private readonly IBuffer _vertexBuffer;
    private readonly IBuffer _indexBuffer;

    private readonly int _vertexCount;
    private readonly int _triangleCount;
    private readonly Mesh _supermesh;
    private readonly IGraphicsDevice _graphicsDevice;

    public Submesh(
        PolyType polyType,
        Mesh supermesh,
        IGraphicsDevice graphicsDevice,
        ReadOnlySpan<Mesh.VertexPositionNormalColorCentroid> vertices,
        ReadOnlySpan<uint> indices
    )
    {
        _supermesh = supermesh;
        _graphicsDevice = graphicsDevice;
        PolyType = polyType;

        var vertexBytes = MemoryMarshal.AsBytes(vertices);
        _vertexBuffer = graphicsDevice.CreateBuffer(
            new BufferDesc(BufferKind.Vertex, BufferUsage.Immutable, vertexBytes.Length),
            vertexBytes
        );

        var indexBytes = MemoryMarshal.AsBytes(indices);
        _indexBuffer = graphicsDevice.CreateBuffer(
            new BufferDesc(BufferKind.Index, BufferUsage.Immutable, indexBytes.Length, IndexFormat.UInt32),
            indexBytes
        );

        _vertexCount = vertices.Length;
        _triangleCount = indices.Length / 3;
    }

    ~Submesh()
    {
        Dispose(false);
    }

    public void Render(ICommandBuffer cb, Camera camera, Lighting? lighting, IBuffer instanceBuffer, int instanceCount)
    {
        // Picks between the pipelines built from Poly.fx (see Effects.cs's remarks): the
        // "CreateShadowMap" technique for a cascade, the editor's translucent overlays when the
        // mesh asks for one, and the game's own opaque "Basic" pipeline otherwise. The shadow pass
        // wins over the overlay mode so an editor flag can never leak into a cascade.
        //
        // The pipeline is selected on its own because IPipelineState is a common type across all
        // four; the *parameters* are not, since CreateShadowMap is a separate program with its own
        // reflection and therefore its own generated struct. So they are picked after the branch
        // below, where the shadow pass has already returned.
        var isShadowPass = lighting?.IsCreateShadowMap == true;
        var pipeline = (isShadowPass, _supermesh.OverlayMode) switch
        {
            (true, _) => Effects.PolyShadowPipeline,
            (_, PolyOverlayMode.DepthRead) => Effects.PolyDepthReadPipeline,
            (_, PolyOverlayMode.NoDepth) => Effects.PolyNoDepthPipeline,
            _ => Effects.PolyPipeline,
        };

        cb.SetPipeline(pipeline);
        cb.SetVertexBuffer(0, _vertexBuffer, Mesh.VertexPositionNormalColorCentroid.VertexLayout.StrideInBytes);
        cb.SetVertexBuffer(1, instanceBuffer, InstanceData.Stride);
        cb.SetIndexBuffer(_indexBuffer);

        if (isShadowPass)
        {
            // CreateShadowMapVS transforms by the cascade's *light* camera, not the view camera: the
            // shadow map holds the depths the sun sees, and the main pass re-projects each pixel with
            // that same LightViewProj to compare against them. (The pre-migration Submesh.Render
            // swapped the camera here the same way.) Feeding it the view camera instead puts unrelated
            // depths in the map, and that comparison then simply never triggers - i.e. no shadows.
            // It reads only View/Projection and the per-instance world matrix, none of the Basic
            // technique's uniforms - hence the early return rather than a shared parameter tail.
            var lightCamera = lighting!.CascadeLightCamera!;
            var shadow = Effects.PolyShadowParameters;
            shadow.View.SetValue(cb, lightCamera.ViewMatrix);
            shadow.Projection.SetValue(cb, lightCamera.ProjectionMatrix);
            cb.DrawIndexedInstanced(baseVertex: 0, startIndex: 0, primitiveCount: _triangleCount, instanceCount: instanceCount);

            return;
        }

        // All three of these are the Basic technique, so they share one program - and one
        // parameter type, which is what lets them be selected by a single switch expression here.
        var p = _supermesh.OverlayMode switch
        {
            PolyOverlayMode.DepthRead => Effects.PolyDepthReadParameters,
            PolyOverlayMode.NoDepth => Effects.PolyNoDepthParameters,
            _ => Effects.PolyParameters,
        };
        using var mainSubmitProfile = FrameProfile.Measure(FrameProfilePhase.MeshMainSubmit);

        p.View.SetValue(cb, camera.ViewMatrix);
        p.Projection.SetValue(cb, camera.ProjectionMatrix);
        p.ViewProj.SetValue(cb, camera.ViewMatrix * camera.ProjectionMatrix);
        p.SnapColor.SetValue(cb, World.Snap);
        p.IsFullbright.SetValue(cb, PolyType is PolyType.BrakeLight or PolyType.Light or PolyType.ReverseLight && World.LightsOn);
        p.UseBaseColor.SetValue(cb, PolyType is PolyType.Glass or PolyType.CGround);
        var flat = PolyType == PolyType.Flat && _supermesh.PolyFixState == 0;
        p.SpeedColors.SetValue(cb, flat && _supermesh.Cosmetics?.SpeedColors == true);
        p.StageSpeedColors.SetValue(cb, flat && _supermesh.IsStagePiece && World.SpeedColors);
        p.BaseColor.SetValue(cb, PolyType is PolyType.CGround ? World.GroundColor : World.Sky);
        p.SkyColor.SetValue(cb, World.Sky.Snap(World.Snap));
        p.GroundColor.SetValue(cb, World.GroundColor.Snap(World.Snap));
        p.FogColor.SetValue(cb, World.Fog.Snap(World.Snap));
        p.FogDistance.SetValue(cb, World.FadeFrom);
        p.FogLogDensity.SetValue(cb, World.FogLogDensity);
        p.EnvironmentLight.SetValue(cb, new Vector2(World.BlackPoint, World.WhitePoint));
        p.LightDirection.SetValue(cb, World.LightDirection);
        p.CameraPosition.SetValue(cb, camera.Position);
        p.Alpha.SetValue(cb, PolyType is PolyType.Glass && World.TransparentGlass ? 0.7f : 1f);
        p.Expand.SetValue(cb, _supermesh.Expand);
        p.RandomFloat.SetValue(cb, URandom.Single());
        p.Darken.SetValue(cb, _supermesh.Darken);
        // Base-coloured polys (glass, ground, fix flash) are not paint.
        SetFinishes(
            cb,
            p,
            PolyType is PolyType.Glass or PolyType.CGround || _supermesh.PolyFixState > 0
                ? null
                : _supermesh.Cosmetics?.Finishes
        );

        if (_supermesh.PolyFixState > 0)
        {
            const float hsb0 = 0.57F;
            const float hsb2 = 0.8F;
            const float hsb1 = 0.8F;
            var color = Color3.FromHSB(hsb0, hsb1, hsb2);
            var r = (short)(color.R + color.R * (World.Snap[0] / 100.0F));
            if (r > 255)
                r = 255;
            if (r < 0)
                r = 0;
            var g = (short)(color.G + color.G * (World.Snap[1] / 100.0F));
            if (g > 255)
                g = 255;
            if (g < 0)
                g = 0;
            var b = (short)(color.B + color.B * (World.Snap[2] / 100.0F));
            if (b > 255)
                b = 255;
            if (b < 0)
                b = 0;
            p.UseBaseColor.SetValue(cb, true);
            p.BaseColor.SetValue(cb, new Color3(r, g, b));
        }

        // Shadow-map depth bias - the shader's own default (0.0005) is an order of magnitude too
        // large for the light cameras' depth range (Near 50 / Far 1000000 normalizes to ~d/1e6, so
        // 0.0005 already means ~500 world units of occlusion) and leaves almost everything lit.
        // Every pre-migration consumer of Poly.fx set this same value (see LineMesh/Ground/Mountains).
        p.DepthBias.SetValue(cb, 0.00005f);

        using (FrameProfile.Measure(FrameProfilePhase.ShadowBindings))
            lighting?.SetShadowMapParameters(cb, Effects.PolyShadowMapParameters);

        cb.DrawIndexedInstanced(baseVertex: 0, startIndex: 0, primitiveCount: _triangleCount, instanceCount: instanceCount);
    }

    private void SetFinishes(ICommandBuffer cb, PolyBasicParameters p, IReadOnlyList<CarFinish?>? finishes)
    {
        var active = Vector4.Zero;
        var scales = Vector4.One;
        var coats = Vector4.Zero;

        for (var slot = 0; finishes is not null && slot < Math.Min(finishes.Count, CarPaint.SlotCount); slot++)
        {
            if (finishes[slot] is not { } finish)
                continue;

            active[slot] = 1f;
            scales[slot] = finish.PatternScale;
            coats[slot] = (float)finish.Coat;

            var (startParameter, middleParameter, endParameter, inkParameter) = slot switch
            {
                0 => (p.FinishStart0, p.FinishMiddle0, p.FinishEnd0, p.FinishInk0),
                1 => (p.FinishStart1, p.FinishMiddle1, p.FinishEnd1, p.FinishInk1),
                2 => (p.FinishStart2, p.FinishMiddle2, p.FinishEnd2, p.FinishInk2),
                _ => (p.FinishStart3, p.FinishMiddle3, p.FinishEnd3, p.FinishInk3)
            };
            startParameter.SetValue(cb, ToVector(finish.Start ?? default, finish.Start is null ? 0f : 1f));
            middleParameter.SetValue(cb, ToVector(finish.Middle ?? default, finish.Middle is null ? 0f : 1f));
            endParameter.SetValue(cb, ToVector(finish.End, (float)finish.Shape));
            inkParameter.SetValue(cb, ToVector(finish.PatternColor, (float)finish.Pattern));
        }

        // Always written: the uniform block outlives the draw.
        p.FinishActive.SetValue(cb, active);

        if (active == Vector4.Zero)
            return;

        p.FinishScales.SetValue(cb, scales);
        p.FinishCoats.SetValue(cb, coats);
        p.FinishCenter.SetValue(cb, _supermesh.BoundsCenter);
        p.FinishHalfSize.SetValue(cb, _supermesh.BoundsHalfSize);
    }

    private static Vector4 ToVector(Color3 color, float w)
        => new(color.R / 255f, color.G / 255f, color.B / 255f, w);

    private void ReleaseUnmanagedResources()
    {
        _vertexBuffer.Dispose();
        _indexBuffer.Dispose();
    }

    private void Dispose(bool disposing)
    {
        ReleaseUnmanagedResources();
    }

    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }
}
