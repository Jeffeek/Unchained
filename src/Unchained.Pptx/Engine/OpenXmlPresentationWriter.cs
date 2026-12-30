using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using System.Xml.Linq;
using Unchained.Ooxml.Drawing;
using Unchained.Ooxml.Engine;
using Unchained.Ooxml.Media;
using Unchained.Ooxml.Xml;
using Unchained.Pptx.Animations;
using Unchained.Pptx.Core;
using Unchained.Pptx.Core.Xml;
using Unchained.Pptx.Parsing;
using Unchained.Pptx.Shapes;
using Unchained.Pptx.Slides;
using Unchained.Pptx.Writing;
using P = DocumentFormat.OpenXml.Presentation;
using SdkPresentationDocument = DocumentFormat.OpenXml.Packaging.PresentationDocument;
using TextWriter = Unchained.Pptx.Writing.TextWriter;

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
    private const string DecorativeExtensionUri = "{C183D7F6-B498-43B3-948B-1728B52AA6E4}";
    private static readonly XNamespace DecorativeNs = "http://schemas.microsoft.com/office/drawing/2017/decorative";

    private static readonly XName[] FillElementNames =
    [
        DmlNames.Dml + "noFill", DmlNames.Dml + "solidFill", DmlNames.Dml + "gradFill",
        DmlNames.Dml + "blipFill", DmlNames.Dml + "pattFill", DmlNames.Dml + "grpFill"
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

        // A presentation with no slide id list has no slides to reconcile (e.g. a template with only
        // masters/layouts).
        var added = new HashSet<Slide>();
        var charts = new List<(Slide, ChartShape)>();
        var jumps = new List<(Slide, string, int)>();
        if (presPart.Presentation?.SlideIdList is { } slideIdList)
        {
            ReconcileSlides(presPart, slideIdList, document.Slides, added, charts, jumps);
            presPart.Presentation.Save();
        }

        return PresentationWriter.Complete(engine.Save(), document, added, charts, jumps);
    }

    // Matches model slides to the package's slide parts by slide id: a kept slide is patched in
    // place, a removed slide's part is deleted. The SlideIdList is then rebuilt in model order.
    // An added slide is left to PresentationWriter, as this package never gets it.
    private static void ReconcileSlides(
        OpenXmlPartContainer presPart,
        OpenXmlElement slideIdList,
        SlideCollection modelSlides,
        HashSet<Slide> added,
        List<(Slide, ChartShape)> charts,
        List<(Slide, string, int)> jumps
    )
    {
        var existing = new Dictionary<uint, (SlidePart Part, P.SlideId SlideId)>();
        foreach (var slideId in slideIdList.Elements<P.SlideId>())
        {
            var id = slideId.Id?.Value ?? 0;
            var rId = slideId.RelationshipId?.Value;
            if (id != 0 && rId is not null && presPart.GetPartById(rId) is SlidePart part)
                existing[id] = (part, slideId);
        }

        var kept = new List<(Slide Model, SlidePart Part, P.SlideId SlideId)>();
        foreach (var modelSlide in modelSlides)
        {
            if (existing.Remove(modelSlide.SlideId, out var match))
            {
                modelSlide.PartUri = match.Part.Uri.ToString();
                kept.Add((modelSlide, match.Part, match.SlideId));
            }
            else
                _ = added.Add(modelSlide);
        }

        foreach (var (part, _) in existing.Values)
            _ = presPart.DeletePart(part);

        var links = new SlideLinks(modelSlides, [.. kept.Select(static k => k.Part)], charts, jumps);
        slideIdList.RemoveAllChildren<P.SlideId>();
        foreach (var (model, part, slideId) in kept)
        {
            PatchSlidePart(part, model, links);
            _ = slideIdList.AppendChild(slideId);
        }
    }

    // What links and new charts need: the slides, the parts of those that stay in the package, and the lists of charts
    // and links to slides that PresentationWriter writes, when every slide has its part.
    private sealed record SlideLinks(
        SlideCollection Slides,
        HashSet<SlidePart> Parts,
        List<(Slide Slide, ChartShape Chart)> Charts,
        List<(Slide Slide, string RelationshipId, int TargetNumber)> Jumps
    );

    private static string WriteWholeSlide(SlidePart part, Slide modelSlide)
    {
        // A blip needs an image part in this package before its id is written.
        foreach (var image in ShapeTextWalker.EnumerateImages(modelSlide.Background, modelSlide.Shapes).Distinct())
            EnsureImagePart(part, image);

        return SlideWriter.Write(modelSlide).ToString(SaveOptions.DisableFormatting);
    }

    // Patches a single slide part in place: shapes, transition, and background — preserving all other
    // slide XML (timing/animations, colour-map overrides, unmodelled content) verbatim.
    private static void PatchSlidePart(SlidePart part, Slide modelSlide, SlideLinks links)
    {
        var slideXml = OoXmlHelper.ParseDrawingXml(part.Slide?.OuterXml ?? string.Empty);
        var spTree = slideXml.Element(PmlNames.Pml + "cSld")?.Element(PmlNames.Pml + "spTree");

        if (spTree is null)
        {
            part.Slide = new P.Slide(WriteWholeSlide(part, modelSlide));
            part.Slide.Save();
            return;
        }

        ReconcileShapes(part, spTree, modelSlide, links);
        PatchTransition(slideXml, modelSlide.Transition);
        PatchBackground(part, slideXml, modelSlide.Background);
        RemoveLostLinks(part, slideXml, links);
        part.Slide = new P.Slide(slideXml.ToString(SaveOptions.DisableFormatting));
        part.Slide.Save();
    }

    // Removes the links that lead nowhere, also from content that is not patched, and what still refers to removed slides.
    private static void RemoveLostLinks(SlidePart part, XElement slideXml, SlideLinks links)
    {
        foreach (var removed in part.Parts.Where(p => p.OpenXmlPart is SlidePart slide && !links.Parts.Contains(slide)).ToList())
            _ = part.DeletePart(removed.RelationshipId);

        var ids = part.Parts.Select(static p => p.RelationshipId)
            .Concat(part.HyperlinkRelationships.Select(static r => r.Id))
            .Concat(part.ExternalRelationships.Select(static r => r.Id))
            .Concat(links.Jumps.Select(static jump => jump.RelationshipId))
            .ToHashSet(StringComparer.Ordinal);
        slideXml.Descendants()
            .Where(e => e.Name.Namespace == DmlNames.Dml
                        && e.Name.LocalName is "hlinkClick" or "hlinkHover" or "hlinkMouseOver"
                        && (string?)e.Attribute(PmlNames.Relationships + "id") is { Length: > 0 } id
                        && !ids.Contains(id)
            )
            .ToList()
            .Remove();
    }

    // Writes the transition only when the model carries one (TransitionWriter returns null otherwise),
    // so a slide whose transition wasn't edited keeps its original element verbatim.
    private static void PatchTransition(XContainer slideXml, SlideTransition transition)
    {
        var generated = TransitionWriter.Write(transition);
        if (generated is null)
            return;

        var existing = slideXml.Element(PmlNames.Pml + "transition");
        if (existing is not null)
        {
            var loaded = new SlideTransition();
            TransitionParser.Parse(existing, loaded);
            if (XNode.DeepEquals(TransitionWriter.Write(loaded), generated))
                return;

            existing.ReplaceWith(generated);
            return;
        }

        // In CT_Slide order, transition follows cSld/clrMapOvr and precedes timing.
        var anchor = slideXml.Element(PmlNames.Pml + "clrMapOvr") ?? slideXml.Element(PmlNames.Pml + "cSld");
        if (anchor is not null)
            anchor.AddAfterSelf(generated);
        else
            slideXml.AddFirst(generated);
    }

    // Writes an explicit slide background only when the model carries a fill, so slides that inherit
    // their background from the layout/master are left untouched.
    private static void PatchBackground(SlidePart part, XContainer slideXml, SlideBackground background)
    {
        if (background.Fill.Type == FillType.None)
            return;

        var cSld = slideXml.Element(PmlNames.Pml + "cSld");
        if (cSld is null)
            return;

        var existing = cSld.Element(PmlNames.Pml + "bg");
        var loaded = new SlideBackground();
        BackgroundParser.Parse(existing, loaded);
        if (loaded.Fill.Type == background.Fill.Type
            && loaded.Fill.Picture?.RelationshipId == background.Fill.Picture?.RelationshipId
            && (loaded.Fill.Type == FillType.Picture || XNode.DeepEquals(LoadedFill.Generate(loaded.Fill), LoadedFill.Generate(background.Fill))))
            return;

        if (background.Fill is { Type: FillType.Picture, Picture.Image: { } image } && !HasImagePart(part, image))
            EnsureImagePart(part, image);

        var bgProperties = new XElement(PmlNames.Pml + "bgPr");
        FillWriter.Write(bgProperties, background.Fill);
        bgProperties.Add(new XElement(DmlNames.Dml + "effectLst"));
        var bg = new XElement(PmlNames.Pml + "bg", bgProperties);

        if (existing is not null)
            existing.ReplaceWith(bg);
        else
            cSld.AddFirst(bg); // bg is the first child of cSld
    }

    // Matches live shape elements to model shapes by id: kept shapes are patched in place, removed
    // ones are dropped, added ones are generated. The result is re-inserted in model order after the
    // tree's own non-visual/group-props header.
    private static void ReconcileShapes(SlidePart part, XContainer spTree, Slide modelSlide, SlideLinks links)
    {
        var existing = spTree.Elements().Where(ShapeParser.IsShape).ToList();

        var byId = new Dictionary<uint, XElement>();
        foreach (var element in existing)
        {
            var id = ShapeParser.ReadShapeId(element);
            if (id != 0)
                _ = byId.TryAdd(id, element);
        }

        var ordered = new List<XElement>();
        foreach (var model in modelSlide.Shapes)
        {
            // A new shape is generated on every save, also when an earlier save has put it into this package.
            if (model is { ShapeId: not 0, RawElement: not null } && byId.TryGetValue(model.ShapeId, out var matched))
            {
                PatchShape(part, matched, model, modelSlide, links);
                ordered.Add(matched);
                continue;
            }

            // A newly-added picture's image isn't in this slide part yet (its model relationship id,
            // if any, comes from the model's media store, not the SDK package) — add it and wire the
            // relationship id the generated blip will reference.
            foreach (var image in ShapeTextWalker.EnumerateImages([model]).Where(image => !HasImagePart(part, image)))
                EnsureImagePart(part, image);

            foreach (var action in ShapeTextWalker.EnumerateAllShapes([model]).Select(static s => s.ClickAction).OfType<HyperlinkAction>().Distinct())
                action.RelationshipId = LinkTo(part, modelSlide, links, action.RelationshipId, action.Url, action.TargetSlideNumber) ?? LostId();
            LinkText(part, model, modelSlide, links);

            if (model is ChartShape { RawElement: null } chart)
            {
                chart.RelationshipId = NewId();
                links.Charts.Add((modelSlide, chart));
            }

            if (ShapeWriter.Write(model) is { } generated)
                ordered.Add(generated);
        }

        foreach (var element in existing.Except(ordered))
            element.Remove();

        // A shape moves only when its order changed, so that other content (alternate content) keeps its place.
        var anchor = spTree.Elements().LastOrDefault(static e => e.Name == PmlNames.NonVisualGroupShapeProperties || e.Name == PmlNames.GroupShapeProperties);
        foreach (var element in ordered)
        {
            var next = (anchor?.ElementsAfterSelf() ?? spTree.Elements()).FirstOrDefault(ShapeParser.IsShape);
            if (next != element)
            {
                if (element.Parent is not null)
                    element.Remove();
                if (next is not null)
                    next.AddBeforeSelf(element);
                else if (spTree.Element(PmlNames.Pml + "extLst") is { } extensions)
                    extensions.AddBeforeSelf(element);
                else
                    spTree.Add(element);
            }

            anchor = element;
        }
    }

    private static XElement? CommonProperties(XElement shapeElement) =>
        shapeElement.Elements().Elements(PmlNames.CommonNonVisualProperties).FirstOrDefault();

    private static void PatchShape(SlidePart part, XElement element, Shape model, Slide modelSlide, SlideLinks links)
    {
        PatchNonVisual(part, element, model, modelSlide, links);

        switch (element.Name.LocalName)
        {
            case "sp":
            {
                var spPr = element.Element(PmlNames.Pml + "spPr");
                if (spPr is not null)
                {
                    PatchTransform(spPr, DmlNames.Dml + "xfrm", model);
                    var loaded = new AutoShape();
                    ShapeParser.ReadShapeProperties(spPr, loaded);
                    if (model is AutoShape shape && shape.ShapeType != loaded.ShapeType)
                        ReplaceGeometry(spPr, model);
                    PatchFill(spPr, model.Fill);
                    PatchLine(spPr, model.Line);
                    PatchEffects(spPr, model.Effects);
                }

                if (model is AutoShape auto)
                {
                    LinkText(part, auto, modelSlide, links);
                    PatchTextBody(element, auto);
                }
            }
            break;
            case "cxnSp":
            {
                var spPr = element.Element(PmlNames.Pml + "spPr");
                if (spPr is not null)
                {
                    PatchTransform(spPr, DmlNames.Dml + "xfrm", model);
                    if (model is ConnectorShape connector && connector.ConnectorType != ShapeParser.ReadConnectorType(spPr))
                        ReplaceGeometry(spPr, connector);

                    PatchLine(spPr, model.Line);
                    PatchEffects(spPr, model.Effects);
                }
            }
            break;
            case "pic":
            {
                var spPr = element.Element(PmlNames.Pml + "spPr");
                if (spPr is not null)
                {
                    PatchTransform(spPr, DmlNames.Dml + "xfrm", model);
                    PatchEffects(spPr, model.Effects);
                }
            }
            break;
            case "graphicFrame":
                PatchTransform(element, PmlNames.Pml + "xfrm", model);
            break;
            case "grpSp":
            {
                var grpSpPr = element.Element(PmlNames.Pml + "grpSpPr");
                if (grpSpPr is not null)
                    PatchTransform(grpSpPr, DmlNames.Dml + "xfrm", model);
            }
            break;
        }
    }

    private static void ReplaceGeometry(XElement spPr, Shape model)
    {
        spPr.Elements().Where(static e => e.Name == DmlNames.PresetGeometry || e.Name == DmlNames.CustomGeometry).Remove();
        var geometry = ShapeWriter.CreateGeometry(model);
        if (spPr.Element(DmlNames.Transform) is { } transform)
            transform.AddAfterSelf(geometry);
        else
            spPr.AddFirst(geometry); // the position comes from the layout
    }

    // Name, alt-text (descr), alt-title, hidden, hyperlink, and the decorative flag all live on the
    // shape's cNvPr.
    private static void PatchNonVisual(SlidePart part, XElement shapeElement, Shape model, Slide modelSlide, SlideLinks links)
    {
        if (CommonProperties(shapeElement) is not { } cNvPr)
            return;

        cNvPr.SetAttributeValue("name", model.Name);
        cNvPr.SetAttributeValue("descr", string.IsNullOrEmpty(model.AltText) ? null : model.AltText);
        cNvPr.SetAttributeValue("title", string.IsNullOrEmpty(model.AltTextTitle) ? null : model.AltTextTitle);
        cNvPr.SetAttributeValue("hidden", model.IsHidden ? "1" : null);

        PatchHyperlink(part, cNvPr, model, modelSlide, links);
        PatchDecorative(cNvPr, model);
    }

    // Writes the click hyperlink with the relationship it needs.
    private static void PatchHyperlink(SlidePart part, XElement cNvPr, Shape model, Slide modelSlide, SlideLinks links)
    {
        var existing = cNvPr.Element(DmlNames.HyperlinkClick);
        if (model.ClickAction is not { } action)
        {
            existing?.Remove();
            return;
        }

        var loadedId = (string?)existing?.Attribute(PmlNames.Relationships + "id") ?? string.Empty;
        action.RelationshipId = LinkTo(part, modelSlide, links, loadedId, action.Url, action.TargetSlideNumber) ?? LostId();
        var link = ShapeWriter.WriteClickAction(action, existing, existing is null ? null : new XElement(existing));
        if (existing is not null)
            existing.ReplaceWith(link);
        else
            cNvPr.AddFirst(link); // hlinkClick is the first child of cNvPr
    }

    // Gives the links on the text of a shape the relationships they need.
    private static void LinkText(SlidePart part, Shape model, Slide modelSlide, SlideLinks links)
    {
        foreach (var link in ShapeTextWalker.EnumerateRunHyperlinks([model]).Distinct())
            link.RelationshipId = LinkTo(part, modelSlide, links, link.RelationshipId, link.Url, link.TargetSlideNumber) ?? LostId();
    }

    // The id of a relationship to the target of a link: the current one while it leads there, otherwise a new one.
    // Null when the link has no target any more. An action such as "next slide" needs no relationship.
    private static string? LinkTo(SlidePart part, Slide modelSlide, SlideLinks links, string id, string? url, int? number)
    {
        if (!string.IsNullOrEmpty(url))
        {
            return part.HyperlinkRelationships.Any(r => r.Id == id && r.Uri.OriginalString == url)
                ? id
                : part.AddHyperlinkRelationship(new Uri(url, UriKind.RelativeOrAbsolute), true).Id;
        }

        var target = part.Parts.FirstOrDefault(p => p.RelationshipId == id).OpenXmlPart;
        if (number is null)
            return id.Length == 0 || target is not (null or SlidePart) ? id : null;
        if (number < 1 || number > links.Slides.Count)
            return null;
        if (target is SlidePart && target.Uri.ToString() == links.Slides[number.Value - 1].PartUri)
            return id;

        var newId = NewId();
        links.Jumps.Add((modelSlide, newId, number.Value));
        return newId;
    }

    private static string NewId() => $"R{Guid.NewGuid():N}";

    // An id without a relationship, by which RemoveLostLinks finds a link that has no target any more.
    private static string LostId() => NewId();

    // Adds/removes the Office 2017 "decorative" extension in cNvPr's extLst.
    private static void PatchDecorative(XContainer cNvPr, Shape model)
    {
        var extLst = cNvPr.Element(DmlNames.Dml + DmlNames.Extended.LocalName);
        if (model.IsDecorative == ShapeParser.IsDecorative(extLst))
            return;

        var decorativeExt = extLst?.Elements(DmlNames.Dml + "ext")
            .FirstOrDefault(static e => e.Elements().Any(static d => d.Name.LocalName == "decorative"));

        if (model.IsDecorative)
        {
            if (decorativeExt is not null)
                return;

            if (extLst is null)
            {
                extLst = new XElement(DmlNames.Dml + "extLst");
                cNvPr.Add(extLst);
            }

            extLst.Add(
                new XElement(
                    DmlNames.Dml + "ext",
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

    // The id of an image is the one it has on the slide it was loaded with or written for last.
    private static bool HasImagePart(OpenXmlPartContainer part, EmbeddedImage image)
    {
        if (part.Parts.FirstOrDefault(p => p.RelationshipId == image.RelationshipId).OpenXmlPart is not ImagePart imagePart)
            return false;

        using var stream = imagePart.GetStream();
        using var data = new MemoryStream();
        stream.CopyTo(data);
        return data.ToArray().AsSpan().SequenceEqual(image.Data.Span);
    }

    private static void EnsureImagePart(SlidePart part, EmbeddedImage image)
    {
        var imagePart = part.AddImagePart(image.ContentType);
        using var stream = new MemoryStream(image.Data.ToArray());
        imagePart.FeedData(stream);
        image.RelationshipId = part.GetIdOfPart(imagePart);
    }

    // Sets the shape's offset/extents (and, for an a:xfrm, rotation/flips) from the model. A group's
    // child offsets (chOff/chExt) are left untouched.
    private static void PatchTransform(XContainer container, XName transformName, Shape model)
    {
        var transform = container.Element(transformName);
        if (transform is null)
        {
            if (model is { RotationDegrees: 0, FlipHorizontal: false, FlipVertical: false }
                && model.InheritedGeometry == (model.X, model.Y, model.Width, model.Height))
                return; // the position still comes from the layout

            transform = new XElement(transformName);
            container.AddFirst(transform);
        }

        // Rotation and flips live on the a:xfrm only — a graphicFrame's p:xfrm has no such attributes.
        if (transformName == DmlNames.Dml + "xfrm")
        {
            transform.SetAttributeValue("rot", model.RotationDegrees != 0 ? (int)Math.Round(model.RotationDegrees * 60000) : null);
            transform.SetAttributeValue("flipH", model.FlipHorizontal ? "1" : null);
            transform.SetAttributeValue("flipV", model.FlipVertical ? "1" : null);
        }

        var offset = transform.Element(DmlNames.Dml + "off");
        if (offset is null)
        {
            offset = new XElement(DmlNames.Dml + "off");
            transform.AddFirst(offset);
        }

        offset.SetAttributeValue("x", model.X.Value);
        offset.SetAttributeValue("y", model.Y.Value);

        var extents = transform.Element(DmlNames.Dml + "ext");
        if (extents is null)
        {
            extents = new XElement(DmlNames.Dml + "ext");
            offset.AddAfterSelf(extents);
        }

        extents.SetAttributeValue("cx", model.Width.Value);
        extents.SetAttributeValue("cy", model.Height.Value);
    }

    // Writes the model's fill (solid/none/gradient/pattern). An existing explicit fill is replaced;
    // when a shape has none it inherits from the theme, so a fill is inserted only when the model
    // actually carries one — leaving genuine inheritance untouched. Picture/group fills reference
    // package relationships, so their original element is preserved in place.
    private static void PatchFill(XContainer spPr, FillFormat fill)
    {
        if (fill.Type is FillType.Picture or FillType.Group)
            return;

        var existing = spPr.Elements().FirstOrDefault(static e => FillElementNames.Contains(e.Name));
        if (existing is null && fill.Type == FillType.None)
            return;

        var holder = new XElement("holder");
        FillWriter.Write(holder, fill);
        if (holder.Elements().FirstOrDefault() is not { } replacement)
            return;

        if (existing is not null)
            existing.ReplaceWith(replacement);
        else
            InsertFill(spPr, replacement);
    }

    // Writes the model's outline. An existing outline is replaced; when a shape has none it inherits,
    // so an outline is inserted only when the model carries an explicit one.
    private static void PatchLine(XContainer spPr, LineFormat line)
    {
        var existing = spPr.Element(DmlNames.Dml + "ln");
        if (existing is null && !HasExplicitLine(line))
            return;

        var holder = new XElement("holder");
        LineWriter.Write(holder, line);
        if (holder.Element(DmlNames.Dml + "ln") is not { } replacement)
            return;

        if (existing is not null)
            existing.ReplaceWith(replacement);
        else
            InsertLine(spPr, replacement);
    }

    private static bool HasExplicitLine(LineFormat line) =>
        line.Fill.Type != FillType.None || line.WidthPoints.HasValue;

    // Fill follows the geometry (and precedes the outline) in the spPr schema order.
    private static void InsertFill(XContainer spPr, XElement fill)
    {
        var anchor = spPr.Element(DmlNames.Dml + "prstGeom")
                     ?? spPr.Element(DmlNames.Dml + "custGeom")
                     ?? spPr.Element(DmlNames.Dml + "xfrm");
        if (anchor is not null)
            anchor.AddAfterSelf(fill);
        else
            spPr.AddFirst(fill);
    }

    // Outline follows the fill (or the geometry) in the spPr schema order.
    private static void InsertLine(XContainer spPr, XElement line)
    {
        var anchor = spPr.Elements().LastOrDefault(static e => FillElementNames.Contains(e.Name))
                     ?? spPr.Element(DmlNames.Dml + "prstGeom")
                     ?? spPr.Element(DmlNames.Dml + "custGeom")
                     ?? spPr.Element(DmlNames.Dml + "xfrm");
        if (anchor is not null)
            anchor.AddAfterSelf(line);
        else
            spPr.Add(line);
    }

    // Effects are read into the model on the SDK load path, so re-emitting is faithful: replace or
    // insert when the model has effects, remove when it has none.
    private static void PatchEffects(XContainer spPr, EffectFormat effects)
    {
        var generated = EffectWriter.Write(effects);
        var existing = spPr.Element(DmlNames.Dml + "effectLst");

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
        var anchor = spPr.Element(DmlNames.Dml + "ln")
                     ?? spPr.Elements().LastOrDefault(static e => FillElementNames.Contains(e.Name))
                     ?? spPr.Element(DmlNames.Dml + "prstGeom")
                     ?? spPr.Element(DmlNames.Dml + "custGeom")
                     ?? spPr.Element(DmlNames.Dml + "xfrm");
        if (anchor is not null)
            anchor.AddAfterSelf(generated);
        else
            spPr.Add(generated);
    }

    // Replaces an existing text body with the model's — never adds one to a shape that has none.
    private static void PatchTextBody(XContainer shapeElement, AutoShape model)
    {
        var existing = shapeElement.Element(PmlNames.Pml + "txBody");
        existing?.ReplaceWith(TextWriter.WriteAsShape(model.TextFrame));
    }
}
