using System.Xml.Linq;
using Unchained.Ooxml.Drawing;
using Unchained.Ooxml.Xml;
using Unchained.Pptx.Core.Xml;

namespace Unchained.Pptx.Parsing;

/// <summary>
///     Parses the DrawingML <c>&lt;a:sp3d&gt;</c> 3-D format element into a <see cref="Shape3DFormat" />.
/// </summary>
internal static class Shape3DParser
{
    private static readonly XNamespace A = DmlNames.Dml;

    public static void Parse(XElement? spPr, Shape3DFormat threeD)
    {
        var sp3D = spPr?.Element(DmlNames.Shape3D);
        if (sp3D is null)
            return;

        threeD.ExtrusionHeight = sp3D.GetAttrEmu("extrusionH");
        threeD.ContourWidth = sp3D.GetAttrEmu("contourW");
        threeD.Material = sp3D.GetAttr(PmlNames.AttributePrstMaterial);

        if (sp3D.Element(A + "bevelT") is { } bt)
            threeD.TopBevel = ParseBevel(bt);
        if (sp3D.Element(A + "bevelB") is { } bb)
            threeD.BottomBevel = ParseBevel(bb);
        if (sp3D.Element(DmlNames.ExtrusionColor) is { } ec)
            threeD.ExtrusionColor = ColorParser.Parse(ec);
        if (sp3D.Element(DmlNames.ContourColor) is { } cc)
            threeD.ContourColor = ColorParser.Parse(cc);
    }

    private static BevelFormat ParseBevel(XElement el) => new()
    {
        Width = el.GetAttrEmu(PmlNames.AttributeWidthPx),
        Height = el.GetAttrEmu(PmlNames.AttributeHeightPx),
        Preset = el.GetAttr(DmlNames.AttributePreset, "circle")
    };
}
