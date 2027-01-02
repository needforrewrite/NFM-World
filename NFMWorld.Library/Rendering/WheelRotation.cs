using NFMWorldLibrary.Util;

namespace NFMWorldLibrary.Rendering;

public static class WheelRotation
{
    public static Matrix Create(Euler rotation, float camber, float toe)
    {
        // Spin in wheel space before tilting the axle and steering it.
        var spin = Matrix.CreateRotationX(rotation.Pitch.Radians);
        var tilt = Matrix.CreateRotationZ(camber * (MathF.PI / 180f));
        var steer = Matrix.CreateRotationY(-rotation.Yaw.Radians - toe * (MathF.PI / 180f));
        var result = spin * tilt * steer;

        return rotation.Roll.Radians == 0 ? result : Matrix.CreateRotationZ(rotation.Roll.Radians) * result;
    }
}
