using System.Numerics;
using NFMWorld.DriverInterface.DriverInterface;
using NFMWorld.UI.Hud;
using NFMWorldLibrary.Hud;

namespace NFMWorld.Library.Test;

[TestClass]
[DoNotParallelize]
public class RadarPolygonsTests
{
    [TestMethod]
    public void Draw_SubmitsTheVisibleStageVerticesInPaintOrder()
    {
        var backend = new RecordingBackend();
        IBackend.Backend = backend;

        try
        {
            MinimapPolygon[] polygons =
            [
                new([new Vector2(1000, 2000), new Vector2(1010, 2000), new Vector2(1000, 2010)], 60, 80, 100),
                new([new Vector2(3000, 4000), new Vector2(3010, 4000), new Vector2(3000, 4010)], 200, 0, 0),
                new([new Vector2(1000, 2000), new Vector2(990, 2000), new Vector2(1000, 1990)], 80, 100, 120)
            ];

            Assert.IsTrue(RadarPolygons.Draw(polygons, 1000, 2000, 1, 0, 100, 100, 200, 100));
            CollectionAssert.AreEqual(
                new Vector2[] { new(100, 100), new(100, 110), new(110, 100), new(100, 100), new(100, 90), new(90, 100) },
                backend.Batch.Positions
            );
            var lower = new Color(60, 80, 100, 255);
            var upper = new Color(80, 100, 120, 255);
            CollectionAssert.AreEqual(new[] { lower, lower, lower, upper, upper, upper }, backend.Batch.Colors);
        }
        finally
        {
            IBackend.Backend = new DummyBackend();
        }
    }

    private sealed class RecordingBackend : DummyBackend
    {
        internal RecordingGraphics Batch { get; } = new();
        public override IGraphics Graphics => Batch;
    }

    private sealed class RecordingGraphics : DummyBackend.DummyGraphics
    {
        public Vector2[] Positions { get; private set; } = [];
        public Color[] Colors { get; private set; } = [];

        public override void FillTriangles(ReadOnlySpan<Vector2> positions, ReadOnlySpan<Color> colors)
        {
            Positions = positions.ToArray();
            Colors = colors.ToArray();
        }
    }
}
