namespace NFMWorld.Library.Test.CodeEditing;

using NFMWorld.Reactor.CodeEditing;

/// <summary>The language configurations Monaco's tests register.</summary>
public static class CursorLanguageConfigs
{
    public static Pattern Re(string source)
    {
        var pattern = new Pattern(source);
        Assert.IsNotNull(pattern.Regex, $"pattern does not compile: {source}");

        return pattern;
    }

    public static Pattern ReI(string source)
    {
        var pattern = new Pattern(source, "i");
        Assert.IsNotNull(pattern.Regex, $"pattern does not compile: {source}");

        return pattern;
    }

    public static AutoClosingPair Pair(string open, string close) => new(open, close);

    public static AutoClosingPair PairNotIn(string open, string close, params NotIn[] notIn) =>
        new(open, close, notIn);

    public static SurroundingPair Surround(string open, string close) => new(open, close);

    public static IReadOnlyList<(string Open, string Close)> Brackets(
        params (string Open, string Close)[] pairs
    ) => pairs.ToList();

    public static IReadOnlyList<(string Open, string Close)> StandardBrackets() =>
        Brackets(("{", "}"), ("[", "]"), ("(", ")"));

    public static IndentationRules Rules(Pattern increase, Pattern decrease) => new(increase, decrease);

    public static OnEnterRule OnEnter(
        Pattern before,
        Pattern? after,
        Pattern? previous,
        IndentAction indent,
        string? appendText,
        int? removeText
    ) =>
        new(before, new EnterAction(indent, appendText, removeText), after, previous);

    // cursor.test.ts, suite 'Editor Controller'

    public static LanguageConfiguration Plaintext() => new()
    {
        Brackets = Brackets(("(", ")"), ("[", "]"), ("{", "}")),
        SurroundingPairs =
        [
            Surround("{", "}"),
            Surround("[", "]"),
            Surround("(", ")"),
            Surround("<", ">"),
            Surround("\"", "\""),
            Surround("'", "'"),
            Surround("`", "`"),
        ],
    };

    /// <summary><c>surroundingLanguage</c>.</summary>
    public static LanguageConfiguration SurroundingLanguage() => new()
    {
        AutoClosingPairs = [Pair("(", ")")],
    };

    /// <summary><c>emptyClosingSurroundLanguage</c>.</summary>
    public static LanguageConfiguration EmptyClosingSurroundLanguage() => new()
    {
        SurroundingPairs = [Surround("<", "")],
    };

    /// <summary><c>indentRulesLanguage</c>.</summary>
    public static LanguageConfiguration IndentRulesLanguage() => new()
    {
        IndentationRules = new IndentationRules(
            Re(
                @"^((?!\/\/).)*(\{[^}""'`]*|\([^)""']*|\[[^\]""']*|^\s*(\{\}|\(\)|\[\]|(case\b.*|default):))\s*(\/\/.*|\/[*].*[*]\/\s*)?$"
            ),
            Re(@"^\s*((?!\S.*\/[*]).*[*]\/\s*)?[})\]]|^\s*(case\b.*|default):\s*(\/\/.*|\/[*].*[*]\/\s*)?$"),
            Re(@"^\s*(for|while|if|else)\b(?!.*[;{}]\s*(\/\/.*|\/[*].*[*]\/\s*)?$)"),
            Re(
                """^(?!.*([;{}]|\S:)\s*(\/\/.*|\/[*].*[*]\/\s*)?$)(?!.*(\{[^}"']*|\([^)"']*|\[[^\]"']*|^\s*(\{\}|\(\)|\[\]|(case\b.*|default):))\s*(\/\/.*|\/[*].*[*]\/\s*)?$)(?!^\s*((?!\S.*\/[*]).*[*]\/\s*)?[})\]]|^\s*(case\b.*|default):\s*(\/\/.*|\/[*].*[*]\/\s*)?$)(?!^\s*(for|while|if|else)\b(?!.*[;{}]\s*(\/\/.*|\/[*].*[*]\/\s*)?$))"""
            )
        )
    };

    /// <summary><c>electricCharLanguage</c>.</summary>
    public static LanguageConfiguration ElectricCharLanguage() => new()
    {
        Brackets = StandardBrackets(),
        AutoClosingPairs = [Pair("{", "}"), Pair("[", "]"), Pair("(", ")"), Pair("/**", " */")],
    };

    private static List<AutoClosingPair> AutoClosingPairs(bool withBegin)
    {
        var pairs = new List<AutoClosingPair>
        {
            Pair("{", "}"),
            Pair("[", "]"),
            Pair("(", ")"),
            PairNotIn("'", "'", NotIn.String, NotIn.Comment),
            PairNotIn("\"", "\"", NotIn.String),
            PairNotIn("`", "`", NotIn.String, NotIn.Comment),
            PairNotIn("/**", " */", NotIn.String),
        };
        if (withBegin)
            pairs.Add(PairNotIn("begin", "end", NotIn.String));
        pairs.Add(Pair("/**", " */"));

        return pairs;
    }

    /// <summary><c>autoClosingLanguage</c>.</summary>
    public static LanguageConfiguration AutoClosingLanguage() => new()
    {
        Comments = new Comments(null, ("/*", "*/")),
        AutoClosingPairs = AutoClosingPairs(true),
    };

    /// <summary><c>autoClosingLanguage</c> after <c>setAutoClosingLanguageEnabledSet(chars)</c>.</summary>
    public static LanguageConfiguration AutoClosingLanguageWithAutoCloseBefore(string chars)
    {
        var pairs = AutoClosingPairs(false);
        pairs.RemoveAt(pairs.Count - 1);
        pairs.Add(Pair("/**", " */"));

        return new LanguageConfiguration
        {
            Comments = new Comments(null, ("/*", "*/")),
            AutoCloseBefore = chars,
            AutoClosingPairs = pairs,
        };
    }

    /// <summary><c>setupOnEnterLanguage(indentAction)</c>.</summary>
    public static LanguageConfiguration OnEnterLanguage(IndentAction indent) => new()
    {
        OnEnterRules = [OnEnter(Re(".*"), null, null, indent, null, null)],
    };

    /// <summary><c>setupIndentRulesLanguage(id, rules)</c>.</summary>
    public static LanguageConfiguration IndentRulesOnly(Pattern increase, Pattern decrease) => new()
    {
        IndentationRules = Rules(increase, decrease),
    };

    // test/common/modes/supports (the languages of indentation.test.ts)

    public static List<AutoClosingPair> JavaScriptAutoClosingPairs() =>
    [
        Pair("{", "}"),
        Pair("[", "]"),
        Pair("(", ")"),
        PairNotIn("'", "'", NotIn.String, NotIn.Comment),
        PairNotIn("\"", "\"", NotIn.String),
        PairNotIn("`", "`", NotIn.String, NotIn.Comment),
        PairNotIn("/**", " */", NotIn.String),
    ];

    public static IndentationRules JavaScriptIndentationRules() => new(
        Re(@"^((?!\/\/).)*(\{([^}""'`]*|(\t|[ ])*\/\/.*)|\([^)""'`]*|\[[^\]""'`]*)$"),
        Re(@"^((?!.*?\/\*).*\*\/)?\s*[\}\]\)].*$"),
        Re(@"^((.*=>\s*)|((.*[^\w]+|\s*)(if|while|for)\s*\(.*\)\s*))$"),
        Re(@"^(\t|[ ])*[ ]\*[^/]*\*\/\s*$|^(\t|[ ])*[ ]\*\/\s*$|^(\t|[ ])*[ ]\*([ ]([^\*]|\*(?!\/))*)?$")
    );

    public static List<OnEnterRule> JavaScriptOnEnterRules() =>
    [
        OnEnter(
            Re(@"^\s*\/\*\*(?!\/)([^\*]|\*(?!\/))*$"),
            Re(@"^\s*\*\/$"),
            null,
            IndentAction.IndentOutdent,
            " * ",
            null
        ),
        OnEnter(
            Re(@"^\s*\/\*\*(?!\/)([^\*]|\*(?!\/))*$"),
            null,
            null,
            IndentAction.None,
            " * ",
            null
        ),
        OnEnter(
            Re(@"^(\t|[ ])*[ ]\*([ ]([^\*]|\*(?!\/))*)?$"),
            null,
            Re(@"(?=^(\s*(\/\*\*|\*)).*)(?=(?!(\s*\*\/)))"),
            IndentAction.None,
            "* ",
            null
        ),
        OnEnter(
            Re(@"^(\t|[ ])*[ ]\*\/\s*$"),
            null,
            null,
            IndentAction.None,
            null,
            1
        ),
        OnEnter(
            Re(@"^(\t|[ ])*[ ]\*[^/]*\*\/\s*$"),
            null,
            null,
            IndentAction.None,
            null,
            1
        ),
        OnEnter(
            Re(@"^\s*(\bcase\s.+:|\bdefault:)$"),
            Re(@"^(?!\s*(\bcase\b|\bdefault\b))"),
            null,
            IndentAction.Indent,
            null,
            null
        ),
        OnEnter(
            Re(@"^\s+([^{i\s]|i(?!f\b))"),
            null,
            Re(@"^\s*(((else ?)?if|for|while)\s*\(.*\)\s*|else\s*)$"),
            IndentAction.Outdent,
            null,
            null
        ),
        OnEnter(
            Re(@"^.*\([^\)]*$"),
            Re(@"^\s*\).*$"),
            null,
            IndentAction.IndentOutdent,
            "\t",
            null
        ),
        OnEnter(
            Re(@"^.*\{[^\}]*$"),
            Re(@"^\s*\}.*$"),
            null,
            IndentAction.IndentOutdent,
            "\t",
            null
        ),
        OnEnter(
            Re(@"^.*\[[^\]]*$"),
            Re(@"^\s*\].*$"),
            null,
            IndentAction.IndentOutdent,
            "\t",
            null
        ),
    ];

    /// <summary><c>Language.TypeScript</c> of indentation.test.ts.</summary>
    public static LanguageConfiguration TypescriptTestLanguage() => new()
    {
        Brackets = Brackets(("${", "}"), ("{", "}"), ("[", "]"), ("(", ")")),
        Comments = new Comments("//", ("/*", "*/")),
        AutoClosingPairs = JavaScriptAutoClosingPairs(),
        IndentationRules = JavaScriptIndentationRules(),
        OnEnterRules = JavaScriptOnEnterRules(),
    };

    /// <summary><c>Language.Ruby</c> of indentation.test.ts.</summary>
    public static LanguageConfiguration RubyTestLanguage() => new()
    {
        Brackets = StandardBrackets(),
        IndentationRules = Rules(
            Re(
                @"^\s*((begin|class|(private|protected)\s+def|def|else|elsif|ensure|for|if|module|rescue|unless|until|when|in|while|case)|([^#]*\sdo\b)|([^#]*=\s*(case|if|unless)))\b([^#\{;]|(\""|'|\/).*\4)*(#.*)?$"
            ),
            Re(@"^\s*([}\]]([,)]?\s*(#|$)|\.[a-zA-Z_]\w*\b)|(end|rescue|ensure|else|elsif)\b|(in|when)\s)")
        ),
    };

    /// <summary><c>Language.PHP</c> of indentation.test.ts.</summary>
    public static LanguageConfiguration PhpTestLanguage() => new()
    {
        Brackets = StandardBrackets(),
        IndentationRules = Rules(
            Re(@"(\{(?!.*\}).*|\(|\[|((else(\s)?)?if|else|for(each)?|while|switch|case).*:)\s*((\/[/*].*|)?$|\?>)"),
            Re(@"^(.*\*\/)?\s*((\})|(\)+[;,])|(\]\)*[;,])|\b(else:)|\b((end(if|for(each)?|while|switch));))")
        ),
        OnEnterRules =
        [
            OnEnter(
                Re(@"^\s*\/\*\*(?!\/)([^\*]|\*(?!\/))*$"),
                Re(@"^\s*\*\/$"),
                null,
                IndentAction.IndentOutdent,
                " * ",
                null
            ),
            OnEnter(
                Re(@"^\s*\/\*\*(?!\/)([^\*]|\*(?!\/))*$"),
                null,
                null,
                IndentAction.None,
                " * ",
                null
            ),
            OnEnter(
                Re(@"^(\t|(\ \ ))*\ \*(\ ([^\*]|\*(?!\/))*)?$"),
                null,
                null,
                IndentAction.None,
                "* ",
                null
            ),
            OnEnter(
                Re(@"^(\t|(\ \ ))*\ \*\/\s*$"),
                null,
                null,
                IndentAction.None,
                null,
                1
            ),
            OnEnter(
                Re(@"^(\t|(\ \ ))*\ \*[^/]*\*\/\s*$"),
                null,
                null,
                IndentAction.None,
                null,
                1
            ),
            OnEnter(
                Re(@"^\s+([^{i\s]|i(?!f\b))"),
                null,
                Re(@"^\s*(((else ?)?if|for(each)?|while)\s*\(.*\)\s*|else\s*)$"),
                IndentAction.Outdent,
                null,
                null
            ),
        ],
    };

    /// <summary><c>Language.VB</c> of indentation.test.ts.</summary>
    public static LanguageConfiguration VbTestLanguage() => new()
    {
        Brackets = StandardBrackets(),
        IndentationRules = Rules(
            ReI(
                @"^\s*((If|ElseIf).*Then(?!.*End\s+If)\s*(('|REM).*)?|(Else|While|For|Do|Select\s+Case|Case|Sub|Function|Class|Module|Enum|Structure|Interface|Namespace|With|Try|Catch|Finally|SyncLock|Using|Property|Get|Set|AddHandler|RaiseEvent|RemoveHandler|Event|Operator)\b(?!.*\bEnd\s+(If|Sub|Function|Class|Module|Enum|Structure|Interface|Namespace|With|Select|Try|While|For|Property|Get|Set|SyncLock|Using|AddHandler|RaiseEvent|RemoveHandler|Event|Operator)\b).*(('|REM).*)?)$"
            ),
            ReI(
                @"^\s*((End\s+(If|Sub|Function|Class|Module|Enum|Structure|Interface|Namespace|With|Select|Try|While|For|Property|Get|Set|SyncLock|Using|AddHandler|RaiseEvent|RemoveHandler|Event|Operator))|Else|ElseIf|Case|Catch|Finally|Loop|Next|Wend|Until)\b"
            )
        ),
        OnEnterRules =
        [
            OnEnter(
                ReI(
                    @"^\s*((End\s+(If|Sub|Function|Class|Module|Enum|Structure|Interface|Namespace|With|Select|Try|While|For|Property|Get|Set|SyncLock|Using|AddHandler|RaiseEvent|RemoveHandler|Event|Operator))|Loop|Next|Wend|Until)\b.*$"
                ),
                null,
                null,
                IndentAction.None,
                null,
                null
            ),
        ],
    };
}
