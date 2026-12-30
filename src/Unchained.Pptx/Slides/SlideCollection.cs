using System.Collections;
using System.Xml.Linq;
using Unchained.Ooxml.Media;
using Unchained.Ooxml.Text;
using Unchained.Pptx.Comments;
using Unchained.Pptx.Core.Xml;
using Unchained.Pptx.Media;
using Unchained.Pptx.Parsing;
using Unchained.Pptx.Shapes;
using Unchained.Pptx.Writing;

namespace Unchained.Pptx.Slides;

/// <summary>
///     An ordered, mutable collection of <see cref="Slide" /> objects in a presentation.
///     Provides named methods for adding, inserting, reordering, and removing slides.
/// </summary>
public sealed class SlideCollection : IReadOnlyList<Slide>
{
    private readonly List<Slide> _slides = [];

    // Maps a source master (from another presentation) to the master imported into this
    // document, so multiple slides cloned from the same source deck reuse one imported master.
    private readonly Dictionary<MasterSlide, MasterSlide> _importedMasters = new(ReferenceEqualityComparer.Instance);

    // Those of them whose jumps a merge has set.
    private readonly HashSet<MasterSlide> _mergedMasters = new(ReferenceEqualityComparer.Instance);
    private uint _nextSlideId = 256; // OOXML minimum slide ID

    // Whoever still holds a removed slide can copy it back, so its links follow their slides too.
    // Held weakly, so that its content is freed with the last reference.
    private readonly List<WeakReference<Slide>> _removed = [];
    private readonly HashSet<string> _removedPartUris = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    ///     The part names of removed slides. A new slide does not get one of them, because loaded content that the
    ///     model does not know may still link to it by that name.
    /// </summary>
    internal IEnumerable<string> RemovedPartUris => _removedPartUris;

    private IEnumerable<Slide> Removed => _removed.Select(static reference => reference.TryGetTarget(out var slide) ? slide : null).OfType<Slide>();

    /// <summary>
    ///     The owning document's media store, set when this collection is attached to a
    ///     <see cref="Engine.PresentationDocument" />. Cross-presentation clones import referenced
    ///     media here. <see langword="null" /> for a detached collection.
    /// </summary>
    internal MediaStore? OwnerMedia { get; set; }

    /// <summary>
    ///     The owning document's master collection. Cross-presentation clones import foreign
    ///     masters/layouts here. <see langword="null" /> for a detached collection.
    /// </summary>
    internal MasterSlideCollection? OwnerMasters { get; set; }

    /// <summary>
    ///     The owning document's comment authors. Copied comments get the author here.
    ///     <see langword="null" /> for a detached collection.
    /// </summary>
    internal CommentAuthorCollection? OwnerAuthors { get; set; }

    /// <summary>The owning document's sections, which added and moved slides join.</summary>
    internal SectionCollection? OwnerSections { get; set; }

    // ── IReadOnlyList<Slide> ──────────────────────────────────────────────────

    /// <inheritdoc />
    public int Count => _slides.Count;

    /// <inheritdoc cref="IReadOnlyList{T}.this" />
    public Slide this[int index] => _slides[index];

    /// <inheritdoc />
    public IEnumerator<Slide> GetEnumerator() => _slides.GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() =>
        _slides.GetEnumerator();

    // ── Mutation ─────────────────────────────────────────────────────────────

    /// <summary>
    ///     Appends a blank slide using the first layout of the first master and returns it.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    ///     Thrown when the presentation has no masters or no layouts.
    /// </exception>
    public Slide AddBlank(SlideLayout layout)
    {
        ArgumentNullException.ThrowIfNull(layout);
        var slide = CreateSlide(layout);
        _slides.Add(slide);
        JoinSection(slide);
        RenumberSlides();
        return slide;
    }

    /// <summary>
    ///     Appends a shallow clone of the given slide and returns the new slide.
    ///     Shape objects are deep-copied so changes to one slide do not affect the other.
    ///     <para>
    ///         In a copy from another presentation, links to other slides of that presentation are removed and their
    ///         shape or text stays; a link to the slide itself leads to the copy. Use
    ///         <see cref="Engine.PresentationDocument.MergeSlidesFrom" /> to copy all slides with the links between them.
    ///     </para>
    /// </summary>
    public Slide AddClone(Slide source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return InsertClone(_slides.Count, source);
    }

    /// <summary>
    ///     Inserts a blank slide at the given zero-based position and returns it.
    /// </summary>
    public Slide InsertBlank(int index, SlideLayout layout)
    {
        ArgumentNullException.ThrowIfNull(layout);
        var slide = CreateSlide(layout);
        _slides.Insert(index, slide);
        JoinSection(slide);
        RenumberSlides();
        return slide;
    }

    /// <summary>
    ///     Inserts a clone of the given slide at the given zero-based position and returns it.
    ///     Links in a copy from another presentation are treated as in <see cref="AddClone" />.
    /// </summary>
    public Slide InsertClone(int index, Slide source)
    {
        ArgumentNullException.ThrowIfNull(source);
        var isForeign = !_slides.Contains(source) && !Removed.Contains(source);
        var masterCount = OwnerMasters?.Count ?? 0;
        var clone = CloneSlide(index, source);
        if (!isForeign)
            return clone;

        // Of the jumps, those to the slide itself stay. The number of a removed slide is not its own any more.
        var ownNumber = source.IsRemoved ? (int?)null : source.SlideNumber;
        UpdateSlideJumps(clone.Shapes.Concat(MasterShapes(masterCount)), NotesOf([clone]), number => number == ownNumber ? clone.SlideNumber : null);
        Retarget(clone, Self);
        foreach (var master in (OwnerMasters ?? []).Skip(masterCount))
            Retarget(master, Self);
        return clone;

        Slide? Self(RelatedPart part) => LeadsTo(part, source) ? clone : null;
    }

    /// <summary>
    ///     Moves the slide at <paramref name="currentIndex" /> to <paramref name="newIndex" />.
    ///     Both indices are zero-based.
    /// </summary>
    public void MoveTo(int currentIndex, int newIndex)
    {
        if (currentIndex == newIndex)
            return;

        var slide = _slides[currentIndex];
        _slides.RemoveAt(currentIndex);
        _slides.Insert(newIndex, slide);
        JoinSection(slide);
        RenumberSlides();
    }

    /// <summary>Removes the given slide from the collection.</summary>
    public void Remove(Slide slide)
    {
        ArgumentNullException.ThrowIfNull(slide);
        if (!_slides.Remove(slide))
            throw new ArgumentException("The slide does not belong to this collection.", nameof(slide));

        _ = _removed.RemoveAll(static reference => !reference.TryGetTarget(out _));
        _removed.Add(new WeakReference<Slide>(slide));
        if (slide.PartUri.Length > 0)
            _ = _removedPartUris.Add(slide.PartUri);
        slide.IsRemoved = true;
        RenumberSlides(slide);
    }

    /// <summary>Removes the slide at the given zero-based index.</summary>
    public void RemoveAt(int index) => Remove(_slides[index]);

    // ── Internal helpers ─────────────────────────────────────────────────────

    /// <summary>Appends copies of all slides in <paramref name="source" />. Links between them lead to the copies.</summary>
    internal List<Slide> Merge(SlideCollection source)
    {
        var slideCount = _slides.Count;
        var masterCount = OwnerMasters?.Count ?? 0;
        var sources = source.ToList();
        var clones = sources.ConvertAll(slide => CloneSlide(_slides.Count, slide));
        UpdateSlideJumps(clones.SelectMany(static clone => clone.Shapes).Concat(MasterShapes(masterCount)), NotesOf(clones), NewNumber);

        // Content the model does not know and loaded masters refer to a slide by its part.
        foreach (var clone in clones)
            Retarget(clone, Copy);

        foreach (var sourceMaster in sources.Select(static slide => slide.Layout?.Master).OfType<MasterSlide>().Distinct())
        {
            if (!_importedMasters.TryGetValue(sourceMaster, out var master))
                continue;

            // The first merge gives its jumps the merged copies, also where AddClone has set them. A later merge
            // leaves those that still have a copy.
            var isFirst = _mergedMasters.Add(master);
            Retarget(master, part => part.IsForeign && (isFirst || part.TargetSlide == null || !_slides.Contains(part.TargetSlide)) ? Copy(part) : null);
            RestoreJumps(sourceMaster.Shapes, master.Shapes, NewNumber, isFirst);
            foreach (var (sourceLayout, layout) in sourceMaster.Layouts.Zip(master.Layouts))
                RestoreJumps(sourceLayout.Shapes, layout.Shapes, NewNumber, isFirst);
        }

        return clones;

        int? NewNumber(int number) => number >= 1 && number <= clones.Count ? slideCount + number : null;

        Slide? Copy(RelatedPart part)
        {
            var index = part.TargetSlide is { } target ? sources.IndexOf(target) : -1;
            if (index < 0 && (part.IsForeign || part.TargetSlide == null))
                index = sources.FindIndex(slide => LeadsTo(part, slide));
            return index < 0 ? null : clones[index];
        }
    }

    /// <summary>Adds a slide that was parsed from a file (preserves its existing ID).</summary>
    internal void AddParsed(Slide slide)
    {
        if (slide.SlideId >= _nextSlideId)
            _nextSlideId = slide.SlideId + 1;
        _slides.Add(slide);
        RenumberSlides();
    }

    // As PowerPoint does: a slide is in the section of the slide before it, and one put first in that of the next.
    private void JoinSection(Slide slide)
    {
        if (OwnerSections is not { Count: > 0 } sections)
            return;

        foreach (var section in sections)
            _ = section.SlideIds.Remove(slide.SlideId);

        var index = _slides.IndexOf(slide);
        for (var i = index - 1; i >= 0; i--)
        {
            if (Listing(_slides[i]) is not { } before)
                continue;

            before.SlideIds.Insert(before.SlideIds.IndexOf(_slides[i].SlideId) + 1, slide.SlideId);
            return;
        }

        var next = _slides.Skip(index + 1).Select(Listing).OfType<PptxSection>().FirstOrDefault() ?? sections[0];
        next.SlideIds.Insert(0, slide.SlideId);
        return;

        PptxSection? Listing(Slide listed) => sections.FirstOrDefault(section => section.SlideIds.Contains(listed.SlideId));
    }

    private Slide CreateSlide(SlideLayout layout)
    {
        var slide = new Slide
        {
            SlideId = _nextSlideId++,
            Layout = layout
        };
        return slide;
    }

    private Slide CloneSlide(int index, Slide source)
    {
        var clone = new Slide
        {
            SlideId = _nextSlideId++,
            Name = source.Name,
            IsHidden = source.IsHidden
        };

        // The slides get their numbers first, so that the copied links have the right ones.
        _slides.Insert(index, clone);
        JoinSection(clone);
        RenumberSlides();
        clone.Layout = ResolveLayout(source.Layout);
        var isForeign = !ReferenceEquals(clone.Layout, source.Layout);
        clone.RelatedParts = isForeign ? AsForeign(source.RelatedParts) : source.RelatedParts;
        clone.RawTree = SlideWriter.WriteTree(source, RelationshipIds(clone.RelatedParts));
        CloneShapesInto(source.Shapes, clone.Shapes, clone.RawTree);
        CopyBackground(source.Background, clone.Background);
        if (source.HasNotes)
            CopyNotes(source.Notes, clone, isForeign);
        clone.ColorMapOverrideElement = source.ColorMapOverrideElement;
        clone.TransitionSource = source.TransitionSource;
        clone.TimingSource = source.TimingSource;
        clone.Transition.CopyFrom(source.Transition);
        clone.Animations.CopyFrom(source.Animations);
        CopyComments(source, clone);
        return clone;
    }

    private void CopyComments(Slide source, Slide clone)
    {
        foreach (var comment in source.GetComments())
        {
            var author = OwnerAuthors?.Import(comment.Author) ?? comment.Author;
            _ = clone.AddComment(comment.Text, comment.Position, author, comment.CreatedAt);
        }
    }

    private static void CopyNotes(NotesSlide source, Slide clone, bool isForeign)
    {
        var parts = isForeign ? AsForeign(source.RelatedParts) : source.RelatedParts;
        if (NotesWriter.Write(source, RelationshipIds(parts))?.Root is not { } xml)
            return;

        NotesParser.Parse(xml, clone.Notes);
        clone.Notes.RelatedParts = parts;

        // The targets of links are not in the XML.
        foreach (var (from, to) in Runs(source).Zip(Runs(clone.Notes)))
        {
            to.Format.Hyperlink = CopyLink(from.Format.Hyperlink);
            to.Format.HoverHyperlink = CopyLink(from.Format.HoverHyperlink);
        }
    }

    private static IEnumerable<NotesSlide> NotesOf(IEnumerable<Slide> slides) =>
        slides.Where(static slide => slide.HasNotes).Select(static slide => slide.Notes);

    private static IEnumerable<Run> Runs(NotesSlide notes) => (notes.NotesTextFrame?.Paragraphs ?? []).SelectMany(static p => p.Runs);

    // Deep-copies shapes from source into target via an XML serialize/re-parse round-trip, then
    // transfers resource references (images, audio, video) that the XML round-trip cannot carry —
    // importing referenced media into this document's store so it survives a save.
    // A slide, or a loaded master or layout, passes its own tree, which was written with the ids in written.
    private void CloneShapesInto(ShapeCollection source, ShapeCollection target, XElement? tree = null, IReadOnlySet<string>? written = null)
    {
        var writable = source
            .Select(shape => (Shape: shape, Element: ShapeWriter.Write(shape, written)))
            .Where(static x => x.Element is not null)
            .ToList();

        // Copy each written element (some shape writers return the shape's own preserved
        // RawElement — e.g. SmartArt — so a fresh copy keeps the clone's XML independent of source).
        if (tree is null)
        {
            tree = new XElement(PmlNames.GroupShape);
            foreach (var (_, element) in writable)
                tree.Add(new XElement(element!));
        }

        var parsedCollection = new ShapeCollection();
        new ShapeParser().ParseTree(tree, parsedCollection);
        var parsed = parsedCollection.ToList();

        for (var i = 0; i < Math.Min(writable.Count, parsed.Count); i++)
            TransferResources(writable[i].Shape, parsed[i]);

        // The re-parsed links hold only a relationship id, which the save cannot resolve without the target.
        foreach (var (from, to) in ShapeTextWalker.EnumerateRunHyperlinks(writable.Select(static x => x.Shape))
                     .Where(link => !ShapeWriter.IsLostLink(link.RelationshipId, link.Url, link.TargetSlideNumber, written))
                     .Zip(ShapeTextWalker.EnumerateRunHyperlinks(parsed)))
        {
            to.Url = from.Url;
            to.TargetSlideNumber = from.TargetSlideNumber;
        }

        foreach (var shape in parsed)
            target.AddParsed(shape);
        target.ReserveIds(tree);
    }

    // Copies media object references from a source shape onto its freshly-parsed clone, recursing
    // into groups. The XML round-trip only preserves the relationship id, not the resolved media
    // object, so without this the clone's image/audio/video would be lost.
    private void TransferResources(Shape source, Shape clone)
    {
        // An inherited position is not in the XML, so the re-parsed clone does not have it.
        clone.InheritedGeometry = source.InheritedGeometry;
        if (source.InheritedGeometry is not null)
            (clone.X, clone.Y, clone.Width, clone.Height) = (source.X, source.Y, source.Width, source.Height);

        if (clone.Fill.Picture is { } pictureFill)
            pictureFill.Image = ImportImage(source.Fill.Picture?.Image);

        clone.ClickAction = CopyLink(source.ClickAction);
        clone.HoverAction = CopyLink(source.HoverAction);

        switch (source, clone)
        {
            case (PictureShape sourcePicture, PictureShape clonePicture):
                clonePicture.Image = ImportImage(sourcePicture.Image);
            break;
            case (VideoShape sourceVideo, VideoShape cloneVideo):
                cloneVideo.Video = sourceVideo.Video is null ? null : OwnerMedia?.ImportVideo(sourceVideo.Video) ?? sourceVideo.Video;
                cloneVideo.PosterFrame = ImportImage(sourceVideo.PosterFrame);
            break;
            case (AudioShape sourceAudio, AudioShape cloneAudio):
                cloneAudio.Audio = sourceAudio.Audio is null ? null : OwnerMedia?.ImportAudio(sourceAudio.Audio) ?? sourceAudio.Audio;
            break;
            // A loaded chart of a master or layout has no part data; its part is among the related parts.
            case (ChartShape sourceChart, ChartShape cloneChart) when sourceChart.ChartPartData != null || sourceChart.RawElement == null:
                // The chart part data carries the chart verbatim; regenerate the graphic frame
                // (clear RawElement/identity) so the writer assigns a fresh, non-colliding rId.
                cloneChart.Chart = sourceChart.Chart;
                cloneChart.ChartPartData = sourceChart.ChartPartData;
                cloneChart.RelatedParts = sourceChart.RelatedParts;
                cloneChart.RawElement = null;
                cloneChart.RelationshipId = string.Empty;
                cloneChart.PartUri = string.Empty;
            break;
            case (TableShape sourceTable, TableShape cloneTable):
                cloneTable.StyleDefinition = sourceTable.StyleDefinition;
                for (var r = 0; r < cloneTable.Grid.RowCount; r++)
                {
                    for (var c = 0; c < cloneTable.Grid.ColumnCount; c++)
                    {
                        if (cloneTable.Grid[c, r].Fill.Picture is { } picture)
                            picture.Image = ImportImage(sourceTable.Grid[c, r].Fill.Picture?.Image);
                    }
                }

            break;
            case (SmartArtShape sourceArt, SmartArtShape cloneArt):
                CopySmartArt(sourceArt, cloneArt);
            break;
            case (GroupShape sourceGroup, GroupShape cloneGroup):
                var count = Math.Min(sourceGroup.Children.Count, cloneGroup.Children.Count);
                for (var i = 0; i < count; i++)
                    TransferResources(sourceGroup.Children[i], cloneGroup.Children[i]);
            break;
        }
    }

    // The link target is a relationship, not XML. A copy, because every slide assigns its own id.
    private static HyperlinkAction? CopyLink(HyperlinkAction? link) =>
        link == null
            ? null
            : new HyperlinkAction
            {
                Url = link.Url,
                TargetSlideNumber = link.TargetSlideNumber,
                OpenInNewWindow = link.OpenInNewWindow,
                Tooltip = link.Tooltip,
                RelationshipId = link.RelationshipId
            };

    private static RunHyperlink? CopyLink(RunHyperlink? link) =>
        link == null
            ? null
            : new RunHyperlink
            {
                Url = link.Url,
                TargetSlideNumber = link.TargetSlideNumber,
                Tooltip = link.Tooltip,
                RelationshipId = link.RelationshipId,
                TargetPartUri = link.TargetPartUri
            };

    private EmbeddedImage? ImportImage(EmbeddedImage? source) =>
        source is null ? null : OwnerMedia?.ImportImage(source) ?? source;

    // Deep-copies a SmartArt diagram: node tree, the editable data document, and every preserved
    // part's bytes. Relationship IDs and part URIs are cleared so the writer assigns fresh,
    // non-colliding identity (and patches the graphic frame) on save.
    private static void CopySmartArt(SmartArtShape source, SmartArtShape clone)
    {
        clone.Nodes.Clear();
        foreach (var node in source.Nodes)
            clone.Nodes.Add(CopyNode(node));

        clone.DiagramDataDocument = source.DiagramDataDocument is null ? null : new XDocument(source.DiagramDataDocument);
        clone.DataPartData = source.DataPartData;
        clone.LayoutPartData = source.LayoutPartData;
        clone.QuickStylePartData = source.QuickStylePartData;
        clone.ColorsPartData = source.ColorsPartData;
        clone.DrawingPartData = source.DrawingPartData;

        clone.DataRelationshipId = string.Empty;
        clone.LayoutRelationshipId = string.Empty;
        clone.QuickStyleRelationshipId = string.Empty;
        clone.ColorsRelationshipId = string.Empty;
        clone.DrawingRelationshipId = string.Empty;
        clone.DataPartUri = string.Empty;
        clone.LayoutPartUri = string.Empty;
        clone.QuickStylePartUri = string.Empty;
        clone.ColorsPartUri = string.Empty;
        clone.DrawingPartUri = string.Empty;

        return;

        static SmartArtNode CopyNode(SmartArtNode source)
        {
            var copy = new SmartArtNode { ModelId = source.ModelId, Text = source.Text };
            foreach (var child in source.Children)
                copy.Children.Add(CopyNode(child));
            return copy;
        }
    }

    // Copies a slide/master/layout background. The image of a picture fill is imported into
    // this document's media store so it resolves on save.
    private void CopyBackground(SlideBackground source, SlideBackground target)
    {
        target.CopyFrom(source);
        if (target.Fill.Picture is { } picture)
            picture.Image = ImportImage(picture.Image);
    }

    // Resolves the layout a cloned slide should use. A slide cloned within the same presentation
    // keeps its layout; one cloned from another presentation triggers an import of that layout's
    // master subtree (deduplicated per source master) into this document's masters.
    private SlideLayout ResolveLayout(SlideLayout? sourceLayout)
    {
        if (sourceLayout is null || OwnerMasters is null || sourceLayout.Master == null!)
            return sourceLayout!;

        if (ContainsMaster(sourceLayout.Master))
            return sourceLayout;

        var importedMaster = ImportMaster(sourceLayout.Master);
        var layoutIndex = IndexOfLayout(sourceLayout.Master, sourceLayout);
        if (layoutIndex >= 0 && layoutIndex < importedMaster.Layouts.Count)
            return importedMaster.Layouts[layoutIndex];

        // The source layout was not part of its own master's layout list (detached); clone it
        // directly into the imported master so the slide still resolves to a valid layout.
        var fallback = CloneLayout(sourceLayout, importedMaster);
        importedMaster.Layouts.Add(fallback);
        return fallback;
    }

    // Copies a foreign layout under the given master; the caller adds it to the layout list.
    private SlideLayout CloneLayout(SlideLayout source, MasterSlide master)
    {
        var clone = new SlideLayout
        {
            Name = source.Name,
            LayoutType = source.LayoutType,
            Master = master,
            RelatedParts = AsForeign(source.RelatedParts)
        };
        var written = RelationshipIds(clone.RelatedParts);
        _ = PresentationWriter.AssignImageIds(source.Background, source.Shapes, clone.RelatedParts, static () => string.Empty);
        clone.RawElement = source.RawElement is null ? null : LayoutWriter.Write(source, written);
        CloneShapesInto(source.Shapes, clone.Shapes, ShapeTree(clone.RawElement), written);
        CopyBackground(source.Background, clone.Background);
        return clone;
    }

    // A link to a slide of the source presentation means nothing in this one, until it is given a copy of that slide.
    // It keeps its id, so that the loaded XML that uses it can be written either way.
    internal static List<RelatedPart> AsForeign(IEnumerable<RelatedPart> parts) =>
        [.. parts.Select(static part => part.RelationshipType == PmlNames.RelTypeSlide ? part.Jump(part.TargetSlide, true) : part)];

    // The same parts, with each slide jump for which target returns a slide leading there.
    private static List<RelatedPart> Retarget(List<RelatedPart> parts, Func<RelatedPart, Slide?> target) =>
        [.. parts.Select(part => part.RelationshipType == PmlNames.RelTypeSlide && target(part) is { } slide ? part.Jump(slide, part.IsForeign) : part)];

    private static void Retarget(MasterSlide master, Func<RelatedPart, Slide?> target)
    {
        master.RelatedParts = Retarget(master.RelatedParts, target);
        foreach (var layout in master.Layouts)
            layout.RelatedParts = Retarget(layout.RelatedParts, target);
    }

    private static void Retarget(Slide slide, Func<RelatedPart, Slide?> target)
    {
        slide.RelatedParts = Retarget(slide.RelatedParts, target);
        if (slide.HasNotes)
            slide.Notes.RelatedParts = Retarget(slide.Notes.RelatedParts, target);
    }

    private static bool LeadsTo(RelatedPart part, Slide slide) =>
        part.TargetSlide == slide || (slide.PartUri.Length > 0 && slide.PartUri.Equals(part.Target, StringComparison.OrdinalIgnoreCase));

    // A master that AddClone imported lost its jumps to other slides; a merge brings them back.
    private static void RestoreJumps(ShapeCollection source, ShapeCollection target, Func<int, int?> newNumber, bool overwrite)
    {
        var copies = ShapeTextWalker.EnumerateAllShapes(target).ToLookup(static shape => shape.ShapeId);
        foreach (var shape in ShapeTextWalker.EnumerateAllShapes(source))
        {
            if (copies[shape.ShapeId].FirstOrDefault(c => c.GetType() == shape.GetType()) is not { } copy)
                continue;

            copy.ClickAction = Choose(copy.ClickAction, Restored(shape.ClickAction));
            copy.HoverAction = Choose(copy.HoverAction, Restored(shape.HoverAction));
            if (shape is GroupShape)
                continue; // the text is that of its children

            foreach (var (from, to) in ShapeTextWalker.EnumerateRuns([shape]).Zip(ShapeTextWalker.EnumerateRuns([copy])))
            {
                to.Format.Hyperlink = Choose(to.Format.Hyperlink, RestoredText(from.Format.Hyperlink));
                to.Format.HoverHyperlink = Choose(to.Format.HoverHyperlink, RestoredText(from.Format.HoverHyperlink));
            }
        }

        return;

        T? Choose<T>(T? current, T? restored)
            where T : class => overwrite ? restored ?? current : current ?? restored;

        HyperlinkAction? Restored(HyperlinkAction? link)
        {
            if (link?.TargetSlideNumber is not { } number || newNumber(number) is not { } copy)
                return null;

            var restored = CopyLink(link)!;
            restored.TargetSlideNumber = copy;
            return restored;
        }

        RunHyperlink? RestoredText(RunHyperlink? link)
        {
            if (link?.TargetSlideNumber is not { } number || newNumber(number) is not { } copy)
                return null;

            var restored = CopyLink(link)!;
            restored.TargetSlideNumber = copy;
            return restored;
        }
    }

    private static HashSet<string> RelationshipIds(IEnumerable<RelatedPart> parts) =>
        parts.Select(static part => part.RelationshipId).ToHashSet(StringComparer.Ordinal);

    private static XElement? ShapeTree(XElement? root) =>
        root?.Element(PmlNames.CommonSlideData)?.Element(PmlNames.ShapeTree);

    private bool ContainsMaster(MasterSlide master)
    {
        for (var i = 0; i < OwnerMasters!.Count; i++)
        {
            if (ReferenceEquals(OwnerMasters[i], master))
                return true;
        }

        return false;
    }

    private static int IndexOfLayout(MasterSlide master, SlideLayout layout)
    {
        for (var i = 0; i < master.Layouts.Count; i++)
        {
            if (ReferenceEquals(master.Layouts[i], layout))
                return i;
        }

        return -1;
    }

    // Deep-clones a foreign master (its shapes and every layout) into this document's masters,
    // caching the result so repeated clones from the same source deck share one imported master.
    private MasterSlide ImportMaster(MasterSlide source)
    {
        if (_importedMasters.TryGetValue(source, out var cached))
            return cached;

        var clone = new MasterSlide
        {
            Name = source.Name,
            Theme = source.Theme,
            RelatedParts = AsForeign(source.RelatedParts)
        };
        var written = RelationshipIds(clone.RelatedParts);
        _ = PresentationWriter.AssignImageIds(source.Background, source.Shapes, clone.RelatedParts, static () => string.Empty);
        clone.RawElement = source.RawElement is null ? null : MasterWriter.Write(source, written);
        CloneShapesInto(source.Shapes, clone.Shapes, ShapeTree(clone.RawElement), written);
        CopyBackground(source.Background, clone.Background);

        foreach (var sourceLayout in source.Layouts)
            clone.Layouts.Add(CloneLayout(sourceLayout, clone));

        OwnerMasters!.Add(clone);
        _importedMasters[source] = clone;
        return clone;
    }

    private void RenumberSlides(Slide? removed = null)
    {
        var moved = new Dictionary<int, int?>();
        if (removed is not null)
            moved[removed.SlideNumber] = null;

        for (var i = 0; i < _slides.Count; i++)
        {
            var slide = _slides[i];
            if (slide.SlideNumber == i + 1)
                continue;

            if (slide.SlideNumber > 0) // a new slide has no number yet
                moved[slide.SlideNumber] = i + 1;
            slide.SlideNumber = i + 1;
        }

        if (moved.Count > 0)
        {
            var all = _slides.Concat(Removed).ToList();
            UpdateSlideJumps(all.SelectMany(static slide => slide.Shapes).Concat(MasterShapes(0)), NotesOf(all), number => moved.GetValueOrDefault(number, number));
        }
    }

    // The shapes of the masters from the given one on, and of their layouts.
    private IEnumerable<Shape> MasterShapes(int first) =>
        (OwnerMasters ?? []).Skip(first).SelectMany(static m => m.Shapes.Concat(m.Layouts.SelectMany(static l => l.Shapes)));

    // Links hold the number of their slide, so they get its new number. A link to a slide without one is removed.
    private static void UpdateSlideJumps(IEnumerable<Shape> source, IEnumerable<NotesSlide> notes, Func<int, int?> newNumber)
    {
        // Shapes and runs can share a link, so all links are found before the first one changes.
        var updates = new List<Action>();
        var shapes = source.ToList();

        foreach (var shape in ShapeTextWalker.EnumerateAllShapes(shapes))
        {
            UpdateShape(shape.ClickAction, () => shape.ClickAction = null);
            UpdateShape(shape.HoverAction, () => shape.HoverAction = null);
        }

        foreach (var format in ShapeTextWalker.EnumerateRuns(shapes).Concat(notes.SelectMany(Runs)).Select(static run => run.Format))
        {
            Update(format.Hyperlink, () => format.Hyperlink = null);
            Update(format.HoverHyperlink, () => format.HoverHyperlink = null);
        }

        foreach (var update in updates)
            update();

        return;

        void UpdateShape(HyperlinkAction? link, Action remove)
        {
            if (link?.TargetSlideNumber is not { } number)
                return;

            var target = newNumber(number);
            if (target == number)
                return;

            updates.Add(() =>
                {
                    link.TargetSlideNumber = target;
                    if (target is null && string.IsNullOrEmpty(link.Url))
                        remove();
                }
            );
        }

        void Update(RunHyperlink? link, Action remove)
        {
            if (link?.TargetSlideNumber is not { } number)
                return;

            var target = newNumber(number);
            if (target == number)
                return;

            updates.Add(() =>
                {
                    link.TargetSlideNumber = target;
                    if (target is null && string.IsNullOrEmpty(link.Url))
                        remove();
                }
            );
        }
    }
}
