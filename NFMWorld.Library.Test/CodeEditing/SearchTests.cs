using NFMWorld.Reactor.CodeEditing;

namespace NFMWorld.Library.Test.CodeEditing;

[TestClass]
public class SearchTests
{
    private const string UsualWordSeparators = "`~!@#$%^&*()-=+[{]}\\|;:'\",.<>/?";

    private static string RegularText() => string.Join(
        "\n",
        "This is some foo - bar text which contains foo and bar - as in Barcelona.",
        "Now it begins a word fooBar and now it is caps Foo-isn't this great?",
        "And here's a dull line with nothing interesting in it",
        "It is also interesting if it's part of a word like amazingFooBar",
        "Again nothing interesting here"
    );

    private static (int Row, int Col, int EndRow, int EndCol) ToMonaco(Rope rope, OffsetRange range)
    {
        var a = rope.OffsetToPosition(range.Start);
        var b = rope.OffsetToPosition(range.End);

        return (a.Row + 1, a.Column + 1, b.Row + 1, b.Column + 1);
    }

    private static int FromMonaco(Rope rope, int line, int column) =>
        rope.PositionToOffset(new TextPosition(line - 1, column - 1));

    private static void AssertFindMatches(
        string text,
        string query,
        bool isRegex,
        bool matchCase,
        string? separators,
        params (int Row, int Col, int EndRow, int EndCol)[] expected
    )
    {
        var rope = new Rope(text);
        var data = new SearchParams(query, isRegex, matchCase, separators).Parse()!;
        var actual = Search.FindMatches(rope, data, new OffsetRange(0, rope.Length), 1000)
            .Select(match => ToMonaco(rope, match))
            .ToList();
        Assert.AreEqual(expected.Length, actual.Count, $"findMatches {query}");
        for (var i = 0; i < expected.Length; i++)
            Assert.AreEqual(expected[i], actual[i], $"findMatches {query}");

        var next = Search.FindNext(rope, data, 0) is { } nextRange
            ? ToMonaco(rope, nextRange)
            : ((int, int, int, int))(-1, -1, -1, -1);
        Assert.AreEqual(expected.Length > 0 ? expected[0] : (-1, -1, -1, -1), next, "findNextMatch from start");

        foreach (var e in expected)
        {
            var from = FromMonaco(rope, e.Row, e.Col);
            var found = Search.FindNext(rope, data, from) is { } range
                ? ToMonaco(rope, range)
                : ((int, int, int, int))(-1, -1, -1, -1);
            Assert.AreEqual(e, found, $"findNextMatch from {e}");
        }

        var previous = Search.FindPrevious(rope, data, rope.Length) is { } previousRange
            ? ToMonaco(rope, previousRange)
            : ((int, int, int, int))(-1, -1, -1, -1);
        Assert.AreEqual(expected.Length > 0 ? expected[^1] : (-1, -1, -1, -1), previous, "findPrevMatch from end");

        foreach (var e in expected)
        {
            var before = FromMonaco(rope, e.EndRow, e.EndCol);
            var found = Search.FindPrevious(rope, data, before) is { } range
                ? ToMonaco(rope, range)
                : ((int, int, int, int))(-1, -1, -1, -1);
            Assert.AreEqual(e, found, $"findPrevMatch from {e}");
        }
    }

    [TestMethod]
    public void SimpleCaseSensitiveAndWholeWords()
    {
        var text = RegularText();
        AssertFindMatches(
            text,
            "foo",
            false,
            false,
            null,
            (1, 14, 1, 17),
            (1, 44, 1, 47),
            (2, 22, 2, 25),
            (2, 48, 2, 51),
            (4, 59, 4, 62)
        );
        AssertFindMatches(
            text,
            "foo",
            false,
            true,
            null,
            (1, 14, 1, 17),
            (1, 44, 1, 47),
            (2, 22, 2, 25)
        );
        AssertFindMatches(
            text,
            "foo",
            false,
            false,
            UsualWordSeparators,
            (1, 14, 1, 17),
            (1, 44, 1, 47),
            (2, 48, 2, 51)
        );
    }

    [TestMethod]
    public void Anchors()
    {
        var text = RegularText();
        AssertFindMatches(
            text,
            "^",
            true,
            false,
            null,
            (1, 1, 1, 1),
            (2, 1, 2, 1),
            (3, 1, 3, 1),
            (4, 1, 4, 1),
            (5, 1, 5, 1)
        );
        AssertFindMatches(
            text,
            "$",
            true,
            false,
            null,
            (1, 74, 1, 74),
            (2, 69, 2, 69),
            (3, 54, 3, 54),
            (4, 65, 4, 65),
            (5, 31, 5, 31)
        );
        AssertFindMatches(
            text,
            ".*",
            true,
            false,
            null,
            (1, 1, 1, 74),
            (2, 1, 2, 69),
            (3, 1, 3, 54),
            (4, 1, 4, 65),
            (5, 1, 5, 31)
        );
        text = string.Join(
            "\n",
            "This is some foo - bar text which contains foo and bar - as in Barcelona.",
            "",
            "And here's a dull line with nothing interesting in it",
            "",
            "Again nothing interesting here"
        );
        AssertFindMatches(text, "^$", true, false, null, (2, 1, 2, 1), (4, 1, 4, 1));
    }

    [TestMethod]
    public void MultilineFinds()
    {
        var text = string.Join("\n", "Just some text text", "Just some text text", "some text again", "again some text");
        AssertFindMatches(text, "text\\n", true, false, null, (1, 16, 2, 1), (2, 16, 3, 1));
        AssertFindMatches(text, "text\\nJust", true, false, null, (1, 16, 2, 5));
        AssertFindMatches(text, "\\nagain", true, false, null, (3, 16, 4, 6));
        AssertFindMatches(text, ".*\\nJust.*\\n", true, false, null, (1, 1, 3, 1));
        text = string.Join("\n", "if", "else", "", "if", "else");
        AssertFindMatches(text, "^if\\nelse", true, false, null, (1, 1, 2, 5), (4, 1, 5, 5));
        text = string.Join("\n", "if", "", "else", "  ", "if", " ", "else");
        AssertFindMatches(text, "^\\s*$\\n", true, false, null, (2, 1, 3, 1), (4, 1, 5, 1), (6, 1, 7, 1));
        text = string.Join("\n", "a if b", "a", "ab", "eb");
        AssertFindMatches(text, "^a.*b$", true, false, null, (1, 1, 1, 7), (3, 1, 3, 3));
        text = string.Join("\n", "if", "else", "", "if", "elseif", "else");
        AssertFindMatches(text, "if\\nelse$", true, false, null, (1, 1, 2, 5), (5, 5, 6, 5));
        text = string.Join("\n", "Just some text text", "", "some text again", "", "again some text");
        AssertFindMatches(
            text,
            "^.*$",
            true,
            false,
            null,
            (1, 1, 1, 20),
            (2, 1, 2, 1),
            (3, 1, 3, 16),
            (4, 1, 4, 1),
            (5, 1, 5, 16)
        );
        text = string.Join("\n", "Just some text text", "some text text", "some text again", "again some text", "but not some");
        AssertFindMatches(text, "text\nsome", false, false, null, (1, 16, 2, 5), (2, 11, 3, 5));
    }

    [TestMethod]
    public void WholeWordNonLatinAndRegressions()
    {
        var text = string.Join("\n", "this is a bla text", "bla text", "bla");
        AssertFindMatches(text, "bla", false, false, UsualWordSeparators, (1, 11, 1, 14), (2, 1, 2, 4), (3, 1, 3, 4));
        text = string.Join("\n", "我想吃饭", "看雨");
        AssertFindMatches(text, "吃饭", false, false, UsualWordSeparators);
        text = string.Join("\n", "this is a foo bar", "foo bar foo");
        AssertFindMatches(text, "foo bar", false, false, UsualWordSeparators, (1, 11, 1, 18), (2, 1, 2, 8));
    }

    [TestMethod]
    public void IsMultilineRegexSourceCases()
    {
        Assert.IsFalse(Search.IsMultilineRegexSource("foo"));
        Assert.IsFalse(Search.IsMultilineRegexSource(""));
        Assert.IsFalse(Search.IsMultilineRegexSource("foo\\sbar"));
        Assert.IsFalse(Search.IsMultilineRegexSource("\\\\notnewline"));
        Assert.IsTrue(Search.IsMultilineRegexSource("foo\\nbar"));
        Assert.IsTrue(Search.IsMultilineRegexSource("foo\\nbar\\s"));
        Assert.IsTrue(Search.IsMultilineRegexSource("foo\\r\\n"));
        Assert.IsTrue(Search.IsMultilineRegexSource("\\n"));
        Assert.IsTrue(Search.IsMultilineRegexSource("foo\\W"));
        Assert.IsTrue(Search.IsMultilineRegexSource("foo\n"));
        Assert.IsTrue(Search.IsMultilineRegexSource("foo\r\n"));
    }

    [TestMethod]
    public void EmptyMatchesAdvance()
    {
        var rope = new Rope("10.243.30.10");
        var data = new SearchParams("\\d*", true, false, null).Parse()!;
        var actual = Search.FindMatches(rope, data, new OffsetRange(0, rope.Length), 100)
            .Select(match => ToMonaco(rope, match))
            .ToList();
        var expected = new (int, int, int, int)[]
        {
            (1, 1, 1, 3),
            (1, 3, 1, 3),
            (1, 4, 1, 7),
            (1, 7, 1, 7),
            (1, 8, 1, 10),
            (1, 10, 1, 10),
            (1, 11, 1, 13),
        };
        Assert.AreEqual(expected.Length, actual.Count);
        for (var i = 0; i < expected.Length; i++)
            Assert.AreEqual(expected[i], actual[i]);

        AssertFindMatches(
            "1\U0001F4BB1",
            "()",
            true,
            false,
            null,
            (1, 1, 1, 1),
            (1, 2, 1, 2),
            (1, 4, 1, 4),
            (1, 5, 1, 5)
        );
        AssertFindMatches(
            "1\U0001F431\u200D\U0001F4BB1",
            "()",
            true,
            false,
            null,
            (1, 1, 1, 1),
            (1, 2, 1, 2),
            (1, 4, 1, 4),
            (1, 5, 1, 5),
            (1, 7, 1, 7),
            (1, 8, 1, 8)
        );
    }

    [TestMethod]
    public void ParseSearchRequest()
    {
        Assert.IsNull(new SearchParams("", false, false, null).Parse());
        Assert.IsNull(new SearchParams("(", true, false, null).Parse());
        Assert.IsNotNull(new SearchParams("(", false, false, null).Parse());
    }

    [TestMethod]
    public void ReplacementPatterns()
    {
        var data = new SearchParams("(\\w+)@(\\w+)", true, false, null).Parse()!;
        Assert.AreEqual(
            "host:user (user@host) $",
            Search.ExpandReplacement(data, true, "user@host", new OffsetRange(0, 9), "$2:$1 ($&) $$")
        );
        Assert.AreEqual(
            "$1",
            Search.ExpandReplacement(data, false, "user@host", new OffsetRange(0, 9), "$1")
        );
        data = new SearchParams("(^a|b)(a)", true, true, null).Parse()!;
        Assert.AreEqual(
            "[b]",
            Search.ExpandReplacement(data, true, "xba", new OffsetRange(1, 3), "[$1]")
        );
    }
}
