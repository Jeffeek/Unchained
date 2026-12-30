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
            .Concat(preserved?.PresentationParts.Select(static part => part.RelationshipId) ?? [])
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

        // The notes master is written before the slides, whose notes pages link to it, and both it and the handout
        // master before the slide masters, whose themes are named after theirs.
        var notesMasterUri = preserved?.NotesMaster is { } notesMaster ? WriteLoadedPart(package, contentTypes, notesMaster, slides, names) : null;
        var handoutMasterUri = preserved?.HandoutMaster is { } handoutMaster ? WriteLoadedPart(package, contentTypes, handoutMaster, slides, names) : null;

        // Write masters + their themes + layouts
        WriteMasters(package, masters, slides, contentTypes, names);

        foreach (var slide in slides)
            WriteSlide(package, slide, slides, contentTypes, names);

        // Write comment authors (M7) — before presentation.xml so we can add relationship
        var hasAnyComments = slides.Any(static s => s.HasComments);
        if (hasAnyComments || commentAuthors is { Count: > 0 })
        {
            var authors = commentAuthors ?? [];
            WriteCommentAuthors(package, authors, contentTypes);
        }

        // Write presentation-properties part (slide-show settings) when any are set (M-G).
        var shownCustomShow = preserved?.ShownCustomShow;
        var readOnly = protection?.ReadOnlyRecommended == true;
        var loadedProperties = preserved?.PresentationProperties;
        var hasPresProps = loadedProperties != null || slideShow?.HasAnySetting == true || shownCustomShow != null || readOnly;
        if (loadedProperties != null)
        {
            _ = package.AddOrReplacePart(PresPropsPartUri, PmlNames.ContentTypePresProps, loadedProperties.Data!);
            contentTypes.Register(PresPropsPartUri, PmlNames.ContentTypePresProps);
            WriteRelatedParts(package, contentTypes, PresPropsPartUri, loadedProperties.RelatedParts, slides, names);
        }
        else if (hasPresProps)
            WritePresProps(package, slideShow, contentTypes, shownCustomShow, readOnly);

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
            hasMacros,
            notesMasterUri,
            handoutMasterUri,
            preserved,
            names
        );

        // The loaded properties keep what the model does not know; the settings it has are written into them.
        if (loadedProperties != null)
            _ = UpdatePresentationProperties(package, package.GetPart(PresentationPartUri), slideShow ?? new SlideShowSettings(), readOnly);

        WritePackageParts(package, contentTypes, preserved?.PackageParts ?? [], slides, names);

        // Re-emit verbatim-preserved content (VBA project, digital signatures) (M-G).
        if (preserved is { IsEmpty: false })
            WritePreservedContent(package, preserved, contentTypes);

        _ = WriteImportedTableStyles(package, package.GetPart(PresentationPartUri), slides);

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
        _ = CustomPropertiesXml.Update(package, new Dictionary<string, object?>(), properties.CustomProperties);

        return Encrypt(package.Save(), options);
    }

    // Encrypts the output if a password was provided (M8).
    private static byte[] Encrypt(byte[] saved, SaveOptions? options) =>
        string.IsNullOrEmpty(options?.Password) ? saved : AgileEncryption.Encrypt(saved, options.Password);

    // ── SDK-backed save ───────────────────────────────────────────────────────

    /// <summary>
    ///     Finishes a package that <see cref="OpenXmlPresentationWriter" /> saved: writes the masters, layouts and themes
    ///     when they were edited, comments, notes, document properties and presentation settings, the slides in
    ///     <paramref name="added" /> with their table styles, and the parts and links that the slides already refer to:
    ///     <paramref name="charts" /> and <paramref name="jumps" />.
    /// </summary>
    internal static byte[] Complete(
        byte[] saved,
        PresentationDocument document,
        HashSet<Slide> added,
        List<(Slide Slide, ChartShape Chart)> charts,
        List<(Slide Slide, string RelationshipId, int TargetNumber)> jumps,
        SaveOptions? options = null
    )
    {
        var (slides, masters) = (document.Slides, document.Masters);
        var package = OpcPackage.Open(saved);
        if (FindPresentation(package) == null)
            return Encrypt(saved, options);

        // Links of masters and slides can lead to the added slides, so those get their names first.
        var slideNames = ReserveNames(package, slides, masters);
        foreach (var slide in slides.Where(slide => added.Contains(slide) && (slide.PartUri.Length == 0 || package.TryGetPart(slide.PartUri) != null)))
            slide.PartUri = slideNames.Next("/ppt/slides/slide");

        var isEdited = ReplaceMasters(package, slides, masters);
        if (!isEdited)
            package = OpcPackage.Open(saved);

        isEdited |= RelinkLayouts(package, slides.Where(slide => !added.Contains(slide)));
        isEdited |= added.Count > 0 || charts.Count > 0 || jumps.Count > 0;

        var names = ReserveNames(package, slides, masters);
        AddSlides(package, slides, added, names);
        foreach (var (slide, chart) in charts)
        {
            if (chart.PartUri.Length == 0 || package.TryGetPart(chart.PartUri) != null)
                chart.PartUri = names.Next("/ppt/charts/chart");
            WriteChart(package, new ContentTypeMap(), slides, slide.PartUri, chart, names);
        }

        foreach (var (slide, relationshipId, number) in jumps)
            WriteHyperlinkRelationship(package, slides, slide.PartUri, relationshipId, null, number);

        var presentation = FindPresentation(package)!;
        foreach (var slide in slides.Where(slide => !added.Contains(slide)))
        {
            isEdited |= UpdateComments(package, slide, document.CommentAuthors, names);
            isEdited |= UpdateNotes(package, slide, slides, names);
        }

        isEdited |= UpdateCommentAuthors(package, presentation, document.CommentAuthors);
        isEdited |= WriteImportedTableStyles(package, presentation, slides);
        isEdited |= UpdateSettings(package, presentation, document);
        isEdited |= UpdatePresentationProperties(package, presentation, document.SlideShow, document.Protection.ReadOnlyRecommended);
        var loadedProperties = PresentationParser.ParseDocumentProperties(package);
        isEdited |= PropertiesWriter.Update(package, loadedProperties, document.Properties, ApplicationName);
        isEdited |= CustomPropertiesXml.Update(package, loadedProperties.CustomProperties, document.Properties.CustomProperties);

        return Encrypt(isEdited ? package.Save() : saved, options);
    }

    // Child order of p:presentation and p:presentationPr per the schema.
    private static readonly string[][] PresentationSlots =
    [
        ["sldMasterIdLst"], ["notesMasterIdLst"], ["handoutMasterIdLst"], ["sldIdLst"], ["sldSz"], ["notesSz"], ["smartTags"], ["embeddedFontLst"],
        ["custShowLst"], ["photoAlbum"], ["custDataLst"], ["kinsoku"], ["defaultTextStyle"], ["modifyVerifier"], ["extLst"]
    ];

    private static readonly string[][] PresentationPropertySlots = [["htmlPubPr"], ["webPr"], ["prnPr"], ["showPr"], ["clrMru"], ["extLst"]];
    private static readonly string[][] ShowSlots = [["present", "browse", "kiosk"], ["sldAll", "sldRg", "custShow"], ["penClr"], ["extLst"]];

    // Writes slide size, write protection and sections where they differ from what the package has.
    private static bool UpdateSettings(OpcPackage package, OpcPart presentation, PresentationDocument document)
    {
        var root = OoXmlHelper.ParseXml(presentation.Data).Root!;
        var isEdited = false;

        if (PresentationParser.ParseSlideSize(root) != document.SlideSize)
        {
            var size = root.Element(PmlNames.SlideSize);
            if (size == null)
            {
                size = new XElement(PmlNames.SlideSize);
                TextWriter.Insert(root, size, PresentationSlots);
            }

            size.SetAttributeValue(PmlNames.AttributeWidth, document.SlideSize.Width.Value);
            size.SetAttributeValue(PmlNames.AttributeHeight, document.SlideSize.Height.Value);
            size.SetAttributeValue(PmlNames.AttributeType, null); // names a standard size
            isEdited = true;
        }

        var (loaded, protection) = (PresentationParser.ParseProtection(root).Verifier, document.Protection.Verifier);
        if (!XNode.DeepEquals(loaded, protection))
        {
            loaded?.Remove();
            if (protection != null)
                TextWriter.Insert(root, new XElement(protection), PresentationSlots);
            isEdited = true;
        }

        var loadedSections = new SectionCollection();
        SectionParser.Parse(root, loadedSections);
        var sections = WriteSections(document.Sections, document.Slides);
        if (!XNode.DeepEquals(WriteSections(loadedSections, null), sections))
        {
            var extensions = root.Element(PmlNames.Extended);
            if (extensions == null)
            {
                extensions = new XElement(PmlNames.Extended);
                root.Add(extensions);
            }

            extensions.Elements().Where(static e => SectionParser.SectionExtUri.Equals((string?)e.Attribute(DmlNames.AttributeUri), StringComparison.OrdinalIgnoreCase)).Remove();
            if (document.Sections.Count > 0)
                extensions.Add(sections);
            if (!extensions.HasElements)
                extensions.Remove();
            isEdited = true;
        }

        if (isEdited)
            presentation.Data = root.ToPartBytes();
        return isEdited;
    }

    // Writes the slide-show settings and the read-only recommendation when they were edited, and keeps what the model
    // does not know, e.g. a custom show.
    private static bool UpdatePresentationProperties(OpcPackage package, OpcPart presentation, SlideShowSettings show, bool readOnly)
    {
        var loaded = WriteShowProperties(PresentationParser.ParsePresProps(presentation, package) ?? new SlideShowSettings());
        var now = WriteShowProperties(show);
        var isShowEdited = !XNode.DeepEquals(loaded, now);
        var isReadOnlyEdited = readOnly != PresentationParser.ParseReadOnlyRecommended(presentation, package);
        if (!isShowEdited && !isReadOnlyEdited)
            return false;

        var part = presentation.FindRelationship(PmlNames.RelTypePresProps) is { } relationship
            ? package.TryGetPart(presentation.ResolveUri(relationship.TargetUri))
            : null;
        if (part == null)
        {
            WritePresProps(package, show, new ContentTypeMap(), null, readOnly);
            package.AddRelationship(
                presentation.Uri,
                package.NextFreeRelId(presentation.Uri, RelationshipNames.IdPrefix),
                PmlNames.RelTypePresProps,
                OpcPackage.GetRelativeUri(presentation.Uri, PresPropsPartUri)
            );
            return true;
        }

        var root = OoXmlHelper.ParseXml(part.Data).Root!;
        if (isShowEdited)
        {
            var raw = root.Element(now.Name);
            var merged = raw == null ? now : TextWriter.Merge(raw, loaded, now, ShowSlots, null);
            raw?.Remove();
            TextWriter.Insert(root, merged, PresentationPropertySlots);
        }

        if (isReadOnlyEdited)
            SetReadOnlyRecommended(root, readOnly);
        part.Data = root.ToPartBytes();
        return true;
    }

    // Writes the notes of a slide when they were edited.
    private static bool UpdateNotes(OpcPackage package, Slide slide, SlideCollection slides, PartNames names)
    {
        if (package.TryGetPart(slide.PartUri) is not { } slidePart)
            return false;

        var part = slidePart.FindRelationship(PmlNames.RelTypeNotesSlide) is { } relationship
            ? package.TryGetPart(slidePart.ResolveUri(relationship.TargetUri))
            : null;
        if (part == null)
            return !string.IsNullOrEmpty(slide.Notes.NotesText) && AddNotes(package, slide, slides, new ContentTypeMap(), names, package.NextFreeRelId(slide.PartUri, RelationshipNames.IdPrefix));

        var usedIds = part.Relationships.Select(static r => r.Id).ToHashSet(StringComparer.Ordinal);
        var written = new HashSet<string>(usedIds, StringComparer.Ordinal);
        var links = NotesLinks(slide.Notes);
        AssignLinks([], links, slides, written, () => NextWrittenId(usedIds, written));
        if (NotesWriter.Write(slide.Notes, written)?.Root is not { } root || XNode.DeepEquals(OoXmlHelper.ParseDrawingXml(part.Data).Root, root))
            return false;

        part.Data = root.ToPartBytes();
        WriteLinks(package, slides, part.Uri, [], links);
        return true;
    }

    private static List<RunHyperlink> NotesLinks(NotesSlide notes) =>
    [
        .. (notes.NotesTextFrame?.Paragraphs ?? []).SelectMany(static p => p.Runs)
            .SelectMany(static run => new[] { run.Format.Hyperlink, run.Format.HoverHyperlink })
            .OfType<RunHyperlink>()
            .Distinct()
    ];

    // Writes the notes page of a slide, with what its loaded XML refers to.
    private static bool AddNotes(OpcPackage package, Slide slide, SlideCollection slides, ContentTypeMap contentTypes, PartNames names, string relationshipId)
    {
        var parts = slide.Notes.RelatedParts;
        var usedIds = parts.Select(static part => part.RelationshipId).ToHashSet(StringComparer.Ordinal);
        var written = RelatedIds(parts, slides);
        var links = NotesLinks(slide.Notes);
        AssignLinks([], links, slides, written, () => NextWrittenId(usedIds, written));
        if (NotesWriter.Write(slide.Notes, written) is not { } notes)
            return false;

        var uri = names.Next("/ppt/notesSlides/notesSlide");
        _ = package.AddOrReplacePart(uri, PmlNames.ContentTypeNotesSlide, notes.ToUtf8Bytes());
        contentTypes.Register(uri, PmlNames.ContentTypeNotesSlide);
        package.AddRelationship(slide.PartUri, relationshipId, PmlNames.RelTypeNotesSlide, OpcPackage.GetRelativeUri(slide.PartUri, uri));
        package.AddRelationship(uri, NextRelId(usedIds), PmlNames.RelTypeSlide, OpcPackage.GetRelativeUri(uri, slide.PartUri));
        if (package.Parts.FirstOrDefault(static part => part.ContentType == PmlNames.ContentTypeNotesMaster) is { } master)
            package.AddRelationship(uri, NextRelId(usedIds), PmlNames.RelTypeNotesMaster, OpcPackage.GetRelativeUri(uri, master.Uri));

        WriteLinks(package, slides, uri, [], links);
        WriteRelatedParts(package, contentTypes, uri, parts, slides, names);
        return true;
    }

    // Writes the comments of a slide when they were edited. A comment that was not removed keeps what the model does not know.
    private static bool UpdateComments(OpcPackage package, Slide slide, CommentAuthorCollection authors, PartNames names)
    {
        if (package.TryGetPart(slide.PartUri) is not { } slidePart)
            return false;

        var part = slidePart.FindRelationship(PmlNames.RelTypeComments) is { } relationship
            ? package.TryGetPart(slidePart.ResolveUri(relationship.TargetUri))
            : null;
        var root = part == null ? null : OoXmlHelper.ParseXml(part.Data).Root;
        var loaded = new Slide();
        if (root != null)
            CommentParser.Parse(root, loaded, authors);
        if (loaded.GetComments().Select(Content).SequenceEqual(slide.GetComments().Select(Content)))
            return false;

        var written = CommentWriter.Write(slide.GetComments()).Root!;
        if (part == null)
        {
            var uri = names.Next("/ppt/comments/comment");
            _ = package.AddOrReplacePart(uri, PmlNames.ContentTypeComments, written.ToPartBytes());
            package.AddRelationship(
                slide.PartUri,
                package.NextFreeRelId(slide.PartUri, RelationshipNames.IdPrefix),
                PmlNames.RelTypeComments,
                OpcPackage.GetRelativeUri(slide.PartUri, uri)
            );
            return true;
        }

        var old = root!.Elements().ToLookup(Key);
        root.ReplaceNodes(
            written.Elements().Select(now =>
                {
                    if (old[Key(now)].FirstOrDefault() is not { } source)
                        return now;

                    var comment = new XElement(source);
                    foreach (var element in now.Elements())
                        comment.Element(element.Name)?.ReplaceWith(element);
                    return comment;
                }
            ).ToList()
        );
        part.Data = root.ToPartBytes();
        return true;

        static (uint, uint, string, long, long) Content(Comment comment) =>
            (comment.Author.Id, comment.Index, comment.Text, comment.Position.X.Value, comment.Position.Y.Value);

        static (string?, string?) Key(XElement comment) => ((string?)comment.Attribute("authorId"), (string?)comment.Attribute("idx"));
    }

    // Adds new comment authors and updates the others, which keep what the model does not know.
    private static bool UpdateCommentAuthors(OpcPackage package, OpcPart presentation, CommentAuthorCollection authors)
    {
        if (authors.Count == 0)
            return false;

        var written = CommentAuthorWriter.Write(authors).Root!;
        var part = presentation.FindRelationship(PmlNames.RelTypeCommentAuthors) is { } relationship
            ? package.TryGetPart(presentation.ResolveUri(relationship.TargetUri))
            : null;
        if (part == null)
        {
            _ = package.AddOrReplacePart(CommentAuthorsPartUri, PmlNames.ContentTypeCommentAuthors, written.ToPartBytes());
            package.AddRelationship(
                presentation.Uri,
                package.NextFreeRelId(presentation.Uri, RelationshipNames.IdPrefix),
                PmlNames.RelTypeCommentAuthors,
                OpcPackage.GetRelativeUri(presentation.Uri, CommentAuthorsPartUri)
            );
            return true;
        }

        var root = OoXmlHelper.ParseXml(part.Data).Root!;
        var before = new XElement(root);
        foreach (var now in written.Elements())
        {
            if (root.Elements().FirstOrDefault(e => (string?)e.Attribute(PmlNames.AttributeId) == (string?)now.Attribute(PmlNames.AttributeId)) is not { } author)
            {
                root.Add(now);
                continue;
            }

            foreach (var name in (ReadOnlySpan<string>)["name", "initials", "lastIdx"])
                author.SetAttributeValue(name, (string?)now.Attribute(name));
        }

        if (XNode.DeepEquals(before, root))
            return false;

        part.Data = root.ToPartBytes();
        return true;
    }

    private static OpcPart? FindPresentation(OpcPackage package) =>
        package.PackageRelationships.FirstOrDefault(static r => r.RelationshipType == PmlNames.RelTypePresentation) is { } relationship
            ? package.TryGetPart(relationship.TargetUri)
            : null;

    // Returns false when the masters are the same as in the package, which the caller then opens again.
    private static bool ReplaceMasters(OpcPackage package, SlideCollection slides, MasterSlideCollection masters)
    {
        var presentation = FindPresentation(package)!;
        var before = MasterParts(package, presentation);
        var reachable = ReachableParts(package);
        foreach (var part in before)
            package.RemovePart(part.Uri);

        // What only the old masters used is written again with the new ones.
        reachable.ExceptWith(ReachableParts(package));
        foreach (var uri in reachable)
            package.RemovePart(uri);

        var names = ReserveNames(package, slides, masters);
        StoreImages(
            package,
            masters.SelectMany(static m =>
                ShapeTextWalker.EnumerateImages(m.Background, m.Shapes)
                    .Concat(m.Layouts.SelectMany(static l => ShapeTextWalker.EnumerateImages(l.Background, l.Shapes)))
            ),
            names
        );
        WriteMasters(package, masters, slides, new ContentTypeMap(), names);

        var others = presentation.Relationships.Where(static r => r.RelationshipType != PmlNames.RelTypeSlideMaster).ToList();
        var usedIds = others.Select(static r => r.Id).ToHashSet(StringComparer.Ordinal);
        presentation.ClearRelationships();
        foreach (var relationship in others)
            presentation.AddRelationship(relationship);
        foreach (var master in masters)
        {
            if (string.IsNullOrEmpty(master.RelationshipId) || !usedIds.Add(master.RelationshipId))
                master.RelationshipId = NextRelId(usedIds);
            package.AddRelationship(
                presentation.Uri,
                master.RelationshipId,
                PmlNames.RelTypeSlideMaster,
                OpcPackage.GetRelativeUri(presentation.Uri, master.PartUri)
            );
        }

        var after = MasterParts(package, presentation);
        if (before.Count == after.Count && before.Zip(after).All(static pair => XNode.DeepEquals(Content(pair.First), Content(pair.Second))))
            return false;

        var root = OoXmlHelper.ParseXml(presentation.Data).Root!;
        root.Element(PmlNames.SlideMasterIdList)?.Remove();
        root.AddFirst(WriteMasterIds(masters));
        presentation.Data = root.ToPartBytes();
        return true;

        static XElement Content(OpcPart part)
        {
            var content = OoXmlHelper.ParseDrawingXml(part.Data).Root!;
            content.Element(PmlNames.SlideLayoutIdList)?.Remove(); // the ids in it are given on every save
            return content;
        }
    }

    // The masters of a presentation, each followed by its theme and its layouts.
    private static List<OpcPart> MasterParts(OpcPackage package, OpcPart presentation)
    {
        return [.. Targets(presentation, PmlNames.RelTypeSlideMaster).SelectMany(master =>
            Targets(master, PmlNames.RelTypeSlideLayout).Prepend(master).Concat(Targets(master, PmlNames.RelTypeTheme))
        ).DistinctBy(static part => part.Uri)];

        IEnumerable<OpcPart> Targets(OpcPart part, string type) =>
            part.FindRelationships(type).Select(r => package.TryGetPart(part.ResolveUri(r.TargetUri))).OfType<OpcPart>();
    }

    private static HashSet<string> ReachableParts(OpcPackage package)
    {
        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var pending = new Stack<OpcPart?>(package.PackageRelationships.Select(r => package.TryGetPart(r.TargetUri)));
        while (pending.TryPop(out var part))
        {
            if (part == null || !found.Add(part.Uri))
                continue;
            foreach (var relationship in part.Relationships.Where(static r => !r.IsExternal))
                pending.Push(package.TryGetPart(part.ResolveUri(relationship.TargetUri)));
        }

        return found;
    }

    private static PartNames ReserveNames(OpcPackage package, SlideCollection slides, MasterSlideCollection masters)
    {
        var names = ReserveLoadedNames(slides, masters);
        foreach (var part in package.Parts)
        {
            if (part.ContentType.StartsWith("image/", StringComparison.Ordinal))
                names.ReserveImage(part.Uri, part.Data);
            else if (part.ContentType.StartsWith("audio/", StringComparison.Ordinal) || part.ContentType.StartsWith("video/", StringComparison.Ordinal))
                names.ReserveMedia(part.Uri, part.Data);
            else
                names.Reserve(part.Uri);
        }

        return names;
    }

    // Puts the images into the package, unless it already has them.
    private static void StoreImages(OpcPackage package, IEnumerable<EmbeddedImage> images, PartNames names)
    {
        foreach (var image in images.Distinct())
        {
            image.PartUri = names.UniqueImage(
                image.PartUri.Length > 0 ? image.PartUri : $"/ppt/media/image1{ExtensionForContentType(image.ContentType)}",
                image.Data
            );
            if (package.TryGetPart(image.PartUri) == null)
                _ = package.AddOrReplacePart(image.PartUri, image.ContentType, image.Data.ToArray());
        }
    }

    private static bool RelinkLayouts(OpcPackage package, IEnumerable<Slide> slides)
    {
        var isEdited = false;
        foreach (var slide in slides)
        {
            var part = package.TryGetPart(slide.PartUri);
            var old = part?.FindRelationship(PmlNames.RelTypeSlideLayout);
            if (old == null
                || part!.ResolveUri(old.TargetUri).Equals(slide.Layout.PartUri, StringComparison.OrdinalIgnoreCase)
                || package.TryGetPart(slide.Layout.PartUri) == null)
                continue;

            var others = part.Relationships.Where(r => r != old).ToList();
            part.ClearRelationships();
            package.AddRelationship(part.Uri, old.Id, old.RelationshipType, OpcPackage.GetRelativeUri(part.Uri, slide.Layout.PartUri));
            foreach (var relationship in others)
                part.AddRelationship(relationship);
            isEdited = true;
        }

        return isEdited;
    }

    private static void AddSlides(OpcPackage package, SlideCollection slides, HashSet<Slide> added, PartNames names)
    {
        if (added.Count == 0)
            return;

        var presentation = FindPresentation(package)!;
        var usedIds = presentation.Relationships.Select(static r => r.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var slide in slides.Where(added.Contains))
        {
            if (slide.RelationshipId.Length == 0 || !usedIds.Add(slide.RelationshipId))
                slide.RelationshipId = NextRelId(usedIds);
        }

        StoreImages(package, added.SelectMany(static slide => ShapeTextWalker.EnumerateImages(slide.Background, slide.Shapes)), names);
        foreach (var slide in slides.Where(added.Contains))
        {
            WriteSlide(package, slide, slides, new ContentTypeMap(), names);
            package.AddRelationship(presentation.Uri, slide.RelationshipId, PmlNames.RelTypeSlide, OpcPackage.GetRelativeUri(presentation.Uri, slide.PartUri));
        }

        var root = OoXmlHelper.ParseXml(presentation.Data).Root!;
        var list = root.Element(PmlNames.SlideIdList)!;
        var loaded = list.Elements().ToLookup(static e => (string?)e.Attribute(PmlNames.AttributeId));
        list.ReplaceNodes(slides.Select(slide => added.Contains(slide) ? WriteSlideId(slide) : loaded[$"{slide.SlideId}"].FirstOrDefault()));
        presentation.Data = root.ToPartBytes();
    }

    private static XElement WriteMasterIds(MasterSlideCollection masters) =>
        new(
            PmlNames.SlideMasterIdList,
            masters.Select(static master => new XElement(
                    PmlNames.SlideMasterId,
                    new XAttribute(PmlNames.AttributeId, master.MasterId),
                    new XAttribute(PmlNames.RelationshipId, master.RelationshipId)
                )
            )
        );

    private static XElement WriteSlideId(Slide slide) =>
        new(PmlNames.SlideId, new XAttribute(PmlNames.AttributeId, slide.SlideId), new XAttribute(PmlNames.RelationshipId, slide.RelationshipId));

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
        foreach (var uri in slides.RemovedPartUris)
            names.Reserve(uri);

        foreach (var shape in ShapeTextWalker.EnumerateAllShapes(
                     slides.SelectMany(static s => s.Shapes)
                         .Concat(masters.SelectMany(static m => m.Shapes.Concat(m.Layouts.SelectMany(static l => l.Shapes))))
                 ))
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
            .Concat(ShapeTextWalker.EnumerateShapeLinks(shapes).Select(static link => link.RelationshipId))
            .Concat(ShapeTextWalker.EnumerateRunHyperlinks(shapes).Select(static link => link.RelationshipId))
            .ToHashSet(StringComparer.Ordinal);

    /// <summary>
    ///     Gives the images of a part their relationship ids; each part has its own. An image among the
    ///     <paramref name="related" /> parts has its loaded id; the others get new ones and are returned.
    /// </summary>
    internal static List<EmbeddedImage> AssignImageIds(
        SlideBackground background,
        ShapeCollection shapes,
        List<RelatedPart> related,
        Func<string> nextId
    )
    {
        var added = new List<EmbeddedImage>();
        foreach (var image in ShapeTextWalker.EnumerateImages(background, shapes).Where(static image => image.PartUri.Length > 0).Distinct())
        {
            var loaded = related.Find(part => part.RelationshipType == PmlNames.RelTypeImage && part.Data.AsSpan().SequenceEqual(image.Data.Span));
            image.RelationshipId = loaded?.RelationshipId ?? nextId();
            if (loaded == null)
                added.Add(image);
        }

        return added;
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
            names.ReserveImage(uri, image.Data);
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
            var images = AssignImageIds(master.Background, master.Shapes, master.RelatedParts, NextId);
            AssignRelationships(shapes, names, slides, written, NextId);
            var masterXml = MasterWriter.Write(master, written);
            SlideWriter.RemoveLostLinks(masterXml);
            _ = package.AddOrReplacePart(master.PartUri, PmlNames.ContentTypeSlideMaster, new XDocument(masterXml).ToUtf8Bytes());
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
            WriteRelatedParts(package, contentTypes, master.PartUri, WithoutReplacedImages(master.RelatedParts, masterXml), slides, names);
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
            var images = AssignImageIds(layout.Background, layout.Shapes, layout.RelatedParts, NextId);
            AssignRelationships(shapes, names, slides, written, NextId);
            var layoutXml = LayoutWriter.Write(layout, written);
            SlideWriter.RemoveLostLinks(layoutXml);
            _ = package.AddOrReplacePart(layout.PartUri, PmlNames.ContentTypeSlideLayout, new XDocument(layoutXml).ToUtf8Bytes());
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
            WriteRelatedParts(package, contentTypes, layout.PartUri, WithoutReplacedImages(layout.RelatedParts, layoutXml), slides, names);
            continue;

            string NextId() => NextWrittenId(usedIds, written);
        }
    }

    // ── Slides ────────────────────────────────────────────────────────────────

    private static void WriteSlide(
        OpcPackage package,
        Slide slide,
        SlideCollection slides,
        ContentTypeMap contentTypes,
        PartNames names
    )
    {
        var slideUri = slide.PartUri;
        var shapes = ShapeTextWalker.EnumerateAllShapes(slide.Shapes).ToList();

        // Pre-assign all relationship IDs before generating the slide XML,
        // so that shape writers can embed the correct rId values.
        // Charts and SmartArt keep the IDs they were loaded with, because their preserved XML refers to them.
        // So does content the model does not know.
        var usedIds = new HashSet<string>(
            [
                .. slide.RelatedParts.Select(static part => part.RelationshipId),
                .. shapes.OfType<ChartShape>().Select(static c => c.RelationshipId),
                .. shapes.OfType<SmartArtShape>()
                    .SelectMany(static s => new[]
                        {
                            s.DataRelationshipId, s.LayoutRelationshipId, s.QuickStyleRelationshipId, s.ColorsRelationshipId, s.DrawingRelationshipId
                        }
                    )
            ],
            StringComparer.Ordinal
        );
        var rId = 1;
        var layoutId = NextId();
        // An image can be on several slides, so its ID is only valid for the slide that is written now.
        var images = AssignImageIds(slide.Background, slide.Shapes, slide.RelatedParts, NextId);

        AssignRelationships(shapes, names, slides, new HashSet<string>(), NextId);

        // Write slide XML (all relationship IDs now set)
        contentTypes.Register(slideUri, PmlNames.ContentTypeSlide);
        var slideXml = SlideWriter.Write(slide, RelatedIds(slide.RelatedParts, slides));
        SlideWriter.RemoveLostLinks(slideXml);
        _ = package.AddOrReplacePart(
            slideUri,
            PmlNames.ContentTypeSlide,
            new XDocument(slideXml).ToUtf8Bytes()
        );

        // Slide relationships
        package.AddRelationship(
            slideUri,
            layoutId,
            PmlNames.RelTypeSlideLayout,
            OpcPackage.GetRelativeUri(slideUri, slide.Layout.PartUri)
        );

        WriteImageRelationships(package, slideUri, images);

        WriteShapeRelationships(package, contentTypes, slides, slideUri, shapes, names);
        WriteRelatedParts(package, contentTypes, slideUri, slide.RelatedParts, slides, names);

        // Notes (M7). A loaded notes page is kept also without text, for what else is on it.
        if (slide.HasNotes && (slide.Notes.RawElement != null || !string.IsNullOrEmpty(slide.Notes.NotesText)))
            _ = AddNotes(package, slide, slides, contentTypes, names, NextId());

        // Comments (M7)
        // ReSharper disable once InvertIf
        if (slide.HasComments)
        {
            var comments = slide.GetComments();
            var commentsUri = names.Next("/ppt/comments/comment");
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

        return;

        string NextId()
        {
            string id;
            do
                id = $"rId{rId++}";
            while (!usedIds.Add(id));
            return id;
        }
    }

    // ── Relationships of shapes ───────────────────────────────────────────────

    // Gives charts, SmartArt and links the relationship ids that the shape writers then embed.
    // The shapes include those in groups.
    private static void AssignRelationships(IReadOnlyCollection<Shape> shapes, PartNames names, SlideCollection slides, IReadOnlySet<string> loadedIds, Func<string> nextId)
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

        AssignLinks(ShapeLinks(shapes), RunLinks(shapes), slides, loadedIds, nextId);
    }

    // Shapes and runs can share a link, which has one relationship then.
    private static IEnumerable<HyperlinkAction> ShapeLinks(IEnumerable<Shape> shapes) => ShapeTextWalker.EnumerateShapeLinks(shapes).Distinct();

    private static IEnumerable<RunHyperlink> RunLinks(IEnumerable<Shape> shapes) => ShapeTextWalker.EnumerateRunHyperlinks(shapes).Distinct();

    // Gives every link the id of its relationship. A link whose target is gone or never existed is not written.
    // Masters, layouts and notes have unresolved links: loaded ones that hold only their id, which is written while the
    // loaded XML has that relationship. A new id of an earlier save, whose target was cleared since, is not one of them.
    private static void AssignLinks(
        IEnumerable<HyperlinkAction> actions,
        IEnumerable<RunHyperlink> links,
        SlideCollection slides,
        IReadOnlySet<string> loadedIds,
        Func<string> nextId
    )
    {
        foreach (var action in actions)
            action.RelationshipId = IdFor(action.RelationshipId, action.Url, action.TargetSlideNumber);
        foreach (var link in links)
            link.RelationshipId = IdFor(link.RelationshipId, link.Url, link.TargetSlideNumber);

        string IdFor(string id, string? url, int? number)
        {
            if (!string.IsNullOrEmpty(url) || (number >= 1 && number <= slides.Count))
                return nextId();

            // An action such as "next slide" has no relationship.
            return number == null && (id.Length == 0 || loadedIds.Contains(id)) ? id : SlideWriter.LostLinkId;
        }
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
            WriteChart(package, contentTypes, slides, ownerUri, chartShape, names);

        // SmartArt diagrams (M-F): write the referenced diagram parts using the
        // relationship IDs/URIs preserved from load, so the graphic frame's <dgm:relIds>
        // (emitted verbatim from RawElement) continue to resolve.
        foreach (var smartArt in shapes.OfType<SmartArtShape>())
            WriteSmartArtParts(package, contentTypes, ownerUri, smartArt);

        WriteLinks(package, slides, ownerUri, ShapeLinks(shapes), RunLinks(shapes));
    }

    // External URLs become External relationships; slide jumps target the part of the slide (M-G).
    private static void WriteLinks(OpcPackage package, SlideCollection slides, string ownerUri, IEnumerable<HyperlinkAction> actions, IEnumerable<RunHyperlink> links)
    {
        foreach (var action in actions)
            WriteHyperlinkRelationship(package, slides, ownerUri, action.RelationshipId, action.Url, action.TargetSlideNumber);
        foreach (var link in links)
            WriteHyperlinkRelationship(package, slides, ownerUri, link.RelationshipId, link.Url, link.TargetSlideNumber);
    }

    private static void WriteChart(
        OpcPackage package,
        ContentTypeMap contentTypes,
        SlideCollection slides,
        string ownerUri,
        ChartShape chartShape,
        PartNames names
    )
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

    // The loaded charts and SmartArt of a master or layout are written with its related parts.
    private static List<Shape> WithoutLoadedFrames(IEnumerable<Shape> shapes) =>
        [.. ShapeTextWalker.EnumerateAllShapes(shapes).Where(static shape => shape is not (ChartShape or SmartArtShape) || shape.RawElement == null)];

    // ── Hyperlinks (M-G) ─────────────────────────────────────────────────────────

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

    // ── Related parts (chart workbooks, pictures of masters, layouts and themes) ─

    // The ids under which the related parts of a preserved part are written.
    private static HashSet<string> RelatedIds(List<RelatedPart> parts, SlideCollection slides) =>
        parts.Where(part => IsWritten(part, slides)).Select(static part => part.RelationshipId).ToHashSet(StringComparer.Ordinal);

    // The picture that a shape had before it got another one, or was removed, is not saved.
    private static IEnumerable<RelatedPart> WithoutReplacedImages(List<RelatedPart> parts, XElement xml)
    {
        var used = xml.Descendants().Attributes().Where(static a => a.Name.Namespace == PmlNames.Relationships).Select(static a => a.Value).ToHashSet(StringComparer.Ordinal);
        return parts.Where(part => part.RelationshipType != PmlNames.RelTypeImage || used.Contains(part.RelationshipId));
    }

    // A slide that the part links to may have been removed.
    private static bool IsWritten(RelatedPart part, SlideCollection slides) =>
        part.TargetSlide is { } target
            ? slides.Contains(target)
            : !part.IsForeign && (part.IsExternal || part.Data != null || slides.Any(slide => slide.PartUri.Equals(part.Target, StringComparison.OrdinalIgnoreCase)));

    /// <summary>
    ///     Writes the parts that <paramref name="ownerUri" /> refers to and its relationships, under their loaded
    ///     ids, so the ids in its preserved XML resolve. A part gets a new name when its own is taken, as for a clone.
    /// </summary>
    private static void WriteRelatedParts(
        OpcPackage package,
        ContentTypeMap contentTypes,
        string ownerUri,
        IEnumerable<RelatedPart> parts,
        SlideCollection slides,
        PartNames names
    )
    {
        // Two relationships of one part can lead to the same part, which is written once.
        var written = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in parts.Where(part => IsWritten(part, slides)))
        {
            var target = part.TargetSlide?.PartUri ?? part.Target;
            if (part.Data != null && !written.TryGetValue(part.Target, out target!))
            {
                target = part.RelationshipType switch
                {
                    PmlNames.RelTypeImage => names.UniqueImage(part.Target, part.Data),
                    PmlNames.RelTypeAudio or PmlNames.RelTypeVideo or PmlNames.RelTypeMedia => names.UniqueMedia(part.Target, part.Data),
                    _ => names.Unique(part.Target)
                };
                written[part.Target] = target;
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
        var drawingBytes = shape.DrawingPartData;
        if (shape.DiagramDataDocument?.Root != null)
        {
            // The loaded documents stay as they are, so that every save writes the same.
            var data = new XDocument(shape.DiagramDataDocument);
            var drawing = drawingBytes == null ? null : OoXmlHelper.ParseXml(drawingBytes);
            if (SmartArtParser.ApplyTextEdits(data.Root!, shape.Nodes, drawing?.Root))
                drawingBytes = drawing?.ToUtf8Bytes();
            dataBytes = data.ToUtf8Bytes();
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
            drawingBytes,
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

        var relIds = shape.RawElement.Descendants(DmlNames.DiagramRelIds).FirstOrDefault()
                     ?? shape.RawElement.Descendants().FirstOrDefault(static e => e.Name.LocalName == "relIds");
        if (relIds is not null)
        {
            SetAttributeIfPresent(relIds, RelationshipNames.DiagramData, shape.DataRelationshipId);
            SetAttributeIfPresent(relIds, RelationshipNames.DiagramLayout, shape.LayoutRelationshipId);
            SetAttributeIfPresent(relIds, RelationshipNames.DiagramQuickStyle, shape.QuickStyleRelationshipId);
            SetAttributeIfPresent(relIds, RelationshipNames.DiagramColors, shape.ColorsRelationshipId);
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
        bool hasPresProps,
        bool hasMacros,
        string? notesMasterUri,
        string? handoutMasterUri,
        PreservedContent? preserved,
        PartNames names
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
        pres.Add(WriteMasterIds(masters));

        var otherParts = preserved?.PresentationParts ?? [];
        var usedIds = masters.Select(static m => m.RelationshipId)
            .Concat(slides.Select(static s => s.RelationshipId))
            .Concat(otherParts.Select(static part => part.RelationshipId))
            .ToHashSet(StringComparer.Ordinal);
        var notesMasterId = NextRelId(usedIds);
        var handoutMasterId = NextRelId(usedIds);
        if (notesMasterUri != null)
            pres.Add(new XElement(pml + "notesMasterIdLst", new XElement(pml + "notesMasterId", new XAttribute(PmlNames.RelationshipId, notesMasterId))));
        if (handoutMasterUri != null)
            pres.Add(new XElement(pml + "handoutMasterIdLst", new XElement(pml + "handoutMasterId", new XAttribute(PmlNames.RelationshipId, handoutMasterId))));

        // Slide IDs
        pres.Add(new XElement(PmlNames.SlideIdList, slides.Select(WriteSlideId)));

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

        if (preserved?.CustomShows is { } customShows)
            pres.Add(WriteCustomShows(customShows, slides));

        // Write-protection (M8)
        if (protection?.IsWriteProtected == true)
            pres.Add(new XElement(protection.Verifier!));

        // Sections extension (M7 — PowerPoint 2010+)
        if (sections is { Count: > 0 })
            pres.Add(new XElement(PmlNames.Extended, WriteSections(sections, slides)));

        if (preserved?.Presentation is { } loaded)
            KeepLoaded(pres, loaded);

        // A presentation that carries a VBA project must use the macro-enabled content type.
        var presContentType = hasMacros
            ? PmlNames.ContentTypePresentationMacroEnabled
            : PmlNames.ContentTypePresentation;
        _ = package.AddOrReplacePart(PresentationPartUri, presContentType, pres.ToPartBytes());
        contentTypes.Register(PresentationPartUri, presContentType);

        // Presentation relationships. The loaded ones go first: new ids must not take theirs.
        WriteRelatedParts(package, contentTypes, PresentationPartUri, otherParts, slides, names);
        if (notesMasterUri != null)
        {
            package.AddRelationship(
                PresentationPartUri,
                notesMasterId,
                PmlNames.RelTypeNotesMaster,
                OpcPackage.GetRelativeUri(PresentationPartUri, notesMasterUri)
            );
        }

        if (handoutMasterUri != null)
        {
            package.AddRelationship(
                PresentationPartUri,
                handoutMasterId,
                PmlNames.RelTypeHandoutMaster,
                OpcPackage.GetRelativeUri(PresentationPartUri, handoutMasterUri)
            );
        }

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
                package.NextFreeRelId(PresentationPartUri, RelationshipNames.IdPrefix),
                PmlNames.RelTypeCommentAuthors,
                OpcPackage.GetRelativeUri(PresentationPartUri, CommentAuthorsPartUri)
            );
        }

        // Presentation-properties relationship (M-G slide-show settings)
        if (hasPresProps && package.TryGetPart(PresPropsPartUri) != null)
        {
            package.AddRelationship(
                PresentationPartUri,
                package.NextFreeRelId(PresentationPartUri, RelationshipNames.IdPrefix),
                PmlNames.RelTypePresProps,
                OpcPackage.GetRelativeUri(PresentationPartUri, PresPropsPartUri)
            );
        }
    }

    // The children of p:presentation, in the order of the schema.
    private static readonly string[] PresentationChildren =
    [
        "sldMasterIdLst", "notesMasterIdLst", "handoutMasterIdLst", "sldIdLst", "sldSz", "notesSz", "smartTags", "embeddedFontLst", "custShowLst",
        "photoAlbum", "custDataLst", "kinsoku", "defaultTextStyle", "modifyVerifier", "extLst"
    ];

    // Adds to the written p:presentation what the loaded one has and the model does not: attributes, the default text
    // style, embedded fonts, extensions and so on.
    private static void KeepLoaded(XElement written, XElement loaded)
    {
        var pml = PmlNames.Pml;
        // The conformance class would claim Strict markup, which is not what is written.
        written.Add(loaded.Attributes().Where(a => a.Name != "conformance" && written.Attribute(a.Name) == null).ToList());

        var size = written.Element(PmlNames.SlideSize)!;
        if (loaded.Element(PmlNames.SlideSize) is { } loadedSize
            && (string?)loadedSize.Attribute(PmlNames.AttributeWidth) == (string?)size.Attribute(PmlNames.AttributeWidth)
            && (string?)loadedSize.Attribute(PmlNames.AttributeHeight) == (string?)size.Attribute(PmlNames.AttributeHeight))
            size.ReplaceWith(loadedSize);
        if (loaded.Element(PmlNames.NotesSize) is { } notesSize)
            written.Element(PmlNames.NotesSize)!.ReplaceWith(notesSize);

        // The writer has these, or has left them out on purpose.
        string[] own = ["sldMasterIdLst", "notesMasterIdLst", "handoutMasterIdLst", "sldIdLst", "sldSz", "notesSz", "custShowLst", "modifyVerifier", "extLst"];
        written.Add(loaded.Elements().Where(e => e.Name.Namespace != pml || !own.Contains(e.Name.LocalName)).ToList());

        var extensions = loaded.Element(PmlNames.Extended)?.Elements()
            .Where(static e => !SectionParser.SectionExtUri.Equals((string?)e.Attribute(DmlNames.AttributeUri), StringComparison.OrdinalIgnoreCase))
            .ToList() ?? [];
        if (extensions.Count > 0)
        {
            if (written.Element(PmlNames.Extended) is { } list)
                list.Add(extensions);
            else
                written.Add(new XElement(PmlNames.Extended, extensions));
        }

        written.ReplaceNodes(
            written.Elements()
                .OrderBy(e => Array.IndexOf(PresentationChildren, e.Name.Namespace == pml ? e.Name.LocalName : "modifyVerifier"))
                .ToList()
        );
    }

    // The parts and links of the package itself, under new ids, as nothing refers to those.
    private static void WritePackageParts(OpcPackage package, ContentTypeMap contentTypes, List<RelatedPart> parts, SlideCollection slides, PartNames names)
    {
        for (var i = 0; i < parts.Count; i++)
        {
            var part = parts[i];
            var uri = names.Unique(part.Target);
            _ = package.AddOrReplacePart(uri, part.ContentType, part.Data!);
            contentTypes.Register(uri, part.ContentType);
            WriteRelatedParts(package, contentTypes, uri, part.RelatedParts, slides, names);
            package.AddPackageRelationship($"rIdKept{i + 1}", part.RelationshipType, uri.TrimStart('/'));
        }
    }

    // Writes a loaded part with what it refers to and returns its name.
    private static string WriteLoadedPart(OpcPackage package, ContentTypeMap contentTypes, RelatedPart part, SlideCollection slides, PartNames names)
    {
        var uri = names.Unique(part.Target);
        _ = package.AddOrReplacePart(uri, part.ContentType, part.Data!);
        contentTypes.Register(uri, part.ContentType);
        WriteRelatedParts(package, contentTypes, uri, part.RelatedParts, slides, names);
        return uri;
    }

    // The loaded custom shows, without the slides that were removed.
    private static XElement WriteCustomShows(XElement customShows, SlideCollection slides)
    {
        var ids = slides.DistinctBy(static slide => slide.SlideId).ToDictionary(static slide => $"{slide.SlideId}", static slide => slide.RelationshipId, StringComparer.Ordinal);
        var copy = new XElement(customShows);
        foreach (var entry in copy.Descendants(PmlNames.Slide).ToList())
        {
            if (ids.TryGetValue((string)entry.Attribute(PmlNames.RelationshipId)!, out var relationshipId))
                entry.SetAttributeValue(PmlNames.RelationshipId, relationshipId);
            else
                entry.Remove();
        }

        return copy;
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
        foreach (var anchor in preserved.AnchorRelationships)
        {
            if (anchor.SourceUri is null)
            {
                // presentation.xml → VBA project (or similar).
                package.AddRelationship(
                    PresentationPartUri,
                    package.NextFreeRelId(PresentationPartUri, RelationshipNames.IdPrefix),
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
    // Returns false when there was nothing to add.
    private static bool WriteImportedTableStyles(OpcPackage package, OpcPart presentation, SlideCollection slides)
    {
        var definitions = slides.SelectMany(static s => ShapeTextWalker.EnumerateAllShapes(s.Shapes))
            .OfType<TableShape>()
            .Select(static t => t.StyleDefinition)
            .OfType<XElement>()
            .ToList();
        if (definitions.Count == 0)
            return false;

        var existing = presentation.FindRelationship(PmlNames.RelTypeTableStyles) is { } relationship
            ? package.TryGetPart(presentation.ResolveUri(relationship.TargetUri))
            : null;
        var root = existing != null
            ? OoXmlHelper.ParseXml(existing.Data).Root!
            : new XElement(
                DmlNames.Dml + "tblStyleLst",
                new XAttribute(XNamespace.Xmlns + "a", DmlNames.Dml.NamespaceName),
                new XAttribute("def", "{5C22544A-7EE6-4342-B048-85BDC9FD1C3A}")
            );

        var known = root.Elements(DmlNames.TableStyle).Select(static s => (string?)s.Attribute("styleId")).ToHashSet();
        var missing = definitions.Where(d => known.Add((string?)d.Attribute("styleId"))).ToList();
        if (missing.Count == 0)
            return false;

        root.Add(missing);
        if (existing != null)
        {
            existing.Data = root.ToPartBytes();
            return true;
        }

        const string uri = "/ppt/tableStyles.xml";
        _ = package.AddOrReplacePart(uri, PmlNames.ContentTypeTableStyles, root.ToPartBytes());
        package.AddRelationship(
            presentation.Uri,
            package.NextFreeRelId(presentation.Uri, RelationshipNames.IdPrefix),
            PmlNames.RelTypeTableStyles,
            OpcPackage.GetRelativeUri(presentation.Uri, uri)
        );
        return true;
    }

    private static void WritePresProps(
        OpcPackage package,
        SlideShowSettings? show,
        ContentTypeMap contentTypes,
        XElement? shownCustomShow,
        bool isReadOnlyRecommended
    )
    {
        XElement? showPr = null;
        if (show?.HasAnySetting == true || shownCustomShow != null)
        {
            showPr = WriteShowProperties(show ?? new SlideShowSettings());
            // A range of slides replaces the custom show.
            if (shownCustomShow != null && showPr.Element(PmlNames.SlideRange) == null)
                TextWriter.Insert(showPr, new XElement(shownCustomShow), ShowSlots);
        }

        var presentationPr = new XElement(
            PmlNames.Pml + "presentationPr",
            new XAttribute(XNamespace.Xmlns + "p", PmlNames.Pml.NamespaceName),
            new XAttribute(XNamespace.Xmlns + "a", DmlNames.Dml.NamespaceName),
            new XAttribute(XNamespace.Xmlns + "r", PmlNames.Relationships.NamespaceName),
            showPr
        );
        if (isReadOnlyRecommended)
            SetReadOnlyRecommended(presentationPr, true);

        _ = package.AddOrReplacePart(PresPropsPartUri, PmlNames.ContentTypePresProps, presentationPr.ToPartBytes());
        contentTypes.Register(PresPropsPartUri, PmlNames.ContentTypePresProps);
    }

    private static XElement WriteShowProperties(SlideShowSettings show)
    {
        var pml = PmlNames.Pml;

        var showPr = new XElement(PmlNames.ShowProperties);

        // Show type is a child element choice: present / browse / kiosk.
        showPr.Add(
            show.ShowType switch
            {
                SlideShowType.Browsed => new XElement(PmlNames.BrowseShow),
                SlideShowType.Kiosk => new XElement(PmlNames.KioskShow),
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
                    PmlNames.SlideRange,
                    new XAttribute("st", start),
                    new XAttribute("end", end)
                )
            );
        }

        if (!string.IsNullOrEmpty(show.PenColorHex))
        {
            showPr.Add(
                new XElement(
                    PmlNames.PenColor,
                    new XElement(DmlNames.SrgbColor, new XAttribute(DmlNames.AttributeValue, show.PenColorHex))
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

        return showPr;
    }

    private static void SetReadOnlyRecommended(XElement presentationPr, bool value)
    {
        var p1710 = XNamespace.Get("http://schemas.microsoft.com/office/powerpoint/2017/10/main");
        var extensions = presentationPr.Element(PmlNames.Extended);
        if (extensions == null)
        {
            extensions = new XElement(PmlNames.Extended);
            presentationPr.Add(extensions);
        }

        extensions.Elements()
            .Where(static e => PresentationParser.ReadOnlyExtensionUri.Equals((string?)e.Attribute(DmlNames.AttributeUri), StringComparison.OrdinalIgnoreCase))
            .ToList()
            .Remove();
        if (value)
        {
            extensions.Add(
                new XElement(
                    PmlNames.Extension,
                    new XAttribute(DmlNames.AttributeUri, PresentationParser.ReadOnlyExtensionUri),
                    new XElement(p1710 + "readonlyRecommended", new XAttribute(DmlNames.AttributeValue, "1"))
                )
            );
        }

        if (!extensions.HasElements)
            extensions.Remove();
    }

    // The extension that holds the sections. When slides are given, others are left out: they were removed.
    private static XElement WriteSections(SectionCollection sections, SlideCollection? slides)
    {
        var ids = slides?.Select(static slide => slide.SlideId).ToHashSet();

        var sectionLst = new XElement(PmlNames.SectionList);

        foreach (var section in sections)
        {
            var sec = new XElement(
                PmlNames.Section,
                new XAttribute(PmlNames.AttributeName, section.Name),
                new XAttribute(PmlNames.AttributeId, section.Id)
            );

            var sldIdLst = new XElement(PmlNames.SectionSlideIdList);
            foreach (var id in section.SlideIds.Where(id => ids?.Contains(id) != false))
                sldIdLst.Add(new XElement(PmlNames.SectionSlideId, new XAttribute(PmlNames.AttributeId, id)));
            sec.Add(sldIdLst);
            sectionLst.Add(sec);
        }

        return new XElement(PmlNames.Extension, new XAttribute(DmlNames.AttributeUri, SectionParser.SectionExtUri), sectionLst);
    }

    // ── Properties helpers ────────────────────────────────────────────────────

    private const string ApplicationName = "Unchained.Pptx";

    private static void WriteAppForPptx(OpcPackage package, OoXmlCoreProperties properties) =>
        PropertiesWriter.WriteApp(package, properties, ApplicationName);

    // ── Helpers ───────────────────────────────────────────────────────────────

    private static string ExtensionForContentType(string contentType) =>
        ImageExtensions.Extension(contentType);
}
