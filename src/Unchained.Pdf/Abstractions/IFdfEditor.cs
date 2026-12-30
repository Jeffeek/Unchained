namespace Unchained.Pdf.Abstractions;

/// <summary>Exports and imports the values of form fields, and annotations, as Forms Data Format (FDF, ISO 32000-1 §12.7.7).</summary>
public interface IFdfEditor
{
    /// <summary>
    ///     Exports the value of every field except signatures, passwords and pushbuttons, and every annotation of the types that FDF
    ///     allows, with its appearance and attached data. Links, widgets, movies and screens are not among them. Actions
    ///     are left out.
    /// </summary>
    byte[] Export(IPdfDocument document);

    /// <summary>
    ///     Sets the fields that <paramref name="fdf" /> names, and appends its annotations to their pages. The document is
    ///     mutated in-place. Values and flags are taken over. Fields that the document does not have, and annotations
    ///     without a valid page, are skipped. Options, pushbutton icons, page templates, actions and scripts are ignored.
    /// </summary>
    /// <param name="document">The document to change.</param>
    /// <param name="fdf">The content of the FDF file.</param>
    /// <param name="ct">Token to cancel the operation.</param>
    /// <exception cref="Core.PdfException">The data is no FDF file.</exception>
    /// <exception cref="ArgumentException">A field cannot take its value. Nothing is changed then.</exception>
    Task ImportAsync(IPdfDocument document, ReadOnlyMemory<byte> fdf, CancellationToken ct = default);
}
