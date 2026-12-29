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
internal static partial class PdfAValidator
{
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
        var isPart1 = profile is PdfAProfile.PdfA1A or PdfAProfile.PdfA1B;
        CheckPdfVersion(pdfBytes, profile, v);
        CheckEncryption(core, v);
        CheckFileId(core, v);
        CheckFileLayout(core, pdfBytes, isPart1, v);
        var objects = core.CollectObjects();
        CheckObjectSyntax(core, pdfBytes, objects, v);
        CheckValues(core, objects, isPart1, v);

        // ── §6.2 Graphics ─────────────────────────────────────────────────────
        var content = new ContentRules(core, isPart1, v);
        var usage = FontUsage.Collect(core, content.Check);
        CheckOutputIntent(core, objects, usage, isPart1, v);
        CheckDrawnXObjects(core, usage, isPart1, v);
        if (isPart1)
            CheckTransparency(core, v);

        // ── §6.3 Fonts ────────────────────────────────────────────────────────
        CheckFontsEmbedded(core, usage, v);
        if (isPart1)
            CheckSubsetLists(core, v);
        CheckUsedFonts(core, usage, isPart1, v);

        // ── §6.5 Annotations ─────────────────────────────────────────────────
        CheckAnnotations(core, isPart1, v);
        CheckOptionalContent(core, isPart1, v);

        // ── §6.6 Actions ──────────────────────────────────────────────────────
        CheckActions(core, isPart1, v);
        CheckInteractiveEntries(core, isPart1, v);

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

    // ── §6.2.2 Output intent, §6.2.3.3 Device colours ─────────────────────────

    private static void CheckOutputIntent(PdfDocumentCore core, IReadOnlyList<PdfIndirectObject> objects, FontUsage usage, bool isPart1, ICollection<PdfAViolation> v)
    {
        foreach (var obj in objects)
            AddResourceColors(obj.Value);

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

        // Shadings name their colour space, and resources list them. Images count where they are drawn, with the default
        // colour spaces of that place. Metadata of a profile (/Alternate) does not count.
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
                case PdfDictionary d when !d.IsSubtype("Image"):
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

        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var config in ((core.ResolveAny(properties["Configs"]) as PdfArray)?.Elements ?? []).Append(properties["D"] ?? PdfNull.Instance).Select(core.ResolveDict))
        {
            if (config is null)
                continue;
            if (config["Name"] is null || config["AS"] is not null)
                v.Add(E("6.9", "A configuration of the optional content has no /Name, or has /AS."));
            if (core.ResolveAny(config["Name"]) is PdfString name && !names.Add(name.ToText()))
                v.Add(E("6.9", "Two configurations of the optional content have the same /Name."));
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
