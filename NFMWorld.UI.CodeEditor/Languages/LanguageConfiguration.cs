using System.Text.Json;
using System.Text.RegularExpressions;

namespace NFMWorld.Reactor.CodeEditing;

/// <summary>Per-language editing rules in VS Code's <c>language-configuration.json</c> format.</summary>
public sealed class LanguageConfiguration
{
    public Comments Comments { get; init; } = new();

    /// <summary>Open/close pairs used for bracket matching and indentation.</summary>
    public IReadOnlyList<(string Open, string Close)> Brackets { get; init; } = [];
    public IReadOnlyList<AutoClosingPair> AutoClosingPairs { get; init; } = [];

    /// <summary>Characters before which auto-closing happens.</summary>
    public string? AutoCloseBefore { get; init; }
    public IReadOnlyList<SurroundingPair> SurroundingPairs { get; init; } = [];
    public Pattern? WordPattern { get; init; }
    public IndentationRules? IndentationRules { get; init; }
    public IReadOnlyList<OnEnterRule> OnEnterRules { get; init; } = [];
    public Folding? Folding { get; init; }

    /// <summary>Parses a <c>language-configuration.json</c>; comments and trailing commas are allowed.</summary>
    /// <exception cref="JsonException">The text is not JSON or a known key has the wrong shape.</exception>
    public static LanguageConfiguration FromJson(string json)
    {
        using var document = JsonDocument.Parse(json, new JsonDocumentOptions
        {
            CommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
        });

        try
        {
            return Read(document.RootElement);
        }
        catch (Exception e) when (e is InvalidOperationException or KeyNotFoundException or FormatException)
        {
            throw new JsonException($"invalid language configuration: {e.Message}", e);
        }
    }

    private static LanguageConfiguration Read(JsonElement root) => new()
    {
        Comments = Optional(root, "comments") is { } comments
            ? new Comments(
                OptionalString(comments, "lineComment"),
                Optional(comments, "blockComment") is { } block ? Pair(block) : null
            )
            : new Comments(),
        Brackets = List(root, "brackets", Pair),
        AutoClosingPairs = List(root, "autoClosingPairs", ReadAutoClosingPair),
        AutoCloseBefore = OptionalString(root, "autoCloseBefore"),
        SurroundingPairs = List(root, "surroundingPairs", ReadSurroundingPair),
        WordPattern = OptionalPattern(root, "wordPattern"),
        IndentationRules = Optional(root, "indentationRules") is { } rules
            ? new IndentationRules(
                ReadPattern(rules.GetProperty("increaseIndentPattern")),
                ReadPattern(rules.GetProperty("decreaseIndentPattern")),
                OptionalPattern(rules, "indentNextLinePattern"),
                OptionalPattern(rules, "unIndentedLinePattern")
            )
            : null,
        OnEnterRules = List(root, "onEnterRules", ReadOnEnterRule),
        Folding = Optional(root, "folding") is { } folding
            ? new Folding(
                Optional(folding, "offSide")?.GetBoolean() ?? false,
                Optional(folding, "markers") is { } markers
                    ? new FoldingMarkers(
                        ReadPattern(markers.GetProperty("start")),
                        ReadPattern(markers.GetProperty("end"))
                    )
                    : null
            )
            : null,
    };

    private static JsonElement? Optional(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null ? value : null;

    private static string String(JsonElement element) =>
        element.GetString() ?? throw new JsonException("expected a string");

    private static string? OptionalString(JsonElement element, string name) => Optional(element, name)?.GetString();

    private static T[] List<T>(JsonElement element, string name, Func<JsonElement, T> read)
    {
        if (!element.TryGetProperty(name, out var array))
            return [];
        var items = new T[array.GetArrayLength()];
        var i = 0;
        foreach (var item in array.EnumerateArray())
            items[i++] = read(item);

        return items;
    }

    private static (string Open, string Close) Pair(JsonElement element)
    {
        if (element.GetArrayLength() != 2)
            throw new JsonException("expected an [open, close] pair");

        return (String(element[0]), String(element[1]));
    }

    private static AutoClosingPair ReadAutoClosingPair(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Array)
        {
            var (open, close) = Pair(element);

            return new AutoClosingPair(open, close);
        }

        return new AutoClosingPair(
            String(element.GetProperty("open")),
            String(element.GetProperty("close")),
            List(element, "notIn", static value => String(value) switch
            {
                "string" => CodeEditing.NotIn.String,
                "comment" => CodeEditing.NotIn.Comment,
                "regex" => CodeEditing.NotIn.Regex,
                _ => CodeEditing.NotIn.Other,
            })
        );
    }

    private static SurroundingPair ReadSurroundingPair(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Array)
        {
            var (open, close) = Pair(element);

            return new SurroundingPair(open, close);
        }

        return new SurroundingPair(String(element.GetProperty("open")), String(element.GetProperty("close")));
    }

    private static Pattern? OptionalPattern(JsonElement element, string name) =>
        Optional(element, name) is { } value ? ReadPattern(value) : null;

    private static Pattern ReadPattern(JsonElement element) => element.ValueKind == JsonValueKind.String
        ? new Pattern(String(element))
        : new Pattern(String(element.GetProperty("pattern")), OptionalString(element, "flags") ?? "");

    private static OnEnterRule ReadOnEnterRule(JsonElement element)
    {
        var action = element.GetProperty("action");
        var indent = String(action.GetProperty("indent")) switch
        {
            "none" => IndentAction.None,
            "indent" => IndentAction.Indent,
            "indentOutdent" => IndentAction.IndentOutdent,
            "outdent" => IndentAction.Outdent,
            var other => throw new JsonException($"unknown indent action '{other}'"),
        };

        return new OnEnterRule(
            ReadPattern(element.GetProperty("beforeText")),
            new EnterAction(indent, OptionalString(action, "appendText"), Optional(action, "removeText")?.GetInt32()),
            OptionalPattern(element, "afterText"),
            OptionalPattern(element, "previousLineText")
        );
    }
}

public sealed record Comments(string? LineComment = null, (string Open, string Close)? BlockComment = null);

/// <summary>Where an auto-closing pair is not inserted.</summary>
public enum NotIn
{
    String,
    Comment,
    Regex,
    Other,
}

public sealed record AutoClosingPair(string Open, string Close, IReadOnlyList<NotIn> NotIn)
{
    public AutoClosingPair(string open, string close) : this(open, close, [])
    {
    }
}

public sealed record SurroundingPair(string Open, string Close);

/// <summary>A regex, with the JavaScript flags <c>i</c>, <c>m</c> and <c>s</c> honoured.</summary>
public sealed class Pattern
{
    public Pattern(string source, string flags = "")
    {
        Source = source;
        Flags = flags;
        var options = RegexOptions.CultureInvariant;
        if (flags.Contains('i'))
            options |= RegexOptions.IgnoreCase;
        if (flags.Contains('m'))
            options |= RegexOptions.Multiline;
        if (flags.Contains('s'))
            options |= RegexOptions.Singleline;

        try
        {
            Regex = new Regex(source, options);
        }
        catch (ArgumentException)
        {
            // Kept, but never matches.
        }
    }

    public string Source { get; }
    public string Flags { get; }

    /// <summary>Null when the pattern does not compile.</summary>
    public Regex? Regex { get; }

    public bool IsMatch(string text) => Regex?.IsMatch(text) ?? false;
}

public sealed record IndentationRules(
    Pattern IncreaseIndentPattern,
    Pattern DecreaseIndentPattern,
    Pattern? IndentNextLinePattern = null,
    Pattern? UnIndentedLinePattern = null);

/// <summary>What Enter does to indentation.</summary>
public enum IndentAction
{
    None,
    Indent,
    IndentOutdent,
    Outdent,
}

public sealed record EnterAction(IndentAction Indent, string? AppendText = null, int? RemoveText = null);

public sealed record OnEnterRule(
    Pattern BeforeText,
    EnterAction Action,
    Pattern? AfterText = null,
    Pattern? PreviousLineText = null);

public sealed record Folding(bool OffSide = false, FoldingMarkers? Markers = null);

public sealed record FoldingMarkers(Pattern Start, Pattern End);
