namespace NFMWorld.Library.Test.CodeEditing;

using NFMWorld.Reactor.CodeEditing;
using static NFMWorld.Library.Test.CodeEditing.CursorLanguageConfigs;
using static NFMWorld.Library.Test.CodeEditing.CursorPositions;

[TestClass]
public class CursorLanguageTests
{
    private static CursorTestEditor UsingCursor(string[] text, LanguageConfiguration language) =>
        CursorTestEditor.Lines(text).WithLanguage(language);

    private static CursorTestEditor UsingCursorWith(
        string[] text,
        LanguageConfiguration language,
        Action<CursorConfig> f
    )
    {
        var config = new CursorConfig();
        f(config);

        return CursorTestEditor.LinesWithConfig(text, config).WithLanguage(language);
    }

    private static (string Before, string After) Utf16Split(string s, int column)
    {
        var at = Math.Min(column, s.Length);

        return (s[..at], s[at..]);
    }

    /// <summary>Monaco's <c>assertType</c>.</summary>
    private static void AssertType(
        CursorTestEditor ed,
        int line,
        int column,
        string chr,
        string expectedInsert,
        string message
    )
    {
        var content = ed.Line(line);
        var (before, after) = Utf16Split(content, column - 1);
        var expected = before + expectedInsert + after;
        ed.MoveTo(line, column, false);
        ed.TypeKeyboard(chr);
        Assert.AreEqual(expected, ed.Line(line), message);
        ed.Undo();
    }

    private enum ColumnType
    {
        Normal,
        Special1,
        Special2,
    }

    /// <summary>Monaco's <c>extractAutoClosingSpecialColumns</c>: index 1..=maxColumn.</summary>
    private static ColumnType[] ExtractAutoClosingSpecialColumns(int maxColumn, string annotatedLine)
    {
        var result = Enumerable.Repeat(ColumnType.Normal, maxColumn + 1).ToArray();
        var column = 1;

        foreach (var c in annotatedLine)
        {
            switch (c)
            {
                case '|':
                    result[column] = ColumnType.Special1;

                    break;
                case '!':
                    result[column] = ColumnType.Special2;

                    break;
                default:
                    column++;

                    break;
            }
        }

        return result;
    }

    private static int MaxColumn(CursorTestEditor ed, int line) => ed.Line(line).Length + 1;

    private static readonly string[] AutoClosingText =
    [
        "var a = [];",
        "var b = `asd`;",
        "var c = 'asd';",
        "var d = \"asd\";",
        "var e = /*3*/\t3;",
        "var f = /** 3 */3;",
        "var g = (3+5);",
        "var h = { a: 'value' };",
    ];

    private static void CheckOpenParenPositions(CursorTestEditor ed, string[] autoClosePositions)
    {
        for (var i = 0; i < autoClosePositions.Length; i++)
        {
            var lineNumber = i + 1;
            var columns = ExtractAutoClosingSpecialColumns(MaxColumn(ed, lineNumber), autoClosePositions[i]);

            for (var column = 1; column < columns.Length; column++)
            {
                if (columns[column] == ColumnType.Special1)
                    AssertType(ed, lineNumber, column, "(", "()", $"auto closes @ ({lineNumber}, {column})");
                else
                    AssertType(ed, lineNumber, column, "(", "(", $"does not auto close @ ({lineNumber}, {column})");
            }
        }
    }

    [TestMethod]
    public void Issue47733UndoManglesUnicodeCharacters()
    {
        var ed = UsingCursor(
            ["'👁'"],
            new LanguageConfiguration { SurroundingPairs = [Surround("%", "%")] }
        );
        ed.SetSelection(Sel(1, 1, 1, 2));
        ed.TypeKeyboard("%");
        Assert.AreEqual("%'%👁'", ed.Value, "assert1");
        ed.Undo();
        Assert.AreEqual("'👁'", ed.Value, "assert2");
    }

    [TestMethod]
    public void Bug11476DoubleBracketSurroundingUndoIsBroken()
    {
        var ed = UsingCursor(["hello"], SurroundingLanguage());
        ed.MoveTo(1, 3, false);
        ed.MoveTo(1, 5, true);
        ed.AssertSelection(Sel(1, 3, 1, 5));

        ed.TypeKeyboard("(");
        ed.AssertSelection(Sel(1, 4, 1, 6));

        ed.TypeKeyboard("(");
        ed.AssertSelection(Sel(1, 5, 1, 7));
    }

    [TestMethod]
    public void Issue206774SurroundSelectionCommandWithEmptyCharAfterSelectionShouldNotThrow()
    {
        var ed = UsingCursor(["hello world"], EmptyClosingSurroundLanguage());
        ed.MoveTo(1, 1, false);
        ed.MoveTo(1, 6, true);
        ed.AssertSelection(Sel(1, 1, 1, 6));
        ed.TypeKeyboard("<");
        Assert.AreEqual("<hello world", ed.Value);
    }

    [TestMethod]
    public void EnterAutoIndentsWithInsertSpacesSetting1()
    {
        var ed = UsingCursor(["\thello"], OnEnterLanguage(IndentAction.Indent));
        ed.MoveTo(1, 7, false);
        ed.AssertSelection(Sel(1, 7, 1, 7));
        ed.TypeKeyboard("\n");
        Assert.AreEqual("\thello\n        ", ed.Value);
    }

    [TestMethod]
    public void EnterAutoIndentsWithInsertSpacesSetting2()
    {
        var ed = UsingCursor(["\thello"], OnEnterLanguage(IndentAction.None));
        ed.MoveTo(1, 7, false);
        ed.AssertSelection(Sel(1, 7, 1, 7));
        ed.TypeKeyboard("\n");
        Assert.AreEqual("\thello\n    ", ed.Value);
    }

    [TestMethod]
    public void EnterAutoIndentsWithInsertSpacesSetting3()
    {
        var ed = UsingCursor(["\thell()"], OnEnterLanguage(IndentAction.IndentOutdent));
        ed.MoveTo(1, 7, false);
        ed.AssertSelection(Sel(1, 7, 1, 7));
        ed.TypeKeyboard("\n");
        Assert.AreEqual("\thell(\n        \n    )", ed.Value);
    }

    [TestMethod]
    public void Issue115033IndentAndAppendText()
    {
        var ed = UsingCursor(
            ["text"],
            new LanguageConfiguration
            {
                OnEnterRules = [OnEnter(Re(".*"), null, null, IndentAction.Indent, "x", null)],
            }
        );
        ed.MoveTo(1, 5, false);
        ed.TypeKeyboard("\n");
        Assert.AreEqual("text", ed.Line(1));
        Assert.AreEqual("    x", ed.Line(2));
        ed.AssertCursor(2, 6);
    }

    [TestMethod]
    public void Issue6862EditorRemovesAutoInsertedIndentationWhenFormattingOnType()
    {
        var ed = UsingCursor(["function foo (params: string) {}"], OnEnterLanguage(IndentAction.IndentOutdent));
        ed.MoveTo(1, 32, false);
        ed.TypeKeyboard("\n");
        Assert.AreEqual("function foo (params: string) {", ed.Line(1));
        Assert.AreEqual("    ", ed.Line(2));
        Assert.AreEqual("}", ed.Line(3));

        ed.ApplyExternalEdit((1, 13, 1, 14), "");
        Assert.AreEqual("function foo(params: string) {", ed.Line(1));
        Assert.AreEqual("    ", ed.Line(2));
        Assert.AreEqual("}", ed.Line(3));
    }

    [TestMethod]
    public void OnEnterWorksIfThereAreNoIndentationRules()
    {
        var ed = UsingCursorWith(
            [
                "<?",
                "\tif (true) {",
                "\t\techo $hi;",
                "\t\techo $bye;",
                "\t}",
                "?>",
            ],
            Plaintext(),
            c => c.InsertSpaces = false
        );
        ed.MoveTo(5, 3, false);
        ed.AssertSelection(Sel(5, 3, 5, 3));
        ed.TypeKeyboard("\n");
        Assert.AreEqual("\t", ed.Line(6));
        ed.AssertSelection(Sel(6, 2, 6, 2));
        Assert.AreEqual("\t}", ed.Line(5));
    }

    [TestMethod]
    public void OnEnterWorksIfThereAreNoIndentationRules2()
    {
        var ed = UsingCursorWith(
            ["\tif (5)", "\t\treturn 5;", "\t"],
            Plaintext(),
            c => c.InsertSpaces = false
        );
        ed.MoveTo(3, 2, false);
        ed.AssertSelection(Sel(3, 2, 3, 2));
        ed.TypeKeyboard("\n");
        ed.AssertSelection(Sel(4, 2, 4, 2));
        Assert.AreEqual("\t", ed.Line(4));
    }

    private static void NoTabs(CursorConfig c) => c.InsertSpaces = false;

    [TestMethod]
    public void EnterHonorsIncreaseIndentPattern()
    {
        var ed = UsingCursorWith(
            ["if (true) {", "\tif (true) {"],
            IndentRulesLanguage(),
            NoTabs
        );
        ed.MoveTo(1, 12, false);
        ed.AssertSelection(Sel(1, 12, 1, 12));
        ed.TypeKeyboard("\n");
        ed.AssertSelection(Sel(2, 2, 2, 2));

        ed.MoveTo(3, 13, false);
        ed.AssertSelection(Sel(3, 13, 3, 13));
        ed.TypeKeyboard("\n");
        ed.AssertSelection(Sel(4, 3, 4, 3));
    }

    [TestMethod]
    public void TypeHonorsDecreaseIndentPattern()
    {
        var ed = UsingCursor(["if (true) {", "\t"], IndentRulesLanguage());
        ed.MoveTo(2, 2, false);
        ed.AssertSelection(Sel(2, 2, 2, 2));
        ed.TypeKeyboard("}");
        ed.AssertSelection(Sel(2, 2, 2, 2));
        Assert.AreEqual("}", ed.Line(2), "001");
    }

    [TestMethod]
    public void EnterHonorsUnIndentedLinePattern()
    {
        var ed = UsingCursorWith(
            ["if (true) {", "\t\t\treturn true"],
            IndentRulesLanguage(),
            NoTabs
        );
        ed.MoveTo(2, 15, false);
        ed.AssertSelection(Sel(2, 15, 2, 15));
        ed.TypeKeyboard("\n");
        ed.AssertSelection(Sel(3, 2, 3, 2));
    }

    [TestMethod]
    public void EnterHonorsIndentNextLinePattern()
    {
        var ed = UsingCursorWith(
            ["if (true)", "\treturn true;", "if (true)", "\t\t\t\treturn true"],
            IndentRulesLanguage(),
            NoTabs
        );
        ed.MoveTo(2, 14, false);
        ed.AssertSelection(Sel(2, 14, 2, 14));
        ed.TypeKeyboard("\n");
        ed.AssertSelection(Sel(3, 1, 3, 1));

        ed.MoveTo(5, 16, false);
        ed.AssertSelection(Sel(5, 16, 5, 16));
        ed.TypeKeyboard("\n");
        ed.AssertSelection(Sel(6, 2, 6, 2));
    }

    [TestMethod]
    public void EnterHonorsIndentNextLinePattern2()
    {
        var ed = UsingCursorWith(
            ["if (true)", "\tif (true)"],
            IndentRulesLanguage(),
            NoTabs
        );
        ed.MoveTo(2, 11, false);
        ed.AssertSelection(Sel(2, 11, 2, 11));
        ed.TypeKeyboard("\n");
        ed.AssertSelection(Sel(3, 3, 3, 3));

        ed.TypeKeyboard("console.log();");
        ed.TypeKeyboard("\n");
        ed.AssertSelection(Sel(4, 1, 4, 1));
    }

    [TestMethod]
    public void EnterHonorsIntentialIndent()
    {
        var ed = UsingCursor(
            ["if (true) {", "\tif (true) {", "return true;", "}}"],
            IndentRulesLanguage()
        );
        ed.MoveTo(3, 13, false);
        ed.AssertSelection(Sel(3, 13, 3, 13));
        ed.TypeKeyboard("\n");
        ed.AssertSelection(Sel(4, 1, 4, 1));
        Assert.AreEqual("return true;", ed.Line(3), "001");
    }

    [TestMethod]
    public void EnterSupportsSelection1()
    {
        var ed = UsingCursorWith(
            ["if (true) {", "\tif (true) {", "\t\treturn true;", "\t}a}"],
            IndentRulesLanguage(),
            NoTabs
        );
        ed.MoveTo(4, 3, false);
        ed.MoveTo(4, 4, true);
        ed.AssertSelection(Sel(4, 3, 4, 4));
        ed.TypeKeyboard("\n");
        ed.AssertSelection(Sel(5, 1, 5, 1));
        Assert.AreEqual("\t}", ed.Line(4), "001");
    }

    [TestMethod]
    public void EnterSupportsSelection2()
    {
        var ed = UsingCursorWith(
            ["if (true) {", "\tif (true) {"],
            IndentRulesLanguage(),
            NoTabs
        );
        ed.MoveTo(2, 12, false);
        ed.MoveTo(2, 13, true);
        ed.AssertSelection(Sel(2, 12, 2, 13));
        ed.TypeKeyboard("\n");
        ed.AssertSelection(Sel(3, 3, 3, 3));
        ed.TypeKeyboard("\n");
        ed.AssertSelection(Sel(4, 3, 4, 3));
    }

    [TestMethod]
    public void EnterHonorsTabSizeAndInsertSpaces1()
    {
        var ed = UsingCursor(["if (true) {", "\tif (true) {"], IndentRulesLanguage());
        ed.MoveTo(1, 12, false);
        ed.AssertSelection(Sel(1, 12, 1, 12));
        ed.TypeKeyboard("\n");
        ed.AssertSelection(Sel(2, 5, 2, 5));

        ed.MoveTo(3, 13, false);
        ed.AssertSelection(Sel(3, 13, 3, 13));
        ed.TypeKeyboard("\n");
        ed.AssertSelection(Sel(4, 9, 4, 9));
    }

    [TestMethod]
    public void EnterHonorsTabSizeAndInsertSpaces2()
    {
        var ed = UsingCursor(["if (true) {", "    if (true) {"], IndentRulesLanguage());
        ed.MoveTo(1, 12, false);
        ed.AssertSelection(Sel(1, 12, 1, 12));
        ed.TypeKeyboard("\n");
        ed.AssertSelection(Sel(2, 5, 2, 5));

        ed.MoveTo(3, 16, false);
        ed.AssertSelection(Sel(3, 16, 3, 16));
        ed.TypeKeyboard("\n");
        Assert.AreEqual("    if (true) {", ed.Line(3));
        ed.AssertSelection(Sel(4, 9, 4, 9));
    }

    [TestMethod]
    public void EnterHonorsTabSizeAndInsertSpaces3()
    {
        var ed = UsingCursorWith(
            ["if (true) {", "    if (true) {"],
            IndentRulesLanguage(),
            NoTabs
        );
        ed.MoveTo(1, 12, false);
        ed.AssertSelection(Sel(1, 12, 1, 12));
        ed.TypeKeyboard("\n");
        ed.AssertSelection(Sel(2, 2, 2, 2));

        ed.MoveTo(3, 16, false);
        ed.AssertSelection(Sel(3, 16, 3, 16));
        ed.TypeKeyboard("\n");
        Assert.AreEqual("    if (true) {", ed.Line(3));
        ed.AssertSelection(Sel(4, 3, 4, 3));
    }

    [TestMethod]
    public void EnterSupportsIntentionalIndentation()
    {
        var ed = UsingCursorWith(
            [
                "\tif (true) {",
                "\t\tswitch(true) {",
                "\t\t\tcase true:",
                "\t\t\t\tbreak;",
                "\t\t}",
                "\t}",
            ],
            IndentRulesLanguage(),
            NoTabs
        );
        ed.MoveTo(5, 4, false);
        ed.AssertSelection(Sel(5, 4, 5, 4));
        ed.TypeKeyboard("\n");
        Assert.AreEqual("\t\t}", ed.Line(5));
        ed.AssertSelection(Sel(6, 3, 6, 3));
    }

    [TestMethod]
    public void EnterShouldNotAdjustCursorPositionWhenPressEnterInTheMiddleOfALine1()
    {
        var ed = UsingCursorWith(
            ["if (true) {", "\tif (true) {", "\t\treturn true;", "\t}a}"],
            IndentRulesLanguage(),
            NoTabs
        );
        ed.MoveTo(3, 9, false);
        ed.AssertSelection(Sel(3, 9, 3, 9));
        ed.TypeKeyboard("\n");
        ed.AssertSelection(Sel(4, 3, 4, 3));
        Assert.AreEqual("\t\t true;", ed.Line(4), "001");
    }

    [TestMethod]
    public void EnterShouldNotAdjustCursorPositionWhenPressEnterInTheMiddleOfALine2()
    {
        var ed = UsingCursorWith(
            ["if (true) {", "\tif (true) {", "\t\treturn true;", "\t}a}"],
            IndentRulesLanguage(),
            NoTabs
        );
        ed.MoveTo(3, 3, false);
        ed.AssertSelection(Sel(3, 3, 3, 3));
        ed.TypeKeyboard("\n");
        ed.AssertSelection(Sel(4, 3, 4, 3));
        Assert.AreEqual("\t\treturn true;", ed.Line(4), "001");
    }

    [TestMethod]
    public void EnterShouldNotAdjustCursorPositionWhenPressEnterInTheMiddleOfALine3()
    {
        var ed = UsingCursor(
            ["if (true) {", "  if (true) {", "    return true;", "  }a}"],
            IndentRulesLanguage()
        );
        ed.MoveTo(3, 11, false);
        ed.AssertSelection(Sel(3, 11, 3, 11));
        ed.TypeKeyboard("\n");
        ed.AssertSelection(Sel(4, 5, 4, 5));
        Assert.AreEqual("     true;", ed.Line(4), "001");
    }

    [TestMethod]
    public void EnterShouldAdjustCursorPositionWhenPressEnterInTheMiddleOfLeadingWhitespaces1()
    {
        var ed = UsingCursorWith(
            ["if (true) {", "\tif (true) {", "\t\treturn true;", "\t}a}"],
            IndentRulesLanguage(),
            NoTabs
        );
        ed.MoveTo(3, 2, false);
        ed.AssertSelection(Sel(3, 2, 3, 2));
        ed.TypeKeyboard("\n");
        ed.AssertSelection(Sel(4, 2, 4, 2));
        Assert.AreEqual("\t\treturn true;", ed.Line(4), "001");

        ed.MoveTo(4, 1, false);
        ed.AssertSelection(Sel(4, 1, 4, 1));
        ed.TypeKeyboard("\n");
        ed.AssertSelection(Sel(5, 1, 5, 1));
        Assert.AreEqual("\t\treturn true;", ed.Line(5), "002");
    }

    [TestMethod]
    public void EnterShouldAdjustCursorPositionWhenPressEnterInTheMiddleOfLeadingWhitespaces2()
    {
        var ed = UsingCursorWith(
            ["\tif (true) {", "\t\tif (true) {", "\t    \treturn true;", "\t\t}a}"],
            IndentRulesLanguage(),
            NoTabs
        );
        ed.MoveTo(3, 4, false);
        ed.AssertSelection(Sel(3, 4, 3, 4));
        ed.TypeKeyboard("\n");
        ed.AssertSelection(Sel(4, 3, 4, 3));
        Assert.AreEqual("\t\t\treturn true;", ed.Line(4), "001");

        ed.MoveTo(4, 1, false);
        ed.AssertSelection(Sel(4, 1, 4, 1));
        ed.TypeKeyboard("\n");
        ed.AssertSelection(Sel(5, 1, 5, 1));
        Assert.AreEqual("\t\t\treturn true;", ed.Line(5), "002");
    }

    [TestMethod]
    public void EnterShouldAdjustCursorPositionWhenPressEnterInTheMiddleOfLeadingWhitespaces3()
    {
        var ed = UsingCursor(
            ["if (true) {", "  if (true) {", "    return true;", "}a}"],
            IndentRulesLanguage()
        );
        ed.MoveTo(3, 2, false);
        ed.AssertSelection(Sel(3, 2, 3, 2));
        ed.TypeKeyboard("\n");
        ed.AssertSelection(Sel(4, 2, 4, 2));
        Assert.AreEqual("    return true;", ed.Line(4), "001");

        ed.MoveTo(4, 3, false);
        ed.TypeKeyboard("\n");
        ed.AssertSelection(Sel(5, 3, 5, 3));
        Assert.AreEqual("    return true;", ed.Line(5), "002");
    }

    [TestMethod]
    public void EnterShouldAdjustCursorPositionWhenPressEnterInTheMiddleOfLeadingWhitespaces4()
    {
        var ed = UsingCursorWith(
            [
                "if (true) {",
                "  if (true) {",
                "\t  return true;",
                "}a}",
                "",
                "if (true) {",
                "  if (true) {",
                "\t  return true;",
                "}a}",
            ],
            IndentRulesLanguage(),
            c =>
            {
                c.TabSize = 2;
                c.IndentSize = 2;
            }
        );
        ed.MoveTo(3, 3, false);
        ed.AssertSelection(Sel(3, 3, 3, 3));
        ed.TypeKeyboard("\n");
        ed.AssertSelection(Sel(4, 4, 4, 4));
        Assert.AreEqual("    return true;", ed.Line(4), "001");

        ed.MoveTo(9, 4, false);
        ed.TypeKeyboard("\n");
        ed.AssertSelection(Sel(10, 5, 10, 5));
        Assert.AreEqual("    return true;", ed.Line(10), "001");
    }

    [TestMethod]
    public void EnterShouldAdjustCursorPositionWhenPressEnterInTheMiddleOfLeadingWhitespaces5()
    {
        var ed = UsingCursorWith(
            [
                "if (true) {",
                "  if (true) {",
                "    return true;",
                "    return true;",
                "",
            ],
            IndentRulesLanguage(),
            c => c.TabSize = 2
        );
        ed.MoveTo(3, 5, false);
        ed.MoveTo(4, 3, true);
        ed.AssertSelection(Sel(3, 5, 4, 3));
        ed.TypeKeyboard("\n");
        ed.AssertSelection(Sel(4, 3, 4, 3));
        Assert.AreEqual("    return true;", ed.Line(4), "001");
    }

    [TestMethod]
    public void IssueMicrosoftMonacoEditor108Part1AutoIndentationOnEnterWithSelectionIsHalfBroken()
    {
        var ed = UsingCursorWith(
            ["function baz() {", "\tvar x = 1;", "\t\t\t\t\t\t\treturn x;", "}"],
            IndentRulesLanguage(),
            NoTabs
        );
        ed.MoveTo(3, 8, false);
        ed.MoveTo(2, 12, true);
        ed.AssertSelection(Sel(3, 8, 2, 12));
        ed.TypeKeyboard("\n");
        Assert.AreEqual("\treturn x;", ed.Line(3));
        ed.AssertCursor(3, 2);
    }

    [TestMethod]
    public void IssueMicrosoftMonacoEditor108Part2AutoIndentationOnEnterWithSelectionIsHalfBroken()
    {
        var ed = UsingCursorWith(
            ["function baz() {", "\tvar x = 1;", "\t\t\t\t\t\t\treturn x;", "}"],
            IndentRulesLanguage(),
            NoTabs
        );
        ed.MoveTo(2, 12, false);
        ed.MoveTo(3, 8, true);
        ed.AssertSelection(Sel(2, 12, 3, 8));
        ed.TypeKeyboard("\n");
        Assert.AreEqual("\treturn x;", ed.Line(3));
        ed.AssertCursor(3, 2);
    }

    [TestMethod]
    public void Bug16543TabShouldIndentToCorrectIndentationSpotImmediately()
    {
        var ed = UsingCursorWith(
            [
                "function baz() {",
                "\tfunction hello() { // something here",
                "\t",
                "",
                "\t}",
                "}",
            ],
            IndentRulesLanguage(),
            NoTabs
        );
        ed.MoveTo(4, 1, false);
        ed.AssertSelection(Sel(4, 1, 4, 1));
        ed.Tab();
        Assert.AreEqual("\t\t", ed.Line(4));
    }

    private static void Bug2938(string line4, int column, string expected)
    {
        var ed = UsingCursorWith(
            [
                "\tfunction baz() {",
                "\t\tfunction hello() { // something here",
                "\t\t",
                line4,
                "\t\t}",
                "\t}",
            ],
            IndentRulesLanguage(),
            NoTabs
        );
        ed.MoveTo(4, column, false);
        ed.AssertSelection(Sel(4, column, 4, column));
        ed.Tab();
        Assert.AreEqual(expected, ed.Line(4));
    }

    [TestMethod]
    public void Bug29381WhenPressingTabOnWhiteSpaceOnlyLinesIndentStraightToTheRightSpot() =>
        Bug2938("\t", 2, "\t\t\t");

    [TestMethod]
    public void Bug29382WhenPressingTabOnWhiteSpaceOnlyLinesIndentStraightToTheRightSpot() =>
        Bug2938("    ", 1, "\t\t\t");

    [TestMethod]
    public void Bug29383WhenPressingTabOnWhiteSpaceOnlyLinesIndentStraightToTheRightSpot() =>
        Bug2938("\t\t\t", 3, "\t\t\t\t");

    [TestMethod]
    public void Bug29384WhenPressingTabOnWhiteSpaceOnlyLinesIndentStraightToTheRightSpot() =>
        Bug2938("\t\t\t\t", 4, "\t\t\t\t\t");

    [TestMethod]
    public void Bug31015WhenPressingTabOnLinesAndEnterRulesAreAvailIndentStraightToTheRightSpot()
    {
        var ed = UsingCursor(
            ["    if (a) {", "        ", "", "", "    }"],
            OnEnterLanguage(IndentAction.Indent)
        );
        ed.MoveTo(3, 1, false);
        ed.Tab();
        Assert.AreEqual("    if (a) {", ed.Line(1));
        Assert.AreEqual("        ", ed.Line(2));
        Assert.AreEqual("        ", ed.Line(3));
        Assert.AreEqual("", ed.Line(4));
        Assert.AreEqual("    }", ed.Line(5));
    }

    [TestMethod]
    public void TypeHonorsIndentationRulesRubyKeywords()
    {
        var ed = UsingCursor(
            [
                "class Greeter",
                "  def initialize(name)",
                "    @name = name",
                "    en",
            ],
            IndentRulesOnly(
                Re(@"^\s*((begin|class|def|else|elsif|ensure|for|if|module|rescue|unless|until|when|while)|(.*\sdo\b))\b[^\{;]*$"),
                Re(@"^\s*([}\]]([,)]?\s*(#|$)|\.[a-zA-Z_]\w*\b)|(end|rescue|ensure|else|elsif|when)\b)")
            )
        );
        ed.MoveTo(4, 7, false);
        ed.AssertSelection(Sel(4, 7, 4, 7));
        ed.TypeKeyboard("d");
        Assert.AreEqual("  end", ed.Line(4));
    }

    [TestMethod]
    public void AutoIndentOnTypeIncreaseIndentPatternHasHigherPriorityThanDecreaseIndentWhenInheriting()
    {
        var ed = UsingCursor(
            [
                "\tif (true) {",
                "\t\tconsole.log();",
                "\t} else if {",
                "\t\tconsole.log()",
                "\t}",
            ],
            IndentRulesLanguage()
        );
        ed.MoveTo(5, 3, false);
        ed.AssertSelection(Sel(5, 3, 5, 3));
        ed.TypeKeyboard("e");
        ed.AssertSelection(Sel(5, 4, 5, 4));
        Assert.AreEqual("\t}e", ed.Line(5), "This line should not decrease indent");
    }

    [TestMethod]
    public void TypeHonorsUsersIndentationAdjustment()
    {
        var ed = UsingCursor(
            ["\tif (true ||", "\t ) {", "\t}", "if (true ||", ") {", "}"],
            IndentRulesLanguage()
        );
        ed.MoveTo(2, 3, false);
        ed.AssertSelection(Sel(2, 3, 2, 3));
        ed.TypeKeyboard(" ");
        ed.AssertSelection(Sel(2, 4, 2, 4));
        Assert.AreEqual("\t  ) {", ed.Line(2), "This line should not decrease indent");
    }

    [TestMethod]
    public void Bug29972IfALineIsLineCommentOpenBracketShouldNotIndentNextLine()
    {
        var ed = UsingCursor(["if (true) {", "\t// {", "\t\t"], IndentRulesLanguage());
        ed.MoveTo(3, 3, false);
        ed.AssertSelection(Sel(3, 3, 3, 3));
        ed.TypeKeyboard("}");
        ed.AssertSelection(Sel(3, 2, 3, 2));
        Assert.AreEqual("}", ed.Line(3));
    }

    [TestMethod]
    public void Issue38261TabKeyResultsInBizarreIndentationInCppMode()
    {
        var ed = UsingCursorWith(
            [
                "int main() {",
                "  return 0;",
                "}",
                "",
                "bool Foo::bar(const string &a,",
                "              const string &b) {",
                "  foo();",
                "",
                ")",
            ],
            new LanguageConfiguration
            {
                Brackets = StandardBrackets(),
                IndentationRules = Rules(Re(@"(^.*\{[^}]*$)"), Re(@"^\s*\}")),
            },
            c =>
            {
                c.TabSize = 2;
                c.IndentSize = 2;
                c.AutoIndent = NFMWorld.Reactor.CodeEditing.AutoIndent.Advanced;
            }
        );
        ed.MoveTo(8, 1, false);
        ed.AssertSelection(Sel(8, 1, 8, 1));
        ed.Tab();
        Assert.AreEqual(
            string.Join(
                "\n",
                "int main() {",
                "  return 0;",
                "}",
                "",
                "bool Foo::bar(const string &a,",
                "              const string &b) {",
                "  foo();",
                "  ",
                ")"
            ),
            ed.Value
        );
        ed.AssertSelection(Sel(8, 3, 8, 3));
    }

    [TestMethod]
    public void Issue57197IndentRulesRegexShouldBeStateless()
    {
        var language = new LanguageConfiguration
        {
            IndentationRules = Rules(
                new Pattern(
                    @"^(?![^\S\n]*(?!--|––|——)(?:[-❍❑■⬜□☐▪▫–—≡→›✘xX✔✓☑+]|\[[ xX+-]?\])\s[^\n]*)[^\S\n]*(.+:)[^\S\n]*(?:(?=@[^\s*~(]+(?::\/\/[^\s*~(:]+)?(?:\([^)]*\))?)|$)",
                    "gm"
                ),
                new Pattern(@"^\s*}$", "gm")
            ),
        };
        var ed = UsingCursorWith(["Project:"], language, NoTabs);
        ed.MoveTo(1, 9, false);
        ed.AssertSelection(Sel(1, 9, 1, 9));
        ed.TypeKeyboard("\n");
        ed.AssertSelection(Sel(2, 2, 2, 2));

        ed.MoveTo(1, 9, false);
        ed.AssertSelection(Sel(1, 9, 1, 9));
        ed.TypeKeyboard("\n");
        ed.AssertSelection(Sel(2, 2, 2, 2));
    }

    [TestMethod]
    public void TypingInJson()
    {
        var ed = UsingCursorWith(
            [
                "{",
                "  \"scripts: {\"",
                "    \"watch\": \"a {\"",
                "    \"build{\": \"b\"",
                "    \"tasks\": []",
                "    \"tasks\": [\"a\"]",
                "  \"}\"",
                "\"}\"",
            ],
            new LanguageConfiguration
            {
                Brackets = StandardBrackets(),
                IndentationRules = Rules(
                    Re(@"(\{+(?=([^""]*""[^""]*"")*[^""}]*$))|(\[+(?=([^""]*""[^""]*"")*[^""\]]*$))"),
                    Re(@"^\s*[}\]],?\s*$")
                ),
            },
            c =>
            {
                c.TabSize = 2;
                c.IndentSize = 2;
            }
        );
        ed.MoveTo(3, 19, false);
        ed.AssertSelection(Sel(3, 19, 3, 19));
        ed.TypeKeyboard("\n");
        Assert.AreEqual("    ", ed.Line(4));

        ed.MoveTo(5, 18, false);
        ed.AssertSelection(Sel(5, 18, 5, 18));
        ed.TypeKeyboard("\n");
        Assert.AreEqual("    ", ed.Line(6));

        ed.MoveTo(7, 15, false);
        ed.AssertSelection(Sel(7, 15, 7, 15));
        ed.TypeKeyboard("\n");
        Assert.AreEqual("      ", ed.Line(8));
        Assert.AreEqual("    ]", ed.Line(9));

        ed.MoveTo(10, 18, false);
        ed.AssertSelection(Sel(10, 18, 10, 18));
        ed.TypeKeyboard("\n");
        Assert.AreEqual("    ]", ed.Line(11));
    }

    [TestMethod]
    public void Issue111128MulticursorEnterIssueWithIndentation()
    {
        var ed = UsingCursorWith(["    let a, b, c;"], IndentRulesLanguage(), NoTabs);
        ed.SetSelections(Sel(1, 11, 1, 11), Sel(1, 14, 1, 14));
        ed.TypeKeyboard("\n");
        Assert.AreEqual("    let a,\n\t b,\n\t c;", ed.Value);
    }

    [TestMethod]
    public void Issue122714TabSize1PreventTypingAStringMatchingDecreaseIndentPatternInAnEmptyFile()
    {
        var ed = UsingCursorWith(
            ["\\end"],
            IndentRulesOnly(
                Re(@"\\begin\{(?!document)([^}]*)\}(?!.*\\end\{\1\})"),
                Re(@"^\s*\\end\{(?!document)")
            ),
            c => c.TabSize = 1
        );
        ed.MoveTo(1, 5, false);
        ed.AssertSelection(Sel(1, 5, 1, 5));
        ed.TypeKeyboard("{");
        Assert.AreEqual("\\end{", ed.Line(1));
    }

    [TestMethod]
    public void ElectricCharacterDoesNothingIfNoElectricChar()
    {
        var ed = UsingCursor(["  if (a) {", ""], ElectricCharLanguage());
        ed.MoveTo(2, 1, false);
        ed.TypeKeyboard("*");
        Assert.AreEqual("*", ed.Line(2));
    }

    [TestMethod]
    public void ElectricCharacterIndentsInOrderToMatchBracket()
    {
        var ed = UsingCursor(["  if (a) {", ""], ElectricCharLanguage());
        ed.MoveTo(2, 1, false);
        ed.TypeKeyboard("}");
        Assert.AreEqual("  }", ed.Line(2));
    }

    [TestMethod]
    public void ElectricCharacterUnindentsInOrderToMatchBracket()
    {
        var ed = UsingCursor(["  if (a) {", "    "], ElectricCharLanguage());
        ed.MoveTo(2, 5, false);
        ed.TypeKeyboard("}");
        Assert.AreEqual("  }", ed.Line(2));
    }

    [TestMethod]
    public void ElectricCharacterMatchesWithCorrectBracket()
    {
        var ed = UsingCursor(
            ["  if (a) {", "    if (b) {", "    }", "    "],
            ElectricCharLanguage()
        );
        ed.MoveTo(4, 1, false);
        ed.TypeKeyboard("}");
        Assert.AreEqual("  }    ", ed.Line(4));
    }

    [TestMethod]
    public void ElectricCharacterDoesNothingIfBracketDoesNotMatch()
    {
        var ed = UsingCursor(
            ["  if (a) {", "    if (b) {", "    }", "  }  "],
            ElectricCharLanguage()
        );
        ed.MoveTo(4, 6, false);
        ed.TypeKeyboard("}");
        Assert.AreEqual("  }  }", ed.Line(4));
    }

    [TestMethod]
    public void ElectricCharacterMatchesBracketEvenInLineWithContent()
    {
        var ed = UsingCursor(["  if (a) {", "// hello"], ElectricCharLanguage());
        ed.MoveTo(2, 1, false);
        ed.TypeKeyboard("}");
        Assert.AreEqual("  }// hello", ed.Line(2));
    }

    [TestMethod]
    public void ElectricCharacterIsNoOpIfBracketIsLinedUp()
    {
        var ed = UsingCursor(["  if (a) {", "  "], ElectricCharLanguage());
        ed.MoveTo(2, 3, false);
        ed.TypeKeyboard("}");
        Assert.AreEqual("  }", ed.Line(2));
    }

    [TestMethod]
    public void ElectricCharacterIsNoOpIfThereIsNonWhitespaceTextBefore()
    {
        var ed = UsingCursor(["  if (a) {", "a"], ElectricCharLanguage());
        ed.MoveTo(2, 2, false);
        ed.TypeKeyboard("}");
        Assert.AreEqual("a}", ed.Line(2));
    }

    [TestMethod]
    public void ElectricCharacterIsNoOpIfPairsAreAllMatchedBefore()
    {
        var ed = UsingCursor(
            ["foo(() => {", "  ( 1 + 2 ) ", "})"],
            ElectricCharLanguage()
        );
        ed.MoveTo(2, 13, false);
        ed.TypeKeyboard("*");
        Assert.AreEqual("  ( 1 + 2 ) *", ed.Line(2));
    }

    [TestMethod]
    public void ElectricCharacterIsNoOpIfMatchingBracketIsOnTheSameLine()
    {
        var ed = UsingCursor(["(div"], ElectricCharLanguage());
        ed.MoveTo(1, 5, false);
        var before = ed.Value;
        ed.TypeKeyboard(")");
        Assert.AreEqual("(div)", ed.Line(1));
        Assert.AreEqual(before + ")", ed.Value);
    }

    [TestMethod]
    public void ElectricCharacterIsNoOpIfTheLineHasOtherContent()
    {
        var ed = UsingCursor(["Math.max(", "\t2", "\t3"], ElectricCharLanguage());
        ed.MoveTo(3, 3, false);
        ed.TypeKeyboard(")");
        Assert.AreEqual("\t3)", ed.Line(3));
    }

    [TestMethod]
    public void ElectricCharacterAppendsText()
    {
        var ed = UsingCursor(["  if (a) {", "/*"], ElectricCharLanguage());
        ed.MoveTo(2, 3, false);
        ed.TypeKeyboard("*");
        Assert.AreEqual("/** */", ed.Line(2));
    }

    [TestMethod]
    public void ElectricCharacterAppendsText2()
    {
        var ed = UsingCursor(["  if (a) {", "  /*"], ElectricCharLanguage());
        ed.MoveTo(2, 5, false);
        ed.TypeKeyboard("*");
        Assert.AreEqual("  /** */", ed.Line(2));
    }

    [TestMethod]
    public void ElectricCharacterIssue23711ReplacingSelectedTextWithBracketsFailsToDeleteOldTextWithBackwardsDraggedSelection()
    {
        var ed = UsingCursor(["{", "word"], ElectricCharLanguage());
        ed.MoveTo(2, 5, false);
        ed.MoveTo(2, 1, true);
        ed.TypeKeyboard("}");
        Assert.AreEqual("}", ed.Line(2));
    }

    [TestMethod]
    public void Issue61070BacktickShouldAutoCloseAfterAWordCharacter()
    {
        var ed = UsingCursor(["const markup = highlight"], AutoClosingLanguage());
        AssertType(ed, 1, 25, "`", "``", "auto closes ` @ (1, 25)");
    }

    [TestMethod]
    public void Issue132912QuotesShouldNotAutoCloseIfTheyAreClosingAString()
    {
        var ed = UsingCursor(["const t2 = `something ${t1}"], AutoClosingLanguage())
            .WithTokenizer(CursorTokenizer.AutoClosing);
        AssertType(ed, 1, 28, "`", "`", "does not auto close ` @ (1, 28)");
    }

    [TestMethod]
    public void AutoClosingPairsOpenParensDefault()
    {
        var ed = UsingCursor(AutoClosingText, AutoClosingLanguage());
        CheckOpenParenPositions(
            ed,
            [
                "var| a| |=| [|]|;|",
                "var| b| |=| |`asd|`|;|",
                "var| c| |=| |'asd|'|;|",
                "var| d| |=| |\"asd|\"|;|",
                "var| e| |=| /*3*/|\t3|;|",
                "var| f| |=| /**| 3| */3|;|",
                "var| g| |=| (3+5|)|;|",
                "var| h| |=| {| a|:| |'value|'| |}|;|",
            ]
        );
    }

    [TestMethod]
    public void AutoClosingPairsOpenParensWhitespace()
    {
        var ed = UsingCursorWith(
            AutoClosingText,
            AutoClosingLanguage(),
            c => c.AutoClosingBrackets = AutoClosingStrategy.BeforeWhitespace
        );
        CheckOpenParenPositions(
            ed,
            [
                "var| a| =| [|];|",
                "var| b| =| `asd`;|",
                "var| c| =| 'asd';|",
                "var| d| =| \"asd\";|",
                "var| e| =| /*3*/|\t3;|",
                "var| f| =| /**| 3| */3;|",
                "var| g| =| (3+5|);|",
                "var| h| =| {| a:| 'value'| |};|",
            ]
        );
    }

    [TestMethod]
    public void AutoClosingPairsOpenParensDisabledEnabledOpenQuotesEnabledDisabled()
    {
        var ed = UsingCursorWith(
            ["var a = [];"],
            AutoClosingLanguage(),
            c =>
            {
                c.AutoClosingBrackets = AutoClosingStrategy.BeforeWhitespace;
                c.AutoClosingQuotes = AutoClosingStrategy.Never;
            }
        );
        var columns = ExtractAutoClosingSpecialColumns(MaxColumn(ed, 1), "var| a| =| [|];|");

        for (var column = 1; column < columns.Length; column++)
        {
            if (columns[column] == ColumnType.Special1)
                AssertType(ed, 1, column, "(", "()", $"auto closes @ (1, {column})");
            else
                AssertType(ed, 1, column, "(", "(", $"does not auto close @ (1, {column})");
            AssertType(ed, 1, column, "'", "'", $"does not auto close @ (1, {column})");
        }

        ed = UsingCursorWith(
            ["var b = [];"],
            AutoClosingLanguage(),
            c =>
            {
                c.AutoClosingBrackets = AutoClosingStrategy.Never;
                c.AutoClosingQuotes = AutoClosingStrategy.BeforeWhitespace;
            }
        );
        columns = ExtractAutoClosingSpecialColumns(MaxColumn(ed, 1), "var b =| [|];|");

        for (var column = 1; column < columns.Length; column++)
        {
            if (columns[column] == ColumnType.Special1)
                AssertType(ed, 1, column, "'", "''", $"auto closes @ (1, {column})");
            else
                AssertType(ed, 1, column, "'", "'", $"does not auto close @ (1, {column})");
            AssertType(ed, 1, column, "(", "(", $"does not auto close @ (1, {column})");
        }
    }

    [TestMethod]
    public void AutoClosingPairsConfigurableOpenParens()
    {
        var ed = UsingCursor(AutoClosingText, AutoClosingLanguageWithAutoCloseBefore("abc"));
        CheckOpenParenPositions(
            ed,
            [
                "v|ar |a = [|];|",
                "v|ar |b = `|asd`;|",
                "v|ar |c = '|asd';|",
                "v|ar d = \"|asd\";|",
                "v|ar e = /*3*/\t3;|",
                "v|ar f = /** 3| */3;|",
                "v|ar g = (3+5|);|",
                "v|ar h = { |a: 'v|alue' |};|",
            ]
        );
    }

    [TestMethod]
    public void AutoClosingPairsAutoPairingCanBeDisabled()
    {
        var ed = UsingCursorWith(
            AutoClosingText,
            AutoClosingLanguage(),
            c =>
            {
                c.AutoClosingBrackets = AutoClosingStrategy.Never;
                c.AutoClosingQuotes = AutoClosingStrategy.Never;
            }
        );

        for (var i = 0; i < AutoClosingText.Length; i++)
        {
            var lineNumber = i + 1;
            var columns = ExtractAutoClosingSpecialColumns(MaxColumn(ed, lineNumber), AutoClosingText[i]);

            for (var column = 1; column < columns.Length; column++)
            {
                Assert.AreEqual(ColumnType.Normal, columns[column]);
                var message = $"does not auto close @ ({lineNumber}, {column})";
                AssertType(ed, lineNumber, column, "(", "(", message);
                AssertType(ed, lineNumber, column, "\"", "\"", message);
            }
        }
    }

    [TestMethod]
    public void AutoClosingPairsAutoWrappingIsConfigurable()
    {
        var ed = UsingCursor(["var a = asd"], AutoClosingLanguage());
        ed.SetSelections(Sel(1, 1, 1, 4), Sel(1, 9, 1, 12));
        ed.TypeKeyboard("`");
        Assert.AreEqual("`var` a = `asd`", ed.Value);
        ed.TypeKeyboard("(");
        Assert.AreEqual("`(var)` a = `(asd)`", ed.Value);

        ed = UsingCursorWith(["var a = asd"], AutoClosingLanguage(), c => c.AutoSurround = AutoSurroundStrategy.Never);
        ed.SetSelections(Sel(1, 1, 1, 4));
        ed.TypeKeyboard("`");
        Assert.AreEqual("` a = asd", ed.Value);

        ed = UsingCursorWith(["var a = asd"], AutoClosingLanguage(), c => c.AutoSurround = AutoSurroundStrategy.Quotes);
        ed.SetSelections(Sel(1, 1, 1, 4));
        ed.TypeKeyboard("`");
        Assert.AreEqual("`var` a = asd", ed.Value);
        ed.TypeKeyboard("(");
        Assert.AreEqual("`(` a = asd", ed.Value);

        ed = UsingCursorWith(["var a = asd"], AutoClosingLanguage(), c => c.AutoSurround = AutoSurroundStrategy.Brackets);
        ed.SetSelections(Sel(1, 1, 1, 4));
        ed.TypeKeyboard("(");
        Assert.AreEqual("(var) a = asd", ed.Value);
        ed.TypeKeyboard("`");
        Assert.AreEqual("(`) a = asd", ed.Value);
    }

    [TestMethod]
    public void AutoClosingPairsQuote()
    {
        var ed = UsingCursor(AutoClosingText, AutoClosingLanguage());
        var autoClosePositions = new[]
        {
            "var a |=| [|]|;|",
            "var b |=| `asd`|;|",
            "var c |=| 'asd'|;|",
            "var d |=| \"asd\"|;|",
            "var e |=| /*3*/|\t3;|",
            "var f |=| /**| 3 */3;|",
            "var g |=| (3+5)|;|",
            "var h |=| {| a:| 'value'| |}|;|",
        };

        for (var i = 0; i < autoClosePositions.Length; i++)
        {
            var lineNumber = i + 1;
            var columns = ExtractAutoClosingSpecialColumns(MaxColumn(ed, lineNumber), autoClosePositions[i]);

            for (var column = 1; column < columns.Length; column++)
            {
                switch (columns[column])
                {
                    case ColumnType.Special1:
                        AssertType(ed, lineNumber, column, "'", "''", $"auto closes @ ({lineNumber}, {column})");

                        break;
                    case ColumnType.Special2:
                        AssertType(ed, lineNumber, column, "'", "", $"over types @ ({lineNumber}, {column})");

                        break;
                    default:
                        AssertType(ed, lineNumber, column, "'", "'", $"does not auto close @ ({lineNumber}, {column})");

                        break;
                }
            }
        }
    }

    [TestMethod]
    public void AutoClosingPairsMultiCharacterAutoclose()
    {
        var ed = UsingCursor([""], AutoClosingLanguage());
        ed.SetValue("begi");
        ed.SetSelections(Sel(1, 5, 1, 5));
        ed.TypeKeyboard("n");
        Assert.AreEqual("beginend", ed.Line(1));

        ed.SetValue("/*");
        ed.SetSelections(Sel(1, 3, 1, 3));
        ed.TypeKeyboard("*");
        Assert.AreEqual("/** */", ed.Line(1));
    }

    [TestMethod]
    public void Issue338693UndoAfterMultiCharacterAutocloseFirstRemovesOnlyTheAutoClosedCharacters()
    {
        var ed = UsingCursor(["begi begi"], AutoClosingLanguage());
        var states = new List<(string, List<string>)>();

        void Record()
        {
            states.Add((ed.Line(1), ed.Selections.Select(CursorPositions.FmtSel).ToList()));
        }

        ed.SetSelections(Sel(1, 5, 1, 5), Sel(1, 10, 1, 10));
        ed.TypeKeyboard("n");
        Record();
        ed.Undo();
        Record();
        ed.Undo();
        Record();

        var expected = new List<(string, List<string>)>
        {
            ("beginend beginend", ["[1,6 -> 1,6]", "[1,15 -> 1,15]"]),
            ("begin begin", ["[1,6 -> 1,6]", "[1,12 -> 1,12]"]),
            ("begi begi", ["[1,5 -> 1,5]", "[1,10 -> 1,10]"]),
        };
        Assert.AreEqual(
            string.Join("|", expected.Select(e => $"{e.Item1}#{string.Join(",", e.Item2)}")),
            string.Join("|", states.Select(e => $"{e.Item1}#{string.Join(",", e.Item2)}"))
        );
    }

    [TestMethod]
    public void Issue338693UndoAfterMultiCharacterAutocloseWithAutoIndentationFirstRemovesOnlyTheAutoClosedCharacters()
    {
        var language = new LanguageConfiguration
        {
            AutoClosingPairs = [Pair("begin", "end")],
            IndentationRules = Rules(Re(@"^\s*procedure\b"), Re(@"^\s*begin\b")),
        };
        var ed = UsingCursor(["\tfoo", "\tbegi"], language);
        var states = new List<(string, List<string>)>();

        void Record()
        {
            states.Add((ed.Line(2), ed.Selections.Select(CursorPositions.FmtSel).ToList()));
        }

        ed.SetSelections(Sel(2, 6, 2, 6));
        ed.TypeKeyboard("n");
        Record();
        ed.Undo();
        Record();
        ed.Undo();
        Record();

        var expected = new List<(string, List<string>)>
        {
            ("beginend", ["[2,6 -> 2,6]"]),
            ("begin", ["[2,6 -> 2,6]"]),
            ("\tbegi", ["[2,6 -> 2,6]"]),
        };
        Assert.AreEqual(
            string.Join("|", expected.Select(e => $"{e.Item1}#{string.Join(",", e.Item2)}")),
            string.Join("|", states.Select(e => $"{e.Item1}#{string.Join(",", e.Item2)}"))
        );
    }

    [TestMethod]
    public void AutoClosingPairsDocCommentsCanBeTurnedOff()
    {
        var ed = UsingCursorWith([""], AutoClosingLanguage(), c => c.AutoClosingComments = AutoClosingStrategy.Never);
        ed.SetValue("/*");
        ed.SetSelections(Sel(1, 3, 1, 3));
        ed.TypeKeyboard("*");
        Assert.AreEqual("/**", ed.Line(1));
    }

    [TestMethod]
    public void Issue72177MultiCharacterAutocloseWithConflictingPatterns()
    {
        var language = new LanguageConfiguration
        {
            AutoClosingPairs = [Pair("(", ")"), Pair("(*", "*)"), Pair("<@", "@>"), Pair("<@@", "@@>")],
        };
        var ed = UsingCursor([""], language);
        ed.TypeKeyboard("(");
        Assert.AreEqual("()", ed.Line(1));
        ed.TypeKeyboard("*");
        Assert.AreEqual("(**)", ed.Line(1), "doesn't add entire close when already closed substring is there");

        ed.SetValue("(");
        ed.SetSelections(Sel(1, 2, 1, 2));
        ed.TypeKeyboard("*");
        Assert.AreEqual("(**)", ed.Line(1), "does add entire close if not already there");

        ed.SetValue("");
        ed.TypeKeyboard("<@");
        Assert.AreEqual("<@@>", ed.Line(1));
        ed.TypeKeyboard("@");
        Assert.AreEqual("<@@@@>", ed.Line(1), "autocloses when before multi-character closing brace");
        ed.TypeKeyboard("(");
        Assert.AreEqual("<@@()@@>", ed.Line(1), "autocloses when before multi-character closing brace");
    }

    [TestMethod]
    public void Issue55314DoNotAutoCloseWhenEndingWithOpen()
    {
        var language = new LanguageConfiguration
        {
            AutoClosingPairs =
            [
                Pair("{", "}"),
                Pair("[", "]"),
                Pair("(", ")"),
                PairNotIn("'", "'", NotIn.String, NotIn.Comment),
                PairNotIn("\"", "\"", NotIn.String),
                PairNotIn("B\"", "\"", NotIn.String, NotIn.Comment),
                PairNotIn("`", "`", NotIn.String, NotIn.Comment),
                PairNotIn("/**", " */", NotIn.String),
            ],
        };
        var ed = UsingCursor(["little goat", "little LAMB", "little sheep", "Big LAMB"], language);
        const string message = "does not double quote when ending with open";
        AssertType(ed, 1, 4, "\"", "\"", message);
        AssertType(ed, 2, 4, "\"", "\"", message);
        AssertType(ed, 3, 4, "\"", "\"", message);
        AssertType(ed, 4, 2, "\"", "\"", message);
        AssertType(ed, 4, 3, "\"", "\"", message);
    }

    [TestMethod]
    public void Issue27937TryingToAddAnItemToTheFrontOfAListIsCumbersome()
    {
        var ed = UsingCursor(["var arr = [\"b\", \"c\"];"], AutoClosingLanguage());
        AssertType(ed, 1, 12, "\"", "\"", "does not over type and will not auto close");
    }

    [TestMethod]
    public void Issue6841AutoClosingBracketsShouldBalanceBrackets()
    {
        var language = new LanguageConfiguration
        {
            Brackets = StandardBrackets(),
            AutoClosingPairs = [Pair("{", "}"), Pair("[", "]"), Pair("(", ")")],
        };
        var cases = new (string Text, (int Line, int Column) At, string Typed, string Expected)[]
        {
            ("\n}", (1, 1), "{", "{\n}"),
            ("", (1, 1), "{", "{}"),
            ("{}", (1, 2), "{", "{{}}"),
            ("{\n", (2, 1), "{", "{\n{}"),
            ("\n]", (1, 1), "{", "{}\n]"),
            (")\n", (2, 1), "(", ")\n()"),
            ("function foo() {\n\n}", (2, 1), "{", "function foo() {\n{}\n}"),
            ("someFunction);", (1, 13), "(", "someFunction();"),
            ("someFunction;", (1, 13), "(", "someFunction();"),
            ("someFunctionsomeParam);", (1, 13), "(", "someFunction(someParam);"),
        };
        var ed = UsingCursor([""], language);
        var actual = cases.Select(c =>
            {
                ed.SetValue(c.Text);
                ed.SetSelections(Sel(c.At.Line, c.At.Column, c.At.Line, c.At.Column));
                ed.TypeKeyboard(c.Typed);

                return ed.Value;
            }
        ).ToList();
        var expected = cases.Select(c => c.Expected).ToList();
        CollectionAssert.AreEqual(expected, actual);

        ed = UsingCursor(["", "}", ""], language);
        ed.SetSelections(Sel(1, 1, 1, 1), Sel(3, 1, 3, 1));
        ed.TypeKeyboard("{");
        Assert.AreEqual("{\n}\n{", ed.Value);

        ed = UsingCursorWith(["", ")"], language, c => c.AutoClosingBrackets = AutoClosingStrategy.Always);
        ed.TypeKeyboard("(");
        Assert.AreEqual("()\n)", ed.Value);

        var autoLanguage = AutoClosingLanguage();
        language = new LanguageConfiguration
        {
            Comments = autoLanguage.Comments,
            Brackets = Brackets(("{", "}")),
            AutoClosingPairs = autoLanguage.AutoClosingPairs,
        };
        ed = UsingCursor(["", "\"}\""], language).WithTokenizer(CursorTokenizer.AutoClosing);
        ed.TypeKeyboard("{");
        Assert.AreEqual("{}\n\"}\"", ed.Value);

        ed = UsingCursor(["", "\"}\"", "// }"], language).WithTokenizer(CursorTokenizer.AutoClosing);
        ed.TypeKeyboard("{");
        Assert.AreEqual("{}\n\"}\"\n// }", ed.Value);
    }

    [TestMethod]
    public void Issue25658DoNotAutoCloseSingleDoubleQuotesAfterWordCharacters()
    {
        var ed = UsingCursor([""], AutoClosingLanguage());

        void TypeCharacters(string chars)
        {
            foreach (var c in chars)
                ed.TypeKeyboard(c.ToString());
        }

        TypeCharacters("teste1 = teste' ok");
        Assert.AreEqual("teste1 = teste' ok", ed.Line(1));

        ed.SetSelections(Sel(1, 1000, 1, 1000));
        TypeCharacters("\n");
        TypeCharacters("teste2 = teste 'ok");
        Assert.AreEqual("teste2 = teste 'ok'", ed.Line(2));

        ed.SetSelections(Sel(2, 1000, 2, 1000));
        TypeCharacters("\n");
        TypeCharacters("teste3 = teste\" ok");
        Assert.AreEqual("teste3 = teste\" ok", ed.Line(3));

        ed.SetSelections(Sel(3, 1000, 3, 1000));
        TypeCharacters("\n");
        TypeCharacters("teste4 = teste \"ok");
        Assert.AreEqual("teste4 = teste \"ok\"", ed.Line(4));

        ed.SetSelections(Sel(4, 1000, 4, 1000));
        TypeCharacters("\n");
        TypeCharacters("teste '");
        Assert.AreEqual("teste ''", ed.Line(5));

        ed.SetSelections(Sel(5, 1000, 5, 1000));
        TypeCharacters("\n");
        TypeCharacters("teste \"");
        Assert.AreEqual("teste \"\"", ed.Line(6));

        ed.SetSelections(Sel(6, 1000, 6, 1000));
        TypeCharacters("\n");
        TypeCharacters("teste'");
        Assert.AreEqual("teste'", ed.Line(7));

        ed.SetSelections(Sel(7, 1000, 7, 1000));
        TypeCharacters("\n");
        TypeCharacters("teste\"");
        Assert.AreEqual("teste\"", ed.Line(8));
    }

    [TestMethod]
    public void Issue37315OvertypesOnlyThoseCharactersThatItInserted()
    {
        var ed = UsingCursor(["", "y=();"], AutoClosingLanguage());
        ed.AssertCursor(1, 1);

        ed.TypeKeyboard("x=(");
        Assert.AreEqual("x=()", ed.Line(1));

        ed.TypeKeyboard("asd");
        Assert.AreEqual("x=(asd)", ed.Line(1));

        ed.TypeKeyboard(")");
        Assert.AreEqual("x=(asd)", ed.Line(1));

        ed.SetSelections(Sel(2, 4, 2, 4));
        ed.TypeKeyboard(")");
        Assert.AreEqual("y=());", ed.Line(2));
    }

    [TestMethod]
    public void Issue37315StopsOvertypingOnceCursorLeavesArea()
    {
        var ed = UsingCursor(["", "y=();"], AutoClosingLanguage());
        ed.AssertCursor(1, 1);

        ed.TypeKeyboard("x=(");
        Assert.AreEqual("x=()", ed.Line(1));

        ed.SetSelections(Sel(1, 5, 1, 5));
        ed.TypeKeyboard(")");
        Assert.AreEqual("x=())", ed.Line(1));
    }

    [TestMethod]
    public void Issue37315ItOvertypesOnlyOnce()
    {
        var ed = UsingCursor(["", "y=();"], AutoClosingLanguage());
        ed.AssertCursor(1, 1);

        ed.TypeKeyboard("x=(");
        Assert.AreEqual("x=()", ed.Line(1));

        ed.TypeKeyboard(")");
        Assert.AreEqual("x=()", ed.Line(1));

        ed.SetSelections(Sel(1, 4, 1, 4));
        ed.TypeKeyboard(")");
        Assert.AreEqual("x=())", ed.Line(1));
    }

    [TestMethod]
    public void Issue37315ItCanRememberMultipleAutoClosedInstances()
    {
        var ed = UsingCursor(["", "y=();"], AutoClosingLanguage());
        ed.AssertCursor(1, 1);

        ed.TypeKeyboard("x=(");
        Assert.AreEqual("x=()", ed.Line(1));

        ed.TypeKeyboard("(");
        Assert.AreEqual("x=(())", ed.Line(1));

        ed.TypeKeyboard(")");
        Assert.AreEqual("x=(())", ed.Line(1));

        ed.TypeKeyboard(")");
        Assert.AreEqual("x=(())", ed.Line(1));
    }

    [TestMethod]
    public void Issue118270AutoClosingDeletesOnlyThoseCharactersThatItInserted()
    {
        var ed = UsingCursor(["", "y=();"], AutoClosingLanguage());
        ed.AssertCursor(1, 1);

        ed.TypeKeyboard("x=(");
        Assert.AreEqual("x=()", ed.Line(1));

        ed.TypeKeyboard("asd");
        Assert.AreEqual("x=(asd)", ed.Line(1));

        ed.DeleteLeft();
        ed.DeleteLeft();
        ed.DeleteLeft();
        Assert.AreEqual("x=()", ed.Line(1));

        ed.DeleteLeft();
        Assert.AreEqual("x=", ed.Line(1));

        ed.SetSelections(Sel(2, 4, 2, 4));
        ed.DeleteLeft();
        Assert.AreEqual("y=);", ed.Line(2));
    }

    [TestMethod]
    public void Issue78527DoesNotCloseQuoteOnOddCount()
    {
        var ed = UsingCursor(["std::cout << '\"' << entryMap"], AutoClosingLanguage());
        ed.SetSelections(Sel(1, 29, 1, 29));

        ed.TypeKeyboard("[");
        Assert.AreEqual("std::cout << '\"' << entryMap[]", ed.Line(1));

        ed.TypeKeyboard("\"");
        Assert.AreEqual("std::cout << '\"' << entryMap[\"\"]", ed.Line(1));

        ed.TypeKeyboard("a");
        Assert.AreEqual("std::cout << '\"' << entryMap[\"a\"]", ed.Line(1));

        ed.TypeKeyboard("\"");
        Assert.AreEqual("std::cout << '\"' << entryMap[\"a\"]", ed.Line(1));

        ed.TypeKeyboard("]");
        Assert.AreEqual("std::cout << '\"' << entryMap[\"a\"]", ed.Line(1));
    }

    [TestMethod]
    public void Issue85983EditorAutoClosingBracketsBeforeWhitespaceIsIncorrectForPython()
    {
        var pairs = new List<AutoClosingPair>
        {
            Pair("{", "}"),
            Pair("[", "]"),
            Pair("(", ")"),
            PairNotIn("\"", "\"", NotIn.String),
        };
        foreach (var prefix in new[] { "r", "R", "u", "U", "f", "F", "b", "B" })
            pairs.Add(PairNotIn($"{prefix}\"", "\"", NotIn.String, NotIn.Comment));
        pairs.Add(PairNotIn("'", "'", NotIn.String, NotIn.Comment));
        foreach (var prefix in new[] { "r", "R", "u", "U", "f", "F", "b", "B" })
            pairs.Add(PairNotIn($"{prefix}'", "'", NotIn.String, NotIn.Comment));
        pairs.Add(PairNotIn("`", "`", NotIn.String));
        var language = new LanguageConfiguration { AutoClosingPairs = pairs };
        var ed = UsingCursorWith(
            ["foo'hello'"],
            language,
            c => c.AutoClosingBrackets = AutoClosingStrategy.BeforeWhitespace
        );
        AssertType(ed, 1, 4, "(", "(", "does not auto close @ (1, 4)");
    }

    [TestMethod]
    public void Issue78833AddConfigToUseOldBracketsQuotesOvertyping()
    {
        var ed = UsingCursorWith(
            ["", "y=();"],
            AutoClosingLanguage(),
            c => c.AutoClosingOvertype = AutoClosingEditStrategy.Always
        );
        ed.AssertCursor(1, 1);

        ed.TypeKeyboard("x=(");
        Assert.AreEqual("x=()", ed.Line(1));

        ed.TypeKeyboard(")");
        Assert.AreEqual("x=()", ed.Line(1));

        ed.SetSelections(Sel(1, 4, 1, 4));
        ed.TypeKeyboard(")");
        Assert.AreEqual("x=()", ed.Line(1));

        ed.SetSelections(Sel(2, 4, 2, 4));
        ed.TypeKeyboard(")");
        Assert.AreEqual("y=();", ed.Line(2));
    }

    [TestMethod]
    public void Issue53357OverTypingIgnoresCharactersAfterBackslash()
    {
        var ed = UsingCursor(["console.log();"], AutoClosingLanguage());
        ed.SetSelections(Sel(1, 13, 1, 13));

        ed.TypeKeyboard("'");
        Assert.AreEqual("console.log('');", ed.Value);

        ed.TypeKeyboard("it");
        Assert.AreEqual("console.log('it');", ed.Value);

        ed.TypeKeyboard("\\");
        Assert.AreEqual("console.log('it\\');", ed.Value);

        ed.TypeKeyboard("'");
        Assert.AreEqual("console.log('it\\'');", ed.Value);
    }

    [TestMethod]
    public void Issue84998OvertypingBracketsDoesntWorkAfterBackslash()
    {
        var ed = UsingCursor([""], AutoClosingLanguage());
        ed.SetSelections(Sel(1, 1, 1, 1));

        ed.TypeKeyboard("\\");
        Assert.AreEqual("\\", ed.Value);

        ed.TypeKeyboard("(");
        Assert.AreEqual("\\()", ed.Value);

        ed.TypeKeyboard("abc");
        Assert.AreEqual("\\(abc)", ed.Value);

        ed.TypeKeyboard("\\");
        Assert.AreEqual("\\(abc\\)", ed.Value);

        ed.TypeKeyboard(")");
        Assert.AreEqual("\\(abc\\)", ed.Value);
    }

    [TestMethod]
    public void Issue20891AllCursorsShouldDoTheSameThing()
    {
        var ed = UsingCursor(["var a = asd"], AutoClosingLanguage());
        ed.SetSelections(Sel(1, 9, 1, 9), Sel(1, 12, 1, 12));
        ed.TypeKeyboard("`");
        Assert.AreEqual("var a = `asd`", ed.Value);
    }

    [TestMethod]
    public void Issue41825SpecialHandlingOfQuotesInSurroundingPairs()
    {
        var language = new LanguageConfiguration
        {
            SurroundingPairs = [Surround("\"", "\""), Surround("'", "'")],
        };
        var ed = UsingCursor(["var x = 'hi';"], language);
        ed.SetSelections(Sel(1, 9, 1, 10), Sel(1, 12, 1, 13));
        ed.TypeKeyboard("\"");
        Assert.AreEqual("var x = \"hi\";", ed.Value, "assert1");

        ed.SetSelections(Sel(1, 9, 1, 10), Sel(1, 12, 1, 13));
        ed.TypeKeyboard("'");
        Assert.AreEqual("var x = 'hi';", ed.Value, "assert2");
    }

    [TestMethod]
    public void AllCursorsShouldDoTheSameThingWhenDeletingLeft()
    {
        var ed = UsingCursor(["var a = ()"], AutoClosingLanguage());
        ed.SetSelections(Sel(1, 4, 1, 4), Sel(1, 10, 1, 10));
        ed.DeleteLeft();
        Assert.AreEqual("va a = )", ed.Value);
    }

    [TestMethod]
    public void AutoClosedRangesFollowEditsBeforeThem()
    {
        var ed = UsingCursor(["", "x"], AutoClosingLanguage());
        ed.SetSelections(Sel(2, 2, 2, 2));
        ed.TypeKeyboard("(");
        Assert.AreEqual("x()", ed.Line(2));
        var ranges = ed.Cursors.AutoClosedRanges.ClosingRanges();
        CollectionAssert.AreEqual(new[] { new TextRange(Pos(2, 3), Pos(2, 4)) }, ranges);
        ed.TypeKeyboard("a");
        Assert.AreEqual("x(a)", ed.Line(2));
        CollectionAssert.AreEqual(
            new[] { new TextRange(Pos(2, 4), Pos(2, 5)) },
            ed.Cursors.AutoClosedRanges.ClosingRanges()
        );
        ed.TypeKeyboard(")");
        Assert.AreEqual("x(a)", ed.Line(2));
    }
}
