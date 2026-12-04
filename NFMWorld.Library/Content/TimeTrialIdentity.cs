using NFMWorldLibrary.Rad;
using NFMWorldLibrary.Radpack;

namespace NFMWorldLibrary.Content;

/// <summary>
/// The content hash a saved time trial pins for its stage and car.
/// </summary>
/// <remarks>
/// A recording made on archive content names it by its canonical <c>archive/&lt;sha256&gt;</c>
/// reference, and that hash is the exact bytes the archive stores. Repackaging the parsed stage
/// first produces a different, stock-only hash, so an online stage's replay would never find the
/// upload it ran on.
/// </remarks>
public static class TimeTrialIdentity
{
    /// <summary>
    /// Resolves an asset identity to its content hash. <paramref name="canonicalPackage"/> is
    /// used only for local stock content, whose hash is that of the package the game would build.
    /// </summary>
    public static string? Resolve(string? reference, Func<byte[]>? canonicalPackage)
    {
        if (ContentHashes.TryResolve(reference, out var hash))
            return hash;

        return canonicalPackage is null ? null : ContentHashes.Of(canonicalPackage());
    }

    /// <summary>
    /// Whether a leaderboard row is the player's own upload of the run they already hold locally.
    /// The uploader sends the exact recording it saved as the best, so offering both would race the
    /// same ghost twice.
    /// </summary>
    public static bool IsOwnBestUpload(string? accountName, int localTicks, string? username, int ticks)
        => localTicks > 0
           && ticks == localTicks
           && !string.IsNullOrEmpty(accountName)
           && string.Equals(accountName, username, StringComparison.OrdinalIgnoreCase);

    public static string? ResolveCar(string reference, Rad3d? recorded, StockPackage? stock)
    {
        var recordedHash = Resolve(
            reference,
            recorded is null
                ? null : () => StockCatalog.PackageModel(AssetKind.Car, reference, recorded)
        );

        if (recorded is null
            || stock is null
            || stock.Kind != AssetKind.Car
            || stock.Id != reference
            || recordedHash == stock.Hash
            || ContentHashes.TryResolve(reference, out _))
            return recordedHash;

        if (RadpackSerializer.Deserialize(stock.Bytes) is not RadpackRad3d { Rad: var original }
            || recorded.Polys.Length != original.Polys.Length
            || recorded.Wheels.Length != original.Wheels.Length)
            return recordedHash;

        // Body color and wheel artwork are cosmetic. Keep the recorded geometry, wheel fitment
        // and physics data in the comparison so an edited car cannot inherit a stock identity.
        var body = recorded.Polys.Select((poly, i) => poly with { Color = original.Polys[i].Color }).ToArray();
        var wheels = recorded.Wheels.Select((wheel, i) => wheel with
        {
            Polys = original.Wheels[i].Polys,
            Rims = original.Wheels[i].Rims
        }).ToArray();
        var withoutAppearance = new Rad3d(
            original.Colors.ToArray(),
            recorded.Stats,
            wheels,
            original.Rims,
            recorded.Boxes,
            body,
            recorded.CastsShadow,
            recorded.Atp,
            recorded.FileName,
            recorded.CollisionMesh,
            recorded.CollisionHull,
            recorded.AtLines?.ToArray(),
            recorded.RechargedStats
        );
        var normalizedHash = ContentHashes.Of(StockCatalog.PackageModel(AssetKind.Car, reference, withoutAppearance));

        return normalizedHash == stock.Hash ? stock.Hash : recordedHash;
    }
}
