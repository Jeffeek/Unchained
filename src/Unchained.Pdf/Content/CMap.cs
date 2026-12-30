using System.Buffers;
using System.Text;
using Unchained.Pdf.Core;
using Unchained.Pdf.Models;
using Unchained.Pdf.Parsing.Filters;

namespace Unchained.Pdf.Content;

/// <summary>Maps the bytes of a shown string to character codes and CIDs (ISO 32000-1 §9.7.5).</summary>
internal sealed class CMap
{
    private readonly Dictionary<(int Length, uint Code), int> _chars = [];
    private readonly List<(int Length, uint Low, uint High)> _codespaces = [];
    private readonly List<(int Length, uint Low, uint High, int Cid)> _ranges = [];
    private readonly Dictionary<uint, string> _texts = [];
    private bool _identity;
    private PredefinedCMaps.Table? _table;

    private CMap() { }

    internal bool Vertical { get; private set; }

    /// <summary>Reads an <c>/Encoding</c> value. Returns null for a name that is no predefined CMap.</summary>
    internal static CMap? Read(PdfObject? encoding, Func<PdfObject?, PdfObject?> resolve, int depth = 0)
    {
        switch (resolve(encoding))
        {
            case PdfName { Value: PdfConstants.EncodingIdentityH or PdfConstants.EncodingIdentityV } name:
                return new CMap { _identity = true, _codespaces = { (2, 0, 0xFFFF) }, Vertical = name.Value == PdfConstants.EncodingIdentityV };
            case PdfName name when PredefinedCMaps.Get(name.Value) is { } table:
            {
                var map = new CMap { _table = table, Vertical = table.IsVertical };
                for (var t = table; t is not null; t = t.Parent)
                    map._codespaces.AddRange(t.Codespaces);
                return map;
            }
            case PdfStream stream when depth < PdfConstants.MaxFormXObjectDepth:
            {
                var map = new CMap();
                var operators = ContentStreamParser.Parse(StreamFilters.Decode(stream));
                // The CMap that this one builds on is named in the dictionary, or by "usecmap" inside (§9.7.5.3).
                if ((stream.Dictionary["UseCMap"] ?? operators.FirstOrDefault(static o => o.Name == "usecmap")?.Operands.LastOrDefault()) is { } parent)
                {
                    if (Read(parent, resolve, depth + 1) is not { } inherited)
                        return null;

                    map = inherited;
                }

                map.Vertical = resolve(stream.Dictionary[PdfName.WMode]) is PdfInteger { Value: 1 };
                foreach (var op in operators)
                    map.Apply(op);
                return map._codespaces.Count > 0 ? map : null;
            }
            default:
                return null;
        }
    }

    /// <summary>Reads a <c>/ToUnicode</c> CMap: character code to text (§9.10.3).</summary>
    internal static IReadOnlyDictionary<uint, string> ReadToUnicode(ReadOnlyMemory<byte> data)
    {
        var map = new CMap();
        foreach (var op in ContentStreamParser.Parse(data))
            map.Apply(op);
        return map._texts;
    }

    private void Apply(ContentOperator op)
    {
        var o = op.Operands;
        switch (op.Name)
        {
            case "endcodespacerange":
                for (var i = 0; i + 1 < o.Count; i += 2)
                {
                    if (o[i] is PdfString low && o[i + 1] is PdfString high)
                        _codespaces.Add((low.Bytes.Length, ToCode(low.Bytes.Span), ToCode(high.Bytes.Span)));
                }

            break;
            case "endcidchar":
                for (var i = 0; i + 1 < o.Count; i += 2)
                {
                    if (o[i] is PdfString code && o[i + 1] is PdfInteger cid)
                        _chars[(code.Bytes.Length, ToCode(code.Bytes.Span))] = (int)cid.Value;
                }

            break;
            case "endcidrange":
                for (var i = 0; i + 2 < o.Count; i += 3)
                {
                    if (o[i] is PdfString low && o[i + 1] is PdfString high && o[i + 2] is PdfInteger cid)
                        _ranges.Add((low.Bytes.Length, ToCode(low.Bytes.Span), ToCode(high.Bytes.Span), (int)cid.Value));
                }

            break;
            case "endbfchar":
                for (var i = 0; i + 1 < o.Count; i += 2)
                {
                    if (o[i] is PdfString code)
                        AddText(ToCode(code.Bytes.Span), o[i + 1], 0);
                }

            break;
            case "endbfrange":
                for (var i = 0; i + 2 < o.Count; i += 3)
                {
                    if (o[i] is not PdfString low || o[i + 1] is not PdfString high)
                        continue;

                    var first = ToCode(low.Bytes.Span);
                    var count = Math.Min((long)ToCode(high.Bytes.Span) - first + 1, o[i + 2] is PdfArray a ? a.Count : 0x10000);
                    for (var k = 0; k < count; k++)
                        AddText(first + (uint)k, o[i + 2] is PdfArray array ? array[k] : o[i + 2], o[i + 2] is PdfArray ? 0 : k);
                }

            break;
        }
    }

    // Text that is no text, such as U+0000 or half a surrogate pair, counts as missing.
    private void AddText(uint code, PdfObject target, int offset)
    {
        if (target is PdfName name && GlyphNames.ToText(name.Value) is { } named)
            _texts[code] = named;
        if (target is not PdfString { Bytes.IsEmpty: false } value)
            return;

        // One byte is wrong, but occurs.
        var text = value.Bytes.Length == 1 ? ((char)value.Bytes.Span[0]).ToString() : Encoding.BigEndianUnicode.GetString(value.Bytes.Span);
        if (Rune.DecodeLastFromUtf16(text, out var last, out var length) != OperationStatus.Done || !Rune.TryCreate(last.Value + offset, out var moved))
            return;

        text = offset == 0 ? text : string.Concat(text.AsSpan(..^length), moved.ToString());
        if (!text.Contains('\0') && !text.Contains('\uFFFD'))
            _texts[code] = text;
    }

    /// <summary>Reads the first code of <paramref name="text" />; an undefined code gives CID 0 (§9.7.6.3).</summary>
    internal (uint Code, int Length, int Cid) Next(ReadOnlySpan<byte> text)
    {
        for (var length = 1; length <= Math.Min(4, text.Length); length++)
        {
            var code = ToCode(text[..length]);
            foreach (var (size, low, high) in _codespaces)
            {
                if (size == length && InRange(code, low, high, length))
                    return (code, length, ToCid(code, length));
            }
        }

        var skip = Math.Clamp(_codespaces.Min(static c => c.Length), 1, text.Length);
        return (ToCode(text[..skip]), skip, 0);
    }

    private int ToCid(uint code, int length)
    {
        if (_chars.TryGetValue((length, code), out var cid))
            return cid;

        // shortcut: linear search, sort the ranges when a font with thousands of them turns out slow
        for (var i = _ranges.Count - 1; i >= 0; i--)
        {
            if (_ranges[i].Length == length && code >= _ranges[i].Low && code <= _ranges[i].High)
                return _ranges[i].Cid + (int)(code - _ranges[i].Low);
        }

        return _identity ? (int)code : _table?.Find(code, length) ?? 0;
    }

    // A codespace range is a rectangle: every byte has its own limits (§9.7.6.2).
    private static bool InRange(uint code, uint low, uint high, int length)
    {
        for (var shift = 0; shift < length * 8; shift += 8)
        {
            var b = (code >> shift) & 0xFF;
            if (b < ((low >> shift) & 0xFF) || b > ((high >> shift) & 0xFF))
                return false;
        }

        return true;
    }

    private static uint ToCode(ReadOnlySpan<byte> bytes)
    {
        uint code = 0;
        foreach (var b in bytes)
            code = (code << 8) | b;
        return code;
    }
}
