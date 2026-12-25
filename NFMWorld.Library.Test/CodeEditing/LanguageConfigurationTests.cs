using NFMWorld.Reactor.CodeEditing;

namespace NFMWorld.Library.Test.CodeEditing;

[TestClass]
public class LanguageConfigurationTests
{
    [TestMethod]
    public void ParsesVsCodeStyleConfiguration()
    {
        const string json = """
                            {
                                // comment
                                "comments": { "lineComment": "//", "blockComment": ["/*", "*/"] },
                                "brackets": [["{", "}"], ["[", "]"]],
                                "autoClosingPairs": [
                                    { "open": "{", "close": "}" },
                                    ["[", "]"],
                                    { "open": "\"", "close": "\"", "notIn": ["string", "comment"] },
                                ],
                                "surroundingPairs": [["(", ")"], { "open": "'", "close": "'" }],
                                "wordPattern": { "pattern": "(-?\\d*\\.\\d\\w*)|([^\\s]+)", "flags": "g" },
                                "indentationRules": {
                                    "increaseIndentPattern": "^.*\\{[^}\"']*$",
                                    "decreaseIndentPattern": "^(.*\\*/)?\\s*\\}.*$"
                                },
                                "onEnterRules": [
                                    { "beforeText": "^\\s*/\\*\\*(?!/)([^\\*]|\\*(?!/))*$", "action": { "indent": "none", "appendText": " * " } }
                                ],
                            }
                            """;
        var config = LanguageConfiguration.FromJson(json);
        Assert.AreEqual("//", config.Comments.LineComment);
        Assert.AreEqual(2, config.Brackets.Count);
        CollectionAssert.AreEqual(new[] { NotIn.String, NotIn.Comment }, config.AutoClosingPairs[2].NotIn.ToArray());
        Assert.AreEqual("'", config.SurroundingPairs[1].Open);
        var rules = config.IndentationRules!;
        Assert.IsTrue(rules.IncreaseIndentPattern.IsMatch("fn main() {"));
        Assert.IsTrue(rules.DecreaseIndentPattern.IsMatch("    }"));
        // Lookahead from a real VS Code rule compiles.
        Assert.IsTrue(config.OnEnterRules[0].BeforeText.IsMatch("  /** docs"));
        Assert.IsFalse(config.OnEnterRules[0].BeforeText.IsMatch("  /** docs */"));
    }
}
