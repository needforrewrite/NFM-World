using System.Runtime.InteropServices;
using HoleyDiver;
using NFMWorldLibrary;
using NFMWorldLibrary.Collision;
using NFMWorldLibrary.Rad;
using NFMWorldLibrary.Util;
using NFMWorld.Sentry;
using NFMWorldLibrary.Backend;

namespace NFMWorld;

using URandom = URandom;

public class Environment
{
    public sealed record GenerationSettings(
        Color3 GroundPolysColor,
        Color3 GroundColor,
        Color3 Snap,
        int[] Clouds,
        Color3 CloudColor,
        float CloudCoverage,
        int MountainSeed,
        float MountainCoverage,
        int Ground,
        Color3 Sky,
        Color3 Fog)
    {
        public static GenerationSettings Capture() => new(
            World.GroundPolysColor,
            World.GroundColor,
            World.Snap,
            [.. World.Clouds],
            World.CloudColor,
            World.CloudCoverage,
            World.MountainSeed,
            World.MountainCoverage,
            World.Ground,
            World.Sky,
            World.Fog
        );
    }

    public static GroundPolys MakePolys(
        BackendStage stage,
        int sx,
        int ncx,
        int sz,
        int ncz
    )
        => new(GameSparker.GraphicsDevice, BuildPolys(stage, sx, ncx, sz, ncz, GenerationSettings.Capture()));

    /// <summary>Stable across processes, unlike <see cref="string.GetHashCode()"/>.</summary>
    private static uint StableHash(string text)
    {
        var hash = 2166136261u;

        foreach (var c in text.ToLowerInvariant())
            hash = (hash ^ c) * 16777619u;

        return hash;
    }

    /// <summary><see cref="BuildPolys"/> returns this many layers, bottom first, with one poly per cell in each.</summary>
    internal const int GroundPolyLayers = 2;

    /// <summary>The indices of each of <see cref="BuildPolys"/>' octagons.</summary>
    internal const int GroundPolyIndices = 18;

    public static Rad3dPoly[] BuildPolys(
        BackendStage stage,
        int sx,
        int ncx,
        int sz,
        int ncz,
        GenerationSettings settings
    )
    {
        var transaction = SentrySdk.StartTransaction("MakePolys", "stageGeneration");

        var cpol = settings.GroundPolysColor.Snap(settings.Snap);
        var cgrnd = settings.GroundColor.Snap(settings.Snap);

        #region newpolys

        if (stage.StageLoader is { FlatIsland: true, Beach: true } island)
        {
            int margin = Math.Clamp(island.BeachExtension, 0, StageBeach.MaxExtension) + 3000;
            sx -= margin;
            sz -= margin;
            ncx += 2 * margin;
            ncz += 2 * margin;
        }

        // A distant piece can expand both axes of the grid.
        int spacing = 1200;
        while ((long)(ncx / spacing + 9) * (ncz / spacing + 9) > 65536)
            spacing += 600;
        var nrw = ncx / spacing + 9;
        var ncl = ncz / spacing + 9;
        var sgpx = sx - 4 * spacing;
        var sgpz = sz - 4 * spacing;

        var ogpx = new int[nrw * ncl, 8];
        var ogpz = new int[nrw * ncl, 8];
        var pvr = new float[nrw * ncl, 8];
        var cgpx = new int[nrw * ncl];
        var cgpz = new int[nrw * ncl];
        var pcv = new float[nrw * ncl];
        {
            var random =
                new URandom(
                    (StableHash(stage.Path)
                     + settings.GroundColor[0]
                     + settings.GroundColor[1]
                     + settings.GroundColor[2])
                    * 1671
                );

            var i39 = 0;
            var i40 = 0;

            for (var i41 = 0; i41 < nrw * ncl; i41++)
            {
                cgpx[i41] = sgpx + i39 * spacing + (int)(random.NextDouble() * 1000.0 - 500.0);
                cgpz[i41] = sgpz + i40 * spacing + (int)(random.NextDouble() * 1000.0 - 500.0);

                foreach (var tracker in stage.RetrievePointCollidables(cgpx[i41], cgpz[i41]))
                {
                    // Piles own a road-shaped top box, but they are scenery, not a road the
                    // mottling should flow around.
                    if (tracker.Owner?.OriginalPlacement.Type == PiecePlacementType.Pile)
                        continue;

                    if (tracker.TryGetValue(out ShapeRoad boxRoad))
                    {
                        var x = boxRoad.GameObjectPosition.X + boxRoad.TrackersPosition.X;
                        var z = boxRoad.GameObjectPosition.Z + boxRoad.TrackersPosition.Z;

                        if (boxRoad.Radius.X < boxRoad.Radius.Z && fix64.Abs((fix64)cgpz[i41] - z) < boxRoad.Radius.Z)
                        {
                            while (fix64.Abs((fix64)cgpx[i41] - x) < boxRoad.Radius.X)
                            {
                                cgpx[i41] += (int)((fix64)random.NextDouble() * boxRoad.Radius.X * 2 - boxRoad.Radius.X);
                            }
                        }
                        else if (boxRoad.Radius.Z < boxRoad.Radius.X && fix64.Abs((fix64)cgpx[i41] - x) < boxRoad.Radius.X)
                        {
                            while (fix64.Abs((fix64)cgpz[i41] - z) < boxRoad.Radius.Z)
                            {
                                cgpz[i41] += (int)((fix64)random.NextDouble() * boxRoad.Radius.Z * 2 - boxRoad.Radius.Z);
                            }
                        }
                    }
                }

                if (++i39 == nrw)
                {
                    i39 = 0;
                    i40++;
                }
            }

            for (var i43 = 0; i43 < nrw * ncl; i43++)
            {
                var f = (float)(0.3 + 1.6 * random.NextDouble());
                f *= spacing / 1200f;
                ogpx[i43, 0] = 0;
                ogpz[i43, 0] = (int)((100.0 + random.NextDouble() * 760.0) * f);
                ogpx[i43, 1] = (int)((100.0 + random.NextDouble() * 760.0) * 0.7071 * f);
                ogpz[i43, 1] = ogpx[i43, 1];
                ogpx[i43, 2] = (int)((100.0 + random.NextDouble() * 760.0) * f);
                ogpz[i43, 2] = 0;
                ogpx[i43, 3] = (int)((100.0 + random.NextDouble() * 760.0) * 0.7071 * f);
                ogpz[i43, 3] = -ogpx[i43, 3];
                ogpx[i43, 4] = 0;
                ogpz[i43, 4] = -(int)((100.0 + random.NextDouble() * 760.0) * f);
                ogpx[i43, 5] = -(int)((100.0 + random.NextDouble() * 760.0) * 0.7071 * f);
                ogpz[i43, 5] = ogpx[i43, 5];
                ogpx[i43, 6] = -(int)((100.0 + random.NextDouble() * 760.0) * f);
                ogpz[i43, 6] = 0;
                ogpx[i43, 7] = -(int)((100.0 + random.NextDouble() * 760.0) * 0.7071 * f);
                ogpz[i43, 7] = -ogpx[i43, 7];

                for (var i44 = 0; i44 < 8; i44++)
                {
                    var i45 = i44 - 1;

                    if (i45 == -1)
                    {
                        i45 = 7;
                    }

                    var i46 = i44 + 1;

                    if (i46 == 8)
                    {
                        i46 = 0;
                    }

                    ogpx[i43, i44] = ((ogpx[i43, i45] + ogpx[i43, i46]) / 2 + ogpx[i43, i44]) / 2;
                    ogpz[i43, i44] = ((ogpz[i43, i45] + ogpz[i43, i46]) / 2 + ogpz[i43, i44]) / 2;
                    pvr[i43, i44] = (float)(1.1 + random.NextDouble() * 0.8);
                }

                pcv[i43] = (float)(0.97 + random.NextDouble() * 0.03);

                if (pcv[i43] > 1.0F)
                {
                    pcv[i43] = 1.0F;
                }

                if (random.NextDouble() > random.NextDouble())
                {
                    pcv[i43] = 1.0F;
                }
            }
        }

        #endregion

        var verts = new List<Rad3dPoly>();
        var points = new List<Vector3>();

        #region writePolys1

        // fan triangulation
        var tris = new uint[GroundPolyIndices];

        for (uint j = 1; j < 7; j++)
        {
            tris[(j - 1) * 3] = 0;
            tris[((j - 1) * 3) + 1] = j;
            tris[((j - 1) * 3) + 2] = j + 1;
        }

        for (int i = 0; i < nrw * ncl; i++)
        {
            points.Clear();

            int pr = (int)((cpol[0] * pcv[i] + cgrnd[0]) / 2.0F);
            int pg = (int)((cpol[1] * pcv[i] + cgrnd[1]) / 2.0F);
            int pb = (int)((cpol[2] * pcv[i] + cgrnd[2]) / 2.0F);
            var color = new Color3((short)pr, (short)pg, (short)pb);

            for (int j = 0; j < 8; j++)
            {
                int px = (int)(ogpx[i, j] * pvr[i, j] + cgpx[i]);
                int pz = (int)(ogpz[i, j] * pvr[i, j] + cgpz[i]);
                points.Add(new Vector3(px, settings.Ground, pz));
            }

            var poly = new Rad3dPoly(
                color,
                null,
                PolyType.Flat,
                null,
                0.0f,
                points.ToArray(),
                ImmutableCollectionsMarshal.AsImmutableArray(tris)
            );
            verts.Add(poly);
        }

        #endregion

        #region writePolys2

        for (int i = 0; i < nrw * ncl; i++)
        {
            points.Clear();

            int pr = (int)(cpol[0] * pcv[i]);
            int pg = (int)(cpol[1] * pcv[i]);
            int pb = (int)(cpol[2] * pcv[i]);
            var color = new Color3((short)pr, (short)pg, (short)pb);

            for (int j = 0; j < 8; j++)
            {
                int px = ogpx[i, j] + cgpx[i];
                int pz = ogpz[i, j] + cgpz[i];
                points.Add(new Vector3(px, settings.Ground, pz));
            }

            var poly = new Rad3dPoly(
                color,
                null,
                PolyType.Flat,
                null,
                0.0f,
                points.ToArray(),
                ImmutableCollectionsMarshal.AsImmutableArray(tris)
            );
            verts.Add(poly);
        }

        #endregion

        transaction.Finish();

        return [.. verts];
    }

    public static GroundPolys? MakeClouds(int maxl, int maxr, int maxb, int maxt)
    {
        var mesh = BuildClouds(maxl, maxr, maxb, maxt, GenerationSettings.Capture());

        return mesh.Indices.Length > 0 ? new GroundPolys(GameSparker.GraphicsDevice, mesh, applyFog: false) : null;
    }

    internal static EnvironmentMeshData BuildClouds(
        int maxl,
        int maxr,
        int maxb,
        int maxt,
        GenerationSettings settings,
        CancellationToken token = default
    )
    {
        token.ThrowIfCancellationRequested();
        var transaction = SentrySdk.StartTransaction("MakeClouds", "stageGeneration");

        try
        {
            return BuildCloudMesh(maxl, maxr, maxb, maxt, settings, token);
        }
        finally
        {
            transaction.Finish();
        }
    }

    private static EnvironmentMeshData BuildCloudMesh(
        int maxl,
        int maxr,
        int maxb,
        int maxt,
        GenerationSettings settings,
        CancellationToken token
    )
    {
        var cldd = settings.Clouds;
        var clds = settings.CloudColor.Snap(settings.Snap);

        #region newclouds

        maxl = maxl / 20 - 10000;
        maxr = maxr / 20 + 10000;
        maxb = maxb / 20 - 10000;
        maxt = maxt / 20 + 10000;
        var area = (long)Math.Max(0, maxr - maxl) * Math.Max(0, maxt - maxb);
        const int maxClouds = 2048;
        var coverage = float.IsNaN(settings.CloudCoverage) ? 0f : Math.Max(0f, settings.CloudCoverage);
        var baseCount = area / 16666667;
        var noc = baseCount == 0 ? 0 : (int)Math.Min(maxClouds, baseCount * (double)coverage);

        if (noc == 0)
            return new EnvironmentMeshData([], []);

        var clx = new int[noc];
        var clz = new int[noc];
        var clax = new int[noc, 3, 12];
        var clay = new int[noc, 3, 12];
        var claz = new int[noc, 3, 12];
        var clc = new int[noc, 2, 6, 3];

        for (int i_91 = 0; i_91 < noc; i_91++)
        {
            token.ThrowIfCancellationRequested();
            clx[i_91] = (int)(maxl + (maxr - maxl) * URandom.Single());
            clz[i_91] = (int)(maxb + (maxt - maxb) * URandom.Single());
            float f = (float)(0.25 + URandom.Single() * 1.25);
            float f92 = (float)((200.0 + URandom.Single() * 700.0) * f);
            clax[i_91, 0, 0] = (int)(f92 * 0.3826);
            claz[i_91, 0, 0] = (int)(f92 * 0.9238);
            clay[i_91, 0, 0] = (int)((25.0 - URandom.Single() * 50.0) * f);
            f92 = (float)((200.0 + URandom.Single() * 700.0) * f);
            clax[i_91, 0, 1] = (int)(f92 * 0.7071);
            claz[i_91, 0, 1] = (int)(f92 * 0.7071);
            clay[i_91, 0, 1] = (int)((25.0 - URandom.Single() * 50.0) * f);
            f92 = (float)((200.0 + URandom.Single() * 700.0) * f);
            clax[i_91, 0, 2] = (int)(f92 * 0.9238);
            claz[i_91, 0, 2] = (int)(f92 * 0.3826);
            clay[i_91, 0, 2] = (int)((25.0 - URandom.Single() * 50.0) * f);
            f92 = (float)((200.0 + URandom.Single() * 700.0) * f);
            clax[i_91, 0, 3] = (int)(f92 * 0.9238);
            claz[i_91, 0, 3] = -((int)(f92 * 0.3826));
            clay[i_91, 0, 3] = (int)((25.0 - URandom.Single() * 50.0) * f);
            f92 = (float)((200.0 + URandom.Single() * 700.0) * f);
            clax[i_91, 0, 4] = (int)(f92 * 0.7071);
            claz[i_91, 0, 4] = -((int)(f92 * 0.7071));
            clay[i_91, 0, 4] = (int)((25.0 - URandom.Single() * 50.0) * f);
            f92 = (float)((200.0 + URandom.Single() * 700.0) * f);
            clax[i_91, 0, 5] = (int)(f92 * 0.3826);
            claz[i_91, 0, 5] = -((int)(f92 * 0.9238));
            clay[i_91, 0, 5] = (int)((25.0 - URandom.Single() * 50.0) * f);
            f92 = (float)((200.0 + URandom.Single() * 700.0) * f);
            clax[i_91, 0, 6] = -((int)(f92 * 0.3826));
            claz[i_91, 0, 6] = -((int)(f92 * 0.9238));
            clay[i_91, 0, 6] = (int)((25.0 - URandom.Single() * 50.0) * f);
            f92 = (float)((200.0 + URandom.Single() * 700.0) * f);
            clax[i_91, 0, 7] = -((int)(f92 * 0.7071));
            claz[i_91, 0, 7] = -((int)(f92 * 0.7071));
            clay[i_91, 0, 7] = (int)((25.0 - URandom.Single() * 50.0) * f);
            f92 = (float)((200.0 + URandom.Single() * 700.0) * f);
            clax[i_91, 0, 8] = -((int)(f92 * 0.9238));
            claz[i_91, 0, 8] = -((int)(f92 * 0.3826));
            clay[i_91, 0, 8] = (int)((25.0 - URandom.Single() * 50.0) * f);
            f92 = (float)((200.0 + URandom.Single() * 700.0) * f);
            clax[i_91, 0, 9] = -((int)(f92 * 0.9238));
            claz[i_91, 0, 9] = (int)(f92 * 0.3826);
            clay[i_91, 0, 9] = (int)((25.0 - URandom.Single() * 50.0) * f);
            f92 = (float)((200.0 + URandom.Single() * 700.0) * f);
            clax[i_91, 0, 10] = -((int)(f92 * 0.7071));
            claz[i_91, 0, 10] = (int)(f92 * 0.7071);
            clay[i_91, 0, 10] = (int)((25.0 - URandom.Single() * 50.0) * f);
            f92 = (float)((200.0 + URandom.Single() * 700.0) * f);
            clax[i_91, 0, 11] = -((int)(f92 * 0.3826));
            claz[i_91, 0, 11] = (int)(f92 * 0.9238);
            clay[i_91, 0, 11] = (int)((25.0 - URandom.Single() * 50.0) * f);

            for (int i_93 = 0; i_93 < 12; i_93++)
            {
                int i94 = i_93 - 1;

                if (i94 == -1)
                {
                    i94 = 11;
                }

                int i95 = i_93 + 1;

                if (i95 == 12)
                {
                    i95 = 0;
                }

                clax[i_91, 0, i_93] = ((clax[i_91, 0, i94] + clax[i_91, 0, i95]) / 2 + clax[i_91, 0, i_93]) / 2;
                clay[i_91, 0, i_93] = ((clay[i_91, 0, i94] + clay[i_91, 0, i95]) / 2 + clay[i_91, 0, i_93]) / 2;
                claz[i_91, 0, i_93] = ((claz[i_91, 0, i94] + claz[i_91, 0, i95]) / 2 + claz[i_91, 0, i_93]) / 2;
            }

            for (int i_96 = 0; i_96 < 12; i_96++)
            {
                f92 = (float)(1.2 + 0.6 * URandom.Single());
                clax[i_91, 1, i_96] = (int)(clax[i_91, 0, i_96] * f92);
                claz[i_91, 1, i_96] = (int)(claz[i_91, 0, i_96] * f92);
                clay[i_91, 1, i_96] = (int)(clay[i_91, 0, i_96] - 100.0 * URandom.Single());
                f92 = (float)(1.1 + 0.3 * URandom.Single());
                clax[i_91, 2, i_96] = (int)(clax[i_91, 1, i_96] * f92);
                claz[i_91, 2, i_96] = (int)(claz[i_91, 1, i_96] * f92);
                clay[i_91, 2, i_96] = (int)(clay[i_91, 1, i_96] - 240.0 * URandom.Single());
            }

            for (int i_97 = 0; i_97 < 12; i_97++)
            {
                int i98 = i_97 - 1;

                if (i98 == -1)
                {
                    i98 = 11;
                }

                int i99 = i_97 + 1;

                if (i99 == 12)
                {
                    i99 = 0;
                }

                clay[i_91, 1, i_97] = ((clay[i_91, 1, i98] + clay[i_91, 1, i99]) / 2 + clay[i_91, 1, i_97]) / 2;
                clay[i_91, 2, i_97] = ((clay[i_91, 2, i98] + clay[i_91, 2, i99]) / 2 + clay[i_91, 2, i_97]) / 2;
            }

            for (int i_101 = 0; i_101 < 6; i_101++)
            {
                double d = URandom.Single();
                double d102 = URandom.Single();

                for (int i_103 = 0; i_103 < 3; i_103++)
                {
                    f92 = clds[i_103] * 1.05F - clds[i_103];
                    clc[i_91, 0, i_101, i_103] = (int)(clds[i_103] + f92 * d);

                    if (clc[i_91, 0, i_101, i_103] > 255)
                    {
                        clc[i_91, 0, i_101, i_103] = 255;
                    }

                    if (clc[i_91, 0, i_101, i_103] < 0)
                    {
                        clc[i_91, 0, i_101, i_103] = 0;
                    }

                    clc[i_91, 1, i_101, i_103] = (int)(clds[i_103] * 1.05F + f92 * d102);

                    if (clc[i_91, 1, i_101, i_103] > 255)
                    {
                        clc[i_91, 1, i_101, i_103] = 255;
                    }

                    if (clc[i_91, 1, i_101, i_103] < 0)
                    {
                        clc[i_91, 1, i_101, i_103] = 0;
                    }
                }
            }
        }

        #endregion

        const int ringSize = 12;
        const int worldScale = 20;
        const int bandsPerRing = ringSize / 2;
        var vertices = new PositionColorVertex[noc * (bandsPerRing * 2 * 6 + ringSize)];
        var indices = new List<uint>(noc * (bandsPerRing * 2 * 4 + ringSize - 2) * 3);
        ReadOnlySpan<uint> bandTriangles = [0, 1, 4, 0, 4, 5, 1, 2, 3, 1, 3, 4];
        var vertexCount = 0;
        var rings = new Vector3[3, ringSize];
        var cap = new Vector3[ringSize];
        var capColor = new Color3(clds[0], clds[1], clds[2]);

        for (var cloud = 0; cloud < noc; cloud++)
        {
            token.ThrowIfCancellationRequested();

            for (var ring = 0; ring < 3; ring++)

            for (var point = 0; point < ringSize; point++)
            {
                rings[ring, point] = new Vector3(
                    ((long)clax[cloud, ring, point] + clx[cloud]) * worldScale,
                    ((long)clay[cloud, ring, point] + cldd[4] - 250) * worldScale + 250,
                    ((long)claz[cloud, ring, point] + clz[cloud]) * worldScale
                );
            }

            for (var ring = 1; ring >= 0; ring--)

            for (var band = 0; band < bandsPerRing; band++)
            {
                var point = band * 2;
                var next = point + 1;
                var end = (point + 2) % ringSize;
                var color = (Color)new Color3(
                    (short)clc[cloud, 1, band, 0],
                    (short)clc[cloud, 1, band, 1],
                    (short)clc[cloud, 1, band, 2]
                );

                // Each colour band connects two adjacent ring segments.
                foreach (var index in bandTriangles)
                    indices.Add((uint)vertexCount + index);
                vertices[vertexCount++] = new(rings[ring, point], color);
                vertices[vertexCount++] = new(rings[ring, next], color);
                vertices[vertexCount++] = new(rings[ring, end], color);
                vertices[vertexCount++] = new(rings[ring + 1, end], color);
                vertices[vertexCount++] = new(rings[ring + 1, next], color);
                vertices[vertexCount++] = new(rings[ring + 1, point], color);
            }

            for (var point = 0; point < ringSize; point++)
                cap[point] = rings[0, point];
            foreach (var index in PolygonTriangulator.Triangulate(cap).Triangles)
                indices.Add((uint)vertexCount + index);
            foreach (var point in cap)
                vertices[vertexCount++] = new(point, (Color)capColor);
        }

        return new EnvironmentMeshData(vertices, indices.ToArray());
    }

    public static Mountains MakeMountains(
        int maxl,
        int maxr,
        int maxb,
        int maxt // newmountains
    )
        => new(GameSparker.GraphicsDevice, BuildMountains(maxl, maxr, maxb, maxt, GenerationSettings.Capture()));

    public static Rad3dPoly[] BuildMountains(int maxl, int maxr, int maxb, int maxt, GenerationSettings settings)
    {
        var transaction = SentrySdk.StartTransaction("MakeMountains", "stageGeneration");

        #region newmountains

        var random = new URandom(settings.MountainSeed);
        var nmt = (int)(20.0 + 10.0 * random.NextDouble() * settings.MountainCoverage);
        var i170 = (maxl + maxr) / 60;
        var i171 = (maxb + maxt) / 60;
        var i172 = Math.Max(maxr - maxl, maxt - maxb) / 60;
        var mrd = new int[nmt];
        var nmv = new int[nmt];
        var mtx = new int[nmt][];
        var mty = new int[nmt][];
        var mtz = new int[nmt][];
        var mtc = new int[nmt][][];
        var ais = new int[nmt];
        var is173 = new int[nmt];

        for (var i174 = 0; i174 < nmt; i174++)
        {
            int i175;
            float f;
            float f176;
            ais[i174] = (int)(10000.0 + random.NextDouble() * 10000.0);
            var i177 = (int)(random.NextDouble() * 360.0);

            if (random.NextDouble() > random.NextDouble())
            {
                f = (float)(0.2 + random.NextDouble() * 0.35);
                f176 = (float)(0.2 + random.NextDouble() * 0.35);
                nmv[i174] = (int)(f * (24.0 + 16.0 * random.NextDouble()));
                i175 = (int)(85.0 + 10.0 * random.NextDouble());
            }
            else
            {
                f = (float)(0.3 + random.NextDouble() * 1.1);
                f176 = (float)(0.2 + random.NextDouble() * 0.35);
                nmv[i174] = (int)(f * (12.0 + 8.0 * random.NextDouble()));
                i175 = (int)(104.0 - 10.0 * random.NextDouble());
            }

            mtx[i174] = new int[nmv[i174] * 2];
            mty[i174] = new int[nmv[i174] * 2];
            mtz[i174] = new int[nmv[i174] * 2];
            mtc[i174] = ArrayExt.New<int>(nmv[i174], 3);

            for (var i178 = 0; i178 < nmv[i174]; i178++)
            {
                mtx[i174][i178] =
                    (int)((i178 * 500 + (random.NextDouble() * 800.0 - 400.0) - 250 * (nmv[i174] - 1)) * f);
                mtx[i174][i178 + nmv[i174]] =
                    (int)((i178 * 500 + (random.NextDouble() * 800.0 - 400.0) - 250 * (nmv[i174] - 1)) * f);
                mtx[i174][nmv[i174]] = (int)(mtx[i174][0] - (100.0 + random.NextDouble() * 600.0) * f);
                mtx[i174][nmv[i174] * 2 - 1] =
                    (int)(mtx[i174][nmv[i174] - 1] + (100.0 + random.NextDouble() * 600.0) * f);

                if (i178 == 0 || i178 == nmv[i174] - 1)
                {
                    mty[i174][i178] = (int)((-400.0 - 1200.0 * random.NextDouble()) * f176 + settings.Ground);
                }

                if (i178 == 1 || i178 == nmv[i174] - 2)
                {
                    mty[i174][i178] = (int)((-1000.0 - 1450.0 * random.NextDouble()) * f176 + settings.Ground);
                }

                if (i178 > 1 && i178 < nmv[i174] - 2)
                {
                    mty[i174][i178] = (int)((-1600.0 - 1700.0 * random.NextDouble()) * f176 + settings.Ground);
                }

                mty[i174][i178 + nmv[i174]] = settings.Ground - 70;
                mtz[i174][i178] = i171 + i172 + ais[i174];
                mtz[i174][i178 + nmv[i174]] = i171 + i172 + ais[i174];
                var f179 = (float)(0.5 + random.NextDouble() * 0.5);
                mtc[i174][i178][0] = (int)(170.0F * f179 + 170.0F * f179 * (settings.Snap[0] / 100.0F));

                if (mtc[i174][i178][0] > 255)
                {
                    mtc[i174][i178][0] = 255;
                }

                if (mtc[i174][i178][0] < 0)
                {
                    mtc[i174][i178][0] = 0;
                }

                mtc[i174][i178][1] = (int)(i175 * f179 + 85.0F * f179 * (settings.Snap[1] / 100.0F));

                if (mtc[i174][i178][1] > 255)
                {
                    mtc[i174][i178][1] = 255;
                }

                if (mtc[i174][i178][1] < 1)
                {
                    mtc[i174][i178][1] = 0;
                }

                mtc[i174][i178][2] = 0;
            }

            for (var i180 = 1; i180 < nmv[i174] - 1; i180++)
            {
                var i181 = i180 - 1;
                var i182 = i180 + 1;
                mty[i174][i180] = ((mty[i174][i181] + mty[i174][i182]) / 2 + mty[i174][i180]) / 2;
            }

            UMath.Rot(mtx[i174], mtz[i174], i170, i171, i177, nmv[i174] * 2);
            is173[i174] = 0;
        }

        for (var i183 = 0; i183 < nmt; i183++)
        {
            for (var i184 = i183 + 1; i184 < nmt; i184++)
            {
                if (ais[i183] < ais[i184])
                {
                    is173[i183]++;
                }
                else
                {
                    is173[i184]++;
                }
            }

            mrd[is173[i183]] = i183;
        }

        #endregion

        #region writeMountains

        const int div = 30;

        var polys = new List<Rad3dPoly>();
        var points = new List<Vector3>();

        var cgrnd = settings.GroundColor.Snap(settings.Snap);

        for (int i = 0; i < nmt; i++)
        {
            int[] mx = new int[nmv[mrd[i]] * 2];
            int[] my = new int[nmv[mrd[i]] * 2];
            int[] mz = new int[nmv[mrd[i]] * 2];

            for (int j = 0; j < nmv[mrd[i]] * 2; j++)
            {
                mx[j] = mtx[mrd[i]][j] * div;
                my[j] = (mty[mrd[i]][j] - 250 + 70) * div + 250;
                mz[j] = mtz[mrd[i]][j] * div;
            }

            for (int j = 0; j < nmv[mrd[i]] - 1; j++)
            {
                points.Clear();
                int mr = (int)((mtc[mrd[i]][j][0] + cgrnd[0]) / 2.0F);
                int mg = (int)((mtc[mrd[i]][j][1] + cgrnd[1]) / 2.0F);
                int mb = (int)((mtc[mrd[i]][j][2] + cgrnd[2]) / 2.0F);
                var color = new Color3((short)mr, (short)mg, (short)mb);

                for (int k = 0; k < 4; k++)
                {
                    int l = k + j;

                    if (k == 2)
                    {
                        l = j + nmv[mrd[i]] + 1;
                    }

                    if (k == 3)
                    {
                        l = j + nmv[mrd[i]];
                    }

                    points.Add(new Vector3(mx[l], my[l], mz[l]));
                }

                polys.Add(new Rad3dPoly(color, null, PolyType.Flat, null, 0.0f, points.ToArray()));
            }
        }

        #endregion

        transaction.Finish();

        return [.. polys];
    }
}
