namespace NFMWorld.Library.Test.CodeEditing;

using NFMWorld.Reactor.CodeEditing;
using static NFMWorld.Library.Test.CodeEditing.CursorLanguageConfigs;

[TestClass]
public class CursorLanguageSupportTests
{
    private static (List<(string Open, string Close)> AutoClosing, List<(string Open, string Close)> Surrounding)
        PairsOf(LanguageConfiguration config)
    {
        var ctx = LanguageContext.Untokenized(config);
        var support = new LanguageSupport(ctx);

        return (
            support.AutoClosingPairs.Select(p => (p.Open, p.Close)).ToList(),
            support.SurroundingPairs.ToList());
    }

    private static List<(string Open, string Close)> Ab() => [("a", "b")];

    [TestMethod]
    public void OnlyAutoClosingPairs()
    {
        var config = new LanguageConfiguration
        {
            AutoClosingPairs = [Pair("a", "b")],
        };
        var (autoClosing, surrounding) = PairsOf(config);
        CollectionAssert.AreEqual(Ab(), autoClosing);
        CollectionAssert.AreEqual(Ab(), surrounding);
    }

    [TestMethod]
    public void OnlyEmptyAutoClosingPairs()
    {
        var (autoClosing, surrounding) = PairsOf(new LanguageConfiguration());
        CollectionAssert.AreEqual(new List<(string, string)>(), autoClosing);
        CollectionAssert.AreEqual(new List<(string, string)>(), surrounding);
    }

    [TestMethod]
    public void OnlyBrackets()
    {
        var config = new LanguageConfiguration
        {
            Brackets = Brackets(("a", "b")),
        };
        var (autoClosing, surrounding) = PairsOf(config);
        CollectionAssert.AreEqual(Ab(), autoClosing);
        CollectionAssert.AreEqual(Ab(), surrounding);
    }

    [TestMethod]
    public void OnlySurroundingPairs()
    {
        var config = new LanguageConfiguration
        {
            SurroundingPairs = [Surround("a", "b")],
        };
        var (autoClosing, surrounding) = PairsOf(config);
        CollectionAssert.AreEqual(new List<(string, string)>(), autoClosing);
        CollectionAssert.AreEqual(Ab(), surrounding);
    }

    private static bool ShouldAutoClose((string Text, StandardTokenType Type)[] tokens, int column, bool plain)
    {
        var text = string.Concat(tokens.Select(t => t.Text));
        var types = new List<StandardTokenType>();

        foreach (var (t, type) in tokens)
        {
            for (var i = 0; i < t.Length; i++)
                types.Add(type);
        }

        var model = new Rope(text);

        StandardTokenType At(TextPosition p)
        {
            if (p.Column == 0)
                return StandardTokenType.Other;
            var index = p.Column - 1;

            return index >= 0 && index < types.Count ? types[index] : StandardTokenType.Other;
        }

        var config = new LanguageConfiguration
        {
            AutoClosingPairs =
            [
                plain ? Pair("{", "}") : PairNotIn("{", "}", NotIn.String, NotIn.Comment),
            ],
        };
        var ctx = new LanguageContext(config, At);
        var support = new LanguageSupport(ctx);

        return support.AutoClosingPairs[0].IsOk(support.TokenBefore(model, 0, column - 1));
    }

    [TestMethod]
    public void ShouldAutoClosePairInEmptyLine()
    {
        Assert.IsTrue(ShouldAutoClose([], 1, false));
    }

    [TestMethod]
    public void ShouldAutoClosePairInNotInterestingLine1()
    {
        Assert.IsTrue(ShouldAutoClose([("do", StandardTokenType.Other)], 3, false));
    }

    [TestMethod]
    public void ShouldAutoClosePairInNotInterestingLine2()
    {
        Assert.IsTrue(ShouldAutoClose([("do", StandardTokenType.String)], 3, true));
    }

    [TestMethod]
    public void ShouldAutoClosePairInInterestingLine1()
    {
        var line = new (string, StandardTokenType)[] { ("\"a\"", StandardTokenType.String) };
        for (var column = 1; column <= 4; column++)
            Assert.IsFalse(ShouldAutoClose(line, column, false), $"{column}");
    }

    [TestMethod]
    public void ShouldAutoClosePairInInterestingLine2()
    {
        var line = new (string, StandardTokenType)[]
        {
            ("x=", StandardTokenType.Other),
            ("\"a\"", StandardTokenType.String),
            (";", StandardTokenType.Other),
        };
        var expected = new[] { true, true, true, false, false, false, true };

        for (var i = 0; i < expected.Length; i++)
        {
            var column = i + 1;
            Assert.AreEqual(expected[i], ShouldAutoClose(line, column, false), $"{column}");
        }
    }

    [TestMethod]
    public void ShouldAutoClosePairInInterestingLine3()
    {
        var line = new (string, StandardTokenType)[]
        {
            (" ", StandardTokenType.Other),
            ("//a", StandardTokenType.Comment),
        };
        var expected = new[] { true, true, false, false, false };

        for (var i = 0; i < expected.Length; i++)
        {
            var column = i + 1;
            Assert.AreEqual(expected[i], ShouldAutoClose(line, column, false), $"{column}");
        }
    }

    private static string? Electric(string line, string character, int offset)
    {
        var config = new LanguageConfiguration
        {
            Brackets = Brackets(("{", "}"), ("(", ")")),
        };
        var ctx = LanguageContext.Untokenized(config);
        var support = new LanguageSupport(ctx);
        var model = new Rope(line);

        return LanguageIndentation.OnElectricCharacter(support, model, character, new TextPosition(0, offset - 1));
    }

    [TestMethod]
    public void GetElectricCharactersUsesAllSourcesAndDedups()
    {
        var config = new LanguageConfiguration
        {
            Brackets = Brackets(("{", "}"), ("(", ")")),
        };
        var ctx = LanguageContext.Untokenized(config);
        var support = new LanguageSupport(ctx);
        var electric = new[] { "}", ")", "{", "(" }.Where(c => LanguageIndentation.IsElectricCharacter(support, c))
            .ToList();
        CollectionAssert.AreEqual(new[] { "}", ")" }, electric);
    }

    [TestMethod]
    public void MatchOpenBracket()
    {
        Assert.IsNull(Electric("\t{", "\t", 1));
        Assert.IsNull(Electric("\t{", "\t", 2));
        Assert.IsNull(Electric("\t\t", "{", 3));

        Assert.IsNull(Electric("\t}", "\t", 1));
        Assert.IsNull(Electric("\t}", "\t", 2));
        Assert.AreEqual("}", Electric("\t\t", "}", 3));
    }

    [TestMethod]
    public void TestLanguagePatternsCompile()
    {
        foreach (var config in new[]
                 {
                     Plaintext(),
                     IndentRulesLanguage(),
                     ElectricCharLanguage(),
                     AutoClosingLanguage(),
                     TypescriptTestLanguage(),
                     RubyTestLanguage(),
                     PhpTestLanguage(),
                     VbTestLanguage(),
                 })
        {
            Assert.IsNotNull(config);
        }
    }
}
