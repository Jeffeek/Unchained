using System.Collections;
using Unchained.Pdf.Abstractions;
using Unchained.Pdf.Content;
using Unchained.Pdf.Core;
using Unchained.Pdf.Document;
using Unchained.Pdf.Engine.PageResources;
using Unchained.Pdf.Models;

namespace Unchained.Pdf.Engine;

/// <summary>
///     Adapts <see cref="PdfDocumentCore" /> page access to the <see cref="IPageCollection" /> interface.
///     Pages are resolved lazily from the document core on each access; no pages are
///     preloaded at construction time.
/// </summary>
internal sealed class PdfPageCollectionAdapter(PdfDocumentCore core, IPdfDocument document) : IPageCollection
{
    /// <inheritdoc cref="IPageCollection.this[int]" />
    public IPdfPage this[int pageNumber] =>
        new PdfPageAdapter(core.GetPage(pageNumber), pageNumber, core, document);

    /// <inheritdoc />
    public int Count => core.PageCount;

    /// <inheritdoc />
    public IEnumerator<IPdfPage> GetEnumerator()
    {
        for (var i = 1; i <= Count; i++)
            yield return new PdfPageAdapter(core.GetPage(i), i, core, document);
    }

    /// <inheritdoc />
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

/// <summary>
///     Adapts a raw PDF page dictionary to the <see cref="IPdfPage" /> interface.
///     Dimensions are read from <c>/CropBox</c> when present, falling back to
///     <c>/MediaBox</c> (ISO 32000-1 §14.11.2). Content operators are parsed on
///     demand from the page's <c>/Contents</c> stream(s).
/// </summary>
/// <remarks>
///     This adapter is intentionally thin: each resource family (fonts, images, shadings,
///     tiling patterns, colour spaces, transparency, annotations, content streams) is parsed
///     by a dedicated stateless reader under <c>Engine/PageResources/</c>. The adapter owns only
///     the page dictionary, page number and document core, and the page-geometry logic
///     (<see cref="Width" />/<see cref="Height" />/<see cref="Rotate" /> and the inheritable
///     box lookups) that those three values are tightly coupled to.
/// </remarks>
internal sealed class PdfPageAdapter(PdfDictionary page, int pageNumber, PdfDocumentCore core, IPdfDocument document) : IPdfPage
{
    /// <inheritdoc />
    public IPdfDocument Document => document;

    /// <inheritdoc />
    public int PageNumber { get; } = pageNumber;

    /// <inheritdoc />
    public double CropOriginX => VisibleBox[0];

    /// <inheritdoc />
    public double CropOriginY => VisibleBox[1];

    /// <inheritdoc />
    // Rotation swaps the sides.
    public double Width => Rotate is 90 or 270 ? VisibleBox[3] - VisibleBox[1] : VisibleBox[2] - VisibleBox[0];

    /// <inheritdoc />
    public double Height => Rotate is 90 or 270 ? VisibleBox[2] - VisibleBox[0] : VisibleBox[3] - VisibleBox[1];

    /// <inheritdoc />
    // Only multiples of 90 are valid; anything else counts as 0, as in other readers.
    public int Rotate => core.GetInherited(page, PdfName.Rotate).ReadInt() is var angle && angle % 90 == 0 ? ((angle % 360) + 360) % 360 : 0;

    /// <inheritdoc />
    public IReadOnlyList<ContentOperator> GetContentOperators() =>
        PageContentReader.GetContentOperators(page, core);

    /// <inheritdoc />
    public IReadOnlyList<TextSpan> GetTextSpans() =>
        TextExtractor.Extract(core, PageContentReader.GetPageOperators(page, core), core.ResolveDict(core.GetInherited(page, PdfName.Resources)), page);

    /// <inheritdoc />
    public string ExtractText() =>
        TextExtractor.SpansToText(GetTextSpans());

    /// <inheritdoc />
    public IReadOnlyList<Annotation> GetAnnotations() =>
        PageAnnotationReader.GetAnnotations(page, core);

    /// <inheritdoc />
    public IReadOnlyDictionary<string, string> GetFontNameMap() =>
        PageFontResolver.ResolveFontNames(page, core);

    /// <inheritdoc />
    public IReadOnlyDictionary<string, byte[]?> GetEmbeddedFontBytes() =>
        PageFontResolver.GetEmbeddedFontBytes(page, core);

    /// <inheritdoc />
    public IReadOnlyDictionary<string, (double Fill, double Stroke, string BlendMode, string? SoftMaskName)> GetExtGStateAlphas() =>
        PageTransparencyResolver.GetExtGStateAlphas(page, core);

    /// <inheritdoc />
    public IReadOnlyDictionary<string, SoftMaskInfo> GetSoftMasks(int widthPx, int heightPx) =>
        PageTransparencyResolver.GetSoftMasks(page, core, document, widthPx, heightPx);

    /// <inheritdoc />
    public IReadOnlyDictionary<string, ShadingInfo> GetShadings() =>
        PageShadingResolver.GetShadings(page, core);

    /// <inheritdoc />
    public IReadOnlyDictionary<string, TilingPatternInfo> GetTilingPatterns() =>
        PageShadingResolver.GetTilingPatterns(page, core);

    /// <inheritdoc />
    public IReadOnlyDictionary<string, CompositeFontInfo> GetCompositeFonts() =>
        PageFontResolver.GetCompositeFonts(page, core);

    /// <inheritdoc />
    public IReadOnlyDictionary<string, IReadOnlyDictionary<uint, string>> GetToUnicodeMaps() =>
        PageFontResolver.GetToUnicodeMaps(page, core);

    /// <inheritdoc />
    public IReadOnlyDictionary<string, ImageXObject> GetImageXObjects() =>
        PageImageExtractor.GetImageXObjects(page, core);

    /// <summary>
    ///     Resolves Type 3 fonts from the page font resources.
    /// </summary>
    /// <returns>
    ///     A read-only dictionary where the key is the font resource name and the
    ///     value is a <see cref="Type3FontInfo" /> describing the font matrix,
    ///     encoding, glyph widths, and glyph drawing programs.
    /// </returns>
    internal IReadOnlyDictionary<string, Type3FontInfo> GetType3Fonts() =>
        PageFontResolver.GetType3Fonts(page, core);

    /// <summary>
    ///     Resolves named color spaces from the page <c>/Resources/ColorSpace</c>
    ///     dictionary.
    /// </summary>
    /// <returns>
    ///     A read-only dictionary where the key is the color space resource name and
    ///     the value is a resolved <see cref="ColorSpaceInfo" /> describing how color
    ///     values should be interpreted and converted to RGB.
    /// </returns>
    internal IReadOnlyDictionary<string, ColorSpaceInfo> GetColorSpaces() =>
        PageColorSpaceResolver.GetColorSpaces(page, core);

    internal PdfDocumentCore Core => core;
    internal PdfDictionary Dictionary => page;

    // ── Page geometry ─────────────────────────────────────────────────────────

    // The CropBox is limited to the MediaBox (§14.11.2.1). Without a usable MediaBox the page is US Letter, as in other readers.
    internal double[] VisibleBox
    {
        get
        {
            var media = ReadBox(PdfName.MediaBox) ?? [0, 0, 612, 792];
            if (ReadBox(PdfName.Get("CropBox")) is not { } crop)
                return media;

            double[] visible = [Math.Max(media[0], crop[0]), Math.Max(media[1], crop[1]), Math.Min(media[2], crop[2]), Math.Min(media[3], crop[3])];
            return visible[2] > visible[0] && visible[3] > visible[1] ? visible : media;
        }
    }

    // Any two opposite corners are valid (§7.9.5).
    private double[]? ReadBox(PdfName name)
    {
        if ((core.GetInherited(page, name) as PdfArray)?.Elements.Select(e => core.ResolveAny(e).ReadIntOrReal()).ToArray() is not { Length: >= 4 } box || !box.All(double.IsFinite))
            return null;

        double[] sorted = [Math.Min(box[0], box[2]), Math.Min(box[1], box[3]), Math.Max(box[0], box[2]), Math.Max(box[1], box[3])];
        return sorted[2] > sorted[0] && sorted[3] > sorted[1] ? sorted : null;
    }
}
