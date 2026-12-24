using Microsoft.VisualStudio.TestTools.UnitTesting;
using NFMWorld.UI.Components;

namespace NFMWorld.Library.Test;

[TestClass]
public class EmojiSegmenterTests
{
    private static string Describe(string text)
        => string.Join("|", EmojiSegmenter.Segment(text).Select(s => s.IsEmoji ? $"E:{s.Text}" : $"T:{s.Text}"));

    private static string Keys(string emoji)
        => string.Join(",", EmojiSegmenter.Keys(emoji));

    [TestMethod]
    public void Segment_PlainText_IsOneTextRun()
    {
        Assert.AreEqual("T:hello world", Describe("hello world"));
    }

    [TestMethod]
    public void Segment_EmojiBetweenWords_SplitsIntoThree()
    {
        Assert.AreEqual("T:hi |E:\U0001F600|T:!", Describe("hi \U0001F600!"));
    }

    [TestMethod]
    public void Segment_ZwjSequence_IsOneEmoji()
    {
        var family = "\U0001F468\u200D\U0001F469\u200D\U0001F467";
        Assert.AreEqual($"E:{family}", Describe(family));
    }

    [TestMethod]
    public void Segment_FlagPair_IsOneEmoji()
    {
        var flag = "\U0001F1E8\U0001F1F3";
        Assert.AreEqual($"E:{flag}", Describe(flag));
    }

    [TestMethod]
    public void Segment_SkinTone_IsOneEmoji()
    {
        var thumbsUp = "\U0001F44D\U0001F3FD";
        Assert.AreEqual($"E:{thumbsUp}", Describe(thumbsUp));
    }

    [TestMethod]
    public void Segment_Keycap_IsOneEmoji()
    {
        var keycap = "1\uFE0F\u20E3";
        Assert.AreEqual($"E:{keycap}", Describe(keycap));
        Assert.AreEqual("31-20e3", Keys(keycap));
    }

    [TestMethod]
    public void Segment_SubdivisionFlag_IsOneEmoji()
    {
        var england = "\U0001F3F4\U000E0067\U000E0062\U000E0065\U000E006E\U000E0067\U000E007F";
        Assert.AreEqual($"E:{england}", Describe(england));
    }

    [TestMethod]
    public void Segment_BareCopyright_IsTextButWithPresentationSelector_IsEmoji()
    {
        Assert.AreEqual("T:\u00A9", Describe("\u00A9"));
        Assert.AreEqual("E:\u00A9\uFE0F", Describe("\u00A9\uFE0F"));
    }

    [TestMethod]
    public void Keys_Grin_IsSingleCodePoint()
    {
        Assert.AreEqual("1f600", Keys("\U0001F600"));
    }

    [TestMethod]
    public void Keys_HeartDropsTrailingVariationSelector()
    {
        Assert.AreEqual("2764", Keys("\u2764\uFE0F"));
    }

    [TestMethod]
    public void Keys_HeartOnFire_KeepsMidSequenceVariationSelectorFirst()
    {
        Assert.AreEqual("2764-fe0f-200d-1f525,2764-200d-1f525", Keys("\u2764\uFE0F\u200D\U0001F525"));
    }

    [TestMethod]
    public void Segment_SmilieCode_IsSmilieSegment()
    {
        Assert.AreEqual("T:hi |E::D|T: ok", Describe("hi :D ok"));
        Assert.IsTrue(EmojiSegmenter.Segment("hi :D ok")[1].IsSmilie);
    }

    [TestMethod]
    public void Segment_SmilieInsideWord_StaysText()
    {
        Assert.AreEqual("T:a:)b", Describe("a:)b"));
    }

    [TestMethod]
    public void Segment_XdStandalone_IsSmilie_InsideWordIsText()
    {
        Assert.AreEqual("E:xd|T: lol", Describe("xd lol"));
        Assert.AreEqual("T:boxd", Describe("boxd"));
    }

    [TestMethod]
    public void Segment_LongestSmilieCodeWins()
    {
        Assert.AreEqual("E::noes:", Describe(":noes:"));
    }

    [TestMethod]
    public void Segment_ShulderFace_IsSmilie()
    {
        Assert.AreEqual("E:\u00AC_\u00AC", Describe("\u00AC_\u00AC"));
    }

    [TestMethod]
    public void Segment_SmilieNextToPunctuation_Matches()
    {
        Assert.AreEqual("T:gg |E::arrow:|T:!", Describe("gg :arrow:!"));
    }

    [TestMethod]
    public void Keys_RainbowFlag_KeepsMidSequenceVariationSelectorFirst()
    {
        Assert.AreEqual("1f3f3-fe0f-200d-1f308,1f3f3-200d-1f308", Keys("\U0001F3F3\uFE0F\u200D\U0001F308"));
    }
}
