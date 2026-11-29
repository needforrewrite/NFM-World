namespace NFMWorld.Archive.Data;

/// <summary>
/// Rules shared by the list endpoints and the admin pages, so the two surfaces cannot drift the
/// way the two upload surfaces once did.
/// </summary>
public static class AssetListRules
{
    public const int MaxNameLength = 80;

    /// <summary>A fresh immutable reference. Never derived from the name, which may change.</summary>
    public static string NewPublicId() => Guid.NewGuid().ToString("N");

    /// <summary>Trims and bounds the name; null when it is empty or too long.</summary>
    public static string? NormalizeName(string? name)
    {
        var trimmed = name?.Trim();

        return string.IsNullOrEmpty(trimmed) || trimmed.Length > MaxNameLength ? null : trimmed;
    }

    /// <summary>Trims the description; over-long text is refused rather than truncated.</summary>
    public static bool TryNormalizeDescription(string? description, out string? normalized)
    {
        normalized = string.IsNullOrWhiteSpace(description) ? null : description.Trim();

        return normalized is null || normalized.Length <= AssetUpload.MaxDescriptionLength;
    }

    /// <summary>Parses a list's kind filter; empty or "any" means a mixed list.</summary>
    public static bool TryParseKind(string? text, out AssetType? kind)
    {
        kind = null;

        if (string.IsNullOrWhiteSpace(text) || text.Equals("any", StringComparison.OrdinalIgnoreCase))

            return true;

        if (!Enum.TryParse<AssetType>(text.Trim(), true, out var parsed) || !Enum.IsDefined(parsed))

            return false;

        kind = parsed;

        return true;
    }
}
