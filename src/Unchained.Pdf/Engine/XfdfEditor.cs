using System.Globalization;
using System.Xml.Linq;
using Unchained.Pdf.Abstractions;
using Unchained.Pdf.Core;
using Unchained.Pdf.Document;
using Unchained.Pdf.Engine.PageResources;
using Unchained.Pdf.Models;

namespace Unchained.Pdf.Engine;

/// <summary>
///     Default <see cref="IXfdfEditor" /> implementation.
///     Serialises/deserialises annotations using XFDF (XML Forms Data Format, ISO 19444-1).
/// </summary>
// ReSharper disable once MemberCanBeInternal
public sealed class XfdfEditor : IXfdfEditor
{
    private static readonly XNamespace XfdfNs = "http://ns.adobe.com/xfdf/";

    // The types that have an element of their own. Files and sounds would lose their data, so they are left out.
    private static readonly AnnotationSubtype[] Types =
    [
        AnnotationSubtype.Text, AnnotationSubtype.Highlight, AnnotationSubtype.Link, AnnotationSubtype.FreeText, AnnotationSubtype.Square, AnnotationSubtype.Circle,
        AnnotationSubtype.Line, AnnotationSubtype.Polygon, AnnotationSubtype.PolyLine, AnnotationSubtype.Underline, AnnotationSubtype.Squiggly, AnnotationSubtype.StrikeOut,
        AnnotationSubtype.Stamp, AnnotationSubtype.Caret, AnnotationSubtype.Ink
    ];

    private static readonly (string Attribute, string Key)[] Texts =
        [("title", "T"), ("subject", "Subj"), ("name", "NM"), ("date", "M"), ("creationdate", "CreationDate")];

    private static readonly string[] Flags = ["invisible", "hidden", "print", "nozoom", "norotate", "noview", "readonly", "locked", "togglenoview", "lockedcontents"];
    private static readonly string[] Alignments = ["left", "centered", "right"];

    /// <inheritdoc />
    public string ExportAnnotationsToXfdf(IPdfDocument document)
    {
        var core = MutationHelper.Cast(nameof(document), document).Core;
        var annots = new XElement(XfdfNs + "annots");
        for (var page = 1; page <= core.PageCount; page++)
        {
            foreach (var dict in core.ResolveAnnots(core.GetPage(page))?.Elements.Select(core.ResolveDict) ?? [])
            {
                if (dict is not null && Types.Any(t => dict.IsSubtype(t.ToString())))
                    annots.Add(ToElement(core, dict, page - 1)); // XFDF uses 0-based page index
            }
        }

        var root = new XElement(XfdfNs + "xfdf", new XAttribute(XNamespace.Xml + "space", "preserve"), annots);
        return new XDocument(new XDeclaration("1.0", "UTF-8", null), root).ToString(System.Xml.Linq.SaveOptions.None);
    }

    /// <inheritdoc />
    public Task ImportAnnotationsFromXfdfAsync(
        IPdfDocument document,
        string xfdfXml,
        CancellationToken ct = default
    ) => Task.Run(() => Import(document, xfdfXml), ct);

    // ── Export helpers ────────────────────────────────────────────────────────

    private static XElement ToElement(PdfDocumentCore core, PdfDictionary dict, int page)
    {
        var element = new XElement(
            XfdfNs + dict.GetName(PdfName.Subtype.Value)!.ToLowerInvariant(),
            new XAttribute("page", page),
            new XAttribute("rect", Join(AnnotationAppearance.GetRect(core, dict) ?? [0, 0, 0, 0])!)
        );
        Attribute("color", ToHex(Get("C")));
        Attribute("interior-color", ToHex(Get("IC")));
        foreach (var (attribute, key) in Texts)
            Attribute(attribute, (Get(key) as PdfString)?.ToText());
        var flags = Get("F").ReadInt();
        if (flags != 0)
            Attribute("flags", string.Join(',', Flags.Where((_, i) => (flags & (1 << i)) != 0)));
        Attribute("opacity", Number(Get("CA")));
        Attribute("width", Number(core.ResolveDict(dict["BS"])?["W"]));
        Attribute("icon", (Get("Name") as PdfName)?.Value);
        Attribute("fringe", Join(Get("RD").ReadDoubleArray()));
        Attribute("coords", Join(Get("QuadPoints").ReadDoubleArray()));
        if (Get("Q") is PdfInteger { Value: 1 or 2 } align)
            Attribute("justification", Alignments[align.Value]);
        if (Get("L").ReadDoubleArray() is { Length: 4 } line)
        {
            Attribute("start", Join(line[..2]));
            Attribute("end", Join(line[2..]));
        }

        if (Get("LE") is PdfArray { Count: 2 } ends)
        {
            Attribute("head", (ends[0] as PdfName)?.Value);
            Attribute("tail", (ends[1] as PdfName)?.Value);
        }

        Child("contents", (Get("Contents") as PdfString)?.ToText());
        Child("defaultappearance", (Get("DA") as PdfString)?.ToText());
        Child("vertices", JoinPoints(Get("Vertices").ReadDoubleArray()));
        if (Get("InkList") is PdfArray strokes)
            element.Add(new XElement(XfdfNs + "inklist", strokes.Elements.Select(s => new XElement(XfdfNs + "gesture", JoinPoints(core.ResolveAny(s).ReadDoubleArray())))));
        if (core.ResolveDict(dict["A"]) is { } action && (core.ResolveAny(action["URI"]) as PdfString)?.ToText() is { } uri)
            element.Add(new XElement(XfdfNs + "OnActivation", new XElement(XfdfNs + "Action", new XAttribute("Trigger", "U"), new XElement(XfdfNs + "URI", new XAttribute("Name", uri)))));
        return element;

        PdfObject? Get(string key) => core.ResolveAny(dict[key]);

        void Attribute(string name, string? value)
        {
            if (!string.IsNullOrEmpty(value))
                element.Add(new XAttribute(name, value));
        }

        void Child(string name, string? value)
        {
            if (!string.IsNullOrEmpty(value))
                element.Add(new XElement(XfdfNs + name, value));
        }
    }

    private static string? Number(PdfObject? value) => value.ReadIntOrRealNullable()?.ToString("G9", CultureInfo.InvariantCulture);

    private static string? Join(double[]? numbers) => numbers is null ? null : string.Join(',', numbers.Select(static n => n.ToString("G9", CultureInfo.InvariantCulture)));

    private static string? JoinPoints(double[]? numbers) => numbers is null ? null : string.Join(';', numbers.Chunk(2).Select(static p => Join(p)));

    private static string? ToHex(PdfObject? color)
    {
        // §12.5.2 — one number is gray, three are red, green and blue, four are cyan, magenta, yellow and black.
        double[]? rgb = color.ReadDoubleArray() switch
        {
            [var g] => [g, g, g],
            [var r, var g, var b] => [r, g, b],
            [var c, var m, var y, var k] => [1 - Math.Min(1, c + k), 1 - Math.Min(1, m + k), 1 - Math.Min(1, y + k)],
            _ => null
        };
        return rgb is null ? null : "#" + string.Concat(rgb.Select(static v => ((int)Math.Round(Math.Clamp(v, 0, 1) * 255)).ToString("X2", CultureInfo.InvariantCulture)));
    }

    // ── Import helpers ────────────────────────────────────────────────────────

    private static void Import(IPdfDocument document, string xfdfXml)
    {
        var elements = XDocument.Parse(xfdfXml).Root?.Element(XfdfNs + "annots")?.Elements() ?? [];
        var annotations = elements.Select(static e => (Page: int.TryParse(e.Attribute("page")?.Value, out var page) ? page : -1, Dict: ToDictionary(e)))
            .Where(static a => a is { Page: >= 0, Dict: not null });
        foreach (var page in annotations.GroupBy(static a => a.Page, static a => a.Dict!))
            AnnotationEditor.AddAnnotations(document, page.Key + 1, page); // XFDF is 0-based; Unchained is 1-based
    }

    private static PdfDictionary? ToDictionary(XElement element)
    {
        var type = Array.FindIndex(Types, t => t.ToString().Equals(element.Name.LocalName, StringComparison.OrdinalIgnoreCase));
        if (type < 0 || Numbers(element.Attribute("rect")?.Value) is not [var x, var y, var x2, var y2])
            return null;

        var annotation = new Annotation(Types[type], (float)x, (float)y, (float)(x2 - x), (float)(y2 - y), element.Element(XfdfNs + "contents")?.Value, ParseHexColor(Text("color")));
        var entries = new Dictionary<string, PdfObject>(AnnotationEditor.BuildAnnotationDict(annotation).Entries);
        foreach (var (attribute, key) in Texts)
            Set(key, Text(attribute) is { } text ? PdfString.FromText(text) : null);
        if (ParseHexColor(Text("interior-color")) is { } interior)
            Set("IC", ToArray([.. interior]));
        if (Text("flags") is { } flags)
            Set("F", new PdfInteger(flags.Split(',').Sum(static f => Array.IndexOf(Flags, f.Trim()) is var bit and >= 0 ? 1 << bit : 0)));
        if (Numbers(Text("opacity")) is [var opacity])
            Set("CA", new PdfReal(opacity));
        if (Numbers(Text("width")) is [var width])
            Set("BS", new PdfDictionary(new Dictionary<string, PdfObject> { ["W"] = new PdfReal(width) }));
        Set("Name", Text("icon") is { } icon ? PdfName.Get(icon) : null);
        Set("RD", ToArray(Numbers(Text("fringe")), 4));
        Set("QuadPoints", ToArray(Numbers(Text("coords")), 8));
        if (Array.IndexOf(Alignments, Text("justification")) is var align and > 0)
            Set("Q", new PdfInteger(align));
        if (Numbers(Text("start")) is [var startX, var startY] && Numbers(Text("end")) is [var endX, var endY])
            Set("L", ToArray([startX, startY, endX, endY]));
        if (Text("head") is not null || Text("tail") is not null)
            Set("LE", new PdfArray([PdfName.Get(Text("head") ?? "None"), PdfName.Get(Text("tail") ?? "None")]));
        Set("DA", element.Element(XfdfNs + "defaultappearance")?.Value is { } style ? PdfString.FromText(style) : null);
        Set("Vertices", ToArray(Numbers(element.Element(XfdfNs + "vertices")?.Value), 2));
        var strokes = element.Element(XfdfNs + "inklist")?.Elements(XfdfNs + "gesture").Select(static g => ToArray(Numbers(g.Value), 2)).OfType<PdfObject>().ToList();
        Set("InkList", strokes is { Count: > 0 } ? new PdfArray(strokes) : null);
        if (element.Descendants(XfdfNs + "URI").FirstOrDefault()?.Attribute("Name")?.Value is { } uri)
            Set("A", new PdfDictionary(new Dictionary<string, PdfObject> { ["S"] = PdfName.Get("URI"), ["URI"] = PdfString.FromText(uri) }));
        return new PdfDictionary(entries);

        string? Text(string attribute) => element.Attribute(attribute)?.Value;

        void Set(string key, PdfObject? value)
        {
            if (value is not null)
                entries[key] = value;
        }
    }

    // Numbers separated by commas or semicolons; null unless all of them are valid.
    private static double[]? Numbers(string? text)
    {
        var parts = text?.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) ?? [];
        var numbers = parts.Select(static p => double.TryParse(p, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) ? n : double.NaN).ToArray();
        return numbers.Length > 0 && numbers.All(double.IsFinite) ? numbers : null;
    }

    // Null unless the numbers come in complete groups of the given size.
    private static PdfArray? ToArray(double[]? numbers, int group = 1) =>
        numbers is { Length: > 0 } && numbers.Length % group == 0 ? new PdfArray([.. numbers.Select(static n => new PdfReal(n))]) : null;

    private static float[]? ParseHexColor(string? hex) =>
        hex is ['#', _, _, _, _, _, _, ..] && int.TryParse(hex.AsSpan(1, 6), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var rgb)
            ? [(rgb >> 16) / 255f, ((rgb >> 8) & 255) / 255f, (rgb & 255) / 255f]
            : null;
}
