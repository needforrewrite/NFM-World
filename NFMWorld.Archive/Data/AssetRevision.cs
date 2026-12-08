namespace NFMWorld.Archive.Data;

public sealed class AssetRevision
{
    public required string ContentHash { get; set; }
    public int AssetId { get; set; }
    public Asset Asset { get; set; } = null!;
}
