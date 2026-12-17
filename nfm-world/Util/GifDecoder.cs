namespace NFMWorld.Util;

internal sealed record GifFrame(byte[] Rgba, int DelayMs);

/// Minimal GIF89a decoder for chat smilies: full-canvas composited frames with
/// disposal handling, returned as straight-alpha RGBA (callers premultiply).
internal static class GifDecoder
{
    public static bool TryDecode(byte[] data, out int width, out int height, out List<GifFrame> frames)
    {
        width = 0;
        height = 0;
        frames = [];

        try
        {
            return Decode(data, out width, out height, out frames);
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static bool Decode(byte[] data, out int width, out int height, out List<GifFrame> frames)
    {
        frames = [];
        width = 0;
        height = 0;

        if (data.Length < 14 || data[0] != (byte)'G' || data[1] != (byte)'I' || data[2] != (byte)'F' || data[3] != (byte)'8')
            return false;

        width = Le16(data, 6);
        height = Le16(data, 8);

        if (width <= 0 || height <= 0 || width > 512 || height > 512)
            return false;

        var packed = data[10];
        var pos = 13;
        byte[]? globalPalette = null;

        if ((packed & 0x80) != 0)
        {
            var size = 3 * (1 << ((packed & 7) + 1));
            globalPalette = data[pos..(pos + size)];
            pos += size;
        }

        var canvas = new byte[width * height * 4];
        byte[]? snapshot = null;
        var delayHundredths = 0;
        var disposal = 0;
        var transparentIndex = -1;

        while (pos < data.Length)
        {
            var marker = data[pos];

            if (marker == 0x3B)
                break;

            if (marker == 0x21)
            {
                if (data[pos + 1] == 0xF9)
                {
                    var flags = data[pos + 3];
                    disposal = (flags >> 2) & 7;
                    transparentIndex = (flags & 1) != 0 ? data[pos + 6] : -1;
                    delayHundredths = Le16(data, pos + 4);
                }

                pos = SkipSubBlocks(data, pos + 2);

                continue;
            }

            if (marker != 0x2C)
                return false;

            var left = Le16(data, pos + 1);
            var top = Le16(data, pos + 3);
            var frameWidth = Le16(data, pos + 5);
            var frameHeight = Le16(data, pos + 7);
            var imagePacked = data[pos + 9];
            pos += 10;

            var palette = globalPalette;

            if ((imagePacked & 0x80) != 0)
            {
                var size = 3 * (1 << ((imagePacked & 7) + 1));
                palette = data[pos..(pos + size)];
                pos += size;
            }

            if (palette is null || frameWidth == 0 || frameHeight == 0)
                return false;

            var interlaced = (imagePacked & 0x40) != 0;
            var minimumCodeSize = data[pos];
            pos++;
            var compressed = new List<byte>();

            while (true)
            {
                var blockSize = data[pos++];

                if (blockSize == 0)
                    break;
                compressed.AddRange(data.AsSpan(pos, blockSize));
                pos += blockSize;
            }

            var indices = LzwDecode(compressed.ToArray(), minimumCodeSize, frameWidth * frameHeight);

            if (indices is null)
                return false;

            if (disposal == 3)
                snapshot = (byte[])canvas.Clone();

            for (var row = 0; row < frameHeight; row++)
            {
                var actualRow = interlaced ? InterlaceRow(row, frameHeight) : row;
                var canvasY = top + actualRow;

                if (canvasY >= height)
                    continue;

                for (var x = 0; x < frameWidth; x++)
                {
                    var canvasX = left + x;

                    if (canvasX >= width)
                        continue;
                    var index = indices[row * frameWidth + x];

                    if (index == transparentIndex)
                        continue;
                    var paletteOffset = index * 3;

                    if (paletteOffset + 2 >= palette.Length)
                        continue;
                    var dst = (canvasY * width + canvasX) * 4;
                    canvas[dst] = palette[paletteOffset];
                    canvas[dst + 1] = palette[paletteOffset + 1];
                    canvas[dst + 2] = palette[paletteOffset + 2];
                    canvas[dst + 3] = 255;
                }
            }

            var delayMs = delayHundredths == 0 ? 100 : Math.Max(delayHundredths * 10, 50);
            frames.Add(new GifFrame((byte[])canvas.Clone(), delayMs));

            if (disposal == 2)
            {
                for (var y = top; y < Math.Min(top + frameHeight, height); y++)
                for (var x = left; x < Math.Min(left + frameWidth, width); x++)
                    Array.Clear(canvas, (y * width + x) * 4, 4);
            }
            else if (disposal == 3 && snapshot is not null)
            {
                canvas = snapshot;
                snapshot = null;
            }

            delayHundredths = 0;
            disposal = 0;
            transparentIndex = -1;
        }

        return frames.Count > 0;
    }

    private static int Le16(byte[] data, int offset) => data[offset] | (data[offset + 1] << 8);

    private static int SkipSubBlocks(byte[] data, int pos)
    {
        while (pos < data.Length)
        {
            var size = data[pos++];

            if (size == 0)
                break;
            pos += size;
        }

        return pos;
    }

    private static int InterlaceRow(int storedRow, int height)
    {
        var row = storedRow;

        foreach (var (start, step) in new[] { (0, 8), (4, 8), (2, 4), (1, 2) })
        {
            var count = 0;

            for (var y = start; y < height; y += step)
            {
                if (count == row)
                    return y;
                count++;
            }
        }

        return row;
    }

    private static byte[]? LzwDecode(byte[] data, int minimumCodeSize, int expected)
    {
        if (minimumCodeSize < 2 || minimumCodeSize > 8)
            return null;

        var clearCode = 1 << minimumCodeSize;
        var endCode = clearCode + 1;
        var dictionary = new List<byte[]>();
        var output = new List<byte>(expected);

        void Reset()
        {
            dictionary.Clear();
            for (var i = 0; i < clearCode; i++)
                dictionary.Add([(byte)i]);
            dictionary.Add([]);
            dictionary.Add([]);
        }

        Reset();
        var codeSize = minimumCodeSize + 1;
        byte[]? previous = null;
        var bitBuffer = 0;
        var bitCount = 0;
        var bytePos = 0;

        int ReadCode()
        {
            while (bitCount < codeSize)
            {
                if (bytePos >= data.Length)
                    return -1;
                bitBuffer |= data[bytePos++] << bitCount;
                bitCount += 8;
            }

            var code = bitBuffer & ((1 << codeSize) - 1);
            bitBuffer >>= codeSize;
            bitCount -= codeSize;

            return code;
        }

        while (true)
        {
            var code = ReadCode();

            if (code < 0)
                break;

            if (code == clearCode)
            {
                Reset();
                codeSize = minimumCodeSize + 1;
                previous = null;

                continue;
            }

            if (code == endCode)
                break;

            byte[] entry;

            if (code < dictionary.Count && dictionary[code].Length > 0)
            {
                entry = dictionary[code];
            }
            else if (code == dictionary.Count && previous is not null)
            {
                entry = [ .. previous, previous[0]];
            }
            else
            {
                return null;
            }

            output.AddRange(entry);

            if (output.Count >= expected)
                break;

            if (previous is not null)
            {
                dictionary.Add([ .. previous, entry[0]]);
                if (dictionary.Count == (1 << codeSize) && codeSize < 12)
                    codeSize++;
            }

            previous = entry;
        }

        return output.Count >= expected ? output.ToArray() : null;
    }
}
