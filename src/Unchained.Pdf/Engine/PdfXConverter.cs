using System.Text;
using System.Xml.Linq;
using Unchained.Pdf.Core;
using Unchained.Pdf.Document;
using Unchained.Pdf.Engine.PageResources;
using Unchained.Pdf.Models;

namespace Unchained.Pdf.Engine;

/// <summary>
///     Converts a document to a PDF/X-conformant structure (ISO 15930): adds an
///     <c>/OutputIntents</c> array describing the target print condition with a
///     <c>/GTS_PDFX</c> subtype, a <c>GTS_PDFXVersion</c> marker, and pdfxid XMP metadata.
///     This applies the required structural markers; it does not perform colour conversion
///     (e.g. RGB→CMYK), which would require an ICC colour-management engine.
/// </summary>
internal sealed class PdfXConverter(PdfXProfile profile, string outputConditionIdentifier) : PdfConversionBase
{
    private int _intentNumber;
    private int _infoNumber;

    protected override ReadOnlySpan<byte> BuildXmp(PdfDocumentCore core, IReadOnlyDictionary<string, PdfObject> catalogEntries)
    {
        var existing = XmpDocumentHelper.ReadExistingXmp(catalogEntries, core);
        var xmpDoc = (existing is not null ? XmpDocumentHelper.TryParse(existing) : null) ?? XmpDocumentHelper.CreateMinimalXmp();

        XNamespace rdf = "http://www.w3.org/1999/02/22-rdf-syntax-ns#";
        XNamespace pdfxid = "http://www.npes.org/pdfx/ns/id/";
        var rdfRoot = xmpDoc.Descendants(XmpNames.Rdf).FirstOrDefault();

        if (rdfRoot is null)
            return Encoding.UTF8.GetBytes(xmpDoc.ToString());

        var desc = rdfRoot.Elements(XmpNames.Description).FirstOrDefault(d => d.Attribute(XmpNames.About) is not null)
                   ?? new XElement(XmpNames.Description, new XAttribute(XmpNames.About, ""));
        if (!rdfRoot.Elements(XmpNames.Description).Contains(desc))
            rdfRoot.Add(desc);
        if (desc.Attribute(XNamespace.Xmlns + "pdfxid") is null)
            desc.Add(new XAttribute(XNamespace.Xmlns + "pdfxid", pdfxid.NamespaceName));
        XmpDocumentHelper.SetOrAdd(desc, pdfxid + "GTS_PDFXVersion", VersionString(profile));

        return Encoding.UTF8.GetBytes(xmpDoc.ToString());
    }

    protected override int PreMetadataHook(List<PdfIndirectObject> objects, int maxObj)
    {
        // ── OutputIntents ──────────────────────────────────────────────────
        _intentNumber = maxObj + 1;
        var intentDict = new PdfDictionary(
            new Dictionary<string, PdfObject>
            {
                [PdfName.Type.Value] = PdfName.OutputIntent,
                [PdfName.S.Value] = PdfName.GTS_PDFX,
                [PdfName.OutputConditionIdentifier.Value] = PdfString.FromText(outputConditionIdentifier),
                [PdfName.Info.Value] = PdfString.FromText(outputConditionIdentifier),
                [PdfName.RegistryName.Value] = PdfString.FromLatin1("http://www.color.org")
            }
        );
        objects.Add(new PdfIndirectObject(_intentNumber, 0, intentDict));
        // Catalog will add the reference in the base class
        return 1; // one object added
    }

    protected override void PostCatalogRebuild(List<PdfIndirectObject> objects, PdfDocumentCore core)
    {
        // Add OutputIntents reference to catalog
        var (catalogObjNum, catalogIdx) = ResolveCatalog(core, objects);
        if (catalogIdx >= 0 && objects[catalogIdx].Value is PdfDictionary cat)
        {
            // Intents of other standards stay; the new one replaces an older PDF/X one (§14.11.5).
            // One for the same condition stays instead, as it may bring the profile; the new one is then pruned.
            var intents = (core.ResolveAny(cat[PdfName.OutputIntents]) as PdfArray)?.Elements ?? [];
            var same = intents.FirstOrDefault(e => core.ResolveDict(e) is { } d && d.GetName(PdfName.S.Value) == "GTS_PDFX" &&
                                                   (core.ResolveAny(d[PdfName.OutputConditionIdentifier]) as PdfString)?.ToText() == outputConditionIdentifier);
            var others = intents.Where(e => core.ResolveDict(e) is { } d && d.GetName(PdfName.S.Value) != "GTS_PDFX");
            var entries = new Dictionary<string, PdfObject>(cat.Entries)
            {
                [PdfName.OutputIntents.Value] = new PdfArray([.. others, same ?? new PdfIndirectReference(_intentNumber, 0)])
            };
            objects[catalogIdx] = new PdfIndirectObject(catalogObjNum, objects[catalogIdx].Generation, new PdfDictionary(entries));
        }

        // Info dict needs GTS_PDFXVersion + a Title (PDF/X requires both)
        var existingInfo = core.ResolveDict(core.Trailer[PdfName.Info]);
        // A new object must not take the number of an existing one, such as the intent.
        _infoNumber = core.Trailer[PdfName.Info] is PdfIndirectReference infoRef && existingInfo is not null
            ? infoRef.ObjectNumber
            : objects.Max(static o => o.ObjectNumber) + 1;
        var infoEntries = existingInfo is null ? new Dictionary<string, PdfObject>() : new(existingInfo.Entries);

        infoEntries["GTS_PDFXVersion"] = PdfString.FromLatin1(VersionString(profile));
        if (!infoEntries.ContainsKey(PdfName.Title.Value))
            infoEntries[PdfName.Title.Value] = PdfString.FromLatin1("Untitled");

        var infoIdx = objects.FindIndex(o => o.ObjectNumber == _infoNumber);
        if (infoIdx >= 0)
            objects[infoIdx] = new PdfIndirectObject(_infoNumber, 0, new PdfDictionary(infoEntries));
        else
            objects.Add(new PdfIndirectObject(_infoNumber, 0, new PdfDictionary(infoEntries)));
    }

    // The trailer of the source may have no /Info, and an unreferenced dictionary is pruned.
    protected override void FinalizeTrailer(Dictionary<string, PdfObject> trailerEntries, List<PdfIndirectObject> objects, PdfDocumentCore core) =>
        trailerEntries[PdfName.Info.Value] = new PdfIndirectReference(_infoNumber, 0);

    private static string VersionString(PdfXProfile p) => p switch
    {
        PdfXProfile.PdfX1A2001 => "PDF/X-1a:2001",
        PdfXProfile.PdfX1A2003 => "PDF/X-1a:2003",
        PdfXProfile.PdfX32002 => "PDF/X-3:2002",
        PdfXProfile.PdfX32003 => "PDF/X-3:2003",
        PdfXProfile.PdfX4 => "PDF/X-4",
        _ => "PDF/X-1a:2001"
    };
}
