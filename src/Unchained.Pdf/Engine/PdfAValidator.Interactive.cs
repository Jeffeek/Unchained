using Unchained.Pdf.Content;
using Unchained.Pdf.Core;
using Unchained.Pdf.Document;
using Unchained.Pdf.Engine.PageResources;
using Unchained.Pdf.Models;

namespace Unchained.Pdf.Engine;

// Annotations, actions, forms and the other things that a reader can do with a document.
internal static partial class PdfAValidator
{
    // §6.5.2 and, for part 2, §6.3.1. Reported as 6.5.3, as before.
    private static readonly HashSet<string> Part1Annotations =
    [
        with(StringComparer.Ordinal),
        "Text", "Link", "FreeText", "Line", "Square", "Circle", "Highlight", "Underline", "Squiggly", "StrikeOut", "Stamp", "Ink", "Popup", "Widget", "PrinterMark", "TrapNet"
    ];

    private static readonly HashSet<string> Part2Annotations =
    [
        with(StringComparer.Ordinal),
        .. Part1Annotations, "Polygon", "PolyLine", "Caret", "FileAttachment", "Watermark", "Redact"
    ];

    private static void CheckAnnotations(PdfDocumentCore core, bool isPart1, ICollection<PdfAViolation> v)
    {
        var rgb = isPart1 && HasRgbOutput(core);
        for (var page = 1; page <= core.PageCount; page++)
        {
            var annots = core.ResolveAnnots(core.GetPage(page));
            if (annots is null)
                continue;

            foreach (var dict in annots.Elements.Select(core.ResolveDict))
            {
                if (dict is null)
                    continue;

                var subtype = dict.GetName(PdfName.Subtype.Value) ?? string.Empty;
                if (!(isPart1 ? Part1Annotations : Part2Annotations).Contains(subtype))
                    v.Add(E("6.5.3", $"Annotation type /{subtype} is not permitted in PDF/A.", pageNumber: page));

                // It prints, and nothing hides it (part 2 allows a popup without flags).
                var flags = core.ResolveAny(dict[PdfName.F]).ReadInt();
                var hidden = isPart1 ? 1 | 2 | 32 : 1 | 2 | 32 | 256;
                if ((flags & 4) == 0 && !(!isPart1 && subtype == PdfConstants.SubtypePopup && dict[PdfName.F] is null))
                    v.Add(E("6.5.3", $"/{subtype} annotation on page {page} does not have the Print flag (bit 3) set.", pageNumber: page));
                else if ((flags & hidden) != 0)
                    v.Add(E("6.5.3", $"/{subtype} annotation on page {page} is hidden or not viewable.", pageNumber: page));

                if (isPart1 && !rgb && (dict[PdfName.C] is not null || dict[PdfName.IC] is not null))
                    v.Add(E("6.5.3", $"/{subtype} annotation on page {page} has a color (/C, /IC), which needs an RGB output intent.", pageNumber: page));

                CheckAppearance(core, dict, subtype, isPart1, page, v);
            }
        }
    }

    private static void CheckAppearance(PdfDocumentCore core, PdfDictionary annotation, string subtype, bool isPart1, int page, ICollection<PdfAViolation> v)
    {
        var looks = core.ResolveDict(annotation[PdfName.AP]);
        if (looks is null)
        {
            var sized = AnnotationAppearance.GetRect(core, annotation) is { } r && (r[2] > r[0] || r[3] > r[1]);
            // Widget annotations must have an appearance stream
            if (subtype == PdfName.Widget.Value && (isPart1 || sized))
                v.Add(E("6.5.4", $"Widget annotation on page {page} is missing an appearance stream (/AP).", pageNumber: page));
            else if (!isPart1 && subtype is not (PdfConstants.SubtypePopup or PdfConstants.SubtypeLink or PdfConstants.SubtypeWidget) && sized)
                v.Add(E("6.3.3", $"/{subtype} annotation on page {page} is missing an appearance stream (/AP).", pageNumber: page));
            return;
        }

        // A button has a look for each state; every other annotation has one.
        var button = subtype == PdfName.Widget.Value && FieldType(core, annotation) == PdfConstants.FieldTypeButton;
        var normal = core.ResolveAny(looks[PdfName.N]);
        if (looks.Entries.Count != 1 || normal is null || (button ? normal is not PdfDictionary : normal is not PdfStream))
            v.Add(E("6.5.3", $"The /AP of the /{subtype} annotation on page {page} has to hold /N only, {(button ? "with a stream for each state" : "as one stream")}.", pageNumber: page));
    }

    private static string? FieldType(PdfDocumentCore core, PdfDictionary field)
    {
        var seen = new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance);
        for (var node = field; node is not null && seen.Add(node); node = core.ResolveDict(node[PdfName.Parent]))
        {
            if (node.GetName(PdfName.FT.Value) is { } type)
                return type;
        }

        return null;
    }

    private static bool HasRgbOutput(PdfDocumentCore core) =>
        (core.ResolveAny(core.Catalog[PdfName.OutputIntents]) as PdfArray)?.Elements.Select(core.ResolveDict)
        .Where(static i => i?.GetName(PdfName.S.Value) == PdfConstants.OutputIntentPdfA).Select(i => core.ResolveStream(i![PdfName.DestOutputProfile])).FirstOrDefault(static p => p is not null) is { } profile &&
        IccProfile.TryRead(profile, () => core.DecodeStream(profile)) is { Components: 3 };

    private static void CheckActions(PdfDocumentCore core, bool isPart1, ICollection<PdfAViolation> v)
    {
        // Catalog must not have /AA (additional actions)
        if (core.Catalog[PdfName.AA.Value] is not null)
            v.Add(E("6.6.1", "Catalog contains /AA (additional actions), which is not permitted in PDF/A-1."));

        var seen = new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance);
        CheckActionDict(core.Catalog[PdfName.OpenAction], "catalog /OpenAction", null);

        // Scan all objects for prohibited action dicts
        foreach (var obj in core.CollectObjects())
        {
            if (obj.Value is not PdfDictionary dict)
                continue;

            // Check /A entry (action on annotations, links, etc.)
            CheckActionDict(dict[PdfName.A], $"object {obj.ObjectNumber}", obj.ObjectNumber);

            var widget = dict.IsSubtype(PdfConstants.SubtypeWidget);
            if (widget && dict[PdfName.A] is not null)
                v.Add(E(isPart1 ? "6.6.1" : "6.4.1", "A widget annotation must not have an action (/A).", obj.ObjectNumber));
            if (!isPart1 && dict.IsPage() && dict[PdfName.AA] is not null)
                v.Add(E("6.5.2", "A page must not have additional actions (/AA).", obj.ObjectNumber));
            if ((widget || dict[PdfName.FT] is not null) && dict[PdfName.AA] is not null)
                v.Add(E("6.6.2", "A form field or widget must not have additional actions (/AA).", obj.ObjectNumber));

            // Check /AA entry (additional actions on fields/pages)
            if (core.ResolveDict(dict[PdfName.AA]) is not { } additional)
                continue;

            foreach (var action in additional.Entries.Values)
                CheckActionDict(action, $"object {obj.ObjectNumber} /AA", obj.ObjectNumber);
        }

        return;

        // §6.6.1 — the actions that only move around or submit are permitted.
        void CheckActionDict(PdfObject? action, string location, int? number)
        {
            if (core.ResolveDict(action) is not { } dict || !seen.Add(dict) || dict.GetName(PdfName.S.Value) is not { } type)
                return;

            if (type is not ("GoTo" or "GoToR" or "Thread" or "URI" or "Named" or "SubmitForm") && !(type == "GoToE" && !isPart1))
                v.Add(E("6.6.2", $"Action type /{type} in {location} is not permitted in PDF/A.", number));
            if (type == "Named" && dict.GetName(PdfName.N.Value) is not ("NextPage" or "PrevPage" or "FirstPage" or "LastPage"))
                v.Add(E("6.6.2", $"The named action /{dict.GetName(PdfName.N.Value)} in {location} is not permitted in PDF/A.", number));

            foreach (var next in core.ResolveAny(dict[PdfName.Next]) is PdfArray several ? several.Elements : [dict[PdfName.Next] ?? PdfNull.Instance])
                CheckActionDict(next, location, number);
        }
    }

    // Entries of the catalog and the pages that have a viewer do more than show the pages (mostly part 2, §6.4, §6.10, §6.11).
    private static void CheckInteractiveEntries(PdfDocumentCore core, bool isPart1, ICollection<PdfAViolation> v)
    {
        var form = core.ResolveDict(core.Catalog[PdfName.AcroForm]);
        if (core.ResolveAny(form?[PdfName.NeedAppearances]) is PdfBoolean { Value: true })
            v.Add(E("6.9", "The form tells the viewer to draw the fields itself (/NeedAppearances true)."));
        if (isPart1)
            return;

        if (form?[PdfName.XFA] is not null)
            v.Add(E("6.4.2", "An XFA form is not permitted in PDF/A-2."));
        if (core.ResolveAny(core.Catalog["NeedsRendering"]) is PdfBoolean { Value: true })
            v.Add(E("6.4.2", "/NeedsRendering true is not permitted."));
        if (core.ResolveDict(core.Catalog["Perms"])?.Entries.Keys.Any(static k => k is not ("UR3" or "DocMDP")) == true)
            v.Add(E("6.1.12", "/Perms may only have /UR3 and /DocMDP."));
        if (core.ResolveDict(core.Catalog[PdfName.Names])?["AlternatePresentations"] is not null || core.PageTree.Leaves.Any(static p => p.Dict["PresSteps"] is not null))
            v.Add(E("6.10", "Alternate presentations and presentation steps are not permitted."));
        if (core.Catalog["Requirements"] is not null)
            v.Add(E("6.11", "The catalog must not have /Requirements."));

        foreach (var (_, page) in core.PageTree.Leaves)
        {
            foreach (var key in (ReadOnlySpan<string>)["MediaBox", "CropBox", "BleedBox", "TrimBox", "ArtBox"])
            {
                if (core.ResolveAny(core.GetInherited(page, PdfName.Get(key))) is PdfArray { Count: 4 } box && box.Elements.Select(core.ResolveAny).ToArray() is var edges &&
                    (Math.Abs(edges[2].ReadIntOrReal() - edges[0].ReadIntOrReal()) is < 3 or > 14400 || Math.Abs(edges[3].ReadIntOrReal() - edges[1].ReadIntOrReal()) is < 3 or > 14400))
                    v.Add(E("6.1.13", $"The /{key} of a page is smaller than 3 or larger than 14400 units."));
            }
        }
    }
}
