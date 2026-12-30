namespace Unchained.Pdf.Models;

/// <summary>What a redaction does with the same words in other places of the document.</summary>
/// <param name="Terms">
///     The words or phrases to look for. By default these are the lines that the redaction took out of the regions.
///     Case and white space do not matter, and a term is found as whole words only.
/// </param>
/// <param name="RemoveElsewhere">
///     Whether to remove the terms where they are found. Text on pages leaves a gap; it is not covered by a rectangle.
/// </param>
public sealed record RedactionOptions(IReadOnlyList<string>? Terms = null, bool RemoveElsewhere = false);

/// <summary>What was found outside the regions of a redaction.</summary>
/// <param name="Terms">The words or phrases that were looked for.</param>
/// <param name="Occurrences">Every place that still had one of the terms after the regions were redacted.</param>
/// <param name="NotSearched">Content that cannot be read, so the terms may still be in it.</param>
public sealed record RedactionReport(
    IReadOnlyList<string> Terms,
    IReadOnlyList<RedactionOccurrence> Occurrences,
    IReadOnlyList<string> NotSearched
);

/// <summary>One place outside the regions that holds a redacted term.</summary>
/// <param name="Term">The term that was found.</param>
/// <param name="Place">The kind of place.</param>
/// <param name="PageNumber">The page (1-based), or <see langword="null" /> when the place belongs to no page.</param>
/// <param name="Context">The beginning of the text around the term.</param>
/// <param name="IsRemoved">
///     Whether the term was removed. Names that other parts of the file refer to, such as field names and link targets, are never changed.
/// </param>
public sealed record RedactionOccurrence(string Term, RedactionPlace Place, int? PageNumber, string Context, bool IsRemoved);

/// <summary>The kinds of places in which a redacted term can remain.</summary>
public enum RedactionPlace
{
    /// <summary>Text drawn on a page.</summary>
    Page,

    /// <summary>The texts or the appearance of an annotation.</summary>
    Annotation,

    /// <summary>The name, value or appearance of a form field.</summary>
    FormField,

    /// <summary>The title of a bookmark.</summary>
    Bookmark,

    /// <summary>The document information or an XMP metadata stream.</summary>
    Metadata,

    /// <summary>The name, description or text of an attached file.</summary>
    Attachment,

    /// <summary>Any other string, such as a replacement text, a script or a link target.</summary>
    Other
}
