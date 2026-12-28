namespace Unchained.Pdf.Abstractions;

/// <summary>
///     Imports and exports annotations using the XML Forms Data Format (XFDF),
///     as defined in ISO 19444-1 and referenced by ISO 32000-1 §12.7.8.
/// </summary>
public interface IXfdfEditor
{
    /// <summary>
    ///     Exports all annotations from every page of <paramref name="document" /> to an
    ///     XFDF XML string. Returns an empty XFDF document when no annotations exist.
    ///     The type, place, shape, colours, texts, flags and web links are kept. Appearances are not. Form fields, popups,
    ///     attached files, media and other types that this library cannot express in XFDF are left out.
    /// </summary>
    string ExportAnnotationsToXfdf(IPdfDocument document);

    /// <summary>
    ///     Parses <paramref name="xfdfXml" /> and appends the contained annotations to the
    ///     matching pages of <paramref name="document" />. The document is mutated in-place.
    ///     Elements of other types, and elements without a valid page or rectangle, are skipped.
    /// </summary>
    Task ImportAnnotationsFromXfdfAsync(
        IPdfDocument document,
        string xfdfXml,
        CancellationToken ct = default
    );
}
