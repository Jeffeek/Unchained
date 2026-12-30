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
    private const string RectAttribute = "rect";

    private static readonly XNamespace XfdfNs = "http://ns.adobe.com/xfdf/";
    private static readonly XName AnnotsElement = XfdfNs + "annots";
    private static readonly XName GestureElement = XfdfNs + "gesture";
    private static readonly XName InkListElement = XfdfNs + "inklist";
    private static readonly XName PopupElement = XfdfNs + "popup";
    private static readonly XName UriElement = XfdfNs + "URI";

    // The types that have an element of their own. A popup is a part of its annotation; movies, screens, widgets, printer's marks and trap networks have none.
    private static readonly AnnotationSubtype[] Types =
    [
        AnnotationSubtype.Text, AnnotationSubtype.Highlight, AnnotationSubtype.Link, AnnotationSubtype.FreeText, AnnotationSubtype.Square, AnnotationSubtype.Circle,
        AnnotationSubtype.Line, AnnotationSubtype.Polygon, AnnotationSubtype.PolyLine, AnnotationSubtype.Underline, AnnotationSubtype.Squiggly, AnnotationSubtype.StrikeOut,
        AnnotationSubtype.Stamp, AnnotationSubtype.Caret, AnnotationSubtype.Ink, AnnotationSubtype.FileAttachment, AnnotationSubtype.Sound
    ];

    // The names of sound encodings here and in PDF (Table 294).
    private static readonly (string Text, string Name)[] SoundEncodings = [("raw", "Raw"), ("signed", "Signed"), ("mulaw", "muLaw"), ("alaw", "ALaw")];

    private static readonly (string Attribute, string Key)[] Texts =
        [("title", "T"), ("subject", "Subj"), ("name", "NM"), ("date", "M"), ("creationdate", "CreationDate")];

    private static readonly string[] Flags = ["invisible", "hidden", "print", "nozoom", "norotate", "noview", "readonly", "locked", "togglenoview", "lockedcontents"];
    private static readonly string[] Alignments = ["left", "centered", "right"];

    /// <inheritdoc />
    public string ExportAnnotationsToXfdf(IPdfDocument document)
    {
        var core = MutationHelper.Cast(nameof(document), document).Core;
        var annots = new XElement(AnnotsElement);
        for (var page = 1; page <= core.PageCount; page++)
        {
            foreach (var dict in core.ResolveAnnots(core.GetPage(page))?.Elements.Select(core.ResolveDict) ?? [])
            {
                if (dict is null || !Types.Any(t => dict.IsSubtype(t.ToString())))
                    continue;

                var element = ToElement(core, dict, page - 1); // XFDF uses 0-based page index
                if (!dict.IsSubtype("FileAttachment") && !dict.IsSubtype("Sound") || AddData(core, dict, element))
                    annots.Add(element);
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
            new XAttribute(RectAttribute, Join(AnnotationAppearance.GetRect(core, dict) ?? [0, 0, 0, 0])!)
        );
        Attribute("color", ToHex(Get("C")));
        Attribute("interior-color", ToHex(Get("IC")));
        foreach (var (attribute, key) in Texts)
            Attribute(attribute, (Get(key) as PdfString)?.ToText());
        var flags = Get("F").ReadInt();
        if (flags != 0)
            Attribute("flags", WriteFlags(flags));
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
            element.Add(new XElement(InkListElement, strokes.Elements.Select(s => new XElement(GestureElement, JoinPoints(core.ResolveAny(s).ReadDoubleArray())))));
        if (core.ResolveDict(dict[PdfName.A]) is { } action && (core.ResolveAny(action[PdfName.URI]) as PdfString)?.ToText() is { } uri)
            element.Add(new XElement(XfdfNs + "OnActivation", new XElement(XfdfNs + "Action", new XAttribute("Trigger", "U"), new XElement(UriElement, new XAttribute("Name", uri)))));
        if (dict.IsSubtype("Stamp") && core.ResolveDict(dict[PdfName.AP]) is { } appearance)
            Child("appearance", XfdfContent.WriteAppearance(core, appearance));
        if (core.ResolveDict(dict["Popup"]) is { } popup && AnnotationAppearance.GetRect(core, popup) is { } place)
        {
            var popupFlags = core.ResolveAny(popup[PdfName.F]).ReadInt();
            var child = new XElement(PopupElement, new XAttribute("page", page), new XAttribute(RectAttribute, Join(place)!), new XAttribute("open", core.ResolveAny(popup["Open"]) is PdfBoolean { Value: true } ? "yes" : "no"));
            if (popupFlags != 0)
                child.Add(new XAttribute("flags", WriteFlags(popupFlags)));
            element.Add(child);
        }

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

    // The file or sound of an annotation; false if there is none.
    private static bool AddData(PdfDocumentCore core, PdfDictionary dict, XElement element)
    {
        if (core.ResolveStream(dict["Sound"]) is { } sound)
        {
            element.Add(new XAttribute("rate", Number(core.ResolveAny(sound.Dictionary[PdfName.R])) ?? "0"));
            element.Add(new XAttribute("channels", core.ResolveAny(sound.Dictionary[PdfName.C]) is PdfInteger channels ? channels.Value : 1));
            element.Add(new XAttribute("bits", core.ResolveAny(sound.Dictionary["B"]) is PdfInteger bits ? bits.Value : 8));
            element.Add(new XAttribute("encoding", Array.Find(SoundEncodings, e => e.Name == (core.ResolveAny(sound.Dictionary["E"]) as PdfName)?.Value).Text ?? "raw"));
            element.Add(XfdfContent.WriteData(XfdfNs, core, sound));
            return true;
        }

        var specification = core.ResolveAny(dict["FS"]);
        var file = specification as PdfDictionary;
        if ((core.ResolveAny(file?[PdfName.UF]) ?? core.ResolveAny(file?[PdfName.F]) ?? specification) is not PdfString name)
            return false;

        element.Add(new XAttribute("file", name.ToText()));
        var embedded = core.ResolveDict(file?[PdfName.EF]);
        if (core.ResolveStream(embedded?[PdfName.UF] ?? embedded?[PdfName.F]) is not { } data)
            return true;

        var parameters = core.ResolveDict(data.Dictionary[PdfName.Params]);
        element.Add(new XAttribute("size", core.DecodeStream(data).Length));
        foreach (var (attribute, key) in FileDates)
        {
            if (core.ResolveAny(parameters?[key]) is PdfString date)
                element.Add(new XAttribute(attribute, date.ToText()));
        }

        if (core.ResolveAny(data.Dictionary[PdfName.Subtype]) is PdfName type)
            element.Add(new XAttribute("mimetype", type.Value));
        element.Add(XfdfContent.WriteData(XfdfNs, core, data));
        return true;
    }

    private static readonly (string Attribute, string Key)[] FileDates = [("creation", "CreationDate"), ("modification", "ModDate")];

    private static string WriteFlags(int flags) => string.Join(',', Flags.Where((_, i) => (flags & (1 << i)) != 0));

    private static PdfInteger ReadFlags(string flags) => new(flags.Split(',').Distinct().Sum(static f => Array.IndexOf(Flags, f.Trim()) is var bit and >= 0 ? 1 << bit : 0));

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
        var elements = XDocument.Parse(xfdfXml).Root?.Element(AnnotsElement)?.Elements() ?? [];
        var adapter = MutationHelper.Cast(nameof(document), document);
        var core = adapter.Core;
        var changes = new DocumentChanges(adapter);
        var annotations = elements.Select(static e => (Element: e, Page: int.TryParse(e.Attribute("page")?.Value, out var page) ? page : -1))
            .Where(a => a.Page >= 0 && a.Page < core.PageCount);
        foreach (var page in annotations.GroupBy(static a => a.Page, static a => a.Element))
        {
            var added = new List<PdfObject>();
            foreach (var element in page)
            {
                if (ToDictionary(element, changes.Add) is not { } dict)
                    continue;

                // §12.5.6.14 — a popup and its annotation name each other.
                if (Numbers(element.Element(PopupElement)?.Attribute(RectAttribute)?.Value) is { Length: 4 } rect)
                {
                    var popup = element.Element(PopupElement)!;
                    var parent = changes.Reserve();
                    var child = changes.Add(
                        new PdfDictionary(
                            new Dictionary<string, PdfObject>
                            {
                                [PdfName.Type.Value] = PdfName.Annot,
                                [PdfName.Subtype.Value] = PdfName.Get(PdfConstants.SubtypePopup),
                                [PdfName.Rect.Value] = ToArray(rect)!,
                                [PdfName.Parent.Value] = parent,
                                ["Open"] = popup.Attribute("open")?.Value == "yes" ? PdfBoolean.True : PdfBoolean.False,
                                [PdfName.F.Value] = ReadFlags(popup.Attribute("flags")?.Value ?? string.Empty)
                            }
                        )
                    );
                    changes.Fill(parent, new PdfDictionary(new Dictionary<string, PdfObject>(dict.Entries) { ["Popup"] = child }));
                    added.AddRange([parent, child]);
                }
                else
                    added.Add(changes.Add(dict));
            }

            var (number, target) = core.PageTree.Leaves[page.Key];
            if (added.Count > 0)
                changes.Set(number, PdfName.Annots, new PdfArray([.. core.ResolveAnnots(target)?.Elements ?? [], .. added]));
        }

        changes.Apply();
    }

    private static PdfDictionary? ToDictionary(XElement element, Func<PdfObject, PdfIndirectReference> add)
    {
        var type = Array.FindIndex(Types, t => t.ToString().Equals(element.Name.LocalName, StringComparison.OrdinalIgnoreCase));
        if (type < 0 || Numbers(element.Attribute(RectAttribute)?.Value) is not [var x, var y, var x2, var y2])
            return null;

        var isData = Types[type] is AnnotationSubtype.FileAttachment or AnnotationSubtype.Sound;
        var data = isData ? ReadData(element, Types[type], add) : null;
        if (isData && data is null)
            return null;

        var annotation = new Annotation(isData ? AnnotationSubtype.Text : Types[type], (float)x, (float)y, (float)(x2 - x), (float)(y2 - y), element.Element(XfdfNs + "contents")?.Value, ParseHexColor(Text("color")));
        var entries = new Dictionary<string, PdfObject>(AnnotationEditor.BuildAnnotationDict(annotation).Entries);
        foreach (var (attribute, key) in Texts)
            Set(key, Text(attribute) is { } text ? PdfString.FromText(text) : null);
        if (ParseHexColor(Text("interior-color")) is { } interior)
            Set("IC", ToArray([.. interior]));
        if (Text("flags") is { } flags)
            Set("F", ReadFlags(flags));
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
        var strokes = element.Element(InkListElement)?.Elements(GestureElement).Select(static g => ToArray(Numbers(g.Value), 2)).OfType<PdfObject>().ToList();
        Set("InkList", strokes is { Count: > 0 } ? new PdfArray(strokes) : null);
        if (element.Descendants(UriElement).FirstOrDefault()?.Attribute("Name")?.Value is { } uri)
            Set("A", new PdfDictionary(new Dictionary<string, PdfObject> { [PdfName.S.Value] = PdfName.URI, [PdfName.URI.Value] = PdfString.FromText(uri) }));
        if (data is var (key2, content))
        {
            Set(PdfName.Subtype.Value, PdfName.Get(Types[type].ToString()));
            Set(key2, content);
        }

        if (Types[type] == AnnotationSubtype.Stamp && element.Element(XfdfNs + "appearance")?.Value is { } appearance)
            Set(PdfName.AP.Value, XfdfContent.ReadAppearance(appearance, add));
        return new PdfDictionary(entries);

        string? Text(string attribute) => element.Attribute(attribute)?.Value;

        void Set(string key, PdfObject? value)
        {
            if (value is not null)
                entries[key] = value;
        }
    }

    // §7.11.3, §7.11.4 and §13.3 — the file specification or the sound object; null without the entries that it needs.
    private static (string Key, PdfObject Value)? ReadData(XElement element, AnnotationSubtype type, Func<PdfObject, PdfIndirectReference> add)
    {
        var data = element.Element(XfdfNs + "data");
        var entries = new Dictionary<string, PdfObject>();
        if (type == AnnotationSubtype.Sound)
        {
            if (Numbers(element.Attribute("rate")?.Value) is not [> 0 and var rate])
                return null;

            entries[PdfName.Type.Value] = PdfName.Get("Sound");
            entries[PdfName.R.Value] = new PdfReal(rate);
            foreach (var (attribute, key) in (ReadOnlySpan<(string, string)>)[("channels", "C"), ("bits", "B")])
            {
                if (int.TryParse(element.Attribute(attribute)?.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number > 0)
                    entries[key] = new PdfInteger(number);
            }

            if (Array.Find(SoundEncodings, e => e.Text.Equals(element.Attribute("encoding")?.Value, StringComparison.OrdinalIgnoreCase)).Name is { } encoding)
                entries["E"] = PdfName.Get(encoding);
            return XfdfContent.ReadData(data, entries) is { } sound ? ("Sound", add(sound)) : null;
        }

        if (element.Attribute("file")?.Value is not { Length: > 0 } name)
            return null;

        var file = new Dictionary<string, PdfObject> { [PdfName.Type.Value] = PdfName.Filespec, [PdfName.F.Value] = PdfString.FromText(name), [PdfName.UF.Value] = PdfString.FromText(name) };
        entries[PdfName.Type.Value] = PdfName.EmbeddedFile;
        if (element.Attribute("mimetype")?.Value is { Length: > 0 } mime)
            entries[PdfName.Subtype.Value] = PdfName.Get(mime);
        var parameters = new Dictionary<string, PdfObject>();
        foreach (var (attribute, key) in FileDates)
        {
            if (element.Attribute(attribute)?.Value is { } date)
                parameters[key] = PdfString.FromText(date);
        }

        if (int.TryParse(element.Attribute("size")?.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var size))
            parameters[PdfName.Size.Value] = new PdfInteger(size);
        if (parameters.Count > 0)
            entries[PdfName.Params.Value] = new PdfDictionary(parameters);
        if (XfdfContent.ReadData(data, entries) is { } stream)
        {
            var reference = add(stream);
            file[PdfName.EF.Value] = new PdfDictionary(new Dictionary<string, PdfObject> { [PdfName.F.Value] = reference, [PdfName.UF.Value] = reference });
        }
        else if (data is not null)
            return null;

        return ("FS", new PdfDictionary(file));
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
