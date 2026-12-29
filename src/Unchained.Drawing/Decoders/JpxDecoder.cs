using CoreJ2K;
using CoreJ2K.Configuration;

namespace Unchained.Drawing.Decoders;

/// <summary>
///     Decodes JPEG 2000-compressed data using CoreJ2K. Used by PDF /JPXDecode (ISO 32000-1 §7.4.9).
/// </summary>
internal static class JpxDecoder
{
    private static readonly J2KDecoderConfiguration DefaultConfig = new();

    /// <summary>The samples, 8 bits each, with the colour channels of a pixel next to each other.</summary>
    /// <param name="Width">Pixels in a row.</param>
    /// <param name="Height">Number of rows.</param>
    /// <param name="Channels">Number of colour channels, 1, 3 or 4.</param>
    /// <param name="Colors">The colour samples.</param>
    /// <param name="Opacity">One opacity per pixel, or null.</param>
    internal sealed record Picture(int Width, int Height, int Channels, byte[] Colors, byte[]? Opacity);

    /// <summary>
    ///     The colours as a flat byte array, without the opacity.
    ///     Grayscale (1-component) images are expanded to R=G=B=Y.
    /// </summary>
    /// <exception cref="NotSupportedException">Image has an unsupported number of colour components.</exception>
    /// <exception cref="InvalidOperationException">JPEG 2000 data is malformed.</exception>
    internal static ReadOnlyMemory<byte> Decode(ReadOnlyMemory<byte> data)
    {
        var picture = DecodePicture(data);
        if (picture.Channels != 1)
            return picture.Colors;

        var rgb = new byte[picture.Colors.Length * 3];
        for (var i = 0; i < rgb.Length; i++)
            rgb[i] = picture.Colors[i / 3];
        return rgb;
    }

    /// <inheritdoc cref="Decode" />
    internal static Picture DecodePicture(ReadOnlyMemory<byte> data)
    {
        try
        {
            var result = J2kImage.DecodeBytes(data, DefaultConfig);
            using var image = result.Image;
            var count = image.NumberOfComponents;
            // Without a definition, a second channel can only be opacity.
            var opacity = result.Metadata?.ChannelDefinitions?.GetOpacityChannels().FirstOrDefault()?.ChannelIndex ?? (count == 2 ? 1 : -1);
            var colors = Enumerable.Range(0, count).Where(i => i != opacity).ToArray();
            if (colors.Length is not (1 or 3 or 4))
                throw new NotSupportedException($"JPXDecode: unsupported image with {colors.Length} colour components (expected 1, 3 or 4).");

            var samples = new byte[image.Width * image.Height * colors.Length];
            for (var c = 0; c < colors.Length; c++)
            {
                var channel = image.GetComponentBytes(colors[c]);
                for (var i = 0; i < channel.Length; i++)
                    samples[(i * colors.Length) + c] = channel[i];
            }

            return new Picture(image.Width, image.Height, colors.Length, samples, opacity < 0 || opacity >= count ? null : image.GetComponentBytes(opacity));
        }
        catch (NotSupportedException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException($"JPXDecode failed: {ex.Message}", ex);
        }
    }
}
