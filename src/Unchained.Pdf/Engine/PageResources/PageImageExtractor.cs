using Unchained.Pdf.Core;
using Unchained.Pdf.Document;
using Unchained.Pdf.Models;

namespace Unchained.Pdf.Engine.PageResources;

/// <summary>
///     Extracts image XObjects from a page's resources and decodes them to packed RGB
///     (3 bytes/pixel), honouring <c>/ColorSpace</c>, <c>/BitsPerComponent</c>, <c>/Decode</c>,
///     Indexed palettes and <c>/SMask</c> soft masks. Extracted from <see cref="PdfPageAdapter" />.
/// </summary>
internal static class PageImageExtractor
{
    internal static IReadOnlyDictionary<string, ImageXObject> GetImageXObjects(PdfDictionary page, PdfDocumentCore core)
    {
        var result = new Dictionary<string, ImageXObject>();
        var resources = core.ResolveDict(page[PdfName.Resources]);
        var xObjDict = core.ResolveDict(resources?[PdfName.XObject]);
        if (xObjDict is null)
            return result;

        foreach (var (key, value) in xObjDict.Entries)
        {
            var stream = core.ResolveStream(value);

            if (stream is null)
                continue;
            if (stream.Dictionary.GetName(PdfName.Subtype.Value) != PdfConstants.SubtypeImage)
                continue;

            var w = (int)(stream.Dictionary.Get<PdfInteger>(PdfName.Width)?.Value ?? 0);
            var h = (int)(stream.Dictionary.Get<PdfInteger>(PdfName.Height)?.Value ?? 0);
            if (w <= 0 || h <= 0)
                continue;

            result[key] = ImageDecoder.Decode(core, stream, resources) is { } image
                ? new ImageXObject(w, h, image.Rgb ?? ToBlackAndWhite(image.Alpha!), image.Rgb is null || image.Alpha is null ? null : Resample(image, w, h))
                : new ImageXObject(w, h, [.. Enumerable.Repeat((byte)128, w * h * 3)]); // a grey placeholder for what cannot be decoded
        }

        return result;
    }

    // The marks of a stencil mask are black (§8.9.6.2).
    private static byte[] ToBlackAndWhite(byte[] marks)
    {
        var rgb = new byte[marks.Length * 3];
        for (var i = 0; i < rgb.Length; i++)
            rgb[i] = (byte)(255 - marks[i / 3]);
        return rgb;
    }

    // A mask may have a size of its own; the caller gets one value per pixel of the image.
    private static byte[] Resample(DecodedImage image, int width, int height)
    {
        if (image.AlphaWidth == width && image.AlphaHeight == height)
            return image.Alpha!;

        var alpha = new byte[width * height];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
                alpha[(y * width) + x] = image.Alpha![((int)((long)y * image.AlphaHeight / height) * image.AlphaWidth) + (int)((long)x * image.AlphaWidth / width)];
        }

        return alpha;
    }
}
