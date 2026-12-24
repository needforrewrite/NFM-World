using NFMWorld.Graphics;

namespace NFMWorld;

/// <summary>A repeating confetti burst with balloons drifting up off the car.</summary>
internal sealed class WreckConfetti : WreckEffect
{
    private const int PieceCount = 150;
    private const int BalloonCount = 7;
    private const int BurstInterval = 220;
    private const int PieceLifetime = 180;
    private const int BalloonSides = 8;
    private const float BalloonHeight = 650f;

    private static readonly Vector3[] Colors =
    [
        new(1f, 0.25f, 0.3f), new(1f, 0.8f, 0.15f), new(0.25f, 0.85f, 0.35f),
        new(0.2f, 0.6f, 1f), new(0.85f, 0.35f, 1f)
    ];

    private struct Piece
    {
        public Vector3 Position, Velocity, Axis;
        public float Angle, Spin;
    }

    private readonly Piece[] _pieces = new Piece[PieceCount];
    private float _radius;
    private float _top;

    public WreckConfetti(CarVisual visual, IGraphicsDevice device) : base(visual, device)
    {
        EnsureCapacity(PieceCount * 6 + BalloonCount * (BalloonSides * 6 + 9));
    }

    protected override void Start()
    {
        GetCarBounds(out var min, out var max);
        _radius = MathF.Max(60f, MathF.Max(max.X - min.X, max.Z - min.Z) * 0.5f);
        _top = min.Y;
    }

    protected override void Update()
    {
        var age = Age % BurstInterval;
        if (age == 0)
            Burst();

        if (age >= PieceLifetime)
            return;

        for (var i = 0; i < _pieces.Length; i++)
        {
            ref var piece = ref _pieces[i];
            piece.Velocity *= 0.95f;
            piece.Velocity.Y += 0.3f;
            piece.Position += piece.Velocity;
            piece.Position.X += MathF.Sin(piece.Angle) * 0.8f;
            piece.Angle += piece.Spin;
        }
    }

    private void Burst()
    {
        var origin = CarPosition + new Vector3(0, _top, 0);

        for (var i = 0; i < _pieces.Length; i++)
        {
            var direction = URandom.Single() * MathF.Tau;
            var speed = 3f + URandom.Single() * 13f;
            _pieces[i] = new Piece
            {
                Position = origin,
                Velocity = new Vector3(
                    MathF.Cos(direction) * speed,
                    -8f - URandom.Single() * 22f,
                    MathF.Sin(direction) * speed
                ),
                Axis = Vector3.Normalize(
                    new Vector3(URandom.Single() - 0.5f, URandom.Single() - 0.5f, URandom.Single() - 0.5f)
                    + new Vector3(0.001f, 0, 0)
                ),
                Angle = URandom.Single() * MathF.Tau,
                Spin = 0.08f + URandom.Single() * 0.2f
            };
        }
    }

    public override void Render(ICommandBuffer cb, Camera camera, Lighting? lighting)
    {
        Begin();

        if (Age % BurstInterval < PieceLifetime)
        {
            for (var i = 0; i < _pieces.Length; i++)
            {
                ref var piece = ref _pieces[i];
                var rotation = Quaternion.CreateFromAxisAngle(piece.Axis, piece.Angle);
                var u = Vector3.Transform(new Vector3(9f, 0, 0), rotation);
                var v = Vector3.Transform(new Vector3(0, 0, 6f), rotation);
                var color = i % 3 == 0 ? (Vector3)Tint : Colors[i % Colors.Length];
                var p = piece.Position;
                Quad(p - u - v, p + u - v, p + u + v, p - u + v, Shade(color, Vector3.Cross(u, v)));
            }
        }

        var basePosition = CarPosition + new Vector3(0, _top, 0);

        for (var i = 0; i < BalloonCount; i++)
        {
            var travelled = Age * (1.6f + i % 3 * 0.35f) - i * 60f;

            if (travelled < 0)
                continue;

            var height = travelled % BalloonHeight;
            var scale = MathF.Min(1f, MathF.Min(height / 80f, (BalloonHeight - height) / 80f));
            var around = i * MathF.Tau / BalloonCount;
            var drift = _radius * (0.35f + 0.5f * height / BalloonHeight);
            var center = basePosition
                         + new Vector3(
                             MathF.Cos(around) * drift + MathF.Sin(Age * 0.03f + i) * 14f,
                             -40f - height,
                             MathF.Sin(around) * drift + MathF.Cos(Age * 0.025f + i) * 14f
                         );
            AddBalloon(center, scale, i % 2 == 0 ? (Vector3)Tint : Colors[i % Colors.Length]);
        }

        if (Upload(cb))
            Draw(cb, camera, Effects.ParticleOpaquePipeline, Matrix.Identity, 0, VertexCount);
    }

    private void AddBalloon(Vector3 center, float scale, Vector3 color)
    {
        var top = center + new Vector3(0, -36f * scale, 0);
        var bottom = center + new Vector3(0, 34f * scale, 0);
        var previous = center + new Vector3(27f * scale, 0, 0);

        for (var side = 1; side <= BalloonSides; side++)
        {
            var angle = side * MathF.Tau / BalloonSides;
            var direction = new Vector3(MathF.Cos(angle), 0, MathF.Sin(angle));
            var next = center + direction * (27f * scale);
            Triangle(top, previous, next, Shade(color, direction + new Vector3(0, -1, 0)));
            Triangle(bottom, next, previous, Shade(color, direction * 2f));
            previous = next;
        }

        var knot = bottom + new Vector3(0, 7f * scale, 0);
        Triangle(bottom, knot + new Vector3(-6f * scale, 0, 0), knot + new Vector3(6f * scale, 0, 0), new Color(color, 1f));
        var end = knot + new Vector3(MathF.Sin(Age * 0.08f + center.X) * 8f, 60f, 0) * scale;
        var cord = new Color(0.85f, 0.85f, 0.85f, 1f);
        Triangle(knot + new Vector3(-1f, 0, 0), knot + new Vector3(1f, 0, 0), end, cord);
        Triangle(knot + new Vector3(0, 0, -1f), knot + new Vector3(0, 0, 1f), end, cord);
    }
}
