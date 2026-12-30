using System.Xml.Linq;
using Unchained.Pptx.Core.Xml;
using Unchained.Pptx.Slides;

namespace Unchained.Pptx.Parsing;

/// <summary>
///     Reads a <c>p:bg</c> element into a <see cref="SlideBackground" /> and keeps it for the writer.
/// </summary>
internal static class BackgroundParser
{
    /// <summary>Reads <paramref name="bg" />; does nothing when the part declares no background.</summary>
    public static void Parse(XElement? bg, SlideBackground background)
    {
        background.RawElement = bg;
        if (bg?.Element(PmlNames.BackgroundProperties) is { } properties)
            FillParser.Parse(properties, background.Fill);
    }
}
