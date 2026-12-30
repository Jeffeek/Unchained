using Unchained.Pdf.Models;

namespace Unchained.Pdf.Abstractions;

/// <summary>
///     Permanently removes the content within rectangular regions, so that it cannot be recovered
///     from the saved file, then paints the area with the region's fill colour.
///     <para>
///         Every glyph that touches a region is removed as a whole; the rest of the line keeps its
///         position. Image samples in a region are overwritten. Vector shapes are cut
///         at the edge of a region. The same applies inside form XObjects. Annotations that touch
///         a region are deleted, form fields lose their value, and replacement texts for screen
///         readers are cleared. Letters that the document no longer shows also leave its subset fonts.
///     </para>
///     <para>
///         The same words in bookmarks, metadata, attachments or on other pages stay. The overload with
///         <see cref="RedactionOptions" /> reports them and can remove them.
///     </para>
/// </summary>
public interface IRedactor
{
    /// <summary>
    ///     Applies all <paramref name="regions" /> to <paramref name="document" />, mutating it in
    ///     place. Regions may target different pages.
    /// </summary>
    /// <param name="document">Document to redact in place.</param>
    /// <param name="regions">Rectangular regions to redact (1-based page numbers).</param>
    /// <param name="ct">Cancellation token.</param>
    Task RedactAsync(
        IPdfDocument document,
        IReadOnlyList<RedactionRegion> regions,
        CancellationToken ct = default
    );

    /// <summary>
    ///     Applies all <paramref name="regions" /> like the other overload, then looks for the redacted text in the
    ///     rest of the document and removes it there on request.
    /// </summary>
    /// <param name="document">Document to redact in place.</param>
    /// <param name="regions">Rectangular regions to redact. May be empty when <paramref name="options" /> name terms.</param>
    /// <param name="options">What to look for, and whether to remove it.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Where the redacted text was found, and what could not be searched.</returns>
    Task<RedactionReport> RedactAsync(
        IPdfDocument document,
        IReadOnlyList<RedactionRegion> regions,
        RedactionOptions options,
        CancellationToken ct = default
    ) => throw new NotSupportedException("This redactor does not search the rest of the document.");
}
