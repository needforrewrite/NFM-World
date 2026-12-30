using System.Text;
using NFMWorld.Reactor.CodeEditing;

namespace NFMWorld.Library.Test.CodeEditing;

[TestClass]
public class FuzzyTests
{
    private delegate FuzzyScore? Filter(string pattern, int patternPos, string word, int wordPos, FuzzyScoreOptions options);

    private static FuzzyScore? FuzzyFilter(string p, int pp, string w, int wp, FuzzyScoreOptions o) =>
        Fuzzy.FuzzyScoreAt(p, pp, w, wp, o);

    private static FuzzyScore? GracefulFilter(string p, int pp, string w, int wp, FuzzyScoreOptions o) =>
        Fuzzy.FuzzyScoreGracefulAt(p, pp, w, wp, o);

    private static FuzzyScore? AggressiveFilter(string p, int pp, string w, int wp, FuzzyScoreOptions o) =>
        Fuzzy.FuzzyScoreGracefulAggressiveAt(p, pp, w, wp, o);

    private static FuzzyScore? AnyFilter(string p, int pp, string w, int wp, FuzzyScoreOptions _) =>
        Fuzzy.AnyScore(p, pp, w, wp);

    private static readonly Filter FUZZY = FuzzyFilter;
    private static readonly Filter GRACEFUL = GracefulFilter;
    private static readonly Filter AGGRESSIVE = AggressiveFilter;
    private static readonly Filter ANY = AnyFilter;

    private sealed class Opts
    {
        public int PatternPos;
        public int WordPos;
        public bool FirstMatchCanBeWeak;
    }

    private static Opts Weak() => new() { FirstMatchCanBeWeak = true };
    private static Opts At(int patternPos) => new() { PatternPos = patternPos };

    private static void AssertMatches(string pattern, string word, string? decorated, Filter filter) =>
        AssertMatchesWith(pattern, word, decorated, filter, new Opts());

    private static void AssertMatchesWith(
        string pattern,
        string word,
        string? decorated,
        Filter filter,
        Opts opts
    )
    {
        var result = filter(
            pattern,
            opts.PatternPos,
            word,
            opts.WordPos,
            new FuzzyScoreOptions(opts.FirstMatchCanBeWeak, true)
        );
        Assert.AreEqual(decorated is not null, result is not null, $"{pattern} vs {word}: expected {decorated}, got {result}");

        if (result is null || decorated is null)
            return;
        var actual = new StringBuilder();
        var pos = 0;

        foreach (var match in result.Matches)
        {
            actual.Append(word, pos, match.Start - pos);

            for (var i = match.Start; i < match.End; i++)
            {
                actual.Append('^');
                actual.Append(word[i]);
            }

            pos = match.End;
        }

        actual.Append(word, pos, word.Length - pos);
        Assert.AreEqual(decorated, actual.ToString(), $"{pattern} vs {word}");
    }

    private static void AssertTopScore(Filter filter, string pattern, int expected, string[] words)
    {
        var topScore = -(100 * 10);
        var topIndex = 0;

        for (var i = 0; i < words.Length; i++)
        {
            if (filter(pattern, 0, words[i], 0, FuzzyScoreOptions.MonacoDefault) is { } match
                && match.Score > topScore)
            {
                topScore = match.Score;
                topIndex = i;
            }
        }

        Assert.AreEqual(expected, topIndex, $"{pattern} -> actual={words[topIndex]} <> expected={words[expected]}");
    }

    [TestMethod]
    public void FuzzyScore23215()
    {
        AssertMatches("tit", "win.tit", "win.^t^i^t", FUZZY);
        AssertMatches("title", "win.title", "win.^t^i^t^l^e", FUZZY);
        AssertMatches(
            "WordCla",
            "WordCharacterClassifier",
            "^W^o^r^dCharacter^C^l^assifier",
            FUZZY
        );
        AssertMatches(
            "WordCCla",
            "WordCharacterClassifier",
            "^W^o^r^d^Character^C^l^assifier",
            FUZZY
        );
    }

    [TestMethod]
    public void FuzzyScore23332() =>
        AssertMatches("dete", "\"editor.quickSuggestionsDelay\"", null, FUZZY);

    [TestMethod]
    public void FuzzyScore23190()
    {
        AssertMatches(
            "c:\\do",
            "& 'C:\\Documents and Settings'",
            "& '^C^:^\\^D^ocuments and Settings'",
            FUZZY
        );
        AssertMatches(
            "c:\\do",
            "& 'c:\\Documents and Settings'",
            "& '^c^:^\\^D^ocuments and Settings'",
            FUZZY
        );
    }

    [TestMethod]
    public void FuzzyScore23581()
    {
        AssertMatches(
            "close",
            "css.lint.importStatement",
            "^css.^lint.imp^ort^Stat^ement",
            FUZZY
        );
        AssertMatches(
            "close",
            "css.colorDecorators.enable",
            "^css.co^l^orDecorator^s.^enable",
            FUZZY
        );
        AssertMatches(
            "close",
            "workbench.quickOpen.closeOnFocusOut",
            "workbench.quickOpen.^c^l^o^s^eOnFocusOut",
            FUZZY
        );
        AssertTopScore(
            FUZZY,
            "close",
            2,
            [
                "css.lint.importStatement",
                "css.colorDecorators.enable",
                "workbench.quickOpen.closeOnFocusOut",
            ]
        );
    }

    [TestMethod]
    public void FuzzyScore23458()
    {
        AssertMatches(
            "highlight",
            "editorHoverHighlight",
            "editorHover^H^i^g^h^l^i^g^h^t",
            FUZZY
        );
        AssertMatches(
            "hhighlight",
            "editorHoverHighlight",
            "editor^Hover^H^i^g^h^l^i^g^h^t",
            FUZZY
        );
        AssertMatches("dhhighlight", "editorHoverHighlight", null, FUZZY);
    }

    [TestMethod]
    public void FuzzyScore23746()
    {
        AssertMatches("-moz", "-moz-foo", "^-^m^o^z-foo", FUZZY);
        AssertMatches("moz", "-moz-foo", "-^m^o^z-foo", FUZZY);
        AssertMatches("moz", "-moz-animation", "-^m^o^z-animation", FUZZY);
        AssertMatches("moza", "-moz-animation", "-^m^o^z-^animation", FUZZY);
    }

    [TestMethod]
    public void FuzzyScoreBasic()
    {
        var cases = new (string Pattern, string Word, string? Decorated)[]
        {
            ("ab", "abA", "^a^bA"),
            ("ccm", "cacmelCase", "^ca^c^melCase"),
            ("bti", "the_black_knight", null),
            ("ccm", "camelCase", null),
            ("cmcm", "camelCase", null),
            ("BK", "the_black_knight", "the_^black_^knight"),
            ("KeyboardLayout=", "KeyboardLayout", null),
            ("LLL", "SVisualLoggerLogsList", "SVisual^Logger^Logs^List"),
            ("LLLL", "SVilLoLosLi", null),
            ("LLLL", "SVisualLoggerLogsList", null),
            ("TEdit", "TextEdit", "^Text^E^d^i^t"),
            ("TEdit", "TextEditor", "^Text^E^d^i^tor"),
            ("TEdit", "Textedit", "^Text^e^d^i^t"),
            ("TEdit", "text_edit", "^text_^e^d^i^t"),
            ("TEditDit", "TextEditorDecorationType", "^Text^E^d^i^tor^Decorat^ion^Type"),
            ("TEdit", "TextEditorDecorationType", "^Text^E^d^i^torDecorationType"),
            ("Tedit", "TextEdit", "^Text^E^d^i^t"),
            ("ba", "?AB?", null),
            ("bkn", "the_black_knight", "the_^black_^k^night"),
            ("bt", "the_black_knight", "the_^black_knigh^t"),
            ("ccm", "camelCasecm", "^camel^Casec^m"),
            ("fdm", "findModel", "^fin^d^Model"),
            ("fob", "foobar", "^f^oo^bar"),
            ("fobz", "foobar", null),
            ("foobar", "foobar", "^f^o^o^b^a^r"),
            ("form", "editor.formatOnSave", "editor.^f^o^r^matOnSave"),
            ("g p", "Git: Pull", "^Git:^ ^Pull"),
            ("g p", "Git: Pull", "^Git:^ ^Pull"),
            ("gip", "Git: Pull", "^G^it: ^Pull"),
            ("gip", "Git: Pull", "^G^it: ^Pull"),
            ("gp", "Git: Pull", "^Git: ^Pull"),
            ("gp", "Git_Git_Pull", "^Git_Git_^Pull"),
            ("is", "ImportStatement", "^Import^Statement"),
            ("is", "isValid", "^i^sValid"),
            ("lowrd", "lowWord", "^l^o^wWo^r^d"),
            ("myvable", "myvariable", "^m^y^v^aria^b^l^e"),
            ("no", "", null),
            ("no", "match", null),
            ("ob", "foobar", null),
            ("sl", "SVisualLoggerLogsList", "^SVisual^LoggerLogsList"),
            ("sllll", "SVisualLoggerLogsList", "^SVisua^l^Logger^Logs^List"),
            ("Three", "HTMLHRElement", null),
            ("Three", "Three", "^T^h^r^e^e"),
            ("fo", "barfoo", null),
            ("fo", "bar_foo", "bar_^f^oo"),
            ("fo", "bar_Foo", "bar_^F^oo"),
            ("fo", "bar foo", "bar ^f^oo"),
            ("fo", "bar.foo", "bar.^f^oo"),
            ("fo", "bar/foo", "bar/^f^oo"),
            ("fo", "bar\\foo", "bar\\^f^oo"),
        };
        foreach (var (pattern, word, decorated) in cases)
            AssertMatches(pattern, word, decorated, FUZZY);
    }

    [TestMethod]
    public void FuzzyScoreFirstMatchCanBeWeak()
    {
        AssertMatchesWith(
            "Three",
            "HTMLHRElement",
            "H^TML^H^R^El^ement",
            FUZZY,
            Weak()
        );
        AssertMatchesWith("tor", "constructor", "construc^t^o^r", FUZZY, Weak());
        AssertMatchesWith("ur", "constructor", "constr^ucto^r", FUZZY, Weak());
        AssertTopScore(FUZZY, "tor", 2, ["constructor", "Thor", "cTor"]);
    }

    [TestMethod]
    public void FuzzyScoreManyMatches()
    {
        var word = new string('a', 273);
        var decorated = "^a^a^a^a^a^a" + new string('a', 267);
        AssertMatches("aaaaaa", word, decorated, FUZZY);
    }

    [TestMethod]
    public void FreezeWhenFjfjToJfjf91807()
    {
        AssertMatches("jfjfj", "fjfjfjfjfjfjfjfjfjfjfj", null, FUZZY);
        AssertMatches(
            "jfjfjfjfjfjfjfjfjfj",
            "fjfjfjfjfjfjfjfjfjfjfjfjfjfjfjfjfjfjfjfjfjfjfjfjfjfjfjfjfjfj",
            null,
            FUZZY
        );
        AssertMatches(
            "jfjfjfjfjfjfjfjfjfjjfjfjfjfjfjfjfjfjfjjfjfjfjfjfjfjfjfjfjjfjfjfjfjfjfjfjfjfjjfjfjfjfjfjfjfjfjfjjfjfjfjfjfjfjfjfjfj",
            "fjfjfjfjfjfjfjfjfjfjfjfjfjfjfjfjfjfjfjfjfjfjfjfjfjfjfjfjfjfjfjfjfjfjfjfjfjfjfjfjfjfjfjfjfjfjfjfjfjfjfjfjfjfjfjfjfjfjfjfj",
            null,
            FUZZY
        );
        AssertMatches(
            "jfjfjfjfjfjfjfjfjfj",
            "fJfjfjfjfjfjfjfjfjfjfjfjfjfjfjfjfjfjfjfjfjfjfjfjfjfjfjfjfjfj",
            "f^J^f^j^f^j^f^j^f^j^f^j^f^j^f^j^f^j^f^jfjfjfjfjfjfjfjfjfjfjfjfjfjfjfjfjfjfjfjfj",
            FUZZY
        );
        AssertMatchesWith(
            "jfjfjfjfjfjfjfjfjfj",
            "fjfjfjfjfjfjfjfjfjfjfjfjfjfjfjfjfjfjfjfjfjfjfjfjfjfjfjfjfjfj",
            "f^j^f^j^f^j^f^j^f^j^f^j^f^j^f^j^f^j^f^jfjfjfjfjfjfjfjfjfjfjfjfjfjfjfjfjfjfjfjfj",
            FUZZY,
            Weak()
        );
    }

    [TestMethod]
    public void FuzzyScore26423()
    {
        AssertMatches("baba", "abababab", null, FUZZY);
        AssertMatches("fsfsfs", "dsafdsafdsafdsafdsafdsafdsafasdfdsa", null, FUZZY);
        AssertMatches(
            "fsfsfsfsfsfsfsf",
            "dsafdsafdsafdsafdsafdsafdsafasdfdsafdsafdsafdsafdsfdsafdsfdfdfasdnfdsajfndsjnafjndsajlknfdsa",
            null,
            FUZZY
        );
    }

    [TestMethod]
    public void HaxeMetadataCompletion26995()
    {
        AssertMatches("f", ":Foo", ":^Foo", FUZZY);
        AssertMatches("f", ":foo", ":^foo", FUZZY);
    }

    [TestMethod]
    public void SeparatorOnlyMatchIsNotWeak79558() =>
        AssertMatches(".", "foo.bar", "foo^.bar", FUZZY);

    [TestMethod]
    public void LongPatternDoesNotExplode26511()
    {
        var word = new string('a', 122);
        var pattern = new string('a', 119);
        var _ = Fuzzy.FuzzyScore(pattern, word, FuzzyScoreOptions.MonacoDefault);
    }

    [TestMethod]
    public void SortTextFromLanguageServer26096()
    {
        AssertMatchesWith("  ", "  group", null, FUZZY, At(2));
        AssertMatchesWith("  g", "  group", "  ^group", FUZZY, At(2));
        AssertMatches("g", "  group", "  ^group", FUZZY);
        AssertMatches("g g", "  groupGroup", null, FUZZY);
        AssertMatches("g g", "  group Group", "  ^group^ ^Group", FUZZY);
        AssertMatchesWith(" g g", "  group Group", "  ^group^ ^Group", FUZZY, At(1));
        AssertMatches("zz", "zzGroup", "^z^zGroup", FUZZY);
        AssertMatches("zzg", "zzGroup", "^z^z^Group", FUZZY);
        AssertMatches("g", "zzGroup", "zz^Group", FUZZY);
    }

    [TestMethod]
    public void PatternPos79815()
    {
        AssertMatches("p", "prop", "^prop", FUZZY);
        AssertMatchesWith(":p", "prop", "^prop", FUZZY, At(1));
        AssertMatchesWith(":p", "prop", null, FUZZY, At(2));
        AssertMatchesWith(
            ":p",
            "proP",
            "pro^P",
            FUZZY,
            new Opts { PatternPos = 1, WordPos = 1 }
        );
        AssertMatchesWith(
            ":p",
            "aprop",
            "a^prop",
            FUZZY,
            new Opts { PatternPos = 1, FirstMatchCanBeWeak = true }
        );
        AssertMatchesWith(":p", "aprop", null, FUZZY, At(1));
    }

    [TestMethod]
    public void TopScoreFuzzyScore()
    {
        AssertTopScore(FUZZY, "cons", 2, ["ArrayBufferConstructor", "Console", "console"]);
        AssertTopScore(FUZZY, "Foo", 1, ["foo", "Foo", "foo"]);
        AssertTopScore(FUZZY, "onMess", 1, ["onmessage", "onMessage", "onThisMegaEscape"]);
        AssertTopScore(FUZZY, "CC", 1, ["camelCase", "CamelCase"]);
        AssertTopScore(FUZZY, "cC", 0, ["camelCase", "CamelCase"]);
        AssertTopScore(FUZZY, "p", 4, ["parse", "posix", "pafdsa", "path", "p"]);
        AssertTopScore(FUZZY, "pa", 0, ["parse", "pafdsa", "path"]);
        AssertTopScore(
            FUZZY,
            "log",
            3,
            [
                "HTMLOptGroupElement",
                "ScrollLogicalPosition",
                "SVGFEMorphologyElement",
                "log",
                "logger",
            ]
        );
        AssertTopScore(FUZZY, "e", 2, ["AbstractWorker", "ActiveXObject", "else"]);
        AssertTopScore(
            FUZZY,
            "workbench.sideb",
            1,
            [
                "workbench.editor.defaultSideBySideLayout",
                "workbench.sideBar.location",
            ]
        );
        AssertTopScore(
            FUZZY,
            "editor.r",
            2,
            [
                "diffEditor.renderSideBySide",
                "editor.overviewRulerlanes",
                "editor.renderControlCharacter",
                "editor.renderWhitespace",
            ]
        );
        AssertTopScore(FUZZY, "-mo", 1, ["-ms-ime-mode", "-moz-columns"]);
        AssertTopScore(
            FUZZY,
            "convertModelPosition",
            0,
            [
                "convertModelPositionToViewPosition",
                "convertViewToModelPosition",
            ]
        );
        AssertTopScore(FUZZY, "is", 0, ["isValidViewletId", "import statement"]);
        AssertTopScore(FUZZY, "title", 1, ["files.trimTrailingWhitespace", "window.title"]);
        AssertTopScore(FUZZY, "const", 1, ["constructor", "const", "cuOnstrul"]);
    }

    [TestMethod]
    public void UnexpectedSuggestionScoring28791()
    {
        AssertTopScore(FUZZY, "_lines", 1, ["_lineStarts", "_lines"]);
        AssertTopScore(FUZZY, "_lines", 1, ["_lineS", "_lines"]);
        AssertTopScore(FUZZY, "_lineS", 0, ["_lineS", "_lines"]);
    }

    [TestMethod]
    public void HtmlClosingTagProposal38880()
    {
        AssertMatchesWith("\t\t<", "\t\t</body>", "^\t^\t^</body>", FUZZY, At(0));
        AssertMatchesWith("\t\t<", "\t\t</body>", "\t\t^</body>", FUZZY, At(2));
        AssertMatchesWith("\t<", "\t</body>", "\t^</body>", FUZZY, At(1));
    }

    [TestMethod]
    public void FuzzyScoreGraceful()
    {
        AssertMatches("rlut", "result", null, FUZZY);
        AssertMatches("rlut", "result", "^res^u^l^t", GRACEFUL);
        AssertMatches("cno", "console", "^co^ns^ole", FUZZY);
        AssertMatches("cno", "console", "^co^ns^ole", GRACEFUL);
        AssertMatches("cno", "console", "^c^o^nsole", AGGRESSIVE);
        AssertMatches("cno", "co_new", "^c^o_^new", GRACEFUL);
        AssertMatches("cno", "co_new", "^c^o_^new", AGGRESSIVE);
    }

    [TestMethod]
    public void ListHighlightAllCharacters66923() =>
        AssertMatches(
            "foo",
            "barbarbarbarbarbarbarbarbarbarbarbarbarbarbarbar_foo",
            "barbarbarbarbarbarbarbarbarbarbarbarbarbarbarbar_^f^o^o",
            FUZZY
        );

    [TestMethod]
    public void TruncatedFilterText74133()
    {
        AssertMatches(
            "foo",
            "ffffffffffffffffffffffffffffbarbarbarbarbarbarbarbarbarbarbarbarbarbarbarbarbarbarbarbarbarbarbarbarbarbarbarbarbarbarbarbar_foo",
            "ffffffffffffffffffffffffffffbarbarbarbarbarbarbarbarbarbarbarbarbarbarbarbarbarbarbarbarbarbarbarbarbarbarbarbarbarbarbarbar_^f^o^o",
            FUZZY
        );
        AssertMatches(
            "Aoo",
            "Affffffffffffffffffffffffffffbarbarbarbarbarbarbarbarbarbarbarbarbarbarbarbarbarbarbarbarbarbarbarbarbarbarbarbarbarbar_foo",
            "^Affffffffffffffffffffffffffffbarbarbarbarbarbarbarbarbarbarbarbarbarbarbarbarbarbarbarbarbarbarbarbarbarbarbarbarbarbar_f^o^o",
            FUZZY
        );
        AssertMatches(
            "foo",
            "Gffffffffffffffffffffffffffffbarbarbarbarbarbarbarbarbarbarbarbarbarbarbarbarbarbarbarbarbarbarbarbarbarbarbarbarbarbarbarbar_foo",
            null,
            FUZZY
        );
    }

    [TestMethod]
    public void GoToSymbolExactMethodName84787()
    {
        var options = new FuzzyScoreOptions(true, true);
        Assert.IsNotNull(Fuzzy.FuzzyScoreAt(":get", 1, "get", 0, options));
    }

    [TestMethod]
    public void WrongHighlightAfterEmoji113404()
    {
        AssertMatches(
            "di",
            "\u2728div classname=\"\"></div>",
            "\u2728^d^iv classname=\"\"></div>",
            FUZZY
        );
        AssertMatches(
            "di",
            "adiv classname=\"\"></div>",
            "adiv classname=\"\"></^d^iv>",
            FUZZY
        );
    }

    [TestMethod]
    public void SuggestionIsHighlighted85826()
    {
        AssertMatches(
            "SemanticTokens",
            "SemanticTokensEdits",
            "^S^e^m^a^n^t^i^c^T^o^k^e^n^sEdits",
            FUZZY
        );
        AssertMatches(
            "SemanticTokens",
            "SemanticTokensEdits",
            "^S^e^m^a^n^t^i^c^T^o^k^e^n^sEdits",
            AGGRESSIVE
        );
    }

    [TestMethod]
    public void HighlightingTextInFrontOfCursor115250()
    {
        AssertMatches("lo", "log", "^l^og", FUZZY);
        AssertMatches(".lo", "log", "^l^og", ANY);
        AssertMatches(".", "log", "log", ANY);
    }

    [TestMethod]
    public void AnyScoreDoesNotRequireStrongFirstMatch()
    {
        AssertMatches("bar", "foobAr", "foo^b^A^r", ANY);
        AssertMatches("bar", "foobar", "foo^b^a^r", ANY);
    }

    [TestMethod]
    public void ConfigurableFullMatchBoost()
    {
        var prefix = "create";
        var a = "createModelServices";
        var b = "create";
        var boost = new FuzzyScoreOptions(true, true);
        var aBoost = Fuzzy.FuzzyScore(prefix, a, boost)!;
        var bBoost = Fuzzy.FuzzyScore(prefix, b, boost)!;
        Assert.IsTrue(aBoost.Score < bBoost.Score);

        var wordPrefix = "$(symbol-function) ";
        var aFullBoost = Fuzzy.FuzzyScoreAt(prefix, 0, wordPrefix + a, wordPrefix.Length, boost)!;
        var bFullBoost = Fuzzy.FuzzyScoreAt(prefix, 0, wordPrefix + b, wordPrefix.Length, boost)!;
        Assert.IsTrue(aFullBoost.Score < bFullBoost.Score);

        var noBoost = new FuzzyScoreOptions(true, false);
        var aScore = Fuzzy.FuzzyScore(prefix, a, noBoost)!;
        var bScore = Fuzzy.FuzzyScore(prefix, b, noBoost)!;
        Assert.AreEqual(aScore.Score, bScore.Score);
    }

    [TestMethod]
    public void WholeWordMatchOverFirstLetter147423()
    {
        AssertMatches("i", "machine/{id}", "machine/{^id}", FUZZY);
        AssertMatches("ok", "obobobf{ok}/user", "^obobobf{o^k}/user", FUZZY);
    }

    [TestMethod]
    public void MatchesAreUtf16Ranges()
    {
        // `𝔸` is two UTF-16 units, so `b` sits at unit 3.
        var score = Fuzzy.FuzzyScore("b", "\U0001D538_b", FuzzyScoreOptions.MonacoDefault)!;
        Assert.AreEqual(1, score.Matches.Count);
        Assert.AreEqual(new OffsetRange(3, 4), score.Matches[0]);
    }
}
