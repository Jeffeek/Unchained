using Unchained.Drawing.Primitives.Fonts;
using Unchained.Pdf.Core;
using Unchained.Pdf.Models;

namespace Unchained.Pdf.Engine;

/// <summary>
///     Font-program mutations on a loaded document: embedding caller-supplied bytes for
///     Standard 14 fonts, replacing an embedded font, and subsetting embedded fonts to the
///     glyphs actually used. Extracted from <see cref="DocumentProcessor" />; all rewrites go
///     through <see cref="MutationHelper.SerializeAndReplace" />.
/// </summary>
internal static class FontMutator
{
    internal static void EmbedStandardFonts(
        PdfDocumentAdapter adapter,
        IReadOnlyDictionary<string, byte[]> fontMap
    )
    {
        var (existing, _) = MutationHelper.CollectWithMax(adapter);
        var changed = false;

        foreach (var (i, obj, dict, baseFont) in CollectFontDicts(existing))
        {
            // Strip style suffixes to find the base family name.
            var family = NormalizeBaseFont(baseFont);
            if (!fontMap.TryGetValue(family, out var fontBytes) &&
                !fontMap.TryGetValue(baseFont, out fontBytes))
                continue;

            // Check if already embedded.
            var descriptor = dict.Get<PdfDictionary>("FontDescriptor") ??
                             (dict[PdfName.FontDescriptor] is PdfIndirectReference fd
                                 ? adapter.Core.ResolveIndirect(fd.ObjectNumber).Value as PdfDictionary
                                 : null);

            if (descriptor is not null &&
                (descriptor[PdfName.FontFile] is not null ||
                 descriptor[PdfName.FontFile2] is not null ||
                 descriptor[PdfName.FontFile3] is not null))
                continue; // Already embedded.

            // Build /FontDescriptor with /FontFile2 (TrueType).
            // Read actual metrics from the font file; fall back to conservative defaults.
            var metrics = TrueTypeMetrics.Read(fontBytes) ?? TrueTypeMetrics.HelveticaFallback;

            var maxObj = existing.Max(static o => o.ObjectNumber);
            var descObjNum = AppendFontDescriptor(existing, ref maxObj, baseFont, fontBytes, metrics);

            AttachDescriptor(existing, i, obj, dict, descObjNum);
            changed = true;
        }

        if (changed)
            MutationHelper.SerializeAndReplace(adapter, existing);
    }

    internal static void ReplaceFont(
        PdfDocumentAdapter adapter,
        string fontName,
        byte[] newFontBytes
    )
    {
        var (existing, maxObj) = MutationHelper.CollectWithMax(adapter);
        var metrics = TrueTypeMetrics.Read(newFontBytes) ?? TrueTypeMetrics.HelveticaFallback;
        var changed = false;
        var normalised = NormalizeBaseFont(fontName);

        foreach (var (i, obj, dict, baseFont) in CollectFontDicts(existing))
        {
            if (!string.Equals(NormalizeBaseFont(baseFont), normalised, StringComparison.OrdinalIgnoreCase)
                && !string.Equals(baseFont, fontName, StringComparison.OrdinalIgnoreCase))
                continue;

            // Build new /FontFile2 stream + /FontDescriptor.
            var descObjNum = AppendFontDescriptor(existing, ref maxObj, baseFont, newFontBytes, metrics);

            AttachDescriptor(existing, i, obj, dict, descObjNum);
            changed = true;
        }

        if (changed)
            MutationHelper.SerializeAndReplace(adapter, existing);
    }

    internal static void SubsetFonts(PdfDocumentAdapter adapter)
    {
        Dictionary<int, PdfObject> changed;
        try
        {
            changed = FontCleaner.Subset(adapter.Core);
        }
        catch (Exception e) when (FontCleaner.IsUnreadable(e))
        {
            return; // content that cannot be read does not say what the fonts show
        }

        if (changed.Count > 0)
            MutationHelper.SerializeAndReplace(adapter, [.. adapter.Core.CollectObjects().Select(o => changed.TryGetValue(o.ObjectNumber, out var value) ? new PdfIndirectObject(o.ObjectNumber, o.Generation, value) : o)]);
    }

    // Snapshots every /Font dictionary in the object list with a non-null /BaseFont, returning its
    // index, indirect object, dictionary, and base-font name. Materialised into a list so callers can
    // safely append new objects to `existing` while iterating. Shared by EmbedStandardFonts and ReplaceFont.
    private static List<(int Index, PdfIndirectObject Obj, PdfDictionary Dict, string BaseFont)> CollectFontDicts(
        IReadOnlyList<PdfIndirectObject> existing
    )
    {
        var result = new List<(int, PdfIndirectObject, PdfDictionary, string)>();
        for (var i = 0; i < existing.Count; i++)
        {
            var obj = existing[i];
            if (obj.Value is not PdfDictionary dict)
                continue;
            if (dict.GetName(PdfName.Type.Value) != PdfName.Font.Value)
                continue;

            var baseFont = dict.GetName(PdfName.BaseFont.Value);
            if (baseFont is null)
                continue;

            result.Add((i, obj, dict, baseFont));
        }

        return result;
    }

    // Rewrites the font dictionary at index i so its /FontDescriptor points at descObjNum,
    // preserving all other entries. Shared by EmbedStandardFonts and ReplaceFont.
    private static void AttachDescriptor(
        IList<PdfIndirectObject> existing,
        int i,
        PdfIndirectObject obj,
        PdfDictionary dict,
        int descObjNum
    )
    {
        var updatedEntries = new Dictionary<string, PdfObject>(dict.Entries)
        {
            [PdfName.FontDescriptor.Value] = new PdfIndirectReference(descObjNum, 0)
        };
        existing[i] = new PdfIndirectObject(obj.ObjectNumber, obj.Generation, new PdfDictionary(updatedEntries));
    }

    private static string NormalizeBaseFont(string baseFont)
    {
        // "Helvetica-Bold" → "Helvetica", "Times-Roman" → "Times-Roman" (keep as-is for serif)
        var dash = baseFont.IndexOf('-');
        return dash > 0 ? baseFont[..dash] : baseFont;
    }

    // Appends a /FontFile2 stream and a /FontDescriptor referencing it to the object list,
    // advancing maxObj for each. Returns the /FontDescriptor object number so the caller can
    // point its font dictionary at it. Shared by EmbedStandardFonts and ReplaceFont.
    private static int AppendFontDescriptor(
        ICollection<PdfIndirectObject> existing,
        ref int maxObj,
        string baseFont,
        byte[] fontBytes,
        FontMetrics metrics
    )
    {
        var fontFileObjNum = ++maxObj;
        var fontFileDict = new PdfDictionary(
            new Dictionary<string, PdfObject>
            {
                [PdfName.Length.Value] = new PdfInteger(fontBytes.Length),
                ["Length1"] = new PdfInteger(fontBytes.Length)
            }
        );
        existing.Add(new PdfIndirectObject(fontFileObjNum, 0, new PdfStream(fontFileDict, fontBytes)));

        var descObjNum = ++maxObj;
        var descEntries = new Dictionary<string, PdfObject>
        {
            [PdfName.Type.Value] = PdfName.FontDescriptor,
            [PdfName.FontName.Value] = PdfName.Get(baseFont),
            [PdfName.Flags.Value] = new PdfInteger(32),
            [PdfName.FontBBox.Value] = new PdfArray(
                [
                    new PdfInteger(metrics.XMin), new PdfInteger(metrics.YMin),
                    new PdfInteger(metrics.XMax), new PdfInteger(metrics.YMax)
                ]
            ),
            [PdfName.ItalicAngle.Value] = new PdfInteger(0),
            [PdfName.Ascent.Value] = new PdfInteger(metrics.Ascent),
            [PdfName.Descent.Value] = new PdfInteger(metrics.Descent),
            [PdfName.CapHeight.Value] = new PdfInteger(metrics.CapHeight),
            [PdfName.StemV.Value] = new PdfInteger(metrics.StemV),
            [PdfName.FontFile2.Value] = new PdfIndirectReference(fontFileObjNum, 0)
        };
        existing.Add(new PdfIndirectObject(descObjNum, 0, new PdfDictionary(descEntries)));

        return descObjNum;
    }
}
