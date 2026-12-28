using System.Buffers;
using Unchained.Pdf.Abstractions;
using Unchained.Pdf.Core;
using Unchained.Pdf.Document;
using Unchained.Pdf.Engine.PageResources;

namespace Unchained.Pdf.Engine;

/// <summary>
///     Default <see cref="IFormFiller" /> implementation.
///     Fields are matched by fully-qualified name (dot-separated <c>/T</c> path).
/// </summary>
public sealed class FormFiller : IFormFiller
{
    private const int PushButton = 1 << 16;
    private const int Editable = 1 << 18;
    private const int Hidden = 1 << 1;
    private const int NoView = 1 << 5;

    /// <inheritdoc />
    public Task FillAsync(
        IPdfDocument document,
        IReadOnlyDictionary<string, string> values,
        CancellationToken ct = default
    ) => Task.Run(() => Fill(document, values), ct);

    /// <inheritdoc />
    public Task FlattenAsync(IPdfDocument document, CancellationToken ct = default) =>
        Task.Run(() => Flatten(document), ct);

    private static void Fill(IPdfDocument document, IReadOnlyDictionary<string, string> values)
    {
        if (values.Count == 0)
            return;

        var adapter = MutationHelper.Cast(nameof(document), document);
        var changes = new Changes(adapter);
        foreach (var field in FormFieldNode.ReadAll(adapter.Core).Where(f => f.Number != 0 && values.ContainsKey(f.Name)))
            SetValue(adapter.Core, changes, field, values[field.Name]);

        changes.Apply();
    }

    private static void SetValue(PdfDocumentCore core, Changes changes, FormFieldNode field, string value)
    {
        switch ((core.GetInherited(field.Dict, PdfName.FT) as PdfName)?.Value)
        {
            case "Btn":
                SetButton(core, changes, field, value);
            return;
            case "Sig":
                throw new ArgumentException($"The field '{field.Name}' is a signature field; it is filled by signing.", nameof(value));
            case "Ch":
            {
                var options = field.GetOptions(core);
                var index = options.ToList().FindIndex(o => o.Export == value);
                if (index < 0)
                    index = options.ToList().FindIndex(o => o.Display == value);
                if (index < 0 && options.Count > 0 && (Flags(core, field) & Editable) == 0)
                    throw new ArgumentException($"The field '{field.Name}' has no option '{value}'. Its options are: {string.Join(", ", options.Select(static o => o.Display))}.", nameof(value));

                changes.Set(field.Number, PdfName.V, PdfString.FromText(index < 0 ? value : options[index].Export));
                changes.Set(field.Number, PdfName.Get("I"), index < 0 || field.Dict["I"] is null ? null : new PdfArray([new PdfInteger(index)]));
                Redraw(core, changes, field, index < 0 ? value : options[index].Display);
                return;
            }
            case "Tx":
            {
                if (core.GetInherited(field.Dict, PdfName.Get("MaxLen")) is PdfInteger { Value: >= 0 and var limit } && value.Length > limit)
                    throw new ArgumentException($"The field '{field.Name}' holds at most {limit} characters, but the value has {value.Length}.", nameof(value));

                changes.Set(field.Number, PdfName.V, PdfString.FromText(value));
                changes.Set(field.Number, PdfName.Get("RV"), null); // the rich form of the old value
                Redraw(core, changes, field, value);
                return;
            }
            default:
                changes.Set(field.Number, PdfName.V, PdfString.FromText(value));
            return;
        }
    }

    private static int Flags(PdfDocumentCore core, FormFieldNode field) => core.GetInherited(field.Dict, PdfName.Get("Ff")).ReadInt();

    // A widget whose text no font can show loses its appearance, and the form asks the viewer to draw it (§12.7.2).
    private static void Redraw(PdfDocumentCore core, Changes changes, FormFieldNode field, string text)
    {
        foreach (var (number, widget) in field.Widgets.Where(static w => w.Number != 0))
        {
            var appearance = FieldAppearance.Create(core, field, widget, text);
            changes.Set(number, PdfName.AP, appearance is null ? null : new PdfDictionary(new Dictionary<string, PdfObject> { [PdfName.N.Value] = changes.Add(appearance) }));
            changes.NeedsAppearances |= appearance is null;
        }
    }

    // §12.7.4.2 — the value of a check box or radio button is the name of an appearance state.
    private static void SetButton(PdfDocumentCore core, Changes changes, FormFieldNode field, string value)
    {
        if ((Flags(core, field) & PushButton) != 0)
            return; // has no value

        value = value.Trim();
        var states = field.Widgets.Select(w => OnState(core, w.Dict)).ToList();
        var labels = field.GetOptions(core);
        var state = states.Contains(value) ? value
            : labels.ToList().FindIndex(o => o.Export == value) is var index and >= 0 && index < states.Count && states[index] is { } labelled ? labelled
            : value is "true" or "on" or "yes" or "1" or "checked" or "x" or "X" or "On" or "Yes" ? states.Find(static s => s is not null) ?? "Yes"
            : value is "" or "false" or "off" or "no" or "0" or "unchecked" or "Off" or "No" ? "Off"
            : states.All(static s => s is null) ? value
            : throw new ArgumentException($"The field '{field.Name}' has no state '{value}'. Its states are: {string.Join(", ", states.Where(static s => s is not null).Distinct())}.", nameof(value));

        changes.Set(field.Number, PdfName.V, PdfName.Get(state));
        for (var i = 0; i < states.Count; i++)
        {
            if (field.Widgets[i].Number != 0)
                changes.Set(field.Widgets[i].Number, PdfName.AS, PdfName.Get(states[i] is null || states[i] == state ? state : "Off"));
        }
    }

    private static string? OnState(PdfDocumentCore core, PdfDictionary widget) =>
        core.ResolveDict(core.ResolveDict(widget[PdfName.AP])?[PdfName.N])?.Entries.Keys.FirstOrDefault(static k => k != "Off");

    // ── Flatten ───────────────────────────────────────────────────────────────

    private static void Flatten(IPdfDocument document)
    {
        var adapter = MutationHelper.Cast(nameof(document), document);
        var core = adapter.Core;
        var changes = new Changes(adapter);
        var fields = new Dictionary<int, FormFieldNode>();
        foreach (var field in FormFieldNode.ReadAll(core))
        {
            foreach (var (number, _) in field.Widgets)
                fields[number] = field;
        }

        var isStale = core.ResolveDict(core.Catalog[PdfName.AcroForm])?["NeedAppearances"] is PdfBoolean { Value: true };
        foreach (var (pageNumber, page) in core.PageTree.Leaves.DistinctBy(static p => p.ObjNum))
        {
            var annotations = core.ResolveAnnots(page)?.Elements ?? [];
            var widgets = annotations.Where(a => core.ResolveDict(a).IsSubtype(PdfName.Widget.Value)).ToList();
            if (widgets.Count == 0)
                continue;

            var content = new ArrayBufferWriter<byte>();
            var writer = new ContentStreamWriter(content);
            var resources = new List<(string, string, PdfObject)>();
            foreach (var entry in widgets)
            {
                var widget = core.ResolveDict(entry)!;
                // §12.5.3 — Hidden and NoView annotations are not on the page that a reader sees.
                if ((core.ResolveAny(widget[PdfName.F]).ReadInt() & (Hidden | NoView)) != 0 || AnnotationAppearance.GetRect(core, widget) is not { } rect)
                    continue;

                var appearance = GetAppearance(core, changes, widget, fields.GetValueOrDefault((entry as PdfIndirectReference)?.ObjectNumber ?? 0), isStale);
                if (appearance is null || AnnotationAppearance.GetPlacement(appearance, rect) is not { } matrix)
                    continue;

                var name = $"Field{(entry as PdfIndirectReference)?.ObjectNumber}_{resources.Count}";
                resources.Add((PdfName.XObject.Value, name, changes.Add(appearance)));
                writer.Op("q"u8);
                foreach (var number in matrix)
                    writer.Float((float)number);
                writer.Op("cm"u8);
                writer.Name(name);
                writer.Op("Do"u8);
                writer.Op("Q"u8);
            }

            changes.Set(pageNumber, PdfName.Annots, widgets.Count == annotations.Count ? null : new PdfArray([.. annotations.Except(widgets)]));
            if (resources.Count > 0)
                changes.Append(pageNumber, page, content.WrittenMemory.ToArray(), resources);
        }

        changes.RemoveForm = true;
        changes.Apply();
    }

    // The appearance as a form that a page can paint.
    private static PdfStream? GetAppearance(PdfDocumentCore core, Changes changes, PdfDictionary widget, FormFieldNode? field, bool isStale)
    {
        var appearance = core.ResolveStream(AnnotationAppearance.GetNormal(core, widget));
        var type = field is null ? null : (core.GetInherited(field.Dict, PdfName.FT) as PdfName)?.Value;
        var value = field?.GetValue(core);
        if (type is "Tx" or "Ch" && !string.IsNullOrEmpty(value) && (appearance is null || isStale))
        {
            return FieldAppearance.Create(core, field!, widget, field!.GetOptions(core).FirstOrDefault(o => o.Export == value, (Export: value!, Display: value!)).Display)
                   ?? throw new PdfException($"The field '{field.Name}' cannot be flattened: no font can show its value.");
        }

        if (appearance is null && type == "Btn" && value is not (null or "" or "Off") && core.ResolveDict(widget[PdfName.AP])?[PdfName.N] is null)
            throw new PdfException($"The field '{field!.Name}' cannot be flattened: it is on, but has no appearance.");

        return appearance is null || appearance.Dictionary.IsSubtype(PdfConstants.XObjectForm)
            ? appearance
            : new PdfStream(new PdfDictionary(new Dictionary<string, PdfObject>(appearance.Dictionary.Entries) { [PdfName.Subtype.Value] = PdfName.Get(PdfConstants.XObjectForm) }), appearance.Data);
    }

    // The changed objects of a document, applied together.
    private sealed class Changes
    {
        private readonly PdfDocumentAdapter _adapter;
        private readonly ObjectGraphBuilder _builder;
        private readonly List<PdfIndirectObject> _existing;
        private readonly Dictionary<int, Dictionary<string, PdfObject>> _entries = [];

        internal Changes(PdfDocumentAdapter adapter)
        {
            _adapter = adapter;
            (_existing, _builder) = MutationHelper.CollectWithBuilder(adapter);
        }

        internal bool NeedsAppearances { get; set; }
        internal bool RemoveForm { get; set; }

        internal PdfIndirectReference Add(PdfObject value) => _builder.Add(value).ToReference();

        /// <summary>Sets an entry of a dictionary object, or removes it when the value is null.</summary>
        internal void Set(int number, PdfName key, PdfObject? value)
        {
            if (!_entries.TryGetValue(number, out var entries))
                _entries[number] = entries = new Dictionary<string, PdfObject>(((PdfDictionary)_adapter.Core.ResolveIndirect(number).Value).Entries);

            if (value is null)
                _ = entries.Remove(key.Value);
            else
                entries[key.Value] = value;
        }

        internal void Append(int number, PdfDictionary page, byte[] content, IEnumerable<(string, string, PdfObject)> resources)
        {
            var rebuilt = PageContentComposer.AppendIsolated(page, content, resources, _adapter.Core, Add);
            foreach (var key in (ReadOnlySpan<PdfName>)[PdfName.Contents, PdfName.Resources])
                Set(number, key, rebuilt[key]);
        }

        internal void Apply()
        {
            if (_entries.Count == 0 && !RemoveForm)
                return;

            List<PdfIndirectObject> objects = [.. _existing.Select(o => _entries.TryGetValue(o.ObjectNumber, out var e) ? new PdfIndirectObject(o.ObjectNumber, o.Generation, new PdfDictionary(e)) : o), .. _builder.Objects];
            if (NeedsAppearances || RemoveForm)
            {
                objects = MutationHelper.ModifyCatalog(
                    _adapter,
                    objects,
                    catalog =>
                    {
                        if (RemoveForm)
                            _ = catalog.Remove(PdfName.AcroForm.Value);
                        else if (_adapter.Core.ResolveDict(catalog[PdfName.AcroForm.Value]) is { } form)
                            catalog[PdfName.AcroForm.Value] = new PdfDictionary(new Dictionary<string, PdfObject>(form.Entries) { ["NeedAppearances"] = PdfBoolean.True });
                    }
                );
            }

            MutationHelper.SerializeAndReplace(_adapter, objects);
        }
    }
}
