using System.Runtime.InteropServices;
using NFMWorld.Graphics;
using NFMWorldLibrary;

namespace NFMWorld;

/// <summary>
/// Sharp foam rings and spray droplets for cars entering or moving through water.
/// Rendered as flat, bright polygon shards to match the rest of the NFM effects.
/// </summary>
internal sealed class WaterRipples : IImmediateRenderElement, IDisposable
{
    private const int RippleSegments = 20;
    private const int RippleCapacity = 64;
    private const int DropCapacity = 200;
    private const int RippleVertices = RippleSegments * 12;
    private const int DropVertices = 6;
    private const float Gravity = 760f;

    private readonly record struct Ripple(
        Vector3 Center,
        float StartRadius,
        float EndRadius,
        float Thickness,
        float Alpha,
        int StartTick,
        int Duration,
        int Seed,
        bool Foam
    );

    private readonly record struct Drop(
        Vector3 Origin,
        Vector3 Velocity,
        float Size,
        int StartTick,
        int Duration,
        float SurfaceY,
        byte Kind
    );

    private readonly IGraphicsDevice _graphicsDevice;
    private readonly Ripple[] _ripples = new Ripple[RippleCapacity];
    private readonly Drop[] _drops = new Drop[DropCapacity];
    private readonly PositionColorVertex[] _vertices =
        new PositionColorVertex[RippleCapacity * RippleVertices + DropCapacity * DropVertices];

    private IBuffer? _vertexBuffer;
    private int _tick;
    private int _nextRipple;
    private int _nextDrop;

    public WaterRipples(IGraphicsDevice graphicsDevice)
    {
        _graphicsDevice = graphicsDevice;
    }

    public bool HasRipples
    {
        get
        {
            foreach (var ripple in _ripples)
                if (ripple.Duration > 0 && _tick - ripple.StartTick < ripple.Duration)
                    return true;

            foreach (var drop in _drops)
                if (drop.Duration > 0 && _tick - drop.StartTick < drop.Duration)
                    return true;

            return false;
        }
    }

    public void GameTick() => _tick++;

    public void AddSplash(Vector3 center, float waterY, float carRadius, float strength, Vector3 velocity = default)
    {
        var surface = waterY - 24f;
        var scale = Math.Clamp(strength, 0.5f, 2.8f);
        var radius = Math.Clamp(carRadius * 0.55f, 70f, 170f);
        center.Y = surface;

        AddRipple(
            center,
            radius * 0.22f,
            radius * 1.6f + 55f * scale,
            radius * 0.52f + 20f * scale,
            0.86f,
            46,
            0,
            true
        );
        AddRipple(
            center,
            radius * 0.42f,
            radius * 2.25f + 90f * scale,
            12f + 10f * scale,
            0.72f,
            72,
            4,
            false
        );
        AddRipple(
            center,
            radius * 0.85f,
            radius * 2.85f + 120f * scale,
            7f + 5f * scale,
            0.44f,
            86,
            12,
            false
        );

        var count = Math.Clamp((int)(24 + scale * 30f), 24, 96);

        for (var i = 0; i < count; i++)
        {
            var angle = URandom.Single() * MathF.PI * 2f;
            var radial = (55f + URandom.Single() * 180f) * scale;
            var upward = -(150f + URandom.Single() * 340f) * (0.75f + scale * 0.45f);
            var origin = new Vector3(
                center.X + MathF.Cos(angle) * radius * URandom.Single() * 0.55f,
                waterY - 10f,
                center.Z + MathF.Sin(angle) * radius * URandom.Single() * 0.55f
            );
            var dropVelocity = velocity * 0.4f
                               + new Vector3(
                                   MathF.Cos(angle) * radial,
                                   upward,
                                   MathF.Sin(angle) * radial
                               );
            if (i < 8)
                dropVelocity.Y *= 1.35f;

            AddDrop(
                origin,
                dropVelocity,
                (6f + URandom.Single() * 12f) * (0.7f + scale * 0.35f),
                waterY,
                34 + (int)(URandom.Single() * 28f),
                (byte)(URandom.Boolean() ? 1 : 0)
            );
        }
    }

    public void AddWheelSplash(Vector3 center, float waterY, float strength, Vector3 velocity)
    {
        var surface = waterY - 24f;
        var scale = Math.Clamp(strength, 0.35f, 2.2f);
        center.Y = surface;
        AddRipple(center, 6f, 34f + 28f * scale, 8f + 8f * scale, 0.78f, 34, 0, false);
        AddRipple(center, 16f, 58f + 42f * scale, 6f + 5f * scale, 0.45f, 48, 4, false);

        var count = Math.Clamp((int)(8 + scale * 10f), 8, 28);

        for (var i = 0; i < count; i++)
        {
            var angle = URandom.Single() * MathF.PI * 2f;
            var radial = (35f + URandom.Single() * 90f) * scale;
            AddDrop(
                new Vector3(center.X, waterY - 10f, center.Z),
                velocity * 0.3f
                + new Vector3(
                    MathF.Cos(angle) * radial,
                    -(90f + URandom.Single() * 170f) * (0.7f + scale * 0.35f),
                    MathF.Sin(angle) * radial
                ),
                (4f + URandom.Single() * 8f) * (0.7f + scale * 0.3f),
                waterY,
                26 + (int)(URandom.Single() * 18f),
                (byte)(URandom.Boolean() ? 1 : 0)
            );
        }
    }

    public void AddWake(Vector3 center, float waterY, float radius, float strength, Vector3 velocity = default)
    {
        var surface = waterY - 24f;
        var scale = Math.Clamp(strength, 0.25f, 1.6f);
        center.Y = surface;
        AddRipple(center, radius * 0.3f, radius * 1.35f, 10f + 8f * scale, 0.62f, 36, 0, false);
        AddRipple(center, radius * 0.6f, radius * 1.8f, 6f + 4f * scale, 0.36f, 50, 5, false);

        var count = Math.Clamp((int)(6 + scale * 8f), 6, 18);

        for (var i = 0; i < count; i++)
        {
            var angle = URandom.Single() * MathF.PI * 2f;
            var radial = (25f + URandom.Single() * 65f) * scale;
            AddDrop(
                new Vector3(center.X, waterY - 10f, center.Z),
                velocity * 0.25f
                + new Vector3(
                    MathF.Cos(angle) * radial,
                    -(70f + URandom.Single() * 120f) * (0.65f + scale * 0.3f),
                    MathF.Sin(angle) * radial
                ),
                (4f + URandom.Single() * 7f) * (0.65f + scale * 0.3f),
                waterY,
                24 + (int)(URandom.Single() * 14f),
                (byte)(URandom.Boolean() ? 1 : 0)
            );
        }
    }

    private void AddRipple(
        Vector3 center,
        float startRadius,
        float endRadius,
        float thickness,
        float alpha,
        int duration,
        int delay,
        bool foam
    )
    {
        _ripples[_nextRipple] = new Ripple(
            center,
            startRadius,
            endRadius,
            thickness,
            alpha,
            _tick + delay,
            duration,
            URandom.Int(0, 10000),
            foam
        );
        _nextRipple = (_nextRipple + 1) % RippleCapacity;
    }

    private void AddDrop(Vector3 origin, Vector3 velocity, float size, float surfaceY, int duration, byte kind)
    {
        _drops[_nextDrop] = new Drop(origin, velocity, size, _tick, duration, surfaceY, kind);
        _nextDrop = (_nextDrop + 1) % DropCapacity;
    }

    public void Render(ICommandBuffer cb, Camera camera, Lighting? lighting)
    {
        if (!HasRipples)
            return;

        var vertexCount = 0;
        const float tau = MathF.PI * 2f;
        Matrix.Invert(camera.ViewMatrix, out var inverseView);
        var cameraRight = Vector3.TransformNormal(Vector3.UnitX, inverseView);
        var cameraUp = Vector3.TransformNormal(Vector3.UnitY, inverseView);

        foreach (var ripple in _ripples)
        {
            var age = _tick - ripple.StartTick;

            if (age < 0 || age >= ripple.Duration)
                continue;

            var progress = age / (float)ripple.Duration;
            var radius = ripple.StartRadius
                         + MathF.Sqrt(progress) * (ripple.EndRadius - ripple.StartRadius);
            var thickness = ripple.Thickness * (0.75f + 0.25f * (1f - progress));
            var inner = MathF.Max(0f, radius - thickness * 0.5f);
            var outer = radius + thickness * 0.5f;
            var alpha = (byte)(255f * ripple.Alpha * (1f - progress * progress));

            if (alpha == 0)
                continue;

            var coreColor = ripple.Foam ? new Color(255, 255, 255, alpha) : new Color(238, 252, 255, alpha);
            var rimAlpha = (byte)(alpha * (ripple.Foam ? 0.72f : 0.82f));
            var rimColor = ripple.Foam ? new Color(175, 238, 252, rimAlpha) : new Color(118, 220, 245, rimAlpha);

            for (var segment = 0; segment < RippleSegments; segment++)
            {
                var a0 = segment * tau / RippleSegments;
                var a1 = (segment + 1) * tau / RippleSegments;
                var jitter0 = 1f
                              + 0.075f * MathF.Sin(a0 * 3f + ripple.Seed)
                              + 0.03f * MathF.Sin(a0 * 5f - ripple.Seed * 1.7f);
                var jitter1 = 1f
                              + 0.075f * MathF.Sin(a1 * 3f + ripple.Seed)
                              + 0.03f * MathF.Sin(a1 * 5f - ripple.Seed * 1.7f);

                var i0 = RingPoint(ripple.Center, inner * jitter0, a0);
                var i1 = RingPoint(ripple.Center, inner * jitter1, a1);
                var m0 = RingPoint(ripple.Center, radius * jitter0, a0);
                var m1 = RingPoint(ripple.Center, radius * jitter1, a1);
                var o0 = RingPoint(ripple.Center, outer * jitter0, a0);
                var o1 = RingPoint(ripple.Center, outer * jitter1, a1);

                _vertices[vertexCount++] = new PositionColorVertex(i0, coreColor);
                _vertices[vertexCount++] = new PositionColorVertex(m0, coreColor);
                _vertices[vertexCount++] = new PositionColorVertex(m1, coreColor);
                _vertices[vertexCount++] = new PositionColorVertex(i0, coreColor);
                _vertices[vertexCount++] = new PositionColorVertex(m1, coreColor);
                _vertices[vertexCount++] = new PositionColorVertex(i1, coreColor);

                _vertices[vertexCount++] = new PositionColorVertex(m0, rimColor);
                _vertices[vertexCount++] = new PositionColorVertex(o0, rimColor);
                _vertices[vertexCount++] = new PositionColorVertex(o1, rimColor);
                _vertices[vertexCount++] = new PositionColorVertex(m0, rimColor);
                _vertices[vertexCount++] = new PositionColorVertex(o1, rimColor);
                _vertices[vertexCount++] = new PositionColorVertex(m1, rimColor);
            }
        }

        foreach (var drop in _drops)
        {
            var age = _tick - drop.StartTick;

            if (age < 0 || age >= drop.Duration)
                continue;

            var t = age / (float)Physics.TargetTps;
            var world = drop.Origin + drop.Velocity * t + new Vector3(0f, 0.5f * Gravity * t * t, 0f);

            if (world.Y >= drop.SurfaceY)
                continue;

            var progress = age / (float)drop.Duration;
            var alpha = (byte)(245f * (1f - progress * 0.8f));

            if (alpha == 0)
                continue;

            var velocity = drop.Velocity + new Vector3(0f, Gravity * t, 0f);
            var direction = new Vector2(Vector3.Dot(velocity, cameraRight), Vector3.Dot(velocity, cameraUp));
            direction = direction.LengthSquared() > 1e-4f ? Vector2.Normalize(direction) : Vector2.UnitY;
            var dirWorld = cameraRight * direction.X + cameraUp * direction.Y;
            var sideWorld = cameraRight * -direction.Y + cameraUp * direction.X;
            var length = drop.Size * (1.35f + (drop.Kind == 1 ? 0.75f : 0.25f)) * (0.8f + 0.4f * (1f - progress));
            var width = drop.Size * (0.45f + 0.35f * (1f - progress));
            var tip = world + dirWorld * length;
            var left = world + sideWorld * width - dirWorld * width * 0.55f;
            var tail = world - dirWorld * width * 0.8f;
            var right = world - sideWorld * width - dirWorld * width * 0.55f;
            var color = drop.Kind == 1
                ? new Color(250, 255, 255, alpha)
                : new Color(155, 232, 250, alpha);

            _vertices[vertexCount++] = new PositionColorVertex(tip, color);
            _vertices[vertexCount++] = new PositionColorVertex(left, color);
            _vertices[vertexCount++] = new PositionColorVertex(tail, color);
            _vertices[vertexCount++] = new PositionColorVertex(tip, color);
            _vertices[vertexCount++] = new PositionColorVertex(tail, color);
            _vertices[vertexCount++] = new PositionColorVertex(right, color);
        }

        if (vertexCount == 0)
            return;

        _vertexBuffer ??= _graphicsDevice.CreateBuffer(
            new BufferDesc(BufferKind.Vertex, BufferUsage.Dynamic, _vertices.Length * PositionColorVertex.Stride)
        );
        cb.UpdateBuffer(_vertexBuffer, MemoryMarshal.AsBytes(_vertices.AsSpan(0, vertexCount)));
        cb.SetPipeline(Effects.ParticleDepthReadPipeline);
        cb.SetVertexBuffer(0, _vertexBuffer, PositionColorVertex.Stride);

        var parameters = Effects.ParticleParameters;
        parameters.World.SetValue(cb, Matrix.Identity);
        parameters.View.SetValue(cb, camera.ViewMatrix);
        parameters.Projection.SetValue(cb, camera.ProjectionMatrix);
        cb.Draw(startVertex: 0, primitiveCount: vertexCount / 3);
    }

    private static Vector3 RingPoint(Vector3 center, float radius, float angle)
        => center + new Vector3(MathF.Cos(angle) * radius, 0f, MathF.Sin(angle) * radius);

    public void Dispose()
    {
        _vertexBuffer?.Dispose();
        _vertexBuffer = null;
    }
}
