using Unchained.Pdf.Core;
using Unchained.Pdf.Document;
using Unchained.Pdf.Engine.PageResources;
using Unchained.Pdf.Writing;

namespace Unchained.Pdf.Engine;

/// <summary>
///     Tells whether the updates after a signature only add further signatures (ISO 32000-1 §7.5.6, §12.8.1).
///     Everything that is not known to be harmless counts as a change.
/// </summary>
/// <remarks>
///     shortcut: a later signature that is visible, or that brings validation data (<c>/DSS</c>), counts as a change;
///     accept them when files of other products need it.
/// </remarks>
internal static class SignatureUpdates
{
    /// <param name="signedRevision">The file up to the end of the signed range.</param>
    /// <param name="core">The whole file.</param>
    internal static bool OnlyAddSignatures(ReadOnlyMemory<byte> signedRevision, PdfDocumentCore core)
    {
        try
        {
            var old = PdfDocumentCore.Parse(signedRevision);
            var rootNumber = MutationHelper.GetRootRef(old.Trailer).ObjectNumber;
            if (rootNumber != MutationHelper.GetRootRef(core.Trailer).ObjectNumber || !Same(old.Trailer[PdfName.Info], core.Trailer[PdfName.Info]))
                return false;

            var before = old.CollectObjects().ToDictionary(static o => o.ObjectNumber, static o => o.Value);
            var after = core.CollectObjects().ToDictionary(static o => o.ObjectNumber, static o => o.Value);
            var form = Number(core.Catalog[PdfName.AcroForm]);
            var fields = Number(core.ResolveDict(core.Catalog[PdfName.AcroForm])?["Fields"]);

            return before.Keys.All(after.ContainsKey) && after.All(o => IsAllowed(o.Key, before.GetValueOrDefault(o.Key), o.Value));

            bool IsAllowed(int number, PdfObject? was, PdfObject now)
            {
                if (was is not null && IncrementalUpdate.AreEqual(was, now))
                    return true;
                if (number == rootNumber)
                    return SameExcept(was as PdfDictionary, now as PdfDictionary, PdfName.AcroForm.Value) && IsFormAllowed();
                if (number == form)
                    return IsFormAllowed();
                if (number == fields)
                    return OnlyAddsFields(was, now);

                return (was, now) switch
                {
                    (null, PdfDictionary d) => IsSignatureValue(d) || IsInvisibleSignatureField(d),
                    (null, PdfStream s) => s.Dictionary.IsType("XRef") || s.Dictionary.IsType("ObjStm"),
                    (PdfStream x, PdfStream y) => x.Dictionary.IsType("XRef") && y.Dictionary.IsType("XRef"),
                    // A prepared field that was signed.
                    (PdfDictionary x, PdfDictionary y) when IsSignatureField(x) => core.ResolveAny(x[PdfName.V]) is null or PdfNull && SameExcept(x, y, PdfName.V.Value) && IsSignatureReference(y[PdfName.V]),
                    (PdfDictionary x, PdfDictionary y) when x.IsType("Page") => SameExcept(x, y, "Annots") && OnlyAddsFields(old.ResolveAny(x["Annots"]), core.ResolveAny(y["Annots"])),
                    (PdfArray x, PdfArray y) => OnlyAddsFields(x, y),
                    _ => false
                };
            }

            bool IsFormAllowed()
            {
                var was = old.ResolveDict(old.Catalog[PdfName.AcroForm]);
                var now = core.ResolveDict(core.Catalog[PdfName.AcroForm]);
                return now is not null && SameExcept(was ?? new PdfDictionary(), now, "Fields", "SigFlags") && OnlyAddsFields(old.ResolveAny(was?["Fields"]), core.ResolveAny(now["Fields"]));
            }

            bool OnlyAddsFields(PdfObject? was, PdfObject? now)
            {
                var first = (was as PdfArray)?.Elements ?? [];
                return now is PdfArray { Elements: var all } && all.Count >= first.Count && first.Zip(all).All(static p => Same(p.First, p.Second)) &&
                       all.Skip(first.Count).All(e => core.ResolveDict(e) is { } field && IsInvisibleSignatureField(field));
            }

            bool IsInvisibleSignatureField(PdfDictionary field) =>
                IsSignatureField(field) && field["A"] is null && field["AA"] is null && field["Kids"] is null &&
                (core.ResolveAny(field[PdfName.Rect]).ReadDoubleArray() is not { Length: 4 } r || r[0].Equals(r[2]) || r[1].Equals(r[3])) &&
                (field[PdfName.V] is null || IsSignatureReference(field[PdfName.V]));

            bool IsSignatureReference(PdfObject? value) => core.ResolveDict(value) is { } dict && IsSignatureValue(dict);
        }
        catch (Exception e) when (e is PdfException or InvalidDataException or NotSupportedException or InvalidCastException)
        {
            return false;
        }
    }

    private static bool IsSignatureField(PdfDictionary dict) => dict.GetName(PdfName.FT.Value) == PdfName.Sig.Value;

    private static bool IsSignatureValue(PdfDictionary dict) => dict[PdfName.ByteRange] is not null && dict[PdfName.Contents] is PdfString;

    private static int Number(PdfObject? value) => (value as PdfIndirectReference)?.ObjectNumber ?? 0;

    private static bool Same(PdfObject? a, PdfObject? b) => a is null ? b is null : b is not null && IncrementalUpdate.AreEqual(a, b);

    private static bool SameExcept(PdfDictionary? a, PdfDictionary? b, params ReadOnlySpan<string> keys)
    {
        if (a is null || b is null)
            return false;

        foreach (var key in a.Entries.Keys.Union(b.Entries.Keys))
        {
            if (!keys.Contains(key) && !Same(a[key], b[key]))
                return false;
        }

        return true;
    }
}
