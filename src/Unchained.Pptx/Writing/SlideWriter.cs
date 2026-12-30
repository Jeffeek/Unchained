using System.Xml.Linq;
using Unchained.Ooxml.Xml;
using Unchained.Pptx.Animations;
using Unchained.Pptx.Core.Xml;
using Unchained.Pptx.Parsing;
using Unchained.Pptx.Shapes;
using Unchained.Pptx.Slides;

namespace Unchained.Pptx.Writing;

/// <summary>
///     Serializes a <see cref="Slide" /> to a PresentationML <c>&lt;p:sld&gt;</c> root element.
/// </summary>
internal static class SlideWriter
{
    /// <summary>
    ///     Returns a <c>&lt;p:sld&gt;</c> element for the given slide. Content the model does not know keeps the
    ///     relationship ids in <paramref name="kept" />.
    /// </summary>
    public static XElement Write(Slide slide, IReadOnlySet<string>? kept = null)
    {
        var sld = new XElement(PmlNames.Slide, NamespaceDeclarations());

        if (slide.IsHidden)
            sld.Add(new XAttribute(PmlNames.AttributeShow, "0"));

        // The loaded p:sld; a copy has none.
        var loaded = slide.RawTree?.Parent?.Parent;
        sld.Add(loaded?.Attribute(PmlNames.AttributeShowMasterShapes), loaded?.Attribute("showMasterPhAnim"));
        KeepIgnorable(sld, loaded);

        // Common slide data
        var cSld = new XElement(PmlNames.CommonSlideData);
        if (!string.IsNullOrEmpty(slide.Name))
            cSld.Add(new XAttribute(PmlNames.AttributeName, slide.Name));

        cSld.Add(BackgroundWriter.Write(slide.Background));

        cSld.Add(WriteTree(slide, kept), UnmodelledSlideData(loaded));
        sld.Add(cSld);

        // Colour map override
        if (slide.ColorMapOverrideElement != null)
            sld.Add(slide.ColorMapOverrideElement);
        else
            sld.Add(MasterColorMapping());

        sld.Add(Copy(CurrentTransition(slide.TransitionSource, slide.Transition), kept));
        sld.Add(WriteTiming(slide, ShapeIds(sld), kept));
        sld.Add(loaded?.Element(PmlNames.Extended));
        RemoveTimingOfRemovedShapes(sld);

        return sld;
    }

    // Content of other vendors that the slide keeps stays ignorable, with the prefixes that say so.
    private static void KeepIgnorable(XElement written, XElement? loaded)
    {
        if (loaded?.Attribute(PmlNames.MarkupCompatibility + "Ignorable") is not { } ignorable)
            return;

        foreach (var prefix in ignorable.Value.Split(' ', StringSplitOptions.RemoveEmptyEntries).Append("mc"))
        {
            var name = prefix == "mc" ? PmlNames.MarkupCompatibility : loaded.GetNamespaceOfPrefix(prefix);
            if (name != null)
                written.SetAttributeValue(XNamespace.Xmlns + prefix, name.NamespaceName);
        }

        written.Add(ignorable);
    }

    /// <summary>What follows the shapes of a loaded slide: customer data, controls and extensions.</summary>
    internal static IEnumerable<XElement> UnmodelledSlideData(XElement? slide) =>
        slide?.Element(PmlNames.CommonSlideData)?.Element(PmlNames.ShapeTree)?.ElementsAfterSelf() ?? [];

    // ── Transition and timing ─────────────────────────────────────────────────

    /// <summary>
    ///     The transition to save: <paramref name="loaded" /> itself while the model agrees with it, as it holds what the
    ///     model does not know (sounds, newer effects); otherwise one that says what the model does.
    /// </summary>
    internal static XElement? CurrentTransition(XElement? loaded, SlideTransition model)
    {
        var before = new SlideTransition();
        if (loaded != null)
            TransitionParser.Parse(loaded, before);
        var now = TransitionWriter.Write(model);
        if (XNode.DeepEquals(TransitionWriter.Write(before), now))
            return loaded;

        // When only the timing was edited, the loaded effect and sound stay.
        return loaded != null && model.Effect == before.Effect ? TransitionWriter.Write(model, loaded) : now;
    }

    // The loaded timing stays while the model agrees with it. Alternate content is not read into the model, so it stays
    // until the model gets effects of its own.
    private static XElement? WriteTiming(Slide slide, IReadOnlySet<uint> shapeIds, IReadOnlySet<string>? kept)
    {
        var loaded = new AnimationTimeline();
        if (slide.TimingSource is { } source && source.Name == PmlNames.Timing)
            AnimationParser.Parse(source, loaded);
        var isEdited = !XNode.DeepEquals(AnimationWriter.Write(loaded), AnimationWriter.Write(slide.Animations));
        return Copy(isEdited ? AnimationWriter.Write(slide.Animations, shapeIds) : slide.TimingSource, kept);
    }

    /// <summary>
    ///     Removes from the timing of a slide, layout or master what plays a shape that is not there, also in alternate
    ///     content; PowerPoint does not open a file that has it.
    /// </summary>
    internal static void RemoveTimingOfRemovedShapes(XElement root)
    {
        var shapeIds = ShapeIds(root);
        var target = PmlNames.ShapeTarget;
        var children = PmlNames.ChildTimingElements;
        var alternatives = root.Elements(PmlNames.AlternateContent).Where(static e => e.Descendants(PmlNames.Timing).Any()).ToList();
        foreach (var timing in root.Descendants(PmlNames.Timing).ToList())
        {
            // A sequence that clicking a removed shape starts.
            timing.Descendants(PmlNames.SequenceTimeNode)
                .Where(seq => seq.Elements(PmlNames.AnimationContainer).Elements(PmlNames.StartConditions)
                    .Concat(seq.Elements(PmlNames.PreviousConditions))
                    .Concat(seq.Elements(PmlNames.NextConditions))
                    .Descendants(target)
                    .Any(IsRemoved)
                )
                .ToList()
                .ForEach(Delete);

            // The effects and media that play one.
            while (timing.Parent != null && timing.Element(PmlNames.TimeNodeList)?.Descendants(target).FirstOrDefault(IsRemoved) is { } removed)
            {
                Delete(
                    removed.Ancestors(PmlNames.ParallelTimeNode).FirstOrDefault(static par => par.Element(PmlNames.AnimationContainer)?.Attribute(PmlNames.AttributePresetId) != null)
                    ?? removed.Ancestors().FirstOrDefault(e => e.Parent?.Name == children)
                    ?? timing
                );
            }

            timing.Elements(PmlNames.BuildList).Elements().Where(IsRemoved).ToList().Remove();
            timing.Elements(PmlNames.BuildList).Where(static list => !list.HasElements).Remove();
        }

        alternatives.Where(static e => !e.Elements().Elements().Any()).ToList().ForEach(static e => e.Remove());
        return;

        bool IsRemoved(XElement element) => uint.TryParse((string?)element.Attribute(PmlNames.AttributeShapeId), out var id) && !shapeIds.Contains(id);

        void Delete(XElement node)
        {
            // A list of time nodes cannot be empty, so the node that has it goes with its last one.
            while (node.Parent is { } list && list.Name == children && list.Elements().Count() == 1)
                node = list.Parent!.Parent!;
            if (node.Parent?.Name == PmlNames.TimeNodeList)
                node.Parent.Parent!.Remove(); // the root node, so the whole timing
            else
                node.Remove();
        }
    }

    // A copy without the sounds that this slide has no relationship for.
    private static XElement? Copy(XElement? source, IReadOnlySet<string>? kept)
    {
        if (source == null)
            return null;

        var copy = new XElement(source);
        copy.Descendants()
            .Where(e => (e.Name == PmlNames.Pml + "subTnLst" || e.Name == PmlNames.Pml + "sndAc")
                        && e.Descendants().Any(d => TextWriter.HasLostRelationship(d, kept))
            )
            .ToList()
            .Remove();

        // Alternate content names the namespaces it requires by prefix, which may be declared further up.
        foreach (var (choice, loaded) in copy.Elements(PmlNames.AlternateContentChoice).Zip(source.Elements(PmlNames.AlternateContentChoice)))
        {
            foreach (var prefix in ((string?)choice.Attribute("Requires") ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                if (loaded.GetNamespaceOfPrefix(prefix) is { } required)
                    choice.SetAttributeValue(XNamespace.Xmlns + prefix, required.NamespaceName);
            }
        }

        return copy;
    }

    /// <summary>The ids of all shapes in the XML of a slide, also of those the model does not know.</summary>
    internal static HashSet<uint> ShapeIds(XElement slide) =>
        slide.Descendants()
            .Where(static e => e.Name.LocalName == "cNvPr")
            .Select(static e => uint.TryParse((string?)e.Attribute(PmlNames.AttributeId), out var id) ? id : 0)
            .ToHashSet();

    // ── Links without a target ────────────────────────────────────────────────

    /// <summary>The relationship id of a link that has no target, e.g. a jump to a slide that does not exist.</summary>
    internal const string LostLinkId = "lost";

    /// <summary>Removes the links that got <see cref="LostLinkId" />; their shape or text stays.</summary>
    internal static void RemoveLostLinks(XElement xml) =>
        xml.Descendants().Where(static e => (string?)e.Attribute(PmlNames.RelationshipId) == LostLinkId).ToList().Remove();

    // ── Loaded slides, masters and layouts ────────────────────────────────────

    /// <summary>
    ///     A copy of the loaded slide, master or layout <paramref name="raw" /> with the edits made through the model.
    ///     Shapes that were not edited, and everything the model does not know, stay as they were loaded.
    /// </summary>
    internal static XElement WriteLoaded(
        XElement raw,
        string name,
        SlideBackground background,
        ShapeCollection shapes,
        IReadOnlySet<string> written
    )
    {
        var copy = LoadedFill.Detach(raw, written);
        if (raw.Element(PmlNames.CommonSlideData) is not { } rawData || copy.Element(PmlNames.CommonSlideData) is not { } data)
            return copy;

        // Earlier versions of this library wrote the name of a layout on the root.
        var loadedName = (string?)rawData.Attribute(PmlNames.AttributeName) ?? (string?)raw.Attribute(PmlNames.AttributeName);
        if (name != (loadedName ?? string.Empty))
            data.SetAttributeValue(PmlNames.AttributeName, name);

        data.Element(PmlNames.Background)?.Remove();
        data.AddFirst(BackgroundWriter.Write(background, written));

        var tree = WriteTree(rawData.Element(PmlNames.ShapeTree), shapes, shape => WriteLoadedShape(shape, written), written, false);
        if (data.Element(PmlNames.ShapeTree) is { } old)
            old.ReplaceWith(tree);
        else
            data.Add(tree);
        return copy;
    }

    /// <summary>The <c>p:spTree</c> of a slide.</summary>
    internal static XElement WriteTree(Slide slide, IReadOnlySet<string>? kept) =>
        WriteTree(slide.RawTree, slide.Shapes, shape => ShapeWriter.Write(shape, null, kept), kept, true);

    private static XElement WriteTree(
        XElement? raw,
        ShapeCollection shapes,
        Func<Shape, XElement?> write,
        IReadOnlySet<string>? kept,
        bool withChildTransform
    )
    {
        var tree = raw?.Element(PmlNames.NonVisualGroupShapeProperties) == null
            ? CreateShapeTree(withChildTransform)
            : new XElement(
                PmlNames.ShapeTree,
                raw.Attributes(),
                LoadedFill.Detach(raw.Element(PmlNames.NonVisualGroupShapeProperties), kept),
                LoadedFill.Detach(raw.Element(PmlNames.GroupShapeProperties), kept)
            );
        tree.Add(WriteChildren(raw, shapes, write, kept), LoadedFill.Detach(raw?.Element(PmlNames.Extended), kept));
        return tree;
    }

    /// <summary>
    ///     The shapes of a tree or group. What the model does not know in <paramref name="raw" /> (alternate content)
    ///     keeps its place after the shape it followed.
    /// </summary>
    internal static IEnumerable<XElement?> WriteChildren(
        XElement? raw,
        ShapeCollection shapes,
        Func<Shape, XElement?> write,
        IReadOnlySet<string>? kept
    )
    {
        var others = raw?.Elements().Where(ShapeParser.IsUnknown).ToList() ?? [];
        if (others.Count == 0)
            return shapes.Select(write);

        // The frame of a cloned chart is generated again, so that shape is found by its id.
        var sources = shapes.Select(shape =>
                shape.RawElement?.Parent == raw
                    ? shape.RawElement
                    : raw!.Elements().FirstOrDefault(e => ShapeParser.IsShape(e) && ShapeParser.ReadShapeId(e) == shape.ShapeId)
            )
            .ToList();
        var anchors = sources.OfType<XElement>().ToHashSet();
        var byAnchor = others.ToLookup(
            other => other.ElementsBeforeSelf().LastOrDefault(anchors.Contains),
            other => LoadedFill.Detach(other, kept)
        );

        return byAnchor[null]
            .Concat(shapes.SelectMany((shape, i) => (sources[i] is { } source && anchors.Remove(source) ? byAnchor[source] : []).Prepend(write(shape))));
    }

    internal static XElement? WriteLoadedShape(Shape shape, IReadOnlySet<string> written)
    {
        var now = ShapeWriter.Write(shape, written);
        if (now == null || shape.RawElement is not { } raw || new ShapeParser().ParseShape(raw) is not { } loaded)
            return now;

        return XNode.DeepEquals(ShapeWriter.Write(loaded, written), now) ? LoadedFill.Detach(raw, written) : now;
    }

    // ── Shared by the slide, layout, master, and notes writers ────────────────

    /// <summary>The <c>p</c>, <c>a</c>, and <c>r</c> namespace declarations of a part root.</summary>
    internal static XAttribute[] NamespaceDeclarations() =>
    [
        new(XNamespace.Xmlns + "p", PmlNames.Pml.NamespaceName),
        new(XNamespace.Xmlns + "a", DmlNames.Dml.NamespaceName),
        new(XNamespace.Xmlns + "r", PmlNames.Relationships.NamespaceName)
    ];

    /// <summary>The <c>p:clrMapOvr</c> element that keeps the master colour mapping.</summary>
    internal static XElement MasterColorMapping() =>
        new(PmlNames.ColorMapOverride, new XElement(DmlNames.Dml + "masterClrMapping"));

    /// <summary>
    ///     A <c>p:spTree</c> holding only its group header. Slides and notes also write the child
    ///     transform (<c>a:chOff</c>/<c>a:chExt</c>); layouts and masters do not.
    /// </summary>
    internal static XElement CreateShapeTree(bool withChildTransform)
    {
        var xfrm = new XElement(
            DmlNames.Transform,
            Point(DmlNames.Offset),
            Size(DmlNames.Extents)
        );

        if (withChildTransform)
            xfrm.Add(Point(DmlNames.ChildOffset), Size(DmlNames.ChildExtent));

        return new XElement(
            PmlNames.ShapeTree,
            new XElement(
                PmlNames.NonVisualGroupShapeProperties,
                new XElement(
                    PmlNames.CommonNonVisualProperties,
                    new XAttribute(PmlNames.AttributeId, 1),
                    new XAttribute(PmlNames.AttributeName, string.Empty)
                ),
                new XElement(PmlNames.NonVisualGroupShapeDrawingProperties),
                new XElement(PmlNames.ApplicationNonVisualProperties)
            ),
            new XElement(PmlNames.GroupShapeProperties, xfrm)
        );

        static XElement Point(XName name) =>
            new(name, new XAttribute(DmlNames.AttributeX, 0), new XAttribute(DmlNames.AttributeY, 0));

        static XElement Size(XName name) =>
            new(name, new XAttribute(DmlNames.AttributeWidth, 0), new XAttribute(DmlNames.AttributeHeight, 0));
    }
}
