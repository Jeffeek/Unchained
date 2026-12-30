using System.Xml.Linq;
using Unchained.Ooxml.Drawing;
using Unchained.Pptx.Core.Xml;

namespace Unchained.Pptx.Slides;

/// <summary>
///     The background of a slide, master, or layout — defines whether the background
///     is filled with a colour, gradient, or picture.
/// </summary>
public sealed class SlideBackground
{
    /// <summary>
    ///     The fill applied to the slide background.
    ///     By default this is <see cref="FillType.None" />, meaning the background
    ///     is inherited from the slide master.
    /// </summary>
    public FillFormat Fill { get; } = new();

    /// <summary>The loaded <c>p:bg</c> element; never modified.</summary>
    internal XElement? RawElement { get; set; }

    /// <summary>Takes over the background of <paramref name="source" />. Only a picture fill is copied; other settings are shared.</summary>
    internal void CopyFrom(SlideBackground source)
    {
        RawElement = source.RawElement;
        Fill.Type = source.Fill.Type;
        Fill.Solid = source.Fill.Solid;
        Fill.Gradient = source.Fill.Gradient;
        Fill.Pattern = source.Fill.Pattern;
        Fill.Picture = source.Fill.Picture is { } picture
            ? new PictureFill { Image = picture.Image, StretchMode = picture.StretchMode, RelationshipId = picture.RelationshipId }
            : null;
    }

    // A p:bgRef is not modelled, but it still overrides the backgrounds it would otherwise inherit.
    internal bool IsThemeReference => RawElement?.Element(PmlNames.BackgroundReference) != null;
}
