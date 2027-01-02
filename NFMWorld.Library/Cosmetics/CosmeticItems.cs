using System.Text.Json.Serialization;
using NFMWorldLibrary.Radpack;
using NFMWorldLibrary.Util;

namespace NFMWorldLibrary.Cosmetics;

/// <summary>What an item unlocks. Stored by name, so members may be reordered but not renamed.</summary>
public enum CosmeticKind
{
    Pattern,
    Coat,
    ThreeStopGradient,
    OutlineColor,
    OutlineGradient,
    Stonecold,
    Trail,
    SkidMarks,
    DustColor,
    Wasted,
    Wheel,
    Skin
}

public enum ItemRarity
{
    Common,
    Uncommon,
    Rare,
    UltraRare
}

/// <summary>
/// An item as its owner sees it. <see cref="Value"/> depends on the kind: a <see cref="FinishPattern"/>,
/// <see cref="PaintCoat"/>, <see cref="TrailStyle"/> or <see cref="WastedStyle"/> name, a canonical
/// <c>archive/&lt;sha256&gt;</c> wheel id, <c>carId|skinName</c> for a skin, and empty otherwise.
/// <see cref="Colors"/> are the locked colours, in the order the kind uses them: pattern ink; middle and
/// end stop and an optional
/// first stop (three-stop gradients only); outline; trail and second trail; skid; dust; wreck effect.
/// </summary>
public sealed record CosmeticItem(
    int Id,
    string Name,
    CosmeticKind Kind,
    string Value,
    int[] Colors,
    bool Dyeable,
    ItemRarity Rarity
)
{
    public RarityInfo? Tier { get; init; }
}

public sealed record RarityInfo(string Name, int Color, int SortOrder);

/// <summary><c>GET /inventory</c>.</summary>
public sealed record InventoryResponse(
    CosmeticItem[] Items,
    int MadnessPoints,
    bool Supporter,
    string SupporterCode,
    OwnedItemInfo[]? Owned = null,
    DuplicateDrop? LastDuplicate = null
);

/// <summary>The latest drop that was already owned, and the Madness Points it turned into.</summary>
public sealed record DuplicateDrop(CosmeticItem Item, int Points);

/// <summary>How an owned item was obtained, and whether its owner has yet to see it.</summary>
/// <param name="Achievement">Set for the reward of an achievement; older archives leave it out.</param>
public sealed record OwnedItemInfo(int Id, string From, bool New, AchievementInfo? Achievement = null);

/// <param name="Goal">What it takes, in words.</param>
public sealed record AchievementInfo(string Name, string Goal);

/// <summary>Body of <c>POST /inventory/seen</c>.</summary>
public sealed record SeenItemsRequest(int[] Ids);

public sealed record AchievementEntry(
    CosmeticItem Item,
    string Name,
    string Goal,
    long Progress,
    long Threshold,
    bool Owned,
    DateTimeOffset? UnlockedAt = null
);

/// <summary><c>GET /inventory/achievements</c>.</summary>
public sealed record AchievementsResponse(AchievementEntry[] Entries);

/// <param name="Donator">Comes with supporting the game and cannot be bought.</param>
public sealed record ShopEntry(CosmeticItem Item, int Price, bool Owned, bool Donator = false);

/// <summary><c>GET /inventory/shop</c>.</summary>
public sealed record ShopResponse(ShopEntry[] Entries, int MadnessPoints);

/// <summary>
/// <c>GET /inventory/account/{id}</c>, for trusted servers only, and <c>GET /inventory/catalog</c>, every item, for staff.
/// </summary>
public sealed record EntitlementsResponse(CosmeticItem[] Items);

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    PropertyNameCaseInsensitive = true,
    UseStringEnumConverter = true
)]
[JsonSerializable(typeof(InventoryResponse))]
[JsonSerializable(typeof(ShopResponse))]
[JsonSerializable(typeof(SeenItemsRequest))]
[JsonSerializable(typeof(AchievementsResponse))]
[JsonSerializable(typeof(EntitlementsResponse))]
public partial class InventoryJsonContext : JsonSerializerContext;

public static class PackedColor
{
    public static int Pack(Color3 color)
        => (Math.Clamp((int)color.R, 0, 255) << 16)
           | (Math.Clamp((int)color.G, 0, 255) << 8)
           | Math.Clamp((int)color.B, 0, 255);

    public static Color3 Unpack(int color)
        => new((short)((color >> 16) & 255), (short)((color >> 8) & 255), (short)(color & 255));
}

/// <summary>
/// The one rule for what a set of items lets a car wear. Free for everyone: paint colours, two-stop
/// gradients, black outlines, standard and shiny paint, the ribbon trail and stock fire. Everything
/// else needs an item; without <see cref="CosmeticItem.Dyeable"/> its colours are the item's.
/// </summary>
public static class CosmeticEntitlements
{
    public static CarCosmetics Restrict(CarCosmetics? requested, string carId, IReadOnlyList<CosmeticItem> owned)
    {
        var result = CarCosmetics.Normalize(requested);

        if (result.Finishes is { } finishes)
        {
            for (var i = 0; i < finishes.Length; i++)
            {
                if (finishes[i] is not { } finish)
                    continue;

                if (finish.Coat is not (PaintCoat.Standard or PaintCoat.Shiny)
                    && Find(owned, CosmeticKind.Coat, finish.Coat.ToString()) is null)
                    finish.Coat = PaintCoat.Standard;

                if (finish.Pattern != FinishPattern.None)
                {
                    var item = Find(owned, CosmeticKind.Pattern, finish.Pattern.ToString(), finish.PatternColor);
                    if (item is null)
                        finish.Pattern = FinishPattern.None;
                    else
                        finish.PatternColor = Color(item, 0, finish.PatternColor);
                }

                if (finish.Middle is { } middle)
                {
                    var item = finish.Start is { } start
                        ? Find(owned, CosmeticKind.ThreeStopGradient, "", middle, finish.End, start)
                        : Find(owned, CosmeticKind.ThreeStopGradient, "", middle, finish.End);
                    finish.Middle = item is null ? null : Color(item, 0, middle);
                    if (item is not null)
                        finish.End = Color(item, 1, finish.End);

                    if (item is not { Dyeable: true })
                        finish.Start = item is { Colors.Length: > 2 } ? PackedColor.Unpack(item.Colors[2]) : null;
                }
            }
        }

        if (result.Stonecold && Find(owned, CosmeticKind.Stonecold, "") is null)
            result.Stonecold = false;

        if (result.OutlineColor is { } outline)
        {
            var item = Find(owned, CosmeticKind.OutlineColor, "", outline);
            result.OutlineColor = item is null ? null : Color(item, 0, outline);
        }

        if (result.OutlineColor is null)
            result.OutlineGradient = null;
        else if (result.OutlineGradient is { } gradient)
        {
            var item = Find(owned, CosmeticKind.OutlineGradient, "");

            if (item is null)
                result.OutlineGradient = null;
            else
            {
                gradient.Middle = gradient.Middle is { } middle ? Color(item, 0, middle) : null;
                gradient.End = Color(item, 1, gradient.End);
            }
        }

        if (result.Trail is not (TrailStyle.None or TrailStyle.Ribbon))
        {
            var item = Find(owned, CosmeticKind.Trail, result.Trail.ToString(), result.TrailColor, result.TrailColor2);

            if (item is null)
                result.Trail = TrailStyle.None;
            else
            {
                result.TrailColor = Color(item, 0, result.TrailColor);
                result.TrailColor2 = Color(item, 1, result.TrailColor2);
            }
        }

        if (result.SkidMarks)
        {
            var item = Find(owned, CosmeticKind.SkidMarks, "", result.SkidColor);
            if (item is null)
                result.SkidMarks = false;
            else
                result.SkidColor = Color(item, 0, result.SkidColor);
        }

        if (result.DustColor is { } dust)
        {
            var item = Find(owned, CosmeticKind.DustColor, "", dust);
            result.DustColor = item is null ? null : Color(item, 0, dust);
        }

        if (result.Wasted != WastedStyle.Fire)
        {
            var item = Find(owned, CosmeticKind.Wasted, result.Wasted.ToString(), result.WastedColor);
            if (item is null)
                result.Wasted = WastedStyle.Fire;
            else
                result.WastedColor = Color(item, 0, result.WastedColor);
        }

        if (result.WheelAsset is { } wheel && Find(owned, CosmeticKind.Wheel, wheel) is null)
            result.WheelAsset = null;

        if (result.Skin is { } skin && Find(owned, CosmeticKind.Skin, SkinValue(carId, skin)) is null)
            result.Skin = null;

        return result;
    }

    public static string SkinValue(string carId, string skin)
        => carId.ToLowerInvariant()
           + "|"
           + (RadpackReader.IsArchiveId(skin) ? RadpackReader.Identity(skin) : skin);

    /// <summary>A dyeable item wins, then one whose colours already match, then the first of the style.</summary>
    private static CosmeticItem? Find(
        IReadOnlyList<CosmeticItem> owned,
        CosmeticKind kind,
        string value,
        params ReadOnlySpan<Color3> wanted
    )
    {
        CosmeticItem? first = null;
        CosmeticItem? matching = null;

        foreach (var item in owned)
        {
            if (item.Kind != kind || !string.Equals(item.Value, value, StringComparison.Ordinal))
                continue;

            if (item.Dyeable)
                return item;

            first ??= item;

            var matches = item.Colors.Length > 0 && item.Colors.Length == wanted.Length;
            for (var i = 0; matches && i < wanted.Length; i++)
                matches = item.Colors[i] == PackedColor.Pack(wanted[i]);

            if (matches)
                matching ??= item;
        }

        return matching ?? first;
    }

    private static Color3 Color(CosmeticItem item, int index, Color3 wanted)
        => item.Dyeable || index >= item.Colors.Length ? wanted : PackedColor.Unpack(item.Colors[index]);
}
