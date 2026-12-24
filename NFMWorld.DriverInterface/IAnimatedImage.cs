namespace NFMWorld.DriverInterface.DriverInterface;

/// An image with animation frames (animated GIF smilies). Draw sites that know how
/// to pick a frame call FrameAt; everybody else draws Width/Height as a static image.
public interface IAnimatedImage : IImage
{
    IReadOnlyList<IImage> Frames { get; }
    IReadOnlyList<int> DelaysMs { get; }

    IImage FrameAt(long tickCountMs)
    {
        var frames = Frames;

        if (frames.Count == 0)
            return this;
        if (frames.Count == 1)
            return frames[0];

        long total = 0;
        foreach (var delay in DelaysMs)
            total += delay;

        if (total <= 0)
            return frames[0];

        var t = ((tickCountMs % total) + total) % total;
        long consumed = 0;

        for (var i = 0; i < frames.Count; i++)
        {
            var delay = i < DelaysMs.Count ? DelaysMs[i] : 100;

            if (t < consumed + delay)
                return frames[i];
            consumed += delay;
        }

        return frames[^1];
    }
}
