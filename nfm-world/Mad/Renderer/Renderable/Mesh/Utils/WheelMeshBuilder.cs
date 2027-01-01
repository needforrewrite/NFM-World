using System.Collections.Immutable;
using NFMWorldLibrary.Rad;

namespace NFMWorld;

public class WheelMeshBuilder
{
    private readonly Rad3dWheelDef _wheelDef;
    private readonly float _depth = 3.0F;
    internal int Mast = 0;

    private readonly int[] _rc = [120, 120, 120];

    private readonly float _size = 2.0F;

    private readonly bool _rimShiny;

    private readonly List<Rad3dPoly> _planes = new(19);

    public WheelMeshBuilder(Rad3dWheelDef wheelDef, Rad3dRimsDef? rimsN)
    {
        _wheelDef = wheelDef;

        if ((wheelDef.Rims ?? rimsN) is { } rims)
        {
            _rc[0] = rims.Color.R;
            _rc[1] = rims.Color.G;
            _rc[2] = rims.Color.B;
            _rimShiny = rims.Shiny;
            _size = rims.Size / 10.0F;

            if (_size < 0.0F)
            {
                _size = 0.0F;
            }

            _depth = rims.Depth / 10.0F;

            if (_depth / _size > 41.0F)
            {
                _depth = _size * 41.0F;
            }

            if (_depth / _size < -25.0F)
            {
                _depth = -(_size * 25.0F);
            }
        }

        if (wheelDef.Polys == null)
        {
            Make(_planes, 0, 0, 0, wheelDef.Rotates, (float)wheelDef.Width, (float)wheelDef.Height);
        }
        else
        {
            _planes = [.. wheelDef.Polys.Select(poly => poly with { Shade = PolyShading.Wheel(poly.Points) })];
        }
    }

    public MeshedGameObject BuildGameObject(Transform parent)
    {
        return new WheelObject(new Mesh(BuildModel()), _wheelDef.Camber, _wheelDef.Toe)
        {
            Position = _wheelDef.Position,
            Parent = parent
        };
    }

    public Rad3d BuildModel() => new(_planes.ToArray(), true, "wheelMesh");

    private sealed class WheelObject(Mesh mesh, float camber, float toe) : MeshedGameObject(mesh)
    {
        protected override Matrix CreateRotationMatrix(NFMWorldLibrary.Util.Euler rotation)
            => NFMWorldLibrary.Rendering.WheelRotation.Create(rotation, camber, toe);
    }

    private void Make(List<Rad3dPoly> planes, float cx, float cy, float cz, int rotates, float width, float height)
    {
        Span<float> x = stackalloc float[20];
        Span<float> y = stackalloc float[20];
        Span<float> z = stackalloc float[20];
        Span<int> color = [45, 45, 45];
        var w10 = width / 10.0F;
        var h10 = height / 10.0F;

        if (rotates == 11)
        {
            float offcx = (cx + 4.0F * w10);
        }

        // Sparkat = (int) (h10 * 24.0F);
        // Ground = (int) (cy + 13.0F * h10);

        for (var i = 0; i < 20; i++)
        {
            x[i] = (cx - 4.0F * w10);
        }

        y[0] = (cy - 9.1923F * h10);
        z[0] = (cz + 9.1923F * h10);
        y[1] = (cy - 12.557F * h10);
        z[1] = (cz + 3.3646F * h10);
        y[2] = (cy - 12.557F * h10);
        z[2] = (cz - 3.3646F * h10);
        y[3] = (cy - 9.1923F * h10);
        z[3] = (cz - 9.1923F * h10);
        y[4] = (cy - 3.3646F * h10);
        z[4] = (cz - 12.557F * h10);
        y[5] = (cy + 3.3646F * h10);
        z[5] = (cz - 12.557F * h10);
        y[6] = (cy + 9.1923F * h10);
        z[6] = (cz - 9.1923F * h10);
        y[7] = (cy + 12.557F * h10);
        z[7] = (cz - 3.3646F * h10);
        y[8] = (cy + 12.557F * h10);
        z[8] = (cz + 3.3646F * h10);
        y[9] = (cy + 9.1923F * h10);
        z[9] = (cz + 9.1923F * h10);
        y[10] = (cy + 3.3646F * h10);
        z[10] = (cz + 12.557F * h10);
        y[11] = (cy - 3.3646F * h10);
        z[11] = (cz + 12.557F * h10);
        y[12] = cy;
        z[12] = (cz + 10.0F * _size);
        y[13] = (cy + 8.66f * _size);
        z[13] = (cz + 5.0F * _size);
        y[14] = (cy + 8.66f * _size);
        z[14] = (cz - 5.0F * _size);
        y[15] = cy;
        z[15] = (cz - 10.0F * _size);
        y[16] = (cy - 8.66f * _size);
        z[16] = (cz - 5.0F * _size);
        y[17] = (cy - 8.66f * _size);
        z[17] = (cz + 5.0F * _size);
        y[18] = cy;
        z[18] = (cz + 10.0F * _size);
        y[19] = (cy - 3.3646F * h10);
        z[19] = (cz + 12.557F * h10);

        AddPoly(
            x,
            z,
            y,
            20,
            color,
            [
                0, 12, 11, 0, 17, 12, 1, 17, 0, 2, 17, 1, 2, 16, 17, 3, 16, 2, 3, 15, 16, 15, 3, 4, 12, 10, 11, 12, 9, 10, 13, 9,
                12, 13, 8, 9, 13, 7, 8, 14, 7, 13, 14, 6, 7, 15, 6, 14, 4, 6, 15, 6, 4, 5
            ],
            true
        );
        x[2] = (cx - _depth * w10);
        y[2] = cy;
        z[2] = cz;
        y[0] = cy;
        z[0] = (cz + 10.0F * _size);
        y[1] = (cy + 8.66f * _size);
        z[1] = (cz + 5.0F * _size);
        AddPoly(x, z, y, 3, _rc, [0, 1, 2], shiny: _rimShiny);
        y[0] = (cy + 8.66f * _size);
        z[0] = (cz + 5.0F * _size);
        y[1] = (cy + 8.66f * _size);
        z[1] = (cz - 5.0F * _size);
        AddPoly(x, z, y, 3, _rc, [0, 1, 2], shiny: _rimShiny);
        y[0] = (cy + 8.66f * _size);
        z[0] = (cz - 5.0F * _size);
        y[1] = cy;
        z[1] = (cz - 10.0F * _size);
        AddPoly(x, z, y, 3, _rc, [0, 1, 2], shiny: _rimShiny);
        y[0] = cy;
        z[0] = (cz - 10.0F * _size);
        y[1] = (cy - 8.66f * _size);
        z[1] = (cz - 5.0F * _size);
        AddPoly(x, z, y, 3, _rc, [0, 1, 2], shiny: _rimShiny);
        y[0] = (cy - 8.66f * _size);
        z[0] = (cz - 5.0F * _size);
        y[1] = (cy - 8.66f * _size);
        z[1] = (cz + 5.0F * _size);
        AddPoly(x, z, y, 3, _rc, [0, 1, 2], shiny: _rimShiny);
        y[0] = (cy - 8.66f * _size);
        z[0] = (cz + 5.0F * _size);
        y[1] = cy;
        z[1] = (cz + 10.0F * _size);
        AddPoly(x, z, y, 3, _rc, [0, 1, 2], shiny: _rimShiny);
        x[0] = (cx - 4.0F * w10);
        y[0] = (cy - 12.557F * h10);
        z[0] = (cz + 3.3646F * h10);
        x[1] = (cx - 4.0F * w10);
        y[1] = (cy - 12.557F * h10);
        z[1] = (cz - 3.3646F * h10);
        x[2] = (cx + 4.0F * w10);
        y[2] = (cy - 12.557F * h10);
        z[2] = (cz - 3.3646F * h10);
        x[3] = (cx + 4.0F * w10);
        y[3] = (cy - 12.557F * h10);
        z[3] = (cz + 3.3646F * h10);
        AddPoly(x, z, y, 4, color, [0, 1, 2, 0, 2, 3]);
        x[0] = (cx - 4.0F * w10);
        y[0] = (cy - 9.1923F * h10);
        z[0] = (cz - 9.1923F * h10);
        x[1] = (cx - 4.0F * w10);
        y[1] = (cy - 12.557F * h10);
        z[1] = (cz - 3.3646F * h10);
        x[2] = (cx + 4.0F * w10);
        y[2] = (cy - 12.557F * h10);
        z[2] = (cz - 3.3646F * h10);
        x[3] = (cx + 4.0F * w10);
        y[3] = (cy - 9.1923F * h10);
        z[3] = (cz - 9.1923F * h10);
        AddPoly(x, z, y, 4, color, [0, 1, 2, 0, 2, 3]);
        x[0] = (cx - 4.0F * w10);
        y[0] = (cy - 9.1923F * h10);
        z[0] = (cz - 9.1923F * h10);
        x[1] = (cx - 4.0F * w10);
        y[1] = (cy - 3.3646F * h10);
        z[1] = (cz - 12.557F * h10);
        x[2] = (cx + 4.0F * w10);
        y[2] = (cy - 3.3646F * h10);
        z[2] = (cz - 12.557F * h10);
        x[3] = (cx + 4.0F * w10);
        y[3] = (cy - 9.1923F * h10);
        z[3] = (cz - 9.1923F * h10);
        AddPoly(x, z, y, 4, color, [0, 1, 2, 0, 2, 3]);
        x[0] = (cx - 4.0F * w10);
        y[0] = (cy - 3.3646F * h10);
        z[0] = (cz - 12.557F * h10);
        x[1] = (cx - 4.0F * w10);
        y[1] = (cy + 3.3646F * h10);
        z[1] = (cz - 12.557F * h10);
        x[2] = (cx + 4.0F * w10);
        y[2] = (cy + 3.3646F * h10);
        z[2] = (cz - 12.557F * h10);
        x[3] = (cx + 4.0F * w10);
        y[3] = (cy - 3.3646F * h10);
        z[3] = (cz - 12.557F * h10);
        AddPoly(x, z, y, 4, color, [0, 1, 2, 0, 2, 3]);
        x[0] = (cx - 4.0F * w10);
        y[0] = (cy + 9.1923F * h10);
        z[0] = (cz - 9.1923F * h10);
        x[1] = (cx - 4.0F * w10);
        y[1] = (cy + 3.3646F * h10);
        z[1] = (cz - 12.557F * h10);
        x[2] = (cx + 4.0F * w10);
        y[2] = (cy + 3.3646F * h10);
        z[2] = (cz - 12.557F * h10);
        x[3] = (cx + 4.0F * w10);
        y[3] = (cy + 9.1923F * h10);
        z[3] = (cz - 9.1923F * h10);
        AddPoly(x, z, y, 4, color, [0, 1, 2, 0, 2, 3]);
        x[0] = (cx - 4.0F * w10);
        y[0] = (cy + 9.1923F * h10);
        z[0] = (cz - 9.1923F * h10);
        x[1] = (cx - 4.0F * w10);
        y[1] = (cy + 12.557F * h10);
        z[1] = (cz - 3.3646F * h10);
        x[2] = (cx + 4.0F * w10);
        y[2] = (cy + 12.557F * h10);
        z[2] = (cz - 3.3646F * h10);
        x[3] = (cx + 4.0F * w10);
        y[3] = (cy + 9.1923F * h10);
        z[3] = (cz - 9.1923F * h10);
        AddPoly(x, z, y, 4, color, [0, 1, 2, 0, 2, 3]);
        x[0] = (cx - 4.0F * w10);
        y[0] = (cy + 12.557F * h10);
        z[0] = (cz - 3.3646F * h10);
        x[1] = (cx - 4.0F * w10);
        y[1] = (cy + 12.557F * h10);
        z[1] = (cz + 3.3646F * h10);
        x[2] = (cx + 4.0F * w10);
        y[2] = (cy + 12.557F * h10);
        z[2] = (cz + 3.3646F * h10);
        x[3] = (cx + 4.0F * w10);
        y[3] = (cy + 12.557F * h10);
        z[3] = (cz - 3.3646F * h10);
        AddPoly(x, z, y, 4, color, [0, 1, 2, 0, 2, 3]);
        x[0] = (cx - 4.0F * w10);
        y[0] = (cy + 9.1923F * h10);
        z[0] = (cz + 9.1923F * h10);
        x[1] = (cx - 4.0F * w10);
        y[1] = (cy + 12.557F * h10);
        z[1] = (cz + 3.3646F * h10);
        x[2] = (cx + 4.0F * w10);
        y[2] = (cy + 12.557F * h10);
        z[2] = (cz + 3.3646F * h10);
        x[3] = (cx + 4.0F * w10);
        y[3] = (cy + 9.1923F * h10);
        z[3] = (cz + 9.1923F * h10);
        AddPoly(x, z, y, 4, color, [0, 1, 2, 0, 2, 3]);
        x[0] = (cx - 4.0F * w10);
        y[0] = (cy + 9.1923F * h10);
        z[0] = (cz + 9.1923F * h10);
        x[1] = (cx - 4.0F * w10);
        y[1] = (cy + 3.3646F * h10);
        z[1] = (cz + 12.557F * h10);
        x[2] = (cx + 4.0F * w10);
        y[2] = (cy + 3.3646F * h10);
        z[2] = (cz + 12.557F * h10);
        x[3] = (cx + 4.0F * w10);
        y[3] = (cy + 9.1923F * h10);
        z[3] = (cz + 9.1923F * h10);
        AddPoly(x, z, y, 4, color, [0, 1, 2, 0, 2, 3]);
        x[0] = (cx - 4.0F * w10);
        y[0] = (cy + 3.3646F * h10);
        z[0] = (cz + 12.557F * h10);
        x[1] = (cx - 4.0F * w10);
        y[1] = (cy - 3.3646F * h10);
        z[1] = (cz + 12.557F * h10);
        x[2] = (cx + 4.0F * w10);
        y[2] = (cy - 3.3646F * h10);
        z[2] = (cz + 12.557F * h10);
        x[3] = (cx + 4.0F * w10);
        y[3] = (cy + 3.3646F * h10);
        z[3] = (cz + 12.557F * h10);
        AddPoly(x, z, y, 4, color, [0, 1, 2, 0, 2, 3]);
        x[0] = (cx - 4.0F * w10);
        y[0] = (cy - 9.1923F * h10);
        z[0] = (cz + 9.1923F * h10);
        x[1] = (cx - 4.0F * w10);
        y[1] = (cy - 3.3646F * h10);
        z[1] = (cz + 12.557F * h10);
        x[2] = (cx + 4.0F * w10);
        y[2] = (cy - 3.3646F * h10);
        z[2] = (cz + 12.557F * h10);
        x[3] = (cx + 4.0F * w10);
        y[3] = (cy - 9.1923F * h10);
        z[3] = (cz + 9.1923F * h10);
        AddPoly(x, z, y, 4, color, [0, 1, 2, 0, 2, 3]);
        x[0] = (cx - 4.0F * w10);
        y[0] = (cy - 9.1923F * h10);
        z[0] = (cz + 9.1923F * h10);
        x[1] = (cx - 4.0F * w10);
        y[1] = (cy - 12.557F * h10);
        z[1] = (cz + 3.3646F * h10);
        x[2] = (cx + 4.0F * w10);
        y[2] = (cy - 12.557F * h10);
        z[2] = (cz + 3.3646F * h10);
        x[3] = (cx + 4.0F * w10);
        y[3] = (cy - 9.1923F * h10);
        z[3] = (cz + 9.1923F * h10);
        AddPoly(x, z, y, 4, color, [0, 1, 2, 0, 2, 3]);

        return;

        void AddPoly(
            Span<float> x2,
            Span<float> z2,
            Span<float> y2,
            int n,
            Span<int> c,
            ImmutableArray<uint> tri,
            bool noOutline = false,
            bool shiny = false
        )
        {
            var verts = new Vector3[n];

            for (var vi = 0; vi < n; vi++)
            {
                verts[vi] = new Vector3(x2[vi], y2[vi], z2[vi]);
            }

            planes.Add(
                new Rad3dPoly(
                    new Color3((short)c[0], (short)c[1], (short)c[2]),
                    null,
                    PolyType.Flat,
                    noOutline ? null : LineType.Flat,
                    0.0f,
                    verts,
                    tri,
                    Shiny: shiny
                )
            );
        }
    }
}
