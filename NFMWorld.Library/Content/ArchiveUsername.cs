using System.Text;

namespace NFMWorldLibrary.Content;

public static class ArchiveUsername
{
    public static string? FromSearchQuery(string? query)
    {
        var text = query?.Trim();

        return text is { Length: > 1 } && text[0] == '@' ? text[1..].Trim() : null;
    }

    public static string Normalize(string username)
    {
        var normalized = username.Normalize(NormalizationForm.FormKC);
        var builder = new StringBuilder(normalized.Length);
        foreach (var character in normalized)
            builder.Append(char.ToLowerInvariant(character));

        return builder.ToString();
    }

    public static bool Matches(string? username, string normalizedUsername)
        => username is not null && Normalize(username) == normalizedUsername;
}
