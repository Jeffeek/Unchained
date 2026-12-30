using System.Globalization;
using System.Text;
using Unchained.Drawing.Decoders;
using Unchained.Pdf.Content;
using Unchained.Pdf.Core;
using Unchained.Pdf.Document;
using Unchained.Pdf.Engine.PageResources;
using Unchained.Pdf.Models;

namespace Unchained.Pdf.Engine;

// PDF/A-1 and real transparency (ISO 19005-1 §6.4): such a page becomes a picture of itself, drawn by the renderer of
// the caller, with the text on it in render mode 3 (ISO 32000-1 §9.3.6) so that it can still be searched and extracted.
// An annotation whose look is transparent depends on the page below it, so it is drawn into the picture and keeps an
// empty appearance. All other annotations stay as they are.
internal sealed partial class PdfAConverter
{
    // About A3 at 420 DPI; a larger page gets fewer DPI instead of using up the memory.
    private const double MaxPicturePixels = 4e7;

    private async Task<PdfDocumentAdapter> FlattenAsync(PdfDocumentAdapter adapter, bool isRgb, CancellationToken ct)
    {
        var flattening = new Flattening(adapter);
        var pages = flattening.Find();
        var flat = pages.FindAll(static p => p.IsTransparent || p.Drawn.Count > 0);
        var pictures = new Dictionary<int, (byte[] Rgb, int Width, int Height)>();
        if (flat.Count > 0)
        {
            // The picture shows the page as it looked before any step of the conversion.
            var source = flat.Exists(static p => p.Drawn.Count > 0) ? MutationHelper.Serialize(adapter, flattening.WithDrawnAnnotations(flat)) : adapter;
            foreach (var page in flat)
            {
                var shown = (PdfPageAdapter)source.Pages[page.Index + 1];
                var box = page.Shown.VisibleBox;
                var unit = adapter.Core.ResolveAny(page.Dictionary["UserUnit"]).ReadIntOrReal(1);
                var dpi = Math.Min(options.RenderDpi * Math.Max(1, unit), 72 * Math.Sqrt(MaxPicturePixels / ((box[2] - box[0]) * (box[3] - box[1]))));
                var png = await options.RenderPage!(shown, new RenderOptions(Math.Max(1, (int)dpi)) { DrawAnnotations = false }, ct).ConfigureAwait(false);
                var rgb = PngDecoder.TryDecodeToRgb(png, out var width, out var height) ?? throw new InvalidOperationException("RenderPage has to return the page as a PNG picture.");
                pictures[page.Index] = (rgb, width, height);
            }
        }

        return flattening.Apply(pages, pictures, isRgb) is { } objects ? MutationHelper.Serialize(adapter, objects) : adapter;
    }

    // Index counts from 0. Drawn holds the annotations that go into the picture, each with its look and its place.
    private sealed record FlatPage(int Index, int Number, PdfDictionary Dictionary, PdfPageAdapter Shown, bool IsTransparent, List<(PdfStream Look, double[] Placement, double Opacity)> Drawn);

    private sealed class Flattening
    {
        private readonly PdfDocumentAdapter _adapter;
        private readonly PdfDocumentCore _core;
        private readonly List<PdfIndirectObject> _objects;
        private readonly Dictionary<int, int> _index = [];
        // The annotations that were transparent; the rectangle is set when the look went into the picture.
        private readonly Dictionary<PdfDictionary, double[]?> _annotations = new(ReferenceEqualityComparer.Instance);
        private int _next;
        private bool _changed;

        internal Flattening(PdfDocumentAdapter adapter)
        {
            _adapter = adapter;
            _core = adapter.Core;
            _objects = [.. _core.CollectObjects()];
            for (var i = 0; i < _objects.Count; i++)
                _index[_objects[i].ObjectNumber] = i;
            _next = _objects.Max(static o => o.ObjectNumber) + 1;
        }

        internal List<FlatPage> Find()
        {
            var pages = new List<FlatPage>();
            var leaves = _core.PageTree.Leaves;
            for (var i = 0; i < leaves.Count; i++)
            {
                var (number, page) = leaves[i];
                var transparent = page[PdfName.Contents] is { } contents &&
                                  IsTransparent(PageContentReader.DecodeContents(_core, contents), _core.ResolveDict(page[PdfName.Resources]), []);
                pages.Add(new FlatPage(i, number, page, (PdfPageAdapter)_adapter.Pages[i + 1], transparent, Annotations(page)));
            }

            return pages;
        }

        private List<(PdfStream, double[], double)> Annotations(PdfDictionary page)
        {
            var drawn = new List<(PdfStream, double[], double)>();
            foreach (var entry in (_core.ResolveAny(page[PdfName.Annots]) as PdfArray)?.Elements ?? [])
            {
                // Hidden and NoView annotations are not part of the look (§12.5.3, Table 165); the validation reports them.
                if (_core.ResolveDict(entry) is not { } annotation || (_core.ResolveAny(annotation[PdfName.F]).ReadInt() & 0x22) != 0)
                    continue;

                var opacity = AnnotationAppearance.GetOpacity(_core, annotation);
                var hasState = opacity < 1 || _core.ResolveAny(annotation[PdfName.BM]) is PdfName { Value: not ("Normal" or "Compatible") };
                var look = _core.ResolveStream(AnnotationAppearance.GetNormal(_core, annotation));
                double[]? rect;
                if (look is not null)
                {
                    var transparent = IsTransparent(look, _core.ResolveDict(look.Dictionary[PdfName.Resources]), []);
                    if (hasState || transparent)
                        _annotations[annotation] = null;
                    if (!transparent)
                        continue;

                    // With an appearance, /CA has no effect (§12.5.2).
                    opacity = 1;
                    rect = AnnotationAppearance.GetRect(_core, annotation);
                }
                else
                {
                    if (!hasState)
                        continue;

                    _annotations[annotation] = null;
                    if (AnnotationShape.Create(_core, annotation) is not { } shape)
                        continue;

                    // As in FixAnnotations: the shape has the coordinates of the page.
                    var box = CoverPoints(annotation, _core);
                    look = new PdfStream(shape.Dictionary.With(PdfName.BBox.Value, box), shape.Data);
                    rect = [.. box.Elements.Select(static e => e.ReadIntOrReal())];
                }

                if (rect is null || AnnotationAppearance.GetPlacement(look, rect) is not { } placement)
                    continue;

                drawn.Add((look, placement, opacity));
                _annotations[annotation] = rect;
            }

            return drawn;
        }

        // Whether the content draws something with an opacity, a blend mode or a soft mask that shows.
        private bool IsTransparent(ReadOnlyMemory<byte> content, PdfDictionary? resources, HashSet<PdfObject> seen)
        {
            foreach (var op in ContentStreamParser.Parse(content))
            {
                var found = op.Name switch
                {
                    "gs" when op.Operands is [PdfName name] => Resource(PdfName.ExtGState, name) is PdfDictionary state && FindTransparency(state, _core) is not null,
                    "Do" when op.Operands is [PdfName name] => Resource(PdfName.XObject, name) is PdfStream drawn && IsTransparent(drawn, resources, seen),
                    "scn" or "SCN" when op.Operands is [.., PdfName name] => Resource(PdfName.Pattern, name) switch
                    {
                        PdfStream tile => IsTransparent(tile, resources, seen),
                        PdfDictionary shading => _core.ResolveDict(shading[PdfName.ExtGState]) is { } state && FindTransparency(state, _core) is not null,
                        _ => false
                    },
                    "Tf" when op.Operands is [PdfName name, _] => Resource(PdfName.Font, name) is PdfDictionary font && HasTransparentGlyphs(font, resources, seen),
                    _ => false
                };
                if (found)
                    return true;
            }

            return false;

            PdfObject? Resource(PdfName category, PdfName name) => _core.ResolveAny(_core.ResolveDict(resources?[category])?[name.Value]);
        }

        private bool HasTransparentGlyphs(PdfDictionary font, PdfDictionary? resources, HashSet<PdfObject> seen) =>
            font.IsSubtype(PdfConstants.FontType3) && (_core.ResolveDict(font[PdfName.CharProcs])?.Entries.Values.Any(g =>
                _core.ResolveStream(g) is { } glyph && IsTransparent(glyph, _core.ResolveDict(font[PdfName.Resources]) ?? resources, seen)) ?? false);

        // Invisible text needs the widths of a Type 3 font only; glyphs that draw with transparency would keep it in the file.
        private PdfObject? WithoutDrawing(PdfObject? entry, PdfDictionary? resources)
        {
            if (_core.ResolveDict(entry) is not { } font || !HasTransparentGlyphs(font, resources, []))
                return entry;

            var empty = _core.ResolveDict(font[PdfName.CharProcs])!.Entries.ToDictionary(static g => g.Key, PdfObject (g) => Add(Compressed(_core.ResolveStream(g.Value) is { } glyph
                // The first operator, d0 or d1, tells the width (§9.6.5).
                ? ContentRedactor.Serialize(ContentStreamParser.Parse(_core.DecodeStream(glyph)).Take(1).Where(static o => o.Name is "d0" or "d1"))
                : [])));
            return Add((ContentRedactor.Without(font, PdfName.Resources.Value) ?? font).With(PdfName.CharProcs.Value, new PdfDictionary(empty)));
        }

        private bool IsTransparent(PdfStream drawn, PdfDictionary? resources, HashSet<PdfObject> seen)
        {
            if (drawn.Dictionary.IsSubtype(PdfConstants.SubtypeImage))
                return IsTransparentImage(drawn);

            return seen.Add(drawn) && IsTransparent(_core.DecodeStream(drawn), _core.ResolveDict(drawn.Dictionary[PdfName.Resources]) ?? resources, seen);
        }

        // A soft mask that only hides or shows becomes an explicit mask later, see SimplifyMask.
        private bool IsTransparentImage(PdfStream image) =>
            _core.ResolveAny(image.Dictionary[PdfName.SMaskInData]).ReadInt() != 0 ||
            (_core.ResolveStream(image.Dictionary[PdfName.SMask]) is { } mask && SimplifyMask(image, mask, _core, static _ => new PdfIndirectReference(0, 0)) is null);

        private PdfIndirectReference Add(PdfObject value)
        {
            _objects.Add(new PdfIndirectObject(_next, 0, value));
            return new PdfIndirectReference(_next++, 0);
        }

        private void Set(int number, PdfObject value)
        {
            if (!_index.TryGetValue(number, out var at))
                return;

            _objects[at] = new PdfIndirectObject(number, 0, value);
            _changed = true;
        }

        private static PdfStream Compressed(params ReadOnlySpan<byte> content) => ContentRedactor.Compress(new PdfDictionary(), content.ToArray());

        private static PdfDictionary Merge(PdfDictionary? dict, Dictionary<string, PdfObject> more)
        {
            var result = new Dictionary<string, PdfObject>(dict?.Entries ?? new Dictionary<string, PdfObject>());
            foreach (var (key, value) in more)
                result[key] = value;
            return new PdfDictionary(result);
        }

        private static string Matrix(double[] values) => string.Join(' ', values.Select(static v => v.ToString("0.#####", CultureInfo.InvariantCulture))) + " cm";

        // The document that the renderer sees: the transparent annotations are part of the page content.
        internal List<PdfIndirectObject> WithDrawnAnnotations(List<FlatPage> pages)
        {
            var objects = new List<PdfIndirectObject>(_objects);
            var next = _next;
            foreach (var page in pages.Where(static p => p.Drawn.Count > 0))
            {
                if (!_index.TryGetValue(page.Number, out var at))
                    continue;

                var resources = _core.ResolveDict(page.Dictionary[PdfName.Resources]);
                var forms = new Dictionary<string, PdfObject>();
                var states = new Dictionary<string, PdfObject>();
                var drawing = new StringBuilder("\nQ\n");
                for (var i = 0; i < page.Drawn.Count; i++)
                {
                    var (look, placement, opacity) = page.Drawn[i];
                    var name = $"UnchainedAnnot{i}";
                    var dict = look.Dictionary.With(PdfName.Type.Value, PdfName.XObject).With(PdfName.Subtype.Value, PdfName.Get(PdfConstants.XObjectForm));
                    forms[name] = Append(new PdfStream(dict, look.Data));
                    var alpha = new PdfReal(opacity);
                    states[name] = new PdfDictionary(new Dictionary<string, PdfObject> { [PdfName.FillAlpha.Value] = alpha, [PdfName.StrokeAlpha.Value] = alpha });
                    _ = drawing.Append("q /").Append(name).Append(" gs ").Append(Matrix(placement)).Append(" /").Append(name).Append(" Do Q\n");
                }

                var before = page.Dictionary[PdfName.Contents] is { } contents ? PageContentReader.DecodeContents(_core, contents) : default;
                var entries = new Dictionary<string, PdfObject>
                {
                    [PdfName.Contents.Value] = Append(Compressed([.. "q\n"u8, .. before.Span, .. Encoding.Latin1.GetBytes(drawing.ToString())])),
                    [PdfName.Resources.Value] = Merge(resources, new Dictionary<string, PdfObject>
                    {
                        [PdfName.XObject.Value] = Merge(_core.ResolveDict(resources?[PdfName.XObject]), forms),
                        [PdfName.ExtGState.Value] = Merge(_core.ResolveDict(resources?[PdfName.ExtGState]), states)
                    })
                };
                objects[at] = new PdfIndirectObject(page.Number, 0, Merge(page.Dictionary, entries));
            }

            return objects;

            PdfIndirectReference Append(PdfObject value)
            {
                objects.Add(new PdfIndirectObject(next, 0, value));
                return new PdfIndirectReference(next++, 0);
            }
        }

        /// <summary>The objects with the pictures in place, or null when nothing changes.</summary>
        internal List<PdfIndirectObject>? Apply(List<FlatPage> pages, Dictionary<int, (byte[] Rgb, int Width, int Height)> pictures, bool isRgb)
        {
            PdfObject? sRgb = null;
            var written = new HashSet<int>();
            foreach (var page in pages)
            {
                if (!written.Add(page.Number) || !_index.TryGetValue(page.Number, out var at))
                    continue;

                var entries = new Dictionary<string, PdfObject>(page.Dictionary.Entries);
                var resources = _core.ResolveDict(page.Dictionary[PdfName.Resources]);
                if (pictures.TryGetValue(page.Index, out var picture))
                {
                    var content = page.Dictionary[PdfName.Contents] is { } contents ? PageContentReader.DecodeContents(_core, contents) : default;
                    var text = TextOnly(content, resources, 0);
                    var images = new Dictionary<string, PdfObject>(_core.ResolveDict(text.Resources.GetValueOrDefault(PdfName.XObject.Value))?.Entries ?? new Dictionary<string, PdfObject>());
                    var name = "PageImage";
                    while (images.ContainsKey(name))
                        name += "_";
                    images[name] = Add(Picture(picture, isRgb, ref sRgb));
                    text.Resources[PdfName.XObject.Value] = new PdfDictionary(images);
                    // The picture says nothing about the structure of a tagged file, so it is an artifact (§14.8.2.2).
                    var place = Add(Compressed(Encoding.Latin1.GetBytes($"/Artifact BMC q {Matrix(Placement(page.Shown.VisibleBox, page.Shown.Rotate))} /{name} Do Q EMC\n")));
                    entries[PdfName.Contents.Value] = new PdfArray([place, Add(Compressed(text.Content))]);
                    entries[PdfName.Resources.Value] = new PdfDictionary(text.Resources);
                    _ = entries.Remove(PdfName.Group.Value);
                    _changed = true;
                }
                else if (resources is not null && WithoutTransparent(resources) is var clean && !ReferenceEquals(clean, resources))
                {
                    entries[PdfName.Resources.Value] = clean;
                    _changed = true;
                }

                EmptyAnnotations(page, entries);
                // Inherited resources are written into the page, so that the tree nodes can lose theirs.
                _objects[at] = new PdfIndirectObject(page.Number, 0, new PdfDictionary(entries));
            }

            if (!_changed)
                return null;

            foreach (var node in _core.PageTree.Nodes)
            {
                if (_index.TryGetValue(node, out var at) && _objects[at].Value is PdfDictionary dict && ContentRedactor.Without(dict, PdfName.Resources.Value) is { } without)
                    Set(node, without);
            }

            return _objects;
        }

        // The content with its text only, all of it invisible (§9.3.6, render mode 3), and the resources that it needs.
        private (byte[] Content, Dictionary<string, PdfObject> Resources, bool HasText) TextOnly(ReadOnlyMemory<byte> content, PdfDictionary? resources, int depth)
        {
            var invisible = new ContentOperator("Tr", [new PdfInteger(3)]);
            var output = new List<ContentOperator> { invisible };
            var used = new Dictionary<string, Dictionary<string, PdfObject>>();
            var hasText = false;
            foreach (var op in ContentStreamParser.Parse(content))
            {
                switch (op.Name)
                {
                    case "q" or "Q" or "cm" or "BT" or "ET" or "Tc" or "Tw" or "Tz" or "TL" or "Ts" or "Td" or "TD" or "Tm" or "T*" or "BMC" or "EMC" or "MP":
                        output.Add(op);
                    break;
                    case "Tr":
                        output.Add(invisible);
                    break;
                    case "Tj" or "TJ" or "'" or "\"":
                        hasText = true;
                        output.Add(op);
                    break;
                    case "Tf" when op.Operands is [PdfName name, _]:
                        Use(PdfName.Font, name, WithoutDrawing(Entry(PdfName.Font, name), resources));
                        output.Add(op);
                    break;
                    case "BDC" or "DP":
                        if (op.Operands is [_, PdfName properties])
                            Use(PdfName.Properties, properties, Entry(PdfName.Properties, properties));
                        output.Add(op);
                    break;
                    // A graphics state can set the font (§8.4.5, Table 58).
                    case "gs" when op.Operands is [PdfName name] && _core.ResolveDict(Entry(PdfName.ExtGState, name)) is { } state && state[PdfName.Font] is { } font:
                        Use(PdfName.ExtGState, name, new PdfDictionary(new Dictionary<string, PdfObject> { [PdfName.Font.Value] = font }));
                        output.Add(op);
                    break;
                    case "Do" when op.Operands is [PdfName name] && depth < PdfConstants.MaxFormXObjectDepth &&
                                   _core.ResolveStream(Entry(PdfName.XObject, name)) is { } form && !form.Dictionary.IsSubtype(PdfConstants.SubtypeImage):
                    {
                        var inner = TextOnly(_core.DecodeStream(form), _core.ResolveDict(form.Dictionary[PdfName.Resources]) ?? resources, depth + 1);
                        if (!inner.HasText)
                            break;

                        var dict = new Dictionary<string, PdfObject>(form.Dictionary.Entries) { [PdfName.Resources.Value] = new PdfDictionary(inner.Resources) };
                        foreach (var key in (ReadOnlySpan<string>)["Group", PdfName.Filter.Value, PdfName.DecodeParms.Value, PdfName.Length.Value])
                            _ = dict.Remove(key);
                        Use(PdfName.XObject, name, Add(ContentRedactor.Compress(new PdfDictionary(dict), inner.Content)));
                        hasText = true;
                        output.Add(op);
                        break;
                    }
                }
            }

            return (ContentRedactor.Serialize(output), used.ToDictionary(static c => c.Key, static PdfObject (c) => new PdfDictionary(c.Value)), hasText);

            PdfObject? Entry(PdfName category, PdfName name) => _core.ResolveDict(resources?[category])?[name.Value];

            void Use(PdfName category, PdfName name, PdfObject? value)
            {
                if (value is null)
                    return;

                if (!used.TryGetValue(category.Value, out var entries))
                    used[category.Value] = entries = [];
                entries[name.Value] = value;
            }
        }

        // The looks that are in the picture now become empty, and no annotation stays transparent.
        private void EmptyAnnotations(FlatPage page, Dictionary<string, PdfObject> entries)
        {
            if (_core.ResolveAny(page.Dictionary[PdfName.Annots]) is not PdfArray annotations)
                return;

            var direct = false;
            var result = annotations.Elements.ToArray();
            for (var i = 0; i < result.Length; i++)
            {
                if (_core.ResolveDict(result[i]) is not { } annotation || !_annotations.TryGetValue(annotation, out var rect))
                    continue;

                var plain = new Dictionary<string, PdfObject>(annotation.Entries);
                foreach (var key in (ReadOnlySpan<string>)["ca", "CA", "BM"])
                    _ = plain.Remove(key);

                if (rect is not null)
                {
                    var empty = Add(new PdfStream(new PdfDictionary(new Dictionary<string, PdfObject>
                    {
                        [PdfName.Type.Value] = PdfName.XObject,
                        [PdfName.Subtype.Value] = PdfName.Get(PdfConstants.XObjectForm),
                        [PdfName.BBox.Value] = new PdfArray([.. rect.Select(static v => new PdfReal(v))])
                    }), ReadOnlyMemory<byte>.Empty));
                    // Every state of a button keeps its name, so that /AS stays right.
                    PdfObject normal = _core.ResolveAny(_core.ResolveDict(annotation[PdfName.AP])?[PdfName.N]) is PdfDictionary states
                        ? new PdfDictionary(states.Entries.Keys.ToDictionary(static k => k, PdfObject (_) => empty))
                        : empty;
                    plain[PdfName.AP.Value] = new PdfDictionary(new Dictionary<string, PdfObject> { [PdfName.N.Value] = normal });
                }

                if (result[i] is PdfIndirectReference r)
                    Set(r.ObjectNumber, new PdfDictionary(plain));
                else
                {
                    result[i] = new PdfDictionary(plain);
                    direct = true;
                }
            }

            if (!direct)
                return;

            entries[PdfName.Annots.Value] = new PdfArray(result);
            _changed = true;
        }

        // Entries that no content of the page uses, or it would have become a picture.
        private PdfDictionary WithoutTransparent(PdfDictionary resources)
        {
            foreach (var category in (ReadOnlySpan<string>)[PdfName.ExtGState.Value, PdfName.XObject.Value])
            {
                if (_core.ResolveDict(resources[category]) is not { } entries)
                    continue;

                var unused = entries.Entries.Where(e => _core.ResolveAny(e.Value) switch
                    {
                        PdfStream image => image.Dictionary.IsSubtype(PdfConstants.SubtypeImage) && IsTransparentImage(image),
                        PdfDictionary state => FindTransparency(state, _core) is not null,
                        _ => false
                    }
                ).Select(static e => e.Key).ToArray();
                if (unused.Length > 0)
                    resources = resources.With(category, ContentRedactor.Without(entries, unused)!);
            }

            return resources;
        }

        private PdfStream Picture((byte[] Rgb, int Width, int Height) picture, bool isRgb, ref PdfObject? sRgb)
        {
            var (rgb, width, height) = picture;
            var samples = rgb;
            var isGray = true;
            for (var i = 0; isGray && i < rgb.Length; i += 3)
                isGray = rgb[i] == rgb[i + 1] && rgb[i] == rgb[i + 2];
            PdfObject space = PdfName.Get(PdfConstants.DeviceGray);
            if (isGray)
            {
                samples = new byte[width * height];
                for (var i = 0; i < samples.Length; i++)
                    samples[i] = rgb[i * 3];
            }
            else if (isRgb)
                space = PdfName.Get(PdfConstants.DeviceRgb);
            else
            {
                // With a CMYK output intent DeviceRGB is not allowed, so the colours bring their own profile (§6.2.3).
                sRgb ??= new PdfArray([PdfName.Get(PdfConstants.IccBased), Add(ContentRedactor.Compress(new PdfDictionary(new Dictionary<string, PdfObject> { [PdfName.N.Value] = new PdfInteger(3) }), SrgbProfile.Create()))]);
                space = sRgb;
            }

            return ContentRedactor.Compress(
                new PdfDictionary(
                    new Dictionary<string, PdfObject>
                    {
                        [PdfName.Type.Value] = PdfName.XObject,
                        [PdfName.Subtype.Value] = PdfName.Get(PdfConstants.SubtypeImage),
                        [PdfName.Width.Value] = new PdfInteger(width),
                        [PdfName.Height.Value] = new PdfInteger(height),
                        [PdfName.ColorSpace.Value] = space,
                        [PdfName.BitsPerComponent.Value] = new PdfInteger(8)
                    }
                ),
                samples
            );
        }

        // Puts the picture, which shows the box turned by /Rotate, back into the coordinates of the page.
        private static double[] Placement(double[] box, int rotate)
        {
            var (left, bottom, right, top) = (box[0], box[1], box[2], box[3]);
            var (width, height) = (right - left, top - bottom);
            return rotate switch
            {
                90 => [0, height, -width, 0, right, bottom],
                180 => [-width, 0, 0, -height, right, top],
                270 => [0, -height, width, 0, left, top],
                _ => [width, 0, 0, height, left, bottom]
            };
        }
    }
}
