namespace NFMWorldLibrary.Collision;

public readonly struct ShapeRamp(
    f64Vector3 rad,
    fix64 trackersZy,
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
    public fix64 TrackersZy => trackersZy;
    internal fix64 RadiusY => rad.Y;

    private readonly XzRotation _fromConto = new(-contoXz);
    private readonly XzRotation _fromTrackers = new(-trackersXz);

    private f64Vector3 ToLocal(in f64Vector3 position)
        => _fromTrackers.Apply(_fromConto.Apply(position + (contoPosition * -1)) + (trackersPosition * -1));

    /// <summary>Whether the ramp's box lies over or under a point, whatever its height.</summary>
    internal bool CoversXz(in f64Vector3 position)
    {
        var local = ToLocal(position);

        return fix64.Abs(local.X) <= rad.X && fix64.Abs(local.Z) <= rad.Z;
    }

    internal PlacedSurface? Surface { get; init; }

    public readonly struct Collision(fix64 zTmp, f64Vector3 newPosition)
    {
        public readonly fix64 zTmp = zTmp;
        public readonly f64Vector3 newPosition = newPosition;
        internal bool SupportsWheel => zTmp >= 0 && zTmp < 200;
    }

    public Collision? ResolveCollision(in f64Vector3 position)
    {
        if (Surface is { } surface)
        {
            if (!surface.Contains(position))
                return null;
            var depth = surface.Penetration(position);

            return new Collision(depth, depth > 0 && depth < 200 ? position + surface.Normal * depth : position);
        }

        fix64 zyPlus90 = trackersZy + 90;
        f64Vector3 localPosition = ToLocal(position);

        if (fix64.Abs(localPosition.X) > rad.X || fix64.Abs(localPosition.Y) > rad.Y || fix64.Abs(localPosition.Z) > rad.Z)
        {
            // Inside?
            return null;
        }

        localPosition =
            localPosition.RotateZy(zyPlus90); // technically this should be done before the check but og NFM does it like this

        fix64 zTmp = localPosition.Z;

        if (localPosition.Z > 0 && localPosition.Z < 200)
        {
            localPosition.Z = 0;
        }

        f64Vector3 newPosition = (localPosition.RotateZy(-zyPlus90).RotateXz(trackersXz) + trackersPosition).RotateXz(contoXz)
                                 + contoPosition;

        return new Collision(zTmp, newPosition);
    }
}
