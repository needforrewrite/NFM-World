using System.Numerics;
using System.Text;
using TightPack.Formatters;

[assembly: TightPack.TightPackSurrogate(
    typeof(TightPack.Tests.CompactForeign),
    nameof(TightPack.Tests.CompactForeign.Raw),
    nameof(TightPack.Tests.CompactForeign.FromRaw)
)]

namespace TightPack.Tests;

[TightPackable]
public partial struct CompactInner
{
    public int A;
    public bool Flag;
    public string? Text;
}

[TightPackable]
public readonly partial struct CompactReadonly
{
    public readonly int X;
    public readonly bool On;

    [TightPackConstructor]
    public CompactReadonly(int x, bool on)
    {
        X = x;
        On = on;
    }
}

/// <summary>Has a member the containing type cannot reach, so it has to write itself.</summary>
[TightPackable]
public partial struct CompactPrivate
{
    [TightPackInclude] private int _hidden;

    public CompactPrivate(int hidden) => _hidden = hidden;

    public readonly int Hidden => _hidden;
}

[TightPackable(GenerateType.Compact)]
public partial struct CompactSelf
{
    public byte Value;
    public List<CompactSelf>? Children;
}

/// <summary>Not serializable on its own, and contains itself through an ordinary struct.</summary>
public struct PlainPair
{
    public short Left;
    public bool Right;
}

[Flags]
public enum CompactEnum : long
{
    None = 0,
    Low = 1,
    Negative = long.MinValue,
}

[TightPackable(GenerateType.Compact)]
public partial class CompactEverything
{
    public bool B1 { get; set; }
    public bool B2 { get; set; }
    public byte Byte { get; set; }
    public sbyte SByte { get; set; }
    public char Char { get; set; }
    public short Int16 { get; set; }
    public ushort UInt16 { get; set; }
    public int Int32 { get; set; }
    public uint UInt32 { get; set; }
    public long Int64 { get; set; }
    public ulong UInt64 { get; set; }
    public Int128 Int128 { get; set; }
    public UInt128 UInt128 { get; set; }
    public Half Half { get; set; }
    public float Single { get; set; }
    public double Double { get; set; }
    public decimal Decimal { get; set; }
    public Guid Guid { get; set; }
    public DateTime DateTime { get; set; }
    public DateTimeOffset DateTimeOffset { get; set; }
    public TimeSpan TimeSpan { get; set; }
    public DateOnly DateOnly { get; set; }
    public TimeOnly TimeOnly { get; set; }
    public Rune Rune { get; set; }
    public CompactEnum Enum { get; set; }
    public DayOfWeek Day { get; set; }
    public string? Text { get; set; }
    public (int A, (bool B, string? C) Nested) Tuple { get; set; }
    public (int, int, int, int, int, int, int, bool, string?) LongTuple { get; set; }
    public CompactInner Inner { get; set; }
    public CompactReadonly Readonly { get; set; }
    public CompactPrivate Private { get; set; }
    public PlainPair Plain { get; set; }
    public Vector3 Vector { get; set; }
    public int? MaybeInt { get; set; }
    public CompactInner? MaybeInner { get; set; }
    public (bool, string?)? MaybeTuple { get; set; }
    public int[]? Ints { get; set; }
    public byte[]? Bytes { get; set; }
    public List<byte>? ByteList { get; set; }
    public bool[]? Bools { get; set; }
    public List<bool>? BoolList { get; set; }
    public List<string?>? Strings { get; set; }
    public float[]? Floats { get; set; }
    public int[]?[]? Jagged { get; set; }
    public List<List<bool>?>? NestedLists { get; set; }
    public List<(int Id, bool On, string? Name)>? Tuples { get; set; }
    public (bool, List<(int, int)>?)[]? DeepTuples { get; set; }
    public int?[]? MaybeInts { get; set; }
    public CompactEnum[]? Enums { get; set; }
    public List<Child?>? Children { get; set; }
    public Dictionary<string, int>? Map { get; set; }
    public Child? Child { get; set; }
    public IShape? Shape { get; set; }
    public CompactSelf Self { get; set; }

    [TightPackDelta] public int[]? Delta32 { get; set; }

    [TightPackDelta] public List<ulong>? Delta64 { get; set; }

    [TightPackDelta] public short[]? Delta16 { get; set; }

    [TightPackFixedWidth] public ulong Hash { get; set; }

    [TightPackCustomFormatter(typeof(BitPackFormatter))]
    public bool[]? Custom { get; set; }
}

[TightPackable(GenerateType.Compact)]
public partial struct CompactFrame
{
    public (long X, long Y, long Z) Position;
    public bool Up;
    public bool Down;
    public bool Left;
    public bool Right;
    public TightStruct Inner;
}

[TightPackable(GenerateType.Compact)]
public partial struct CompactInt
{
    public int Value;
}

[TightPackable(GenerateType.Compact)]
public partial class CompactNumbers
{
    public float F { get; set; }
    public double D { get; set; }
    public decimal M { get; set; }
}

[TightPackable(GenerateType.Compact)]
public partial struct CompactEmpty;

[TightPackable(GenerateType.Compact)]
public partial class CompactEmptyList
{
    public List<CompactEmpty>? Items { get; set; }
}

[TightPackable(GenerateType.Compact)]
public partial class CompactImmutable
{
    [TightPackConstructor]
    public CompactImmutable(int id, string name)
    {
        Id = id;
        Name = name;
    }

    public int Id { get; }
    public string Name { get; }
    public required bool Extra { get; init; }
}

[TightPackable(GenerateType.Compact)]
public partial class CompactDelta
{
    [TightPackDelta] public int[]? Values { get; set; }
}

/// <summary>Every kind of member a delta record treats differently.</summary>
[TightPackable(GenerateType.Compact)]
public partial struct CompactSample
{
    public (long X, long Y) Position;
    public byte Byte;
    public sbyte SByte;
    public char Char;
    public short Int16;
    public ushort UInt16;
    public int Int32;
    public uint UInt32;
    public ulong UInt64;
    public float Single;
    public double Double;
    public bool On;
    public CompactEnum Enum;
    public int? Maybe;
    public CompactForeign Foreign;
    public decimal Price;
    public string? Text;
    public int[]? Values;

    [TightPackFixedWidth] public ulong Hash;
}

/// <summary>Stands in for a type of another assembly: no attribute, and nothing public to flatten.</summary>
public readonly struct CompactForeign
{
    private readonly long _raw;

    private CompactForeign(long raw) => _raw = raw;

    public long Raw => _raw;

    public static CompactForeign FromRaw(long raw) => new(raw);
}

[TightPackable(GenerateType.Compact)]
public partial class CompactTrack
{
    [TightPackDelta] public List<CompactSample>? First { get; set; }

    [TightPackDelta(2)] public CompactSample[]? Second { get; set; }

    [TightPackDelta(2)] public int[]? Numbers { get; set; }

    [TightPackDelta] public List<CompactForeign>? Foreign { get; set; }

    public CompactForeign[]? Plain { get; set; }
}

[TightPackable(GenerateType.Compact)]
public partial struct CompactPoint
{
    public (long X, short Y) Position;
    public CompactForeign Foreign;
    public ulong Big;
    public byte Byte;
    public float Single;
    public double Double;
    public bool On;
    public CompactEnum Enum;
}

[TightPackable(GenerateType.Compact)]
public partial class CompactColumns
{
    [TightPackDelta(Columns = true)] public List<CompactPoint>? First { get; set; }

    [TightPackDelta(2, Columns = true)] public CompactPoint[]? Second { get; set; }

    [TightPackDelta(2, Columns = true)] public int[]? Numbers { get; set; }

    public int After { get; set; }
}

[TightPackable(GenerateType.Compact)]
public partial class CompactVarints
{
    public ulong U { get; set; }
    public long I { get; set; }
    public int I32 { get; set; }
}

[TestClass]
public sealed class CompactTests
{
    [TestMethod]
    public void Everything_RoundTripsWhenDefault() => AssertSame(new CompactEverything());

    [TestMethod]
    public void Everything_RoundTripsWhenFilled()
    {
        var random = new Random(12345);

        for (int i = 0; i < 300; i++)
        {
            AssertSame(Fill(random));
        }
    }

    [TestMethod]
    public void Null_RoundTrips()
    {
        CompactEverything value = null!;
        byte[] bytes = TightPackSerializer.Serialize(in value);

        Assert.HasCount(1, bytes);
        Assert.IsNull(TightPackSerializer.Deserialize<CompactEverything>(bytes));
    }

    [TestMethod]
    public void TuplesStructsAndBools_ShareOneBitset()
    {
        var value = new CompactFrame { Position = (100, 0, -3), Up = true, Right = true, Inner = { X = 5 } };

        // Three tuple flags, four bools and three for the nested struct are ten bits, so two bytes.
        // Then 100 zigzagged is 200, so two bytes, and one each for -3 and 5.
        byte[] bytes = TightPackSerializer.Serialize(in value);
        Assert.HasCount(6, bytes);

        CompactFrame result = TightPackSerializer.Deserialize<CompactFrame>(bytes);
        Assert.AreEqual(value, result);
    }

    [TestMethod]
    [DataRow(1f, 2.5, 3)]
    [DataRow(0.1f, 0.1, 13)]
    [DataRow(-0f, -0d, 0)]
    [DataRow(float.NaN, double.NegativeInfinity, 0)]
    [DataRow(float.Epsilon, double.Epsilon, 0)]
    [DataRow(float.MaxValue, double.MinValue, 0)]
    public void Floats_KeepEveryBit(float f, double d, int expectedSize)
    {
        var value = new CompactNumbers { F = f, D = d };
        byte[] bytes = TightPackSerializer.Serialize(in value);
        CompactNumbers result = TightPackSerializer.Deserialize<CompactNumbers>(bytes);

        Assert.AreEqual(BitConverter.SingleToInt32Bits(f), BitConverter.SingleToInt32Bits(result.F));
        Assert.AreEqual(BitConverter.DoubleToInt64Bits(d), BitConverter.DoubleToInt64Bits(result.D));

        if (expectedSize != 0)
        {
            Assert.IsLessThanOrEqualTo(expectedSize + 2, bytes.Length);
        }
    }

    [TestMethod]
    public void Decimals_KeepTheirScale()
    {
        foreach (decimal expected in new[] { 0m, 0.00m, -19.99m, decimal.MaxValue, decimal.MinValue, 1e-28m })
        {
            var value = new CompactNumbers { M = expected };
            decimal actual = TightPackSerializer.Deserialize<CompactNumbers>(TightPackSerializer.Serialize(in value)).M;
            CollectionAssert.AreEqual(decimal.GetBits(expected), decimal.GetBits(actual));
        }
    }

    [TestMethod]
    public void Varints_RoundTripAtEveryLengthBoundary()
    {
        for (int bit = 0; bit < 64; bit++)
        {
            foreach (long offset in new[] { -1L, 0L, 1L })
            {
                ulong u = unchecked((1UL << bit) + (ulong)offset);
                var value = new CompactVarints { U = u, I = unchecked((long)u), I32 = unchecked((int)u) };
                byte[] bytes = TightPackSerializer.Serialize(in value);
                CompactVarints result = TightPackSerializer.Deserialize<CompactVarints>(bytes);

                Assert.AreEqual(value.U, result.U);
                Assert.AreEqual(value.I, result.I);
                Assert.AreEqual(value.I32, result.I32);

                // An exactly sized buffer takes the byte-by-byte path near its end.
                for (int size = 1; size <= 16; size++)
                {
                    var chunked = new ChunkWriter(size);
                    TightPackSerializer.Serialize(ref chunked, in value);
                    CollectionAssert.AreEqual(bytes, chunked.ToArray());
                }
            }
        }
    }

    [TestMethod]
    public void Varint_TooLargeForItsType_Throws()
    {
        // Flag for the member, then a varint of more than 32 bits.
        byte[] bytes = [0b11, 0, 255, 255, 255, 255, 255, 0, 0, 0];

        Assert.ThrowsExactly<TightPackSerializationException>(() => TightPackSerializer.Deserialize<CompactInt>(bytes));
    }

    [TestMethod]
    public void UndeclaredFlags_Throw()
    {
        // CompactInt declares one flag; this sets a second.
        Assert.ThrowsExactly<TightPackSerializationException>(
            () => TightPackSerializer.Deserialize<CompactInt>([0b111, 3])
        );
    }

    [TestMethod]
    public void Delta_IsSmallAndHandlesExtremes()
    {
        var sorted = new CompactDelta { Values = [.. Enumerable.Range(1_000_000, 100)] };
        byte[] bytes = TightPackSerializer.Serialize(in sorted);

        Assert.IsLessThan(110, bytes.Length);
        CollectionAssert.AreEqual(sorted.Values, TightPackSerializer.Deserialize<CompactDelta>(bytes).Values);

        var extreme = new CompactDelta { Values = [int.MaxValue, int.MinValue, 0, -1, int.MaxValue] };
        CollectionAssert.AreEqual(
            extreme.Values,
            TightPackSerializer.Deserialize<CompactDelta>(TightPackSerializer.Serialize(in extreme)).Values
        );
    }

    [TestMethod]
    public void DeltaRecords_RoundTrip()
    {
        var random = new Random(4242);

        for (int i = 0; i < 300; i++)
        {
            List<CompactSample> samples = Samples(random, random.Next(12));
            var value = new CompactTrack
            {
                First = i % 10 == 0 ? null : samples,
                Second = [.. samples],
                Numbers = [.. samples.Select(s => s.Int32)],
                Foreign = [.. samples.Select(s => s.Foreign)],
                Plain = [.. samples.Select(s => s.Foreign)],
            };
            CompactTrack result = TightPackSerializer.Deserialize<CompactTrack>(TightPackSerializer.Serialize(in value));

            Assert.AreEqual(Describe(value.First), Describe(result.First));
            Assert.AreEqual(Describe(value.Second), Describe(result.Second));
            Assert.AreEqual(Describe(value.Numbers), Describe(result.Numbers));
            Assert.AreEqual(Describe(value.Foreign), Describe(result.Foreign));
            Assert.AreEqual(Describe(value.Plain), Describe(result.Plain));
        }
    }

    [TestMethod]
    public void DeltaRecords_OnlyPayForWhatIsUnexpected()
    {
        // Steady motion, and everything else constant.
        CompactSample[] samples = [.. Enumerable.Range(0, 100).Select(i => new CompactSample
        {
            Position = (1_000_000 + 5_000L * i, -7L * i),
            Single = 0.1f,
            Double = 0.1,
            On = true,
            Enum = CompactEnum.Low,
            Foreign = CompactForeign.FromRaw(1L << 40),
        })];
        var value = new CompactTrack { Second = samples };
        byte[] bytes = TightPackSerializer.Serialize(in value);

        // Two bytes of flags, one of null text and one of null values for each, once it is moving.
        Assert.IsLessThan(100 * 6, bytes.Length);
        Assert.AreEqual(
            Describe(samples),
            Describe(TightPackSerializer.Deserialize<CompactTrack>(bytes).Second)
        );
    }

    [TestMethod]
    public void DeltaRecords_SurviveDamage()
    {
        var random = new Random(99);

        for (int i = 0; i < 2000; i++)
        {
            var value = new CompactTrack { First = Samples(random, 5), Second = [.. Samples(random, 5)] };
            byte[] bytes = TightPackSerializer.Serialize(in value);
            bytes[random.Next(bytes.Length)] = (byte)random.Next(256);
            long before = GC.GetAllocatedBytesForCurrentThread();

            try
            {
                TightPackSerializer.Deserialize<CompactTrack>(bytes);
            }
            catch (Exception e) when (e is TightPackSerializationException or ArgumentException)
            {
            }

            Assert.IsLessThan(2_000_000L, GC.GetAllocatedBytesForCurrentThread() - before);
        }
    }

    private static CompactColumns Columns(Random random, int count)
    {
        List<CompactPoint> points =
        [
            .. Samples(random, count).Select(s => new CompactPoint
            {
                Position = (s.Position.X, s.Int16), Foreign = s.Foreign, Big = s.UInt64, Byte = s.Byte,
                Single = s.Single, Double = s.Double, On = s.On, Enum = s.Enum,
            }),
        ];

        return new CompactColumns
        {
            First = points, Second = [.. points], Numbers = [.. points.Select(p => (int)p.Position.X)], After = 7,
        };
    }

    [TestMethod]
    public void DeltaColumns_RoundTrip()
    {
        var random = new Random(777);

        for (int i = 0; i < 300; i++)
        {
            CompactColumns value = Columns(random, random.Next(12));

            if (i % 10 == 0)
            {
                value.First = null;
            }

            CompactColumns result =
                TightPackSerializer.Deserialize<CompactColumns>(TightPackSerializer.Serialize(in value));

            CollectionAssert.AreEqual(value.First, result.First);
            CollectionAssert.AreEqual(value.Second, result.Second);
            CollectionAssert.AreEqual(value.Numbers, result.Numbers);
            Assert.AreEqual(7, result.After);
        }
    }

    [TestMethod]
    public void DeltaColumns_SurviveDamage()
    {
        var random = new Random(778);

        for (int i = 0; i < 5000; i++)
        {
            CompactColumns value = Columns(random, 5);
            byte[] bytes = TightPackSerializer.Serialize(in value);
            bytes[random.Next(bytes.Length)] = (byte)random.Next(256);
            long before = GC.GetAllocatedBytesForCurrentThread();

            try
            {
                TightPackSerializer.Deserialize<CompactColumns>(bytes);
            }
            catch (TightPackSerializationException)
            {
            }

            Assert.IsLessThan(200_000L, GC.GetAllocatedBytesForCurrentThread() - before);
        }
    }

    /// <summary>A mix of smooth changes, repeats and jumps to the extremes.</summary>
    private static List<CompactSample> Samples(Random random, int count)
    {
        var samples = new List<CompactSample>();
        CompactSample sample = default;

        for (int i = 0; i < count; i++)
        {
            long jump = random.Next(4) switch
            {
                0 => long.MinValue,
                1 => long.MaxValue,
                2 => random.NextInt64(),
                _ => random.Next(-50, 50),
            };

            if (random.Next(3) != 0)
            {
                sample.Position = (unchecked(sample.Position.X + jump), jump);
                sample.Byte = (byte)jump;
                sample.SByte = (sbyte)jump;
                sample.Char = (char)jump;
                sample.Int16 = (short)jump;
                sample.UInt16 = (ushort)jump;
                sample.Int32 = (int)jump;
                sample.UInt32 = (uint)jump;
                sample.UInt64 = (ulong)jump;
                sample.Single = random.Next(3) == 0 ? float.NaN : sample.Single + 0.25f;
                sample.Double = random.Next(3) == 0 ? -0d : random.NextDouble();
                sample.On = !sample.On;
                sample.Enum = (CompactEnum)jump;
                sample.Maybe = random.Next(2) == 0 ? null : (int)jump;
                sample.Foreign = CompactForeign.FromRaw(jump);
                sample.Price = (int)jump / 100m;
                sample.Text = random.Next(2) == 0 ? null : "x";
                sample.Values = [(int)jump];
                sample.Hash = (ulong)jump;
            }

            samples.Add(sample);
        }

        return samples;
    }

    [TestMethod]
    public void ImmutableClass_IsRebuiltThroughItsConstructor()
    {
        var value = new CompactImmutable(7, "x") { Extra = true };
        CompactImmutable result = TightPackSerializer.Deserialize<CompactImmutable>(TightPackSerializer.Serialize(in value));

        Assert.AreEqual(7, result.Id);
        Assert.AreEqual("x", result.Name);
        Assert.IsTrue(result.Extra);
    }

    [TestMethod]
    public void EmptyElements_StillTakeAByte()
    {
        var value = new CompactEmptyList { Items = [default, default, default] };
        byte[] bytes = TightPackSerializer.Serialize(in value);

        Assert.HasCount(3, TightPackSerializer.Deserialize<CompactEmptyList>(bytes).Items!);
    }

    [TestMethod]
    public void UnpairedSurrogate_IsRejected()
    {
        foreach (string text in new[] { "\uD800", new string('a', 100) + "\uD800" })
        {
            var value = new CompactEverything { Text = text };
            Assert.ThrowsExactly<TightPackSerializationException>(() => TightPackSerializer.Serialize(in value));
        }
    }

    [TestMethod]
    public void DamagedPayloads_ThrowWithoutLargeAllocations()
    {
        var random = new Random(777);

        for (int i = 0; i < 200; i++)
        {
            CompactEverything value = Fill(random);
            byte[] bytes = TightPackSerializer.Serialize(in value);

            for (int length = 0; length < bytes.Length; length += 7)
            {
                byte[] truncated = bytes[..length];
                Assert.Throws<Exception>(() => TightPackSerializer.Deserialize<CompactEverything>(truncated));
            }

            for (int j = 0; j < 50; j++)
            {
                var damaged = (byte[])bytes.Clone();
                damaged[random.Next(damaged.Length)] = (byte)random.Next(256);
                long before = GC.GetAllocatedBytesForCurrentThread();

                try
                {
                    TightPackSerializer.Deserialize<CompactEverything>(damaged);
                }
                catch (Exception e) when (e is TightPackSerializationException or ArgumentException)
                {
                }

                Assert.IsLessThan(2_000_000L, GC.GetAllocatedBytesForCurrentThread() - before);
            }
        }
    }

    [TestMethod]
    public void DeltaOutsideACompactType_IsReported()
    {
        (var diagnostics, _) = GeneratorDiagnosticsTests.Compile(
            """
            [TightPackable]
            public partial class Ordinary { [TightPackDelta] public int[]? Values { get; set; } }

            [TightPackable(GenerateType.Compact)]
            public partial class Wrong { [TightPackDelta] public float[]? Values { get; set; } }

            [TightPackable(GenerateType.Compact)]
            public partial class WrongOrder { [TightPackDelta(3)] public int[]? Values { get; set; } }

            [TightPackable(GenerateType.Compact)]
            public partial class WrongColumns { [TightPackDelta(Columns = true)] public (int, string)[]? Values { get; set; } }
            """
        );

        Assert.AreEqual(4, diagnostics.Count(d => d.Id == "TPK0010"));
    }

    [TestMethod]
    public void NullChecks_ApplyInsideFlattenedStructs()
    {
        System.Reflection.Assembly assembly = GeneratorDiagnosticsTests.CompileAndLoad(
            "[assembly: TightPack.TightPackNullChecks]",
            """
            [TightPackable]
            public partial struct Inner { public string Name; }

            [TightPackable(GenerateType.Compact)]
            public partial class Outer { public Inner Value { get; set; } }
            """
        );
        Type outer = assembly.GetType("Probe.Outer", true)!;
        object? value = null;

        // Not null, then a null string.
        Assert.ThrowsExactly<TightPackSerializationException>(
            () => TightPackSerializer.DeserializeUntyped(outer, [0b11, 0b1], ref value)
        );
        TightPackSerializer.DeserializeUntyped(outer, [0b11, 0b11], ref value);
        Assert.IsNotNull(value);
    }

    private static CompactEverything Fill(Random random)
    {
        int Int() => random.Next(4) switch
        {
            0 => 0,
            1 => random.Next(-100, 100),
            2 => random.Next(int.MinValue, int.MaxValue),
            _ => random.Next(2) == 0 ? int.MinValue : int.MaxValue,
        };

        long Long() => ((long)Int() << 32) ^ Int();
        bool Bool() => random.Next(2) == 0;

        string? Text() => random.Next(4) switch
        {
            0 => null,
            1 => "",
            2 => new string('é', random.Next(1, 90)),
            _ => new string('a', random.Next(1, 90)) + "😀",
        };

        T[]? Array<T>(Func<T> next) =>
            random.Next(4) == 0 ? null : Enumerable.Range(0, random.Next(20)).Select(_ => next()).ToArray();

        List<T>? List<T>(Func<T> next) => Array(next)?.ToList();
        CompactInner Inner() => new() { A = Int(), Flag = Bool(), Text = Text() };
        float Float() => random.Next(3) switch { 0 => 0, 1 => random.Next(-50, 50) / 4f, _ => random.NextSingle() };

        return new CompactEverything
        {
            B1 = Bool(),
            B2 = Bool(),
            Byte = (byte)Int(),
            SByte = (sbyte)Int(),
            Char = (char)Int(),
            Int16 = (short)Int(),
            UInt16 = (ushort)Int(),
            Int32 = Int(),
            UInt32 = (uint)Int(),
            Int64 = Long(),
            UInt64 = (ulong)Long(),
            Int128 = new Int128((ulong)Long(), (ulong)Long()),
            UInt128 = new UInt128((ulong)Long(), (ulong)Long()),
            Half = (Half)Float(),
            Single = Float(),
            Double = Bool() ? Float() : random.NextDouble(),
            Decimal = new decimal(Int(), Int(), Int(), Bool(), (byte)random.Next(29)),
            Guid = Bool() ? Guid.Empty : new Guid(Int(), 1, 2, 3, 4, 5, 6, 7, 8, 9, 10),
            DateTime = new DateTime(random.NextInt64(DateTime.MaxValue.Ticks), DateTimeKind.Utc),
            DateTimeOffset = new DateTimeOffset(2026, 5, 4, 3, 2, 1, TimeSpan.FromMinutes(random.Next(-800, 800))),
            TimeSpan = new TimeSpan(Long()),
            DateOnly = DateOnly.FromDayNumber(random.Next(DateOnly.MaxValue.DayNumber + 1)),
            TimeOnly = new TimeOnly(random.NextInt64(TimeOnly.MaxValue.Ticks + 1)),
            Rune = new Rune(random.Next(0xD800)),
            Enum = (CompactEnum)Long(),
            Day = (DayOfWeek)random.Next(7),
            Text = Text(),
            Tuple = (Int(), (Bool(), Text())),
            LongTuple = (Int(), Int(), Int(), Int(), Int(), Int(), Int(), Bool(), Text()),
            Inner = Inner(),
            Readonly = new CompactReadonly(Int(), Bool()),
            Private = new CompactPrivate(Int()),
            Plain = new PlainPair { Left = (short)Int(), Right = Bool() },
            Vector = new Vector3(Float(), Float(), Float()),
            MaybeInt = Bool() ? null : Int(),
            MaybeInner = Bool() ? null : Inner(),
            MaybeTuple = Bool() ? null : (Bool(), Text()),
            Ints = Array(Int),
            Bytes = Array(() => (byte)Int()),
            ByteList = List(() => (byte)Int()),
            Bools = Array(Bool),
            BoolList = List(Bool),
            Strings = List(Text),
            Floats = Array(Float),
            Jagged = Array(() => Array(Int)),
            NestedLists = List(() => List(Bool)),
            Tuples = List(() => (Int(), Bool(), Text())),
            DeepTuples = Array(() => (Bool(), List(() => (Int(), Int())))),
            MaybeInts = Array(() => Bool() ? (int?)null : Int()),
            Enums = Array(() => (CompactEnum)Long()),
            Children = List(() => Bool() ? null : new Child { Value = Int() }),
            Map = Bool() ? null : new Dictionary<string, int> { ["a"] = Int() },
            Child = Bool() ? null : new Child { Value = Int() },
            Shape = Bool() ? null : new Circle { Radius = Int() },
            Self = new CompactSelf { Value = 1, Children = [new CompactSelf { Children = [default] }] },
            Delta32 = Array(Int),
            Delta64 = List(() => (ulong)Long()),
            Delta16 = Array(() => (short)Int()),
            Hash = (ulong)Long(),
            Custom = Array(Bool),
        };
    }

    private static void AssertSame(CompactEverything expected)
    {
        CompactEverything actual =
            TightPackSerializer.Deserialize<CompactEverything>(TightPackSerializer.Serialize(in expected));

        foreach (System.Reflection.PropertyInfo property in typeof(CompactEverything).GetProperties())
        {
            Assert.AreEqual(Describe(property.GetValue(expected)), Describe(property.GetValue(actual)), property.Name);
        }
    }

    /// <summary>Renders a value with everything it contains, since most of these have no useful equality.</summary>
    private static string Describe(object? value) => value switch
    {
        null => "null",
        string text => $"\"{text}\"",
        float number => BitConverter.SingleToInt32Bits(number).ToString("X"),
        double number => BitConverter.DoubleToInt64Bits(number).ToString("X"),
        decimal number => string.Join(",", decimal.GetBits(number)),
        DateTime time => $"{time.Ticks}/{time.Kind}",
        DateTimeOffset time => $"{time.Ticks}/{time.Offset}",
        System.Collections.IEnumerable items => $"[{string.Join(",", items.Cast<object?>().Select(Describe))}]",
        CompactSample or CompactForeign or CompactInner or CompactReadonly or CompactPrivate or PlainPair or CompactSelf or Vector3 or Circle or Child
            or System.Runtime.CompilerServices.ITuple => value.GetType().Name
                                                         + "{"
                                                         + string.Join(
                                                             ",",
                                                             value.GetType()
                                                                 .GetFields(
                                                                     System.Reflection.BindingFlags.Instance
                                                                     | System.Reflection.BindingFlags.Public
                                                                     | System.Reflection.BindingFlags.NonPublic
                                                                 )
                                                                 .Select(f => Describe(f.GetValue(value)))
                                                         )
                                                         + "}",
        _ => value.ToString()!,
    };

    /// <summary>Hands out spans no longer than asked for beyond a fixed size.</summary>
    private sealed class ChunkWriter(int size) : System.Buffers.IBufferWriter<byte>
    {
        private readonly List<byte> _written = [];
        private byte[] _chunk = [];

        public void Advance(int count) => _written.AddRange(_chunk.AsSpan(0, count));

        public Memory<byte> GetMemory(int sizeHint = 0) => _chunk = new byte[Math.Max(size, sizeHint)];

        public Span<byte> GetSpan(int sizeHint = 0) => GetMemory(sizeHint).Span;

        public byte[] ToArray() => [.. _written];
    }
}
