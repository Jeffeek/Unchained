using System.Xml.Linq;
using Unchained.Ooxml.Xml;
using Unchained.Pptx.Core.Xml;
using Unchained.Pptx.Models.Themes;
using Unchained.Pptx.Parsing;
using Unchained.Pptx.Slides;

namespace Unchained.Pptx.Writing;

/// <summary>
///     Serializes a <see cref="SlideLayout" /> to a PresentationML <c>&lt;p:sldLayout&gt;</c> element.
/// </summary>
internal static class LayoutWriter
{
    /// <summary>Returns a <c>&lt;p:sldLayout&gt;</c> root element for the given layout.</summary>
    public static XElement Write(SlideLayout layout, IReadOnlySet<string> relationshipIds)
    {
        // Prefer round-trip fidelity if we have the original element
        if (layout.RawElement != null)
        {
            var loaded = SlideWriter.WriteLoaded(layout.RawElement, layout.Name, layout.Background, layout.Shapes, relationshipIds);
            if (layout.LayoutType != LayoutParser.ParseLayoutType((string?)loaded.Attribute(PmlNames.AttributeType)))
                loaded.SetAttributeValue(PmlNames.AttributeType, LayoutTypeToString(layout.LayoutType) is { Length: > 0 } type ? type : null);
            SlideWriter.RemoveTimingOfRemovedShapes(loaded);
            return loaded;
        }

        var sldLayout = new XElement(PmlNames.SlideLayout, SlideWriter.NamespaceDeclarations());

        var typeString = LayoutTypeToString(layout.LayoutType);
        if (!string.IsNullOrEmpty(typeString))
            sldLayout.Add(new XAttribute(PmlNames.AttributeType, typeString));

        // Common slide data
        var cSld = new XElement(PmlNames.CommonSlideData);
        if (!string.IsNullOrEmpty(layout.Name))
            cSld.Add(new XAttribute(PmlNames.AttributeName, layout.Name));

        cSld.Add(BackgroundWriter.Write(layout.Background));

        var spTree = SlideWriter.CreateShapeTree(false);

        foreach (var el in layout.Shapes.Select(static shape => ShapeWriter.Write(shape)).OfType<XElement>())
            spTree.Add(el);

        cSld.Add(spTree);
        sldLayout.Add(cSld);

        sldLayout.Add(SlideWriter.MasterColorMapping());

        return sldLayout;
    }

    private static string LayoutTypeToString(LayoutType type) => type switch
    {
        LayoutType.Blank => "blank",
        LayoutType.Title => "title",
        LayoutType.TitleAndContent => "obj",
        LayoutType.TitleAndTwoContent => "twoObj",
        LayoutType.TitleOnly => "titleOnly",
        LayoutType.SectionHeader => "secHead",
        LayoutType.TitleSlide => "ctrTitle",
        LayoutType.TwoTextColumns => "twoTx",
        LayoutType.TitleAndVerticalText => "vertTx",
        LayoutType.PictureWithCaption => "picTx",
        _ => string.Empty
    };
}
