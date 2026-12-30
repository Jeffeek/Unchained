using System.Xml.Linq;
using Unchained.Ooxml.Xml;
using Unchained.Pptx.Core.Xml;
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

        foreach (var el in slide.Shapes.Select(ShapeWriter.Write).OfType<XElement>())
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
