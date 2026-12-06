namespace NFMWorld.Archive.Data;

public sealed class SavedAsset
{
    public const int MaxCategoryLength = 40;

    public int UserId { get; set; }
    public int AssetId { get; set; }
    public Asset Asset { get; set; } = null!;
    public string Category { get; set; } = "";
}
