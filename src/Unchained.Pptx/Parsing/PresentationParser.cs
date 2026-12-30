using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using Unchained.Ooxml;
using Unchained.Ooxml.Engine;
using Unchained.Ooxml.Media;
using Unchained.Ooxml.Opc;
using Unchained.Ooxml.Properties;
using Unchained.Ooxml.Security;
using Unchained.Ooxml.Xml;
using Unchained.Pptx.Comments;
using Unchained.Pptx.Core;
using Unchained.Pptx.Core.Xml;
using Unchained.Pptx.Engine;
using Unchained.Pptx.Media;
using Unchained.Pptx.Models;
using Unchained.Pptx.Models.Themes;
using Unchained.Pptx.Security;
using Unchained.Pptx.Shapes;
using Unchained.Pptx.Slides;
using Unchained.Pptx.Writing;

namespace Unchained.Pptx.Parsing;

/// <summary>
///     Parses a raw PPTX byte array (OPC package) into the Unchained presentation object model.
///     This is the top-level entry point for the M1–M4 parsing pipeline.
/// </summary>
internal sealed class PresentationParser
{
    /// <summary>
    ///     Parses <paramref name="data" /> into a presentation and returns the key objects
    ///     needed to construct the public <see cref="Engine.PresentationDocument" /> adapter.
    /// </summary>
    public static ParsedPresentation Parse(byte[] data, OpenOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(data);

        var wasEncrypted = Decrypt(ref data, options);

        OpcPackage package;
        try
        {
            package = OpcPackage.Open(data);
        }
        catch (PptxEncryptedException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new PptxException("Failed to open the presentation package.", ex);
        }

        var result = ParsePackage(package);
        if (wasEncrypted)
            result.Protection.IsEncrypted = true;
        return result;
    }

    /// <summary>
    ///     Replaces the bytes of an encrypted file (an OLE compound file) with the package in it. Returns whether
    ///     the file was encrypted.
    /// </summary>
    /// <exception cref="PptxEncryptedException">The password is missing or wrong.</exception>
    internal static bool Decrypt(ref byte[] data, OpenOptions? options)
    {
        if (!AgileEncryption.IsCfb(data))
            return false;

        if (string.IsNullOrEmpty(options?.Password))
            throw new PptxEncryptedException();

        try
        {
            data = AgileEncryption.Decrypt(data, options.Password);
            return true;
        }
        catch (OoXmlEncryptedException ex)
        {
            throw new PptxEncryptedException(ex.Message, ex);
        }
    }

    /// <summary>
    ///     Parses an already-opened <see cref="OpcPackage" /> into the presentation model.
    ///     Takes ownership of <paramref name="package" />, and of the <paramref name="engine" /> that opened it, if any.
    /// </summary>
    public static ParsedPresentation ParsePackage(OpcPackage package, OoxmlEngine? engine = null)
    {
        // Locate the presentation part via package-level relationships
        var presentationRel = package.PackageRelationships
            .FirstOrDefault(static r => r.RelationshipType.Equals(
                    PmlNames.RelTypePresentation,
                    StringComparison.Ordinal
                )
            ) ?? throw new PptxException("The package does not contain a presentation relationship.");

        var presentationUri = "/" + presentationRel.TargetUri.TrimStart('/');
        var presentationPart = package.GetPart(presentationUri);
        var presentationXml = OoXmlHelper.ParseXml(presentationPart.Data);
        var root = presentationXml.Root
                   ?? throw new PptxException("The presentation XML has no root element.");

        var mediaStore = new MediaStore();
        var masters = new MasterSlideCollection();
        var slides = new SlideCollection();
        var commentAuthors = new CommentAuthorCollection();
        var sections = new SectionCollection();

        // Parse slide size
        var slideSize = ParseSlideSize(root);

        // Parse properties
        var properties = ParseDocumentProperties(package);

        // Parse protection (M8)
        var protection = ParseProtection(root);
        protection.ReadOnlyRecommended = ParseReadOnlyRecommended(presentationPart, package);

        // Parse masters (and their themes + layouts)
        var masterParser = new MasterParser(package, mediaStore);
        // ReSharper disable once LoopCanBePartlyConvertedToQuery
        foreach (var masterIdEl in root.Elements(PmlNames.SlideMasterIdList)
                     .SelectMany(static l => l.Elements(PmlNames.SlideMasterId)))
        {
            var rId = (string?)masterIdEl.Attribute(PmlNames.RelationshipId);
            if (rId == null)
                continue;

            var masterRel = presentationPart.FindRelationshipById(rId);

            if (masterRel == null)
                continue;

            var masterUri = presentationPart.ResolveUri(masterRel.TargetUri);
            var master = masterParser.Parse(masterUri, rId);
            masters.Add(master);
        }

        // The SDK engine also accepts a presentation without any layout.
        if (engine != null && masters.All(static m => m.Layouts.Count == 0))
            AddBlankLayout(masters);

        // Parse comment authors (M7)
        var commentAuthorsRel = presentationPart.Relationships
            .FirstOrDefault(static r => r.RelationshipType.Equals(
                    PmlNames.RelTypeCommentAuthors,
                    StringComparison.Ordinal
                )
            );
        if (commentAuthorsRel != null)
        {
            var caUri = presentationPart.ResolveUri(commentAuthorsRel.TargetUri);
            var caPart = package.TryGetPart(caUri);
            if (caPart != null)
            {
                var caDoc = OoXmlHelper.ParseXml(caPart.Data);
                if (caDoc.Root != null)
                    CommentAuthorParser.Parse(caDoc.Root, commentAuthors);
            }
        }

        // Parse sections (M7)
        SectionParser.Parse(root, sections);

        // Parse slide-show settings from the presProps part (M-G)
        var slideShow = ParsePresProps(presentationPart, package);
        // Parse embedded fonts (<p:embeddedFontLst>) so the renderer can use the real typefaces
        ParseEmbeddedFonts(root, presentationPart, package, mediaStore);

        // Parse slides
        var slideParser = new SlideParser(package, mediaStore, ToList(masters), commentAuthors);
        // ReSharper disable once LoopCanBePartlyConvertedToQuery
        foreach (var slideIdEl in root.Elements(PmlNames.SlideIdList)
                     .SelectMany(static l => l.Elements(PmlNames.SlideId)))
        {
            var id = (uint)(slideIdEl.GetAttrInt(PmlNames.AttributeId) ?? 256);
            var rId = (string?)slideIdEl.Attribute(PmlNames.RelationshipId);
            if (rId == null)
                continue;

            var slideRel = presentationPart.FindRelationshipById(rId);

            if (slideRel == null)
                continue;

            var slideUri = presentationPart.ResolveUri(slideRel.TargetUri);
            var slide = slideParser.Parse(slideUri, rId, id);
            slides.AddParsed(slide);
        }

        // The SDK engine also finds slides that the presentation does not list.
        if (engine != null && root.Element(PmlNames.SlideIdList) == null)
        {
            var id = 256u;
            foreach (var slideRel in presentationPart.FindRelationships(PmlNames.RelTypeSlide))
                slides.AddParsed(slideParser.Parse(presentationPart.ResolveUri(slideRel.TargetUri), slideRel.Id, id++));
        }

        // Update statistics
        properties.SlideCount = slides.Count;
        properties.HiddenSlideCount = slides.Count(static s => s.IsHidden);

        // Resolve internal slide-jump hyperlinks (part URI captured at parse time → slide number).
        ResolveSlideJumpHyperlinks(slides);

        // Capture verbatim-preserved content (VBA project, digital signatures) for round-trip.
        var preserved = CapturePreservedContent(package, presentationPart);
        AttachTableStyles(preserved, slides);
        preserved.NotesMaster = CaptureWithTheme(package, presentationPart, PmlNames.RelTypeNotesMaster);
        preserved.HandoutMaster = CaptureWithTheme(package, presentationPart, PmlNames.RelTypeHandoutMaster);
        preserved.PresentationProperties = CaptureWithTheme(package, presentationPart, PmlNames.RelTypePresProps);
        CaptureCustomShows(package, root, presentationPart, slides, preserved);
        preserved.Presentation = root;
        preserved.PresentationParts = ReadOtherPresentationParts(package, presentationPart);
        preserved.PackageParts = ReadOtherPackageParts(package);

        return new ParsedPresentation(
            package,
            slides,
            masters,
            mediaStore,
            properties,
            protection,
            slideSize,
            commentAuthors,
            sections
        )
        {
            SlideShow = slideShow,
            Preserved = preserved,
            Engine = engine
        };
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private static void AddBlankLayout(MasterSlideCollection masters)
    {
        var master = new MasterSlide { Name = MasterSlide.DefaultName };
        master.Layouts.Add(new SlideLayout { Name = "Blank", LayoutType = LayoutType.Blank, Master = master });
        masters.Add(master);
    }

    /// <summary>
    ///     Captures parts that Unchained does not model but must round-trip verbatim: the VBA macro
    ///     project (referenced from <c>presentation.xml</c>) and the digital-signature parts
    ///     (referenced from the package root). Their relationships are captured too so the writer can
    ///     re-link them.
    /// </summary>
    private static PreservedContent CapturePreservedContent(
        OpcPackage package,
        OpcPart presentationPart
    )
    {
        var preserved = new PreservedContent();

        // VBA project — a presentation-level relationship to /ppt/vbaProject.bin.
        foreach (var rel in presentationPart.Relationships.Where(static r => r.RelationshipType.Equals(PmlNames.RelTypeVbaProject, StringComparison.Ordinal)))
        {
            var uri = presentationPart.ResolveUri(rel.TargetUri);
            var part = package.TryGetPart(uri);
            if (part == null)
                continue;

            preserved.HasMacros = true;
            preserved.Parts.Add(
                new PreservedPart
                {
                    Uri = uri,
                    ContentType = part.ContentType,
                    Data = part.Data
                }
            );
            preserved.AnchorRelationships.Add(
                new PreservedRelationship
                {
                    SourceUri = null, // anchored to presentation.xml; writer supplies the source
                    Id = rel.Id,
                    Type = rel.RelationshipType,
                    Target = uri,
                    IsExternal = rel.IsExternal
                }
            );
        }

        // Table styles — the definitions behind each table's a:tableStyleId.
        // shortcut: a table style with picture parts of its own is dropped; rename those parts if one ever shows up.
        foreach (var rel in presentationPart.Relationships.Where(static r => r.RelationshipType.Equals(PmlNames.RelTypeTableStyles, StringComparison.Ordinal)))
        {
            var uri = presentationPart.ResolveUri(rel.TargetUri);
            var part = package.TryGetPart(uri);
            if (part == null || part.Relationships.Count > 0)
                continue;

            preserved.Parts.Add(new PreservedPart { Uri = uri, ContentType = part.ContentType, Data = part.Data });
            preserved.AnchorRelationships.Add(
                new PreservedRelationship { SourceUri = null, Id = rel.Id, Type = rel.RelationshipType, Target = uri }
            );
        }

        // Digital signatures — a package-level origin relationship plus the signature parts it
        // links to. Captured verbatim; any edit to the deck invalidates them in PowerPoint, but a
        // pure round-trip keeps the bytes intact.
        foreach (var originRel in package.PackageRelationships.Where(static originRel =>
                     originRel.RelationshipType.Equals(PmlNames.RelTypeDigitalSignatureOrigin, StringComparison.Ordinal)
                 ))
        {
            var originUri = "/" + originRel.TargetUri.TrimStart('/');
            var originPart = package.TryGetPart(originUri);
            if (originPart == null)
                continue;

            CapturePartTree(package, originPart, originUri, preserved);
            preserved.AnchorRelationships.Add(
                new PreservedRelationship
                {
                    SourceUri = string.Empty, // package-level anchor
                    Id = originRel.Id,
                    Type = originRel.RelationshipType,
                    Target = originUri,
                    IsExternal = originRel.IsExternal
                }
            );
        }

        return preserved;
    }

    // What the presentation refers to and nothing else here reads. Its XML can name these relationships, e.g. those
    // of embedded fonts, so they keep their ids.
    private static List<RelatedPart> ReadOtherPresentationParts(OpcPackage package, OpcPart presentationPart) =>
    [
        .. RelatedPartReader.Read(package, presentationPart)
            .Where(static part => part.RelationshipType is not (PmlNames.RelTypeSlide or PmlNames.RelTypeHandoutMaster or PmlNames.RelTypePresProps
                or PmlNames.RelTypeCommentAuthors or PmlNames.RelTypeTableStyles or PmlNames.RelTypeVbaProject))
            .Select(WithoutOutlineSlides)
    ];

    // The view properties can list the slides that are collapsed in the outline view, one of which may be removed.
    private static RelatedPart WithoutOutlineSlides(RelatedPart part)
    {
        if (!part.RelatedParts.Exists(static related => related.RelationshipType == PmlNames.RelTypeSlide))
            return part;

        var root = OoXmlHelper.ParseXml(part.Data!).Root!;
        root.Element(PmlNames.Pml + "outlineViewPr")?.Elements(PmlNames.Pml + "sldLst").Remove();
        return new RelatedPart
        {
            RelationshipId = part.RelationshipId,
            RelationshipType = part.RelationshipType,
            Target = part.Target,
            ContentType = part.ContentType,
            Data = root.ToPartBytes(),
            RelatedParts = [.. part.RelatedParts.Where(static related => related.RelationshipType != PmlNames.RelTypeSlide)]
        };
    }

    // The presentation, the document properties and signatures are read or preserved by their own code.
    private static List<RelatedPart> ReadOtherPackageParts(OpcPackage package)
    {
        var result = new List<RelatedPart>();
        // By the end of the type, which Strict files share.
        string[] own = ["/officeDocument", "/core-properties", "/extended-properties", "/custom-properties", "/digital-signature/origin"];
        foreach (var relationship in package.PackageRelationships.Where(r => !r.IsExternal
                     && !own.Any(type => r.RelationshipType.EndsWith(type, StringComparison.OrdinalIgnoreCase))
                 ))
        {
            var uri = "/" + relationship.TargetUri.TrimStart('/');
            if (package.TryGetPart(uri) is { } part)
            {
                result.Add(
                    new RelatedPart
                    {
                        RelationshipType = relationship.RelationshipType,
                        Target = uri,
                        ContentType = part.ContentType,
                        Data = part.Data,
                        RelatedParts = RelatedPartReader.Read(package, part)
                    }
                );
            }
        }

        return result;
    }

    // A part of the presentation with what it refers to, e.g. the notes master with its theme and pictures.
    private static RelatedPart? CaptureWithTheme(OpcPackage package, OpcPart presentationPart, string relationshipType)
    {
        var relationship = presentationPart.FindRelationship(relationshipType);
        if (relationship == null || package.TryGetPart(presentationPart.ResolveUri(relationship.TargetUri)) is not { } part)
            return null;

        var themes = part.FindRelationships(PmlNames.RelTypeTheme)
            .Select(theme => (theme.Id, Uri: part.ResolveUri(theme.TargetUri)))
            .Where(theme => package.TryGetPart(theme.Uri) != null)
            .Select(theme =>
                {
                    var target = package.GetPart(theme.Uri);
                    return new RelatedPart
                    {
                        RelationshipId = theme.Id,
                        RelationshipType = PmlNames.RelTypeTheme,
                        Target = theme.Uri,
                        ContentType = target.ContentType,
                        Data = target.Data,
                        RelatedParts = RelatedPartReader.Read(package, target)
                    };
                }
            );

        return new RelatedPart
        {
            RelationshipType = relationshipType,
            Target = presentationPart.ResolveUri(relationship.TargetUri),
            ContentType = part.ContentType,
            Data = part.Data,
            RelatedParts = [.. RelatedPartReader.Read(package, part), .. themes]
        };
    }

    // Custom shows list their slides by relationship id, which a save may give to another slide, so they are
    // kept with the slide id in its place.
    private static void CaptureCustomShows(OpcPackage package, XContainer root, OpcPart presentationPart, SlideCollection slides, PreservedContent preserved)
    {
        if (root.Element(PmlNames.Pml + "custShowLst") is not { } list)
            return;

        var ids = slides.DistinctBy(static slide => slide.RelationshipId).ToDictionary(static slide => slide.RelationshipId, static slide => slide.SlideId, StringComparer.Ordinal);
        var copy = new XElement(list);
        foreach (var entry in copy.Descendants(PmlNames.Pml + "sld").ToList())
        {
            if (ids.TryGetValue((string?)entry.Attribute(PmlNames.RelationshipId) ?? string.Empty, out var id))
                entry.SetAttributeValue(PmlNames.RelationshipId, id);
            else
                entry.Remove();
        }

        preserved.CustomShows = copy;

        // The show settings can name one of them.
        if (presentationPart.FindRelationship(PmlNames.RelTypePresProps) is { } relationship
            && package.TryGetPart(presentationPart.ResolveUri(relationship.TargetUri)) is { } properties)
            preserved.ShownCustomShow = OoXmlHelper.ParseXml(properties.Data).Root?.Element(PmlNames.Pml + "showPr")?.Element(PmlNames.Pml + "custShow");
    }

    private static void AttachTableStyles(PreservedContent preserved, SlideCollection slides)
    {
        var part = preserved.Parts.FirstOrDefault(static p => p.ContentType == PmlNames.ContentTypeTableStyles);
        if (part == null)
            return;

        var styles = OoXmlHelper.ParseXml(part.Data).Root?.Elements(DmlNames.Dml + "tblStyle").ToList() ?? [];
        foreach (var table in slides.SelectMany(static s => ShapeTextWalker.EnumerateAllShapes(s.Shapes)).OfType<TableShape>())
        {
            var styleId = table.RawElement?.Descendants(DmlNames.Dml + "tableStyleId").FirstOrDefault()?.Value;
            table.StyleDefinition = styles.FirstOrDefault(s => (string?)s.Attribute("styleId") == styleId);
        }
    }

    /// <summary>
    ///     Captures <paramref name="part" /> and, recursively, every internal part it relates to,
    ///     keeping each part's relationships verbatim. Used for the signature origin → signature parts.
    /// </summary>
    private static void CapturePartTree(
        OpcPackage package,
        OpcPart part,
        string partUri,
        PreservedContent preserved
    )
    {
        if (preserved.Parts.Any(p => p.Uri.Equals(partUri, StringComparison.OrdinalIgnoreCase)))
            return;

        var captured = new PreservedPart
        {
            Uri = partUri,
            ContentType = part.ContentType,
            Data = part.Data
        };

        foreach (var rel in part.Relationships)
        {
            captured.Relationships.Add(
                new PreservedRelationship
                {
                    SourceUri = partUri,
                    Id = rel.Id,
                    Type = rel.RelationshipType,
                    Target = rel.TargetUri,
                    IsExternal = rel.IsExternal
                }
            );

            if (rel.IsExternal)
                continue;

            var childUri = part.ResolveUri(rel.TargetUri);
            var childPart = package.TryGetPart(childUri);
            if (childPart != null)
                CapturePartTree(package, childPart, childUri, preserved);
        }

        preserved.Parts.Add(captured);
    }

    internal const string ReadOnlyExtensionUri = "{1BD7E111-0CB8-44D6-8891-C1BB2F81B7CC}";

    /// <summary>The read-only recommendation of the presentation properties ([MS-PPTX] readonlyRecommended).</summary>
    internal static bool ParseReadOnlyRecommended(OpcPart presentationPart, OpcPackage package)
    {
        if (presentationPart.FindRelationship(PmlNames.RelTypePresProps) is not { } relationship
            || package.TryGetPart(presentationPart.ResolveUri(relationship.TargetUri)) is not { } part)
            return false;

        return OoXmlHelper.ParseXml(part.Data).Root?.Element(PmlNames.Extended)?.Elements()
            .FirstOrDefault(static e => ReadOnlyExtensionUri.Equals((string?)e.Attribute(DmlNames.AttributeUri), StringComparison.OrdinalIgnoreCase))
            ?.Elements().FirstOrDefault()?.GetAttrBool(DmlNames.AttributeValue) ?? false;
    }

    internal static SlideShowSettings? ParsePresProps(OpcPart presentationPart, OpcPackage package)
    {
        var rel = presentationPart.Relationships.FirstOrDefault(static r =>
            r.RelationshipType.Equals(PmlNames.RelTypePresProps, StringComparison.Ordinal)
        );
        if (rel == null)
            return null;

        var uri = presentationPart.ResolveUri(rel.TargetUri);
        var part = package.TryGetPart(uri);
        if (part == null)
            return null;

        var doc = OoXmlHelper.ParseXml(part.Data);
        var showPr = doc.Root?.Element(PmlNames.Pml + "showPr");
        if (showPr == null)
            return null;

        var pml = PmlNames.Pml;
        var settings = new SlideShowSettings
        {
            ShowType = showPr.Element(pml + "browse") != null
                ? SlideShowType.Browsed
                : showPr.Element(pml + "kiosk") != null
                    ? SlideShowType.Kiosk
                    : SlideShowType.Presenter,

            Loop = showPr.GetAttrBool("loop") ?? false,
            // XML stores positive sense; absence means "show". Our model stores the inverse.
            ShowWithoutNarration = showPr.GetAttrBool("showNarration") == false,
            ShowWithoutAnimation = showPr.GetAttrBool("showAnimation") == false
        };

        var sldRg = showPr.Element(pml + "sldRg");
        if (sldRg != null)
        {
            settings.RangeStart = sldRg.GetAttrInt("st");
            settings.RangeEnd = sldRg.GetAttrInt("end");
        }

        var penClr = showPr.Element(pml + "penClr");
        // Earlier versions of this library wrote the color in a solid fill.
        var srgb = (penClr?.Element(DmlNames.SolidFill) ?? penClr)?.Element(DmlNames.SrgbColor);
        settings.PenColorHex = (string?)srgb?.Attribute(DmlNames.AttributeValue);

        return settings;
    }

    private static void ResolveSlideJumpHyperlinks(SlideCollection slides)
    {
        // Map each slide's part URI to its 1-based number.
        var numberByUri = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < slides.Count; i++)
        {
            if (!string.IsNullOrEmpty(slides[i].PartUri))
                numberByUri[slides[i].PartUri] = i + 1;
        }

        foreach (var action in slides.SelectMany(static slide => ShapeTextWalker.EnumerateShapeLinks(slide.Shapes)))
        {
            if (action.TargetSlidePartUri is { } uri && numberByUri.TryGetValue(uri, out var number))
                action.TargetSlideNumber = number;
        }

        // Run-level slide-jump links.
        foreach (var link in slides.SelectMany(static slide => ShapeTextWalker.EnumerateRunHyperlinks(slide.Shapes)))
        {
            if (link.TargetPartUri is { } uri && numberByUri.TryGetValue(uri, out var number))
                link.TargetSlideNumber = number;
        }
    }

    private static void ParseEmbeddedFonts(
        XContainer root,
        OpcPart presentationPart,
        OpcPackage package,
        MediaStore mediaStore
    )
    {
        var listEl = root.Element(PmlNames.EmbeddedFontList);
        if (listEl == null)
            return;

        var rNs = PmlNames.Relationships;

        foreach (var fontEl in listEl.Elements(PmlNames.EmbeddedFont))
        {
            var typeface = fontEl.Element(PmlNames.Font)?.Attribute(PmlNames.AttributeTypeface)?.Value;
            if (string.IsNullOrEmpty(typeface))
                continue;

            AddVariant(fontEl.Element(PmlNames.FontRegular), EmbeddedFontStyle.Regular);
            AddVariant(fontEl.Element(PmlNames.FontBold), EmbeddedFontStyle.Bold);
            AddVariant(fontEl.Element(PmlNames.FontItalic), EmbeddedFontStyle.Italic);
            AddVariant(fontEl.Element(PmlNames.FontBoldItalic), EmbeddedFontStyle.BoldItalic);
            continue;

            void AddVariant(XElement? variantEl, EmbeddedFontStyle style)
            {
                var rId = (string?)variantEl?.Attribute(rNs + "id");
                if (string.IsNullOrEmpty(rId))
                    return;

                var rel = presentationPart.FindRelationshipById(rId);
                if (rel == null)
                    return;

                var fontUri = presentationPart.ResolveUri(rel.TargetUri);
                var part = package.TryGetPart(fontUri);
                if (part == null)
                    return;

                _ = mediaStore.AddFont(
                    new EmbeddedFont
                    {
                        Typeface = typeface,
                        Style = style,
                        Data = part.Data
                    }
                );
            }
        }
    }

    internal static ProtectionInfo ParseProtection(XContainer root)
    {
        return new ProtectionInfo { Verifier = root.Element(PmlNames.Pml + "modifyVerifier") };
    }

    internal static SlideSize ParseSlideSize(XContainer root)
    {
        var sldSz = root.Element(PmlNames.SlideSize);
        if (sldSz == null)
            return SlideSize.Widescreen;

        var cx = sldSz.GetAttrLong(PmlNames.AttributeWidth, SlideSize.Widescreen.Width.Value);
        var cy = sldSz.GetAttrLong(PmlNames.AttributeHeight, SlideSize.Widescreen.Height.Value);
        return new SlideSize(new Emu(cx), new Emu(cy));
    }

    internal static DocumentProperties ParseDocumentProperties(OpcPackage package)
    {
        var props = new DocumentProperties();
        ParseApplicationProperties(package, props);
        CustomPropertiesXml.Read(package, props.CustomProperties);

        // Core properties
        var coreRel = package.PackageRelationships
            .FirstOrDefault(static r => r.RelationshipType.Equals(
                    PmlNames.RelTypeCoreProperties,
                    StringComparison.Ordinal
                )
            );

        if (coreRel == null)
            return props;

        var corePart = package.TryGetPart("/" + coreRel.TargetUri.TrimStart('/'));
        if (corePart != null)
            ParseCoreProperties(corePart.Data, props);

        return props;
    }

    // Company and manager, from app.xml.
    private static void ParseApplicationProperties(OpcPackage package, OoXmlCoreProperties props)
    {
        var relationship = package.PackageRelationships.FirstOrDefault(static r => r.RelationshipType == PmlNames.RelTypeExtendedProperties);
        if (relationship == null || package.TryGetPart("/" + relationship.TargetUri.TrimStart('/')) is not { } part)
            return;

        try
        {
            var root = OoXmlHelper.ParseXml(part.Data).Root!;
            props.Company = root.Element(root.Name.Namespace + "Company")?.Value;
            props.Manager = root.Element(root.Name.Namespace + "Manager")?.Value;
        }
        catch (XmlException)
        {
            // As for the core properties: not critical.
        }
    }

    private static void ParseCoreProperties(byte[] data, OoXmlCoreProperties props)
    {
        try
        {
            var doc = OoXmlHelper.ParseXml(data);
            var root = doc.Root;
            if (root == null)
                return;

            var dc = XNamespace.Get(OoxmlNamespaces.DublinCore);
            var cp = XNamespace.Get(
                "http://schemas.openxmlformats.org/package/2006/metadata/core-properties"
            );
            var dcterms = XNamespace.Get(OoxmlNamespaces.DublinTerms);

            props.Title = root.Element(dc + "title")?.Value;
            props.Subject = root.Element(dc + "subject")?.Value;
            props.Author = root.Element(dc + "creator")?.Value;
            props.Keywords = root.Element(cp + "keywords")?.Value;
            props.Description = root.Element(dc + "description")?.Value;
            props.LastModifiedBy = root.Element(cp + "lastModifiedBy")?.Value;
            props.Category = root.Element(cp + "category")?.Value;
            props.ContentStatus = root.Element(cp + "contentStatus")?.Value;
            props.Revision = int.TryParse(root.Element(cp + "revision")?.Value, CultureInfo.InvariantCulture, out var revision) ? revision : null;

            var created = root.Element(dcterms + "created")?.Value;
            if (created != null && DateTimeOffset.TryParse(created, CultureInfo.InvariantCulture, out var dt))
                props.Created = dt;

            var modified = root.Element(dcterms + "modified")?.Value;
            if (modified != null && DateTimeOffset.TryParse(modified, CultureInfo.InvariantCulture, out var dtm))
                props.Modified = dtm;
        }
        catch
        {
            // Core properties are non-critical; swallow parse errors
        }
    }

    private static IEnumerable<MasterSlide> ToList(MasterSlideCollection collection)
    {
        List<MasterSlide> list =
        [
            with(collection.Count),
            .. collection
        ];

        return list;
    }
}

/// <summary>
///     The result of parsing a PPTX package — all components needed to construct
///     the public presentation adapter.
/// </summary>
internal sealed class ParsedPresentation(
    OpcPackage? package,
    SlideCollection slides,
    MasterSlideCollection masters,
    MediaStore mediaStore,
    DocumentProperties properties,
    ProtectionInfo protection,
    SlideSize slideSize,
    CommentAuthorCollection commentAuthors,
    SectionCollection sections
)
{
    /// <summary>
    ///     The source OPC package, when parsed via the custom OPC layer. <see langword="null" />
    ///     when the presentation was read through the OpenXML-SDK-backed engine (which owns its
    ///     own package). Not consumed downstream of construction.
    /// </summary>
    public OpcPackage? Package { get; } = package;

    public SlideCollection Slides { get; } = slides;
    public MasterSlideCollection Masters { get; } = masters;
    public MediaStore MediaStore { get; } = mediaStore;
    public DocumentProperties Properties { get; } = properties;
    public ProtectionInfo Protection { get; } = protection;
    public SlideSize SlideSize { get; } = slideSize;
    public CommentAuthorCollection CommentAuthors { get; } = commentAuthors;
    public SectionCollection Sections { get; } = sections;

    /// <summary>
    ///     The still-open OpenXML-SDK engine when parsed via the SDK path; <see langword="null" />
    ///     for the custom-OPC path. The document takes ownership and disposes it, keeping the source
    ///     package alive for an in-place SDK-backed save.
    /// </summary>
    public OoxmlEngine? Engine { get; init; }

    /// <summary>Slide-show settings parsed from the <c>presProps.xml</c> part, if present.</summary>
    public SlideShowSettings? SlideShow { get; init; }

    /// <summary>Verbatim-preserved content (VBA project, digital signatures) for round-trip.</summary>
    public PreservedContent? Preserved { get; init; }
}
