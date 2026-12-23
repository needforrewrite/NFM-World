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

    public readonly struct Collision(fix64 zTmp, f64Vector3 newPosition)
    {
        public readonly fix64 zTmp = zTmp;
        public readonly f64Vector3 newPosition = newPosition;
        internal bool SupportsWheel => zTmp >= 0 && zTmp < 200;
    }

    public Collision? ResolveCollision(in f64Vector3 position)
    {
        fix64 zyPlus90 = trackersZy + 90;
        f64Vector3 localPosition =
            ((position + (contoPosition * -1)).RotateXz(-contoXz) + (trackersPosition * -1)).RotateXz(-trackersXz);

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
