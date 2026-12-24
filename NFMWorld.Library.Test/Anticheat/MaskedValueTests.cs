using NFMWorldLibrary;
using NFMWorldLibrary.Anticheat;
using fix64 = FixedMathSharp.Fixed64;

namespace NFMWorld.Library.Test.Anticheat;

[TestClass]
public class MaskedValueTests
{
    [TestMethod]
    [DataRow(1ul)]
    [DataRow(3ul)]
    [DataRow(0x9E37_79B9_7F4A_7C15ul)]
    [DataRow(ulong.MaxValue)]
    public void Invert_OddKey_UndoesTheMultiplication(ulong key)
        => Assert.AreEqual(1ul, unchecked(key * MaskKey.Invert(key)));

    [TestMethod]
    public void MaskedValues_ExtremesAndDefault_RoundTrip()
    {
        foreach (var value in (int[])[int.MinValue, -1, 0, 1, int.MaxValue])
            Assert.AreEqual(value, (int)(MaskedInt)value);

        foreach (var value in (fix64[])[fix64.MinValue, fix64.Zero, fix64.One, fix64.MaxValue])
            Assert.AreEqual(value, (fix64)(MaskedFixed)value);

        Assert.AreEqual(0, default(CarStats).Handb);
        Assert.AreEqual(CarStats.Default, CarStats.Default with { Handb = CarStats.Default.Handb });
        Assert.IsNull(CarStats.Default.RoadGrip);
    }
}
