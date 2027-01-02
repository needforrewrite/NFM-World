namespace NFMWorld.Library.Test;

[TestClass]
[DoNotParallelize]
public class GroundChunksTests
{
    private const int Side = 80;
    private const int Spacing = 1200;
    private const int PolyIndices = 18;
    private const int LayerIndices = Side * Side * PolyIndices;

    private static (PositionColorVertex[] Vertices, uint[] Indices) Build()
    {
        var vertices = new List<PositionColorVertex>();
        var indices = new List<uint>();

        for (var layer = 0; layer < 2; layer++)

        for (var z = 0; z < Side; z++)

        for (var x = 0; x < Side; x++)
        {
            var start = (uint)vertices.Count;
            var center = new Vector3((x - Side / 2) * Spacing, 250, (z - Side / 2) * Spacing);

            for (var i = 0; i < 8; i++)
            {
                var (sin, cos) = MathF.SinCos(i * MathF.Tau / 8);
                vertices.Add(new(center + new Vector3(sin, 0, cos) * 800, default));
            }

            for (var i = 1u; i < 7; i++)
                indices.AddRange([start, start + i, start + i + 1]);
        }

        return (vertices.ToArray(), indices.ToArray());
    }

    private static PerspectiveCamera LookFrom(Vector3 position, float yaw)
    {
        var camera = new PerspectiveCamera
        {
            PositionWithoutInterpolation = position,
            LookAtWithoutInterpolation = position + new Vector3(MathF.Sin(yaw), 0.17f, MathF.Cos(yaw)),
            UpWithoutInterpolation = -Vector3.UnitY
        };
        camera.OnBeforeRender(1);

        return camera;
    }

    [TestMethod]
    public void Indices_HoldEveryPolyOnceWithTheTopLayerFirst()
    {
        var (vertices, indices) = Build();
        var chunks = new GroundChunks(vertices, indices, 2, PolyIndices);

        CollectionAssert.AreEquivalent(indices, chunks.Indices);
        CollectionAssert.AreEquivalent(indices[LayerIndices..], chunks.Indices[..LayerIndices]);
    }

    [TestMethod]
    public void GetVisible_KeepsEveryPolyOnScreenAndDropsMostOthers()
    {
        var (vertices, indices) = Build();
        var chunks = new GroundChunks(vertices, indices, 2, PolyIndices);
        var ranges = new List<(int StartIndex, int TriangleCount)>();

        for (var yaw = 0f; yaw < MathF.Tau; yaw += 0.4f)
        {
            var camera = LookFrom(new Vector3(3000, -80, -5000), yaw);
            chunks.GetVisible(camera, ranges);
            var drawn = new HashSet<uint>();
            var end = 0;

            foreach (var (start, count) in ranges)
            {
                Assert.IsGreaterThanOrEqualTo(end, start);
                end = start + count * 3;
                drawn.UnionWith(chunks.Indices[start..end]);
            }

            Assert.IsLessThan(vertices.Length * 2 / 3, drawn.Count);

            for (var i = 0u; i < vertices.Length; i++)
            {
                var clip = Vector4.Transform(new Vector4(vertices[i].Position, 1), camera.ViewProjectionMatrix);

                if (clip.Z > 0 && MathF.Abs(clip.X) < clip.W && MathF.Abs(clip.Y) < clip.W)
                    Assert.Contains(i, drawn);
            }
        }
    }

    [TestMethod]
    public void DrapedLayout_HoldsEveryTriangleOnceWithTheTopLayerFirst()
    {
        var (vertices, indices) = Build();
        var bottom = indices.Length / 3 / 2;
        var chunks = new GroundChunks(vertices, indices, bottom);

        CollectionAssert.AreEquivalent(indices, chunks.Indices);
        CollectionAssert.AreEquivalent(indices[(bottom * 3)..], chunks.Indices[..(bottom * 3)]);
    }

    [TestMethod]
    public void GetVisible_FollowsTheRenderDistanceSetting()
    {
        var (vertices, indices) = Build();
        var chunks = new GroundChunks(vertices, indices, 2, PolyIndices);
        var unlimited = new List<(int StartIndex, int TriangleCount)>();
        var limited = new List<(int StartIndex, int TriangleCount)>();
        var camera = LookFrom(new Vector3(0, -80, -40000), 0);
        var saved = CameraSettings.RenderDistanceSqr;

        try
        {
            CameraSettings.RenderDistanceSqr = float.MaxValue;
            chunks.GetVisible(camera, unlimited);
            CameraSettings.RenderDistanceSqr = 22500f * 22500f;
            chunks.GetVisible(camera, limited);
        }
        finally
        {
            CameraSettings.RenderDistanceSqr = saved;
        }

        Assert.IsGreaterThan(0, limited.Sum(range => range.TriangleCount));
        Assert.IsLessThan(unlimited.Sum(range => range.TriangleCount) / 2, limited.Sum(range => range.TriangleCount));
    }
}
