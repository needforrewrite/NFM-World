using NFMWorld.Graphics;

namespace NFMWorld;

/// <summary>An ice shell with crystals encasing the car, under falling snow.</summary>
internal sealed class WreckFrozen(CarVisual visual, IGraphicsDevice device) : WreckEffect(visual, device)
{
    private const int MaxShards = 70;
    private const int FlakeCount = 90;
    private const int GrowTicks = 45;
    private const float ShellThickness = 7f;
    private const float SnowHeight = 420f;

    private struct Shard
    {
        public Vector3 Base, Tip, Side, Up;
    }

    private readonly Shard[] _shards = new Shard[MaxShards];
    private readonly Vector3[] _flakes = new Vector3[FlakeCount];
    private Vector3[] _shell = [];
    private int _shardCount;
    private int _shellCount;
    private float _radius;

    protected override void Start()
    {
        GetCarBounds(out var min, out var max);
        var center = (min + max) * 0.5f;
        _radius = MathF.Max(80f, MathF.Max(max.X - min.X, max.Z - min.Z) * 0.75f);

        var polys = Visual.Mesh.Polys;
        var vertices = 0;
        foreach (var poly in polys)
            vertices += poly.Triangles.Length;
        if (_shell.Length < vertices)
            _shell = new Vector3[vertices];
        EnsureCapacity(vertices + MaxShards * 12 + FlakeCount * 6);

        _shellCount = 0;
        _shardCount = 0;
        var stride = Math.Max(1, (polys.Length + MaxShards - 1) / MaxShards);

        for (var i = 0; i < polys.Length; i++)
        {
            var poly = polys[i];
            var outward = poly.Normal.LengthSquared() > 0.0001f ? Vector3.Normalize(poly.Normal) : -Vector3.UnitY;
            if (Vector3.Dot(outward, poly.Centroid - center) < 0)
                outward = -outward;

            foreach (var index in poly.Triangles)
                _shell[_shellCount++] = poly.Points[(int)index] + outward * ShellThickness;

            if (i % stride != 0 || _shardCount == MaxShards)
                continue;

            var direction = Vector3.Normalize(
                outward
                + new Vector3(URandom.Single() - 0.5f, URandom.Single() - 0.7f, URandom.Single() - 0.5f) * 0.6f
            );
            var side = Vector3.Cross(direction, MathF.Abs(direction.Y) > 0.9f ? Vector3.UnitX : Vector3.UnitY);
            side = Vector3.Normalize(side);
            var width = 7f + URandom.Single() * 10f;
            _shards[_shardCount++] = new Shard
            {
                Base = poly.Centroid,
                Tip = direction * (25f + URandom.Single() * 50f),
                Side = side * width,
                Up = Vector3.Cross(direction, side) * width
            };
        }

        for (var i = 0; i < _flakes.Length; i++)
            _flakes[i] = new Vector3(URandom.Single() * 2f - 1f, URandom.Single(), URandom.Single() * 2f - 1f);
    }

    public override void Render(ICommandBuffer cb, Camera camera, Lighting? lighting)
    {
        var pale = Vector3.Lerp(Tint, Vector3.One, 0.6f);
        var growth = MathF.Min(1f, Age / (float)GrowTicks);

        Begin();
        var shell = new Color(pale, 0.42f * growth);
        for (var i = 0; i + 2 < _shellCount; i += 3)
            Triangle(_shell[i], _shell[i + 1], _shell[i + 2], shell);

        for (var i = 0; i < _shardCount; i++)
        {
            ref var shard = ref _shards[i];
            var tip = shard.Base + shard.Tip * growth;
            var a = shard.Base + shard.Side;
            var b = shard.Base + shard.Up;
            var c = shard.Base - shard.Side;
            var d = shard.Base - shard.Up;
            Triangle(a, b, tip, Shade(pale, shard.Side + shard.Up, 0.8f));
            Triangle(b, c, tip, Shade(pale, shard.Up - shard.Side, 0.8f));
            Triangle(c, d, tip, Shade(pale, -shard.Side - shard.Up, 0.8f));
            Triangle(d, a, tip, Shade(Vector3.One, shard.Side - shard.Up, 0.9f));
        }

        var carVertices = VertexCount;
        var snow = new Color(Vector3.Lerp(Tint, Vector3.One, 0.85f), 0.9f);
        var origin = CarPosition;

        for (var i = 0; i < _flakes.Length; i++)
        {
            var seed = _flakes[i];
            var height = (seed.Y * SnowHeight + Age * (1.2f + i % 4 * 0.3f)) % SnowHeight;
            var p = origin
                    + new Vector3(
                        seed.X * _radius + MathF.Sin(Age * 0.03f + i) * 12f,
                        height - SnowHeight + Visual.Mesh.GroundAt,
                        seed.Z * _radius + MathF.Cos(Age * 0.025f + i) * 12f
                    );
            Quad(p - Vector3.UnitY * 5f, p + Vector3.UnitX * 4f, p + Vector3.UnitY * 5f, p - Vector3.UnitX * 4f, snow);
        }

        if (!Upload(cb))
            return;

        Draw(cb, camera, Effects.ParticleDepthReadPipeline, Visual.MatrixWorld, 0, carVertices);
        Draw(cb, camera, Effects.ParticleDepthReadPipeline, Matrix.Identity, carVertices, VertexCount - carVertices);
    }
}
