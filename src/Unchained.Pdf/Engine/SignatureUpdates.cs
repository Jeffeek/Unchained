using Unchained.Pdf.Core;
using Unchained.Pdf.Document;
using Unchained.Pdf.Engine.PageResources;
using Unchained.Pdf.Writing;

namespace Unchained.Pdf.Engine;

/// <summary>
///     Tells whether the updates after a signature only sign the document again or add validation data, and, in a
///     certified document, fill in its form (/P 2 and 3) or change its annotations (/P 3) (ISO 32000-1 §7.5.6,
///     §12.8.2.2; ETSI EN 319 142-1 V1.1.1 §5.4.2, §5.4.3). Everything that is not known to be harmless counts as a change.
/// </summary>
internal static class SignatureUpdates
{
    /// <param name="signedRevision">The file up to the end of the signed range.</param>
    /// <param name="core">The whole file.</param>
    /// <param name="isFinal">
    ///     Whether the signature certifies a final document (Table 254, /P 1). Validation data and document time-stamps are
    ///     allowed even then (ETSI EN 319 142-1 §5.4.2.3, §5.4.3).
    /// </param>
    /// <param name="permission">
    ///     The /P of the certification that applies (Table 254), or 0. /P 2 allows filling in forms that are neither read-only
    ///     nor locked (Tables 233, 256). /P 3 also allows annotations to be created, changed and removed, except widgets
    ///     (which only /P 2 rules cover), annotations that are or were turned into widgets, and annotations with /A or /AA
    ///     that are new or changed. Objects that something else uses, such as page content, still count as changes.
    /// </param>
    internal static bool OnlyAddSignatures(ReadOnlyMemory<byte> signedRevision, PdfDocumentCore core, bool isFinal, int permission)
    {
        var (mayFill, mayAnnotate) = (permission >= 2, permission == 3);
        try
        {
            var old = PdfDocumentCore.Parse(signedRevision);
            var rootNumber = MutationHelper.GetRootRef(old.Trailer).ObjectNumber;
            if (rootNumber != MutationHelper.GetRootRef(core.Trailer).ObjectNumber || !Same(old.Trailer[PdfName.Info], core.Trailer[PdfName.Info]))
                return false;

            var before = old.CollectObjects().ToDictionary(static o => o.ObjectNumber, static o => o.Value);
            var after = core.CollectObjects().ToDictionary(static o => o.ObjectNumber, static o => o.Value);
            var form = Number(core.Catalog[PdfName.AcroForm]);
            var fields = Number(core.ResolveDict(core.Catalog[PdfName.AcroForm])?[PdfName.Fields]);
            // Everything that the signed file refers to, whether it exists there or not.
            var known = PdfReachability.Walk(before.Values, [], static _ => null);
            var validationData = PdfReachability.Walk([old.Catalog["DSS"] ?? PdfNull.Instance], [], n => before.GetValueOrDefault(n));

            var fillable = mayFill ? Fillable(old) : [];
            var (annotations, lists) = mayAnnotate ? Annotations(old, before) : ([], []);
            // What shows a filled field or an annotation may change or go, as long as nothing else shows it.
            var owners = Filled(fillable, before, after).ToDictionary(static n => n, static _ => FieldLooks);
            var listed = mayAnnotate ? PageAnnotations(core).Entries : [];
            // One that can run something keeps its look for as long as it is on a page.
            foreach (var number in annotations.Where(n => !listed.Contains(n) || !DoesSomething((PdfDictionary)before[n])))
                owners[number] = AnnotationLooks;
            var looks = Looks(old.Trailer, owners, before);

            // An object may only go with what alone used it, an annotation also with its removal from the pages.
            if (before.Keys.Any(n => !after.ContainsKey(n) && !looks.Contains(n) && (!annotations.Contains(n) || listed.Contains(n))))
                return false;

            return after.All(o => IsAllowed(o.Key, before.GetValueOrDefault(o.Key), o.Value));

            bool IsAllowed(int number, PdfObject? was, PdfObject now)
            {
                // A new object does nothing unless something leads to it, and the changes to the old ones are looked at.
                if (was is null)
                    return !known.Contains(number);
                if (IncrementalUpdate.AreEqual(was, now) || validationData.Contains(number))
                    return true;
                if (fillable.ContainsKey(number))
                    return SameExcept(was as PdfDictionary, now as PdfDictionary, FillKeys);
                if (looks.Contains(number))
                    return true;
                if (lists.Contains(number))
                    return AllowsAnnotations(was, now);
                // An annotation that can run something (/A, /AA) stays as it was.
                if (annotations.Contains(number))
                    return now is PdfDictionary changed && IsAnnotation(changed) && !DoesSomething(changed) && was is PdfDictionary unchanged && !DoesSomething(unchanged);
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
                    (PdfDictionary x, PdfDictionary y) when x.IsType("Page") => SameExcept(x, y, "Annots") && AllowsAnnotations(old.ResolveAny(x[PdfName.Annots]), core.ResolveAny(y[PdfName.Annots])),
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
                return now is not null && SameExcept(was ?? new PdfDictionary(), now, was is null ? ["Fields", "SigFlags", "DA", "DR"] : mayFill ? ["Fields", "SigFlags", "NeedAppearances"] : ["Fields", "SigFlags"]) &&
                       OnlyAddsFields(old.ResolveAny(was?[PdfName.Fields]), core.ResolveAny(now[PdfName.Fields]));
            }

            bool OnlyAddsFields(PdfObject? was, PdfObject? now)
            {
                var first = (was as PdfArray)?.Elements ?? [];
                var all = (now as PdfArray)?.Elements ?? [];
                return all.Count >= first.Count && first.Zip(all).All(static p => Same(p.First, p.Second)) &&
                       all.Skip(first.Count).All(e => core.ResolveDict(e) is { } field && IsAddedSignature(field));
            }

            // The /Annots of a page. Without /P 3 only signature fields are added; with it, all but the widgets may differ.
            bool AllowsAnnotations(PdfObject? was, PdfObject? now)
            {
                if (!mayAnnotate)
                    return OnlyAddsFields(was, now);

                var first = (was as PdfArray)?.Elements ?? [];
                var widgets = first.Where(e => old.ResolveDict(e) is { } d && IsWidget(d)).ToList();
                var kept = new List<PdfObject>();
                foreach (var entry in (now as PdfArray)?.Elements ?? [])
                {
                    var dict = core.ResolveDict(entry);
                    if (first.Any(e => Same(e, entry)))
                    {
                        if (dict is not null && IsWidget(dict))
                            kept.Add(entry);
                    }
                    else if (dict is null || !(IsWidget(dict) ? IsAddedSignature(dict) : IsAnnotation(dict) && !DoesSomething(dict) && (entry is not PdfIndirectReference r || !before.ContainsKey(r.ObjectNumber))))
                        return false;
                }

                // No widget is deleted or moved, and no annotation turns into one.
                return kept.Count == widgets.Count && kept.Zip(widgets).All(static p => Same(p.First, p.Second));
            }

            // A field or one of its widgets. One that shows something on the page must hold a signature of its own.
            bool IsAddedSignature(PdfDictionary field) =>
                (core.GetInherited(field, PdfName.FT) as PdfName)?.Value == PdfName.Sig.Value && !DoesSomething(field) &&
                ((core.ResolveAny(field[PdfName.Kids]) as PdfArray)?.Elements.All(k => core.ResolveDict(k) is { } kid && kid[PdfName.Kids] is null && !DoesSomething(kid)) ?? true) &&
                (IsNewSignature(FindValue(field)) || (!isFinal && field[PdfName.Kids] is null && field[PdfName.V] is null && IsInvisible(field) && core.GetInherited(field, PdfName.V) is null));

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

    // What a filled field may change: its value and what shows it.
    private static readonly string[] FillKeys = ["V", "AS", "AP", "I", "RV", "M"];

    // The entries that lead to what only a filled field or an annotation uses.
    private static readonly string[] FieldLooks = ["V", "AP"];
    private static readonly string[] AnnotationLooks = ["AP", "Popup", "IRT"];

    private static bool IsWidget(PdfDictionary dict) => dict.IsSubtype(PdfName.Widget.Value);

    // Table 164 — a dictionary with /Subtype and /Rect that is neither a widget nor a field.
    private static bool IsAnnotation(PdfDictionary dict) =>
        dict[PdfName.Subtype] is PdfName && !IsWidget(dict) && dict[PdfName.Rect] is not null && dict.GetName(PdfName.Type.Value) is null or "Annot" &&
        dict[PdfName.FT] is null && dict[PdfName.Kids] is null;

    // The objects that the pages list as annotations, and the arrays that hold these lists (§12.5.2).
    private static (HashSet<int> Entries, HashSet<int> Lists) PageAnnotations(PdfDocumentCore core)
    {
        var entries = new HashSet<int>();
        var lists = new HashSet<int>();
        foreach (var (_, page) in core.PageTree.Leaves)
        {
            if (page[PdfName.Annots] is PdfIndirectReference list)
                _ = lists.Add(list.ObjectNumber);
            entries.UnionWith(core.ResolveAnnots(page)?.Elements.OfType<PdfIndirectReference>().Select(static r => r.ObjectNumber) ?? []);
        }

        return (entries, lists);
    }

    // What the signed file lists in /Annots is only judged as an annotation when it is one and nothing else uses it.
    private static (HashSet<int> Annotations, HashSet<int> Lists) Annotations(PdfDocumentCore old, Dictionary<int, PdfObject> before)
    {
        var (annotations, lists) = PageAnnotations(old);
        _ = annotations.RemoveWhere(n => before.GetValueOrDefault(n) is not PdfDictionary d || !IsAnnotation(d));
        // A field follows the rules for fields, and what page content or resources use is part of the page.
        annotations.ExceptWith(FormFieldNode.ReadAll(old).SelectMany(Numbers));
        var used = before.Values.OfType<PdfDictionary>().SelectMany(static d => new[] { d[PdfName.Resources], d[PdfName.Contents] }).OfType<PdfObject>();
        annotations.ExceptWith(PdfReachability.Walk(used, [], n => before.GetValueOrDefault(n)));

        // An array that anything else refers to, such as the /Kids of the page tree, is more than a list of annotations.
        var pages = old.PageTree.Leaves.Select(static p => p.ObjNum).ToHashSet();
        var others = before.Select(o => pages.Contains(o.Key) && o.Value is PdfDictionary d ? new PdfDictionary(d.Entries.Where(static e => e.Key != "Annots").ToDictionary()) : o.Value);
        lists.ExceptWith(PdfReachability.Walk(others, [], static _ => null));
        return (annotations, lists);
    }

    /// <summary>The locks that the signatures of the document put on its fields; see <see cref="IsLocked" />.</summary>
    internal static List<PdfDictionary?> Locks(PdfDocumentCore core, IEnumerable<FormFieldNode> fields)
    {
        var locks = new List<PdfDictionary?>();
        foreach (var field in fields)
        {
            if (core.ResolveDict(core.GetInherited(field.Dict, PdfName.V)) is not { } value)
                continue;

            // §12.7.4.5 — the lock of a signed field. §12.8.2.4 — what the signature itself locks.
            if (field.Dict["Lock"] is not null)
                locks.Add(core.ResolveDict(field.Dict["Lock"]));
            locks.AddRange(
                (core.ResolveAny(value["Reference"]) as PdfArray)?.Elements.Select(core.ResolveDict)
                .Where(static r => r?.GetName("TransformMethod") == "FieldMDP")
                .Select(r => core.ResolveDict(r!["TransformParams"])) ?? []
            );
        }

        return locks;
    }

    /// <summary>Whether a lock covers a field (Tables 233 and 256). What cannot be read locks every field.</summary>
    internal static bool IsLocked(PdfDocumentCore core, string name, PdfDictionary? dict)
    {
        var listed = (core.ResolveAny(dict?[PdfName.Fields]) as PdfArray)?.Elements.Select(e => (core.ResolveAny(e) as PdfString)?.ToText()).ToList();
        var isListed = listed?.Any(l => name == l || name.StartsWith($"{l}.", StringComparison.Ordinal));
        return dict?.GetName(PdfName.Action.Value) switch
        {
            "Include" => isListed ?? true,
            "Exclude" => !isListed ?? true,
            _ => true
        };
    }

    // The dictionaries of the fields and widgets that may be filled in, each with all of its field.
    private static Dictionary<int, FormFieldNode> Fillable(PdfDocumentCore core)
    {
        var fields = FormFieldNode.ReadAll(core);
        var locks = Locks(core, fields);
        var result = new Dictionary<int, FormFieldNode>();
        var barred = new HashSet<int>();
        foreach (var field in fields)
        {
            var isFillable = IsFillable(field) && !locks.Any(l => IsLocked(core, field.Name, l));
            foreach (var number in Numbers(field))
            {
                if (isFillable)
                    result[number] = field;
                else
                    _ = barred.Add(number);
            }
        }

        foreach (var number in barred)
            _ = result.Remove(number);
        return result;

        // Signature fields are filled by signing, push buttons have no value, and bit 1 of /Ff is ReadOnly (Table 221).
        bool IsFillable(FormFieldNode field) =>
            (core.GetInherited(field.Dict, PdfName.FT) as PdfName)?.Value is var type && type is PdfConstants.FieldTypeText or PdfConstants.FieldTypeChoice or PdfConstants.FieldTypeButton &&
            field.Widgets.Select(static w => w.Dict).Append(field.Dict).All(d =>
                core.GetInherited(d, PdfName.Ff).ReadInt() is var flags && (flags & 1) == 0 && (type != PdfConstants.FieldTypeButton || (flags & (1 << 16)) == 0)
            );
    }

    private static IEnumerable<int> Numbers(FormFieldNode field) => field.Widgets.Select(static w => w.Number).Append(field.Number).Where(static n => n != 0);

    // The dictionaries of the fields that the update changed.
    private static HashSet<int> Filled(Dictionary<int, FormFieldNode> fillable, Dictionary<int, PdfObject> before, Dictionary<int, PdfObject> after) =>
        fillable.Values.Distinct()
            .SelectMany(f => Numbers(f).Any(n => !Same(before.GetValueOrDefault(n), after.GetValueOrDefault(n))) ? Numbers(f) : [])
            .Where(before.ContainsKey)
            .ToHashSet();

    // The objects that the signed file reaches only through the named entries of the owners.
    private static HashSet<int> Looks(PdfDictionary trailer, Dictionary<int, string[]> owners, Dictionary<int, PdfObject> before)
    {
        if (owners.Count == 0)
            return [];

        var shown = owners.SelectMany(o => before[o.Key] is PdfDictionary d ? o.Value.Select(k => d[k]) : []).OfType<PdfObject>();
        // An owner can be reached back from what it shows, such as through /Parent of a popup; the walk ends there.
        var looks = PdfReachability.Walk(shown, [], n => owners.ContainsKey(n) ? null : before.GetValueOrDefault(n));
        var roots = before.Where(o => owners.ContainsKey(o.Key) || !looks.Contains(o.Key)).Select(o => Rest(o.Key)).OfType<PdfObject>().Append(trailer);
        looks.ExceptWith(PdfReachability.Walk(roots, [], Rest));
        looks.ExceptWith(owners.Keys);
        return looks;

        PdfObject? Rest(int number) => owners.TryGetValue(number, out var keys) && before[number] is PdfDictionary d
            ? new PdfDictionary(d.Entries.Where(e => !keys.Contains(e.Key)).ToDictionary())
            : before.GetValueOrDefault(number);
    }

    // An action, or a subtype whose content can hold scripts (§13.6.2 and the rich media of the Adobe extensions).
    private static bool DoesSomething(PdfDictionary annotation) => annotation[PdfName.A] is not null || annotation[PdfName.AA] is not null || annotation.GetName(PdfName.Subtype.Value) is "3D" or "RichMedia";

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
