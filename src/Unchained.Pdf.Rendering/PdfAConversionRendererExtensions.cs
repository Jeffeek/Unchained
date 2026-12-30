using Unchained.Pdf.Models;
using Unchained.Pdf.Rendering.Abstractions;

namespace Unchained.Pdf.Rendering;

/// <summary>Connects a renderer to the PDF/A conversion.</summary>
public static class PdfAConversionRendererExtensions
{
    /// <summary>The options with <paramref name="renderer" /> drawing the pages that PDF/A-1 cannot keep as they are.</summary>
    public static PdfAConversionOptions WithRenderer(this PdfAConversionOptions options, IPdfRenderer renderer)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(renderer);
        return options with { RenderPage = renderer.RenderPageAsync };
    }
}
