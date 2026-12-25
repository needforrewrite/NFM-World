using System.Text.Json;
using System.Text.Json.Nodes;

namespace NFMWorld.Reactor.CodeEditing;

/// <summary>An invalid grammar, or a tokenizer error at runtime. The message starts with the language id.</summary>
public sealed class MonarchException(string message) : Exception(message);

/// <summary>A token: from <see cref="Start"/> (UTF-16 column) to the next one.</summary>
/// <param name="Type">Interned token type with the grammar's <c>tokenPostfix</c>, or <c>""</c> for no style.</param>
/// <param name="Language">The grammar's language id, or an embedded language's.</param>
public readonly record struct MonarchToken(int Start, string Type, string Language);

/// <summary>A line's tokens and the state for the next line. Empty lines may have no tokens.</summary>
public readonly record struct MonarchLineTokens(IReadOnlyList<MonarchToken> Tokens, MonarchState EndState);

internal sealed record EmbeddedLanguageData(string LanguageId, MonarchState? State);

/// <summary>
/// The tokenizer state between lines: the state stack and, inside an embedded language, that
/// language's state. Equal states tokenize the rest of a document the same.
/// </summary>
public sealed class MonarchState : IEquatable<MonarchState>
{
    internal MonarchState(string[] states, EmbeddedLanguageData? embedded)
    {
        States = states;
        Embedded = embedded;
    }

    internal string[] States { get; }
    internal EmbeddedLanguageData? Embedded { get; }
    internal string Top => States.Length > 0 ? States[^1] : "";

    /// <summary>The state stack, bottom (the start state) first.</summary>
    public IReadOnlyList<string> Stack => States;

    public string? EmbeddedLanguage => Embedded?.LanguageId;

    public bool Equals(MonarchState? other) =>
        ReferenceEquals(this, other)
        || (other is not null && States.AsSpan().SequenceEqual(other.States) && Equals(Embedded, other.Embedded));

    public override bool Equals(object? obj) => Equals(obj as MonarchState);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        foreach (var state in States)
            hash.Add(state);
        hash.Add(Embedded);

        return hash.ToHashCode();
    }

    public static bool operator ==(MonarchState? left, MonarchState? right) => Equals(left, right);
    public static bool operator !=(MonarchState? left, MonarchState? right) => !Equals(left, right);
}

/// <summary>Finds the languages <c>nextEmbedded</c> names.</summary>
public interface IEmbeddedLanguages
{
    /// <summary>The id of the language called <paramref name="name"/>, or null if there's none.</summary>
    string? LanguageId(string name);

    MonarchTokenizer? Tokenizer(string languageId);
}

/// <summary>
/// Monaco's Monarch tokenizer: a compiled <c>IMonarchLanguage</c> grammar, with regexes as
/// JavaScript source strings. Tokenizes a line at a time from the previous line's state.
/// </summary>
public sealed class MonarchTokenizer
{
    public const int DefaultMaxTokenizationLineLength = 20_000;

    private readonly Dictionary<string, string> _types = new(StringComparer.Ordinal);
    private readonly Dictionary<(string, string), string> _bracketTypes = new();

    /// <summary>Receives grammar <c>log</c> actions and runtime errors.</summary>
    public static Action<string>? Log { get; set; }

    /// <param name="languageId">Also the default <c>tokenPostfix</c>.</param>
    /// <param name="grammar">The grammar object.</param>
    /// <exception cref="MonarchException">The grammar is invalid.</exception>
    public MonarchTokenizer(
        string languageId,
        JsonElement grammar,
        int maxTokenizationLineLength = DefaultMaxTokenizationLineLength
    )
    {
        Lexer = MonarchCompiler.Compile(languageId, grammar);
        MaxTokenizationLineLength = maxTokenizationLineLength;
        InitialState = new MonarchState([Lexer.Start], null);
    }

    /// <summary>A grammar as JSON text; comments and trailing commas are allowed.</summary>
    /// <exception cref="JsonException">The text is not JSON.</exception>
    public MonarchTokenizer(
        string languageId,
        string grammarJson,
        int maxTokenizationLineLength = DefaultMaxTokenizationLineLength
    )
        : this(languageId, Parse(grammarJson), maxTokenizationLineLength)
    {
    }

    /// <summary>A grammar built in code from <see cref="JsonObject"/> and <see cref="JsonArray"/>.</summary>
    public MonarchTokenizer(
        string languageId,
        JsonObject grammar,
        int maxTokenizationLineLength = DefaultMaxTokenizationLineLength
    )
        : this(languageId, Parse(grammar.ToJsonString()), maxTokenizationLineLength)
    {
    }

    private static JsonElement Parse(string json)
    {
        using var document = JsonDocument.Parse(json, new JsonDocumentOptions
        {
            CommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
        });

        return document.RootElement.Clone();
    }

    internal MonarchLexer Lexer { get; }

    public string LanguageId => Lexer.LanguageId;

    public bool UsesEmbeddedLanguages => Lexer.UsesEmbedded;

    /// <summary>Lines this long or longer get one <c>""</c> token and keep their state.</summary>
    public int MaxTokenizationLineLength { get; }

    /// <summary>The state of the first line.</summary>
    public MonarchState InitialState { get; }

    /// <summary>
    /// Tokenizes <paramref name="line"/> (without its line break). A grammar error gives the whole
    /// line one <c>""</c> token and keeps the state; it is sent to <see cref="Log"/>.
    /// </summary>
    /// <param name="hasEol">Whether a line break follows, for <c>includeLF</c>.</param>
    /// <param name="embedded">Defaults to <see cref="LanguageRegistry.Embedded"/>.</param>
    public MonarchLineTokens Tokenize(
        string line,
        MonarchState state,
        bool hasEol = true,
        IEmbeddedLanguages? embedded = null
    )
    {
        try
        {
            return TryTokenize(line, state, hasEol, embedded);
        }
        catch (MonarchException e)
        {
            Log?.Invoke(e.Message);

            return NullTokens(state);
        }
    }

    /// <summary>Like <see cref="Tokenize"/>, but throws grammar errors.</summary>
    /// <exception cref="MonarchException"/>
    public MonarchLineTokens TryTokenize(
        string line,
        MonarchState state,
        bool hasEol = true,
        IEmbeddedLanguages? embedded = null
    )
    {
        if (line.Length >= MaxTokenizationLineLength)
            return NullTokens(state);
        var collector = new MonarchCollector();
        var run = new MonarchRun(this, embedded ?? LanguageRegistry.Embedded, collector);
        var endState = run.Tokenize(line, hasEol, state);

        return new MonarchLineTokens(collector.Tokens, endState);
    }

    /// <summary>Tokenizes every line of <paramref name="text"/> from the initial state.</summary>
    public IReadOnlyList<IReadOnlyList<MonarchToken>> TokenizeText(string text, IEmbeddedLanguages? embedded = null)
    {
        var lines = new List<IReadOnlyList<MonarchToken>>();
        var state = InitialState;

        foreach (var line in text.ReplaceLineEndings("\n").Split('\n'))
        {
            var result = Tokenize(line, state, true, embedded);
            state = result.EndState;
            lines.Add(result.Tokens);
        }

        return lines;
    }

    private MonarchLineTokens NullTokens(MonarchState state) =>
        new([new MonarchToken(0, "", LanguageId)], state);

    internal string TokenType(string token)
    {
        if (token.Length == 0)
            return "";

        if (!_types.TryGetValue(token, out var type))
        {
            type = string.Intern(MonarchCompiler.Sanitize(token + Lexer.TokenPostfix));
            _types.Add(token, type);
        }

        return type;
    }

    /// <summary>The type for an <c>@brackets</c> token: the bracket's, plus any suffix.</summary>
    internal string BracketType(string bracket, string token)
    {
        if (!_bracketTypes.TryGetValue((bracket, token), out var type))
        {
            type = string.Intern(MonarchCompiler.Sanitize(bracket + token["@brackets".Length..]));
            _bracketTypes.Add((bracket, token), type);
        }

        return type;
    }
}
