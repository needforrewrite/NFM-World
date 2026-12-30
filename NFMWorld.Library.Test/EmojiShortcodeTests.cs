using Microsoft.VisualStudio.TestTools.UnitTesting;
using NFMWorld.UI.Components;

namespace NFMWorld.Library.Test;

[TestClass]
public class EmojiShortcodeTests
{
    [TestMethod]
    public void Convert_SingleColonCode_BecomesEmoji()
    {
        Assert.AreEqual("hi \U0001F604!", EmojiShortcodes.Convert("hi :smile:!"));
    }

    [TestMethod]
    public void Convert_DoubleColonCode_BecomesEmoji()
    {
        Assert.AreEqual("\U0001F389", EmojiShortcodes.Convert("::tada::"));
    }

    [TestMethod]
    public void Convert_PlusAlias_Works()
    {
        Assert.AreEqual("\U0001F44D", EmojiShortcodes.Convert(":+1:"));
    }

    [TestMethod]
    public void Convert_Heart_KeepsVariationSelector()
    {
        Assert.AreEqual("\U00002764\U0000FE0F", EmojiShortcodes.Convert(":heart:"));
    }

    [TestMethod]
    public void Convert_UppercaseCode_MatchesLowercaseAlias()
    {
        Assert.AreEqual("\U0001F604", EmojiShortcodes.Convert(":SMILE:"));
    }

    [TestMethod]
    public void Convert_UnknownCode_IsLeftAlone()
    {
        Assert.AreEqual("hi :nope: there", EmojiShortcodes.Convert("hi :nope: there"));
    }

    [TestMethod]
    public void Convert_TimesAndUrls_AreLeftAlone()
    {
        Assert.AreEqual("at 12:30:45 see http://x.test:8080/a", EmojiShortcodes.Convert("at 12:30:45 see http://x.test:8080/a"));
    }

    [TestMethod]
    public void Convert_NoColon_IsUnchanged()
    {
        Assert.AreEqual("plain text", EmojiShortcodes.Convert("plain text"));
    }

    [TestMethod]
    public void Convert_CustomSmilieCode_IsLeftForTheSmilie()
    {
        Assert.AreEqual(":cat:", EmojiShortcodes.Convert(":cat:"));
        Assert.AreEqual(":shock:", EmojiShortcodes.Convert(":shock:"));
    }

    [TestMethod]
    public void Convert_MultipleCodes_AllBecomeEmoji()
    {
        Assert.AreEqual("\U0001F600 \U0001F602", EmojiShortcodes.Convert(":grinning: :joy:"));
    }
}
