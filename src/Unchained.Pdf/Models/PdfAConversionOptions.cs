using Unchained.Pdf.Abstractions;

namespace Unchained.Pdf.Models;

/// <summary>Settings of a PDF/A conversion.</summary>
/// <param name="Profile">Target profile.</param>
public sealed record PdfAConversionOptions(PdfAProfile Profile = PdfAProfile.PdfA1B)
{
    /// <summary>
    ///     Finds the font file for a font that the document uses but does not contain, or returns <see langword="null" />.
    ///     It gets the name from the document, such as <c>Helvetica-Bold</c>, and returns a TrueType file. The widths of
    ///     the document are kept, so a font with similar proportions looks best. The license of the font must allow embedding.
    /// </summary>
    public Func<string, byte[]?>? FindFont { get; init; }

    /// <summary>
    ///     The ICC output profile that says what the device colors of the document mean; sRGB when empty. A document with
    ///     CMYK colors needs a CMYK profile, because one PDF/A file cannot use DeviceRGB and DeviceCMYK together.
    /// </summary>
    public ReadOnlyMemory<byte> OutputProfile { get; init; }

    /// <summary>The name of the printing condition that <see cref="OutputProfile" /> describes.</summary>
    public string OutputCondition { get; init; } = "sRGB IEC61966-2.1";

    /// <summary>
    ///     The ICC profile that says what DeviceCMYK means in the document. It is used when CMYK colors become RGB, which
    ///     happens unless the output profile is a CMYK profile. When empty, the CMYK profile of an output intent of the
    ///     document is used, and without one the usual screen colors of the process inks.
    /// </summary>
    public ReadOnlyMemory<byte> CmykProfile { get; init; }

    /// <summary>
    ///     Draws one page as a PNG picture, or <see langword="null" />. PDF/A-1 forbids transparency: with this, a page
    ///     with real transparency becomes its picture, with invisible text for search and extraction. Without it, the
    ///     transparency stays and is reported. It has the shape of <c>IPdfRenderer.RenderPageAsync</c> of
    ///     Unchained.Pdf.Rendering, whose <c>WithRenderer</c> sets it.
    /// </summary>
    public Func<IPdfPage, RenderOptions, CancellationToken, Task<byte[]>>? RenderPage { get; init; }

    /// <summary>The resolution of the pictures that <see cref="RenderPage" /> draws.</summary>
    public int RenderDpi { get; init; } = 300;
}
