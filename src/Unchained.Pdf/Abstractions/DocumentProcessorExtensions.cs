using Unchained.Pdf.Models;

namespace Unchained.Pdf.Abstractions;

/// <summary>Combinations of <see cref="IDocumentProcessor" /> operations.</summary>
public static class DocumentProcessorExtensions
{
    /// <summary>
    ///     Converts like <see cref="IDocumentProcessor.ConvertToPdfAAsync(IPdfDocument, Stream, PdfAProfile, CancellationToken)" />
    ///     and reports what the conversion could not fix. The output is written in any case;
    ///     <see cref="PdfAValidationResult.IsConformant" /> tells whether it conforms.
    /// </summary>
    /// <param name="processor">The processor that converts and validates.</param>
    /// <param name="document">Source document (must not be encrypted).</param>
    /// <param name="outputStream">Destination stream for the converted PDF.</param>
    /// <param name="profile">Target PDF/A profile (default PDF/A-1b).</param>
    /// <param name="cancellationToken">Token to cancel the operation.</param>
    public static async Task<PdfAValidationResult> ConvertToPdfAWithReportAsync(
        this IDocumentProcessor processor,
        IPdfDocument document,
        Stream outputStream,
        PdfAProfile profile = PdfAProfile.PdfA1B,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentNullException.ThrowIfNull(processor);
        ArgumentNullException.ThrowIfNull(outputStream);

        using var converted = new MemoryStream();
        await processor.ConvertToPdfAAsync(document, converted, profile, cancellationToken).ConfigureAwait(false);
        var bytes = converted.ToArray();
        await outputStream.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
        return await processor.ValidatePdfAAsync(bytes, profile, cancellationToken).ConfigureAwait(false);
    }
}
