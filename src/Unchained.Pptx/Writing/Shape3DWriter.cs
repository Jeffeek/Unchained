using System.Xml.Linq;
using Unchained.Ooxml.Drawing;
using Unchained.Ooxml.Xml;
using Unchained.Pptx.Core.Xml;

namespace Unchained.Pptx.Writing;

/// <summary>
///     Serializes a <see cref="Shape3DFormat" /> to a DrawingML <c>&lt;a:sp3d&gt;</c> element, or
///     <see langword="null" /> when no 3-D settings are present.
/// </summary>
internal static class Shape3DWriter
{
    private static readonly XNamespace A = DmlNames.Dml;

    public static XElement? Write(Shape3DFormat threeD)
    {
        if (threeD.IsEmpty)
            return null;

        var sp3D = new XElement(DmlNames.Shape3D);
        if (threeD.ExtrusionHeight.Value != 0)
            sp3D.Add(new XAttribute("extrusionH", threeD.ExtrusionHeight.Value));
        if (threeD.ContourWidth.Value != 0)
            sp3D.Add(new XAttribute("contourW", threeD.ContourWidth.Value));
        if (!string.IsNullOrEmpty(threeD.Material))
            sp3D.Add(new XAttribute(PmlNames.AttributePrstMaterial, threeD.Material));

        if (threeD.TopBevel is { } bt)
            sp3D.Add(WriteBevel("bevelT", bt));
        if (threeD.BottomBevel is { } bb)
            sp3D.Add(WriteBevel("bevelB", bb));
        if (threeD.ExtrusionColor is { } ec)
            sp3D.Add(new XElement(DmlNames.ExtrusionColor, ColorWriter.Write(ec)));
        if (threeD.ContourColor is { } cc)
            sp3D.Add(new XElement(DmlNames.ContourColor, ColorWriter.Write(cc)));

        return sp3D;
    }

    private static XElement WriteBevel(string name, BevelFormat bevel) =>
        new(
            A + name,
            new XAttribute(PmlNames.AttributeWidthPx, bevel.Width.Value),
            new XAttribute(PmlNames.AttributeHeightPx, bevel.Height.Value),
            new XAttribute(DmlNames.AttributePreset, bevel.Preset)
        );
}
