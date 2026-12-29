using System.Numerics;
using FixedMathSharp;
using NFMWorldLibrary;
using NFMWorldLibrary.FixedMath;
using NFMWorldLibrary.Util;

namespace NFMWorld;

public enum GizmoAxis
{
    None,
    X,
    Y,
    Z,
    RotY,
    RotX,
    RotZ,
    Scale
}

internal static class PieceGizmo
{
    internal static bool SupportsTransform(PiecePlacement piece) =>
        piece.Type == PiecePlacementType.CollisionObject && !piece.IsWall;

    internal sealed class SnapPoints
    {
        private readonly List<Vector3d> _moving = [];
        private readonly List<Vector3d> _fixed = [];

        internal void Add(PiecePlacement piece, bool selected)
        {
            if (!SupportsTransform(piece) || piece.Object.Atp.Length == 0)
                return;
            var points = selected ? _moving : _fixed;
            var rotation = Matrix4x4.CreateFromEuler((Euler)piece.Rotation);

            foreach (var point in piece.Object.Atp)
            {
                var offset = Vector3.TransformNormal(new Vector3(point.X, 0, point.Y) * piece.Scale, rotation);
                points.Add(piece.Position + Vector3d.FromDouble(offset.X, offset.Y, offset.Z));
            }
        }

        internal Vector3d? FindTranslation(Vector3d drag)
        {
            double best = 500 * 500;
            Vector3d? translation = null;

            foreach (var source in _moving)
            {
                var moved = source + drag;

                foreach (var target in _fixed)
                {
                    var gap = target - moved;
                    double x = (double)gap.X, y = (double)gap.Y, z = (double)gap.Z;
                    var distance = x * x + y * y + z * z;

                    if (distance >= best)
                        continue;
                    best = distance;
                    translation = target - source;
                }
            }

            return translation;
        }
    }

    internal static Matrix4x4 RingFrame(GizmoAxis axis, f64Euler rotation)
    {
        var yaw = Matrix4x4.CreateRotationY(-(float)rotation.Yaw.Radians);

        return axis switch
        {
            GizmoAxis.RotX => yaw,
            GizmoAxis.RotZ => Matrix4x4.CreateRotationX((float)rotation.Pitch.Radians) * yaw,
            _ => Matrix4x4.Identity
        };
    }

    internal static Vector3 RingPoint(GizmoAxis axis, Matrix4x4 frame, float angle)
    {
        var (s, c) = MathF.SinCos(angle);

        return Vector3.TransformNormal(axis switch
        {
            GizmoAxis.RotX => new Vector3(0, c, s),
            GizmoAxis.RotZ => new Vector3(c, s, 0),
            _ => new Vector3(c, 0, s)
        }, frame);
    }

    internal static Fixed64 Degrees(f64Euler rotation, GizmoAxis axis) => axis switch
    {
        GizmoAxis.RotX => rotation.Pitch.Degrees,
        GizmoAxis.RotZ => rotation.Roll.Degrees,
        _ => rotation.Yaw.Degrees
    };

    internal static PiecePlacement Scale(PiecePlacement start, Vector3d pivot, float factor)
    {
        if (factor == 1)
            return start;
        var scale = start.Scale * factor;

        if (!float.IsFinite(scale) || scale <= 0)
            return start;

        return start with
        {
            Position = pivot + (start.Position - pivot) * (Fixed64)factor,
            UniformScale = scale == 1 ? null : scale,
            LegacyModel = false
        };
    }

    internal static PiecePlacement Rotate(PiecePlacement start, Vector3d pivot, GizmoAxis axis, Fixed64 angle, bool group)
    {
        if (angle == 0)
            return start;
        var rotation = start.Rotation;
        var position = start.Position;
        var value = f64AngleSingle.FromDegrees((Degrees(rotation, axis) + angle) % 360);

        if (group)
        {
            var (sin, cos) = double.SinCosPi((double)angle / 180);
            var offset = position - pivot;
            var x = (double)offset.X;
            var y = (double)offset.Y;
            var z = (double)offset.Z;
            position = pivot
                       + (axis switch
            {
                GizmoAxis.RotX => Vector3d.FromDouble(x, y * cos - z * sin, y * sin + z * cos),
                GizmoAxis.RotZ => Vector3d.FromDouble(x * cos - y * sin, x * sin + y * cos, z),
                _ => Vector3d.FromDouble(x * cos - z * sin, y, x * sin + z * cos)
            });
        }

        if (axis == GizmoAxis.RotY)
            rotation.Yaw = value;
        else if (!group)
        {
            if (axis == GizmoAxis.RotX)
                rotation.Pitch = value;
            else
                rotation.Roll = value;
        }
        else
        {
            var radians = (float)((double)angle * Math.PI / 180);
            var delta = axis == GizmoAxis.RotX ? Matrix4x4.CreateRotationX(radians) : Matrix4x4.CreateRotationZ(radians);
            rotation = FromMatrix(Matrix4x4.CreateFromEuler((Euler)rotation) * delta);
        }

        return start with { Position = position, Rotation = rotation, LegacyModel = start.LegacyModel && axis == GizmoAxis.RotY };
    }

    internal static bool TryEditField(
        PiecePlacement start,
        PiecePlacement primary,
        Vector3d pivot,
        GizmoAxis axis,
        float value,
        out PiecePlacement result
    )
    {
        try
        {
            result = EditField(start, primary, pivot, axis, value);

            return true;
        }
        catch (OverflowException)
        {
            result = start;

            return false;
        }
    }

    internal static PiecePlacement EditField(
        PiecePlacement start,
        PiecePlacement primary,
        Vector3d pivot,
        GizmoAxis axis,
        float value
    )
    {
        if (axis is GizmoAxis.X or GizmoAxis.Y or GizmoAxis.Z)
        {
            var delta = axis switch
            {
                GizmoAxis.X => new Vector3d((Fixed64)value - primary.Position.X, 0, 0),
                GizmoAxis.Y => new Vector3d(0, (Fixed64)(value + 250) - primary.Position.Y, 0),
                _ => new Vector3d(0, 0, (Fixed64)value - primary.Position.Z)
            };

            return start with { Position = start.Position + delta };
        }

        if (axis == GizmoAxis.Scale)
        {
            if (value <= 0 || !SupportsTransform(start))
                return start;
            var scaled = Scale(start, pivot, value / primary.Scale);

            return start.Scale == primary.Scale && value != primary.Scale
                ? scaled with { UniformScale = value == 1 ? null : value } : scaled;
        }

        var angle = (Fixed64)(value % 360) - Degrees(primary.Rotation, axis);

        if (angle == 0)
            return start;
        if (axis == GizmoAxis.RotY)
            return Rotate(start, pivot, axis, angle, true);
        if (!SupportsTransform(start))
            return start;

        // Pitch and roll fields follow the primary piece's local axes.
        var frame = RingFrame(axis, primary.Rotation);
        var radians = (float)((double)angle * Math.PI / 180);
        var turn = axis == GizmoAxis.RotX ? Matrix4x4.CreateRotationX(radians) : Matrix4x4.CreateRotationZ(radians);
        var deltaRotation = Matrix4x4.Transpose(frame) * turn * frame;
        var offset = Vector3.TransformNormal((Vector3)(start.Position - pivot), deltaRotation);
        var rotation = start.Rotation == primary.Rotation
            ? Rotate(start, pivot, axis, angle, false).Rotation
            : FromMatrix(Matrix4x4.CreateFromEuler((Euler)start.Rotation) * deltaRotation);

        return start with
        {
            Position = pivot + Vector3d.FromDouble(offset.X, offset.Y, offset.Z),
            Rotation = rotation,
            LegacyModel = false
        };
    }

    // Invert Matrix.CreateFromEuler, folding roll into yaw at vertical pitch.
    internal static f64Euler FromMatrix(Matrix4x4 m)
    {
        static f64AngleSingle Angle(double radians) =>
            f64AngleSingle.FromDegrees((Fixed64)Math.Round(radians * 180 / Math.PI, 4));

        var horizontal = Math.Sqrt(m.M31 * m.M31 + m.M33 * m.M33);

        return new f64Euler(
            Angle(horizontal < 1e-6 ? Math.Atan2(m.M13, m.M11) : Math.Atan2(-m.M31, m.M33)),
            Angle(Math.Atan2(-m.M32, horizontal)),
            Angle(horizontal < 1e-6 ? 0 : Math.Atan2(m.M12, m.M22))
        );
    }
}
