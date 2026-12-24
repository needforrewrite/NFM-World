using System.Diagnostics.CodeAnalysis;

namespace NFMWorldLibrary.Collision;

public readonly struct ShapeWall(
    f64Vector3 rad,
    fix64 trackersXz,
    f64Vector3 trackersPosition,
    fix64 contoXz,
    f64Vector3 contoPosition
)
{
    public f64Vector3 GameObjectPosition => contoPosition;
    public f64Vector3 TrackersPosition => trackersPosition;
    public fix64 GameObjectXz => contoXz;
    public fix64 TrackersXz => trackersXz;
    internal fix64 NormalRadius => rad.Z;
    internal PlacedSurface? Surface { get; init; }

    private readonly f64Vector3 _pushDirection = new f64Vector3(0, 0, 1).RotateXz(trackersXz).RotateXz(contoXz);

    private readonly XzRotation _fromConto = new(-contoXz);
    private readonly XzRotation _fromTrackers = new(-trackersXz);

    private f64Vector3 ToLocal(in f64Vector3 position) =>
        _fromTrackers.Apply(_fromConto.Apply(position - contoPosition) - trackersPosition);

    internal bool BlocksPoint(in f64Vector3 position)
    {
        if (Surface is { } surface)
            return surface.Contains(position);
        var local = ToLocal(position);

        return fix64.Abs(local.X) <= rad.X
               && fix64.Abs(local.Y) <= rad.Y
               && fix64.Abs(local.Z) <= rad.Z;
    }

    internal f64Vector3 GetBoostDirection(in f64Vector3 position, in f64Vector3 velocity)
    {
        // NFMM marks boost walls by their radius along the push axis.
        if (Surface is { } surface)
            return surface.Boost && surface.Contains(position) && f64Vector3.Dot(velocity, surface.Normal) > 0
                ? surface.Normal : default;
        if (rad.Z != 287 || f64Vector3.Dot(velocity, _pushDirection) <= 0)
            return default;

        var local = ToLocal(position);

        return fix64.Abs(local.X) < rad.X && fix64.Abs(local.Y) < rad.Y && fix64.Abs(local.Z) < rad.Z
            ? _pushDirection
            : default;
    }

    public readonly struct Collision(f64Vector3 positionDelta, f64Vector3 impactComponent)
    {
        public readonly f64Vector3
            positionDelta = positionDelta; // how much we have to translate the wheels to push out from the box

        public readonly f64Vector3 impactComponent = impactComponent; // the component of velocity pointing directly into the box
    }

    public Collision? ResolveCollision(in f64Vector3 position, in f64Vector3 velocity)
    {
        if (Surface is { } surface)
        {
            var speed = f64Vector3.Dot(velocity, surface.Normal);
            var depth = surface.Penetration(position);

            if (speed >= 0 || depth < 0 || !surface.Contains(position))
                return null;

            return new Collision(surface.Normal * depth, surface.Normal * speed);
        }

        var localPosition = ToLocal(position);

        if (fix64.Abs(localPosition.X) > rad.X || fix64.Abs(localPosition.Y) > rad.Y || fix64.Abs(localPosition.Z) > rad.Z)
        {
            // Inside?
            return null;
        }

        var normalSpeed = f64Vector3.Dot(velocity, _pushDirection);

        if (normalSpeed >= 0)
            return null;

        fix64 penetration = rad.Z - localPosition.Z;

        if (penetration < 0)
        {
            ThrowInvalidOperationException(penetration);
        }

        f64Vector3 positionDelta = _pushDirection * penetration;
        f64Vector3 impactComponent = _pushDirection * normalSpeed;

        return new Collision(positionDelta, impactComponent);

        [DoesNotReturn]
        static void ThrowInvalidOperationException(fix64 penetration)
        {
            throw new InvalidOperationException("Expected non-negative penetration, got: " + penetration);
        }
    }
}
