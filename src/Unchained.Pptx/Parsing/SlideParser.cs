using System.Xml.Linq;
using Unchained.Ooxml.Opc;
using Unchained.Ooxml.Text;
using Unchained.Ooxml.Xml;
using Unchained.Pptx.Comments;
using Unchained.Pptx.Core.Xml;
using Unchained.Pptx.Media;
using Unchained.Pptx.Shapes;
using Unchained.Pptx.Slides;
using Unchained.Pptx.Writing;

namespace Unchained.Pptx.Parsing;

/// <summary>
///     Parses a single slide OPC part into a <see cref="Slide" />.
/// </summary>
internal sealed class SlideParser(
    OpcPackage package,
    MediaStore mediaStore,
    IEnumerable<MasterSlide> masters,
    CommentAuthorCollection commentAuthors
)
{
    /// <summary>
    ///     Parses the slide at <paramref name="partUri" /> and returns a <see cref="Slide" />.
    /// </summary>
    public Slide Parse(string partUri, string relationshipId, uint slideId)
    {
        var part = package.TryGetPart(partUri);
        if (part == null)
        {
            return new Slide
            {
                PartUri = partUri,
                RelationshipId = relationshipId,
                SlideId = slideId,
                Layout = GetFallbackLayout()
            };
        }

        var doc = OoXmlHelper.ParseDrawingXml(part.Data);
        var root = doc.Root;

        var slide = new Slide
        {
            PartUri = partUri,
            RelationshipId = relationshipId,
            SlideId = slideId,
            Layout = GetFallbackLayout()
        };

        if (root == null)
            return slide;

        // Visibility (show="0" means hidden)
        var show = root.GetAttrBool(PmlNames.AttributeShow);
        if (show.HasValue)
            slide.IsHidden = !show.Value;

        // Resolve layout relationship
        var layoutRel = part.FindRelationship(PmlNames.RelTypeSlideLayout);
        if (layoutRel != null)
        {
            var layoutUri = part.ResolveUri(layoutRel.TargetUri);
            var resolvedLayout = FindLayout(layoutUri);
            if (resolvedLayout != null)
                slide.Layout = resolvedLayout;
        }

        // Common slide data — shapes
        var cSld = root.Element(PmlNames.CommonSlideData);
        slide.Name = cSld?.GetAttr(PmlNames.AttributeName, string.Empty) ?? string.Empty;

        BackgroundParser.Parse(cSld?.Element(PmlNames.Background), slide.Background);

        var spTree = cSld?.Element(PmlNames.ShapeTree);
        if (spTree != null)
        {
            var shapeParser = new ShapeParser();
            shapeParser.ParseTree(spTree, slide.Shapes);
            slide.RawTree = spTree;
        }

        // Parse transition and animations (M6)
        slide.TransitionSource = ElementOrAlternateContent(root, PmlNames.Transition);
        if (slide.TransitionSource != null)
            TransitionParser.Parse(slide.TransitionSource, slide.Transition);

        var timingEl = root.Element(PmlNames.Timing);
        if (timingEl != null)
            AnimationParser.Parse(timingEl, slide.Animations);

        slide.ColorMapOverrideElement = root.Element(PmlNames.ColorMapOverride);
        slide.TimingSource = ElementOrAlternateContent(root, PmlNames.Timing);
        slide.RelatedParts = ReadKeptParts(
            part,
            spTree,
            [slide.TransitionSource, slide.TimingSource, root.Element(PmlNames.Pml + "extLst"), .. SlideWriter.UnmodelledSlideData(root)]
        );

        // Resolve embedded images (second pass)
        new ImageResolver(package, mediaStore).Resolve(part, slide.Background, slide.Shapes);

        // Resolve chart parts (second pass)
        ResolveCharts(part, slide);

        // Resolve SmartArt diagram parts (second pass)
        ResolveSmartArt(part, slide);

        // Resolve shape click-hyperlink targets (second pass)
        ResolveHyperlinks(part, slide);

        // Inherit placeholder geometry from the layout/master (second pass). Title/body
        // placeholders on a content slide usually have an empty spPr and take their position
        // and size from the matching placeholder on the layout — without this they are
        // zero-sized and never rendered.
        ResolvePlaceholderGeometry(slide);

        // Notes slide (M7)
        var notesRel = part.FindRelationship(PmlNames.RelTypeNotesSlide);
        if (notesRel != null)
        {
            var notesUri = part.ResolveUri(notesRel.TargetUri);
            var notesPart = package.TryGetPart(notesUri);
            if (notesPart != null)
            {
                var notesDoc = OoXmlHelper.ParseDrawingXml(notesPart.Data);
                if (notesDoc.Root != null)
                {
                    NotesParser.Parse(notesDoc.Root, slide.Notes);
                    slide.Notes.RelatedParts = ReadUsedParts(notesPart, notesDoc.Root.DescendantsAndSelf().Attributes());
                }
            }
        }

        // Comments (M7)
        var commentsRel = part.FindRelationship(PmlNames.RelTypeComments);
        if (commentsRel == null)
            return slide;

        var commentsUri = part.ResolveUri(commentsRel.TargetUri);
        var commentsPart = package.TryGetPart(commentsUri);
        if (commentsPart == null)
            return slide;

        var cmDoc = OoXmlHelper.ParseXml(commentsPart.Data);
        if (cmDoc.Root != null)
            CommentParser.Parse(cmDoc.Root, slide, commentAuthors);

        return slide;
    }

    // ── Content the model does not know ───────────────────────────────────────

    // What the relationship ids in the XML of a part refer to.
    private List<RelatedPart> ReadUsedParts(OpcPart part, IEnumerable<XAttribute> attributes)
    {
        var ids = attributes.Where(static a => a.Name.Namespace == PmlNames.Relationships).Select(static a => a.Value).ToHashSet(StringComparer.Ordinal);
        return ids.Count == 0 ? [] : [.. RelatedPartReader.Read(package, part).Where(related => ids.Contains(related.RelationshipId))];
    }

    internal static XElement? ElementOrAlternateContent(XElement slide, XName name) =>
        slide.Elements().FirstOrDefault(e => e.Name == name || (e.Name == PmlNames.MarkupCompatibility + "AlternateContent" && e.Descendants(name).Any()));

    // What the XML that is saved as it was loaded refers to: content the model does not know, the media of pictures,
    // and the sounds of the transition and effects.
    private List<RelatedPart> ReadKeptParts(OpcPart slidePart, XElement? spTree, params ReadOnlySpan<XElement?> others)
    {
        List<XElement> kept = [];
        if (spTree != null)
        {
            kept.AddRange(ShapeParser.UnknownContent(spTree));
            kept.AddRange(spTree.Descendants(PmlNames.Picture).Elements(PmlNames.NonVisualPictureProperties).Elements(PmlNames.ApplicationNonVisualProperties));
        }

        foreach (var other in others)
        {
            if (other != null)
                kept.Add(other);
        }

        var attributes = kept.DescendantsAndSelf().Attributes().ToList();
        if (attributes.Count == 0)
            return [];

        var ids = attributes.Where(static a => a.Name.Namespace == PmlNames.Relationships).Select(static a => a.Value).ToHashSet(StringComparer.Ordinal);
        // An OLE object names its shape in the VML drawing, but not the relationship to that drawing.
        var usesVml = attributes.Exists(static a => a.Name == "spid");
        return
        [
            .. RelatedPartReader.Read(package, slidePart)
                .Where(related => ids.Contains(related.RelationshipId) || (usesVml && related.RelationshipType == PmlNames.RelTypeVmlDrawing))
        ];
    }

    // ── Chart resolution ──────────────────────────────────────────────────────

    private void ResolveCharts(OpcPart slidePart, Slide slide)
    {
        foreach (var shape in ShapeTextWalker.EnumerateAllShapes(slide.Shapes).OfType<ChartShape>().Where(static shape => !string.IsNullOrEmpty(shape.RelationshipId)))
            LoadChartPart(slidePart, shape);
    }

    private void LoadChartPart(OpcPart slidePart, ChartShape shape)
    {
        var rel = slidePart.FindRelationshipById(shape.RelationshipId);
        if (rel?.RelationshipType != PmlNames.RelTypeChart)
            return;

        var chartUri = slidePart.ResolveUri(rel.TargetUri);
        shape.PartUri = chartUri;

        var chartPart = package.TryGetPart(chartUri);
        if (chartPart == null)
            return;

        // Preserve raw bytes for lossless round-trip
        shape.ChartPartData = chartPart.Data;

        // Capture the chart part's own relationships (embedded workbook, chart style/colour parts)
        // so the writer can re-emit them and the chart's r:id references keep resolving.
        shape.RelatedParts = RelatedPartReader.Read(package, chartPart);

        // Parse into ChartModel so callers can inspect and modify chart data
        var chartDoc = OoXmlHelper.ParseDrawingXml(chartPart.Data);
        if (chartDoc.Root != null)
            ChartParser.Parse(chartDoc.Root, shape.Chart);
    }

    // ── SmartArt resolution ─────────────────────────────────────────────────────

    private void ResolveSmartArt(OpcPart slidePart, Slide slide)
    {
        foreach (var shape in ShapeTextWalker.EnumerateAllShapes(slide.Shapes).OfType<SmartArtShape>())
            LoadSmartArtParts(slidePart, shape);
    }

    private void LoadSmartArtParts(OpcPart slidePart, SmartArtShape shape)
    {
        // Data part (r:dm) — also carries the node text model and a reference to the drawing part.
        var dataPart = ResolveDiagramPart(
            slidePart,
            shape.DataRelationshipId,
            uri => shape.DataPartUri = uri
        );
        if (dataPart != null)
        {
            shape.DataPartData = dataPart.Data;

            var dataDoc = OoXmlHelper.ParseDrawingXml(dataPart.Data);
            var dataModel = dataDoc.Root;
            if (dataModel != null)
            {
                shape.DiagramDataDocument = dataDoc;
                SmartArtParser.Parse(dataModel, shape);

                // The pre-rendered drawing part is referenced via dsp:dataModelExt/@relId.
                // Since the data part carries no relationships of its own, that id resolves
                // against the slide's relationships (where the diagramDrawing rel lives).
                var ext = dataModel.Descendants()
                    .FirstOrDefault(static e => e.Name.LocalName == "dataModelExt");
                var drawingRelId = (string?)ext?.Attribute("relId");
                if (!string.IsNullOrEmpty(drawingRelId))
                {
                    shape.DrawingRelationshipId = drawingRelId;
                    var drawingPart = ResolveDiagramPart(
                        slidePart,
                        drawingRelId,
                        uri => shape.DrawingPartUri = uri
                    );
                    if (drawingPart != null)
                        shape.DrawingPartData = drawingPart.Data;
                }
            }
        }

        var layoutPart = ResolveDiagramPart(
            slidePart,
            shape.LayoutRelationshipId,
            uri => shape.LayoutPartUri = uri
        );
        if (layoutPart != null)
            shape.LayoutPartData = layoutPart.Data;

        var quickStylePart = ResolveDiagramPart(
            slidePart,
            shape.QuickStyleRelationshipId,
            uri => shape.QuickStylePartUri = uri
        );
        if (quickStylePart != null)
            shape.QuickStylePartData = quickStylePart.Data;

        var colorsPart = ResolveDiagramPart(
            slidePart,
            shape.ColorsRelationshipId,
            uri => shape.ColorsPartUri = uri
        );
        if (colorsPart != null)
            shape.ColorsPartData = colorsPart.Data;
    }

    private OpcPart? ResolveDiagramPart(OpcPart sourcePart, string relationshipId, Action<string> setUri)
    {
        if (string.IsNullOrEmpty(relationshipId))
            return null;

        var rel = sourcePart.FindRelationshipById(relationshipId);
        if (rel == null)
            return null;

        var uri = sourcePart.ResolveUri(rel.TargetUri);
        setUri(uri);
        return package.TryGetPart(uri);
    }

    // ── Hyperlink resolution ─────────────────────────────────────────────────────

    private static void ResolveHyperlinks(OpcPart slidePart, Slide slide)
    {
        foreach (var action in ShapeTextWalker.EnumerateShapeLinks(slide.Shapes))
        {
            if (ResolveHyperlinkTarget(slidePart, action.RelationshipId) is not { } target)
                continue;

            if (target.IsExternal)
                action.Url = target.Uri;
            else
            {
                // Internal jump to another slide; capture the part URI now and turn it into a
                // 1-based slide number once all slides are parsed (see PresentationParser).
                action.TargetSlidePartUri = target.Uri;
            }
        }

        // Run-level hyperlinks across every text frame on the slide.
        foreach (var link in ShapeTextWalker.EnumerateRunHyperlinks(slide.Shapes))
        {
            if (ResolveHyperlinkTarget(slidePart, link.RelationshipId) is not { } target)
                continue;

            if (target.IsExternal)
                link.Url = target.Uri;
            else
                link.TargetPartUri = target.Uri;
        }
    }

    // The raw target of an external link, or the resolved part URI of an internal one.
    private static (string Uri, bool IsExternal)? ResolveHyperlinkTarget(OpcPart slidePart, string relationshipId)
    {
        if (string.IsNullOrEmpty(relationshipId))
            return null; // e.g. action-only links

        var rel = slidePart.FindRelationshipById(relationshipId);
        if (rel == null)
            return null;

        return rel.IsExternal ? (rel.TargetUri, true) : (slidePart.ResolveUri(rel.TargetUri), false);
    }

    // ── Placeholder geometry inheritance ─────────────────────────────────────────

    private static void ResolvePlaceholderGeometry(Slide slide)
    {
        // Gather candidate placeholder definitions from the layout, then the master, so a
        // slide placeholder with no geometry of its own can inherit it.
        var layout = slide.Layout;
        var layoutPlaceholders = layout.Shapes is { } ls ? CollectPlaceholders(ls) : [];
        var masterPlaceholders = layout.Master.Shapes is { } ms ? CollectPlaceholders(ms) : [];

        foreach (var shape in ShapeTextWalker.EnumerateAllShapes(slide.Shapes))
        {
            if (!shape.IsPlaceholder)
                continue;
            if (shape.Width.Value > 0 && shape.Height.Value > 0)
                continue; // already positioned

            var source = MatchPlaceholder(shape, layoutPlaceholders)
                         ?? MatchPlaceholder(shape, masterPlaceholders);
            if (source is null)
                continue;

            shape.X = source.X;
            shape.Y = source.Y;
            shape.Width = source.Width;
            shape.Height = source.Height;
            shape.InheritedGeometry = (source.X, source.Y, source.Width, source.Height);
        }
    }

    private static List<Shape> CollectPlaceholders(IEnumerable<Shape> shapes) =>
        [.. ShapeTextWalker.EnumerateAllShapes(shapes).Where(static s => s.IsPlaceholder)];

    // Matches a slide placeholder to its layout/master definition: prefer an exact index match,
    // then a type match, then (for the common single-body case) a compatible body/content/object.
    private static Shape? MatchPlaceholder(Shape target, IReadOnlyCollection<Shape> candidates)
    {
        if (candidates.Count == 0)
            return null;

        if (target.PlaceholderIndex is { } idx)
        {
            var byIdx = candidates.FirstOrDefault(c => c.PlaceholderIndex == idx && c.Width.Value > 0 && c.Height.Value > 0);
            if (byIdx is not null)
                return byIdx;
        }

        var byType = candidates.FirstOrDefault(c => c.PlaceholderType == target.PlaceholderType && c.Width.Value > 0 && c.Height.Value > 0);
        return byType ?? (
            // Title family and body/content/object family are interchangeable across slide↔layout.
            IsTitle(target.PlaceholderType)
                ? candidates.FirstOrDefault(static c => IsTitle(c.PlaceholderType) && c.Width.Value > 0 && c.Height.Value > 0)
                : IsBodyLike(target.PlaceholderType)
                    ? candidates.FirstOrDefault(static c => IsBodyLike(c.PlaceholderType) && c.Width.Value > 0 && c.Height.Value > 0)
                    : null);
    }

    private static bool IsTitle(PlaceholderType t) =>
        t is PlaceholderType.Title or PlaceholderType.CenteredTitle;

    private static bool IsBodyLike(PlaceholderType t) =>
        t is PlaceholderType.Body or PlaceholderType.Content
            or PlaceholderType.Object or PlaceholderType.Subtitle;

    // ── Layout resolution ─────────────────────────────────────────────────────

    private SlideLayout? FindLayout(string partUri) =>
        masters
            .SelectMany(static m => m.Layouts)
            .FirstOrDefault(l =>
                l.PartUri.Equals(partUri, StringComparison.OrdinalIgnoreCase)
            );

    private SlideLayout GetFallbackLayout()
    {
        var layout = masters.SelectMany(static m => m.Layouts).FirstOrDefault();
        if (layout != null)
            return layout;

        // Minimal fallback layout used when no masters have been parsed yet
        var fallback = new SlideLayout { Name = "Default" };
        var fallbackMaster = new MasterSlide { Name = "Default" };
        fallback.Master = fallbackMaster;
        return fallback;
    }
}
