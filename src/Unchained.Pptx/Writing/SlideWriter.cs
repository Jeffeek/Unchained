using System.Xml.Linq;
using Unchained.Ooxml.Xml;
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
    /// <summary>Returns a <c>&lt;p:sld&gt;</c> element for the given slide.</summary>
    public static XElement Write(Slide slide)
    {
        var sld = new XElement(PmlNames.Slide, NamespaceDeclarations());

        if (slide.IsHidden)
            sld.Add(new XAttribute(PmlNames.AttributeShow, "0"));

        // Common slide data
        var cSld = new XElement(PmlNames.CommonSlideData);
        if (!string.IsNullOrEmpty(slide.Name))
            cSld.Add(new XAttribute(PmlNames.AttributeName, slide.Name));

        cSld.Add(BackgroundWriter.Write(slide.Background));

        // Shape tree
        var spTree = CreateShapeTree(true);

        foreach (var el in slide.Shapes.Select(static shape => ShapeWriter.Write(shape)).OfType<XElement>())
            spTree.Add(el);

        cSld.Add(spTree);
        sld.Add(cSld);

        // Colour map override
        if (slide.ColorMapOverrideElement != null)
            sld.Add(slide.ColorMapOverrideElement);
        else
            sld.Add(MasterColorMapping());

        // Transition (M6)
        var transitionEl = TransitionWriter.Write(slide.Transition);
        if (transitionEl != null)
            sld.Add(transitionEl);

        // Animation timing (M6)
        var timingEl = AnimationWriter.Write(slide.Animations);
        if (timingEl != null)
            sld.Add(timingEl);

        return sld;
    }

    // ── Loaded masters and layouts ────────────────────────────────────────────

    /// <summary>
    ///     A copy of the loaded master or layout <paramref name="raw" /> with the edits made through the model.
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

        var tree = WriteLoadedTree(rawData.Element(PmlNames.ShapeTree), shapes, written);
        if (data.Element(PmlNames.ShapeTree) is { } old)
            old.ReplaceWith(tree);
        else
            data.Add(tree);
        return copy;
    }

    private static XElement WriteLoadedTree(XElement? raw, ShapeCollection shapes, IReadOnlySet<string> written)
    {
        var tree = raw == null ? CreateShapeTree(false) : new XElement(PmlNames.ShapeTree, raw.Attributes());

        // What is not a shape (the header, alternate content) keeps its place after the shape it followed.
        var extensions = raw?.Element(PmlNames.Pml + "extLst");
        var loaded = shapes.Select(static shape => shape.RawElement).OfType<XElement>().ToHashSet();
        var parser = new ShapeParser();
        var others = (raw?.Elements() ?? [])
            .Where(element => element != extensions && !loaded.Contains(element) && parser.ParseShape(element) == null)
            .ToLookup(element => element.ElementsBeforeSelf().LastOrDefault(loaded.Contains));

        AddOthers(null);
        foreach (var shape in shapes)
        {
            tree.Add(WriteLoadedShape(shape, written));
            if (shape.RawElement != null)
                AddOthers(shape.RawElement);
        }

        tree.Add(LoadedFill.Detach(extensions, written));
        return tree;

        void AddOthers(XElement? anchor) => tree.Add(others[anchor].Select(element => LoadedFill.Detach(element, written)));
    }

    private static XElement? WriteLoadedShape(Shape shape, IReadOnlySet<string> written)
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
            xfrm.Add(Point(DmlNames.Dml + "chOff"), Size(DmlNames.Dml + "chExt"));

        return new XElement(
            PmlNames.ShapeTree,
            new XElement(
                PmlNames.NonVisualGroupShapeProperties,
                new XElement(
                    PmlNames.CommonNonVisualProperties,
                    new XAttribute(PmlNames.AttributeId, 1),
                    new XAttribute(PmlNames.AttributeName, string.Empty)
                ),
                new XElement(PmlNames.Pml + "cNvGrpSpPr"),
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
