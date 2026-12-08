namespace NFMWorld.Archive.Data;

public sealed class RaceAssetLease
{
    public Guid MatchKey { get; set; }
    public required string ContentHash { get; set; }
    public required string StoragePath { get; set; }
    public int? AssetId { get; set; }
    public string? StockGameId { get; set; }
    public long ExpiresAtUnixMs { get; set; }
    public bool Released { get; set; }
}
