using Vector4 = System.Numerics.Vector4;

namespace NFMWorldLibrary;

public static class OceanTiles
{
    public static IEnumerable<Vector4> Build(StageLoader stage, int margin)
    {
        List<Vector4> tiles = [new(-1000000, -1000000, 1000000, 1000000)];

        for (int i = 0; i < stage.IslandCount; i++)
        {
            var hole = stage.IslandAt(i) + new Vector4(-margin, -margin, margin, margin);
            List<Vector4> next = [];

            foreach (var tile in tiles)
            {
                float l = Math.Max(tile.X, hole.X), b = Math.Max(tile.Y, hole.Y);
                float r = Math.Min(tile.Z, hole.Z), t = Math.Min(tile.W, hole.W);

                if (l >= r || b >= t)
                {
                    next.Add(tile);

                    continue;
                }

                if (tile.X < l)
                    next.Add(new(tile.X, tile.Y, l, tile.W));
                if (tile.Z > r)
                    next.Add(new(r, tile.Y, tile.Z, tile.W));
                if (tile.Y < b)
                    next.Add(new(l, tile.Y, r, b));
                if (tile.W > t)
                    next.Add(new(l, t, r, tile.W));
            }

            tiles = next;
        }

        return tiles;
    }
}
