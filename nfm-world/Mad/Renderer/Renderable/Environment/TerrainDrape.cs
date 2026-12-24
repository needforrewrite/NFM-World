using NFMWorldLibrary;

namespace NFMWorld;

internal static class TerrainDrape
{
    // An untouched face keeps its original indices. Split affected faces at the terrain diagonals too.
    public static bool Project(
        StageTerrain land,
        Vector3 a,
        Vector3 b,
        Vector3 c,
        List<Vector3> triangles,
        StageTerrain? paint = null
    )
    {
        const int size = StageTerrain.Cell;
        var min = Vector3.Min(a, Vector3.Min(b, c));
        var max = Vector3.Max(a, Vector3.Max(b, c));
        int left = (int)MathF.Floor(min.X / size), right = (int)MathF.Ceiling(max.X / size);
        int bottom = (int)MathF.Floor(min.Z / size), top = (int)MathF.Ceiling(max.Z / size);
        bool changed = false;

        for (int j = bottom; !changed && j <= top; j++)

        for (int i = left; i <= right; i++)

            if (land.Height(i, j) != 0 || (paint?.Height(i, j) ?? 0) != 0)
            {
                changed = true;

                break;
            }

        if (!changed)
            return false;

        Span<Vector3> first = stackalloc Vector3[8];
        Span<Vector3> second = stackalloc Vector3[8];

        for (int j = bottom; j < top; j++)

        for (int i = left; i < right; i++)

        for (int half = 0; half < 2; half++)
        {
            int x = (i + half) * size, z = (j + half) * size;
            int sign = half == 0 ? 1 : -1;
            first[0] = a;
            first[1] = b;
            first[2] = c;
            int n = Clip(first[..3], second, sign, 0, sign * x);
            n = Clip(second[..n], first, 0, sign, sign * z);
            n = Clip(first[..n], second, -sign, -sign, -sign * (x + z) - size);

            if (n < 3)
                continue;

            float h = land.Height(i + half, j + half);
            float dx = (land.Height(i + 1 - half, j + half) - h) * sign / size;
            float dz = (land.Height(i + half, j + 1 - half) - h) * sign / size;
            for (int k = 0; k < n; k++)
                second[k].Y -= h + dx * (second[k].X - x) + dz * (second[k].Z - z);

            for (int k = 2; k < n; k++)
            {
                triangles.Add(second[0]);
                triangles.Add(second[k - 1]);
                triangles.Add(second[k]);
            }
        }

        return true;
    }

    public static void ProjectBeach(
        Vector3 a,
        Vector3 b,
        Vector3 c,
        Vector4 origin,
        Vector4 alongX,
        Vector4 alongZ,
        List<Vector4> output
    )
    {
        float dx = alongX.X - origin.X, dz = alongZ.Z - origin.Z;
        Vector3 Local(Vector3 p) => new((p.X - origin.X) / dx, 0, (p.Z - origin.Z) / dz);
        Span<Vector3> first = stackalloc Vector3[8];
        Span<Vector3> second = stackalloc Vector3[8];
        first[0] = Local(a);
        first[1] = Local(b);
        first[2] = Local(c);
        int n = Clip(first[..3], second, 1, 0, 0);
        n = Clip(second[..n], first, 0, 1, 0);
        n = Clip(first[..n], second, -1, -1, -1);

        if (n < 3)
            return;

        // Interpolate both the rendered height and the sand mask.
        Vector4 World(Vector3 p) => origin + (alongX - origin) * p.X + (alongZ - origin) * p.Z;

        for (int i = 2; i < n; i++)
        {
            output.Add(World(second[0]));
            output.Add(World(second[i - 1]));
            output.Add(World(second[i]));
        }
    }

    private static int Clip(ReadOnlySpan<Vector3> polygon, Span<Vector3> output, int nx, int nz, int edge)
    {
        if (polygon.IsEmpty)
            return 0;
        var a = polygon[^1];
        float da = nx * a.X + nz * a.Z - edge;
        int count = 0;

        foreach (var b in polygon)
        {
            float db = nx * b.X + nz * b.Z - edge;
            if (da * db < 0)
                output[count++] = a + (b - a) * (da / (da - db));
            if (db >= 0)
                output[count++] = b;
            a = b;
            da = db;
        }

        return count;
    }
}
