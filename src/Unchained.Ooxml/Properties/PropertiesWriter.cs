using System.Globalization;
using System.Xml.Linq;
using Unchained.Ooxml.Opc;
using Unchained.Ooxml.Xml;

namespace Unchained.Ooxml.Properties;

/// <summary>
///     Writes the OPC core properties (<c>docProps/core.xml</c>) and extended app properties
///     (<c>docProps/app.xml</c>) from an <see cref="OoXmlCoreProperties" /> instance,
///     creating the parts and their package relationships when absent.
/// </summary>
internal static class PropertiesWriter
{
    private const string CoreUri = "/docProps/core.xml";
    private const string AppUri = "/docProps/app.xml";

    // ── Relationship types ─────────────────

    private const string CoreRelType = "http://schemas.openxmlformats.org/package/2006/relationships/metadata/core-properties";
    private const string AppRelType = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/extended-properties";

    // ── XML namespaces ─────────────────────────────────────────────────────────

    private static readonly XNamespace Cp = DocumentPropertyNames.CoreProperties;
    private static readonly XNamespace Dc = OoxmlNamespaces.DublinCore;
    private static readonly XNamespace Dcterms = OoxmlNamespaces.DublinTerms;
    private static readonly XNamespace Xsi = OoxmlNamespaces.XmlSchemaInstance;
    private static readonly XNamespace Ep = "http://schemas.openxmlformats.org/officeDocument/2006/extended-properties";

    /// <summary>
    ///     Writes core properties to <c>docProps/core.xml</c> and, when <paramref name="writeApp" /> is
    ///     provided, writes extended app properties to <c>docProps/app.xml</c>.
    /// </summary>
    public static void Write(OpcPackage package, OoXmlCoreProperties props, Action<OpcPackage, OoXmlCoreProperties>? writeApp = null)
    {
        WriteCore(package, props);
        writeApp?.Invoke(package, props);
    }

    /// <summary>
    ///     Writes the properties that differ from <paramref name="loaded" /> into the parts of
    ///     <paramref name="package" />, which keep everything else. Returns false when there are none.
    /// </summary>
    public static bool Update(OpcPackage package, OoXmlCoreProperties loaded, OoXmlCoreProperties props, string defaultAppName) =>
        Update(package, CoreRelType, CoreUri, OoxmlContentTypes.CoreProperties, CreateCore(loaded), CreateCore(props))
        | Update(package, AppRelType, AppUri, OoxmlContentTypes.ExtendedProperties, CreateApp(loaded, defaultAppName), CreateApp(props, defaultAppName));

    private static bool Update(OpcPackage package, string relType, string uri, string contentType, XElement loaded, XElement now)
    {
        var names = loaded.Elements().Concat(now.Elements()).Select(static e => e.Name).Distinct()
            .Where(name => !XNode.DeepEquals(loaded.Element(name), now.Element(name)))
            .ToList();
        if (names.Count == 0)
            return false;

        var relationship = package.PackageRelationships.FirstOrDefault(r => r.RelationshipType.Equals(relType, StringComparison.Ordinal));
        if (relationship == null || package.TryGetPart(relationship.TargetUri) is not { } part)
        {
            _ = package.AddOrReplacePart(uri, contentType, now.ToPartBytes());
            package.EnsurePackageRelationship(relType, uri.TrimStart('/'));
            return true;
        }

        var root = OoXmlHelper.ParseXml(part.Data).Root!;
        foreach (var name in names)
        {
            root.Element(name)?.Remove();
            root.Add(now.Element(name)); // the schemas allow any order
        }

        part.Data = root.ToPartBytes();
        return true;
    }

    private static void WriteCore(OpcPackage package, OoXmlCoreProperties props)
    {
        _ = package.AddOrReplacePart(CoreUri, OoxmlContentTypes.CoreProperties, CreateCore(props).ToPartBytes());
        package.EnsurePackageRelationship(CoreRelType, "docProps/core.xml");
    }

    private static XElement CreateCore(OoXmlCoreProperties props)
    {
        var root = new XElement(
            Cp + "coreProperties",
            new XAttribute(XNamespace.Xmlns + "cp", Cp.NamespaceName),
            new XAttribute(XNamespace.Xmlns + "dc", Dc.NamespaceName),
            new XAttribute(XNamespace.Xmlns + "dcterms", Dcterms.NamespaceName),
            new XAttribute(XNamespace.Xmlns + "xsi", Xsi.NamespaceName)
        );

        AddIfPresent(root, DocumentPropertyNames.Title, props.Title);
        AddIfPresent(root, DocumentPropertyNames.Subject, props.Subject);
        AddIfPresent(root, DocumentPropertyNames.Creator, props.Author);
        AddIfPresent(root, DocumentPropertyNames.Keywords, props.Keywords);
        AddIfPresent(root, DocumentPropertyNames.Description, props.Description);
        AddIfPresent(root, DocumentPropertyNames.LastModifiedBy, props.LastModifiedBy);
        AddIfPresent(root, DocumentPropertyNames.Category, props.Category);
        AddIfPresent(root, DocumentPropertyNames.ContentStatus, props.ContentStatus);
        AddIfPresent(root, DocumentPropertyNames.Revision, props.Revision?.ToString(CultureInfo.InvariantCulture));
        AddDate(root, DocumentPropertyNames.Created, props.Created);
        AddDate(root, DocumentPropertyNames.Modified, props.Modified);
        AddDate(root, Cp + "lastPrinted", props.LastPrinted);

        return root;
    }

    private static void AddIfPresent(XContainer root, XName name, string? value)
    {
        if (!string.IsNullOrEmpty(value))
            root.Add(new XElement(name, value));
    }

    private static void AddDate(XContainer root, XName name, DateTimeOffset? value)
    {
        if (value is null)
            return;

        root.Add(
            new XElement(
                name,
                new XAttribute(Xsi + "type", "dcterms:W3CDTF"),
                value.Value.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture)
            )
        );
    }

    /// <summary>
    ///     Writes the extended app properties (<c>docProps/app.xml</c>) from an
    ///     <see cref="OoXmlCoreProperties" /> instance, creating the part and its package
    ///     relationship when absent.
    /// </summary>
    public static void WriteApp(OpcPackage package, OoXmlCoreProperties props, string defaultAppName)
    {
        _ = package.AddOrReplacePart(AppUri, OoxmlContentTypes.ExtendedProperties, CreateApp(props, defaultAppName).ToPartBytes());
        package.EnsurePackageRelationship(AppRelType, "docProps/app.xml");
    }

    private static XElement CreateApp(OoXmlCoreProperties props, string defaultAppName)
    {
        var root = new XElement(
            Ep + "Properties",
            new XAttribute("xmlns", Ep.NamespaceName)
        );

        AddIfPresent(root, DocumentPropertyNames.Application, props.ApplicationName ?? defaultAppName);
        AddIfPresent(root, DocumentPropertyNames.Company, props.Company);
        AddIfPresent(root, DocumentPropertyNames.Manager, props.Manager);

        return root;
    }
}
