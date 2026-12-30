using System.Xml.Linq;
using Unchained.Ooxml.Drawing;

namespace Unchained.Pptx.Themes;

/// <summary>
///     The complete theme applied to a presentation, consisting of a colour scheme,
///     a font scheme, and a format scheme (fill, line, and effect style tiers).
/// </summary>
public sealed class PptxTheme
{
    /// <summary>The display name of the theme (e.g. "Office Theme").</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>The twelve-slot colour scheme; the Office colours by default.</summary>
    public ColorScheme Colors { get; set; } = new()
    {
        Dark1 = ColorSpec.FromRgb(0x00, 0x00, 0x00),
        Light1 = ColorSpec.FromRgb(0xFF, 0xFF, 0xFF),
        Dark2 = ColorSpec.FromRgb(0x44, 0x54, 0x6A),
        Light2 = ColorSpec.FromRgb(0xE7, 0xE6, 0xE6),
        Accent1 = ColorSpec.FromRgb(0x44, 0x72, 0xC4),
        Accent2 = ColorSpec.FromRgb(0xED, 0x7D, 0x31),
        Accent3 = ColorSpec.FromRgb(0xA5, 0xA5, 0xA5),
        Accent4 = ColorSpec.FromRgb(0xFF, 0xC0, 0x00),
        Accent5 = ColorSpec.FromRgb(0x5B, 0x9B, 0xD5),
        Accent6 = ColorSpec.FromRgb(0x70, 0xAD, 0x47),
        HyperlinkColor = ColorSpec.FromRgb(0x05, 0x63, 0xC1),
        FollowedHyperlinkColor = ColorSpec.FromRgb(0x95, 0x4F, 0x72)
    };

    /// <summary>The major and minor font sets for heading and body text.</summary>
    public FontScheme Fonts { get; set; } = new();

    /// <summary>The loaded font scheme, for what <see cref="Fonts" /> does not carry (panose, charset...); never modified.</summary>
    internal XElement? FontSchemeElement { get; set; }

    /// <summary>The loaded fill, line and effect styles, which are written back unchanged.</summary>
    internal XElement? FormatScheme { get; set; }

    /// <summary>What <see cref="FormatScheme" /> refers to by relationship id: the pictures of background fills.</summary>
    internal List<Unchained.Pptx.Shapes.RelatedPart> RelatedParts { get; set; } = [];
}
