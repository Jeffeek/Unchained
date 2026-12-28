using Unchained.Pdf.Models;

namespace Unchained.Pdf.Abstractions;

/// <summary>
///     Permanently removes the content within rectangular regions, so that it cannot be recovered
///     from the saved file, then paints the area with the region's fill colour.
///     <para>
///         Every glyph that touches a region is removed as a whole; the rest of the line keeps its
///         position. Image samples in a region are overwritten. Vector shapes are removed when they
///         lie completely inside a region. The same applies inside form XObjects. Annotations that touch
///         a region are deleted, form fields lose their value, and replacement texts for screen
///         readers are cleared.
///     </para>
///     <para>
///         Not covered: the same words in bookmarks, metadata, attachments or on other pages.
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
}
