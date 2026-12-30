using System.Globalization;
using System.Text;

namespace NFMWorld.UI.Components;

internal readonly record struct EmojiSegment(string Text, bool IsEmoji, bool IsSmilie = false);

/// Splits chat text into plain runs and emoji grapheme clusters, and derives the Twemoji
/// asset names for a cluster. Twemoji names are the code points in lowercase hex without
/// padding, joined with '-'; a trailing U+FE0F is dropped, but some sequences keep a
/// mid-sequence U+FE0F (2764-fe0f-200d-1f525) while others drop it (1f441-200d-1f5e8),
/// so both spellings are offered, trailing-fe0f-stripped first.
internal static class EmojiSegmenter
{
    private static readonly Dictionary<char, string[]> SmiliesByFirstChar = BuildSmilieIndex();

    public static IReadOnlyList<EmojiSegment> Segment(string text)
    {
        if (string.IsNullOrEmpty(text))
            return [];

        var segments = new List<EmojiSegment>();
        var i = 0;

        while (i < text.Length)
        {
            var smilieLength = MatchSmilie(text, i);

            if (smilieLength > 0)
            {
                segments.Add(new EmojiSegment(text.Substring(i, smilieLength), true, true));
                i += smilieLength;

                continue;
            }

            var end = i + 1;
            while (end < text.Length && MatchSmilie(text, end) == 0)
                end++;

            segments.AddRange(SegmentPlain(text.Substring(i, end - i)));
            i = end;
        }

        return segments;
    }

    private static List<EmojiSegment> SegmentPlain(string text)
    {
        var clusters = new List<string>();
        var enumerator = StringInfo.GetTextElementEnumerator(text);

        while (enumerator.MoveNext())
        {
            var element = (string)enumerator.Current;
            if (clusters.Count > 0 && ShouldMerge(clusters[^1], element))
                clusters[^1] += element;
            else
                clusters.Add(element);
        }

        var segments = new List<EmojiSegment>();

        foreach (var cluster in clusters)
        {
            if (IsEmojiCandidate(cluster))
                segments.Add(new EmojiSegment(cluster, true));
            else if (segments.Count > 0 && !segments[^1].IsEmoji)
                segments[^1] = new EmojiSegment(segments[^1].Text + cluster, false);
            else
                segments.Add(new EmojiSegment(cluster, false));
        }

        return segments;
    }

    private static Dictionary<char, string[]> BuildSmilieIndex()
    {
        var byFirst = new Dictionary<char, List<string>>();

        foreach (var code in SmilieData.CodeToFile.Keys)
        {
            if (!byFirst.TryGetValue(code[0], out var list))
                byFirst[code[0]] = list = [];
            list.Add(code);
        }

        var result = new Dictionary<char, string[]>();

        foreach (var (first, codes) in byFirst)
        {
            codes.Sort((a, b) => b.Length.CompareTo(a.Length));
            result[first] = codes.ToArray();
        }

        return result;
    }

    /// Length of the smilie code starting at i, or 0. Codes match only at word
    /// boundaries, so ":)" inside "a:)b" and "xd" inside "boxd" stay text.
    private static int MatchSmilie(string text, int i)
    {
        if (!SmiliesByFirstChar.TryGetValue(text[i], out var codes))
            return 0;
        if (i > 0 && char.IsLetterOrDigit(text[i - 1]))
            return 0;

        foreach (var code in codes)
        {
            if (code.Length > text.Length - i)
                continue;
            if (!text.AsSpan(i, code.Length).SequenceEqual(code))
                continue;
            var after = i + code.Length;

            if (after < text.Length && char.IsLetterOrDigit(text[after]))
                continue;

            return code.Length;
        }

        return 0;
    }

    public static IReadOnlyList<string> Keys(string emoji)
    {
        var values = Values(emoji);
        var keys = new List<string>();

        var trailing = values.ToList();
        while (trailing.Count > 0 && trailing[^1] == 0xFE0F)
            trailing.RemoveAt(trailing.Count - 1);

        for (var i = trailing.Count - 2; i >= 0; i--)
        {
            if (trailing[i] == 0xFE0F && trailing[i + 1] == 0x20E3)
                trailing.RemoveAt(i);
        }

        AddKey(trailing);
        AddKey(values.Where(v => v != 0xFE0F).ToList());

        return keys;

        void AddKey(List<int> codePoints)
        {
            var key = string.Join("-", codePoints.Select(v => v.ToString("x", CultureInfo.InvariantCulture)));
            if (key.Length > 0 && !keys.Contains(key))
                keys.Add(key);
        }
    }

    private static bool ShouldMerge(string previous, string next)
    {
        var prev = Values(previous);
        var nextValues = Values(next);

        if (prev.Count == 0 || nextValues.Count == 0)
            return false;

        if (IsJoiner(nextValues[0]) || prev[^1] == 0x200D)
            return true;

        return IsRegionalIndicator(prev[^1])
               && IsRegionalIndicator(nextValues[0])
               && prev.Count(v => IsRegionalIndicator(v)) == 1;
    }

    private static bool IsEmojiCandidate(string cluster)
    {
        var values = Values(cluster);

        if (values.Count == 0)
            return false;
        if (values.Any(IsJoiner))
            return true;

        return values[0] >= 0x1F000 || IsBmpEmoji(values[0]);
    }

    private static bool IsJoiner(int v)
        => v is 0x200D or 0xFE0F or 0x20E3
           || (v >= 0x1F3FB && v <= 0x1F3FF)
           || (v >= 0xE0020 && v <= 0xE007F);

    private static bool IsRegionalIndicator(int v) => v >= 0x1F1E6 && v <= 0x1F1FF;

    private static bool IsBmpEmoji(int v)
        => v is 0x203C or 0x2049 or 0x2122 or 0x2139 or 0x2328 or 0x23CF or 0x24C2 or 0x25B6 or 0x25C0 or 0x2B50 or 0x2B55 or 0x3030 or 0x303D or 0x3297 or 0x3299
           || (v >= 0x2194 && v <= 0x2199)
           || (v >= 0x21A9 && v <= 0x21AA)
           || (v >= 0x231A && v <= 0x231B)
           || (v >= 0x23E9 && v <= 0x23F3)
           || (v >= 0x23F8 && v <= 0x23FA)
           || (v >= 0x25AA && v <= 0x25AB)
           || (v >= 0x25FB && v <= 0x25FE)
           || (v >= 0x2600 && v <= 0x27BF)
           || (v >= 0x2934 && v <= 0x2935)
           || (v >= 0x2B05 && v <= 0x2B07)
           || (v >= 0x2B1B && v <= 0x2B1C);

    private static List<int> Values(string s)
    {
        var values = new List<int>();
        foreach (var rune in s.EnumerateRunes())
            values.Add(rune.Value);

        return values;
    }
}
