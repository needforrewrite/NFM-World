namespace NFMWorld.Reactor.CodeEditing;

/// <summary>The NFM stage code language.</summary>
public static class StageLanguage
{
    public const string Id = "nfm-stage";
    public const string Name = "Stage";

    public static DirectiveCatalog Catalog => DirectiveCatalog.Stage;

    public static string GrammarJson { get; } = BuildGrammar();

    public static LanguageConfiguration Configuration { get; } = LanguageConfiguration.FromJson(
        """
        {
            "comments": { "lineComment": "//" },
            "brackets": [["(", ")"]],
            "autoClosingPairs": [["(", ")"]],
            "surroundingPairs": [["(", ")"]]
        }
        """
    );

    private static readonly Lazy<Language> Instance = new(() =>
        new Language(Id, Name, Configuration, new MonarchTokenizer(Id, GrammarJson)));

    public static Language CreateLanguage() => Instance.Value;

    private static string BuildGrammar()
    {
        var whole = CodeGrammar.Alternation(["name", "desc", "stagemaker", "#editor_group"]);
        var parts = CodeGrammar.Alternation(
            ["set", "fset", "chk", "fchk", "fix", "model", "soundtrack", "soundtrackremaster"]
        );
        var known = CodeGrammar.Alternation(Catalog.Directives.Select(directive => directive.Name));

        return """
               {
                 "tokenPostfix": "",
                 "defaultToken": "",
                 "tokenizer": {
                   "root": [
                     ["//.*$", "comment"],
                     ["(?<=\\))[A-Za-z_][A-Za-z0-9_]*", "annotation"],
                     ["ds:|\\?", "annotation"],
                     ["</?[A-Za-z][A-Za-z0-9]*(?:\\s[^>]*)?>", "tag"],
                     ["(__WHOLE__)(\\()", ["keyword", { "token": "", "next": "@wholeText" }]],
                     ["(__PARTS__)(\\()", ["keyword", { "token": "", "next": "@partFirst" }]],
                     ["(__KNOWN__)(\\()", ["keyword", { "token": "", "next": "@args" }]],
                     ["(__KNOWN__)(?![A-Za-z0-9_])", "keyword"],
                     ["([A-Za-z_#][A-Za-z0-9_#]*)(\\()", ["identifier", { "token": "", "next": "@args" }]],
                     ["([A-Za-z_#][A-Za-z0-9_#]*)", "identifier"]
                   ],
                   "wholeText": [
                     ["[^)\\r\\n]+", "string"],
                     ["\\)", { "token": "", "next": "@pop" }],
                     ["$", { "token": "", "next": "@popall" }]
                   ],
                   "partFirst": [
                     ["\\s+", ""],
                     ["[^,)\\r\\n]+", { "token": "type", "switchTo": "@args" }],
                     [",", { "token": "", "switchTo": "@args" }],
                     ["\\)", { "token": "", "next": "@pop" }],
                     ["$", { "token": "", "next": "@popall" }]
                   ],
                   "args": [
                     ["\\s+", ""],
                     ["[+-]?(?:\\d+(?:\\.\\d*)?|\\.\\d+)(?:[eE][+-]?\\d+)?", "number"],
                     ["[^,()\\s]+", "string"],
                     [",", ""],
                     ["\\(", ""],
                     ["\\)", { "token": "", "next": "@pop" }],
                     ["$", { "token": "", "next": "@popall" }]
                   ]
                 }
               }
               """
            .Replace("__WHOLE__", whole)
            .Replace("__PARTS__", parts)
            .Replace("__KNOWN__", known);
    }
}

/// <summary>Registers the game's code languages and their language features.</summary>
public static class GameCodeLanguages
{
    private static readonly List<IDisposable> Registrations = [];

    /// <summary>Registers both languages and their providers; call again to replace them.</summary>
    public static void Register(Func<IEnumerable<string>> partIds)
    {
        ArgumentNullException.ThrowIfNull(partIds);
        foreach (var registration in Registrations)
            registration.Dispose();
        Registrations.Clear();

        RegisterLanguage(StageLanguage.CreateLanguage(), StageLanguage.Catalog, partIds);
        RegisterLanguage(RadLanguage.CreateLanguage(), RadLanguage.Catalog, partIds);
    }

    public static void Register() => Register(static () => []);

    private static void RegisterLanguage(Language language, DirectiveCatalog catalog, Func<IEnumerable<string>> partIds)
    {
        LanguageRegistry.Register(language);
        Registrations.Add(LanguageFeatures.Register(language.Id, new DirectiveCompletionProvider(catalog, partIds)));
        Registrations.Add(LanguageFeatures.Register(language.Id, new DirectiveHoverProvider(catalog)));
        Registrations.Add(LanguageFeatures.Register(language.Id, new DirectiveSignatureHelpProvider(catalog)));
    }
}

internal static class CodeGrammar
{
    public static string Alternation(IEnumerable<string> names) =>
        string.Join("|", names.OrderByDescending(name => name.Length).ThenBy(name => name, StringComparer.Ordinal));
}
