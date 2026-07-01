using System.Xml.Linq;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using Unchained.Ooxml.Drawing;
using Unchained.Ooxml.Media;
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
///     Each slide is reconciled against its live XML by shape id: a shape still present keeps its
///     original element (blip relationships, unmodelled attributes, theme inheritance — all verbatim)
///     with only the model-owned sub-elements rewritten (transform, non-visual name/alt/hidden, fill,
///     line, effects, text body); a removed shape's element is dropped; an added shape is generated
///     with the custom <see cref="SlideWriter" />/<see cref="ShapeWriter" />. Fill/line are rewritten
///     only when the shape already carries an explicit element, so inherited theme fills/outlines are
///     never clobbered. Requires a live engine; callers must check <see cref="CanSave" />.
/// </remarks>
internal static class OpenXmlPresentationWriter
{
    private static readonly XNamespace DrawingNs = "http://schemas.openxmlformats.org/drawingml/2006/main";
    private static readonly XNamespace PresentationNs = "http://schemas.openxmlformats.org/presentationml/2006/main";
    private static readonly XNamespace RelationshipsNs = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static readonly XNamespace DecorativeNs = "http://schemas.microsoft.com/office/drawing/2017/decorative";
    private const string DecorativeExtensionUri = "{C183D7F6-B498-43B3-948B-1728B52AA6E4}";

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

            // Parse the slide's existing XML so unmodelled content survives byte-for-byte.
            var slideXml = XElement.Parse(part.Slide?.OuterXml ?? string.Empty);
            var spTree = slideXml.Element(PresentationNs + "cSld")?.Element(PresentationNs + "spTree");

            if (spTree is not null)
            {
                ReconcileShapes(part, spTree, modelSlides[i].Shapes);
                part.Slide = new P.Slide(slideXml.ToString(SaveOptions.DisableFormatting));
            }
            else
            {
                part.Slide = new P.Slide(SlideWriter.Write(modelSlides[i]).ToString(SaveOptions.DisableFormatting));
            }

            part.Slide.Save();
        }

        return engine.Save();
    }

    // Matches live shape elements to model shapes by id: kept shapes are patched in place, removed
    // ones are dropped, added ones are generated. The result is re-inserted in model order after the
    // tree's own non-visual/group-props header.
    private static void ReconcileShapes(SlidePart part, XElement spTree, ShapeCollection modelShapes)
    {
        var existing = spTree.Elements().Where(IsShapeElement).ToList();

        var byId = new Dictionary<uint, XElement>();
        foreach (var element in existing)
        {
            var id = ShapeIdOf(element);
            if (id != 0)
                byId.TryAdd(id, element);
        }

        var ordered = new List<XElement>();
        foreach (var model in modelShapes)
        {
            if (model.ShapeId != 0 && byId.TryGetValue(model.ShapeId, out var matched))
            {
                PatchShape(part, matched, model);
                ordered.Add(matched);
                continue;
            }

            // A newly-added picture's image isn't in this slide part yet (its model relationship id,
            // if any, comes from the model's media store, not the SDK package) — add it and wire the
            // relationship id the generated blip will reference.
            if (model is PictureShape { Image: { } image } && !HasImagePart(part, image.RelationshipId))
                EnsureImagePart(part, image);

            if (ShapeWriter.Write(model) is { } generated)
            {
                if (model is PictureShape)
                    NormalizeBlipEmbed(generated);
                ordered.Add(generated);
            }
        }

        foreach (var element in existing)
            element.Remove();

        var anchor = spTree.Elements().LastOrDefault(static e => e.Name.LocalName is "nvGrpSpPr" or "grpSpPr");
        foreach (var element in ordered)
        {
            if (anchor is not null)
            {
                anchor.AddAfterSelf(element);
                anchor = element;
            }
            else
            {
                spTree.Add(element);
            }
        }
    }

    private static bool IsShapeElement(XElement element) =>
        element.Name.LocalName is "sp" or "pic" or "graphicFrame" or "grpSp" or "cxnSp";

    private static uint ShapeIdOf(XElement shapeElement)
    {
        var nv = shapeElement.Elements().FirstOrDefault(static e => e.Name.LocalName.StartsWith("nv", StringComparison.Ordinal));
        var idValue = nv?.Element(PresentationNs + "cNvPr")?.Attribute("id")?.Value;
        return uint.TryParse(idValue, out var id) ? id : 0u;
    }

    private static void PatchShape(SlidePart part, XElement element, Shape model)
    {
        PatchNonVisual(part, element, model);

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
                    PatchEffects(spPr, model.Effects);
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
                    PatchEffects(spPr, model.Effects);
                }
            }
            break;
            case "pic":
            {
                var spPr = element.Element(PresentationNs + "spPr");
                if (spPr is not null)
                {
                    PatchTransform(spPr, DrawingNs + "xfrm", model);
                    PatchEffects(spPr, model.Effects);
                }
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

    // Name, alt-text (descr), alt-title, hidden, hyperlink, and the decorative flag all live on the
    // shape's cNvPr.
    private static void PatchNonVisual(SlidePart part, XElement shapeElement, Shape model)
    {
        var nv = shapeElement.Elements().FirstOrDefault(static e => e.Name.LocalName.StartsWith("nv", StringComparison.Ordinal));
        var cNvPr = nv?.Element(PresentationNs + "cNvPr");
        if (cNvPr is null)
            return;

        cNvPr.SetAttributeValue("name", model.Name);
        cNvPr.SetAttributeValue("descr", string.IsNullOrEmpty(model.AltText) ? null : model.AltText);
        cNvPr.SetAttributeValue("title", string.IsNullOrEmpty(model.AltTextTitle) ? null : model.AltTextTitle);
        cNvPr.SetAttributeValue("hidden", model.IsHidden ? "1" : null);

        PatchHyperlink(part, cNvPr, model);
        PatchDecorative(cNvPr, model);
    }

    // Sets/clears the click hyperlink, adding an external OPC relationship for the URL when needed.
    private static void PatchHyperlink(SlidePart part, XElement cNvPr, Shape model)
    {
        var existing = cNvPr.Element(DrawingNs + "hlinkClick");
        var url = model.ClickAction?.Url;

        if (string.IsNullOrEmpty(url))
        {
            existing?.Remove();
            return;
        }

        var relationshipId = EnsureHyperlinkRelationship(part, model.ClickAction!, url);

        var hlink = existing;
        if (hlink is null)
        {
            hlink = new XElement(DrawingNs + "hlinkClick");
            // hlinkClick precedes any extLst in cNvPr's child order.
            var extLst = cNvPr.Element(DrawingNs + "extLst");
            if (extLst is not null)
                extLst.AddBeforeSelf(hlink);
            else
                cNvPr.Add(hlink);
        }

        hlink.SetAttributeValue(RelationshipsNs + "id", relationshipId);
    }

    private static string EnsureHyperlinkRelationship(SlidePart part, HyperlinkAction action, string url)
    {
        if (!string.IsNullOrEmpty(action.RelationshipId)
            && part.HyperlinkRelationships.Any(r => r.Id == action.RelationshipId))
            return action.RelationshipId;

        var relationship = part.AddHyperlinkRelationship(new Uri(url, UriKind.RelativeOrAbsolute), true);
        action.RelationshipId = relationship.Id;
        return relationship.Id;
    }

    // Adds/removes the Office 2017 "decorative" extension in cNvPr's extLst.
    private static void PatchDecorative(XElement cNvPr, Shape model)
    {
        var extLst = cNvPr.Element(DrawingNs + "extLst");
        var decorativeExt = extLst?.Elements(DrawingNs + "ext")
            .FirstOrDefault(static e => (string?)e.Attribute("uri") == DecorativeExtensionUri);

        if (model.IsDecorative)
        {
            if (decorativeExt is not null)
                return;

            if (extLst is null)
            {
                extLst = new XElement(DrawingNs + "extLst");
                cNvPr.Add(extLst);
            }

            extLst.Add(
                new XElement(
                    DrawingNs + "ext",
                    new XAttribute("uri", DecorativeExtensionUri),
                    new XElement(DecorativeNs + "decorative", new XAttribute("val", "1"))
                )
            );

            return;
        }

        decorativeExt?.Remove();
        if (extLst is not null && !extLst.HasElements)
            extLst.Remove();
    }

    private static bool HasImagePart(SlidePart part, string relationshipId) =>
        !string.IsNullOrEmpty(relationshipId)
        && part.Parts.Any(p => p.RelationshipId == relationshipId && p.OpenXmlPart is ImagePart);

    private static void EnsureImagePart(SlidePart part, EmbeddedImage image)
    {
        var imagePart = part.AddImagePart(image.ContentType);
        using var stream = new MemoryStream(image.Data.ToArray());
        imagePart.FeedData(stream);
        image.RelationshipId = part.GetIdOfPart(imagePart);
    }

    // ShapeWriter emits the blip relationship as r:id, but a DrawingML <a:blip> references its image
    // through r:embed — rewrite it so the added picture resolves in the SDK package (and PowerPoint).
    private static void NormalizeBlipEmbed(XElement pictureElement)
    {
        var blip = pictureElement.Element(PresentationNs + "blipFill")?.Element(DrawingNs + "blip");
        var idAttribute = blip?.Attribute(RelationshipsNs + "id");
        if (idAttribute is null)
            return;

        blip!.SetAttributeValue(RelationshipsNs + "embed", idAttribute.Value);
        idAttribute.Remove();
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

    // Effects are read into the model on the SDK load path, so re-emitting is faithful: replace or
    // insert when the model has effects, remove when it has none.
    private static void PatchEffects(XElement spPr, EffectFormat effects)
    {
        var generated = EffectWriter.Write(effects);
        var existing = spPr.Element(DrawingNs + "effectLst");

        if (generated is null)
        {
            existing?.Remove();
            return;
        }

        if (existing is not null)
        {
            existing.ReplaceWith(generated);
            return;
        }

        // effectLst follows the outline in the spPr schema order.
        var anchor = spPr.Element(DrawingNs + "ln")
                     ?? spPr.Elements().LastOrDefault(static e => FillElementNames.Contains(e.Name))
                     ?? spPr.Element(DrawingNs + "prstGeom")
                     ?? spPr.Element(DrawingNs + "custGeom")
                     ?? spPr.Element(DrawingNs + "xfrm");
        if (anchor is not null)
            anchor.AddAfterSelf(generated);
        else
            spPr.Add(generated);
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
