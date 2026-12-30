using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using Unchained.Pdf.Content;
using Unchained.Pdf.Core;
using Unchained.Pdf.Document;
using Unchained.Pdf.Engine.PageResources;
using Unchained.Pdf.Models;

namespace Unchained.Pdf.Engine;

/// <summary>
///     Changes a document so that it conforms to PDF/A (ISO 19005), as far as that does not change the look of its pages:
///     metadata, output intent, fonts of the caller, transparency without effect, annotation flags, and prohibited
///     entries and filters. It changes the look only as <see cref="ConvertAsync" /> says. <see cref="PdfAValidator" />
///     tells what remains.
/// </summary>
internal sealed partial class PdfAConverter(PdfAConversionOptions options) : PdfConversionBase
{
    internal static readonly XNamespace Rdf = "http://www.w3.org/1999/02/22-rdf-syntax-ns#";
    private static readonly XNamespace Conformance = "http://www.aiim.org/pdfa/ns/id/";
    internal static readonly XNamespace DublinCore = "http://purl.org/dc/elements/1.1/";
    private static readonly XNamespace Xmp = "http://ns.adobe.com/xap/1.0/";
    private static readonly XNamespace Pdf = "http://ns.adobe.com/pdf/1.3/";

    /// <summary>The entries of /Info and the properties that must have the same value (ISO 19005-1 §6.7.3).</summary>
    internal static readonly (string Key, XName Property)[] InfoProperties =
    [
        (PdfName.Title.Value, DublinCore + "title"), ("Author", DublinCore + "creator"), ("Subject", DublinCore + "description"), ("Keywords", Pdf + "Keywords"),
        ("Creator", Xmp + "CreatorTool"), ("Producer", Pdf + "Producer"), ("CreationDate", Xmp + "CreateDate"), (PdfName.ModDate.Value, Xmp + "ModifyDate")
    ];
    private bool IsPart1 => options.Profile is PdfAProfile.PdfA1A or PdfAProfile.PdfA1B;

    /// <summary>
    ///     The conversion with the two steps that need a document of their own: pages with real transparency become
    ///     pictures (PDF/A-1 with a renderer), and DeviceCMYK becomes DeviceRGB when the output profile is RGB.
    /// </summary>
    internal async Task<byte[]> ConvertAsync(PdfDocumentAdapter adapter, CancellationToken ct)
    {
        if (adapter.Core.IsEncrypted)
            return Convert(adapter.Core); // which refuses it

        var intent = IntentProfile(adapter.Core, static _ => true);
        var isRgb = (options.OutputProfile.IsEmpty ? intent?.Components : ReadProfile(options.OutputProfile)?.Components) is null or 3;
        var cmyk = options.CmykProfile.IsEmpty
            ? IntentProfile(adapter.Core, static p => p.Components == 4)
            : ReadProfile(options.CmykProfile) is { Components: 4 } given ? given : throw new ArgumentException("The CMYK profile is no CMYK ICC profile that can be read.");

        if (IsPart1 && options.RenderPage is not null)
            adapter = await FlattenAsync(adapter, isRgb, ct).ConfigureAwait(false);
        if (isRgb && CmykConversion.Apply(adapter.Core, cmyk) is { } converted)
            adapter = MutationHelper.Serialize(adapter, converted);

        return Convert(adapter.Core);
    }

    private static IccProfile? ReadProfile(ReadOnlyMemory<byte> data) => IccProfile.TryRead(new PdfStream(new PdfDictionary(), data), () => data);

    // The first profile of the output intents of the document that fits.
    private static IccProfile? IntentProfile(PdfDocumentCore core, Func<IccProfile, bool> fits) =>
        (core.ResolveAny(core.Catalog[PdfName.OutputIntents]) as PdfArray)?.Elements.Select(e => core.ResolveStream(core.ResolveDict(e)?[PdfName.DestOutputProfile]))
        .OfType<PdfStream>().Select(s => IccProfile.TryRead(s, () => core.DecodeStream(s))).FirstOrDefault(p => p is not null && fits(p));

    // PDF/A-1 is based on PDF 1.4.
    protected override string Version => IsPart1 ? "1.4" : base.Version;

    protected override ReadOnlySpan<byte> BuildXmp(PdfDocumentCore core, IReadOnlyDictionary<string, PdfObject> catalogEntries)
    {
        var existing = XmpDocumentHelper.ReadExistingXmp(catalogEntries, core);
        var xmpDoc = existing is not null
            ? XmpDocumentHelper.TryParse(existing) ?? XmpDocumentHelper.CreateMinimalXmp()
            : XmpDocumentHelper.CreateMinimalXmp();

        SetProperties(xmpDoc, core);
        return Encoding.UTF8.GetBytes(xmpDoc.ToString());
    }

    protected override IReadOnlyDictionary<string, PdfObject>? ExtraCatalogEntries => null;

    protected override int PreMetadataHook(List<PdfIndirectObject> objects, int maxObj) => 0;

    protected override void PostCatalogRebuild(List<PdfIndirectObject> objects, PdfDocumentCore core)
    {
        var next = objects.Max(static o => o.ObjectNumber) + 1;
        var added = new List<PdfIndirectObject>();

        FixFonts(objects, core, Add);
        if (IsPart1)
            RemoveIdleTransparency(objects, core, Add);
        ReplaceLzw(objects, core);
        FixCatalog(objects, core, Add);
        FixAnnotations(objects, core, Add);
        objects.AddRange(added);
        return;

        PdfIndirectReference Add(PdfObject value)
        {
            added.Add(new PdfIndirectObject(next, 0, value));
            return new PdfIndirectReference(next++, 0);
        }
    }

    private void FixCatalog(List<PdfIndirectObject> objects, PdfDocumentCore core, Func<PdfObject, PdfIndirectReference> add)
    {
        var (number, index) = ResolveCatalog(core, objects);
        if (index < 0 || objects[index].Value is not PdfDictionary catalog)
            return;

        var entries = new Dictionary<string, PdfObject>(catalog.Entries);
        _ = entries.Remove(PdfName.AA.Value);
        _ = entries.Remove(PdfName.Collection.Value);
        entries[PdfName.OutputIntents.Value] = WithOutputIntent(core.ResolveAny(catalog[PdfName.OutputIntents]) as PdfArray, core, add);
        // The viewer must not redraw the fields (ISO 19005-1 §6.9).
        if (core.ResolveDict(catalog[PdfName.AcroForm]) is { } form && ContentRedactor.Without(form, "NeedAppearances") is { } changed)
        {
            Replace(objects, form, changed);
            if (catalog[PdfName.AcroForm] is PdfDictionary)
                entries[PdfName.AcroForm.Value] = changed;
        }

        objects[index] = new PdfIndirectObject(number, objects[index].Generation, new PdfDictionary(entries));
    }

    // Tells what the device colors mean (ISO 19005-1 §6.2.2, ISO 32000-1 §14.11.5).
    private PdfArray WithOutputIntent(PdfArray? existing, PdfDocumentCore core, Func<PdfObject, PdfIndirectReference> add)
    {
        var intents = existing?.Elements.Select(core.ResolveDict).OfType<PdfDictionary>().ToList() ?? [];
        var known = intents.Find(static i => i[PdfName.DestOutputProfile] is not null);
        if (options.OutputProfile.IsEmpty && known?.GetName(PdfName.S.Value) == PdfConstants.OutputIntentPdfA)
            return existing!;

        PdfObject? profile = options.OutputProfile.IsEmpty ? known?[PdfName.DestOutputProfile] : null;
        if (profile is null)
        {
            var data = options.OutputProfile.IsEmpty ? SrgbProfile.Create() : options.OutputProfile.ToArray();
            var stream = new PdfStream(new PdfDictionary(), data);
            var components = IccProfile.TryRead(stream, () => data)?.Components ?? throw new ArgumentException("The output profile is no ICC profile that can be read.");
            profile = add(ContentRedactor.Compress(new PdfDictionary(new Dictionary<string, PdfObject> { [PdfName.N.Value] = new PdfInteger(components) }), data));
        }

        var intent = new PdfDictionary(
            new Dictionary<string, PdfObject>
            {
                [PdfName.Type.Value] = PdfName.OutputIntent,
                [PdfName.S.Value] = PdfName.Get(PdfConstants.OutputIntentPdfA),
                [PdfName.OutputConditionIdentifier.Value] = known?[PdfName.OutputConditionIdentifier] is { } name && options.OutputProfile.IsEmpty ? name : PdfString.FromText(options.OutputCondition),
                [PdfName.Info.Value] = known?[PdfName.Info] is { } info && options.OutputProfile.IsEmpty ? info : PdfString.FromText(options.OutputCondition),
                [PdfName.DestOutputProfile.Value] = profile
            }
        );
        // All intents have to use the same profile.
        return new PdfArray([intent, .. intents.Where(static i => i.GetName(PdfName.S.Value) != PdfConstants.OutputIntentPdfA).Select(i => i[PdfName.DestOutputProfile] is null ? i : i.With(PdfName.DestOutputProfile.Value, profile))]);
    }

    // LZW is not allowed (ISO 19005-1 §6.1.10).
    private static void ReplaceLzw(List<PdfIndirectObject> objects, PdfDocumentCore core)
    {
        for (var i = 0; i < objects.Count; i++)
        {
            if (objects[i].Value is not PdfStream stream)
                continue;

            var filter = core.ResolveAny(stream.Dictionary[PdfName.Filter]);
            var names = (filter as PdfArray)?.Elements.Select(core.ResolveAny).OfType<PdfName>().Select(static n => n.Value).ToList() ?? [(filter as PdfName)?.Value ?? string.Empty];
            if (!names.Contains(PdfConstants.FilterLzw) || names.Exists(static n => n is PdfConstants.FilterDct or PdfConstants.FilterCcittFax or PdfConstants.FilterJbig2 or PdfConstants.FilterJpx or PdfConstants.FilterCrypt))
                continue;

            var dict = ContentRedactor.Without(stream.Dictionary, PdfName.Filter.Value, PdfName.DecodeParms.Value, PdfName.Length.Value)!;
            objects[i] = new PdfIndirectObject(objects[i].ObjectNumber, 0, ContentRedactor.Compress(dict, core.DecodeStream(stream).ToArray()));
        }
    }

    private void SetProperties(XContainer xmpDoc, PdfDocumentCore core)
    {
        var root = xmpDoc.Descendants(XmpNames.Rdf).FirstOrDefault();
        if (root is null)
            return;

        var description = root.Elements(XmpNames.Description).FirstOrDefault(d => d.Attribute(XmpNames.About) is not null)
                          ?? new XElement(XmpNames.Description, new XAttribute(XmpNames.About, ""));
        if (description.Parent is null)
            root.Add(description);
        foreach (var (prefix, name) in (ReadOnlySpan<(string, XNamespace)>)[("pdfaid", Conformance), ("dc", DublinCore), ("xmp", Xmp), ("pdf", Pdf)])
        {
            if (description.GetPrefixOfNamespace(name) is null)
                description.Add(new XAttribute(XNamespace.Xmlns + prefix, name.NamespaceName));
        }

        var (part, conformance) = options.Profile switch
        {
            PdfAProfile.PdfA1A => ("1", "A"),
            PdfAProfile.PdfA2B => ("2", "B"),
            PdfAProfile.PdfA2U => ("2", "U"),
            PdfAProfile.PdfA3B => ("3", "B"),
            _ => ("1", "B")
        };
        Set(XmpNames.PdfAPart, part);
        Set(XmpNames.PdfAConformance, conformance);

        // What /Info says must be here too, with the same value (ISO 19005-1 §6.7.3).
        if (core.Info is not { } info)
            return;

        foreach (var (key, name) in InfoProperties)
        {
            if (core.ResolveAny(info[key]) is not PdfString entry)
                continue;

            var text = Clean(entry.ToText());
            if (PdfDate.Parse(text) is { } date && key.EndsWith("Date", StringComparison.Ordinal))
                Set(name, date.ToString("yyyy-MM-ddTHH:mm:sszzz", CultureInfo.InvariantCulture));
            else if (key == "Author")
                Set(name, new XElement(XmpNames.Sequence, new XElement(XmpNames.ListItem, text)));
            else if (name.Namespace == DublinCore)
                Set(name, new XElement(Rdf + "Alt", new XElement(XmpNames.ListItem, new XAttribute(XNamespace.Xml + "lang", "x-default"), text)));
            else
                Set(name, text);
        }

        return;

        // A property can be an element or an attribute of any description.
        void Set(XName name, object value)
        {
            foreach (var d in root.Elements(XmpNames.Description))
            {
                d.Attribute(name)?.Remove();
                d.Elements(name).Remove();
            }

            description.Add(new XElement(name, value));
        }
    }

    /// <summary>The text without the characters that XML cannot hold.</summary>
    internal static string Clean(string text) => string.Concat(text.Where(XmlConvert.IsXmlChar));

    // /Rect, made larger where the points of the annotation and its line lie outside.
    private static PdfArray CoverPoints(PdfDictionary annotation, PdfDocumentCore core)
    {
        var box = AnnotationAppearance.GetRect(core, annotation)!.ToArray();
        var width = Math.Max(1, FieldAppearance.ReadBorderWidth(core, annotation));
        var lists = new[] { "QuadPoints", "L", "Vertices" }.Select(k => core.ResolveAny(annotation[k]))
            .Concat((core.ResolveAny(annotation[PdfName.InkList]) as PdfArray)?.Elements.Select(core.ResolveAny) ?? []);
        foreach (var points in lists.Select(static l => l.ReadDoubleArray()).OfType<double[]>())
        {
            for (var i = 0; i < points.Length; i++)
            {
                box[i % 2] = Math.Min(box[i % 2], points[i] - (5 * width)); // room for line ends
                box[(i % 2) + 2] = Math.Max(box[(i % 2) + 2], points[i] + (5 * width));
            }
        }

        return new PdfArray([.. box.Select(static v => new PdfReal(v))]);
    }

    private void FixAnnotations(List<PdfIndirectObject> objects, PdfDocumentCore core, Func<PdfObject, PdfIndirectReference> add)
    {
        var index = new Dictionary<int, int>();
        for (var i = 0; i < objects.Count; i++)
            index[objects[i].ObjectNumber] = i;

        foreach (var number in core.PageTree.Leaves.Select(static l => l.ObjNum).Distinct())
        {
            if (!index.TryGetValue(number, out var at) || objects[at].Value is not PdfDictionary page || core.ResolveAny(page[PdfName.Annots]) is not PdfArray annotations)
                continue;

            var direct = false;
            var fixedOnes = annotations.Elements.Select(entry =>
                {
                    if (entry is PdfDictionary own)
                    {
                        direct = true;
                        return Fix(own);
                    }

                    if (entry is PdfIndirectReference r && index.TryGetValue(r.ObjectNumber, out var i) && objects[i].Value is PdfDictionary annotation)
                        objects[i] = new PdfIndirectObject(r.ObjectNumber, 0, Fix(annotation));
                    return entry;
                }
            ).ToArray();
            if (!direct)
                continue;

            if (page[PdfName.Annots] is PdfIndirectReference list && index.TryGetValue(list.ObjectNumber, out var l))
                objects[l] = new PdfIndirectObject(list.ObjectNumber, 0, new PdfArray(fixedOnes));
            else
                objects[at] = new PdfIndirectObject(number, 0, page.With(PdfName.Annots.Value, new PdfArray(fixedOnes)));
        }

        return;

        PdfDictionary Fix(PdfDictionary annotation)
        {
            // It must print, and have one look only (ISO 19005-1 §6.5.3).
            var entries = new Dictionary<string, PdfObject>(annotation.Entries) { [PdfName.F.Value] = new PdfInteger(core.ResolveAny(annotation[PdfName.F]).ReadInt() | 4) };
            if (core.ResolveDict(annotation[PdfName.AP]) is { } looks && ContentRedactor.Without(looks, "D", "R") is { } normal)
                entries[PdfName.AP.Value] = normal;

            // The file has to bring the look that a viewer would make up (ISO 19005-2 §6.3.3), unless that breaks another rule.
            if (annotation[PdfName.AP] is null && AnnotationShape.Create(core, annotation) is { } shape &&
                core.ResolveDict(shape.Dictionary[PdfName.Resources])?[PdfName.Font] is null && !(IsPart1 && (FindTransparency(shape, core) is not null || IsTransparencyGroup(shape.Dictionary, core))))
            {
                // The shape has the coordinates of the page. A viewer fits /BBox into /Rect (§12.5.5), so both have to be the same.
                var box = CoverPoints(annotation, core);
                entries[PdfName.Rect.Value] = box;
                entries[PdfName.AP.Value] = new PdfDictionary(new Dictionary<string, PdfObject> { [PdfName.N.Value] = add(new PdfStream(shape.Dictionary.With(PdfName.BBox.Value, box), shape.Data)) });
            }

            return new PdfDictionary(entries);
        }
    }
}
