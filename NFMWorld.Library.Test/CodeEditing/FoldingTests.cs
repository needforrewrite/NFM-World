using NFMWorld.Reactor.CodeEditing;

namespace NFMWorld.Library.Test.CodeEditing;

[TestClass]
public class FoldingTests
{
    private static void AssertRanges(
        string[] lines,
        (int Start, int End, int Parent)[] expected,
        bool offSide,
        bool markers
    )
    {
        var rope = new Rope(string.Join("\n", lines));
        var start = new Pattern(@"^\s*#region\b");
        var end = new Pattern(@"^\s*#endregion\b");
        (Pattern Start, Pattern End)? patterns = markers ? (start, end) : null;
        var actual = FoldingRanges.ComputeIndentRanges(rope, 4, offSide, patterns)
            .Select(range => (range.StartRow + 1, range.EndRow + 1, range.Parent ?? -1))
            .ToList();
        Assert.AreEqual(expected.Length, actual.Count, string.Join("|", lines));
        for (var i = 0; i < expected.Length; i++)
            Assert.AreEqual(expected[i], actual[i], string.Join("|", lines));
    }

    [TestMethod]
    public void IndentationFolding()
    {
        var one = new[] { "A", "  A", "  A", "  A" };
        AssertRanges(one, [(1, 4, -1)], true, false);
        AssertRanges(one, [(1, 4, -1)], false, false);
        var two = new[] { "A", "  A", "  A", "    A", "    A" };
        AssertRanges(two, [(1, 5, -1), (3, 5, 0)], true, false);
        AssertRanges(two, [(1, 5, -1), (3, 5, 0)], false, false);
        var three = new[] { "A", "  A", "    A", "      A", "A" };
        AssertRanges(three, [(1, 4, -1), (2, 4, 0), (3, 4, 1)], true, false);
        AssertRanges(new[] { "    A", "  A", "A" }, [], true, false);
    }

    [TestMethod]
    public void FoldJavaJavadocWhitespaceTabs()
    {
        AssertRanges(
            [
                "class A {",
                "  void foo() {",
                "    console.log();",
                "    console.log();",
                "  }",
                "",
                "  void bar() {",
                "    console.log();",
                "  }",
                "}",
                "interface B {",
                "  void bar();",
                "}",
            ],
            [(1, 9, -1), (2, 4, 0), (7, 8, 0), (11, 12, -1)],
            false,
            false
        );
        AssertRanges(
            [
                "/**",
                " * Comment",
                " */",
                "class A {",
                "  void foo() {",
                "  }",
                "}",
            ],
            [(1, 3, -1), (4, 6, -1)],
            false,
            false
        );
        AssertRanges(
            [
                "class A {",
                "",
                "  void foo() {",
                "     ",
                "     return 0;",
                "  }",
                "      ",
                "}",
            ],
            [(1, 7, -1), (3, 5, 0)],
            false,
            false
        );
        AssertRanges(
            [
                "def a:",
                "  pass",
                "   ",
                "  def b:",
                "    pass",
                "  ",
                "      ",
                "def c: # since there was a deintent here",
            ],
            [(1, 5, -1), (4, 5, 0)],
            true,
            false
        );
        AssertRanges(
            [
                "class A {",
                "\t\t",
                "\tvoid foo() {",
                "\t \t//hello",
                "\t    return 0;",
                "  \t}",
                "      ",
                "}",
            ],
            [(1, 7, -1), (3, 5, 0)],
            false,
            false
        );
    }

    [TestMethod]
    public void FoldingWithRegions()
    {
        AssertRanges(
            [
                "class A {",
                "  #region",
                "  void foo() {",
                "     ",
                "     return 0;",
                "  }",
                "  #endregion",
                "}",
            ],
            [(1, 7, -1), (2, 7, 0), (3, 5, 1)],
            false,
            true
        );
        AssertRanges(
            [
                "var x;",
                "#region",
                "void foo() {",
                "     ",
                "     return 0;",
                "  }",
                "#endregion",
                "",
            ],
            [(2, 7, -1), (3, 6, 0)],
            false,
            true
        );
        AssertRanges(
            [
                "var x;",
                "#region",
                "#endregion",
                "#region",
                "",
                "#endregion",
                "var y;",
            ],
            [(2, 3, -1), (4, 6, -1)],
            false,
            true
        );
        AssertRanges(
            [
                "var x;",
                "#region",
                "#region",
                "",
                "#endregion",
                "#endregion",
                "var y;",
            ],
            [(2, 6, -1), (3, 5, 0)],
            false,
            true
        );
        AssertRanges(
            [
                "class A {",
                "  #region",
                "",
                "  #region",
                "",
                "  #endregion",
                "  // comment",
                "  #endregion",
                "}",
            ],
            [(1, 8, -1), (2, 8, 0), (4, 6, 1)],
            false,
            true
        );
        AssertRanges(
            ["class A {", "#region", "  // comment", "}"],
            [(2, 3, -1)],
            false,
            true
        );
        AssertRanges(
            [
                "",
                "#region",
                "#region",
                "#region",
                "  // comment",
                "#endregion",
                "#endregion",
                " // hello",
            ],
            [(3, 7, -1), (4, 6, 0)],
            false,
            true
        );
        AssertRanges(
            [
                "if (x)",
                "  return;",
                "",
                "#region",
                "  // comment",
                "#endregion",
            ],
            [(1, 3, -1), (4, 6, -1)],
            false,
            true
        );
    }

    [TestMethod]
    public void EnclosingLookupsMatchBruteForce()
    {
        ulong seed = 7;
        var lines = new List<string>();

        for (var i = 0; i < 400; i++)
        {
            unchecked
            {
                seed = seed * 6364136223846793005UL + 1442695040888963407UL;
            }

            var indent = (seed >> 33) % 6;
            lines.Add(new string(' ', (int)indent * 2) + "x");
        }

        var rope = new Rope(string.Join("\n", lines));
        var state = new FoldState();
        state.SetRanges(FoldingRanges.ComputeIndentRanges(rope, 4, false, null), new TextBuffer("").Version);

        for (var row = 0; row < 402; row++)
        {
            var brute = state.Ranges
                .Where(range => range.StartRow < row && row <= range.EndRow)
                .Select(range => (range.StartRow, range.EndRow))
                .ToList();
            var fast = state.RangesEnclosing(row)
                .Select(range => (range.StartRow, range.EndRow))
                .ToList();
            Assert.AreEqual(brute.Count, fast.Count, $"row {row}");
            for (var i = 0; i < brute.Count; i++)
                Assert.AreEqual(brute[i], fast[i], $"row {row}");

            (int StartRow, int EndRow)? innermost = null;

            foreach (var range in state.Ranges)
            {
                if (range.StartRow <= row
                    && row <= range.EndRow
                    && (innermost is null || range.StartRow >= innermost.Value.StartRow))
                {
                    innermost = (range.StartRow, range.EndRow);
                }
            }

            var found = state.InnermostRangeContaining(row);
            (int StartRow, int EndRow)? actual = found is { } range2
                ? (range2.StartRow, range2.EndRow)
                : null;
            Assert.AreEqual(innermost, actual, $"row {row}");
        }
    }
}
