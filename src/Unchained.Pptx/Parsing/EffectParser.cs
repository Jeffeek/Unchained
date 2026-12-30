using System.Xml.Linq;
using Unchained.Ooxml.Drawing;
using Unchained.Ooxml.Xml;
using Unchained.Pptx.Core.Xml;

namespace Unchained.Pptx.Parsing;

/// <summary>
///     Parses a DrawingML <c>&lt;a:effectLst&gt;</c> element into an <see cref="EffectFormat" />.
///     Angles are stored in OOXML 60,000ths of a degree; percentages in 1,000ths of a percent.
/// </summary>
internal static class EffectParser
{
    public static void Parse(XElement? spPr, EffectFormat effects)
    {
        var effectLst = spPr?.Element(DmlNames.EffectList);
        if (effectLst is null)
            return;

        if (effectLst.Element(DmlNames.OuterShadow) is { } outer)
            effects.OuterShadow = ParseOuterShadow(outer);
        if (effectLst.Element(DmlNames.InnerShadow) is { } inner)
            effects.InnerShadow = ParseInnerShadow(inner);
        if (effectLst.Element(DmlNames.Glow) is { } glow)
            effects.Glow = ParseGlow(glow);
        if (effectLst.Element(DmlNames.Reflection) is { } refl)
            effects.Reflection = ParseReflection(refl);
        if (effectLst.Element(DmlNames.SoftEdge) is { } soft)
            effects.SoftEdge = new SoftEdgeEffect { Radius = soft.GetAttrEmu(DmlNames.AttributeRadius) };
        if (effectLst.Element(DmlNames.Blur) is { } blur)
        {
            effects.Blur = new BlurEffect
            {
                Radius = blur.GetAttrEmu(DmlNames.AttributeRadius),
                GrowBounds = blur.GetAttrBool("grow") ?? true
            };
        }
    }

    private static OuterShadowEffect ParseOuterShadow(XElement el) => new()
    {
        Color = ColorParser.Parse(el),
        BlurRadius = el.GetAttrEmu(DmlNames.AttributeBlurRadius),
        Distance = el.GetAttrEmu(DmlNames.AttributeDistance),
        DirectionDegrees = AngleToDegrees(el.GetAttrInt(PmlNames.AttributeDirection)),
        ScaleHorizontalPercent = PercentOrDefault(el.GetAttrInt("sx"), 100),
        ScaleVerticalPercent = PercentOrDefault(el.GetAttrInt("sy"), 100),
        Alignment = el.GetAttr(DmlNames.AttributeAlignment, "tl"),
        RotateWithShape = el.GetAttrBool("rotWithShape") ?? false
    };

    private static InnerShadowEffect ParseInnerShadow(XElement el) => new()
    {
        Color = ColorParser.Parse(el),
        BlurRadius = el.GetAttrEmu(DmlNames.AttributeBlurRadius),
        Distance = el.GetAttrEmu(DmlNames.AttributeDistance),
        DirectionDegrees = AngleToDegrees(el.GetAttrInt(PmlNames.AttributeDirection))
    };

    private static GlowEffect ParseGlow(XElement el) => new()
    {
        Color = ColorParser.Parse(el),
        Radius = el.GetAttrEmu(DmlNames.AttributeRadius)
    };

    private static ReflectionEffect ParseReflection(XElement el) => new()
    {
        BlurRadius = el.GetAttrEmu(DmlNames.AttributeBlurRadius),
        StartOpacityPercent = PercentOrDefault(el.GetAttrInt("stA"), 100),
        EndOpacityPercent = PercentOrDefault(el.GetAttrInt("endA"), 0),
        Distance = el.GetAttrEmu(DmlNames.AttributeDistance),
        DirectionDegrees = AngleToDegrees(el.GetAttrInt(PmlNames.AttributeDirection))
    };

    private static double AngleToDegrees(int? sixtyThousandths) =>
        sixtyThousandths is { } v ? v / 60000.0 : 0.0;

    private static double PercentOrDefault(int? thousandthsPercent, double fallback) =>
        thousandthsPercent is { } v ? v / 1000.0 : fallback;
}
