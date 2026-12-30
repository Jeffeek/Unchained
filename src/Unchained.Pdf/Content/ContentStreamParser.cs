using System.Text;
using Unchained.Drawing.Primitives;
using Unchained.Drawing.Primitives.Extensions;
using Unchained.Pdf.Core;
using Unchained.Pdf.Engine.PageResources;
using Unchained.Pdf.Models;
using Unchained.Pdf.Parsing;
using Unchained.Pdf.Parsing.Filters;

namespace Unchained.Pdf.Content;

/// <summary>
///     Parses a decoded PDF content stream into a flat sequence of
///     <see cref="ContentOperator" /> records (ISO 32000-1 §7.8.2).
///     <para>
///         Inline images (<c>BI</c>…<c>ID</c>…<c>EI</c>) are decoded at parse time and
///         emitted as a <c>BI</c> operator whose first operand is a <see cref="PdfInlineImage" />.
///     </para>
/// </summary>
internal static class ContentStreamParser
{
    /// <summary>
    ///     Parses <paramref name="data" /> and returns the ordered list of content operators.
    /// </summary>
    /// <param name="data">Decoded (decompressed) content stream bytes.</param>
    public static IReadOnlyList<ContentOperator> Parse(ReadOnlyMemory<byte> data)
    {
        var lexer = new Lexer(data);
        var parser = new PdfParser(data);

        var operands = new List<PdfObject>();
        var operators = new List<ContentOperator>();

        while (!lexer.AtEnd)
        {
            var start = lexer.Position;
            try
            {
                if (!ReadNext(lexer, parser, data, operands, operators))
                    break;
            }
            catch (PdfException)
            {
                // Damage stays local: drop the operator being read and go on behind the bad token.
                operands.Clear();
                lexer.Seek(Math.Max(lexer.Position, start) + 1);
            }
        }

        return operators;
    }

    // Reads one operand or operator; false at the end of the data.
    private static bool ReadNext(
        Lexer lexer,
        PdfParser parser,
        ReadOnlyMemory<byte> data,
        List<PdfObject> operands,
        ICollection<ContentOperator> operators
    )
    {
        var peek = lexer.Peek();

        switch (peek.Kind)
        {
            case PdfTokenKind.EndOfFile:
                return false;

            // ── Operand types ──────────────────────────────────────────
            case PdfTokenKind.Integer:
            case PdfTokenKind.Real:
            case PdfTokenKind.LiteralString:
            case PdfTokenKind.HexString:
            case PdfTokenKind.BooleanTrue:
            case PdfTokenKind.BooleanFalse:
            case PdfTokenKind.Null:
            case PdfTokenKind.ArrayBegin:
            case PdfTokenKind.DictionaryBegin:
            {
                operands.Add(parser.ReadValue(lexer));
                break;
            }

            case PdfTokenKind.Name:
            {
                var raw = peek.Raw.Span;
                if (raw.Length > 0 && raw[0] == (byte)'/')
                    operands.Add(parser.ReadValue(lexer));
                else
                {
                    _ = lexer.ReadNext();
                    var opName = Encoding.Latin1.GetString(raw);

                    if (opName == PdfName.ID.Value)
                    {
                        // The operands accumulated since `BI` are the image dict key-value
                        // pairs (§8.9.7).  Decode the image and emit a BI operator.
                        var start = lexer.Position;
                        var inlineImage = DecodeInlineImage(operands, lexer, data);
                        var source = InlineImageSource(operands, data[start..lexer.Position]);
                        operators.Add(new ContentOperator("BI", inlineImage is null ? [source] : [inlineImage, source]));
                        operands.Clear();
                        break;
                    }

                    operators.Add(new ContentOperator(opName, operands.ToArray()));
                    operands.Clear();
                }

                break;
            }

            case PdfTokenKind.DictionaryEnd:
            case PdfTokenKind.ArrayEnd:
            case PdfTokenKind.Stream:
            case PdfTokenKind.EndStream:
            case PdfTokenKind.Obj:
            case PdfTokenKind.EndObj:
            case PdfTokenKind.IndirectRef:
            case PdfTokenKind.Xref:
            case PdfTokenKind.Trailer:
            case PdfTokenKind.StartXref:
            case PdfTokenKind.Comment:
            default:
            {
                _ = lexer.ReadNext();
                break;
            }
        }

        return true;
    }

    // ── Inline image decoding ─────────────────────────────────────────────────

    // The image as a stream with full key names (§8.9.7, Table 93), so that it can be rewritten.
    private static PdfStream InlineImageSource(IReadOnlyList<PdfObject> operands, ReadOnlyMemory<byte> data)
    {
        var entries = new Dictionary<string, PdfObject>();
        for (var i = 0; i + 1 < operands.Count; i += 2)
        {
            if (operands[i] is PdfName key)
                entries[InlineKey(key.Value)] = operands[i + 1];
        }

        if (entries.TryGetValue(PdfName.ColorSpace.Value, out var space))
        {
            entries[PdfName.ColorSpace.Value] = space is PdfArray { Count: > 1 } a
                ? new PdfArray([InlineColorSpace(a[0]), InlineColorSpace(a[1]), .. a.Elements.Skip(2)])
                : InlineColorSpace(space);
        }

        // One white-space byte follows ID; the last two bytes are EI.
        var end = data.Span.EndsWith("EI"u8) ? data.Length - 2 : data.Length;
        var first = end > 0 && data.Span[0].IsWhitespace() ? 1 : 0;
        return new PdfStream(new PdfDictionary(entries), data[first..Math.Max(first, end)]);
    }

    private static string InlineKey(string key) => key switch
    {
        "BPC" => PdfName.BitsPerComponent.Value,
        "CS" => PdfName.ColorSpace.Value,
        "D" => PdfName.Decode.Value,
        "DP" => PdfName.DecodeParms.Value,
        "F" => PdfName.Filter.Value,
        "H" => PdfName.Height.Value,
        "IM" => "ImageMask",
        "I" => "Interpolate",
        "W" => PdfName.Width.Value,
        _ => key
    };

    private static PdfObject InlineColorSpace(PdfObject space) => (space as PdfName)?.Value switch
    {
        "G" => PdfName.Get(PdfConstants.DeviceGray),
        PdfConstants.AbbreviatedRgb => PdfName.Get(PdfConstants.DeviceRgb),
        PdfConstants.AbbreviatedCmyk => PdfName.Get(PdfConstants.DeviceCmyk),
        "I" => PdfName.Get(PdfConstants.Indexed),
        _ => space
    };

    // Decodes a BI…ID…EI block. The `operands` list contains the alternating
    // name/value pairs from the image parameter dictionary.
    // Returns a PdfInlineImage (RGB, 3 bytes/pixel) or null on failure.
    private static PdfInlineImage? DecodeInlineImage(
        IReadOnlyList<PdfObject> operands,
        Lexer lexer,
        ReadOnlyMemory<byte> source
    )
    {
        try
        {
            // ── Parse image parameters ────────────────────────────────────
            // Operands arrive as flat alternating pairs: /Key Value /Key Value …
            // Inline image dict uses abbreviated names (§8.9.7, Table 92).
            var dict = new Dictionary<string, PdfObject>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i + 1 < operands.Count; i += 2)
            {
                if (operands[i] is PdfName key)
                    dict[key.Value] = operands[i + 1];
            }

            var w = GetInt(dict, "W", PdfName.Width.Value, 0);
            var h = GetInt(dict, "H", PdfName.Height.Value, 0);
            var bpc = GetInt(dict, "BPC", PdfName.BitsPerComponent.Value, 8);
            var cs = GetName(dict, "CS", PdfName.ColorSpace.Value);
            var filters = GetFilters(dict);

            if (w <= 0 || h <= 0)
                return null;

            // For unfiltered inline images the data length is deterministic, so read
            // exactly that many bytes. Scanning for "EI" alone is unsafe: raw binary image
            // ReSharper disable once GrammarMistakeInComment
            // data can contain a whitespace+E+I byte sequence by coincidence, truncating
            // the image. With a filter the encoded length is unknown, so fall back to the
            // EI scan (encoded data normally ends with an unambiguous marker before EI).
            var components = ComponentsForColorSpace(cs);
            var expectedLen = filters.Count == 0 && components > 0
                ? (((long)w * components * bpc) + 7) / 8 * h // every row starts at a whole byte
                : 0;

            var rawBytes = ExtractInlineImageBytes(lexer, source, expectedLen);
            if (rawBytes.Length == 0)
                return null;

            // ── Apply filters in sequence ─────────────────────────────────
            var decoded = ApplyInlineFilters(filters, rawBytes);

            // ── Convert to RGB ────────────────────────────────────────────
            var rgb = ConvertToRgb(decoded, w, h, cs, bpc);
            return rgb is null
                ? null
                :
                // Inline images fill the unit square [0,0]→[1,1] in the current CTM,
                // exactly like Do XObjects. The cm matrix placed before BI maps the
                // unit square to the desired position and size; pixel dimensions here
                // would cause wrong placement when a cm transform is present.
                new PdfInlineImage(w, h, rgb, 1, 1);
        }
        catch
        {
            // Advance past EI so the stream remains in sync even on error.
            SkipToEi(lexer, source);
            return null;
        }
    }

    private static int GetInt(
        IReadOnlyDictionary<string, PdfObject> dict,
        string abbr,
        string full,
        int fallback
    )
    {
        var obj = dict.GetValueOrDefault(abbr) ?? dict.GetValueOrDefault(full);
        return (int)obj.ReadIntOrReal(fallback);
    }

    private static string? GetName(
        IReadOnlyDictionary<string, PdfObject> dict,
        string abbr,
        string full
    )
    {
        var obj = dict.GetValueOrDefault(abbr) ?? dict.GetValueOrDefault(full);
        return obj is PdfName n ? n.Value : null;
    }

    // Maps an inline-image colour space (abbreviated or full name) to its component count.
    // Returns 0 for unknown/indexed spaces where the unfiltered length can't be derived.
    private static int ComponentsForColorSpace(string? cs) => cs switch
    {
        "G" or PdfConstants.DeviceGray or PdfConstants.CalGray => 1,
        PdfConstants.AbbreviatedRgb or PdfConstants.DeviceRgb or PdfConstants.CalRgb => 3,
        PdfConstants.AbbreviatedCmyk or PdfConstants.DeviceCmyk => 4,
        _ => 0
    };

    // Read raw bytes for an inline image. When expectedLen > 0 (unfiltered data of known
    // size) read exactly that many bytes, then skip the trailing whitespace and EI. This
    // avoids truncating binary data that coincidentally contains a whitespace+E+I sequence.
    // Otherwise (filtered data of unknown length) scan for a whitespace-delimited EI.
    private static byte[] ExtractInlineImageBytes(Lexer lexer, ReadOnlyMemory<byte> source, long expectedLen = 0)
    {
        var span = source.Span;
        var pos = lexer.Position;

        // Skip exactly one byte of whitespace that immediately follows the ID keyword.
        if (pos < span.Length && span[pos].IsWhitespace())
            pos++;

        var dataStart = pos;

        if (expectedLen > 0 && dataStart + expectedLen <= span.Length)
        {
            var end = dataStart + (int)expectedLen;
            var data = span[dataStart..end].ToArray();
            // Advance past optional whitespace + EI so the stream stays in sync.
            var p = end;
            while (p < span.Length && span[p].IsWhitespace())
                p++;
            if (p + 1 < span.Length && span[p] == (byte)'E' && span[p + 1] == (byte)'I')
                p += 2;
            lexer.Seek(p);
            return data;
        }

        while (pos < span.Length - 2)
        {
            if (span[pos].IsWhitespace() &&
                span[pos + 1] == (byte)'E' &&
                span[pos + 2] == (byte)'I')
            {
                var data = span[dataStart..pos].ToArray();
                lexer.Seek(pos + 3); // advance past EI
                return data;
            }

            pos++;
        }

        lexer.Seek(span.Length);
        return [];
    }

    private static void SkipToEi(Lexer lexer, ReadOnlyMemory<byte> source)
    {
        var span = source.Span;
        var pos = lexer.Position;
        while (pos < span.Length - 2)
        {
            if (span[pos].IsWhitespace() &&
                span[pos + 1] == (byte)'E' &&
                span[pos + 2] == (byte)'I')
            {
                lexer.Seek(pos + 3);
                return;
            }

            pos++;
        }

        lexer.Seek(span.Length);
    }

    // Apply the inline image filter.  Abbreviated filter names per Table 92.
    // Reads the inline-image /F (Filter) entry, which may be a single name or an array of
    // names applied in sequence (§8.9.7). Returns an empty list when no filter is present.
    private static List<string> GetFilters(IReadOnlyDictionary<string, PdfObject> dict)
    {
        var obj = dict.GetValueOrDefault(PdfName.F.Value) ?? dict.GetValueOrDefault(PdfName.Filter.Value);
        var result = new List<string>();
        switch (obj)
        {
            case PdfName n:
                result.Add(n.Value);
            break;
            case PdfArray arr:
            {
                result.AddRange(arr.Elements.OfType<PdfName>().Select(static en => en.Value));

                break;
            }
        }

        return result;
    }

    // Applies a sequence of inline-image filters in order.
    private static ReadOnlyMemory<byte> ApplyInlineFilters(IEnumerable<string> filters, byte[] raw) =>
        filters.Aggregate<string?, ReadOnlyMemory<byte>>(raw, static (current, f) => ApplyInlineFilter(f, current.ToArray()));

    private static ReadOnlyMemory<byte> ApplyInlineFilter(string? filterName, byte[] raw)
    {
        var expanded = filterName switch
        {
            "AHx" or PdfConstants.FilterAsciiHex => PdfConstants.FilterAsciiHex,
            "A85" or PdfConstants.FilterAscii85 => PdfConstants.FilterAscii85,
            "Fl" or PdfConstants.FilterFlate => PdfConstants.FilterFlate,
            PdfConstants.FilterLzwShort or PdfConstants.FilterLzw => PdfConstants.FilterLzw,
            "RL" or PdfConstants.FilterRunLength => PdfConstants.FilterRunLength,
            PdfConstants.FilterCcittFaxShort or PdfConstants.FilterCcittFax => PdfConstants.FilterCcittFax,
            PdfConstants.FilterDctShort or PdfConstants.FilterDct => PdfConstants.FilterDct,
            null or "" => null,
            _ => filterName
        };

        if (expanded is null)
            return raw;

        // Build a minimal PdfStream wrapping the raw bytes so we can reuse StreamFilters.
        try
        {
            var dict = new PdfDictionary(
                new Dictionary<string, PdfObject>
                {
                    [PdfName.Filter.Value] = PdfName.Get(expanded)
                }
            );
            var stream = new PdfStream(dict, raw);
            return StreamFilters.Decode(stream);
        }
        catch
        {
            return raw; // return unfiltered on failure
        }
    }

    // Convert decoded bytes to packed RGB (3 bytes/pixel).
    private static byte[]? ConvertToRgb(
        ReadOnlyMemory<byte> data,
        int w,
        int h,
        string? cs,
        int bpc
    )
    {
        var pixelCount = w * h;

        switch (cs)
        {
            case null or PdfConstants.DeviceRgb or PdfConstants.AbbreviatedRgb when bpc == 8 && data.Length == pixelCount * 3:
                return data.ToArray();
            case null or PdfConstants.DeviceGray or "G" when bpc == 8 && data.Length == pixelCount:
            {
                var src = data.Span;
                var rgb = new byte[pixelCount * 3];
                for (int i = 0, j = 0; i < pixelCount; i++, j += 3)
                    rgb[j] = rgb[j + 1] = rgb[j + 2] = src[i];
                return rgb;
            }
            case PdfConstants.DeviceCmyk or PdfConstants.AbbreviatedCmyk when bpc == 8 && data.Length == pixelCount * 4:
            {
                var src = data.Span;
                var rgb = new byte[pixelCount * 3];
                for (int i = 0, j = 0; i < pixelCount; i++, j += 3)
                {
                    var c = src[i * 4] / 255.0;
                    var m = src[(i * 4) + 1] / 255.0;
                    var y = src[(i * 4) + 2] / 255.0;
                    var k = src[(i * 4) + 3] / 255.0;
                    var (cr, cg, cb) = ColorMath.CmykToRgb(c, m, y, k);
                    rgb[j] = (byte)Math.Clamp(cr * 255, 0, 255);
                    rgb[j + 1] = (byte)Math.Clamp(cg * 255, 0, 255);
                    rgb[j + 2] = (byte)Math.Clamp(cb * 255, 0, 255);
                }

                return rgb;
            }
            // DeviceGray 1 bpc — bit-packed rows.
            // With the default /Decode of DeviceGray, [0 1], a 0 is black and a 1 is white (§8.9.5.2, Table 90).
            case null or PdfConstants.DeviceGray or "G" when bpc == 1:
            {
                var src = data.Span;
                var rgb = new byte[pixelCount * 3];
                var rowBytes = (w + 7) / 8;
                for (var row = 0; row < h; row++)
                {
                    for (var col = 0; col < w; col++)
                    {
                        var byteIdx = (row * rowBytes) + (col >> 3);
                        if (byteIdx >= src.Length)
                            break;

                        var bit = src[byteIdx].BitMsbFirst(col);
                        var v = (byte)(bit == 0 ? 0 : 255);
                        var j = ((row * w) + col) * 3;
                        rgb[j] = rgb[j + 1] = rgb[j + 2] = v;
                    }
                }

                return rgb;
            }
            default:
                return null; // unsupported format
        }
    }
}
