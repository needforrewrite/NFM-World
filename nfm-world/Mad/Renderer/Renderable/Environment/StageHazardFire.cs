using System.Diagnostics;
using System.Runtime.InteropServices;
using NFMWorld.Graphics;
using NFMWorldLibrary;
using NFMWorldLibrary.Backend;

namespace NFMWorld;

/// <summary>
/// Draws a stage's <c>deathzone</c> fire with the same flame triangles the wasted-car effect
/// uses (<see cref="DeathFlameGeometry"/>). Anchors are fixed per particle, so only the tips
/// flicker like a car's fire; rebuilds at phy's original 21 Hz flame rate.
/// </summary>
internal sealed class StageHazardFire(IGraphicsDevice graphicsDevice, BackendStage stage)
    : IImmediateRenderElement, IDisposable
{
    private const float RebuildRate = 21f;
    private const int MaxDiscSegments = 48;
    private const float BaseFlameWidth = 140f;

    private readonly long _started = Stopwatch.GetTimestamp();

    private PositionColorVertex[] _vertices = new PositionColorVertex[4096];
    private int _vertexCount;
    private int _builtStep = -1;

    private IBuffer? _vertexBuffer;
    private int _bufferBytes;

    public void Render(ICommandBuffer cb, Camera camera, Lighting? _)
    {
        var zones = stage.StageLoader.DeathZones;

        if (zones.Count == 0)
            return;

        var step = (int)(Stopwatch.GetElapsedTime(_started).TotalSeconds * RebuildRate);

        if (step != _builtStep)
        {
            Rebuild(zones, step);
            _builtStep = step;
        }

        if (_vertexCount == 0)
            return;

        var byteCount = _vertexCount * PositionColorVertex.Stride;

        if (_vertexBuffer is null || byteCount > _bufferBytes)
        {
            _vertexBuffer?.Dispose();
            _bufferBytes = Math.Max(byteCount, 4096);
            _vertexBuffer = graphicsDevice.CreateBuffer(
                new BufferDesc(BufferKind.Vertex, BufferUsage.Dynamic, _bufferBytes)
            );
        }

        cb.UpdateBuffer(_vertexBuffer, MemoryMarshal.AsBytes(_vertices.AsSpan(0, _vertexCount)));
        cb.SetPipeline(Effects.ParticleDepthReadPipeline);
        cb.SetVertexBuffer(0, _vertexBuffer, PositionColorVertex.Stride);

        var parameters = Effects.ParticleParameters;
        parameters.World.SetValue(cb, Matrix.Identity);
        parameters.View.SetValue(cb, camera.ViewMatrix);
        parameters.Projection.SetValue(cb, camera.ProjectionMatrix);
        cb.Draw(startVertex: 0, primitiveCount: _vertexCount / 3);
    }

    private void Rebuild(IReadOnlyList<DeathZone> zones, int step)
    {
        _vertexCount = 0;

        for (var zoneIndex = 0; zoneIndex < zones.Count; zoneIndex++)
        {
            var zone = zones[zoneIndex];

            if (!zone.Fire || zone.Radius <= 0 || zone.FireParticles <= 0)
                continue;

            var outerColor = zone.FireColor ?? World.FlameOuter;
            var innerColor = zone.FireColor is { } custom ? Lighten(custom) : World.FlameInner;

            AddGroundRings(zone, step, outerColor, innerColor);
            AddFlames(zone, zoneIndex, outerColor, innerColor);
        }
    }

    /// <summary>The old soft outer disc plus a brighter inner disc, restored.</summary>
    private void AddGroundRings(DeathZone zone, int step, Color3 outerColor, Color3 innerColor)
    {
        var outerTint = DeathFlameGeometry.Tint(outerColor);
        var innerTint = DeathFlameGeometry.Tint(innerColor);
        var segments = Math.Clamp(zone.Radius / 60, 12, MaxDiscSegments);
        var pulse = 0.5f + 0.5f * MathF.Sin(step * 0.08f + zone.X * 0.05f + zone.Z * 0.03f);

        var outerGlow = new Color(
            outerTint.R,
            outerTint.G,
            outerTint.B,
            (byte)(255 * (0.12f + 0.05f * pulse))
        );
        var innerGlow = new Color(
            innerTint.R,
            innerTint.G,
            innerTint.B,
            (byte)(255 * (0.10f + 0.04f * (1f - pulse)))
        );

        var centerY = zone.Y - 4f;
        var center = new Vector3(zone.X, centerY, zone.Z);
        var radius = (float)zone.Radius;
        AddDisc(center, radius, segments, outerGlow);

        var innerCenter = new Vector3(zone.X, zone.Y - 6f, zone.Z);
        AddDisc(innerCenter, radius * 0.55f, segments, innerGlow);
    }

    private void AddDisc(Vector3 center, float radius, int segments, Color color)
    {
        for (var i = 0; i < segments; i++)
        {
            var a0 = i * MathF.Tau / segments;
            var a1 = (i + 1) * MathF.Tau / segments;
            var p0 = center + new Vector3(MathF.Cos(a0) * radius, 0f, MathF.Sin(a0) * radius);
            var p1 = center + new Vector3(MathF.Cos(a1) * radius, 0f, MathF.Sin(a1) * radius);
            Add(center, color);
            Add(p0, color);
            Add(p1, color);
        }
    }

    private void AddFlames(DeathZone zone, int zoneIndex, Color3 outerColor3, Color3 innerColor3)
    {
        var count = Math.Clamp(zone.FireParticles, 1, DeathZone.MaxFireParticles);
        var radius = (float)zone.Radius;
        var outer = DeathFlameGeometry.Tint(outerColor3);
        var inner = DeathFlameGeometry.Tint(innerColor3);

        // The layout is seeded, not re-rolled: the anchors stay put and only the tips flicker,
        // which is what the car's wasted-fire effect does.
        var layout = new URandom(
            (long)zoneIndex * 0x9E3779B9L
            ^ ((long)zone.X << 32)
            ^ (uint)zone.Z
        );

        for (var i = 0; i < count; i++)
        {
            var angle = (float)layout.NextDouble() * MathF.Tau;
            var distance = MathF.Sqrt((float)layout.NextDouble()) * radius * 0.92f;
            var basePoint = new Vector3(
                zone.X + MathF.Cos(angle) * distance,
                zone.Y - 6f,
                zone.Z + MathF.Sin(angle) * distance
            );

            var directionAngle = (float)layout.NextDouble() * MathF.Tau;
            var direction = new Vector3(MathF.Cos(directionAngle), 0f, MathF.Sin(directionAngle));
            var width = BaseFlameWidth * (0.65f + (float)layout.NextDouble() * 0.7f);
            var span = direction * width;
            var half = span * 0.5f;

            var outer0 = basePoint - half;
            var outer1 = basePoint + half;
            var deltaX = MathF.Abs(span.X);
            var deltaZ = MathF.Abs(span.Z);

            // Same per-rebuild jitter as Flames: the two anchors and the midpoint stay fixed.
            var jitterX = (int)(deltaX / 3f * (0.5f - URandom.Single()));
            var jitterZ = (int)(deltaZ / 3f * (0.5f - URandom.Single()));
            var tipHeight = (int)((deltaX + deltaZ) / 1.5f * (URandom.Single() / 2f + 0.5f));

            var outer2 = basePoint + new Vector3(jitterX, -tipHeight, jitterZ);
            var inner2 = basePoint + new Vector3(jitterX, -tipHeight * 0.8f, jitterZ);

            EnsureCapacity(9);
            _vertexCount = DeathFlameGeometry.Write(
                _vertices,
                _vertexCount,
                outer0,
                outer1,
                outer2,
                outer0,
                outer1,
                inner2,
                outer,
                inner
            );
        }
    }

    private static Color3 Lighten(Color3 color)
        => new(
            (short)Math.Min(255, color.R + (255 - color.R) / 2),
            (short)Math.Min(255, color.G + (255 - color.G) / 2),
            (short)Math.Min(255, color.B + (255 - color.B) / 2)
        );

    private void EnsureCapacity(int additional)
    {
        var required = _vertexCount + additional;

        if (required <= _vertices.Length)
            return;

        var size = _vertices.Length;

        while (size < required)
            size *= 2;

        Array.Resize(ref _vertices, size);
    }

    private void Add(Vector3 position, Color color)
    {
        EnsureCapacity(1);
        _vertices[_vertexCount++] = new PositionColorVertex(position, color);
    }

    public void Dispose() => _vertexBuffer?.Dispose();
}
