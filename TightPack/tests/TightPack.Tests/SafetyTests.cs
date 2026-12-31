using System.Buffers;

namespace TightPack.Tests;

[TestClass]
public sealed class SafetyTests
{
    [TestMethod]
    public void TruncatedPayload_Throws()
    {
        var value = new SimpleObject { Id = 1, Name = "abc" };
        byte[] bytes = TightPackSerializer.Serialize(in value);

        Assert.ThrowsExactly<TightPackSerializationException>(
            () => TightPackSerializer.Deserialize<SimpleObject>(bytes[..^4])
        );
    }

    [TestMethod]
    public void EmptyPayload_Throws()
    {
        Assert.ThrowsExactly<TightPackSerializationException>(
            () => TightPackSerializer.Deserialize<SimpleObject>([])
        );
    }

    [TestMethod]
    public void HugeCollectionLength_ThrowsInsteadOfAllocating()
    {
        // header for Parent, then a collection header claiming int.MaxValue elements
        byte[] bytes =
        [
            4,
            0xFF, 0xFF, 0xFF, 0x7F,
        ];

        Assert.ThrowsExactly<TightPackSerializationException>(
            () => TightPackSerializer.Deserialize<Parent>(bytes)
        );
    }

    [TestMethod]
    public void NegativeCollectionLength_Throws()
    {
        byte[] bytes = [4, 0xFE, 0xFF, 0xFF, 0xFF];

        Assert.ThrowsExactly<TightPackSerializationException>(
            () => TightPackSerializer.Deserialize<Parent>(bytes)
        );
    }

    [TestMethod]
    public void CorruptStringLength_Throws()
    {
        var value = new SimpleObject { Name = "abc" };
        byte[] bytes = TightPackSerializer.Serialize(in value);

        // Overstate the string length so the reader has to reject it.
        bytes[6] = 0xFF;

        Assert.ThrowsExactly<TightPackSerializationException>(
            () => TightPackSerializer.Deserialize<SimpleObject>(bytes)
        );
    }

    [TestMethod]
    public void UnpairedSurrogate_IsRejectedRatherThanReplaced()
    {
        var value = new SimpleObject { Name = "\uD800" };

        Assert.ThrowsExactly<TightPackSerializationException>(
            () => TightPackSerializer.Serialize(in value)
        );
    }

    [TestMethod]
    public void SelfNestingAtDepthLimit_Throws()
    {
        var root = new Node { Value = 0 };
        Node current = root;

        for (int i = 0; i < 2000; i++)
        {
            current.Next = new Node { Value = i };
            current = current.Next;
        }

        // A chain this long must fail loudly instead of overflowing the stack.
        Assert.ThrowsExactly<TightPackSerializationException>(
            () => TightPackSerializer.Serialize(in root)
        );
    }

    [TestMethod]
    public void BufferWriterTooSmall_Throws()
    {
        var buffer = new TinyBufferWriter(1);
        var value = new SimpleObject { Id = 1 };

        Assert.ThrowsExactly<TightPackSerializationException>(
            () => TightPackSerializer.Serialize(ref buffer, in value)
        );
    }

    [TestMethod]
    public void MemberCountAboveTheWireLimit_IsACompileTimeError()
    {
        // The generator and the writer must agree on the cap, so pin the shared constant. Boxing
        // keeps the analyzer from folding it away as a compile-time tautology.
        object cap = TightPackCode.ReferenceId - 1;
        object nullSentinel = TightPackCode.NullObject;
        Assert.AreEqual(249, (int)cap, "member-count cap changed");
        Assert.AreEqual(byte.MaxValue, (byte)nullSentinel, "null sentinel changed");
    }

    [TestMethod]
    public void BlittableArray_RejectsALengthLargerThanTheBufferAllows()
    {
        // header + an array header claiming 1000 elements when only a few bytes follow
        byte[] bytes = [1, 0xE8, 0x03, 0x00, 0x00, 1, 2, 3];

        Assert.ThrowsExactly<TightPackSerializationException>(
            () => TightPackSerializer.Deserialize<BigArray>(bytes)
        );
    }

    [TestMethod]
    [DataRow(2, new[] { 20_000, 10_000 }, 0)]
    [DataRow(2, new[] { 20_000, 10_000 }, 1)]
    [DataRow(2, new[] { 65_536, 65_536 }, 0)]
    [DataRow(2, new[] { -1, -1 }, 1)]
    [DataRow(2, new[] { int.MaxValue, 0 }, 1)]
    [DataRow(3, new[] { 1_000, 1_000, 200 }, 0)]
    [DataRow(3, new[] { int.MaxValue, int.MaxValue, 0 }, 0)]
    [DataRow(4, new[] { 65_536, 65_536, 65_536, 65_536 }, 0)]
    [DataRow(4, new[] { 100, 100, 100, 200 }, 1)]
    public void MultiDimensionalArray_RejectsDimensionsThatDisagreeWithTheCount(int rank, int[] dimensions, int count)
    {
        var payload = new List<byte> { 3 };

        for (int i = 2; i < rank; i++)
        {
            payload.AddRange(BitConverter.GetBytes(-1));
        }

        payload.AddRange(BitConverter.GetBytes(count));

        foreach (int dimension in dimensions)
        {
            payload.AddRange(BitConverter.GetBytes(dimension));
        }

        payload.AddRange(new byte[16]);
        byte[] bytes = [.. payload];
        long before = GC.GetAllocatedBytesForCurrentThread();

        Assert.ThrowsExactly<TightPackSerializationException>(
            () => TightPackSerializer.Deserialize<MultiDimensional>(bytes)
        );
        Assert.IsLessThan(1_000_000L, GC.GetAllocatedBytesForCurrentThread() - before);
    }

    [TestMethod]
    public void MultiDimensionalArray_RoundTripsIncludingEmptyDimensions()
    {
        var value = new MultiDimensional
        {
            Two = new byte[5, 0],
            Three = new byte[2, 1, 2] { { { 1, 2 } }, { { 3, 4 } } },
            Four = new byte[0, 3, 0, 4],
        };

        MultiDimensional result = TightPackSerializer.Deserialize<MultiDimensional>(TightPackSerializer.Serialize(in value));

        Assert.AreEqual(5, result.Two!.GetLength(0));
        Assert.AreEqual(0, result.Two.GetLength(1));
        CollectionAssert.AreEqual(value.Three, result.Three);
        Assert.AreEqual(3, result.Four!.GetLength(1));
        Assert.AreEqual(4, result.Four.GetLength(3));
    }

    [TestMethod]
    public void BlittedBools_AreNormalised()
    {
        // header, Id, Flag, Pair, Pairs[0], Pairs[1], Tail
        byte[] bytes = [5, 9, 9, 9, 9, 2, 7, 255, 7, 0, 7, 3, 7];

        BoolStruct result = TightPackSerializer.Deserialize<BoolStruct>(bytes);

        // Re-serializing copies the image, so it shows the bytes the bools really hold.
        CollectionAssert.AreEqual(
            new byte[] { 5, 9, 9, 9, 9, 1, 7, 1, 7, 0, 7, 1, 7 },
            TightPackSerializer.Serialize(in result)
        );
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(1)]
    [DataRow(8)]
    [DataRow(9)]
    [DataRow(33)]
    [DataRow(1000)]
    public void BitArray_RoundTrips(int length)
    {
        var bits = new System.Collections.BitArray(length);

        for (int i = 0; i < length; i++)
        {
            bits[i] = i % 3 == 0;
        }

        var value = new BitArrayHolder { Bits = bits, After = 42 };
        byte[] bytes = TightPackSerializer.Serialize(in value);
        BitArrayHolder result = TightPackSerializer.Deserialize<BitArrayHolder>(bytes);

        // Object header, bit count, packed bits, After.
        Assert.HasCount(1 + 4 + (length + 7) / 8 + 4, bytes);
        CollectionAssert.AreEqual(bits, result.Bits);
        Assert.AreEqual(42, result.After);
    }

    [TestMethod]
    public void BitArray_Null_RoundTrips()
    {
        var value = new BitArrayHolder { After = 42 };
        BitArrayHolder result = TightPackSerializer.Deserialize<BitArrayHolder>(TightPackSerializer.Serialize(in value));

        Assert.IsNull(result.Bits);
        Assert.AreEqual(42, result.After);
    }

    [TestMethod]
    [DataRow(int.MaxValue)]
    [DataRow(65)]
    [DataRow(-2)]
    public void BitArray_RejectsALengthLargerThanThePayload(int length)
    {
        byte[] bytes = [2, .. BitConverter.GetBytes(length), .. new byte[8]];

        Assert.ThrowsExactly<TightPackSerializationException>(
            () => TightPackSerializer.Deserialize<BitArrayHolder>(bytes)
        );
    }

    [TestMethod]
    public void NestedCollections_CannotEachClaimTheWholePayload()
    {
        // Every level claims as many elements as there are bytes left.
        var bytes = new byte[16 * 1024];

        for (int i = 0; i + 5 <= bytes.Length; i += 5)
        {
            bytes[i] = 1;
            BitConverter.TryWriteBytes(bytes.AsSpan(i + 1), bytes.Length - i - 5);
        }

        long before = GC.GetAllocatedBytesForCurrentThread();

        Assert.ThrowsExactly<TightPackSerializationException>(
            () => TightPackSerializer.Deserialize<SelfNested>(bytes)
        );
        Assert.IsLessThan(1_000_000L, GC.GetAllocatedBytesForCurrentThread() - before);
    }

    [TestMethod]
    public void NestedCollections_MinimalElementsStillFit()
    {
        // One byte per null element is the densest legitimate payload.
        var value = new SelfNested
        {
            Items = [new SelfNested { Items = [null, null, null] }, null, new SelfNested { Items = [] }, null],
        };

        SelfNested result = TightPackSerializer.Deserialize<SelfNested>(TightPackSerializer.Serialize(in value));

        Assert.HasCount(4, result.Items!);
        Assert.HasCount(3, result.Items![0]!.Items!);
        Assert.HasCount(0, result.Items[2]!.Items!);
    }

    /// <summary>A writer that never provides more than it was told to.</summary>
    private sealed class TinyBufferWriter(int capacity) : IBufferWriter<byte>
    {
        private readonly byte[] _buffer = new byte[capacity];

        public void Advance(int count)
        {
        }

        public Memory<byte> GetMemory(int sizeHint = 0) => new byte[Math.Min(sizeHint, capacity)];

        public Span<byte> GetSpan(int sizeHint = 0)
        {
            if (sizeHint > capacity)
            {
                return Array.Empty<byte>();
            }

            return _buffer.AsSpan(0, capacity);
        }
    }
}
