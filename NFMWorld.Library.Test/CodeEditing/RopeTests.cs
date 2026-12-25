namespace NFMWorld.Library.Test.CodeEditing;

using NFMWorld.Reactor.CodeEditing;

[TestClass]
public class RopeTests
{
    private static OffsetRange R(int start, int end) => new(start, end);
    private static TextPosition P(int row, int column) => new(row, column);

    private static string RandomText(Random random)
    {
        string[] parts = ["a", "\n", "é", "𝄞", "日本", " ", "word "];
        var text = new System.Text.StringBuilder();
        var count = random.Next(10) == 0 ? random.Next(3000) : random.Next(12);
        for (var i = 0; i < count; i++)
            text.Append(parts[random.Next(parts.Length)]);

        return text.ToString();
    }

    private static bool Splits(string text, int offset) =>
        offset > 0 && offset < text.Length && char.IsLowSurrogate(text[offset]) && char.IsHighSurrogate(text[offset - 1]);

    private static TextPosition ReferencePosition(string text, int offset)
    {
        if (Splits(text, offset))
            offset--;
        var head = text.AsSpan(0, offset);

        return P(head.Count('\n'), offset - head.LastIndexOf('\n') - 1);
    }

    [TestMethod]
    public void EmptyRope()
    {
        var rope = new Rope();
        Assert.AreEqual(0, rope.Length);
        Assert.AreEqual(1, rope.LineCount);
        Assert.AreEqual("", rope.Line(0));
        Assert.AreEqual(TextPosition.Zero, rope.MaxPosition);
        Assert.AreEqual("", rope.Slice(R(0, 10)).ToString());
    }

    [TestMethod]
    public void LinesAndPositions()
    {
        var rope = new Rope("abc\n\ndéf\n𝄞x");
        Assert.AreEqual(4, rope.LineCount);
        Assert.AreEqual("déf", rope.Line(2));
        Assert.AreEqual(3, rope.LineLength(2));
        Assert.AreEqual(3, rope.LineLength(3));
        Assert.AreEqual(8, rope.PositionToOffset(P(2, 99)));
        Assert.AreEqual(P(2, 3), rope.OffsetToPosition(8));
        Assert.AreEqual(11, rope.PositionToOffset(P(3, 2)));
        // Middle of the surrogate pair clips left, or right with Bias.Right.
        Assert.AreEqual(P(3, 0), rope.ClipPosition(P(3, 1), Bias.Left));
        Assert.AreEqual(P(3, 2), rope.ClipPosition(P(3, 1), Bias.Right));
        Assert.AreEqual(9, rope.ClipOffset(10, Bias.Left));
        Assert.AreEqual(11, rope.ClipOffset(10, Bias.Right));
    }

    [TestMethod]
    public void LongestRow()
    {
        var rope = new Rope($"a\n{new string('x', 3000)}\nbb");
        Assert.AreEqual(1, rope.LongestRow);
        Assert.AreEqual(3000, rope.LongestRowLength);
    }

    [TestMethod]
    public void LeavesKeepSurrogatePairsWhole()
    {
        var rope = new Rope(new string('a', 1023) + "😀" + new string('b', 1023));
        var joined = new Rope(new string('a', 1024) + "\uD83D").Append("\uDE00" + new string('b', 1024));

        foreach (var candidate in new[] { rope, joined })
        {
            foreach (var chunk in candidate.Chunks())
                Assert.IsFalse(char.IsHighSurrogate(chunk.Span[^1]));
        }
    }

    [TestMethod]
    public void RandomEditsMatchString()
    {
        var random = new Random(1234);
        var reference = RandomText(random);
        var rope = new Rope(reference);

        for (var step = 0; step < 2000; step++)
        {
            var start = random.Next(reference.Length + 1);
            // Mostly small deletions, so the document grows past many leaves.
            var span = random.Next(50) == 0 ? reference.Length : 20;
            var end = Math.Min(reference.Length, start + random.Next(span + 1));
            if (Splits(reference, start))
                start--;
            if (Splits(reference, end))
                end++;
            var insert = RandomText(random);
            rope = rope.Replace(R(start, end), insert);
            reference = string.Concat(reference.AsSpan(0, start), insert, reference.AsSpan(end));

            Assert.AreEqual(reference, rope.ToString(), $"step {step}");
            Assert.AreEqual(reference.AsSpan().Count('\n') + 1, rope.LineCount);
            Assert.AreEqual(TextSummary.Of(reference), rope.Summary);
            var (height, valid) = rope.CheckTree();
            Assert.IsTrue(valid && height <= 24, $"step {step}: height {height}");

            var offset = random.Next(reference.Length + 1);
            var clipped = Splits(reference, offset) ? offset - 1 : offset;
            var position = ReferencePosition(reference, offset);
            Assert.AreEqual(position, rope.OffsetToPosition(offset));
            Assert.AreEqual(clipped, rope.PositionToOffset(position));

            var other = random.Next(offset, reference.Length + 1);
            var expected = reference[offset..other];
            Assert.AreEqual(expected, rope.Slice(R(offset, other)).ToString());
            Assert.AreEqual(expected, rope.TextForRange(R(offset, other)));
            Assert.AreEqual(TextSummary.Of(expected), rope.TextSummaryForRange(R(offset, other)));

            if (step % 100 != 0)
                continue;
            var lines = reference.Split('\n');
            CollectionAssert.AreEqual(lines, rope.Lines().ToArray());
            Assert.AreEqual(string.Concat(reference.Reverse()), string.Concat(rope.ReversedCharsAt(reference.Length)));
            Assert.AreEqual(reference[offset..], string.Concat(rope.CharsAt(offset)));
            Assert.IsTrue(rope.Equals(new Rope(reference)));
        }
    }

    [TestMethod]
    public void ForEachLineMatchesSplit()
    {
        var random = new Random(99);

        for (var run = 0; run < 100; run++)
        {
            var text = string.Join('\n', Enumerable.Range(0, random.Next(1, 30)).Select(_ => new string('z', random.Next(300))));
            var rope = new Rope(text);
            var firstRow = Math.Min(random.Next(50), rope.MaxPosition.Row);
            var stopAfter = random.Next(60);
            var start = rope.PositionToOffset(P(firstRow, 0));
            var expected = new List<(int, string)>();
            var offset = 0;

            foreach (var line in text.Split('\n'))
            {
                if (offset >= start)
                    expected.Add((offset, line));
                offset += line.Length + 1;
            }

            var actual = new List<(int, string)>();
            rope.ForEachLine(
                R(start, rope.Length),
                (lineStart, line) =>
                {
                    actual.Add((lineStart, line));

                    return actual.Count <= stopAfter;
                }
            );
            CollectionAssert.AreEqual(expected.Take(stopAfter + 1).ToArray(), actual);
        }
    }

    // Monaco's validatePosition, validateRange and modifyPosition tests; Monaco is one-based.

    private static TextPosition FromMonaco(int line, int column) =>
        line < 1 ? TextPosition.Zero : P(line - 1, Math.Max(column, 1) - 1);

    private static (int, int) ToMonaco(TextPosition position) => (position.Row + 1, position.Column + 1);

    private static void Validates(string text, int line, int column, int expectedLine, int expectedColumn) =>
        Assert.AreEqual(
            (expectedLine, expectedColumn),
            ToMonaco(new Rope(text).ClipPosition(FromMonaco(line, column), Bias.Left))
        );

    [TestMethod]
    [DataRow(0, 0, 1, 1)]
    [DataRow(0, 1, 1, 1)]
    [DataRow(1, 1, 1, 1)]
    [DataRow(1, 2, 1, 2)]
    [DataRow(1, 30, 1, 9)]
    [DataRow(2, 0, 2, 1)]
    [DataRow(2, 1, 2, 1)]
    [DataRow(2, 2, 2, 2)]
    [DataRow(2, 30, 2, 9)]
    [DataRow(3, 0, 2, 9)]
    [DataRow(3, 1, 2, 9)]
    [DataRow(3, 30, 2, 9)]
    [DataRow(30, 30, 2, 9)]
    [DataRow(int.MaxValue, int.MaxValue, 2, 9)]
    public void ValidatePositionBasic(int line, int column, int expectedLine, int expectedColumn) =>
        Validates("line one\nline two", line, column, expectedLine, expectedColumn);

    [TestMethod]
    [DataRow(0, 0, 1, 1)]
    [DataRow(0, 1, 1, 1)]
    [DataRow(0, 7, 1, 1)]
    [DataRow(1, 1, 1, 1)]
    [DataRow(1, 2, 1, 2)]
    [DataRow(1, 3, 1, 2)]
    [DataRow(1, 4, 1, 4)]
    [DataRow(1, 5, 1, 5)]
    [DataRow(1, 30, 1, 5)]
    [DataRow(2, 0, 1, 5)]
    [DataRow(2, 1, 1, 5)]
    [DataRow(2, 2, 1, 5)]
    [DataRow(2, 30, 1, 5)]
    [DataRow(int.MaxValue, int.MaxValue, 1, 5)]
    public void ValidatePositionAroundSurrogatePairs1(int line, int column, int expectedLine, int expectedColumn) =>
        Validates("a📚b", line, column, expectedLine, expectedColumn);

    [TestMethod]
    [DataRow(1, 1, 1, 1)]
    [DataRow(1, 2, 1, 2)]
    [DataRow(1, 3, 1, 2)]
    [DataRow(1, 4, 1, 4)]
    [DataRow(1, 5, 1, 4)]
    [DataRow(1, 6, 1, 6)]
    [DataRow(1, 7, 1, 7)]
    public void ValidatePositionAroundSurrogatePairs2(int line, int column, int expectedLine, int expectedColumn) =>
        Validates("a📚📚b", line, column, expectedLine, expectedColumn);

    [TestMethod]
    [DataRow(0, 0, 0, 1, 1, 1, 1, 1)]
    [DataRow(0, 0, 0, 7, 1, 1, 1, 1)]
    [DataRow(1, 1, 1, 1, 1, 1, 1, 1)]
    [DataRow(1, 1, 1, 2, 1, 1, 1, 2)]
    [DataRow(1, 1, 1, 3, 1, 1, 1, 4)]
    [DataRow(1, 1, 1, 4, 1, 1, 1, 4)]
    [DataRow(1, 1, 1, 5, 1, 1, 1, 5)]
    [DataRow(1, 2, 1, 2, 1, 2, 1, 2)]
    [DataRow(1, 2, 1, 3, 1, 2, 1, 4)]
    [DataRow(1, 2, 1, 4, 1, 2, 1, 4)]
    [DataRow(1, 2, 1, 5, 1, 2, 1, 5)]
    [DataRow(1, 3, 1, 3, 1, 2, 1, 2)]
    [DataRow(1, 3, 1, 4, 1, 2, 1, 4)]
    [DataRow(1, 3, 1, 5, 1, 2, 1, 5)]
    [DataRow(1, 4, 1, 4, 1, 4, 1, 4)]
    [DataRow(1, 4, 1, 5, 1, 4, 1, 5)]
    [DataRow(1, 5, 1, 5, 1, 5, 1, 5)]
    public void ValidateRangeAroundSurrogatePairs1(int sl, int sc, int el, int ec, int xsl, int xsc, int xel, int xec) =>
        ValidatesRange("a📚b", new(FromMonaco(sl, sc), FromMonaco(el, ec)), (xsl, xsc), (xel, xec));

    [TestMethod]
    [DataRow(0, 0, 0, 1, 1, 1, 1, 1)]
    [DataRow(0, 0, 0, 7, 1, 1, 1, 1)]
    [DataRow(1, 1, 1, 1, 1, 1, 1, 1)]
    [DataRow(1, 1, 1, 2, 1, 1, 1, 2)]
    [DataRow(1, 1, 1, 3, 1, 1, 1, 4)]
    [DataRow(1, 1, 1, 4, 1, 1, 1, 4)]
    [DataRow(1, 1, 1, 5, 1, 1, 1, 6)]
    [DataRow(1, 1, 1, 6, 1, 1, 1, 6)]
    [DataRow(1, 1, 1, 7, 1, 1, 1, 7)]
    [DataRow(1, 2, 1, 2, 1, 2, 1, 2)]
    [DataRow(1, 2, 1, 3, 1, 2, 1, 4)]
    [DataRow(1, 2, 1, 4, 1, 2, 1, 4)]
    [DataRow(1, 2, 1, 5, 1, 2, 1, 6)]
    [DataRow(1, 2, 1, 6, 1, 2, 1, 6)]
    [DataRow(1, 2, 1, 7, 1, 2, 1, 7)]
    [DataRow(1, 3, 1, 3, 1, 2, 1, 2)]
    [DataRow(1, 3, 1, 4, 1, 2, 1, 4)]
    [DataRow(1, 3, 1, 5, 1, 2, 1, 6)]
    [DataRow(1, 3, 1, 6, 1, 2, 1, 6)]
    [DataRow(1, 3, 1, 7, 1, 2, 1, 7)]
    [DataRow(1, 4, 1, 4, 1, 4, 1, 4)]
    [DataRow(1, 4, 1, 5, 1, 4, 1, 6)]
    [DataRow(1, 4, 1, 6, 1, 4, 1, 6)]
    [DataRow(1, 4, 1, 7, 1, 4, 1, 7)]
    [DataRow(1, 5, 1, 5, 1, 4, 1, 4)]
    [DataRow(1, 5, 1, 6, 1, 4, 1, 6)]
    [DataRow(1, 5, 1, 7, 1, 4, 1, 7)]
    [DataRow(1, 6, 1, 6, 1, 6, 1, 6)]
    [DataRow(1, 6, 1, 7, 1, 6, 1, 7)]
    [DataRow(1, 7, 1, 7, 1, 7, 1, 7)]
    public void ValidateRangeAroundSurrogatePairs2(int sl, int sc, int el, int ec, int xsl, int xsc, int xel, int xec) =>
        ValidatesRange("a📚📚b", new(FromMonaco(sl, sc), FromMonaco(el, ec)), (xsl, xsc), (xel, xec));

    private static void ValidatesRange(string text, TextRange range, (int, int) start, (int, int) end)
    {
        var clipped = new Rope(text).ClipRange(range);
        Assert.AreEqual(start, ToMonaco(clipped.Start));
        Assert.AreEqual(end, ToMonaco(clipped.End));
    }

    [TestMethod]
    [DataRow(1, 1, 0, 1, 1)]
    [DataRow(0, 0, 0, 1, 1)]
    [DataRow(30, 1, 0, 2, 9)]
    [DataRow(1, 1, 17, 2, 9)]
    [DataRow(1, 1, 1, 1, 2)]
    [DataRow(1, 1, 3, 1, 4)]
    [DataRow(1, 2, 10, 2, 3)]
    [DataRow(1, 5, 13, 2, 9)]
    [DataRow(1, 2, 16, 2, 9)]
    [DataRow(2, 9, -17, 1, 1)]
    [DataRow(1, 2, -1, 1, 1)]
    [DataRow(1, 4, -3, 1, 1)]
    [DataRow(2, 3, -10, 1, 2)]
    [DataRow(2, 9, -13, 1, 5)]
    [DataRow(2, 9, -16, 1, 2)]
    [DataRow(1, 2, 17, 2, 9)]
    [DataRow(1, 2, 100, 2, 9)]
    [DataRow(1, 2, -2, 1, 1)]
    [DataRow(1, 2, -100, 1, 1)]
    [DataRow(2, 2, -100, 1, 1)]
    [DataRow(2, 9, -18, 1, 1)]
    public void ModifyPosition(int line, int column, int delta, int expectedLine, int expectedColumn)
    {
        var rope = new Rope("line one\nline two");
        var start = rope.ClipPosition(FromMonaco(line, column), Bias.Left);
        var offset = Math.Clamp(rope.PositionToOffset(start) + delta, 0, rope.Length);
        Assert.AreEqual((expectedLine, expectedColumn), ToMonaco(rope.OffsetToPosition(offset)));
    }

    // Monaco's piece tree insert/delete sequences, checked against a string after every step.

    private static (int Offset, int Delete, string Insert) Ins(int offset, string text) => (offset, 0, text);
    private static (int Offset, int Delete, string Insert) Del(int offset, int length) => (offset, length, "");

    private static readonly (string Name, string Initial, (int Offset, int Delete, string Insert)[] Ops)[] PieceTreeCases =
    [
        ("basic insert/delete", "This is a document with some text.", [Ins(34, "This is some more text to insert at offset 34."),
            Del(42, 5)]),
        ("more inserts", "", [Ins(0, "AAA"), Ins(0, "BBB"), Ins(6, "CCC"), Ins(5, "DDD")]),
        ("more deletes", "012345678", [Del(8, 1), Del(0, 1), Del(5, 1), Del(5, 1), Del(0, 5)]),
        ("random test 1", "", [Ins(0, "ceLPHmFzvCtFeHkCBej "), Ins(8, "gDCEfNYiBUNkSwtvB K "), Ins(38, "cyNcHxjNPPoehBJldLS "),
            Ins(59, "ejMx\nOTgWlbpeDExjOk ")]),
        ("random test 2", "", [Ins(0, "VgPG "), Ins(2, "DdWF "), Ins(0, "hUJc "), Ins(8, "lQEq "), Ins(10, "Gbtp ")]),
        ("random test 3", "", [Ins(0, "gYSz"), Ins(1, "mDQe"), Ins(1, "DTMQ"), Ins(2, "GGZB"), Ins(12, "wXpq")]),
        ("random delete 1", "", [Ins(0, "vfb"), Ins(0, "zRq"), Del(5, 1), Ins(1, "UNw"), Del(4, 3), Del(1, 4), Del(0, 1)]),
        ("random delete 2", "", [Ins(0, "IDT"), Ins(3, "wwA"), Ins(3, "Gnr"), Del(6, 3), Ins(4, "eHp"), Ins(1, "UAi"), Ins(
            2,
            "FrR"
        ), Del(6, 7), Del(3, 5)]),
        ("random delete 3", "", [Ins(0, "PqM"), Del(1, 2), Ins(1, "zLc"), Ins(0, "MEX"), Ins(0, "jZh"), Ins(8, "GwQ"), Del(5, 6),
            Ins(4, "ktw"), Ins(5, "GVu"), Ins(9, "jdm"), Ins(15, "na\n"), Del(5, 8), Del(3, 4)]),
        ("random insert/delete \\\\r bug 1", "a", [Del(0, 1), Ins(0, "\r\r\n\n"), Del(3, 1), Ins(2, "\n\n\ra"), Del(4, 3), Ins(
            2,
            "\na\r\r"
        ), Ins(6, "\ra\n\n"), Ins(0, "aa\n\n"), Ins(5, "\n\na\r")]),
        ("random insert/delete \\\\r bug 2", "a", [Ins(1, "\naa\r"), Del(0, 4), Ins(1, "\r\r\na"), Ins(2, "\n\r\ra"), Del(4, 1),
            Ins(8, "\r\n\r\r"), Ins(7, "\n\n\na"), Ins(13, "a\n\na"), Del(17, 3), Ins(2, "a\ra\n")]),
        ("random insert/delete \\\\r bug 3", "a", [Ins(0, "\r\na\r"), Del(2, 3), Ins(2, "a\r\n\r"), Del(4, 2), Ins(4, "a\n\r\n"),
            Ins(1, "aa\n\r"), Ins(7, "\na\r\n"), Ins(5, "\n\na\r"), Ins(10, "\r\r\n\r"), Del(21, 3)]),
        ("random insert/delete \\\\r bug 4s", "a", [Del(0, 1), Ins(0, "\naaa"), Ins(2, "\n\naa"), Del(1, 4), Del(3, 1), Del(1, 2),
            Del(0, 1), Ins(0, "a\n\n\r"), Ins(2, "aa\r\n"), Ins(3, "a\naa")]),
        ("random insert/delete \\\\r bug 5", "", [Ins(0, "\n\n\n\r"), Ins(1, "\n\n\n\r"), Ins(2, "\n\r\r\r"), Ins(8, "\n\r\n\r"),
            Del(5, 2), Ins(4, "\n\r\r\r"), Ins(8, "\n\n\n\r"), Del(0, 7), Ins(1, "\r\n\r\r"), Ins(15, "\n\r\r\r")]),
        ("append", "a\nb\nc\nde", [Ins(8, "fh\ni\njk")]),
        ("insert", "a\nb\nc\nde", [Ins(7, "fh\ni\njk")]),
        ("delete", "a\nb\nc\ndefh\ni\njk", [Del(7, 2)]),
        ("add+delete 1", "a\nb\nc\nde", [Ins(8, "fh\ni\njk"), Del(7, 2)]),
        ("insert random bug 1: prefixSumComputer.removeValues(start, cnt) cnt is 1 based.", "", [Ins(
            0,
            " ZX \n Z\nZ\n YZ\nY\nZXX "
        ), Ins(14, "X ZZ\nYZZYZXXY Y XY\n ")]),
        ("insert random bug 2: prefixSumComputer initialize does not do deep copy of UInt32Array.", "", [Ins(
            0,
            "ZYZ\nYY XY\nX \nZ Y \nZ "
        ), Ins(3, "XXY \n\nY Y YYY  ZYXY ")]),
        ("delete random bug 1: I forgot to update the lineFeedCnt when deletion is on one single piece.", "", [Ins(
            0,
            "ba\na\nca\nba\ncbab\ncaa "
        ), Ins(13, "cca\naabb\ncac\nccc\nab "), Del(5, 8), Del(30, 2), Ins(24, "cbbacccbac\nbaaab\n\nc "), Del(29, 3), Del(23, 9),
            Del(21, 5), Del(30, 3), Ins(3, "cb\nac\nc\n\nacc\nbb\nb\nc "), Del(19, 5), Ins(18, "\nbb\n\nacbc\ncbb\nc\nbb\n "),
            Ins(65, "cbccbac\nbc\n\nccabba\n "), Ins(77, "a\ncacb\n\nac\n\n\n\n\nabab "), Del(30, 9), Ins(
                45,
                "b\n\nc\nba\n\nbbbba\n\naa\n "
            ), Ins(82, "ab\nbb\ncabacab\ncbc\na "), Del(123, 9), Del(71, 2), Ins(33, "acaa\nacb\n\naa\n\nc\n\n\n\n ")]),
        ("delete random bug rb tree 1", "", [Ins(0, "YXXZ\n\nYY\n"), Del(0, 5), Ins(0, "ZXYY\nX\nZ\n"), Ins(10, "\nXY\nYXYXY")]),
        ("delete random bug rb tree 2", "", [Ins(0, "YXXZ\n\nYY\n"), Ins(0, "ZXYY\nX\nZ\n"), Ins(10, "\nXY\nYXYXY"), Ins(
            8,
            "YZXY\nZ\nYX"
        ), Ins(12, "XX\nXXYXYZ"), Del(0, 4)]),
        ("delete random bug rb tree 3", "", [Ins(0, "YXXZ\n\nYY\n"), Del(7, 2), Del(6, 1), Del(0, 5), Ins(0, "ZXYY\nX\nZ\n"),
            Ins(10, "\nXY\nYXYXY"), Ins(8, "YZXY\nZ\nYX"), Ins(12, "XX\nXXYXYZ"), Del(0, 4), Del(30, 3)]),
        ("random tests bug 1", "", [Ins(0, "huuyYzUfKOENwGgZLqn "), Del(18, 2), Del(3, 1), Del(12, 4), Ins(
            3,
            "hMbnVEdTSdhLlPevXKF "
        ), Del(22, 8), Ins(4, "S umSnYrqOmOAV\nEbZJ ")]),
        ("getContentInRange", "a\nb\nc\nde", [Ins(8, "fh\ni\njk"), Del(7, 2)]),
        ("random test value in range", "", [Ins(0, "ZXXY"), Ins(1, "XZZY"), Ins(5, "\nX\n\n"), Ins(3, "\nXX\n"), Ins(
            12,
            "YYYX"
        )]),
        ("random test value in range exception", "", [Ins(0, "XZ\nZ"), Del(0, 3), Del(0, 1), Ins(0, "ZYX\n"), Del(0, 4)]),
        ("random tests bug 1", "", [Ins(0, "huuyYzUfKOENwGgZLqn "), Del(18, 2), Del(3, 1), Del(12, 4), Ins(
            3,
            "hMbnVEdTSdhLlPevXKF "
        ), Del(22, 8), Ins(4, "S umSnYrqOmOAV\nEbZJ ")]),
        ("random tests bug 2", "", [Ins(0, "xfouRDZwdAHjVXJAMV\n "), Ins(16, "dBGndxpFZBEAIKykYYx "), Del(7, 6), Del(9, 7),
            Del(17, 6), Del(0, 4), Ins(9, "qvEFXCNvVkWgvykahYt "), Del(4, 6), Ins(11, "OcSChUYT\nzPEBOpsGmR "), Ins(
                15,
                "KJCozaXTvkE\nxnqAeTz "
            )]),
        ("get line content", "1", [Ins(1, "2")]),
        ("get line content after inserts/deletes", "a\nb\nc\nde", [Ins(8, "fh\ni\njk"), Del(7, 2)]),
        ("random 1", "", [Ins(0, "J eNnDzQpnlWyjmUu\ny "), Ins(0, "QPEeRAQmRwlJqtZSWhQ "), Del(5, 1)]),
        ("random 2", "", [Ins(0, "DZoQ tglPCRHMltejRI "), Ins(10, "JRXiyYqJ qqdcmbfkKX "), Del(16, 3), Del(25, 1), Ins(
            18,
            "vH\nNlvfqQJPm\nSFkhMc "
        )]),
        ("delete CR in CRLF 1", "", [Ins(0, "a\r\nb"), Del(0, 2)]),
        ("delete CR in CRLF 2", "", [Ins(0, "a\r\nb"), Del(2, 2)]),
        ("random bug 1", "", [Ins(0, "\n\n\r\r"), Ins(1, "\r\n\r\n"), Del(5, 3), Del(2, 3)]),
        ("random bug 2", "", [Ins(0, "\n\r\n\r"), Ins(2, "\n\r\r\r"), Del(4, 1)]),
        ("random bug 3", "", [Ins(0, "\n\n\n\r"), Del(2, 2), Del(0, 2), Ins(0, "\r\r\r\r"), Ins(2, "\r\n\r\r"), Ins(
            3,
            "\r\r\r\n"
        )]),
        ("random bug 4", "", [Ins(0, "\n\n\n\n"), Del(3, 1), Ins(1, "\r\r\r\r"), Ins(6, "\r\n\n\r"), Del(5, 3)]),
        ("random bug 5", "", [Ins(0, "\n\n\n\n"), Del(3, 1), Ins(0, "\n\r\r\n"), Ins(4, "\n\r\r\n"), Del(4, 3), Ins(
            5,
            "\r\r\n\r"
        ), Ins(12, "\n\n\n\r"), Ins(5, "\r\r\r\n"), Ins(20, "\n\n\r\n")]),
        ("random bug 6", "", [Ins(0, "\n\r\r\n"), Ins(4, "\r\n\n\r"), Ins(3, "\r\n\n\n"), Del(4, 8), Ins(4, "\r\n\n\r"), Ins(
            0,
            "\r\n\n\r"
        ), Del(4, 0), Del(8, 4)]),
        ("random bug 8", "", [Ins(0, "\r\n\n\r"), Del(1, 0), Ins(3, "\n\n\n\r"), Ins(7, "\n\n\r\n")]),
        ("random bug 7", "", [Ins(0, "\r\r\n\n"), Ins(4, "\r\n\n\r"), Ins(7, "\n\r\r\r"), Ins(11, "\n\n\r\n")]),
        ("random bug 10", "", [Ins(0, "qneW"), Ins(0, "YhIl"), Ins(0, "qdsm"), Del(7, 0), Ins(12, "iiPv"), Ins(9, "V\rSA")]),
        ("random bug 9", "", [Ins(0, "\n\n\n\n"), Ins(3, "\n\r\n\r"), Ins(2, "\n\r\n\n"), Ins(0, "\n\n\r\r"), Ins(3, "\r\r\r\r"),
            Ins(3, "\n\n\r\r")]),
        ("delete CR in CRLF 1", "a\r\nb", [Del(2, 2)]),
        ("delete CR in CRLF 2", "a\r\nb", [Del(0, 2)]),
        ("random bug 1", "\n\n\r\r", [Ins(1, "\r\n\r\n"), Del(5, 3), Del(2, 3)]),
        ("random bug 2", "\n\r\n\r", [Ins(2, "\n\r\r\r"), Del(4, 1)]),
        ("random bug 3", "\n\n\n\r", [Del(2, 2), Del(0, 2), Ins(0, "\r\r\r\r"), Ins(2, "\r\n\r\r"), Ins(3, "\r\r\r\n")]),
        ("random bug 4", "\n\n\n\n", [Del(3, 1), Ins(1, "\r\r\r\r"), Ins(6, "\r\n\n\r"), Del(5, 3)]),
        ("random bug 5", "\n\n\n\n", [Del(3, 1), Ins(0, "\n\r\r\n"), Ins(4, "\n\r\r\n"), Del(4, 3), Ins(5, "\r\r\n\r"), Ins(
            12,
            "\n\n\n\r"
        ), Ins(5, "\r\r\r\n"), Ins(20, "\n\n\r\n")]),
        ("random bug 6", "\n\r\r\n", [Ins(4, "\r\n\n\r"), Ins(3, "\r\n\n\n"), Del(4, 8), Ins(4, "\r\n\n\r"), Ins(0, "\r\n\n\r"),
            Del(4, 0), Del(8, 4)]),
        ("random bug 7", "\r\n\n\r", [Del(1, 0), Ins(3, "\n\n\n\r"), Ins(7, "\n\n\r\n")]),
        ("random bug 8", "\r\r\n\n", [Ins(4, "\r\n\n\r"), Ins(7, "\n\r\r\r"), Ins(11, "\n\n\r\n")]),
        ("random bug 9", "qneW", [Ins(0, "YhIl"), Ins(0, "qdsm"), Del(7, 0), Ins(12, "iiPv"), Ins(9, "V\rSA")]),
        ("random bug 10", "\n\n\n\n", [Ins(3, "\n\r\n\r"), Ins(2, "\n\r\n\n"), Ins(0, "\n\n\r\r"), Ins(3, "\r\r\r\r"), Ins(
            3,
            "\n\n\r\r"
        )]),
        ("random chunk bug 1", "\n\r\r\n\n\n\r\n\r", [Del(0, 2), Ins(1, "\r\r\n\n"), Ins(7, "\r\r\r\r")]),
        ("random chunk bug 2", "\n\r\n\n\n\r\n\r\n\r\r\n\n\n\r\r\n\r\n", [Ins(16, "\r\n\r\r"), Ins(13, "\n\n\r\r"), Ins(
            19,
            "\n\n\r\n"
        ), Del(5, 0), Del(11, 2)]),
        ("random chunk bug 3", "\r\n\n\n\n\n\n\r\n", [Ins(4, "\n\n\r\n\r\r\n\n\r"), Del(4, 4), Ins(11, "\r\n\r\n\n\r\r\n\n"),
            Del(1, 2)]),
        ("random chunk bug 4", "\n\r\n\r", [Ins(4, "\n\n\r\n"), Ins(3, "\r\n\n\n")]),
        ("splitting large change buffer", "", [Ins(0, "WUZ\nXVZY\n"), Ins(8, "\r\r\nZXUWVW"), Del(10, 7), Del(10, 1), Ins(
            4,
            "VX\r\r\nWZVZ"
        ), Del(11, 3), Del(12, 4), Del(8, 0), Del(10, 2), Ins(0, "VZXXZYZX\r")]),
        ("getNearestChunk", "012345678", [Ins(3, "ABC"), Del(9, 1)]),
        ("render white space exception", "class Name{\n\t\n\t\t\tget() {\n\n\t\t\t}\n\t\t}", [Ins(12, "s"), Ins(13, "e"), Ins(
            14,
            "t"
        ), Ins(15, "()"), Del(16, 1), Ins(17, "()"), Del(18, 1), Ins(18, "}"), Ins(12, "\n"), Del(12, 1), Del(18, 1), Ins(
            18,
            "}"
        ), Del(17, 2), Del(16, 1), Ins(16, ")"), Del(15, 2)]),
        ("Line breaks replacement is not necessary when EOL is normalized", "abc", [Ins(3, "def\nabc")]),
        ("Line breaks replacement is not necessary when EOL is normalized 2", "abc\n", [Ins(4, "def\nabc")]),
        ("Line breaks replacement is not necessary when EOL is normalized 3", "abc\n", [Ins(2, "def\nabc")]),
        ("Line breaks replacement is not necessary when EOL is normalized 4", "abc\n", [Ins(3, "def\nabc")]),
        ("#45892. For some cases, the buffer is empty but we still try to search", "", [Del(0, 1)]),
        ("#45770. FindInNode should not cross node boundary.",
            "balabalababalabalababalabalababalabalababalabalababalabalaba* [ ] task1* [x] task2 balabalaba* [ ] task 3\n", [Del(
                0,
                62
            ), Del(16, 1), Ins(16, " ")]),
        ("search searching from the middle", "defdbcabc\n", [Del(4, 1), Del(4, 1)]),
    ];

    private static void CheckRope(string name, Rope rope, string reference)
    {
        Assert.AreEqual(reference, rope.ToString(), name);

        if (reference.Contains('\r'))
            return;
        var lines = reference.Split('\n');
        Assert.AreEqual(lines.Length, rope.LineCount, name);
        var offset = 0;

        for (var row = 0; row < lines.Length; row++)
        {
            Assert.AreEqual(lines[row], rope.Line(row), name);
            Assert.AreEqual(offset, rope.PositionToOffset(P(row, 0)), name);
            for (var column = 0; column <= lines[row].Length; column++)
                Assert.AreEqual(P(row, column), rope.OffsetToPosition(offset + column), name);
            offset += lines[row].Length + 1;
        }
    }

    [TestMethod]
    public void MonacoPieceTreeSequences()
    {
        Assert.IsTrue(PieceTreeCases.Length > 60);

        foreach (var (name, initial, ops) in PieceTreeCases)
        {
            var rope = new Rope(initial);
            var reference = initial;

            foreach (var (offset, delete, insert) in ops)
            {
                // Monaco clamps deletions to the end of the text.
                var start = Math.Min(offset, reference.Length);
                var end = Math.Min(offset + delete, reference.Length);
                rope = rope.Replace(R(start, end), insert);
                reference = reference.Remove(start, end - start).Insert(start, insert);
                CheckRope(name, rope, reference);
            }

            // A model loaded from the final text has Monaco's lines.
            var buffer = new TextBuffer(reference);
            var expected = reference.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            CollectionAssert.AreEqual(expected, buffer.Rope.Lines().ToArray(), name);
            for (var row = 0; row < buffer.Rope.LineCount; row++)
                Assert.AreEqual(expected[row].Length, buffer.Rope.ClipPosition(P(row, int.MaxValue), Bias.Left).Column);
        }
    }
}
