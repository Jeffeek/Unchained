using DocumentFormat.OpenXml.Packaging;
using Unchained.Ooxml.Opc;
using Unchained.Pptx.Core.Xml;
using Unchained.Pptx.Shapes;

namespace Unchained.Pptx.Parsing;

/// <summary>
///     Captures what a part refers to, for parts whose XML is saved as it was loaded.
/// </summary>
internal static class RelatedPartReader
{
    // Charts on a layout with a drawing that has pictures are the deepest real case; also ends cycles.
    private const int MaxDepth = 4;

    // The writer creates these relationships itself.
    private static readonly HashSet<string> OwnRelationshipTypes = new(StringComparer.Ordinal)
    {
        PmlNames.RelTypeTheme, PmlNames.RelTypeSlideMaster, PmlNames.RelTypeSlideLayout, PmlNames.RelTypeNotesSlide, PmlNames.RelTypeNotesMaster
    };

    /// <summary>Reads what <paramref name="part" /> refers to.</summary>
    public static List<RelatedPart> Read(OpcPackage package, OpcPart part, int depth = 0)
    {
        var result = new List<RelatedPart>();
        foreach (var relationship in part.Relationships.Where(static r => !OwnRelationshipTypes.Contains(r.RelationshipType)))
        {
            if (relationship.IsExternal)
            {
                result.Add(External(relationship.Id, relationship.RelationshipType, relationship.TargetUri));
                continue;
            }

            var uri = part.ResolveUri(relationship.TargetUri);
            if (relationship.RelationshipType == PmlNames.RelTypeSlide)
            {
                result.Add(SlideJump(relationship.Id, uri));
                continue;
            }

            if (package.TryGetPart(uri) is not { } target)
                continue;

            result.Add(
                new RelatedPart
                {
                    RelationshipId = relationship.Id,
                    RelationshipType = relationship.RelationshipType,
                    Target = uri,
                    ContentType = target.ContentType,
                    Data = target.Data,
                    RelatedParts = depth < MaxDepth ? Read(package, target, depth + 1) : []
                }
            );
        }

        return result;
    }

    /// <summary>The same for a part opened with the Open XML SDK.</summary>
    public static List<RelatedPart> Read(OpenXmlPart part, int depth = 0)
    {
        var result = new List<RelatedPart>();
        foreach (var (id, target) in part.Parts.Select(static p => (p.RelationshipId, p.OpenXmlPart))
                     .Where(static p => !OwnRelationshipTypes.Contains(p.OpenXmlPart.RelationshipType)))
        {
            if (target is SlidePart)
            {
                result.Add(SlideJump(id, target.Uri.ToString()));
                continue;
            }

            using var stream = target.GetStream();
            using var data = new MemoryStream();
            stream.CopyTo(data);
            result.Add(
                new RelatedPart
                {
                    RelationshipId = id,
                    RelationshipType = target.RelationshipType,
                    Target = target.Uri.ToString(),
                    ContentType = target.ContentType,
                    Data = data.ToArray(),
                    RelatedParts = depth < MaxDepth ? Read(target, depth + 1) : []
                }
            );
        }

        result.AddRange(part.ExternalRelationships.Select(static r => External(r.Id, r.RelationshipType, r.Uri.ToString())));
        result.AddRange(
            part.HyperlinkRelationships.Where(static r => r.IsExternal)
                .Select(static r => External(r.Id, r.RelationshipType, r.Uri.ToString()))
        );
        return result;
    }

    private static RelatedPart External(string id, string type, string target) =>
        new() { RelationshipId = id, RelationshipType = type, IsExternal = true, Target = target };

    private static RelatedPart SlideJump(string id, string uri) =>
        new() { RelationshipId = id, RelationshipType = PmlNames.RelTypeSlide, Target = uri };
}
