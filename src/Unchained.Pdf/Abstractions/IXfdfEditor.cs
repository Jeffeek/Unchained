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
    ///     The type, place, shape, colours, texts, flags, web links and popups are kept, and so are attached files, sounds
    ///     and the appearance of stamps. XFDF has no place for the appearance of other types, nor for movies, screens,
    ///     printer's marks and trap networks. Form fields and redaction marks are left out too.
    /// </summary>
    string ExportAnnotationsToXfdf(IPdfDocument document);

    /// <summary>
    ///     Parses <paramref name="xfdfXml" /> and appends the contained annotations to the
    ///     matching pages of <paramref name="document" />. The document is mutated in-place.
    ///     Elements of other types, elements without a valid page or rectangle, and files and sounds with damaged data
    ///     are skipped.
    /// </summary>
    Task ImportAnnotationsFromXfdfAsync(
        IPdfDocument document,
        string xfdfXml,
        CancellationToken ct = default
    );
}
