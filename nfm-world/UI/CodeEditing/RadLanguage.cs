namespace NFMWorld.Reactor.CodeEditing;

/// <summary>The NFM car and stage model (<c>.rad</c>) language.</summary>
public static class RadLanguage
{
    public const string Id = "nfm-rad";
    public const string Name = "RAD";

    public static DirectiveCatalog Catalog => DirectiveCatalog.Rad;

    public static string GrammarJson { get; } = BuildGrammar();

    public static LanguageConfiguration Configuration { get; } = LanguageConfiguration.FromJson(
        """
        {
            "comments": { "lineComment": "//" },
            "brackets": [["(", ")"]],
            "autoClosingPairs": [["(", ")"]],
            "surroundingPairs": [["(", ")"]],
            "folding": {
                "markers": {
                    "start": "^\\s*(<p>|\\[p\\]|<track>|<wheel)",
                    "end": "^\\s*(</p>|\\[/p\\]|</track>|</wheel>)"
                }
            }
        }
        """
    );

    private static readonly Lazy<Language> Instance = new(() =>
        new Language(Id, Name, Configuration, new MonarchTokenizer(Id, GrammarJson)));

    public static Language CreateLanguage() => Instance.Value;

    private static string BuildGrammar()
    {
        var whole = CodeGrammar.Alternation(["name", "class", "desc", "author"]);
        var known = CodeGrammar.Alternation(Catalog.Directives.Select(directive => directive.Name));

        return """
               {
                 "tokenPostfix": "",
                 "defaultToken": "",
                 "tokenizer": {
                   "root": [
                     ["//.*$", "comment"],
                     ["</?[A-Za-z][A-Za-z0-9]*(?:\\s[^>]*)?>", "tag"],
                     ["(__WHOLE__)(\\()", ["keyword", { "token": "", "next": "@wholeText" }]],
                     ["(__KNOWN__)(\\()", ["keyword", { "token": "", "next": "@args" }]],
                     ["(__KNOWN__)(?![A-Za-z0-9_])", "keyword"],
                     ["([A-Za-z_][A-Za-z0-9_]*)(\\()", ["identifier", { "token": "", "next": "@args" }]],
                     ["[A-Za-z_][A-Za-z0-9_]*", "identifier"]
                   ],
                   "wholeText": [
                     ["[^)\\r\\n]+", "string"],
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
            .Replace("__KNOWN__", known);
    }
}
