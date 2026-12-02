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
}
