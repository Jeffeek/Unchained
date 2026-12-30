using System.Buffers.Binary;
using System.Text;
using Unchained.Pdf.Core;
using Unchained.Pdf.Document;
using Unchained.Pdf.Engine;
using Unchained.Pdf.Engine.PageResources;

namespace Unchained.Pdf.Content;

/// <summary>
///     Splits a shown string into glyphs and gives their metrics, in units of the font size
///     (ISO 32000-1 §9.2.4, §9.7.4.3).
/// </summary>
internal sealed class TextFont
{
    private const double DefaultAscent = 0.75;
    private const double DefaultDescent = -0.25;

    private static readonly Encoding WinAnsi = CodePagesEncodingProvider.Instance.GetEncoding(1252)!;

    private Dictionary<string, byte[]>? _codes;
    private readonly string?[]? _cidTexts;
    private readonly CMap? _cmap;
    private readonly IReadOnlyDictionary<int, double>? _cidWidths;
    private readonly double _defaultWidth;
    private readonly int _firstChar;
    private readonly double _scale = 0.001;
    private readonly IReadOnlyDictionary<uint, string>? _toUnicode;
    private readonly UnicodeCodes _unicodeCodes;
    private readonly double[]? _widths;
    private readonly Dictionary<int, (double Advance, double X, double Y)> _verticals = [];
    private readonly (double Advance, double Y) _defaultVertical = (-1000, 880); // §9.7.4.3, Table 117

    private TextFont(PdfDocumentCore core, PdfDictionary? font)
    {
        Dictionary = font;
        BaseFont = font?.GetName(PdfName.BaseFont.Value) ?? string.Empty;
        var toUnicode = core.ResolveAny(font?[PdfName.ToUnicode]);
        if (toUnicode is PdfStream stream)
            _toUnicode = ReadToUnicode(core, stream);
        var descriptorHolder = font;
        if (font.IsSubtype(PdfConstants.FontType0))
        {
            var cidFont = core.ResolveDict(core.ResolveAny(font![PdfName.DescendantFonts]) is PdfArray { Count: > 0 } a ? a[0] : font[PdfName.DescendantFonts]);
            descriptorHolder = cidFont;
            _cmap = CMap.Read(font[PdfName.Encoding], core.ResolveAny);
            // The codes of the predefined Unicode CMaps are text already (§9.7.5.2, Table 118). A name is
            // not allowed as /ToUnicode, but common, and means the same.
            var encoding = (core.ResolveAny(font[PdfName.Encoding]) as PdfName)?.Value ?? string.Empty;
            _unicodeCodes = encoding.StartsWith("Uni", StringComparison.Ordinal) && encoding.Contains("UTF16") ? UnicodeCodes.Utf16
                : (encoding.StartsWith("Uni", StringComparison.Ordinal) && encoding.Contains("UCS2")) || toUnicode is PdfName { Value: PdfConstants.EncodingIdentityH or PdfConstants.EncodingIdentityV } ? UnicodeCodes.Ucs2
                : UnicodeCodes.None;
            // The CIDs of these collections have a known meaning (§9.10.2).
            var system = core.ResolveDict(cidFont?[PdfName.CIDSystemInfo]);
            if (system is not null && core.ResolveAny(system[PdfName.Registry]) is PdfString registry && registry.ToText() == "Adobe" && core.ResolveAny(system[PdfName.Ordering]) is PdfString ordering)
                _cidTexts = PredefinedCMaps.GetTexts(ordering.ToText());
            _defaultWidth = core.ResolveAny(cidFont?[PdfName.DW]).ReadIntOrReal(1000);
            _cidWidths = PageFontResolver.ParseCidWidths(core, cidFont?["W"]);
            if (core.ResolveAny(cidFont?["DW2"]).ReadDoubleArray() is { Length: >= 2 } vertical)
                _defaultVertical = (vertical[1], vertical[0]);
            ReadVerticals(core, core.ResolveAny(cidFont?["W2"]) as PdfArray);
            IsKnown = _cmap is not null;
        }
        else
        {
            SimpleEncoding = SimpleEncoding.Read(core, font);
            _widths = (core.ResolveAny(font?[PdfName.Widths]) as PdfArray)?.Elements.Select(e => core.ResolveAny(e).ReadIntOrReal()).ToArray();
            _firstChar = core.ResolveAny(font?[PdfName.FirstChar]).ReadInt();
            if (_widths is null)
            {
                _firstChar = 0;
                _widths = StandardWidths(BaseFont, SimpleEncoding);
            }
        }

        var descriptor = core.ResolveDict(descriptorHolder?[PdfName.FontDescriptor]);
        if (_cmap is null && _cidWidths is null)
            _defaultWidth = core.ResolveAny(descriptor?["MissingWidth"]).ReadIntOrReal();

        if (font.IsSubtype(PdfConstants.FontType3))
        {
            var matrix = core.ResolveAny(font![PdfName.FontMatrix]).ReadDoubleArray() is { Length: >= 6 } m ? m : FontConstants.Type3DefaultMatrix();
            _scale = matrix[0];
            if (core.ResolveAny(font[PdfName.FontBBox]).ReadDoubleArray() is { Length: >= 4 } box && box[3] > box[1])
                (Descent, Ascent) = (box[1] * matrix[3], box[3] * matrix[3]);
        }
        else
        {
            // Many producers write 0 or the wrong sign here.
            var ascent = core.ResolveAny(descriptor?[PdfName.Ascent]).ReadIntOrReal() / 1000;
            var descent = -Math.Abs(core.ResolveAny(descriptor?[PdfName.Descent]).ReadIntOrReal()) / 1000;
            if (ascent is > 0.3 and < 2)
                Ascent = ascent;
            if (descent is < 0 and > -1)
                Descent = descent;
        }
    }

    internal string BaseFont { get; }
    internal PdfDictionary? Dictionary { get; }

    /// <summary>The encoding of a font with one byte per character; null for a composite font.</summary>
    internal SimpleEncoding? SimpleEncoding { get; }

    internal double Ascent { get; } = DefaultAscent;
    internal double Descent { get; } = DefaultDescent;
    internal bool Vertical => _cmap?.Vertical == true;

    /// <summary>False when the codes of a string, and so its width, cannot be determined.</summary>
    internal bool IsKnown { get; } = true;

    internal static TextFont Create(PdfDocumentCore core, PdfDictionary? font) => new(core, font);

    /// <summary>Reads the first glyph of <paramref name="text" />, which must not be empty.</summary>
    internal Glyph Next(ReadOnlySpan<byte> text)
    {
        if (_cmap is not null)
        {
            var (code, length, cid) = _cmap.Next(text);
            var width = _cidWidths!.GetValueOrDefault(cid, _defaultWidth) / 1000;
            if (!Vertical)
                // ReSharper disable once BadListLineBreaks
                return new Glyph(code, length, width, 0, 0, width, cid);

            var (advance, x, y) = _verticals.GetValueOrDefault(cid, (_defaultVertical.Advance, width * 500, _defaultVertical.Y));
            // ReSharper disable once BadListLineBreaks
            return new Glyph(code, length, advance / 1000, -x / 1000, -y / 1000, width, cid);
        }

        if (SimpleEncoding is null)
        {
            // An unknown CMap. shortcut: assumes two bytes; the other predefined CMaps need their tables
            var size = _unicodeCodes == UnicodeCodes.Utf16 && text.Length >= 4 && (text[0] & 0xFC) == 0xD8 ? 4 : Math.Min(2, text.Length);
            var unit = 0u;
            foreach (var b in text[..size])
                unit = (unit << 8) | b;
            // ReSharper disable once BadListLineBreaks
            return new Glyph(unit, size, _defaultWidth / 1000, 0, 0, _defaultWidth / 1000);
        }

        var index = text[0] - _firstChar;
        var w = index >= 0 && index < _widths!.Length ? _widths[index] : _defaultWidth;
        // ReSharper disable once BadListLineBreaks
        return new Glyph(text[0], 1, w * _scale, 0, 0, w * _scale);
    }

    /// <summary>The codes of <paramref name="text" />, or null if the font has no code for one of its characters.</summary>
    internal byte[]? Encode(string text)
    {
        if (SimpleEncoding is not null)
            return SimpleEncoding.Encode(text, out _);

        _codes ??= ReadCodes();
        var result = new List<byte>(text.Length * 2);
        foreach (var rune in text.EnumerateRunes())
        {
            if (!_codes.TryGetValue(Rune.IsControl(rune) ? " " : rune.ToString(), out var code))
                return null;
            result.AddRange(code);
        }

        return [.. result];
    }

    private Dictionary<string, byte[]> ReadCodes()
    {
        var result = new Dictionary<string, byte[]>();
        // shortcut: codes with one or two bytes unless /ToUnicode lists longer ones, extend when a form font needs more
        var bytes = new byte[4];
        foreach (var code in _toUnicode?.Keys ?? Enumerable.Range(0, 0x10000).Select(static c => (uint)c))
        {
            BinaryPrimitives.WriteUInt32BigEndian(bytes, code);
            for (var length = code > 0xFFFF ? 4 : code > 0xFF ? 2 : 1; length <= 4; length++)
            {
                var glyph = Next(bytes.AsSpan(4 - length));
                if (glyph.Length != length || glyph.Code != code)
                    continue;

                if (ToText(glyph) is { } text and not "\uFFFD")
                    _ = result.TryAdd(text, bytes[(4 - length)..]);
                break;
            }
        }

        return result;
    }

    /// <summary>The widths and vertical metrics of single CIDs, in thousandths of the font size.</summary>
    internal IReadOnlyDictionary<int, double>? CidWidths => _cidWidths;

    internal IReadOnlyDictionary<int, (double Advance, double X, double Y)> Verticals => _verticals;

    /// <summary>The text that /ToUnicode gives a glyph.</summary>
    internal string? MappedText(Glyph glyph) => _toUnicode?.GetValueOrDefault(glyph.Code);

    /// <summary>
    ///     The text of a glyph (§9.10.2), or null for a glyph without any. U+FFFD marks a code
    ///     that the file does not explain.
    /// </summary>
    internal string? ToText(Glyph glyph)
    {
        if (_toUnicode?.TryGetValue(glyph.Code, out var text) == true)
            return text;
        if (SimpleEncoding is not null)
            return SimpleEncoding.Text((int)glyph.Code);

        return _unicodeCodes switch
        {
            UnicodeCodes.None => glyph.Cid > 0 && glyph.Cid < _cidTexts?.Length ? _cidTexts[glyph.Cid] ?? "\uFFFD" : "\uFFFD",
            _ when glyph.Length == 4 => new string([(char)(glyph.Code >> 16), (char)glyph.Code]),
            _ => ((char)glyph.Code).ToString()
        };
    }

    // "c [w1y vx vy ...]" or "cFirst cLast w1y vx vy" (§9.7.4.3).
    private void ReadVerticals(PdfDocumentCore core, PdfArray? w2)
    {
        for (var i = 0; w2 is not null && i + 1 < w2.Count;)
        {
            var first = core.ResolveAny(w2[i]).ReadInt();
            if (core.ResolveAny(w2[i + 1]) is PdfArray list)
            {
                for (var k = 0; k + 2 < list.Count; k += 3)
                    _verticals[first + (k / 3)] = Read(list, k);
                i += 2;
            }
            else
            {
                if (i + 4 < w2.Count)
                {
                    var last = Math.Min(core.ResolveAny(w2[i + 1]).ReadInt(), first + FontConstants.MaxCidRangeSize - 1);
                    for (var cid = first; cid <= last; cid++)
                        _verticals[cid] = Read(w2, i + 2);
                }

                i += 5;
            }
        }

        return;

        (double Advance, double X, double Y) Read(PdfArray array, int at) =>
            (core.ResolveAny(array[at]).ReadIntOrReal(), core.ResolveAny(array[at + 1]).ReadIntOrReal(), core.ResolveAny(array[at + 2]).ReadIntOrReal());
    }

    private static IReadOnlyDictionary<uint, string>? ReadToUnicode(PdfDocumentCore core, PdfStream stream)
    {
        try
        {
            return CMap.ReadToUnicode(core.DecodeStream(stream));
        }
        catch (Exception e) when (e is PdfException or InvalidDataException or NotSupportedException)
        {
            return null;
        }
    }

    // The width tables follow WinAnsiEncoding, except for the two symbol fonts, which have their own codes.
    private static double[] StandardWidths(string baseFont, SimpleEncoding encoding)
    {
        var isSymbol = baseFont is PdfConstants.FontSymbol or PdfConstants.FontZapfDingbats;
        return
        [
            .. Enumerable.Range(0, 256)
                .Select(code =>
                    {
                        var bytes = isSymbol || encoding.Text(code) is not { Length: 1 } text ? [] : WinAnsi.GetBytes(text);
                        return (double)Standard14Widths.Get(baseFont, bytes is [not (byte)'?'] ? bytes[0] : code);
                    }
                )
        ];
    }

    /// <summary>One shown character: its code, how far it moves the text position, and where its box starts.</summary>
    // ReSharper disable BadListLineBreaks
    internal readonly record struct Glyph(uint Code, int Length, double Advance, double X, double Y, double Width, int Cid = 0);
    // ReSharper restore BadListLineBreaks

    private enum UnicodeCodes
    {
        None,
        Ucs2,
        Utf16
    }
}
