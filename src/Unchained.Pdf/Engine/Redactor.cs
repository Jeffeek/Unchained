using System.Globalization;
using System.Text;
using Unchained.Pdf.Abstractions;
using Unchained.Pdf.Content;
using Unchained.Pdf.Core;
using Unchained.Pdf.Document;
using Unchained.Pdf.Engine.PageResources;
using Unchained.Pdf.Models;

namespace Unchained.Pdf.Engine;

/// <summary>
///     Default <see cref="IRedactor" /> implementation. <see cref="ContentRedactor" /> removes what is
///     painted in the regions; this class removes the annotations, field values and accessibility
///     texts that belong to it, covers the regions, and accepts the written result only when a second
///     pass over it finds nothing left to remove.
/// </summary>
public sealed class Redactor : IRedactor
{
    /// <inheritdoc />
    public Task RedactAsync(
        IPdfDocument document,
        IReadOnlyList<RedactionRegion> regions,
        CancellationToken ct = default
    ) => Task.Run(() => Redact(document, regions), ct);

    private static void Redact(IPdfDocument document, IReadOnlyList<RedactionRegion> regions)
    {
        if (regions.Count == 0)
            return;

        var adapter = MutationHelper.Cast(nameof(document), document);
        var pageCount = adapter.Core.PageCount;

        foreach (var r in regions.Where(r => r.PageNumber < 1 || r.PageNumber > pageCount))
        {
            throw new ArgumentOutOfRangeException(
                nameof(regions),
                r.PageNumber,
                $"Region page number must be between 1 and {pageCount}."
            );
        }

        var byPage = regions.GroupBy(static r => r.PageNumber).ToDictionary(static g => g.Key, static g => g.ToList());
        var pass = new Pass(adapter, byPage, true);
        var result = MutationHelper.Serialize(adapter, pass.Objects);

        // A replaced object can still be listed in resources that other pages share. Drop it unless it is drawn there.
        var unused = pass.Replaced.Except(DrawnXObjects(result.Core)).ToHashSet();
        if (unused.Count > 0)
        {
            result = MutationHelper.Serialize(
                adapter,
                [.. result.Core.CollectObjects().Select(o => unused.Contains(o.ObjectNumber) ? new PdfIndirectObject(o.ObjectNumber, 0, PdfNull.Instance) : o)]
            );
        }

        if (new Pass(result, byPage, false).Removed > 0)
            throw new PdfException("Redaction failed its own check: the written document still has content in a region. The document was not changed.");

        adapter.ReplaceCore(result.Core);
        adapter.ForgetOriginal();
    }

    private static string BuildCover(IEnumerable<RedactionRegion> regions)
    {
        var sb = new StringBuilder();
        foreach (var r in regions)
        {
            var (red, green, blue) = r.FillColor;
            _ = sb.Append(CultureInfo.InvariantCulture, $"q {red:0.######} {green:0.######} {blue:0.######} rg ")
                .Append(CultureInfo.InvariantCulture, $"{r.X:0.######} {r.Y:0.######} {r.Width:0.######} {r.Height:0.######} re f Q\n");
        }

        return sb.ToString();
    }

    // ── What is still drawn ───────────────────────────────────────────────────────

    // Object numbers of all XObjects that a page, appearance, pattern, soft mask or Type 3 glyph draws.
    private static HashSet<int> DrawnXObjects(PdfDocumentCore core)
    {
        var drawn = new HashSet<int>();
        var visited = new HashSet<PdfObject>(ReferenceEqualityComparer.Instance);
        foreach (var o in core.CollectObjects())
        {
            var dict = core.ResolveDictOrStreamDict(o.Value);
            if (dict is null)
                continue;

            if (dict.IsPage() && dict[PdfName.Contents] is { } contents)
                Visit(PageContentReader.DecodeContents(core, contents), core.GetInherited(dict, PdfName.Resources) as PdfDictionary);
            VisitStreams(dict[PdfName.AP], null);
            VisitStreams(core.ResolveDict(dict[PdfName.SMask])?[PdfName.G], null);
            VisitStreams(dict[PdfName.CharProcs], core.ResolveDict(dict[PdfName.Resources]));
            if (o.Value is PdfStream && dict[PdfName.PatternType] is not null)
                VisitStreams(o.Value, null);
        }

        return drawn;

        void VisitStreams(PdfObject? obj, PdfDictionary? resources)
        {
            switch (core.ResolveAny(obj))
            {
                case PdfStream stream when visited.Add(stream):
                    Visit(core.DecodeStream(stream), core.ResolveDict(stream.Dictionary[PdfName.Resources]) ?? resources);
                break;
                case PdfDictionary dict when visited.Add(dict):
                    foreach (var value in dict.Entries.Values)
                        VisitStreams(value, resources);
                break;
            }
        }

        void Visit(ReadOnlyMemory<byte> content, PdfDictionary? resources)
        {
            var xObjects = core.ResolveDict(resources?[PdfName.XObject]);
            foreach (var op in ContentStreamParser.Parse(content))
            {
                if (op is not { Name: "Do", Operands: [PdfName name, ..] } || xObjects?[name] is not PdfIndirectReference reference)
                    continue;

                _ = drawn.Add(reference.ObjectNumber);
                if (core.ResolveStream(reference) is { } stream && !stream.Dictionary.IsSubtype("Image"))
                    VisitStreams(stream, resources);
            }
        }
    }

    // ── One pass over the document ────────────────────────────────────────────────

    // Finds and removes everything in the regions. The same pass over its own result must remove nothing.
    private sealed class Pass
    {
        private readonly ObjectGraphBuilder _builder;
        private readonly PdfDocumentCore _core;
        private readonly Dictionary<int, PdfObject> _changed = [];
        private readonly IReadOnlyList<PdfIndirectObject> _existing;

        internal Pass(PdfDocumentAdapter adapter, Dictionary<int, List<RedactionRegion>> byPage, bool cover)
        {
            _core = adapter.Core;
            (_existing, var max) = MutationHelper.CollectWithMax(adapter);
            _builder = new ObjectGraphBuilder(max + 1);

            foreach (var (pageNumber, regions) in byPage)
            {
                try
                {
                    RedactPage(pageNumber, regions, cover);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    throw new PdfException($"Page {pageNumber} was not redacted: {ex.Message}", ex);
                }
            }

            // A form's XML copy cannot be mapped to a region (§12.7.8).
            var catalogRef = MutationHelper.GetCatalogRef(adapter);
            if (_core.ResolveDict(_core.Catalog[PdfName.AcroForm]) is not { } form || ContentRedactor.Without(form, "XFA") is not { } withoutXfa)
                return;

            if (_core.Catalog[PdfName.AcroForm] is PdfIndirectReference formRef)
                _changed[formRef.ObjectNumber] = withoutXfa;
            else
                _changed[catalogRef.ObjectNumber] = new PdfDictionary(new Dictionary<string, PdfObject>(_core.Catalog.Entries) { [PdfName.AcroForm.Value] = withoutXfa });
        }

        internal int Removed { get; private set; }
        internal HashSet<int> Replaced { get; } = [];

        internal List<PdfIndirectObject> Objects =>
        [
            .. _existing.Select(o => _changed.TryGetValue(o.ObjectNumber, out var value) ? new PdfIndirectObject(o.ObjectNumber, 0, value) : o),
            .. _builder.Objects
        ];

        private void RedactPage(int pageNumber, List<RedactionRegion> regions, bool cover)
        {
            var page = _core.GetPage(pageNumber);
            var pageObject = _existing.FirstOrDefault(o => ReferenceEquals(o.Value, page))?.ObjectNumber
                             ?? throw new PdfException("the page object was not found.");
            var boxes = regions.Select(static r => new ContentRedactor.Box(Math.Min(r.X, r.Right), Math.Min(r.Y, r.Top), Math.Max(r.X, r.Right), Math.Max(r.Y, r.Top))).ToList();

            var redactor = new ContentRedactor(_core, _builder, boxes);
            var (content, resources) = redactor.RewritePage(page, cover || page[PdfName.Contents] is not PdfArray written ? page[PdfName.Contents] : written[0]);
            Removed += redactor.Removed;
            Replaced.UnionWith(redactor.Replaced);

            // The thumbnail and private application data can hold a copy of the page (§12.3.4, §14.5).
            var entries = new Dictionary<string, PdfObject>((ContentRedactor.Without(page, "Thumb", "PieceInfo") ?? page).Entries);
            var annotations = RedactAnnotations(page, boxes);
            if (annotations is not null)
                entries[PdfName.Annots.Value] = annotations;

            if (redactor.RemovedContentIds.Count > 0 || annotations is not null)
                StripStructure(_core.Catalog[PdfName.StructTreeRoot], null, pageObject, redactor.RemovedContentIds, []);

            if (!cover)
                return;

            entries[PdfName.Resources.Value] = resources;
            // The cover is a stream of its own, so that the check can tell it from the content.
            entries[PdfName.Contents.Value] = new PdfArray(
                [
                    _builder.Add(ContentRedactor.Compress(new PdfDictionary(), [.. "q\n"u8, .. content, .. "Q\n"u8])).ToReference(),
                    _builder.Add(ContentRedactor.Compress(new PdfDictionary(), Encoding.ASCII.GetBytes(BuildCover(regions)))).ToReference()
                ]
            );
            _changed[pageObject] = new PdfDictionary(entries);
        }

        // ── Annotations and fields (§12.5, §12.7) ─────────────────────────────────

        // Returns the remaining annotations, or null when none was removed.
        private PdfArray? RedactAnnotations(PdfDictionary page, List<ContentRedactor.Box> regions)
        {
            if (_core.ResolveAnnots(page) is not { } annotations)
                return null;

            var removed = new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance);
            foreach (var entry in annotations.Elements)
            {
                if (_core.ResolveDict(entry) is not { } annotation ||
                    _core.ResolveAny(annotation[PdfName.Rect]).ReadDoubleArray() is not { Length: >= 4 } r ||
                    !regions.Any(region => region.Touches(new ContentRedactor.Box(r[0], r[1], r[2], r[3]).Corners)))
                    continue;

                if (annotation.IsSubtype(PdfName.Widget.Value) && entry is PdfIndirectReference widget)
                    ClearField(widget);
                else
                    _ = removed.Add(annotation);
            }

            if (removed.Count == 0)
                return null;

            // Popups and replies repeat the text of the annotation that they belong to.
            int before;
            do
            {
                before = removed.Count;
                foreach (var annotation in annotations.Elements.Select(_core.ResolveDict).OfType<PdfDictionary>())
                {
                    if (_core.ResolveDict(annotation["IRT"]) is { } parent && removed.Contains(parent))
                        _ = removed.Add(annotation);
                    if (removed.Contains(annotation) && _core.ResolveDict(annotation["Popup"]) is { } popup)
                        _ = removed.Add(popup);
                }
            } while (removed.Count > before);

            Removed += removed.Count;
            // Other objects, such as structure elements, can still point to them.
            foreach (var o in _existing.Where(o => o.Value is PdfDictionary d && removed.Contains(d)))
                _changed[o.ObjectNumber] = PdfNull.Instance;
            return new PdfArray([.. annotations.Elements.Where(e => _core.ResolveDict(e) is not { } a || !removed.Contains(a))]);
        }

        private void ClearField(PdfIndirectReference widget)
        {
            // Start at the highest ancestor with a value: the value applies to every widget below it.
            var top = widget;
            var node = _core.ResolveDict(widget);
            for (var depth = 0; node?[PdfName.Parent] is PdfIndirectReference parent && depth < 64; depth++)
            {
                var isField = node[PdfName.T] is not null;
                node = _core.ResolveDict(parent);
                if (!isField && depth == 0 || node?[PdfName.V] is not null || node?["DV"] is not null || node?["RV"] is not null || node?["Opt"] is not null)
                    top = parent;
            }

            Clear(top, []);
            return;

            void Clear(PdfIndirectReference reference, HashSet<int> seen)
            {
                if (!seen.Add(reference.ObjectNumber) || Current(reference) is not { } dict)
                    return;

                if (ContentRedactor.Without(dict, "V", "DV", "RV", "Opt", "I", "TI", "TU", "DS", "MK", "AP", "A", "AA") is { } cleared)
                {
                    Removed++;
                    _changed[reference.ObjectNumber] = cleared;
                }

                foreach (var kid in (_core.ResolveAny(dict[PdfName.Kids]) as PdfArray)?.Elements.OfType<PdfIndirectReference>() ?? [])
                    Clear(kid, seen);
            }
        }

        private PdfDictionary? Current(PdfIndirectReference reference) =>
            _changed.TryGetValue(reference.ObjectNumber, out var value) ? value as PdfDictionary : _core.ResolveDict(reference);

        // ── Structure tree (§14.7, §14.9) ─────────────────────────────────────────

        // Clears the texts of every element that contains removed content, up to the root.
        private bool StripStructure(PdfObject? node, int? page, int pageObject, HashSet<long> contentIds, HashSet<int> seen)
        {
            switch (node)
            {
                case PdfInteger id:
                    return page == pageObject && contentIds.Contains(id.Value);
                case PdfArray array:
                {
                    var any = false;
                    foreach (var kid in array.Elements)
                        any |= StripStructure(kid, page, pageObject, contentIds, seen);
                    return any;
                }
                case PdfIndirectReference reference when !seen.Add(reference.ObjectNumber):
                    return false;
            }

            var dict = node is PdfIndirectReference r ? Current(r) : node as PdfDictionary;
            if (dict is null)
                return node is PdfIndirectReference list && _core.ResolveAny(list) is PdfArray kids && StripStructure(kids, page, pageObject, contentIds, seen);

            page = (dict[PdfName.Pg] as PdfIndirectReference)?.ObjectNumber ?? page;
            if (dict.IsType(PdfName.MCR.Value))
                return StripStructure(_core.ResolveAny(dict[PdfName.MCID]), page, pageObject, contentIds, seen);
            if (dict["Obj"] is PdfIndirectReference target)
                return _changed.GetValueOrDefault(target.ObjectNumber) is PdfNull;

            if (!StripStructure(dict[PdfName.K], page, pageObject, contentIds, seen))
                return false;

            // shortcut: an element that is a direct object keeps its texts, rebuild its parent if a producer writes such trees
            if (node is PdfIndirectReference element && ContentRedactor.StripText(dict) is { } stripped)
            {
                Removed++;
                _changed[element.ObjectNumber] = stripped;
            }

            return true;
        }
    }
}
