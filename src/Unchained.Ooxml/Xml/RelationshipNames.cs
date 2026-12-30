using System.Xml.Linq;

namespace Unchained.Ooxml.Xml;

/// <summary>
///     Relationship element and attribute names shared by the OOXML formats.
/// </summary>
internal static class RelationshipNames
{
    public static readonly XNamespace OfficeDocument = OoxmlNamespaces.OfficeDocument;
    public static readonly XNamespace Package = OoxmlNamespaces.PackageRelationships;

    /// <summary>The <c>cs</c> XML name.</summary>
    public static readonly XName DiagramColors = OfficeDocument + "cs";

    /// <summary>The <c>dm</c> XML name.</summary>
    public static readonly XName DiagramData = OfficeDocument + "dm";

    /// <summary>The <c>lo</c> XML name.</summary>
    public static readonly XName DiagramLayout = OfficeDocument + "lo";

    /// <summary>The <c>qs</c> XML name.</summary>
    public static readonly XName DiagramQuickStyle = OfficeDocument + "qs";

    /// <summary>The <c>embed</c> XML name.</summary>
    public static readonly XName Embed = OfficeDocument + "embed";

    /// <summary>The <c>id</c> XML name.</summary>
    public static readonly XName Id = OfficeDocument + "id";

    /// <summary>The <c>Relationship</c> XML name.</summary>
    public static readonly XName Relationship = Package + "Relationship";

    /// <summary>The prefix of generated relationship ids.</summary>
    public const string IdPrefix = "rId";
}
