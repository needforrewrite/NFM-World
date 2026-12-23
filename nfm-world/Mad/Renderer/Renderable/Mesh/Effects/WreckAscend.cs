using NFMWorld.Graphics;

namespace NFMWorld;

/// <summary>A translucent ghost of the car, with a halo, repeatedly rising and fading.</summary>
internal sealed class WreckAscend(CarVisual visual, IGraphicsDevice device) : WreckEffect(visual, device)
{
    private const int Cycle = 200;
    private const float Rise = 620f;
    private const int HaloSegments = 24;

    private Vector3[] _ghost = [];
    private float[] _shade = [];
    private int _ghostCount;
    private float _haloRadius;
    private float _top;

    protected override void Start()
    {
        GetCarBounds(out var min, out var max);
        _haloRadius = MathF.Max(35f, (max.X - min.X) * 0.35f);
        _top = min.Y;

        var vertices = CountCarVertices();

        if (_ghost.Length < vertices)
        {
            _ghost = new Vector3[vertices];
            _shade = new float[vertices];
        }

        EnsureCapacity(vertices + HaloSegments * 6);

        _ghostCount = 0;

        for (var part = 0; part < PartCount; part++)
        {
            var mesh = Part(part, out var toCar);

            foreach (var poly in mesh.Polys)
            {
                var normal = Vector3.TransformNormal(poly.Normal, toCar);
                var length = normal.Length();
                var shade = length > 0.0001f ? 0.55f + 0.45f * MathF.Abs(normal.Y) / length : 1f;

                foreach (var index in poly.Triangles)
                {
                    _ghost[_ghostCount] = Vector3.Transform(poly.Points[(int)index], toCar);
                    _shade[_ghostCount++] = shade;
                }
            }
        }
    }

    public override void Render(ICommandBuffer cb, Camera camera, Lighting? lighting)
    {
        var progress = Age % Cycle / (float)Cycle;
        var rise = Rise * progress;
        var fade = MathF.Sin(progress * MathF.PI);
        var tint = Vector3.Lerp(Tint, Vector3.One, 0.45f);

        Begin();
        for (var i = 0; i + 2 < _ghostCount; i += 3)
            Triangle(_ghost[i], _ghost[i + 1], _ghost[i + 2], new Color(tint * _shade[i], 0.4f * fade));

        var ghostVertices = VertexCount;
        var halo = new Color(Vector3.Lerp(tint, new Vector3(1f, 0.9f, 0.4f), 0.6f), fade);
        var center = CarPosition + new Vector3(0, _top - 55f - rise, 0);
        var previous = Vector3.UnitX;

        for (var i = 1; i <= HaloSegments; i++)
        {
            var angle = i * MathF.Tau / HaloSegments;
            var next = new Vector3(MathF.Cos(angle), 0, MathF.Sin(angle));
            Quad(
                center + previous * _haloRadius,
                center + next * _haloRadius,
                center + next * (_haloRadius * 0.72f),
                center + previous * (_haloRadius * 0.72f),
                halo
            );
            previous = next;
        }

        if (!Upload(cb))
            return;

        var world = Visual.MatrixWorld * Matrix.CreateTranslation(0, -rise, 0);
        Draw(cb, camera, Effects.ParticleDepthReadPipeline, world, 0, ghostVertices);
        Draw(cb, camera, Effects.ParticleDepthReadPipeline, Matrix.Identity, ghostVertices, VertexCount - ghostVertices);
    }
}
