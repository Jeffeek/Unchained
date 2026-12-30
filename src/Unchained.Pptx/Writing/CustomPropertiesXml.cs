using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using Unchained.Ooxml.Opc;
using Unchained.Ooxml.Xml;

namespace Unchained.Pptx.Writing;

/// <summary>Reads and writes the custom document properties (<c>docProps/custom.xml</c>).</summary>
internal static class CustomPropertiesXml
{
    private const string Uri = "/docProps/custom.xml";
    private const string RelType = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/custom-properties";
    private const string ContentType = "application/vnd.openxmlformats-officedocument.custom-properties+xml";
    private const string FormatId = "{D5CDD505-2E9C-101B-9397-08002B2CF9AE}"; // that of user-defined properties

    private static readonly XNamespace Properties = "http://schemas.openxmlformats.org/officeDocument/2006/custom-properties";
    private static readonly XNamespace Types = "http://schemas.openxmlformats.org/officeDocument/2006/docPropsVTypes";
    private static readonly XName PropertyElement = Properties + "property";

    /// <summary>Adds the properties of the package to <paramref name="values" />. One of another kind, e.g. a vector, is left out.</summary>
    public static void Read(OpcPackage package, IDictionary<string, object?> values)
    {
        if (Find(package) is not { } part)
            return;

        XElement root;
        try
        {
            root = OoXmlHelper.ParseXml(part.Data).Root!;
        }
        catch (XmlException)
        {
            return; // as for the other properties: not critical
        }

        foreach (var property in root.Elements(PropertyElement))
        {
            if ((string?)property.Attribute("name") is { } name && property.Elements().FirstOrDefault() is { } value && TryRead(value, out var read))
                values[name] = read;
        }
    }

    /// <summary>
    ///     Writes the properties that differ between <paramref name="loaded" /> and <paramref name="values" /> into the
    ///     package, whose other properties stay as they are. Returns false when there are none.
    /// </summary>
    public static bool Update(OpcPackage package, IReadOnlyDictionary<string, object?> loaded, IReadOnlyDictionary<string, object?> values)
    {
        var names = loaded.Keys.Union(values.Keys)
            .Where(name => loaded.ContainsKey(name) != values.ContainsKey(name) || !Equals(loaded.GetValueOrDefault(name), values.GetValueOrDefault(name)))
            .ToList();
        if (names.Count == 0)
            return false;

        var part = Find(package);
        var root = part == null
            ? new XElement(Properties + "Properties", new XAttribute(XNamespace.Xmlns + "vt", Types.NamespaceName))
            : OoXmlHelper.ParseXml(part.Data).Root!;
        var nextId = root.Elements().Select(static p => (int?)p.Attribute("pid") ?? 0).DefaultIfEmpty(1).Max() + 1;

        foreach (var name in names)
        {
            var old = root.Elements(PropertyElement).FirstOrDefault(p => (string?)p.Attribute("name") == name);
            if (!values.TryGetValue(name, out var value))
            {
                old?.Remove();
                continue;
            }

            var property = new XElement(
                PropertyElement,
                new XAttribute("fmtid", FormatId),
                new XAttribute("pid", (int?)old?.Attribute("pid") ?? nextId++),
                new XAttribute("name", name),
                Write(value)
            );
            if (old == null)
                root.Add(property);
            else
                old.ReplaceWith(property);
        }

        if (part != null)
        {
            part.Data = root.ToPartBytes();
            return true;
        }

        _ = package.AddOrReplacePart(Uri, ContentType, root.ToPartBytes());
        package.EnsurePackageRelationship(RelType, Uri.TrimStart('/'));
        return true;
    }

    private static OpcPart? Find(OpcPackage package) =>
        package.PackageRelationships.FirstOrDefault(static r => r.RelationshipType == RelType) is { } relationship
            ? package.TryGetPart("/" + relationship.TargetUri.TrimStart('/'))
            : null;

    private static XElement Write(object? value) => value switch
    {
        null => new XElement(Types + "empty"),
        bool flag => new XElement(Types + "bool", flag),
        int number => new XElement(Types + "i4", number),
        long number => new XElement(Types + "i8", number),
        float or double => new XElement(Types + "r8", XmlConvert.ToString(Convert.ToDouble(value, CultureInfo.InvariantCulture))),
        DateTimeOffset date => Date(date.UtcDateTime),
        DateTime date => Date(date.ToUniversalTime()),
        _ => new XElement(Types + "lpwstr", Convert.ToString(value, CultureInfo.InvariantCulture))
    };

    private static XElement Date(DateTime date) => new(Types + "filetime", date.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture));

    private static bool TryRead(XElement element, out object? value)
    {
        var text = element.Value;
        value = element.Name.LocalName switch
        {
            "lpwstr" or "lpstr" or "bstr" => text,
            "bool" => text is "true" or "1",
            "i1" or "i2" or "i4" or "int" or "ui1" or "ui2" => int.TryParse(text, CultureInfo.InvariantCulture, out var i) ? i : null,
            "i8" or "ui4" => long.TryParse(text, CultureInfo.InvariantCulture, out var l) ? l : null,
            "r4" or "r8" or "decimal" => double.TryParse(text, CultureInfo.InvariantCulture, out var d) ? d : null,
            "filetime" or "date" => DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var date) ? date : null,
            _ => null
        };
        return value != null || element.Name.LocalName == "empty";
    }
}
