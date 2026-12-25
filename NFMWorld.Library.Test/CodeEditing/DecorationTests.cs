using NFMWorld.Reactor.CodeEditing;

namespace NFMWorld.Library.Test.CodeEditing;

[TestClass]
public class DecorationTests
{
    [TestMethod]
    public void DecorationsFollowEditsWithStickiness()
    {
        var buffer = new TextBuffer("hello world");
        var set = new DecorationSet();
        var ids = set.Delta(
            null,
            [],
            new (OffsetRange Range, DecorationOptions Options)[]
            {
                (new OffsetRange(6, 11), new DecorationOptions()),
                (new OffsetRange(6, 11), new DecorationOptions
                {
                    Stickiness = Stickiness.NeverGrowsWhenTypingAtEdges,
                }),
            }
        );
        var patch = buffer.Edit(
            new (OffsetRange Range, string Text)[]
            {
                (new OffsetRange(6, 6), ">"),
                (new OffsetRange(11, 11), "<"),
            }
        );
        set.ApplyPatch(patch);
        Assert.AreEqual(new OffsetRange(6, 13), set.Get(ids[0])!.Range);
        Assert.AreEqual(new OffsetRange(7, 12), set.Get(ids[1])!.Range);
        var found = set.InRange(new OffsetRange(0, 3), null);
        Assert.IsTrue(found.Count == 0);
        Assert.AreEqual(2, set.InRange(new OffsetRange(12, 12), null).Count);
        set.Delta(null, [ids[0]], []);
        Assert.AreEqual(1, set.Count);
    }

    [TestMethod]
    public void OwnerFiltering()
    {
        var set = new DecorationSet();
        var editor = new object();
        set.Delta(editor, [], new (OffsetRange Range, DecorationOptions Options)[]
        {
            (new OffsetRange(0, 1), new DecorationOptions()),
        });
        set.Delta(null, [], new (OffsetRange Range, DecorationOptions Options)[]
        {
            (new OffsetRange(0, 1), new DecorationOptions()),
        });
        Assert.AreEqual(2, set.InRange(new OffsetRange(0, 1), editor).Count);
        Assert.AreEqual(1, set.InRange(new OffsetRange(0, 1), null).Count);
    }
}
