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
    private const double VerticalOriginY = 0.88; // default /DW2

    private static readonly Encoding WinAnsi = CodePagesEncodingProvider.Instance.GetEncoding(1252)!;

    private readonly CMap? _cmap;
    private readonly IReadOnlyDictionary<int, double>? _cidWidths;
    private readonly double _defaultWidth;
    private readonly int _firstChar;
    private readonly double _scale = 0.001;
    private readonly IReadOnlyDictionary<uint, string>? _toUnicode;
    private readonly UnicodeCodes _unicodeCodes;
    private readonly double[]? _widths;

    private TextFont(PdfDocumentCore core, PdfDictionary? font)
    {
        Dictionary = font;
        BaseFont = font?.GetName(PdfName.BaseFont.Value) ?? string.Empty;
        var toUnicode = core.ResolveAny(font?[PdfName.ToUnicode]);
        if (toUnicode is PdfStream stream)
            _toUnicode = ReadToUnicode(core, stream);
        var descriptorHolder = font;
        if (font.IsSubtype("Type0"))
        {
            var cidFont = core.ResolveDict(core.ResolveAny(font![PdfName.DescendantFonts]) is PdfArray { Count: > 0 } a ? a[0] : font[PdfName.DescendantFonts]);
            descriptorHolder = cidFont;
            _cmap = CMap.Read(font[PdfName.Encoding], core.ResolveAny);
            // The codes of the predefined Unicode CMaps are text already (§9.7.5.2, Table 118). A name is
            // not allowed as /ToUnicode, but common, and means the same.
            var encoding = (core.ResolveAny(font[PdfName.Encoding]) as PdfName)?.Value ?? string.Empty;
            _unicodeCodes = encoding.StartsWith("Uni", StringComparison.Ordinal) && encoding.Contains("UTF16") ? UnicodeCodes.Utf16
                : (encoding.StartsWith("Uni", StringComparison.Ordinal) && encoding.Contains("UCS2")) || toUnicode is PdfName { Value: "Identity-H" or "Identity-V" } ? UnicodeCodes.Ucs2
                : UnicodeCodes.None;
            _defaultWidth = core.ResolveAny(cidFont?[PdfName.DW]).ReadIntOrReal(1000);
            _cidWidths = PageFontResolver.ParseCidWidths(core, cidFont?["W"]);
            // shortcut: /W2 is not read, so such text counts as unknown; read it when vertical CJK files need it
            IsKnown = _cmap is not null && (!_cmap.Vertical || cidFont?["W2"] is null);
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

        if (font.IsSubtype("Type3"))
        {
            var matrix = core.ResolveAny(font![PdfName.FontMatrix]).ReadDoubleArray() is { Length: >= 6 } m ? m : [FontConstants.Type3DefaultMatrixScale, 0, 0, FontConstants.Type3DefaultMatrixScale, 0, 0];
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
            return Vertical
                // ReSharper disable BadListLineBreaks
                ? new Glyph(code, length, -1, -width / 2, -VerticalOriginY, width, cid)
                : new Glyph(code, length, width, 0, 0, width, cid);
                // ReSharper restore BadListLineBreaks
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
            UnicodeCodes.None => "\uFFFD",
            _ when glyph.Length == 4 => new string([(char)(glyph.Code >> 16), (char)glyph.Code]),
            _ => ((char)glyph.Code).ToString()
        };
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
        var isSymbol = baseFont is "Symbol" or "ZapfDingbats";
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
