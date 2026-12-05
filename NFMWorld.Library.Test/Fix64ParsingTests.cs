using System.Globalization;
using NFMWorldLibrary.Util;
using fix64 = FixedMathSharp.Fixed64;

namespace NFMWorld.Library.Test;

[TestClass]
public class Fix64ParsingTests
{
    // Stock radpack and replay hashes embed these raw values; an exact decimal parse changes their low bits.
    [TestMethod]
    [DataRow("1.3")]
    [DataRow("0.8")]
    [DataRow("0.1")]
    [DataRow("-2.35")]
    public void Parse_GoesThroughSinglePrecision(string text)
    {
        var expected = (fix64)float.Parse(text, CultureInfo.InvariantCulture);

        Assert.AreEqual(expected, fix64.Parse(text, CultureInfo.InvariantCulture));
        Assert.IsTrue(fix64.TryParse(text, CultureInfo.InvariantCulture, out var tried));
        Assert.AreEqual(expected, tried);
        Assert.AreEqual(expected, BracketParser.GetNumber<fix64>($"stat({text})"));
    }

    [TestMethod]
    public void Parse_KeepsTheSinglePrecisionBitsOfOnePointThree()
    {
        Assert.AreEqual(0x14ccccc00L, fix64.Parse("1.3", CultureInfo.InvariantCulture).rawValue);
    }
}
