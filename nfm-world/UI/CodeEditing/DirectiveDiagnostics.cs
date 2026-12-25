namespace NFMWorld.Reactor.CodeEditing;

/// <summary>Finds stage and <c>.rad</c> directives the loader would reject.</summary>
public static class DirectiveDiagnostics
{
    public static IReadOnlyList<Marker> Analyze(Rope rope, DirectiveCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(rope);
        ArgumentNullException.ThrowIfNull(catalog);

        var markers = new List<Marker>();
        var stage = catalog.Scope == DirectiveScope.Stage;
        var openPolys = new List<(int Row, int Length)>();
        var row = 0;

        rope.ForEachLine(
            new OffsetRange(0, rope.Length),
            (_, text) =>
            {
                var currentRow = row++;
                var line = text.Trim();

                if (stage)
                {
                    if (line.StartsWith("ds:", StringComparison.Ordinal))
                        line = line[3..];
                    if (line.StartsWith('?'))
                        line = line[1..];
                }

                if (line.Length == 0 || line.StartsWith("//", StringComparison.Ordinal))
                    return true;

                if (!stage)
                {
                    if (line.StartsWith("<p>", StringComparison.Ordinal)
                        || line.StartsWith("[p]", StringComparison.Ordinal))
                    {
                        openPolys.Add((currentRow, text.Length));
                    }
                    else if (line.StartsWith("</p>", StringComparison.Ordinal)
                             || line.StartsWith("[/p]", StringComparison.Ordinal))
                    {
                        if (openPolys.Count > 0)
                            openPolys.RemoveAt(openPolys.Count - 1);
                        else
                            markers.Add(Warning(currentRow, text.Length, "unexpected </p>"));
                    }
                }

                if (!DirectiveCatalog.IsNameStart(line[0], catalog.Scope))
                    return true;
                var nameEnd = 1;
                while (nameEnd < line.Length && DirectiveCatalog.IsNameChar(line[nameEnd], catalog.Scope))
                    nameEnd++;

                if (nameEnd >= line.Length || line[nameEnd] != '(')
                    return true;

                var name = line[..nameEnd];
                var close = line.IndexOf(')', nameEnd + 1);
                var body = close >= 0 ? line[(nameEnd + 1)..close] : line[(nameEnd + 1)..];
                var args = DirectiveCatalog.SplitArguments(body);

                if (!catalog.TryGet(name, out var directive))
                {
                    markers.Add(Warning(currentRow, text.Length, $"unknown directive '{name}'"));

                    return true;
                }

                if (directive.ValidateArguments(args) is { } error)
                    markers.Add(Error(currentRow, text.Length, error));

                return true;
            }
        );

        foreach (var (openRow, length) in openPolys)
            markers.Add(Error(openRow, length, "unclosed <p>"));

        return markers;
    }

    private static Marker Error(int row, int length, string message) => new()
    {
        Severity = MarkerSeverity.Error,
        Message = message,
        Range = LineRange(row, length),
    };

    private static Marker Warning(int row, int length, string message) => new()
    {
        Severity = MarkerSeverity.Warning,
        Message = message,
        Range = LineRange(row, length),
    };

    private static TextRange LineRange(int row, int length) =>
        new(new TextPosition(row, 0), new TextPosition(row, Math.Max(length, 1)));
}
