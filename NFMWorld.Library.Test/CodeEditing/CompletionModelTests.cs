using NFMWorld.Reactor.CodeEditing;

namespace NFMWorld.Library.Test.CodeEditing;

[TestClass]
public class CompletionModelTests
{
    private static readonly TextPosition Session = new(0, 20);

    private static CompletionItem Item(string label, int overwriteBefore) =>
        ItemWith(label, overwriteBefore, CompletionItemKind.Property, null, null);

    private static CompletionItem ItemWith(
        string label,
        int overwriteBefore,
        CompletionItemKind kind,
        string? sortText,
        string? filterText
    )
    {
        var start = new TextPosition(Session.Row, Session.Column - overwriteBefore);

        return new CompletionItem(label, kind)
        {
            SortText = sortText,
            FilterText = filterText,
            Range = new TextRange(start, Session),
            InsertText = label,
        };
    }

    private static LineContext Ctx(string leading, int delta) => new(leading, delta);

    private static CompletionModel Model(IEnumerable<CompletionItem> items, LineContext lineContext) =>
        new(items, Session, Session.Column, lineContext);

    private static CompletionModel ModelWithSnippets(
        IEnumerable<CompletionItem> items,
        LineContext lineContext,
        SnippetSortOrder snippetSortOrder
    ) =>
        new(items, Session, Session.Column, lineContext, new CompletionModelOptions
        {
            SnippetSortOrder = snippetSortOrder,
        });

    private static List<string> Labels(CompletionModel model) =>
        model.Filtered.Select(scored => model.Items[scored.Index].Label).ToList();

    private static void AssertLabels(CompletionModel model, params string[] expected)
    {
        var actual = Labels(model);
        Assert.AreEqual(expected.Length, actual.Count);
        for (var i = 0; i < expected.Length; i++)
            Assert.AreEqual(expected[i], actual[i]);
    }

    private static CompletionModel Setup() => Model(
        [Item("foo", 3), Item("Foo", 3), Item("foo", 2)],
        Ctx("foo", 0)
    );

    [TestMethod]
    public void FilteringCached()
    {
        var model = Setup();
        var before = Labels(model);
        // `foo` with overwriteBefore 2 scores `oo` against `foo`: a weak first match, filtered out.
        AssertLabels(model, "foo", "Foo");

        // still the same context
        model.SetLineContext(Ctx("foo", 0));
        Assert.IsTrue(before.SequenceEqual(Labels(model)));

        // different context, refilter
        model.SetLineContext(Ctx("foo1", 1));
        Assert.IsFalse(before.SequenceEqual(Labels(model)));
        Assert.AreEqual(0, model.Filtered.Count);
    }

    [TestMethod]
    public void FuzzyMatchingOfSnippetsWithInlineSnippetSuggestions49895()
    {
        var model = Model(
            [
                Item("foobar1", 1),
                Item("foobar2", 1),
                Item("foobar3", 1),
                Item("foobar4", 1),
                Item("foobar5", 1),
                Item("foofoo1", 1),
            ],
            Ctx("f", 0)
        );
        Assert.AreEqual(6, model.Filtered.Count);
    }

    [TestMethod]
    public void ProperCurrentWordWhenLength016380()
    {
        var model = Model(
            [
                Item("    </div", 4),
                Item("a", 0),
                Item("p", 0),
                Item("    </tag", 4),
                Item("    XYZ", 4),
            ],
            Ctx("   <", 0)
        );
        AssertLabels(model, "    </div", "    </tag", "a", "p");
    }

    [TestMethod]
    public void KeepSnippetSortingWithPrefixTop25495()
    {
        var model = ModelWithSnippets(
            [
                ItemWith("Snippet1", 1, CompletionItemKind.Snippet, null, null),
                ItemWith("tnippet2", 1, CompletionItemKind.Snippet, null, null),
                ItemWith("semver", 1, CompletionItemKind.Property, null, null),
            ],
            Ctx("s", 0),
            SnippetSortOrder.Top
        );
        AssertLabels(model, "Snippet1", "semver");
        Assert.AreEqual(2, model.Filtered.Count);
        Assert.IsTrue(model.Filtered[0].Score.Score < model.Filtered[1].Score.Score);
    }

    [TestMethod]
    public void KeepSnippetSortingWithPrefixBottom25495()
    {
        var model = ModelWithSnippets(
            [
                ItemWith("snippet1", 1, CompletionItemKind.Snippet, null, null),
                ItemWith("tnippet2", 1, CompletionItemKind.Snippet, null, null),
                ItemWith("Semver", 1, CompletionItemKind.Property, null, null),
            ],
            Ctx("s", 0),
            SnippetSortOrder.Bottom
        );
        AssertLabels(model, "Semver", "snippet1");
        Assert.AreEqual(2, model.Filtered.Count);
        Assert.IsTrue(model.Filtered[0].Score.Score < model.Filtered[1].Score.Score);
    }

    [TestMethod]
    public void KeepSnippetSortingWithPrefixInline25495()
    {
        var model = ModelWithSnippets(
            [
                ItemWith("snippet1", 1, CompletionItemKind.Snippet, null, null),
                ItemWith("tnippet2", 1, CompletionItemKind.Snippet, null, null),
                Item("Semver", 1),
            ],
            Ctx("s", 0),
            SnippetSortOrder.Inline
        );
        AssertLabels(model, "snippet1", "Semver");
        Assert.AreEqual(2, model.Filtered.Count);
        Assert.IsTrue(model.Filtered[0].Score.Score > model.Filtered[1].Score.Score);
    }

    [TestMethod]
    public void FilterTextSeemsIgnored26874()
    {
        var item1 = ItemWith("Map - java.util", 1, CompletionItemKind.Property, null, "Map");
        var item2 = Item("Map - java.util", 1);
        var model = Model([item1, item2], Ctx("M", 0));
        Assert.AreEqual(2, model.Filtered.Count);

        model.SetLineContext(Ctx("Map ", 3));
        Assert.AreEqual(1, model.Filtered.Count);
    }

    [TestMethod]
    public void SortTextFromLanguageServer26096()
    {
        var item1 = ItemWith("<- groups", 2, CompletionItemKind.Property, "00002", "  groups");
        var item2 = ItemWith("source", 0, CompletionItemKind.Property, "00001", "source");
        var model = Model([item1, item2], Ctx("  ", 0));
        AssertLabels(model, "source", "<- groups");
    }

    [TestMethod]
    public void CompletionItemSortingWithLabelDetails153026()
    {
        var model = Model(
            [
                ItemWith("ZZZ", 0, CompletionItemKind.Operator, null, null),
                ItemWith("AAA", 0, CompletionItemKind.Operator, null, null),
                ItemWith("III", 0, CompletionItemKind.Operator, null, null),
            ],
            Ctx("", 0)
        );
        AssertLabels(model, "AAA", "III", "ZZZ");
    }

    [TestMethod]
    public void ScoreOnlyFilteredItemsWhenTypingMore()
    {
        var model = Model(
            [
                Item("console", 0),
                Item("co_new", 0),
                Item("bar", 0),
                Item("car", 0),
                Item("foo", 0),
            ],
            Ctx("", 0)
        );
        Assert.AreEqual(5, model.Filtered.Count);

        model.SetLineContext(Ctx("c", 1));
        Assert.AreEqual(3, model.Filtered.Count);

        model.SetLineContext(Ctx("cn", 2));
        Assert.AreEqual(2, model.Filtered.Count);

        model.SetLineContext(Ctx("", 0));
        Assert.AreEqual(5, model.Filtered.Count);
    }

    [TestMethod]
    public void MoreRelaxedSuggestMatching15419()
    {
        var model = Model(
            [
                Item("result", 0),
                Item("replyToUser", 0),
                Item("randomLolut", 0),
                Item("car", 0),
                Item("foo", 0),
            ],
            Ctx("", 0)
        );
        model.SetLineContext(Ctx("rlut", 4));
        AssertLabels(model, "result", "randomLolut", "replyToUser");
        Assert.AreEqual(model.Filtered[1].Score.Score, model.Filtered[2].Score.Score);
    }

    [TestMethod]
    public void EmmetSuggestionAtTopInJsx39518()
    {
        var model = Model(
            [
                Item("from", 0),
                Item("form", 0),
                Item("form:get", 0),
                Item("testForeignMeasure", 0),
                Item("fooRoom", 0),
            ],
            Ctx("", 0)
        );
        model.SetLineContext(Ctx("form", 4));
        var labels = Labels(model);
        Assert.AreEqual(5, labels.Count);
        Assert.AreEqual("form", labels[0]);
        Assert.AreEqual("form:get", labels[1]);
        Assert.AreEqual("from", labels[2]);
    }

    [TestMethod]
    public void DefaultRangeUsesWordStartColumn()
    {
        var items = new[]
        {
            new CompletionItem("print", CompletionItemKind.Function),
            new CompletionItem("parse", CompletionItemKind.Function),
        };
        // `pri|` typed, word starts 3 columns before the cursor.
        var model = new CompletionModel(items, new TextPosition(0, 7), 4, Ctx("    pri", 0));
        AssertLabels(model, "print");
        Assert.AreEqual(1, model.Filtered[0].Highlights.Count);
        Assert.AreEqual(new OffsetRange(0, 3), model.Filtered[0].Highlights[0]);
    }

    [TestMethod]
    public void InvalidRangesAreSkipped()
    {
        var multiLine = Item("multi", 1);
        multiLine.Range = new TextRange(new TextPosition(0, 19), new TextPosition(1, 0));
        var otherLine = Item("other", 1);
        otherLine.Range = new TextRange(new TextPosition(3, 19), new TextPosition(3, 20));
        var model = Model(
            [multiLine, otherLine, Item("ok", 1), Item("", 0)],
            Ctx("o", 0)
        );
        AssertLabels(model, "ok");
    }

    [TestMethod]
    public void FilterTextRanksLabelHighlights()
    {
        var model = Model(
            [
                ItemWith("Map - java.util", 1, CompletionItemKind.Class, null, "jMap"),
            ],
            Ctx("M", 0)
        );
        Assert.AreEqual(1, model.Filtered.Count);
        var scored = model.Filtered[0];
        // Scored against the filterText, highlighted in the label.
        Assert.AreEqual(1, scored.Score.Matches.Count);
        Assert.AreEqual(new OffsetRange(1, 2), scored.Score.Matches[0]);
        Assert.AreEqual(1, scored.Highlights.Count);
        Assert.AreEqual(new OffsetRange(0, 1), scored.Highlights[0]);
    }

    [TestMethod]
    public void PreselectPicksFirstPreselectedTopItem()
    {
        var a = Item("fooA", 1);
        a.Preselect = false;
        var b = Item("fooB", 1);
        b.Preselect = true;
        var top = Model([a, b], Ctx("f", 0));
        AssertLabels(top, "fooA", "fooB");
        Assert.AreEqual(1, top.PreselectedIndex());

        // A preselected item outside the top score group isn't picked.
        var low = Item("x_foo", 1);
        low.Preselect = true;
        var lower = Model([Item("foo", 1), low], Ctx("f", 0));
        AssertLabels(lower, "foo", "x_foo");
        Assert.AreEqual(0, lower.PreselectedIndex());
    }
}
