using System.Xml.Linq;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using Unchained.Ooxml.Drawing;
using Unchained.Pptx.Core;
using Unchained.Pptx.Shapes;
using Unchained.Pptx.Writing;
using P = DocumentFormat.OpenXml.Presentation;
using SdkPresentationDocument = DocumentFormat.OpenXml.Packaging.PresentationDocument;

namespace Unchained.Pptx.Engine;

/// <summary>
///     Phase 2 (M5b) SDK-backed save. Persists the modelled slide content onto the document's held
///     <see cref="OoxmlEngine" /> package and saves through it, so every OPC part the model does not
///     own (chart styles, embeddings, tags, presProps, etc.) passes through unchanged — fixing the
///     part-dropping the custom writer suffers.
/// </summary>
/// <remarks>
///     Each slide is patched in place: the original slide XML is kept verbatim (blip relationships,
///     unmodelled attributes, theme inheritance, everything) and only the model-owned sub-elements of
///     each shape are rewritten — transform (always), and fill/line/text body when the shape already
///     carries an explicit element (so inherited theme fills/outlines are never clobbered). This makes
///     move/resize, recolour, and text edits faithful while preserving all other content. When a
///     slide's shape count no longer matches (shapes added/removed) the slide is regenerated with the
///     custom <see cref="SlideWriter" /> instead — lossier, but the only option when in-place
///     alignment is impossible. Requires a live engine; callers must check <see cref="CanSave" />.
/// </remarks>
internal static class OpenXmlPresentationWriter
{
    private static readonly XNamespace DrawingNs = "http://schemas.openxmlformats.org/drawingml/2006/main";
    private static readonly XNamespace PresentationNs = "http://schemas.openxmlformats.org/presentationml/2006/main";

    private static readonly XName[] FillElementNames =
    [
        DrawingNs + "noFill", DrawingNs + "solidFill", DrawingNs + "gradFill",
        DrawingNs + "blipFill", DrawingNs + "pattFill", DrawingNs + "grpFill"
    ];

    /// <summary>Whether <paramref name="document" /> can be saved through the SDK engine.</summary>
    public static bool CanSave(PresentationDocument document) => document.Engine is not null;

    /// <summary>
    ///     Persists modelled content onto the held SDK package and returns the saved bytes.
    ///     Throws when the document has no attached engine.
    /// </summary>
    public static byte[] Save(PresentationDocument document)
    {
        var engine = document.Engine
                     ?? throw new InvalidOperationException(
                         "SDK-backed save requires a document loaded via the OpenXML engine path."
                     );

        var sdkDoc = (SdkPresentationDocument)engine.Package;
        var presPart = sdkDoc.PresentationPart
                       ?? throw new PptxException("The held package has no presentation part.");

        // SDK slide parts in presentation (SlideIdList) order — the same order as model slides.
        var slideParts = OrderedSlideParts(presPart).ToList();

        var modelSlides = document.Slides;
        var count = Math.Min(slideParts.Count, modelSlides.Count);
        for (var i = 0; i < count; i++)
        {
            var part = slideParts[i];
            var modelShapes = modelSlides[i].Shapes;

            // Parse the slide's existing XML so unmodelled content survives byte-for-byte.
            var slideXml = XElement.Parse(part.Slide?.OuterXml ?? string.Empty);
            var shapeElements = ShapeElements(slideXml).ToList();

            if (shapeElements.Count == modelShapes.Count)
            {
                for (var j = 0; j < shapeElements.Count; j++)
                    PatchShape(shapeElements[j], modelShapes[j]);

                part.Slide = new P.Slide(slideXml.ToString(SaveOptions.DisableFormatting));
            }
            else
            {
                // Shape count changed (add/remove) — fall back to a full regenerate of the slide.
                part.Slide = new P.Slide(SlideWriter.Write(modelSlides[i]).ToString(SaveOptions.DisableFormatting));
            }

            part.Slide.Save();
        }

        return engine.Save();
    }

    // Shape-bearing children of the slide's spTree, in document order — matches the parser's order.
    private static IEnumerable<XElement> ShapeElements(XElement slideXml)
    {
        var spTree = slideXml.Element(PresentationNs + "cSld")?.Element(PresentationNs + "spTree");
        return spTree is null
            ? []
            : spTree.Elements().Where(static e => e.Name.LocalName is "sp" or "pic" or "graphicFrame" or "grpSp" or "cxnSp");
    }

    private static void PatchShape(XElement element, Shape model)
    {
        switch (element.Name.LocalName)
        {
            case "sp":
            {
                var spPr = element.Element(PresentationNs + "spPr");
                if (spPr is not null)
                {
                    PatchTransform(spPr, DrawingNs + "xfrm", model);
                    PatchFill(spPr, model.Fill);
                    PatchLine(spPr, model.Line);
                }

                if (model is AutoShape auto)
                    PatchTextBody(element, auto);
            }
            break;
            case "cxnSp":
            {
                var spPr = element.Element(PresentationNs + "spPr");
                if (spPr is not null)
                {
                    PatchTransform(spPr, DrawingNs + "xfrm", model);
                    PatchLine(spPr, model.Line);
                }
            }
            break;
            case "pic":
            {
                var spPr = element.Element(PresentationNs + "spPr");
                if (spPr is not null)
                    PatchTransform(spPr, DrawingNs + "xfrm", model);
            }
            break;
            case "graphicFrame":
                PatchTransform(element, PresentationNs + "xfrm", model);
            break;
            case "grpSp":
            {
                var grpSpPr = element.Element(PresentationNs + "grpSpPr");
                if (grpSpPr is not null)
                    PatchTransform(grpSpPr, DrawingNs + "xfrm", model);
            }
            break;
        }
    }

    // Sets the shape's offset/extents (and, for an a:xfrm, rotation/flips) from the model. A group's
    // child offsets (chOff/chExt) are left untouched.
    private static void PatchTransform(XElement container, XName transformName, Shape model)
    {
        var transform = container.Element(transformName);
        if (transform is null)
        {
            transform = new XElement(transformName);
            container.AddFirst(transform);
        }

        // Rotation and flips live on the a:xfrm only — a graphicFrame's p:xfrm has no such attributes.
        if (transformName == DrawingNs + "xfrm")
        {
            transform.SetAttributeValue("rot", model.RotationDegrees != 0 ? (int)Math.Round(model.RotationDegrees * 60000) : (int?)null);
            transform.SetAttributeValue("flipH", model.FlipHorizontal ? "1" : null);
            transform.SetAttributeValue("flipV", model.FlipVertical ? "1" : null);
        }

        var offset = transform.Element(DrawingNs + "off");
        if (offset is null)
        {
            offset = new XElement(DrawingNs + "off");
            transform.AddFirst(offset);
        }

        offset.SetAttributeValue("x", model.X.Value);
        offset.SetAttributeValue("y", model.Y.Value);

        var extents = transform.Element(DrawingNs + "ext");
        if (extents is null)
        {
            extents = new XElement(DrawingNs + "ext");
            offset.AddAfterSelf(extents);
        }

        extents.SetAttributeValue("cx", model.Width.Value);
        extents.SetAttributeValue("cy", model.Height.Value);
    }

    // Replaces an explicit fill only — a shape that inherits its fill from the theme/placeholder has
    // no fill element, and adding one would override that inheritance (e.g. paint a shape black).
    private static void PatchFill(XElement spPr, FillFormat fill)
    {
        if (fill.Type is not (FillType.Solid or FillType.None))
            return;

        var existing = spPr.Elements().FirstOrDefault(static e => FillElementNames.Contains(e.Name));
        if (existing is null)
            return;

        var holder = new XElement("holder");
        FillWriter.Write(holder, fill);
        if (holder.Elements().FirstOrDefault() is { } replacement)
            existing.ReplaceWith(replacement);
    }

    // Replaces an explicit outline only — same inheritance reasoning as PatchFill.
    private static void PatchLine(XElement spPr, LineFormat line)
    {
        var existing = spPr.Element(DrawingNs + "ln");
        if (existing is null)
            return;

        var holder = new XElement("holder");
        LineWriter.Write(holder, line);
        if (holder.Element(DrawingNs + "ln") is { } replacement)
            existing.ReplaceWith(replacement);
    }

    // Replaces an existing text body with the model's — never adds one to a shape that has none.
    private static void PatchTextBody(XElement shapeElement, AutoShape model)
    {
        var existing = shapeElement.Element(PresentationNs + "txBody");
        existing?.ReplaceWith(Writing.TextWriter.WriteAsShape(model.TextFrame));
    }

    private static IEnumerable<SlidePart> OrderedSlideParts(PresentationPart presPart)
    {
        var idList = presPart.Presentation?.SlideIdList;
        if (idList is null)
        {
            foreach (var sp in presPart.SlideParts)
                yield return sp;

            yield break;
        }

        foreach (var rId in idList.Elements<P.SlideId>().Select(static slideId => slideId.RelationshipId?.Value).OfType<string>())
        {
            if (presPart.GetPartById(rId) is SlidePart sp)
                yield return sp;
        }
    }
}
