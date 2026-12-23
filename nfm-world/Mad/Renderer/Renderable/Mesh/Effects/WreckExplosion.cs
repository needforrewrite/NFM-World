using NFMWorld.Graphics;
using NFMWorldLibrary;
using NFMWorldLibrary.Backend;

namespace NFMWorld;

/// <summary>The body's polygons and the wheels fly apart, tumble and settle on the ground.</summary>
internal sealed class WreckExplosion(CarVisual visual, IGraphicsDevice device) : WreckEffect(visual, device)
{
    private const float Gravity = 1.1f;
    private const float Soot = 0.75f;

    private struct Piece
    {
        public Vector3 Position, Velocity, Axis, Normal;
        public Quaternion Rotation, Rest;
        public float Spin, RestHeight;
        public int Start, Count;
        public bool Landed;
    }

    private Piece[] _pieces = [];
    private Vector3[] _offsets = [];
    private Color[] _colors = [];
    private int _pieceCount;
    private bool _exploded;
    private float _ground;
    private Vector3 _lastPosition;
    private Vector3 _carVelocity;

    public override void GameTick(BackendStage? stage)
    {
        var position = CarPosition;
        _carVelocity = position - _lastPosition;
        _lastPosition = position;
        // A teleport is not momentum.
        if (_carVelocity.LengthSquared() > 100f * 100f)
            _carVelocity = Vector3.Zero;

        base.GameTick(stage);
    }

    protected override void Stop()
    {
        _exploded = false;
        _pieceCount = 0;
        Visual.HideBody = false;
    }

    protected override void Update()
    {
        if (!_exploded)
        {
            // The world matrix only exists once the car has been drawn.
            if (Visual.MatrixWorld.M44 == 0)
                return;
            Explode();

            return;
        }

        for (var i = 0; i < _pieceCount; i++)
        {
            ref var piece = ref _pieces[i];

            if (piece.Landed)
            {
                piece.Rotation = Quaternion.Slerp(piece.Rotation, piece.Rest, 0.25f);

                continue;
            }

            piece.Velocity *= 0.985f;
            piece.Velocity.Y += Gravity;
            piece.Position += piece.Velocity;
            piece.Rotation = Quaternion.Normalize(Quaternion.CreateFromAxisAngle(piece.Axis, piece.Spin) * piece.Rotation);

            var floor = _ground - piece.RestHeight;

            if (piece.Position.Y < floor || piece.Velocity.Y < 0)
                continue;

            piece.Position.Y = floor;

            if (piece.Velocity.Y > 9f)
            {
                piece.Velocity.Y *= -0.3f;
                piece.Velocity.X *= 0.5f;
                piece.Velocity.Z *= 0.5f;
                piece.Spin *= 0.6f;
            }
            else
            {
                piece.Landed = true;
                piece.Rest = FlatRotation(piece.Rotation, piece.Normal);
            }
        }
    }

    private static Quaternion FlatRotation(Quaternion rotation, Vector3 normal)
    {
        var current = Vector3.Transform(normal, rotation);
        var target = current.Y > 0 ? Vector3.UnitY : -Vector3.UnitY;
        var axis = Vector3.Cross(current, target);
        var sin = axis.Length();

        if (sin < 0.0001f)
            return rotation;

        var angle = MathF.Atan2(sin, Vector3.Dot(current, target));

        return Quaternion.Normalize(Quaternion.CreateFromAxisAngle(axis / sin, angle) * rotation);
    }

    private void Explode()
    {
        var vertices = CountCarVertices();
        EnsureCapacity(vertices);

        if (_offsets.Length < vertices)
        {
            _offsets = new Vector3[vertices];
            _colors = new Color[vertices];
        }

        var pieces = Visual.Mesh.Polys.Length + PartCount - 1;
        if (_pieces.Length < pieces)
            _pieces = new Piece[pieces];

        var world = Visual.MatrixWorld;
        var center = world.Translation;
        _ground = Visual.Car.CarPhysics.Mtouch
            ? CarPosition.Y + Visual.Mesh.GroundAt
            : MathF.Max(World.Ground, CarPosition.Y + Visual.Mesh.GroundAt);
        _pieceCount = 0;
        var vertex = 0;

        foreach (var poly in Visual.Mesh.Polys)
        {
            if (poly.Triangles.Length == 0)
                continue;

            var position = Vector3.Transform(poly.Centroid, world);
            var normal = Vector3.TransformNormal(poly.Normal, world);
            normal = normal.LengthSquared() > 0.0001f ? Vector3.Normalize(normal) : -Vector3.UnitY;
            var color = Shade((Vector3)poly.Color.Snap(World.Snap) * Soot, normal);
            var start = vertex;

            foreach (var index in poly.Triangles)
            {
                _offsets[vertex] = Vector3.TransformNormal(poly.Points[(int)index] - poly.Centroid, world);
                _colors[vertex++] = color;
            }

            AddPiece(position, center, normal, start, vertex - start, 1f);
        }

        for (var part = 1; part < PartCount; part++)
        {
            var mesh = Part(part, out var toCar);
            var toWorld = toCar * world;
            var position = toWorld.Translation;
            var axle = Vector3.Normalize(Vector3.TransformNormal(Vector3.UnitX, toWorld));
            var halfWidth = 1f;
            var start = vertex;

            foreach (var poly in mesh.Polys)
            {
                var color = Shade(
                    (Vector3)poly.Color.Snap(World.Snap) * Soot,
                    Vector3.TransformNormal(poly.Normal, toWorld)
                );

                foreach (var index in poly.Triangles)
                {
                    var offset = Vector3.TransformNormal(poly.Points[(int)index], toWorld);
                    halfWidth = MathF.Max(halfWidth, MathF.Abs(Vector3.Dot(offset, axle)));
                    _offsets[vertex] = offset;
                    _colors[vertex++] = color;
                }
            }

            if (vertex > start)
                AddPiece(position, center, axle, start, vertex - start, halfWidth);
        }

        _exploded = true;
        Visual.HideBody = true;
    }

    private void AddPiece(Vector3 position, Vector3 center, Vector3 normal, int start, int count, float restHeight)
    {
        var outward = position - center;
        outward.Y *= 0.3f;
        outward = outward.LengthSquared() > 1f ? Vector3.Normalize(outward) : Vector3.UnitX;
        var spinAxis = new Vector3(URandom.Single() - 0.5f, URandom.Single() - 0.5f, URandom.Single() - 0.5f);

        _pieces[_pieceCount++] = new Piece
        {
            Position = position,
            Velocity = _carVelocity
                       + outward * (3f + URandom.Single() * 11f)
                       + new Vector3(0, -7f - URandom.Single() * 19f, 0),
            Axis = Vector3.Normalize(spinAxis + new Vector3(0.001f, 0, 0)),
            Normal = normal,
            Rotation = Quaternion.Identity,
            Spin = 0.05f + URandom.Single() * 0.2f,
            RestHeight = restHeight,
            Start = start,
            Count = count
        };
    }

    public override void Render(ICommandBuffer cb, Camera camera, Lighting? lighting)
    {
        if (!_exploded)
            return;

        Begin();

        for (var i = 0; i < _pieceCount; i++)
        {
            ref var piece = ref _pieces[i];
            var end = piece.Start + piece.Count;

            for (var v = piece.Start; v + 2 < end; v += 3)
            {
                Triangle(
                    piece.Position + Vector3.Transform(_offsets[v], piece.Rotation),
                    piece.Position + Vector3.Transform(_offsets[v + 1], piece.Rotation),
                    piece.Position + Vector3.Transform(_offsets[v + 2], piece.Rotation),
                    _colors[v]
                );
            }
        }

        if (Upload(cb))
            Draw(cb, camera, Effects.ParticleOpaquePipeline, Matrix.Identity, 0, VertexCount);
    }
}
