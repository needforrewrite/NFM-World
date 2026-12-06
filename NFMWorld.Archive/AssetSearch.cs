using NFMWorld.Archive.Auth;
using NFMWorld.Archive.Data;
using NFMWorldLibrary.Content;
using Microsoft.EntityFrameworkCore;

namespace NFMWorld.Archive;

/// <summary>The archive search box's filters: free text plus an <c>@creator</c> shorthand.</summary>
public static class AssetSearch
{
    public static IQueryable<Asset> Filter(this IQueryable<Asset> assets, string? query, string? author)
    {
        if (!string.IsNullOrWhiteSpace(author))
            assets = assets.AuthoredBy(author);

        if (string.IsNullOrWhiteSpace(query))
            return assets;

        var namePattern = "%" + Sql.LikeEscape(query.Trim()) + "%";
        var tagPattern = "%" + Sql.LikeEscape(AssetTags.SearchText(query.Trim())) + "%";

        return assets.Where(asset => EF.Functions.Like(asset.Name, namePattern, "\\")
                                     || EF.Functions.Like(asset.TagsSearch!, tagPattern, "\\")
        );
    }

    /// <summary>
    /// Splits a leading <c>@name</c> off the search text. The shorthand wins over the dedicated
    /// author field, because it is what the search box actually shows.
    /// </summary>
    public static (string? Text, string? Author) Parse(string? query, string? author)
    {
        var text = string.IsNullOrWhiteSpace(query) ? null : query.Trim();
        author = string.IsNullOrWhiteSpace(author) ? null : author.Trim();

        return ArchiveUsername.FromSearchQuery(text) is { } creator ? (null, creator) : (text, author);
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
