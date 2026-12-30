using NFMWorld.Reactor.CodeEditing;

namespace NFMWorld.Library.Test.CodeEditing;

// Monaco's `monarch.test.ts`, plus tests of the grammar features it doesn't cover.
[TestClass]
public class MonarchTests
{
    /// <summary>The named languages, by name or alias; nothing else.</summary>
    private sealed class Languages(params (string Name, MonarchTokenizer Tokenizer)[] languages) : IEmbeddedLanguages
    {
        public string? LanguageId(string name)
        {
            foreach (var (alias, tokenizer) in languages)
            {
                if (alias == name || tokenizer.LanguageId == name)
                    return tokenizer.LanguageId;
            }

            return null;
        }

        public MonarchTokenizer? Tokenizer(string languageId) =>
            languages.FirstOrDefault(l => l.Tokenizer.LanguageId == languageId).Tokenizer;
    }

    private static readonly Languages NoLanguages = new();

    private static (int, string, string) T(int offset, string type, string language) => (offset, type, language);

    private static (int, string) Ty(int offset, string type) => (offset, type);

    /// <summary>Monaco's <c>getTokens</c>: every line with an EOL, from the initial state.</summary>
    private static (int, string, string)[][] GetTokens(
        MonarchTokenizer tokenizer,
        string[] lines,
        IEmbeddedLanguages? embedded = null
    )
    {
        var state = tokenizer.InitialState;

        return lines.Select(line =>
            {
                var result = tokenizer.TryTokenize(line, state, true, embedded ?? NoLanguages);
                state = result.EndState;

                return result.Tokens.Select(t => (t.Start, t.Type, t.Language)).ToArray();
            }
        ).ToArray();
    }

    private static (int, string)[] Types(MonarchTokenizer tokenizer, string line) =>
        tokenizer.TryTokenize(line, tokenizer.InitialState, true, NoLanguages)
            .Tokens.Select(t => (t.Start, t.Type)).ToArray();

    private static void AssertLines<T>(T[][] expected, T[][] actual)
    {
        Assert.AreEqual(expected.Length, actual.Length);
        for (var i = 0; i < expected.Length; i++)
            CollectionAssert.AreEqual(expected[i], actual[i], $"line {i}: {string.Join(' ', actual[i])}");
    }

    private static MonarchTokenizer Tokenizer(string languageId, string grammar) => new(languageId, grammar);

    private static string[] SqlLines =>
    [
        "mysql_query(\"\"\"SELECT * FROM table_name WHERE ds = '<DATEID>'\"\"\")",
        "mysql_query(\"\"\"",
        "SELECT *",
        "FROM table_name",
        "WHERE ds = '<DATEID>'",
        "\"\"\")",
    ];

    private static (int, string, string)[][] SqlExpected =>
    [
        [
            T(0, "source.test1", "test1"),
            T(12, "string.quote.test1", "test1"),
            T(15, "token.sql", "sql"),
            T(61, "string.quote.test1", "test1"),
            T(64, "source.test1", "test1"),
        ],
        [T(0, "source.test1", "test1"), T(12, "string.quote.test1", "test1")],
        [T(0, "token.sql", "sql")],
        [T(0, "token.sql", "sql")],
        [T(0, "token.sql", "sql")],
        [T(0, "string.quote.test1", "test1"), T(3, "source.test1", "test1")],
    ];

    private static MonarchTokenizer SqlHost(string endStringWithSql)
    {
        const string queryStart = "(SELECT|INSERT|UPDATE|DELETE|CREATE|REPLACE|ALTER|WITH)";
        var grammar = """
                      {
                          "tokenizer": {
                              "root": [
                                  ["(\"\"\")QUERY", [
                                      { "token": "string.quote" },
                                      { "token": "@rematch", "next": "@endStringWithSQL", "nextEmbedded": "sql" }
                                  ]],
                                  ["(\"\"\")$", [{ "token": "string.quote", "next": "@maybeStringIsSQL" }]]
                              ],
                              "maybeStringIsSQL": [
                                  ["(.*)", {
                                      "cases": {
                                          "QUERY\\b.*": {
                                              "token": "@rematch", "next": "@endStringWithSQL", "nextEmbedded": "sql"
                                          },
                                          "@default": { "token": "@rematch", "switchTo": "@endDblDocString" }
                                      }
                                  }]
                              ],
                              "endDblDocString": [
                                  ["[^']+", "string"],
                                  ["\\\\'", "string"],
                                  ["'''", "string", "@popall"],
                                  ["'", "string"]
                              ],
                              "endStringWithSQL": END
                          }
                      }
                      """.Replace("QUERY", queryStart).Replace("END", endStringWithSql);

        return Tokenizer("test1", grammar);
    }

    private static Languages Sql() =>
        new(("sql", Tokenizer("sql", """{ "tokenizer": { "root": [[".", "token"]] } }""")));

    [TestMethod]
    public void RematchAndNextEmbeddedCanBeUsedTogether()
    {
        var tokenizer = SqlHost(
            """
            [["\"\"\"", { "token": "string.quote", "next": "@popall", "nextEmbedded": "@pop" }]]
            """
        );
        AssertLines(SqlExpected, GetTokens(tokenizer, SqlLines, Sql()));
    }

    [TestMethod]
    public void NextEmbeddedPopInCasesStatement()
    {
        var tokenizer = SqlHost(
            """
            [["\"\"\"", {
                "cases": {
                    "\"\"\"": {
                        "cases": {
                            "": { "token": "string.quote", "next": "@popall", "nextEmbedded": "@pop" }
                        }
                    },
                    "@default": ""
                }
            }]]
            """
        );
        AssertLines(SqlExpected, GetTokens(tokenizer, SqlLines, Sql()));
    }

    [TestMethod]
    public void EmptyLineHandling()
    {
        // microsoft/monaco-editor#1235
        var tokenizer = Tokenizer(
            "test",
            """
            {
                "tokenizer": {
                    "root": [{ "include": "@comments" }],
                    "comments": [
                        ["\\/\\/$", "comment"],
                        ["\\/\\/", "comment", "@comment_cpp"]
                    ],
                    "comment_cpp": [
                        ["(?:[^\\\\]|(?:\\\\.))+$", "comment", "@pop"],
                        [".+$", "comment"],
                        ["$", "comment", "@pop"]
                    ]
                }
            }
            """
        );
        string[] lines =
        [
            "// This comment \\",
            "   continues on the following line",
            "",
            "// This comment does NOT continue \\\\",
            "   because the escape char was itself escaped",
            "",
            "// This comment DOES continue because \\\\\\",
            "   the 1st '\\' escapes the 2nd; the 3rd escapes EOL",
            "",
            "// This comment continues to the following line \\",
            "",
            "But the line was empty. This line should not be commented.",
        ];
        (int, string, string)[] comment = [T(0, "comment.test", "test")];
        (int, string, string)[] source = [T(0, "source.test", "test")];
        AssertLines(
            [comment, comment, [], comment, source, [], comment, comment, [], comment, [], source],
            GetTokens(tokenizer, lines)
        );
    }

    [TestMethod]
    public void ExitAStateAtEndOfLine()
    {
        // microsoft/monaco-editor#2265
        var tokenizer = Tokenizer(
            "test",
            """
            {
                "includeLF": true,
                "tokenizer": {
                    "root": [
                        ["^\\*", "", "@inner"],
                        ["\\:\\*", "", "@inner"],
                        ["[^*:]+", "string"],
                        ["[*:]", "string"]
                    ],
                    "inner": [
                        ["\\n", "", "@pop"],
                        ["\\d+", "number"],
                        ["[^\\d]+", ""]
                    ]
                }
            }
            """
        );
        AssertLines(
            [
                [T(0, "string.test", "test")],
                [T(0, "", "test"), T(3, "number.test", "test"), T(6, "", "test"), T(8, "number.test", "test")],
                [
                    T(0, "string.test", "test"),
                    T(9, "", "test"),
                    T(13, "number.test", "test"),
                    T(16, "", "test"),
                    T(18, "number.test", "test"),
                ],
            ],
            GetTokens(tokenizer, ["PRINT 10 * 20", "*FX200, 3", "PRINT 2*3:*FX200, 3"])
        );
    }

    [TestMethod]
    public void AttributeReplacementStopsAfterFiveLevelsAndAtDoubleAt()
    {
        // issue #115662
        var first = Tokenizer(
            "test",
            """
            {
                "ignoreCase": false,
                "uselessReplaceKey1": "@uselessReplaceKey2",
                "uselessReplaceKey2": "@uselessReplaceKey3",
                "uselessReplaceKey3": "@uselessReplaceKey4",
                "uselessReplaceKey4": "@uselessReplaceKey5",
                "uselessReplaceKey5": "@ham",
                "tokenizer": {
                    "root": [{ "regex": "^@uselessReplaceKey1$", "action": { "token": "ham" } }]
                }
            }
            """
        );
        var second = Tokenizer(
            "test",
            """
            { "ignoreCase": false, "tokenizer": { "root": [{ "regex": "@@ham", "action": { "token": "ham" } }] } }
            """
        );
        AssertLines([[T(0, "ham.test", "test")]], GetTokens(first, ["@ham"]));
        AssertLines([[T(0, "ham.test", "test")]], GetTokens(second, ["@ham"]));
    }

    [TestMethod]
    public void AllowToTargetDoubleAt()
    {
        // microsoft/monaco-editor#2424
        var tokenizer = Tokenizer(
            "test",
            """
            { "ignoreCase": false, "tokenizer": { "root": [{ "regex": "@@@@", "action": { "token": "ham" } }] } }
            """
        );
        AssertLines([[T(0, "ham.test", "test")]], GetTokens(tokenizer, ["@@"]));
    }

    [TestMethod]
    public void MaxTokenizationLineLengthIsCheckedBeforeTokenizing()
    {
        // microsoft/monaco-editor#3025
        var tokenizer = new MonarchTokenizer(
            "test",
            """{ "tokenizer": { "root": [{ "regex": "ham", "action": { "token": "ham" } }] } }""",
            maxTokenizationLineLength: 4
        );
        AssertLines([[T(0, "ham.test", "test")], [T(0, "", "test")]], GetTokens(tokenizer, ["ham", "hamham"]));
    }

    private const string RawStringGrammar = """
                                            {
                                                "ignoreCase": false,
                                                "encoding": "u|u8|U|L",
                                                "tokenizer": {
                                                    "root": [
                                                        ["@encoding?R\\\"(?:([^ ()\\\\\\t]*))\\(", { "token": "string.raw.begin", "next": "@raw.$1" }]
                                                    ],
                                                    "raw": [
                                                        [".*\\)$S2\\\"", "string.raw", "@pop"],
                                                        [".*", "string.raw"]
                                                    ]
                                                }
                                            }
                                            """;

    [TestMethod]
    public void AllowStateAccessWithinRules()
    {
        // microsoft/monaco-editor#3128
        var tokenizer = Tokenizer("test", RawStringGrammar);
        string[] lines =
        [
            "int main(){",
            "",
            "\tauto s = R\"\"\"\"(",
            "\tHello World",
            "\t)\"\"\"\";",
            "",
            "\tstd::cout << \"hello\";",
            "",
            "}",
        ];
        (int, string, string)[] source = [T(0, "source.test", "test")];
        AssertLines(
            [
                source,
                [],
                [T(0, "source.test", "test"), T(10, "string.raw.begin.test", "test")],
                [T(0, "string.raw.test", "test")],
                [T(0, "string.raw.test", "test"), T(6, "source.test", "test")],
                [],
                source,
                [],
                source,
            ],
            GetTokens(tokenizer, lines)
        );
    }

    [TestMethod]
    public void RawStringsInCppCanBreakMonarch()
    {
        // microsoft/monaco-editor#4775
        var tokenizer = Tokenizer("test", RawStringGrammar);
        AssertLines(
            [[T(0, "string.raw.begin.test", "test"), T(4, "string.raw.test", "test")]],
            GetTokens(tokenizer, ["R\"[())\""])
        );
    }

    [TestMethod]
    public void CasesKeywordsAndBrackets()
    {
        var tokenizer = Tokenizer(
            "mini",
            """
            {
                "keywords": ["fn", "let"],
                "typeKeywords": ["i32"],
                "operators": ["=", "=>"],
                "symbols": "[=><!~?:&|+\\-*\\/\\^%]+",
                "tokenizer": {
                    "root": [
                        ["[a-z_$][\\w$]*", { "cases": {
                            "@typeKeywords": "keyword.type",
                            "@keywords": "keyword",
                            "@default": "identifier"
                        } }],
                        ["[{}()\\[\\]]", "@brackets"],
                        ["@symbols", { "cases": { "@operators": "operator", "@default": "" } }],
                        ["\\d+", "number"],
                        [" +", "white"]
                    ]
                }
            }
            """
        );
        CollectionAssert.AreEqual(new[]
        {
            Ty(0, "keyword.mini"), Ty(3, "white.mini"), Ty(4, "identifier.mini"), Ty(5, ""), Ty(6, "white.mini"),
            Ty(7, "keyword.type.mini"), Ty(10, "white.mini"), Ty(11, "operator.mini"), Ty(12, "white.mini"),
            Ty(13, "delimiter.parenthesis.mini"), Ty(14, "number.mini"), Ty(15, "delimiter.parenthesis.mini"),
            Ty(16, "source.mini"),
        }, Types(tokenizer, "let x: i32 = (1);"));
    }

    [TestMethod]
    public void IncludesDottedStatesAndSubstitutions()
    {
        // Only `{ token }` actions substitute, as in Monaco.
        var tokenizer = Tokenizer(
            "test",
            """
            {
                "tokenPostfix": ".t",
                "defaultToken": "invalid",
                "tokenizer": {
                    "root": [
                        { "include": "@whitespace" },
                        ["([\"'])", { "token": "string.quote.$1", "next": "@string.$1" }]
                    ],
                    "whitespace": [[" +", "white"]],
                    "string": [
                        ["[^\"']+", { "token": "string.$S0" }],
                        ["([\"'])", { "cases": {
                            "$1==$S2": { "token": "string.quote", "next": "@pop" },
                            "@default": "string"
                        } }]
                    ]
                }
            }
            """
        );
        var result = tokenizer.TryTokenize(" \"a'b\" x", tokenizer.InitialState, true, NoLanguages);
        // Token names are sanitized: `"` becomes `-`.
        CollectionAssert.AreEqual(new[]
        {
            Ty(0, "white.t"), Ty(1, "string.quote.-.t"), Ty(2, "string.string.-.t"), Ty(3, "string.t"),
            Ty(4, "string.string.-.t"), Ty(5, "string.quote.t"), Ty(6, "white.t"), Ty(7, "invalid.t"),
        }, result.Tokens.Select(t => (t.Start, t.Type)).ToArray());
        CollectionAssert.AreEqual(new[] { "root" }, result.EndState.Stack.ToArray());
    }

    [TestMethod]
    public void SwitchToGoBackAndGroups()
    {
        var tokenizer = Tokenizer(
            "test",
            """
            {
                "tokenizer": {
                    "root": [
                        ["(\\w+)(\\s*)(=)", ["variable", "", "operator"]],
                        ["#", { "token": "comment", "switchTo": "@comment" }],
                        ["ab", { "token": "ab", "goBack": 1 }],
                        ["b", "b"]
                    ],
                    "comment": [[".*", "comment"]]
                }
            }
            """
        );
        CollectionAssert.AreEqual(new[]
        {
            Ty(0, "variable.test"), Ty(1, ""), Ty(2, "operator.test"), Ty(3, "source.test"), Ty(4, "ab.test"),
            Ty(5, "b.test"), Ty(6, "source.test"),
        }, Types(tokenizer, "x = abc"));
        var result = tokenizer.TryTokenize("#x", tokenizer.InitialState, true, NoLanguages);
        CollectionAssert.AreEqual(new[] { "comment" }, result.EndState.Stack.ToArray());
    }

    [TestMethod]
    public void IgnoreCaseAndEos()
    {
        var tokenizer = Tokenizer(
            "test",
            """
            {
                "ignoreCase": true,
                "keywords": ["select"],
                "tokenizer": {
                    "root": [
                        ["[a-z]+", { "cases": { "@eos": "last", "@keywords": "keyword", "@default": "word" } }],
                        [" ", ""]
                    ]
                }
            }
            """
        );
        CollectionAssert.AreEqual(new[]
        {
            Ty(0, "keyword.test"), Ty(6, ""), Ty(7, "word.test"), Ty(10, ""), Ty(11, "last.test"),
        }, Types(tokenizer, "SELECT Foo Bar"));
    }

    [TestMethod]
    public void UnknownEmbeddedLanguagesGetEmptyTokens()
    {
        var tokenizer = Tokenizer(
            "test",
            """
            {
                "tokenizer": {
                    "root": [["<js>", { "token": "tag", "nextEmbedded": "text/javascript", "next": "@js" }]],
                    "js": [["</js>", { "token": "tag", "nextEmbedded": "@pop", "next": "@pop" }]]
                }
            }
            """
        );
        AssertLines(
            [
                [T(0, "tag.test", "test"), T(4, "", "text/javascript")],
                [T(0, "", "text/javascript"), T(1, "tag.test", "test"), T(6, "source.test", "test")],
            ],
            GetTokens(tokenizer, ["<js>let x", "y</js>z"])
        );
    }

    [TestMethod]
    public void KnownEmbeddedLanguagesAreTokenized()
    {
        var inner = Tokenizer("inner", """{ "tokenizer": { "root": [["\\w+", "word"]] } }""");
        var outer = Tokenizer(
            "outer",
            """
            {
                "tokenizer": {
                    "root": [["<", { "token": "tag", "next": "@inner", "nextEmbedded": "text/x-inner" }]],
                    "inner": [[">", { "token": "tag", "next": "@pop", "nextEmbedded": "@pop" }]]
                }
            }
            """
        );
        var tokens = outer.TokenizeText("<ab>\n<\ncd\n>", new Languages(("text/x-inner", inner)));
        AssertLines(
            [
                [T(0, "tag.outer", "outer"), T(1, "word.inner", "inner"), T(3, "tag.outer", "outer")],
                [T(0, "tag.outer", "outer")],
                [T(0, "word.inner", "inner")],
                [T(0, "tag.outer", "outer")],
            ],
            tokens.Select(line => line.Select(t => (t.Start, t.Type, t.Language)).ToArray()).ToArray()
        );
    }

    [TestMethod]
    public void RuntimeErrorsGiveNullTokens()
    {
        var tokenizer = Tokenizer(
            "test",
            """{ "tokenizer": { "root": [["a", { "token": "a", "next": "@pop" }]] } }"""
        );
        var state = tokenizer.InitialState;
        var error = Assert.ThrowsExactly<MonarchException>(() => tokenizer.TryTokenize("a", state));
        StringAssert.StartsWith(error.Message, "test: trying to pop an empty stack");
        var result = tokenizer.Tokenize("a", state);
        CollectionAssert.AreEqual(new[] { new MonarchToken(0, "", "test") }, result.Tokens.ToArray());
        Assert.AreEqual(state, result.EndState);

        var noProgress = Tokenizer("test", """{ "tokenizer": { "root": [["", "x"]] } }""");
        var stuck = Assert.ThrowsExactly<MonarchException>(
            () => noProgress.TryTokenize("a", noProgress.InitialState)
        );
        StringAssert.Contains(stuck.Message, "no progress");
    }

    [TestMethod]
    [DataRow("1", "Monarch: expecting a language definition object")]
    [DataRow("{}", "'tokenizer' attribute")]
    [DataRow("""{ "tokenizer": { "root": [["@nope", "x"]] } }""", "attribute 'nope'")]
    [DataRow("""{ "tokenizer": { "root": [["a", "x", "@nowhere"]] } }""", "the next state '@nowhere' is not defined")]
    [DataRow("""{ "tokenizer": { "root": [{ "include": "@missing" }] } }""", "include target 'missing'")]
    [DataRow("""{ "tokenizer": { "root": [["(", "x"]] } }""", "invalid regular")]
    [DataRow("""{ "tokenizer": { "root": [["a", { "cases": { "@kw": "x" } }]] } }""", "'kw' is not defined")]
    [DataRow("""{ "brackets": [["(", "(", "x"]], "tokenizer": { "root": [] } }""", "must be different")]
    [DataRow("""{ "tokenizer": { "root": [["a", { "token": "x", "bracket": "@x" }]] } }""", "'bracket' attribute")]
    public void InvalidGrammarsAreErrors(string grammar, string message)
    {
        var error = Assert.ThrowsExactly<MonarchException>(() => Tokenizer("test", grammar));
        StringAssert.Contains(error.Message, message);
    }

    [TestMethod]
    public void GoBackCountsUtf16Units()
    {
        var tokenizer = Tokenizer(
            "test",
            """{ "tokenizer": { "root": [["é😀x", { "token": "a", "goBack": 3 }], ["é", "b"], ["😀x", "c"]] } }"""
        );
        // goBack 3 units leaves `é` consumed.
        CollectionAssert.AreEqual(new[] { Ty(0, "a.test"), Ty(1, "c.test") }, Types(tokenizer, "é😀x"));
    }

    /// <summary>The C-like sample from Monaco's Monarch documentation.</summary>
    [TestMethod]
    public void MonarchDocumentationSample()
    {
        var tokenizer = Tokenizer(
            "mylang",
            """
            {
                "defaultToken": "invalid",
                "keywords": ["class", "new", "return", "if", "else", "true", "false"],
                "typeKeywords": ["boolean", "double", "int"],
                "operators": ["=", ">", "<", "!", "==", "<=", ">=", "!=", "&&", "||", "+", "-", "*", "/"],
                "symbols": "[=><!~?:&|+\\-*\\/\\^%]+",
                "escapes": "\\\\(?:[abfnrtv\\\\\"']|x[0-9A-Fa-f]{1,4}|u[0-9A-Fa-f]{4}|U[0-9A-Fa-f]{8})",
                "tokenizer": {
                    "root": [
                        ["[a-z_$][\\w$]*", { "cases": {
                            "@typeKeywords": "keyword",
                            "@keywords": "keyword",
                            "@default": "identifier"
                        } }],
                        ["[A-Z][\\w\\$]*", "type.identifier"],
                        { "include": "@whitespace" },
                        ["[{}()\\[\\]]", "@brackets"],
                        ["[<>](?!@symbols)", "@brackets"],
                        ["@symbols", { "cases": { "@operators": "operator", "@default": "" } }],
                        ["@\\s*[a-zA-Z_\\$][\\w\\$]*", { "token": "annotation", "log": "annotation token: $0" }],
                        ["\\d*\\.\\d+([eE][\\-+]?\\d+)?", "number.float"],
                        ["0[xX][0-9a-fA-F]+", "number.hex"],
                        ["\\d+", "number"],
                        ["[;,.]", "delimiter"],
                        ["\"([^\"\\\\]|\\\\.)*$", "string.invalid"],
                        ["\"", { "token": "string.quote", "bracket": "@open", "next": "@string" }],
                        ["'[^\\\\']'", "string"],
                        ["(')(@escapes)(')", ["string", "string.escape", "string"]],
                        ["'", "string.invalid"]
                    ],
                    "comment": [
                        ["[^\\/*]+", "comment"],
                        ["\\/\\*", "comment", "@push"],
                        ["\\*/", "comment", "@pop"],
                        ["[\\/*]", "comment"]
                    ],
                    "string": [
                        ["[^\\\\\"]+", "string"],
                        ["@escapes", "string.escape"],
                        ["\\\\.", "string.escape.invalid"],
                        ["\"", { "token": "string.quote", "bracket": "@close", "next": "@pop" }]
                    ],
                    "whitespace": [
                        ["[ \\t\\r\\n]+", "white"],
                        ["\\/\\*", "comment", "@comment"],
                        ["\\/\\/.*$", "comment"]
                    ]
                }
            }
            """
        );
        var tokens = GetTokens(
            tokenizer,
            [
                "class Foo { int x = 0x1F; /* a /* nested",
                "*/ still */ s = \"a\\tb\\q\"; c = '\\n'; @Override",
            ]
        );
        CollectionAssert.AreEqual(new[]
        {
            Ty(0, "keyword.mylang"), Ty(5, "white.mylang"), Ty(6, "type.identifier.mylang"), Ty(9, "white.mylang"),
            Ty(10, "delimiter.curly.mylang"), Ty(11, "white.mylang"), Ty(12, "keyword.mylang"),
            Ty(15, "white.mylang"), Ty(16, "identifier.mylang"), Ty(17, "white.mylang"), Ty(18, "operator.mylang"),
            Ty(19, "white.mylang"), Ty(20, "number.hex.mylang"), Ty(24, "delimiter.mylang"), Ty(25, "white.mylang"),
            Ty(26, "comment.mylang"),
        }, tokens[0].Select(t => (t.Item1, t.Item2)).ToArray());
        CollectionAssert.AreEqual(new[]
        {
            Ty(0, "comment.mylang"), Ty(11, "white.mylang"), Ty(12, "identifier.mylang"), Ty(13, "white.mylang"),
            Ty(14, "operator.mylang"), Ty(15, "white.mylang"), Ty(16, "string.quote.mylang"),
            Ty(17, "string.mylang"), Ty(18, "string.escape.mylang"), Ty(20, "string.mylang"),
            Ty(21, "string.escape.invalid.mylang"), Ty(23, "string.quote.mylang"), Ty(24, "delimiter.mylang"),
            Ty(25, "white.mylang"), Ty(26, "identifier.mylang"), Ty(27, "white.mylang"), Ty(28, "operator.mylang"),
            Ty(29, "white.mylang"), Ty(30, "string.mylang"), Ty(31, "string.escape.mylang"),
            Ty(33, "string.mylang"), Ty(34, "delimiter.mylang"), Ty(35, "white.mylang"), Ty(36, "annotation.mylang"),
        }, tokens[1].Select(t => (t.Item1, t.Item2)).ToArray());
    }
}
