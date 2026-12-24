using NFMWorldLibrary.FixedMath;
using NFMWorldLibrary.Rad;
using NFMWorldLibrary.Util;

namespace NFMWorldLibrary.Collision;

internal sealed class PlacedSurface
{
    private readonly f64Vector3 _x, _y, _z, _radius;
    private readonly fix64 _offset;
    internal readonly f64Vector3 Center, Normal;
    internal readonly bool Boost;

    internal static f64Vector3 Tilt(f64Vector3 v, f64Euler rotation)
    {
        var sin = UMath.Sin(rotation.Roll.Degrees);
        var cos = UMath.Cos(rotation.Roll.Degrees);

        return new f64Vector3(v.X * cos - v.Y * sin, v.X * sin + v.Y * cos, v.Z)
            .RotateZy(rotation.Pitch.Degrees);
    }

    internal PlacedSurface(Rad3dBoxDef box, f64Vector3 position, f64Euler rotation, fix64 scale)
    {
        f64Vector3 Rotate(f64Vector3 v) => Tilt(v, rotation).RotateXz(rotation.Yaw.Degrees);
        _x = Rotate(new(1, 0, 0));
        _y = Rotate(new(0, 1, 0));
        _z = Rotate(new(0, 0, 1));
        Center = position + Rotate(box.Translation * scale);
        _radius = box.Radius * scale;

        // RAD ramps use the inverse pitch convention. Wall planes sit on the outer face.
        bool alongZ = box.Zy is 90 or -90 || (box.Xy is not (90 or -90) && box.Zy != 0);
        int angle = alongZ ? box.Zy : box.Xy;
        var axis = alongZ ? _z : _x;

        if (angle is 90 or -90)
        {
            Normal = axis * (angle > 0 ? -1 : 1);
            var depth = alongZ ? box.Radius.Z : box.Radius.X;
            _offset = depth * scale;
            Boost = depth == 287;
        }
        else
            Normal = axis * UMath.Sin(angle) - _y * UMath.Cos(angle);
    }

    internal bool Contains(f64Vector3 point)
    {
        var delta = point - Center;

        return fix64.Abs(f64Vector3.Dot(delta, _x)) <= _radius.X
               && fix64.Abs(f64Vector3.Dot(delta, _y)) <= _radius.Y
               && fix64.Abs(f64Vector3.Dot(delta, _z)) <= _radius.Z;
    }

    internal fix64 Penetration(f64Vector3 point) => _offset - f64Vector3.Dot(point - Center, Normal);

    /// <summary>Height of a drivable surface at a point, or null when the box does not reach it.</summary>
    internal fix64? SurfaceY(fix64 x, fix64 z)
    {
        var y = Center.Y + (_offset - (x - Center.X) * Normal.X - (z - Center.Z) * Normal.Z) / Normal.Y;

        return Contains(new f64Vector3(x, y, z)) ? y : null;
    }
}
