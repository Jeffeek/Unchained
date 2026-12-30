using System.Buffers.Binary;
using Unchained.Drawing.Decoders;
using Unchained.Pdf.Core;

namespace Unchained.Pdf.Parsing.Filters;

/// <summary>
///     Applies the filter chain declared in a stream's /Filter entry
///     (ISO 32000-1 §7.4) to produce the decoded stream data.
///     <para>
///         /Filter may be a single name (<c>/FlateDecode</c>) or an array of names applied
///         left-to-right. /DecodeParms may be a single dictionary or an array parallel to the
///         filter array; each element is passed to its corresponding filter.
///     </para>
/// </summary>
internal static class StreamFilters
{
    /// <summary>
    ///     Returns the decoded bytes for <paramref name="stream" />.
    ///     If the stream has no /Filter entry the raw data is returned unchanged.
    /// </summary>
    /// <exception cref="PdfException">Thrown when a filter name is unknown or decoding fails.</exception>
    /// <exception cref="NotSupportedException">
    ///     Thrown for JBIG2/JPX images with unsupported color spaces.
    /// </exception>
    public static ReadOnlyMemory<byte> Decode(PdfStream stream)
    {
        var filter = stream.Dictionary[PdfName.Filter];
        if (filter is null)
            return stream.Data;

        IReadOnlyList<PdfName> names = filter switch
        {
            PdfName name => [name],
            PdfArray array => array.Elements.OfType<PdfName>().ToArray(),
            _ => throw new PdfException($"Invalid /Filter value: expected name or array, got {filter.GetType().Name}.")
        };

        // /DecodeParms: single dict (for single filter) or array parallel to /Filter.
        var dpObj = stream.Dictionary[PdfName.DecodeParms];
        IReadOnlyList<PdfDictionary?> parms = dpObj switch
        {
            PdfDictionary d => [d],
            PdfArray arr => arr.Elements
                .Select(static e => e as PdfDictionary ?? null)
                .ToArray(),
            _ => []
        };

        var data = stream.Data;
        for (var i = 0; i < names.Count; i++)
        {
            var p = i < parms.Count ? parms[i] : null;
            try
            {
                data = ApplyFilter(names[i].Value, data, p);
            }
            catch (Exception ex) when (ex is not (PdfException or NotSupportedException or NotImplementedException))
            {
                throw new PdfException($"Filter /{names[i].Value} failed: {ex.Message}", ex);
            }
        }

        return data;
    }

    private static ReadOnlyMemory<byte> ApplyFilter(string name, ReadOnlyMemory<byte> data, PdfDictionary? parms) =>
        name switch
        {
            PdfConstants.FilterFlate or "Fl" => ReversePredictor(FlateDecoder.Decode(data), parms),
            PdfConstants.FilterAsciiHex or "AHx" => AsciiHexDecoder.Decode(data),
            PdfConstants.FilterAscii85 or "A85" => Ascii85Decoder.Decode(data),
            PdfConstants.FilterRunLength or "RL" => RunLengthDecoder.Decode(data),
            PdfConstants.FilterLzw or PdfConstants.FilterLzwShort => ReversePredictor(
                LzwDecoder.Decode(
                    data,
                    (int)(parms?.Get<PdfInteger>("EarlyChange")?.Value ?? 1L)
                ),
                parms
            ),
            PdfConstants.FilterCcittFax or PdfConstants.FilterCcittFaxShort => CcittFaxDecoder.Decode(
                data,
                (int)(parms?.Get<PdfInteger>(PdfName.K.Value)?.Value ?? 0L),
                (int)(parms?.Get<PdfInteger>("Columns")?.Value ?? 1728L),
                (int)(parms?.Get<PdfInteger>("Rows")?.Value ?? 0L),
                parms?.Get<PdfBoolean>("BlackIs1")?.Value ?? false,
                parms?.Get<PdfBoolean>("EndOfBlock")?.Value ?? true,
                parms?.Get<PdfBoolean>("EncodedByteAlign")?.Value ?? false
            ),
            PdfConstants.FilterJbig2 => Jbig2Decoder.Decode(
                data,
                parms?[PdfName.JBIG2Globals] is PdfStream gs
                    ? Decode(gs)
                    : (ReadOnlyMemory<byte>?)null
            ),
            PdfConstants.FilterDct or PdfConstants.FilterDctShort => DctDecoder.Decode(data, (int?)parms?.Get<PdfInteger>("ColorTransform")?.Value),
            PdfConstants.FilterJpx => JpxDecoder.Decode(data),
            PdfConstants.FilterCrypt => data, // identity pass-through
            _ => throw new PdfException($"Unknown stream filter: /{name}.")
        };

    // §7.4.4.4 — undoes the prediction applied before Flate or LZW compression.
    private static ReadOnlyMemory<byte> ReversePredictor(ReadOnlyMemory<byte> data, PdfDictionary? parms)
    {
        var predictor = parms?.Get<PdfInteger>("Predictor")?.Value ?? 1;
        if (predictor == 1 || data.IsEmpty)
            return data;

        var columns = parms!.Get<PdfInteger>("Columns")?.Value ?? 1;
        var colors = parms.Get<PdfInteger>("Colors")?.Value ?? 1;
        var bits = parms.Get<PdfInteger>(PdfName.BitsPerComponent)?.Value ?? 8;
        if (predictor is not (2 or (>= 10 and <= 15)) || columns is < 1 or > int.MaxValue || colors is < 1 or > 32 || bits is not (1 or 2 or 4 or 8 or 16) ||
            ((columns * colors * bits) + 7) / 8 is var stride && stride > Array.MaxLength - 1)
            throw new PdfException($"Invalid predictor parameters: /Predictor {predictor} /Columns {columns} /Colors {colors} /BitsPerComponent {bits}.");

        return predictor == 2
            ? ReverseTiffPredictor(data.ToArray(), (int)columns, (int)colors, (int)bits, (int)stride)
            : PngDecoder.Unfilter(data.Span, Math.Max(1, (int)(colors * bits / 8)), (int)stride);
    }

    private static byte[] ReverseTiffPredictor(byte[] data, int columns, int colors, int bits, int stride)
    {
        for (var row = 0; row < data.Length; row += stride)
        {
            var line = data.AsSpan(row, Math.Min(stride, data.Length - row));
            switch (bits)
            {
                case 8:
                    for (var i = colors; i < line.Length; i++)
                        line[i] += line[i - colors];
                break;
                case 16:
                    for (var i = colors * 2; i + 1 < line.Length; i += 2)
                        BinaryPrimitives.WriteUInt16BigEndian(line[i..], (ushort)(BinaryPrimitives.ReadUInt16BigEndian(line[i..]) + BinaryPrimitives.ReadUInt16BigEndian(line[(i - (colors * 2))..])));
                break;
                default:
                {
                    var mask = (1 << bits) - 1;
                    for (var i = colors; i < columns * colors && i * bits / 8 < line.Length; i++)
                    {
                        var shift = 8 - bits - (i * bits % 8);
                        var left = (line[(i - colors) * bits / 8] >> (8 - bits - ((i - colors) * bits % 8))) & mask;
                        ref var cell = ref line[i * bits / 8];
                        var sum = ((cell >> shift) + left) & mask;
                        cell = (byte)((cell & ~(mask << shift)) | (sum << shift));
                    }

                    break;
                }
            }
        }

        return data;
    }
}
