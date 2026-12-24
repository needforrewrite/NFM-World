using NFMWorldLibrary;
using NFMWorldLibrary.Backend;
using NFMWorldLibrary.Util;
using NFMWorldMath;

namespace NFMWorld;

public class FollowCamera
{
    public static int FollowYOffset
    {
        get;
        set => field = Math.Clamp(value, CameraPreset.MinFollowY, CameraPreset.MaxFollowY);
    }

    private float _bcxz;
    private Euler _angle;

    public static int FollowZOffset
    {
        get;
        set => field = Math.Clamp(value, CameraPreset.MinFollowZ, CameraPreset.MaxFollowZ);
    }

    private static int _oldlookback = 0;
    private readonly FollowCameraCollision _collision = new();
    private BackendStage? _collisionStage;
    private float _collisionScale = 1f;

    public void ResetCollision()
    {
        _collision.Reset();
        _collisionStage = null;
        _collisionScale = 1f;
    }

    public void FollowTarget(
        PerspectiveCamera camera,
        ITransform obj,
        float cxz,
        float speed,
        float topSpeed,
        Vector3 target,
        BackendStage? stage = null
    )
    {
        var dx = target.X - (float)obj.Position.X;
        var dz = target.Z - (float)obj.Position.Z;
        var heading = dx * dx + dz * dz < 1f
            ? cxz
            : MathF.Atan2(-dx, dz) * (180f / MathF.PI);
        Follow(camera, obj, heading, 0, speed, topSpeed, stage);
    }

    public void Follow(
        PerspectiveCamera camera,
        ITransform obj,
        float cxz,
        int lookback,
        float speed,
        float topSpeed,
        BackendStage? stage = null
    )
    {
        // x: yaw = xz
        // y: pitch = zy
        // z: roll = xy
        _angle.Pitch = AngleSingle.FromDegrees(-10);
        var i28 = 2 + Math.Abs(_bcxz) / 4;

        if (i28 > 20)
        {
            i28 = 20;
        }

        var interpolateAngle = true;

        if (lookback != _oldlookback)
        {
            _oldlookback = lookback;
            interpolateAngle = false;
        }

        if (lookback != 0)
        {
            if (lookback == 2) //look right
            {
                if (_bcxz > -90)
                {
                    //_bcxz -= i28;
                    _bcxz = -90;
                }

                if (_bcxz < -90)
                {
                    _bcxz = -90;
                }
            }

            if (lookback == 3) //look left
            {
                if (_bcxz < 90)
                {
                    //_bcxz += i28;
                    _bcxz = 90;
                }

                if (_bcxz > 90)
                {
                    _bcxz = 90;
                }
            }

            if (lookback == -1) // look back
            {
                if (_bcxz > -180)
                {
                    //_bcxz -= i28;
                    _bcxz = -180;
                }

                if (_bcxz < -180)
                {
                    _bcxz = -180;
                }
            }
        }
        else if (Math.Abs(_bcxz) > i28)
        {
            if (_bcxz > 0)
            {
                //_bcxz -= i28;
                _bcxz = 0;
            }
            else
            {
                //_bcxz += i28;
                _bcxz = 0;
            }
        }
        else
        {
            _bcxz = 0;
        }

        cxz += _bcxz;
        _angle.Yaw = AngleSingle.FromDegrees(-cxz);

        var followDistance = 800 + FollowZOffset;

        if (CameraSettings.SmoothFov)
        {
            var speedRatio = topSpeed > 0f && float.IsFinite(speed)
                ? MathF.Min(MathF.Abs(speed) / topSpeed, 1f)
                : 0f;
            var targetFov = float.Lerp(CameraSettings.Fov, CameraSettings.Fov * 1.2f, speedRatio);
            camera.Fov = float.Lerp(camera.Fov, targetFov, 0.075f);
        }
        else
        {
            camera.Fov = CameraSettings.Fov;
        }

        var desiredPosition = new Vector3(
            (float)(obj.Position.X + (followDistance * UMath.Sin(cxz))),
            (float)(obj.Position.Y - 250 - FollowYOffset),
            (float)(obj.Position.Z - (followDistance * UMath.Cos(cxz)))
        );

        var position = ResolveCollision(obj, desiredPosition, stage);
        var lookDirection = (_angle * Vector3.UnitZ) * 100;
        var lookAtPoint = position + lookDirection;

        if (interpolateAngle)
        {
            camera.Position = position;
            camera.LookAt = lookAtPoint;
        }
        else
        {
            camera.PositionWithoutInterpolation = position;
            camera.LookAtWithoutInterpolation = lookAtPoint;
        }
    }

    private Vector3 ResolveCollision(ITransform obj, Vector3 desired, BackendStage? stage)
    {
        if (stage is null)
        {
            if (_collisionStage is not null)
                ResetCollision();

            return desired;
        }

        if (!ReferenceEquals(_collisionStage, stage))
        {
            _collisionStage = stage;
            _collision.Reset();
            _collisionScale = 1f;
        }

        var pivot = new Vector3(
            (float)obj.Position.X,
            (float)obj.Position.Y - 60f,
            (float)obj.Position.Z
        );

        var safe = _collision.SafeFactor(pivot, desired, stage);

        if (safe < _collisionScale)
            _collisionScale = safe;
        else
            _collisionScale = MathF.Min(1f, _collisionScale + 0.06f);

        var factor = MathF.Min(safe, _collisionScale);
        var resolved = Vector3.Lerp(pivot, desired, factor);

        return _collision.ClampAboveTerrain(resolved, stage);
    }
}
