using System.Text;
using NFMWorld.Reactor.CodeEditing;

namespace NFMWorld.Library.Test.CodeEditing;

[TestClass]
public class LineBreaksTests
{
    private static LineBreakData? AssertLineBreaks(
        WrapClassifier classifier,
        int tabSize,
        int breakAfter,
        string annotated,
        WrappingIndent indent,
        bool keepAll
    )
    {
        var text = new string(annotated.Where(c => c != '|').ToArray());
        int? column = breakAfter >= 0 ? breakAfter : null;
        var data = LineBreaks.ComputeLineBreaks(classifier, text, tabSize, column, indent, keepAll);
        var actual = new StringBuilder();
        var previousLine = 0;
        var ix = 0;

        while (ix < text.Length)
        {
            var charLength = char.IsHighSurrogate(text[ix]) ? 2 : 1;

            if (data is not null)
            {
                var line = data.OutputLineFor(ix, false);

                if (line != previousLine)
                {
                    previousLine = line;
                    actual.Append('|');
                }
            }

            actual.Append(text, ix, charLength);
            ix += charLength;
        }

        Assert.AreEqual(annotated, actual.ToString());

        return data;
    }

    private static void Basic(string annotated)
    {
        var classifier = new WrapClassifier("(", "\t).");
        AssertLineBreaks(classifier, 4, 5, annotated, WrappingIndent.None, false);
    }

    [TestMethod]
    public void MonospaceLineBreaksComputer()
    {
        Basic("");
        Basic("aaa");
        Basic("aaaaa");
        var classifier = new WrapClassifier("(", "\t).");
        AssertLineBreaks(
            classifier,
            4,
            -1,
            "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
            WrappingIndent.None,
            false
        );
        Basic("aaaaa|a");
        Basic("aaaaa|.");
        Basic("aaaaa|a.|aaa.|aa");
        Basic("aaaaa|a..|aaa.|aa");
        Basic("aaaaa|a...|aaa.|aa");
        Basic("aaaaa|a....|aaa.|aa");
        Basic("\t");
        Basic("\t|aaa");
        Basic("\t|a\t|aa");
        Basic("aa\ta");
        Basic("aa\t|aa");
        Basic("aaa.|aa");
        Basic("aaa(.|aa");
        Basic("aaa))|).aaa");
        Basic("aaa))|).|aaaa");
        Basic("aaa)|().|aaa");
        Basic("aaa|(().|aaa");
        Basic("aa.|(().|aaa");
        Basic("aa.|(.).|aaa");
    }

    [TestMethod]
    public void CjkAndKinsokuShori()
    {
        var c = new WrapClassifier("(", "\t)");

        foreach (var text in new[]
                 {
                     "aa \u5b89|\u5b89",
                     "\u3042 \u5b89|\u5b89",
                     "\u3042\u3042|\u5b89\u5b89",
                     "aa |\u5b89)\u5b89|\u5b89",
                     "aa \u3042|\u5b89\u3042)|\u5b89",
                     "aa |(\u5b89aa|\u5b89",
                 })
        {
            AssertLineBreaks(c, 4, 5, text, WrappingIndent.None, false);
        }
    }

    [TestMethod]
    public void WrappingIndentSame()
    {
        var c = new WrapClassifier("", "\t ");
        AssertLineBreaks(
            c,
            4,
            38,
            " *123456789012345678901234567890123456|7890",
            WrappingIndent.Same,
            false
        );
    }

    [TestMethod]
    public void Issue16332ScrollBarOverlayingOnTopOfText()
    {
        var c = new WrapClassifier("", "\t ");
        AssertLineBreaks(
            c,
            4,
            24,
            "a/ very/long/line/of/tex|t/that/expands/beyon|d/your/typical/line/|of/code/",
            WrappingIndent.Indent,
            false
        );
    }

    [TestMethod]
    public void Issue35162WrappingIndentNotConsistentlyWorking()
    {
        var c = new WrapClassifier("", "\t ");
        var data = AssertLineBreaks(
            c,
            4,
            24,
            "                t h i s |i s |a l |o n |g l |i n |e",
            WrappingIndent.Indent,
            false
        )!;
        Assert.AreEqual(20, data.WrappedTextIndentLength);
    }

    [TestMethod]
    public void Issue75494SurrogatePairs()
    {
        var c = new WrapClassifier("\t", " ");
        AssertLineBreaks(
            c,
            4,
            49,
            "🐇👬🌖🌞🏇🍼🐇👬🌖🌞🏇🍼🐇👬🌖🌞🏇🍼🐇👬🌖🌞🏇🍼|🐇👬🌖🌞🏇🍼🐇👬🌖🌞🏇🍼🐇👬🌖🌞🏇🍼🐇👬🌖🌞🏇🍼|🐇👬",
            WrappingIndent.Same,
            false
        );
    }

    [TestMethod]
    public void Issue75494SurrogatePairsOverrun()
    {
        var c = new WrapClassifier();
        AssertLineBreaks(c, 4, 4, "🐇👬|&|🌞🌖", WrappingIndent.Same, false);
        AssertLineBreaks(
            c,
            4,
            17,
            "factory, |\"xtxtfunc|(x\"🌞🏇🍼🌞🏇🍼🐇|&👬🌖🌞👬🌖🌞🏇🍼|🐇👬x\"",
            WrappingIndent.Same,
            false
        );
    }

    [TestMethod]
    public void WrappingIndentDeepIndent()
    {
        var c = new WrapClassifier("", "\t ");
        var data = AssertLineBreaks(
            c,
            4,
            26,
            "        W e A r e T e s t |i n g D e |e p I n d |e n t a t |i o n",
            WrappingIndent.DeepIndent,
            false
        )!;
        Assert.AreEqual(16, data.WrappedTextIndentLength);
    }

    [TestMethod]
    public void Issue33366And152773Punctuation()
    {
        var c = new WrapClassifier();
        AssertLineBreaks(
            c,
            4,
            23,
            "this is a line of |text, text that sits |on a line",
            WrappingIndent.Same,
            false
        );
        AssertLineBreaks(
            c,
            4,
            24,
            "this is a line of |(text), text that sits |on a line",
            WrappingIndent.Same,
            false
        );
    }

    [TestMethod]
    public void Issue112382ControlCharacters()
    {
        var c = new WrapClassifier();
        AssertLineBreaks(
            c,
            4,
            6,
            "\x06\x06\x06|\x06\x06\x06",
            WrappingIndent.Same,
            false
        );
    }

    [TestMethod]
    public void CjkWordBreakNormalAndKeepAll()
    {
        var c = new WrapClassifier();
        AssertLineBreaks(c, 4, 5, "你好|1111", WrappingIndent.Same, false);
        AssertLineBreaks(c, 4, 8, "你好1111", WrappingIndent.Same, true);
    }

    [TestMethod]
    public void Issue95686LoopForever()
    {
        var c = new WrapClassifier();
        AssertLineBreaks(
            c,
            4,
            179,
            "\t\t\t\t\t\t<tr dmx-class:table-danger=\"(alt <= 50)\" dmx-class:table-warning=\"(alt <= 200)\" dmx-class:table-primary=\"(alt <= 400)\" dmx-class:table-info=\"(alt <= 800)\" |dmx-class:table-success=\"(alt >= 400)\">",
            WrappingIndent.Same,
            false
        );
    }
}
