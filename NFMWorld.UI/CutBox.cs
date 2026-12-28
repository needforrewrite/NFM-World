using System.Numerics;
using Maxine.Extensions.Mathematics;

namespace NFMWorld.Reactor;

/// <summary>
/// A box with sliced-off top corners, in screen pixels. <see cref="Component"/> paints one for a
/// style that sets <see cref="Styles.CutTopLeft"/> or <see cref="Styles.CutTopRight"/>.
/// </summary>
public static class CutBox
{
    /// <summary>How far down the upper colour reaches.</summary>
    private const float TopShare = 0.45f;

    public static void Fill(
        Vector2 position,
        Vector2 size,
        float cutLeft,
        float cutRight,
        float border,
        Color color,
        Color? topColor = null
    )
    {
        // Under the middle of the border, so the fill's soft edge never shows outside it.
        var inset = border / 2;
        position += new Vector2(inset);
        size -= new Vector2(border);

        if (size.X <= 0 || size.Y <= 0)
            return;

        G.SetColor(color);
        Outline(position, size, cutLeft, cutRight, size.Y);
        G.Fill();

        if (topColor is not { } top)
            return;
        G.SetColor(top);
        Outline(position, size, cutLeft, cutRight, MathF.Round(size.Y * TopShare));
        G.Fill();
    }

    public static void Stroke(Vector2 position, Vector2 size, float cutLeft, float cutRight, float border, Color color)
    {
        if (border <= 0 || size.X <= border || size.Y <= border)
            return;
        G.SetColor(color);
        G.SetStrokeWidth(border);
        Outline(position + new Vector2(border / 2), size - new Vector2(border), cutLeft, cutRight, size.Y - border);
        G.Stroke();
    }

    /// <summary>The part of the box above <paramref name="height"/>, as an open path to fill or stroke.</summary>
    private static void Outline(Vector2 position, Vector2 size, float cutLeft, float cutRight, float height)
    {
        cutLeft = Math.Clamp(cutLeft, 0, MathF.Min(size.X / 2, size.Y));
        cutRight = Math.Clamp(cutRight, 0, MathF.Min(size.X / 2, size.Y));
        var right = position.X + size.X;
        var bottom = position.Y + height;

        G.BeginPath();
        G.MoveTo(position.X + cutLeft, position.Y);
        G.LineTo(right - cutRight, position.Y);

        if (cutRight > 0)
            G.LineTo(right - MathF.Max(0, cutRight - height), position.Y + MathF.Min(cutRight, height));
        if (cutRight < height)
            G.LineTo(right, bottom);
        if (cutLeft < height)
            G.LineTo(position.X, bottom);
        if (cutLeft > 0)
            G.LineTo(position.X + MathF.Max(0, cutLeft - height), position.Y + MathF.Min(cutLeft, height));
        G.ClosePath();
    }
}

/// <summary>Lettering filled in two colours with a hard edge between them, like the game's logo.</summary>
public static class SplitText
{
    /// <summary>Distance of the edge above the baseline, as a share of the font's ascent.</summary>
    private const float LowerShare = 0.34f;

    /// <summary>
    /// Draws one line in the current font. <paramref name="x"/> and <paramref name="y"/> are what
    /// <see cref="DriverInterface.DriverInterface.IGraphics.DrawString"/> takes.
    /// </summary>
    public static void Draw(string text, int x, int y, Color upper, Color lower, Color? stroke, float strokeWidth)
    {
        var metrics = G.GetFontMetrics();
        var size = metrics.MeasureText(text);
        var top = y - metrics.LineHeight;
        var edge = MathF.Round(top + metrics.Ascent * (1 - LowerShare));
        var margin = MathF.Ceiling(strokeWidth) + metrics.LineHeight;

        Half(upper, top - margin, edge);
        Half(lower, edge, y + margin);

        void Half(Color color, float from, float to)
        {
            G.SaveState();
            G.IntersectScissor(x - margin, from, size.X + 2 * margin, to - from);
            G.SetColor(color);
            if (stroke is { } outline)
                G.DrawStringOutlined(text, x, y, outline, strokeWidth);
            else
                G.DrawString(text, x, y);
            G.RestoreState();
        }
    }
}
