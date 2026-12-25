namespace NFMWorld.Library.Test.CodeEditing;

using NFMWorld.Reactor.CodeEditing;
using static NFMWorld.Library.Test.CodeEditing.CursorLanguageConfigs;
using static NFMWorld.Library.Test.CodeEditing.CursorPositions;

[TestClass]
public class CursorIndentationTests
{
    private static CursorTestEditor Editor(string[] text, LanguageConfiguration language, AutoIndent autoIndent)
    {
        var config = new CursorConfig { AutoIndent = autoIndent };
        return CursorTestEditor.LinesWithConfig(text, config).WithLanguage(language);
    }

    private static CursorTestEditor Ts(string[] text) =>
        Editor(text, TypescriptTestLanguage(), NFMWorld.Reactor.CodeEditing.AutoIndent.Full);

    [TestMethod]
    public void Issue208215IndentAfterArrowFunction()
    {
        var ed = Ts([""]);
        ed.TypeRaw("const add1 = (n) =>");
        ed.TypeKeyboard("\n");
        Assert.AreEqual(string.Join("\n", "const add1 = (n) =>", "    "), ed.Value);
    }

    [TestMethod]
    public void Issue208215IndentAfterArrowFunction2()
    {
        var ed = Ts(["const array = [1, 2, 3, 4, 5];", "array.map(", "    v =>"]);
        ed.SetSelection(Sel(3, 9, 3, 9));
        ed.TypeKeyboard("\n");
        Assert.AreEqual(
            string.Join("\n",
                "const array = [1, 2, 3, 4, 5];",
                "array.map(",
                "    v =>",
                "        "),
            ed.Value);
    }

    [TestMethod]
    public void Issue116843IndentAfterArrowFunction()
    {
        var ed = Ts([""]);
        ed.TypeRaw(string.Join("\n", "const add1 = (n) =>", "    n + 1;"));
        ed.TypeKeyboard("\n");
        Assert.AreEqual(string.Join("\n", "const add1 = (n) =>", "    n + 1;", ""), ed.Value);
    }

    [TestMethod]
    public void Issue29755DoNotAddIndentationOnEnterIfIndentationIsAlreadyValid()
    {
        var ed = Ts(
        [
            "function f() {",
            "    const one = 1;",
            "    const two = 2;",
            "}",
        ]);
        ed.SetSelection(Sel(3, 1, 3, 1));
        ed.TypeKeyboard("\n");
        Assert.AreEqual(
            string.Join("\n",
                "function f() {",
                "    const one = 1;",
                "",
                "    const two = 2;",
                "}"),
            ed.Value);
    }

    [TestMethod]
    public void Issue36090()
    {
        var ed = Editor(
        [
            "class ItemCtrl {",
            "    getPropertiesByItemId(id) {",
            "        return this.fetchItem(id)",
            "            .then(item => {",
            "                return this.getPropertiesOfItem(item);",
            "            });",
            "    }",
            "}",
        ], TypescriptTestLanguage(), NFMWorld.Reactor.CodeEditing.AutoIndent.Advanced);
        ed.SetSelection(Sel(7, 6, 7, 6));
        ed.TypeKeyboard("\n");
        Assert.AreEqual(
            string.Join("\n",
                "class ItemCtrl {",
                "    getPropertiesByItemId(id) {",
                "        return this.fetchItem(id)",
                "            .then(item => {",
                "                return this.getPropertiesOfItem(item);",
                "            });",
                "    }",
                "    ",
                "}"),
            ed.Value);
        ed.AssertSelection(Sel(8, 5, 8, 5));
    }

    [TestMethod]
    public void Issue115304IndentBlockCommentOnEnter()
    {
        var ed = Editor(["/** */", "function f() {}"], TypescriptTestLanguage(), NFMWorld.Reactor.CodeEditing.AutoIndent.Advanced);
        ed.SetSelection(Sel(1, 4, 1, 4));
        ed.TypeKeyboard("\n");
        Assert.AreEqual(string.Join("\n", "/**", " * ", " */", "function f() {}"), ed.Value);
        ed.AssertSelection(Sel(2, 4, 2, 4));
    }

    [TestMethod]
    public void Issue43244IndentWhenLambdaArrowFunctionIsDetectedOutdentWhenEndIsReached()
    {
        var ed = Ts(["const array = [1, 2, 3, 4, 5];", "array.map(_)"]);
        ed.SetSelection(Sel(2, 12, 2, 12));
        ed.TypeKeyboard("\n");
        Assert.AreEqual(
            string.Join("\n", "const array = [1, 2, 3, 4, 5];", "array.map(_", "    ", ")"),
            ed.Value);
    }

    [TestMethod]
    public void Issue43244IncorrectIndentationAfterIfForWhileWithoutBraces()
    {
        var ed = Ts(["function f() {", "    if (condition)", "}"]);
        ed.SetSelection(Sel(2, 19, 2, 19));
        ed.TypeKeyboard("\n");
        Assert.AreEqual(
            string.Join("\n", "function f() {", "    if (condition)", "        ", "}"),
            ed.Value);

        ed.TypeRaw("return;");
        ed.TypeKeyboard("\n");
        Assert.AreEqual(
            string.Join("\n",
                "function f() {",
                "    if (condition)",
                "        return;",
                "    ",
                "}"),
            ed.Value);
    }

    [TestMethod]
    public void Issue208232IncorrectIndentationInsideOfComments()
    {
        var comment = new List<(int Start, StandardTokenType Type)> { (0, StandardTokenType.Comment) };
        var ed = Ts(["/**", "indentation done for {", "*/"])
            .WithTokenizer(CursorTokenizer.Fixed([comment, comment, comment]));
        ed.SetSelection(Sel(2, 23, 2, 23));
        ed.TypeKeyboard("\n");
        Assert.AreEqual(string.Join("\n", "/**", "indentation done for {", "", "*/"), ed.Value);
    }

    [TestMethod]
    public void Issue209802AllmanStyleBracesInJavascript()
    {
        var ed = Ts(["if (/*condition*/)"]);
        ed.SetSelection(Sel(1, 19, 1, 19));
        ed.TypeKeyboard("\n");
        Assert.AreEqual(string.Join("\n", "if (/*condition*/)", "    "), ed.Value);
        ed.TypeKeyboard("{");
        Assert.AreEqual(string.Join("\n", "if (/*condition*/)", "{}"), ed.Value);
        ed.SetSelection(Sel(2, 2, 2, 2));
        ed.TypeKeyboard("\n");
        Assert.AreEqual(string.Join("\n", "if (/*condition*/)", "{", "    ", "}"), ed.Value);
    }

    [TestMethod]
    public void Issue225916SurroundingWithBracketsWorksAfterArrowFunction()
    {
        foreach (var (open, close) in new[] { ("{", "}"), ("[", "]"), ("(", ")") })
        {
            var ed = Ts(["const fn = () =>", "    doSomething()"]);
            ed.SetSelection(Sel(2, 5, 2, 18));
            ed.TypeKeyboard(open);
            Assert.AreEqual(
                string.Join("\n", "const fn = () =>", $"    {open}doSomething(){close}"),
                ed.Value,
                $"failed to surround selection with {open}{close}");
        }
    }

    [TestMethod]
    public void Issue198350InOrWhenIncorrectlyMatchNonKeywordsForRuby()
    {
        var ed = Editor([""], RubyTestLanguage(), NFMWorld.Reactor.CodeEditing.AutoIndent.Full);
        ed.TypeRaw("def foo\n        i");
        ed.TypeKeyboard("n");
        Assert.AreEqual("def foo\n        in", ed.Value);
        ed.TypeKeyboard(" ");
        Assert.AreEqual("def foo\nin ", ed.Value);

        ed.SetValue("");
        ed.TypeRaw("  # in");
        Assert.AreEqual("  # in", ed.Value);
        ed.TypeKeyboard(" ");
        Assert.AreEqual("  # in ", ed.Value);
    }

    [TestMethod]
    public void Issue199050ShouldNotIndentAfterBraceDetectedInAString()
    {
        var ed = Editor(["preg_replace('{');"], PhpTestLanguage(), NFMWorld.Reactor.CodeEditing.AutoIndent.Full)
            .WithTokenizer(CursorTokenizer.Fixed(
            [
                new List<(int Start, StandardTokenType Type)>
                {
                    (0, StandardTokenType.Other),
                    (13, StandardTokenType.String),
                    (16, StandardTokenType.Other),
                },
            ]));
        ed.SetSelection(Sel(1, 54, 1, 54));
        ed.TypeKeyboard("\n");
        Assert.AreEqual(string.Join("\n", "preg_replace('{');", ""), ed.Value);
    }

    private static void Vb(
        string[] text,
        (int Line, int Column)? cursor,
        string typed,
        string keyboard,
        string[] expected)
    {
        var ed = Editor(text, VbTestLanguage(), NFMWorld.Reactor.CodeEditing.AutoIndent.Full);
        if (cursor is { } c) ed.SetSelection(Sel(c.Line, c.Column, c.Line, c.Column));
        if (typed.Length > 0) ed.TypeRaw(typed);
        ed.TypeKeyboard(keyboard);
        Assert.AreEqual(string.Join("\n", expected), ed.Value);
    }

    [TestMethod]
    public void Issue118932NoIndentationInVisualBasicFiles() =>
        Vb(["If True Then", "    Some code", "    End I"], (3, 10), "", "f",
            ["If True Then", "    Some code", "End If"]);

    [TestMethod]
    public void Issue118932IndentAfterModuleDeclaration() =>
        Vb([""], null, "Module Test", "\n", ["Module Test", "    "]);

    [TestMethod]
    public void Issue118932IndentAfterSubDeclaration() =>
        Vb(["Module Test", "    "], (2, 5), "Sub Main()", "\n",
            ["Module Test", "    Sub Main()", "        "]);

    [TestMethod]
    public void Issue118932DedentOnEndSub() =>
        Vb(
            ["Module Test", "    Sub Main()", "        Console.WriteLine(\"Hello\")", "        End Su"],
            (4, 15),
            "",
            "b",
            ["Module Test", "    Sub Main()", "        Console.WriteLine(\"Hello\")", "    End Sub"]);

    [TestMethod]
    public void Issue118932DedentOnEndModule() =>
        Vb(["Module Test", "    Private x As Integer", "    End Modul"], (3, 14), "", "e",
            ["Module Test", "    Private x As Integer", "End Module"]);

    [TestMethod]
    public void Issue118932IndentAfterFunctionDeclaration() =>
        Vb(["Module Test", "    "], (2, 5), "Function Add(a As Integer, b As Integer) As Integer", "\n",
            ["Module Test", "    Function Add(a As Integer, b As Integer) As Integer", "        "]);

    [TestMethod]
    public void Issue118932DedentOnEndFunction() =>
        Vb(
            ["Module Test", "    Function Add(a, b)", "        Return a + b", "        End Functio"],
            (4, 20),
            "",
            "n",
            ["Module Test", "    Function Add(a, b)", "        Return a + b", "    End Function"]);

    [TestMethod]
    public void Issue118932IndentAfterIfThen() =>
        Vb(["Sub Test()", "    "], (2, 5), "If x > 0 Then", "\n",
            ["Sub Test()", "    If x > 0 Then", "        "]);

    [TestMethod]
    public void Issue118932IndentAfterElseIfThen() =>
        Vb(
            ["Sub Test()", "    If x > 0 Then", "        DoSomething()", "    ElseIf x < 0 Then"],
            (4, 22),
            "",
            "\n",
            ["Sub Test()", "    If x > 0 Then", "        DoSomething()", "    ElseIf x < 0 Then", "        "]);

    [TestMethod]
    public void Issue118932DedentAndIndentOnElse() =>
        Vb(
            ["Sub Test()", "    If x > 0 Then", "        DoSomething()", "        Els"],
            (4, 12),
            "",
            "e",
            ["Sub Test()", "    If x > 0 Then", "        DoSomething()", "    Else"]);

    [TestMethod]
    public void Issue118932IndentAfterWhile() =>
        Vb(["Sub Test()", "    "], (2, 5), "While x > 0", "\n",
            ["Sub Test()", "    While x > 0", "        "]);

    [TestMethod]
    public void Issue118932DedentOnEndWhile() =>
        Vb(
            ["Sub Test()", "    While x > 0", "        x = x - 1", "        End Whil"],
            (4, 17),
            "",
            "e",
            ["Sub Test()", "    While x > 0", "        x = x - 1", "    End While"]);

    [TestMethod]
    public void Issue118932IndentAfterFor() =>
        Vb(["Sub Test()", "    "], (2, 5), "For i = 1 To 10", "\n",
            ["Sub Test()", "    For i = 1 To 10", "        "]);

    [TestMethod]
    public void Issue118932DedentOnNext() =>
        Vb(
            ["Sub Test()", "    For i = 1 To 10", "        DoSomething(i)", "        Nex"],
            (4, 12),
            "",
            "t",
            ["Sub Test()", "    For i = 1 To 10", "        DoSomething(i)", "    Next"]);

    [TestMethod]
    public void Issue118932IndentAfterDo() =>
        Vb(["Sub Test()", "    "], (2, 5), "Do", "\n", ["Sub Test()", "    Do", "        "]);

    [TestMethod]
    public void Issue118932DedentOnLoop() =>
        Vb(
            ["Sub Test()", "    Do", "        x = x + 1", "        Loo"],
            (4, 12),
            "",
            "p",
            ["Sub Test()", "    Do", "        x = x + 1", "    Loop"]);

    [TestMethod]
    public void Issue118932IndentAfterSelectCase() =>
        Vb(["Sub Test()", "    "], (2, 5), "Select Case x", "\n",
            ["Sub Test()", "    Select Case x", "        "]);

    [TestMethod]
    public void Issue118932DedentOnEndSelect() =>
        Vb(["Sub Test()", "    Select Case x", "        End Selec"], (3, 18), "", "t",
            ["Sub Test()", "    Select Case x", "    End Select"]);

    [TestMethod]
    public void Issue118932IndentAfterTry() =>
        Vb(["Sub Test()", "    "], (2, 5), "Try", "\n", ["Sub Test()", "    Try", "        "]);

    [TestMethod]
    public void Issue118932DedentAndIndentOnCatch() =>
        Vb(
            ["Sub Test()", "    Try", "        DoSomething()", "        Catc"],
            (4, 13),
            "",
            "h",
            ["Sub Test()", "    Try", "        DoSomething()", "    Catch"]);

    [TestMethod]
    public void Issue118932DedentAndIndentOnFinally() =>
        Vb(
            ["Sub Test()", "    Try", "        DoSomething()", "    Catch", "        HandleError()", "        Finall"],
            (6, 15),
            "",
            "y",
            ["Sub Test()", "    Try", "        DoSomething()", "    Catch", "        HandleError()", "    Finally"]);

    [TestMethod]
    public void Issue118932DedentOnEndTry() =>
        Vb(
            [
                "Sub Test()", "    Try", "        DoSomething()", "    Catch",
                "        HandleError()", "    Finally", "        Cleanup()", "        End Tr",
            ],
            (8, 15),
            "",
            "y",
            [
                "Sub Test()", "    Try", "        DoSomething()", "    Catch",
                "        HandleError()", "    Finally", "        Cleanup()", "    End Try",
            ]);

    [TestMethod]
    public void Issue118932IndentAfterClass() =>
        Vb([""], null, "Class MyClass", "\n", ["Class MyClass", "    "]);

    [TestMethod]
    public void Issue118932DedentOnEndClass() =>
        Vb(["Class MyClass", "    Private x As Integer", "    End Clas"], (3, 14), "", "s",
            ["Class MyClass", "    Private x As Integer", "End Class"]);

    [TestMethod]
    public void Issue118932FullProgramIndentationFlow()
    {
        var ed = Editor([""], VbTestLanguage(), NFMWorld.Reactor.CodeEditing.AutoIndent.Full);
        ed.TypeRaw("Module Test");
        ed.TypeKeyboard("\n");
        Assert.AreEqual(string.Join("\n", "Module Test", "    "), ed.Value, "After Module Test");
        ed.TypeRaw("Sub Main()");
        ed.TypeKeyboard("\n");
        Assert.AreEqual(string.Join("\n", "Module Test", "    Sub Main()", "        "), ed.Value, "After Sub Main()");
        ed.TypeRaw("Console.WriteLine(\"Hello, World!\")");
        ed.TypeKeyboard("\n");
        Assert.AreEqual(
            string.Join("\n", "Module Test", "    Sub Main()", "        Console.WriteLine(\"Hello, World!\")", "        "),
            ed.Value,
            "After Console.WriteLine");
        ed.TypeRaw("End Su");
        ed.TypeKeyboard("b");
        Assert.AreEqual(
            string.Join("\n", "Module Test", "    Sub Main()", "        Console.WriteLine(\"Hello, World!\")", "    End Sub"),
            ed.Value,
            "After End Sub");
        ed.TypeKeyboard("\n");
        Assert.AreEqual(
            string.Join("\n",
                "Module Test",
                "    Sub Main()",
                "        Console.WriteLine(\"Hello, World!\")",
                "    End Sub",
                "    "),
            ed.Value,
            "After Enter after End Sub");
    }
}
