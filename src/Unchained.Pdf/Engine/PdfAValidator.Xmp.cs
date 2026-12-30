using System.Globalization;
using System.Text;
using System.Xml.Linq;
using Unchained.Pdf.Content;
using Unchained.Pdf.Core;
using Unchained.Pdf.Document;
using Unchained.Pdf.Engine.PageResources;
using Unchained.Pdf.Models;
using Unchained.Pdf.Parsing.Filters;

namespace Unchained.Pdf.Engine;

// The XMP metadata (ISO 19005-1 §6.7, ISO 19005-2 §6.6).
internal static partial class PdfAValidator
{
    private const string PdfAExtension = "http://www.aiim.org/pdfa/ns/extension/";
    private static readonly XNamespace Schema = "http://www.aiim.org/pdfa/ns/schema#";
    private static readonly XNamespace Property = "http://www.aiim.org/pdfa/ns/property#";
    private static readonly XNamespace ValueType = "http://www.aiim.org/pdfa/ns/type#";

    // The properties that XMP 2004 and, for part 2, XMP 2005 define. The mark tells the container: * Bag, + Seq, ~ Alt, = any.
    private static readonly Dictionary<string, char> Part1Properties = ReadProperties(
        ("http://purl.org/dc/elements/1.1/", "contributor* coverage creator+ date+ description~ format identifier language* publisher* relation* rights~ source subject* title~ type*"),
        ("http://ns.adobe.com/xap/1.0/", "Advisory* BaseURL CreateDate CreatorTool Identifier* MetadataDate ModifyDate Nickname Thumbnails~"),
        ("http://ns.adobe.com/xap/1.0/bj/", "JobRef*"),
        ("http://ns.adobe.com/xap/1.0/mm/", "DerivedFrom= DocumentID History+ InstanceID LastURL ManageTo ManageUI ManagedFrom= Manager ManagerVariant RenditionClass RenditionOf= RenditionParams SaveID VersionID Versions+"),
        ("http://ns.adobe.com/xap/1.0/rights/", "Certificate Marked Owner* UsageTerms~ WebStatement"),
        ("http://ns.adobe.com/xap/1.0/t/pg/", "MaxPageSize= NPages"),
        ("http://ns.adobe.com/pdf/1.3/", "Keywords PDFVersion Producer"),
        ("http://ns.adobe.com/photoshop/1.0/", "AuthorsPosition CaptionWriter Category City Country Credit DateCreated Headline Instructions Source State SupplementalCategories= TransmissionReference Urgency"),
        ("http://www.aiim.org/pdfa/ns/id/", "part conformance amd")
    );

    private static readonly Dictionary<string, char> Part2Properties = new(
        Part1Properties.Concat(
            ReadProperties(
                ("http://ns.adobe.com/xap/1.0/", "Label Rating"),
                ("http://ns.adobe.com/xap/1.0/t/pg/", "Colorants+ Fonts* PlateNames+"),
                ("http://www.aiim.org/pdfa/ns/id/", "corr")
            )
        ),
        StringComparer.Ordinal
    );

    // The types that a property of an extension schema can have without declaring them.
    private static readonly HashSet<string> ValueTypes =
    [
        with(StringComparer.OrdinalIgnoreCase),
        "agentname", "boolean", "cfapattern", "date", "devicesettings", "dimensions", "flash", "gpscoordinate", "integer", "job", "lang alt", "locale", "mimetype", "oecf/sfr",
        "propername", "rational", "real", "renditionclass", "resourceevent", "resourceref", "text", "thumbnail", "uri", "url", "version", "xpath"
    ];

    private static readonly string[] Part2ValueTypes = ["beatsplicestretch", "colorant", "font", "marker", "media", "projectlink", "resamplestretch", "time", "timecode", "timescalestretch"];

    private static Dictionary<string, char> ReadProperties(params ReadOnlySpan<(string Namespace, string Names)> schemas)
    {
        var result = new Dictionary<string, char>(StringComparer.Ordinal);
        foreach (var (space, names) in schemas)
        {
            foreach (var name in names.Split(' '))
                result[space + " " + name.TrimEnd('*', '+', '~', '=')] = name[^1] is '*' or '+' or '~' or '=' ? name[^1] : ' ';
        }

        return result;
    }

    private static void CheckXmpMetadata(PdfDocumentCore core, PdfAProfile profile, ICollection<PdfAViolation> v)
    {
        var metaStream = core.ResolveStream(core.Catalog[PdfName.Metadata]);

        if (metaStream is null)
        {
            v.Add(E("6.7.2", "Catalog is missing required /Metadata XMP stream."));
            return;
        }

        var isPart1 = profile is PdfAProfile.PdfA1A or PdfAProfile.PdfA1B;
        if (isPart1 && core.ResolveAny(metaStream.Dictionary[PdfName.Filter]) is PdfName or PdfArray { Count: > 0 })
            v.Add(E("6.7.2", "The /Metadata stream of the catalog must not be filtered."));

        string xmp;
        try
        {
            xmp = Encoding.UTF8.GetString(StreamFilters.Decode(metaStream).Span).TrimStart('\uFEFF');
        }
        catch
        {
            v.Add(E("6.7.2", "Could not decode /Metadata stream."));
            return;
        }

        // Check pdfaid namespace properties
        try
        {
            var doc = XDocument.Parse(xmp);
            XNamespace pdfaidNs = "http://www.aiim.org/pdfa/ns/id/";

            var part = Find(pdfaidNs + "part")?.Trim();
            var conf = Find(pdfaidNs + "conformance")?.Trim();

            var expectedPart = profile switch
            {
                PdfAProfile.PdfA1B or PdfAProfile.PdfA1A => "1",
                PdfAProfile.PdfA2B or PdfAProfile.PdfA2U => "2",
                PdfAProfile.PdfA3B => "3",
                _ => "1"
            };
            var expectedConf = profile switch
            {
                PdfAProfile.PdfA1A => "A",
                PdfAProfile.PdfA2U => "U",
                _ => "B"
            };

            if (part is null)
                v.Add(E("6.7.2", "XMP metadata is missing required pdfaid:part property."));
            else if (part != expectedPart)
                v.Add(E("6.7.2", $"pdfaid:part is '{part}' but expected '{expectedPart}' for {profile}."));

            // A file of level A meets the levels below it too.
            if (conf is null)
                v.Add(E("6.7.2", "XMP metadata is missing required pdfaid:conformance property."));
            else if (conf != expectedConf && conf != "A")
                v.Add(E("6.7.2", $"pdfaid:conformance is '{conf}' but expected '{expectedConf}' for {profile}."));

            if (doc.Root?.DescendantsAndSelf().Any(e => (e.Name.Namespace == pdfaidNs && e.GetPrefixOfNamespace(pdfaidNs) != "pdfaid") ||
                                                        e.Attributes().Any(a => !a.IsNamespaceDeclaration && a.Name.Namespace == pdfaidNs && e.GetPrefixOfNamespace(pdfaidNs) != "pdfaid")) == true)
                v.Add(E("6.7.11", "The properties of the PDF/A identification have to use the prefix 'pdfaid'."));

            // §6.7.5 — the packet header has no bytes or encoding attributes.
            if (doc.Nodes().OfType<XProcessingInstruction>().Any(static p => p.Target == "xpacket" && (p.Data.Contains("bytes=") || p.Data.Contains("encoding="))))
                v.Add(E("6.7.5", "The header of the XMP packet must not have the attributes 'bytes' or 'encoding'."));

            CheckProperties(doc, isPart1, v);

            // §6.7.3 — /Info and the metadata say the same.
            if (expectedPart == "1" && core.Info is { } info)
            {
                foreach (var (key, name) in PdfAConverter.InfoProperties)
                {
                    if (core.ResolveAny(info[key]) is not PdfString entry)
                        continue;

                    var (said, found) = (entry.ToText(), Find(name));
                    var items = name.Namespace == PdfAConverter.DublinCore ? doc.Descendants(name).Descendants(PdfAConverter.Rdf + "li").Take(2).ToList() : [];
                    if (items.Count > 0)
                        found = items[0].Value;
                    // "Z" means universal time, whatever offset follows it (ISO 32000-1 §7.9.4).
                    // A date that only /Info has is let pass.
                    if (PdfDate.Parse(said) is { } date && key.EndsWith("Date", StringComparison.Ordinal)
                            ? found is not null && (!DateTimeOffset.TryParse(found, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var other) || other != (said.Contains('Z') ? new DateTimeOffset(date.DateTime, TimeSpan.Zero) : date))
                            : found != PdfAConverter.Clean(said) || (key == "Author" && items.Count > 1))
                        v.Add(E("6.7.3", $"/Info /{key} and {name.LocalName} in the XMP metadata differ."));
                }
            }

            // A property is an element or an attribute.
            string? Find(XName name) => doc.Descendants(name).FirstOrDefault()?.Value ?? doc.Descendants().Attributes(name).FirstOrDefault()?.Value;
        }
        catch (Exception ex)
        {
            v.Add(E("6.7.2", $"XMP metadata is not well-formed XML: {ex.Message}"));
        }
    }

    // §6.7.8 and §6.7.9 — a property is defined by XMP, or by an extension schema in the same packet, and has its type.
    private static void CheckProperties(XContainer doc, bool isPart1, ICollection<PdfAViolation> v)
    {
        var declared = ReadExtensionSchemas(doc, isPart1, v);
        var predefined = isPart1 ? Part1Properties : Part2Properties;
        foreach (var description in doc.Descendants(PdfAConverter.Rdf + "RDF").Elements(PdfAConverter.Rdf + "Description"))
        {
            foreach (var attribute in description.Attributes())
            {
                if (!attribute.IsNamespaceDeclaration && attribute.Name.Namespace != XNamespace.None && attribute.Name.Namespace != PdfAConverter.Rdf && attribute.Name.Namespace != XNamespace.Xml)
                    Check(attribute.Name, null);
            }

            foreach (var element in description.Elements())
                Check(element.Name, element);
        }

        return;

        void Check(XName name, XElement? element)
        {
            var space = name.NamespaceName;
            // shortcut: the large schemas of cameras and video are taken whole, list them when a wrong name in one of them matters
            if (space is PdfAExtension or "http://ns.adobe.com/exif/1.0/" or "http://ns.adobe.com/tiff/1.0/" ||
                (!isPart1 && space is "http://ns.adobe.com/exif/1.0/aux/" or "http://ns.adobe.com/camera-raw-settings/1.0/" or "http://ns.adobe.com/xmp/1.0/DynamicMedia/") ||
                declared.Contains((space, name.LocalName)))
                return;

            if (!predefined.TryGetValue(space + " " + name.LocalName, out var mark))
            {
                v.Add(E("6.7.9", $"The XMP property {name.LocalName} of {space} is not defined by XMP or by an extension schema."));
                return;
            }

            var container = element?.Elements().FirstOrDefault() is { } child && child.Name.Namespace == PdfAConverter.Rdf
                ? child.Name.LocalName switch { "Bag" => '*', "Seq" => '+', "Alt" => '~', _ => ' ' }
                : ' ';
            if (mark != '=' && container != mark)
                v.Add(E("6.7.9", $"The XMP property {name.LocalName} of {space} does not have its value type."));
        }
    }

    private static HashSet<(string Namespace, string Name)> ReadExtensionSchemas(XContainer doc, bool isPart1, ICollection<PdfAViolation> v)
    {
        var declared = new HashSet<(string, string)>();
        foreach (var schema in doc.Descendants(XName.Get("schemas", PdfAExtension)).Elements(PdfAConverter.Rdf + "Bag").Elements(PdfAConverter.Rdf + "li"))
        {
            var body = schema.Element(PdfAConverter.Rdf + "Description") ?? schema;
            var space = Value(body, Schema + "namespaceURI");
            var types = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var type in Items(body, Schema + "valueType"))
            {
                if (Value(type, ValueType + "type") is { } own)
                    _ = types.Add(own);
                if (((ReadOnlySpan<string>)["type", "namespaceURI", "prefix", "description"]).ToArray().Any(k => Value(type, ValueType + k) is null))
                    v.Add(E("6.7.8", "A value type of an extension schema lacks its type, namespaceURI, prefix or description."));
            }

            if (space is null || Value(body, Schema + "prefix") is null || Value(body, Schema + "schema") is null)
                v.Add(E("6.7.8", "An extension schema lacks its schema, namespaceURI or prefix."));

            foreach (var property in Items(body, Schema + "property"))
            {
                var name = Value(property, Property + "name");
                var type = Value(property, Property + "valueType");
                if (name is null || type is null || Value(property, Property + "description") is null || Value(property, Property + "category") is not ("internal" or "external"))
                    v.Add(E("6.7.8", "A property of an extension schema lacks its name, valueType, category or description."));
                if (space is not null && name is not null && type is not null && IsKnownType(type, types))
                    _ = declared.Add((space, name));
            }
        }

        return declared;

        bool IsKnownType(string type, HashSet<string> own)
        {
            var name = type.Trim();
            while (name.Length > 4 && name[..4].ToLowerInvariant() is "bag " or "seq " or "alt ")
                name = name[4..].Trim();
            return own.Contains(name) || ValueTypes.Contains(name) || name.Contains("choice", StringComparison.OrdinalIgnoreCase) ||
                   (!isPart1 && Part2ValueTypes.Contains(name, StringComparer.OrdinalIgnoreCase));
        }

        static IEnumerable<XElement> Items(XElement parent, XName name) =>
            parent.Elements(name).Elements(PdfAConverter.Rdf + "Seq").Elements(PdfAConverter.Rdf + "li").Select(static i => i.Element(PdfAConverter.Rdf + "Description") ?? i);

        static string? Value(XElement parent, XName name) => parent.Element(name)?.Value ?? parent.Attribute(name)?.Value;
    }
}
