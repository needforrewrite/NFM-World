using System.Runtime.CompilerServices;

namespace NFMWorldLibrary.Anticheat;

/// <summary>
/// Keeps gameplay values out of plain sight of memory scanners. Values are multiplied by an odd
/// per-process key: zero stays zero, so <c>default</c> and equality keep working.
/// </summary>
internal static class MaskKey
{
    private static readonly ulong Key = AnticheatRuntime.Client.MemoryKey | 1;
    private static readonly ulong Inverse = Invert(Key);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong Mask(long value) => unchecked((ulong)value * Key);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long Unmask(ulong value) => unchecked((long)(value * Inverse));

    // Newton's iteration doubles the correct low bits: 5, 10, 20, 40, 80.
    internal static ulong Invert(ulong key)
    {
        unchecked
        {
            var inverse = (key * 3) ^ 2;
            for (var i = 0; i < 4; i++)
                inverse *= 2 - key * inverse;

            return inverse;
        }
    }
}

internal readonly record struct MaskedInt
{
    private readonly ulong _value;

    private MaskedInt(int value) => _value = MaskKey.Mask(value);

    public static implicit operator MaskedInt(int value) => new(value);
    public static implicit operator int(MaskedInt masked) => (int)MaskKey.Unmask(masked._value);
}

internal readonly record struct MaskedFixed
{
    private readonly ulong _value;

    private MaskedFixed(fix64 value) => _value = MaskKey.Mask(value.rawValue);

    public static implicit operator MaskedFixed(fix64 value) => new(value);
    public static implicit operator fix64(MaskedFixed masked) => fix64.FromRaw(MaskKey.Unmask(masked._value));
}
