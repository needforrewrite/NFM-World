using Microsoft.VisualStudio.TestTools.UnitTesting;
using NFMWorld.Util;

namespace NFMWorld.Library.Test;

[TestClass]
public class GifDecoderTests
{
    // 3x2, palette [red, green, blue, white]. Frame 1 (delay 50ms): rows
    // green/green/green, blue/blue/blue. Frame 2 (delay 100ms) at (1,1) 2x1:
    // [transparent, red] over the blue row.
    private static readonly byte[] Sample =
        Convert.FromBase64String("R0lGODlhAwACAIEAAP8AAAD/AAAA/////yH5BAQFAAAALAAAAAADAAIAAAIFDMNQFFUAIfkEAQoAAwAsAQABAAIAAQAAAgIcUQA7");

    private static int Pixel(byte[] rgba, int width, int x, int y, int channel)
        => rgba[(y * width + x) * 4 + channel];

    [TestMethod]
    public void Decode_TwoFrames_CompositesWithTransparencyAndDelays()
    {
        Assert.IsTrue(GifDecoder.TryDecode(Sample, out var width, out var height, out var frames));
        Assert.AreEqual(3, width);
        Assert.AreEqual(2, height);
        Assert.AreEqual(2, frames.Count);
        Assert.AreEqual(50, frames[0].DelayMs);
        Assert.AreEqual(100, frames[1].DelayMs);

        // Frame 1: green row over blue row, opaque.
        Assert.AreEqual(255, Pixel(frames[0].Rgba, width, 0, 0, 1));
        Assert.AreEqual(255, Pixel(frames[0].Rgba, width, 0, 1, 2));

        // Frame 2: (1,1) stayed blue through the transparent index, (2,1) became red.
        Assert.AreEqual(255, Pixel(frames[1].Rgba, width, 1, 1, 2));
        Assert.AreEqual(0, Pixel(frames[1].Rgba, width, 1, 1, 0));
        Assert.AreEqual(255, Pixel(frames[1].Rgba, width, 2, 1, 0));
        Assert.AreEqual(255, Pixel(frames[1].Rgba, width, 2, 1, 3));
    }

    [TestMethod]
    public void FrameAt_WalksDelaysAndLoops()
    {
        NFMWorld.DriverInterface.DriverInterface.IAnimatedImage animated =
            new FakeAnimated([new FakeImage(10), new FakeImage(20)], [100, 200]);

        Assert.AreEqual(10, animated.FrameAt(0).Width);
        Assert.AreEqual(10, animated.FrameAt(99).Width);
        Assert.AreEqual(20, animated.FrameAt(100).Width);
        Assert.AreEqual(20, animated.FrameAt(299).Width);
        Assert.AreEqual(10, animated.FrameAt(300).Width);
        Assert.AreEqual(20, animated.FrameAt(450).Width);
    }

    private sealed class FakeImage(int width) : NFMWorld.DriverInterface.DriverInterface.IImage
    {
        public int Width => width;
        public int Height => width;
    }

    private sealed class FakeAnimated(NFMWorld.DriverInterface.DriverInterface.IImage[] frames, int[] delays)
        : NFMWorld.DriverInterface.DriverInterface.IAnimatedImage
    {
        public IReadOnlyList<NFMWorld.DriverInterface.DriverInterface.IImage> Frames => frames;
        public IReadOnlyList<int> DelaysMs => delays;
        public int Width => frames[0].Width;
        public int Height => frames[0].Height;
    }

    [TestMethod]
    public void Decode_NotAGif_ReturnsFalse()
    {
        Assert.IsFalse(GifDecoder.TryDecode([1, 2, 3, 4], out _, out _, out _));
    }
}
