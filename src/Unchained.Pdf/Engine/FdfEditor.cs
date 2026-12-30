using System.Buffers;
using System.Text;
using Unchained.Drawing;
using Unchained.Pdf.Abstractions;
using Unchained.Pdf.Core;
using Unchained.Pdf.Document;
using Unchained.Pdf.Engine.PageResources;
using Unchained.Pdf.Writing;

namespace Unchained.Pdf.Engine;

/// <summary>Default <see cref="IFdfEditor" /> implementation.</summary>
/// <param name="font">
///     A TrueType or OpenType file for values that neither the fonts of the form nor Helvetica can show. Without it such
///     fields are left to the viewer.
/// </param>
public sealed class FdfEditor(ReadOnlyMemory<byte> font = default) : IFdfEditor
{
    private readonly ITextShaper? _shaper;

    /// <summary>Creates an editor that also draws imported Arabic, Hebrew and Indic text.</summary>
    /// <param name="font">A TrueType or OpenType file. The glyphs that are used are embedded.</param>
    /// <param name="shaper">
    ///     Chooses and places the glyphs of such text in <paramref name="font" />, for example
    ///     <c>HarfBuzzTextShaper</c> of Unchained.Drawing.Text.
    /// </param>
    /// <exception cref="ArgumentException">The data is no such font.</exception>
    public FdfEditor(ReadOnlyMemory<byte> font, ITextShaper shaper) : this(font)
    {
        _ = new EmbeddedFont(font);
        ArgumentNullException.ThrowIfNull(shaper);
        _shaper = shaper;
    }

    private const int Password = 1 << 13;
    private const int PushButton = 1 << 16;

    // Table 243 — the types that FDF does not carry.
    private static readonly string[] OtherTypes = ["Link", "Movie", "Widget", "PrinterMark", "Screen", "TrapNet"];

    // Entries that lead back into the document, or make a viewer do something.
    private static readonly string[] LocalEntries = ["P", "Page", "StructParent", "OC", "A", "AA"];

    /// <inheritdoc />
    public byte[] Export(IPdfDocument document)
    {
        var adapter = MutationHelper.Cast(nameof(document), document);
        var core = adapter.Core;
        var (existing, builder) = MutationHelper.CollectWithBuilder(adapter);
        var changed = new Dictionary<int, PdfObject>();

        var annotations = new List<PdfObject>();
        for (var page = 1; page <= core.PageCount; page++)
        {
            foreach (var entry in core.ResolveAnnots(core.GetPage(page))?.Elements ?? [])
            {
                if (core.ResolveDict(entry) is not { } dict || OtherTypes.Any(t => dict.IsSubtype(t)))
                    continue;

                var copy = Copy(dict, "Page", new PdfInteger(page - 1));
                if (entry is PdfIndirectReference reference)
                    changed[reference.ObjectNumber] = copy;
                annotations.Add(entry is PdfIndirectReference ? entry : copy);
            }
        }

        var fields = FormFieldNode.ReadAll(core)
            .Where(f => (core.GetInherited(f.Dict, PdfName.FT) as PdfName)?.Value is var type && type != "Sig" && (FormFiller.Flags(core, f) & (type switch { PdfConstants.FieldTypeButton => PushButton, PdfConstants.FieldTypeText => Password, _ => 0 })) == 0)
            .Select(f => (Names: f.Name.Split('.'), Value: core.GetInherited(f.Dict, PdfName.V)))
            .Where(static f => f.Value is not null);
        var content = new Dictionary<string, PdfObject> { [PdfName.Fields.Value] = Tree(fields, 0) };
        if (annotations.Count > 0)
            content[PdfName.Annots.Value] = new PdfArray([.. annotations]);
        if (core.ResolveAny(core.Trailer[PdfName.ID]) is PdfArray id)
            content[PdfName.ID.Value] = id;

        var root = builder.Add(new PdfDictionary(new Dictionary<string, PdfObject> { ["FDF"] = new PdfDictionary(content) })).ToReference();
        var trailer = new PdfDictionary(new Dictionary<string, PdfObject> { [PdfName.Root.Value] = root });
        var objects = PdfReachability.Prune([.. existing.Select(o => changed.TryGetValue(o.ObjectNumber, out var copy) ? new PdfIndirectObject(o.ObjectNumber, 0, copy) : o), .. builder.Objects], trailer);
        var output = new ArrayBufferWriter<byte>();
        using var writer = new PdfWriter(output);
        writer.WriteFdf(objects, trailer);
        return output.WrittenSpan.ToArray();
    }

    /// <inheritdoc />
    public Task ImportAsync(IPdfDocument document, ReadOnlyMemory<byte> fdf, CancellationToken ct = default) => Task.Run(() => Import(document, fdf), ct);

    // Table 246 — /T is a part of the name, so the fields form a tree.
    private static PdfArray Tree(IEnumerable<(string[] Names, PdfObject? Value)> fields, int depth) =>
        new(
            [
                .. fields.GroupBy(f => f.Names[depth]).Select(group =>
                    {
                        var entries = new Dictionary<string, PdfObject> { [PdfName.T.Value] = PdfString.FromText(group.Key) };
                        if (group.FirstOrDefault(f => f.Names.Length == depth + 1).Value is { } value)
                            entries[PdfName.V.Value] = value;
                        if (group.Where(f => f.Names.Length > depth + 1).ToList() is { Count: > 0 } kids)
                            entries[PdfName.Kids.Value] = Tree(kids, depth + 1);
                        return new PdfDictionary(entries);
                    }
                )
            ]
        );

    private void Import(IPdfDocument document, ReadOnlyMemory<byte> data)
    {
        var adapter = MutationHelper.Cast(nameof(document), document);
        var core = adapter.Core;
        // The cross-reference table is optional, so the objects are found without it.
        using var source = PdfDocumentCore.Repair(data);
        var fdf = source.ResolveDict(source.ResolveDict(source.Trailer[PdfName.Root])?["FDF"]) ?? throw new PdfException("The data is no FDF file: its catalog has no /FDF entry.");

        var changes = new DocumentChanges(adapter, font, _shaper);
        var encoding = GetEncoding((source.ResolveAny(fdf[PdfName.Encoding]) as PdfName)?.Value);
        var fields = FormFieldNode.ReadAll(core).Where(static f => f.Number != 0).GroupBy(static f => f.Name).ToDictionary(static g => g.Key, static g => g.ToList());
        foreach (var (name, entries) in ReadFields(source, fdf[PdfName.Fields], encoding))
        {
            foreach (var field in fields.GetValueOrDefault(name) ?? [])
                ImportField(core, changes, field, source, entries, encoding);
        }

        ImportAnnotations(core, changes, source, fdf);
        changes.Apply();
    }

    private static IEnumerable<(string Name, PdfDictionary Entries)> ReadFields(PdfDocumentCore source, PdfObject? fields, Encoding? encoding)
    {
        var seen = new HashSet<int>();
        var pending = new Stack<(PdfObject Field, string Parent)>();
        Push(fields, string.Empty);
        while (pending.TryPop(out var next))
        {
            if ((next.Field is PdfIndirectReference reference && !seen.Add(reference.ObjectNumber)) || source.ResolveDict(next.Field) is not { } entries || source.ResolveAny(entries[PdfName.T]) is not PdfString part)
                continue;

            var name = next.Parent.Length == 0 ? Text(part, encoding) : $"{next.Parent}.{Text(part, encoding)}";
            yield return (name, entries);
            Push(entries[PdfName.Kids], name);
        }

        void Push(PdfObject? array, string parent)
        {
            foreach (var field in (source.ResolveAny(array) as PdfArray)?.Elements.Reverse() ?? [])
                pending.Push((field, parent));
        }
    }

    private static void ImportField(PdfDocumentCore core, DocumentChanges changes, FormFieldNode field, PdfDocumentCore source, PdfDictionary entries, Encoding? encoding)
    {
        var flags = FormFiller.Flags(core, field);
        if (ReadFlags("Ff", flags) is var newFlags && newFlags != flags)
        {
            changes.Set(field.Number, PdfName.Ff, new PdfInteger(newFlags));
            field = field with { Dict = new PdfDictionary(new Dictionary<string, PdfObject>(field.Dict.Entries) { [PdfName.Ff.Value] = new PdfInteger(newFlags) }) };
        }

        foreach (var (number, widget) in field.Widgets.Where(static w => w.Number != 0))
        {
            var old = core.ResolveAny(widget[PdfName.F]).ReadInt();
            if (ReadFlags("F", old) is var changed && changed != old)
                changes.Set(number, PdfName.F, new PdfInteger(changed));
        }

        IReadOnlyList<string>? values = source.ResolveAny(entries[PdfName.V]) switch
        {
            PdfName name => [name.Value],
            PdfString text => [Text(text, encoding)],
            PdfStream stream => [Text(new PdfString(source.DecodeStream(stream).ToArray()), encoding)],
            PdfArray list => [.. list.Elements.Select(source.ResolveAny).OfType<PdfString>().Select(s => Text(s, encoding))],
            _ => null
        };
        if (values is not null)
            FormFiller.SetValue(core, changes, field, values, false);

        // Table 246 — the plain entry wins; otherwise bits are set first and cleared then.
        int ReadFlags(string key, int current) => source.ResolveAny(entries[key]) is PdfInteger all
            ? all.ReadInt()
            : (current | source.ResolveAny(entries["Set" + key]).ReadInt()) & ~source.ResolveAny(entries["Clr" + key]).ReadInt();
    }

    private static void ImportAnnotations(PdfDocumentCore core, DocumentChanges changes, PdfDocumentCore source, PdfDictionary fdf)
    {
        var annotations = ((source.ResolveAny(fdf[PdfName.Annots]) as PdfArray)?.Elements ?? [])
            .Select(a => (Entry: a, Dict: source.ResolveDict(a)!))
            .Where(a => a.Dict?.GetName(PdfName.Subtype.Value) is { } type && !OtherTypes.Contains(type) && source.ResolveAny(a.Dict[PdfName.Page]) is PdfInteger { Value: >= 0 } page && page.Value < core.PageCount)
            .ToList();
        if (annotations.Count == 0)
            return;

        // Replies and popups name an annotation by its number, so an object of its own stays one.
        var pages = annotations.Where(static a => a.Entry is PdfIndirectReference).DistinctBy(static a => a.Entry).ToDictionary(static a => ((PdfIndirectReference)a.Entry).ObjectNumber, a => PageReference(a.Dict));
        var offset = changes.AddAll(source, (number, value) => pages.TryGetValue(number, out var page) ? Copy((PdfDictionary)value, "P", page) : value);
        foreach (var page in annotations.GroupBy(a => PageReference(a.Dict)))
        {
            var added = page.Select(a => a.Entry is PdfIndirectReference r
                ? new PdfIndirectReference(r.ObjectNumber + offset, 0)
                : changes.Add(Copy((PdfDictionary)PdfObjectRemapper.Remap(a.Dict, offset), "P", page.Key))
            ).ToList();
            changes.Set(page.Key.ObjectNumber, PdfName.Annots, new PdfArray([.. core.ResolveAnnots((PdfDictionary)core.ResolveIndirect(page.Key.ObjectNumber).Value)?.Elements ?? [], .. added]));
        }

        PdfIndirectReference PageReference(PdfDictionary annotation) => new(core.PageTree.Leaves[source.ResolveAny(annotation[PdfName.Page]).ReadInt()].ObjNum, 0);
    }

    private static PdfDictionary Copy(PdfDictionary annotation, string key, PdfObject value) =>
        new(new Dictionary<string, PdfObject>(annotation.Entries.Where(static e => !LocalEntries.Contains(e.Key))) { [key] = value });

    private static string Text(PdfString value, Encoding? encoding) =>
        encoding is null || value.Bytes.Span.StartsWith([(byte)0xFE, (byte)0xFF]) ? value.ToText() : encoding.GetString(value.Bytes.Span);

    // Table 243, /Encoding; null for PDFDocEncoding.
    private static Encoding? GetEncoding(string? name) => name switch
    {
        "Shift_JIS" => CodePagesEncodingProvider.Instance.GetEncoding(932),
        "GBK" => CodePagesEncodingProvider.Instance.GetEncoding(936),
        "UHC" => CodePagesEncodingProvider.Instance.GetEncoding(949),
        "BigFive" => CodePagesEncodingProvider.Instance.GetEncoding(950),
        "utf_8" => Encoding.UTF8,
        "utf_16" => Encoding.BigEndianUnicode,
        _ => null
    };
}
