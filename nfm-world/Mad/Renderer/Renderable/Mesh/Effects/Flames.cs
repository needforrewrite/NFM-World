using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using NFMWorld.Graphics;
using NFMWorldLibrary;
using NFMWorldLibrary.Rad;

namespace NFMWorld;

public enum CarDestructionStage
{
    None,
    WhiteSparks,
    Fire
}

public class Flames : IDisposable, IImmediateRenderElement
{
    private int _embos;
    private readonly CarVisual _car;
    private readonly IGraphicsDevice _graphicsDevice;
    private int[] _pa, _pb;

    private PositionColorVertex[] _triangles;
    private readonly Vector3[] _sparkPoints;

    private int _vertexCount;

    // Upload happens in Render() rather than GameTick() - see Sparks.cs's identical pattern for why.
    private bool _dirty;
    private readonly IBuffer _vertexBuffer;

    private int _tick;

    internal WreckSmoke? Smoke { get; private set; }

    public CarDestructionStage DestructionStage => !_car.VisuallyWasted || _embos == 0
        ? CarDestructionStage.None
        : _embos < 16
            ? CarDestructionStage.WhiteSparks
            : CarDestructionStage.Fire;

    public void Reset()
    {
        _embos = 0;
        _tick = 0;
        _vertexCount = 0;
        _dirty = false;
        Smoke?.Reset();
        _car.Mesh.Expand = false;
        _car.Mesh.Darken = 1;
    }

    public Flames(CarVisual car, IGraphicsDevice graphicsDevice, int polyCapacity = 0)
    {
        _car = car;
        _graphicsDevice = graphicsDevice;

        var capacity = Math.Max(car.Mesh.Polys.Length, polyCapacity);
        _pa = new int[capacity];
        _pb = new int[capacity];

        var sparkVertexCount = 0;
        var maxPoints = 0;

        foreach (var poly in car.Mesh.Polys)
        {
            if (poly.PolyType == PolyType.Glass)
                continue;
            sparkVertexCount += poly.Triangles.Length;
            maxPoints = Math.Max(maxPoints, poly.Points.Length);
        }

        _sparkPoints = new Vector3[maxPoints];
        _triangles = new PositionColorVertex[Math.Max(9 * capacity, sparkVertexCount)];
        var maxBytes = _triangles.Length * PositionColorVertex.Stride;
        _vertexBuffer = graphicsDevice.CreateBuffer(
            new BufferDesc(BufferKind.Vertex, BufferUsage.Dynamic, maxBytes),
            new byte[maxBytes]
        );
    }

    public void GameTick(bool raining)
    {
        if (_car.VisuallyWasted)
        {
            if (++_tick == Physics.OriginalTicksPerNewTick) // delay all operations by 3 ticks because of the adjusted tickrate
            {
                _vertexCount = 0;

                if (_embos <= 11)
                {
                    _car.Mesh.Expand = URandom.Boolean();
                    BuildWhiteSparks();
                }
                else
                {
                    _car.Mesh.Expand = false;
                }

                if (_embos is > 7 and <= 9)
                {
                    _car.Mesh.Darken = 0.7f;
                }
                else if (_embos is > 9 and <= 10)
                {
                    _car.Mesh.Darken = 0.6f;
                }
                else if (_embos is > 10 and <= 12)
                {
                    _car.Mesh.Darken = 0.5f;
                }

                if (_embos == 12)
                {
                    _car.ChipWasted();
                }

                if (_embos == 13)
                {
                    _car.Mesh.Darken = 0.4f;
                }

                if (_embos < 70)
                {
                    _embos++;
                }
                else
                {
                    _embos = 16;
                }

                if (_embos == 16)
                {
                    for (var i = 0; i < _car.Mesh.Polys.Length; i++)
                    {
                        var n = _car.Mesh.Polys[i].Points.Length;
                        _pa[i] = URandom.Int(0, n);

                        for (_pb[i] = URandom.Int(0, n); _pa[i] == _pb[i]; _pb[i] = URandom.Int(0, n))
                        {
                        }
                    }
                }

                _tick = 0;

                if (_embos >= 16)
                {
                    var outerPaletteColor = FlameColor(World.FlameOuter);
                    var innerPaletteColor = FlameColor(World.FlameInner);
                    var outerX = new InlineArray3<float>();
                    var outerY = new InlineArray3<float>();
                    var outerZ = new InlineArray3<float>();
                    var innerX = new InlineArray3<float>();
                    var innerY = new InlineArray3<float>();
                    var innerZ = new InlineArray3<float>();
                    var polygonStep = raining ? 2 : 1;
                    var heightScale = raining ? 0.55f : 1f;

                    for (var i = 0; i < _car.Mesh.Polys.Length; i += polygonStep)
                    {
                        var poly = _car.Mesh.Polys[i];

                        var i45 = 1;
                        var i46 = 1;
                        int i47;

                        for (i47 = (int)Math.Abs((float)_car.Rotation.Zy.Degrees); i47 > 270; i47 -= 360)
                        {
                        }

                        i47 = Math.Abs(i47);

                        if (i47 > 90)
                        {
                            i45 = -1;
                        }

                        int i48;

                        for (i48 = (int)Math.Abs((float)_car.Rotation.Xy.Degrees); i48 > 270; i48 -= 360)
                        {
                        }

                        i48 = Math.Abs(i48);

                        if (i48 > 90)
                        {
                            i46 = -1;
                        }

                        outerX[0] = poly.Points[_pa[i]].X;
                        outerY[0] = poly.Points[_pa[i]].Y;
                        outerZ[0] = poly.Points[_pa[i]].Z;
                        outerX[1] = poly.Points[_pb[i]].X;
                        outerY[1] = poly.Points[_pb[i]].Y;
                        outerZ[1] = poly.Points[_pb[i]].Z;

                        while (Math.Abs(outerX[0] - outerX[1]) > 100)
                        {
                            if (outerX[1] > outerX[0])
                            {
                                outerX[1] -= 30;
                            }
                            else
                            {
                                outerX[1] += 30;
                            }
                        }

                        while (Math.Abs(outerZ[0] - outerZ[1]) > 100)
                        {
                            if (outerZ[1] > outerZ[0])
                            {
                                outerZ[1] -= 30;
                            }
                            else
                            {
                                outerZ[1] += 30;
                            }
                        }

                        var i51 = (int)(Math.Abs(outerX[0] - outerX[1]) / 3 * (0.5 - URandom.Single()));
                        var i52 = (int)(Math.Abs(outerZ[0] - outerZ[1]) / 3 * (0.5 - URandom.Single()));
                        outerX[2] = (outerX[0] + outerX[1]) / 2 + i51;
                        outerZ[2] = (outerZ[0] + outerZ[1]) / 2 + i52;
                        var i53 = (int)((Math.Abs(outerX[0] - outerX[1]) + Math.Abs(outerZ[0] - outerZ[1]))
                                        / 1.5
                                        * (URandom.Single() / 2.0F + 0.5)
                                        * heightScale);
                        outerY[2] = (outerY[0] + outerY[1]) / 2 - i45 * i46 * i53;


                        var outerColor = outerPaletteColor;

                        // inner flame

                        innerX[0] = poly.Points[_pa[i]].X;
                        innerY[0] = poly.Points[_pa[i]].Y;
                        innerZ[0] = poly.Points[_pa[i]].Z;
                        innerX[1] = poly.Points[_pb[i]].X;
                        innerY[1] = poly.Points[_pb[i]].Y;
                        innerZ[1] = poly.Points[_pb[i]].Z;

                        while (Math.Abs(innerX[0] - innerX[1]) > 100)
                        {
                            if (innerX[1] > innerX[0])
                            {
                                innerX[1] -= 30;
                            }
                            else
                            {
                                innerX[1] += 30;
                            }
                        }

                        while (Math.Abs(innerZ[0] - innerZ[1]) > 100)
                        {
                            if (innerZ[1] > innerZ[0])
                            {
                                innerZ[1] -= 30;
                            }
                            else
                            {
                                innerZ[1] += 30;
                            }
                        }

                        innerX[2] = (innerX[0] + innerX[1]) / 2 + i51;
                        innerZ[2] = (innerZ[0] + innerZ[1]) / 2 + i52;
                        i53 = (int)(i53 * 0.8);
                        innerY[2] = (innerY[0] + innerY[1]) / 2 - i45 * i46 * i53;

                        var innerColor = innerPaletteColor;

                        // We build the outer flame out of two triangles, so that it doesn't overlap with the inner flame.
                        // These triangles share a vertex with the inner flame's center triangle.
                        var triBase = _vertexCount;
                        var outer0 = new Vector3(outerX[0], outerY[0], outerZ[0]); // anchor left
                        var outer1 = new Vector3(outerX[1], outerY[1], outerZ[1]); // anchor right
                        var outer2 = new Vector3(outerX[2], outerY[2], outerZ[2]); // top
                        var inner0 = new Vector3(innerX[0], innerY[0], innerZ[0]); // anchor left
                        var inner1 = new Vector3(innerX[1], innerY[1], innerZ[1]); // anchor right
                        var inner2 = new Vector3(innerX[2], innerY[2], innerZ[2]); // top

                        // cutout of the outer flame
                        _triangles[triBase + 0] = new PositionColorVertex(outer0, outerColor);
                        _triangles[triBase + 1] = new PositionColorVertex(outer2, outerColor);
                        _triangles[triBase + 2] = new PositionColorVertex(inner2, outerColor);
                        _triangles[triBase + 3] = new PositionColorVertex(outer1, outerColor);
                        _triangles[triBase + 4] = new PositionColorVertex(outer2, outerColor);
                        _triangles[triBase + 5] = new PositionColorVertex(inner2, outerColor);

                        // inner flame
                        _triangles[triBase + 6] = new PositionColorVertex(inner0, innerColor);
                        _triangles[triBase + 7] = new PositionColorVertex(inner1, innerColor);
                        _triangles[triBase + 8] = new PositionColorVertex(inner2, innerColor);
                        _vertexCount += 9;
                    }

                    _dirty = true;
                }
            }

            var emitSmoke = raining && DestructionStage == CarDestructionStage.Fire;
            if (emitSmoke)
                Smoke ??= new WreckSmoke(_graphicsDevice);
            Smoke?.GameTick((Vector3)_car.Position, _car.Car.Rad.MaxRadius, emitSmoke);
        }
        else
        {
            Smoke?.Reset();
        }
    }

    /// <summary>
    /// phy's <c>Medium.getFlameColors</c>: each channel is scaled by its own snap divisor
    /// (<c>flameSnapDiv</c>, stock 4/3/2) rather than one shared divisor.
    /// </summary>
    private static Color FlameColor(Color3 color)
    {
        short Channel(int i)
        {
            var div = World.FlameSnapDiv[i];
            if (div <= 0f)
                div = 1f;
            var value = (int)(color[i] + color[i] * (World.Snap[i] / (100f * div)));

            return (short)Math.Clamp(value, 0, 255);
        }

        return (Color)new Color3(Channel(0), Channel(1), Channel(2));
    }

    private void BuildWhiteSparks()
    {
        var ember = World.FlameEmber;
        var color = (Color)new Color3(
            (short)Math.Clamp((int)ember.R, 0, 255),
            (short)Math.Clamp((int)ember.G, 0, 255),
            (short)Math.Clamp((int)ember.B, 0, 255)
        );

        foreach (var poly in _car.Mesh.Polys)
        {
            if (poly.PolyType == PolyType.Glass || !URandom.Boolean())
                continue;
            for (var i = 0; i < poly.Points.Length; i++)
                _sparkPoints[i] = poly.Points[i]
                                  + new Vector3(
                                      15 - URandom.Single() * 30,
                                      15 - URandom.Single() * 30,
                                      15 - URandom.Single() * 30
                                  );
            foreach (var index in poly.Triangles)
                _triangles[_vertexCount++] = new PositionColorVertex(_sparkPoints[index], color);
        }

        _dirty = _vertexCount > 0;
    }

    public void Render(ICommandBuffer cb, Camera camera, Lighting? _)
    {
        if (!_car.VisuallyWasted || _vertexCount == 0)
            return;

        if (_dirty)
        {
            cb.UpdateBuffer(_vertexBuffer, MemoryMarshal.AsBytes(_triangles.AsSpan(0, _vertexCount)));
            _dirty = false;
        }

        var p = Effects.ParticleParameters;

        cb.SetPipeline(Effects.ParticleOpaquePipeline);
        cb.SetVertexBuffer(0, _vertexBuffer, PositionColorVertex.Stride);

        p.World.SetValue(cb, _car.MatrixWorld);
        p.View.SetValue(cb, camera.ViewMatrix);
        p.Projection.SetValue(cb, camera.ProjectionMatrix);

        cb.Draw(startVertex: 0, primitiveCount: _vertexCount / 3);
    }

    private void ReleaseUnmanagedResources()
    {
        Smoke?.Dispose();
        _vertexBuffer.Dispose();
    }

    public void Dispose()
    {
        ReleaseUnmanagedResources();
        GC.SuppressFinalize(this);
    }

    ~Flames()
    {
        ReleaseUnmanagedResources();
    }
}
