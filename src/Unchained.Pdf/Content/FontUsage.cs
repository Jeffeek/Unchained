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
    private readonly HashSet<(PdfObject Stream, PdfDictionary? Font)> _visited = [];

    private FontUsage(PdfDocumentCore core) => _core = core;

    /// <summary>The device colour spaces that operators and inline images select.</summary>
    internal HashSet<string> DeviceColors { get; } = [];

    /// <summary>Object numbers of the XObjects that are drawn.</summary>
    internal HashSet<int> XObjects { get; } = [];

    /// <summary>The characters that are shown with each font dictionary.</summary>
    internal Dictionary<PdfDictionary, HashSet<TextFont.Glyph>> Glyphs { get; } = new(ReferenceEqualityComparer.Instance);

    internal static FontUsage Collect(PdfDocumentCore core)
    {
        var usage = new FontUsage(core);
        foreach (var o in core.CollectObjects())
        {
            var dict = core.ResolveDictOrStreamDict(o.Value);
            if (dict is null)
                continue;

            if (dict.IsPage() && dict[PdfName.Contents] is { } contents)
                usage.Visit(PageContentReader.DecodeContents(core, contents), core.GetInherited(dict, PdfName.Resources) as PdfDictionary, new ContentState.Values());
            usage.VisitStreams(dict[PdfName.AP], null);
            usage.VisitStreams(core.ResolveDict(dict[PdfName.SMask])?[PdfName.G], null);
            usage.VisitStreams(dict[PdfName.CharProcs], core.ResolveDict(dict[PdfName.Resources]));
            if (o.Value is PdfStream && dict[PdfName.PatternType] is not null)
                usage.VisitStreams(o.Value, null);
        }

        return usage;
    }

    internal TextFont Font(PdfDictionary dictionary) =>
        _fonts.TryGetValue(dictionary, out var font) ? font : _fonts[dictionary] = TextFont.Create(_core, dictionary);

    private void VisitStreams(PdfObject? obj, PdfDictionary? resources, ContentState.Values? state = null)
    {
        switch (_core.ResolveAny(obj))
        {
            case PdfStream stream when _visited.Add((stream, state?.Font.Dictionary)):
                Visit(_core.DecodeStream(stream), _core.ResolveDict(stream.Dictionary[PdfName.Resources]) ?? resources, state ?? new ContentState.Values());
            break;
            case PdfDictionary dict when _visited.Add((dict, null)):
                foreach (var value in dict.Entries.Values)
                    VisitStreams(value, resources);
            break;
        }
    }

    /// <summary>Adds the device colour spaces that a colour space is or is based on (§8.6).</summary>
    internal void AddColors(PdfObject? space)
    {
        switch (_core.ResolveAny(space))
        {
            case PdfName name when name.Value switch { "G" => PdfConstants.DeviceGray, "RGB" => PdfConstants.DeviceRgb, "CMYK" => PdfConstants.DeviceCmyk, var v => v } is var full && full.StartsWith("Device", StringComparison.Ordinal) && full != "DeviceN":
                _ = DeviceColors.Add(full);
            break;
            case PdfArray { Count: > 1 } parts when _core.ResolveAny(parts[0]) is PdfName { Value: "Indexed" or "I" or "Pattern" }:
                AddColors(parts[1]);
            break;
            case PdfArray { Count: > 2 } parts when _core.ResolveAny(parts[0]) is PdfName { Value: "Separation" or "DeviceN" }:
                AddColors(parts[2]);
            break;
        }
    }

    private void Visit(ReadOnlyMemory<byte> content, PdfDictionary? resources, ContentState.Values initial)
    {
        var state = new ContentState(_core, resources, initial, _fonts);
        var xObjects = _core.ResolveDict(resources?[PdfName.XObject]);
        foreach (var op in ContentStreamParser.Parse(content))
        {
            state.Apply(op);
            switch (op.Name)
            {
                case "g" or "G" or "rg" or "RG" or "k" or "K":
                    _ = DeviceColors.Add(op.Operands.Count switch { 1 => PdfConstants.DeviceGray, 3 => PdfConstants.DeviceRgb, _ => PdfConstants.DeviceCmyk });
                break;
                case "cs" or "CS" when op.Operands is [PdfName { Value: PdfConstants.DeviceGray or PdfConstants.DeviceRgb or PdfConstants.DeviceCmyk } space]:
                    _ = DeviceColors.Add(space.Value);
                break;
                case "BI" when op.Operands is [PdfStream image, ..]:
                    AddColors(image.Dictionary[PdfName.ColorSpace] ?? image.Dictionary["CS"]);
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
                    if (_core.ResolveStream(entry) is { } stream && !stream.Dictionary.IsSubtype("Image"))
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
            while (!bytes.IsEmpty)
            {
                var glyph = state.Current.Font.Next(bytes);
                _ = glyphs.Add(glyph);
                bytes = bytes[glyph.Length..];
            }
        }
    }
}
