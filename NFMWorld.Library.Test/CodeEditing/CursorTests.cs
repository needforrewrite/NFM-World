namespace NFMWorld.Library.Test.CodeEditing;

using NFMWorld.Reactor.CodeEditing;
using static NFMWorld.Library.Test.CodeEditing.CursorPositions;

[TestClass]
public class CursorTests
{
    private const string Line1 = "    \tMy First Line\t ";
    private const string Line2 = "\tMy Second Line";
    private const string Line3 = "    Third Line🐶";
    private const string Line4 = "";
    private const string Line5 = "1";

    private static int Len(string s) => s.Length;

    private static CursorTestEditor RunTest() =>
        new($"{Line1}\r\n{Line2}\n{Line3}\n{Line4}\r\n{Line5}");

    [TestMethod]
    public void CursorInitialized()
    {
        var editor = RunTest();
        editor.AssertCursor(1, 1);
    }

    [TestMethod]
    public void NoMove()
    {
        var editor = RunTest();
        editor.MoveTo(1, 1, false);
        editor.AssertCursor(1, 1);
    }

    [TestMethod]
    public void Move()
    {
        var editor = RunTest();
        editor.MoveTo(1, 2, false);
        editor.AssertCursor(1, 2);
    }

    [TestMethod]
    public void MoveInSelectionMode()
    {
        var editor = RunTest();
        editor.MoveTo(1, 2, true);
        editor.AssertSelection(Sel(1, 1, 1, 2));
    }

    [TestMethod]
    public void MoveBeyondLineEnd()
    {
        var editor = RunTest();
        editor.MoveTo(1, 25, false);
        editor.AssertCursor(1, Len(Line1) + 1);
    }

    [TestMethod]
    public void MoveEmptyLine()
    {
        var editor = RunTest();
        editor.MoveTo(4, 20, false);
        editor.AssertCursor(4, 1);
    }

    [TestMethod]
    public void MoveOneCharLine()
    {
        var editor = RunTest();
        editor.MoveTo(5, 20, false);
        editor.AssertCursor(5, 2);
    }

    [TestMethod]
    public void SelectionDown()
    {
        var editor = RunTest();
        editor.MoveTo(2, 1, true);
        editor.AssertSelection(Sel(1, 1, 2, 1));
    }

    [TestMethod]
    public void MoveAndThenSelect()
    {
        var editor = RunTest();
        editor.MoveTo(2, 3, false);
        editor.AssertCursor(2, 3);
        editor.MoveTo(2, 15, true);
        editor.AssertSelection(Sel(2, 3, 2, 15));
        editor.MoveTo(1, 2, true);
        editor.AssertSelection(Sel(2, 3, 1, 2));
    }

    [TestMethod]
    public void MoveLeftOnTopLeftPosition()
    {
        var editor = RunTest();
        editor.MoveLeft(false);
        editor.AssertCursor(1, 1);
    }

    [TestMethod]
    public void MoveLeft()
    {
        var editor = RunTest();
        editor.MoveTo(1, 3, false);
        editor.AssertCursor(1, 3);
        editor.MoveLeft(false);
        editor.AssertCursor(1, 2);
    }

    [TestMethod]
    public void MoveLeftWithSurrogatePair()
    {
        var editor = RunTest();
        editor.MoveTo(3, 17, false);
        editor.AssertCursor(3, 17);
        editor.MoveLeft(false);
        editor.AssertCursor(3, 15);
    }

    [TestMethod]
    public void MoveLeftGoesToPreviousRow()
    {
        var editor = RunTest();
        editor.MoveTo(2, 1, false);
        editor.AssertCursor(2, 1);
        editor.MoveLeft(false);
        editor.AssertCursor(1, 21);
    }

    [TestMethod]
    public void MoveLeftSelection()
    {
        var editor = RunTest();
        editor.MoveTo(2, 1, false);
        editor.AssertCursor(2, 1);
        editor.MoveLeft(true);
        editor.AssertSelection(Sel(2, 1, 1, 21));
    }

    [TestMethod]
    public void MoveRightOnBottomRightPosition()
    {
        var editor = RunTest();
        editor.MoveTo(5, 2, false);
        editor.AssertCursor(5, 2);
        editor.MoveRight(false);
        editor.AssertCursor(5, 2);
    }

    [TestMethod]
    public void MoveRight()
    {
        var editor = RunTest();
        editor.MoveTo(1, 3, false);
        editor.AssertCursor(1, 3);
        editor.MoveRight(false);
        editor.AssertCursor(1, 4);
    }

    [TestMethod]
    public void MoveRightWithSurrogatePair()
    {
        var editor = RunTest();
        editor.MoveTo(3, 15, false);
        editor.AssertCursor(3, 15);
        editor.MoveRight(false);
        editor.AssertCursor(3, 17);
    }

    [TestMethod]
    public void MoveRightGoesToNextRow()
    {
        var editor = RunTest();
        editor.MoveTo(1, 21, false);
        editor.AssertCursor(1, 21);
        editor.MoveRight(false);
        editor.AssertCursor(2, 1);
    }

    [TestMethod]
    public void MoveRightSelection()
    {
        var editor = RunTest();
        editor.MoveTo(1, 21, false);
        editor.AssertCursor(1, 21);
        editor.MoveRight(true);
        editor.AssertSelection(Sel(1, 21, 2, 1));
    }

    [TestMethod]
    public void MoveDown()
    {
        var editor = RunTest();
        editor.MoveDown(false);
        editor.AssertCursor(2, 1);
        editor.MoveDown(false);
        editor.AssertCursor(3, 1);
        editor.MoveDown(false);
        editor.AssertCursor(4, 1);
        editor.MoveDown(false);
        editor.AssertCursor(5, 1);
        editor.MoveDown(false);
        editor.AssertCursor(5, 2);
    }

    [TestMethod]
    public void MoveDownWithSelection()
    {
        var editor = RunTest();
        editor.MoveDown(true);
        editor.AssertSelection(Sel(1, 1, 2, 1));
        editor.MoveDown(true);
        editor.AssertSelection(Sel(1, 1, 3, 1));
        editor.MoveDown(true);
        editor.AssertSelection(Sel(1, 1, 4, 1));
        editor.MoveDown(true);
        editor.AssertSelection(Sel(1, 1, 5, 1));
        editor.MoveDown(true);
        editor.AssertSelection(Sel(1, 1, 5, 2));
    }

    [TestMethod]
    public void MoveDownWithTabs()
    {
        var editor = RunTest();
        editor.MoveTo(1, 5, false);
        editor.AssertCursor(1, 5);
        editor.MoveDown(false);
        editor.AssertCursor(2, 2);
        editor.MoveDown(false);
        editor.AssertCursor(3, 5);
        editor.MoveDown(false);
        editor.AssertCursor(4, 1);
        editor.MoveDown(false);
        editor.AssertCursor(5, 2);
    }

    [TestMethod]
    public void MoveUp()
    {
        var editor = RunTest();
        editor.MoveTo(3, 5, false);
        editor.AssertCursor(3, 5);
        editor.MoveUp(false);
        editor.AssertCursor(2, 2);
        editor.MoveUp(false);
        editor.AssertCursor(1, 5);
    }

    [TestMethod]
    public void MoveUpWithSelection()
    {
        var editor = RunTest();
        editor.MoveTo(3, 5, false);
        editor.AssertCursor(3, 5);
        editor.MoveUp(true);
        editor.AssertSelection(Sel(3, 5, 2, 2));
        editor.MoveUp(true);
        editor.AssertSelection(Sel(3, 5, 1, 5));
    }

    [TestMethod]
    public void MoveUpAndDownWithTabs()
    {
        var editor = RunTest();
        editor.MoveTo(1, 5, false);
        editor.AssertCursor(1, 5);
        editor.MoveDown(false);
        editor.MoveDown(false);
        editor.MoveDown(false);
        editor.MoveDown(false);
        editor.AssertCursor(5, 2);
        editor.MoveUp(false);
        editor.AssertCursor(4, 1);
        editor.MoveUp(false);
        editor.AssertCursor(3, 5);
        editor.MoveUp(false);
        editor.AssertCursor(2, 2);
        editor.MoveUp(false);
        editor.AssertCursor(1, 5);
    }

    [TestMethod]
    public void MoveUpAndDownWithEndOfLinesStartingFromALongOne()
    {
        var editor = RunTest();
        editor.MoveToEndOfLine(false);
        editor.AssertCursor(1, Len(Line1) + 1);
        editor.MoveToEndOfLine(false);
        editor.AssertCursor(1, Len(Line1) + 1);
        editor.MoveDown(false);
        editor.AssertCursor(2, Len(Line2) + 1);
        editor.MoveDown(false);
        editor.AssertCursor(3, Len(Line3) + 1);
        editor.MoveDown(false);
        editor.AssertCursor(4, Len(Line4) + 1);
        editor.MoveDown(false);
        editor.AssertCursor(5, Len(Line5) + 1);
        editor.MoveUp(false);
        editor.MoveUp(false);
        editor.MoveUp(false);
        editor.MoveUp(false);
        editor.AssertCursor(1, Len(Line1) + 1);
    }

    [TestMethod]
    public void Issue44465CursorPositionNotCorrectWhenMove()
    {
        var editor = RunTest();
        editor.SetSelections(Sel(1, 5, 1, 5));
        editor.MoveUp(false);
        editor.AssertCursor(1, 1);
        editor.MoveDown(false);
        editor.AssertCursor(2, 2);
        editor.MoveUp(false);
        editor.AssertCursor(1, 5);

        editor.MoveUp(false);
        editor.AssertCursor(1, 1);
        editor.MoveUp(false);
        editor.AssertCursor(1, 1);
        editor.MoveDown(false);
        editor.AssertCursor(2, 1);
    }

    [TestMethod]
    public void MoveToBeginningOfLine()
    {
        var editor = RunTest();
        editor.MoveToBeginningOfLine(false);
        editor.AssertCursor(1, 6);
        editor.MoveToBeginningOfLine(false);
        editor.AssertCursor(1, 1);
    }

    [TestMethod]
    public void MoveToBeginningOfLineFromWithinLine()
    {
        var editor = RunTest();
        editor.MoveTo(1, 8, false);
        editor.MoveToBeginningOfLine(false);
        editor.AssertCursor(1, 6);
        editor.MoveToBeginningOfLine(false);
        editor.AssertCursor(1, 1);
    }

    [TestMethod]
    public void MoveToBeginningOfLineFromWhitespaceAtBeginningOfLine()
    {
        var editor = RunTest();
        editor.MoveTo(1, 2, false);
        editor.MoveToBeginningOfLine(false);
        editor.AssertCursor(1, 6);
        editor.MoveToBeginningOfLine(false);
        editor.AssertCursor(1, 1);
    }

    [TestMethod]
    public void MoveToBeginningOfLineFromWithinLineSelection()
    {
        var editor = RunTest();
        editor.MoveTo(1, 8, false);
        editor.MoveToBeginningOfLine(true);
        editor.AssertSelection(Sel(1, 8, 1, 6));
        editor.MoveToBeginningOfLine(true);
        editor.AssertSelection(Sel(1, 8, 1, 1));
    }

    [TestMethod]
    public void MoveToBeginningOfLineWithSelectionMultilineForward()
    {
        var editor = RunTest();
        editor.MoveTo(1, 8, false);
        editor.MoveTo(3, 9, true);
        editor.MoveToBeginningOfLine(false);
        editor.AssertSelection(Sel(3, 5, 3, 5));
    }

    [TestMethod]
    public void MoveToBeginningOfLineWithSelectionMultilineBackward()
    {
        var editor = RunTest();
        editor.MoveTo(3, 9, false);
        editor.MoveTo(1, 8, true);
        editor.MoveToBeginningOfLine(false);
        editor.AssertSelection(Sel(1, 6, 1, 6));
    }

    [TestMethod]
    public void MoveToBeginningOfLineWithSelectionSingleLineForward()
    {
        var editor = RunTest();
        editor.MoveTo(3, 2, false);
        editor.MoveTo(3, 9, true);
        editor.MoveToBeginningOfLine(false);
        editor.AssertSelection(Sel(3, 5, 3, 5));
    }

    [TestMethod]
    public void MoveToBeginningOfLineWithSelectionSingleLineBackward()
    {
        var editor = RunTest();
        editor.MoveTo(3, 9, false);
        editor.MoveTo(3, 2, true);
        editor.MoveToBeginningOfLine(false);
        editor.AssertSelection(Sel(3, 5, 3, 5));
    }

    [TestMethod]
    public void Issue15401EndKeyIsBehavingWeirdWhenTextIsSelectedPart1()
    {
        var editor = RunTest();
        editor.MoveTo(1, 8, false);
        editor.MoveTo(3, 9, true);
        editor.MoveToBeginningOfLine(false);
        editor.AssertSelection(Sel(3, 5, 3, 5));
    }

    [TestMethod]
    public void Issue17011ShiftHomeEndGoToTheEndOfTheSelectionStartsLine()
    {
        var editor = RunTest();
        editor.MoveTo(1, 8, false);
        editor.MoveTo(3, 9, true);
        editor.MoveToBeginningOfLine(true);
        editor.AssertSelection(Sel(1, 8, 3, 5));
    }

    [TestMethod]
    public void MoveToEndOfLine()
    {
        var editor = RunTest();
        editor.MoveToEndOfLine(false);
        editor.AssertCursor(1, Len(Line1) + 1);
        editor.MoveToEndOfLine(false);
        editor.AssertCursor(1, Len(Line1) + 1);
    }

    [TestMethod]
    public void MoveToEndOfLineFromWithinLine()
    {
        var editor = RunTest();
        editor.MoveTo(1, 6, false);
        editor.MoveToEndOfLine(false);
        editor.AssertCursor(1, Len(Line1) + 1);
        editor.MoveToEndOfLine(false);
        editor.AssertCursor(1, Len(Line1) + 1);
    }

    [TestMethod]
    public void MoveToEndOfLineFromWhitespaceAtEndOfLine()
    {
        var editor = RunTest();
        editor.MoveTo(1, 20, false);
        editor.MoveToEndOfLine(false);
        editor.AssertCursor(1, Len(Line1) + 1);
        editor.MoveToEndOfLine(false);
        editor.AssertCursor(1, Len(Line1) + 1);
    }

    [TestMethod]
    public void MoveToEndOfLineFromWithinLineSelection()
    {
        var editor = RunTest();
        editor.MoveTo(1, 6, false);
        editor.MoveToEndOfLine(true);
        editor.AssertSelection(Sel(1, 6, 1, Len(Line1) + 1));
        editor.MoveToEndOfLine(true);
        editor.AssertSelection(Sel(1, 6, 1, Len(Line1) + 1));
    }

    [TestMethod]
    public void MoveToEndOfLineWithSelectionMultilineForward()
    {
        var editor = RunTest();
        editor.MoveTo(1, 1, false);
        editor.MoveTo(3, 9, true);
        editor.MoveToEndOfLine(false);
        editor.AssertSelection(Sel(3, 17, 3, 17));
    }

    [TestMethod]
    public void MoveToEndOfLineWithSelectionMultilineBackward()
    {
        var editor = RunTest();
        editor.MoveTo(3, 9, false);
        editor.MoveTo(1, 1, true);
        editor.MoveToEndOfLine(false);
        editor.AssertSelection(Sel(1, 21, 1, 21));
    }

    [TestMethod]
    public void MoveToEndOfLineWithSelectionSingleLineForward()
    {
        var editor = RunTest();
        editor.MoveTo(3, 1, false);
        editor.MoveTo(3, 9, true);
        editor.MoveToEndOfLine(false);
        editor.AssertSelection(Sel(3, 17, 3, 17));
    }

    [TestMethod]
    public void MoveToEndOfLineWithSelectionSingleLineBackward()
    {
        var editor = RunTest();
        editor.MoveTo(3, 9, false);
        editor.MoveTo(3, 1, true);
        editor.MoveToEndOfLine(false);
        editor.AssertSelection(Sel(3, 17, 3, 17));
    }

    [TestMethod]
    public void Issue15401EndKeyIsBehavingWeirdWhenTextIsSelectedPart2()
    {
        var editor = RunTest();
        editor.MoveTo(1, 1, false);
        editor.MoveTo(3, 9, true);
        editor.MoveToEndOfLine(false);
        editor.AssertSelection(Sel(3, 17, 3, 17));
    }

    [TestMethod]
    public void MoveToBeginningOfBuffer()
    {
        var editor = RunTest();
        editor.MoveToBeginningOfBuffer(false);
        editor.AssertCursor(1, 1);
    }

    [TestMethod]
    public void MoveToBeginningOfBufferFromWithinFirstLine()
    {
        var editor = RunTest();
        editor.MoveTo(1, 3, false);
        editor.MoveToBeginningOfBuffer(false);
        editor.AssertCursor(1, 1);
    }

    [TestMethod]
    public void MoveToBeginningOfBufferFromWithinAnotherLine()
    {
        var editor = RunTest();
        editor.MoveTo(3, 3, false);
        editor.MoveToBeginningOfBuffer(false);
        editor.AssertCursor(1, 1);
    }

    [TestMethod]
    public void MoveToBeginningOfBufferFromWithinFirstLineSelection()
    {
        var editor = RunTest();
        editor.MoveTo(1, 3, false);
        editor.MoveToBeginningOfBuffer(true);
        editor.AssertSelection(Sel(1, 3, 1, 1));
    }

    [TestMethod]
    public void MoveToBeginningOfBufferFromWithinAnotherLineSelection()
    {
        var editor = RunTest();
        editor.MoveTo(3, 3, false);
        editor.MoveToBeginningOfBuffer(true);
        editor.AssertSelection(Sel(3, 3, 1, 1));
    }

    [TestMethod]
    public void MoveToEndOfBuffer()
    {
        var editor = RunTest();
        editor.MoveToEndOfBuffer(false);
        editor.AssertCursor(5, Len(Line5) + 1);
    }

    [TestMethod]
    public void MoveToEndOfBufferFromWithinLastLine()
    {
        var editor = RunTest();
        editor.MoveTo(5, 1, false);
        editor.MoveToEndOfBuffer(false);
        editor.AssertCursor(5, Len(Line5) + 1);
    }

    [TestMethod]
    public void MoveToEndOfBufferFromWithinAnotherLine()
    {
        var editor = RunTest();
        editor.MoveTo(3, 3, false);
        editor.MoveToEndOfBuffer(false);
        editor.AssertCursor(5, Len(Line5) + 1);
    }

    [TestMethod]
    public void MoveToEndOfBufferFromWithinLastLineSelection()
    {
        var editor = RunTest();
        editor.MoveTo(5, 1, false);
        editor.MoveToEndOfBuffer(true);
        editor.AssertSelection(Sel(5, 1, 5, Len(Line5) + 1));
    }

    [TestMethod]
    public void MoveToEndOfBufferFromWithinAnotherLineSelection()
    {
        var editor = RunTest();
        editor.MoveTo(3, 3, false);
        editor.MoveToEndOfBuffer(true);
        editor.AssertSelection(Sel(3, 3, 5, Len(Line5) + 1));
    }

    [TestMethod]
    public void SelectAll()
    {
        var editor = RunTest();
        editor.SelectAll();
        editor.AssertSelection(Sel(1, 1, 5, Len(Line5) + 1));
    }

    private static void ColumnSelectKeyboard(CursorTestEditor editor, ColumnSelectCommand command) =>
        ColumnSelection.ColumnSelect(editor.Config, editor.Buffer.Rope, editor.Cursors, command, 10);

    private static void ColumnSelectMouse(
        CursorTestEditor editor,
        int line,
        int column,
        int mouseColumn,
        bool doColumnSelect
    ) =>
        ColumnSelection.ColumnSelectTo(
            editor.Config,
            editor.Buffer.Rope,
            editor.Cursors,
            Pos(line, column),
            mouseColumn - 1,
            doColumnSelect
        );

    [TestMethod]
    public void ColumnSelect1()
    {
        var editor = CursorTestEditor.Lines(
            "\tprivate compute(a:number): boolean {",
            "\t\tif (a + 3 === 0 || a + 5 === 0) {",
            "\t\t\treturn false;",
            "\t\t}",
            "\t}"
        );
        editor.MoveTo(1, 7, false);
        editor.AssertCursor(1, 7);

        ColumnSelectMouse(editor, 4, 4, 15, true);

        editor.AssertSelections(
            Sel(1, 7, 1, 12),
            Sel(2, 4, 2, 9),
            Sel(3, 3, 3, 6),
            Sel(4, 4, 4, 4)
        );
    }

    [TestMethod]
    public void GraphemeBreaking()
    {
        var editor = CursorTestEditor.Lines(
            "abcabc",
            "a\u0303a\u0303a\u0303a\u0303a\u0303a\u0303",
            "\u8fbb\U000E0100\u8fbb\U000E0100\u8fbb\U000E0100",
            "\u0baa\u0bc1"
        );

        editor.SetSelections(Sel(2, 1, 2, 1));
        editor.MoveRight(false);
        editor.AssertCursor(2, 3);
        editor.MoveLeft(false);
        editor.AssertCursor(2, 1);

        editor.SetSelections(Sel(3, 1, 3, 1));
        editor.MoveRight(false);
        editor.AssertCursor(3, 4);
        editor.MoveLeft(false);
        editor.AssertCursor(3, 1);

        editor.SetSelections(Sel(4, 1, 4, 1));
        editor.MoveRight(false);
        editor.AssertCursor(4, 3);
        editor.MoveLeft(false);
        editor.AssertCursor(4, 1);

        editor.SetSelections(Sel(1, 3, 1, 3));
        editor.MoveDown(false);
        editor.AssertCursor(2, 5);
        editor.MoveDown(false);
        editor.AssertCursor(3, 4);
        editor.MoveUp(false);
        editor.AssertCursor(2, 5);
        editor.MoveUp(false);
        editor.AssertCursor(1, 3);
    }

    [TestMethod]
    public void Issue4905ColumnSelectIsBiasedToTheRight()
    {
        var editor = CursorTestEditor.Lines(
            "var gulp = require(\"gulp\");",
            "var path = require(\"path\");",
            "var rimraf = require(\"rimraf\");",
            "var isarray = require(\"isarray\");",
            "var merge = require(\"merge-stream\");",
            "var concat = require(\"gulp-concat\");",
            "var newer = require(\"gulp-newer\");"
        );
        editor.MoveTo(1, 4, false);
        editor.AssertCursor(1, 4);

        ColumnSelectMouse(editor, 4, 1, 1, true);

        editor.AssertSelections(
            Sel(1, 4, 1, 1),
            Sel(2, 4, 2, 1),
            Sel(3, 4, 3, 1),
            Sel(4, 4, 4, 1)
        );
    }

    private static readonly string[] PropertyLines =
    [
        "<property id=\"SomeThing\" key=\"SomeKey\" value=\"000\"/>",
        "<property id=\"SomeThing\" key=\"SomeKey\" value=\"000\"/>",
        "<property id=\"SomeThing\" Key=\"SomeKey\" value=\"000\"/>",
        "<property id=\"SomeThing\" key=\"SomeKey\" value=\"000\"/>",
        "<property id=\"SomeThing\" key=\"SoMEKEy\" value=\"000\"/>",
        "<property id=\"SomeThing\" key=\"SomeKey\" value=\"000\"/>",
        "<property id=\"SomeThing\" key=\"SomeKey\" value=\"000\"/>",
        "<property id=\"SomeThing\" key=\"SomeKey\" valuE=\"000\"/>",
        "<property id=\"SomeThing\" key=\"SomeKey\" value=\"000\"/>",
        "<property id=\"SomeThing\" key=\"SomeKey\" value=\"00X\"/>",
    ];

    [TestMethod]
    public void Issue20087ColumnSelectWithMouse()
    {
        var editor = CursorTestEditor.Lines(PropertyLines);
        editor.MoveTo(10, 10, false);
        editor.AssertCursor(10, 10);

        var expected = new[]
        {
            Sel(10, 10, 10, 1),
            Sel(9, 10, 9, 1),
            Sel(8, 10, 8, 1),
            Sel(7, 10, 7, 1),
            Sel(6, 10, 6, 1),
            Sel(5, 10, 5, 1),
            Sel(4, 10, 4, 1),
            Sel(3, 10, 3, 1),
            Sel(2, 10, 2, 1),
            Sel(1, 10, 1, 1),
        };
        ColumnSelectMouse(editor, 1, 1, 1, true);
        editor.AssertSelections(expected);

        ColumnSelectMouse(editor, 1, 1, 1, true);
        editor.AssertSelections(expected);
    }

    [TestMethod]
    public void Issue20087ColumnSelectWithKeyboard()
    {
        var editor = CursorTestEditor.Lines(PropertyLines);
        editor.MoveTo(10, 10, false);
        editor.AssertCursor(10, 10);

        ColumnSelectKeyboard(editor, ColumnSelectCommand.Left);
        editor.AssertSelections(Sel(10, 10, 10, 9));

        ColumnSelectKeyboard(editor, ColumnSelectCommand.Left);
        editor.AssertSelections(Sel(10, 10, 10, 8));

        ColumnSelectKeyboard(editor, ColumnSelectCommand.Right);
        editor.AssertSelections(Sel(10, 10, 10, 9));

        ColumnSelectKeyboard(editor, ColumnSelectCommand.Up);
        editor.AssertSelections(Sel(10, 10, 10, 9), Sel(9, 10, 9, 9));

        ColumnSelectKeyboard(editor, ColumnSelectCommand.Down);
        editor.AssertSelections(Sel(10, 10, 10, 9));
    }

    [TestMethod]
    public void Issue118062ColumnSelectionCannotSelectFirstPositionOfALine()
    {
        var editor = CursorTestEditor.Lines("hello world");
        editor.MoveTo(1, 2, false);
        editor.AssertCursor(1, 2);

        ColumnSelectKeyboard(editor, ColumnSelectCommand.Left);
        editor.AssertSelections(Sel(1, 2, 1, 1));
    }

    [TestMethod]
    public void ColumnSelectWithKeyboard()
    {
        var editor = CursorTestEditor.Lines(
            "var gulp = require(\"gulp\");",
            "var path = require(\"path\");",
            "var rimraf = require(\"rimraf\");",
            "var isarray = require(\"isarray\");",
            "var merge = require(\"merge-stream\");",
            "var concat = require(\"gulp-concat\");",
            "var newer = require(\"gulp-newer\");"
        );
        const ColumnSelectCommand Down = ColumnSelectCommand.Down;
        const ColumnSelectCommand Left = ColumnSelectCommand.Left;
        const ColumnSelectCommand Right = ColumnSelectCommand.Right;
        Selection[] Rows(params int[] ends) =>
            Enumerable.Range(1, 7).Select(l => Sel(l, 4, l, ends[l - 1])).ToArray();

        editor.MoveTo(1, 4, false);
        editor.AssertCursor(1, 4);

        ColumnSelectKeyboard(editor, Right);
        editor.AssertSelections(Sel(1, 4, 1, 5));

        ColumnSelectKeyboard(editor, Down);
        editor.AssertSelections(Sel(1, 4, 1, 5), Sel(2, 4, 2, 5));

        ColumnSelectKeyboard(editor, Down);
        editor.AssertSelections(Sel(1, 4, 1, 5), Sel(2, 4, 2, 5), Sel(3, 4, 3, 5));

        for (var i = 0; i < 4; i++)
            ColumnSelectKeyboard(editor, Down);
        editor.AssertSelections(Rows(5, 5, 5, 5, 5, 5, 5));

        ColumnSelectKeyboard(editor, Right);
        editor.AssertSelections(Rows(6, 6, 6, 6, 6, 6, 6));

        for (var i = 0; i < 10; i++)
            ColumnSelectKeyboard(editor, Right);
        editor.AssertSelections(Rows(16, 16, 16, 16, 16, 16, 16));

        for (var i = 0; i < 10; i++)
            ColumnSelectKeyboard(editor, Right);
        editor.AssertSelections(Rows(26, 26, 26, 26, 26, 26, 26));

        for (var i = 0; i < 2; i++)
            ColumnSelectKeyboard(editor, Right);
        editor.AssertSelections(Rows(28, 28, 28, 28, 28, 28, 28));

        for (var i = 0; i < 4; i++)
            ColumnSelectKeyboard(editor, Right);
        editor.AssertSelections(Rows(28, 28, 32, 32, 32, 32, 32));

        for (var i = 0; i < 2; i++)
            ColumnSelectKeyboard(editor, Right);
        editor.AssertSelections(Rows(28, 28, 32, 34, 34, 34, 34));

        ColumnSelectKeyboard(editor, Right);
        editor.AssertSelections(Rows(28, 28, 32, 34, 35, 35, 35));

        for (var i = 0; i < 3; i++)
            ColumnSelectKeyboard(editor, Right);
        editor.AssertSelections(Rows(28, 28, 32, 34, 37, 37, 35));

        ColumnSelectKeyboard(editor, Right);
        editor.AssertSelections(Rows(28, 28, 32, 34, 37, 37, 35));

        for (var i = 0; i < 4; i++)
            ColumnSelectKeyboard(editor, Right);
        editor.AssertSelections(Rows(28, 28, 32, 34, 37, 37, 35));

        ColumnSelectKeyboard(editor, Left);
        editor.AssertSelections(Rows(28, 28, 32, 34, 36, 36, 35));
    }
}
