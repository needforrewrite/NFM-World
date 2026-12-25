namespace NFMWorld.Library.Test.CodeEditing;

using NFMWorld.Reactor.CodeEditing;
using static NFMWorld.Library.Test.CodeEditing.CursorPositions;

[TestClass]
public class CursorWordPartOperationsTests
{
    private static void CursorWordPartLeft(CursorTestEditor ed) =>
        ed.MoveCursors(MoveCommand.WordPartLeft, false);

    private static void CursorWordPartRight(CursorTestEditor ed) =>
        ed.MoveCursors(MoveCommand.WordPartRight, false);

    private static void DeleteWordPartLeft(CursorTestEditor ed) =>
        ed.Run((c, b, cur) => Typing.DeleteWordPart(c, b, cur, true));

    private static void DeleteWordPartRight(CursorTestEditor ed) =>
        ed.Run((c, b, cur) => Typing.DeleteWordPart(c, b, cur, false));

    /// <summary>Default separators sans <c>$-%~</c>, plus <c>·</c>.</summary>
    private static CursorConfig KebabConfig() => new()
    {
        WordSeparators = "!\"#&'()*+,./:;<=>?@[\\]^`{|}·",
    };

    private static void AssertStops(
        string expected,
        TextPosition initial,
        TextPosition stop,
        CursorConfig config,
        Action<CursorTestEditor> action
    )
    {
        var (text, _) = CursorWordTestUtils.DeserializePipePositions(expected);
        var actual = CursorWordTestUtils.TestRepeatedActionAndExtractPositions(
            text,
            initial,
            config,
            action,
            ed => ed.Position,
            ed => ed.Position == stop
        );
        Assert.AreEqual(expected, CursorWordTestUtils.SerializePipePositions(text, actual));
    }

    private static void AssertDeleteLeftStops(string expected, TextPosition initial, CursorConfig config)
    {
        var (text, _) = CursorWordTestUtils.DeserializePipePositions(expected);
        var actual = CursorWordTestUtils.TestRepeatedActionAndExtractPositions(
            text,
            initial,
            config,
            DeleteWordPartLeft,
            ed => ed.Position,
            ed => ed.Value.Length == 0
        );
        Assert.AreEqual(expected, CursorWordTestUtils.SerializePipePositions(text, actual));
    }

    private static void AssertDeleteRightStops(string expected, CursorConfig config)
    {
        var (text, _) = CursorWordTestUtils.DeserializePipePositions(expected);
        var len = text.Length;
        var actual = CursorWordTestUtils.TestRepeatedActionAndExtractPositions(
            text,
            Pos(1, 1),
            config,
            DeleteWordPartRight,
            ed => Pos(1, len - ed.Value.Length + 1),
            ed => ed.Value.Length == 0
        );
        Assert.AreEqual(expected, CursorWordTestUtils.SerializePipePositions(text, actual));
    }

    [TestMethod]
    public void CursorWordPartLeftBasic()
    {
        var expected = string.Join(
            "\n",
            "|start| |line|",
            "|this|Is|A|Camel|Case|Var|  |this_|is_|a_|snake_|case_|var| |THIS_|IS_|CAPS_|SNAKE| |this_|IS|Mixed|Use|",
            "|end| |line"
        );
        AssertStops(expected, Pos(1000, 1000), Pos(1, 1), new CursorConfig(), CursorWordPartLeft);
    }

    [TestMethod]
    public void CursorWordPartLeftIssue53899Whitespace() =>
        AssertStops(
            "|myvar| |=| |'|demonstration|     |of| |selection| |with| |space|'",
            Pos(1000, 1000),
            Pos(1, 1),
            new CursorConfig(),
            CursorWordPartLeft
        );

    [TestMethod]
    public void CursorWordPartLeftIssue53899Underscores() =>
        AssertStops(
            "|myvar| |=| |'|demonstration_____|of| |selection| |with| |space|'",
            Pos(1000, 1000),
            Pos(1, 1),
            new CursorConfig(),
            CursorWordPartLeft
        );

    [TestMethod]
    public void CursorWordPartRightBasic()
    {
        var expected = string.Join(
            "\n",
            "start| |line|",
            "|this|Is|A|Camel|Case|Var|  |this|_is|_a|_snake|_case|_var| |THIS|_IS|_CAPS|_SNAKE| |this|_IS|Mixed|Use|",
            "|end| |line|"
        );
        AssertStops(expected, Pos(1, 1), Pos(3, 9), new CursorConfig(), CursorWordPartRight);
    }

    [TestMethod]
    public void CursorWordPartRightIssue53899Whitespace() =>
        AssertStops(
            "myvar| |=| |'|demonstration|     |of| |selection| |with| |space|'|",
            Pos(1, 1),
            Pos(1, 52),
            new CursorConfig(),
            CursorWordPartRight
        );

    [TestMethod]
    public void CursorWordPartRightIssue53899Underscores() =>
        AssertStops(
            "myvar| |=| |'|demonstration|_____of| |selection| |with| |space|'|",
            Pos(1, 1),
            Pos(1, 52),
            new CursorConfig(),
            CursorWordPartRight
        );

    [TestMethod]
    public void CursorWordPartRightIssue53899SecondCase()
    {
        var expected = string.Join(
            "\n",
            ";| |--| |1|",
            "|;|        |--| |2|",
            "|;|    |#|3|",
            "|;|   |#|4|"
        );
        AssertStops(expected, Pos(1, 1), Pos(4, 7), new CursorConfig(), CursorWordPartRight);
    }

    [TestMethod]
    public void Issue93239CursorWordPartRight() =>
        AssertStops("foo|_bar|", Pos(1, 1), Pos(1, 8), new CursorConfig(), CursorWordPartRight);

    [TestMethod]
    public void Issue93239CursorWordPartLeft() =>
        AssertStops("|foo_|bar", Pos(1, 8), Pos(1, 1), new CursorConfig(), CursorWordPartLeft);

    [TestMethod]
    public void DeleteWordPartLeftBasic() =>
        AssertDeleteLeftStops(
            "|   |/*| |Just| |some| |text| |a|+=| |3| |+|5|-|3| |*/|  |this|Is|A|Camel|Case|Var|  |this_|is_|a_|snake_|case_|var| |THIS_|IS_|CAPS_|SNAKE| |this_|IS|Mixed|Use",
            Pos(1, 1000),
            new CursorConfig()
        );

    [TestMethod]
    public void DeleteWordPartRightBasic() =>
        AssertDeleteRightStops(
            "   |/*| |Just| |some| |text| |a|+=| |3| |+|5|-|3| |*/|  |this|Is|A|Camel|Case|Var|  |this|_is|_a|_snake|_case|_var| |THIS|_IS|_CAPS|_SNAKE| |this|_IS|Mixed|Use|",
            new CursorConfig()
        );

    [TestMethod]
    public void Issue158667CursorWordPartLeftStopsAtDash() =>
        AssertStops(
            "|this-|is-|a-|kebab-|case-|var| |THIS-|IS-|CAPS-|KEBAB| |this-|IS|Mixed|Use",
            Pos(1000, 1000),
            Pos(1, 1),
            KebabConfig(),
            CursorWordPartLeft
        );

    [TestMethod]
    public void Issue158667CursorWordPartRightStopsAtDash() =>
        AssertStops(
            "this|-is|-a|-kebab|-case|-var| |THIS|-IS|-CAPS|-KEBAB| |this|-IS|Mixed|Use|",
            Pos(1, 1),
            Pos(1, 60),
            KebabConfig(),
            CursorWordPartRight
        );

    [TestMethod]
    public void Issue158667DeleteWordPartLeftStopsAtDash() =>
        AssertDeleteLeftStops(
            "|this-|is-|a-|kebab-|case-|var| |THIS-|IS-|CAPS-|KEBAB| |this-|IS|Mixed|Use",
            Pos(1000, 1000),
            KebabConfig()
        );

    [TestMethod]
    public void Issue158667DeleteWordPartRightStopsAtDash() =>
        AssertDeleteRightStops(
            "this|-is|-a|-kebab|-case|-var| |THIS|-IS|-CAPS|-KEBAB| |this|-IS|Mixed|Use|",
            KebabConfig()
        );
}
