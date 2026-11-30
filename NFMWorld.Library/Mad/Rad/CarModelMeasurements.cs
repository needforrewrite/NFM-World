namespace NFMWorldLibrary.Rad;

public static class CarModelMeasurements
{
    public static int? DetectFlipy(Rad3d model)
    {
        var roofY = float.PositiveInfinity;

        foreach (var polygon in model.Polys)

        foreach (var point in polygon.Points)
        {
            if (float.IsFinite(point.Y))
                roofY = Math.Min(roofY, point.Y);
        }

        // Y increases downward. Round toward the top so the inverted roof clears the ground.
        var height = Math.Floor(roofY);

        return height is >= int.MinValue and <= int.MaxValue ? (int)height : null;
    }
}
