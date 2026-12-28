using JpegLibrary;
using System.Buffers;
using System.Runtime.InteropServices;
using Unchained.Drawing.Constants;

namespace Unchained.Drawing.Decoders;

/// <summary>
///     Decodes DCT (JPEG)-compressed data using JpegLibrary, producing a flat byte array: RGB for one or three
///     components, CMYK for four.
///     Used by PDF /DCTDecode (ISO 32000-1 §7.4.8).
///     Handles baseline, extended sequential, and progressive JPEG; grayscale, YCbCr, RGB, CMYK and YCCK.
///     For a simpler BCL-only decoder see <see cref="JpegDecoder" />.
/// </summary>
internal static class DctDecoder
{
    /// <summary>
    ///     Decompresses JPEG bytes into rows without padding: RGB for one component (R=G=B=Y) or three, CMYK for four.
    /// </summary>
    /// <param name="data">The JPEG file.</param>
    /// <param name="colorTransform">Whether the colours were transformed to YCbCr or YCCK, for data without an Adobe marker.</param>
    /// <exception cref="NotSupportedException">The JPEG has another number of components.</exception>
    public static ReadOnlyMemory<byte> Decode(ReadOnlyMemory<byte> data, int? colorTransform = null)
    {
        var decoder = new JpegLibrary.JpegDecoder();
        decoder.SetInput(new ReadOnlySequence<byte>(data));
        _ = decoder.Identify();

        var nc = decoder.NumberOfComponents;
        if (nc is not (1 or 3 or 4))
            throw new NotSupportedException($"DCTDecode: unsupported JPEG color space ({nc} components).");

        var width = decoder.Width;
        var height = decoder.Height;

        var planes = new byte[nc][];
        for (var i = 0; i < nc; i++)
            planes[i] = new byte[width * height];

        decoder.SetOutputWriter(new PlanarWriter(planes, width, height, nc));
        decoder.Decode();

        // The Adobe marker wins over the caller; without both, only three components are transformed (ISO 32000-1 §7.4.8, Table 13).
        var isTransformed = (ReadAdobeTransform(data.Span) ?? colorTransform ?? (nc == 3 ? 1 : 0)) != 0;
        if (nc > 1 && (nc == 4 || !isTransformed))
        {
            var result = new byte[width * height * nc];
            for (var i = 0; i < width * height; i++)
            {
                for (var c = 0; c < nc; c++)
                    result[(i * nc) + c] = planes[c][i];
                if (!isTransformed)
                    continue;

                // YCCK holds the complement of CMY as YCbCr.
                var (r, g, b) = ToRgb(planes[0][i], planes[1][i] - 128, planes[2][i] - 128);
                (result[i * 4], result[(i * 4) + 1], result[(i * 4) + 2]) = ((byte)(255 - r), (byte)(255 - g), (byte)(255 - b));
            }

            return result;
        }

        var rgb = new byte[width * height * 3];

        if (nc == 1)
        {
            var y = planes[0];
            for (var i = 0; i < width * height; i++)
            {
                rgb[i * 3] = y[i];
                rgb[(i * 3) + 1] = y[i];
                rgb[(i * 3) + 2] = y[i];
            }
        }
        else
        {
            var yPlane = planes[0];
            var cbPlane = planes[1];
            var crPlane = planes[2];

            for (var i = 0; i < width * height; i++)
            {
                (rgb[i * 3], rgb[(i * 3) + 1], rgb[(i * 3) + 2]) = ToRgb(yPlane[i], cbPlane[i] - 128, crPlane[i] - 128);
            }
        }

        return rgb;
    }

    private static (byte R, byte G, byte B) ToRgb(int y, int cb, int cr) =>
        (Clamp(y + (int)((float)YCbCrConstants.CrToR * cr)),
            Clamp(y - (int)((float)YCbCrConstants.CbToGCb * cb) - (int)((float)YCbCrConstants.CrToGCr * cr)),
            Clamp(y + (int)((float)YCbCrConstants.CbToB * cb)));

    // The transform flag of the APP14 "Adobe" segment: 0 none, 1 YCbCr, 2 YCCK. Null without such a segment.
    private static int? ReadAdobeTransform(ReadOnlySpan<byte> data)
    {
        const byte app14 = 0xEE;
        for (var i = 2; i + 4 <= data.Length && data[i] == JpegConstants.MarkerPrefix && data[i + 1] != JpegConstants.Sos;)
        {
            var length = (data[i + 2] << 8) | data[i + 3];
            if (data[i + 1] == app14 && length >= 14 && i + 16 <= data.Length && data[(i + 4)..].StartsWith("Adobe"u8))
                return data[i + 15];

            i += length + 2;
        }

        return null;
    }

    private static byte Clamp(int v) => v < 0 ? (byte)0 : v > 255 ? (byte)255 : (byte)v;

    private sealed class PlanarWriter(
        IReadOnlyList<byte[]> planes,
        int width,
        int height,
        int componentCount
    ) : JpegBlockOutputWriter
    {
        // ReSharper disable once BadListLineBreaks
        public override void WriteBlock(
            ref short blockRef,
            int componentIndex,
            int x,
            int y
        )
        {
            if (componentIndex >= componentCount)
                return;

            var block = MemoryMarshal.CreateSpan(ref blockRef, 64);
            var plane = planes[componentIndex];
            var writeW = Math.Min(width - x, 8);
            var writeH = Math.Min(height - y, 8);

            for (var row = 0; row < writeH; row++)
            {
                var destBase = ((y + row) * width) + x;
                var srcBase = row * 8;
                for (var col = 0; col < writeW; col++)
                    plane[destBase + col] = (byte)Math.Clamp(block[srcBase + col], (short)0, (short)255);
            }
        }
    }
}
