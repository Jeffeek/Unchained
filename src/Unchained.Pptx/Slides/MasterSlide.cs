using System.Xml.Linq;
using Unchained.Pptx.Shapes;
using Unchained.Pptx.Themes;

namespace Unchained.Pptx.Slides;

/// <summary>
///     A slide master — the top-level template that defines the default theme, background,
///     and layout set for all slides that use it.
/// </summary>
public sealed class MasterSlide
{
    /// <summary>Default display name for a newly-created slide master.</summary>
    public const string DefaultName = "Office Theme";

    /// <summary>Initialises a new master with an empty, owner-linked layout collection.</summary>
    public MasterSlide() => Layouts = new SlideLayoutCollection { Owner = this };

    /// <summary>The display name of the master (e.g. "Office Theme").</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>The layouts defined for this master.</summary>
    public SlideLayoutCollection Layouts { get; }

    /// <summary>Shapes placed on this master (logos, backgrounds, decorative elements).</summary>
    public ShapeCollection Shapes { get; } = new();

    /// <summary>The background applied to this master.</summary>
    public SlideBackground Background { get; } = new();

    /// <summary>The theme (colours, fonts, effects) applied to this master.</summary>
    public PptxTheme Theme { get; set; } = new();

    /// <summary>
    ///     The OPC part URI of this master (e.g. <c>/ppt/slideMasters/slideMaster1.xml</c>).
    ///     Used internally by the writer.
    /// </summary>
    internal string PartUri { get; set; } = string.Empty;

    /// <summary>The id of this master, assigned on save. The ids after it belong to its layouts.</summary>
    internal uint MasterId { get; set; }

    /// <summary>The relationship ID of this master within the presentation relationships.</summary>
    internal string RelationshipId { get; set; } = string.Empty;

    /// <summary>Raw XML preserved for elements not yet modelled (round-trip safety).</summary>
    internal XElement? RawElement { get; set; }

    /// <summary>What <see cref="RawElement" /> refers to by relationship id, e.g. pictures.</summary>
    internal List<RelatedPart> RelatedParts { get; set; } = [];
}
