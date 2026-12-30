using System.Collections;
using System.Xml.Linq;
using Unchained.Ooxml.Media;
using Unchained.Ooxml.Text;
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
    private uint _nextSlideId = 256; // OOXML minimum slide ID

    // A removed slide can still be copied back, so its links follow their slides too.
    private readonly List<Slide> _removed = [];

    /// <summary>
    ///     The part names of removed slides. A new slide does not get one of them, because loaded content that the
    ///     model does not know may still link to it by that name.
    /// </summary>
    internal IEnumerable<string> RemovedPartUris => _removed.Select(static slide => slide.PartUri);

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
        var isForeign = !_slides.Contains(source) && !_removed.Contains(source);
        var masterCount = OwnerMasters?.Count ?? 0;
        var clone = CloneSlide(index, source);
        if (isForeign)
            UpdateSlideJumps(clone.Shapes.Concat(MasterShapes(masterCount)), number => number == source.SlideNumber ? clone.SlideNumber : null);
        return clone;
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
        RenumberSlides();
    }

    /// <summary>Removes the given slide from the collection.</summary>
    public void Remove(Slide slide)
    {
        ArgumentNullException.ThrowIfNull(slide);
        if (!_slides.Remove(slide))
            throw new ArgumentException("The slide does not belong to this collection.", nameof(slide));

        _removed.Add(slide);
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
        var clones = source.ToList().ConvertAll(slide => CloneSlide(_slides.Count, slide));
        UpdateSlideJumps(
            clones.SelectMany(static clone => clone.Shapes).Concat(MasterShapes(masterCount)),
            number => number >= 1 && number <= clones.Count ? slideCount + number : null
        );
        return clones;
    }

    /// <summary>Adds a slide that was parsed from a file (preserves its existing ID).</summary>
    internal void AddParsed(Slide slide)
    {
        if (slide.SlideId >= _nextSlideId)
            _nextSlideId = slide.SlideId + 1;
        _slides.Add(slide);
        RenumberSlides();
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
        RenumberSlides();
        clone.Layout = ResolveLayout(source.Layout);
        clone.RelatedParts = ReferenceEquals(clone.Layout, source.Layout) ? source.RelatedParts : WithoutSlideJumps(source.RelatedParts);
        clone.RawTree = SlideWriter.WriteTree(source, RelationshipIds(clone.RelatedParts));
        CloneShapesInto(source.Shapes, clone.Shapes, clone.RawTree);
        CopyBackground(source.Background, clone.Background);
        return clone;
    }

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

        // The link target is a relationship, not XML. A copy, because every slide assigns its own id.
        clone.ClickAction = source.ClickAction is { } action
            ? new HyperlinkAction
            {
                Url = action.Url,
                TargetSlideNumber = action.TargetSlideNumber,
                OpenInNewWindow = action.OpenInNewWindow,
                Tooltip = action.Tooltip,
                RelationshipId = action.RelationshipId
            }
            : null;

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
            RelatedParts = WithoutSlideJumps(source.RelatedParts)
        };
        var written = RelationshipIds(clone.RelatedParts);
        _ = PresentationWriter.AssignImageIds(source.Background, source.Shapes, clone.RelatedParts, static () => string.Empty);
        clone.RawElement = source.RawElement is null ? null : LayoutWriter.Write(source, written);
        CloneShapesInto(source.Shapes, clone.Shapes, ShapeTree(clone.RawElement), written);
        CopyBackground(source.Background, clone.Background);
        return clone;
    }

    // A link to a slide of the source presentation means nothing in this one.
    internal static List<RelatedPart> WithoutSlideJumps(IEnumerable<RelatedPart> parts) =>
        [.. parts.Where(static part => part.RelationshipType != PmlNames.RelTypeSlide)];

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
            RelatedParts = WithoutSlideJumps(source.RelatedParts)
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
            UpdateSlideJumps(_slides.Concat(_removed).SelectMany(static slide => slide.Shapes).Concat(MasterShapes(0)), number => moved.GetValueOrDefault(number, number));
    }

    // The shapes of the masters from the given one on, and of their layouts.
    private IEnumerable<Shape> MasterShapes(int first) =>
        (OwnerMasters ?? []).Skip(first).SelectMany(static m => m.Shapes.Concat(m.Layouts.SelectMany(static l => l.Shapes)));

    // Links hold the number of their slide, so they get its new number. A link to a slide without one is removed.
    private static void UpdateSlideJumps(IEnumerable<Shape> source, Func<int, int?> newNumber)
    {
        // Shapes and runs can share a link, so all links are found before the first one changes.
        var updates = new List<Action>();
        var shapes = source.ToList();

        foreach (var shape in ShapeTextWalker.EnumerateAllShapes(shapes))
        {
            if (shape.ClickAction is not { TargetSlideNumber: { } number } link)
                continue;

            var target = newNumber(number);
            if (target == number)
                continue;

            updates.Add(() =>
                {
                    link.TargetSlideNumber = target;
                    if (target is null && string.IsNullOrEmpty(link.Url))
                        shape.ClickAction = null;
                }
            );
        }

        foreach (var format in ShapeTextWalker.EnumerateRuns(shapes).Select(static run => run.Format))
        {
            Update(format.Hyperlink, () => format.Hyperlink = null);
            Update(format.HoverHyperlink, () => format.HoverHyperlink = null);
        }

        foreach (var update in updates)
            update();

        return;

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
