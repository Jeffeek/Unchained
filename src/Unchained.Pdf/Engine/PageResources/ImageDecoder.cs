using Unchained.Drawing.Decoders;
using Unchained.Pdf.Core;
using Unchained.Pdf.Document;
using Unchained.Pdf.Models;

namespace Unchained.Pdf.Engine.PageResources;

/// <summary>
///     An image in RGB, top row first. A stencil mask has no colours of its own: <see cref="Rgb" /> is null and
///     <see cref="Alpha" /> tells where to paint. Other masks may have a size of their own.
/// </summary>
internal sealed record DecodedImage(int Width, int Height, byte[]? Rgb, byte[]? Alpha, int AlphaWidth, int AlphaHeight, bool Interpolate, bool HasSoftMask);

/// <summary>Decodes image XObjects and inline images with their masks (ISO 32000-1 §8.9 and §11.6.5.3).</summary>
internal static class ImageDecoder
{
    private const long MaxPixels = 1 << 28;

    /// <summary>Returns null when the image is malformed or uses something unsupported.</summary>
    internal static DecodedImage? Decode(
        PdfDocumentCore core,
        PdfStream image,
        PdfDictionary? resources,
        Func<double, double, double, double, (double R, double G, double B)>? cmyk = null
    )
    {
        try
        {
            return Read(core, image, resources, cmyk);
        }
        catch (Exception e) when (e is PdfException or NotSupportedException or NotImplementedException or InvalidOperationException or InvalidDataException)
        {
            return null;
        }
    }

    private static DecodedImage? Read(PdfDocumentCore core, PdfStream image, PdfDictionary? resources, Func<double, double, double, double, (double R, double G, double B)>? cmyk)
    {
        var dict = image.Dictionary;
        var space = PageColorSpaceResolver.Resolve(core, dict[PdfName.ColorSpace], resources);
        if (Samples.Read(core, image, space?.Components) is not { } samples)
            return null;

        var (width, height) = (samples.Width, samples.Height);
        var interpolate = core.ResolveAny(dict["Interpolate"]) is PdfBoolean { Value: true };
        // JPEG 2000 pictures ignore /Decode, unless they are masks (§7.4.9).
        var decode = samples is { IsJpx: true, IsStencil: false } ? null : core.ResolveAny(dict[PdfName.Decode]).ReadDoubleArray();
        if (samples.IsStencil)
        {
            // A 0 marks the page, unless /Decode is [1 0] (§8.9.6.2).
            var paints = decode is { Length: >= 2 } && decode[0] > decode[1] ? 1 : 0;
            var marks = new byte[width * height];
            for (var y = 0; y < samples.Rows; y++)
            {
                for (var x = 0; x < width; x++)
                    marks[(y * width) + x] = samples[x, y, 0] == paints ? (byte)255 : (byte)0;
            }

            return new DecodedImage(width, height, null, marks, width, height, interpolate, false);
        }

        // The codec knows best how many channels there are.
        if (space is null || (samples.Channels != space.Components && !(samples.Channels == 3 && space.Components == 1)))
            space = ColorSpaceInfo.Device(samples.Channels switch { 1 => PdfConstants.DeviceGray, 4 => PdfConstants.DeviceCmyk, _ => PdfConstants.DeviceRgb });

        var rgb = ToRgb(samples, space, decode, cmyk);
        var kind = core.ResolveAny(dict[PdfName.SMaskInData]).ReadInt();
        if (samples.Opacity is not null && kind is (1 or 2))
        {
            // With 2, the colours are already multiplied with the opacity (Table 89).
            if (kind == 2)
                RemoveMatte(rgb, samples.Opacity, default);
            return new DecodedImage(width, height, rgb, samples.Opacity, width, height, interpolate, true);
        }

        var mask = core.ResolveStream(dict[PdfName.SMask]) ?? core.ResolveStream(dict[PdfName.Mask]);
        var isSoft = core.ResolveStream(dict[PdfName.SMask]) is not null;
        if (mask is not null)
        {
            var alpha = isSoft ? ReadSoftMask(core, mask) : Decode(core, mask, null) is { Rgb: null } stencil ? stencil : null;
            if (alpha is not null)
            {
                if (isSoft && alpha.Width == width && alpha.Height == height && core.ResolveAny(mask.Dictionary["Matte"]).ReadDoubleArray() is { } matte && matte.Length == space.Components)
                    RemoveMatte(rgb, alpha.Alpha!, space.ToRgb(matte, null, cmyk));
                return new DecodedImage(width, height, rgb, alpha.Alpha, alpha.Width, alpha.Height, interpolate, isSoft);
            }
        }

        var opaque = core.ResolveAny(dict[PdfName.Mask]) is PdfArray key ? ReadColorKey(samples, space.Components, key) : null;
        if (samples.Rows < height)
        {
            // Rows that the data does not contain stay unpainted.
            opaque ??= [.. Enumerable.Repeat((byte)255, width * height)];
            opaque.AsSpan(samples.Rows * width).Clear();
        }

        return new DecodedImage(width, height, rgb, opaque, width, height, interpolate, false);
    }

    private static byte[] ToRgb(Samples samples, ColorSpaceInfo space, double[]? decode, Func<double, double, double, double, (double R, double G, double B)>? cmyk)
    {
        var (width, rows, n) = (samples.Width, samples.Rows, space.Components);
        var rgb = new byte[width * samples.Height * 3];
        var normal = space.DefaultDecode(samples.Bits);
        if (decode is null || decode.Length < 2 * n)
            decode = normal;
        if (samples.IsPlainRgb && space.Kind == PdfConstants.DeviceRgb && decode.AsSpan(0, 2 * n).SequenceEqual(normal))
        {
            samples.Data.Span[..Math.Min(rgb.Length, samples.Data.Length)].CopyTo(rgb);
            return rgb;
        }

        var max = (1 << samples.Bits) - 1;
        var values = new double[n];
        if (n == 1 && samples.Bits <= 8)
        {
            var palette = new (byte R, byte G, byte B)[max + 1];
            for (var i = 0; i <= max; i++)
            {
                values[0] = decode[0] + ((double)i / max * (decode[1] - decode[0]));
                palette[i] = space.ToRgb(values, null, cmyk);
            }

            for (var y = 0; y < rows; y++)
            {
                for (var x = 0; x < width; x++)
                {
                    var i = ((y * width) + x) * 3;
                    (rgb[i], rgb[i + 1], rgb[i + 2]) = palette[samples[x, y, 0]];
                }
            }

            return rgb;
        }

        // Neighbours often have the same colour, and converting is the slow part.
        var last = new int[n];
        Array.Fill(last, -1);
        (byte R, byte G, byte B) color = default;
        for (var y = 0; y < rows; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var changed = false;
                for (var c = 0; c < n; c++)
                {
                    var sample = samples[x, y, c];
                    if (sample == last[c])
                        continue;

                    changed = true;
                    last[c] = sample;
                    values[c] = decode[2 * c] + ((double)sample / max * (decode[(2 * c) + 1] - decode[2 * c]));
                }

                if (changed)
                    color = space.ToRgb(values, null, cmyk);
                var i = ((y * width) + x) * 3;
                (rgb[i], rgb[i + 1], rgb[i + 2]) = color;
            }
        }

        return rgb;
    }

    internal static DecodedImage? ReadSoftMask(PdfDocumentCore core, PdfStream mask)
    {
        if (Samples.Read(core, mask, 1) is not { } samples)
            return null;

        var rgb = ToRgb(samples, ColorSpaceInfo.Device(PdfConstants.DeviceGray), core.ResolveAny(mask.Dictionary[PdfName.Decode]).ReadDoubleArray(), null);
        var alpha = new byte[samples.Width * samples.Height];
        for (var i = 0; i < alpha.Length; i++)
            alpha[i] = rgb[i * 3];
        return new DecodedImage(samples.Width, samples.Height, null, alpha, samples.Width, samples.Height, false, true);
    }

    // The colours were blended with the matte colour in advance (§11.6.5.3).
    private static void RemoveMatte(byte[] rgb, byte[] alpha, (byte R, byte G, byte B) matte)
    {
        ReadOnlySpan<byte> m = [matte.R, matte.G, matte.B];
        for (var i = 0; i < rgb.Length; i++)
        {
            var a = alpha[i / 3];
            rgb[i] = a == 0 ? rgb[i] : (byte)Math.Clamp(m[i % 3] + ((rgb[i] - m[i % 3]) * 255 / a), 0, 255);
        }
    }

    // Compares the samples before /Decode; every component must be in its range (§8.9.6.4).
    private static byte[]? ReadColorKey(Samples samples, int components, PdfArray key)
    {
        if (key.Count < 2 * components)
            return null;

        var limits = key.Elements.Select(static e => e.ReadInt()).ToArray();
        var alpha = new byte[samples.Width * samples.Height];
        for (var y = 0; y < samples.Height; y++)
        {
            for (var x = 0; x < samples.Width; x++)
            {
                var c = 0;
                while (c < components && samples[x, y, c] >= limits[2 * c] && samples[x, y, c] <= limits[(2 * c) + 1])
                    c++;
                alpha[(y * samples.Width) + x] = c == components ? (byte)0 : (byte)255;
            }
        }

        return alpha;
    }

    private sealed record Samples(int Width, int Height, int Bits, int Channels, bool IsStencil, ReadOnlyMemory<byte> Data)
    {
        private int Stride => ((Width * Channels * Bits) + 7) / 8;

        /// <summary>The opacity channel of a JPEG 2000 picture.</summary>
        internal byte[]? Opacity { get; private init; }

        internal bool IsJpx { get; private init; }

        internal int Rows => (int)Math.Min(Height, (Data.Length + (long)Stride - 1) / Stride);
        internal bool IsPlainRgb => Channels == 3 && Bits == 8;

        internal int this[int x, int y, int channel]
        {
            get
            {
                var bit = ((x * Channels) + channel) * Bits;
                var index = ((long)y * Stride) + (bit >> 3);
                if (index >= Data.Length)
                    return 0;

                var value = Data.Span[(int)index];
                return Bits switch
                {
                    8 => value,
                    16 => (value << 8) | (index + 1 < Data.Length ? Data.Span[(int)index + 1] : 0),
                    _ => (value >> (8 - Bits - (bit & 7))) & ((1 << Bits) - 1)
                };
            }
        }

        internal static Samples? Read(PdfDocumentCore core, PdfStream image, int? components)
        {
            var dict = image.Dictionary;
            var width = core.ResolveAny(dict[PdfName.Width]).ReadInt();
            var height = core.ResolveAny(dict[PdfName.Height]).ReadInt();
            if (width <= 0 || height <= 0 || (long)width * height > MaxPixels)
                return null;

            var isStencil = core.ResolveAny(dict[PdfName.ImageMask]) is PdfBoolean { Value: true };
            var filter = core.ResolveAny(dict[PdfName.Filter]);
            var codec = (filter as PdfName ?? (filter as PdfArray)?.Elements.Select(core.ResolveAny).LastOrDefault() as PdfName)?.Value;
            var bits = codec switch
            {
                PdfConstants.FilterCcittFax or PdfConstants.FilterCcittFaxShort or PdfConstants.FilterJbig2 => 1,
                PdfConstants.FilterDct or PdfConstants.FilterDctShort => 8,
                _ => isStencil ? 1 : core.ResolveAny(dict[PdfName.BitsPerComponent]).ReadInt(8)
            };
            if (bits is not (1 or 2 or 4 or 8 or 16))
                return null;

            if (codec == PdfConstants.FilterJpx)
            {
                // The picture knows its size and channels best.
                var picture = JpxDecoder.DecodePicture(core.DecodeStream(WithoutLastFilter(image, filter)));
                return new Samples(picture.Width, picture.Height, 8, picture.Channels, isStencil, picture.Colors) { IsJpx = true, Opacity = picture.Opacity };
            }

            var data = core.DecodeStream(image);
            var pixels = (long)width * height;
            var perPixel = data.Length % pixels == 0 ? (int)(data.Length / pixels) : 0;
            // The JPEG decoders tell the number of channels by the size alone. Raw data that holds whole pixels of
            // another space than the declared one means that the declaration is wrong.
            var channels = isStencil || codec is PdfConstants.FilterCcittFax or PdfConstants.FilterCcittFaxShort or PdfConstants.FilterJbig2 ? 1
                : codec is PdfConstants.FilterDct or PdfConstants.FilterDctShort ? (int)(data.Length / pixels)
                : bits == 8 && perPixel is 1 or 3 or 4 ? perPixel
                : components ?? (int)Math.Clamp(data.Length * 8L / (pixels * bits), 1, 4);
            return channels is < 1 or > 32 || data.IsEmpty ? null : new Samples(width, height, bits, channels, isStencil, data);
        }

        private static PdfStream WithoutLastFilter(PdfStream image, PdfObject? filters)
        {
            var entries = new Dictionary<string, PdfObject>(image.Dictionary.Entries);
            _ = entries.Remove(PdfName.Filter.Value);
            if (filters is PdfArray { Count: > 1 } several)
                entries[PdfName.Filter.Value] = new PdfArray([.. several.Elements.SkipLast(1)]);
            return new PdfStream(new PdfDictionary(entries), image.Data);
        }
    }
}
