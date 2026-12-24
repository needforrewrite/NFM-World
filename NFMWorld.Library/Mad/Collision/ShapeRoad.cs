namespace NFMWorldLibrary.Collision;

public readonly struct ShapeRoad(f64Vector3 rad, f64Vector3 trackersPosition, fix64 contoXz, f64Vector3 contoPosition)
{
    public f64Vector3 Radius => rad;
    public f64Vector3 GameObjectPosition => contoPosition;
    public f64Vector3 TrackersPosition => trackersPosition;
    public fix64 GameObjectXz => contoXz;

    private readonly f64Vector3 worldBoxPosition = trackersPosition.RotateXz(contoXz) + contoPosition;
    private readonly XzRotation _fromConto = new(-contoXz);

    internal fix64 SurfaceY => worldBoxPosition.Y;

    /// <summary>Whether the box lies over or under a point, whatever its height.</summary>
    internal bool CoversXz(in f64Vector3 position)
    {
        var local = _fromConto.Apply(position - contoPosition) - trackersPosition;

        return fix64.Abs(local.X) <= rad.X && fix64.Abs(local.Z) <= rad.Z;
    }

    public readonly struct Collision(fix64 newY)
    {
        public readonly fix64 newY = newY;
    }

    public Collision? ResolveCollision(in f64Vector3 position, bool terrain = false)
    {
        var localPosition = _fromConto.Apply(position + (contoPosition * -1)) + (trackersPosition * -1);

        if (fix64.Abs(localPosition.X) > rad.X || fix64.Abs(localPosition.Y) > rad.Y || fix64.Abs(localPosition.Z) > rad.Z)
        {
            // Inside?
            return null;
        }

        if ((!terrain && worldBoxPosition.Y == World.Ground) || localPosition.Y <= -5)
        {
            return null;
        }

        return new Collision(worldBoxPosition.Y);
    }
}
