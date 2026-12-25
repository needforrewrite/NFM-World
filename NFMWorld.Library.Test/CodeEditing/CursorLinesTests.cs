namespace NFMWorld.Library.Test.CodeEditing;

using NFMWorld.Reactor.CodeEditing;
using static NFMWorld.Library.Test.CodeEditing.CursorPositions;

[TestClass]
public class CursorLinesTests
{
    private enum LinesCommand
    {
        CopyDown,
        CopyUp,
        MoveDown,
        MoveUp,
    }

    private static void TestLinesCommand(
        LinesCommand command,
        string[] lines,
        Selection selection,
        string[] expectedLines,
        Selection expectedSelection
    )
    {
        var editor = CursorTestEditor.Lines(lines);
        editor.SetSelections(selection);
        editor.Run((c, b, cur) => command switch
        {
            LinesCommand.CopyDown => Lines.CopyLinesDown(c, b, cur),
            LinesCommand.CopyUp => Lines.CopyLinesUp(c, b, cur),
            LinesCommand.MoveDown => Lines.MoveLinesDown(c, b, cur),
            _ => Lines.MoveLinesUp(c, b, cur),
        });
        Assert.AreEqual(string.Join("\n", expectedLines), editor.Value);
        editor.AssertSelection(expectedSelection);
    }

    private static void DeleteAllLeft(CursorTestEditor editor) =>
        editor.Run((c, b, cur) => Typing.DeleteAllLeft(c, b, cur));

    [TestMethod]
    public void DeleteAllLeftShouldDeleteToTheLeftOfTheCursor()
    {
        var editor = CursorTestEditor.Lines("one", "two", "three");
        editor.SetSelection(Sel(1, 2, 1, 2));
        DeleteAllLeft(editor);
        Assert.AreEqual("ne", editor.Line(1));

        editor.SetSelections(Sel(2, 2, 2, 2), Sel(3, 2, 3, 2));
        DeleteAllLeft(editor);
        Assert.AreEqual("wo", editor.Line(2));
        Assert.AreEqual("hree", editor.Line(3));
    }

    [TestMethod]
    public void DeleteAllLeftShouldJumpToThePreviousLineWhenOnFirstColumn()
    {
        var editor = CursorTestEditor.Lines("one", "two", "three");
        editor.SetSelection(Sel(2, 1, 2, 1));
        DeleteAllLeft(editor);
        Assert.AreEqual("onetwo", editor.Line(1));

        editor.SetSelections(Sel(1, 1, 1, 1), Sel(2, 1, 2, 1));
        DeleteAllLeft(editor);
        Assert.AreEqual("onetwothree", editor.Line(1));
        Assert.AreEqual(1, editor.LineCount);

        editor.SetSelection(Sel(1, 1, 1, 1));
        DeleteAllLeft(editor);
        Assert.AreEqual("onetwothree", editor.Line(1));
    }

    [TestMethod]
    public void DeleteAllLeftShouldKeepDeletingLinesInMultiCursorMode()
    {
        var editor = CursorTestEditor.Lines(
            "hi my name is Carlos Matos",
            "BCC",
            "waso waso waso",
            "my wife doesnt believe in me",
            "nonononono",
            "bitconneeeect"
        );
        var beforeSecondWasoSelection = Sel(3, 5, 3, 5);
        var endOfBccSelection = Sel(2, 4, 2, 4);
        var endOfNonono = Sel(5, 11, 5, 11);
        editor.SetSelections(beforeSecondWasoSelection, endOfBccSelection, endOfNonono);

        DeleteAllLeft(editor);
        Assert.AreEqual("", editor.Line(2));
        Assert.AreEqual(" waso waso", editor.Line(3));
        Assert.AreEqual("", editor.Line(5));
        editor.AssertSelections(Sel(3, 1, 3, 1), Sel(2, 1, 2, 1), Sel(5, 1, 5, 1));

        DeleteAllLeft(editor);
        Assert.AreEqual("hi my name is Carlos Matos waso waso", editor.Line(1));
        editor.AssertSelections(Sel(1, 27, 1, 27), Sel(2, 29, 2, 29));
    }

    [TestMethod]
    public void DeleteAllLeftShouldWorkInMultiCursorMode()
    {
        var editor = CursorTestEditor.Lines(
            "hello",
            "world",
            "hello world",
            "hello",
            "bonjour",
            "hola",
            "world",
            "hello world"
        );
        editor.SetSelections(Sel(1, 2, 1, 2), Sel(1, 4, 1, 4));
        DeleteAllLeft(editor);
        Assert.AreEqual("lo", editor.Line(1));

        editor.SetSelections(Sel(2, 2, 2, 2), Sel(2, 4, 2, 5));
        DeleteAllLeft(editor);
        Assert.AreEqual("d", editor.Line(2));

        editor.SetSelections(Sel(3, 2, 3, 5), Sel(3, 7, 3, 7));
        DeleteAllLeft(editor);
        Assert.AreEqual("world", editor.Line(3));

        editor.SetSelections(Sel(4, 3, 4, 3), Sel(4, 5, 5, 4));
        DeleteAllLeft(editor);
        Assert.AreEqual("jour", editor.Line(4));

        editor.SetSelections(Sel(5, 3, 6, 3), Sel(6, 5, 7, 5), Sel(7, 7, 7, 7));
        DeleteAllLeft(editor);
        Assert.AreEqual("world", editor.Line(5));
    }

    [TestMethod]
    public void DeleteAllLeftIssue36234ShouldPushUndoStop()
    {
        var editor = CursorTestEditor.Lines("one", "two", "three");
        editor.SetSelection(Sel(1, 1, 1, 1));

        editor.TypeRaw("Typing some text here on line ");
        Assert.AreEqual("Typing some text here on line one", editor.Line(1));
        editor.AssertSelection(Sel(1, 31, 1, 31));

        DeleteAllLeft(editor);
        Assert.AreEqual("one", editor.Line(1));
        editor.AssertSelection(Sel(1, 1, 1, 1));

        editor.Undo();
        Assert.AreEqual("Typing some text here on line one", editor.Line(1));
        editor.AssertSelection(Sel(1, 31, 1, 31));
    }

    private static readonly string[] InsertLineText = ["First line", "Second line", "Third line"];

    [TestMethod]
    public void InsertLineBeforeAction()
    {
        void Check(int line, int column, Selection expectedSelection, string[] expected)
        {
            var editor = CursorTestEditor.Lines(InsertLineText);
            editor.SetPosition(line, column);
            editor.Run((c, b, cur) => Lines.InsertLineAbove(c, b, cur));
            editor.AssertSelection(expectedSelection);
            for (var i = 0; i < expected.Length; i++)
                Assert.AreEqual(expected[i], editor.Line(i + 1));
        }

        Check(1, 3, Sel(1, 1, 1, 1), ["", "First line", "Second line", "Third line"]);
        Check(2, 3, Sel(2, 1, 2, 1), ["First line", "", "Second line", "Third line"]);
        Check(3, 3, Sel(3, 1, 3, 1), ["First line", "Second line", "", "Third line"]);
    }

    [TestMethod]
    public void InsertLineAfterAction()
    {
        void Check(int line, int column, Selection expectedSelection, string[] expected)
        {
            var editor = CursorTestEditor.Lines(InsertLineText);
            editor.SetPosition(line, column);
            editor.Run((c, b, cur) => Lines.InsertLineBelow(c, b, cur));
            editor.AssertSelection(expectedSelection);
            for (var i = 0; i < expected.Length; i++)
                Assert.AreEqual(expected[i], editor.Line(i + 1));
        }

        Check(1, 3, Sel(2, 1, 2, 1), ["First line", "", "Second line", "Third line"]);
        Check(2, 3, Sel(3, 1, 3, 1), ["First line", "Second line", "", "Third line"]);
        Check(3, 3, Sel(4, 1, 4, 1), ["First line", "Second line", "Third line", ""]);
    }

    [TestMethod]
    public void Bug18276IndentationBrokenWhenSelectionIsEmpty()
    {
        var editor = CursorTestEditor.Lines("function baz() {");
        editor.Config.InsertSpaces = false;
        editor.SetPosition(1, 2);

        editor.IndentLines();
        Assert.AreEqual("\tfunction baz() {", editor.Line(1));
        editor.AssertSelection(Sel(1, 3, 1, 3));

        editor.Tab();
        Assert.AreEqual("\tf\tunction baz() {", editor.Line(1));
    }

    [TestMethod]
    public void Issue80736IndentingAtTheStartOfALineDoesNotSelectTheAddedIndent()
    {
        var editor = CursorTestEditor.Lines("Some text");
        editor.Config.InsertSpaces = false;
        editor.SetPosition(1, 1);

        editor.IndentLines();
        Assert.AreEqual("\tSome text", editor.Line(1));
        editor.AssertSelection(Sel(1, 2, 1, 2));
    }

    [TestMethod]
    public void IndentingOnEmptyLineShouldMoveCursor()
    {
        var editor = CursorTestEditor.Lines("");
        editor.Config.UseTabStops = false;
        editor.SetPosition(1, 1);

        editor.IndentLines();
        Assert.AreEqual("    ", editor.Line(1));
        editor.AssertSelection(Sel(1, 5, 1, 5));
    }

    [TestMethod]
    public void Issue62112DeleteLineDoesNotWorkProperlyWhenMultipleCursorsAreOnLine()
    {
        var editor = CursorTestEditor.Lines("a", "foo boo", "too", "c");
        editor.SetSelections(Sel(2, 4, 2, 4), Sel(2, 8, 2, 8), Sel(3, 4, 3, 4));
        editor.Run((c, b, cur) => Lines.DeleteLines(c, b, cur));
        Assert.AreEqual("a\nc", editor.Value);
    }

    private static void TestDeleteLinesCommand(
        string[] initial,
        Selection[] selections,
        string[] resulting,
        Selection[] resultingSelections
    )
    {
        var editor = CursorTestEditor.Lines(initial);
        editor.SetSelections(selections);
        editor.Run((c, b, cur) => Lines.DeleteLines(c, b, cur));
        Assert.AreEqual(string.Join("\n", resulting), editor.Value);
        editor.AssertSelections(resultingSelections);
    }

    private static readonly string[] FiveLines = ["first", "second line", "third line", "fourth line", "fifth"];

    [TestMethod]
    public void DeleteLinesEmptySelectionInMiddleOfLines() =>
        TestDeleteLinesCommand(
            FiveLines,
            [Sel(2, 3, 2, 3)],
            ["first", "third line", "fourth line", "fifth"],
            [Sel(2, 3, 2, 3)]
        );

    [TestMethod]
    public void DeleteLinesEmptySelectionAtTopOfLines() =>
        TestDeleteLinesCommand(
            FiveLines,
            [Sel(1, 5, 1, 5)],
            ["second line", "third line", "fourth line", "fifth"],
            [Sel(1, 5, 1, 5)]
        );

    [TestMethod]
    public void DeleteLinesEmptySelectionAtEndOfLines() =>
        TestDeleteLinesCommand(
            FiveLines,
            [Sel(5, 2, 5, 2)],
            ["first", "second line", "third line", "fourth line"],
            [Sel(4, 2, 4, 2)]
        );

    [TestMethod]
    public void DeleteLinesWithSelectionInMiddleOfLines() =>
        TestDeleteLinesCommand(
            FiveLines,
            [Sel(3, 3, 2, 2)],
            ["first", "fourth line", "fifth"],
            [Sel(2, 2, 2, 2)]
        );

    [TestMethod]
    public void DeleteLinesWithSelectionAtTopOfLines() =>
        TestDeleteLinesCommand(
            FiveLines,
            [Sel(1, 4, 1, 5)],
            ["second line", "third line", "fourth line", "fifth"],
            [Sel(1, 5, 1, 5)]
        );

    [TestMethod]
    public void DeleteLinesWithSelectionAtEndOfLines() =>
        TestDeleteLinesCommand(
            FiveLines,
            [Sel(5, 1, 5, 2)],
            ["first", "second line", "third line", "fourth line"],
            [Sel(4, 2, 4, 2)]
        );

    [TestMethod]
    public void DeleteLinesWithFullLineSelectionInMiddleOfLines() =>
        TestDeleteLinesCommand(
            FiveLines,
            [Sel(4, 1, 2, 1)],
            ["first", "fourth line", "fifth"],
            [Sel(2, 1, 2, 1)]
        );

    [TestMethod]
    public void DeleteLinesWithFullLineSelectionAtTopOfLines() =>
        TestDeleteLinesCommand(
            FiveLines,
            [Sel(2, 1, 1, 5)],
            ["second line", "third line", "fourth line", "fifth"],
            [Sel(1, 5, 1, 5)]
        );

    [TestMethod]
    public void DeleteLinesWithFullLineSelectionAtEndOfLines() =>
        TestDeleteLinesCommand(
            FiveLines,
            [Sel(4, 1, 5, 2)],
            ["first", "second line", "third line"],
            [Sel(3, 2, 3, 2)]
        );

    [TestMethod]
    public void DeleteLinesMulticursor1()
    {
        TestDeleteLinesCommand(
            [
                "class P {",
                "",
                "    getA() {",
                "        if (true) {",
                "            return \"a\";",
                "        }",
                "    }",
                "",
                "    getB() {",
                "        if (true) {",
                "            return \"b\";",
                "        }",
                "    }",
                "",
                "    getC() {",
                "        if (true) {",
                "            return \"c\";",
                "        }",
                "    }",
                "}",
            ],
            [Sel(4, 1, 5, 1), Sel(10, 1, 11, 1), Sel(16, 1, 17, 1)],
            [
                "class P {",
                "",
                "    getA() {",
                "            return \"a\";",
                "        }",
                "    }",
                "",
                "    getB() {",
                "            return \"b\";",
                "        }",
                "    }",
                "",
                "    getC() {",
                "            return \"c\";",
                "        }",
                "    }",
                "}",
            ],
            [Sel(4, 1, 4, 1), Sel(9, 1, 9, 1), Sel(14, 1, 14, 1)]
        );
    }

    [TestMethod]
    public void ExpandLineSelectionGrowsByLines()
    {
        var editor = CursorTestEditor.Lines("one", "two", "three");
        editor.SetPosition(1, 2);
        Movement.ExpandLineSelection(editor.Buffer.Rope, editor.Cursors);
        editor.AssertSelection(Sel(1, 1, 2, 1));
        Movement.ExpandLineSelection(editor.Buffer.Rope, editor.Cursors);
        editor.AssertSelection(Sel(1, 1, 3, 1));
        Movement.ExpandLineSelection(editor.Buffer.Rope, editor.Cursors);
        editor.AssertSelection(Sel(1, 1, 3, 6));
    }

    [TestMethod]
    public void AddCursorAboveAndBelow()
    {
        var editor = CursorTestEditor.Lines("\tabc", "abcdef", "ab");
        editor.SetPosition(2, 6);
        editor.AddCursorAbove();
        editor.AssertSelections(Sel(2, 6, 2, 6), Sel(1, 3, 1, 3));
        editor.SetPosition(2, 6);
        editor.AddCursorBelow();
        editor.AssertSelections(Sel(2, 6, 2, 6), Sel(3, 3, 3, 3));
    }

    [TestMethod]
    public void CopyAndCutEmptySelectionRoundTrip()
    {
        var editor = CursorTestEditor.Lines("one", "two");
        editor.SetPosition(1, 2);
        var (text, fromEmpty, pieces) = editor.Copy();
        Assert.AreEqual("one\n", text);
        Assert.IsTrue(fromEmpty);
        Assert.AreEqual(0, pieces.Count);
        editor.Cut();
        Assert.AreEqual("two", editor.Value);
        editor.Paste(text, fromEmpty);
        Assert.AreEqual("one\ntwo", editor.Value);

        editor.SetSelections(Sel(1, 1, 1, 2), Sel(2, 1, 2, 3));
        (text, fromEmpty, pieces) = editor.Copy();
        Assert.AreEqual("o\ntw", text);
        Assert.IsFalse(fromEmpty);
        CollectionAssert.AreEqual(new List<string> { "o", "tw" }, pieces);
    }

    [TestMethod]
    public void WordAtIsTheDoubleClickRange()
    {
        var editor = CursorTestEditor.Lines("foo.bar  baz", "");

        (int Row, int Column, int EndRow, int EndColumn)? WordAt(int line, int column)
        {
            var r = Word.WordAt(editor.Config, editor.Buffer.Rope, Pos(line, column));

            return r is { } range
                ? (range.Start.Row + 1, range.Start.Column + 1, range.End.Row + 1, range.End.Column + 1)
                : null;
        }

        Assert.AreEqual((1, 1, 1, 4), WordAt(1, 2));
        Assert.AreEqual((1, 1, 1, 4), WordAt(1, 4));
        Assert.AreEqual((1, 8, 1, 10), WordAt(1, 9));
        Assert.IsNull(WordAt(2, 1));
    }

    [TestMethod]
    public void PageDownAndUpMoveByPageLines()
    {
        var lines = Enumerable.Range(0, 30).Select(i => $"line {i}").ToArray();
        var editor = CursorTestEditor.Lines(lines);
        editor.PageLines = 10;
        editor.MoveCursors(MoveCommand.PageDown, false);
        editor.AssertCursor(11, 1);
        editor.MoveCursors(MoveCommand.PageDown, true);
        editor.AssertSelection(Sel(11, 1, 21, 1));
        editor.MoveCursors(MoveCommand.PageUp, false);
        editor.AssertCursor(1, 1);
    }

    [TestMethod]
    public void BlankLineNavigation()
    {
        var editor = CursorTestEditor.Lines("a", "b", "", "c", "  ", "d");
        editor.MoveCursors(MoveCommand.NextBlankLine, false);
        editor.AssertCursor(3, 1);
        editor.MoveCursors(MoveCommand.NextBlankLine, false);
        editor.AssertCursor(5, 1);
        editor.MoveCursors(MoveCommand.NextBlankLine, false);
        editor.AssertCursor(6, 1);
        editor.MoveCursors(MoveCommand.PrevBlankLine, false);
        editor.AssertCursor(5, 1);
        editor.MoveCursors(MoveCommand.PrevBlankLine, false);
        editor.AssertCursor(3, 1);
    }

    [TestMethod]
    public void CursorsMergeWhenTheyMeet()
    {
        var editor = CursorTestEditor.Lines("abc");
        editor.SetSelections(Sel(1, 2, 1, 2), Sel(1, 3, 1, 3));
        editor.MoveLeft(false);
        editor.AssertSelections(Sel(1, 1, 1, 1), Sel(1, 2, 1, 2));
        editor.MoveLeft(false);
        editor.AssertSelections(Sel(1, 1, 1, 1));
    }

    [TestMethod]
    public void ExternalEditsClampCursors()
    {
        var editor = CursorTestEditor.Lines("hello world", "two");
        editor.SetSelections(Sel(1, 12, 1, 12), Sel(2, 4, 2, 4));
        editor.ApplyExternalEdit((1, 6, 2, 4), "");
        editor.AssertSelections(Sel(1, 6, 1, 6));
    }

    [TestMethod]
    public void LineBreakKeepsIndentationUpToTheCursor()
    {
        var editor = CursorTestEditor.Lines("    abc");
        editor.SetPosition(1, 3);
        editor.LineBreak();
        Assert.AreEqual("  \n    abc", editor.Value);
        editor.AssertCursor(2, 3);
    }

    // lines_command_cases.rs

    private static readonly string[] Five = ["first", "second line", "third line", "fourth line", "fifth"];

    [TestMethod]
    public void CopyLinesCommandCopyFirstLineDown() =>
        TestLinesCommand(
            LinesCommand.CopyDown,
            Five,
            Sel(1, 3, 1, 1),
            ["first", "first", "second line", "third line", "fourth line", "fifth"],
            Sel(2, 3, 2, 1)
        );

    [TestMethod]
    public void CopyLinesCommandCopyFirstLineUp() =>
        TestLinesCommand(
            LinesCommand.CopyUp,
            Five,
            Sel(1, 3, 1, 1),
            ["first", "first", "second line", "third line", "fourth line", "fifth"],
            Sel(1, 3, 1, 1)
        );

    [TestMethod]
    public void CopyLinesCommandCopyLastLineDown() =>
        TestLinesCommand(
            LinesCommand.CopyDown,
            Five,
            Sel(5, 3, 5, 1),
            ["first", "second line", "third line", "fourth line", "fifth", "fifth"],
            Sel(6, 3, 6, 1)
        );

    [TestMethod]
    public void CopyLinesCommandCopyLastLineUp() =>
        TestLinesCommand(
            LinesCommand.CopyUp,
            Five,
            Sel(5, 3, 5, 1),
            ["first", "second line", "third line", "fourth line", "fifth", "fifth"],
            Sel(5, 3, 5, 1)
        );

    [TestMethod]
    public void CopyLinesCommandIssue1322CopyLineUp() =>
        TestLinesCommand(
            LinesCommand.CopyUp,
            Five,
            Sel(3, 11, 3, 11),
            ["first", "second line", "third line", "third line", "fourth line", "fifth"],
            Sel(3, 11, 3, 11)
        );

    [TestMethod]
    public void CopyLinesCommandIssue1322CopyLastLineUp() =>
        TestLinesCommand(
            LinesCommand.CopyUp,
            Five,
            Sel(5, 6, 5, 6),
            ["first", "second line", "third line", "fourth line", "fifth", "fifth"],
            Sel(5, 6, 5, 6)
        );

    [TestMethod]
    public void CopyLinesCommandCopyManyLinesUp() =>
        TestLinesCommand(
            LinesCommand.CopyUp,
            Five,
            Sel(4, 3, 2, 1),
            ["first", "second line", "third line", "fourth line", "second line", "third line", "fourth line", "fifth"],
            Sel(4, 3, 2, 1)
        );

    [TestMethod]
    public void CopyLinesCommandIgnoreEmptySelection() =>
        TestLinesCommand(
            LinesCommand.CopyUp,
            Five,
            Sel(2, 1, 1, 1),
            ["first", "first", "second line", "third line", "fourth line", "fifth"],
            Sel(2, 1, 1, 1)
        );

    [TestMethod]
    public void MoveLinesCommandMoveFirstUpLastDownDisabled()
    {
        TestLinesCommand(LinesCommand.MoveUp, Five, Sel(1, 1, 1, 1), Five, Sel(1, 1, 1, 1));
        TestLinesCommand(LinesCommand.MoveDown, Five, Sel(5, 1, 5, 1), Five, Sel(5, 1, 5, 1));
    }

    [TestMethod]
    public void MoveLinesCommandMoveFirstLineDown() =>
        TestLinesCommand(
            LinesCommand.MoveDown,
            Five,
            Sel(1, 4, 1, 1),
            ["second line", "first", "third line", "fourth line", "fifth"],
            Sel(2, 4, 2, 1)
        );

    [TestMethod]
    public void MoveLinesCommandMove2ndLineUp() =>
        TestLinesCommand(
            LinesCommand.MoveUp,
            Five,
            Sel(2, 1, 2, 1),
            ["second line", "first", "third line", "fourth line", "fifth"],
            Sel(1, 1, 1, 1)
        );

    [TestMethod]
    public void MoveLinesCommandIssue1322aMove2ndLineUp() =>
        TestLinesCommand(
            LinesCommand.MoveUp,
            Five,
            Sel(2, 12, 2, 12),
            ["second line", "first", "third line", "fourth line", "fifth"],
            Sel(1, 12, 1, 12)
        );

    [TestMethod]
    public void MoveLinesCommandIssue1322bMoveLastLineUp() =>
        TestLinesCommand(
            LinesCommand.MoveUp,
            Five,
            Sel(5, 6, 5, 6),
            ["first", "second line", "third line", "fifth", "fourth line"],
            Sel(4, 6, 4, 6)
        );

    [TestMethod]
    public void MoveLinesCommandIssue1322cMoveLastLineSelectedUp() =>
        TestLinesCommand(
            LinesCommand.MoveUp,
            Five,
            Sel(5, 6, 5, 1),
            ["first", "second line", "third line", "fifth", "fourth line"],
            Sel(4, 6, 4, 1)
        );

    [TestMethod]
    public void MoveLinesCommandMoveLastLineUp() =>
        TestLinesCommand(
            LinesCommand.MoveUp,
            Five,
            Sel(5, 1, 5, 1),
            ["first", "second line", "third line", "fifth", "fourth line"],
            Sel(4, 1, 4, 1)
        );

    [TestMethod]
    public void MoveLinesCommandMove4thLineDown() =>
        TestLinesCommand(
            LinesCommand.MoveDown,
            Five,
            Sel(4, 1, 4, 1),
            ["first", "second line", "third line", "fifth", "fourth line"],
            Sel(5, 1, 5, 1)
        );

    [TestMethod]
    public void MoveLinesCommandMoveMultipleLinesDown() =>
        TestLinesCommand(
            LinesCommand.MoveDown,
            Five,
            Sel(4, 4, 2, 2),
            ["first", "fifth", "second line", "third line", "fourth line"],
            Sel(5, 4, 3, 2)
        );

    [TestMethod]
    public void MoveLinesCommandInvisibleSelectionIsIgnored() =>
        TestLinesCommand(
            LinesCommand.MoveDown,
            Five,
            Sel(2, 1, 1, 1),
            ["second line", "first", "third line", "fourth line", "fifth"],
            Sel(3, 1, 2, 1)
        );
}
