using NFMWorld.Archive.Auth;
using NFMWorld.Archive.Data;

namespace NFMWorld.Archive;

/// <summary>The archive search box's filters: free text plus an <c>@creator</c> shorthand.</summary>
public static class AssetSearch
{
    /// <summary>
    /// Splits a leading <c>@name</c> off the search text. The shorthand wins over the dedicated
    /// author field, because it is what the search box actually shows.
    /// </summary>
    public static (string? Text, string? Author) Parse(string? query, string? author)
    {
        var text = string.IsNullOrWhiteSpace(query) ? null : query.Trim();
        author = string.IsNullOrWhiteSpace(author) ? null : author.Trim();

        if (text is { Length: > 1 } && text[0] == '@')
        {
            var name = text[1..].Trim();
            if (name.Length > 0)
                author = name;
            text = null;
        }

        return (text, author);
    }

    /// <summary>Only uploads owned by the live account with that folded username.</summary>
    public static IQueryable<Asset> AuthoredBy(this IQueryable<Asset> assets, string author)
    {
        var normalized = UsernamePolicy.Normalize(author.Trim());

        return assets.Where(asset => asset.Owner != null
                                     && asset.Owner.DeletedAt == null
                                     && asset.Owner.UsernameNormalized == normalized
        );
    }
}
