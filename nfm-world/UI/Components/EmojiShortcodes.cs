using System.Text;

namespace NFMWorld.UI.Components;

/// Discord-style :shortcode: (and ::shortcode::) becomes the unicode emoji it names,
/// using the gemoji alias table in EmojiShortcodeData. Unknown codes and ordinary
/// colons (times, URLs) pass through untouched. Applied when a chat message is sent;
/// the receiver renders the result through EmojiText like any other emoji.
internal static class EmojiShortcodes
{
    public static string Convert(string text)
    {
        if (!text.Contains(':'))
            return text;

        var result = new StringBuilder(text.Length);
        var i = 0;

        while (i < text.Length)
        {
            if (text[i] != ':')
            {
                result.Append(text[i]);
                i++;

                continue;
            }

            var doubleColon = i + 1 < text.Length && text[i + 1] == ':';
            var start = i + (doubleColon ? 2 : 1);
            var end = start;
            while (end < text.Length && IsAliasChar(text[end]))
                end++;

            var closeLength = doubleColon ? 2 : 1;

            if (end - start is > 0 and < 33
                && end + closeLength <= text.Length
                && text.AsSpan(end, closeLength).SequenceEqual(doubleColon ? "::" : ":")
                && !SmilieData.CodeToFile.ContainsKey(text.AsSpan(i, end + closeLength - i).ToString())
                && Lookup(text[start..end]) is { } emoji)
            {
                result.Append(emoji);
                i = end + closeLength;

                continue;
            }

            result.Append(text[i]);
            i++;
        }

        return result.ToString();
    }

    private static string? Lookup(string alias)
        => EmojiShortcodeData.Map.TryGetValue(alias, out var emoji)
            ? emoji
            : EmojiShortcodeData.Map.TryGetValue(alias.ToLowerInvariant(), out emoji) ? emoji : null;

    private static bool IsAliasChar(char c)
        => c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '_' or '-' or '+';
}
