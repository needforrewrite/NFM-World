using System.Runtime.InteropServices;
using NFMWorld.Graphics;
using NFMWorldLibrary;

namespace NFMWorld;

internal sealed class WreckSmoke(IGraphicsDevice graphicsDevice) : IImmediateRenderElement, IDisposable
{
    private const int EmissionInterval = 8;
    private const int Lifetime = 96;
    private const int PuffCapacity = (Lifetime + EmissionInterval - 1) / EmissionInterval;

    private static readonly Vector2[] Corners =
    [
        new(1f, 0.18f), new(0.58f, 0.81f), new(-0.15f, 0.97f), new(-0.78f, 0.56f),
        new(-0.98f, -0.22f), new(-0.42f, -0.91f), new(0.35f, -0.86f), new(0.9f, -0.42f)
    ];

    private readonly record struct Puff(Vector3 Origin, Vector3 Velocity, float Radius, float Growth, int StartTick);

    private readonly Puff[] _puffs = new Puff[PuffCapacity];
    private readonly PositionColorVertex[] _vertices = new PositionColorVertex[PuffCapacity * (Corners.Length - 2) * 3];
    private IBuffer? _vertexBuffer;
    private int _tick;
    private int _lastEmission;
    private int _nextPuff;

    public bool HasPuffs => _lastEmission != 0 && _tick - _lastEmission < Lifetime;

    public void GameTick(Vector3 wreckPosition, int modelRadius, bool emit)
    {
        _tick++;

        if (!emit || _lastEmission != 0 && _tick - _lastEmission < EmissionInterval)
            return;

        var scale = Math.Clamp(modelRadius, 120, 450);
        var origin = wreckPosition
                     + scale
                     * new Vector3(
                         URandom.Single() * 0.4f - 0.2f,
                         -0.3f,
                         URandom.Single() * 0.4f - 0.2f
                     );
        var velocity = new Vector3(35f + URandom.Single() * 45f, -180f - URandom.Single() * 110f, URandom.Single() * 45f);
        _puffs[_nextPuff] = new Puff(origin, velocity, scale * (0.08f + URandom.Single() * 0.06f), scale * 0.27f, _tick);
        _nextPuff = (_nextPuff + 1) % PuffCapacity;
        _lastEmission = _tick;
    }

    public void Reset()
    {
        if (_lastEmission == 0)
            return;

        Array.Clear(_puffs);
        _tick = _lastEmission = _nextPuff = 0;
    }

    public void Render(ICommandBuffer cb, Camera camera, Lighting? lighting)
    {
        if (!HasPuffs)
            return;

        var vertexCount = 0;

        foreach (var puff in _puffs)
        {
            var age = _tick - puff.StartTick;

            if (puff.StartTick == 0 || age >= Lifetime)
                continue;

            var progress = age / (float)Lifetime;
            var center = Vector3.Transform(puff.Origin + puff.Velocity * (age / Physics.TargetTps), camera.ViewMatrix);
            var radius = puff.Radius + puff.Growth * progress;
            var color = new Color(0.055f, 0.06f, 0.07f, 0.72f * (1f - progress));
            var first = center + new Vector3(Corners[0] * radius, 0);
            var previous = center + new Vector3(Corners[1] * radius, 0);

            for (var i = 2; i < Corners.Length; i++)
            {
                var next = center + new Vector3(Corners[i] * radius, 0);
                _vertices[vertexCount++] = new(first, color);
                _vertices[vertexCount++] = new(previous, color);
                _vertices[vertexCount++] = new(next, color);
                previous = next;
            }
        }

        _vertexBuffer ??= graphicsDevice.CreateBuffer(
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
