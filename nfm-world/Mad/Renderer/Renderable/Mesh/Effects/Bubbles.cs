using System.Runtime.InteropServices;
using NFMWorld.Graphics;
using NFMWorldLibrary;
using NFMWorldLibrary.FixedMath;
using NFMWorldLibrary.Util;

namespace NFMWorld;

/// <summary>
/// Rising bubble rings for a car that drowned. Mirrors <see cref="Flames"/>'s slot in
/// <see cref="CarVisual"/> but emits bubbles instead of burning wreckage.
/// </summary>
internal sealed class Bubbles : IImmediateRenderElement, IDisposable
{
    private const int Segments = 8;
    private const int Capacity = 64;
    private const int Lifetime = 95;
    private const int EmissionInterval = 4;
    private const int VerticesPerBubble = Segments * 12;

    private readonly record struct Bubble(Vector3 Origin, Vector3 Velocity, float Radius, int StartTick);

    private readonly IGraphicsDevice _graphicsDevice;
    private readonly Bubble[] _bubbles = new Bubble[Capacity];
    private readonly Vector3[] _carPoints;
    private readonly PositionColorVertex[] _vertices = new PositionColorVertex[Capacity * VerticesPerBubble];
    private IBuffer? _vertexBuffer;
    private int _tick;
    private int _lastEmission;
    private int _next;
    private int _sampleCursor;
    private float? _surfaceY;

    public Bubbles(IGraphicsDevice graphicsDevice, Mesh mesh, IReadOnlyList<NFMWorldLibrary.Rad.Rad3dWheelDef> wheels)
    {
        _graphicsDevice = graphicsDevice;

        var points = new List<Vector3>();

        if (mesh.OriginalPolys is not null)
        {
            foreach (var poly in mesh.OriginalPolys)
            {
                if (poly.Points.Length == 0)
                    continue;
                var sum = Vector3.Zero;
                foreach (var point in poly.Points)
                    sum += point;
                points.Add(sum / poly.Points.Length);
            }
        }

        foreach (var wheel in wheels)
            points.Add(new Vector3((float)wheel.Position.X, (float)wheel.Position.Y, (float)wheel.Position.Z));

        _carPoints = points.Count > 0 ? points.ToArray() : [Vector3.Zero];
    }

    public bool HasBubbles => _lastEmission != 0 && _tick - _lastEmission < Lifetime;

    public void GameTick(Vector3 source, f64Euler rotation, int modelRadius, float? waterY, bool emit)
    {
        _tick++;
        _surfaceY = waterY;

        if (!emit || _lastEmission != 0 && _tick - _lastEmission < EmissionInterval)
            return;

        var rotationMatrix = Matrix.CreateFromEuler((Euler)rotation);
        var scale = Math.Clamp(modelRadius, 100, 420);
        var emitted = 0;

        for (var i = 0; i < 4; i++)
        {
            var index = (_sampleCursor + i * 7) % _carPoints.Length;
            var local = _carPoints[index]
                        + new Vector3(
                            (URandom.Single() - 0.5f) * 18f,
                            (URandom.Single() - 0.5f) * 10f,
                            (URandom.Single() - 0.5f) * 18f
                        );
            var origin = source + Vector3.Transform(local, rotationMatrix);

            if (waterY is { } surface && origin.Y <= surface)
                continue;

            var velocity = new Vector3(
                (URandom.Single() - 0.5f) * 42f,
                -120f - URandom.Single() * 150f,
                (URandom.Single() - 0.5f) * 42f
            );
            _bubbles[_next] = new Bubble(origin, velocity, (6f + URandom.Single() * 12f) * (scale / 180f), _tick);
            _next = (_next + 1) % Capacity;
            emitted++;
        }

        _sampleCursor = (_sampleCursor + 3) % _carPoints.Length;

        if (emitted > 0)
            _lastEmission = _tick;
    }

    public void Reset()
    {
        if (_lastEmission == 0)
            return;

        Array.Clear(_bubbles);
        _tick = _lastEmission = _next = _sampleCursor = 0;
    }

    public void Render(ICommandBuffer cb, Camera camera, Lighting? lighting)
    {
        if (!HasBubbles)
            return;

        var vertexCount = 0;
        const float tau = MathF.PI * 2f;

        foreach (var bubble in _bubbles)
        {
            var age = _tick - bubble.StartTick;

            if (bubble.StartTick == 0 || age >= Lifetime)
                continue;

            var world = bubble.Origin + bubble.Velocity * (age / Physics.TargetTps);

            if (_surfaceY is { } surface && world.Y <= surface)
                continue;

            var progress = age / (float)Lifetime;
            var center = Vector3.Transform(world, camera.ViewMatrix);
            var radius = bubble.Radius * (0.75f + progress * 0.5f);
            var innerRadius = radius * 0.58f;
            var midRadius = radius * 0.82f;
            var alpha = (byte)(225f * (1f - progress) * (0.72f + 0.28f * MathF.Sin(progress * MathF.PI)));

            if (alpha == 0)
                continue;

            var coreColor = new Color(238, 255, 255, alpha);
            var rimColor = new Color(145, 226, 248, alpha);

            for (var segment = 0; segment < Segments; segment++)
            {
                var a0 = segment * tau / Segments;
                var a1 = (segment + 1) * tau / Segments;
                var wobble0 = 1f + 0.08f * MathF.Sin(a0 * 3f + bubble.StartTick);
                var wobble1 = 1f + 0.08f * MathF.Sin(a1 * 3f + bubble.StartTick);
                var i0 = center + new Vector3(MathF.Cos(a0), MathF.Sin(a0), 0f) * (innerRadius * wobble0);
                var i1 = center + new Vector3(MathF.Cos(a1), MathF.Sin(a1), 0f) * (innerRadius * wobble1);
                var m0 = center + new Vector3(MathF.Cos(a0), MathF.Sin(a0), 0f) * (midRadius * wobble0);
                var m1 = center + new Vector3(MathF.Cos(a1), MathF.Sin(a1), 0f) * (midRadius * wobble1);
                var o0 = center + new Vector3(MathF.Cos(a0), MathF.Sin(a0), 0f) * (radius * wobble0);
                var o1 = center + new Vector3(MathF.Cos(a1), MathF.Sin(a1), 0f) * (radius * wobble1);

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
        parameters.View.SetValue(cb, Matrix.Identity);
        parameters.Projection.SetValue(cb, camera.ProjectionMatrix);
        cb.Draw(startVertex: 0, primitiveCount: vertexCount / 3);
    }

    public void Dispose()
    {
        _vertexBuffer?.Dispose();
        _vertexBuffer = null;
    }
}
