using System.Xml.Linq;
using Unchained.Ooxml.Charts;
using Unchained.Ooxml.Xml;
using Unchained.Pptx.Core.Xml;
using Unchained.Pptx.Slides;

namespace Unchained.Pptx.Parsing;

/// <summary>
///     Parses a <c>&lt;p:notes&gt;</c> XML root into a <see cref="NotesSlide" /> model.
/// </summary>
internal static class NotesParser
{
    /// <summary>
    ///     Extracts the speaker notes text from the notes XML root and populates
    ///     <paramref name="notes" />. The <c>NotesText</c> shortcut and the full
    ///     <c>NotesTextFrame</c> are both populated.
    /// </summary>
    public static void Parse(XElement notesRoot, NotesSlide notes)
    {
        // Preserve the full notes XML so a save re-emits it verbatim (the notes model captures
        // only the body text, not the notes-master reference, slide-image placeholder, or
        // formatting). NotesWriter honours this when present.
        notes.RawElement = notesRoot;

        if (FindBody(notesRoot)?.Element(PmlNames.TextBody) is { } txBody)
            notes.NotesTextFrame = TextParser.ParseTextBody(txBody);
    }

    /// <summary>The placeholder with the notes text: type="body", or idx="1" with the type omitted.</summary>
    internal static XElement? FindBody(XElement notesRoot) =>
        notesRoot.Element(PmlNames.CommonSlideData)?.Element(PmlNames.ShapeTree)?.Elements(PmlNames.Shape).LastOrDefault(static sp =>
            sp.Element(PmlNames.NonVisualShapeProperties)?.Element(PmlNames.ApplicationNonVisualProperties)?.Element(PmlNames.Placeholder) is { } ph
            && (ph.GetAttr(PmlNames.AttributeType) == "body" || ph.GetAttr(CmlNames.AttributeIndex) == "1")
        );
}
