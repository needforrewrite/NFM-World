using System.Globalization;
using System.Text;

namespace NFMWorld.Reactor.CodeEditing;

/// <summary>
/// Translates JavaScript regex sources, as Monarch grammars write them, into .NET syntax:
/// ASCII <c>\d</c>/<c>\w</c>, JavaScript's <c>\s</c> and <c>.</c>, literal braces and identity
/// escapes, <c>$</c> only at the very end, and named groups numbered in source order.
/// <c>\b</c> and <c>\B</c> keep .NET's Unicode word characters.
/// </summary>
internal static class JsRegex
{
    private const string Digit = "0-9";
    private const string Word = "0-9A-Za-z_";
    private const string Space = @"\t-\r \xA0\u1680\u2000-\u200A\u2028\u2029\u202F\u205F\u3000\uFEFF";

    // Complements, for use inside a class (.NET has no nested classes). U+212A is left out of
    // NotWord because case-insensitive matching would fold it onto 'k'.
    private const string NotDigit = @"\x00-/:-\uFFFF";
    private const string NotWord = @"\x00-/:-@\[-\^`{-\u2129\u212B-\uFFFF";
    private const string NotSpace =
        @"\x00-\x08\x0E-\x1F!-\x9F\xA1-\u167F\u1681-\u1FFF\u200B-\u2027\u202A-\u202E\u2030-\u205E\u2060-\u2FFF\u3001-\uFEFE\uFF00-\uFFFF";

    private const string Any = @"[\x00-\uFFFF]";

    /// <param name="dotAll">JavaScript's <c>s</c> flag: <c>.</c> matches any character.</param>
    /// <exception cref="FormatException">The pattern cannot be expressed in .NET.</exception>
    public static string Translate(string source, bool ignoreCase, bool dotAll = false)
    {
        var output = new StringBuilder(source.Length + 8);
        if (ignoreCase)
            output.Append("(?i)");
        Dictionary<string, int>? names = null;
        var i = 0;

        while (i < source.Length)
        {
            var c = source[i];

            switch (c)
            {
                case '\\':
                    i = TranslateEscape(source, i, output, ref names);

                    continue;
                case '[':
                    i = TranslateClass(source, i, output);

                    continue;
                case '.':
                    output.Append(dotAll ? Any : @"[^\n\r\u2028\u2029]");

                    break;
                case '$':
                    output.Append(@"\z");

                    break;
                case '{':
                    var length = QuantifierLength(source, i);

                    if (length > 0)
                    {
                        output.Append(source, i, length);
                        i += length;

                        continue;
                    }

                    output.Append(@"\{");

                    break;
                case '}':
                    output.Append(@"\}");

                    break;
                case '(':
                    output.Append('(');

                    // A named group becomes a plain one: .NET numbers named groups last.
                    if (NamedGroupEnd(source, i) is var end and > 0)
                    {
                        i = end;

                        continue;
                    }

                    break;
                default:

                    if (char.IsHighSurrogate(c) && i + 1 < source.Length && char.IsLowSurrogate(source[i + 1]))
                    {
                        output.Append("(?:").Append(c).Append(source[i + 1]).Append(')');
                        i += 2;

                        continue;
                    }

                    output.Append(c);

                    break;
            }

            i++;
        }

        return output.ToString();
    }

    /// <summary>For <c>(?&lt;name&gt;</c> at <paramref name="i"/>, the index after <c>&gt;</c>; else 0.</summary>
    private static int NamedGroupEnd(string source, int i)
    {
        if (i + 3 >= source.Length || source[i + 1] != '?' || source[i + 2] != '<' || source[i + 3] is '=' or '!')
            return 0;
        var close = source.IndexOf('>', i + 3);

        return close < 0 ? 0 : close + 1;
    }

    private static Dictionary<string, int> GroupNames(string source)
    {
        var names = new Dictionary<string, int>(StringComparer.Ordinal);
        var group = 0;
        var inClass = false;

        for (var i = 0; i < source.Length; i++)
        {
            switch (source[i])
            {
                case '\\':
                    i++;

                    break;
                case '[':
                    inClass = true;

                    break;
                case ']':
                    inClass = false;

                    break;
                case '(' when !inClass:
                    if (NamedGroupEnd(source, i) is var end and > 0)
                        names[source[(i + 3)..(end - 1)]] = ++group;
                    else if (i + 1 >= source.Length || source[i + 1] != '?')
                        group++;

                    break;
            }
        }

        return names;
    }

    /// <summary>The length of a quantifier <c>{n}</c>, <c>{n,}</c> or <c>{n,m}</c> at <paramref name="start"/>, or 0.</summary>
    private static int QuantifierLength(string source, int start)
    {
        var i = start + 1;

        bool Digits()
        {
            var from = i;
            while (i < source.Length && char.IsAsciiDigit(source[i]))
                i++;

            return i > from;
        }

        if (!Digits())
            return 0;

        if (i < source.Length && source[i] == ',')
        {
            i++;
            Digits();
        }

        return i < source.Length && source[i] == '}' ? i + 1 - start : 0;
    }

    /// <summary>Translates the escape at <paramref name="i"/> outside a class; returns the index after it.</summary>
    private static int TranslateEscape(string source, int i, StringBuilder output, ref Dictionary<string, int>? names)
    {
        if (i + 1 >= source.Length)
            throw new FormatException("\\ at end of pattern");
        var c = source[i + 1];
        var end = i + 2;

        switch (c)
        {
            case 'd' or 'w' or 's':
                output.Append('[').Append(c == 'd' ? Digit : c == 'w' ? Word : Space).Append(']');

                return end;
            case 'D' or 'W' or 'S':
                output.Append("[^").Append(c == 'D' ? Digit : c == 'W' ? Word : Space).Append(']');

                return end;
            case 'b' or 'B':
                output.Append('\\').Append(c);

                return end;
            case >= '1' and <= '9':
                while (end < source.Length && char.IsAsciiDigit(source[end]))
                    end++;
                output.Append(source, i, end - i);

                return end;
            case 'k' when end < source.Length && source[end] == '<':
                var close = source.IndexOf('>', end);
                names ??= GroupNames(source);

                if (close < 0 || !names.TryGetValue(source[(end + 1)..close], out var number))
                    throw new FormatException("invalid \\k<...> reference");
                output.Append("(?:\\").Append(number).Append(')');

                return close + 1;
            case 'p' or 'P' when end < source.Length && source[end] == '{':
                var brace = source.IndexOf('}', end);

                if (brace < 0)
                    throw new FormatException("unterminated \\p{");
                output.Append(source, i, brace + 1 - i);

                return brace + 1;
            default:
                var codePoint = ReadCharacterEscape(source, i, out end);

                if (codePoint > 0xFFFF)
                {
                    output.Append("(?:");
                    AppendUtf16(output, codePoint);
                    output.Append(')');
                }
                else
                {
                    AppendLiteral(output, (char)codePoint, @"\.+*?()|[]{}^$#");
                }

                return end;
        }
    }

    /// <summary>Reads an escape standing for one code point.</summary>
    private static int ReadCharacterEscape(string source, int i, out int end)
    {
        if (i + 1 >= source.Length)
            throw new FormatException("\\ at end of pattern");
        var c = source[i + 1];
        end = i + 2;

        switch (c)
        {
            case 't': return '\t';
            case 'n': return '\n';
            case 'r': return '\r';
            case 'f': return '\f';
            case 'v': return '\v';
            case '0' when end >= source.Length || !char.IsAsciiDigit(source[end]): return 0;
            case 'c' when end < source.Length && char.IsAsciiLetter(source[end]):

                return source[end++] % 32;
            case 'x' when TryHex(source, end, 2, out var x):
                end += 2;

                return x;
            case 'u' when end < source.Length && source[end] == '{':
                var close = source.IndexOf('}', end);

                if (close < 0)
                    throw new FormatException("unterminated \\u{");
                if (!int.TryParse(
                    source.AsSpan(end + 1, close - end - 1),
                    NumberStyles.AllowHexSpecifier,
                    CultureInfo.InvariantCulture,
                    out var codePoint
                )
                    || codePoint is < 0 or > 0x10FFFF)
                    throw new FormatException("invalid \\u{...} escape");
                end = close + 1;

                return codePoint;
            case 'u' when TryHex(source, end, 4, out var unit):
                end = i + 6;

                if (char.IsHighSurrogate((char)unit)
                    && end + 1 < source.Length
                    && source[end] == '\\'
                    && source[end + 1] == 'u'
                    && TryHex(source, end + 2, 4, out var low)
                    && char.IsLowSurrogate((char)low))
                {
                    end += 6;

                    return char.ConvertToUtf32((char)unit, (char)low);
                }

                return unit;
            default:

                // Identity escape.
                if (char.IsHighSurrogate(c) && end < source.Length && char.IsLowSurrogate(source[end]))
                    return char.ConvertToUtf32(c, source[end++]);

                return c;
        }
    }

    private static bool TryHex(string source, int start, int length, out int value)
    {
        value = 0;

        return start + length <= source.Length
               && int.TryParse(
                   source.AsSpan(start, length),
                   NumberStyles.AllowHexSpecifier,
                   CultureInfo.InvariantCulture,
                   out value
               );
    }

    private static void AppendUtf16(StringBuilder output, int codePoint)
    {
        codePoint -= 0x10000;
        output.Append((char)(0xD800 + (codePoint >> 10))).Append((char)(0xDC00 + (codePoint & 0x3FF)));
    }

    private static void AppendLiteral(StringBuilder output, char c, string meta)
    {
        if (meta.Contains(c))
            output.Append('\\').Append(c);
        else if (char.IsControl(c) || char.IsSurrogate(c) || (c != ' ' && char.IsWhiteSpace(c)))
            output.Append(@"\u").Append(((int)c).ToString("X4", CultureInfo.InvariantCulture));
        else
            output.Append(c);
    }

    /// <summary>A class member: one code point, or the ranges of a class escape.</summary>
    private readonly record struct ClassAtom(int CodePoint, string? Set);

    private static ClassAtom ReadClassAtom(string source, ref int i)
    {
        var c = source[i];

        if (c != '\\')
        {
            if (char.IsHighSurrogate(c) && i + 1 < source.Length && char.IsLowSurrogate(source[i + 1]))
            {
                i += 2;

                return new ClassAtom(char.ConvertToUtf32(c, source[i - 1]), null);
            }

            i++;

            return new ClassAtom(c, null);
        }

        var escape = i + 1 < source.Length ? source[i + 1] : '\0';
        var set = escape switch
        {
            'd' => Digit,
            'w' => Word,
            's' => Space,
            'D' => NotDigit,
            'W' => NotWord,
            'S' => NotSpace,
            _ => null,
        };

        if (set != null || escape == 'b')
        {
            i += 2;

            return new ClassAtom('\b', set);
        }

        var codePoint = ReadCharacterEscape(source, i, out var end);
        i = end;

        return new ClassAtom(codePoint, null);
    }

    /// <summary>Translates the class starting at <paramref name="i"/>; returns the index after its <c>]</c>.</summary>
    private static int TranslateClass(string source, int i, StringBuilder output)
    {
        var j = i + 1;
        var negated = j < source.Length && source[j] == '^';
        if (negated)
            j++;

        if (j < source.Length && source[j] == ']')
        {
            // `[]` matches nothing, `[^]` anything.
            output.Append(negated ? Any : "(?!)");

            return j + 1;
        }

        var body = new StringBuilder();
        List<int>? astral = null;

        void Add(ClassAtom atom)
        {
            if (atom.Set != null)
                body.Append(atom.Set);
            else if (atom.CodePoint > 0xFFFF)
                (astral ??= []).Add(atom.CodePoint);
            else
                AppendLiteral(body, (char)atom.CodePoint, @"\[]^-");
        }

        while (true)
        {
            if (j >= source.Length)
                throw new FormatException("unterminated character class");

            if (source[j] == ']')
                break;
            var first = ReadClassAtom(source, ref j);

            if (j + 1 >= source.Length || source[j] != '-' || source[j + 1] == ']')
            {
                Add(first);

                continue;
            }

            j++;
            var last = ReadClassAtom(source, ref j);

            if (first.Set != null || last.Set != null)
            {
                // A hyphen next to a class escape is a literal.
                Add(first);
                Add(new ClassAtom('-', null));
                Add(last);

                continue;
            }

            if (first.CodePoint > 0xFFFF || last.CodePoint > 0xFFFF)
                throw new FormatException("ranges beyond U+FFFF in a character class are not supported");
            if (first.CodePoint > last.CodePoint)
                throw new FormatException("range out of order in character class");
            Add(first);
            body.Append('-');
            Add(last);
        }

        if (astral == null)
        {
            output.Append(negated ? "[^" : "[").Append(body).Append(']');
        }
        else
        {
            if (negated)
                throw new FormatException("characters beyond U+FFFF in a negated class are not supported");
            output.Append("(?:");

            for (var k = 0; k < astral.Count; k++)
            {
                if (k > 0)
                    output.Append('|');
                AppendUtf16(output, astral[k]);
            }

            if (body.Length > 0)
                output.Append("|[").Append(body).Append(']');
            output.Append(')');
        }

        return j + 1;
    }
}
