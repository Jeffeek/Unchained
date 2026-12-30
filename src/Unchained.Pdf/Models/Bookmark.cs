using Unchained.Pdf.Core;

namespace Unchained.Pdf.Models;

/// <summary>A document outline item (bookmark) as defined in ISO 32000-1 §12.3.3.</summary>
/// <param name="Title">The text shown in the bookmarks panel.</param>
/// <param name="PageNumber">1-based page number this bookmark navigates to.</param>
/// <param name="Children">Nested child bookmarks, or <see langword="null" /> for leaf items.</param>
public sealed record Bookmark(
    string Title,
    int PageNumber,
    IReadOnlyList<Bookmark>? Children = null
)
{
    /// <summary>
    ///     The URI that the bookmark opens, or <see langword="null" />. A new value wins over
    ///     <see cref="PageNumber" />.
    /// </summary>
    public string? Uri { get; init; }

    // The rest of the item that this was read from.
    internal BookmarkOrigin? Origin { get; init; }

    /// <summary>Compares title, page, URI and children; not what else a read item keeps.</summary>
    public bool Equals(Bookmark? other) =>
        other is not null && Title == other.Title && PageNumber == other.PageNumber && Uri == other.Uri && Equals(Children, other.Children);

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(Title, PageNumber, Uri, Children);
}

// Document is the identity of the file in which the references of Entries are valid.
internal sealed record BookmarkOrigin(object Document, int PageNumber, bool IsClosed, IReadOnlyDictionary<string, PdfObject> Entries);
