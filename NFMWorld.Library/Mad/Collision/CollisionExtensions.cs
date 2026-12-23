using System.Diagnostics.CodeAnalysis;
using NFMWorldLibrary.Util;

namespace NFMWorldLibrary.Collision;

/// <summary>A fixed <c>RotateXz</c> with its sine and cosine kept, for shapes that never turn.</summary>
internal readonly struct XzRotation(fix64 xz)
{
    private readonly fix64 _cos = UMath.Cos(-xz);
    private readonly fix64 _sin = UMath.Sin(-xz);

    public f64Vector3 Apply(in f64Vector3 v) => new(v.X * _cos + v.Z * _sin, v.Y, v.X * -_sin + v.Z * _cos);
}

public static class CollisionExtensions
{
    extension(f64Vector3 vec)
    {
        public f64Vector3 RotateZy(fix64 zy)
        {
            var cos = UMath.Cos(zy);
            var sin = UMath.Sin(zy);

            return new f64Vector3(
                vec.X,
                vec.Y * cos + vec.Z * -sin,
                vec.Y * sin + vec.Z * cos
            );
        }

        public f64Vector3 RotateXz(fix64 xz) => new XzRotation(xz).Apply(vec);

        public (fix64 x1, fix64 x2) Coefficients(f64Vector3 v1, f64Vector3 v2)
        {
            // A^T A terms
            var a11 = f64Vector3.Dot(v1, v1);
            var a12 = f64Vector3.Dot(v1, v2);
            var a22 = f64Vector3.Dot(v2, v2);

            // A^T b terms
            var b1 = f64Vector3.Dot(v1, vec);
            var b2 = f64Vector3.Dot(v2, vec);

            var det = a11 * a22 - a12 * a12;

            if (fix64.Abs(det) < (fix64)1e-9)
            {
                ThrowArgumentException();

                return default;
            }

            var x1 = (a22 * b1 - a12 * b2) / det;
            var x2 = (-a12 * b1 + a11 * b2) / det;

            return (x1, x2);

            [DoesNotReturn]
            static void ThrowArgumentException()
            {
                throw new ArgumentException("v1 and v2 are linearly dependent");
            }
        }
    }

    extension(Vector2 vec)
    {
        public Vector2 RotateXz(fix64 xz)
        {
            var a = -xz;

            return new Vector2(
                (float)((fix64)vec.X * UMath.Cos(a) + (fix64)vec.Y * UMath.Sin(a)),
                (float)((fix64)vec.X * -UMath.Sin(a) + (fix64)vec.Y * UMath.Cos(a))
            );
        }
    }
}
