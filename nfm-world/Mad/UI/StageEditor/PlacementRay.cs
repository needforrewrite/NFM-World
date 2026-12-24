using System.Numerics;
using NFMWorldLibrary;
using NFMWorldLibrary.Rad;

namespace NFMWorld;

internal sealed class PlacementRay(Vector3 origin, Vector3 direction)
{
    private float _depth = float.PositiveInfinity;
    private Vector3? _anchor, _line;
    private float _anchorDistance = 500 * 500, _lineDistance = 500 * 500;
    private Vector3 _surfaceNormal;
    private StageTerrain? _terrain;

    public void HitTerrain(StageTerrain terrain, Vector4 bounds)
    {
        if (!terrain.Raycast(origin, direction, bounds, out var hit))
            return;
        float depth = Vector3.Dot(hit - origin, direction) / direction.LengthSquared();

        if (depth >= _depth)
            return;
        _terrain = terrain;
        _depth = depth;
        _surfaceNormal = -Vector3.UnitY;
    }

    public bool Hit(Rad3d model, Vector3 center, Matrix4x4 transform)
    {
        var toCenter = center - origin;
        var depth = Vector3.Dot(toCenter, direction);
        float radius = (model.MaxRadius + 1f) * Vector3.TransformNormal(Vector3.UnitX, transform).Length();

        if (depth < -radius
            || depth - radius >= _depth
            || (toCenter - direction * depth).LengthSquared() > radius * radius)
            return false;

        var previous = _depth;

        foreach (var poly in model.Polys)
        {
            var indices = poly.Triangles;

            for (int i = 0; i + 2 < indices.Length; i += 3)
            {
                var a = Vector3.TransformNormal(poly.Points[indices[i]], transform) + center;
                var b = Vector3.TransformNormal(poly.Points[indices[i + 1]], transform) + center;
                var c = Vector3.TransformNormal(poly.Points[indices[i + 2]], transform) + center;
                var ab = b - a;
                var ac = c - a;
                var h = Vector3.Cross(direction, ac);
                var det = Vector3.Dot(ab, h);

                if (MathF.Abs(det) < 0.001f)
                    continue;
                var s = origin - a;
                var u = Vector3.Dot(s, h) / det;
                var q = Vector3.Cross(s, ab);
                var v = Vector3.Dot(direction, q) / det;

                if (u < -0.001f || v < -0.001f || u + v > 1.001f)
                    continue;
                var t = Vector3.Dot(ac, q) / det;

                if (t < 0 || t >= _depth)
                    continue;
                _terrain = null;
                _depth = t;
                _surfaceNormal = Vector3.Normalize(Vector3.Cross(ab, ac));
            }
        }

        return _depth < previous;
    }

    public void Attach(Rad3d model, Vector3 center, Matrix4x4 transform, Rad3d pending, Matrix4x4 yaw)
    {
        foreach (var point in model.Atp)
        {
            var anchor = center + Vector3.TransformNormal(new Vector3(point.X, 0, point.Y), transform);
            Consider(anchor);
            foreach (var own in pending.Atp)
                Consider(anchor - Vector3.TransformNormal(new Vector3(own.X, 0, own.Y), yaw));
        }

        if (model.AtLines is not { Count: > 0 } lines)
            return;
        var normal = Vector3.TransformNormal(Vector3.UnitY, transform);
        var denominator = Vector3.Dot(direction, normal);

        if (Math.Abs(denominator) < 0.0001f)
            return;
        var depth = Vector3.Dot(center - origin, normal) / denominator;

        if (depth <= 0 || depth > _depth + 1)
            return;
        var local = origin + direction * depth - center;

        foreach (var (axis, offset) in lines)
        {
            var alongX = axis == AttachmentLineDirection.X;
            var along = Vector3.TransformNormal(alongX ? Vector3.UnitX : Vector3.UnitZ, transform);
            var across = Vector3.TransformNormal(alongX ? Vector3.UnitZ : Vector3.UnitX, transform);
            var length = Vector3.Dot(local, along) / along.LengthSquared();

            if (Math.Abs(length) > model.MaxRadius + 1)
                continue;
            var projected = along * length + across * (float)offset;
            var distance = Vector3.DistanceSquared(projected, local);

            if (distance < _lineDistance)
            {
                _lineDistance = distance;
                _line = center + projected;
            }
        }
    }

    private void Consider(Vector3 candidate)
    {
        var depth = Vector3.Dot(candidate - origin, direction);

        if (depth <= 0 || depth > _depth + 1)
            return;
        var distance = Vector3.DistanceSquared(candidate, origin + direction * depth);

        if (distance < _anchorDistance)
        {
            _anchorDistance = distance;
            _anchor = candidate;
        }
    }

    public bool Resolve(float grid, float offset, out Vector3 position)
    {
        position = default;

        if ((_anchor ?? _line) is { } snapped)
            position = snapped;
        else
        {
            var depth = _depth;

            if (!float.IsFinite(depth))
            {
                if (MathF.Abs(direction.Y) < 0.0001f)
                    return false;
                depth = (World.Ground - origin.Y) / direction.Y;

                if (depth <= 0)
                    return false;
            }

            position = origin + direction * depth;

            if (grid > 0 && (!float.IsFinite(_depth) || Math.Abs(_surfaceNormal.Y) > 0.001f))
            {
                var before = position;
                position.X = MathF.Round(position.X / grid) * grid;
                position.Z = MathF.Round(position.Z / grid) * grid;
                if (_terrain != null)
                    position.Y = _terrain.SurfaceY(position.X, position.Z);
                else if (float.IsFinite(_depth))
                    position.Y -= Vector3.Dot(position - before, _surfaceNormal) / _surfaceNormal.Y;
            }
        }

        position.Y += offset;

        return true;
    }
}
