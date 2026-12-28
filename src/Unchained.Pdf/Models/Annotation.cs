namespace Unchained.Pdf.Models;

/// <summary>
///     A PDF annotation attached to a page (ISO 32000-1 §12.5).
///     Coordinates are in PDF user space (points, origin bottom-left).
/// </summary>
/// <param name="Subtype">The annotation subtype.</param>
/// <param name="X">Left edge of the annotation rectangle, in points.</param>
/// <param name="Y">Bottom edge of the annotation rectangle, in points.</param>
/// <param name="Width">Width of the annotation rectangle, in points.</param>
/// <param name="Height">Height of the annotation rectangle, in points.</param>
/// <param name="Contents">Optional text content of the annotation (maps to <c>/Contents</c>).</param>
/// <param name="Color">
///     Optional RGB colour as a three-element array [R, G, B] with components in [0, 1].
///     Maps to the <c>/C</c> entry.
/// </param>
public sealed record Annotation(
    AnnotationSubtype Subtype,
    float X,
    float Y,
    float Width,
    float Height,
    string? Contents = null,
    float[]? Color = null
);

/// <summary>PDF annotation subtypes (ISO 32000-1 Table 169).</summary>
public enum AnnotationSubtype
{
    /// <summary>Sticky-note comment.</summary>
    Text,
    /// <summary>Text highlight.</summary>
    Highlight,
    /// <summary>Hyperlink or action.</summary>
    Link,
    /// <summary>Free-text box.</summary>
    FreeText,
    /// <summary>Rectangle outline.</summary>
    Square,
    /// <summary>Ellipse outline.</summary>
    Circle,
    /// <summary>Straight line.</summary>
    Line,
    /// <summary>Closed polygon.</summary>
    Polygon,
    /// <summary>Open polyline.</summary>
    PolyLine,
    /// <summary>Text underline.</summary>
    Underline,
    /// <summary>Jagged text underline.</summary>
    Squiggly,
    /// <summary>Text strike-out.</summary>
    StrikeOut,
    /// <summary>Rubber stamp.</summary>
    Stamp,
    /// <summary>Mark for an insertion.</summary>
    Caret,
    /// <summary>Freehand drawing.</summary>
    Ink,
    /// <summary>Window with the text of another annotation.</summary>
    Popup,
    /// <summary>Attached file.</summary>
    FileAttachment,
    /// <summary>Sound.</summary>
    Sound,
    /// <summary>Movie.</summary>
    Movie,
    /// <summary>Form field on a page.</summary>
    Widget,
    /// <summary>Area that plays media.</summary>
    Screen,
    /// <summary>Printer's mark.</summary>
    PrinterMark,
    /// <summary>Trapping information.</summary>
    TrapNet,
    /// <summary>Watermark.</summary>
    Watermark,
    /// <summary>Area marked for redaction.</summary>
    Redact
}
