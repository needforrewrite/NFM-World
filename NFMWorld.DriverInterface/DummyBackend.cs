using System.Numerics;
using Maxine.Extensions.Mathematics;
using NFMWorld.PluginSystem;

namespace NFMWorld.DriverInterface.DriverInterface;

/// <summary>
/// A fake of the plugin-visible <see cref="IBackend"/> used by the test host. Its members need
/// no markers of their own: PluginPolicy propagates the contract's visibility to whatever
/// implements it. Unsealed so tests can subclass it to record what reaches the batch.
/// </summary>
public class DummyBackend : IBackend
{
    public virtual IGraphics3D Graphics3D { get; } = new DummyGraphics3D();

    public IRadicalMusic LoadMusic(string file, double tempomul)
    {
        return new DummyMusic();
    }

    public void StopAllSounds()
    {
    }

    public ISoundClip GetSound(string filePath)
    {
        return new DummySoundClip();
    }

    public virtual IGraphics Graphics { get; } = new DummyGraphics();


    private sealed class DummyGraphics3D : IGraphics3D
    {
        public void DrawTriangles(ReadOnlySpan<Vector3> positions, ReadOnlySpan<int> indices, Color color)
        {
        }

        public void DrawTriangles(ReadOnlySpan<Vector3> positions, ReadOnlySpan<Color> colors, ReadOnlySpan<int> indices)
        {
        }

        public void DrawLines(ReadOnlySpan<Vector3> positions, ReadOnlySpan<int> indices, Color color)
        {
        }

        public void DrawLines(ReadOnlySpan<Vector3> positions, ReadOnlySpan<Color> colors, ReadOnlySpan<int> indices)
        {
        }
    }

    public class DummyGraphics : IGraphics
    {
        public Vector2 Viewport => new();
        public float Scale { get; set; } = 1;

        public IImage LoadImage(string file)
        {
            return new DummyImage();
        }

        public IImage LoadSvgImage(string file, Vector3 rgbMultiplier, byte maximumChannel = 255)
            => new DummyImage();

        public IImage LoadImage(ReadOnlyMemory<byte> file)
        {
            return new DummyImage();
        }

        public void SetLinearGradient(int x, int y, int width, int height, Color[] colors, float[]? colorPos)
        {
        }

        public void SetColor(Color c)
        {
        }

        public virtual void FillTriangles(ReadOnlySpan<Vector2> positions, ReadOnlySpan<Color> colors)
        {
        }

        public float Alpha
        {
            set { }
        }

        public void DrawImage(IImage image, int x, int y)
        {
        }

        public void SetFont(Font font)
        {
        }

        public IFontMetrics GetFontMetrics()
        {
            return new DummyFontMetrics();
        }

        public IFontMetrics GetFontMetrics(Font font)
        {
            return new DummyFontMetrics();
        }

        public void DrawString(ReadOnlySpan<char> text, int x, int y)
        {
        }

        public void DrawStringAligned(
            ReadOnlySpan<char> text,
            int x,
            int y,
            int areaWidth,
            int areaHeight,
            TextHorizontalAlignment hAlign = TextHorizontalAlignment.Left,
            TextVerticalAlignment vAlign = TextVerticalAlignment.Top
        )
        {
        }

        public void DrawStringOutlined(ReadOnlySpan<char> text, int x, int y, Color outline, float outlineWidth)
        {
        }

        public void DrawStringOutlinedAligned(
            ReadOnlySpan<char> text,
            int x,
            int y,
            int areaWidth,
            int areaHeight,
            Color outline,
            float outlineWidth,
            TextHorizontalAlignment hAlign = TextHorizontalAlignment.Left,
            TextVerticalAlignment vAlign = TextVerticalAlignment.Top
        )
        {
        }

        public void DrawImage(IImage image, int x, int y, int width, int height)
        {
        }

        public void BeginPath()
        {
        }

        public void MoveTo(float x, float y)
        {
        }

        public void LineTo(float x, float y)
        {
        }

        public void BezierTo(float c1x, float c1y, float c2x, float c2y, float x, float y)
        {
        }

        public void ClosePath()
        {
        }

        public void MarkHole()
        {
        }

        public void Stroke()
        {
        }

        public void Fill()
        {
        }

        public void Arc(float cx, float cy, float arcRadius, float startAngleDeg, float endAngleDeg, bool clockWise)
        {
        }

        public void LineCapButt()
        {
        }

        public void SaveState()
        {
        }

        public void RestoreState()
        {
        }

        public void Scissor(float x, float y, float w, float h)
        {
        }

        public void IntersectScissor(float x, float y, float w, float h, float cornerRadius = 0f)
        {
        }

        public void ResetScissor()
        {
        }
    }

    public void SetAllVolumes(float vol)
    {
    }

    public Key GetKeyFromScancode(Key key)
    {
        return key;
    }
}


public sealed class DummyMusic : IRadicalMusic
{
    public void SetPaused(bool p0)
    {
    }

    public void Dispose()
    {
    }

    public void Play()
    {
    }

    public void SetVolume(float vol)
    {
    }

    public float GetVolume()
    {
        return 1f;
    }

    public void SetFreqMultiplier(double multiplier)
    {
    }
}

file sealed class DummyFontMetrics : IFontMetrics
{
    public Vector2 MeasureText(ReadOnlySpan<char> text)
    {
        return Vector2.Zero;
    }

    public float LineHeight => 0;
}


public sealed class DummySoundClip : ISoundClip
{
    public bool IsActive => false;
    public ISoundClip CreateSpatialInstance(bool followPosition = false) => new DummySoundClip();

    public void SetPosition(Vector3 position)
    {
    }

    public void Dispose()
    {
    }

    public void Play()
    {
    }

    public void Loop()
    {
    }

    public void Stop()
    {
    }
}

file sealed class DummyImage : IImage
{
    public int Height => 0;
    public int Width => 0;
}
