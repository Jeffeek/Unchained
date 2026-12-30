using Unchained.Drawing.Primitives;
using Unchained.Pdf.Content;
using Unchained.Pdf.Core;
using Unchained.Pdf.Document;
using Unchained.Pdf.Engine.PageResources;
using Unchained.Pdf.Models;

namespace Unchained.Pdf.Engine;

/// <summary>
///     Changes everything in DeviceCMYK to DeviceRGB, because one PDF/A file cannot use DeviceCMYK with an RGB output
///     intent (ISO 19005-1 §6.2.3.3). What a DefaultCMYK space remaps is not a device colour (ISO 32000-1 §8.6.5.6) and
///     stays, as does what cannot be converted; the validation reports it.
/// </summary>
internal sealed class CmykConversion
{
    private readonly PdfDocumentCore _core;
    private readonly IccProfile? _profile;
    private readonly List<PdfIndirectObject> _objects;
    private readonly Dictionary<int, int> _index = [];
    private readonly HashSet<int> _visited = [];
    private readonly HashSet<int> _kept = [];
    private int _next;
    private bool _changed;

    private CmykConversion(PdfDocumentCore core, IccProfile? profile)
    {
        _core = core;
        _profile = profile;
        _objects = [.. core.CollectObjects()];
        for (var i = 0; i < _objects.Count; i++)
            _index[_objects[i].ObjectNumber] = i;
        _next = _objects.Max(static o => o.ObjectNumber) + 1;
    }

    /// <summary>The objects of the converted document, or null when it has nothing to convert.</summary>
    internal static List<PdfIndirectObject>? Apply(PdfDocumentCore core, IccProfile? profile)
    {
        var conversion = new CmykConversion(core, profile);
        var count = conversion._objects.Count;
        conversion.ConvertContent();
        for (var i = 0; i < count; i++)
        {
            var (number, value) = (conversion._objects[i].ObjectNumber, conversion._objects[i].Value);
            if (!conversion._kept.Contains(number) && conversion.Walk(value) is var walked && !ReferenceEquals(walked, value))
                conversion.Replace(i, walked);
        }

        if (!conversion._changed)
            return null;

        // Overprinting is about separations, which an RGB document does not have (§8.6.7).
        for (var i = 0; i < count; i++)
        {
            var value = conversion._objects[i].Value;
            if (WithoutOverprint(value) is var plain && !ReferenceEquals(plain, value))
                conversion.Replace(i, plain);
        }

        return conversion._objects;
    }

    private (double R, double G, double B) Rgb(double c, double m, double y, double k)
    {
        if (_profile is not null)
        {
            var (red, green, blue) = _profile.ToRgb([c, m, y, k]);
            return (red / 255.0, green / 255.0, blue / 255.0);
        }

        // The look that viewers give to CMYK, but black ink alone runs to full black instead of a dark grey.
        var (r, g, b) = CmykColor.ToRgb(c, m, y, k);
        var (blackR, blackG, blackB) = CmykColor.ToRgb(0, 0, 0, 1);
        var black = (1 - c) * (1 - m) * (1 - y) * k;
        return (r - (black * blackR), g - (black * blackG), b - (black * blackB));
    }

    private PdfObject[] RgbOperands(IReadOnlyList<PdfObject> cmyk)
    {
        var (c, m, y, k) = (Number(0), Number(1), Number(2), Number(3));
        // Black text and lines stay black, although a profile gives a dark grey for pure K.
        var (r, g, b) = c <= 0 && m <= 0 && y <= 0 && k >= 1 ? (0, 0, 0) : Rgb(c, m, y, k);
        return [Real(r), Real(g), Real(b)];

        double Number(int i) => Math.Clamp(_core.ResolveAny(cmyk[i]).ReadIntOrReal(), 0, 1);
        static PdfReal Real(double v) => new(Math.Round(v, 4));
    }

    private void Replace(int index, PdfObject value)
    {
        _objects[index] = new PdfIndirectObject(_objects[index].ObjectNumber, 0, value);
        _changed = true;
    }

    private PdfIndirectReference Add(PdfObject value)
    {
        _objects.Add(new PdfIndirectObject(_next, 0, value));
        return new PdfIndirectReference(_next++, 0);
    }

    private bool IsCmyk(PdfObject? space) => _core.ResolveAny(space) switch
    {
        PdfName name => name.Value is PdfConstants.DeviceCmyk or PdfConstants.AbbreviatedCmyk,
        PdfArray { Count: 1 } single => IsCmyk(single[0]),
        _ => false
    };

    private bool HasDefault(PdfDictionary? resources) => _core.ResolveDict(resources?[PdfName.ColorSpace])?["DefaultCMYK"] is not null;

    // ── Content streams ───────────────────────────────────────────────────────

    private void ConvertContent()
    {
        foreach (var (number, page) in _core.PageTree.Leaves)
        {
            if (!_index.TryGetValue(number, out var at) || !_visited.Add(number) || page[PdfName.Contents] is not { } contents)
                continue;

            var resources = _core.ResolveDict(page[PdfName.Resources]);
            if (Rewrite(PageContentReader.DecodeContents(_core, contents), resources, default, 0) is not { } result || _objects[at].Value is not PdfDictionary original)
                continue;

            var (data, changed) = result;

            var entries = new Dictionary<string, PdfObject>(original.Entries) { [PdfName.Contents.Value] = Add(ContentRedactor.Compress(new PdfDictionary(), data)) };
            if (!ReferenceEquals(changed, resources))
                entries[PdfName.Resources.Value] = changed!;
            Replace(at, new PdfDictionary(entries));
        }

        var count = _objects.Count;
        for (var i = 0; i < count; i++)
        {
            var (number, value) = (_objects[i].ObjectNumber, _objects[i].Value);
            var dict = value as PdfDictionary ?? (value as PdfStream)?.Dictionary;
            if (dict is null)
                continue;

            if (value is PdfStream && (dict.IsSubtype(PdfConstants.XObjectForm) || dict[PdfName.PatternType] is not null))
                Form(new PdfIndirectReference(number, 0), null, default, 0);
            if (dict.IsSubtype(PdfConstants.FontType3))
                Glyphs(dict, null);
            // An appearance need not say that it is a form.
            if (_core.ResolveDict(dict[PdfName.AP]) is { } looks)
            {
                foreach (var look in looks.Entries.Values)
                {
                    if (_core.ResolveAny(look) is PdfDictionary states)
                    {
                        foreach (var state in states.Entries.Values)
                            Form(state, null, default, 0);
                    }
                    else
                        Form(look, null, default, 0);
                }
            }
        }
    }

    // A form, a tiling pattern or a glyph, converted in place. It starts with the colour spaces of the content that draws it first.
    private void Form(PdfObject? reference, PdfDictionary? inherited, Spaces spaces, int depth)
    {
        if (reference is not PdfIndirectReference r || depth > PdfConstants.MaxFormXObjectDepth || !_index.TryGetValue(r.ObjectNumber, out var at) ||
            _objects[at].Value is not PdfStream stream || stream.Dictionary.IsSubtype(PdfConstants.SubtypeImage) || !_visited.Add(r.ObjectNumber))
            return;

        var own = _core.ResolveDict(stream.Dictionary[PdfName.Resources]);
        var resources = own ?? inherited;
        if (Rewrite(_core.DecodeStream(stream), resources, spaces, depth + 1) is not { } result)
            return;

        var (data, changed) = result;

        var dict = ContentRedactor.Without(stream.Dictionary, PdfName.Filter.Value, PdfName.DecodeParms.Value, PdfName.Length.Value) ?? stream.Dictionary;
        if (!ReferenceEquals(changed, resources))
            dict = new PdfDictionary(new Dictionary<string, PdfObject>(dict.Entries) { [PdfName.Resources.Value] = changed! });
        Replace(at, ContentRedactor.Compress(dict, data));
    }

    private void Glyphs(PdfDictionary font, PdfDictionary? resources)
    {
        foreach (var glyph in _core.ResolveDict(font[PdfName.CharProcs])?.Entries.Values ?? [])
            Form(glyph, _core.ResolveDict(font[PdfName.Resources]) ?? resources, default, 1);
    }

    // Null when nothing changes. The resources are another instance when an inline image became an XObject.
    private (byte[] Data, PdfDictionary? Resources)? Rewrite(ReadOnlyMemory<byte> content, PdfDictionary? resources, Spaces spaces, int depth)
    {
        var isDevice = !HasDefault(resources);
        if (!isDevice)
            Keep(resources!);

        var output = new List<ContentOperator>();
        var saved = new Stack<Spaces>();
        Dictionary<string, PdfObject>? images = null;
        var changed = false;
        foreach (var op in ContentStreamParser.Parse(content))
        {
            var next = op;
            var operands = op.Operands;
            switch (op.Name)
            {
                case "q":
                    saved.Push(spaces);
                break;
                case "Q" when saved.Count > 0:
                    spaces = saved.Pop();
                break;
                case "g" or "rg":
                    spaces.Fill = false;
                break;
                case "G" or "RG":
                    spaces.Stroke = false;
                break;
                case "k" or "K" when operands.Count >= 4:
                    if (op.Name == "k")
                        spaces.Fill = isDevice;
                    else
                        spaces.Stroke = isDevice;
                    if (isDevice)
                        next = new ContentOperator(op.Name == "k" ? "rg" : "RG", RgbOperands(operands));
                break;
                case "cs" or "CS" when operands is [PdfName name, ..]:
                {
                    var space = name.Value == PdfConstants.DeviceCmyk ? name : _core.ResolveAny(_core.ResolveDict(resources?[PdfName.ColorSpace])?[name.Value]);
                    var isCmyk = isDevice && (IsCmyk(space) || (space is PdfArray { Count: 2 } pattern && _core.ResolveAny(pattern[0]) is PdfName { Value: PdfConstants.NamePattern } && IsCmyk(pattern[1])));
                    if (op.Name == "cs")
                        spaces.Fill = isCmyk;
                    else
                        spaces.Stroke = isCmyk;
                    if (isCmyk && name.Value == PdfConstants.DeviceCmyk)
                        next = new ContentOperator(op.Name, [PdfName.Get(PdfConstants.DeviceRgb)]);
                    break;
                }

                case "sc" or "scn" or "SC" or "SCN":
                    if (operands is [.., PdfName tile])
                        Form(_core.ResolveDict(resources?[PdfName.Pattern])?[tile.Value], resources, default, depth);
                    if ((op.Name[0] == 's' ? spaces.Fill : spaces.Stroke) && operands.Count(static o => o is not PdfName) == 4)
                        next = new ContentOperator(op.Name, [.. RgbOperands(operands), .. operands.Skip(4)]);
                break;
                case "Do" when operands is [PdfName name, ..]:
                    Form(_core.ResolveDict(resources?[PdfName.XObject])?[name.Value], resources, spaces, depth);
                break;
                case "gs" when operands is [PdfName name, ..]:
                    var state = _core.ResolveDict(_core.ResolveDict(resources?[PdfName.ExtGState])?[name.Value]);
                    Form(_core.ResolveDict(state?[PdfName.SMask])?[PdfName.G], resources, default, depth);
                break;
                case "Tf" when operands is [PdfName name, ..]:
                    if (_core.ResolveDict(_core.ResolveDict(resources?[PdfName.Font])?[name.Value]) is { } font && font.IsSubtype(PdfConstants.FontType3))
                        Glyphs(font, resources);
                break;
                case "BI" when isDevice && operands is [.., PdfStream image]:
                {
                    var space = image.Dictionary[PdfName.ColorSpace];
                    if (space is PdfName named && !named.Value.StartsWith("Device", StringComparison.Ordinal))
                        space = _core.ResolveDict(resources?[PdfName.ColorSpace])?[named.Value];
                    if (IsCmyk(space))
                    {
                        var entries = new Dictionary<string, PdfObject>(image.Dictionary.Entries)
                        {
                            [PdfName.Type.Value] = PdfName.XObject,
                            [PdfName.Subtype.Value] = PdfName.Get(PdfConstants.SubtypeImage),
                            [PdfName.ColorSpace.Value] = PdfName.Get(PdfConstants.DeviceCmyk)
                        };
                        if (ConvertImage(new PdfStream(new PdfDictionary(entries), image.Data)) is not { } converted)
                            break;

                        images ??= new Dictionary<string, PdfObject>(_core.ResolveDict(resources?[PdfName.XObject])?.Entries ?? new Dictionary<string, PdfObject>());
                        var name = $"CmykImage{images.Count}";
                        while (images.ContainsKey(name))
                            name += "_";
                        images[name] = Add(converted);
                        next = new ContentOperator("Do", [PdfName.Get(name)]);
                    }
                    else if (space is PdfArray array && ConvertSpace(array) is var rgb && !ReferenceEquals(rgb, array))
                        next = new ContentOperator("BI", [new PdfStream(new PdfDictionary(new Dictionary<string, PdfObject>(image.Dictionary.Entries) { [PdfName.ColorSpace.Value] = rgb }), image.Data)]);

                    break;
                }
            }

            changed |= !ReferenceEquals(next, op);
            output.Add(next);
        }

        if (!changed)
            return null;

        if (images is not null)
            resources = new PdfDictionary(new Dictionary<string, PdfObject>(resources?.Entries ?? new Dictionary<string, PdfObject>()) { [PdfName.XObject.Value] = new PdfDictionary(images) });
        return (ContentRedactor.Serialize(output), resources);
    }

    private void Keep(PdfDictionary resources)
    {
        foreach (var category in (ReadOnlySpan<PdfName>)[PdfName.XObject, PdfName.Shading, PdfName.Pattern, PdfName.ColorSpace])
        {
            foreach (var entry in _core.ResolveDict(resources[category])?.Entries.Values.OfType<PdfIndirectReference>() ?? [])
                _ = _kept.Add(entry.ObjectNumber);
        }
    }

    // ── Objects ───────────────────────────────────────────────────────────────

    // The same instance when the value holds nothing to convert.
    private PdfObject Walk(PdfObject value) => value switch
    {
        PdfArray a => ConvertSpace(Map(a)),
        PdfStream s => WalkStream(s),
        PdfDictionary d => (d[PdfName.ShadingType] is null ? null : Shading(d, null)) ?? WalkDictionary(d),
        _ => value
    };

    private PdfArray Map(PdfArray array)
    {
        PdfObject[]? elements = null;
        for (var i = 0; i < array.Count; i++)
        {
            if (Walk(array[i]) is var walked && !ReferenceEquals(walked, array[i]))
                (elements ??= [.. array.Elements])[i] = walked;
        }

        return elements is null ? array : new PdfArray(elements);
    }

    private PdfObject WalkStream(PdfStream stream)
    {
        if (stream.Dictionary[PdfName.ShadingType] is not null && Shading(stream.Dictionary, stream) is { } shading)
            return shading;

        var dict = WalkDictionary(stream.Dictionary);
        var result = ReferenceEquals(dict, stream.Dictionary) ? stream : new PdfStream(dict, stream.Data);
        // A thumbnail is an image without /Subtype.
        var isImage = dict.IsSubtype(PdfConstants.SubtypeImage) || (dict[PdfName.Subtype] is null && dict[PdfName.Width] is not null);
        return isImage && IsCmyk(dict[PdfName.ColorSpace]) ? ConvertImage(result) ?? result : result;
    }

    private PdfDictionary WalkDictionary(PdfDictionary dict)
    {
        Dictionary<string, PdfObject>? entries = null;
        var isAnnotation = dict[PdfName.Subtype] is not null && dict[PdfName.Rect] is not null;
        foreach (var (key, value) in dict.Entries)
        {
            var converted = key switch
            {
                "ColorSpace" when _core.ResolveAny(value) is PdfDictionary spaces => ResourceSpaces(spaces) is var rgb && ReferenceEquals(rgb, spaces) ? value : rgb,
                "C" or "IC" when isAnnotation => Color(value),
                "MK" when _core.ResolveAny(value) is PdfDictionary look => Colors(look, "BC", "BG") is var rgb && ReferenceEquals(rgb, look) ? value : rgb,
                "DA" when value is PdfString text => Rewrite(text.Bytes, null, default, 0) is { } rewritten ? new PdfString(rewritten.Data.AsMemory().TrimEnd((byte)'\n'), text.IsHex) : value,
                _ => Walk(value)
            };
            if (!ReferenceEquals(converted, value))
                (entries ??= new Dictionary<string, PdfObject>(dict.Entries))[key] = converted;
        }

        var result = entries is null ? dict : new PdfDictionary(entries);
        // A transparency group, and the backdrop colour of a soft mask with such a group (§11.6.5).
        if (result.GetName(PdfName.S.Value) == "Transparency" && IsCmyk(result[PdfName.CS]))
            return result.With(PdfName.CS.Value, PdfName.Get(PdfConstants.DeviceRgb));
        if (result[PdfName.G] is { } group && result[PdfName.BC] is { } backdrop && IsCmyk(_core.ResolveDict(_core.ResolveStream(group)?.Dictionary[PdfName.Group])?[PdfName.CS]))
            return result.With(PdfName.BC.Value, Color(backdrop));

        return result;
    }

    private PdfObject Color(PdfObject value) => _core.ResolveAny(value) is PdfArray { Count: 4 } cmyk ? new PdfArray(RgbOperands(cmyk.Elements)) : value;

    private PdfDictionary Colors(PdfDictionary dict, params ReadOnlySpan<string> keys)
    {
        foreach (var key in keys)
        {
            if (dict[key] is { } value && Color(value) is var rgb && !ReferenceEquals(rgb, value))
                dict = dict.With(key, rgb);
        }

        return dict;
    }

    private PdfDictionary ResourceSpaces(PdfDictionary spaces)
    {
        if (spaces["DefaultCMYK"] is not null)
            return spaces;

        foreach (var (name, value) in spaces.Entries)
        {
            var converted = IsCmyk(value) ? PdfName.Get(PdfConstants.DeviceRgb) : Walk(value);
            if (!ReferenceEquals(converted, value))
                spaces = spaces.With(name, converted);
        }

        return spaces;
    }

    private PdfArray ConvertSpace(PdfArray space)
    {
        if (space.Count < 2 || _core.ResolveAny(space[0]) is not PdfName kind)
            return space;

        var rgb = PdfName.Get(PdfConstants.DeviceRgb);
        switch (kind.Value)
        {
            case PdfConstants.Indexed or "I" when space.Count >= 4 && IsCmyk(space[1]):
            {
                var lookup = _core.ResolveAny(space[3]) switch
                {
                    PdfString text => text.Bytes.ToArray(),
                    PdfStream stream => _core.DecodeStream(stream).ToArray(),
                    _ => []
                };
                var count = Math.Clamp(_core.ResolveAny(space[2]).ReadInt(), 0, 255) + 1;
                Array.Resize(ref lookup, count * 4);
                var palette = new byte[count * 3];
                for (var i = 0; i < count; i++)
                    Store(palette.AsSpan(3 * i), Rgb(lookup[4 * i] / 255.0, lookup[(4 * i) + 1] / 255.0, lookup[(4 * i) + 2] / 255.0, lookup[(4 * i) + 3] / 255.0));
                return new PdfArray([space[0], rgb, space[2], new PdfString(palette, true)]);
            }

            case PdfConstants.Separation when space.Count >= 4 && IsCmyk(space[2]):
                return SampledFunction(space[3], [0, 1]) is { } tint ? new PdfArray([space[0], space[1], rgb, tint]) : space;

            case PdfConstants.DeviceN when space.Count >= 4 && IsCmyk(space[2]):
            {
                var names = (_core.ResolveAny(space[1]) as PdfArray)?.Elements ?? [];
                var inputs = names.Count;
                if (SampledFunction(space[3], [.. Enumerable.Range(0, 2 * inputs).Select(static i => (double)(i % 2))]) is not { } joined)
                    return space;

                var result = new List<PdfObject> { space[0], space[1], rgb, joined };
                // Attributes that describe CMYK process colours no longer fit; they are optional (§8.6.6.5).
                var attributes = space.Count > 4 ? _core.ResolveDict(space[4]) : null;
                if (IsCmyk(_core.ResolveDict(attributes?["Process"])?[PdfName.ColorSpace]))
                    attributes = null;
                // PDF/A-2 wants each spot colour described on its own (§6.2.4.4): how it looks without the others.
                var colorants = _core.ResolveDict(attributes?["Colorants"]) ?? new PdfDictionary();
                for (var i = 0; i < inputs; i++)
                {
                    if (_core.ResolveAny(names[i]) is PdfName { Value: not ("Cyan" or "Magenta" or "Yellow" or "Black" or "None") } spot && colorants[spot.Value] is null &&
                        SampledFunction(space[3], [0, 1], i, inputs) is { } alone)
                        colorants = colorants.With(spot.Value, new PdfArray([PdfName.Get(PdfConstants.Separation), spot, rgb, alone]));
                }

                if (colorants.Entries.Count > 0)
                    attributes = (attributes ?? new PdfDictionary()).With("Colorants", colorants);
                if (attributes is not null)
                    result.Add(attributes);
                return new PdfArray(result);
            }

            case PdfConstants.NamePattern when space.Count == 2 && IsCmyk(space[1]):
                return new PdfArray([space[0], rgb]);
            default:
                return space;
        }
    }

    private static void Store(Span<byte> target, (double R, double G, double B) color)
    {
        target[0] = ColorMath.ToByteRounded(color.R);
        target[1] = ColorMath.ToByteRounded(color.G);
        target[2] = ColorMath.ToByteRounded(color.B);
    }

    // A function with CMYK results cannot be joined with the conversion, so the joined values are sampled (§7.10.2).
    // With a position, only that one of "all" inputs varies and the others are 0.
    private PdfIndirectReference? SampledFunction(PdfObject? function, double[] domain, int position = 0, int all = 0)
    {
        var inputs = domain.Length / 2;
        // shortcut: more than 8 colorants stay in CMYK, sample them sparsely if such a file turns up
        if (inputs is < 1 or > 8 || PdfFunction.Build(function, _core) is not { } source)
            return null;

        var size = inputs switch { 1 => 1024, 2 => 65, 3 => 17, 4 => 11, _ => 5 };
        var count = (int)Math.Pow(size, inputs);
        var data = new byte[count * 3];
        var input = new double[Math.Max(all, inputs)];
        for (var i = 0; i < count; i++)
        {
            for (int d = 0, rest = i; d < inputs; d++, rest /= size)
                input[position + d] = domain[2 * d] + (rest % size / (size - 1.0) * (domain[(2 * d) + 1] - domain[2 * d]));
            var cmyk = source.Eval(input);
            if (cmyk.Length < 4)
                return null;

            Store(data.AsSpan(3 * i), Rgb(Math.Clamp(cmyk[0], 0, 1), Math.Clamp(cmyk[1], 0, 1), Math.Clamp(cmyk[2], 0, 1), Math.Clamp(cmyk[3], 0, 1)));
        }

        return Add(
            ContentRedactor.Compress(
                new PdfDictionary(
                    new Dictionary<string, PdfObject>
                    {
                        [PdfName.FunctionType.Value] = new PdfInteger(0),
                        [PdfName.Domain.Value] = Reals(domain),
                        ["Range"] = Reals([0, 1, 0, 1, 0, 1]),
                        [PdfName.Size.Value] = new PdfArray([.. Enumerable.Repeat(new PdfInteger(size), inputs)]),
                        ["BitsPerSample"] = new PdfInteger(8)
                    }
                ),
                data
            )
        );
    }

    private static PdfArray Reals(IEnumerable<double> values) => new([.. values.Select(static v => new PdfReal(v))]);

    // A shading with CMYK colours; null when it stays as it is (§8.7.4).
    private PdfObject? Shading(PdfDictionary dict, PdfStream? mesh)
    {
        if (!IsCmyk(dict[PdfName.ColorSpace]))
            return null;

        var type = _core.ResolveAny(dict[PdfName.ShadingType]).ReadInt();
        var entries = new Dictionary<string, PdfObject>(dict.Entries) { [PdfName.ColorSpace.Value] = PdfName.Get(PdfConstants.DeviceRgb) };
        if (dict["Background"] is { } background)
            entries["Background"] = Color(background);

        var decode = _core.ResolveAny(dict[PdfName.Decode]).ReadDoubleArray();
        ReadOnlyMemory<byte>? data = mesh?.Data;
        if (dict[PdfName.Function] is { } function)
        {
            var domain = type switch
            {
                1 => _core.ResolveAny(dict[PdfName.Domain]).ReadDoubleArray() is { Length: >= 4 } d ? d[..4] : [0, 1, 0, 1],
                2 or 3 => _core.ResolveAny(dict[PdfName.Domain]).ReadDoubleArray() is { Length: >= 2 } d ? d[..2] : [0, 1],
                _ => decode is { Length: >= 6 } ? decode[4..6] : null
            };
            if (domain is null || SampledFunction(function, domain) is not { } sampled)
                return null;

            entries[PdfName.Function.Value] = sampled;
        }
        else if (type is >= 4 and <= 7 && mesh is not null && decode is { Length: >= 12 })
        {
            var bits = _core.ResolveAny(dict[PdfName.BitsPerComponent]).ReadInt();
            var outBits = Math.Max(8, bits);
            if (ConvertMesh(mesh, type, bits, outBits, decode) is not { } converted)
                return null;

            data = DocumentOptimizer.Compress(converted);
            entries[PdfName.Filter.Value] = PdfName.FlateDecode;
            _ = entries.Remove(PdfName.DecodeParms.Value);
            _ = entries.Remove(PdfName.Length.Value);
            entries[PdfName.BitsPerComponent.Value] = new PdfInteger(outBits);
            entries[PdfName.Decode.Value] = Reals([.. decode[..4], 0, 1, 0, 1, 0, 1]);
        }
        else
            return null;

        var result = new PdfDictionary(entries);
        return data is { } bytes ? new PdfStream(result, bytes) : result;
    }

    // Only the colours of the vertices and corners change; flags and coordinates are copied bit by bit (§8.7.4.5.5–.8).
    private byte[]? ConvertMesh(PdfStream mesh, int type, int bits, int outBits, double[] decode)
    {
        var dict = mesh.Dictionary;
        var coordinateBits = _core.ResolveAny(dict[PdfName.BitsPerCoordinate]).ReadInt();
        var flagBits = type == 5 ? 0 : _core.ResolveAny(dict[PdfName.BitsPerFlag]).ReadInt();
        if (coordinateBits is < 1 or > 32 || bits is < 1 or > 16 || flagBits is < 0 or > 8 || (type != 5 && flagBits == 0))
            return null;

        var source = new MeshShadingDecoder.BitCursor(_core.DecodeStream(mesh));
        var output = new List<byte>();
        var position = 0;
        var (points, colors) = type switch { 6 => (12, 4), 7 => (16, 4), _ => (1, 1) };
        Span<double> cmyk = stackalloc double[4];
        Span<double> rgb = stackalloc double[3];
        while (source.HasBits(flagBits + (2 * coordinateBits)))
        {
            var flag = flagBits == 0 ? 0 : source.Read(flagBits);
            Write(flag, flagBits);
            var shared = type >= 6 && (flag & 3) != 0;
            var (pointCount, colorCount) = shared ? (points - 4, colors - 2) : (points, colors);
            if (!source.HasBits((pointCount * 2 * coordinateBits) + (colorCount * 4 * bits)))
                break;

            for (var i = 0; i < 2 * pointCount; i++)
                Write(source.Read(coordinateBits), coordinateBits);
            for (var i = 0; i < colorCount; i++)
            {
                for (var c = 0; c < 4; c++)
                    cmyk[c] = Math.Clamp(decode[4 + (2 * c)] + (source.Read(bits) / (double)((1 << bits) - 1) * (decode[5 + (2 * c)] - decode[4 + (2 * c)])), 0, 1);
                (rgb[0], rgb[1], rgb[2]) = Rgb(cmyk[0], cmyk[1], cmyk[2], cmyk[3]);
                foreach (var value in rgb)
                    Write((ulong)Math.Round(value * ((1 << outBits) - 1)), outBits);
            }

            source.AlignToByte();
            position = (position + 7) & ~7;
        }

        return [.. output];

        void Write(ulong value, int count)
        {
            for (var i = count - 1; i >= 0; i--, position++)
            {
                if (position >> 3 == output.Count)
                    output.Add(0);
                output[position >> 3] |= (byte)(((value >> i) & 1) << (7 - (position & 7)));
            }
        }
    }

    private PdfStream? ConvertImage(PdfStream image)
    {
        // The opacity inside JPEG 2000 data would be lost.
        if (_core.ResolveAny(image.Dictionary[PdfName.SMaskInData]).ReadInt() != 0 || ImageDecoder.Decode(_core, image, null, Rgb) is not { Rgb: { } pixels } decoded)
            return null;

        // Rows that the data does not contain are not painted; a new image could not say that.
        if (decoded.Alpha is not null && image.Dictionary[PdfName.SMask] is null && image.Dictionary[PdfName.Mask] is null)
            return null;

        var entries = new Dictionary<string, PdfObject>(image.Dictionary.Entries)
        {
            [PdfName.ColorSpace.Value] = PdfName.Get(PdfConstants.DeviceRgb),
            [PdfName.BitsPerComponent.Value] = new PdfInteger(8),
            [PdfName.Width.Value] = new PdfInteger(decoded.Width),
            [PdfName.Height.Value] = new PdfInteger(decoded.Height)
        };
        foreach (var key in (ReadOnlySpan<string>)[PdfName.Filter.Value, PdfName.DecodeParms.Value, PdfName.Decode.Value, PdfName.Length.Value, "Alternates", "OPI"])
            _ = entries.Remove(key);
        // The ranges of a colour key are CMYK samples, so the key becomes a stencil (§8.9.6.4).
        if (_core.ResolveAny(image.Dictionary[PdfName.Mask]) is PdfArray)
        {
            _ = entries.Remove(PdfName.Mask.Value);
            // A soft mask wins over the key.
            if (image.Dictionary[PdfName.SMask] is null && decoded.Alpha is { } alpha)
                entries[PdfName.Mask.Value] = Add(PdfAConverter.Stencil(alpha, decoded.Width, decoded.Height));
        }

        // The decoder has taken the matte colour out of the samples already.
        if (image.Dictionary[PdfName.SMask] is PdfIndirectReference mask && _index.TryGetValue(mask.ObjectNumber, out var at) &&
            _objects[at].Value is PdfStream soft && ContentRedactor.Without(soft.Dictionary, "Matte") is { } unmatted)
            Replace(at, new PdfStream(unmatted, soft.Data));

        _changed = true;
        return ContentRedactor.Compress(new PdfDictionary(entries), pixels);
    }

    private static PdfObject WithoutOverprint(PdfObject value)
    {
        if (value is not PdfDictionary dict)
            return value;

        // A rendition action has /OP too, and also /S, which a graphics state does not have.
        if (dict[PdfName.S] is null && ContentRedactor.Without(dict, "OP", "op", "OPM") is { } plain)
            dict = plain;
        foreach (var (key, entry) in dict.Entries)
        {
            if (entry is PdfDictionary && WithoutOverprint(entry) is var inner && !ReferenceEquals(inner, entry))
                dict = dict.With(key, inner);
        }

        return dict;
    }

    // Which of the two current colour spaces is DeviceCMYK.
    private struct Spaces
    {
        internal bool Fill;
        internal bool Stroke;
    }
}
