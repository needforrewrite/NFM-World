using System.Globalization;
using NFMWorldLibrary.Util;

namespace NFMWorldLibrary.Cosmetics;

/// <summary>Shows a single item on its own, before anyone owns it.</summary>
public static class CosmeticPreview
{
    /// <summary>
    /// Reads <c>kind;RRGGBB,RRGGBB;value</c>, which is how the archive's item form describes an unsaved
    /// item. Null when it is not one.
    /// </summary>
    public static CosmeticItem? Parse(string? text)
    {
        // The value comes last because a skin's name may hold any character.
        if (text is not { Length: > 0 and <= 512 }
            || text.Split(';', 3) is not [var kindName, var colorList, var value]
            || !Enum.TryParse<CosmeticKind>(kindName, out var kind)
            || !Enum.IsDefined(kind))
            return null;

        var parts = colorList.Split(',', StringSplitOptions.RemoveEmptyEntries);
        var colors = new int[parts.Length];

        for (var i = 0; i < parts.Length; i++)
            if (parts[i].Length != 6
                || !int.TryParse(parts[i], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out colors[i]))
                return null;

        return new CosmeticItem(0, "", kind, value, colors, false, ItemRarity.Common);
    }

    /// <summary>
    /// What <paramref name="item"/> looks like by itself, with finishes on every paint slot. Skins are
    /// a different body, so they are left to the caller.
    /// </summary>
    public static CarCosmetics Wear(CosmeticItem item)
    {
        var white = new Color3(255, 255, 255);

        Color3 Color(int index, Color3 fallback)
            => index < item.Colors.Length ? PackedColor.Unpack(item.Colors[index]) : fallback;

        CarFinish Gradient() => new()
        {
            Shape = FinishShape.FrontToBack,
            Start = item.Colors.Length > 2 ? Color(2, white) : null,
            Middle = Color(0, white),
            End = Color(1, white)
        };

        var worn = new CarCosmetics();

        switch (item.Kind)
        {
            case CosmeticKind.Pattern:
                Enum.TryParse<FinishPattern>(item.Value, out var pattern);
                Paint(new CarFinish { Pattern = pattern, PatternColor = Color(0, white) });

                break;
            case CosmeticKind.Coat:
                Enum.TryParse<PaintCoat>(item.Value, out var coat);
                Paint(new CarFinish { Coat = coat });

                break;
            case CosmeticKind.ThreeStopGradient:
                Paint(Gradient());

                break;
            case CosmeticKind.OutlineColor:
                worn.OutlineColor = Color(0, white);

                break;
            case CosmeticKind.OutlineGradient:
                worn.OutlineColor = white;
                worn.OutlineGradient = Gradient();

                break;
            case CosmeticKind.Stonecold:
                worn.Stonecold = true;

                break;
            case CosmeticKind.Trail:
                Enum.TryParse<TrailStyle>(item.Value, out var trail);
                worn.Trail = trail;
                worn.TrailColor = Color(0, worn.TrailColor);
                worn.TrailColor2 = Color(1, worn.TrailColor2);

                break;
            case CosmeticKind.SkidMarks:
                worn.SkidMarks = true;
                worn.SkidColor = Color(0, worn.SkidColor);

                break;
            case CosmeticKind.DustColor:
                worn.DustColor = Color(0, white);

                break;
            case CosmeticKind.Wasted:
                Enum.TryParse<WastedStyle>(item.Value, out var wasted);
                worn.Wasted = wasted;
                worn.WastedColor = Color(0, worn.WastedColor);

                break;
            case CosmeticKind.Wheel:
                worn.WheelAsset = item.Value;

                break;
        }

        return CarCosmetics.Normalize(worn);

        void Paint(CarFinish finish)
            => worn.Finishes = [.. Enumerable.Range(0, CarPaint.SlotCount).Select(_ => finish.Clone())];
    }
}
