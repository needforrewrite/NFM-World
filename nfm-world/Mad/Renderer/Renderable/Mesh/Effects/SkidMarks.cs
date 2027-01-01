using System.Runtime.InteropServices;
using NFMWorld.Graphics;

namespace NFMWorld;

/// <summary>Tyre marks laid on the ground, kept in a ring buffer.</summary>
internal sealed class SkidMarks : IImmediateRenderElement, IDisposable
{
    private const int Capacity = 384;
    private const int Wheels = 4;
    private const int VerticesPerMark = 6;
    private const int Lifetime = 380;
    private const int FadeTicks = 150;
    private const float SegmentLength = 80;
    private const float Lift = 2.5f;
    private const float Opacity = 0.65f;

    private struct Mark
    {
        public Vector3 Start;
        public Vector3 End;
        public Vector3 Side;
        public float Opacity;
        public int Born;
        public bool Live;
    }

    private readonly Mark[] _marks = new Mark[Capacity];
    private readonly PositionColorVertex[] _vertices = new PositionColorVertex[Capacity * VerticesPerMark];
    private readonly IBuffer _vertexBuffer;
    private readonly Vector3[] _last = new Vector3[Wheels];
    private readonly bool[] _touching = new bool[Wheels];

    // The mark each wheel is still extending, or -1.
    private readonly int[] _open = [-1, -1, -1, -1];
    private readonly Color3 _color;
    private int _next;
    private int _tick;
    private int _lastBorn = -Lifetime;
    private int _vertexCount;
    private bool _dirty;

    public SkidMarks(IGraphicsDevice device, Color3 color)
    {
        _color = color;
        var maxBytes = _vertices.Length * PositionColorVertex.Stride;
        _vertexBuffer = device.CreateBuffer(
            new BufferDesc(BufferKind.Vertex, BufferUsage.Dynamic, maxBytes),
            new byte[maxBytes]
        );
    }

    public bool Visible => _vertexCount > 0;

    /// <summary>Records that a wheel is skidding at <paramref name="contact"/> this tick.</summary>
    public void Add(int wheel, Vector3 contact, float halfWidth, float opacity)
    {
        contact.Y -= Lift;

        if (!_touching[wheel])
        {
            _touching[wheel] = true;
            _last[wheel] = contact;
            _open[wheel] = -1;

            return;
        }

        var index = _open[wheel];
        var start = index >= 0 ? _marks[index].Start : _last[wheel];
        var delta = contact - start;
        var side = new Vector3(-delta.Z, 0, delta.X);
        var length = side.Length();

        if (length < 1)
            return;

        if (index < 0)
        {
            index = _next;
            _next = (_next + 1) % Capacity;

            // The ring wrapped onto a mark another wheel is still extending.
            for (var i = 0; i < Wheels; i++)
            {
                if (_open[i] == index)
                    _open[i] = -1;
            }

            _open[wheel] = index;
        }

        _marks[index] = new Mark
        {
            Start = start,
            End = contact,
            Side = side * (halfWidth / length),
            Opacity = opacity,
            Born = _tick,
            Live = true
        };
        _last[wheel] = contact;
        _lastBorn = _tick;
        _dirty = true;

        if (length >= SegmentLength)
            _open[wheel] = -1;
    }

    public void Release(int wheel)
    {
        _touching[wheel] = false;
        _open[wheel] = -1;
    }

    public void GameTick()
    {
        _tick++;

        // Colours only change while something is fading.
        var fading = false;

        for (var i = 0; i < Capacity && !fading; i++)
        {
            fading = _marks[i].Live && _tick - _marks[i].Born > Lifetime - FadeTicks;
        }

        if (!_dirty && !fading)
            return;

        if (_tick - _lastBorn > Lifetime + 1)
        {
            _vertexCount = 0;
            _dirty = false;

            for (var i = 0; i < Capacity; i++)
                _marks[i].Live = false;

            return;
        }

        Build();
    }

    private void Build()
    {
        _vertexCount = 0;

        for (var i = 0; i < Capacity; i++)
        {
            ref var mark = ref _marks[i];

            if (!mark.Live)
                continue;

            var age = _tick - mark.Born;

            if (age >= Lifetime)
            {
                mark.Live = false;

                continue;
            }

            var fade = Math.Min(1f, (Lifetime - age) / (float)FadeTicks);
            var color = new Color(_color.R / 255f, _color.G / 255f, _color.B / 255f, Opacity * mark.Opacity * fade);
            var a = new PositionColorVertex(mark.Start - mark.Side, color);
            var b = new PositionColorVertex(mark.Start + mark.Side, color);
            var c = new PositionColorVertex(mark.End + mark.Side, color);
            var d = new PositionColorVertex(mark.End - mark.Side, color);
            _vertices[_vertexCount++] = a;
            _vertices[_vertexCount++] = b;
            _vertices[_vertexCount++] = c;
            _vertices[_vertexCount++] = a;
            _vertices[_vertexCount++] = c;
            _vertices[_vertexCount++] = d;
        }

        _dirty = true;
    }

    public void Clear()
    {
        Array.Clear(_marks);

        for (var i = 0; i < Wheels; i++)
            Release(i);

        _vertexCount = 0;
        _dirty = false;
        _lastBorn = _tick - Lifetime;
    }

    public void Render(ICommandBuffer cb, Camera camera, Lighting? _)
    {
        if (_vertexCount == 0)
            return;

        if (_dirty)
        {
            cb.UpdateBuffer(_vertexBuffer, MemoryMarshal.AsBytes(_vertices.AsSpan(0, _vertexCount)));
            _dirty = false;
        }

        var p = Effects.ParticleParameters;

        cb.SetPipeline(Effects.ParticleBehindCarsPipeline);
        cb.SetVertexBuffer(0, _vertexBuffer, PositionColorVertex.Stride);

        p.World.SetValue(cb, Matrix.Identity);
        p.View.SetValue(cb, camera.ViewMatrix);
        p.Projection.SetValue(cb, camera.ProjectionMatrix);

        cb.Draw(startVertex: 0, primitiveCount: _vertexCount / 3);
    }

    public void Dispose() => _vertexBuffer.Dispose();
}
