using System.Xml.Linq;
using Unchained.Ooxml.Drawing;
using Unchained.Ooxml.Xml;
using Unchained.Pptx.Core.Xml;
using Unchained.Pptx.Parsing;
using Unchained.Pptx.Slides;

namespace Unchained.Pptx.Writing;

/// <summary>
///     Serializes a <see cref="SlideBackground" /> to <c>p:bg</c>, the first child of <c>p:cSld</c>.
/// </summary>
internal static class BackgroundWriter
{
    /// <summary>Returns the <c>p:bg</c> element, or <see langword="null" /> when the background is inherited.</summary>
    public static XElement? Write(SlideBackground background, IReadOnlySet<string>? written = null)
    {
        var raw = background.RawElement;
        var fill = background.Fill;
        var rawProperties = raw?.Element(PmlNames.BackgroundProperties);

        if (rawProperties == null)
        {
            // A theme reference (p:bgRef) is not in the model, so it stays until a fill is set.
            if (fill.Type == FillType.None)
                return raw == null ? null : LoadedFill.Detach(raw, written);

            return LoadedFill.Write(null, fill, written) is { } fillElement
                ? new XElement(
                    PmlNames.Background,
                    raw?.Attributes(),
                    new XElement(PmlNames.BackgroundProperties, fillElement, new XElement(DmlNames.Dml + "effectLst"))
                )
                : null;
        }

        var loaded = new SlideBackground();
        BackgroundParser.Parse(raw, loaded);
        if (fill.Type == FillType.None && loaded.Fill.Type != FillType.None)
            return null; // reset by the caller: inherit again

        var newFill = LoadedFill.Write(rawProperties, fill, written);
        if (newFill == null)
            return null;

        var copy = LoadedFill.Detach(raw!, written);
        var properties = copy.Element(PmlNames.BackgroundProperties)!;
        if (LoadedFill.Find(properties) is { } old)
            old.ReplaceWith(newFill);
        else
            properties.AddFirst(newFill);
        return copy;
    }
}
