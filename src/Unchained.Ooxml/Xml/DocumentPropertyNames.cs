using System.Xml.Linq;

namespace Unchained.Ooxml.Xml;

/// <summary>
///     Element names of the core and extended document properties parts.
/// </summary>
internal static class DocumentPropertyNames
{
    public static readonly XNamespace CoreProperties = "http://schemas.openxmlformats.org/package/2006/metadata/core-properties";
    public static readonly XNamespace DublinCore = OoxmlNamespaces.DublinCore;
    public static readonly XNamespace DublinTerms = OoxmlNamespaces.DublinTerms;
    public static readonly XNamespace ExtendedProperties = "http://schemas.openxmlformats.org/officeDocument/2006/extended-properties";

    /// <summary>The <c>creator</c> XML name.</summary>
    public static readonly XName Creator = DublinCore + "creator";

    /// <summary>The <c>description</c> XML name.</summary>
    public static readonly XName Description = DublinCore + "description";

    /// <summary>The <c>subject</c> XML name.</summary>
    public static readonly XName Subject = DublinCore + "subject";

    /// <summary>The <c>title</c> XML name.</summary>
    public static readonly XName Title = DublinCore + "title";

    /// <summary>The <c>created</c> XML name.</summary>
    public static readonly XName Created = DublinTerms + "created";

    /// <summary>The <c>modified</c> XML name.</summary>
    public static readonly XName Modified = DublinTerms + "modified";

    /// <summary>The <c>Application</c> XML name.</summary>
    public static readonly XName Application = ExtendedProperties + "Application";

    /// <summary>The <c>Company</c> XML name.</summary>
    public static readonly XName Company = ExtendedProperties + "Company";

    /// <summary>The <c>Manager</c> XML name.</summary>
    public static readonly XName Manager = ExtendedProperties + "Manager";

    /// <summary>The <c>category</c> XML name.</summary>
    public static readonly XName Category = CoreProperties + "category";

    /// <summary>The <c>contentStatus</c> XML name.</summary>
    public static readonly XName ContentStatus = CoreProperties + "contentStatus";

    /// <summary>The <c>keywords</c> XML name.</summary>
    public static readonly XName Keywords = CoreProperties + "keywords";

    /// <summary>The <c>lastModifiedBy</c> XML name.</summary>
    public static readonly XName LastModifiedBy = CoreProperties + "lastModifiedBy";

    /// <summary>The <c>revision</c> XML name.</summary>
    public static readonly XName Revision = CoreProperties + "revision";
}
