using Unchained.Pdf.Core;
using Unchained.Pdf.Document;
using Unchained.Pdf.Engine.PageResources;
using Unchained.Pdf.Writing;

namespace Unchained.Pdf.Engine;

/// <summary>
///     Tells whether the updates after a signature only sign the document again or add validation data
///     (ISO 32000-1 §7.5.6, §12.8.2.2; ETSI EN 319 142-1 V1.1.1 §5.4.2, §5.4.3). Everything that is not known to be
///     harmless counts as a change.
/// </summary>
internal static class SignatureUpdates
{
    /// <param name="signedRevision">The file up to the end of the signed range.</param>
    /// <param name="core">The whole file.</param>
    /// <param name="isFinal">
    ///     Whether the signature certifies a final document (Table 254, /P 1). Validation data and document time-stamps are
    ///     allowed even then (ETSI EN 319 142-1 §5.4.2.3, §5.4.3).
    /// </param>
    internal static bool OnlyAddSignatures(ReadOnlyMemory<byte> signedRevision, PdfDocumentCore core, bool isFinal)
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
            // Everything that the signed file refers to, whether it exists there or not.
            var known = PdfReachability.Walk(before.Values, [], static _ => null);
            var validationData = PdfReachability.Walk([old.Catalog["DSS"] ?? PdfNull.Instance], [], n => before.GetValueOrDefault(n));

            return before.Keys.All(after.ContainsKey) && after.All(o => IsAllowed(o.Key, before.GetValueOrDefault(o.Key), o.Value));

            bool IsAllowed(int number, PdfObject? was, PdfObject now)
            {
                // A new object does nothing unless something leads to it, and the changes to the old ones are looked at.
                if (was is null)
                    return !known.Contains(number);
                if (IncrementalUpdate.AreEqual(was, now) || validationData.Contains(number))
                    return true;
                if (number == rootNumber)
                    return SameExcept(was as PdfDictionary, now as PdfDictionary, PdfName.AcroForm.Value, "DSS", "Extensions") && IsFormAllowed();
                if (number == form)
                    return IsFormAllowed();
                if (number == fields)
                    return OnlyAddsFields(was, now);

                return (was, now) switch
                {
                    (PdfStream x, PdfStream y) => x.Dictionary.IsType("XRef") && y.Dictionary.IsType("XRef"),
                    // A prepared field that was signed.
                    (PdfDictionary x, PdfDictionary y) when IsSignatureField(x) => core.ResolveAny(x[PdfName.V]) is null or PdfNull && SameExcept(x, y, PdfName.V.Value, "AP", "F", "M") && IsNewSignature(y[PdfName.V]),
                    (PdfDictionary x, PdfDictionary y) when x.IsType("Page") => SameExcept(x, y, "Annots") && OnlyAddsFields(old.ResolveAny(x["Annots"]), core.ResolveAny(y["Annots"])),
                    (PdfArray x, PdfArray y) => OnlyAddsFields(x, y),
                    _ => false
                };
            }

            bool IsFormAllowed()
            {
                var was = old.ResolveDict(old.Catalog[PdfName.AcroForm]);
                var now = core.ResolveDict(core.Catalog[PdfName.AcroForm]);
                if (was is null && now is null)
                    return true;

                // A form that did not exist brings its fonts along.
                return now is not null && SameExcept(was ?? new PdfDictionary(), now, was is null ? ["Fields", "SigFlags", "DA", "DR"] : ["Fields", "SigFlags"]) &&
                       OnlyAddsFields(old.ResolveAny(was?["Fields"]), core.ResolveAny(now["Fields"]));
            }

            bool OnlyAddsFields(PdfObject? was, PdfObject? now)
            {
                var first = (was as PdfArray)?.Elements ?? [];
                var all = (now as PdfArray)?.Elements ?? [];
                return all.Count >= first.Count && first.Zip(all).All(static p => Same(p.First, p.Second)) &&
                       all.Skip(first.Count).All(e => core.ResolveDict(e) is { } field && IsAddedSignature(field));
            }

            // A field or one of its widgets. One that shows something on the page must hold a signature of its own.
            bool IsAddedSignature(PdfDictionary field) =>
                (core.GetInherited(field, PdfName.FT) as PdfName)?.Value == PdfName.Sig.Value && !DoesSomething(field) &&
                ((core.ResolveAny(field["Kids"]) as PdfArray)?.Elements.All(k => core.ResolveDict(k) is { } kid && kid["Kids"] is null && !DoesSomething(kid)) ?? true) &&
                (IsNewSignature(FindValue(field)) || (!isFinal && field["Kids"] is null && field[PdfName.V] is null && IsInvisible(field) && core.GetInherited(field, PdfName.V) is null));

            bool IsInvisible(PdfDictionary widget) => core.ResolveAny(widget[PdfName.Rect]).ReadDoubleArray() is not { Length: 4 } r || r[0].Equals(r[2]) || r[1].Equals(r[3]);

            PdfObject? FindValue(PdfDictionary field) => field[PdfName.V] ?? core.ResolveDict(field[PdfName.Parent])?[PdfName.V];

            // The value of an older signature does not count: a widget could borrow it.
            bool IsNewSignature(PdfObject? value) =>
                (value is not PdfIndirectReference reference || !before.ContainsKey(reference.ObjectNumber)) &&
                core.ResolveDict(value) is { } dict && dict[PdfName.ByteRange] is not null && dict[PdfName.Contents] is PdfString && (!isFinal || dict.IsType("DocTimeStamp"));
        }
        catch (Exception e) when (e is PdfException or InvalidDataException or NotSupportedException or InvalidCastException)
        {
            return false;
        }
    }

    private static bool DoesSomething(PdfDictionary widget) => widget["A"] is not null || widget["AA"] is not null;

    private static bool IsSignatureField(PdfDictionary dict) => dict.GetName(PdfName.FT.Value) == PdfName.Sig.Value;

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
