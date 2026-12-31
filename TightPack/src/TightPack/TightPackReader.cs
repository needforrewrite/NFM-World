using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Unicode;
using static TightPack.TightPackCode;

namespace TightPack;

/// <summary>
/// Reads the TightPack wire format from a contiguous buffer.
/// </summary>
/// <remarks>
/// Every read is bounded: <see cref="GetSpan"/> throws rather than letting a length from the payload
/// index past the end, and lengths are always checked against the remaining bytes before they are
/// used to size an allocation. Nothing here reinterprets memory except <see cref="ReadBlittable{T}"/>,
/// which is generated only for structs with a proven padding-free layout.
/// </remarks>
public ref struct TightPackReader(ReadOnlySpan<byte> buffer, TightPackReaderState? state = null)
{
    private readonly ReadOnlySpan<byte> _buffer = buffer;
    private int _position = 0;
    private int _depth = 0;
    private int _claimable = buffer.Length;
    private TightPackReaderState? _state = state;

    public int Consumed => _position;

    public int Remaining => _buffer.Length - _position;

    public TightPackReaderState State => _state ??= new TightPackReaderState();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private ReadOnlySpan<byte> GetSpan(int sizeHint)
    {
        if ((uint)sizeHint > (uint)(_buffer.Length - _position))
        {
            TightPackSerializationException.ThrowOutOfRange(sizeHint, _buffer.Length - _position);
        }

        ReadOnlySpan<byte> span = _buffer.Slice(_position, sizeHint);
        _position += sizeHint;

        return span;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Skip(int count)
    {
        if ((uint)count > (uint)(_buffer.Length - _position))
        {
            TightPackSerializationException.ThrowOutOfRange(count, _buffer.Length - _position);
        }

        _position += count;
    }

    /// <summary>Reads <paramref name="length"/> raw bytes, advancing the reader, with no length prefix.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ReadOnlySpan<byte> ReadRawBytes(int length) => GetSpan(length);

    // ----- headers -----

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryReadObjectHeader(out byte memberCount)
    {
        memberCount = GetSpan(1)[0];

        return memberCount != NullObject;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryReadUnionHeader(out ushort tag)
    {
        byte first = GetSpan(1)[0];

        if (first < WideTag)
        {
            tag = first;

            return true;
        }

        if (first == WideTag)
        {
            tag = BinaryPrimitives.ReadUInt16LittleEndian(GetSpan(2));

            return true;
        }

        tag = 0;

        return false;
    }

    /// <summary>
    /// The header for a collection whose elements are smaller than a byte. The one-byte-per-element
    /// bound <see cref="TryReadCollectionHeader"/> relies on does not hold there, so the caller is
    /// responsible for validating the length it receives.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryReadPackedCollectionHeader(out int length)
    {
        length = BinaryPrimitives.ReadInt32LittleEndian(GetSpan(4));

        if (length == NullCollection)
        {
            return false;
        }

        if (length < 0)
        {
            TightPackSerializationException.ThrowMessage($"Invalid collection length {length}.");
        }

        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryReadCollectionHeader(out int length)
    {
        length = BinaryPrimitives.ReadInt32LittleEndian(GetSpan(4));

        if (length == NullCollection)
        {
            return false;
        }

        if (length < 0)
        {
            TightPackSerializationException.ThrowMessage($"Invalid collection length {length}.");
        }

        ClaimElements(length);

        return true;
    }

    /// <summary>
    /// Refuses a length the payload is too small for, so that it is safe to size an allocation with.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void ClaimElements(int length)
    {
        // Each element costs at least one byte, so a length larger than the remaining buffer is
        // corrupt data and must not be used to size an allocation.

        if (length > Remaining)
        {
            TightPackSerializationException.ThrowInvalidCollection(length, Remaining);
        }

        // Nested collections cannot share those bytes, so all lengths in a message together are
        // bounded by its size. Without this, each nesting level could claim the whole remainder.

        if (length > _claimable)
        {
            TightPackSerializationException.ThrowTooManyElements(length, _claimable);
        }

        _claimable -= length;
    }

    // ----- scalars -----
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool ReadBoolean() => GetSpan(1)[0] != 0;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public byte ReadByte() => GetSpan(1)[0];

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public sbyte ReadSByte() => (sbyte)GetSpan(1)[0];

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public char ReadChar() => (char)BinaryPrimitives.ReadUInt16LittleEndian(GetSpan(2));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public short ReadInt16() => BinaryPrimitives.ReadInt16LittleEndian(GetSpan(2));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ushort ReadUInt16() => BinaryPrimitives.ReadUInt16LittleEndian(GetSpan(2));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int ReadInt32() => BinaryPrimitives.ReadInt32LittleEndian(GetSpan(4));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public uint ReadUInt32() => BinaryPrimitives.ReadUInt32LittleEndian(GetSpan(4));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public long ReadInt64() => BinaryPrimitives.ReadInt64LittleEndian(GetSpan(8));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ulong ReadUInt64() => BinaryPrimitives.ReadUInt64LittleEndian(GetSpan(8));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public float ReadSingle() => BinaryPrimitives.ReadSingleLittleEndian(GetSpan(4));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public double ReadDouble() => BinaryPrimitives.ReadDoubleLittleEndian(GetSpan(8));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Half ReadHalf() => BitConverter.Int16BitsToHalf(BinaryPrimitives.ReadInt16LittleEndian(GetSpan(2)));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Int128 ReadInt128()
    {
        ReadOnlySpan<byte> span = GetSpan(16);
        ulong low = BinaryPrimitives.ReadUInt64LittleEndian(span);
        ulong high = BinaryPrimitives.ReadUInt64LittleEndian(span[8..]);

        return new Int128(high, low);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public UInt128 ReadUInt128()
    {
        ReadOnlySpan<byte> span = GetSpan(16);
        ulong low = BinaryPrimitives.ReadUInt64LittleEndian(span);
        ulong high = BinaryPrimitives.ReadUInt64LittleEndian(span[8..]);

        return new UInt128(high, low);
    }

    public decimal ReadDecimal()
    {
        ReadOnlySpan<byte> span = GetSpan(16);
        int lo = BinaryPrimitives.ReadInt32LittleEndian(span);
        int mid = BinaryPrimitives.ReadInt32LittleEndian(span[4..]);
        int hi = BinaryPrimitives.ReadInt32LittleEndian(span[8..]);
        int flags = BinaryPrimitives.ReadInt32LittleEndian(span[12..]);

        return new decimal(lo, mid, hi, (flags & unchecked((int)0x80000000)) != 0, (byte)((flags >> 16) & 0xFF));
    }

    public Guid ReadGuid() => new(GetSpan(16));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public DateTime ReadDateTime() => DateTime.FromBinary(ReadInt64());

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public DateTimeOffset ReadDateTimeOffset()
    {
        long utcTicks = ReadInt64();
        int offsetMinutes = ReadInt32();

        if (offsetMinutes is < -14 * 60 or > 14 * 60)
        {
            TightPackSerializationException.ThrowMessage($"DateTimeOffset offset {offsetMinutes} minutes is out of range.");
        }

        try
        {
            return new DateTimeOffset(utcTicks, TimeSpan.Zero).ToOffset(TimeSpan.FromMinutes(offsetMinutes));
        }
        catch (ArgumentException e)
        {
            throw new TightPackSerializationException("DateTimeOffset payload is out of range.", e);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public TimeSpan ReadTimeSpan() => new(ReadInt64());

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public DateOnly ReadDateOnly() => DateOnly.FromDayNumber(ReadInt32());

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public TimeOnly ReadTimeOnly() => new(ReadInt64());

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Rune ReadRune() => new(ReadInt32());

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public TEnum ReadEnum<TEnum>()
        where TEnum : struct, Enum
    {
        TEnum value = default;

        switch (Unsafe.SizeOf<TEnum>())
        {
            case 1:
            {
                byte raw = ReadByte();

                return Unsafe.As<byte, TEnum>(ref raw);
            }
            case 2:
            {
                ushort raw = ReadUInt16();

                return Unsafe.As<ushort, TEnum>(ref raw);
            }
            case 4:
            {
                uint raw = ReadUInt32();

                return Unsafe.As<uint, TEnum>(ref raw);
            }
            case 8:
            {
                ulong raw = ReadUInt64();

                return Unsafe.As<ulong, TEnum>(ref raw);
            }
            default:
                TightPackSerializationException.ThrowMessage($"Unsupported enum size for {typeof(TEnum).Name}.");

                return value;
        }
    }

    // ----- strings -----

    public string? ReadString()
    {
        if (!TryReadCollectionHeader(out int byteLength))
        {
            return null;
        }

        if (byteLength == 0)
        {
            return string.Empty;
        }

        ReadOnlySpan<byte> utf8 = GetSpan(byteLength);

        return Encoding.UTF8.GetString(utf8);
    }

    /// <summary>
    /// Reads a UTF-16 payload written by <see cref="TightPackWriter{TBufferWriter}.WriteUtf16"/>.
    /// The length prefix is a byte count, so it must be even.
    /// </summary>
    public string? ReadUtf16String()
    {
        if (!TryReadCollectionHeader(out int byteLength))
        {
            return null;
        }

        if (byteLength == 0)
        {
            return string.Empty;
        }

        if ((byteLength & 1) != 0)
        {
            TightPackSerializationException.ThrowMessage(
                $"A UTF-16 payload must have an even byte length, was {byteLength}."
            );
        }

        ReadOnlySpan<byte> bytes = GetSpan(byteLength);

        return new string(MemoryMarshal.Cast<byte, char>(bytes));
    }

    /// <summary>Reads a UTF-8 payload without decoding it.</summary>
    public byte[]? ReadUtf8Bytes()
    {
        if (!TryReadCollectionHeader(out int byteLength))
        {
            return null;
        }

        return [.. GetSpan(byteLength)];
    }

    /// <summary>Reads a length-prefixed byte payload.</summary>
    public byte[]? ReadByteArray()
    {
        if (!TryReadCollectionHeader(out int byteLength))
        {
            return null;
        }

        if (byteLength == 0)
        {
            return [];
        }

        return [.. GetSpan(byteLength)];
    }

    /// <summary>Reads a length-prefixed byte payload into <paramref name="destination"/>.</summary>
    /// <exception cref="TightPackSerializationException">The payload does not fit the destination.</exception>
    public void ReadBytes(Span<byte> destination)
    {
        int length = BinaryPrimitives.ReadInt32LittleEndian(GetSpan(4));

        if (length < 0)
        {
            TightPackSerializationException.ThrowMessage($"Invalid byte payload length {length}.");
        }

        if (length > destination.Length)
        {
            TightPackSerializationException.ThrowInvalidCollection(length, destination.Length);
        }

        if (length != 0)
        {
            GetSpan(length).CopyTo(destination);
        }
    }

    // ----- compact encoding, see TightPackCompact -----

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ulong ReadCompactUInt64()
    {
        byte first = GetSpan(1)[0];

        return (first & 1) != 0 ? (ulong)first >> 1 : ReadLongCompact(first);
    }

    private ulong ReadLongCompact(byte first)
    {
        if (first == 0)
        {
            return BinaryPrimitives.ReadUInt64LittleEndian(GetSpan(8));
        }

        int length = BitOperations.TrailingZeroCount(first) + 1;
        ulong encoded;

        if (Remaining >= 7)
        {
            // Read eight bytes from the first one on, and drop what belongs to the next value.
            encoded = BinaryPrimitives.ReadUInt64LittleEndian(_buffer[(_position - 1)..]);
            encoded &= ulong.MaxValue >> (64 - 8 * length);
            _position += length - 1;
        }
        else
        {
            ReadOnlySpan<byte> rest = GetSpan(length - 1);
            encoded = first;

            for (int i = 0; i < rest.Length; i++)
            {
                encoded |= (ulong)rest[i] << (8 * (i + 1));
            }
        }

        return encoded >> length;
    }

    /// <summary>Reads one bitset word, of which only the low <paramref name="count"/> bits may be set.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ulong ReadCompactFlags(int count)
    {
        ulong flags = ReadCompactUInt64();

        if (flags >> count != 0)
        {
            TightPackSerializationException.ThrowMessage(
                $"The payload sets flags beyond the {count} its type declares, so it was written by a different one."
            );
        }

        return flags;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public long ReadCompactInt64() => TightPackCompact.UnZigZag(ReadCompactUInt64());

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public uint ReadCompactUInt32()
    {
        ulong value = ReadCompactUInt64();

        if (value > uint.MaxValue)
        {
            TightPackSerializationException.ThrowVarIntRange("UInt32");
        }

        return (uint)value;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int ReadCompactInt32() => ToInt32(ReadCompactInt64());

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ushort ReadCompactUInt16()
    {
        ulong value = ReadCompactUInt64();

        if (value > ushort.MaxValue)
        {
            TightPackSerializationException.ThrowVarIntRange("UInt16");
        }

        return (ushort)value;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public short ReadCompactInt16() => ToInt16(ReadCompactInt64());

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public char ReadCompactChar() => (char)ReadCompactUInt16();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public TimeSpan ReadCompactTimeSpan() => new(ReadCompactInt64());

    public DateOnly ReadCompactDateOnly() => DateOnly.FromDayNumber(unchecked((int)ReadCompactUInt32()));

    public TimeOnly ReadCompactTimeOnly() => new(unchecked((long)ReadCompactUInt64()));

    public Rune ReadCompactRune() => new(ReadCompactUInt32());

    public float ReadCompactSingle() =>
        BitConverter.UInt32BitsToSingle((uint)(TightPackCompact.ReverseBits(ReadCompactUInt32()) >> 32));

    public double ReadCompactDouble() =>
        BitConverter.UInt64BitsToDouble(TightPackCompact.ReverseBits(ReadCompactUInt64()));

    public decimal ReadCompactDecimal()
    {
        byte signAndScale = ReadByte();
        ulong low = ReadCompactUInt64();
        uint high = ReadCompactUInt32();

        return new decimal(
            unchecked((int)low),
            unchecked((int)(low >> 32)),
            unchecked((int)high),
            (signAndScale & 0x80) != 0,
            (byte)(signAndScale & 0x7F)
        );
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public long ReadCompactDeltaInt64(ref long previous) =>
        previous = unchecked(previous + ReadCompactInt64());

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ulong ReadCompactDeltaUInt64(ref long previous) => unchecked((ulong)ReadCompactDeltaInt64(ref previous));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int ReadCompactDeltaInt32(ref long previous) => ToInt32(ReadCompactDeltaInt64(ref previous));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public short ReadCompactDeltaInt16(ref long previous) => ToInt16(ReadCompactDeltaInt64(ref previous));

    public uint ReadCompactDeltaUInt32(ref long previous)
    {
        long value = ReadCompactDeltaInt64(ref previous);

        if ((ulong)value > uint.MaxValue)
        {
            TightPackSerializationException.ThrowVarIntRange("UInt32");
        }

        return (uint)value;
    }

    public ushort ReadCompactDeltaUInt16(ref long previous)
    {
        long value = ReadCompactDeltaInt64(ref previous);

        if ((ulong)value > ushort.MaxValue)
        {
            TightPackSerializationException.ThrowVarIntRange("UInt16");
        }

        return (ushort)value;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int ToInt32(long value)
    {
        if (value != (int)value)
        {
            TightPackSerializationException.ThrowVarIntRange("Int32");
        }

        return (int)value;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static short ToInt16(long value)
    {
        if (value != (short)value)
        {
            TightPackSerializationException.ThrowVarIntRange("Int16");
        }

        return (short)value;
    }

    /// <summary>Reads the length of a sequence whose elements take at least a byte. False means null.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryReadCompactLength(out int length)
    {
        if (!TryReadLength(out length))
        {
            return false;
        }

        ClaimElements(length);

        return true;
    }

    /// <summary>Reads a length without checking it against the payload.</summary>
    private bool TryReadLength(out int length)
    {
        ulong value = ReadCompactUInt64();

        if (value > (ulong)int.MaxValue + 1)
        {
            TightPackSerializationException.ThrowVarIntRange("a length");
        }

        length = (int)((long)value - 1);

        return value != 0;
    }

    public string? ReadCompactString()
    {
        if (!TryReadCompactLength(out int byteLength))
        {
            return null;
        }

        return Encoding.UTF8.GetString(GetSpan(byteLength));
    }

    public byte[]? ReadCompactBytes()
    {
        if (!TryReadCompactLength(out int length))
        {
            return null;
        }

        return [.. GetSpan(length)];
    }

    public bool[]? ReadCompactBooleanArray()
    {
        if (!TryReadLength(out int length))
        {
            return null;
        }

        // Taking the packed bytes first proves the length before it sizes the array.
        ReadOnlySpan<byte> packed = GetSpan((int)(((uint)length + 7) / 8));
        var values = new bool[length];

        for (int i = 0; i < values.Length; i++)
        {
            values[i] = (packed[i >> 3] & (1 << (i & 7))) != 0;
        }

        return values;
    }

    public List<bool>? ReadCompactBooleanList()
    {
        bool[]? values = ReadCompactBooleanArray();

        return values is null ? null : new List<bool>(values);
    }

    // ----- blitting (only for generator-proven padding-free structs) -----

    /// <summary>
    /// Reads the raw bytes of <typeparamref name="T"/>, which the generator proved has no padding.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public T ReadBlittable<T>()
        where T : unmanaged
    {
        int size = TightPackBlit.SizeOf<T>();
        ReadOnlySpan<byte> span = GetSpan(size);

        return MemoryMarshal.Read<T>(span);
    }

    public T[]? ReadBlittableArray<T>()
        where T : unmanaged
    {
        if (!TryReadCollectionHeader(out int length))
        {
            return null;
        }

        if (length == 0)
        {
            return [];
        }

        int byteCount = checked(length * TightPackBlit.SizeOf<T>());
        ReadOnlySpan<byte> source = GetSpan(byteCount);
        var values = new T[length];
        source.CopyTo(TightPackSpan.AsBytes(values.AsSpan()));

        return values;
    }

    /// <summary>Reads a padding-free struct's raw image of <paramref name="size"/> bytes.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public T ReadBlittable<T>(int size)
        where T : unmanaged
    {
        ReadOnlySpan<byte> span = GetSpan(size);

        return MemoryMarshal.Read<T>(span);
    }

    // ----- generated-type dispatch -----

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void ReadPackable<T>(ref T? value)
        where T : ITightPackable<T>
    {
        EnsureDepth(typeof(T));
        T.Deserialize(ref this, ref value!);
        _depth--;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void ReadValue<T>(ref T? value)
    {
        EnsureDepth(typeof(T));
        TightPackFormatterProvider.GetFormatter<T>().Deserialize(ref this, ref value);
        _depth--;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void ReadValueWithFormatter<T>(TightPackFormatter<T> formatter, ref T? value)
    {
        EnsureDepth(typeof(T));
        formatter.Deserialize(ref this, ref value);
        _depth--;
    }

    /// <summary>
    /// Reads a value whose type is only known at run time. See
    /// <see cref="TightPackWriter{TBufferWriter}.WriteValue(Type, object?)"/>.
    /// </summary>
    public void ReadValue(Type type, ref object? value)
    {
        ArgumentNullException.ThrowIfNull(type);
        EnsureDepth(type);
        TightPackFormatterProvider.GetUntypedFormatter(type).ReadUntyped(ref this, ref value);
        _depth--;
    }

    public T?[]? ReadPackableArray<T>()
        where T : ITightPackable<T>
    {
        if (!TryReadCollectionHeader(out int length))
        {
            return null;
        }

        if (length == 0)
        {
            return [];
        }

        var values = new T?[length];
        EnsureDepth(typeof(T));

        for (int i = 0; i < length; i++)
        {
            T.Deserialize(ref this, ref values[i]!);
        }

        _depth--;

        return values;
    }

    public List<T>? ReadPackableList<T>()
        where T : ITightPackable<T>
    {
        if (!TryReadCollectionHeader(out int length))
        {
            return null;
        }

        var values = new List<T>(length);
        EnsureDepth(typeof(T));

        for (int i = 0; i < length; i++)
        {
            T value = default!;
            T.Deserialize(ref this, ref value);
            values.Add(value);
        }

        _depth--;

        return values;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void EnsureDepth(Type type)
    {
        if (++_depth >= DepthLimit)
        {
            TightPackSerializationException.ThrowDepthLimit(type);
        }
    }

    // ----- varint -----

    public uint ReadVarUInt32()
    {
        uint result = 0;
        int shift = 0;

        while (true)
        {
            if (shift == 35)
            {
                TightPackSerializationException.ThrowMessage("Variable-length integer is longer than 5 bytes.");
            }

            byte b = GetSpan(1)[0];
            result |= (uint)(b & 0x7F) << shift;

            if ((b & 0x80) == 0)
            {
                return result;
            }

            shift += 7;
        }
    }

    // ----- circular reference support -----

    /// <summary>
    /// Reads the header of a circular-reference object. Returns false for a null payload; sets
    /// <paramref name="existing"/> and <paramref name="isReference"/> for a back-reference, which
    /// the caller must use instead of reading members.
    /// </summary>
    public bool TryReadObjectReferenceHeader(out byte memberCount, out object? existing, out bool isReference)
    {
        byte header = GetSpan(1)[0];
        memberCount = 0;
        existing = null;
        isReference = false;

        if (header == NullObject)
        {
            return false;
        }

        if (header == ReferenceId)
        {
            uint id = ReadVarUInt32();

            if (_state is null || !_state.TryGetObject(id, out existing))
            {
                TightPackSerializationException.ThrowMessage(
                    $"Reference id {id} was not written earlier in this stream."
                );
            }

            isReference = true;

            return true;
        }

        // The writer follows a fresh header with the id it assigned; ids are implicit in
        // registration order here, so the value is consumed and discarded.
        ReadVarUInt32();
        memberCount = header;

        return true;
    }
}
