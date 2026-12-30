using System.Xml.Linq;
using Unchained.Ooxml;
using Unchained.Ooxml.Charts;
using Unchained.Ooxml.Xml;
using Unchained.Pptx.Core.Xml;
using Unchained.Pptx.Parsing;
using Unchained.Pptx.Shapes;

namespace Unchained.Pptx.Writing;

/// <summary>
///     Serializes <c>&lt;p:nvPr&gt;</c>, which holds the placeholder reference of a shape.
/// </summary>
internal static class PlaceholderWriter
{
    /// <summary>
    ///     Returns the <c>p:nvPr</c> of <paramref name="shape" />: the loaded one, with <c>p:ph</c> changed
    ///     where <see cref="Shape.PlaceholderType" /> or <see cref="Shape.PlaceholderIndex" /> was edited.
    ///     Media and custom data references are left out, as their relationships are not written.
    /// </summary>
    public static XElement WriteApplicationProperties(Shape shape, IReadOnlySet<string>? written = null)
    {
        var raw = shape.RawElement?.Elements().Elements(PmlNames.ApplicationNonVisualProperties).FirstOrDefault();
        var nvPr = raw is null ? new XElement(PmlNames.ApplicationNonVisualProperties) : new XElement(raw);
        RemoveRelationshipReferences(nvPr, written);

        var ph = nvPr.Element(PmlNames.Placeholder);
        var loadedType = ph is null ? PlaceholderType.None : ShapeParser.ParsePlaceholderType(ph.GetAttr(PmlNames.AttributeType));
        var loadedIndex = ph?.GetAttrInt(CmlNames.AttributeIndex);

        if (shape.PlaceholderType == PlaceholderType.None)
        {
            ph?.Remove();
            return nvPr;
        }

        if (ph is null)
        {
            ph = new XElement(PmlNames.Placeholder);
            nvPr.AddFirst(ph); // p:ph is the first child of p:nvPr
        }

        if (shape.PlaceholderType != loadedType)
            ph.SetAttributeValue(PmlNames.AttributeType, TypeToString(shape));

        if (shape.PlaceholderIndex != loadedIndex)
            ph.SetAttributeValue(CmlNames.AttributeIndex, shape.PlaceholderIndex is >= 0 ? shape.PlaceholderIndex : null);

        return nvPr;
    }

    // Removes whole entries (a:videoFile, p:custDataLst, a p:ext holding p14:media), not just the id.
    private static void RemoveRelationshipReferences(XElement nvPr, IReadOnlySet<string>? written)
    {
        var extLst = nvPr.Element(PmlNames.Pml + "extLst");
        nvPr.Elements()
            .Where(e => e != extLst)
            .Concat(extLst?.Elements() ?? [])
            .Where(e => e.DescendantsAndSelf().Any(d => TextWriter.HasLostRelationship(d, written)))
            .ToList()
            .Remove();

        if (extLst is { HasElements: false })
            extLst.Remove();
    }

    // Null means no type attribute, which is the generic content placeholder.
    private static string? TypeToString(Shape shape) => shape.PlaceholderType switch
    {
        PlaceholderType.Title => "title",
        PlaceholderType.CenteredTitle => "ctrTitle",
        PlaceholderType.Subtitle => "subTitle",
        PlaceholderType.Body => "body",
        PlaceholderType.Object => "obj",
        PlaceholderType.Date => "dt",
        PlaceholderType.Footer => "ftr",
        PlaceholderType.SlideNumber => "sldNum",
        PlaceholderType.Header => "hdr",
        // The model has one value for every typed content placeholder, so the shape decides which.
        PlaceholderType.Media => shape switch
        {
            PictureShape => "pic",
            ChartShape => "chart",
            TableShape => "tbl",
            SmartArtShape => "dgm",
            _ => "media"
        },
        _ => null
    };
}
