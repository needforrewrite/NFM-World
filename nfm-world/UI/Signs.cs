using System.Numerics;
using NFMWorld.DriverInterface.DriverInterface;
using NFMWorld.Reactor;
using NFMWorld.Reactor.Sx;

namespace NFMWorld.UI;

/// <summary>Lettering and signboards of the World look, for nodes that paint themselves.</summary>
internal static class Signs
{
    // Two triangles per checker cell; the UI draws on one thread.
    private static Vector2[] _points = [];
    private static Color[] _colors = [];

    /// <summary>Adventure lettering, with an ink outline when <paramref name="outline"/> is above zero.</summary>
    public static TextStyles Label(
        float size,
        Color? color = null,
        float outline = 0,
        TextHorizontalAlignment align = TextHorizontalAlignment.Left
    ) => Sx.TextStyles(
        fontFamily: FontFamily.Adventure,
        fontStyle: FontStyle.Bold,
        fontSize: size,
        foregroundColor: color ?? Theme.TextPrimary,
        strokeColor: outline > 0 ? SignPalette.Ink : null,
        strokeWidth: outline,
        horizontalAlignment: align
    );

    /// <summary>Large lettering in the logo's two blues.</summary>
    public static TextStyles Title(float size, TextHorizontalAlignment align = TextHorizontalAlignment.Left)
        => Sx.TextStyles(
            fontFamily: FontFamily.Adventure,
            fontStyle: FontStyle.Bold,
            fontSize: size,
            foregroundColor: SignPalette.LogoLight,
            lowerColor: SignPalette.LogoDark,
            strokeColor: SignPalette.LogoInk,
            strokeWidth: size * 0.07f,
            horizontalAlignment: align
        );

    /// <summary>A board with one top corner cut: the right one, or the left one for a board on the right edge.</summary>
    public static void Board(
        this in Canvas canvas,
        float x,
        float y,
        float width,
        float height,
        Color top,
        Color bottom,
        bool cutLeft = false,
        float outline = 2.5f
    ) => canvas.CutBox(
        x,
        y,
        width,
        height,
        bottom,
        top,
        cutLeft ? 10 : 0,
        cutLeft ? 0 : 10,
        outline,
        SignPalette.Ink
    );

    /// <summary>A two-row checkered bar in an ink frame, filled from the left.</summary>
    public static void Meter(
        this in Canvas canvas,
        float x,
        float y,
        int columns,
        float cell,
        float fraction,
        Color dark,
        Color light
    )
    {
        canvas.FillRect(x - 3, y - 3, columns * cell + 6, 2 * cell + 6, SignPalette.Ink);
        canvas.Checker(x, y, columns, 2, cell, 1, SignPalette.EmptyLight, SignPalette.EmptyDark);
        canvas.Checker(x, y, columns, 2, cell, fraction, dark, light);
    }

    public static void Checker(
        this in Canvas canvas,
        float x,
        float y,
        int columns,
        int rows,
        float cell,
        float fraction,
        Color first,
        Color second
    )
    {
        var filled = Math.Clamp(fraction, 0, 1) * columns;
        var count = (int)MathF.Ceiling(filled) * rows * 6;

        if (count == 0)
            return;

        if (_points.Length < count)
        {
            _points = new Vector2[count];
            _colors = new Color[count];
        }

        var n = 0;

        for (var i = 0; i < filled; i++)

        for (var j = 0; j < rows; j++)
        {
            // Whole pixels, because triangles have no soft edge to hide a seam.
            var from = Round(canvas.ToScreen(x + i * cell, y + j * cell));
            var to = Round(canvas.ToScreen(x + MathF.Min(i + 1, filled) * cell, y + (j + 1) * cell));
            _colors.AsSpan(n, 6).Fill(((i + j) & 1) == 0 ? first : second);
            _points[n++] = from;
            _points[n++] = new Vector2(to.X, from.Y);
            _points[n++] = to;
            _points[n++] = from;
            _points[n++] = to;
            _points[n++] = new Vector2(from.X, to.Y);
        }

        TheGraphics.G.FillTriangles(_points.AsSpan(0, n), _colors.AsSpan(0, n));
    }

    private static Vector2 Round(Vector2 point) => new(MathF.Round(point.X), MathF.Round(point.Y));
}
