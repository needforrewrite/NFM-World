namespace NFMWorld.Library.Test.CodeEditing;

using NFMWorld.Reactor.CodeEditing;
using static NFMWorld.Library.Test.CodeEditing.CursorPositions;

[TestClass]
public class CursorEditingTests
{
    private static CursorConfig Config(Action<CursorConfig> f)
    {
        var config = new CursorConfig();
        f(config);

        return config;
    }

    [TestMethod]
    public void IssueMonacoEditor443IndentationOfASingleRowDeletesSelectedText()
    {
        var editor = CursorTestEditor.LinesWithConfig(
            ["Hello world!", "another line"],
            Config(c => c.InsertSpaces = false)
        );
        editor.SetSelections(Sel(1, 1, 1, 13));
        editor.Tab();
        editor.AssertSelection(Sel(1, 1, 1, 14));
    }

    [TestMethod]
    public void Bug9121AutoIndentUndoRedoIsFunky()
    {
        var editor = CursorTestEditor.WithConfig("", Config(c => c.InsertSpaces = false));
        editor.TypeKeyboard("\n");
        Assert.AreEqual("\n", editor.Value, "assert1");

        editor.Tab();
        Assert.AreEqual("\n\t", editor.Value, "assert2");

        editor.TypeKeyboard("\n");
        Assert.AreEqual("\n\t\n\t", editor.Value, "assert3");

        editor.TypeRaw("x");
        Assert.AreEqual("\n\t\n\tx", editor.Value, "assert4");

        editor.MoveLeft(false);
        Assert.AreEqual("\n\t\n\tx", editor.Value, "assert5");

        editor.DeleteLeft();
        Assert.AreEqual("\n\t\nx", editor.Value, "assert6");

        editor.DeleteLeft();
        Assert.AreEqual("\n\tx", editor.Value, "assert7");

        editor.DeleteLeft();
        Assert.AreEqual("\nx", editor.Value, "assert8");

        editor.DeleteLeft();
        Assert.AreEqual("x", editor.Value, "assert9");

        editor.Undo();
        Assert.AreEqual("\nx", editor.Value, "assert10");

        editor.Undo();
        Assert.AreEqual("\n\t\nx", editor.Value, "assert11");

        editor.Undo();
        Assert.AreEqual("\n\t\n\tx", editor.Value, "assert12");

        editor.Redo();
        Assert.AreEqual("\n\t\nx", editor.Value, "assert13");

        editor.Redo();
        Assert.AreEqual("\nx", editor.Value, "assert14");

        editor.Redo();
        Assert.AreEqual("x", editor.Value, "assert15");
    }

    [TestMethod]
    public void Bug16815ShiftTabDoesntGoBackToTabstop()
    {
        var editor = CursorTestEditor.Lines("     function baz() {");
        editor.MoveTo(1, 6, false);
        editor.AssertSelection(Sel(1, 6, 1, 6));

        editor.Outdent();
        Assert.AreEqual("    function baz() {", editor.Line(1));
        editor.AssertSelection(Sel(1, 5, 1, 5));
    }

    [TestMethod]
    public void Bug18293CantOutdentWhitespaceLine()
    {
        var editor = CursorTestEditor.Lines("      ");
        editor.MoveTo(1, 7, false);
        editor.AssertSelection(Sel(1, 7, 1, 7));

        editor.Outdent();
        Assert.AreEqual("    ", editor.Line(1));
        editor.AssertSelection(Sel(1, 5, 1, 5));
    }

    [TestMethod]
    public void Issue95591UnindentingMovesCursorToBeginningOfLine()
    {
        var editor = CursorTestEditor.LinesWithConfig(["        "], Config(c => c.UseTabStops = false));
        editor.MoveTo(1, 9, false);
        editor.AssertSelection(Sel(1, 9, 1, 9));

        editor.Outdent();
        Assert.AreEqual("    ", editor.Line(1));
        editor.AssertSelection(Sel(1, 5, 1, 5));
    }

    [TestMethod]
    public void Bug16657TabOnEmptyLineOfZeroIndentationMovesCursorTo11()
    {
        var editor = CursorTestEditor.LinesWithConfig(
            [
                "function baz() {",
                "\tfunction hello() { // something here",
                "\t",
                "",
                "\t}",
                "}",
                "",
            ],
            Config(c => c.InsertSpaces = false)
        );
        editor.MoveTo(7, 1, false);
        editor.AssertSelection(Sel(7, 1, 7, 1));

        editor.Tab();
        Assert.AreEqual("\t", editor.Line(7));
        editor.AssertSelection(Sel(7, 2, 7, 2));
    }

    [TestMethod]
    public void Bug16740CutLineDoesntQuiteCutTheLastLine()
    {
        var editor = CursorTestEditor.Lines("asdasd", "qwerty");
        editor.MoveTo(2, 1, false);
        editor.AssertSelection(Sel(2, 1, 2, 1));
        editor.Cut();
        Assert.AreEqual(1, editor.LineCount);
        Assert.AreEqual("asdasd", editor.Line(1));

        editor = CursorTestEditor.Lines("asdasd", "");
        editor.MoveTo(2, 1, false);
        editor.AssertSelection(Sel(2, 1, 2, 1));
        editor.Cut();
        Assert.AreEqual(1, editor.LineCount);
        Assert.AreEqual("asdasd", editor.Line(1));

        editor.Cut();
        Assert.AreEqual(1, editor.LineCount);
        Assert.AreEqual("", editor.Line(1));
    }

    [TestMethod]
    public void Issue128602WhenCuttingMultipleLinesTheLastLineWillNotBeErased()
    {
        var editor = CursorTestEditor.Lines("a1", "a2", "a3");
        editor.SetSelections(Sel(1, 1, 1, 1), Sel(2, 1, 2, 1), Sel(3, 1, 3, 1));
        editor.Cut();
        Assert.AreEqual(1, editor.LineCount);
        Assert.AreEqual("", editor.Line(1));
    }

    [TestMethod]
    public void Issue1140BackspaceStopsPrematurely()
    {
        var editor = CursorTestEditor.Lines("function baz() {", "  return 1;", "};");
        editor.MoveTo(3, 2, false);
        editor.MoveTo(1, 14, true);
        editor.AssertSelection(Sel(3, 2, 1, 14));

        editor.DeleteLeft();
        editor.AssertSelection(Sel(1, 14, 1, 14));
        Assert.AreEqual(1, editor.LineCount);
        Assert.AreEqual("function baz(;", editor.Line(1));
    }

    [TestMethod]
    public void Issue10212PastingEntireLineDoesNotReplaceSelection()
    {
        var editor = CursorTestEditor.Lines("line1", "line2");
        editor.MoveTo(2, 1, false);
        editor.MoveTo(2, 6, true);

        editor.Paste("line1\n", true);

        Assert.AreEqual("line1", editor.Line(1));
        Assert.AreEqual("line1", editor.Line(2));
        Assert.AreEqual("", editor.Line(3));
    }

    [TestMethod]
    public void Issue74722PastingWholeLineDoesNotReplaceSelection()
    {
        var editor = CursorTestEditor.Lines("line1", "line sel 2", "line3");
        editor.SetSelections(Sel(2, 6, 2, 9));

        editor.Paste("line1\n", true);

        Assert.AreEqual("line1", editor.Line(1));
        Assert.AreEqual("line line1", editor.Line(2));
        Assert.AreEqual(" 2", editor.Line(3));
        Assert.AreEqual("line3", editor.Line(4));
    }

    [TestMethod]
    public void Issue4996MultipleCursorPastePastesContentsOfAllCursors()
    {
        var editor = CursorTestEditor.Lines("line1", "line2", "line3");
        editor.SetSelections(Sel(1, 1, 1, 1), Sel(2, 1, 2, 1));

        editor.Paste("a\nb\nc\nd", false, ["a\nb", "c\nd"]);

        Assert.AreEqual(string.Join("\n", "a", "bline1", "c", "dline2", "line3"), editor.Value);
    }

    [TestMethod]
    public void Issue16155PasteIntoMultipleCursorsEdgeCase()
    {
        var editor = CursorTestEditor.Lines("test", "test", "test", "test");
        editor.SetSelections(
            Sel(1, 1, 1, 5),
            Sel(2, 1, 2, 5),
            Sel(3, 1, 3, 5),
            Sel(4, 1, 4, 5)
        );

        editor.Paste("aaa\nbbb\nccc\n", false);

        Assert.AreEqual(
            string.Join("\n", "aaa", "bbb", "ccc", "", "aaa", "bbb", "ccc", "", "aaa", "bbb", "ccc", "", "aaa", "bbb", "ccc", ""),
            editor.Value
        );
    }

    [TestMethod]
    public void Issue43722MultilinePasteDoesntWorkAnymore()
    {
        var editor = CursorTestEditor.Lines("test", "test", "test", "test");
        editor.SetSelections(
            Sel(1, 1, 1, 5),
            Sel(2, 1, 2, 5),
            Sel(3, 1, 3, 5),
            Sel(4, 1, 4, 5)
        );

        editor.Paste("aaa\r\nbbb\r\nccc\r\nddd\r\n", false);

        Assert.AreEqual(string.Join("\n", "aaa", "bbb", "ccc", "ddd"), editor.Value);
    }

    [TestMethod]
    public void Issue464401PastingAMultiLineSelectionIntoEveryInsertionPoint()
    {
        var editor = CursorTestEditor.Lines("line1", "line2", "line3");
        editor.SetSelections(Sel(1, 1, 1, 1), Sel(2, 1, 2, 1), Sel(3, 1, 3, 1));

        editor.Paste("a\nb\nc", false);

        Assert.AreEqual(string.Join("\n", "aline1", "bline2", "cline3"), editor.Value);
    }

    [TestMethod]
    public void Issue464402PastingAMultiLineSelectionIntoEveryInsertionPoint()
    {
        var editor = CursorTestEditor.Lines("line1", "line2", "line3");
        editor.SetSelections(Sel(1, 1, 1, 1), Sel(2, 1, 2, 1), Sel(3, 1, 3, 1));

        editor.Paste("a\nb\nc\n", false);

        Assert.AreEqual(string.Join("\n", "aline1", "bline2", "cline3"), editor.Value);
    }

    [TestMethod]
    public void Issue256039PasteFromMultipleCursorsWithEmptySelectionsAndMultiCursorPasteFull()
    {
        var editor = CursorTestEditor.LinesWithConfig(
            ["line1", "line2", "line3"],
            Config(c => c.MultiCursorPaste = NFMWorld.Reactor.CodeEditing.MultiCursorPaste.Full)
        );
        editor.SetSelections(Sel(1, 1, 1, 1), Sel(2, 1, 2, 1));

        editor.Paste("line1\nline2\n", true, ["line1\n", "line2\n"]);

        Assert.AreEqual(string.Join("\n", "line1", "line1", "line2", "line2", "line3"), editor.Value);
    }

    [TestMethod]
    public void Issue12950CannotDoubleClickToInsertEmojiUsingOsxEmojiPanel()
    {
        var editor = CursorTestEditor.Lines("some lines", "and more lines", "just some text");
        editor.MoveTo(3, 1, false);

        editor.TypeKeyboard("\U0001F60D");

        Assert.AreEqual(string.Join("\n", "some lines", "and more lines", "\U0001F60Djust some text"), editor.Value);
    }

    [TestMethod]
    public void Issue3463PressingTabAddsSpacesButNotAsManyAsForATab()
    {
        var editor = CursorTestEditor.Lines("function a() {", "\tvar a = {", "\t\tx: 3", "\t};", "}");
        editor.MoveTo(3, 2, false);
        editor.Tab();
        Assert.AreEqual("\t    \tx: 3", editor.Line(3));
    }

    [TestMethod]
    public void Issue4312TryingToTypeATabCharacterOverASequenceOfSpaces()
    {
        var editor = CursorTestEditor.LinesWithConfig(
            [
                "var foo = 123;       // this is a comment",
                "var bar = 4;       // another comment",
            ],
            Config(c => c.InsertSpaces = false)
        );
        editor.MoveTo(1, 15, false);
        editor.MoveTo(1, 22, true);
        editor.Tab();
        Assert.AreEqual("var foo = 123;\t// this is a comment", editor.Line(1));
    }

    [TestMethod]
    public void Issue832WordRight()
    {
        var editor = CursorTestEditor.Lines("   /* Just some   more   text a+= 3 +5-3 + 7 */  ");
        editor.MoveTo(1, 1, false);

        void AssertWordRight(int col, string expected)
        {
            editor.WordSelect(1, col, col != 1);
            var selection = editor.Selections[0];
            Assert.AreEqual(0, selection.Start.Column, $"TEST FOR {col}");
            Assert.AreEqual(expected.Length, selection.End.Column, $"TEST FOR {col}");
        }

        AssertWordRight(1, "   ");
        AssertWordRight(2, "   ");
        AssertWordRight(3, "   ");
        AssertWordRight(4, "   ");
        AssertWordRight(5, "   /");
        AssertWordRight(6, "   /*");
        AssertWordRight(7, "   /* ");
        AssertWordRight(8, "   /* Just");
        AssertWordRight(9, "   /* Just");
        AssertWordRight(10, "   /* Just");
        AssertWordRight(11, "   /* Just");
        AssertWordRight(12, "   /* Just ");
        AssertWordRight(13, "   /* Just some");
        AssertWordRight(14, "   /* Just some");
        AssertWordRight(15, "   /* Just some");
        AssertWordRight(16, "   /* Just some");
        AssertWordRight(17, "   /* Just some ");
        AssertWordRight(18, "   /* Just some  ");
        AssertWordRight(19, "   /* Just some   ");
        AssertWordRight(20, "   /* Just some   more");
        AssertWordRight(21, "   /* Just some   more");
        AssertWordRight(22, "   /* Just some   more");
        AssertWordRight(23, "   /* Just some   more");
        AssertWordRight(24, "   /* Just some   more ");
        AssertWordRight(25, "   /* Just some   more  ");
        AssertWordRight(26, "   /* Just some   more   ");
        AssertWordRight(27, "   /* Just some   more   text");
        AssertWordRight(28, "   /* Just some   more   text");
        AssertWordRight(29, "   /* Just some   more   text");
        AssertWordRight(30, "   /* Just some   more   text");
        AssertWordRight(31, "   /* Just some   more   text ");
        AssertWordRight(32, "   /* Just some   more   text a");
        AssertWordRight(33, "   /* Just some   more   text a+");
        AssertWordRight(34, "   /* Just some   more   text a+=");
        AssertWordRight(35, "   /* Just some   more   text a+= ");
        AssertWordRight(36, "   /* Just some   more   text a+= 3");
        AssertWordRight(37, "   /* Just some   more   text a+= 3 ");
        AssertWordRight(38, "   /* Just some   more   text a+= 3 +");
        AssertWordRight(39, "   /* Just some   more   text a+= 3 +5");
        AssertWordRight(40, "   /* Just some   more   text a+= 3 +5-");
        AssertWordRight(41, "   /* Just some   more   text a+= 3 +5-3");
        AssertWordRight(42, "   /* Just some   more   text a+= 3 +5-3 ");
        AssertWordRight(43, "   /* Just some   more   text a+= 3 +5-3 +");
        AssertWordRight(44, "   /* Just some   more   text a+= 3 +5-3 + ");
        AssertWordRight(45, "   /* Just some   more   text a+= 3 +5-3 + 7");
        AssertWordRight(46, "   /* Just some   more   text a+= 3 +5-3 + 7 ");
        AssertWordRight(47, "   /* Just some   more   text a+= 3 +5-3 + 7 *");
        AssertWordRight(48, "   /* Just some   more   text a+= 3 +5-3 + 7 */");
        AssertWordRight(49, "   /* Just some   more   text a+= 3 +5-3 + 7 */ ");
        AssertWordRight(50, "   /* Just some   more   text a+= 3 +5-3 + 7 */  ");
    }

    [TestMethod]
    public void Issue33788WrongCursorPositionWhenDoubleClickToSelectAWord()
    {
        var editor = CursorTestEditor.Lines("Just some text");
        editor.WordSelect(1, 8, false);
        editor.AssertSelection(Sel(1, 6, 1, 10));

        editor.WordSelect(1, 8, true);
        editor.AssertSelection(Sel(1, 6, 1, 10));
    }

    [TestMethod]
    public void Issue12887DoubleClickHighlightingSeparatingWhiteSpace()
    {
        var editor = CursorTestEditor.Lines("abc def");
        editor.WordSelect(1, 5, false);
        editor.AssertSelection(Sel(1, 5, 1, 8));
    }

    [TestMethod]
    public void DoubleClickOnPunctuationShouldSelectTheCharacterNotAdjacentSpace()
    {
        var editor = CursorTestEditor.Lines("// a b c 1 2 3 ~ ! @ # $ % ^ & * ( ) _ + \\ /");
        editor.WordSelect(1, 20, false);
        editor.AssertSelection(Sel(1, 20, 1, 21));
        editor.WordSelect(1, 22, false);
        editor.AssertSelection(Sel(1, 22, 1, 23));
        editor.WordSelect(1, 18, false);
        editor.AssertSelection(Sel(1, 18, 1, 19));
        editor.WordSelect(1, 1, false);
        editor.AssertSelection(Sel(1, 1, 1, 3));
        editor.WordSelect(1, 2, false);
        editor.AssertSelection(Sel(1, 1, 1, 3));
        editor.WordSelect(1, 42, false);
        editor.AssertSelection(Sel(1, 42, 1, 43));
    }

    [TestMethod]
    public void Issue9675UndoRedoAddsAStopInBetweenChnCharacters()
    {
        var editor = new CursorTestEditor("");
        editor.AssertCursor(1, 1);

        void Composition(string text, int replacePrev)
        {
            var op = Typing.CompositionType(
                editor.Buffer.Rope,
                editor.Cursors,
                text,
                replacePrev,
                0,
                0,
                editor.Prev
            );
            editor.Apply(op);
        }

        editor.TypeKeyboard("\uFF53");
        Composition("\u305B", 1);
        Composition("\u305B\uFF4E", 1);
        Composition("\u305B\u3093", 2);
        Composition("\u305B\u3093\uFF53", 2);
        Composition("\u305B\u3093\u305B", 3);
        Composition("\u305B\u3093\u305B", 3);
        Composition("\u305B\u3093\u305B\u3044", 3);
        Composition("\u305B\u3093\u305B\u3044", 4);
        Composition("\u305B\u3093\u305B\u3044", 4);
        Composition("\u305B\u3093\u305B\u3044", 4);

        Assert.AreEqual("\u305B\u3093\u305B\u3044", editor.Line(1));
        editor.AssertCursor(1, 5);

        editor.Undo();
        Assert.AreEqual("", editor.Line(1));
        editor.AssertCursor(1, 1);
    }

    [TestMethod]
    public void Issue22717MovingTextCursorCauseAnIncorrectPositionInChinese()
    {
        var editor = CursorTestEditor.Lines(
            "\u4E00\u4E8C\u4E09\u56DB\u4E94\u516D\u4E03\u516B\u4E5D\u5341",
            "12345678901234567890"
        );
        editor.SetSelections(Sel(1, 5, 1, 5));

        editor.MoveDown(false);
        editor.AssertSelection(Sel(2, 9, 2, 9));

        editor.MoveRight(false);
        editor.AssertSelection(Sel(2, 10, 2, 10));

        editor.MoveRight(false);
        editor.AssertSelection(Sel(2, 11, 2, 11));

        editor.MoveUp(false);
        editor.AssertSelection(Sel(1, 6, 1, 6));
    }

    [TestMethod]
    public void Issue85712PasteLineMovesCursorToStartOfCurrentLineRatherThanNextLine()
    {
        var editor = CursorTestEditor.Lines("abc123", "");
        editor.SetSelections(Sel(2, 1, 2, 1));
        editor.Paste("something\n", true);
        Assert.AreEqual(string.Join("\n", "abc123", "something", ""), editor.Value);
        editor.AssertCursor(3, 1);
    }

    private const string Thai = "\u0E2A\u0E27\u0E31\u0E2A\u0E14\u0E35";

    private static void AssertThaiLeftDelete(CursorConfig config)
    {
        var editor = CursorTestEditor.LinesWithConfig([Thai], config);
        editor.SetSelections(Sel(1, 7, 1, 7));

        foreach (var expected in new[]
                 {
                     "\u0E2A\u0E27\u0E31\u0E2A\u0E14",
                     "\u0E2A\u0E27\u0E31\u0E2A",
                     "\u0E2A\u0E27\u0E31",
                     "\u0E2A\u0E27",
                     "\u0E2A",
                     "",
                 })
        {
            editor.DeleteLeft();
            Assert.AreEqual(expected, editor.Value);
        }
    }

    [TestMethod]
    public void Issue84897LeftDeleteBehaviorInSomeLanguagesIsChanged()
    {
        AssertThaiLeftDelete(new CursorConfig());
    }

    [TestMethod]
    public void Issue122914LeftDeleteBehaviorInSomeLanguagesIsChangedUseTabStopsFalse()
    {
        AssertThaiLeftDelete(Config(c => c.UseTabStops = false));
    }

    [TestMethod]
    public void Issue99629EmojiModifiersInTextTreatedSeparatelyWhenUsingBackspace()
    {
        var text = "\U0001F476\U0001F3FE";
        var editor = CursorTestEditor.LinesWithConfig([text], Config(c => c.UseTabStops = false));
        var len = text.Length;
        editor.SetSelections(Sel(1, 1 + len, 1, 1 + len));

        editor.DeleteLeft();
        Assert.AreEqual("", editor.Value);
    }

    [TestMethod]
    public void Issue99629EmojiModifiersInTextTreatedSeparatelyWhenUsingBackspaceZwjSequence()
    {
        var text = "\U0001F468\u200D\U0001F469\U0001F3FD\u200D\U0001F467\u200D\U0001F466";
        var editor = CursorTestEditor.LinesWithConfig([text], Config(c => c.UseTabStops = false));
        var len = text.Length;
        editor.SetSelections(Sel(1, 1 + len, 1, 1 + len));

        editor.DeleteLeft();
        Assert.AreEqual("\U0001F468\u200D\U0001F469\U0001F3FD\u200D\U0001F467", editor.Value);

        editor.DeleteLeft();
        Assert.AreEqual("\U0001F468\u200D\U0001F469\U0001F3FD", editor.Value);

        editor.DeleteLeft();
        Assert.AreEqual("\U0001F468", editor.Value);

        editor.DeleteLeft();
        Assert.AreEqual("", editor.Value);
    }

    [TestMethod]
    public void Issue105730MoveLeftBehavesDifferentlyForMultipleCursors()
    {
        var editor = new CursorTestEditor("asdfghjkl, asdfghjkl, asdfghjkl, ");
        var selections = new[] { Sel(1, 10, 1, 12), Sel(1, 21, 1, 23), Sel(1, 32, 1, 34) };
        editor.SetSelections(selections);
        editor.MoveLeft(false);
        editor.AssertSelections(Sel(1, 10, 1, 10), Sel(1, 21, 1, 21), Sel(1, 32, 1, 32));

        editor.SetSelections(selections);
        editor.MoveLeft(true);
        editor.AssertSelections(Sel(1, 10, 1, 11), Sel(1, 21, 1, 22), Sel(1, 32, 1, 33));
    }

    [TestMethod]
    public void Issue105730MoveRightShouldAlwaysSkipWrapPoint()
    {
        var editor = new CursorTestEditor("asdfghjkl, asdfghjkl, asdfghjkl, \nasdfghjkl,");
        editor.SetSelections(Sel(1, 22, 1, 22));
        editor.MoveRight(false);
        editor.MoveRight(false);
        editor.AssertSelections(Sel(1, 24, 1, 24));

        editor.SetSelections(Sel(1, 22, 1, 22));
        editor.MoveRight(true);
        editor.MoveRight(true);
        editor.AssertSelections(Sel(1, 22, 1, 24));
    }

    [TestMethod]
    public void Issue123178StickyTabInConsecutiveWrappedLines()
    {
        var editor = CursorTestEditor.WithConfig(
            "    aaaa        aaaa",
            Config(c =>
                {
                    c.TabSize = 4;
                    c.StickyTabStops = true;
                }
            )
        );
        editor.SetSelections(Sel(1, 9, 1, 9));
        editor.MoveRight(false);
        editor.AssertSelections(Sel(1, 10, 1, 10));

        editor.MoveLeft(false);
        editor.AssertSelections(Sel(1, 9, 1, 9));
    }

    [TestMethod]
    public void CursorHonorsInsertSpacesConfigurationOnNewLine()
    {
        var editor = CursorTestEditor.Lines(
            "    \tMy First Line\t ",
            "\tMy Second Line",
            "    Third Line",
            "",
            "1"
        );
        editor.MoveTo(1, 21, false);
        editor.TypeKeyboard("\n");
        Assert.AreEqual("    \tMy First Line\t ", editor.Line(1));
        Assert.AreEqual("        ", editor.Line(2));
    }

    [TestMethod]
    public void CursorHonorsInsertSpacesConfigurationOnTab()
    {
        var editor = CursorTestEditor.LinesWithConfig(
            [
                "    \tMy First Line\t ",
                "My Second Line123",
                "    Third Line",
                "",
                "1",
            ],
            Config(c =>
                {
                    c.TabSize = 13;
                    c.IndentSize = 13;
                }
            )
        );

        void Check(int column, string expected, bool undo)
        {
            Assert.AreEqual("My Second Line123", editor.Line(2));
            editor.MoveTo(2, column, false);
            editor.Tab();
            Assert.AreEqual(expected, editor.Line(2));
            if (undo)
                editor.Undo();
        }

        Check(1, "             My Second Line123", true);
        Check(2, "M            y Second Line123", true);
        Check(3, "My            Second Line123", true);
        Check(4, "My           Second Line123", true);
        Check(5, "My S         econd Line123", true);
        Check(5, "My S         econd Line123", true);
        Check(13, "My Second Li ne123", true);
        Check(14, "My Second Lin             e123", false);
    }

    [TestMethod]
    public void Issue148256PressingEnterCreatesLineWithBadIndentWithInsertSpacesTrue()
    {
        var editor = CursorTestEditor.Lines("  \t");
        editor.MoveTo(1, 4, false);
        editor.TypeKeyboard("\n");
        Assert.AreEqual("  \t\n    ", editor.Value);
    }

    [TestMethod]
    public void Issue148256PressingEnterCreatesLineWithBadIndentWithInsertSpacesFalse()
    {
        var editor = CursorTestEditor.Lines("  \t");
        editor.Config.InsertSpaces = false;
        editor.MoveTo(1, 4, false);
        editor.TypeKeyboard("\n");
        Assert.AreEqual("  \t\n\t", editor.Value);
    }

    [TestMethod]
    public void RemoveAutoWhitespaceOff()
    {
        var editor = CursorTestEditor.Lines("    some  line abc  ");
        var len = editor.Line(1).Length;
        editor.MoveTo(1, len + 1, false);
        editor.TypeKeyboard("\n");
        Assert.AreEqual("    some  line abc  ", editor.Line(1));
        Assert.AreEqual("    ", editor.Line(2));

        editor.TypeKeyboard("\n");
        Assert.AreEqual("    some  line abc  ", editor.Line(1));
        Assert.AreEqual("    ", editor.Line(2));
        Assert.AreEqual("    ", editor.Line(3));
    }

    [TestMethod]
    public void Issue40695MaintainCursorPositionWhenCopyingLinesUsingCtrlCCtrlV()
    {
        var editor = CursorTestEditor.Lines(
            "    function f() {",
            "        // I'm gonna copy this line",
            "        // Another line",
            "        return 3;",
            "    }"
        );
        editor.SetSelections(Sel(4, 10, 4, 10));
        editor.Paste("        // I'm gonna copy this line\n", true);

        Assert.AreEqual(
            string.Join(
                "\n",
                "    function f() {",
                "        // I'm gonna copy this line",
                "        // Another line",
                "        // I'm gonna copy this line",
                "        return 3;",
                "    }"
            ),
            editor.Value
        );
        editor.AssertCursor(5, 10);
    }

    [TestMethod]
    public void UseTabStopsIsOff()
    {
        var editor = CursorTestEditor.LinesWithConfig(
            ["    x", "        a    ", "    "],
            Config(c => c.UseTabStops = false)
        );
        editor.MoveTo(2, 9, false);
        editor.DeleteLeft();
        Assert.AreEqual("       a    ", editor.Line(2));
    }

    [TestMethod]
    public void BackspaceRemovesWhitespacesWithTabSize()
    {
        var editor = CursorTestEditor.LinesWithConfig(
            [" \t \t     x", "        a    ", "    "],
            Config(c => c.UseTabStops = true)
        );
        var len = editor.Line(2).Length;
        editor.MoveTo(2, len + 1, false);
        editor.DeleteLeft();
        Assert.AreEqual("        a   ", editor.Line(2));

        editor.MoveTo(2, 9, false);
        editor.DeleteLeft();
        Assert.AreEqual("    a   ", editor.Line(2));

        editor.DeleteLeft();
        Assert.AreEqual("a   ", editor.Line(2));

        editor.Undo();
        Assert.AreEqual("        a   ", editor.Line(2));

        editor.MoveTo(1, 1, false);
        editor.DeleteLeft();
        Assert.AreEqual(" \t \t     x", editor.Line(1));

        editor.MoveTo(1, 10, false);
        editor.DeleteLeft();
        Assert.AreEqual(" \t \t    x", editor.Line(1));

        editor.DeleteLeft();
        Assert.AreEqual(" \t \tx", editor.Line(1));

        editor.DeleteLeft();
        Assert.AreEqual(" \tx", editor.Line(1));

        editor.DeleteLeft();
        Assert.AreEqual("x", editor.Line(1));

        len = editor.Line(3).Length;
        editor.MoveTo(3, len + 1, false);
        editor.DeleteLeft();
        Assert.AreEqual("", editor.Line(3));

        editor.DeleteLeft();
        Assert.AreEqual("x\n        a   ", editor.Value);

        editor.MoveTo(2, 3, false);
        editor.MoveTo(2, 4, true);
        editor.DeleteLeft();
        Assert.AreEqual("       a   ", editor.Line(2));
    }

    [TestMethod]
    public void Pr5423AutoIndentUndoRedoIsFunky()
    {
        var editor = CursorTestEditor.WithConfig("", Config(c => c.InsertSpaces = false));
        editor.TypeKeyboard("\n");
        Assert.AreEqual("\n", editor.Value, "assert1");

        editor.Tab();
        Assert.AreEqual("\n\t", editor.Value, "assert2");

        editor.TypeKeyboard("y");
        Assert.AreEqual("\n\ty", editor.Value, "assert2");

        editor.TypeKeyboard("\n");
        Assert.AreEqual("\n\ty\n\t", editor.Value, "assert3");

        editor.TypeRaw("x");
        Assert.AreEqual("\n\ty\n\tx", editor.Value, "assert4");

        editor.MoveLeft(false);
        Assert.AreEqual("\n\ty\n\tx", editor.Value, "assert5");

        editor.DeleteLeft();
        Assert.AreEqual("\n\ty\nx", editor.Value, "assert6");

        editor.DeleteLeft();
        Assert.AreEqual("\n\tyx", editor.Value, "assert7");

        editor.DeleteLeft();
        Assert.AreEqual("\n\tx", editor.Value, "assert8");

        editor.DeleteLeft();
        Assert.AreEqual("\nx", editor.Value, "assert9");

        editor.DeleteLeft();
        Assert.AreEqual("x", editor.Value, "assert10");

        editor.Undo();
        Assert.AreEqual("\nx", editor.Value, "assert11");

        editor.Undo();
        Assert.AreEqual("\n\ty\nx", editor.Value, "assert12");

        editor.Undo();
        Assert.AreEqual("\n\ty\n\tx", editor.Value, "assert13");

        editor.Redo();
        Assert.AreEqual("\n\ty\nx", editor.Value, "assert14");

        editor.Redo();
        Assert.AreEqual("\nx", editor.Value, "assert15");

        editor.Redo();
        Assert.AreEqual("x", editor.Value, "assert16");
    }

    [TestMethod]
    public void OnEnterWorksIfThereAreNoIndentationRules()
    {
        var editor = CursorTestEditor.LinesWithConfig(
            [
                "<?",
                "\tif (true) {",
                "\t\techo $hi;",
                "\t\techo $bye;",
                "\t}",
                "?>",
            ],
            Config(c => c.InsertSpaces = false)
        );
        editor.MoveTo(5, 3, false);
        editor.AssertSelection(Sel(5, 3, 5, 3));

        editor.TypeKeyboard("\n");
        Assert.AreEqual("\t", editor.Line(6));
        editor.AssertSelection(Sel(6, 2, 6, 2));
        Assert.AreEqual("\t}", editor.Line(5));
    }

    [TestMethod]
    public void OnEnterWorksIfThereAreNoIndentationRules2()
    {
        var editor = CursorTestEditor.LinesWithConfig(
            ["\tif (5)", "\t\treturn 5;", "\t"],
            Config(c => c.InsertSpaces = false)
        );
        editor.MoveTo(3, 2, false);
        editor.AssertSelection(Sel(3, 2, 3, 2));

        editor.TypeKeyboard("\n");
        editor.AssertSelection(Sel(4, 2, 4, 2));
        Assert.AreEqual("\t", editor.Line(4));
    }

    [TestMethod]
    public void Issue7100MouseWordSelectionIsStrangeWhenNonWordCharacterIsAtTheEndOfLine()
    {
        var editor = CursorTestEditor.Lines(
            "before.a",
            "before",
            "hello:",
            "there:",
            "this is strange:",
            "here",
            "it",
            "is"
        );
        editor.WordSelect(3, 7, false);
        editor.AssertSelection(Sel(3, 7, 3, 7));

        editor.WordSelect(4, 7, true);
        editor.AssertSelection(Sel(3, 7, 4, 7));
    }

    [TestMethod]
    public void Issue112039ShiftContinuingADoubleClickAndDragSelectionRemembersItsStartingMode()
    {
        var editor = CursorTestEditor.Lines("just some text", "and another line", "and another one");
        editor.WordSelect(2, 6, false);
        editor.MoveTo(1, 8, true);
        editor.AssertSelection(Sel(2, 12, 1, 6));
    }

    [TestMethod]
    public void Issue158236ShiftClickSelectionDoesNotWorkOnLineNumberIndicator()
    {
        var editor = CursorTestEditor.Lines("just some text", "and another line", "and another one");
        editor.MoveTo(3, 5, false);
        editor.LineSelect(2, 1, true);
        editor.AssertSelection(Sel(3, 5, 2, 1));
    }

    private static CursorTestEditor UndoStopsEditor() => CursorTestEditor.Lines("A  line", "Another line");

    [TestMethod]
    public void ThereIsAnUndoStopBetweenTypingAndDeletingLeft()
    {
        var editor = UndoStopsEditor();
        editor.SetSelections(Sel(1, 3, 1, 3));
        editor.TypeKeyboard("first");
        Assert.AreEqual("A first line", editor.Line(1));
        editor.AssertSelection(Sel(1, 8, 1, 8));

        editor.DeleteLeft();
        editor.DeleteLeft();
        Assert.AreEqual("A fir line", editor.Line(1));
        editor.AssertSelection(Sel(1, 6, 1, 6));

        editor.Undo();
        Assert.AreEqual("A first line", editor.Line(1));
        editor.AssertSelection(Sel(1, 8, 1, 8));

        editor.Undo();
        Assert.AreEqual("A  line", editor.Line(1));
        editor.AssertSelection(Sel(1, 3, 1, 3));
    }

    [TestMethod]
    public void ThereIsAnUndoStopBetweenTypingAndDeletingRight()
    {
        var editor = UndoStopsEditor();
        editor.SetSelections(Sel(1, 3, 1, 3));
        editor.TypeKeyboard("first");
        Assert.AreEqual("A first line", editor.Line(1));
        editor.AssertSelection(Sel(1, 8, 1, 8));

        editor.DeleteRight();
        editor.DeleteRight();
        Assert.AreEqual("A firstine", editor.Line(1));
        editor.AssertSelection(Sel(1, 8, 1, 8));

        editor.Undo();
        Assert.AreEqual("A first line", editor.Line(1));
        editor.AssertSelection(Sel(1, 8, 1, 8));

        editor.Undo();
        Assert.AreEqual("A  line", editor.Line(1));
        editor.AssertSelection(Sel(1, 3, 1, 3));
    }

    [TestMethod]
    public void ThereIsAnUndoStopBetweenDeletingLeftAndTyping()
    {
        var editor = UndoStopsEditor();
        editor.SetSelections(Sel(2, 8, 2, 8));
        for (var i = 0; i < 7; i++)
            editor.DeleteLeft();
        Assert.AreEqual(" line", editor.Line(2));
        editor.AssertSelection(Sel(2, 1, 2, 1));

        editor.TypeKeyboard("Second");
        Assert.AreEqual("Second line", editor.Line(2));
        editor.AssertSelection(Sel(2, 7, 2, 7));

        editor.Undo();
        Assert.AreEqual(" line", editor.Line(2));
        editor.AssertSelection(Sel(2, 1, 2, 1));

        editor.Undo();
        Assert.AreEqual("Another line", editor.Line(2));
        editor.AssertSelection(Sel(2, 8, 2, 8));
    }

    [TestMethod]
    public void ThereIsAnUndoStopBetweenDeletingLeftAndDeletingRight()
    {
        var editor = UndoStopsEditor();
        editor.SetSelections(Sel(2, 8, 2, 8));
        for (var i = 0; i < 7; i++)
            editor.DeleteLeft();
        Assert.AreEqual(" line", editor.Line(2));
        editor.AssertSelection(Sel(2, 1, 2, 1));

        for (var i = 0; i < 5; i++)
            editor.DeleteRight();
        Assert.AreEqual("", editor.Line(2));
        editor.AssertSelection(Sel(2, 1, 2, 1));

        editor.Undo();
        Assert.AreEqual(" line", editor.Line(2));
        editor.AssertSelection(Sel(2, 1, 2, 1));

        editor.Undo();
        Assert.AreEqual("Another line", editor.Line(2));
        editor.AssertSelection(Sel(2, 8, 2, 8));
    }

    [TestMethod]
    public void ThereIsAnUndoStopBetweenDeletingRightAndTyping()
    {
        var editor = UndoStopsEditor();
        editor.SetSelections(Sel(2, 9, 2, 9));
        for (var i = 0; i < 4; i++)
            editor.DeleteRight();
        Assert.AreEqual("Another ", editor.Line(2));
        editor.AssertSelection(Sel(2, 9, 2, 9));

        editor.TypeKeyboard("text");
        Assert.AreEqual("Another text", editor.Line(2));
        editor.AssertSelection(Sel(2, 13, 2, 13));

        editor.Undo();
        Assert.AreEqual("Another ", editor.Line(2));
        editor.AssertSelection(Sel(2, 9, 2, 9));

        editor.Undo();
        Assert.AreEqual("Another line", editor.Line(2));
        editor.AssertSelection(Sel(2, 9, 2, 9));
    }

    [TestMethod]
    public void ThereIsAnUndoStopBetweenDeletingRightAndDeletingLeft()
    {
        var editor = UndoStopsEditor();
        editor.SetSelections(Sel(2, 9, 2, 9));
        for (var i = 0; i < 4; i++)
            editor.DeleteRight();
        Assert.AreEqual("Another ", editor.Line(2));
        editor.AssertSelection(Sel(2, 9, 2, 9));

        for (var i = 0; i < 6; i++)
            editor.DeleteLeft();
        Assert.AreEqual("An", editor.Line(2));
        editor.AssertSelection(Sel(2, 3, 2, 3));

        editor.Undo();
        Assert.AreEqual("Another ", editor.Line(2));
        editor.AssertSelection(Sel(2, 9, 2, 9));

        editor.Undo();
        Assert.AreEqual("Another line", editor.Line(2));
        editor.AssertSelection(Sel(2, 9, 2, 9));
    }

    [TestMethod]
    public void InsertsUndoStopWhenTypingSpace()
    {
        var editor = UndoStopsEditor();
        editor.SetSelections(Sel(1, 3, 1, 3));
        editor.TypeKeyboard("first and interesting");
        Assert.AreEqual("A first and interesting line", editor.Line(1));
        editor.AssertSelection(Sel(1, 24, 1, 24));

        editor.Undo();
        Assert.AreEqual("A first and line", editor.Line(1));
        editor.AssertSelection(Sel(1, 12, 1, 12));

        editor.Undo();
        Assert.AreEqual("A first line", editor.Line(1));
        editor.AssertSelection(Sel(1, 8, 1, 8));

        editor.Undo();
        Assert.AreEqual("A  line", editor.Line(1));
        editor.AssertSelection(Sel(1, 3, 1, 3));
    }

    [TestMethod]
    public void Issue93585UndoMultiCursorEditCorruptsDocument()
    {
        var editor = CursorTestEditor.Lines("hello world", "hello world");
        editor.SetSelections(Sel(2, 7, 2, 12), Sel(1, 7, 1, 12));
        editor.TypeKeyboard("no");
        Assert.AreEqual("hello no\nhello no", editor.Value);

        editor.Undo();
        Assert.AreEqual("hello world\nhello world", editor.Value);
    }

    [TestMethod]
    public void ThereIsASingleUndoStopForConsecutiveWhitespaces()
    {
        var editor = CursorTestEditor.WithConfig("", Config(c => c.InsertSpaces = false));
        foreach (var s in new[] { "a", "b", " ", " ", "c", "d" })
            editor.TypeKeyboard(s);
        Assert.AreEqual("ab  cd", editor.Value, "assert1");

        editor.Undo();
        Assert.AreEqual("ab  ", editor.Value, "assert2");

        editor.Undo();
        Assert.AreEqual("ab", editor.Value, "assert3");

        editor.Undo();
        Assert.AreEqual("", editor.Value, "assert4");
    }

    [TestMethod]
    public void ThereIsNoUndoStopAfterASingleWhitespace()
    {
        var editor = CursorTestEditor.WithConfig("", Config(c => c.InsertSpaces = false));
        foreach (var s in new[] { "a", "b", " ", "c", "d" })
            editor.TypeKeyboard(s);
        Assert.AreEqual("ab cd", editor.Value, "assert1");

        editor.Undo();
        Assert.AreEqual("ab", editor.Value, "assert3");

        editor.Undo();
        Assert.AreEqual("", editor.Value, "assert4");
    }
}
