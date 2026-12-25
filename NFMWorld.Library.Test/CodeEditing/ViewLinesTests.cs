using NFMWorld.Reactor.CodeEditing;

namespace NFMWorld.Library.Test.CodeEditing;

[TestClass]
public class ViewLinesTests
{
    private static WrapSettings Wrap(int column) => new()
    {
        Column = column,
        TabSize = 4,
        Indent = WrappingIndent.Same,
        KeepAll = false,
    };

    [TestMethod]
    public void FoldsAndWraps()
    {
        var rope = new Rope("aaaa bbbb cccc\nshort\n  dddd eeee ffff\nend");
        var lines = new ViewLines(rope, 0);
        Assert.AreEqual(4, lines.LineCount);
        lines.SetWrap(Wrap(10));
        Assert.AreEqual(7, lines.LineCount);
        Assert.AreEqual("cccc", lines.LineContent(1));
        Assert.AreEqual("  eeee ", lines.LineContent(4));
        Assert.AreEqual(new ViewLine(2, 1), lines.GetViewLine(4));
        Assert.AreEqual((4, 4), lines.ToView(new TextPosition(2, 9), false));
        Assert.AreEqual(new TextPosition(2, 9), lines.ToModel(4, 4));
        Assert.AreEqual(new TextPosition(2, 7), lines.ToModel(4, 0));
        Assert.AreEqual((1, 0), lines.ToView(new TextPosition(0, 10), false));
        Assert.AreEqual((0, 10), lines.ToView(new TextPosition(0, 10), true));

        lines.SetHidden([new OffsetRange(1, 3)]);
        Assert.AreEqual(3, lines.LineCount);
        Assert.AreEqual(new ViewLine(3, 0), lines.GetViewLine(2));
        Assert.IsTrue(lines.IsRowHidden(2));
        Assert.AreEqual((1, 4), lines.ToView(new TextPosition(2, 3), false));
    }

    [TestMethod]
    public void IncrementalEditsMatchFullRebuild()
    {
        var buffer = new TextBuffer("one two three four\nfive\nsix seven eight nine ten\n\tx");
        var lines = new ViewLines(buffer.Rope, buffer.Version);
        lines.SetWrap(Wrap(8));
        lines.SetHidden([new OffsetRange(3, 4)]);
        var edits = new (OffsetRange Range, string Text)[]
        {
            (new OffsetRange(3, 3), " and more words"),
            (new OffsetRange(1, 1), "abcdefghijklmnopqrstuvwxyz"),
            (new OffsetRange(10, 20), "\n\nnew lines here\n"),
            (new OffsetRange(0, 0), "x"),
            (new OffsetRange(5, 9), ""),
            (new OffsetRange(2, 6), "y"),
            (new OffsetRange(0, 0), "z"),
        };

        foreach (var edit in edits)
        {
            buffer.Edit(new[] { edit });
            var patch = buffer.EditsSince(lines.Version);
            lines.ApplyEdits(buffer.Rope, buffer.Version, patch);
            var fresh = new ViewLines(buffer.Rope, buffer.Version);
            fresh.SetWrap(Wrap(8));
            fresh.SetHidden(lines.Hidden);
            Assert.AreEqual(fresh.LineCount, lines.LineCount);

            for (var line = 0; line < lines.LineCount; line++)
            {
                Assert.AreEqual(fresh.LineContent(line), lines.LineContent(line));
                Assert.AreEqual(fresh.GetViewLine(line), lines.GetViewLine(line));
            }

            for (var row = 0; row < buffer.Rope.LineCount; row++)
                Assert.AreEqual(fresh.IsRowHidden(row), lines.IsRowHidden(row));
        }
    }
}
