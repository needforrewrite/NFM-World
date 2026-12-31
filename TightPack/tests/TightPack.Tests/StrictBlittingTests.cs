using System.Reflection;

namespace TightPack.Tests;

/// <summary>
/// <c>[assembly: TightPackStrictBlitting]</c> is assembly-wide, so each side of the toggle is compiled
/// into an assembly of its own.
/// </summary>
[TestClass]
public sealed class StrictBlittingTests
{
    private const string Types =
        """
        [TightPackable]
        public partial struct Money { public decimal Value; }

        [TightPackable]
        public partial struct NestedMoney { public int Id; public Money Inner; }

        [TightPackable]
        public partial struct Day { public DateOnly Value; }

        [TightPackable]
        public partial struct Clock { public TimeOnly Value; }

        [TightPackable]
        public partial struct Letter { public System.Text.Rune Value; }

        [TightPackable]
        public partial struct NestedDay { public Day Inner; }

        [TightPackable]
        public partial struct Number { public int Value; }

        [TightPackable]
        public partial struct NestedNumber { public Number Inner; }
        """;

    private static readonly Lazy<Assembly> Strict =
        new(() => GeneratorDiagnosticsTests.CompileAndLoad("[assembly: TightPack.TightPackStrictBlitting]", Types));

    private static readonly Lazy<Assembly> Default =
        new(() => GeneratorDiagnosticsTests.CompileAndLoad("", Types));

    [TestMethod]
    [DataRow("Day", 4)]
    [DataRow("Clock", 8)]
    [DataRow("Letter", 4)]
    public void InvalidValue_ThrowsOnlyWhenStrict(string type, int size)
    {
        // The member count, then all bits set, which none of these types can represent.
        byte[] bytes = [1, .. Enumerable.Repeat(byte.MaxValue, size)];

        Read(Default.Value, type, bytes);
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => Read(Strict.Value, type, bytes));
    }

    [TestMethod]
    [DataRow(29)]
    [DataRow(255)]
    public void InvalidDecimalScale_AlwaysThrows(int scale)
    {
        // Low, middle and high words, then the flags with the scale in their third byte.
        byte[] money = [1, 15, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, (byte)scale, 0];

        foreach (Assembly assembly in new[] { Default.Value, Strict.Value })
        {
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => Read(assembly, "Money", money));
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(
                () => Read(assembly, "NestedMoney", [2, 7, 0, 0, 0, .. money])
            );
        }
    }

    [TestMethod]
    public void IntBeforeDecimal_RoundTrips()
    {
        // 1.5: the runtime pads this struct, so it must be written member by member.
        byte[] bytes = [2, 7, 0, 0, 0, 1, 15, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 0];
        object? value = Read(Default.Value, "NestedMoney", bytes);
        object inner = value!.GetType().GetField("Inner")!.GetValue(value)!;

        Assert.AreEqual(1.5m, inner.GetType().GetField("Value")!.GetValue(inner));
        CollectionAssert.AreEqual(bytes, TightPackSerializer.SerializeUntyped(value.GetType(), value));
    }

    [TestMethod]
    public void InvalidValueInANestedStruct_ThrowsWhenStrict()
    {
        Read(Default.Value, "NestedDay", [1, 255, 255, 255, 255]);

        // Not blitted, so the inner struct has a header of its own.
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(
            () => Read(Strict.Value, "NestedDay", [1, 1, 255, 255, 255, 255])
        );
    }

    [TestMethod]
    public void ValidValues_RoundTripWhenStrict()
    {
        AssertRoundTrips("Money", -12345.6789m);
        AssertRoundTrips("Day", DateOnly.MaxValue);
        AssertRoundTrips("Clock", TimeOnly.MaxValue);
        AssertRoundTrips("Letter", new System.Text.Rune(0x1F600));
    }

    [TestMethod]
    public void OtherStructs_AreStillBlittedWhenStrict()
    {
        byte[] bytes = [1, 7, 0, 0, 0];
        object? value = Read(Strict.Value, "NestedNumber", bytes);

        CollectionAssert.AreEqual(bytes, TightPackSerializer.SerializeUntyped(value!.GetType(), value));
    }

    private static void AssertRoundTrips(string typeName, object expected)
    {
        Type type = Strict.Value.GetType("Probe." + typeName, true)!;
        FieldInfo field = type.GetField("Value")!;
        object value = Activator.CreateInstance(type)!;
        field.SetValue(value, expected);

        object? result = Read(Strict.Value, typeName, TightPackSerializer.SerializeUntyped(type, value));

        Assert.AreEqual(expected, field.GetValue(result));
    }

    private static object? Read(Assembly assembly, string type, byte[] bytes)
    {
        object? value = null;
        TightPackSerializer.DeserializeUntyped(assembly.GetType("Probe." + type, true)!, bytes, ref value);

        return value;
    }
}
