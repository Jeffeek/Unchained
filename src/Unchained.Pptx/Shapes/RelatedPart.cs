using Unchained.Pptx.Slides;

namespace Unchained.Pptx.Shapes;

/// <summary>
///     A part or external target that a loaded part refers to by relationship id: the workbook of a chart,
///     the pictures of a master, layout or theme. Captured at load, because the referring XML is saved as it
///     was loaded and its ids have to keep resolving.
/// </summary>
internal sealed class RelatedPart
{
    /// <summary>The relationship ID within the referring part's relationships (e.g. <c>rId1</c>).</summary>
    internal string RelationshipId { get; init; } = string.Empty;

    /// <summary>The OPC relationship type URI (e.g. package/relationships/oleObject).</summary>
    internal string RelationshipType { get; init; } = string.Empty;

    /// <summary><see langword="true" /> when the target is external (TargetMode="External").</summary>
    internal bool IsExternal { get; init; }

    /// <summary>
    ///     For internal parts, the absolute source part URI (used only to derive a name on write).
    ///     For external relationships, the verbatim external target.
    /// </summary>
    internal string Target { get; init; } = string.Empty;

    /// <summary>The MIME content type of the referenced part (empty for external targets).</summary>
    internal string ContentType { get; init; } = string.Empty;

    /// <summary>The raw bytes of the referenced part (<see langword="null" /> for external targets and slides).</summary>
    internal byte[]? Data { get; init; }

    /// <summary>What the referenced part itself refers to.</summary>
    internal List<RelatedPart> RelatedParts { get; init; } = [];

    /// <summary>
    ///     <see langword="true" /> for a jump to a slide of another presentation, which is written only when
    ///     <see cref="TargetSlide" /> is a copy of that slide in this one.
    /// </summary>
    internal bool IsForeign { get; private init; }

    /// <summary>The slide that a jump leads to when it is not the one named by <see cref="Target" />.</summary>
    internal Slide? TargetSlide { get; private init; }

    /// <summary>A copy of this slide jump for another presentation, or one that leads to <paramref name="target" />.</summary>
    internal RelatedPart Jump(Slide? target, bool isForeign) =>
        new()
        {
            RelationshipId = RelationshipId,
            RelationshipType = RelationshipType,
            Target = Target,
            IsForeign = isForeign,
            TargetSlide = target
        };
}
