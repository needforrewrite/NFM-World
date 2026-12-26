using System.Numerics;
using System.Text;
using NFMWorld.ClayDom.Events;
using NFMWorld.DriverInterface;
using NFMWorld.DriverInterface.DriverInterface;
using NFMWorld.Reactor;
using NFMWorld.Reactor.CodeEditing;

namespace NFMWorld.Library.Test.CodeEditing;

/// <summary>Ported from gpui-monaco's <c>tests/editor.rs</c>.</summary>
[TestClass]
[DoNotParallelize]
public class EditorTests
{
    private EditorHost? _host;

    [TestCleanup]
    public void Cleanup()
    {
        _host?.Cleanup();
        _host = null;
        FocusManager.ClearFocus();
    }

    private EditorHost Make(string text, string? language = null, float width = 640f, float height = 400f)
    {
        _host = new EditorHost(text, language, width, height);

        return _host;
    }

    private static string HeadsString(EditorHost host) =>
        string.Join(", ", host.Heads.Select(h => $"({h.Row}, {h.Column})"));

    [TestMethod]
    public void TypingAndKeymap()
    {
        var host = Make("");
        host.Type("hello");
        Assert.AreEqual("hello", host.Text);
        host.Stroke("enter");
        host.Type("world");
        Assert.AreEqual("hello\nworld", host.Text);
        host.Stroke("left left backspace");
        Assert.AreEqual("hello\nwold", host.Text);
        CollectionAssert.AreEqual(new[] { (2, 3) }, host.Heads);
        host.Stroke("up");
        CollectionAssert.AreEqual(new[] { (1, 3) }, host.Heads);
        host.Stroke("secondary-a backspace");
        Assert.AreEqual("", host.Text);
    }

    [TestMethod]
    public void UndoGroupsTypingAndRestoresCursor()
    {
        var host = Make("x");
        host.Stroke("secondary-right");
        host.Type("abc");
        host.Stroke("left");
        host.Type("Z");
        Assert.AreEqual("xabZc", host.Text);
        host.Stroke("secondary-z");
        Assert.AreEqual("xabc", host.Text);
        CollectionAssert.AreEqual(new[] { (1, 4) }, host.Heads, HeadsString(host));
        host.Stroke("secondary-z");
        Assert.AreEqual("x", host.Text);
        CollectionAssert.AreEqual(new[] { (1, 2) }, host.Heads, HeadsString(host));
        host.Editor.Redo();
        host.Pump();
        Assert.AreEqual("xabc", host.Text);
    }

    [TestMethod]
    public void TwoEditorsShareAModel()
    {
        var host = Make("one\ntwo");
        var model = host.Editor.Model;
        var second = new CodeEditor(model);
        second.SetSelections([Selection.Collapsed(new TextPosition(1, 0))]);

        host.Type(">> ");
        host.Pump();
        Assert.AreEqual(">> one\ntwo", model.Text());
        Assert.AreEqual(new TextPosition(1, 0), second.Selections[0].Head);
        host.Stroke("enter");
        Assert.AreEqual(">> \none\ntwo", model.Text());
        Assert.AreEqual(new TextPosition(2, 0), second.Selections[0].Head);
    }

    [TestMethod]
    public void CopyEmptySelectionPastesFullLineAbove()
    {
        var host = Make("first\nsecond");
        host.Stroke("right secondary-c down");
        Assert.AreEqual("first\n", host.Clipboard);
        host.Stroke("secondary-v");
        Assert.AreEqual("first\nfirst\nsecond", host.Text);
    }

    [TestMethod]
    public void PlainClipboardPasteReplacesSelection()
    {
        var host = Make("abc");
        host.Clipboard = "XY";
        host.Stroke("shift-right secondary-v");
        Assert.AreEqual("XYbc", host.Text);
        CollectionAssert.AreEqual(new[] { (1, 3) }, host.Heads);
    }

    [TestMethod]
    public void ReadOnlyIgnoresInput()
    {
        var host = Make("keep");
        var options = host.Editor.Options.Clone();
        options.ReadOnly = true;
        host.Editor.UpdateOptions(options);
        host.Type("x");
        host.Stroke("backspace enter");
        Assert.AreEqual("keep", host.Text);
    }

    [TestMethod]
    public void ViewStateRoundTrip()
    {
        var host = Make("a\nb\nc");
        host.Stroke("down shift-down");
        var state = host.Editor.SaveViewState();
        host.Stroke("ctrl-home");
        CollectionAssert.AreEqual(new[] { (1, 1) }, host.Heads);
        host.Editor.RestoreViewState(state);
        CollectionAssert.AreEqual(new[] { (3, 1) }, host.Heads);
    }

    [TestMethod]
    public void ShiftEndAfterMergingMulticursorSelections()
    {
        var host = Make("aa\nbb\ncc\n    dddd\nee");
        host.Stroke("secondary-alt-down secondary-alt-down");
        Assert.AreEqual(3, host.Heads.Count);
        host.Stroke("down shift-down shift-down");
        host.Stroke("shift-end");
        var selections = host.Editor.Selections;

        foreach (var selection in selections)
        {
            var expected = selection.Head.Row == 3 ? 8 : 2;
            Assert.AreEqual(expected, selection.Head.Column, $"row {selection.Head.Row}: {HeadsString(host)}");
        }
    }

    [TestMethod]
    public void FoldingHidesRowsAndCursorSkipsThem()
    {
        var host = Make("fn a() {\n    one\n    two\n}\nafter");
        host.Pump(200);
        host.Stroke("down");
        host.Stroke("ctrl-shift-[");
        Assert.AreEqual(3, host.Editor.ViewLinesForTests.LineCount, "rows 1-2 hidden");
        CollectionAssert.AreEqual(new[] { (1, 9) }, host.Heads, HeadsString(host));
        host.Stroke("down");
        CollectionAssert.AreEqual(new[] { (4, 2) }, host.Heads, HeadsString(host));
        host.Stroke("up");
        CollectionAssert.AreEqual(new[] { (1, 9) }, host.Heads, HeadsString(host));
        host.Stroke("up");
        CollectionAssert.AreEqual(new[] { (1, 1) }, host.Heads, HeadsString(host));
        host.Stroke("ctrl-shift-]");
        Assert.AreEqual(5, host.Editor.ViewLinesForTests.LineCount);
    }

    [TestMethod]
    public void DecorationsFollowEditsAndRespectOwner()
    {
        var host = Make("let value = 1;");
        var model = host.Editor.Model;
        var editor = host.Editor;
        var shared = model.DeltaDecorations(null, [], [(new OffsetRange(4, 9), new DecorationOptions())]);
        var own = model.DeltaDecorations(editor, [], [(new OffsetRange(0, 3), new DecorationOptions())]);
        host.Stroke("end");
        host.Type(" // done");
        host.Stroke("home");
        host.Type("  ");
        Assert.AreEqual(new OffsetRange(6, 11), model.Decoration(shared[0])!.Range);
        Assert.AreEqual(new OffsetRange(0, 5), model.Decoration(own[0])!.Range);
        Assert.AreEqual(1, model.DecorationsInRange(new OffsetRange(0, 100), null).Count);
        Assert.AreEqual(2, model.DecorationsInRange(new OffsetRange(0, 100), editor).Count);
    }

    [TestMethod]
    public void ViewZoneFollowsItsLine()
    {
        var host = Make("a\nb\nc");
        host.Editor.AddViewZone(new ViewZone
        {
            AfterLine = 2,
            Height = ZoneHeight.Lines(3f),
            View = new View(),
        });
        host.Pump();
        var (line3Top, lineHeight) = host.Editor.LayoutGeometryForTests();
        Assert.AreEqual(lineHeight * 5f, line3Top, 0.01f);
        host.Stroke("enter");
        host.Pump();
        var (line4Top, _) = host.Editor.LayoutGeometryForTests();
        Assert.AreEqual(lineHeight * 6f, line4Top, 0.01f);
    }

    [TestMethod]
    public void ReadOnlyBlocksUndo()
    {
        var host = Make("");
        host.Type("abc");
        var options = host.Editor.Options.Clone();
        options.ReadOnly = true;
        host.Editor.UpdateOptions(options);
        host.Stroke("secondary-z");
        Assert.AreEqual("abc", host.Text);
    }

    [TestMethod]
    public void SetModelDropsDecorationsOwnedInTheOldModel()
    {
        var host = Make("(a)");
        var oldModel = host.Editor.Model;
        var editor = host.Editor;
        host.SelectCollapsed((1, 1));
        host.Pump();
        var other = new TextModel("x\ny");
        var hostDecoration = other.DeltaDecorations(null, [], [(new OffsetRange(0, 1), new DecorationOptions())]);
        editor.SetModel(other);
        host.Stroke("right right");
        host.Pump();
        Assert.IsNotNull(other.Decoration(hostDecoration[0]));
        Assert.IsEmpty(oldModel.AllDecorations(editor));
    }

    [TestMethod]
    public void RustAutoCloseAndIndent()
    {
        EditorHost.RegisterRustLikeLanguage();
        var host = Make("", language: "editor-rust");
        host.Type("fn main() {");
        Assert.AreEqual("fn main() {}", host.Text);
        host.Stroke("enter");
        Assert.AreEqual("fn main() {\n    \n}", host.Text);
        CollectionAssert.AreEqual(new[] { (2, 5) }, host.Heads, HeadsString(host));
        host.Type("let s = \"");
        Assert.AreEqual("fn main() {\n    let s = \"\"\n}", host.Text);
        host.Type("x\"");
        Assert.AreEqual("fn main() {\n    let s = \"x\"\n}", host.Text);
        host.Type("(");
        Assert.AreEqual("fn main() {\n    let s = \"x\"()\n}", host.Text);
        host.Stroke("backspace");
        Assert.AreEqual("fn main() {\n    let s = \"x\"\n}", host.Text);
    }

    [TestMethod]
    public void BracketMatchingHighlightsAndJumps()
    {
        EditorHost.RegisterRustLikeLanguage();
        var host = Make("fn f() { let v = [1, (2)]; }", language: "editor-rust");
        var model = host.Editor.Model;
        var editor = host.Editor;
        host.SelectCollapsed((1, 19));
        host.Pump();
        var highlighted = model.DecorationsInRange(new OffsetRange(0, 100), editor)
            .Select(decoration => decoration.Range)
            .ToList();
        CollectionAssert.AreEqual(new[] { new OffsetRange(17, 18), new OffsetRange(24, 25) }, highlighted);
        host.Stroke("secondary-shift-\\");
        CollectionAssert.AreEqual(new[] { (1, 25) }, host.Heads, HeadsString(host));
        host.Stroke("secondary-shift-\\");
        CollectionAssert.AreEqual(new[] { (1, 18) }, host.Heads, HeadsString(host));
    }

    [TestMethod]
    public void StickyScrollAndMinimapLayout()
    {
        var text = new StringBuilder("fn outer() {\n    fn inner() {\n");
        for (var i = 0; i < 200; i++)
            text.Append($"        let v{i} = {i};\n");
        text.Append("    }\n}\n");
        var host = Make(text.ToString());
        host.Pump(200);
        host.Editor.SetScrollPosition(new Vector2(0f, 1000f));
        host.Pump();
        var (stickyRows, hasMinimap) = host.Editor.StickyRowsForTests();
        CollectionAssert.AreEqual(new[] { 0, 1 }, stickyRows);
        Assert.IsTrue(hasMinimap);
    }

    [TestMethod]
    public void UseLocalHistoryFalseLeavesUndoAlone()
    {
        var host = Make("");
        host.Editor.UseLocalHistory = false;
        host.Type("abc");
        host.Stroke("secondary-z");
        Assert.AreEqual("abc", host.Text);
    }

    [TestMethod]
    public void SetTextExternalWithCurrentTextKeepsCaretScrollAndHistory()
    {
        var original = string.Join("\n", Enumerable.Range(0, 100).Select(i => $"line {i}"));
        var host = Make(original);
        host.SelectCollapsed((3, 3));
        host.Editor.SetScrollPosition(new Vector2(0f, 200f));
        host.Pump();
        host.Type("x");
        var value = host.Editor.Value;
        var selection = host.Editor.Selections[0];
        var scroll = host.Editor.ScrollPosition;
        host.Editor.SetTextExternal(value);
        Assert.AreEqual(selection, host.Editor.Selections[0]);
        Assert.AreEqual(scroll, host.Editor.ScrollPosition);
        Assert.IsTrue(host.Editor.Model.CanUndo);
        host.Stroke("secondary-z");
        Assert.AreEqual(original, host.Text);
    }

    [TestMethod]
    public void WheelOverEditorMovesOnlyTheEditorUntilItsEnd()
    {
        IBackend.Backend = new DummyBackend();
        FocusManager.ClearFocus();
        var model = new TextModel(string.Join("\n", Enumerable.Range(0, 200).Select(i => $"line {i}")));
        var editor = new CodeEditor(model);

        var parent = new View { Name = "scroll" };
        parent.Styles = parent.Styles with
        {
            Position = Position.Absolute,
            Left = 0f,
            Top = 0f,
            Width = 600f,
            Height = 300f,
            Overflow = Overflow.Scroll,
            FlexDirection = FlexDirection.Column,
        };
        var filler = new View();
        filler.Styles = filler.Styles with { Width = 600f, Height = 1000f, FlexShrink = 0f };
        parent.AddChild(filler);
        editor.Styles = editor.Styles with
        {
            Position = Position.Absolute,
            Left = 0f,
            Top = 0f,
            Width = 600f,
            Height = 200f,
            FlexGrow = 0f,
        };
        parent.AddChild(editor);
        var root = new View { Name = "root" };
        root.Styles = root.Styles with { Width = 600f, Height = 300f };
        root.AddChild(parent);
        root.LayoutAndRender(new Vector2(600f, 300f));
        root.Update(0f);
        root.LayoutAndRender(new Vector2(600f, 300f));

        var wheel = new BaseMouseWheelEvent(
            new Vector3(0f, -100f, 0f),
            editor.LayoutPaddingPosition + new Vector2(100f, 50f),
            MouseButtons.None,
            false,
            false,
            false
        );
        Assert.IsTrue(editor.LayoutForTests!.MaxScrollTop > 0f, "editor must be scrollable");
        Assert.IsTrue(root.DispatchMouseScrolled(wheel));
        Assert.IsTrue(editor.ScrollPosition.Y > 0f);
        Assert.AreEqual(0f, parent.ScrollTop, 0.01f);

        var reachedEnd = false;

        for (var i = 0; i < 1000; i++)
        {
            var before = editor.ScrollPosition.Y;
            root.DispatchMouseScrolled(wheel);

            if (editor.ScrollPosition.Y != before)
                continue;
            reachedEnd = true;
            Assert.IsTrue(parent.ScrollTop > 0f, "the wheel should reach the scrolling parent past the editor's end");

            break;
        }

        Assert.IsTrue(reachedEnd, "the editor should reach its end within the loop");
        FocusManager.ClearFocus();
    }

    [TestMethod]
    public void LargeDocumentEditRetokenizesFewRows()
    {
        var grammar = """
                      {
                          "tokenizer": {
                              "root": [
                                  ["//.*$", "comment"],
                                  ["[A-Za-z]+", "identifier"],
                                  ["\\s+", "white"]
                              ]
                          }
                      }
                      """;
        var tokenizer = new MonarchTokenizer("editor-mono", grammar);
        LanguageRegistry.Register(new Language("editor-mono", "Editor Mono", new LanguageConfiguration(), tokenizer));
        var text = string.Join("\n", Enumerable.Repeat("abc", 100_000));
        var model = new TextModel(text).WithLanguage("editor-mono");
        model.EnsureSyntax();
        var store = model.Tokenization!;
        store.EnsureRows(99_999, 100_000);
        Assert.IsTrue(store.IsFullyTokenized);

        var offset = model.Rope.PositionToOffset(new TextPosition(50_000, 1));
        Assert.IsNotNull(model.Edit([(new OffsetRange(offset, offset + 1), "x")]));
        Assert.IsTrue(store.Advance(TimeSpan.FromSeconds(5)));
        Assert.IsTrue(store.IsFullyTokenized);
        Assert.IsLessThan(
            10,
            store.RetokenizedEnd - store.RetokenizedStart,
            $"retokenized rows {store.RetokenizedStart}..{store.RetokenizedEnd}"
        );
    }

    [TestMethod]
    public void FindAndReplaceThroughTheWidget()
    {
        var host = Make("foo bar\nfoo baz foo\nqux");
        host.Stroke("secondary-f");
        host.Pump();
        Assert.IsTrue(host.Editor.IsFindVisible);
        Assert.AreEqual("foo", host.Editor.FindOptions.Query);
        Assert.AreEqual("1 of 3", host.Editor.FindStatus);

        // Typing in the focused find input replaces the selected seed.
        host.Type("ba");
        host.Pump();
        Assert.AreEqual("ba", host.Editor.FindOptions.Query);
        Assert.AreEqual("1 of 2", host.Editor.FindStatus);
        CollectionAssert.AreEqual(new[] { (1, 7) }, host.Heads);

        host.Stroke("enter");
        CollectionAssert.AreEqual(new[] { (2, 7) }, host.Heads);
        host.Stroke("shift-enter");
        CollectionAssert.AreEqual(new[] { (1, 7) }, host.Heads);

        host.Editor.SetFindOptions(host.Editor.FindOptions with
        {
            Query = "ba(.)",
            IsRegex = true,
            Replace = "B$1!",
        });
        host.Editor.ReplaceAll();
        host.Pump();
        Assert.AreEqual("foo Br!\nfoo Bz! foo\nqux", host.Text);

        host.Stroke("escape");
        Assert.IsFalse(host.Editor.IsFindVisible);
        host.Type("!");
        Assert.IsTrue(host.Text.Contains('!'));
    }

    [TestMethod]
    public void FindWidget_StaysInsideANarrowEditor()
    {
        var host = Make("set(1, 2, 3)", width: 420f, height: 300f);
        host.Stroke("secondary-f");
        host.Pump();
        Assert.IsTrue(host.Editor.IsFindVisible);
        var bounds = host.Editor.LayoutForTests!.WidgetBounds.Single();
        Assert.IsGreaterThanOrEqualTo(0f, bounds.X);
        Assert.IsLessThanOrEqualTo(host.Width, bounds.Right + 0.01f);
    }

    [TestMethod]
    public void OverlayWidget_IsRightAlignedToTheFrame()
    {
        var host = Make("", width: 600f, height: 300f);
        var widget = new View
        {
            Styles = new Styles { Width = 120f, Height = 20f, MarginRight = 14f },
        };
        host.Editor.AddOverlayWidget(new OverlayWidget { Position = OverlayPosition.TopRight, View = widget });
        host.Pump();
        var bounds = host.Editor.LayoutForTests!.Bounds;
        Assert.AreEqual(bounds.Right - 14f - 120f - bounds.X, widget.Styles.Left.PointValue!.Value, 0.01f);
    }

    [TestMethod]
    public void EscapeInEditorClosesFind()
    {
        var host = Make("foo bar foo");
        host.Stroke("secondary-f");
        host.Pump();
        Assert.IsTrue(host.Editor.IsFindVisible);
        host.Editor.Focus();
        host.Stroke("escape");
        Assert.IsFalse(host.Editor.IsFindVisible);
    }

    [TestMethod]
    public void AnalyzerPublishesMarkersAfterChange()
    {
        var host = Make("nlaps(3.5)");
        host.Editor.Analyzer = rope => DirectiveDiagnostics.Analyze(rope, DirectiveCatalog.Stage);
        host.Pump(300f);
        var markers = host.Editor.Model.Markers();
        Assert.AreEqual(1, markers.Count);
        Assert.AreEqual(MarkerSeverity.Error, markers[0].Severity);
        Assert.AreEqual(0, markers[0].Range.Start.Row);

        host.Editor.Analyzer = null;
        Assert.IsEmpty(host.Editor.Model.Markers());
    }
}
