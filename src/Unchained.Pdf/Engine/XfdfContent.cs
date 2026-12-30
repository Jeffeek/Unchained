using System.Globalization;
using System.Text;
using System.Xml.Linq;
using Unchained.Pdf.Core;
using Unchained.Pdf.Document;
using Unchained.Pdf.Engine.PageResources;

namespace Unchained.Pdf.Engine;

/// <summary>
///     Binary data and appearances inside XFDF (Adobe, "XML Forms Data Format Specification", version 2.0, sections
///     "Stream encoding", "data" and "appearance").
/// </summary>
internal static class XfdfContent
{
    private const string EncodingAttribute = "ENCODING";

    // Deeper or larger appearances are no real ones; both limits protect against loops and hostile files.
    private const int MaxDepth = 64;
    private const int MaxValues = 200_000;

    // Entries that lead out of the appearance into the document.
    private static readonly string[] LocalEntries = ["Parent", "StructParent", "StructParents", "OC", "Metadata", "PieceInfo", "Length"];

    // ── Data of files and sounds ──────────────────────────────────────────────

    internal static XElement WriteData(XNamespace space, PdfDocumentCore core, PdfStream stream)
    {
        var data = DocumentOptimizer.Compress(core.DecodeStream(stream).Span);
        return new XElement(
            space + "data",
            new XAttribute("mode", "raw"),
            new XAttribute("encoding", "hex"),
            new XAttribute("length", data.Length),
            new XAttribute("filter", PdfName.FlateDecode.Value),
            Convert.ToHexString(data)
        );
    }

    /// <summary>Reads a <c>data</c> element as a stream with further entries, or returns null when it is damaged.</summary>
    internal static PdfStream? ReadData(XElement? element, Dictionary<string, PdfObject> entries)
    {
        if (element is null || ReadBytes(element, "encoding") is not { } data)
            return null;

        var filters = (element.Attribute("filter")?.Value ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(PdfName.Get).ToList();
        if (filters.Count > 0)
            entries[PdfName.Filter.Value] = filters.Count == 1 ? filters[0] : new PdfArray([.. filters]);
        entries[PdfName.Length.Value] = new PdfInteger(data.Length);
        return new PdfStream(new PdfDictionary(entries), data);
    }

    private static byte[]? ReadBytes(XElement element, string encoding)
    {
        if (!"hex".Equals(element.Attribute(encoding)?.Value, StringComparison.OrdinalIgnoreCase))
            return Encoding.Latin1.GetBytes(element.Value);

        try
        {
            return Convert.FromHexString(string.Concat(element.Value.Where(static c => !char.IsWhiteSpace(c))));
        }
        catch (FormatException)
        {
            return null;
        }
    }

    // ── Appearances ───────────────────────────────────────────────────────────

    // The specification says no more than "base 64 encoded". Acrobat puts the dictionary there as XML: <DICT KEY="AP"><STREAM KEY="N">...
    internal static string? WriteAppearance(PdfDocumentCore core, PdfDictionary appearance)
    {
        var count = 0;
        var root = Write(appearance, "AP", 0);
        return root is null || count > MaxValues ? null : Convert.ToBase64String(Encoding.UTF8.GetBytes(root.ToString(System.Xml.Linq.SaveOptions.DisableFormatting)));

        XElement? Write(PdfObject? value, string? key, int depth)
        {
            value = core.ResolveAny(value);
            if (depth > MaxDepth || ++count > MaxValues)
                return null;

            var result = value switch
            {
                PdfInteger i => Simple("INT", i.Value.ToString(CultureInfo.InvariantCulture)),
                PdfReal r => Simple("FIXED", r.Value.ToString("0.######", CultureInfo.InvariantCulture)),
                PdfName n => Simple("NAME", n.Value),
                PdfBoolean b => Simple("BOOL", b.Value ? "true" : "false"),
                PdfString s => new XElement("STRING", new XAttribute(EncodingAttribute, "HEX"), new XAttribute("VAL", Convert.ToHexString(s.Bytes.Span))),
                PdfArray a => new XElement("ARRAY", a.Elements.Select(e => Write(e, null, depth + 1))),
                PdfDictionary d => new XElement("DICT", Entries(d, depth)),
                PdfStream s => new XElement("STREAM", Entries(s.Dictionary, depth), new XElement("DATA", new XAttribute("MODE", "RAW"), new XAttribute(EncodingAttribute, "HEX"), Convert.ToHexString(s.Data.Span))),
                _ => null
            };
            if (key is not null)
                result?.SetAttributeValue("KEY", key);
            return result;
        }

        IEnumerable<XElement?> Entries(PdfDictionary dict, int depth) =>
            dict.Entries.Where(static e => !LocalEntries.Contains(e.Key)).Select(e => Write(e.Value, e.Key, depth + 1));

        static XElement Simple(string type, string value) => new(type, new XAttribute("VAL", value));
    }

    /// <summary>Reads an <c>appearance</c> element, or returns null when it is damaged.</summary>
    internal static PdfDictionary? ReadAppearance(string base64, Func<PdfObject, PdfIndirectReference> add)
    {
        try
        {
            using var stream = new MemoryStream(Convert.FromBase64String(base64));
            var root = XDocument.Load(stream).Root;
            return root is not null && root.Attribute("KEY")?.Value == "AP" && Read(root, 0) is PdfDictionary appearance && appearance[PdfName.N] is not null ? appearance : null;
        }
        catch (Exception e) when (e is FormatException or OverflowException or System.Xml.XmlException)
        {
            return null;
        }

        PdfObject? Read(XElement element, int depth)
        {
            if (depth > MaxDepth)
                throw new FormatException();

            var value = element.Attribute("VAL")?.Value ?? string.Empty;
            switch (element.Name.LocalName.ToUpperInvariant())
            {
                case "INT":
                    return new PdfInteger(int.Parse(value, CultureInfo.InvariantCulture));
                case "FIXED":
                    return double.Parse(value, CultureInfo.InvariantCulture) is var number && double.IsFinite(number) ? new PdfReal(number) : throw new FormatException();
                case "NAME":
                    return PdfName.Get(value);
                case "BOOL":
                    return value.Equals("true", StringComparison.OrdinalIgnoreCase) ? PdfBoolean.True : PdfBoolean.False;
                case "STRING":
                    return new PdfString("HEX".Equals(element.Attribute(EncodingAttribute)?.Value, StringComparison.OrdinalIgnoreCase) ? Convert.FromHexString(value) : Encoding.Latin1.GetBytes(value));
                case "ARRAY":
                    return new PdfArray([.. element.Elements().Select(e => Read(e, depth + 1)).OfType<PdfObject>()]);
                case "DICT":
                    return new PdfDictionary(Entries(element, depth));
                case "STREAM":
                {
                    var entries = Entries(element, depth);
                    var data = element.Elements().FirstOrDefault(static e => e.Name.LocalName.Equals("DATA", StringComparison.OrdinalIgnoreCase)) is { } content ? ReadBytes(content, "ENCODING") ?? throw new FormatException() : [];
                    // Printable data was written after decoding, unless its filter makes printable data itself.
                    var isDecoded = element.Elements().Any(static e => e.Name.LocalName == "DATA" && e.Attribute(EncodingAttribute)?.Value == "ASCII");
                    if (isDecoded && (entries.GetValueOrDefault(PdfName.Filter.Value) as PdfName ?? (entries.GetValueOrDefault(PdfName.Filter.Value) as PdfArray)?.Elements.FirstOrDefault() as PdfName)?.Value.StartsWith("ASCII", StringComparison.Ordinal) != true)
                    {
                        _ = entries.Remove(PdfName.Filter.Value);
                        _ = entries.Remove(PdfName.DecodeParms.Value);
                    }

                    entries[PdfName.Length.Value] = new PdfInteger(data.Length);
                    return add(new PdfStream(new PdfDictionary(entries), data));
                }
                default:
                    return null;
            }
        }

        Dictionary<string, PdfObject> Entries(XElement element, int depth)
        {
            var result = new Dictionary<string, PdfObject>();
            foreach (var child in element.Elements())
            {
                if (child.Attribute("KEY")?.Value is { } key && !LocalEntries.Contains(key) && Read(child, depth + 1) is { } value)
                    result[key] = value;
            }

            return result;
        }
    }
}
