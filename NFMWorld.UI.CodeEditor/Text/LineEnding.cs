namespace NFMWorld.Reactor.CodeEditing;

/// <summary>A model's end-of-line sequence. Text is stored with <c>\n</c>; this applies on export.</summary>
public enum LineEnding
{
    Lf,
    Crlf,
}

public static class LineEndings
{
    public static string AsString(this LineEnding lineEnding) => lineEnding == LineEnding.Crlf ? "\r\n" : "\n";

    /// <summary>
    /// Monaco's rule: CRLF when more than half of the line breaks contain a <c>\r</c>, else LF;
    /// <paramref name="fallback"/> when the text has no line breaks.
    /// </summary>
    public static LineEnding Detect(string text, LineEnding fallback)
    {
        int cr = 0, lf = 0, crlf = 0;

        for (var i = 0; i < text.Length; i++)
        {
            switch (text[i])
            {
                case '\r' when i + 1 < text.Length && text[i + 1] == '\n':
                    crlf++;
                    i++;

                    break;
                case '\r':
                    cr++;

                    break;
                case '\n':
                    lf++;

                    break;
            }
        }

        var total = cr + lf + crlf;

        if (total == 0)
            return fallback;

        return 2 * (cr + crlf) > total ? LineEnding.Crlf : LineEnding.Lf;
    }

    /// <summary>Replaces <c>\r\n</c> and lone <c>\r</c> with <c>\n</c>. Returns the same string when there is no <c>\r</c>.</summary>
    public static string Normalize(string text) =>
        text.Contains('\r') ? text.Replace("\r\n", "\n").Replace('\r', '\n') : text;
}
