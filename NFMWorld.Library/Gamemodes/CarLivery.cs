using NFMWorldLibrary.Util;

namespace NFMWorldLibrary.Gamemodes;

/// <summary>Paints a car in one colour, over whatever its owner chose in the garage.</summary>
internal static class CarLivery
{
    private static readonly Color3 White = new(255, 255, 255);

    public static Color3?[] Paint(Color3 color) => [color, White, color, White];

    /// <summary>Keeps the owner's wheels, trail and wreck effect, in the livery's colour.</summary>
    public static CarCosmetics Cosmetics(CarCosmetics? own, Color3 color)
    {
        var result = CarCosmetics.Normalize(own);
        result.Finishes = null;
        result.Skin = null;
        result.Stonecold = false;
        result.OutlineColor = Shade(color);
        result.OutlineGradient = null;
        result.TrailColor = result.TrailColor2 = color;
        result.SkidColor = color;
        result.WastedColor = color;
        result.DustColor = null;

        return result;
    }

    /// <summary>Marks a car that everybody should notice, such as the one carrying a bomb.</summary>
    public static CarCosmetics Highlight(CarCosmetics cosmetics, Color3 color)
    {
        var result = CarCosmetics.Normalize(cosmetics);
        result.Stonecold = false;
        result.OutlineColor = color;
        result.OutlineGradient = null;
        result.Trail = TrailStyle.Lightning;
        result.TrailColor = color;
        result.TrailColor2 = White;
        result.Wasted = WastedStyle.Explosion;

        return result;
    }

    private static Color3 Shade(Color3 color)
        => new((short)(color.R * 0.35f), (short)(color.G * 0.35f), (short)(color.B * 0.35f));
}
