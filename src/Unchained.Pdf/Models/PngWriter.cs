using Unchained.Drawing.Encoders;

namespace Unchained.Pdf.Models;

/// <summary>
///     Minimal PNG encoder for 8-bit RGB / RGBA raster data, emitting colour type 2 (RGB) or
///     type 6 (RGBA) directly from raw component arrays. Used by <c>ExtractedImage.ToPng()</c>
///     so extracted images serialize without building a full <c>RasterBuffer</c>. The chunk
///     framing comes from <see cref="PngEncoder" />.
/// </summary>
internal static class PngWriter
{
    // Encodes width×height pixels. rgb is W*H*3 (R,G,B). When alpha (W*H) is supplied the
    // output is RGBA (colour type 6); otherwise RGB (colour type 2).
    internal static byte[] Encode(
        int width,
        int height,
        byte[] rgb,
        byte[]? alpha
    )
    {
        var hasAlpha = alpha is not null;
        var channels = hasAlpha ? 4 : 3;
        var colorType = (byte)(hasAlpha ? 6 : 2);

        // Build raw scan lines: each row prefixed with filter byte 0 (None).
        var stride = width * channels;
        var raw = new byte[height * (1 + stride)];
        for (var y = 0; y < height; y++)
        {
            var rowStart = y * (1 + stride);
            raw[rowStart] = 0; // filter: None
            var dst = rowStart + 1;
            for (var x = 0; x < width; x++)
            {
                var si = ((y * width) + x) * 3;
                raw[dst++] = rgb[si];
                raw[dst++] = rgb[si + 1];
                raw[dst++] = rgb[si + 2];
                if (hasAlpha)
                    raw[dst++] = alpha![(y * width) + x];
            }
        }

        return PngEncoder.Encode(width, height, colorType, raw);
    }
}
