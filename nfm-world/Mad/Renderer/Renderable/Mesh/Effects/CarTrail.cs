using System.Runtime.InteropServices;
using NFMWorld.Graphics;
using NFMWorldLibrary;
using NFMWorldLibrary.Backend;
using NFMWorldLibrary.Util;

namespace NFMWorld;

/// <summary>A car's cosmetic trail and skid marks.</summary>
internal sealed class CarTrail : CarEffect, IImmediateRenderElement
{
    private const int HistoryLength = 40;
    private const int ParticleCapacity = 96;
    private const int ArcSegments = 6;
    private const int BubbleSides = 8;
    private const float TeleportDistance = 1000;
    private const float RibbonHalfWidth = 11;

    // Distance per tick the garage preview pretends the car is moving.
    private const float PreviewSpeed = 9;
    private const int PreviewSkidTicks = 40;

    private struct Sample
    {
        public Vector3 Left;
        public Vector3 Right;
        public Vector3 Side;
        public float Intensity;
    }

    private struct Particle
    {
        public Vector3 Position;
        public Vector3 Velocity;
        public Color3 Color;
        public float Size;
        public float Angle;
        public float Spin;
        public float Intensity;
        public int Age;
        public int Lifetime;
    }

    private readonly CarVisual _visual;
    private readonly TrailStyle _style;
    private readonly Color3 _color;
    private readonly Color3 _color2;
    private readonly SkidMarks? _skids;

    // Car-local emission points behind the rear wheels.
    private readonly Vector3 _leftEmitter;
    private readonly Vector3 _rightEmitter;

    private readonly Sample[]? _history;
    private readonly Particle[]? _particles;
    private readonly Vector3[]? _arcs;
    private readonly PositionColorVertex[]? _vertices;
    private readonly IBuffer? _vertexBuffer;

    private int _head;
    private int _sampleCount;
    private int _nextParticle;
    private int _liveParticles;
    private float _spawn;
    private float _intensity;
    private int _tick;
    private int _vertexCount;
    private bool _dirty;
    private Matrix _builtView;
    private Matrix _builtWorld;
    private Vector3 _lastPosition;
    private bool _hasLastPosition;
    private ulong _placementRevision;

    internal static CarEffect? Create(CarVisual visual, IGraphicsDevice device)
    {
        var cosmetics = visual.Car.Cosmetics;

        return cosmetics.Trail == TrailStyle.None && !cosmetics.SkidMarks
            ? null
            : new CarTrail(visual, device, cosmetics);
    }

    private CarTrail(CarVisual visual, IGraphicsDevice device, CarCosmetics cosmetics)
    {
        _visual = visual;
        _style = cosmetics.Trail;
        _color = cosmetics.TrailColor;
        _color2 = cosmetics.TrailColor2;
        _placementRevision = visual.Car.PlacementRevision;

        if (cosmetics.SkidMarks)
            _skids = new SkidMarks(device, cosmetics.SkidColor);

        var wheels = visual.Car.CollisionWheels;
        var middle = 0f;

        foreach (var wheel in wheels)
            middle += (float)wheel.Position.Z / wheels.Count;

        foreach (var wheel in wheels)
        {
            var position = (Vector3)wheel.Position;

            if (position.Z > middle)
                continue;

            position.Z -= 10;

            if (position.X <= _leftEmitter.X)
                _leftEmitter = position;
            if (position.X >= _rightEmitter.X)
                _rightEmitter = position;
        }

        int vertexCapacity;

        switch (_style)
        {
            case TrailStyle.Ribbon or TrailStyle.Rainbow:
                _history = new Sample[HistoryLength];
                vertexCapacity = 2 * (HistoryLength - 1) * 6;

                break;
            case TrailStyle.Stars or TrailStyle.Bubbles or TrailStyle.Confetti:
                _particles = new Particle[ParticleCapacity];
                vertexCapacity = ParticleCapacity
                                 * _style switch
                {
                    TrailStyle.Stars => 12,
                    TrailStyle.Bubbles => BubbleSides * 6,
                    _ => 6
                };

                break;
            case TrailStyle.Lightning:
                _arcs = new Vector3[2 * (ArcSegments + 1)];
                vertexCapacity = 2 * ArcSegments * 2 * 6;

                break;
            default:

                return;
        }

        _vertices = new PositionColorVertex[vertexCapacity];
        var maxBytes = vertexCapacity * PositionColorVertex.Stride;
        _vertexBuffer = device.CreateBuffer(
            new BufferDesc(BufferKind.Vertex, BufferUsage.Dynamic, maxBytes),
            new byte[maxBytes]
        );
    }

    public override void GameTick(BackendStage? stage)
    {
        _tick++;
        var car = _visual.Car;
        var position = (Vector3)_visual.Position;

        if (car.PlacementRevision != _placementRevision
            || (_hasLastPosition && Vector3.DistanceSquared(position, _lastPosition) > TeleportDistance * TeleportDistance))
        {
            Reset();
            _placementRevision = car.PlacementRevision;
        }

        _lastPosition = position;
        _hasLastPosition = true;

        var wasted = _visual.VisuallyWasted || car.Wasted || car.HasLeftRace;
        var world = Matrix.CreateFromEuler((Euler)_visual.Rotation) * Matrix.CreateTranslation(position);

        UpdateIntensity(wasted);

        if (_skids != null)
        {
            EmitSkids(world, wasted);
            _skids.GameTick();
        }

        if (_visual.PreviewTrail && _skids != null)
            EmitPreviewSkids(world);

        if (_history != null)
            TickRibbon(world);
        else if (_particles != null)
            TickParticles(world);
        else if (_arcs != null && _tick % 3 == 0)
            JitterArcs();

        if (_vertices != null)
            _dirty = true;
    }

    private void UpdateIntensity(bool wasted)
    {
        if (wasted)
        {
            _intensity = 0;

            return;
        }

        if (_visual.PreviewTrail)
        {
            _intensity = 1;

            return;
        }

        var physics = _visual.Car.CarPhysics;
        var topSpeed = (float)_visual.Car.Stats.Swits[2];
        var relative = topSpeed > 0 ? MathF.Abs((float)physics.Speed) / topSpeed : 0;
        var target = Math.Clamp((relative - 0.35f) / 0.4f, 0f, 1f);

        if (!physics.Grounded && physics.StuntState != 0)
            target = 1;

        _intensity += Math.Clamp(target - _intensity, -0.04f, 0.08f);
    }

    private float Opacity => _visual.AlphaOverride is { } alpha ? Math.Clamp(alpha, 0f, 1f) * 0.75f : 1f;

    private void EmitSkids(in Matrix world, bool wasted)
    {
        var car = _visual.Car;
        var physics = car.CarPhysics;
        var wheels = car.CollisionWheels;
        var heading = (float)car.Rotation.Yaw.Degrees;
        // Local down is +Y; marks need the wheels, not the roof, facing the ground.
        var skidding = !_visual.PreviewTrail && !wasted && physics.Grounded && world.M22 > 0.5f;
        var drifting = false;

        if (skidding)
        {
            var velocityX = 0f;
            var velocityZ = 0f;

            for (var i = 0; i < 4; i++)
            {
                velocityX += (float)physics.Scx[i] * 0.25f;
                velocityZ += (float)physics.Scz[i] * 0.25f;
            }

            drifting = SkidSoundFilter.HasDriftSlip(velocityX, velocityZ, heading);
        }

        if (_visual.PreviewTrail)
            return;

        for (var i = 0; i < 4; i++)
        {
            if (skidding
                && (drifting
                    || (physics.Skid == 1
                        && SkidSoundFilter.HasLateralSlip((float)physics.Scx[i], (float)physics.Scz[i], heading))))
                AddSkid(i, world, 0);
            else
                _skids!.Release(i);
        }
    }

    private void AddSkid(int index, in Matrix world, float behind)
    {
        var wheel = _visual.Car.CollisionWheels[index];
        var contact = new Vector3((float)wheel.Position.X, wheel.Ground, (float)wheel.Position.Z - behind);
        var halfWidth = Math.Clamp(MathF.Abs((float)wheel.Width) * 0.4f, 6f, 16f);
        _skids!.Add(index, Vector3.Transform(contact, world), halfWidth, Opacity);
    }

    // A parked car lays no marks, so sweep a strip out behind the rear wheels over and over.
    private void EmitPreviewSkids(in Matrix world)
    {
        var step = _tick % PreviewSkidTicks;
        var wheels = _visual.Car.CollisionWheels;

        for (var i = 0; i < 4; i++)
        {
            if (step == 0 || (float)wheels[i].Position.Z > 0)
                _skids!.Release(i);
            else
                AddSkid(i, world, step * PreviewSpeed);
        }
    }

    private void TickRibbon(in Matrix world)
    {
        if (_visual.PreviewTrail)
        {
            var drift = Vector3.TransformNormal(Vector3.UnitZ, world) * -PreviewSpeed;

            for (var i = 0; i < HistoryLength; i++)
            {
                _history![i].Left += drift;
                _history[i].Right += drift;
            }
        }

        _head = (_head + 1) % HistoryLength;
        _history![_head] = CreateSample(world, _intensity * Opacity);
        _sampleCount = Math.Min(_sampleCount + 1, HistoryLength);
    }

    private Sample CreateSample(in Matrix world, float intensity)
        => new()
        {
            Left = Vector3.Transform(_leftEmitter, world),
            Right = Vector3.Transform(_rightEmitter, world),
            Side = Vector3.TransformNormal(Vector3.UnitX, world) * RibbonHalfWidth,
            Intensity = intensity
        };

    private void TickParticles(in Matrix world)
    {
        _liveParticles = 0;

        for (var i = 0; i < ParticleCapacity; i++)
        {
            ref var particle = ref _particles![i];

            if (particle.Age >= particle.Lifetime)
                continue;

            particle.Age++;
            particle.Position += particle.Velocity;
            particle.Velocity *= 0.95f;

            if (_visual.PreviewTrail)
                particle.Position += Vector3.TransformNormal(Vector3.UnitZ, world) * -PreviewSpeed;
            particle.Angle += particle.Spin;

            if (_style == TrailStyle.Bubbles)
                particle.Velocity.Y -= 0.25f;
            else if (_style == TrailStyle.Confetti)
                particle.Velocity.Y += 0.5f;

            _liveParticles++;
        }

        _spawn += _intensity * (_style == TrailStyle.Confetti ? 1.2f : 0.7f);

        while (_spawn >= 1)
        {
            _spawn--;
            Spawn(world);
        }
    }

    private void Spawn(in Matrix world)
    {
        ref var particle = ref _particles![_nextParticle];
        _nextParticle = (_nextParticle + 1) % ParticleCapacity;

        if (particle.Age >= particle.Lifetime)
            _liveParticles++;

        var emitter = URandom.Boolean() ? _leftEmitter : _rightEmitter;
        particle = new Particle
        {
            Position = Vector3.Transform(emitter + Jitter(15), world),
            Velocity = Jitter(4),
            Color = URandom.Boolean() ? _color : _color2,
            Size = 9 + URandom.Single() * 9,
            Angle = URandom.Single() * MathF.Tau,
            Spin = 0.05f + URandom.Single() * 0.2f,
            Intensity = _intensity * Opacity,
            Lifetime = 40 + URandom.Int(0, 25)
        };
    }

    private static Vector3 Jitter(float range)
        => new Vector3(URandom.Single() - 0.5f, URandom.Single() - 0.5f, URandom.Single() - 0.5f) * (range * 2);

    private void JitterArcs()
    {
        for (var arc = 0; arc < 2; arc++)
        {
            var emitter = arc == 0 ? _leftEmitter : _rightEmitter;

            for (var i = 0; i <= ArcSegments; i++)
            {
                var jitter = i == 0 ? Vector3.Zero : Jitter(20);
                jitter.Z *= 0.3f;
                _arcs![arc * (ArcSegments + 1) + i] = emitter + new Vector3(0, 0, -35 * i) + jitter;
            }
        }
    }

    public override void Submit(RenderQueue queue)
    {
        if (_skids is { Visible: true })
            queue.AddImmediate(SortKey.Create(RenderBucket.SkidMarks), _skids);

        var visible = _history != null ? _sampleCount > 1
            : _particles != null ? _liveParticles > 0
            : _arcs != null && _intensity > 0;

        if (visible)
            queue.AddImmediate(SortKey.Create(RenderBucket.CarTrail), this);
    }

    public void Render(ICommandBuffer cb, Camera camera, Lighting? _)
    {
        var view = camera.ViewMatrix;
        var world = _visual.MatrixWorld;
        // Ribbons and arcs stick to the interpolated car; stars and bubbles face the camera.
        var moved = _particles == null
            ? world != _builtWorld
            : _style != TrailStyle.Confetti && view != _builtView;

        if (_dirty || moved)
        {
            _vertexCount = 0;

            if (_history != null)
                BuildRibbon(world);
            else if (_particles != null)
                BuildParticles(view);
            else
                BuildArcs(world);

            _builtView = view;
            _builtWorld = world;
            _dirty = false;

            if (_vertexCount > 0)
                cb.UpdateBuffer(_vertexBuffer!, MemoryMarshal.AsBytes(_vertices.AsSpan(0, _vertexCount)));
        }

        if (_vertexCount == 0)
            return;

        var p = Effects.ParticleParameters;

        cb.SetPipeline(Effects.ParticleDepthReadPipeline);
        cb.SetVertexBuffer(0, _vertexBuffer!, PositionColorVertex.Stride);

        p.World.SetValue(cb, Matrix.Identity);
        p.View.SetValue(cb, view);
        p.Projection.SetValue(cb, camera.ProjectionMatrix);

        cb.Draw(startVertex: 0, primitiveCount: _vertexCount / 3);
    }

    private void BuildRibbon(in Matrix world)
    {
        // The newest sample follows the rendered pose, which trails the latest tick.
        var newer = CreateSample(world, _history![_head].Intensity);

        for (var age = 1; age < _sampleCount; age++)
        {
            var older = _history[(_head - age + HistoryLength) % HistoryLength];

            if (newer.Intensity > 0 || older.Intensity > 0)
            {
                var newerT = (age - 1) / (float)(HistoryLength - 1);
                var olderT = age / (float)(HistoryLength - 1);
                var newerColor = RibbonColor(newerT, newer.Intensity);
                var olderColor = RibbonColor(olderT, older.Intensity);
                var newerSide = newer.Side * (1 - newerT * 0.7f);
                var olderSide = older.Side * (1 - olderT * 0.7f);

                AddQuad(
                    newer.Left - newerSide,
                    newer.Left + newerSide,
                    older.Left + olderSide,
                    older.Left - olderSide,
                    newerColor,
                    olderColor
                );
                AddQuad(
                    newer.Right - newerSide,
                    newer.Right + newerSide,
                    older.Right + olderSide,
                    older.Right - olderSide,
                    newerColor,
                    olderColor
                );
            }

            newer = older;
        }
    }

    private Color RibbonColor(float t, float intensity)
    {
        var alpha = intensity * (1 - t) * 0.75f;

        if (_style == TrailStyle.Rainbow)
            return ToColor(Color3.FromHSB((t * 1.5f + 1 - _tick % 90 / 90f) % 1, 0.85f, 1f), alpha);

        var from = ToColor(_color, alpha);
        var to = ToColor(_color2, alpha);

        return new Color(
            (from.R + (to.R - from.R) * t) / 255f,
            (from.G + (to.G - from.G) * t) / 255f,
            (from.B + (to.B - from.B) * t) / 255f,
            alpha
        );
    }

    private void BuildParticles(in Matrix view)
    {
        var right = new Vector3(view.M11, view.M21, view.M31);
        var up = new Vector3(view.M12, view.M22, view.M32);

        for (var i = 0; i < ParticleCapacity; i++)
        {
            ref var particle = ref _particles![i];

            if (particle.Age >= particle.Lifetime)
                continue;

            var life = particle.Age / (float)particle.Lifetime;
            var color = ToColor(particle.Color, particle.Intensity * MathF.Min(1, (1 - life) * 2));
            var center = particle.Position;
            var (sin, cos) = MathF.SinCos(particle.Angle);

            switch (_style)
            {
                case TrailStyle.Stars:
                {
                    var size = particle.Size * (1 - life * 0.5f);
                    var a = (right * cos + up * sin) * size;
                    var b = (up * cos - right * sin) * size;
                    // Two thin crossed diamonds make a four-point star.
                    AddQuad(center - a, center + b * 0.22f, center + a, center - b * 0.22f, color, color);
                    AddQuad(center - b, center + a * 0.22f, center + b, center - a * 0.22f, color, color);

                    break;
                }
                case TrailStyle.Bubbles:
                {
                    var outer = particle.Size * (0.6f + life);
                    var previous = right;

                    for (var side = 1; side <= BubbleSides; side++)
                    {
                        var (s, c) = MathF.SinCos(side * MathF.Tau / BubbleSides);
                        var next = right * c + up * s;
                        AddQuad(
                            center + previous * outer,
                            center + next * outer,
                            center + next * (outer * 0.75f),
                            center + previous * (outer * 0.75f),
                            color,
                            color
                        );
                        previous = next;
                    }

                    break;
                }
                default:
                {
                    var (flipSin, flipCos) = MathF.SinCos(particle.Angle * 1.7f);
                    var a = new Vector3(cos, 0, sin) * (particle.Size * 0.7f);
                    var b = new Vector3(-sin * flipCos, flipSin, cos * flipCos) * (particle.Size * 0.4f);
                    AddQuad(center - a - b, center + a - b, center + a + b, center - a + b, color, color);

                    break;
                }
            }
        }
    }

    private void BuildArcs(in Matrix world)
    {
        if (_intensity <= 0)
            return;

        var side = Vector3.TransformNormal(Vector3.UnitX, world) * 2.5f;
        var up = Vector3.TransformNormal(Vector3.UnitY, world) * 2.5f;

        for (var arc = 0; arc < 2; arc++)
        {
            var color = (arc + _tick / 6) % 2 == 0 ? _color : _color2;
            var first = arc * (ArcSegments + 1);
            var previous = Vector3.Transform(_arcs![first], world);

            for (var i = 1; i <= ArcSegments; i++)
            {
                var next = Vector3.Transform(_arcs[first + i], world);
                var near = ToColor(color, _intensity * Opacity * (1 - (i - 1) / (float)ArcSegments));
                var far = ToColor(color, _intensity * Opacity * (1 - i / (float)ArcSegments));
                AddQuad(previous - side, previous + side, next + side, next - side, near, far);
                AddQuad(previous - up, previous + up, next + up, next - up, near, far);
                previous = next;
            }
        }
    }

    // Corners a-b share one colour, c-d the other.
    private void AddQuad(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Color colorAb, Color colorCd)
    {
        var v = _vertices!;
        v[_vertexCount++] = new PositionColorVertex(a, colorAb);
        v[_vertexCount++] = new PositionColorVertex(b, colorAb);
        v[_vertexCount++] = new PositionColorVertex(c, colorCd);
        v[_vertexCount++] = new PositionColorVertex(a, colorAb);
        v[_vertexCount++] = new PositionColorVertex(c, colorCd);
        v[_vertexCount++] = new PositionColorVertex(d, colorCd);
    }

    private static Color ToColor(Color3 color, float alpha)
        => new(color.R / 255f, color.G / 255f, color.B / 255f, alpha);

    public override void Reset()
    {
        _skids?.Clear();

        if (_particles != null)
            Array.Clear(_particles);

        _sampleCount = 0;
        _liveParticles = 0;
        _spawn = 0;
        _intensity = 0;
        _vertexCount = 0;
        _dirty = _vertices != null;
        _hasLastPosition = false;
    }

    public override void Dispose()
    {
        _skids?.Dispose();
        _vertexBuffer?.Dispose();
    }
}
