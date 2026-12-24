using System.Numerics;
using FixedMathSharp;
using NFMWorldLibrary;
using NFMWorldLibrary.Backend;
using NFMWorldLibrary.FixedMath;

namespace NFMWorld;

/// <summary>
/// Queries the camera segment against terrain and the visible stage-piece meshes.
/// The returned factor is the safe fraction of the pivot-to-camera segment.
/// </summary>
internal sealed class FollowCameraCollision
{
    private const float TerrainClearance = 45f;
    private const float ObstacleClearance = 35f;

    private sealed class Piece
    {
        public Vector3d Position;
        public f64Euler Rotation;
        public float Scale;
        public bool Destroyed;
        public Vector3 Min;
        public Vector3 Max;
        public Vector3[] Triangles = [];
    }

    private readonly Dictionary<StageObject, Piece> _pieces = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<StageObject> _seen = new(ReferenceEqualityComparer.Instance);
    private BackendStage? _stage;

    public void Reset()
    {
        _stage = null;
        _pieces.Clear();
        _seen.Clear();
    }

    public float SafeFactor(Vector3 pivot, Vector3 desired, BackendStage stage)
    {
        Update(stage);

        var delta = desired - pivot;
        var length = delta.Length();

        if (!float.IsFinite(length) || length < 0.001f)
            return 1f;

        if (!float.IsFinite(pivot.Y) || !float.IsFinite(desired.Y))
            return 1f;

        var safe = TerrainFactor(stage.StageLoader, pivot, desired, length);

        foreach (var piece in _pieces.Values)
        {
            if (piece.Destroyed || piece.Triangles.Length == 0)
                continue;

            if (!SegmentIntersectsAabb(pivot, delta, piece.Min, piece.Max))
                continue;

            var hit = NearestTriangle(pivot, delta, piece.Triangles);
            if (hit >= 0f && hit < safe)
                safe = hit;
        }

        if (safe < 1f)
            safe = MathF.Max(0.08f, safe - ObstacleClearance / length);

        return safe;
    }

    public Vector3 ClampAboveTerrain(Vector3 point, BackendStage stage)
    {
        var terrainY = stage.StageLoader.TerrainSurfaceY(point.X, point.Z);

        if (!float.IsFinite(terrainY))
            return point;

        var maxY = terrainY - TerrainClearance;

        return point.Y > maxY ? point with { Y = maxY } : point;
    }

    private void Update(BackendStage stage)
    {
        if (!ReferenceEquals(_stage, stage))
        {
            _stage = stage;
            _pieces.Clear();
        }

        _seen.Clear();

        foreach (var obj in stage.Pieces)
        {
            if (obj is not StageObject piece)
                continue;

            if (piece.Kind is AiNodeKind.FixHoop or AiNodeKind.CheckPoint)
                continue;

            _seen.Add(piece);

            if (!_pieces.TryGetValue(piece, out var cached))
            {
                cached = new Piece();
                _pieces[piece] = cached;
                Rebuild(cached, piece);
            }
            else if (cached.Position != piece.Position
                     || cached.Rotation != piece.Rotation
                     || cached.Scale != piece.Scale)
            {
                Rebuild(cached, piece);
            }

            cached.Destroyed = piece.IsDestroyed;
        }

        if (_seen.Count == _pieces.Count)
            return;

        List<StageObject>? removed = null;

        foreach (var key in _pieces.Keys)
        {
            if (!_seen.Contains(key))
                (removed ??= []).Add(key);
        }

        if (removed is null)
            return;

        foreach (var key in removed)
            _pieces.Remove(key);
    }

    private static void Rebuild(Piece cached, StageObject piece)
    {
        cached.Position = piece.Position;
        cached.Rotation = piece.Rotation;
        cached.Scale = piece.Scale;

        var world = piece.LocalTransform * Matrix.CreateTranslation((Vector3)piece.Position);
        var triangles = new List<Vector3>();
        var min = new Vector3(float.MaxValue);
        var max = new Vector3(float.MinValue);

        foreach (var poly in piece.Rad.Polys)
        {
            var points = poly.Points;
            var indices = poly.Triangles;

            if (points is null || indices.Length < 3)
                continue;

            for (var i = 0; i + 2 < indices.Length; i += 3)
            {
                var ia = (int)indices[i];
                var ib = (int)indices[i + 1];
                var ic = (int)indices[i + 2];

                if ((uint)ia >= (uint)points.Length
                    || (uint)ib >= (uint)points.Length
                    || (uint)ic >= (uint)points.Length)
                    continue;

                var a = Vector3.Transform(points[ia], world);
                var b = Vector3.Transform(points[ib], world);
                var c = Vector3.Transform(points[ic], world);

                triangles.Add(a);
                triangles.Add(b);
                triangles.Add(c);

                min = Vector3.Min(min, Vector3.Min(a, Vector3.Min(b, c)));
                max = Vector3.Max(max, Vector3.Max(a, Vector3.Max(b, c)));
            }
        }

        cached.Triangles = triangles.Count == 0 ? [] : triangles.ToArray();
        cached.Min = min;
        cached.Max = max;
    }

    private static float TerrainFactor(StageLoader loader, Vector3 origin, Vector3 desired, float length)
    {
        var originTerrain = loader.TerrainSurfaceY(origin.X, origin.Z);

        if (float.IsFinite(originTerrain) && origin.Y > originTerrain - TerrainClearance)
            return 0.08f;

        var steps = Math.Clamp((int)(length / 50f), 16, 64);
        var lastSafe = 0f;

        for (var i = 1; i <= steps; i++)
        {
            var t = i / (float)steps;
            var point = Vector3.Lerp(origin, desired, t);
            var terrainY = loader.TerrainSurfaceY(point.X, point.Z);

            if (!float.IsFinite(terrainY) || point.Y <= terrainY - TerrainClearance)
            {
                lastSafe = t;

                continue;
            }

            var low = lastSafe;
            var high = t;

            for (var j = 0; j < 8; j++)
            {
                var mid = (low + high) * 0.5f;
                var sample = Vector3.Lerp(origin, desired, mid);
                var y = loader.TerrainSurfaceY(sample.X, sample.Z);

                if (float.IsFinite(y) && sample.Y > y - TerrainClearance)
                    high = mid;
                else
                    low = mid;
            }

            return low;
        }

        return 1f;
    }

    private static bool SegmentIntersectsAabb(Vector3 origin, Vector3 delta, Vector3 min, Vector3 max)
    {
        var tMin = 0f;
        var tMax = 1f;

        return Clip(origin.X, delta.X, min.X, max.X, ref tMin, ref tMax)
               && Clip(origin.Y, delta.Y, min.Y, max.Y, ref tMin, ref tMax)
               && Clip(origin.Z, delta.Z, min.Z, max.Z, ref tMin, ref tMax);
    }

    private static bool Clip(float origin, float delta, float min, float max, ref float tMin, ref float tMax)
    {
        if (MathF.Abs(delta) < 1e-8f)
            return origin >= min && origin <= max;

        var inverse = 1f / delta;
        var a = (min - origin) * inverse;
        var b = (max - origin) * inverse;

        if (a > b)
            (a, b) = (b, a);

        tMin = MathF.Max(tMin, a);
        tMax = MathF.Min(tMax, b);

        return tMin <= tMax;
    }

    private static float NearestTriangle(Vector3 origin, Vector3 direction, Vector3[] triangles)
    {
        var best = float.MaxValue;

        for (var i = 0; i + 2 < triangles.Length; i += 3)
        {
            var a = triangles[i];
            var b = triangles[i + 1];
            var c = triangles[i + 2];

            var edge1 = b - a;
            var edge2 = c - a;
            var p = Vector3.Cross(direction, edge2);
            var determinant = Vector3.Dot(edge1, p);

            if (MathF.Abs(determinant) < 1e-7f)
                continue;

            var inverse = 1f / determinant;
            var s = origin - a;
            var u = Vector3.Dot(s, p) * inverse;

            if (u < -1e-5f || u > 1.00001f)
                continue;

            var q = Vector3.Cross(s, edge1);
            var v = Vector3.Dot(direction, q) * inverse;

            if (v < -1e-5f || u + v > 1.00001f)
                continue;

            var t = Vector3.Dot(edge2, q) * inverse;

            if (t >= 0f && t <= 1f && t < best)
                best = t;
        }

        return best == float.MaxValue ? -1f : best;
    }
}
