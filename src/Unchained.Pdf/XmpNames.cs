using System.Xml.Linq;

namespace Unchained.Pdf;

/// <summary>
///     RDF and PDF/A element names used in XMP metadata packets.
/// </summary>
internal static class XmpNames
{
    public static readonly XNamespace RdfNamespace = "http://www.w3.org/1999/02/22-rdf-syntax-ns#";
    public static readonly XNamespace PdfAId = "http://www.aiim.org/pdfa/ns/id/";

    /// <summary>The <c>conformance</c> XML name.</summary>
    public static readonly XName PdfAConformance = PdfAId + "conformance";

    /// <summary>The <c>part</c> XML name.</summary>
    public static readonly XName PdfAPart = PdfAId + "part";

    /// <summary>The <c>about</c> XML name.</summary>
    public static readonly XName About = RdfNamespace + "about";

    /// <summary>The <c>Description</c> XML name.</summary>
    public static readonly XName Description = RdfNamespace + "Description";

    /// <summary>The <c>li</c> XML name.</summary>
    public static readonly XName ListItem = RdfNamespace + "li";

    /// <summary>The <c>RDF</c> XML name.</summary>
    public static readonly XName Rdf = RdfNamespace + "RDF";

    /// <summary>The <c>Seq</c> XML name.</summary>
    public static readonly XName Sequence = RdfNamespace + "Seq";
}
