using System.Xml.Linq;
using Unchained.Ooxml.Charts;
using Unchained.Ooxml.Text;
using Unchained.Ooxml.Xml;
using Unchained.Pptx.Core.Xml;
using Unchained.Pptx.Parsing;
using Unchained.Pptx.Slides;

namespace Unchained.Pptx.Writing;

/// <summary>
///     Serializes a <see cref="NotesSlide" /> into a <c>&lt;p:notes&gt;</c> XML document.
/// </summary>
internal static class NotesWriter
{
    /// <summary>
    ///     Generates the full <c>&lt;p:notes&gt;</c> XML for the given notes slide.
    ///     Returns <see langword="null" /> when there is no text to write.
    ///     Loaded notes keep their XML, in which the relationship ids in <paramref name="written" /> still resolve.
    /// </summary>
    public static XDocument? Write(NotesSlide notes, IReadOnlySet<string>? written = null)
    {
        if (notes.RawElement is { } raw)
            return new XDocument(WriteLoaded(raw, notes.NotesTextFrame ?? new TextFrame(), written ?? new HashSet<string>()));

        var text = notes.NotesText;
        if (string.IsNullOrEmpty(text))
            return null;

        var pml = PmlNames.Pml;
        var dml = DmlNames.Dml;

        var notesEl = new XElement(PmlNames.Notes, SlideWriter.NamespaceDeclarations());

        var cSld = new XElement(PmlNames.CommonSlideData);
        var spTree = SlideWriter.CreateShapeTree(true);

        // Slide image placeholder (required by the spec)
        spTree.Add(
            new XElement(
                PmlNames.Shape,
                new XElement(
                    PmlNames.NonVisualShapeProperties,
                    new XElement(
                        pml + PmlNames.CommonNonVisualProperties.LocalName,
                        new XAttribute(PmlNames.AttributeId, "2"),
                        new XAttribute(PmlNames.AttributeName, "Slide Image Placeholder 1")
                    ),
                    new XElement(
                        PmlNames.NonVisualShapeDrawingProperties,
                        new XElement(
                            DmlNames.ShapeLocks,
                            new XAttribute("noGrp", "1"),
                            new XAttribute("noRot", "1"),
                            new XAttribute("noChangeAspect", "1")
                        )
                    ),
                    new XElement(
                        PmlNames.ApplicationNonVisualProperties,
                        new XElement(PmlNames.Placeholder, new XAttribute(PmlNames.AttributeType, "sldImg"))
                    )
                ),
                new XElement(PmlNames.ShapeProperties)
            )
        );

        spTree.Add(WriteBody(TextWriter.WriteAsShape(notes.NotesTextFrame!)));

        cSld.Add(spTree);
        notesEl.Add(cSld);
        notesEl.Add(SlideWriter.MasterColorMapping());
        SlideWriter.RemoveLostLinks(notesEl);

        return new XDocument(OoXmlHelper.Declaration(), notesEl);
    }

    // Only the text is in the model, so the rest of the page stays as it was loaded.
    private static XElement WriteLoaded(XElement raw, TextFrame frame, IReadOnlySet<string> written)
    {
        var copy = LoadedFill.Detach(raw, written);
        var body = NotesParser.FindBody(copy);
        var source = body?.Element(PmlNames.TextBody);
        var now = TextWriter.WriteAsShape(frame, true, written);
        var loaded = source == null ? new TextFrame() : TextParser.ParseTextBody(source);
        if (XNode.DeepEquals(TextWriter.WriteAsShape(loaded, true, written), now))
            return copy;

        if (source != null)
            source.ReplaceWith(now);
        else if (body != null)
            (body.Element(PmlNames.ShapeStyle) ?? body.Element(PmlNames.ShapeProperties))!.AddAfterSelf(now);
        else
            copy.Element(PmlNames.CommonSlideData)?.Element(PmlNames.ShapeTree)?.Add(WriteBody(now));

        SlideWriter.RemoveLostLinks(copy);
        return copy;
    }

    // The notes text placeholder.
    private static XElement WriteBody(XElement txBody)
    {
        var (pml, dml) = (PmlNames.Pml, DmlNames.Dml);
        return new XElement(
            PmlNames.Shape,
            new XElement(
                PmlNames.NonVisualShapeProperties,
                new XElement(
                    pml + PmlNames.CommonNonVisualProperties.LocalName,
                    new XAttribute(PmlNames.AttributeId, "3"),
                    new XAttribute(PmlNames.AttributeName, "Notes Placeholder 2")
                ),
                new XElement(
                    PmlNames.NonVisualShapeDrawingProperties,
                    new XElement(DmlNames.ShapeLocks, new XAttribute("noGrp", "1"))
                ),
                new XElement(
                    PmlNames.ApplicationNonVisualProperties,
                    new XElement(
                        PmlNames.Placeholder,
                        new XAttribute(PmlNames.AttributeType, "body"),
                        new XAttribute(CmlNames.AttributeIndex, "1")
                    )
                )
            ),
            new XElement(PmlNames.ShapeProperties),
            txBody
        );
    }
}
