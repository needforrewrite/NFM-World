namespace NFMWorld.Library.Test.CodeEditing;

using NFMWorld.Reactor.CodeEditing;
using static NFMWorld.Library.Test.CodeEditing.CursorPositions;

[TestClass]
public class CursorBundledLanguageTests
{
    private const string RustConfigJson = """
                                          {
                                              "comments": {
                                                  "lineComment": "//",
                                                  "blockComment": ["/*", "*/"]
                                              },
                                              "brackets": [["{", "}"], ["[", "]"], ["(", ")"]],
                                              "autoClosingPairs": [
                                                  ["{", "}"],
                                                  ["[", "]"],
                                                  ["(", ")"],
                                                  { "open": "\"", "close": "\"", "notIn": ["string"] }
                                              ],
                                              "surroundingPairs": [
                                                  ["{", "}"],
                                                  ["[", "]"],
                                                  ["(", ")"],
                                                  ["\"", "\""],
                                                  ["<", ">"]
                                              ],
                                              "indentationRules": {
                                                  "increaseIndentPattern": "^.*\\{[^}\"']*$|^.*\\([^\\)\"']*$",
                                                  "decreaseIndentPattern": "^\\s*(\\s*\\/[*].*[*]\\/\\s*)*[})]"
                                              },
                                              "onEnterRules": [
                                                  {
                                                      "beforeText": "^\\s*//\\s*\\S|\\s//\\s+\\S",
                                                      "afterText": "^(?!\\s*$)",
                                                      "action": {
                                                          "indent": "none",
                                                          "appendText": "// "
                                                      }
                                                  }
                                              ]
                                          }
                                          """;

    private const string TypescriptConfigJson = """
                                                {
                                                    "comments": {
                                                        "lineComment": "//",
                                                        "blockComment": ["/*", "*/"]
                                                    },
                                                    "brackets": [["${", "}"], ["{", "}"], ["[", "]"], ["(", ")"]],
                                                    "autoClosingPairs": [
                                                        { "open": "${", "close": "}" },
                                                        { "open": "{", "close": "}" },
                                                        { "open": "[", "close": "]" },
                                                        { "open": "(", "close": ")" },
                                                        { "open": "'", "close": "'", "notIn": ["string", "comment"] },
                                                        { "open": "\"", "close": "\"", "notIn": ["string"] },
                                                        { "open": "`", "close": "`", "notIn": ["string", "comment"] },
                                                        { "open": "/**", "close": " */", "notIn": ["string"] }
                                                    ],
                                                    "surroundingPairs": [
                                                        ["${", "}"],
                                                        ["$", ""],
                                                        ["{", "}"],
                                                        ["[", "]"],
                                                        ["(", ")"],
                                                        ["'", "'"],
                                                        ["\"", "\""],
                                                        ["`", "`"],
                                                        ["<", ">"]
                                                    ],
                                                    "autoCloseBefore": ";:.,=}])>` \n\t",
                                                    "indentationRules": {
                                                        "decreaseIndentPattern": {
                                                            "pattern": "^\\s*[\\}\\]\\)].*$"
                                                        },
                                                        "increaseIndentPattern": {
                                                            "pattern": "^.*(\\{[^}]*|\\([^)]*|\\[[^\\]]*)$"
                                                        },
                                                        "unIndentedLinePattern": {
                                                            "pattern": "^(\\t|[ ])*[ ]\\*[^/]*\\*/\\s*$|^(\\t|[ ])*[ ]\\*/\\s*$|^(\\t|[ ])*\\*([ ]([^\\*]|\\*(?!/))*)?$"
                                                        },
                                                        "indentNextLinePattern": {
                                                            "pattern": "^((.*=>\\s*)|((.*[^\\w]+|\\s*)((if|while|for)\\s*\\(.*\\)\\s*|else\\s*)))$"
                                                        }
                                                    },
                                                    "onEnterRules": [
                                                        {
                                                            "beforeText": { "pattern": "^\\s*/\\*\\*(?!/)([^\\*]|\\*(?!/))*$" },
                                                            "afterText": { "pattern": "^\\s*\\*/$" },
                                                            "action": { "indent": "indentOutdent", "appendText": " * " }
                                                        },
                                                        {
                                                            "beforeText": { "pattern": "^\\s*/\\*\\*(?!/)([^\\*]|\\*(?!/))*$" },
                                                            "action": { "indent": "none", "appendText": " * " }
                                                        },
                                                        {
                                                            "beforeText": { "pattern": "^(\\t|[ ])*\\*([ ]([^\\*]|\\*(?!/))*)?$" },
                                                            "previousLineText": { "pattern": "(?=^(\\s*(/\\*\\*|\\*)).*)(?=(?!(\\s*\\*/)))" },
                                                            "action": { "indent": "none", "appendText": "* " }
                                                        },
                                                        {
                                                            "beforeText": { "pattern": "^(\\t|[ ])*[ ]\\*/\\s*$" },
                                                            "action": { "indent": "none", "removeText": 1 }
                                                        },
                                                        {
                                                            "beforeText": { "pattern": "^(\\t|[ ])*[ ]\\*[^/]*\\*/\\s*$" },
                                                            "action": { "indent": "none", "removeText": 1 }
                                                        },
                                                        {
                                                            "beforeText": { "pattern": "^\\s*(\\bcase\\s.+:|\\bdefault:)$" },
                                                            "afterText": { "pattern": "^(?!\\s*(\\bcase\\b|\\bdefault\\b))" },
                                                            "action": { "indent": "indent" }
                                                        },
                                                        {
                                                            "previousLineText": "^\\s*(((else ?)?if|for|while)\\s*\\(.*\\)\\s*|else\\s*)$",
                                                            "beforeText": "^\\s+([^{i\\s]|i(?!f\\b))",
                                                            "action": { "indent": "outdent" }
                                                        },
                                                        {
                                                            "beforeText": "^.*\\([^\\)]*$",
                                                            "afterText": "^\\s*\\).*$",
                                                            "action": { "indent": "indentOutdent", "appendText": "\t" }
                                                        },
                                                        {
                                                            "beforeText": "^.*\\{[^\\}]*$",
                                                            "afterText": "^\\s*\\}.*$",
                                                            "action": { "indent": "indentOutdent", "appendText": "\t" }
                                                        },
                                                        {
                                                            "beforeText": "^.*\\[[^\\]]*$",
                                                            "afterText": "^\\s*\\].*$",
                                                            "action": { "indent": "indentOutdent", "appendText": "\t" }
                                                        },
                                                        {
                                                            "beforeText": "^\\s*//\\s*\\S|\\s//\\s+\\S",
                                                            "afterText": "^(?!\\s*$)",
                                                            "action": { "indent": "none", "appendText": "// " }
                                                        }
                                                    ]
                                                }
                                                """;

    private static LanguageConfiguration RustConfig()
    {
        var config = LanguageConfiguration.FromJson(RustConfigJson);

        return config;
    }

    private static LanguageConfiguration TypescriptConfig() => LanguageConfiguration.FromJson(TypescriptConfigJson);

    private static CursorTestEditor Rust(string[] lines) => CursorTestEditor.Lines(lines).WithLanguage(RustConfig());

    private static CursorTestEditor Typescript(string[] lines) =>
        CursorTestEditor.Lines(lines).WithLanguage(TypescriptConfig());

    [TestMethod]
    public void RustBraceThenEnterIndents()
    {
        var ed = Rust(["fn main() "]);
        ed.MoveTo(1, 11, false);
        ed.TypeKeyboard("{");
        Assert.AreEqual("fn main() {}", ed.Value);
        ed.TypeKeyboard("\n");
        Assert.AreEqual("fn main() {\n    \n}", ed.Value);
        ed.AssertCursor(2, 5);
        ed.TypeKeyboard("let x = (1");
        Assert.AreEqual("    let x = (1)", ed.Line(2));
        ed.TypeKeyboard(")");
        Assert.AreEqual("    let x = (1)", ed.Line(2), "types over the auto-closed paren");
    }

    [TestMethod]
    public void RustEnterAfterOpenBraceIndentsNextLine()
    {
        var ed = Rust(["fn main() {"]);
        ed.MoveTo(1, 12, false);
        ed.TypeKeyboard("\n");
        Assert.AreEqual("fn main() {\n    ", ed.Value);
        ed.TypeKeyboard("x();");
        ed.TypeKeyboard("\n");
        Assert.AreEqual("    ", ed.Line(3));
        ed.TypeKeyboard("}");
        Assert.AreEqual("fn main() {\n    x();\n}", ed.Value, "closing brace outdents");
    }

    [TestMethod]
    public void RustQuotesAutoCloseAndDeleteAsAPair()
    {
        var ed = Rust(["let s = ;"]);
        ed.MoveTo(1, 9, false);
        ed.TypeKeyboard("\"");
        Assert.AreEqual("let s = \"\";", ed.Line(1));
        ed.DeleteLeft();
        Assert.AreEqual("let s = ;", ed.Line(1));
    }

    [TestMethod]
    public void RustLineCommentContinuesOnEnter()
    {
        var ed = Rust(["    // hello world"]);
        ed.MoveTo(1, 13, false);
        ed.TypeKeyboard("\n");
        Assert.AreEqual("    // hello\n    //  world", ed.Value);
    }

    [TestMethod]
    public void RustSurroundsSelection()
    {
        var ed = Rust(["a + b"]);
        ed.SetSelection(Sel(1, 1, 1, 6));
        ed.TypeKeyboard("(");
        Assert.AreEqual("(a + b)", ed.Value);
        ed.AssertSelection(Sel(1, 2, 1, 7));
    }

    [TestMethod]
    public void RustTabOnEmptyLineIndentsToTheExpectedLevel()
    {
        var ed = Rust(["fn main() {", "    if x {", "", "    }", "}"]);
        ed.MoveTo(3, 1, false);
        ed.Tab();
        Assert.AreEqual("        ", ed.Line(3));
    }

    [TestMethod]
    public void TypescriptDocCommentAutoClosesAndContinues()
    {
        var ed = Typescript(["/*"]);
        ed.MoveTo(1, 3, false);
        ed.TypeKeyboard("*");
        Assert.AreEqual("/** */", ed.Value);
        ed.TypeKeyboard("\n");
        Assert.AreEqual("/**\n * \n */", ed.Value);
        ed.AssertCursor(2, 4);
    }

    [TestMethod]
    public void TypescriptEnterBetweenParensIndentsAndOutdents()
    {
        var ed = Typescript(["foo()"]);
        ed.MoveTo(1, 5, false);
        ed.TypeKeyboard("\n");
        Assert.AreEqual("foo(\n    \n)", ed.Value);
        ed.AssertCursor(2, 5);
    }

    [TestMethod]
    public void TypescriptQuoteDoesNotAutoCloseInsideAString()
    {
        var config = TypescriptConfig();
        var ed = CursorTestEditor.Lines(["let s = 'ab';"]);
        StandardTokenType String(TextPosition p) =>
            p.Column >= 9 && p.Column <= 12 ? StandardTokenType.String : StandardTokenType.Other;

        var lang = new LanguageContext(config, String);
        var cursors = new CursorCollection();
        cursors.SetSelections([Sel(1, 11, 1, 11)]);
        var op = LanguageTyping.TypeWithLanguage(ed.Config, ed.Buffer.Rope, cursors, "\"", null, lang);
        Assert.AreEqual(1, op.Edits.Count);
        Assert.AreEqual(new TextRange(Pos(1, 11), Pos(1, 11)), op.Edits[0].Range);
        Assert.AreEqual("\"", op.Edits[0].Text);
    }

    [TestMethod]
    public void MatchingBracketFindsAdjacentAndEnclosingPairs()
    {
        var ed = CursorTestEditor.Lines(["fn f(a: [u8; 2]) {", "    g(\")\");", "}"]);
        var config = RustConfig();
        bool Skip(TextPosition p) => p.Row == 1 && p.Column >= 6 && p.Column <= 8;
        (TextRange Open, TextRange Close)? M(int line, int column) =>
            Brackets.MatchingBracket(ed.Buffer.Rope, config, Pos(line, column), Skip);

        Assert.AreEqual(
            ((TextRange Open, TextRange Close)?)(new TextRange(Pos(1, 5), Pos(1, 6)), new TextRange(Pos(1, 16), Pos(1, 17))),
            M(1, 5)
        );
        Assert.AreEqual(
            ((TextRange Open, TextRange Close)?)(new TextRange(Pos(1, 9), Pos(1, 10)), new TextRange(Pos(1, 15), Pos(1, 16))),
            M(1, 9)
        );
        Assert.AreEqual(
            ((TextRange Open, TextRange Close)?)(new TextRange(Pos(2, 6), Pos(2, 7)), new TextRange(Pos(2, 10), Pos(2, 11))),
            M(2, 7)
        );
        Assert.AreEqual(
            ((TextRange Open, TextRange Close)?)(new TextRange(Pos(1, 18), Pos(1, 19)), new TextRange(Pos(3, 1), Pos(3, 2))),
            M(2, 2)
        );
        Assert.AreEqual(
            ((TextRange Open, TextRange Close)?)(new TextRange(Pos(1, 18), Pos(1, 19)), new TextRange(Pos(3, 1), Pos(3, 2))),
            M(3, 2)
        );
        var plain = CursorTestEditor.Lines(["abc"]);
        Assert.IsNull(Brackets.MatchingBracket(plain.Buffer.Rope, config, Pos(1, 2), Skip));
    }
}
