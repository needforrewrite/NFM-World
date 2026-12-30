using NFMWorld.Reactor;
using NFMWorldLibrary.Hud;

namespace NFMWorld.UI.Hud.WorldSkin;

/// <summary>
/// The logo's globe as a radar: the stage (or checkpoint loop) rotated into the client car's
/// frame, with racers as blips. With radial meters, power and damage wrap around it.
/// </summary>
internal sealed class WorldRadar(IHudData race) : WorldGadget(race)
{
    private const float Radius = 96;
    private const float Size = 2 * Radius;

    // The meter arcs run up each side, leaving a gap at the bottom and top.
    private const float ArcInner = Radius + 9;
    private const float ArcOuter = Radius + 25;
    private const float ArcStart = 2.98f;
    private const float ArcSweep = 2.82f;
    private const int ArcSteps = 32;

    private static readonly Color Ocean = new(94, 137, 219);
    private static readonly Color OceanDark = new(80, 122, 204);
    private static readonly Color Lattice = SignPalette.Board with { A = 120 };
    private static readonly Color Road = new(236, 243, 255);

    private static readonly TextStyles PowerLabel = Signs.Label(22, SignPalette.PowerLight, 3);
    private static readonly TextStyles DamageLabel = Signs.Label(22, SignPalette.DamageLight, 3);

    private static readonly Vector2[] Gate = [new(-8, 6), new(-8, -4), new(-4, -8), new(4, -8), new(8, -4), new(8, 6)];
    private static readonly Vector2[] Nose = [new(0, -12), new(10, 10), new(0, 5), new(-10, 10)];

    private static float Range => RadarZoom.Range;

    /// <summary>How far up from the bottom of the canvas the radar reaches.</summary>
    public static float Reach => Radial ? 142 + ArcOuter + 4 : 126 + Radius + 7;

    public override void Draw(in Canvas canvas)
    {
        var x = Radial ? 142f : 126f;
        var y = canvas.Height - (Radial ? 142 : 126);

        if (Radial)
            DrawMeters(canvas, x, y);

        canvas.FillEllipse(x, y, Radius + 7, Radius + 7, SignPalette.Ink);

        using (canvas.Clip(x - Radius, y - Radius, Size, Size, Radius))
        {
            canvas.Checker(x - Radius, y - Radius, 8, 8, Radius / 4, 1, Ocean, OceanDark);

            foreach (var share in (ReadOnlySpan<float>)[0.38f, 0.74f])
            {
                canvas.StrokeEllipse(x, y, Radius * share, Radius, Lattice, 4);
                canvas.StrokeEllipse(x, y, Radius, Radius * share, Lattice, 4);
            }

            if (Race.ClientPosition is { } client)
                DrawContents(canvas, client, new Vector2(x, y));
        }

        canvas.StrokeEllipse(x, y, Radius, Radius, SignPalette.Board, 8);
    }

    private void DrawContents(in Canvas canvas, (float X, float Y, float Z) client, Vector2 center)
    {
        var (sin, cos) = MathF.SinCos(Race.ClientHeading);

        Vector2 ToRadar(float worldX, float worldZ)
            => RadarMap.ToRadar(worldX, worldZ, client.X, client.Z, sin, cos, center.X, center.Y, Size, Range);

        var middle = canvas.ToScreen(center.X, center.Y);

        if (!RadarPolygons.Draw(
            Race.MapPolygons,
            client.X,
            client.Z,
            sin,
            cos,
            middle.X,
            middle.Y,
            Size * canvas.Scale,
            Range,
            Road
        )
            && Race.Checkpoints.Count > 1)
        {
            var loop = new Vector2[Race.Checkpoints.Count];
            for (var i = 0; i < loop.Length; i++)
                loop[i] = ToRadar(Race.Checkpoints[i].X, Race.Checkpoints[i].Z);
            canvas.StrokePolygon(loop, SignPalette.Ink, 7);
            canvas.StrokePolygon(loop, Road, 4);
        }

        if (Race.TargetCheckpoint is { } target)
            Icon(canvas, Gate, ToRadar(target.X, target.Z), new Color(255, 198, 46));

        foreach (var marker in Race.Markers)
        {
            if (marker.Wasted || marker.IsClient || marker.Undead)
                continue;
            var at = ToRadar(marker.X, marker.Z);
            canvas.FillEllipse(at.X, at.Y, 7, 7, SignPalette.Ink);
            canvas.FillEllipse(
                at.X,
                at.Y,
                5,
                5,
                (marker.Team?.Color ?? marker.FirstColor) is { } paint ? (Color)paint : SignPalette.DamageDark
            );
        }

        // The client is always dead centre, nose up.
        Icon(canvas, Nose, center, Theme.TextPrimary);
    }

    private static void Icon(in Canvas canvas, Vector2[] shape, Vector2 at, Color fill)
    {
        Span<Vector2> points = stackalloc Vector2[shape.Length];
        for (var i = 0; i < shape.Length; i++)
            points[i] = shape[i] + at;
        canvas.StrokePolygon(points, SignPalette.Ink, 4);
        canvas.FillPolygon(points, fill);
    }

    private void DrawMeters(in Canvas canvas, float x, float y)
    {
        Arc(canvas, x, y, -1, Race.PowerFraction, SignPalette.PowerDark, SignPalette.PowerLight);
        Arc(canvas, x, y, 1, Race.DamageFraction, SignPalette.DamageDark, SignPalette.DamageLight);
        canvas.Text($"POWER {Percent(Race.PowerFraction)}", x + 130, y + 76, PowerLabel);
        canvas.Text($"DAMAGE {Percent(Race.DamageFraction)}", x + 116, y + 104, DamageLabel);
    }

    private static int Percent(float fraction) => (int)MathF.Round(Math.Clamp(fraction, 0, 1) * 100);

    private static void Arc(in Canvas canvas, float x, float y, int side, float fraction, Color dark, Color light)
    {
        Sector(canvas, 1, ArcInner - 4, ArcOuter + 4, 0.035f, SignPalette.Ink);
        Sector(canvas, 1, ArcInner, ArcOuter, 0, SignPalette.EmptyLight);
        fraction = Math.Clamp(fraction, 0, 1);

        if (fraction <= 0.005f)
            return;
        Sector(canvas, fraction, ArcInner, ArcOuter, 0, dark);
        Sector(canvas, fraction, ArcOuter - 6, ArcOuter, 0, light);

        void Sector(in Canvas canvas, float share, float inner, float outer, float overhang, Color color)
        {
            Span<Vector2> points = stackalloc Vector2[2 * (ArcSteps + 1)];

            for (var i = 0; i <= ArcSteps; i++)
            {
                var angle = ArcStart + overhang - (ArcSweep * share + 2 * overhang) * i / ArcSteps;
                var (sin, cos) = MathF.SinCos(angle);
                points[i] = new Vector2(x + side * outer * sin, y - outer * cos);
                points[^(i + 1)] = new Vector2(x + side * inner * sin, y - inner * cos);
            }

            canvas.FillPolygon(points, color);
        }
    }
}
