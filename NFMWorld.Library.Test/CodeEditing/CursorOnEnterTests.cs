namespace NFMWorld.Library.Test.CodeEditing;

using NFMWorld.Reactor.CodeEditing;
using static NFMWorld.Library.Test.CodeEditing.CursorLanguageConfigs;

[TestClass]
public class CursorOnEnterTests
{
    private static void WithSupport(LanguageConfiguration config, Action<LanguageSupport> f)
    {
        var ctx = LanguageContext.Untokenized(config);
        var support = new LanguageSupport(ctx);
        f(support);
    }

    [TestMethod]
    public void UsesBrackets()
    {
        var config = new LanguageConfiguration
        {
            Brackets = Brackets(("(", ")"), ("begin", "end")),
        };
        WithSupport(
            config,
            support =>
            {
                void Test(string before, string after, IndentAction? expected)
                {
                    var actual = support.OnEnter(AutoIndent.Advanced, "", before, after)?.IndentAction;
                    Assert.AreEqual(expected, actual, $"{before} | {after}");
                }

                Test("a", "", null);
                Test("", "b", null);
                Test("(", "b", IndentAction.Indent);
                Test("a", ")", null);
                Test("begin", "ending", IndentAction.Indent);
                Test("abegin", "end", null);
                Test("begin", ")", IndentAction.Indent);
                Test("begin", "end", IndentAction.IndentOutdent);
                Test("begin ", " end", IndentAction.IndentOutdent);
                Test(" begin", "end//as", IndentAction.IndentOutdent);
                Test("(", ")", IndentAction.IndentOutdent);
                Test("( ", ")", IndentAction.IndentOutdent);
                Test("a(", ")b", IndentAction.IndentOutdent);

                Test("(", "", IndentAction.Indent);
                Test("(", "foo", IndentAction.Indent);
                Test("begin", "foo", IndentAction.Indent);
                Test("begin", "", IndentAction.Indent);
            }
        );
    }

    private static void Check(
        LanguageSupport support,
        string previous,
        string before,
        string after,
        IndentAction? expected,
        string? appendText,
        int removeText
    )
    {
        var actual = support.OnEnter(AutoIndent.Advanced, previous, before, after);

        if (expected is null)
        {
            Assert.IsNull(actual, $"isNull:{before}");

            return;
        }

        Assert.IsNotNull(actual, $"isNotNull:{before}");
        Assert.AreEqual(expected.Value, actual.IndentAction, $"indentAction:{before}");
        if (appendText is not null)
            Assert.AreEqual(appendText, actual.AppendText, $"appendText:{before}");
        if (removeText != 0)
            Assert.AreEqual(removeText, actual.RemoveText, $"removeText:{before}");
    }

    [TestMethod]
    public void Issue121125OnEnterRulesWithGlobalModifier()
    {
        var config = new LanguageConfiguration
        {
            OnEnterRules =
            [
                OnEnter(new Pattern(@"^\s*\/{3}.*$", "gm"), null, null, IndentAction.Outdent, "/// ", null),
            ],
        };
        WithSupport(
            config,
            s =>
            {
                Check(s, "/// line", "/// line", "", IndentAction.Outdent, "/// ", 0);
                Check(s, "/// line", "/// line", "", IndentAction.Outdent, "/// ", 0);
            }
        );
    }

    [TestMethod]
    public void UsesRegExpRules()
    {
        var config = new LanguageConfiguration
        {
            OnEnterRules = JavaScriptOnEnterRules(),
        };
        WithSupport(
            config,
            s =>
            {
                Check(s, "", "\t/**", " */", IndentAction.IndentOutdent, " * ", 0);
                Check(s, "", "\t/**", "", IndentAction.None, " * ", 0);
                Check(s, "", "\t/** * / * / * /", "", IndentAction.None, " * ", 0);
                Check(s, "", "\t/** /*", "", IndentAction.None, " * ", 0);
                Check(s, "", "/**", "", IndentAction.None, " * ", 0);
                Check(s, "", "\t/**/", "", null, null, 0);
                Check(s, "", "\t/***/", "", null, null, 0);
                Check(s, "", "\t/*******/", "", null, null, 0);
                Check(s, "", "\t/** * * * * */", "", null, null, 0);
                Check(s, "", "\t/** */", "", null, null, 0);
                Check(s, "", "\t/** asdfg */", "", null, null, 0);
                Check(s, "", "\t/* asdfg */", "", null, null, 0);
                Check(s, "", "\t/* asdfg */", "", null, null, 0);
                Check(s, "", "\t/** asdfg */", "", null, null, 0);
                Check(s, "", "*/", "", null, null, 0);
                Check(s, "", "\t/*", "", null, null, 0);
                Check(s, "", "\t*", "", null, null, 0);

                Check(s, "\t/**", "\t *", "", IndentAction.None, "* ", 0);
                Check(s, "\t * something", "\t *", "", IndentAction.None, "* ", 0);
                Check(s, "\t *", "\t *", "", IndentAction.None, "* ", 0);

                Check(s, "", "\t */", "", IndentAction.None, null, 1);
                Check(s, "", "\t * */", "", IndentAction.None, null, 1);
                Check(s, "", "\t * * / * / * / */", "", null, null, 0);

                Check(s, "\t/**", "\t * ", "", IndentAction.None, "* ", 0);
                Check(s, "\t * something", "\t * ", "", IndentAction.None, "* ", 0);
                Check(s, "\t *", "\t * ", "", IndentAction.None, "* ", 0);

                Check(s, "/**", " * ", "", IndentAction.None, "* ", 0);
                Check(s, " * something", " * ", "", IndentAction.None, "* ", 0);
                Check(s, " *", " * asdfsfagadfg", "", IndentAction.None, "* ", 0);

                foreach (var before in new[]
                     {
                         " * asdfsfagadfg * * * ",
                         " * /*",
                         " * asdfsfagadfg * / * / * /",
                         " * asdfsfagadfg * / * / * /*",
                     })
                {
                    Check(s, "/**", before, "", IndentAction.None, "* ", 0);
                    Check(s, " * something", before, "", IndentAction.None, "* ", 0);
                    Check(s, " *", before, "", IndentAction.None, "* ", 0);
                }

                Check(s, "", " */", "", IndentAction.None, null, 1);
                Check(s, " */", " * test() {", "", IndentAction.Indent, null, 0);
                Check(s, "", "\t */", "", IndentAction.None, null, 1);
                Check(s, "", "\t\t */", "", IndentAction.None, null, 1);
                Check(s, "", "   */", "", IndentAction.None, null, 1);
                Check(s, "", "     */", "", IndentAction.None, null, 1);
                Check(s, "", "\t     */", "", IndentAction.None, null, 1);
                Check(
                    s,
                    "",
                    " *--------------------------------------------------------------------------------------------*/",
                    "",
                    IndentAction.None,
                    null,
                    1
                );

                // issue #43469
                Check(s, "class A {", "    * test() {", "", IndentAction.Indent, null, 0);
                Check(s, "", "    * test() {", "", IndentAction.Indent, null, 0);
                Check(s, "    ", "    * test() {", "", IndentAction.Indent, null, 0);
                Check(s, "class A {", "  * test() {", "", IndentAction.Indent, null, 0);
                Check(s, "", "  * test() {", "", IndentAction.Indent, null, 0);
                Check(s, "  ", "  * test() {", "", IndentAction.Indent, null, 0);
            }
        );
    }

    [TestMethod]
    public void Issue141816()
    {
        var config = new LanguageConfiguration
        {
            OnEnterRules = JavaScriptOnEnterRules(),
        };
        WithSupport(
            config,
            s =>
            {
                foreach (var before in new[]
                     {
                         "const r = /{/;",
                         "const r = /{[0-9]/;",
                         "const r = /[a-zA-Z]{/;",
                     })
                {
                    Assert.IsNull(s.OnEnter(AutoIndent.Advanced, "", before, ""), before);
                }
            }
        );
    }
}
