namespace Unchained.Pdf.Abstractions;

/// <summary>
///     Fills and flattens AcroForm fields in a PDF document.
/// </summary>
public interface IFormFiller
{
    /// <summary>
    ///     Sets the value of each field named in <paramref name="values" />.
    ///     The document is mutated in-place. Text and choice fields get a new appearance. If no font can show the value,
    ///     the value is still stored, the old appearance is removed, and the form asks the viewer to draw the field.
    /// </summary>
    /// <param name="document">The document containing the AcroForm. Must not be disposed.</param>
    /// <param name="values">
    ///     Map of fully-qualified field name (dot-separated) to the new value string.
    ///     Fields not present in the document are silently ignored. A choice takes the stored value or the shown text of
    ///     an option; a check box takes the name of a state, or "true" and "false".
    /// </param>
    /// <exception cref="ArgumentException">
    ///     A value is longer than the field allows, is not an option or state of the field, is meant for a signature
    ///     field, or turns off a radio button group in which one button must stay on. No field is changed then.
    /// </exception>
    /// <exception cref="Core.PdfException">
    ///     A signature locks one of the fields (ISO 32000-1 §12.7.4.5, §12.8.2.4) or certifies the document as final
    ///     (§12.8.2.2, <c>/P 1</c>): filling it would break that signature. No field is changed then. The ReadOnly flag of
    ///     a field is meant for users and does not stop this method.
    /// </exception>
    /// <param name="ct">Token to cancel the operation.</param>
    Task FillAsync(
        IPdfDocument document,
        IReadOnlyDictionary<string, string> values,
        CancellationToken ct = default
    );

    /// <summary>
    ///     Sets fields like <see cref="FillAsync(IPdfDocument, IReadOnlyDictionary{string, string}, CancellationToken)" />,
    ///     and selects several options of a list that allows it. An empty list of values clears the field.
    /// </summary>
    /// <param name="document">The document containing the AcroForm. Must not be disposed.</param>
    /// <param name="values">Map of fully-qualified field name to the new values.</param>
    /// <exception cref="ArgumentException">
    ///     As for a single value, or a field that holds one value gets several. No field is changed then.
    /// </exception>
    /// <exception cref="Core.PdfException">A signature locks one of the fields or certifies the document as final. No field is changed then.</exception>
    /// <param name="ct">Token to cancel the operation.</param>
    Task FillAsync(
        IPdfDocument document,
        IReadOnlyDictionary<string, IReadOnlyList<string>> values,
        CancellationToken ct = default
    ) => throw new NotSupportedException();

    /// <summary>
    ///     Paints every visible field into the page content, then removes the fields and the <c>/AcroForm</c>
    ///     entry. Text and choice fields without an appearance get one first. Hidden fields are removed without being
    ///     painted; other annotations stay. The document is mutated in-place.
    /// </summary>
    /// <exception cref="Core.PdfException">
    ///     A field has a value that cannot be painted: no font can show it, or a button has no appearance.
    /// </exception>
    Task FlattenAsync(
        IPdfDocument document,
        CancellationToken ct = default
    );
}
