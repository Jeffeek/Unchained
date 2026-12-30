using Unchained.Drawing;
using Unchained.Pdf.Core;
using Unchained.Pdf.Document;
using Unchained.Pdf.Engine.PageResources;

namespace Unchained.Pdf.Engine;

/// <summary>The changed objects of a document, applied together.</summary>
internal sealed class DocumentChanges
{
    private readonly PdfDocumentAdapter _adapter;
    private readonly ObjectGraphBuilder _builder;
    private readonly List<PdfIndirectObject> _existing;
    private readonly Dictionary<int, Dictionary<string, PdfObject>> _entries = [];

    internal DocumentChanges(PdfDocumentAdapter adapter, ReadOnlyMemory<byte> font = default, ITextShaper? shaper = null)
    {
        _adapter = adapter;
        (_existing, _builder) = MutationHelper.CollectWithBuilder(adapter);
        if (!font.IsEmpty)
            SpareFont = (new EmbeddedFont(font) { Shaper = shaper }, new PdfIndirectReference(_builder.NextNumber(), 0));
    }

    internal (EmbeddedFont Font, PdfIndirectReference Reference)? SpareFont { get; }

    internal bool NeedsAppearances { get; set; }
    internal bool RemoveForm { get; set; }

    internal PdfIndirectReference Add(PdfObject value) => _builder.Add(value).ToReference();

    /// <summary>The number of an object that <see cref="Fill" /> adds later.</summary>
    internal PdfIndirectReference Reserve() => new(_builder.NextNumber(), 0);

    internal void Fill(PdfIndirectReference reference, PdfObject value) => _builder.AddAt(reference.ObjectNumber, value);

    /// <summary>Takes over all objects of another file, and returns how far their numbers move. Objects that nothing leads to are dropped on saving.</summary>
    internal int AddAll(PdfDocumentCore other, Func<int, PdfObject, PdfObject> change)
    {
        var offset = _builder.MaxObjectNumber;
        var objects = other.CollectObjects();
        foreach (var value in objects)
            _ = _builder.AddAt(value.ObjectNumber + offset, change(value.ObjectNumber, PdfObjectRemapper.Remap(value.Value, offset)));
        for (var last = offset + objects.Select(static o => o.ObjectNumber).DefaultIfEmpty().Max(); _builder.MaxObjectNumber < last;)
            _ = _builder.NextNumber();
        return offset;
    }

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

        if (SpareFont is { Font.IsUsed: true } spare)
            _ = _builder.AddAt(spare.Reference.ObjectNumber, spare.Font.Build(Add));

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
                        catalog[PdfName.AcroForm.Value] = new PdfDictionary(new Dictionary<string, PdfObject>(form.Entries) { [PdfName.NeedAppearances.Value] = PdfBoolean.True });
                }
            );
        }

        MutationHelper.SerializeAndReplace(_adapter, objects);
    }
}
