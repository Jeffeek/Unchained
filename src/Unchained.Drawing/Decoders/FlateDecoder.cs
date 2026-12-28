using System.IO.Compression;

namespace Unchained.Drawing.Decoders;

/// <summary>
///     Decodes zlib/DEFLATE-compressed data (RFC 1950 zlib wrapper).
///     Used by PDF /FlateDecode (ISO 32000-1 §7.4.4) and PNG IDAT chunks.
/// </summary>
internal static class FlateDecoder
{
    public static ReadOnlyMemory<byte> Decode(ReadOnlyMemory<byte> data)
    {
        using var input = new MemoryStream(data.ToArray());
        using var zlib = new ZLibStream(input, CompressionMode.Decompress);
        using var output = new MemoryStream(data.Length * 4);
        try
        {
            zlib.CopyTo(output);
        }
        catch (InvalidDataException) when (data.Length > 2 && TryDecodeDamaged(input, output))
        {
            // the part before the fault is all there is
        }

        return output.ToArray();
    }

    // A wrong checksum or a fault part-way: skips the zlib header and keeps every byte up to the fault.
    private static bool TryDecodeDamaged(MemoryStream input, MemoryStream output)
    {
        input.Position = 2;
        output.SetLength(0);
        using var deflate = new DeflateStream(input, CompressionMode.Decompress, true);
        try
        {
            // One byte at a time: a failing read does not tell how many bytes it wrote.
            while (deflate.ReadByte() is var value and >= 0)
                output.WriteByte((byte)value);
        }
        catch (InvalidDataException)
        {
            // end of the readable data
        }

        return output.Length > 0;
    }
}
