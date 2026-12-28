using System.Numerics;
using Maxine.Extensions.Mathematics;
using NFMWorld.DriverInterface.DriverInterface;

namespace NFMWorld.Reactor;

/// <summary>
/// A component's content box to draw in, for <see cref="Component.Paint"/>. Everything is in the units styles
/// use, measured from the box's top-left corner, and text stands on its baseline.
/// </summary>
public readonly struct Canvas(Vector2 origin, Vector2 size, float scale)
{
    /// <summary>Pixels per unit.</summary>
    public float Scale => scale;

    public float Width => scale > 0 ? size.X / scale : 0;
    public float Height => scale > 0 ? size.Y / scale : 0;

    /// <summary>The screen pixel of a point, for code that has to call <see cref="IGraphics"/> itself.</summary>
    public Vector2 ToScreen(float x, float y) => origin + new Vector2(x, y) * scale;

    /// <summary>This canvas, with its units shrunk if need be until it is at least this many wide and high.</summary>
    public Canvas AtLeast(float width, float height)
        => new(origin, size, MathF.Min(scale, MathF.Min(size.X / width, size.Y / height)));

    // ── Shapes ────────────────────────────────────────────────────────

    public void FillRect(float x, float y, float width, float height, Color color)
    {
        var from = ToScreen(x, y);
        var to = ToScreen(x + width, y + height);
        G.SetColor(color);
        // Both edges snap, so rectangles that touch in units also touch in pixels.
        var left = (int)MathF.Round(from.X);
        var top = (int)MathF.Round(from.Y);
        G.FillRect(left, top, (int)MathF.Round(to.X) - left, (int)MathF.Round(to.Y) - top);
    }

    public void FillPolygon(ReadOnlySpan<Vector2> points, Color color)
    {
        if (points.Length < 3)
            return;
        G.SetColor(color);
        Path(points, true);
        G.Fill();
    }

    public void StrokePolygon(ReadOnlySpan<Vector2> points, Color color, float width) => Stroke(points, color, width, true);

    public void Line(ReadOnlySpan<Vector2> points, Color color, float width) => Stroke(points, color, width, false);

    public void FillEllipse(float x, float y, float radiusX, float radiusY, Color color)
    {
        G.SetColor(color);
        var from = ToScreen(x - radiusX, y - radiusY);
        G.FillOval(
            (int)MathF.Round(from.X),
            (int)MathF.Round(from.Y),
            (int)MathF.Round(2 * radiusX * scale),
            (int)MathF.Round(2 * radiusY * scale)
        );
    }

    public void StrokeEllipse(float x, float y, float radiusX, float radiusY, Color color, float width)
    {
        var center = ToScreen(x, y);
        G.SetColor(color);
        G.SetStrokeWidth(width * scale);
        G.BeginPath();
        G.Ellipse(center.X, center.Y, radiusX * scale, radiusY * scale);
        G.Stroke();
    }

    /// <summary>A box with cut top corners, as <see cref="Styles.CutTopLeft"/> draws it.</summary>
    public void CutBox(
        float x,
        float y,
        float width,
        float height,
        Color color,
        Color? topColor = null,
        float cutLeft = 0,
        float cutRight = 0,
        float border = 0,
        Color borderColor = default
    )
    {
        var position = ToScreen(x, y);
        var area = new Vector2(width, height) * scale;
        Reactor.CutBox.Fill(position, area, cutLeft * scale, cutRight * scale, border * scale, color, topColor);
        Reactor.CutBox.Stroke(position, area, cutLeft * scale, cutRight * scale, border * scale, borderColor);
    }

    public void Image(IImage image, float x, float y, float width, float height)
    {
        var from = ToScreen(x, y);
        G.DrawImage(image, (int)from.X, (int)from.Y, (int)(width * scale), (int)(height * scale));
    }

    // ── Text ──────────────────────────────────────────────────────────

    /// <summary>
    /// One line of text standing on <paramref name="baseline"/>. <see cref="TextStyles.HorizontalAlignment"/>
    /// says which part of it is at <paramref name="x"/>.
    /// </summary>
    public void Text(string text, float x, float baseline, TextStyles style)
    {
        if (text.Length == 0)
            return;
        var resolved = style.Resolved;
        G.SetFont(FontOf(resolved));
        var metrics = G.GetFontMetrics();
        var at = ToScreen(x, baseline);

        if (resolved.HorizontalAlignment is { } alignment and not TextHorizontalAlignment.Left)
            at.X -= metrics.MeasureText(text).X * (alignment == TextHorizontalAlignment.Center ? 0.5f : 1);

        // DrawString takes the bottom of the line box.
        var left = (int)MathF.Round(at.X);
        var bottom = (int)MathF.Round(at.Y - metrics.Ascent + metrics.LineHeight);
        var color = resolved.ForegroundColor!.Value;
        var strokeWidth = resolved.StrokeWidth!.Value * scale;

        if (resolved.LowerColor is { } lower)
        {
            SplitText.Draw(text, left, bottom, color, lower, resolved.StrokeColor, strokeWidth);

            return;
        }

        G.SetColor(color);
        if (resolved.StrokeColor is { } stroke)
            G.DrawStringOutlined(text, left, bottom, stroke, strokeWidth);
        else
            G.DrawString(text, left, bottom);
    }

    public float MeasureText(string text, TextStyles style)
        => scale > 0 ? G.GetFontMetrics(FontOf(style.Resolved)).MeasureText(text).X / scale : 0;

    private Font FontOf(TextStyles resolved)
        => new(resolved.FontFamily!.Value, resolved.FontStyle!.Value, resolved.FontSize!.Value * scale);

    // ── Clipping ──────────────────────────────────────────────────────

    /// <summary>Clips what is drawn until the result is disposed, to a box whose corners may be rounded.</summary>
    public ClipScope Clip(float x, float y, float width, float height, float cornerRadius = 0)
    {
        var from = ToScreen(x, y);
        G.SaveState();
        G.IntersectScissor(from.X, from.Y, width * scale, height * scale, cornerRadius * scale);

        return new ClipScope();
    }

    public readonly ref struct ClipScope
    {
        public void Dispose() => G.RestoreState();
    }

    private void Stroke(ReadOnlySpan<Vector2> points, Color color, float width, bool closed)
    {
        if (points.Length < 2)
            return;
        G.SetColor(color);
        G.SetStrokeWidth(width * scale);
        Path(points, closed);
        G.Stroke();
    }

    private void Path(ReadOnlySpan<Vector2> points, bool closed)
    {
        G.BeginPath();
        var first = ToScreen(points[0].X, points[0].Y);
        G.MoveTo(first.X, first.Y);

        foreach (var point in points[1..])
        {
            var next = ToScreen(point.X, point.Y);
            G.LineTo(next.X, next.Y);
        }

        if (closed)
            G.ClosePath();
    }
}
