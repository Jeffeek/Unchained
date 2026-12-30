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

    // A p:bgRef is not modelled, but it still overrides the backgrounds it would otherwise inherit.
    internal bool IsThemeReference => RawElement?.Element(PmlNames.BackgroundReference) != null;
}
