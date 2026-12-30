using System.Xml.Linq;
using Unchained.Ooxml;
using Unchained.Ooxml.Media;
using Unchained.Ooxml.Opc;
using Unchained.Ooxml.Properties;
using Unchained.Ooxml.Security;
using Unchained.Ooxml.Text;
using Unchained.Ooxml.Xml;
using Unchained.Pptx.Comments;
using Unchained.Pptx.Core;
using Unchained.Pptx.Core.Xml;
using Unchained.Pptx.Engine;
using Unchained.Pptx.Media;
using Unchained.Pptx.Models;
using Unchained.Pptx.Parsing;
using Unchained.Pptx.Security;
using Unchained.Pptx.Shapes;
using Unchained.Pptx.Slides;
using SaveOptions = Unchained.Pptx.Models.SaveOptions;

namespace Unchained.Pptx.Writing;

/// <summary>
///     Serializes the Unchained presentation object model back into a valid PPTX
///     (OPC/ZIP) package. This is the top-level entry point for the M1–M4 write path.
/// </summary>
internal sealed class PresentationWriter
{
    // ── Part URI templates ────────────────────────────────────────────────────

    private const string PresentationPartUri = "/ppt/presentation.xml";

    // ── Comment authors (M7) ─────────────────────────────────────────────────

    private const string CommentAuthorsPartUri = "/ppt/commentAuthors.xml";

    // ── Presentation properties (slide-show settings, M-G) ───────────────────────

    private const string PresPropsPartUri = "/ppt/presProps.xml";

    /// <summary>
    ///     Serializes <paramref name="slides" />, <paramref name="masters" />,
    ///     and supporting data into a new <see cref="OpcPackage" /> and returns the
    ///     raw PPTX bytes.
    /// </summary>
    public static byte[] Write(
        SlideCollection slides,
        MasterSlideCollection masters,
        MediaStore mediaStore,
        DocumentProperties properties,
        SlideSize slideSize,
        CommentAuthorCollection? commentAuthors = null,
        SectionCollection? sections = null,
        ProtectionInfo? protection = null,
        SaveOptions? options = null,
        SlideShowSettings? slideShow = null,
        PreservedContent? preserved = null
    )
    {
        var package = OpcPackage.CreateEmpty();

        // Register standard defaults
        var contentTypes = new ContentTypeMap();
        contentTypes.RegisterDefault(
            "rels",
            "application/vnd.openxmlformats-package.relationships+xml"
        );
        contentTypes.RegisterDefault("xml", OoxmlContentTypes.ApplicationXml);

        // Assign relationship IDs before writing presentation.xml
        var usedRelIds = slides.Select(static s => s.RelationshipId)
            .Concat(masters.Select(static m => m.RelationshipId))
            .ToHashSet(StringComparer.Ordinal);
        foreach (var master in masters.Where(static m => string.IsNullOrEmpty(m.RelationshipId)))
            master.RelationshipId = NextRelId(usedRelIds, 100);

        for (var i = 0; i < slides.Count; i++)
        {
            var slide = slides[i];
            if (!string.IsNullOrEmpty(slide.RelationshipId))
                continue;

            slide.RelationshipId = NextRelId(usedRelIds, i + 1);
        }

        // Write media assets first so shapes can reference relationship IDs
        var names = ReserveLoadedNames(slides, masters);
        WriteMedia(package, mediaStore, names);

        // Assign every slide's part URI first, so internal slide-jump hyperlinks can resolve
        // their target (which may be a later slide) while the relationships are written.
        foreach (var slide in slides.Where(static s => string.IsNullOrEmpty(s.PartUri)))
            slide.PartUri = names.Next("/ppt/slides/slide");

        // Write masters + their themes + layouts
        WriteMasters(package, masters, slides, contentTypes, names);

        // Write slides (notes/comment index shared across slides)
        var notesPartIndex = 1;
        var commentPartIndex = 1;
        WriteSlides(
            package,
            slides,
            contentTypes,
            names,
            ref notesPartIndex,
            ref commentPartIndex
        );

        // Write comment authors (M7) — before presentation.xml so we can add relationship
        var hasAnyComments = slides.Any(static s => s.HasComments);
        if (hasAnyComments || commentAuthors is { Count: > 0 })
        {
            var authors = commentAuthors ?? [];
            WriteCommentAuthors(package, authors, contentTypes);
        }

        // Write presentation-properties part (slide-show settings) when any are set (M-G).
        var hasPresProps = slideShow?.HasAnySetting == true;
        if (hasPresProps)
            WritePresProps(package, slideShow!, contentTypes);

        // Write presentation.xml (includes sections and write-protection). Use the macro-enabled
        // content type when a VBA project is being preserved (M-G).
        var hasMacros = preserved?.HasMacros == true;
        WritePresentationPart(
            package,
            slides,
            masters,
            slideSize,
            sections,
            protection,
            contentTypes,
            hasPresProps,
            hasMacros
        );

        // Re-emit verbatim-preserved content (VBA project, digital signatures) (M-G).
        if (preserved is { IsEmpty: false })
            WritePreservedContent(package, preserved, contentTypes);

        WriteImportedTableStyles(package, slides, preserved, contentTypes);

        // Package-level relationships — add presentation first so EnsurePackageRelationship
        // (called by PropertiesWriter.WriteCore) picks rId2 rather than conflicting with rId1.
        package.AddPackageRelationship(
            "rId1",
            PmlNames.RelTypePresentation,
            PresentationPartUri.TrimStart('/')
        );

        // Write core properties (calls EnsurePackageRelationship internally)
        PropertiesWriter.Write(package, properties, WriteAppForPptx);
        contentTypes.Register("/docProps/core.xml", PmlNames.ContentTypeCoreProperties);

        var zipBytes = package.Save();

        // Encrypt output if password was provided (M8)
        return !string.IsNullOrEmpty(options?.Password) ? AgileEncryption.Encrypt(zipBytes, options.Password) : zipBytes;
    }

    // ── Names and ids ─────────────────────────────────────────────────────────

    // Loaded parts keep their names, so these are taken before anything new gets one.
    private static PartNames ReserveLoadedNames(SlideCollection slides, MasterSlideCollection masters)
    {
        var names = new PartNames();
        foreach (var master in masters)
        {
            names.Reserve(master.PartUri);
            foreach (var layout in master.Layouts)
                names.Reserve(layout.PartUri);
        }

        foreach (var slide in slides)
            names.Reserve(slide.PartUri);

        foreach (var shape in slides.SelectMany(static s => s.Shapes)
                     .Concat(masters.SelectMany(static m => m.Shapes.Concat(m.Layouts.SelectMany(static l => l.Shapes)))))
        {
            switch (shape)
            {
                case ChartShape chart:
                    names.Reserve(chart.PartUri);
                break;
                case SmartArtShape art:
                    foreach (var uri in (ReadOnlySpan<string>)[art.DataPartUri, art.LayoutPartUri, art.QuickStylePartUri, art.ColorsPartUri, art.DrawingPartUri])
                        names.Reserve(uri);
                break;
            }
        }

        return names;
    }

    private static string NextRelId(HashSet<string> used, int number = 1)
    {
        while (!used.Add($"rId{number}"))
            number++;
        return $"rId{number}";
    }

    private static string NextWrittenId(HashSet<string> used, HashSet<string> written)
    {
        var id = NextRelId(used);
        _ = written.Add(id);
        return id;
    }

    // The ids that new relationships of a master or layout cannot get, including those of links that are not written.
    private static HashSet<string> UsedIds(List<RelatedPart> parts, List<Shape> shapes) =>
        parts.Select(static part => part.RelationshipId)
            .Concat(shapes.OfType<ChartShape>().Select(static chart => chart.RelationshipId))
            .ToHashSet(StringComparer.Ordinal);

    // Gives the images of a part their relationship ids; each part has its own.
    private static List<EmbeddedImage> AssignImageIds(IEnumerable<EmbeddedImage> source, Func<string> nextId)
    {
        var images = source.Where(static image => image.PartUri.Length > 0).Distinct().ToList();
        foreach (var image in images)
            image.RelationshipId = nextId();
        return images;
    }

    private static void WriteImageRelationships(OpcPackage package, string partUri, List<EmbeddedImage> images)
    {
        foreach (var image in images)
            package.AddRelationship(partUri, image.RelationshipId, PmlNames.RelTypeImage, OpcPackage.GetRelativeUri(partUri, image.PartUri));
    }

    // ── Media ─────────────────────────────────────────────────────────────────

    private static void WriteMedia(
        OpcPackage package,
        MediaStore mediaStore,
        PartNames names
    )
    {
        var index = 1;

        foreach (var image in mediaStore.Images)
        {
            var extension = ExtensionForContentType(image.ContentType);
            var uri = $"/ppt/media/image{index++}{extension}";
            image.PartUri = uri;
            names.Reserve(uri);
            _ = package.AddOrReplacePart(uri, image.ContentType, image.Data.ToArray());
        }
    }

    // ── Masters ───────────────────────────────────────────────────────────────

    private static void WriteMasters(
        OpcPackage package,
        MasterSlideCollection masters,
        SlideCollection slides,
        ContentTypeMap contentTypes,
        PartNames names
    )
    {
        var id = 2_147_483_648u; // the lowest id the schema allows for masters and layouts
        foreach (var master in masters)
        {
            master.MasterId = id;
            id += (uint)master.Layouts.Count + 1;

            if (string.IsNullOrEmpty(master.PartUri))
                master.PartUri = names.Next("/ppt/slideMasters/slideMaster");

            // The preserved XML refers to its related parts, so their ids come first.
            var shapes = WithoutLoadedFrames(master.Shapes);
            var usedIds = UsedIds(master.RelatedParts, shapes);
            foreach (var layout in master.Layouts)
            {
                if (string.IsNullOrEmpty(layout.RelationshipId) || !usedIds.Add(layout.RelationshipId))
                    layout.RelationshipId = NextRelId(usedIds);
            }

            // Layout pictures get ids of their own, so the layouts are written before the master's are assigned.
            WriteLayouts(package, master.Layouts, slides, contentTypes, names);

            var written = RelatedIds(master.RelatedParts, slides);
            var images = AssignImageIds(ShapeTextWalker.EnumerateImages(master.Background, master.Shapes), NextId);
            AssignRelationships(shapes, names, NextId);
            _ = package.AddOrReplacePart(
                master.PartUri,
                PmlNames.ContentTypeSlideMaster,
                new XDocument(MasterWriter.Write(master, written)).ToUtf8Bytes()
            );
            contentTypes.Register(master.PartUri, PmlNames.ContentTypeSlideMaster);

            var themeUri = names.Next("/ppt/theme/theme");
            var themeXml = ThemeWriter.Write(master.Theme, RelatedIds(master.Theme.RelatedParts, slides));
            _ = package.AddOrReplacePart(themeUri, PmlNames.ContentTypeTheme, new XDocument(themeXml).ToUtf8Bytes());
            contentTypes.Register(themeUri, PmlNames.ContentTypeTheme);
            WriteRelatedParts(package, contentTypes, themeUri, master.Theme.RelatedParts, slides, names);

            package.AddRelationship(master.PartUri, NextRelId(usedIds), PmlNames.RelTypeTheme, themeUri);
            foreach (var layout in master.Layouts)
            {
                package.AddRelationship(
                    master.PartUri,
                    layout.RelationshipId,
                    PmlNames.RelTypeSlideLayout,
                    OpcPackage.GetRelativeUri(master.PartUri, layout.PartUri)
                );
            }

            WriteImageRelationships(package, master.PartUri, images);
            WriteShapeRelationships(package, contentTypes, slides, master.PartUri, shapes, names);
            WriteRelatedParts(package, contentTypes, master.PartUri, master.RelatedParts, slides, names);
            continue;

            string NextId() => NextWrittenId(usedIds, written);
        }
    }

    private static void WriteLayouts(
        OpcPackage package,
        SlideLayoutCollection layouts,
        SlideCollection slides,
        ContentTypeMap contentTypes,
        PartNames names
    )
    {
        foreach (var layout in layouts)
        {
            if (string.IsNullOrEmpty(layout.PartUri))
                layout.PartUri = names.Next("/ppt/slideLayouts/slideLayout");

            var shapes = WithoutLoadedFrames(layout.Shapes);
            var usedIds = UsedIds(layout.RelatedParts, shapes);
            var written = RelatedIds(layout.RelatedParts, slides);
            var images = AssignImageIds(ShapeTextWalker.EnumerateImages(layout.Background, layout.Shapes), NextId);
            AssignRelationships(shapes, names, NextId);
            _ = package.AddOrReplacePart(
                layout.PartUri,
                PmlNames.ContentTypeSlideLayout,
                new XDocument(LayoutWriter.Write(layout, written)).ToUtf8Bytes()
            );
            contentTypes.Register(layout.PartUri, PmlNames.ContentTypeSlideLayout);

            // Layout → master relationship
            package.AddRelationship(
                layout.PartUri,
                NextRelId(usedIds),
                PmlNames.RelTypeSlideMaster,
                OpcPackage.GetRelativeUri(layout.PartUri, layout.Master.PartUri)
            );
            WriteImageRelationships(package, layout.PartUri, images);
            WriteShapeRelationships(package, contentTypes, slides, layout.PartUri, shapes, names);
            WriteRelatedParts(package, contentTypes, layout.PartUri, layout.RelatedParts, slides, names);
            continue;

            string NextId() => NextWrittenId(usedIds, written);
        }
    }

    // ── Slides ────────────────────────────────────────────────────────────────

    private static void WriteSlides(
        OpcPackage package,
        SlideCollection slides,
        ContentTypeMap contentTypes,
        PartNames names,
        ref int notesPartIndex,
        ref int commentPartIndex
    )
    {
        foreach (var slide in slides)
        {
            var slideUri = slide.PartUri;

            // Pre-assign all relationship IDs before generating the slide XML,
            // so that shape writers can embed the correct rId values.
            // Charts and SmartArt keep the IDs they were loaded with, because their preserved XML refers to them.
            // rId1 is reserved for the layout relationship.
            var usedIds = new HashSet<string>(
                [
                    "rId1",
                    .. slide.Shapes.OfType<ChartShape>().Select(static c => c.RelationshipId),
                    .. slide.Shapes.OfType<SmartArtShape>()
                        .SelectMany(static s => new[]
                            {
                                s.DataRelationshipId, s.LayoutRelationshipId, s.QuickStyleRelationshipId, s.ColorsRelationshipId, s.DrawingRelationshipId
                            }
                        )
                ],
                StringComparer.Ordinal
            );
            var rId = 2;

            // An image can be on several slides, so its ID is only valid for the slide that is written now.
            var images = AssignImageIds(ShapeTextWalker.EnumerateImages(slide.Background, slide.Shapes), NextId);

            AssignRelationships(slide.Shapes, names, NextId);

            // Write slide XML (all relationship IDs now set)
            contentTypes.Register(slideUri, PmlNames.ContentTypeSlide);
            var slideXml = SlideWriter.Write(slide);
            _ = package.AddOrReplacePart(
                slideUri,
                PmlNames.ContentTypeSlide,
                new XDocument(slideXml).ToUtf8Bytes()
            );

            // Slide relationships
            package.AddRelationship(
                slideUri,
                "rId1",
                PmlNames.RelTypeSlideLayout,
                OpcPackage.GetRelativeUri(slideUri, slide.Layout.PartUri)
            );

            WriteImageRelationships(package, slideUri, images);

            WriteShapeRelationships(package, contentTypes, slides, slideUri, slide.Shapes, names);

            // Notes (M7)
            if (!string.IsNullOrEmpty(slide.Notes.NotesText))
            {
                var notesUri = $"/ppt/notesSlides/notesSlide{notesPartIndex++}.xml";
                var notesDoc = NotesWriter.Write(slide.Notes);
                if (notesDoc != null)
                {
                    _ = package.AddOrReplacePart(
                        notesUri,
                        PmlNames.ContentTypeNotesSlide,
                        notesDoc.ToUtf8Bytes()
                    );
                    contentTypes.Register(notesUri, PmlNames.ContentTypeNotesSlide);
                    package.AddRelationship(
                        slideUri,
                        NextId(),
                        PmlNames.RelTypeNotesSlide,
                        OpcPackage.GetRelativeUri(slideUri, notesUri)
                    );
                }
            }

            // Comments (M7)
            // ReSharper disable once InvertIf
            if (slide.HasComments)
            {
                var comments = slide.GetComments();
                var commentsUri = $"/ppt/comments/comment{commentPartIndex++}.xml";
                var cmDoc = CommentWriter.Write(comments);
                _ = package.AddOrReplacePart(
                    commentsUri,
                    PmlNames.ContentTypeComments,
                    cmDoc.ToUtf8Bytes()
                );
                contentTypes.Register(commentsUri, PmlNames.ContentTypeComments);
                package.AddRelationship(
                    slideUri,
                    NextId(),
                    PmlNames.RelTypeComments,
                    OpcPackage.GetRelativeUri(slideUri, commentsUri)
                );
            }

            continue;

            string NextId()
            {
                string id;
                do
                    id = $"rId{rId++}";
                while (!usedIds.Add(id));
                return id;
            }
        }
    }

    // ── Relationships of shapes ───────────────────────────────────────────────

    // Gives charts, SmartArt and links the relationship ids that the shape writers then embed.
    private static void AssignRelationships(IReadOnlyCollection<Shape> shapes, PartNames names, Func<string> nextId)
    {
        foreach (var chartShape in shapes.OfType<ChartShape>())
        {
            if (string.IsNullOrEmpty(chartShape.PartUri))
                chartShape.PartUri = names.Next("/ppt/charts/chart");
            if (string.IsNullOrEmpty(chartShape.RelationshipId))
                chartShape.RelationshipId = nextId();
        }

        // Cloned SmartArt shapes arrive with their relationship identity cleared (see
        // SlideCollection cross-deck clone) so their diagram parts get fresh, non-colliding
        // relationship IDs and part URIs here, and the graphic frame's <dgm:relIds> are patched.
        foreach (var smartArt in shapes.OfType<SmartArtShape>()
                     .Where(static s => string.IsNullOrEmpty(s.DataRelationshipId) && s.DataPartData is not null))
            AssignClonedSmartArtIdentity(smartArt, nextId, names);

        // Assign relationship IDs for shape click-hyperlinks (recursing through groups).
        foreach (var shape in ShapeTextWalker.EnumerateAllShapes(shapes)
                     .Where(static shape =>
                         shape.ClickAction is { } action &&
                         NeedsRelationship(action)
                     ))
            shape.ClickAction!.RelationshipId = nextId();

        // Assign relationship IDs for run-level hyperlinks across all text frames.
        foreach (var link in ShapeTextWalker.EnumerateRunHyperlinks(shapes)
                     .Where(RunLinkNeedsRelationship))
            link.RelationshipId = nextId();
    }

    // Writes the parts and relationships that AssignRelationships made ids for.
    private static void WriteShapeRelationships(
        OpcPackage package,
        ContentTypeMap contentTypes,
        SlideCollection slides,
        string ownerUri,
        IReadOnlyCollection<Shape> shapes,
        PartNames names
    )
    {
        foreach (var chartShape in shapes.OfType<ChartShape>())
        {
            // Use raw bytes for loaded charts (preserves workbook links);
            // generate from ChartModel for new charts.
            var chartBytes = chartShape.ChartPartData
                             ?? ChartWriter.Write(chartShape.Chart);

            _ = package.AddOrReplacePart(chartShape.PartUri, PmlNames.ContentTypeChart, chartBytes);
            contentTypes.Register(chartShape.PartUri, PmlNames.ContentTypeChart);

            package.AddRelationship(
                ownerUri,
                chartShape.RelationshipId,
                PmlNames.RelTypeChart,
                OpcPackage.GetRelativeUri(ownerUri, chartShape.PartUri)
            );

            // Re-emit the chart part's own relationships — the embedded workbook and any
            // chart style/colour parts — so the chart's r:id references keep resolving.
            WriteRelatedParts(package, contentTypes, chartShape.PartUri, chartShape.RelatedParts, slides, names);
        }

        // SmartArt diagrams (M-F): write the referenced diagram parts using the
        // relationship IDs/URIs preserved from load, so the graphic frame's <dgm:relIds>
        // (emitted verbatim from RawElement) continue to resolve.
        foreach (var smartArt in shapes.OfType<SmartArtShape>())
            WriteSmartArtParts(package, contentTypes, ownerUri, smartArt);

        // Shape click-hyperlinks (M-G): external URLs become External relationships;
        // internal slide jumps target the resolved slide part URI.
        foreach (var shape in ShapeTextWalker.EnumerateAllShapes(shapes)
                     .Where(static shape => shape.ClickAction is { } action && NeedsRelationship(action)))
        {
            var action = shape.ClickAction!;
            WriteHyperlinkRelationship(package, slides, ownerUri, action.RelationshipId, action.Url, action.TargetSlideNumber);
        }

        // Run-level hyperlinks (M-G).
        foreach (var link in ShapeTextWalker.EnumerateRunHyperlinks(shapes).Where(RunLinkNeedsRelationship))
            WriteHyperlinkRelationship(package, slides, ownerUri, link.RelationshipId, link.Url, link.TargetSlideNumber);
    }

    // The loaded charts and SmartArt of a master or layout are written with its related parts.
    private static List<Shape> WithoutLoadedFrames(IEnumerable<Shape> shapes) =>
        [.. shapes.Where(static shape => shape is not (ChartShape or SmartArtShape) || shape.RawElement == null)];

    // ── Hyperlinks (M-G) ─────────────────────────────────────────────────────────

    /// <summary>True when a hyperlink action has a target that requires an OPC relationship.</summary>
    private static bool NeedsRelationship(HyperlinkAction action) =>
        !string.IsNullOrEmpty(action.Url) || action.TargetSlideNumber.HasValue;

    private static void WriteHyperlinkRelationship(
        OpcPackage package,
        SlideCollection slides,
        string slideUri,
        string relationshipId,
        string? url,
        int? targetSlideNumber
    )
    {
        if (string.IsNullOrEmpty(relationshipId))
            return;

        if (!string.IsNullOrEmpty(url))
        {
            package.AddRelationship(
                slideUri,
                relationshipId,
                PmlNames.RelTypeHyperlink,
                url,
                true
            );
        }
        else if (targetSlideNumber is { } number and >= 1 && number <= slides.Count)
        {
            var targetUri = slides[number - 1].PartUri;
            package.AddRelationship(
                slideUri,
                relationshipId,
                PmlNames.RelTypeSlide,
                OpcPackage.GetRelativeUri(slideUri, targetUri)
            );
        }
    }

    private static bool RunLinkNeedsRelationship(RunHyperlink link) =>
        !string.IsNullOrEmpty(link.Url) || link.TargetSlideNumber.HasValue;

    // ── Related parts (chart workbooks, pictures of masters, layouts and themes) ─

    // The ids under which the related parts of a preserved part are written.
    private static HashSet<string> RelatedIds(List<RelatedPart> parts, SlideCollection slides) =>
        parts.Where(part => IsWritten(part, slides)).Select(static part => part.RelationshipId).ToHashSet(StringComparer.Ordinal);

    // A slide that the part links to may have been removed.
    private static bool IsWritten(RelatedPart part, SlideCollection slides) =>
        part.IsExternal || part.Data != null || slides.Any(slide => slide.PartUri.Equals(part.Target, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    ///     Writes the parts that <paramref name="ownerUri" /> refers to and its relationships, under their loaded
    ///     ids, so the ids in its preserved XML resolve. A part gets a new name when its own is taken, as for a clone.
    /// </summary>
    private static void WriteRelatedParts(
        OpcPackage package,
        ContentTypeMap contentTypes,
        string ownerUri,
        List<RelatedPart> parts,
        SlideCollection slides,
        PartNames names
    )
    {
        foreach (var part in parts.Where(part => IsWritten(part, slides)))
        {
            var target = part.Target;
            if (part.Data != null)
            {
                target = part.RelationshipType == PmlNames.RelTypeImage ? names.UniqueImage(target, part.Data) : names.Unique(target);
                _ = package.AddOrReplacePart(target, part.ContentType, part.Data);
                contentTypes.Register(target, part.ContentType);
                WriteRelatedParts(package, contentTypes, target, part.RelatedParts, slides, names);
            }

            package.AddRelationship(
                ownerUri,
                part.RelationshipId,
                part.RelationshipType,
                part.IsExternal ? target : OpcPackage.GetRelativeUri(ownerUri, target),
                part.IsExternal
            );
        }
    }

    // ── SmartArt diagram parts (M-F) ─────────────────────────────────────────────
    /// <summary>
    ///     Writes the up-to-five OPC parts backing a SmartArt diagram (data, layout, quick-style,
    ///     colours, and the Microsoft pre-rendered drawing) plus the slide relationships that
    ///     reference them. Relationship IDs and part URIs are reused from load so the graphic
    ///     frame's preserved <c>&lt;dgm:relIds&gt;</c> remain valid. Any text edits on the node model
    ///     are applied back onto the data part before writing.
    /// </summary>
    private static void WriteSmartArtParts(
        OpcPackage package,
        ContentTypeMap contentTypes,
        string slideUri,
        SmartArtShape shape
    )
    {
        // Data part — apply node-text edits onto the preserved data document, if present.
        var dataBytes = shape.DataPartData;
        if (shape.DiagramDataDocument?.Root != null)
        {
            SmartArtParser.ApplyTextEdits(shape.DiagramDataDocument.Root, shape.Nodes);
            dataBytes = shape.DiagramDataDocument.ToUtf8Bytes();
        }

        WriteDiagramPart(
            package,
            contentTypes,
            slideUri,
            shape.DataRelationshipId,
            shape.DataPartUri,
            dataBytes,
            PmlNames.RelTypeDiagramData,
            PmlNames.ContentTypeDiagramData
        );

        WriteDiagramPart(
            package,
            contentTypes,
            slideUri,
            shape.LayoutRelationshipId,
            shape.LayoutPartUri,
            shape.LayoutPartData,
            PmlNames.RelTypeDiagramLayout,
            PmlNames.ContentTypeDiagramLayout
        );

        WriteDiagramPart(
            package,
            contentTypes,
            slideUri,
            shape.QuickStyleRelationshipId,
            shape.QuickStylePartUri,
            shape.QuickStylePartData,
            PmlNames.RelTypeDiagramQuickStyle,
            PmlNames.ContentTypeDiagramQuickStyle
        );

        WriteDiagramPart(
            package,
            contentTypes,
            slideUri,
            shape.ColorsRelationshipId,
            shape.ColorsPartUri,
            shape.ColorsPartData,
            PmlNames.RelTypeDiagramColors,
            PmlNames.ContentTypeDiagramColors
        );

        WriteDiagramPart(
            package,
            contentTypes,
            slideUri,
            shape.DrawingRelationshipId,
            shape.DrawingPartUri,
            shape.DrawingPartData,
            PmlNames.RelTypeDiagramDrawing,
            PmlNames.ContentTypeDiagramDrawing
        );
    }

    private static void WriteDiagramPart(
        OpcPackage package,
        ContentTypeMap contentTypes,
        string slideUri,
        string relationshipId,
        string partUri,
        byte[]? data,
        string relType,
        string contentType
    )
    {
        if (string.IsNullOrEmpty(relationshipId) || string.IsNullOrEmpty(partUri) || data == null)
            return;

        _ = package.AddOrReplacePart(partUri, contentType, data);
        contentTypes.Register(partUri, contentType);
        package.AddRelationship(slideUri, relationshipId, relType, OpcPackage.GetRelativeUri(slideUri, partUri));
    }

    /// <summary>
    ///     Assigns fresh slide relationship IDs and unique part URIs to a cloned SmartArt shape's
    ///     diagram parts (only those actually present), then patches the graphic frame's
    ///     <c>&lt;dgm:relIds&gt;</c> and drawing-extension references so they resolve on save.
    /// </summary>
    private static void AssignClonedSmartArtIdentity(SmartArtShape shape, Func<string> nextId, PartNames names)
    {
        var index = names.NextNumber(
            "diagram",
            static n => [.. new[] { "Data", "Layout", "QuickStyle", "Colors", "Drawing" }.Select(kind => $"/ppt/diagrams/imported{kind}{n}.xml")]
        );

        if (shape.DataPartData is not null)
        {
            shape.DataRelationshipId = nextId();
            shape.DataPartUri = $"/ppt/diagrams/importedData{index}.xml";
        }

        if (shape.LayoutPartData is not null)
        {
            shape.LayoutRelationshipId = nextId();
            shape.LayoutPartUri = $"/ppt/diagrams/importedLayout{index}.xml";
        }

        if (shape.QuickStylePartData is not null)
        {
            shape.QuickStyleRelationshipId = nextId();
            shape.QuickStylePartUri = $"/ppt/diagrams/importedQuickStyle{index}.xml";
        }

        if (shape.ColorsPartData is not null)
        {
            shape.ColorsRelationshipId = nextId();
            shape.ColorsPartUri = $"/ppt/diagrams/importedColors{index}.xml";
        }

        if (shape.DrawingPartData is not null)
        {
            shape.DrawingRelationshipId = nextId();
            shape.DrawingPartUri = $"/ppt/diagrams/importedDrawing{index}.xml";
        }

        PatchSmartArtRelationshipIds(shape);
    }

    /// <summary>
    ///     Rewrites the <c>&lt;dgm:relIds&gt;</c> attributes (and the Microsoft drawing-extension
    ///     <c>relId</c>) in a cloned SmartArt's preserved graphic-frame XML to the freshly-assigned
    ///     relationship IDs, so the emitted frame references the new diagram parts.
    /// </summary>
    private static void PatchSmartArtRelationshipIds(SmartArtShape shape)
    {
        if (shape.RawElement is null)
            return;

        var r = PmlNames.Relationships;
        var relIds = shape.RawElement.Descendants(DmlNames.DiagramRelIds).FirstOrDefault()
                     ?? shape.RawElement.Descendants().FirstOrDefault(static e => e.Name.LocalName == "relIds");
        if (relIds is not null)
        {
            SetAttributeIfPresent(relIds, r + "dm", shape.DataRelationshipId);
            SetAttributeIfPresent(relIds, r + "lo", shape.LayoutRelationshipId);
            SetAttributeIfPresent(relIds, r + "qs", shape.QuickStyleRelationshipId);
            SetAttributeIfPresent(relIds, r + "cs", shape.ColorsRelationshipId);
        }

        if (string.IsNullOrEmpty(shape.DrawingRelationshipId))
            return;

        var ext = shape.RawElement.Descendants().FirstOrDefault(static e => e.Name.LocalName == "dataModelExt");
        ext?.SetAttributeValue("relId", shape.DrawingRelationshipId);

        return;

        static void SetAttributeIfPresent(XElement element, XName name, string value)
        {
            if (element.Attribute(name) is not null && !string.IsNullOrEmpty(value))
                element.SetAttributeValue(name, value);
        }
    }

    private static void WriteCommentAuthors(
        OpcPackage package,
        CommentAuthorCollection authors,
        ContentTypeMap contentTypes
    )
    {
        var caDoc = CommentAuthorWriter.Write(authors);
        _ = package.AddOrReplacePart(
            CommentAuthorsPartUri,
            PmlNames.ContentTypeCommentAuthors,
            caDoc.ToUtf8Bytes()
        );
        contentTypes.Register(CommentAuthorsPartUri, PmlNames.ContentTypeCommentAuthors);
    }

    // ── Presentation part ─────────────────────────────────────────────────────

    private static void WritePresentationPart(
        OpcPackage package,
        SlideCollection slides,
        MasterSlideCollection masters,
        SlideSize slideSize,
        SectionCollection? sections,
        ProtectionInfo? protection,
        ContentTypeMap contentTypes,
        bool hasPresProps = false,
        bool hasMacros = false
    )
    {
        var pml = PmlNames.Pml;
        var r = PmlNames.Relationships;

        var pres = new XElement(
            PmlNames.Presentation,
            new XAttribute(XNamespace.Xmlns + "p", pml.NamespaceName),
            new XAttribute(XNamespace.Xmlns + "r", r.NamespaceName)
        );

        // Slide master IDs
        var masterIdLst = new XElement(
            PmlNames.SlideMasterIdList,
            masters.Select(static master => new XElement(
                    PmlNames.SlideMasterId,
                    new XAttribute(PmlNames.AttributeId, master.MasterId),
                    new XAttribute(PmlNames.RelationshipId, master.RelationshipId)
                )
            )
        );

        pres.Add(masterIdLst);

        // Slide IDs
        var slideIdLst = new XElement(PmlNames.SlideIdList);
        for (var i = 0; i < slides.Count; i++)
        {
            var slide = slides[i];
            slideIdLst.Add(
                new XElement(
                    PmlNames.SlideId,
                    new XAttribute(PmlNames.AttributeId, slide.SlideId),
                    new XAttribute(
                        PmlNames.RelationshipId,
                        slide.RelationshipId.Length > 0 ? slide.RelationshipId : $"rId{i + 1}"
                    )
                )
            );
        }

        pres.Add(slideIdLst);

        // Slide size
        pres.Add(
            new XElement(
                PmlNames.SlideSize,
                new XAttribute(PmlNames.AttributeWidth, slideSize.Width.Value),
                new XAttribute(PmlNames.AttributeHeight, slideSize.Height.Value)
            )
        );

        pres.Add(
            new XElement(
                PmlNames.NotesSize,
                new XAttribute(PmlNames.AttributeWidth, Emu.FromInches(7.5).Value),
                new XAttribute(PmlNames.AttributeHeight, Emu.FromInches(10).Value)
            )
        );

        // Write-protection (M8)
        if (protection?.IsWriteProtected == true)
            pres.Add(WriteModifyVerifier(protection));

        // Sections extension (M7 — PowerPoint 2010+)
        if (sections is { Count: > 0 })
            pres.Add(WriteSectionsExtLst(sections));

        // A presentation that carries a VBA project must use the macro-enabled content type.
        var presContentType = hasMacros
            ? PmlNames.ContentTypePresentationMacroEnabled
            : PmlNames.ContentTypePresentation;
        _ = package.AddOrReplacePart(PresentationPartUri, presContentType, pres.ToPartBytes());
        contentTypes.Register(PresentationPartUri, presContentType);

        // Presentation relationships
        var rIdCounter = 1;
        foreach (var master in Enumerable.Range(0, masters.Count).Select(i => masters[i]))
        {
            var rId = master.RelationshipId.Length > 0
                ? master.RelationshipId
                : $"rId{100 + rIdCounter}";
            master.RelationshipId = rId;
            package.AddRelationship(
                PresentationPartUri,
                rId,
                PmlNames.RelTypeSlideMaster,
                OpcPackage.GetRelativeUri(PresentationPartUri, master.PartUri)
            );
            rIdCounter++;
        }

        for (var i = 0; i < slides.Count; i++)
        {
            var slide = slides[i];
            var rId = slide.RelationshipId.Length > 0
                ? slide.RelationshipId
                : $"rId{i + 1}";
            slide.RelationshipId = rId;
            package.AddRelationship(
                PresentationPartUri,
                rId,
                PmlNames.RelTypeSlide,
                OpcPackage.GetRelativeUri(PresentationPartUri, slide.PartUri)
            );
        }

        // Comment authors relationship (M7)
        if (package.TryGetPart(CommentAuthorsPartUri) != null)
        {
            package.AddRelationship(
                PresentationPartUri,
                package.NextFreeRelId(PresentationPartUri, "rId"),
                PmlNames.RelTypeCommentAuthors,
                OpcPackage.GetRelativeUri(PresentationPartUri, CommentAuthorsPartUri)
            );
        }

        // Presentation-properties relationship (M-G slide-show settings)
        if (hasPresProps && package.TryGetPart(PresPropsPartUri) != null)
        {
            package.AddRelationship(
                PresentationPartUri,
                package.NextFreeRelId(PresentationPartUri, "rId"),
                PmlNames.RelTypePresProps,
                OpcPackage.GetRelativeUri(PresentationPartUri, PresPropsPartUri)
            );
        }
    }

    // ── Preserved content (VBA + digital signatures, M-G) ────────────────────────

    /// <summary>
    ///     Re-emits verbatim-preserved parts (VBA project, digital-signature parts) and re-links them.
    ///     Each preserved part keeps its original relationships; anchor relationships to
    ///     <c>presentation.xml</c> / the package root are added with fresh ids to avoid collisions.
    /// </summary>
    private static void WritePreservedContent(
        OpcPackage package,
        PreservedContent preserved,
        ContentTypeMap contentTypes
    )
    {
        // Write each preserved part and its own (verbatim) relationships.
        foreach (var part in preserved.Parts)
        {
            _ = package.AddOrReplacePart(part.Uri, part.ContentType, part.Data);
            contentTypes.Register(part.Uri, part.ContentType);
        }

        foreach (var part in preserved.Parts)
        {
            foreach (var rel in part.Relationships)
                package.AddRelationship(part.Uri, rel.Id, rel.Type, rel.Target, rel.IsExternal);
        }

        // Anchor relationships connect a known source to a preserved part. Use fresh ids so they
        // do not collide with relationships the writer already added to presentation.xml.
        var presRelIndex = 1000;
        foreach (var anchor in preserved.AnchorRelationships)
        {
            if (anchor.SourceUri is null)
            {
                // presentation.xml → VBA project (or similar).
                package.AddRelationship(
                    PresentationPartUri,
                    $"rId{presRelIndex++}",
                    anchor.Type,
                    OpcPackage.GetRelativeUri(PresentationPartUri, anchor.Target),
                    anchor.IsExternal
                );
            }
            else if (anchor.SourceUri.Length == 0)
            {
                // Package root → signature origin.
                package.AddPackageRelationship(anchor.Id, anchor.Type, anchor.Target.TrimStart('/'));
            }
        }
    }

    // Adds the definitions of tables cloned from another presentation to the table styles part.
    private static void WriteImportedTableStyles(
        OpcPackage package,
        SlideCollection slides,
        PreservedContent? preserved,
        ContentTypeMap contentTypes
    )
    {
        var definitions = slides.SelectMany(static s => ShapeTextWalker.EnumerateAllShapes(s.Shapes))
            .OfType<TableShape>()
            .Select(static t => t.StyleDefinition)
            .OfType<XElement>()
            .ToList();
        if (definitions.Count == 0)
            return;

        var existing = preserved?.Parts.FirstOrDefault(static p => p.ContentType == PmlNames.ContentTypeTableStyles);
        var root = existing != null
            ? OoXmlHelper.ParseXml(existing.Data).Root!
            : new XElement(
                DmlNames.Dml + "tblStyleLst",
                new XAttribute(XNamespace.Xmlns + "a", DmlNames.Dml.NamespaceName),
                new XAttribute("def", "{5C22544A-7EE6-4342-B048-85BDC9FD1C3A}")
            );

        var known = root.Elements(DmlNames.Dml + "tblStyle").Select(static s => (string?)s.Attribute("styleId")).ToHashSet();
        var missing = definitions.Where(d => known.Add((string?)d.Attribute("styleId"))).ToList();
        if (missing.Count == 0)
            return;

        root.Add(missing);
        var uri = existing?.Uri ?? "/ppt/tableStyles.xml";
        _ = package.AddOrReplacePart(uri, PmlNames.ContentTypeTableStyles, root.ToPartBytes());
        if (existing != null)
            return;

        contentTypes.Register(uri, PmlNames.ContentTypeTableStyles);
        package.AddRelationship(
            PresentationPartUri,
            package.NextFreeRelId(PresentationPartUri, "rId"),
            PmlNames.RelTypeTableStyles,
            OpcPackage.GetRelativeUri(PresentationPartUri, uri)
        );
    }

    private static void WritePresProps(
        OpcPackage package,
        SlideShowSettings show,
        ContentTypeMap contentTypes
    )
    {
        var pml = PmlNames.Pml;

        var showPr = new XElement(pml + "showPr");

        // Show type is a child element choice: present / browse / kiosk.
        showPr.Add(
            show.ShowType switch
            {
                SlideShowType.Browsed => new XElement(pml + "browse"),
                SlideShowType.Kiosk => new XElement(pml + "kiosk"),
                _ => new XElement(pml + "present")
            }
        );

        // Optional slide range (1-based, inclusive).
        if (show.RangeStart.HasValue || show.RangeEnd.HasValue)
        {
            var start = show.RangeStart ?? 1;
            var end = show.RangeEnd ?? start;
            showPr.Add(
                new XElement(
                    pml + "sldRg",
                    new XAttribute("st", start),
                    new XAttribute("end", end)
                )
            );
        }

        if (!string.IsNullOrEmpty(show.PenColorHex))
        {
            showPr.Add(
                new XElement(
                    pml + "penClr",
                    new XElement(
                        DmlNames.SolidFill,
                        new XElement(
                            DmlNames.SrgbColor,
                            new XAttribute(DmlNames.AttributeValue, show.PenColorHex)
                        )
                    )
                )
            );
        }

        // Boolean show flags are attributes on showPr. The XML stores the positive sense
        // (showNarration / showAnimation default true), so invert our "without" booleans.
        if (show.Loop)
            showPr.Add(new XAttribute("loop", "1"));
        if (show.ShowWithoutNarration)
            showPr.Add(new XAttribute("showNarration", "0"));
        if (show.ShowWithoutAnimation)
            showPr.Add(new XAttribute("showAnimation", "0"));

        var presentationPr = new XElement(
            pml + "presentationPr",
            new XAttribute(XNamespace.Xmlns + "p", pml.NamespaceName),
            new XAttribute(XNamespace.Xmlns + "a", DmlNames.Dml.NamespaceName),
            new XAttribute(XNamespace.Xmlns + "r", PmlNames.Relationships.NamespaceName),
            showPr
        );

        _ = package.AddOrReplacePart(PresPropsPartUri, PmlNames.ContentTypePresProps, presentationPr.ToPartBytes());
        contentTypes.Register(PresPropsPartUri, PmlNames.ContentTypePresProps);
    }

    private static XElement WriteModifyVerifier(ProtectionInfo protection)
    {
        var pml = PmlNames.Pml;
        return new XElement(
            pml + "modifyVerifier",
            new XAttribute("cryptProviderType", "rsaAES"),
            new XAttribute("cryptAlgorithmClass", "hash"),
            new XAttribute("cryptAlgorithmType", "typeAny"),
            new XAttribute("cryptAlgorithmSid", "14"), // SHA-512
            new XAttribute("spinCount", ProtectionInfo.WriteProtectionSpinCount),
            new XAttribute("saltValue", protection.WriteProtectionSaltBase64!),
            new XAttribute("hashValue", protection.WriteProtectionHashBase64!)
        );
    }

    private static XElement WriteSectionsExtLst(SectionCollection sections)
    {
        var pml = PmlNames.Pml;
        var p14 = XNamespace.Get("http://schemas.microsoft.com/office/powerpoint/2010/main");

        var sectionLst = new XElement(p14 + "sectionLst");

        foreach (var section in sections)
        {
            var sec = new XElement(
                p14 + "section",
                new XAttribute("name", section.Name),
                new XAttribute("id", $"{{{Guid.NewGuid()}}}")
            );

            var sldIdLst = new XElement(p14 + "sldIdLst");
            foreach (var id in section.SlideIds)
                sldIdLst.Add(new XElement(p14 + "sldId", new XAttribute("id", id)));
            sec.Add(sldIdLst);
            sectionLst.Add(sec);
        }

        var ext = new XElement(
            pml + "ext",
            new XAttribute("uri", "{521415D9-36F7-43E2-AB2F-B90AF26B5E84}"),
            sectionLst
        );

        return new XElement(pml + "extLst", ext);
    }

    // ── Properties helpers ────────────────────────────────────────────────────

    private static void WriteAppForPptx(OpcPackage package, OoXmlCoreProperties properties) =>
        PropertiesWriter.WriteApp(package, properties, "Unchained.Pptx");

    // ── Helpers ───────────────────────────────────────────────────────────────

    private static string ExtensionForContentType(string contentType) =>
        ImageExtensions.Extension(contentType);
}
