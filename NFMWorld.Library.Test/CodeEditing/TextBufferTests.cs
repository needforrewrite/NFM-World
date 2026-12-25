namespace NFMWorld.Library.Test.CodeEditing;

using NFMWorld.Reactor.CodeEditing;

[TestClass]
public class TextBufferTests
{
    private static OffsetRange R(int start, int end) => new(start, end);
    private static Edit E(int oldStart, int oldEnd, int newStart, int newEnd) => new(R(oldStart, oldEnd), R(newStart, newEnd));
    private static string Str(TextBuffer buffer) => buffer.Rope.ToString();

    [TestMethod]
    public void CrlfRoundTrip()
    {
        const string text = "\uFEFFone\r\ntwo\r\nthree";
        var buffer = new TextBuffer(text);
        Assert.AreEqual(LineEnding.Crlf, buffer.LineEnding);
        Assert.IsTrue(buffer.HasBom);
        Assert.AreEqual("one\ntwo\nthree", Str(buffer));
        Assert.AreEqual("one\r\ntwo\r\nthree", buffer.Text());
        Assert.AreEqual(text, buffer.FileText());
    }

    [TestMethod]
    public void EditsNormalizeAndMerge()
    {
        var buffer = new TextBuffer("hello world");
        var patch = buffer.Edit([(R(6, 11), "there\r\nfriend"), (R(0, 5), "HELLO"), (R(5, 6), "_")]);
        Assert.AreEqual("HELLO_there\nfriend", Str(buffer));
        CollectionAssert.AreEqual(new[] { E(0, 11, 0, 18) }, patch.Edits.ToArray());
        Assert.ThrowsExactly<OverlappingRangesException>(() => buffer.Edit([(R(0, 3), "a"), (R(2, 4), "b")]));
        Assert.AreEqual("HELLO_there\nfriend", Str(buffer));
    }

    [TestMethod]
    public void AnchorsFollowEdits()
    {
        var buffer = new TextBuffer("abcdef");
        var left = buffer.AnchorBefore(3);
        var right = buffer.AnchorAfter(3);
        var inside = buffer.AnchorBefore(4);
        buffer.Edit([(R(3, 3), "XY")]);
        Assert.AreEqual(3, buffer.Resolve(left));
        Assert.AreEqual(5, buffer.Resolve(right));
        buffer.Edit([(R(5, 7), "")]); // deletes "de"
        Assert.AreEqual(5, buffer.Resolve(inside));
        buffer.Edit([(R(0, 0), ">>")]);
        Assert.AreEqual(5, buffer.Resolve(left));
        Assert.AreEqual(buffer.Length, buffer.Resolve(Anchor.Max));
        Assert.AreEqual(0, buffer.Resolve(Anchor.Min));
        var refreshed = buffer.Refresh(right);
        Assert.AreEqual(buffer.Resolve(right), buffer.Resolve(refreshed));
    }

    [TestMethod]
    public void RangeStickiness()
    {
        var buffer = new TextBuffer("[abc]");
        var grows = buffer.AnchorRange(R(1, 4), Stickiness.AlwaysGrowsWhenTypingAtEdges);
        var never = buffer.AnchorRange(R(1, 4), Stickiness.NeverGrowsWhenTypingAtEdges);
        buffer.Edit([(R(1, 1), "<"), (R(4, 4), ">")]);
        Assert.AreEqual(R(1, 6), buffer.ResolveRange(grows));
        Assert.AreEqual(R(2, 5), buffer.ResolveRange(never));
    }

    [TestMethod]
    public void GroupedTypingUndoesTogether()
    {
        var buffer = new TextBuffer();
        string[] typed = ["a", "b", "c"];
        for (var i = 0; i < typed.Length; i++)
            buffer.EditGrouped([(R(i, i), typed[i])], 1);
        buffer.PushStackElement();
        buffer.EditGrouped([(R(3, 3), "d")], 1);
        buffer.Edit([(R(0, 0), ">")]);
        Assert.AreEqual(">abcd", Str(buffer));
        Assert.IsNotNull(buffer.Undo());
        Assert.AreEqual("abcd", Str(buffer));
        buffer.Undo();
        Assert.AreEqual("abc", Str(buffer));
        var outcome = buffer.Undo()!;
        Assert.AreEqual("", Str(buffer));
        CollectionAssert.AreEqual(new[] { E(0, 3, 0, 0) }, outcome.Patch.Edits.ToArray());
        Assert.IsFalse(buffer.CanUndo);
        buffer.Redo();
        Assert.AreEqual("abc", Str(buffer));
        buffer.Redo();
        buffer.Redo();
        Assert.AreEqual(">abcd", Str(buffer));
        Assert.IsFalse(buffer.CanRedo);
    }

    [TestMethod]
    public void TransactionsAndMetadata()
    {
        var buffer = new TextBuffer("x");
        buffer.StartTransaction("before");
        buffer.Edit([(R(0, 0), "1")]);
        buffer.StartTransaction();
        buffer.Edit([(R(2, 2), "2")]);
        Assert.IsNull(buffer.EndTransaction());
        Assert.IsNotNull(buffer.EndTransaction("after"));
        Assert.AreEqual("1x2", Str(buffer));
        var undo = buffer.Undo()!;
        Assert.AreEqual("x", Str(buffer));
        Assert.AreEqual("before", undo.Metadata);
        var redo = buffer.Redo()!;
        Assert.AreEqual("after", redo.Metadata);
        // A new edit clears the redo stack.
        buffer.Undo();
        buffer.Edit([(R(0, 0), "z")]);
        Assert.IsFalse(buffer.CanRedo);
    }

    private static string RandomText(Random random, string alphabet, int max) =>
        string.Concat(Enumerable.Range(0, random.Next(max + 1)).Select(_ => alphabet[random.Next(alphabet.Length)]));

    // Rebuilds the new text from the old one plus the patch.
    private static string Apply(string old, string @new, Patch patch)
    {
        var result = new System.Text.StringBuilder();
        var previous = 0;

        foreach (var edit in patch.Edits)
        {
            result.Append(old, previous, edit.Old.Start - previous);
            result.Append(@new, edit.New.Start, edit.NewLength);
            previous = edit.Old.End;
        }

        return result.Append(old, previous, old.Length - previous).ToString();
    }

    [TestMethod]
    public void UndoRedoAndEditsSince()
    {
        var random = new Random(7);

        for (var run = 0; run < 300; run++)
        {
            var text = RandomText(random, "abc\n", 20);
            var buffer = new TextBuffer(text);
            var ops = random.Next(1, 12);

            for (var op = 0; op < ops; op++)
            {
                var a = random.Next(buffer.Length + 1);
                var b = random.Next(buffer.Length + 1);
                var range = R(Math.Min(a, b), Math.Max(a, b));
                var insert = RandomText(random, "xyz\n", 3);
                var before = Str(buffer);
                var patch = random.Next(2) == 0
                    ? buffer.EditGrouped([(range, insert)], 7)
                    : buffer.Edit([(range, insert)]);
                Assert.AreEqual(Str(buffer), Apply(before, Str(buffer), patch));
            }

            var final = Str(buffer);
            Assert.AreEqual(final, Apply(text, final, buffer.EditsSince(0)));

            while (buffer.Undo() is not null)
            {
            }

            Assert.AreEqual(text, Str(buffer));

            while (buffer.Redo() is not null)
            {
            }

            Assert.AreEqual(final, Str(buffer));
        }
    }

    [TestMethod]
    public void PatchTransformsOffsets()
    {
        // "abcdef" -> replace 2..4 with "XYZ", insert "!" at 5.
        var patch = new Patch([E(2, 4, 2, 5), E(5, 5, 6, 7)]);
        Assert.AreEqual(1, patch.TransformOffset(1, Bias.Left));
        Assert.AreEqual(2, patch.TransformOffset(2, Bias.Left));
        Assert.AreEqual(5, patch.TransformOffset(2, Bias.Right));
        Assert.AreEqual(2, patch.TransformOffset(3, Bias.Left));
        Assert.AreEqual(5, patch.TransformOffset(4, Bias.Left));
        Assert.AreEqual(6, patch.TransformOffset(5, Bias.Left));
        Assert.AreEqual(7, patch.TransformOffset(5, Bias.Right));
        Assert.AreEqual(8, patch.TransformOffset(6, Bias.Left));
    }

    // Disjoint, non-adjacent random edits of the text.
    private static (string Text, Patch Patch) RandomEdit(Random random, string text)
    {
        var points = Enumerable.Range(0, random.Next(6))
            .Select(_ =>
                {
                    var a = random.Next(text.Length + 1);
                    var b = random.Next(text.Length + 1);

                    return (Start: Math.Min(a, b), End: Math.Max(a, b), Insert: RandomText(random, "qrstuvw", 4));
                }
            )
            .OrderBy(p => p.Start).ThenBy(p => p.End).ToList();

        var result = new System.Text.StringBuilder();
        var edits = new List<Edit>();
        int floor = 0, previous = 0;

        foreach (var (start, end, insert) in points)
        {
            if (start < floor || (start == end && insert.Length == 0))
                continue;
            result.Append(text, previous, start - previous);
            var newStart = result.Length;
            result.Append(insert);
            edits.Add(E(start, end, newStart, result.Length));
            previous = end;
            floor = end + 1;
        }

        result.Append(text, previous, text.Length - previous);

        return (result.ToString(), new Patch(edits));
    }

    [TestMethod]
    public void ComposeMatchesSequentialApplication()
    {
        var random = new Random(11);

        for (var run = 0; run < 2000; run++)
        {
            var text = RandomText(random, "abcdefg", 30);
            var (v1, a) = RandomEdit(random, text);
            var (v2, b) = RandomEdit(random, v1);
            var composed = a.Compose(b);
            Assert.AreEqual(v2, Apply(text, v2, composed));
            Assert.AreEqual(text, Apply(v2, text, composed.Invert()));

            for (var i = 1; i < composed.Edits.Count; i++)
            {
                Assert.IsTrue(composed.Edits[i - 1].Old.End < composed.Edits[i].Old.Start, composed.ToString());
                Assert.IsTrue(composed.Edits[i - 1].New.End < composed.Edits[i].New.Start, composed.ToString());
            }

            // Offsets outside every edit map the same way either path.
            for (var offset = 0; offset <= text.Length; offset++)
            {
                if (composed.Edits.All(e => offset < e.Old.Start || offset > e.Old.End))
                {
                    Assert.AreEqual(
                        b.TransformOffset(a.TransformOffset(offset, Bias.Left), Bias.Left),
                        composed.TransformOffset(offset, Bias.Left)
                    );
                }
            }
        }
    }

    [TestMethod]
    [DataRow("abc", LineEnding.Crlf, LineEnding.Crlf)]
    [DataRow("a\nb", LineEnding.Crlf, LineEnding.Lf)]
    [DataRow("a\r\nb", LineEnding.Lf, LineEnding.Crlf)]
    [DataRow("a\r\nb\nc\nd", LineEnding.Lf, LineEnding.Lf)]
    [DataRow("a\r\nb\r\nc\nd", LineEnding.Lf, LineEnding.Crlf)]
    [DataRow("a\rb", LineEnding.Lf, LineEnding.Crlf)]
    public void DetectsLineEndingLikeMonaco(string text, LineEnding fallback, LineEnding expected) =>
        Assert.AreEqual(expected, LineEndings.Detect(text, fallback));

    [TestMethod]
    public void NormalizesLineEndings()
    {
        Assert.AreEqual("a\nb\nc\n", LineEndings.Normalize("a\r\nb\rc\n"));
        const string plain = "plain\n";
        Assert.AreSame(plain, LineEndings.Normalize(plain));
    }

    [TestMethod]
    public void PositionExtentArithmetic()
    {
        Assert.AreEqual(new TextPosition(1, 7), new TextPosition(1, 4) + new TextPosition(0, 3));
        Assert.AreEqual(new TextPosition(3, 3), new TextPosition(1, 4) + new TextPosition(2, 3));
        Assert.AreEqual(new TextPosition(2, 3), new TextPosition(3, 3) - new TextPosition(1, 4));
        Assert.AreEqual(new TextPosition(0, 3), new TextPosition(1, 7) - new TextPosition(1, 4));
    }
}
