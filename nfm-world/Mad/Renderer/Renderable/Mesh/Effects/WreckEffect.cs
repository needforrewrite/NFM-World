using System.Runtime.InteropServices;
using NFMWorld.Graphics;
using NFMWorldLibrary.Backend;
using NFMWorldLibrary.Util;

namespace NFMWorld;

/// <summary>Base for cosmetic wreck effects that replace the stock fire.</summary>
internal abstract class WreckEffect(CarVisual visual, IGraphicsDevice device) : CarEffect, IImmediateRenderElement
{
    private PositionColorVertex[] _vertices = [];
    private IBuffer? _buffer;
    private bool _active;

    protected readonly CarVisual Visual = visual;

    /// <summary>Client ticks since the car was wrecked.</summary>
    protected int Age { get; private set; }

    protected int VertexCount { get; private set; }

    protected Vector3 CarPosition => (Vector3)Visual.Position;

    protected Color3 Tint => Visual.Car.Cosmetics.WastedColor;

    protected int PartCount => 1 + Visual.WheelObjects.Count;

    public override bool ReplacesFlames => true;

    internal static CarEffect? Create(CarVisual visual, IGraphicsDevice device) => visual.Car.Undead ? null : visual.Car.Cosmetics
        .Wasted switch
    {
        WastedStyle.Confetti => new WreckConfetti(visual, device),
        WastedStyle.Explosion => new WreckExplosion(visual, device),
        WastedStyle.ShortCircuit => new WreckShortCircuit(visual, device),
        WastedStyle.Frozen => new WreckFrozen(visual, device),
        WastedStyle.Ascend => new WreckAscend(visual, device),
        // TintedFire is the stock fire, recoloured by Flames.
        _ => null
    };

    public override void GameTick(BackendStage? stage)
    {
        // A drowned wreck shows bubbles instead.
        if (!Visual.VisuallyWasted || Visual.Car.CarPhysics.Drowned)
        {
            Reset();

            return;
        }

        if (!_active)
        {
            _active = true;
            Age = 0;
            Start();
        }
        else
        {
            Age++;
        }

        Update();
    }

    public override void Reset()
    {
        if (!_active)
            return;

        _active = false;
        Age = 0;
        Stop();
    }

    public override void Submit(RenderQueue queue)
    {
        if (_active && Visual.VisuallyWasted)
            queue.AddImmediate(SortKey.Create(RenderBucket.WreckEffect), this);
    }

    protected virtual void Start()
    {
    }

    protected virtual void Update()
    {
    }

    protected virtual void Stop()
    {
    }

    public abstract void Render(ICommandBuffer cb, Camera camera, Lighting? lighting);

    /// <summary>Part 0 is the body, the rest are wheels. The transform is relative to the car.</summary>
    protected Mesh Part(int index, out Matrix toCar)
    {
        if (index == 0)
        {
            toCar = Matrix.Identity;

            return Visual.Mesh;
        }

        var wheel = Visual.WheelObjects[index - 1];
        toCar = Matrix.Invert(Visual.MatrixWorld, out var inverse) && wheel.MatrixWorld.M44 != 0
            ? wheel.MatrixWorld * inverse
            : Matrix.CreateTranslation((Vector3)wheel.Position);

        return wheel.Mesh;
    }

    protected int CountCarVertices()
    {
        var count = 0;

        for (var part = 0; part < PartCount; part++)
        {
            foreach (var poly in Part(part, out _).Polys)
                count += poly.Triangles.Length;
        }

        return count;
    }

    protected void GetCarBounds(out Vector3 min, out Vector3 max)
    {
        min = new Vector3(float.MaxValue);
        max = new Vector3(float.MinValue);

        foreach (var poly in Visual.Mesh.Polys)
        {
            foreach (var point in poly.Points)
            {
                min = Vector3.Min(min, point);
                max = Vector3.Max(max, point);
            }
        }

        if (min.X > max.X)
            min = max = Vector3.Zero;
    }

    protected void EnsureCapacity(int vertices)
    {
        if (vertices <= _vertices.Length)
            return;

        _vertices = new PositionColorVertex[vertices];
        _buffer?.Dispose();
        _buffer = null;
    }

    protected void Begin() => VertexCount = 0;

    protected void Triangle(Vector3 a, Vector3 b, Vector3 c, Color color)
    {
        if (VertexCount + 3 > _vertices.Length)
            return;

        _vertices[VertexCount++] = new(a, color);
        _vertices[VertexCount++] = new(b, color);
        _vertices[VertexCount++] = new(c, color);
    }

    protected void Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Color color)
    {
        Triangle(a, b, c, color);
        Triangle(a, c, d, color);
    }

    protected bool Upload(ICommandBuffer cb)
    {
        if (VertexCount == 0)
            return false;

        _buffer ??= device.CreateBuffer(
            new BufferDesc(BufferKind.Vertex, BufferUsage.Dynamic, _vertices.Length * PositionColorVertex.Stride)
        );
        cb.UpdateBuffer(_buffer, MemoryMarshal.AsBytes(_vertices.AsSpan(0, VertexCount)));

        return true;
    }

    protected void Draw(
        ICommandBuffer cb,
        Camera camera,
        IPipelineState pipeline,
        in Matrix world,
        int start,
        int count
    )
    {
        if (count == 0)
            return;

        cb.SetPipeline(pipeline);
        cb.SetVertexBuffer(0, _buffer!, PositionColorVertex.Stride);

        var parameters = Effects.ParticleParameters;
        parameters.World.SetValue(cb, world);
        parameters.View.SetValue(cb, camera.ViewMatrix);
        parameters.Projection.SetValue(cb, camera.ProjectionMatrix);
        cb.Draw(startVertex: start, primitiveCount: count / 3);
    }

    /// <summary>Cheap two-sided flat shading for unlit geometry.</summary>
    protected static Color Shade(Vector3 color, Vector3 normal, float alpha = 1f)
    {
        var length = normal.Length();
        var light = length > 0.0001f ? MathF.Abs(normal.X * 0.3f + normal.Y * 0.9f + normal.Z * 0.3f) / length : 1f;

        return new Color(color * (0.6f + 0.4f * MathF.Min(1f, light)), alpha);
    }

    public override void Dispose()
    {
        _buffer?.Dispose();
        _buffer = null;
    }
}
