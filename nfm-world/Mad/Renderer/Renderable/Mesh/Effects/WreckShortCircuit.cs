using NFMWorld.Graphics;

namespace NFMWorld;

/// <summary>Flickering electric arcs jumping over the body.</summary>
internal sealed class WreckShortCircuit : WreckEffect
{
    private const int ArcCount = 7;
    private const int Segments = 8;
    private const int PointsPerArc = Segments + 1;
    private const int RegenerateInterval = 4;

    private readonly Vector3[] _points = new Vector3[ArcCount * PointsPerArc];
    private readonly bool[] _lit = new bool[ArcCount];

    public WreckShortCircuit(CarVisual visual, IGraphicsDevice device) : base(visual, device)
    {
        // Two ribbons per segment and a spark at each end.
        EnsureCapacity(ArcCount * (Segments * 12 + 12));
    }

    protected override void Update()
    {
        if (Age % RegenerateInterval != 0 || Visual.Mesh.Polys.Length == 0)
            return;

        for (var arc = 0; arc < ArcCount; arc++)
        {
            // Every arc goes dark together now and then, which reads as the flicker.
            _lit[arc] = URandom.Int(0, 4) != 0 && Age % 92 >= 12;
            var from = SurfacePoint();
            var to = SurfacePoint();
            var jitter = 8f + Vector3.Distance(from, to) * 0.07f;

            for (var i = 0; i < PointsPerArc; i++)
            {
                var t = i / (float)Segments;
                var bow = MathF.Sin(t * MathF.PI);
                var point = Vector3.Lerp(from, to, t);
                point.Y -= bow * 45f;
                point += new Vector3(URandom.Single() - 0.5f, URandom.Single() - 0.5f, URandom.Single() - 0.5f)
                         * (jitter * 2f * MathF.Min(1f, bow * 3f));
                _points[arc * PointsPerArc + i] = point;
            }
        }
    }

    private Vector3 SurfacePoint()
    {
        var polys = Visual.Mesh.Polys;
        var points = polys[URandom.Int(0, polys.Length)].Points;

        return points[URandom.Int(0, points.Length)] * 1.04f;
    }

    public override void Render(ICommandBuffer cb, Camera camera, Lighting? lighting)
    {
        if (!Matrix.Invert(Visual.MatrixWorld, out var toCar))
            return;

        var view = camera.ViewMatrix;
        var eye = Vector3.Transform(Vector3.TransformNormal(-view.Translation, Matrix.Transpose(view)), toCar);
        var tint = (Vector3)Tint;
        var glow = new Color(tint, 0.55f);
        var core = new Color(Vector3.Lerp(tint, Vector3.One, 0.8f), 1f);

        Begin();

        for (var arc = 0; arc < ArcCount; arc++)
        {
            if (!_lit[arc])
                continue;

            var first = arc * PointsPerArc;

            for (var i = first; i < first + Segments; i++)
            {
                var a = _points[i];
                var b = _points[i + 1];
                var side = Vector3.Cross(b - a, eye - a);

                if (side.LengthSquared() < 0.0001f)
                    continue;
                side = Vector3.Normalize(side);
                Quad(a - side * 6f, a + side * 6f, b + side * 6f, b - side * 6f, glow);
                Quad(a - side * 1.8f, a + side * 1.8f, b + side * 1.8f, b - side * 1.8f, core);
            }

            Spark(_points[first], core);
            Spark(_points[first + Segments], core);
        }

        if (Upload(cb))
            Draw(cb, camera, Effects.ParticleDepthReadPipeline, Visual.MatrixWorld, 0, VertexCount);
    }

    private void Spark(Vector3 center, Color color)
    {
        const float size = 9f;
        Quad(
            center - Vector3.UnitY * size,
            center + Vector3.UnitX * size * 0.4f,
            center + Vector3.UnitY * size,
            center - Vector3.UnitX * size * 0.4f,
            color
        );
        Quad(
            center - Vector3.UnitZ * size,
            center + Vector3.UnitY * size * 0.4f,
            center + Vector3.UnitZ * size,
            center - Vector3.UnitY * size * 0.4f,
            color
        );
    }
}
