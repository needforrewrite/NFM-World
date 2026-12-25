namespace NFMWorld.Library.Test.CodeEditing;

using NFMWorld.Reactor.CodeEditing;
using static NFMWorld.Library.Test.CodeEditing.CursorPositions;
using WordNavigationType = NFMWorld.Reactor.CodeEditing.WordNavigationType;

[TestClass]
public class CursorWordOperationsTests
{
    private static void CursorWordLeft(CursorTestEditor ed, bool select) =>
        ed.MoveWord(true, WordNavigationType.WordStartFast, select);

    // Monaco's test helper swaps the select/non-select commands; keep that.
    private static void CursorWordAccessibilityLeft(CursorTestEditor ed, bool select) =>
        ed.MoveWord(true, WordNavigationType.WordAccessibility, !select);

    private static void CursorWordAccessibilityRight(CursorTestEditor ed, bool select) =>
        ed.MoveWord(false, WordNavigationType.WordAccessibility, !select);

    private static void CursorWordStartLeft(CursorTestEditor ed, bool select) =>
        ed.MoveWord(true, WordNavigationType.WordStart, select);

    private static void CursorWordEndLeft(CursorTestEditor ed, bool select) =>
        ed.MoveWord(true, WordNavigationType.WordEnd, select);

    private static void CursorWordRight(CursorTestEditor ed, bool select) =>
        ed.MoveWord(false, WordNavigationType.WordEnd, select);

    private static void MoveWordEndRight(CursorTestEditor ed, bool select) =>
        ed.MoveWord(false, WordNavigationType.WordEnd, select);

    private static void MoveWordStartRight(CursorTestEditor ed, bool select) =>
        ed.MoveWord(false, WordNavigationType.WordStart, select);

    private static void DeleteWordWith(CursorTestEditor ed, bool left, WordNavigationType nav, bool heuristics) =>
        ed.Run((c, b, cur) => Typing.DeleteWord(c, b, cur, left, nav, heuristics));

    private static void DeleteWordLeft(CursorTestEditor ed) =>
        DeleteWordWith(ed, true, WordNavigationType.WordStart, true);

    private static void DeleteWordStartLeft(CursorTestEditor ed) =>
        DeleteWordWith(ed, true, WordNavigationType.WordStart, false);

    private static void DeleteWordEndLeft(CursorTestEditor ed) =>
        DeleteWordWith(ed, true, WordNavigationType.WordEnd, false);

    private static void DeleteWordRight(CursorTestEditor ed) =>
        DeleteWordWith(ed, false, WordNavigationType.WordEnd, true);

    private static void DeleteWordStartRight(CursorTestEditor ed) =>
        DeleteWordWith(ed, false, WordNavigationType.WordStart, false);

    private static void DeleteWordEndRight(CursorTestEditor ed) =>
        DeleteWordWith(ed, false, WordNavigationType.WordEnd, false);

    private static void DeleteInsideWord(CursorTestEditor ed, bool onlyWord) =>
        ed.Run((c, b, cur) => Typing.DeleteInsideWord(c, b, cur, onlyWord));

    private static void AssertStops(
        string expected,
        TextPosition initial,
        TextPosition stop,
        Action<CursorTestEditor> action
    ) =>
        AssertStopsWith(expected, initial, new CursorConfig(), action, ed => ed.Position == stop);

    private static void AssertStopsWith(
        string expected,
        TextPosition initial,
        CursorConfig config,
        Action<CursorTestEditor> action,
        Func<CursorTestEditor, bool> stop
    )
    {
        var (text, _) = CursorWordTestUtils.DeserializePipePositions(expected);
        var actualStops = CursorWordTestUtils.TestRepeatedActionAndExtractPositions(
            text,
            initial,
            config,
            action,
            ed => ed.Position,
            stop
        );
        Assert.AreEqual(expected, CursorWordTestUtils.SerializePipePositions(text, actualStops));
    }

    private static void AssertDeleteLeftStops(
        string expected,
        TextPosition initial,
        CursorConfig config,
        Action<CursorTestEditor> action
    ) =>
        AssertStopsWith(expected, initial, config, action, ed => ed.Value.Length == 0);

    private static void AssertDeleteRightStops(
        string expected,
        CursorConfig config,
        Action<CursorTestEditor> action
    )
    {
        var (text, _) = CursorWordTestUtils.DeserializePipePositions(expected);
        var len = text.Length;
        var actualStops = CursorWordTestUtils.TestRepeatedActionAndExtractPositions(
            text,
            Pos(1, 1),
            config,
            action,
            ed => Pos(1, len - ed.Value.Length + 1),
            ed => ed.Value.Length == 0
        );
        Assert.AreEqual(expected, CursorWordTestUtils.SerializePipePositions(text, actualStops));
    }

    private static readonly string[] Lines =
    [
        "    \tMy First Line\t ",
        "\tMy Second Line",
        "    Third Line🐶",
        "",
        "1",
    ];

    [TestMethod]
    public void CursorWordLeftSimple()
    {
        var expected = string.Join(
            "\n",
            "|    \t|My |First |Line\t ",
            "|\t|My |Second |Line",
            "|    |Third |Line🐶",
            "|",
            "|1"
        );
        AssertStops(expected, Pos(1000, 1000), Pos(1, 1), ed => CursorWordLeft(ed, false));
    }

    [TestMethod]
    public void CursorWordLeftWithSelection()
    {
        var editor = CursorTestEditor.Lines(Lines);
        editor.SetPosition(5, 2);
        CursorWordLeft(editor, true);
        editor.AssertSelection(Sel(5, 2, 5, 1));
    }

    [TestMethod]
    public void CursorWordLeftIssue832() =>
        AssertStops(
            "|   |/* |Just |some   |more   |text |a|+= |3 |+|5-|3 |+ |7 |*/  ",
            Pos(1000, 1000),
            Pos(1, 1),
            ed => CursorWordLeft(ed, false)
        );

    [TestMethod]
    public void CursorWordLeftIssue48046WordSelectionDoesntWorkAsUsual() =>
        AssertStops("|deep.|object.|property", Pos(1, 21), Pos(1, 1), ed => CursorWordLeft(ed, false));

    [TestMethod]
    public void CursorWordLeftDoesNotRecognizeWords() =>
        AssertStops("|/* |これはテストです |/*", Pos(1000, 1000), Pos(1, 1), ed => CursorWordLeft(ed, true));

    [TestMethod]
    public void CursorWordLeftIssue169904CursorsOutOfSync()
    {
        var text = new[]
        {
            ".grid1 {",
            "  display: grid;",
            "  grid-template-columns:",
            "    [full-start] minmax(1em, 1fr)",
            "    [main-start] minmax(0, 40em) [main-end]",
            "    minmax(1em, 1fr) [full-end];",
            "}",
            ".grid2 {",
            "  display: grid;",
            "  grid-template-columns:",
            "    [full-start] minmax(1em, 1fr)",
            "    [main-start] minmax(0, 40em) [main-end] minmax(1em, 1fr) [full-end];",
            "}",
        };
        var editor = CursorTestEditor.Lines(text);
        editor.SetSelections(
            Sel(5, 44, 5, 44),
            Sel(6, 32, 6, 32),
            Sel(12, 44, 12, 44),
            Sel(12, 72, 12, 72)
        );
        CursorWordLeft(editor, false);
        editor.AssertSelections(
            Sel(5, 43, 5, 43),
            Sel(6, 31, 6, 31),
            Sel(12, 43, 12, 43),
            Sel(12, 71, 12, 71)
        );
    }

    [TestMethod]
    public void CursorWordLeftSelectIssue74369() =>
        AssertStops("|this.|is.|a.|test", Pos(1, 15), Pos(1, 1), ed => CursorWordLeft(ed, true));

    [TestMethod]
    public void CursorWordStartLeft() =>
        AssertStops(
            "|   |/* |Just |some   |more   |text |a|+= |3 |+|5|-|3 |+ |7 |*/  ",
            Pos(1000, 1000),
            Pos(1, 1),
            ed => CursorWordStartLeft(ed, false)
        );

    [TestMethod]
    public void CursorWordStartLeftIssue51119() =>
        AssertStops(
            "|this|.|is|.|a|.|test",
            Pos(1000, 1000),
            Pos(1, 1),
            ed => CursorWordStartLeft(ed, false)
        );

    [TestMethod]
    public void Issue51275CursorWordStartLeftDoesNotPushUndoRedoStackElement()
    {
        var editor = new CursorTestEditor("");
        editor.TypeKeyboard("foo bar baz");
        Assert.AreEqual("foo bar baz", editor.Value);

        CursorWordStartLeft(editor, false);
        CursorWordStartLeft(editor, false);
        editor.TypeKeyboard("q");

        Assert.AreEqual("foo qbar baz", editor.Value);

        editor.Undo();
        Assert.AreEqual("foo bar baz", editor.Value);
    }

    [TestMethod]
    public void CursorWordEndLeft() =>
        AssertStops(
            "|   /*| Just| some|   more|   text| a|+=| 3| +|5|-|3| +| 7| */|  ",
            Pos(1000, 1000),
            Pos(1, 1),
            ed => CursorWordEndLeft(ed, false)
        );

    [TestMethod]
    public void CursorWordRightSimple()
    {
        var expected = string.Join(
            "\n",
            "    \tMy| First| Line|\t |",
            "\tMy| Second| Line|",
            "    Third| Line🐶|",
            "|",
            "1|"
        );
        AssertStops(expected, Pos(1, 1), Pos(5, 2), ed => CursorWordRight(ed, false));
    }

    [TestMethod]
    public void CursorWordRightSelection()
    {
        var editor = CursorTestEditor.Lines(Lines);
        editor.SetPosition(1, 1);
        CursorWordRight(editor, true);
        editor.AssertSelection(Sel(1, 1, 1, 8));
    }

    [TestMethod]
    public void CursorWordRightIssue832() =>
        AssertStops(
            "   /*| Just| some|   more|   text| a|+=| 3| +5|-3| +| 7| */|  |",
            Pos(1, 1),
            Pos(1, 50),
            ed => CursorWordRight(ed, false)
        );

    [TestMethod]
    public void CursorWordRightIssue41199() =>
        AssertStops("console|.log|(err|)|", Pos(1, 1), Pos(1, 17), ed => CursorWordRight(ed, false));

    [TestMethod]
    public void CursorWordRightDoesNotRecognizeWords() =>
        AssertStops("/*| これはテストです|/*|", Pos(1, 1), Pos(1, 14), ed => CursorWordRight(ed, false));

    [TestMethod]
    public void MoveWordEndRight() =>
        AssertStops(
            "   /*| Just| some|   more|   text| a|+=| 3| +5|-3| +| 7| */|  |",
            Pos(1, 1),
            Pos(1, 50),
            ed => MoveWordEndRight(ed, false)
        );

    [TestMethod]
    public void MoveWordStartRight() =>
        AssertStops(
            "   |/* |Just |some   |more   |text |a|+= |3 |+|5|-|3 |+ |7 |*/  |",
            Pos(1, 1),
            Pos(1, 50),
            ed => MoveWordStartRight(ed, false)
        );

    [TestMethod]
    public void Issue51119CursorWordStartRightRegression() =>
        AssertStops("this|.|is|.|a|.|test|", Pos(1, 1), Pos(1, 15), ed => MoveWordStartRight(ed, false));

    [TestMethod]
    public void Issue64810CursorWordStartRightSkipsFirstWordAfterNewline() =>
        AssertStops(
            string.Join("\n", "Hello |World|", "|Hei |mailman|"),
            Pos(1, 1),
            Pos(2, 12),
            ed => MoveWordStartRight(ed, false)
        );

    [TestMethod]
    public void CursorWordAccessibilityLeft() =>
        AssertStops(
            "|   /* |Just |some   |more   |text |a+= |3 +|5-|3 + |7 */  ",
            Pos(1000, 1000),
            Pos(1, 1),
            ed => CursorWordAccessibilityLeft(ed, false)
        );

    [TestMethod]
    public void CursorWordAccessibilityRight() =>
        AssertStops(
            "   /* |Just |some   |more   |text |a+= |3 +|5-|3 + |7 */  |",
            Pos(1, 1),
            Pos(1, 50),
            ed => CursorWordAccessibilityRight(ed, false)
        );

    [TestMethod]
    public void DeleteWordLeftForNonEmptySelection()
    {
        var editor = CursorTestEditor.Lines(Lines);
        editor.SetSelection(Sel(3, 7, 3, 9));
        DeleteWordLeft(editor);
        Assert.AreEqual("    Thd Line🐶", editor.Line(3));
        Assert.AreEqual(Pos(3, 7), editor.Position);
    }

    [TestMethod]
    public void DeleteWordLeftForCursorAtBeginningOfDocument()
    {
        var editor = CursorTestEditor.Lines(Lines);
        editor.SetPosition(1, 1);
        DeleteWordLeft(editor);
        Assert.AreEqual("    \tMy First Line\t ", editor.Line(1));
        Assert.AreEqual(Pos(1, 1), editor.Position);
    }

    [TestMethod]
    public void DeleteWordLeftForCursorAtEndOfWhitespace()
    {
        var editor = CursorTestEditor.Lines(Lines);
        editor.SetPosition(3, 11);
        DeleteWordLeft(editor);
        Assert.AreEqual("    Line🐶", editor.Line(3));
        Assert.AreEqual(Pos(3, 5), editor.Position);
    }

    [TestMethod]
    public void DeleteWordLeftForCursorJustBehindAWord()
    {
        var editor = CursorTestEditor.Lines(Lines);
        editor.SetPosition(2, 11);
        DeleteWordLeft(editor);
        Assert.AreEqual("\tMy  Line", editor.Line(2));
        Assert.AreEqual(Pos(2, 5), editor.Position);
    }

    [TestMethod]
    public void DeleteWordLeftForCursorInsideOfAWord()
    {
        var editor = CursorTestEditor.Lines(Lines);
        editor.SetPosition(1, 12);
        DeleteWordLeft(editor);
        Assert.AreEqual("    \tMy st Line\t ", editor.Line(1));
        Assert.AreEqual(Pos(1, 9), editor.Position);
    }

    [TestMethod]
    public void DeleteWordRightForNonEmptySelection()
    {
        var editor = CursorTestEditor.Lines(Lines);
        editor.SetSelection(Sel(3, 7, 3, 9));
        DeleteWordRight(editor);
        Assert.AreEqual("    Thd Line🐶", editor.Line(3));
        Assert.AreEqual(Pos(3, 7), editor.Position);
    }

    [TestMethod]
    public void DeleteWordRightForCursorAtEndOfDocument()
    {
        var editor = CursorTestEditor.Lines(Lines);
        editor.SetPosition(5, 3);
        DeleteWordRight(editor);
        Assert.AreEqual("1", editor.Line(5));
        Assert.AreEqual(Pos(5, 2), editor.Position);
    }

    [TestMethod]
    public void DeleteWordRightForCursorAtBegginingOfWhitespace()
    {
        var editor = CursorTestEditor.Lines(Lines);
        editor.SetPosition(3, 1);
        DeleteWordRight(editor);
        Assert.AreEqual("Third Line🐶", editor.Line(3));
        Assert.AreEqual(Pos(3, 1), editor.Position);
    }

    [TestMethod]
    public void DeleteWordRightForCursorJustBeforeAWord()
    {
        var editor = CursorTestEditor.Lines(Lines);
        editor.SetPosition(2, 5);
        DeleteWordRight(editor);
        Assert.AreEqual("\tMy  Line", editor.Line(2));
        Assert.AreEqual(Pos(2, 5), editor.Position);
    }

    [TestMethod]
    public void DeleteWordRightForCursorInsideOfAWord()
    {
        var editor = CursorTestEditor.Lines(Lines);
        editor.SetPosition(1, 11);
        DeleteWordRight(editor);
        Assert.AreEqual("    \tMy Fi Line\t ", editor.Line(1));
        Assert.AreEqual(Pos(1, 11), editor.Position);
    }

    [TestMethod]
    public void DeleteWordLeftIssue832() =>
        AssertDeleteLeftStops(
            "|   |/* |Just |some |text |a|+= |3 |+|5 |*/|  ",
            Pos(1000, 10000),
            new CursorConfig(),
            DeleteWordLeft
        );

    [TestMethod]
    public void DeleteWordStartLeft() =>
        AssertDeleteLeftStops(
            "|   |/* |Just |some |text |a|+= |3 |+|5 |*/  ",
            Pos(1000, 10000),
            new CursorConfig(),
            DeleteWordStartLeft
        );

    [TestMethod]
    public void DeleteWordEndLeft() =>
        AssertDeleteLeftStops(
            "|   /*| Just| some| text| a|+=| 3| +|5| */|  ",
            Pos(1000, 10000),
            new CursorConfig(),
            DeleteWordEndLeft
        );

    [TestMethod]
    public void DeleteWordLeftIssue24947()
    {
        foreach (var action in new Action<CursorTestEditor>[] { DeleteWordLeft, DeleteWordStartLeft, DeleteWordEndLeft })
        {
            var editor = CursorTestEditor.Lines("{", "}");
            editor.SetPosition(2, 1);
            action(editor);
            Assert.AreEqual("{}", editor.Line(1));
        }
    }

    [TestMethod]
    public void DeleteWordRightIssue832() =>
        AssertDeleteRightStops(
            "   |/*| |Just| |some| |text| |a|+=| |3| |+|5|-|3| |*/|  |",
            new CursorConfig(),
            DeleteWordRight
        );

    [TestMethod]
    public void DeleteWordRightIssue3882()
    {
        foreach (var action in new Action<CursorTestEditor>[] { DeleteWordRight, DeleteWordStartRight, DeleteWordEndRight })
        {
            var editor = CursorTestEditor.Lines("public void Add( int x,", "                 int y )");
            editor.SetPosition(1, 24);
            action(editor);
            Assert.AreEqual("public void Add( int x,int y )", editor.Line(1), "001");
        }
    }

    [TestMethod]
    public void DeleteWordStartRight() =>
        AssertDeleteRightStops(
            "   |/* |Just |some |text |a|+= |3 |+|5|-|3 |*/  |",
            new CursorConfig(),
            DeleteWordStartRight
        );

    [TestMethod]
    public void DeleteWordEndRight() =>
        AssertDeleteRightStops(
            "   /*| Just| some| text| a|+=| 3| +|5|-|3| */|  |",
            new CursorConfig(),
            DeleteWordEndRight
        );

    [TestMethod]
    public void DeleteWordRightIssue38821CtrlDeleteAtEndOfLine()
    {
        var editor = CursorTestEditor.Lines("A line with text.", "   And another one");
        editor.SetPosition(1, 18);
        DeleteWordRight(editor);
        Assert.AreEqual("A line with text.And another one", editor.Line(1), "001");
    }

    [TestMethod]
    public void DeleteWordLeftIssue38822CtrlDeleteAtEndOfLine()
    {
        var editor = CursorTestEditor.Lines("A line with text.", "   And another one");
        editor.SetPosition(2, 1);
        DeleteWordLeft(editor);
        Assert.AreEqual("A line with text.   And another one", editor.Line(1), "001");
    }

    [TestMethod]
    public void DeleteInsideWordEmptyLine()
    {
        var editor = CursorTestEditor.Lines("Line1", "", "Line2");
        editor.SetPosition(2, 1);
        DeleteInsideWord(editor, false);
        Assert.AreEqual("Line1\nLine2", editor.Value);
    }

    [TestMethod]
    public void DeleteInsideWordInWhitespace1()
    {
        var editor = CursorTestEditor.Lines("Just  some text.");
        editor.SetPosition(1, 6);
        DeleteInsideWord(editor, false);
        Assert.AreEqual("Justsome text.", editor.Value);
    }

    [TestMethod]
    public void DeleteInsideWordInWhitespace2()
    {
        var editor = CursorTestEditor.Lines("Just     some text.");
        editor.SetPosition(1, 6);
        DeleteInsideWord(editor, false);
        Assert.AreEqual("Justsome text.", editor.Value);
    }

    private static void AssertDeleteInsideWordSequence(string text, int column, string[] expected)
    {
        var editor = new CursorTestEditor(text);
        editor.SetPosition(1, column);

        foreach (var value in expected)
        {
            DeleteInsideWord(editor, false);
            Assert.AreEqual(value, editor.Value);
        }
    }

    [TestMethod]
    public void DeleteInsideWordInWhitespace3() =>
        AssertDeleteInsideWordSequence(
            "Just     \"some text.",
            6,
            ["Just\"some text.", "\"some text.", "some text.", "text.", ".", "", ""]
        );

    [TestMethod]
    public void DeleteInsideWordInNonWords() =>
        AssertDeleteInsideWordSequence(
            "x=3+4+5+6",
            7,
            ["x=3+45+6", "x=3++6", "x=36", "x=", "x", "", ""]
        );

    [TestMethod]
    public void DeleteInsideWordInWords1() =>
        AssertDeleteInsideWordSequence(
            "This is interesting",
            7,
            ["This interesting", "This", "", ""]
        );

    [TestMethod]
    public void DeleteInsideWordInWords2() =>
        AssertDeleteInsideWordSequence(
            "This  is  interesting",
            7,
            ["This  interesting", "This", "", ""]
        );

    [TestMethod]
    public void DeleteInsideWordOnlyWordDoesNotDeleteWhitespaceBeforeLastWord()
    {
        var editor = new CursorTestEditor("hello world");
        editor.SetPosition(1, 9);
        DeleteInsideWord(editor, true);
        Assert.AreEqual("hello ", editor.Value);
    }

    [TestMethod]
    public void DeleteInsideWordOnlyWordDeletesJustTheWord()
    {
        var editor = new CursorTestEditor("This is interesting");
        editor.SetPosition(1, 7);
        DeleteInsideWord(editor, true);
        Assert.AreEqual("This  interesting", editor.Value);
    }
}
