using NFMWorldLibrary;
using NFMWorldLibrary.Content;
using NFMWorldLibrary.Radpack;
using NFMWorldLibrary.Util;

namespace NFMWorld.Gameplay;

/// <summary>Best-effort download of the wheel assets cars are about to be drawn with.</summary>
internal static class WheelPrefetch
{
    public static bool IsMissing(IEnumerable<CarCosmetics?> cosmetics)
        => cosmetics.Any(c => c?.WheelAsset is { } id && !ContentCache.IsPrepared(id));

    /// <summary>Never throws except on cancellation; a car whose wheels fail keeps its own.</summary>
    public static async Task PrepareAsync(IEnumerable<CarCosmetics?> cosmetics, CancellationToken ct = default)
    {
        try
        {
            var missing = cosmetics
                .Select(c => c?.WheelAsset)
                .OfType<string>()
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Where(id => !ContentCache.IsPrepared(id))
                .ToArray();

            foreach (var id in missing)
            {
                var result = await ContentCache.PrepareAsync(GarageController.ContentClient, id, AssetKind.Wheel, ct);
                if (!result.Ok)
                    Logging.Warning($"Could not download wheel '{id}': {result.Error}");
            }
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            Logging.Warning($"Could not download wheels: {ex.Message}");
        }
    }
}
