using System.Text;
using System.Text.RegularExpressions;
using Unchained.Pdf.Core;
using Unchained.Pdf.Document;
using Unchained.Pdf.Engine.PageResources;
using Unchained.Pdf.Models;

namespace Unchained.Pdf.Engine;

/// <summary>
///     Builds one document from the pages of one or more sources. The catalog of the first source is kept.
///     Outlines, destinations, page labels, forms, layers, attachments and the structure tree are carried
///     over from all sources; entries for pages that are left out are removed, and later names that collide
///     are renamed (ISO 32000-1 §7.7.2, §12.3, §12.4.2, §12.7, §14.7).
/// </summary>
internal sealed partial class DocumentAssembler(MergeOptions options)
{
    private readonly Dictionary<string, PdfObject> _destinationDict = [];
    private readonly HashSet<string> _fieldNames = [];
    private readonly List<PdfObject> _fields = [];
    private readonly Dictionary<int, Label> _labels = [];
    private readonly Dictionary<string, SortedDictionary<string, PdfObject>> _names = [];
    private readonly Dictionary<int, PdfObject> _objects = [];
    private readonly List<PdfIndirectReference> _outlineItems = [];
    private readonly List<PdfObject> _structKids = [];
    private readonly SortedDictionary<long, PdfObject> _structParents = [];
    private Dictionary<string, PdfObject>? _catalog;
    private int _catalogNumber;
    private Dictionary<string, PdfObject>? _form;
    private bool _hasLabels;
    private int _max;
    private int _pagesNumber;
    private Dictionary<string, PdfObject>? _structRoot;
    private int _structRootNumber;
    private PdfDictionary _trailer = new();

    private MergeOptions Options { get; } = options;

    /// <summary>Adds the given pages of a source and returns their references in the result, in the same order.</summary>
    /// <param name="core">The source.</param>
    /// <param name="pages">Page object numbers with their complete dictionaries, see <see cref="PdfDocumentCore.PageTree" />.</param>
    /// <param name="copyStreamData">Makes the result independent of the buffer of the source.</param>
    internal IReadOnlyList<PdfIndirectReference> Add(PdfDocumentCore core, IReadOnlyList<(int ObjNum, PdfDictionary Dict)> pages, bool copyStreamData)
    {
        var source = new Source(this, core, pages, copyStreamData);
        source.CarryOver();
        return [.. pages.Select(p => new PdfIndirectReference(p.ObjNum + source.Offset, 0))];
    }

    /// <summary>Writes the document with the pages in the given order.</summary>
    /// <param name="order">References returned by <see cref="Add" />.</param>
    /// <param name="keepIdentity">Whether the result is still the same document, so that it keeps its file identifier.</param>
    internal PdfDocumentAdapter Build(IReadOnlyList<PdfIndirectReference> order, bool keepIdentity)
    {
        var pagesRef = new PdfIndirectReference(_pagesNumber, 0);
        foreach (var page in order)
            _objects[page.ObjectNumber] = With((PdfDictionary)_objects[page.ObjectNumber], PdfName.Parent.Value, pagesRef);

        _objects[_pagesNumber] = Dict((PdfName.Type, PdfName.Pages), (PdfName.Kids, new PdfArray([.. order])), (PdfName.Count, new PdfInteger(order.Count)));

        _catalog![PdfName.Type.Value] = PdfName.Catalog;
        _catalog[PdfName.Pages.Value] = pagesRef;
        Set(PdfName.Outlines.Value, BuildOutlines());
        Set(PdfName.PageLabels.Value, BuildLabels(order));
        Set(PdfName.Dests.Value, _destinationDict.Count > 0 ? new PdfDictionary(_destinationDict) : null);
        Set(PdfName.Names.Value, BuildNames());
        Set(PdfName.AcroForm.Value, BuildForm());
        Set(PdfName.StructTreeRoot.Value, BuildStructure());
        _objects[_catalogNumber] = new PdfDictionary(_catalog);

        var trailer = new Dictionary<string, PdfObject> { [PdfName.Root.Value] = new PdfIndirectReference(_catalogNumber, 0) };
        foreach (var key in keepIdentity ? (ReadOnlySpan<string>)[PdfName.Info.Value, PdfName.ID.Value] : [PdfName.Info.Value])
        {
            if (_trailer[key] is { } value)
                trailer[key] = value;
        }

        return (PdfDocumentAdapter)ObjectGraphBuilder.SerializeToDocument(_objects.Select(static o => new PdfIndirectObject(o.Key, 0, o.Value)), new PdfDictionary(trailer));

        void Set(string key, PdfObject? value)
        {
            if (value is null)
                _ = _catalog!.Remove(key);
            else
                _catalog![key] = value;
        }
    }

    // ── Parts of the catalog ──────────────────────────────────────────────────────

    // §12.3.3
    private PdfIndirectReference? BuildOutlines()
    {
        if (_outlineItems.Count == 0)
            return null;

        var root = new PdfIndirectReference(NextNumber(), 0);
        var visible = LinkItems(_outlineItems, root);
        _objects[root.ObjectNumber] = Dict((PdfName.Type, PdfName.Outlines), (PdfName.First, _outlineItems[0]), (PdfName.Last, _outlineItems[^1]), (PdfName.Count, new PdfInteger(visible)));
        return root;
    }

    // Connects siblings to each other and to their parent; returns how many items show when the parent is open.
    private long LinkItems(IReadOnlyList<PdfIndirectReference> items, PdfIndirectReference parent)
    {
        long visible = items.Count;
        for (var i = 0; i < items.Count; i++)
        {
            var entries = new Dictionary<string, PdfObject>(((PdfDictionary)_objects[items[i].ObjectNumber]).Entries) { [PdfName.Parent.Value] = parent };
            Link(PdfName.Prev.Value, i > 0 ? items[i - 1] : null);
            Link(PdfName.Next.Value, i + 1 < items.Count ? items[i + 1] : null);
            _objects[items[i].ObjectNumber] = new PdfDictionary(entries);
            visible += Math.Max(0, (entries.GetValueOrDefault(PdfName.Count.Value) as PdfInteger)?.Value ?? 0);

            void Link(string key, PdfIndirectReference? target)
            {
                if (target is null)
                    _ = entries.Remove(key);
                else
                    entries[key] = target;
            }
        }

        return visible;
    }

    // §12.4.2: every page keeps the label that it had; a new range starts where the sequence breaks.
    private PdfDictionary? BuildLabels(IReadOnlyList<PdfIndirectReference> order)
    {
        if (!_hasLabels)
            return null;

        var nums = new List<PdfObject>();
        Label? previous = null;
        for (var i = 0; i < order.Count; i++)
        {
            var label = _labels[order[i].ObjectNumber];
            if (previous is null || label != previous with { Number = previous.Number + 1 })
            {
                var entries = new Dictionary<string, PdfObject>();
                if (label.Style is not null)
                    entries[PdfName.S.Value] = PdfName.Get(label.Style);
                if (label.Prefix is not null)
                    entries[PdfName.P.Value] = PdfString.FromText(label.Prefix);
                if (label.Number != 1)
                    entries["St"] = new PdfInteger(label.Number);
                nums.Add(new PdfInteger(i));
                nums.Add(new PdfDictionary(entries));
            }

            previous = label;
        }

        return Dict((PdfName.Nums, new PdfArray(nums)));
    }

    private PdfDictionary? BuildNames()
    {
        var entries = new Dictionary<string, PdfObject>((Resolve(_catalog!.GetValueOrDefault(PdfName.Names.Value)) as PdfDictionary)?.Entries ?? new Dictionary<string, PdfObject>());
        foreach (var (category, names) in _names)
        {
            // Keys are sorted by their bytes (§7.9.6).
            if (names.Count > 0)
                entries[category] = Dict((PdfName.Names, new PdfArray([.. names.SelectMany(static n => (PdfObject[])[new PdfString(Encoding.Latin1.GetBytes(n.Key), true), n.Value])])));
            else
                _ = entries.Remove(category);
        }

        return entries.Count > 0 ? new PdfDictionary(entries) : null;
    }

    private PdfDictionary? BuildForm()
    {
        if (_form is null)
            return null;

        _form[PdfName.Fields.Value] = new PdfArray(_fields);
        return new PdfDictionary(_form);
    }

    private PdfIndirectReference? BuildStructure()
    {
        if (_structRoot is null)
            return null;

        _structRoot[PdfName.K.Value] = new PdfArray(_structKids);
        _structRoot[PdfName.ParentTree.Value] = Dict((PdfName.Nums, new PdfArray([.. _structParents.SelectMany(static p => (PdfObject[])[new PdfInteger(p.Key), p.Value])])));
        _structRoot[PdfName.ParentTreeNextKey.Value] = new PdfInteger(NextStructKey);
        _objects[_structRootNumber] = new PdfDictionary(_structRoot);
        return new PdfIndirectReference(_structRootNumber, 0);
    }

    // ── Helpers ───────────────────────────────────────────────────────────────────

    private long NextStructKey => _structParents.Count > 0 ? _structParents.Keys.Last() + 1 : 0;

    private int NextNumber() => ++_max;

    private PdfObject? Resolve(PdfObject? obj)
    {
        for (var i = 0; obj is PdfIndirectReference r && i < 32; i++)
            obj = _objects.GetValueOrDefault(r.ObjectNumber);
        return obj is PdfNull or PdfIndirectReference ? null : obj;
    }

    private static PdfDictionary Dict(params ReadOnlySpan<(PdfName Key, PdfObject Value)> entries)
    {
        var result = new Dictionary<string, PdfObject>();
        foreach (var (key, value) in entries)
            result[key.Value] = value;
        return new PdfDictionary(result);
    }

    private static PdfDictionary With(PdfDictionary dict, string key, PdfObject value) =>
        new(new Dictionary<string, PdfObject>(dict.Entries) { [key] = value });

    private static string Unique(string name, Func<string, bool> isTaken)
    {
        var result = name;
        for (var i = 2; isTaken(result); i++)
            result = $"{name}_{i}";
        return result;
    }

    // A label is the text of one page: style, prefix and its own number.
    private sealed record Label(string? Style, string? Prefix, long Number);

    [GeneratedRegex(@"/([^\s/\[\]<>(){}%]+)")]
    private static partial Regex NameToken();

    // ── One source ────────────────────────────────────────────────────────────────

    private sealed class Source
    {
        private readonly DocumentAssembler _target;
        private readonly Dictionary<string, PdfObject> _catalog;
        private readonly HashSet<int> _dead = []; // objects that belong to pages that are left out
        private readonly HashSet<string> _deadNames = [];
        private readonly bool _isFirst;
        private readonly HashSet<int> _numbers = [];
        private readonly Dictionary<string, string> _renamedDestinations = [];
        private readonly int _structRoot;
        private readonly long _structShift;

        internal Source(DocumentAssembler target, PdfDocumentCore core, IReadOnlyList<(int ObjNum, PdfDictionary Dict)> pages, bool copyStreamData)
        {
            _target = target;
            Offset = target._max;
            _isFirst = target._catalog is null;
            var rootNumber = MutationHelper.GetRootRef(core.Trailer).ObjectNumber;
            var (all, pageTree) = core.PageTree;

            foreach (var o in core.CollectObjects())
            {
                target._max = Math.Max(target._max, o.ObjectNumber + Offset);
                if (o.ObjectNumber == rootNumber || pageTree.Contains(o.ObjectNumber))
                    continue;

                var value = Shift(o.Value);
                if (copyStreamData && value is PdfStream s)
                    value = new PdfStream(s.Dictionary, s.Data.ToArray());
                target._objects[o.ObjectNumber + Offset] = value;
                _ = _numbers.Add(o.ObjectNumber + Offset);
            }

            _catalog = new Dictionary<string, PdfObject>(((PdfDictionary)Shift(core.Catalog)).Entries);
            if (_isFirst)
            {
                target._trailer = core.Trailer;
                target._catalogNumber = rootNumber;
                target._pagesNumber = pageTree.Count > 0 ? ((PdfIndirectReference)core.Catalog[PdfName.Pages]!).ObjectNumber : target.NextNumber();
            }

            foreach (var (number, dict) in pages)
                target._objects[number + Offset] = Shift(dict);

            // Everything that only belongs to the pages that are left out must not reach the output.
            var kept = pages.Select(static p => p.ObjNum).ToHashSet();
            var keptAnnotations = pages.SelectMany(p => AnnotationNumbers(core, p.Dict)).ToHashSet();
            foreach (var (number, dict) in all.Where(p => !kept.Contains(p.ObjNum)))
            {
                Kill(number + Offset);
                foreach (var annotation in AnnotationNumbers(core, dict).Where(a => !keptAnnotations.Contains(a)))
                    Kill(annotation + Offset);
            }

            ReadLabels(all, kept);
            _structRoot = (_catalog.GetValueOrDefault(PdfName.StructTreeRoot.Value) as PdfIndirectReference)?.ObjectNumber ?? 0;
            _structShift = target.NextStructKey;
        }

        internal int Offset { get; }

        internal void CarryOver()
        {
            CarryDestinations();
            CarryOutlines();
            CarryStructure();
            foreach (var number in _numbers)
            {
                if (_target._objects.TryGetValue(number, out var value))
                    _target._objects[number] = Rewrite(value);
            }

            var catalog = ((PdfDictionary)Rewrite(new PdfDictionary(_catalog))).Entries;
            CarryForm(catalog.GetValueOrDefault(PdfName.AcroForm.Value));
            if (_isFirst)
                _target._catalog = new Dictionary<string, PdfObject>(catalog);
            else
                CarryLayers(catalog.GetValueOrDefault(PdfName.OCProperties.Value));
        }

        private PdfObject Shift(PdfObject value) => Offset == 0 ? value : PdfObjectRemapper.Remap(value, Offset);

        private void Kill(int number)
        {
            _ = _dead.Add(number);
            _ = _target._objects.Remove(number);
        }

        private static IEnumerable<int> AnnotationNumbers(PdfDocumentCore core, PdfDictionary page) =>
            core.ResolveAnnots(page)?.Elements.OfType<PdfIndirectReference>().Select(static r => r.ObjectNumber) ?? [];

        // ── Labels ────────────────────────────────────────────────────────────────

        private void ReadLabels(List<(int ObjNum, PdfDictionary Dict)> all, HashSet<int> kept)
        {
            var ranges = Flatten(_catalog.GetValueOrDefault(PdfName.PageLabels.Value), PdfName.Nums)
                .Where(static r => r.Key is PdfInteger)
                .Select(r => (Start: ((PdfInteger)r.Key).Value, Dict: _target.Resolve(r.Value) as PdfDictionary))
                .OrderBy(static r => r.Start)
                .ToList();
            _target._hasLabels |= ranges.Count > 0;

            for (var i = 0; i < all.Count; i++)
            {
                if (!kept.Contains(all[i].ObjNum))
                    continue;

                // Pages without a label range count 1, 2, 3 like the page numbers that viewers show for them.
                var (start, dict) = ranges.LastOrDefault(r => r.Start <= i);
                _target._labels[all[i].ObjNum + Offset] = dict is null
                    ? new Label("D", null, i + 1)
                    : new Label(dict.GetName(PdfName.S.Value), (_target.Resolve(dict[PdfName.P]) as PdfString)?.ToText(), (_target.Resolve(dict["St"]) as PdfInteger)?.Value + i - start ?? i - start + 1);
            }
        }

        // Reads all pairs of a name or number tree (§7.9.6, §7.9.7).
        private List<(PdfObject Key, PdfObject Value)> Flatten(PdfObject? root, PdfName leafKey)
        {
            var result = new List<(PdfObject, PdfObject)>();
            Walk(root, []);
            return result;

            void Walk(PdfObject? node, HashSet<PdfDictionary> seen)
            {
                if (_target.Resolve(node) is not PdfDictionary dict || !seen.Add(dict))
                    return;

                if (_target.Resolve(dict[leafKey]) is PdfArray pairs)
                {
                    for (var i = 0; i + 1 < pairs.Count; i += 2)
                    {
                        if (_target.Resolve(pairs[i]) is { } key)
                            result.Add((key, pairs[i + 1]));
                    }
                }

                foreach (var kid in (_target.Resolve(dict[PdfName.Kids]) as PdfArray)?.Elements ?? [])
                    Walk(kid, seen);
            }
        }

        // ── Destinations ──────────────────────────────────────────────────────────

        private void CarryDestinations()
        {
            var trees = _target.Resolve(_catalog.GetValueOrDefault(PdfName.Names.Value)) as PdfDictionary;
            // Scripts and other named objects of later sources would act on a document they were not made for.
            foreach (var category in (ReadOnlySpan<string>)[PdfName.Dests.Value, PdfName.EmbeddedFiles.Value])
            {
                if (!_target._names.TryGetValue(category, out var names))
                    _target._names[category] = names = new SortedDictionary<string, PdfObject>(StringComparer.Ordinal);
                var isDestination = category == PdfName.Dests.Value;
                var pairs = Flatten(trees?[category], PdfName.Names)
                    .Where(static p => p.Key is PdfString)
                    .Select(static p => (Encoding.Latin1.GetString(((PdfString)p.Key).Bytes.Span), p.Value));
                foreach (var (name, value) in pairs.DistinctBy(static p => p.Item1).ToList())
                    AddName(name, value, isDestination, "(" + name, names);
            }

            foreach (var (name, value) in (_target.Resolve(_catalog.GetValueOrDefault(PdfName.Dests.Value)) as PdfDictionary)?.Entries ?? new Dictionary<string, PdfObject>())
                AddName(name, value, true, "/" + name, _target._destinationDict);

            void AddName(string name, PdfObject value, bool isDestination, string id, IDictionary<string, PdfObject> names)
            {
                if (isDestination && (!_target.Options.CopyNamedDestinations || IsDeadDestination(value)))
                {
                    _ = _deadNames.Add(id);
                    return;
                }

                var unique = Unique(name, names.ContainsKey);
                if (isDestination && unique != name)
                    _renamedDestinations[id] = unique;
                names[unique] = value;
            }
        }

        private static string? DestinationId(PdfObject? value) => value switch
        {
            PdfString s => "(" + Encoding.Latin1.GetString(s.Bytes.Span),
            PdfName n => "/" + n.Value,
            _ => null
        };

        private bool IsDeadDestination(PdfObject? value)
        {
            value = _target.Resolve(value);
            if (value is PdfDictionary dict)
                value = _target.Resolve(dict[PdfName.D]);
            return value is PdfArray { Count: > 0 } a
                ? a[0] is PdfIndirectReference page && _dead.Contains(page.ObjectNumber)
                : DestinationId(value) is { } id && _deadNames.Contains(id);
        }

        private bool IsDeadAction(PdfObject? value) =>
            (value is PdfIndirectReference || value is PdfDictionary) &&
            _target.Resolve(value) is PdfDictionary dict && dict.GetName(PdfName.S.Value) == PdfName.GoTo.Value && IsDeadDestination(dict[PdfName.D]);

        // Drops links to pages that are left out, and applies the new names and structure keys.
        private PdfObject Rewrite(PdfObject value)
        {
            if (_dead.Count == 0 && _deadNames.Count == 0 && _renamedDestinations.Count == 0 && _isFirst)
                return value;

            switch (value)
            {
                case PdfArray a:
                    return new PdfArray([.. a.Elements.Where(e => !IsDeadAction(e)).Select(Rewrite)]);
                case PdfStream s:
                    return new PdfStream((PdfDictionary)Rewrite(s.Dictionary), s.Data);
                case PdfIndirectReference r when !_isFirst && r.ObjectNumber == _structRoot && _structRoot != 0:
                    return new PdfIndirectReference(_target._structRootNumber, 0);
                case PdfDictionary d:
                {
                    var isGoTo = d.GetName(PdfName.S.Value) == PdfName.GoTo.Value;
                    var entries = new Dictionary<string, PdfObject>(d.Entries.Count);
                    foreach (var (key, entry) in d.Entries)
                    {
                        var isDestination = key == PdfName.Dest.Value || (isGoTo && key == PdfName.D.Value);
                        if (IsDeadAction(entry) || ((isDestination || key == PdfName.OpenAction.Value) && IsDeadDestination(entry)))
                            continue;

                        entries[key] = isDestination && DestinationId(entry) is { } id && _renamedDestinations.TryGetValue(id, out var name)
                            ? entry is PdfName ? PdfName.Get(name) : new PdfString(Encoding.Latin1.GetBytes(name))
                            : key is "StructParents" or "StructParent" && entry is PdfInteger structKey
                                ? new PdfInteger(structKey.Value + _structShift)
                                : Rewrite(entry);
                    }

                    return new PdfDictionary(entries);
                }
                default:
                    return value;
            }
        }

        // ── Outlines ──────────────────────────────────────────────────────────────

        private void CarryOutlines()
        {
            if (_target.Options.CopyOutlines && _target.Resolve(_catalog.GetValueOrDefault(PdfName.Outlines.Value)) is PdfDictionary root)
                _target._outlineItems.AddRange(KeepItems(root[PdfName.First], [], 0));
        }

        // Returns the surviving items of one level. An item without a target survives only for its children.
        private List<PdfIndirectReference> KeepItems(PdfObject? first, HashSet<int> seen, int depth)
        {
            var result = new List<PdfIndirectReference>();
            for (var next = first; depth < PdfConstants.MaxOutlineDepth && next is PdfIndirectReference r && seen.Add(r.ObjectNumber) && _target.Resolve(r) is PdfDictionary item; next = item[PdfName.Next])
            {
                var children = KeepItems(item[PdfName.First], seen, depth + 1);
                if (children.Count == 0 && (IsDeadDestination(item[PdfName.Dest]) || IsDeadAction(item[PdfName.A])))
                    continue;

                var entries = new Dictionary<string, PdfObject>(item.Entries);
                foreach (var key in (ReadOnlySpan<string>)[PdfName.First.Value, PdfName.Last.Value, PdfName.Count.Value])
                    _ = entries.Remove(key);
                if (children.Count > 0)
                {
                    var visible = _target.LinkItems(children, r);
                    entries[PdfName.First.Value] = children[0];
                    entries[PdfName.Last.Value] = children[^1];
                    entries[PdfName.Count.Value] = new PdfInteger(_target.Resolve(item[PdfName.Count]) is PdfInteger { Value: < 0 } ? -visible : visible);
                }

                _target._objects[r.ObjectNumber] = new PdfDictionary(entries);
                result.Add(r);
            }

            return result;
        }

        // ── Forms ─────────────────────────────────────────────────────────────────

        private void CarryForm(PdfObject? formObject)
        {
            if (_target.Resolve(formObject) is not PdfDictionary form)
                return;

            var fields = (_target.Resolve(form[PdfName.Fields]) as PdfArray)?.Elements.Where(f => IsAlive(f, 0)).ToList() ?? [];
            var order = (_target.Resolve(form["CO"]) as PdfArray)?.Elements.Where(f => f is PdfIndirectReference r && !_dead.Contains(r.ObjectNumber)).ToList() ?? [];

            if (_target._form is null)
                _target._form = new Dictionary<string, PdfObject>(form.Entries);
            else if (fields.Count > 0)
                MergeForm(form, fields);
            else
                return;

            SetOrder(_isFirst ? order : [.. (_target.Resolve(_target._form.GetValueOrDefault("CO")) as PdfArray)?.Elements ?? [], .. order]);
            foreach (var field in fields)
            {
                if (_target.Resolve(field) is not PdfDictionary dict)
                    continue;

                // Two unrelated fields must not end up with one name (§12.7.3.2).
                var name = (_target.Resolve(dict[PdfName.T]) as PdfString)?.ToText() ?? string.Empty;
                var unique = _isFirst || name.Length == 0 ? name : Unique(name, _target._fieldNames.Contains);
                _ = _target._fieldNames.Add(unique);
                if (unique != name && field is PdfIndirectReference reference)
                    _target._objects[reference.ObjectNumber] = With(dict, PdfName.T.Value, PdfString.FromText(unique));
                _target._fields.Add(field);
            }

            void SetOrder(IReadOnlyList<PdfObject> values)
            {
                if (values.Count > 0)
                    _target._form["CO"] = new PdfArray(values);
                else
                    _ = _target._form.Remove("CO");
            }
        }

        private void MergeForm(PdfDictionary form, List<PdfObject> fields)
        {
            var target = _target._form!;
            // An XFA form describes the fields of one source only.
            _ = target.Remove("XFA");
            foreach (var flag in (ReadOnlySpan<string>)["SigFlags", "NeedAppearances"])
            {
                switch (_target.Resolve(form[flag]))
                {
                    case PdfInteger i:
                        target[flag] = new PdfInteger(i.Value | ((_target.Resolve(target.GetValueOrDefault(flag)) as PdfInteger)?.Value ?? 0));
                    break;
                    case PdfBoolean { Value: true } yes:
                        target[flag] = yes;
                    break;
                }
            }

            // Default resources: a name that is taken by something else gets a new name, also in the /DA strings.
            var renamed = new Dictionary<string, string>();
            var resources = new Dictionary<string, PdfObject>((_target.Resolve(target.GetValueOrDefault("DR")) as PdfDictionary)?.Entries ?? new Dictionary<string, PdfObject>());
            foreach (var (category, value) in (_target.Resolve(form["DR"]) as PdfDictionary)?.Entries ?? new Dictionary<string, PdfObject>())
            {
                if (_target.Resolve(value) is not PdfDictionary added)
                    continue;

                var entries = new Dictionary<string, PdfObject>((_target.Resolve(resources.GetValueOrDefault(category)) as PdfDictionary)?.Entries ?? new Dictionary<string, PdfObject>());
                foreach (var (name, resource) in added.Entries)
                {
                    var unique = Unique(name, n => entries.TryGetValue(n, out var other) && !AreEqual(other, resource));
                    if (unique != name && category == PdfName.Font.Value)
                        renamed[name] = unique;
                    entries[unique] = resource;
                }

                resources[category] = new PdfDictionary(entries);
            }

            target["DR"] = new PdfDictionary(resources);

            // Fields that relied on the defaults of their own form take them along.
            foreach (var reference in fields.OfType<PdfIndirectReference>())
            {
                if (_target.Resolve(reference) is not PdfDictionary field)
                    continue;

                foreach (var key in (ReadOnlySpan<string>)["DA", "Q"])
                {
                    if (field[key] is null && form[key] is { } value)
                        field = With(field, key, value);
                }

                _target._objects[reference.ObjectNumber] = field;
            }

            if (renamed.Count == 0)
                return;

            foreach (var number in _numbers)
            {
                if (_target._objects.GetValueOrDefault(number) is PdfDictionary dict && _target.Resolve(dict["DA"]) is PdfString appearance)
                {
                    var text = NameToken().Replace(Encoding.Latin1.GetString(appearance.Bytes.Span), m => renamed.TryGetValue(m.Groups[1].Value, out var name) ? "/" + name : m.Value);
                    _target._objects[number] = With(dict, "DA", new PdfString(Encoding.Latin1.GetBytes(text)));
                }
            }
        }

        private bool AreEqual(PdfObject a, PdfObject b, int depth = 0)
        {
            if (a.Equals(b))
                return true;

            return depth < 8 && (_target.Resolve(a), _target.Resolve(b)) switch
            {
                (PdfDictionary x, PdfDictionary y) => x.Entries.Count == y.Entries.Count && x.Entries.All(e => y[e.Key] is { } other && AreEqual(e.Value, other, depth + 1)),
                (PdfArray x, PdfArray y) => x.Count == y.Count && x.Elements.Zip(y.Elements).All(p => AreEqual(p.First, p.Second, depth + 1)),
                (PdfStream x, PdfStream y) => x.Data.Span.SequenceEqual(y.Data.Span) && AreEqual(x.Dictionary, y.Dictionary, depth + 1),
                (PdfString x, PdfString y) => x.Bytes.Span.SequenceEqual(y.Bytes.Span),
                (PdfInteger x, PdfInteger y) => x.Value == y.Value,
                (PdfReal x, PdfReal y) => x.Value.Equals(y.Value),
                (PdfBoolean x, PdfBoolean y) => x.Value == y.Value,
                (PdfName x, PdfName y) => x.Equals(y),
                (null, null) => true,
                _ => false
            };
        }

        // A field whose widgets are all on pages that are left out goes too; otherwise it keeps the rest.
        private bool IsAlive(PdfObject field, int depth)
        {
            if (field is not PdfIndirectReference reference)
                return true;
            if (depth > 64 || _dead.Contains(reference.ObjectNumber) || _target.Resolve(reference) is not PdfDictionary dict)
                return false;
            if (_target.Resolve(dict[PdfName.Kids]) is not PdfArray { Count: > 0 } kids)
                return true;

            var alive = kids.Elements.Where(k => IsAlive(k, depth + 1)).ToArray();
            if (alive.Length == 0)
                Kill(reference.ObjectNumber);
            else if (alive.Length < kids.Count)
                _target._objects[reference.ObjectNumber] = With(dict, PdfName.Kids.Value, new PdfArray(alive));
            return alive.Length > 0;
        }

        // ── Layers (§8.11.4) ──────────────────────────────────────────────────────

        private void CarryLayers(PdfObject? propertiesObject)
        {
            if (_target.Resolve(propertiesObject) is not PdfDictionary properties)
                return;

            var target = _target._catalog!;
            if (_target.Resolve(target.GetValueOrDefault(PdfName.OCProperties.Value)) is not PdfDictionary existing)
            {
                target[PdfName.OCProperties.Value] = properties;
                return;
            }

            var config = Join(_target.Resolve(existing[PdfName.D]) as PdfDictionary, _target.Resolve(properties[PdfName.D]) as PdfDictionary, "ON", "OFF", "Order", "AS", "RBGroups", "Locked");
            target[PdfName.OCProperties.Value] = With(Join(existing, properties, PdfName.OCGs.Value), PdfName.D.Value, config);
        }

        private PdfDictionary Join(PdfDictionary? first, PdfDictionary? second, params ReadOnlySpan<string> arrays)
        {
            var entries = new Dictionary<string, PdfObject>(first?.Entries ?? new Dictionary<string, PdfObject>());
            foreach (var key in arrays)
            {
                if (_target.Resolve(second?[key]) is PdfArray more)
                    entries[key] = new PdfArray([.. (_target.Resolve(entries.GetValueOrDefault(key)) as PdfArray)?.Elements ?? [], .. more.Elements]);
            }

            return new PdfDictionary(entries);
        }

        // ── Structure tree (§14.7) ────────────────────────────────────────────────

        private void CarryStructure()
        {
            if (_target.Resolve(_catalog.GetValueOrDefault(PdfName.StructTreeRoot.Value)) is not PdfDictionary root || _structRoot == 0)
                return;

            var kids = KeepElements(root[PdfName.K], null, 0);
            var parents = Flatten(root[PdfName.ParentTree], PdfName.Nums)
                .Where(p => p.Key is PdfInteger && HasLiveElement(p.Value))
                .ToList();

            if (_target._structRoot is null)
            {
                _target._structRootNumber = _structRoot;
                _target._structRoot = new Dictionary<string, PdfObject>(((PdfDictionary)Rewrite(root)).Entries);
                if (_catalog.TryGetValue(PdfName.MarkInfo.Value, out var markInfo) && !_isFirst)
                    _target._catalog![PdfName.MarkInfo.Value] = markInfo;
            }
            else
            {
                foreach (var key in (ReadOnlySpan<string>)[PdfName.RoleMap.Value, "ClassMap"])
                {
                    if (_target.Resolve(root[key]) is not PdfDictionary added)
                        continue;

                    var entries = new Dictionary<string, PdfObject>((_target.Resolve(_target._structRoot.GetValueOrDefault(key)) as PdfDictionary)?.Entries ?? new Dictionary<string, PdfObject>());
                    foreach (var (name, value) in added.Entries)
                        _ = entries.TryAdd(name, value);
                    _target._structRoot[key] = new PdfDictionary(entries);
                }
            }

            _target._structKids.AddRange(kids);
            foreach (var (key, value) in parents)
                _target._structParents[((PdfInteger)key).Value + _structShift] = value;
        }

        private bool HasLiveElement(PdfObject value) => value is PdfIndirectReference && _target.Resolve(value) is PdfDictionary ||
                                                        (_target.Resolve(value) as PdfArray)?.Elements.Any(e => _target.Resolve(e) is not null) == true;

        // Returns the kids that do not belong to a page that is left out; their texts must not stay in the file.
        private List<PdfObject> KeepElements(PdfObject? kids, int? page, int depth)
        {
            var result = new List<PdfObject>();
            if (_dead.Count == 0 || depth > 200)
                return kids is null ? result : [.. (_target.Resolve(kids) as PdfArray)?.Elements ?? [kids]];

            foreach (var kid in (_target.Resolve(kids) as PdfArray)?.Elements ?? (kids is null ? [] : [kids]))
            {
                if (_target.Resolve(kid) is not PdfDictionary dict)
                {
                    if (kid is PdfInteger && (page is null || !_dead.Contains(page.Value)))
                        result.Add(kid);
                    continue;
                }

                var own = (dict[PdfName.Pg] as PdfIndirectReference)?.ObjectNumber ?? page;
                if (dict.IsType(PdfName.MCR.Value) || dict.IsType("OBJR"))
                {
                    if ((own is null || !_dead.Contains(own.Value)) && !(dict["Obj"] is PdfIndirectReference o && _dead.Contains(o.ObjectNumber)))
                        result.Add(kid);
                    continue;
                }

                if (dict[PdfName.K] is null)
                {
                    if (own is null || !_dead.Contains(own.Value))
                        result.Add(kid);
                    else if (kid is PdfIndirectReference empty)
                        Kill(empty.ObjectNumber);
                    continue;
                }

                var kept = KeepElements(dict[PdfName.K], own, depth + 1);
                if (kept.Count > 0)
                {
                    result.Add(kid);
                    if (kid is PdfIndirectReference element)
                        _target._objects[element.ObjectNumber] = With(dict, PdfName.K.Value, new PdfArray(kept));
                }
                else if (kid is PdfIndirectReference gone)
                    Kill(gone.ObjectNumber);
            }

            return result;
        }
    }
}
