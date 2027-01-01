using NFMWorld.Reactor;
using NFMWorldLibrary.Cosmetics;
using NFMWorldLibrary.Util;
using static NFMWorld.DriverInterface.DriverInterface.TheGraphics;

namespace NFMWorld.UI.Components;

/// <summary>Draws the items that only show in motion: trails, skid marks, dust and wrecks.</summary>
internal sealed class CosmeticIcon(CosmeticItem item) : View
{
    private Vector2 _origin;
    private float _size;

    protected override void RenderContent(Vector2 position, Vector2 size)
    {
        _size = MathF.Min(size.X, size.Y);

        if (_size <= 0)
            return;
        _origin = position + (size - new Vector2(_size)) / 2;

        G.SaveState();

        switch (item.Kind)
        {
            case CosmeticKind.Trail:
                Trail(Enum.TryParse<TrailStyle>(item.Value, out var trail) ? trail : TrailStyle.Ribbon);

                break;
            case CosmeticKind.SkidMarks:
                Skid();

                break;
            case CosmeticKind.DustColor:
                Dust();

                break;
            default:
                Wreck(Enum.TryParse<WastedStyle>(item.Value, out var wreck) ? wreck : WastedStyle.Fire);

                break;
        }

        G.RestoreState();
    }

    private Color Tint(int index, Color fallback)
    {
        if (index >= item.Colors.Length)
            return fallback;
        var color = item.Colors[index];

        return new Color((byte)(color >> 16), (byte)(color >> 8), (byte)color);
    }

    private static Color Mix(Color a, Color b, float amount) => new(
        (byte)(a.R + (b.R - a.R) * amount),
        (byte)(a.G + (b.G - a.G) * amount),
        (byte)(a.B + (b.B - a.B) * amount)
    );

    private static Color Fade(Color color, byte alpha) => new(color.R, color.G, color.B, alpha);

    private static Vector2 Polar(Vector2 center, float degrees, float radius)
    {
        var (sin, cos) = MathF.SinCos(degrees * MathF.PI / 180);

        return center + new Vector2(cos, sin) * radius;
    }

    // Every shape below is laid out in a unit square.

    private void Shape(Color color, params ReadOnlySpan<Vector2> points)
    {
        G.SetColor(color);
        G.BeginPath();

        for (var i = 0; i < points.Length; i++)
        {
            var point = _origin + points[i] * _size;
            if (i == 0)
                G.MoveTo(point.X, point.Y);
            else
                G.LineTo(point.X, point.Y);
        }

        G.ClosePath();
        G.Fill();
    }

    private void Line(Color color, float width, params ReadOnlySpan<Vector2> points)
    {
        G.SetColor(color);
        G.SetStrokeWidth(width * _size);
        G.BeginPath();

        for (var i = 0; i < points.Length; i++)
        {
            var point = _origin + points[i] * _size;
            if (i == 0)
                G.MoveTo(point.X, point.Y);
            else
                G.LineTo(point.X, point.Y);
        }

        G.Stroke();
    }

    private void Disc(Color color, Vector2 center, float radius, bool ring = false)
    {
        var point = _origin + center * _size;
        G.SetColor(color);
        G.BeginPath();
        G.Ellipse(point.X, point.Y, radius * _size, radius * _size);

        if (ring)
        {
            G.SetStrokeWidth(0.025f * _size);
            G.Stroke();
        }
        else
            G.Fill();
    }

    private void Star(Color color, Vector2 center, float radius, int points = 5, float inner = 0.45f, float turn = -90)
    {
        Span<Vector2> outline = stackalloc Vector2[points * 2];
        for (var i = 0; i < outline.Length; i++)
            outline[i] = Polar(center, turn + i * 180f / points, i % 2 == 0 ? radius : radius * inner);
        Shape(color, outline);
    }

    private void Confetto(Color color, Vector2 center, float turn, float length)
    {
        var along = Polar(default, turn, length);
        var across = Polar(default, turn + 90, length * 0.45f);
        Shape(color, center - along - across, center + along - across, center + along + across, center - along + across);
    }

    /// <summary>The path a trail follows, from its faint end to the car.</summary>
    private static Vector2 Path(float t) => new(0.08f + 0.84f * t, 0.74f - 0.46f * t + 0.1f * MathF.Sin(t * MathF.PI * 2));

    private void Band(Color from, Color to, float offset, float width)
    {
        const int steps = 14;

        for (var i = 0; i < steps; i++)
        {
            float t0 = i / (float)steps, t1 = (i + 1.15f) / steps;
            Vector2 a = Path(t0), b = Path(t1);
            float w0 = 0.35f + 0.65f * t0, w1 = 0.35f + 0.65f * t1;
            Vector2 low = new(0, offset), high = new(0, offset + width);
            Shape(Mix(from, to, t0), a + low * w0, b + low * w1, b + high * w1, a + high * w0);
        }
    }

    private void Trail(TrailStyle style)
    {
        var first = Tint(0, new Color(64, 200, 255));
        var second = Tint(1, new Color(255, 64, 200));

        switch (style)
        {
            case TrailStyle.Rainbow:
                Color[] bands =
                [
                    new(255, 64, 64), new(255, 158, 40), new(255, 226, 64), new(76, 214, 96), new(64, 140, 255),
                    new(164, 84, 240)
                ];
                for (var i = 0; i < bands.Length; i++)
                    Band(bands[i], bands[i], -0.18f + i * 0.06f, 0.065f);

                break;
            case TrailStyle.Stars:
                for (var i = 0; i < 6; i++)
                    Star(
                        i % 2 == 0 ? first : second,
                        Path(i / 5f) + new Vector2(0, i % 2 == 0 ? -0.06f : 0.07f),
                        0.06f + i * 0.018f,
                        turn: -90 + i * 25
                    );

                break;
            case TrailStyle.Bubbles:

                for (var i = 0; i < 7; i++)
                {
                    var center = Path(i / 6f) + new Vector2(0, i % 2 == 0 ? -0.09f : 0.08f);
                    var radius = 0.045f + i * 0.012f;
                    Disc(Fade(first, 90), center, radius);
                    Disc(second, center, radius, ring: true);
                    Disc(second, center - new Vector2(radius * 0.35f), radius * 0.2f);
                }

                break;
            case TrailStyle.Confetti:
                for (var i = 0; i < 14; i++)
                    Confetto(
                        i % 2 == 0 ? first : second,
                        Path(i / 13f) + new Vector2(0, (i * 7 % 5 - 2) * 0.065f),
                        i * 47,
                        0.028f + i * 0.002f
                    );

                break;
            case TrailStyle.Lightning:
                Span<Vector2> bolt = stackalloc Vector2[8];
                for (var i = 0; i < bolt.Length; i++)
                    bolt[i] = Path(i / 7f) + new Vector2(0, i % 2 == 0 ? -0.1f : 0.1f);
                Line(Fade(first, 90), 0.14f, bolt);
                Line(first, 0.075f, bolt);
                Line(second, 0.03f, bolt);

                break;
            default:
                Band(second, first, -0.12f, 0.24f);

                break;
        }
    }

    private void Skid()
    {
        // Asphalt, so dark rubber still reads.
        Shape(new Color(112, 118, 130), new(0.3f, 0.08f), new(0.7f, 0.08f), new(0.96f, 0.92f), new(0.04f, 0.92f));
        var color = Tint(0, new Color(30, 30, 30));

        for (var side = -1; side <= 1; side += 2)
        {
            const int steps = 10;

            for (var i = 0; i < steps; i++)
            {
                // Narrower and closer together towards the horizon.
                Vector2 At(float t) => new(
                    0.5f + side * (0.09f + 0.15f * t) + 0.05f * MathF.Sin(t * 5),
                    0.08f + 0.84f * t
                );

                float t0 = i / (float)steps, t1 = (i + 1) / (float)steps;
                Vector2 w0 = new(0.02f + 0.045f * t0, 0), w1 = new(0.02f + 0.045f * t1, 0);
                Shape(color, At(t0) - w0, At(t0) + w0, At(t1) + w1, At(t1) - w1);
            }
        }
    }

    private void Dust()
    {
        var color = Tint(0, new Color(230, 120, 255));
        ReadOnlySpan<(float X, float Y, float R)> puffs =
        [
            (0.2f, 0.7f, 0.11f), (0.36f, 0.6f, 0.15f), (0.56f, 0.66f, 0.17f), (0.76f, 0.62f, 0.15f), (0.5f, 0.42f, 0.16f),
            (0.68f, 0.38f, 0.12f), (0.32f, 0.36f, 0.08f)
        ];
        foreach (var (x, y, r) in puffs)
            Disc(Fade(Mix(color, new Color(0, 0, 0), 0.35f), 200), new Vector2(x + 0.015f, y + 0.025f), r);
        foreach (var (x, y, r) in puffs)
            Disc(Fade(color, 235), new Vector2(x, y), r * 0.92f);
    }

    private void Flame(Color color, float scale)
    {
        // Mirrored left to right around the tongue in the middle.
        ReadOnlySpan<Vector2> outline =
        [
            new(0.02f, -0.8f), new(0.14f, -0.5f), new(0.2f, -0.36f), new(0.27f, -0.56f), new(0.34f, -0.26f),
            new(0.3f, -0.08f), new(0.16f, 0), new(-0.16f, 0), new(-0.31f, -0.1f), new(-0.34f, -0.3f),
            new(-0.24f, -0.62f), new(-0.17f, -0.4f), new(-0.08f, -0.56f)
        ];
        Span<Vector2> points = stackalloc Vector2[outline.Length];
        for (var i = 0; i < points.Length; i++)
            points[i] = new Vector2(0.5f, 0.9f) + outline[i] * scale;
        Shape(color, points);
    }

    private void Explosion(Color fire)
    {
        var tyre = new Color(19, 24, 38);
        var steel = new Color(161, 186, 218);
        var glass = new Color(196, 237, 255);
        var body = new Color(229, 64, 46);
        var center = new Vector2(0.5f, 0.57f);

        void Wheel(float x, float y, float radius)
        {
            var hub = new Vector2(x, y);
            Disc(tyre, hub, radius);
            Disc(steel, hub, radius * 0.57f);
            Disc(tyre, hub, radius * 0.23f);
        }

        Star(Mix(fire, body, 0.6f), center, 0.4f, 10, 0.44f);
        Star(fire, center, 0.32f, 9, 0.53f, -70);
        Star(new Color(255, 242, 165), center, 0.22f, 7, 0.5f);

        Shape(
            tyre,
            new(0.03f, 0.49f),
            new(0.21f, 0.45f),
            new(0.34f, 0.29f),
            new(0.45f, 0.33f),
            new(0.34f, 0.63f),
            new(0.06f, 0.58f)
        );
        Shape(glass, new(0.25f, 0.46f), new(0.35f, 0.33f), new(0.41f, 0.36f), new(0.36f, 0.48f));
        Shape(body, new(0.05f, 0.49f), new(0.38f, 0.48f), new(0.32f, 0.61f), new(0.06f, 0.56f));
        Shape(
            tyre,
            new(0.6f, 0.39f),
            new(0.72f, 0.35f),
            new(0.83f, 0.45f),
            new(0.97f, 0.43f),
            new(0.96f, 0.56f),
            new(0.68f, 0.65f)
        );
        Shape(glass, new(0.64f, 0.41f), new(0.71f, 0.38f), new(0.8f, 0.46f), new(0.67f, 0.5f));
        Shape(body, new(0.65f, 0.53f), new(0.95f, 0.45f), new(0.94f, 0.54f), new(0.7f, 0.62f));
        Wheel(0.18f, 0.58f, 0.09f);
        Wheel(0.84f, 0.58f, 0.09f);
        Wheel(0.74f, 0.17f, 0.1f);
        Wheel(0.23f, 0.84f, 0.075f);
        Shape(body, new(0.08f, 0.2f), new(0.26f, 0.25f), new(0.21f, 0.33f));
        Shape(steel, new(0.37f, 0.05f), new(0.48f, 0.1f), new(0.44f, 0.23f));
        Shape(steel, new(0.82f, 0.33f), new(0.96f, 0.2f), new(0.93f, 0.31f));
        Shape(body, new(0.74f, 0.78f), new(0.9f, 0.88f), new(0.79f, 0.92f));
    }

    private void Wreck(WastedStyle style)
    {
        var color = Tint(0, new Color(255, 140, 40));
        var white = new Color(255, 255, 255);
        var center = new Vector2(0.5f, 0.5f);

        switch (style)
        {
            case WastedStyle.Confetti:
                Color[] party = [color, new(255, 214, 64), new(72, 190, 255), new(120, 224, 110)];
                for (var i = 0; i < 20; i++)
                    Confetto(party[i % 4], Polar(center, i * 137.5f, 0.07f + 0.018f * i), i * 61, 0.04f);

                break;
            case WastedStyle.Explosion:
                Explosion(color);

                break;
            case WastedStyle.ShortCircuit:
                Shape(
                    color,
                    new(0.58f, 0.06f),
                    new(0.24f, 0.56f),
                    new(0.46f, 0.56f),
                    new(0.38f, 0.94f),
                    new(0.76f, 0.4f),
                    new(0.53f, 0.4f)
                );
                Line(white, 0.025f, new(0.12f, 0.3f), new(0.2f, 0.36f), new(0.14f, 0.42f), new(0.22f, 0.5f));
                Line(white, 0.025f, new(0.88f, 0.54f), new(0.8f, 0.62f), new(0.88f, 0.68f), new(0.78f, 0.76f));

                break;
            case WastedStyle.Frozen:

                for (var arm = 0; arm < 6; arm++)
                {
                    var angle = arm * 60 - 90;
                    Line(color, 0.05f, center, Polar(center, angle, 0.42f));
                    var fork = Polar(center, angle, 0.24f);
                    Line(color, 0.04f, Polar(fork, angle - 50, 0.14f), fork, Polar(fork, angle + 50, 0.14f));
                }

                Star(white, center, 0.1f, 6, 0.7f);

                break;
            case WastedStyle.Ascend:
                Shape(Fade(color, 90), new(0.36f, 0.24f), new(0.64f, 0.24f), new(0.86f, 0.94f), new(0.14f, 0.94f));
                Shape(Fade(color, 150), new(0.43f, 0.24f), new(0.57f, 0.24f), new(0.68f, 0.94f), new(0.32f, 0.94f));
                var halo = _origin + new Vector2(0.5f, 0.2f) * _size;
                G.SetColor(color);
                G.SetStrokeWidth(0.05f * _size);
                G.BeginPath();
                G.Ellipse(halo.X, halo.Y, 0.27f * _size, 0.09f * _size);
                G.Stroke();
                Star(white, new Vector2(0.5f, 0.6f), 0.1f, 4, 0.3f);

                break;
            default:
                Flame(color, 1);
                Flame(Mix(color, white, 0.45f), 0.66f);
                Flame(Mix(color, white, 0.85f), 0.34f);

                break;
        }
    }
}
