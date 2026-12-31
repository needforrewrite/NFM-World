using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Text;

namespace TightPack;

/// <summary>
/// Predicates and bit tricks behind <see cref="GenerateType.Compact"/>.
/// </summary>
/// <remarks>
/// Integers use a prefix varint: the number of trailing zero bits in the first byte, plus one, is the
/// encoded length, so a value is read with one shift instead of a loop, and 64 bits take nine bytes at
/// most rather than LEB128's ten. Signed integers are zigzagged first.
/// </remarks>
public static class TightPackCompact
{
    /// <summary>Flags per bitset word: a prefix varint holds exactly 56 bits in eight bytes.</summary>
    public const int FlagsPerWord = 56;

    // IsSet compares bits, not values: -0.0 and 0.00m equal zero but must survive a round trip.

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsSet(byte value) => value != 0;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsSet(sbyte value) => value != 0;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsSet(char value) => value != 0;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsSet(short value) => value != 0;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsSet(ushort value) => value != 0;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsSet(int value) => value != 0;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsSet(uint value) => value != 0;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsSet(long value) => value != 0;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsSet(ulong value) => value != 0;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsSet(Int128 value) => value != Int128.Zero;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsSet(UInt128 value) => value != UInt128.Zero;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsSet(float value) => BitConverter.SingleToUInt32Bits(value) != 0;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsSet(double value) => BitConverter.DoubleToUInt64Bits(value) != 0;

    public static bool IsSet(decimal value)
    {
        Span<int> bits = stackalloc int[4];
        decimal.GetBits(value, bits);

        return (bits[0] | bits[1] | bits[2] | bits[3]) != 0;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsSet(Guid value) => value != Guid.Empty;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsSet(DateTime value) => value.ToBinary() != 0;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsSet(TimeSpan value) => value.Ticks != 0;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsSet(DateOnly value) => value.DayNumber != 0;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsSet(TimeOnly value) => value.Ticks != 0;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsSet(Rune value) => value.Value != 0;

    /// <summary>
    /// True when the bit-reversed varint is shorter than four raw bytes. Reversed, the zero tail of a
    /// round number's mantissa becomes leading zeros; three bytes hold 21 bits, so 11 have to be zero.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsShort(float value) => (BitConverter.SingleToUInt32Bits(value) & 0x7FF) == 0;

    /// <summary>The same for eight raw bytes: seven bytes hold 49 bits.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsShort(double value) => (BitConverter.DoubleToUInt64Bits(value) & 0x7FFF) == 0;

    /// <summary>A difference of two floats' bits, short enough to be worth a varint.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsShort(uint difference) => difference < 1u << 21;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsShort(ulong difference) => difference < 1UL << 49;

    /// <summary>Continues the line through the last two values.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long Predict(long previous, long beforePrevious) =>
        unchecked(previous + (previous - beforePrevious));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint Xor(float value, float previous) =>
        BitConverter.SingleToUInt32Bits(value) ^ BitConverter.SingleToUInt32Bits(previous);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong Xor(double value, double previous) =>
        BitConverter.DoubleToUInt64Bits(value) ^ BitConverter.DoubleToUInt64Bits(previous);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float Xor(uint difference, float previous) =>
        BitConverter.UInt32BitsToSingle(difference ^ BitConverter.SingleToUInt32Bits(previous));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double Xor(ulong difference, double previous) =>
        BitConverter.UInt64BitsToDouble(difference ^ BitConverter.DoubleToUInt64Bits(previous));

    // Narrow a value rebuilt from a prediction. Only a corrupt payload leaves the range.

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static byte ToByte(long value) => (byte)CheckRange(value, byte.MinValue, byte.MaxValue, "Byte");

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static sbyte ToSByte(long value) => (sbyte)CheckRange(value, sbyte.MinValue, sbyte.MaxValue, "SByte");

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static char ToChar(long value) => (char)CheckRange(value, char.MinValue, char.MaxValue, "Char");

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static short ToInt16(long value) => (short)CheckRange(value, short.MinValue, short.MaxValue, "Int16");

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ushort ToUInt16(long value) => (ushort)CheckRange(value, ushort.MinValue, ushort.MaxValue, "UInt16");

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int ToInt32(long value) => (int)CheckRange(value, int.MinValue, int.MaxValue, "Int32");

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint ToUInt32(long value) => (uint)CheckRange(value, uint.MinValue, uint.MaxValue, "UInt32");

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long ToInt64(long value) => value;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong ToUInt64(long value) => unchecked((ulong)value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static long CheckRange(long value, long min, long max, string type)
    {
        if (value < min || value > max)
        {
            TightPackSerializationException.ThrowVarIntRange(type);
        }

        return value;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static ulong ZigZag(long value) => (ulong)((value << 1) ^ (value >> 63));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static long UnZigZag(ulong value) => (long)(value >> 1) ^ -(long)(value & 1);

    internal static ulong ReverseBits(ulong value)
    {
        value = ((value >> 1) & 0x5555555555555555) | ((value & 0x5555555555555555) << 1);
        value = ((value >> 2) & 0x3333333333333333) | ((value & 0x3333333333333333) << 2);
        value = ((value >> 4) & 0x0F0F0F0F0F0F0F0F) | ((value & 0x0F0F0F0F0F0F0F0F) << 4);

        return BinaryPrimitives.ReverseEndianness(value);
    }

    /// <summary>The bytes a value of at most 56 bits takes.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int ShortLength(ulong value) => (BitOperations.Log2(value | 1) + 7) / 7;
}
