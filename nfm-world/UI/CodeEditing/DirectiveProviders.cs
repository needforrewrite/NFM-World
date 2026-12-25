using static NFMWorld.Reactor.CodeEditing.DirectiveLine;

namespace NFMWorld.Reactor.CodeEditing;

/// <summary>Suggests directive names at line start and part ids in placement directives.</summary>
public sealed class DirectiveCompletionProvider(
    DirectiveCatalog catalog,
    Func<IEnumerable<string>> partIds) : ICompletionProvider
{
    public CompletionList ProvideCompletions(ProviderContext context, TextPosition position, CompletionTrigger trigger)
    {
        var list = new CompletionList();

        if (position.Row < 0 || position.Row >= context.Rope.LineCount)
            return list;

        var line = context.Rope.Line(position.Row);
        var column = Math.Clamp(position.Column, 0, line.Length);
        var prefix = line[..column];

        if (TryPartIds(position.Row, prefix, list))
            return list;

        if (!TryDirectivePrefix(prefix, out var wordStart, out var typed))
            return list;

        foreach (var directive in catalog.Directives)
        {
            if (typed.Length > 0 && !directive.Name.StartsWith(typed, StringComparison.OrdinalIgnoreCase))
                continue;
            list.Items.Add(new CompletionItem(directive.Name, CompletionItemKind.Keyword)
            {
                Detail = directive.Signature,
                Documentation = directive.Summary,
                InsertText = directive.Parameters.Count == 0 ? directive.Name : directive.Name + "(",
                Range = new TextRange(new TextPosition(position.Row, wordStart), new TextPosition(position.Row, column)),
            });
        }

        return list;
    }

    private bool TryPartIds(int row, string prefix, CompletionList list)
    {
        if (catalog.Scope != DirectiveScope.Stage)
            return false;
        if (!TryReadDirectiveStart(prefix, catalog.Scope, out var name, out _, out var nameEnd))
            return false;
        if (name is not ("set" or "fset" or "chk" or "fchk" or "fix" or "model"))
            return false;

        var rest = prefix[(nameEnd + 1)..];

        if (rest.Contains(',') || rest.Contains(')'))
            return false;
        var lead = 0;
        while (lead < rest.Length && char.IsWhiteSpace(rest[lead]))
            lead++;
        var start = nameEnd + 1 + lead;

        if (start > prefix.Length)
            return false;
        var typed = prefix[start..];

        if (typed.Any(char.IsWhiteSpace))
            return false;

        foreach (var id in partIds())
        {
            if (typed.Length > 0 && !id.StartsWith(typed, StringComparison.OrdinalIgnoreCase))
                continue;
            list.Items.Add(new CompletionItem(id, CompletionItemKind.Value)
            {
                Detail = "part id",
                InsertText = id,
                FilterText = id,
                Range = new TextRange(new TextPosition(row, start), new TextPosition(row, prefix.Length)),
            });
        }

        return true;
    }

    private bool TryDirectivePrefix(string prefix, out int wordStart, out string typed)
    {
        wordStart = 0;
        typed = "";
        var i = 0;
        while (i < prefix.Length && char.IsWhiteSpace(prefix[i]))
            i++;

        if (catalog.Scope == DirectiveScope.Stage)
        {
            if (i + 3 <= prefix.Length && string.CompareOrdinal(prefix, i, "ds:", 0, 3) == 0)
            {
                i += 3;
                while (i < prefix.Length && char.IsWhiteSpace(prefix[i]))
                    i++;
            }
            else if (i < prefix.Length && prefix[i] == '?')
            {
                i++;
                while (i < prefix.Length && char.IsWhiteSpace(prefix[i]))
                    i++;
            }
        }

        wordStart = i;
        var end = i;
        while (end < prefix.Length && DirectiveCatalog.IsNameChar(prefix[end], catalog.Scope))
            end++;

        if (end != prefix.Length)
            return false;
        typed = prefix[i..];

        return true;
    }
}

/// <summary>Shows a directive's signature and summary when hovering its name.</summary>
public sealed class DirectiveHoverProvider(DirectiveCatalog catalog) : IHoverProvider
{
    public Hover? ProvideHover(ProviderContext context, TextPosition position)
    {
        if (position.Row < 0 || position.Row >= context.Rope.LineCount)
            return null;
        var line = context.Rope.Line(position.Row);

        if (!TryReadDirectiveStart(line, catalog.Scope, out var name, out var nameStart, out var nameEnd))
            return null;
        var column = Math.Clamp(position.Column, 0, line.Length);

        if (column < nameStart || column > nameEnd)
            return null;
        if (!catalog.TryGet(name, out var directive))
            return null;

        var text = $"`{directive.Signature}`\n\n{directive.Summary}";

        if (directive.Alternatives.Count > 0)
        {
            var alternatives = string.Join(
                ", ",
                directive.Alternatives.Select(form => $"`{form.FormatSignature(directive.Name)}`")
            );
            text += $"\n\nAlso: {alternatives}";
        }

        return new Hover(
            [new MarkdownString(text)],
            new TextRange(new TextPosition(position.Row, nameStart), new TextPosition(position.Row, nameEnd))
        );
    }
}

/// <summary>Shows a directive's parameters while typing its arguments.</summary>
public sealed class DirectiveSignatureHelpProvider(DirectiveCatalog catalog) : ISignatureHelpProvider
{
    public IReadOnlyList<char> TriggerCharacters => ['(', ','];
    public IReadOnlyList<char> RetriggerCharacters => [];

    public SignatureHelp? ProvideSignatureHelp(
        ProviderContext context,
        TextPosition position,
        SignatureHelpTrigger trigger
    )
    {
        if (position.Row < 0 || position.Row >= context.Rope.LineCount)
            return null;
        var line = context.Rope.Line(position.Row);
        var column = Math.Clamp(position.Column, 0, line.Length);

        if (column == 0)
            return null;
        var prefix = line[..column];

        if (!TryReadDirectiveStart(prefix, catalog.Scope, out var name, out _, out var nameEnd))
            return null;
        if (column <= nameEnd)
            return null;
        var close = line.IndexOf(')', nameEnd + 1);

        if (close >= 0 && column > close)
            return null;
        if (!catalog.TryGet(name, out var directive))
            return null;

        var active = 0;

        for (var i = nameEnd + 1; i < column && i < line.Length; i++)
        {
            if (line[i] == ',')
                active++;
        }

        var signatures = new List<SignatureInformation>();

        foreach (var form in directive.Forms)
        {
            var label = form.FormatSignature(directive.Name);
            var parameters = new List<ParameterInformation>();

            if (form.Literal is null)
            {
                var searchFrom = directive.Name.Length + 1;

                foreach (var parameter in form.Parameters)
                {
                    var display = parameter.Display();
                    var index = label.IndexOf(display, searchFrom, StringComparison.Ordinal);
                    OffsetRange? range = index >= 0 ? new OffsetRange(index, index + display.Length) : null;
                    parameters.Add(new ParameterInformation(display, range));
                    if (index >= 0)
                        searchFrom = index + display.Length;
                }
            }

            signatures.Add(
                new SignatureInformation(
                    label,
                    parameters,
                    (MarkdownString)(form.Summary ?? directive.Summary)
                )
            );
        }

        var count = signatures.Count > 0 ? signatures[0].Parameters.Count : 0;
        var activeParameter = count > 0 ? Math.Min(active, count - 1) : 0;

        return new SignatureHelp(signatures, 0, activeParameter);
    }
}

internal static class DirectiveLine
{
    /// <summary>Reads a directive at the start of a line (after indent and stage ds:/? prefixes).</summary>
    public static bool TryReadDirectiveStart(
        string line,
        DirectiveScope scope,
        out string name,
        out int nameStart,
        out int nameEnd
    )
    {
        name = "";
        nameStart = 0;
        nameEnd = 0;
        var i = 0;
        while (i < line.Length && char.IsWhiteSpace(line[i]))
            i++;

        if (scope == DirectiveScope.Stage)
        {
            if (i + 3 <= line.Length && string.CompareOrdinal(line, i, "ds:", 0, 3) == 0)
            {
                i += 3;
                while (i < line.Length && char.IsWhiteSpace(line[i]))
                    i++;
            }
            else if (i < line.Length && line[i] == '?')
            {
                i++;
                while (i < line.Length && char.IsWhiteSpace(line[i]))
                    i++;
            }
        }

        if (i >= line.Length || !DirectiveCatalog.IsNameStart(line[i], scope))
            return false;
        nameStart = i;
        i++;
        while (i < line.Length && DirectiveCatalog.IsNameChar(line[i], scope))
            i++;
        nameEnd = i;

        if (i >= line.Length || line[i] != '(')
            return false;
        name = line[nameStart..nameEnd];

        return true;
    }
}
