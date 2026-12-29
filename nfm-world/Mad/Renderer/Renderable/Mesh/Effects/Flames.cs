using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using NFMWorld.Graphics;
using NFMWorldLibrary;
using NFMWorldLibrary.Rad;
using NFMWorldLibrary.Util;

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

    private readonly PositionColorVertex[] _triangles;
    private readonly Vector3[] _sparkPoints;

    private int _vertexCount;

    // Upload happens in Render() rather than GameTick() - see Sparks.cs's identical pattern for why.
    private bool _dirty;
    private readonly IBuffer _vertexBuffer;

    private int _tick;

    internal WreckSmoke? Smoke { get; private set; }

    /// <summary>When set, the white flash still plays but flames and smoke are omitted.</summary>
    public bool FireSuppressed { get; set; }

    public CarDestructionStage DestructionStage => !_car.VisuallyWasted || _embos == 0
        ? CarDestructionStage.None
        : _embos < 16
            ? CarDestructionStage.WhiteSparks
            : FireSuppressed
                ? CarDestructionStage.None
                : CarDestructionStage.Fire;

    public void Reset()
    {
        FireSuppressed = false;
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

                if (_embos >= 16 && !FireSuppressed)
                {
                    var outerPaletteColor = DeathFlameGeometry.Tint(Palette(World.FlameOuter, 0f));
                    var innerPaletteColor = DeathFlameGeometry.Tint(Palette(World.FlameInner, 0.55f));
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

                        // Cut-out outer flame plus the bright inner core, shared with death zones.
                        _vertexCount = DeathFlameGeometry.Write(
                            _triangles,
                            _vertexCount,
                            new Vector3(outerX[0], outerY[0], outerZ[0]),
                            new Vector3(outerX[1], outerY[1], outerZ[1]),
                            new Vector3(outerX[2], outerY[2], outerZ[2]),
                            new Vector3(innerX[0], innerY[0], innerZ[0]),
                            new Vector3(innerX[1], innerY[1], innerZ[1]),
                            new Vector3(innerX[2], innerY[2], innerZ[2]),
                            outerColor,
                            innerColor
                        );
                    }

                    _dirty = true;
                }
            }

            var emitSmoke = !FireSuppressed && raining && DestructionStage == CarDestructionStage.Fire;
            if (emitSmoke)
                Smoke ??= new WreckSmoke(_graphicsDevice);
            if (FireSuppressed)
                Smoke?.Reset();
            Smoke?.GameTick((Vector3)_car.Position, _car.Car.Rad.MaxRadius, emitSmoke);
        }
        else
        {
            Smoke?.Reset();
        }
    }

    private void BuildWhiteSparks()
    {
        var ember = Palette(World.FlameEmber, 0.3f);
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

    /// <summary>The stage's flame colour, or the car's own for <see cref="WastedStyle.TintedFire"/>.</summary>
    private Color3 Palette(Color3 stage, float whiten)
    {
        var cosmetics = _car.Car.Cosmetics;

        return cosmetics.Wasted == WastedStyle.TintedFire && !_car.Car.Undead
            ? (Color3)Vector3.Lerp(cosmetics.WastedColor, Vector3.One, whiten)
            : stage;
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
