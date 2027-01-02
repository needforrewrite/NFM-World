using NFMWorldLibrary;
using NFMWorldLibrary.Content;
using NFMWorldLibrary.Cosmetics;
using NFMWorldLibrary.Radpack;
using NFMWorldLibrary.Util;

namespace NFMWorld.Gameplay;

/// <summary>Best-effort download of the archive skin assets cars are about to be drawn with.</summary>
internal static class SkinPrefetch
{
    public static bool IsMissing(IEnumerable<CarCosmetics?> cosmetics)
        => cosmetics.Any(c => c?.Skin is { } skin && CarSkins.IsArchiveSkin(skin) && !ContentCache.IsPrepared(skin));

    /// <summary>Never throws except on cancellation; a car whose skin fails keeps its own.</summary>
    public static async Task PrepareAsync(IEnumerable<CarCosmetics?> cosmetics, CancellationToken ct = default)
    {
        if (ContentCache.Root is null)
            return;

        try
        {
            var missing = cosmetics
                .Select(c => c?.Skin)
                .OfType<string>()
                .Where(skin => CarSkins.IsArchiveSkin(skin))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Where(id => !ContentCache.IsPrepared(id))
                .ToArray();

            foreach (var id in missing)
            {
                var result = await ContentCache.PrepareAsync(GarageController.ContentClient, id, AssetKind.Skin, ct);
                if (!result.Ok)
                    Logging.Warning($"Could not download skin '{id}': {result.Error}");
            }
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            Logging.Warning($"Could not download skins: {ex.Message}");
        }
    }

    /// <summary>The archive skin id inside a <c>carId|skin</c> item value, or null for a bundled skin.</summary>
    public static string? ArchiveSkinOf(CosmeticItem item)
        => item.Kind == CosmeticKind.Skin
           && item.Value.Split('|', 2) is [_, var skin]
           && CarSkins.IsArchiveSkin(skin)
            ? skin
            : null;
}
