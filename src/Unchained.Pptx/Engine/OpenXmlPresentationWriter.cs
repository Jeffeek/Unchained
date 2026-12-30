using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using System.Xml.Linq;
using Unchained.Ooxml.Engine;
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

namespace Unchained.Pptx.Engine;

/// <summary>
///     Phase 2 (M5b) SDK-backed save. Persists the modelled slide content onto the document's held
///     <see cref="OoxmlEngine" /> package and saves through it, so every OPC part the model does not
///     own (chart styles, embeddings, tags, presProps, etc.) passes through unchanged — fixing the
///     part-dropping the custom writer suffers.
/// </summary>
/// <remarks>
///     Each slide is written from its loaded XML by <see cref="SlideWriter.WriteLoaded" />, as masters and layouts
///     are: a shape that was not edited keeps its element, an edited one keeps what the model does not know.
///     The relationship ids in the loaded XML stay valid, because the package still has those relationships.
///     Requires a live engine; callers must check <see cref="CanSave" />.
/// </remarks>
internal static class OpenXmlPresentationWriter
{
    /// <summary>Whether <paramref name="document" /> can be saved through the SDK engine.</summary>
    public static bool CanSave(PresentationDocument document) => document.Engine is not null;

    /// <summary>
    ///     Persists modelled content onto the held SDK package and returns the saved bytes.
    ///     Throws when the document has no attached engine.
    /// </summary>
    public static byte[] Save(PresentationDocument document, Models.SaveOptions? options = null)
    {
        var engine = document.Engine
                     ?? throw new InvalidOperationException(
                         "SDK-backed save requires a document loaded via the OpenXML engine path."
                     );

        var sdkDoc = (SdkPresentationDocument)engine.Package;
        var presPart = sdkDoc.PresentationPart
                       ?? throw new PptxException("The held package has no presentation part.");

        if (presPart.Presentation is { SlideIdList: null } root && (document.Slides.Count > 0 || presPart.SlideParts.Any()))
            root.SlideIdList = ListSlides(presPart);

        var added = new HashSet<Slide>();
        var charts = new List<(Slide, ChartShape)>();
        var jumps = new List<(Slide, string, int)>();
        if (presPart.Presentation?.SlideIdList is { } slideIdList)
        {
            ReconcileSlides(presPart, slideIdList, document.Slides, added, charts, jumps);
            presPart.Presentation.Save();
        }

        return PresentationWriter.Complete(engine.Save(), document, added, charts, jumps, options);
    }

    // A presentation need not list its slides. The list names the ones it has as the parser numbered them on load,
    // so that they are matched and new ones can be added.
    private static P.SlideIdList ListSlides(PresentationPart presPart)
    {
        var id = 256u;
        return new P.SlideIdList(
            presPart.Parts.Where(static p => p.OpenXmlPart is SlidePart).Select(p => new P.SlideId { Id = id++, RelationshipId = p.RelationshipId }).ToList()
        );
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

        // Custom shows list their slides by relationship id.
        foreach (var entry in slideIdList.Parent!.Descendants<P.SlideListEntry>().Where(e => presPart.Parts.All(p => p.RelationshipId != e.Id?.Value)).ToList())
            entry.Remove();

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

    // Writes a slide into its part. Everything the model does not know stays as it was loaded.
    private static void PatchSlidePart(SlidePart part, Slide modelSlide, SlideLinks links)
    {
        RemoveSlideReferences(part, links);
        if (part.NotesSlidePart is { } notes)
            RemoveSlideReferences(notes, links);

        AssignImageIds(part, modelSlide);
        LinkShapes(part, modelSlide, links);
        PatchSmartArtText(part, modelSlide);

        // Always the loaded XML and not what an earlier save has left, so that every save gives the same.
        XElement slideXml;
        if (modelSlide.RawTree?.AncestorsAndSelf().Last() is { } loaded)
        {
            var ids = part.Parts.Select(static p => p.RelationshipId)
                .Concat(part.HyperlinkRelationships.Select(static r => r.Id))
                .Concat(part.ExternalRelationships.Select(static r => r.Id))
                .Concat(part.DataPartReferenceRelationships.Select(static r => r.Id))
                .Concat(links.Jumps.Select(static jump => jump.RelationshipId))
                .ToHashSet(StringComparer.Ordinal);
            slideXml = SlideWriter.WriteLoaded(loaded, modelSlide.Name, modelSlide.Background, modelSlide.Shapes, ids);
            PatchTransition(slideXml, modelSlide.Transition);
            PatchTiming(slideXml, modelSlide.Animations);
            if (modelSlide.IsHidden != (slideXml.GetAttrBool(PmlNames.AttributeShow) == false))
                slideXml.SetAttributeValue(PmlNames.AttributeShow, modelSlide.IsHidden ? "0" : null);
        }
        else
            slideXml = SlideWriter.Write(modelSlide);

        SlideWriter.RemoveLostLinks(slideXml);
        part.Slide = new P.Slide(slideXml.ToString(SaveOptions.DisableFormatting));
        part.Slide.Save();
    }

    private static void RemoveSlideReferences(OpenXmlPart part, SlideLinks links)
    {
        foreach (var removed in part.Parts.Where(p => p.OpenXmlPart is SlidePart slide && !links.Parts.Contains(slide)).ToList())
            _ = part.DeletePart(removed.RelationshipId);
    }

    // Gives new charts and all links of a slide the relationships they need.
    private static void LinkShapes(SlidePart part, Slide modelSlide, SlideLinks links)
    {
        var shapes = ShapeTextWalker.EnumerateAllShapes(modelSlide.Shapes).ToList();
        foreach (var chart in shapes.OfType<ChartShape>().Where(static chart => chart.RawElement == null))
        {
            chart.RelationshipId = NewId();
            links.Charts.Add((modelSlide, chart));
        }

        foreach (var action in ShapeTextWalker.EnumerateShapeLinks(modelSlide.Shapes).Distinct())
            action.RelationshipId = LinkTo(part, modelSlide, links, action.RelationshipId, action.Url, action.TargetSlideNumber) ?? SlideWriter.LostLinkId;
        foreach (var link in ShapeTextWalker.EnumerateRunHyperlinks(modelSlide.Shapes).Distinct())
            link.RelationshipId = LinkTo(part, modelSlide, links, link.RelationshipId, link.Url, link.TargetSlideNumber) ?? SlideWriter.LostLinkId;
    }

    // Gives the images of a slide the ids they have in its part, and adds the new ones to it.
    private static void AssignImageIds(SlidePart part, Slide modelSlide)
    {
        var images = ShapeTextWalker.EnumerateImages(modelSlide.Background, modelSlide.Shapes).Distinct().ToList();
        if (images.Count == 0)
            return;

        var loaded = part.Parts.Where(static p => p.OpenXmlPart is ImagePart).Select(static p => (p.RelationshipId, Data: Read(p.OpenXmlPart))).ToList();
        foreach (var image in images)
        {
            if (loaded.Find(p => p.Data.AsSpan().SequenceEqual(image.Data.Span)).RelationshipId is { } id)
            {
                image.RelationshipId = id;
                continue;
            }

            var imagePart = part.AddImagePart(image.ContentType);
            using var stream = new MemoryStream(image.Data.ToArray());
            imagePart.FeedData(stream);
            image.RelationshipId = part.GetIdOfPart(imagePart);
        }

        static byte[] Read(OpenXmlPart part)
        {
            using var stream = part.GetStream();
            using var data = new MemoryStream();
            stream.CopyTo(data);
            return data.ToArray();
        }
    }

    // Writes the transition when it differs from what loading that of the slide gives.
    private static void PatchTransition(XElement slideXml, SlideTransition transition)
    {
        var existing = SlideParser.ElementOrAlternateContent(slideXml, PmlNames.Transition);
        var current = SlideWriter.CurrentTransition(existing, transition);
        if (current == existing)
            return;

        if (current is null)
            existing!.Remove();
        else if (existing is not null)
            existing.ReplaceWith(current);
        else
            Place(slideXml, current, "clrMapOvr", "cSld");
    }

    // Writes the animations when they differ from what loading the timing of the slide gives.
    private static void PatchTiming(XElement slideXml, AnimationTimeline animations)
    {
        var existing = slideXml.Element(PmlNames.Timing);
        var loaded = new AnimationTimeline();
        if (existing is not null)
            AnimationParser.Parse(existing, loaded);
        if (!XNode.DeepEquals(AnimationWriter.Write(loaded), AnimationWriter.Write(animations)))
        {
            var generated = AnimationWriter.Write(animations, SlideWriter.ShapeIds(slideXml));
            if (generated is null)
                existing?.Remove();
            else if (existing is not null)
                existing.ReplaceWith(generated);
            else
                Place(slideXml, generated, "transition", "clrMapOvr", "cSld");
        }

        SlideWriter.RemoveTimingOfRemovedShapes(slideXml);
    }

    // Puts a new child of p:sld after the last of those that precede it in the schema. An alternate content form
    // of the same element is replaced by it, as a slide has only one.
    private static void Place(XElement slideXml, XElement child, params ReadOnlySpan<string> preceding)
    {
        slideXml.Elements().Where(e => e.Name.LocalName == "AlternateContent" && e.Descendants(child.Name).Any()).ToList().Remove();
        foreach (var name in preceding)
        {
            var anchor = slideXml.Elements().LastOrDefault(e => e.Name == PmlNames.Pml + name || e.Elements().Elements(PmlNames.Pml + name).Any());
            if (anchor is null)
                continue;

            anchor.AddAfterSelf(child);
            return;
        }

        slideXml.AddFirst(child);
    }

    // Writes the node texts of loaded SmartArt into its data part, where they differ from it.
    private static void PatchSmartArtText(SlidePart part, Slide modelSlide)
    {
        foreach (var art in ShapeTextWalker.EnumerateAllShapes(modelSlide.Shapes).OfType<SmartArtShape>().Where(static art => art.RawElement != null))
        {
            if (art.DataRelationshipId.Length == 0 || part.Parts.FirstOrDefault(p => p.RelationshipId == art.DataRelationshipId).OpenXmlPart is not DiagramDataPart data)
                continue;

            var xml = Load(data);
            var drawingPart = part.Parts.FirstOrDefault(p => p.RelationshipId == art.DrawingRelationshipId).OpenXmlPart;
            var drawing = drawingPart is null ? null : Load(drawingPart);
            if (!SmartArtParser.ApplyTextEdits(xml.Root!, art.Nodes, drawing?.Root))
                continue;

            Feed(data, xml);
            if (drawingPart is not null)
                Feed(drawingPart, drawing!);
        }

        return;

        static XDocument Load(OpenXmlPart part)
        {
            using var stream = part.GetStream(FileMode.Open, FileAccess.Read);
            return XDocument.Load(stream, LoadOptions.PreserveWhitespace);
        }

        static void Feed(OpenXmlPart part, XDocument xml)
        {
            using var stream = new MemoryStream(xml.ToUtf8Bytes());
            part.FeedData(stream);
        }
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
}
