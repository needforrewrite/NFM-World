using NFMWorldLibrary;
using NFMWorldLibrary.Backend;
using NFMWorldLibrary.Collision;
using NFMWorldLibrary.FixedMath;
using NFMWorldLibrary.Util;

namespace NFMWorld;

internal sealed class WeatherCollision(BackendStage stage, Vector3 direction)
{
    private readonly Dictionary<StageObject, Piece> _pieces = new(ReferenceEqualityComparer.Instance);
    private readonly List<Piece> _indexed = [];
    private readonly List<Piece> _current = [];
    private readonly List<Piece> _candidates = [];
    private QuadTree<Piece>? _tree;

    public void Update()
    {
        _current.Clear();

        foreach (var obj in stage.Pieces)
        {
            if (obj is not StageObject { IsDestroyed: false, Kind: not AiNodeKind.FixHoop } piece)
                continue;

            if (!_pieces.TryGetValue(piece, out var cached)
                || cached.Position != piece.Position
                || cached.Rotation != piece.Rotation
                || cached.Scale != piece.Scale)
                cached = BuildPiece(piece);
            _current.Add(cached);
        }

        if (_current.SequenceEqual(_indexed))
            return;

        _indexed.Clear();
        _indexed.AddRange(_current);
        _pieces.Clear();
        _tree = null;

        fix64 left = fix64.MaxValue, top = fix64.MaxValue, right = fix64.MinValue, bottom = fix64.MinValue;

        foreach (var piece in _indexed)
        {
            _pieces[piece.Object] = piece;

            if (piece.Surfaces.Length == 0)
                continue;

            left = fix64.Min(left, piece.Bounds.Left);
            top = fix64.Min(top, piece.Bounds.Top);
            right = fix64.Max(right, piece.Bounds.Right);
            bottom = fix64.Max(bottom, piece.Bounds.Bottom);
        }

        if (right < left)
            return;

        _tree = new QuadTree<Piece>(left, top, right - left, bottom - top);

        foreach (var piece in _indexed)
        {
            if (piece.Surfaces.Length != 0)
                _tree.Insert(piece);
        }
    }

    public float SurfaceHeight(Vector3 position, float ground, out Vector3 normal)
    {
        normal = -Vector3.UnitY;

        if (_tree is not { } tree)
            return ground;

        var point = Project(position);

        if (!tree.Bounds.Contains((fix64)point.X, (fix64)point.Z))
            return ground;

        _candidates.Clear();
        tree.RetrievePoint(_candidates, (fix64)point.X, (fix64)point.Z);
        var height = ground;

        foreach (var piece in _candidates)
        {
            if (piece.Top >= height)
                continue;

            foreach (ref readonly var surface in piece.Surfaces.AsSpan())
            {
                if (surface.TryGetHeight(point, out var surfaceHeight) && surfaceHeight < height)
                {
                    height = surfaceHeight;
                    normal = surface.Normal;
                }
            }
        }

        return height;
    }

    /// <summary>
    /// True when a rain-facing surface of a stage piece lies above <paramref name="position"/>,
    /// i.e. something like a tunnel roof blocks the rain there.
    /// </summary>
    public bool IsCovered(Vector3 position)
    {
        var surface = SurfaceHeight(position, position.Y, out var normal);

        return surface < position.Y && normal.Y < -0.5f;
    }

    // Positions along a drop's fall path share the same projected X and Z.
    private Vector3 Project(Vector3 point) => new(point.X - point.Y * direction.X, point.Y, point.Z - point.Y * direction.Z);

    private Piece BuildPiece(StageObject piece)
    {
        var world = piece.LocalTransform * Matrix.CreateTranslation((Vector3)piece.Position);
        var surfaces = new List<Surface>();
        var min = new Vector3(float.MaxValue);
        var max = new Vector3(float.MinValue);

        foreach (var poly in piece.Rad.Polys)
        {
            for (var i = 0; i + 2 < poly.Triangles.Length; i += 3)
            {
                var worldA = Vector3.Transform(poly.Points[poly.Triangles[i]], world);
                var worldB = Vector3.Transform(poly.Points[poly.Triangles[i + 1]], world);
                var worldC = Vector3.Transform(poly.Points[poly.Triangles[i + 2]], world);
                var a = Project(worldA);
                var b = Project(worldB);
                var c = Project(worldC);
                var edge1 = b - a;
                var edge2 = c - a;
                var area = edge1.X * edge2.Z - edge1.Z * edge2.X;

                if (!float.IsFinite(area) || MathF.Abs(area) < 0.001f)
                    continue;

                var normal = Vector3.Normalize(Vector3.Cross(worldB - worldA, worldC - worldA));
                if (Vector3.Dot(normal, direction) > 0f)
                    normal = -normal;

                surfaces.Add(new Surface(a, edge1, edge2, 1f / area, normal));
                min = Vector3.Min(min, Vector3.Min(a, Vector3.Min(b, c)));
                max = Vector3.Max(max, Vector3.Max(a, Vector3.Max(b, c)));
            }
        }

        var bounds = surfaces.Count == 0 ? default : new f64Bounds(
            (fix64)min.X,
            (fix64)min.Z,
            (fix64)max.X - (fix64)min.X,
            (fix64)max.Z - (fix64)min.Z
        );

        return new Piece(piece, piece.Position, piece.Rotation, piece.Scale, bounds, min.Y, surfaces.ToArray());
    }

    private sealed record Piece(
        StageObject Object,
        f64Vector3 Position,
        f64Euler Rotation,
        float Scale,
        f64Bounds Bounds,
        float Top,
        Surface[] Surfaces)
        : IQuadObject;

    private readonly record struct Surface(Vector3 Origin, Vector3 Edge1, Vector3 Edge2, float InverseArea, Vector3 Normal)
    {
        public bool TryGetHeight(Vector3 point, out float height)
        {
            var x = point.X - Origin.X;
            var z = point.Z - Origin.Z;
            var u = (x * Edge2.Z - z * Edge2.X) * InverseArea;
            var v = (Edge1.X * z - Edge1.Z * x) * InverseArea;
            height = Origin.Y + u * Edge1.Y + v * Edge2.Y;

            return u >= -1e-5f && v >= -1e-5f && u + v <= 1.00001f;
        }
    }
}
