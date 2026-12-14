using System.Globalization;
using System.Runtime.InteropServices;

namespace NFMWorldLibrary.Util;

public static class BracketParser
{
    private static ReadOnlySpan<char> GetLineSlice(ReadOnlySpan<char> line)
    {
        var closingParen = line.IndexOf(')');

        return line[(line.IndexOf('(') + 1)..(closingParen != -1 ? closingParen : line.Length)];
    }

    public static T GetNumber<T>(ReadOnlySpan<char> line)
        where T : ISpanParsable<T>
    {
        return T.Parse(GetLineSlice(line), CultureInfo.InvariantCulture);
    }

    public static Span<T> GetNumbers<T>(ReadOnlySpan<char> line, Span<T> n)
        where T : ISpanParsable<T>
    {
        // Logging.Info(line);
        var lineSlice = GetLineSlice(line);

        var i = 0;

        foreach (var range in lineSlice.Split(','))
        {
            if (i >= n.Length)
                break;
            // Logging.Info($"{i},{lineSlice[range]}");
            n[i] = T.Parse(lineSlice[range], CultureInfo.InvariantCulture);
            i++;
        }

        return n[..i];
    }

    public static Span<short> GetShorts(ReadOnlySpan<char> line, Span<short> n)
    {
        // Logging.Info(line);
        var lineSlice = GetLineSlice(line);

        var i = 0;

        foreach (var range in lineSlice.Split(','))
        {
            if (i >= n.Length)
                break;
            // Logging.Info($"{i},{lineSlice[range]}");
            n[i] = (short)int.Parse(lineSlice[range], CultureInfo.InvariantCulture);
            i++;
        }

        return n[..i];
    }

    public static Color3 GetColor(ReadOnlySpan<char> line)
    {
        var rgb = GetColorNumbers(line, stackalloc int[3]);

        return new Color3((short)rgb[0], (short)rgb[1], (short)rgb[2]);
    }

    public static Span<int> GetColorNumbers(ReadOnlySpan<char> line, Span<int> numbers)
    {
        var arguments = GetLineSlice(line);
        var i = 0;

        foreach (var range in arguments.Split(','))
        {
            if (i >= numbers.Length)
                break;

            var argument = arguments[range];

            if (i < 3)
            {
                if (!TryParseColorChannel(argument, out var channel))
                    throw new FormatException($"Invalid RGB channel '{argument.ToString()}'.");

                numbers[i] = channel;
            }
            else
            {
                numbers[i] = int.Parse(argument, CultureInfo.InvariantCulture);
            }

            i++;
        }

        return numbers[..i];
    }

    public static bool TryParseColorChannel(ReadOnlySpan<char> value, out short channel)
    {
        var digits = value.Trim();
        var negative = digits.StartsWith("-");
        if (negative || digits.StartsWith("+"))
            digits = digits[1..];

        channel = 0;

        foreach (var digit in digits)
        {
            if (digit is < '0' or > '9')
            {
                channel = 0;

                return false;
            }

            channel = (short)Math.Min(channel * 10 + digit - '0', 255);
        }

        if (negative)
            channel = 0;

        return !digits.IsEmpty;
    }

    public static string GetString(ReadOnlySpan<char> line)
    {
        return new string(GetLineSlice(line));
    }

    public static Span<string> GetStrings(ReadOnlySpan<char> line, int? n = null)
    {
        var lineSlice = GetLineSlice(line);

        var strings = new List<string>(n ?? 3);
        var i = 0;

        foreach (var range in lineSlice.Split(','))
        {
            if (i >= n)
                break;
            strings.Add(new string(lineSlice[range]));
            i++;
        }

        if (strings.Capacity == strings.Count)
        {
            return CollectionsMarshal.AsSpan(strings);
        }

        return strings.ToArray();
    }

    public static void Deconstruct<T>(this ReadOnlySpan<T> items, out T t0, out T t1, out T t2)
    {
        t0 = items[0];
        t1 = items[1];
        t2 = items[2];
    }

    public static void Deconstruct<T>(this ReadOnlySpan<T> items, out T t, out ReadOnlySpan<T> rest)
    {
        t = items[0];
        rest = items[1..];
    }
}
