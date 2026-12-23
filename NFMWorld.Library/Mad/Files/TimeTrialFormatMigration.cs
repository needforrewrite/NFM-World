using System.Buffers.Binary;
using TightPack;

namespace NFMWorldLibrary.Files;

/// <summary>
/// Migrates time-trial payloads written before BitFlags became version tolerant and before
/// CarFrame recorded wheel angles. Legacy CarFrames have a 13-member header and a sequential
/// 18- or 19-member BitFlags; the current struct has 15 members and a tolerant Values-only BitFlags.
/// </summary>
internal static class TimeTrialFormatMigration
{
    private const byte LegacyCarFrameHeader = 13;
    private const byte CurrentCarFrameHeader = 15;
    private const int LegacyCarFramePrefixSize = 248;
    private const int CameraAnglesSize = 16;
    private const int WheelAnglesSize = 48;
    private const byte LegacyBitFlagsHeaderBeforeDrowned = 18;
    private const byte LegacyBitFlagsHeaderWithDrowned = 19;
    private const int CurrentBitFlagsSize = 6; // header, length, Nibble<uint> value
    private const int CurrentCarFrameSize = 1
                                            + LegacyCarFramePrefixSize
                                            + CurrentBitFlagsSize
                                            + CameraAnglesSize
                                            + WheelAnglesSize;

    public static byte[]? ConvertIfNeeded(ReadOnlySpan<byte> data)
    {
        if (data.Length < 2)
            return null;

        var pos = 0;
        var header = data[pos++];

        if (header == TightPackCode.NullObject || header == TightPackCode.ReferenceId)
            return null;

        SkipVarUInt(data, ref pos); // object reference id
        var prefixEnd = pos;
        var members = new (int Start, int Length)[header];
        byte[]? convertedDemo = null;

        for (var i = 0; i < header; i++)
        {
            var length = ReadLength(data, ref pos);
            var start = pos;

            if (length > data.Length - pos)
                TightPackSerializationException.ThrowOutOfRange(length, data.Length - pos);

            if (i == 2)
                convertedDemo = ConvertDemo(data.Slice(start, length));

            members[i] = (start, length);
            pos += length;
        }

        if (pos != data.Length)
            TightPackSerializationException.ThrowMessage("Legacy time-trial payload has trailing data.");

        if (convertedDemo is null)
            return null;

        using var output = new MemoryStream(data.Length + 64);
        output.Write(data[..prefixEnd]);

        for (var i = 0; i < header; i++)
        {
            var (start, length) = members[i];
            var converted = i == 2 ? convertedDemo : null;
            WriteLength(output, (uint)(converted?.Length ?? length));

            if (converted is not null)
                output.Write(converted);
            else
                output.Write(data.Slice(start, length));
        }

        return output.ToArray();
    }

    private static byte[]? ConvertDemo(ReadOnlySpan<byte> demo)
    {
        if (demo.Length == 0)
            return null;

        var pos = 0;
        var header = demo[pos++];

        if (header == TightPackCode.NullObject || header == TightPackCode.ReferenceId)
            return null;

        var members = new (int Start, int Length)[header];
        byte[]? convertedTicks = null;

        for (var i = 0; i < header; i++)
        {
            var length = ReadLength(demo, ref pos);
            var start = pos;

            if (length > demo.Length - pos)
                TightPackSerializationException.ThrowOutOfRange(length, demo.Length - pos);

            if (i == 0)
                convertedTicks = ConvertTicks(demo.Slice(start, length));

            members[i] = (start, length);
            pos += length;
        }

        if (pos != demo.Length)
            TightPackSerializationException.ThrowMessage("Legacy demo payload has trailing data.");

        if (convertedTicks is null)
            return null;

        using var output = new MemoryStream(demo.Length + 64);
        output.WriteByte(header);

        for (var i = 0; i < header; i++)
        {
            var (start, length) = members[i];
            var converted = i == 0 ? convertedTicks : null;
            WriteLength(output, (uint)(converted?.Length ?? length));

            if (converted is not null)
                output.Write(converted);
            else
                output.Write(demo.Slice(start, length));
        }

        return output.ToArray();
    }

    private static byte[]? ConvertTicks(ReadOnlySpan<byte> ticks)
    {
        if (ticks.Length < 4)
            return null;

        var count = BinaryPrimitives.ReadInt32LittleEndian(ticks);

        if (count <= 0)
            return null;

        var pos = 4;
        if ((uint)pos >= (uint)ticks.Length)
            TightPackSerializationException.ThrowMessage("Legacy time-trial ticks list is empty.");

        if (ticks[pos] != LegacyCarFrameHeader)
            return null;

        var minimumFrame = 1 + LegacyCarFramePrefixSize + 1 + 4 + 16 + (LegacyBitFlagsHeaderBeforeDrowned - 1);
        if (count > (ticks.Length - 4) / minimumFrame)
            TightPackSerializationException.ThrowMessage("Legacy time-trial ticks list is truncated.");

        using var output = new MemoryStream(ticks.Length + 64);
        Span<byte> countBytes = stackalloc byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(countBytes, count);
        output.Write(countBytes);

        Span<byte> frame = stackalloc byte[CurrentCarFrameSize];

        for (var i = 0; i < count; i++)
        {
            if ((uint)pos >= (uint)ticks.Length || ticks[pos++] != LegacyCarFrameHeader)
                TightPackSerializationException.ThrowMessage("Legacy CarFrame header mismatch.");

            var available = ticks.Length - pos;
            if (available < LegacyCarFramePrefixSize + 1 + 4)
                TightPackSerializationException.ThrowOutOfRange(LegacyCarFramePrefixSize + 1 + 4, available);

            var prefixStart = pos;
            var bitFlagsStart = prefixStart + LegacyCarFramePrefixSize;
            var bitFlagsHeader = ticks[bitFlagsStart];

            if (bitFlagsHeader != LegacyBitFlagsHeaderBeforeDrowned && bitFlagsHeader != LegacyBitFlagsHeaderWithDrowned)
            {
                TightPackSerializationException.ThrowMessage(
                    $"Unexpected BitFlags header {bitFlagsHeader} in a legacy recording."
                );
            }

            var valuesStart = bitFlagsStart + 1;
            var cameraStart = valuesStart + 4 + (bitFlagsHeader - 1);

            if (cameraStart > ticks.Length - CameraAnglesSize)
                TightPackSerializationException.ThrowOutOfRange(CameraAnglesSize, ticks.Length - cameraStart);

            var values = BinaryPrimitives.ReadUInt32LittleEndian(ticks.Slice(valuesStart, 4));

            frame.Clear();
            frame[0] = CurrentCarFrameHeader;
            ticks.Slice(prefixStart, LegacyCarFramePrefixSize).CopyTo(frame[1..]);

            var newBitFlags = 1 + LegacyCarFramePrefixSize;
            frame[newBitFlags] = 1; // VersionTolerant BitFlags: one member, Values
            frame[newBitFlags + 1] = 4;
            BinaryPrimitives.WriteUInt32LittleEndian(frame.Slice(newBitFlags + 2, 4), values);

            ticks.Slice(cameraStart, CameraAnglesSize).CopyTo(frame.Slice(newBitFlags + CurrentBitFlagsSize, CameraAnglesSize));
            output.Write(frame);
            pos = cameraStart + CameraAnglesSize;
        }

        if (pos != ticks.Length)
            TightPackSerializationException.ThrowMessage("Legacy time-trial ticks list has trailing data.");

        return output.ToArray();
    }

    private static int ReadLength(ReadOnlySpan<byte> data, ref int pos)
    {
        var length = ReadVarUInt32(data, ref pos);
        if (length > int.MaxValue)
            TightPackSerializationException.ThrowMessage("Legacy time-trial member is too large.");

        return (int)length;
    }

    private static void SkipVarUInt(ReadOnlySpan<byte> data, ref int pos) => ReadVarUInt32(data, ref pos);

    private static uint ReadVarUInt32(ReadOnlySpan<byte> data, ref int pos)
    {
        uint result = 0;
        var shift = 0;

        while (true)
        {
            if ((uint)pos >= (uint)data.Length)
                TightPackSerializationException.ThrowOutOfRange(1, data.Length);

            if (shift == 35)
                TightPackSerializationException.ThrowMessage("Variable-length integer is longer than 5 bytes.");

            var value = data[pos++];
            result |= (uint)(value & 0x7F) << shift;

            if ((value & 0x80) == 0)
                return result;

            shift += 7;
        }
    }

    private static void WriteLength(Stream output, uint length)
    {
        while (length >= 0x80)
        {
            output.WriteByte((byte)((length & 0x7F) | 0x80));
            length >>= 7;
        }

        output.WriteByte((byte)length);
    }
}
