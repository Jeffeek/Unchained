using Unchained.Pdf.Core;
using Unchained.Pdf.Document;
using Unchained.Pdf.Engine.PageResources;
using Unchained.Pdf.Models;

namespace Unchained.Pdf.Content;

/// <summary>
///     What all content of a document draws: the XObjects, and the characters of every font. It covers pages,
///     appearances, patterns, soft masks and Type 3 glyphs.
/// </summary>
internal sealed class FontUsage
{
    private readonly PdfDocumentCore _core;
    private readonly Dictionary<PdfDictionary, TextFont> _fonts = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<(PdfObject Stream, PdfDictionary? Font, PdfDictionary? Resources)> _visited = [];
    private Action<Content>? _inspect;

    private FontUsage(PdfDocumentCore core) => _core = core;

    /// <summary>The device colour spaces that operators and images select, and no default colour space replaces (§8.6.5.6).</summary>
    internal HashSet<string> DeviceColors { get; } = [];

    /// <summary>Object numbers of the XObjects that are drawn.</summary>
    internal HashSet<int> XObjects { get; } = [];

    /// <summary>The characters that are shown with each font dictionary.</summary>
    internal Dictionary<PdfDictionary, HashSet<TextFont.Glyph>> Glyphs { get; } = new(ReferenceEqualityComparer.Instance);

    /// <summary>The characters that are shown in a text rendering mode which paints them, or clips with them.</summary>
    internal HashSet<(PdfDictionary Font, uint Code)> Painted { get; } = [];

    /// <summary>A content stream that was read. <paramref name="Own" /> are the resources that are explicitly its own (§7.8.3).</summary>
    internal readonly record struct Content(PdfObject Source, IReadOnlyList<ContentOperator> Operators, PdfDictionary? Own, PdfDictionary? Resources);

    internal static FontUsage Collect(PdfDocumentCore core, Action<Content>? inspect = null)
    {
        var usage = new FontUsage(core) { _inspect = inspect };
        foreach (var o in core.CollectObjects())
            usage.Scan(o.Value);

        return usage;
    }

    // Annotations, soft masks and Type 3 fonts are often written inside other objects, so the direct values count too.
    private void Scan(PdfObject value)
    {
        if (value is PdfArray array)
        {
            foreach (var element in array.Elements)
                Scan(element);
            return;
        }

        if (((value as PdfStream)?.Dictionary ?? value as PdfDictionary) is not { } dict)
            return;

        foreach (var entry in dict.Entries.Values)
            Scan(entry);

        // A template is a page that is not in the page tree yet (§12.7.6).
        if ((dict.IsPage() || dict.IsType("Template")) && dict[PdfName.Contents] is { } contents)
            Visit(dict, PageContentReader.DecodeContents(_core, contents), _core.ResolveDict(dict[PdfName.Resources]), _core.ResolveDict(_core.GetInherited(dict, PdfName.Resources)), new ContentState.Values());
        VisitStreams(dict[PdfName.AP], null);
        VisitStreams(_core.ResolveDict(dict[PdfName.SMask])?[PdfName.G], null);
        VisitStreams(dict[PdfName.CharProcs], _core.ResolveDict(dict[PdfName.Resources]), explicitResources: true);
        if (value is PdfStream && dict[PdfName.PatternType] is not null)
            VisitStreams(value, null);
    }

    internal TextFont Font(PdfDictionary dictionary) =>
        _fonts.TryGetValue(dictionary, out var font) ? font : _fonts[dictionary] = TextFont.Create(_core, dictionary);

    private void VisitStreams(PdfObject? obj, PdfDictionary? resources, ContentState.Values? state = null, bool explicitResources = false)
    {
        switch (_core.ResolveAny(obj))
        {
            // A stream without resources of its own shows other fonts under other resources.
            case PdfStream stream when _core.ResolveDict(stream.Dictionary[PdfName.Resources]) is var own && _visited.Add((stream, state?.Font.Dictionary, own ?? resources)):
                Visit(stream, _core.DecodeStream(stream), own ?? (explicitResources ? resources : null), own ?? resources, state ?? new ContentState.Values());
            break;
            case PdfDictionary dict when _visited.Add((dict, null, resources)):
                foreach (var value in dict.Entries.Values)
                    VisitStreams(value, resources, explicitResources: explicitResources);
            break;
        }
    }

    /// <summary>Adds the device colour spaces that a colour space is or is based on (§8.6).</summary>
    internal void AddColors(PdfObject? space)
    {
        switch (_core.ResolveAny(space))
        {
            case PdfName name when name.Value switch { "G" => PdfConstants.DeviceGray, PdfConstants.AbbreviatedRgb => PdfConstants.DeviceRgb, PdfConstants.AbbreviatedCmyk => PdfConstants.DeviceCmyk, var v => v } is var full && full.StartsWith("Device", StringComparison.Ordinal) && full != PdfConstants.DeviceN:
                _ = DeviceColors.Add(full);
            break;
            case PdfArray { Count: > 1 } parts when _core.ResolveAny(parts[0]) is PdfName { Value: PdfConstants.Indexed or "I" or PdfConstants.NamePattern }:
                AddColors(parts[1]);
            break;
            case PdfArray { Count: > 2 } parts when _core.ResolveAny(parts[0]) is PdfName { Value: PdfConstants.Separation or PdfConstants.DeviceN }:
                AddColors(parts[2]);
            break;
        }
    }

    // A default colour space of the resources stands in for the device space of the same kind.
    private void AddDevice(string space, PdfDictionary? resources)
    {
        var fallback = space switch { PdfConstants.DeviceGray => "DefaultGray", PdfConstants.DeviceRgb => "DefaultRGB", _ => "DefaultCMYK" };
        if (_core.ResolveDict(resources?[PdfName.ColorSpace])?[fallback] is null)
            _ = DeviceColors.Add(space);
    }

    private void AddImageColors(PdfObject? space, PdfDictionary? resources)
    {
        if (_core.ResolveAny(space) is PdfName { Value: PdfConstants.DeviceGray or PdfConstants.DeviceRgb or PdfConstants.DeviceCmyk } name)
            AddDevice(name.Value, resources);
        else
            AddColors(space);
    }

    private void Visit(PdfObject source, ReadOnlyMemory<byte> content, PdfDictionary? own, PdfDictionary? resources, ContentState.Values initial)
    {
        var state = new ContentState(_core, resources, initial, _fonts);
        var xObjects = _core.ResolveDict(resources?[PdfName.XObject]);
        var operators = ContentStreamParser.Parse(content);
        _inspect?.Invoke(new Content(source, operators, own, resources));
        foreach (var op in operators)
        {
            state.Apply(op);
            switch (op.Name)
            {
                case "g" or "G" or "rg" or "RG" or "k" or "K":
                    AddDevice(op.Operands.Count switch { 1 => PdfConstants.DeviceGray, 3 => PdfConstants.DeviceRgb, _ => PdfConstants.DeviceCmyk }, resources);
                break;
                case "cs" or "CS" when op.Operands is [PdfName { Value: PdfConstants.DeviceGray or PdfConstants.DeviceRgb or PdfConstants.DeviceCmyk } space]:
                    AddDevice(space.Value, resources);
                break;
                case "BI" when op.Operands is [PdfStream image, ..]:
                    AddImageColors(image.Dictionary[PdfName.ColorSpace] ?? image.Dictionary[PdfName.CS], resources);
                break;
                case "Tj" or "'" or "\"" when op.Operands is [.., PdfString text]:
                    Show(text.Bytes.Span);
                break;
                case "TJ" when op.Operands is [PdfArray parts, ..]:
                    foreach (var part in parts.Elements.OfType<PdfString>())
                        Show(part.Bytes.Span);
                break;
                case "Do" when op.Operands is [PdfName name, ..] && (xObjects?[name]) is { } entry:
                    if (entry is PdfIndirectReference reference)
                        _ = XObjects.Add(reference.ObjectNumber);
                    if (_core.ResolveStream(entry) is not { } stream)
                        break;
                    if (stream.Dictionary.IsSubtype(PdfConstants.SubtypeImage))
                        AddImageColors(stream.Dictionary[PdfName.ColorSpace], resources);
                    else if (!stream.Dictionary.IsSubtype("PS"))
                        VisitStreams(stream, resources, state.Current);
                break;
            }
        }

        return;

        void Show(ReadOnlySpan<byte> bytes)
        {
            if (state.Current.Font.Dictionary is not { } font)
                return;

            if (!Glyphs.TryGetValue(font, out var glyphs))
                Glyphs[font] = glyphs = [];
            // Without resources of its own, a Type 3 font takes those of the content that uses it (§9.6.5).
            if (font.IsSubtype(PdfConstants.FontType3) && font[PdfName.Resources] is null)
                VisitStreams(font[PdfName.CharProcs], resources);
            while (!bytes.IsEmpty)
            {
                var glyph = state.Current.Font.Next(bytes);
                _ = glyphs.Add(glyph);
                if (state.Current.RenderMode != 3)
                    _ = Painted.Add((font, glyph.Code));
                bytes = bytes[glyph.Length..];
            }
        }
    }
}
