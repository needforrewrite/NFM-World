using NFMWorldLibrary.Rad;

namespace NFMWorld;

/// <summary>Outline colour and Line.fx blink payload for a polygon's outline.</summary>
internal static class BlinkOutline
{
    /// <summary>Shader payload: x seconds lit, y seconds dark, z phase, w second lit. Zero disables blinking.</summary>
    public static Vector4 Pack(Rad3dPoly poly)
        => poly.Blink ? new Vector4(poly.BlinkOn, poly.BlinkOff, poly.BlinkPhase, poly.BlinkOn2) : default;

    public static float PackSecondOff(Rad3dPoly poly)
        => poly.Blink ? poly.BlinkOff2 : 0f;

    public static Color ResolveColor(Rad3dPoly poly, byte coloredAlpha)
    {
        if (poly.Blink)
            return poly.Color;

        var color = poly.LineType switch
        {
            LineType.Colored or LineType.Charged or LineType.BrightColored => poly.Color,
            _ => Color.Black
        };

        if (poly.LineType == LineType.Colored)
            color.A = coloredAlpha;

        return color;
    }
}
