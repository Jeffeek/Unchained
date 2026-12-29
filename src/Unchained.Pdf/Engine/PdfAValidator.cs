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

/// <summary>
///     Validates a PDF document against ISO 19005 PDF/A conformance profiles.
///     Rule IDs correspond to ISO 19005-1 (PDF/A-1) clause numbers.
/// </summary>
internal static class PdfAValidator
{
    // ── §6.5 Annotations ─────────────────────────────────────────────────────

    private static readonly HashSet<string> ProhibitedAnnotationTypes =
    [
        with(StringComparer.Ordinal),
        "Sound", "Movie", "Screen", "FileAttachment", "3D"
    ];

    // ── §6.6 Actions ──────────────────────────────────────────────────────────

    private static readonly HashSet<string> ProhibitedActionTypes =
    [
        with(StringComparer.Ordinal),
        "Launch", "Sound", "Movie", "ResetForm", "ImportData",
        "JavaScript", "SetOCGState", "Trans", "GoTo3DView"
    ];
    // ── Entry point ───────────────────────────────────────────────────────────

    internal static PdfAValidationResult Validate(byte[] pdfBytes, PdfAProfile profile)
    {
        PdfDocumentCore core;
        try
        {
            core = PdfDocumentCore.Parse(pdfBytes);
        }
        catch (PdfEncryptedException)
        {
            // Encryption is itself a PDF/A-1b violation (§6.1.3).
            // Return immediately with that single violation.
            return new PdfAValidationResult
            {
                Profile = profile,
                Violations = [E("6.1.3", "Encrypted documents are not permitted in PDF/A.")]
            };
        }
        catch (PdfException ex)
        {
            return new PdfAValidationResult
            {
                Profile = profile,
                Violations = [E("6.1", $"PDF structure is invalid and could not be parsed: {ex.Message}")]
            };
        }

        var v = new List<PdfAViolation>();

        // ── §6.1 File structure ───────────────────────────────────────────────
        CheckPdfVersion(pdfBytes, profile, v);
        CheckEncryption(core, v);
        CheckFileId(core, v);
        CheckLzwFilters(core, v);

        // ── §6.2 Graphics ─────────────────────────────────────────────────────
        var isPart1 = profile is PdfAProfile.PdfA1A or PdfAProfile.PdfA1B;
        var usage = FontUsage.Collect(core);
        CheckOutputIntent(core, usage, isPart1, v);
        if (isPart1)
            CheckTransparency(core, v);

        // ── §6.3 Fonts ────────────────────────────────────────────────────────
        CheckFontsEmbedded(core, usage, v);
        if (isPart1)
            CheckSubsetLists(core, v);

        // ── §6.5 Annotations ─────────────────────────────────────────────────
        CheckAnnotations(core, isPart1, v);
        CheckOptionalContent(core, isPart1, v);

        // ── §6.6 Actions ──────────────────────────────────────────────────────
        CheckActions(core, v);

        // ── §6.7 Metadata ─────────────────────────────────────────────────────
        CheckXmpMetadata(core, profile, v);
        if (core.ResolveAny(core.ResolveDict(core.Catalog[PdfName.AcroForm])?["NeedAppearances"]) is PdfBoolean { Value: true })
            v.Add(E("6.9", "The form tells the viewer to draw the fields itself (/NeedAppearances true)."));

        // ── §6.8 Optional / embedded content ─────────────────────────────────
        if (profile != PdfAProfile.PdfA3B)
            CheckEmbeddedFiles(core, v);
        CheckCollection(core, v);

        return new PdfAValidationResult
        {
            Profile = profile,
            Violations = v
                .OrderBy(static x => x.Severity)
                .ThenBy(static x => x.RuleId, StringComparer.OrdinalIgnoreCase)
                .ToList()
        };
    }

    // ── §6.1.2 File header ────────────────────────────────────────────────────

    private static void CheckPdfVersion(byte[] bytes, PdfAProfile profile, ICollection<PdfAViolation> v)
    {
        // First 8 bytes: %PDF-1.x
        if (bytes.Length < 8)
        {
            v.Add(E("6.1.2", "File is too short to contain a valid PDF header."));
            return;
        }

        var header = Encoding.ASCII.GetString(bytes, 0, 8);
        if (!header.StartsWith("%PDF-", StringComparison.Ordinal))
        {
            v.Add(E("6.1.2", $"File header does not start with '%PDF-'. Found: '{header[..5]}'."));
            return;
        }

        var verStr = header[5..];
        if (!double.TryParse(verStr, NumberStyles.Float, CultureInfo.InvariantCulture, out var ver))
        {
            v.Add(E("6.1.2", $"Cannot parse PDF version from header: '{verStr}'."));
            return;
        }

        // PDF/A-1 requires PDF 1.0–1.4; PDF/A-2 requires 1.0–1.7
        var maxVer = profile is PdfAProfile.PdfA1B or PdfAProfile.PdfA1A ? 1.4 : 1.7;
        if (ver > maxVer)
            v.Add(E("6.1.2", $"PDF version {ver:F1} exceeds maximum {maxVer:F1} for {profile}."));
    }

    // ── §6.1.3 No encryption ──────────────────────────────────────────────────

    private static void CheckEncryption(PdfDocumentCore core, ICollection<PdfAViolation> v)
    {
        if (core.IsEncrypted)
            v.Add(E("6.1.3", "Encrypted documents are not permitted in PDF/A."));
    }

    // ── §6.1.3 File ID ────────────────────────────────────────────────────────

    private static void CheckFileId(PdfDocumentCore core, ICollection<PdfAViolation> v)
    {
        var id = core.Trailer.Get<PdfArray>(PdfName.ID);
        if (id is null || id.Count < 2)
            v.Add(E("6.1.3", "Trailer is missing required /ID array."));
    }

    // ── §6.1.10 LZWDecode not permitted ──────────────────────────────────────

    private static void CheckLzwFilters(PdfDocumentCore core, ICollection<PdfAViolation> v)
    {
        foreach (var obj in core.CollectObjects())
        {
            var dict = obj.Value switch
            {
                PdfStream s => s.Dictionary,
                PdfDictionary d => d,
                _ => null
            };

            var filter = dict?[PdfName.Filter];
            if (filter is null)
                continue;

            var names = filter switch
            {
                PdfName n => [n.Value],
                PdfArray a => a.Elements.OfType<PdfName>().Select(static n => n.Value).ToArray(),
                _ => []
            };

            if (names.Any(static n => n is "LZWDecode" or "LZW"))
                v.Add(E("6.1.10", "LZWDecode filter is not permitted in PDF/A.", obj.ObjectNumber));
        }
    }

    // ── §6.2.2 Output intent, §6.2.3.3 Device colours ─────────────────────────

    private static void CheckOutputIntent(PdfDocumentCore core, FontUsage usage, bool isPart1, ICollection<PdfAViolation> v)
    {
        foreach (var obj in core.CollectObjects())
        {
            AddResourceColors(obj.Value);
            // PDF 1.4 knows the profiles of version 2 only (§6.2.3.2). Byte 8 is the version, byte 16 starts the name of the colour space.
            if (obj.Value is not PdfArray { Count: 2 } space || core.ResolveAny(space[0]) is not PdfName { Value: "ICCBased" } || core.ResolveStream(space[1]) is not { } source || Decode(source) is not { Length: > 20 } data)
                continue;

            if (isPart1 && data[8] > 2)
                v.Add(E("6.2.3.2", $"An ICC profile has version {data[8]}, but PDF/A-1 permits version 2 only.", obj.ObjectNumber));
            if (isPart1 && IccProfile.TryRead(source, () => data) is { } known && known.Components != core.ResolveAny(source.Dictionary["N"]).ReadInt())
                v.Add(E("6.2.3.2", "The number of components (/N) of an ICC profile is wrong.", obj.ObjectNumber));
        }

        var profile = (core.ResolveAny(core.Catalog["OutputIntents"]) as PdfArray)?.Elements.Select(core.ResolveDict)
            .Where(static i => i?.GetName("S") == "GTS_PDFA1").Select(i => core.ResolveStream(i!["DestOutputProfile"])).FirstOrDefault(static p => p is not null);
        if (profile is null)
        {
            const string text = "The document has no PDF/A output intent with an ICC profile";
            v.Add(usage.DeviceColors.Count > 0 ? E("6.2.2", $"{text}, which its device colors ({string.Join(", ", usage.DeviceColors.Order(StringComparer.Ordinal))}) need.") : W("6.2.2", $"{text}."));
            return;
        }

        if (IccProfile.TryRead(profile, () => core.DecodeStream(profile)) is not { } icc)
        {
            v.Add(E("6.2.2", "The ICC profile of the output intent cannot be read."));
            return;
        }

        foreach (var (space, components) in (ReadOnlySpan<(string, int)>)[(PdfConstants.DeviceRgb, 3), (PdfConstants.DeviceCmyk, 4)])
        {
            if (usage.DeviceColors.Contains(space) && icc.Components != components)
                v.Add(E("6.2.3.3", $"The document uses /{space}, but the profile of its output intent has {icc.Components} components."));
        }

        return;

        byte[]? Decode(PdfStream stream)
        {
            try
            {
                return core.DecodeStream(stream).ToArray();
            }
            catch (PdfException)
            {
                return null;
            }
        }

        // Images and shadings name their colour space, and resources list them. Metadata of a profile (/Alternate) does not count.
        void AddResourceColors(PdfObject value)
        {
            switch (value)
            {
                case PdfStream s:
                    AddResourceColors(s.Dictionary);
                break;
                case PdfArray a:
                    foreach (var element in a.Elements)
                        AddResourceColors(element);
                break;
                case PdfDictionary d:
                    foreach (var (key, entry) in d.Entries)
                    {
                        if (key != PdfName.ColorSpace.Value)
                            AddResourceColors(entry);
                        else if (core.ResolveAny(entry) is PdfDictionary named)
                            named.Entries.Where(static n => !n.Key.StartsWith("Default", StringComparison.Ordinal)).ToList().ForEach(n => usage.AddColors(n.Value));
                        else
                            usage.AddColors(entry);
                    }

                break;
            }
        }
    }

    // ── §6.4 Transparency ─────────────────────────────────────────────────────

    private static void CheckTransparency(PdfDocumentCore core, ICollection<PdfAViolation> v)
    {
        foreach (var obj in core.CollectObjects())
        {
            if (PdfAConverter.FindTransparency(obj.Value, core) is { } entry)
                v.Add(E("6.4", $"Transparency ({entry}) is not permitted in PDF/A-1. PDF/A-2 allows it.", obj.ObjectNumber));
            if ((obj.Value as PdfDictionary ?? (obj.Value as PdfStream)?.Dictionary) is { } dict && PdfAConverter.IsTransparencyGroup(dict, core))
                v.Add(E("6.4", "A transparency group is not permitted in PDF/A-1.", obj.ObjectNumber));
        }
    }

    // ── §6.3 Fonts embedded ───────────────────────────────────────────────────

    // §6.3.5 — a part of a font has to list the characters that it holds.
    private static void CheckSubsetLists(PdfDocumentCore core, ICollection<PdfAViolation> v)
    {
        foreach (var obj in core.CollectObjects())
        {
            if (obj.Value is not PdfDictionary font || !(font.IsSubtype("Type0") || font.IsSubtype("Type1")) || !FontGlyphs.IsSubset(core, font) || FontGlyphs.Descriptor(core, font) is not { } descriptor)
                continue;

            var key = font.IsSubtype("Type0") ? "CIDSet" : "CharSet";
            if (descriptor[key] is null)
                v.Add(E("6.3.5", $"The descriptor of the font subset {font.GetName(PdfName.BaseFont.Value)} has no /{key}.", obj.ObjectNumber));
        }
    }

    private static void CheckFontsEmbedded(PdfDocumentCore core, FontUsage usage, ICollection<PdfAViolation> v)
    {
        // Fonts that are no objects of their own are found by their use.
        var numbered = core.CollectObjects().Select(static o => o.Value).ToHashSet<PdfObject>(ReferenceEqualityComparer.Instance);
        foreach (var font in usage.Glyphs.Keys.Where(f => !numbered.Contains(f) && !f.IsSubtype("Type3") && FontGlyphs.ProgramKey(FontGlyphs.Descriptor(core, f)) is null))
            v.Add(E("6.3.3", $"Font '{font.GetName(PdfName.BaseFont.Value) ?? "(unnamed)"}' is not embedded."));

        var seen = new HashSet<int>();
        foreach (var obj in core.CollectObjects())
        {
            var dict = obj.Value as PdfDictionary ?? (obj.Value as PdfStream)?.Dictionary;
            if (dict is null)
                continue;
            if (dict.GetName(PdfName.Type.Value) != PdfName.Font.Value)
                continue;
            if (!seen.Add(obj.ObjectNumber))
                continue;

            var subtype = dict.GetName(PdfName.Subtype.Value);
            if (subtype is "Type0" or "Type3")
                continue; // the descendant font counts, or the font has procedures and no file

            // Standard 14 fonts MUST be embedded in PDF/A-1
            var baseName = dict.GetName(PdfName.BaseFont.Value);

            var descriptor = Resolve<PdfDictionary>(dict[PdfName.FontDescriptor], core);
            if (descriptor is null)
            {
                if (subtype is not ("Type3" or "Type0"))
                    v.Add(E("6.3.3", $"Font '{baseName ?? "(unnamed)"}' (obj {obj.ObjectNumber}) is missing /FontDescriptor.", obj.ObjectNumber));

                continue;
            }

            var hasFile = descriptor[PdfName.FontFile] is not null ||
                          descriptor[PdfName.FontFile2] is not null ||
                          descriptor[PdfName.FontFile3] is not null;

            if (!hasFile)
            {
                v.Add(
                    E(
                        "6.3.3",
                        $"Font '{baseName ?? "(unnamed)"}' (obj {obj.ObjectNumber}) is not embedded. " +
                        "All fonts — including Standard 14 — must be embedded in PDF/A-1.",
                        obj.ObjectNumber
                    )
                );
            }
        }
    }

    // PDF/A-1 §6.1.13 forbids optional content; PDF/A-2 §6.9 wants named configurations that do not switch by themselves.
    private static void CheckOptionalContent(PdfDocumentCore core, bool isPart1, ICollection<PdfAViolation> v)
    {
        if (core.ResolveDict(core.Catalog["OCProperties"]) is not { } properties)
            return;

        if (isPart1)
        {
            v.Add(E("6.1.13", "Optional content (/OCProperties) is not permitted in PDF/A-1."));
            return;
        }

        foreach (var config in ((core.ResolveAny(properties["Configs"]) as PdfArray)?.Elements ?? []).Append(properties["D"] ?? PdfNull.Instance).Select(core.ResolveDict))
        {
            if (config is not null && (config["Name"] is null || config["AS"] is not null))
                v.Add(E("6.9", "A configuration of the optional content has no /Name, or has /AS."));
        }
    }

    private static void CheckAnnotations(PdfDocumentCore core, bool isPart1, ICollection<PdfAViolation> v)
    {
        for (var page = 1; page <= core.PageCount; page++)
        {
            var pageDict = core.GetPage(page);
            var annots = core.ResolveAnnots(pageDict);

            if (annots is null)
                continue;

            foreach (var dict in annots.Elements.Select(core.ResolveDict))
            {
                if (dict is null)
                    continue;

                var subtype = dict.GetName(PdfName.Subtype.Value) ?? string.Empty;

                // Prohibited annotation types
                if (ProhibitedAnnotationTypes.Contains(subtype))
                    v.Add(E("6.5.3", $"Annotation type /{subtype} is not permitted in PDF/A-1.", pageNumber: page));

                // Print flag (bit 2 = 0x4) must be set
                var flags = (int)(dict.Get<PdfInteger>("F")?.Value ?? 0);
                if ((flags & 4) == 0 && subtype != PdfName.Widget.Value)
                    v.Add(E("6.5.3", $"/{subtype} annotation on page {page} does not have the Print flag (bit 3) set.", pageNumber: page));

                // Widget annotations must have an appearance stream
                if (subtype == PdfName.Widget.Value && dict[PdfName.AP] is null)
                    v.Add(E("6.5.4", $"Widget annotation on page {page} is missing an appearance stream (/AP).", pageNumber: page));
                else if (!isPart1 && subtype is not ("Popup" or "Link") && dict[PdfName.AP] is null && AnnotationAppearance.GetRect(core, dict) is { } r && (r[2] > r[0] || r[3] > r[1]))
                    v.Add(E("6.3.3", $"/{subtype} annotation on page {page} is missing an appearance stream (/AP).", pageNumber: page));
            }
        }
    }

    private static void CheckActions(PdfDocumentCore core, ICollection<PdfAViolation> v)
    {
        // Catalog must not have /AA (additional actions)
        if (core.Catalog[PdfName.AA.Value] is not null)
            v.Add(E("6.6.1", "Catalog contains /AA (additional actions), which is not permitted in PDF/A-1."));

        // Catalog /OpenAction must not be a prohibited action
        CheckActionDict(core.Catalog[PdfName.OpenAction], core, "catalog /OpenAction", v);

        // Scan all objects for prohibited action dicts
        foreach (var obj in core.CollectObjects().Where(static o => o.Value is PdfDictionary))
        {
            var dict = (PdfDictionary)obj.Value;

            // Check /A entry (action on annotations, links, etc.)
            CheckActionDict(dict[PdfName.A], core, $"object {obj.ObjectNumber}", v, obj.ObjectNumber);

            // Check /AA entry (additional actions on fields/pages)
            if (dict[PdfName.AA] is not PdfDictionary aaDict)
                continue;

            foreach (var (_, aAction) in aaDict.Entries)
                CheckActionDict(aAction, core, $"object {obj.ObjectNumber} /AA", v, obj.ObjectNumber);
        }
    }

    private static void CheckActionDict(
        PdfObject? actionObj,
        PdfDocumentCore core,
        string location,
        ICollection<PdfAViolation> v,
        int? objNum = null
    )
    {
        if (actionObj is null)
            return;

        var dict = core.ResolveDict(actionObj);

        if (dict is null)
            return;

        var actionType = dict.GetName("S") ?? string.Empty;

        if (ProhibitedActionTypes.Contains(actionType))
            v.Add(E("6.6.2", $"Action type /{actionType} in {location} is not permitted in PDF/A-1.", objNum));
    }

    // ── §6.7 Metadata ─────────────────────────────────────────────────────────

    private static void CheckXmpMetadata(PdfDocumentCore core, PdfAProfile profile, ICollection<PdfAViolation> v)
    {
        var metaObj = core.Catalog[PdfName.Metadata];
        var metaStream = core.ResolveStream(metaObj);

        if (metaStream is null)
        {
            v.Add(E("6.7.2", "Catalog is missing required /Metadata XMP stream."));
            return;
        }

        string xmp;
        try
        {
            xmp = Encoding.UTF8.GetString(StreamFilters.Decode(metaStream).Span);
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

            if (conf is null)
                v.Add(E("6.7.2", "XMP metadata is missing required pdfaid:conformance property."));
            else if (!string.Equals(conf, expectedConf, StringComparison.OrdinalIgnoreCase))
                v.Add(E("6.7.2", $"pdfaid:conformance is '{conf}' but expected '{expectedConf}' for {profile}."));

            // §6.7.3 — /Info and the metadata say the same.
            if (expectedPart == "1" && core.Info is { } info)
            {
                foreach (var (key, name) in PdfAConverter.InfoProperties)
                {
                    if (core.ResolveAny(info[key]) is not PdfString entry)
                        continue;

                    var (said, found) = (entry.ToText(), Find(name));
                    if (name.Namespace == PdfAConverter.DublinCore && doc.Descendants(name).Descendants(PdfAConverter.Rdf + "li").FirstOrDefault() is { } item)
                        found = item.Value;
                    if (PdfDate.Parse(said) is { } date && key.EndsWith("Date", StringComparison.Ordinal)
                            ? !DateTimeOffset.TryParse(found, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var other) || other != date
                            : found != PdfAConverter.Clean(said))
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

    // ── §6.8 Embedded files / Collections ────────────────────────────────────

    private static void CheckEmbeddedFiles(PdfDocumentCore core, ICollection<PdfAViolation> v)
    {
        // /Names /EmbeddedFiles must not be present (for PDF/A-1 and PDF/A-2)
        var names = Resolve<PdfDictionary>(core.Catalog[PdfName.Names], core);
        if (names?[PdfName.EmbeddedFiles] is not null)
            v.Add(E("6.8", "Embedded file attachments (/Names /EmbeddedFiles) are not permitted in PDF/A-1/2."));
    }

    private static void CheckCollection(PdfDocumentCore core, ICollection<PdfAViolation> v)
    {
        if (core.Catalog[PdfName.Collection] is not null)
            v.Add(E("6.8", "/Collection (PDF Portfolio) is not permitted in PDF/A."));
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private static T? Resolve<T>(PdfObject? obj, PdfDocumentCore core)
        where T : PdfObject =>
        obj switch
        {
            T direct => direct,
            PdfIndirectReference r => core.ResolveIndirect(r.ObjectNumber).Value as T,
            _ => null
        };

    // ReSharper disable once BadListLineBreaks
    private static PdfAViolation E(
        string ruleId,
        string description,
        int? objectNumber = null,
        int? pageNumber = null
    ) =>
        new(ruleId, description, PdfAViolationSeverity.Error, objectNumber, pageNumber);

    // ReSharper disable once BadListLineBreaks
    private static PdfAViolation W(
        string ruleId,
        string description,
        int? objectNumber = null,
        int? pageNumber = null
    ) =>
        new(ruleId, description, PdfAViolationSeverity.Warning, objectNumber, pageNumber);
}
