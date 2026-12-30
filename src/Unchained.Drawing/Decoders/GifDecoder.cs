using System.Buffers.Binary;

namespace Unchained.Drawing.Decoders;

/// <summary>
///     Minimal GIF decoder (87a and 89a) that returns the first frame. Transparent pixels keep their palette colour,
///     and the screen area outside the frame is black.
/// </summary>
internal static class GifDecoder
{
    private static readonly (int FirstRow, int Step)[] SequentialPass = [(0, 1)];
    private static readonly (int FirstRow, int Step)[] InterlacedPasses = [(0, 8), (4, 8), (2, 4), (1, 2)];

    internal static bool IsGif(ReadOnlySpan<byte> bytes) =>
        bytes.Length >= 6
        && bytes[0] == 'G' && bytes[1] == 'I' && bytes[2] == 'F' && bytes[3] == '8'
        && (bytes[4] is (byte)'7' or (byte)'9') && bytes[5] == 'a';

    internal static byte[]? TryDecodeToRgb(ReadOnlySpan<byte> bytes, out int width, out int height)
    {
        width = 0;
        height = 0;

        if (bytes.Length < 13)
            return null;
        if (!IsGif(bytes))
            return null;

        width = BinaryPrimitives.ReadInt16LittleEndian(bytes[6..]);
        height = BinaryPrimitives.ReadInt16LittleEndian(bytes[8..]);
        if (width == 0 || height == 0)
            return null;

        var flags = bytes[10];
        var hasGct = (flags & 0x80) != 0;
        var gctSize = 1 << ((flags & 0x07) + 1);
        var gct = hasGct ? ReadPalette(bytes[13..], gctSize) : null;
        var pos = hasGct ? 13 + (gctSize * 3) : 13;

        while (pos < bytes.Length)
        {
            var b = bytes[pos];
            switch (b)
            {
                case 0x2C:
                {
                    var rgb = DecodeImage(bytes, ref pos, width, height, gct);
                    return rgb;
                }
                case 0x3B:
                    return null;
                case 0x21:
                    pos = SkipExtension(bytes, pos);
                break;
                default:
                    return null;
            }
        }

        return null;
    }

    private static byte[]? DecodeImage(
        ReadOnlySpan<byte> bytes,
        ref int pos,
        int width,
        int height,
        byte[]? palette
    )
    {
        pos++;
        if (pos + 10 > bytes.Length)
            return null;

        var left = BinaryPrimitives.ReadUInt16LittleEndian(bytes[pos..]);
        var top = BinaryPrimitives.ReadUInt16LittleEndian(bytes[(pos + 2)..]);
        var frameWidth = BinaryPrimitives.ReadUInt16LittleEndian(bytes[(pos + 4)..]);
        var frameHeight = BinaryPrimitives.ReadUInt16LittleEndian(bytes[(pos + 6)..]);
        pos += 8;
        var imgFlags = bytes[pos++];
        var hasLct = (imgFlags & 0x80) != 0;
        var lctSize = hasLct ? 1 << ((imgFlags & 0x07) + 1) : 0;

        var pal = hasLct ? ReadPalette(bytes[pos..], lctSize) : palette;
        if (pal == null || pal.Length == 0)
            return null;

        pos += lctSize * 3;
        if (pos >= bytes.Length)
            return null;

        int minCodeSize = bytes[pos++];
        if (minCodeSize is < 1 or > 8 || (long)frameWidth * frameHeight > Array.MaxLength)
            return null;

        var pixels = DecodeLzw(ReadSubBlocks(bytes, ref pos), minCodeSize, frameWidth * frameHeight);
        var rgb = new byte[width * height * 3];
        var source = 0;
        foreach (var (firstRow, step) in (imgFlags & 0x40) != 0 ? InterlacedPasses : SequentialPass)
        {
            for (var row = firstRow; row < frameHeight; row += step)
            {
                for (var column = 0; column < frameWidth && source < pixels.Length; column++)
                {
                    var color = pixels[source++] * 3;
                    var (x, y) = (left + column, top + row);
                    if (x < width && y < height && color < pal.Length)
                        pal.AsSpan(color, 3).CopyTo(rgb.AsSpan(((y * width) + x) * 3));
                }
            }
        }

        return rgb;
    }

    private static byte[] ReadPalette(ReadOnlySpan<byte> bytes, int count)
    {
        var size = count * 3;
        return [.. bytes[..size]];
    }

    private static byte[] ReadSubBlocks(ReadOnlySpan<byte> bytes, ref int pos)
    {
        var outBytes = new List<byte>();
        while (pos < bytes.Length)
        {
            var blockSize = bytes[pos++];
            if (blockSize == 0)
                break;

            outBytes.AddRange(bytes.Slice(pos, blockSize));
            pos += blockSize;
        }

        return [.. outBytes];
    }

    private static int SkipExtension(ReadOnlySpan<byte> bytes, int pos)
    {
        pos++;
        if (pos >= bytes.Length)
            return -1;

        pos++;
        while (pos < bytes.Length)
        {
            var blockSize = bytes[pos++];
            if (blockSize == 0)
                break;

            pos += blockSize;
        }

        return pos;
    }

    // GIF LZW: codes start one bit wider than the minimum code size and grow when the table fills them (GIF89a Appendix F).
    // Returns the pixels up to the first damaged or missing code.
    private static ReadOnlySpan<byte> DecodeLzw(ReadOnlySpan<byte> data, int minCodeSize, int pixelCount)
    {
        const int maxTableSize = 4096;
        var clearCode = 1 << minCodeSize;
        var endCode = clearCode + 1;

        var prefix = new int[maxTableSize];
        var suffix = new byte[maxTableSize];
        for (var i = 0; i < clearCode; i++)
            suffix[i] = (byte)i;

        var stack = new byte[maxTableSize];
        var output = new byte[pixelCount];
        var outPos = 0;
        var bitPos = 0;
        var codeWidth = minCodeSize + 1;
        var nextCode = endCode + 1;
        var lastCode = -1;
        byte firstByte = 0;

        while (outPos < output.Length)
        {
            var code = ReadBits(data, ref bitPos, codeWidth);
            if (code < 0 || code == endCode)
                break;

            if (code == clearCode)
            {
                codeWidth = minCodeSize + 1;
                nextCode = endCode + 1;
                lastCode = -1;
                continue;
            }

            if (code > nextCode || (code >= clearCode && lastCode < 0))
                break;

            // The code being defined right now is the last string followed by its own first byte.
            var depth = 0;
            var current = code;
            if (code == nextCode)
            {
                stack[depth++] = firstByte;
                current = lastCode;
            }

            for (; current >= clearCode; current = prefix[current])
                stack[depth++] = suffix[current];

            firstByte = suffix[current];
            stack[depth++] = firstByte;
            while (depth > 0 && outPos < output.Length)
                output[outPos++] = stack[--depth];

            if (lastCode >= 0 && nextCode < maxTableSize)
            {
                prefix[nextCode] = lastCode;
                suffix[nextCode++] = firstByte;
                if (nextCode == 1 << codeWidth && codeWidth < 12)
                    codeWidth++;
            }

            lastCode = code;
        }

        return output.AsSpan(0, outPos);
    }

    // The codes are packed from the least significant bit on.
    private static int ReadBits(ReadOnlySpan<byte> data, ref int bitPos, int count)
    {
        var result = 0;
        for (var i = 0; i < count; i++)
        {
            var byteIdx = bitPos >> 3;
            if (byteIdx >= data.Length)
                return -1;

            result |= ((data[byteIdx] >> (bitPos & 7)) & 1) << i;
            bitPos++;
        }

        return result;
    }
}
