using System.Buffers;
using Unchained.Drawing;
using Unchained.Pdf.Abstractions;
using Unchained.Pdf.Content;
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
    private const int NoToggleToOff = 1 << 14;
    private const int Radio = 1 << 15;
    private const int PushButton = 1 << 16;
    private const int Multiline = 1 << 12;
    private const int Editable = 1 << 18;
    private const int MultiSelect = 1 << 21;
    private const int Hidden = 1 << 1;
    private const int NoView = 1 << 5;

    private readonly ReadOnlyMemory<byte> _font;
    private readonly ITextShaper? _shaper;

    /// <summary>Creates a filler that uses the fonts of the form, and Helvetica.</summary>
    public FormFiller()
    {
    }

    /// <summary>Creates a filler with a font for the text that neither the fonts of the form nor Helvetica can show.</summary>
    /// <param name="font">
    ///     A TrueType or OpenType file. The characters that are used are embedded. Scripts that join or reorder
    ///     letters, such as Arabic, are left to the viewer; see the constructor that takes a shaper.
    /// </param>
    /// <exception cref="ArgumentException">The data is no such font.</exception>
    public FormFiller(ReadOnlyMemory<byte> font)
    {
        _ = new EmbeddedFont(font);
        _font = font;
    }

    /// <summary>Creates a filler that also draws Arabic, Hebrew and Indic text.</summary>
    /// <param name="font">A TrueType or OpenType file. The glyphs that are used are embedded.</param>
    /// <param name="shaper">
    ///     Chooses and places the glyphs of such text in <paramref name="font" />, for example
    ///     <c>HarfBuzzTextShaper</c> of Unchained.Drawing.Text.
    /// </param>
    /// <exception cref="ArgumentException">The data is no such font.</exception>
    public FormFiller(ReadOnlyMemory<byte> font, ITextShaper shaper) : this(font)
    {
        ArgumentNullException.ThrowIfNull(shaper);
        _shaper = shaper;
    }

    /// <inheritdoc />
    public Task FillAsync(
        IPdfDocument document,
        IReadOnlyDictionary<string, string> values,
        CancellationToken ct = default
    ) => FillAsync(document, values.ToDictionary(static v => v.Key, static v => (IReadOnlyList<string>)[v.Value]), ct);

    /// <inheritdoc />
    public Task FillAsync(
        IPdfDocument document,
        IReadOnlyDictionary<string, IReadOnlyList<string>> values,
        CancellationToken ct = default
    ) => Task.Run(() => Fill(document, values), ct);

    /// <inheritdoc />
    public Task FlattenAsync(IPdfDocument document, CancellationToken ct = default) =>
        Task.Run(() => Flatten(document), ct);

    private void Fill(IPdfDocument document, IReadOnlyDictionary<string, IReadOnlyList<string>> values)
    {
        if (values.Count == 0)
            return;

        var adapter = MutationHelper.Cast(nameof(document), document);
        var core = adapter.Core;
        var changes = new DocumentChanges(adapter, _font, _shaper);
        var fields = FormFieldNode.ReadAll(core);
        var locks = SignatureUpdates.Locks(core, fields);
        // §12.8.2.2, Table 254 — with /P 1 no change is permitted.
        var isFinal = fields.Any(f => core.ResolveDict(core.GetInherited(f.Dict, PdfName.V)) is { } value && PdfSignatureVerifier.Permission(value, core) == 1);
        foreach (var field in fields.Where(f => f.Number != 0 && values.ContainsKey(f.Name)))
        {
            if (isFinal)
                throw new PdfException($"The field '{field.Name}' cannot be filled: a signature certifies the document as final.");
            if (locks.Any(l => SignatureUpdates.IsLocked(core, field.Name, l)))
                throw new PdfException($"The field '{field.Name}' cannot be filled: a signature locks it.");

            SetValue(core, changes, field, values[field.Name], true);
        }

        changes.Apply();
    }

    /// <summary>Sets the value of a field and draws it. <paramref name="isInput" /> is false for data that replaces whatever is there.</summary>
    internal static void SetValue(PdfDocumentCore core, DocumentChanges changes, FormFieldNode field, IReadOnlyList<string> values, bool isInput)
    {
        var type = (core.GetInherited(field.Dict, PdfName.FT) as PdfName)?.Value;
        if (values.Count > 1 && (type != PdfConstants.FieldTypeChoice || (Flags(core, field) & MultiSelect) == 0))
            throw new ArgumentException($"The field '{field.Name}' holds one value, but got {values.Count}.", nameof(values));

        var value = values.Count > 0 ? values[0] : string.Empty;
        switch (type)
        {
            case PdfConstants.FieldTypeButton:
                SetButton(core, changes, field, value, isInput);
            return;
            case "Sig":
                throw new ArgumentException($"The field '{field.Name}' is a signature field; it is filled by signing.", nameof(values));
            case PdfConstants.FieldTypeChoice:
            {
                var options = field.GetOptions(core).ToList();
                var chosen = values.Select(v => (Index: Find(v), Text: v)).DistinctBy(static c => c).OrderBy(static c => c.Index)
                    .Select(c => c.Index < 0 ? (c.Index, Export: c.Text, Display: c.Text) : (c.Index, options[c.Index].Export, options[c.Index].Display)).ToList();
                changes.Set(field.Number, PdfName.V, chosen.Count == 0 ? null : chosen.Count == 1 ? PdfString.FromText(chosen[0].Export) : new PdfArray([.. chosen.Select(static c => PdfString.FromText(c.Export))]));
                // With several values /I is required to tell equal options apart.
                var isIndexed = chosen.Count > 0 && chosen[0].Index >= 0 && (chosen.Count > 1 || field.Dict["I"] is not null);
                changes.Set(field.Number, PdfName.Get("I"), isIndexed ? new PdfArray([.. chosen.Select(static c => new PdfInteger(c.Index))]) : null);
                Redraw(core, changes, field, [.. chosen.Select(static c => c.Display)]);
                return;

                int Find(string text)
                {
                    var index = options.FindIndex(o => o.Export == text);
                    if (index < 0)
                        index = options.FindIndex(o => o.Display == text);
                    return index >= 0 || options.Count == 0 || (Flags(core, field) & Editable) != 0
                        ? index
                        : throw new ArgumentException($"The field '{field.Name}' has no option '{text}'. Its options are: {string.Join(", ", options.Select(static o => o.Display))}.", nameof(values));
                }
            }
            case PdfConstants.FieldTypeText:
            {
                if (core.GetInherited(field.Dict, PdfName.Get("MaxLen")) is PdfInteger { Value: >= 0 and var limit } && value.Length > limit)
                    throw new ArgumentException($"The field '{field.Name}' holds at most {limit} characters, but the value has {value.Length}.", nameof(values));

                changes.Set(field.Number, PdfName.V, PdfString.FromText(value));
                changes.Set(field.Number, PdfName.RV, null); // the rich form of the old value
                Redraw(core, changes, field, [value]);
                return;
            }
            default:
                changes.Set(field.Number, PdfName.V, PdfString.FromText(value));
            return;
        }
    }

    internal static int Flags(PdfDocumentCore core, FormFieldNode field) => core.GetInherited(field.Dict, PdfName.Ff).ReadInt();

    // A widget whose text no font can show loses its appearance, and the form asks the viewer to draw it (§12.7.2).
    private static void Redraw(PdfDocumentCore core, DocumentChanges changes, FormFieldNode field, IReadOnlyList<string> texts)
    {
        foreach (var (number, widget) in field.Widgets.Where(static w => w.Number != 0))
        {
            var appearance = FieldAppearance.Create(core, field, widget, texts, changes.SpareFont);
            changes.Set(number, PdfName.AP, appearance is null ? null : new PdfDictionary(new Dictionary<string, PdfObject> { [PdfName.N.Value] = changes.Add(appearance) }));
            changes.NeedsAppearances |= appearance is null;
        }
    }

    // §12.7.4.2 — the value of a check box or radio button is the name of an appearance state.
    private static void SetButton(PdfDocumentCore core, DocumentChanges changes, FormFieldNode field, string value, bool isInput)
    {
        if ((Flags(core, field) & PushButton) != 0)
            return; // has no value

        value = value.Trim();
        var states = field.Widgets.Select(w => OnState(core, w.Dict)).ToList();
        var labels = field.GetOptions(core);
        var state = states.Contains(value) ? value
            : labels.ToList().FindIndex(o => o.Export == value) is var index and >= 0 && index < states.Count && states[index] is { } labelled ? labelled
            : value is "true" or "on" or "yes" or "1" or "checked" or "x" or "X" or "On" or "Yes" ? states.Find(static s => s is not null) ?? "Yes"
            : value is "" or "false" or "off" or "no" or "0" or "unchecked" or PdfConstants.StateOff or "No" ? PdfConstants.StateOff
            : states.All(static s => s is null) ? value
            : throw new ArgumentException($"The field '{field.Name}' has no state '{value}'. Its states are: {string.Join(", ", states.Where(static s => s is not null).Distinct())}.", nameof(value));

        // §12.7.4.2.1, Table 226 — one button of such a group stays on.
        if (isInput && state == PdfConstants.StateOff && (Flags(core, field) & (Radio | NoToggleToOff)) == (Radio | NoToggleToOff) && field.GetValues(core) is [not PdfConstants.StateOff])
            throw new ArgumentException($"The field '{field.Name}' cannot be turned off: one of its buttons must be on.", nameof(value));

        changes.Set(field.Number, PdfName.V, PdfName.Get(state));
        for (var i = 0; i < states.Count; i++)
        {
            if (field.Widgets[i].Number != 0)
                changes.Set(field.Widgets[i].Number, PdfName.AS, PdfName.Get(states[i] is null || states[i] == state ? state : PdfConstants.StateOff));
        }
    }

    private static string? OnState(PdfDocumentCore core, PdfDictionary widget) =>
        core.ResolveDict(core.ResolveDict(widget[PdfName.AP])?[PdfName.N])?.Entries.Keys.FirstOrDefault(static k => k != PdfConstants.StateOff);

    // ── Flatten ───────────────────────────────────────────────────────────────

    private void Flatten(IPdfDocument document)
    {
        var adapter = MutationHelper.Cast(nameof(document), document);
        var core = adapter.Core;
        var changes = new DocumentChanges(adapter, _font, _shaper);
        var fields = new Dictionary<int, FormFieldNode>();
        foreach (var field in FormFieldNode.ReadAll(core))
        {
            foreach (var (number, _) in field.Widgets)
                fields[number] = field;
        }

        var isStale = core.ResolveDict(core.Catalog[PdfName.AcroForm])?[PdfName.NeedAppearances] is PdfBoolean { Value: true };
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

    // Whether the text of the appearance is the value. In a field of several lines, a line may also break where the value has no break.
    private static bool Shows(PdfDocumentCore core, PdfStream appearance, string value, bool isMultiline)
    {
        var spans = TextExtractor.Extract(core, ContentStreamParser.Parse(core.DecodeStream(appearance)), core.ResolveDict(appearance.Dictionary[PdfName.Resources]));
        var shown = TextExtractor.SpansToText(spans);
        return isMultiline ? Words(shown) == Words(value) : shown == value;

        static string Words(string text) => string.Concat(text.Where(static c => !char.IsWhiteSpace(c)));
    }

    // The appearance as a form that a page can paint.
    private static PdfStream? GetAppearance(PdfDocumentCore core, DocumentChanges changes, PdfDictionary widget, FormFieldNode? field, bool isStale)
    {
        var appearance = core.ResolveStream(AnnotationAppearance.GetNormal(core, widget));
        var type = field is null ? null : (core.GetInherited(field.Dict, PdfName.FT) as PdfName)?.Value;
        var values = field?.GetValues(core) ?? [];
        if (type is PdfConstants.FieldTypeText or PdfConstants.FieldTypeChoice && values.Any(static v => v.Length > 0) && (appearance is null || isStale))
        {
            var options = field!.GetOptions(core);
            string[] texts = [.. values.Select(v => options.FirstOrDefault(o => o.Export == v, (Export: v, Display: v)).Display)];
            if (FieldAppearance.Create(core, field, widget, texts, changes.SpareFont) is { } redrawn)
                return redrawn;

            // /NeedAppearances is for the whole form: the stored appearance of this field may still be right.
            if (appearance is null || !Shows(core, appearance, string.Join('\n', texts), (Flags(core, field) & Multiline) != 0))
                throw new PdfException($"The field '{field.Name}' cannot be flattened: no font can show its value.");
        }

        if (appearance is null && type == PdfConstants.FieldTypeButton && values is [not ("" or PdfConstants.StateOff)] && core.ResolveDict(widget[PdfName.AP])?[PdfName.N] is null)
            throw new PdfException($"The field '{field!.Name}' cannot be flattened: it is on, but has no appearance.");

        return appearance is null || appearance.Dictionary.IsSubtype(PdfConstants.XObjectForm)
            ? appearance
            : new PdfStream(new PdfDictionary(new Dictionary<string, PdfObject>(appearance.Dictionary.Entries) { [PdfName.Subtype.Value] = PdfName.Get(PdfConstants.XObjectForm) }), appearance.Data);
    }
}
