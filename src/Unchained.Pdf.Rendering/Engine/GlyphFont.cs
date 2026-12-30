
using System.Text;
using Unchained.Drawing.Constants;
using Unchained.Drawing.Text;
using Unchained.Pdf.Content;
using Unchained.Pdf.Core;
using Unchained.Pdf.Document;
using Unchained.Pdf.Engine;
using Unchained.Pdf.Engine.PageResources;

namespace Unchained.Pdf.Rendering.Engine;

/// <summary>Finds the outlines for the character codes of a font: in its embedded program, or in a similar bundled font.</summary>
internal sealed class GlyphFont
{
    private const int FixedPitchFlag = 1;
    private const int SerifFlag = 1 << 1;
    private const int SymbolicFlag = 1 << 2;
    private const int NonsymbolicFlag = 1 << 5;
    private const int ItalicFlag = 1 << 6;
    private const int ForceBoldFlag = 1 << 18;

    // The tangent of 12 degrees, the slant of Helvetica-Oblique.
    private const double ObliqueSlant = 0.2126;

    // How much thicker, in em units, a line of the bundled CJK font gets for a bold font: it has the regular weight only.
    private const double CjkEmboldening = 0.03;

    private static readonly Encoding MacRoman = CodePagesEncodingProvider.Instance.GetEncoding(10000)!;

    private readonly Dictionary<(uint Code, int Length), (GlyphOutline? Outline, double[] Shape, (double Left, double Top, double Right, double Bottom) Box)> _cache = [];

    private readonly GlyphFace? _backup;
    private readonly double _backupSlant;
    private readonly byte[]? _cidToGlyph;
    private readonly FontCache? _cjkFonts; // only for a font without a program
    private readonly CjkFace _cjkFace;
    private readonly GlyphFace _face;
    private readonly TextFont _font;
    private readonly Dictionary<int, int>? _glyphOfCid;
    private readonly bool _hasEncoding;
    private readonly bool _isBold;
    private readonly bool _isSymbolic;
    private readonly bool _isTrueType;

    internal GlyphFont(PdfDocumentCore core, TextFont font, string fallbackName, FontCache fonts)
    {
        _font = font;
        var dict = font.Dictionary;
        var holder = font.SimpleEncoding is null && core.ResolveAny(dict?[PdfName.DescendantFonts]) is PdfArray { Count: > 0 } descendants ? core.ResolveDict(descendants[0]) : dict;
        var descriptor = core.ResolveDict(holder?[PdfName.FontDescriptor]);
        var flags = core.ResolveAny(descriptor?[PdfName.Flags]).ReadInt();
        _isSymbolic = (flags & SymbolicFlag) != 0 && (flags & NonsymbolicFlag) == 0;
        _hasEncoding = core.ResolveAny(dict?[PdfName.Encoding]) is PdfName or PdfDictionary;

        var program = core.ResolveStream(descriptor?[PdfName.FontFile2]);
        _isTrueType = program is not null;
        program ??= core.ResolveStream(descriptor?[PdfName.FontFile]) ?? core.ResolveStream(descriptor?[PdfName.FontFile3]);
        var baseFont = font.BaseFont.Length > 0 ? font.BaseFont : fallbackName;
        var (substitute, similar, slant, isBold) = ChooseSubstitute(baseFont, flags);
        _isBold = isBold;
        if (program is null)
            (_cjkFonts, _cjkFace) = (fonts, ChooseCjkFace(core, dict, holder, baseFont));
        var data = Decode(core, program);
        _face = fonts.GetFonts(similar, data).Face;
        if (_face.IsSubstitute)
        {
            // The similar font has the right shapes, the other one more characters.
            (_backup, _backupSlant) = (_face, slant);
            _face = fonts.GetFace(substitute);
        }

        if (core.ResolveAny(holder?[PdfName.CIDToGIDMap]) is PdfStream map)
            _cidToGlyph = Decode(core, map);
        if (font.SimpleEncoding is null && !_isTrueType && !_face.IsSubstitute && data is not null && SfntFont.TryRead(data)?.CffProgram() is { } cff && CffFont.TryRead(cff) is { IsCid: true } cid)
            _glyphOfCid = Enumerable.Range(0, cid.GlyphCount).DistinctBy(cid.Cid).ToDictionary(cid.Cid);
    }

    /// <summary>
    ///     The outline of a character, the matrix that fits it into the text and the box of the outline's points; the
    ///     outline is null when there is nothing to draw.
    /// </summary>
    internal (GlyphOutline? Outline, double[] Shape, (double Left, double Top, double Right, double Bottom) Box) Get(TextFont.Glyph glyph)
    {
        if (_cache.TryGetValue((glyph.Code, glyph.Length), out var known))
            return known;

        var (face, slant) = (_face, 0.0);
        var index = FindVertical(glyph);
        var isCjk = index is not null;
        if (isCjk)
            face = _cjkFonts!.GetCjkFace(_cjkFace);
        else
            index = _font.SimpleEncoding is null ? FindComposite(glyph) : FindSimple((int)glyph.Code);
        if (index is null && _backup is not null)
        {
            (face, slant) = (_backup, _backupSlant);
            var text = _font.SimpleEncoding is null ? _font.ToText(glyph) : _font.SimpleEncoding.Text((int)glyph.Code);
            index = FindText(face, text);
            if (index is null && _cjkFonts is not null && !string.IsNullOrEmpty(text))
            {
                (face, isCjk) = (_cjkFonts.GetCjkFace(_cjkFace), true);
                index = FindText(face, text);
            }
        }

        var outline = index is { } i ? face.GetOutline(i, isCjk && _isBold ? CjkEmboldening : 0) : null;
        // A substitute must not run into the next character.
        var narrowing = _face.IsSubstitute && glyph.Width > 0 && outline?.Advance > glyph.Width ? glyph.Width / outline.Advance : 1;
        return _cache[(glyph.Code, glyph.Length)] = (outline, [narrowing, 0, slant, 1, 0, 0], BoxOf(outline));
    }

    private static (double Left, double Top, double Right, double Bottom) BoxOf(GlyphOutline? outline)
    {
        var (left, top, right, bottom) = (double.MaxValue, double.MaxValue, double.MinValue, double.MinValue);
        foreach (var contour in outline?.Contours ?? [])
        {
            foreach (var (x, y) in contour)
                (left, top, right, bottom) = (Math.Min(left, x), Math.Min(top, y), Math.Max(right, x), Math.Max(bottom, y));
        }

        return (left, top, right, bottom);
    }

    // Vertical writing has shapes of its own for punctuation and brackets (§9.7.4.3). An embedded program has
    // them where the producer chose them; for a font without one, the CJK font knows them.
    private uint? FindVertical(TextFont.Glyph glyph) =>
        _cjkFonts is not null && _font.Vertical && _font.ToText(glyph) is { Length: > 0 } text && Rune.TryGetRuneAt(text, 0, out var rune)
            ? FirstOf(_cjkFonts.GetVerticalGlyph(_cjkFace, rune.Value))
            : null;

    private uint? FindComposite(TextFont.Glyph glyph)
    {
        if (_face.IsSubstitute)
            return FindText(_face, _font.ToText(glyph));

        // FreeType takes the CID itself for a bare CFF program with CIDs, but not for one inside an OpenType file (§9.7.4.2).
        if (_glyphOfCid is not null)
            return _glyphOfCid.TryGetValue(glyph.Cid, out var index) ? (uint)index : null;

        return _cidToGlyph is null
            ? (uint)glyph.Cid
            : (2 * glyph.Cid) + 1 < _cidToGlyph.Length
                ? (uint)((_cidToGlyph[2 * glyph.Cid] << 8) | _cidToGlyph[(2 * glyph.Cid) + 1])
                : null;
    }

    private uint? FindSimple(int code)
    {
        var text = _font.SimpleEncoding!.Text(code);
        if (_face.IsSubstitute)
            return FindText(_face, text);

        var name = _font.SimpleEncoding.Name(code);
        return _isTrueType ? FindTrueType(code, name, text) : FindNamed(code, name, text);
    }

    // §9.6.6.4: with an encoding by character, without one by code. What the font lacks is looked for in the other way.
    private uint? FindTrueType(int code, string? name, string? text)
    {
        var byCode = FirstOf(
            _face.GetCharIndex(3, 0, (uint)code),
            _face.GetCharIndex(3, 0, 0xF000 | (uint)code),
            _face.GetCharIndex(1, 0, (uint)code)
        );
        if ((_isSymbolic || !_hasEncoding) && byCode is not null)
            return byCode;

        return FindText(_face, text)
               ?? (text is { Length: 1 } && MacRoman.GetBytes(text) is [not (byte)'?'] mac ? FirstOf(_face.GetCharIndex(1, 0, mac[0])) : null)
               ?? (name is null ? null : FirstOf(_face.GetNameIndex(name)))
               ?? byCode;
    }

    // Type 1 and CFF programs find glyphs by name (§9.6.6.2).
    private uint? FindNamed(int code, string? name, string? text)
    {
        const int adobePlatform = 7;
        var builtIn = _hasEncoding && !_isSymbolic ? null : FirstOf(_face.GetCharIndex(adobePlatform, -1, (uint)code));
        return (name is null ? null : FirstOf(_face.GetNameIndex(name)))
               ?? builtIn
               ?? (text is { Length: 1 } && GlyphNames.ToName(text[0]) is { } usual ? FirstOf(_face.GetNameIndex(usual)) : null)
               ?? FindText(_face, text)
               ?? FirstOf(_face.GetCharIndex(adobePlatform, -1, (uint)code));
    }

    private static uint? FindText(GlyphFace face, string? text) =>
        string.IsNullOrEmpty(text) || !Rune.TryGetRuneAt(text, 0, out var rune) ? null : FirstOf(face.GetCharIndex((uint)rune.Value));

    private static uint? FirstOf(params ReadOnlySpan<uint> glyphs)
    {
        foreach (var glyph in glyphs)
        {
            if (glyph != 0)
                return glyph;
        }

        return null;
    }

    private static byte[]? Decode(PdfDocumentCore core, PdfStream? stream)
    {
        try
        {
            return stream is null ? null : core.DecodeStream(stream).ToArray();
        }
        catch (Exception e) when (e is PdfException or NotSupportedException or InvalidDataException)
        {
            return null;
        }
    }


    // The character collection of the CIDFont names the language (§9.7.3); else the predefined CMap or the font name may.
    private static CjkFace ChooseCjkFace(PdfDocumentCore core, PdfDictionary? font, PdfDictionary? cidFont, string baseFont)
    {
        var ordering = core.ResolveAny(core.ResolveDict(cidFont?[PdfName.CIDSystemInfo])?[PdfName.Ordering]) is PdfString text ? text.ToText() : null;
        var cmap = (core.ResolveAny(font?[PdfName.Encoding]) as PdfName)?.Value ?? string.Empty;
        return ordering switch
        {
            "Japan1" => CjkFace.Japanese,
            "Korea1" => CjkFace.Korean,
            "GB1" => CjkFace.SimplifiedChinese,
            "CNS1" => CjkFace.TraditionalChinese,
            _ when Starts("UniKS", "KSC") || Has("Batang", "Gulim", "Dotum", "Malgun", "HYGoThic", "HYSMyeongJo") => CjkFace.Korean,
            _ when Starts("UniGB", "GB") || Has("SimSun", "SimHei", "STSong", "FangSong", "KaiTi", "YaHei") => CjkFace.SimplifiedChinese,
            _ when Starts("UniCNS", "CNS", "B5", "ETen", "HKscs") || Has("MingLiU", "MSung", "MHei", "JhengHei") => CjkFace.TraditionalChinese,
            _ => CjkFace.Japanese
        };

        bool Starts(params ReadOnlySpan<string> prefixes)
        {
            foreach (var prefix in prefixes)
            {
                if (cmap.StartsWith(prefix, StringComparison.Ordinal))
                    return true;
            }

            return false;
        }

        bool Has(params ReadOnlySpan<string> parts)
        {
            foreach (var part in parts)
            {
                if (baseFont.Contains(part, StringComparison.OrdinalIgnoreCase))
                    return true;
            }

            return false;
        }
    }

    private static (string Name, string Similar, double Slant, bool IsBold) ChooseSubstitute(string baseFont, int flags)
    {
        var name = baseFont is [_, _, _, _, _, _, '+', ..] ? baseFont[7..] : baseFont;
        var isBold = Has("bold", "black", "heavy", "demi", "W6", "W7", "W8", "W9") || (flags & ForceBoldFlag) != 0;
        var isItalic = Has("italic", "oblique") || (flags & ItalicFlag) != 0;
        var slant = isItalic ? ObliqueSlant : 0;
        var style = (isBold, isItalic) switch { (true, true) => "BoldItalic", (true, _) => "Bold", (_, true) => "Italic", _ => "Regular" };
        if ((flags & FixedPitchFlag) != 0 || Has("courier", "mono", "consol", "typewriter"))
            return ("LiberationMono-" + style, isBold ? FontFallbackNames.CourierBold : FontFallbackNames.Courier, slant, isBold);
        if (((flags & SerifFlag) != 0 || Has(
                "times",
                "symbol",
                "georgia",
                "garamond",
                "palatino",
                "cambria",
                "bookman",
                "century",
                "minion"
            )) && !Has("helvetica", "arial", "sans"))
            return ("LiberationSerif-" + style, isBold ? FontFallbackNames.TimesBold : FontFallbackNames.TimesRoman, slant, isBold);

        return ("LiberationSans-" + style, isBold ? isItalic ? FontFallbackNames.HelveticaBoldOblique : FontFallbackNames.HelveticaBold : isItalic ? FontFallbackNames.HelveticaOblique : FontFallbackNames.Helvetica, 0, isBold);

        bool Has(params ReadOnlySpan<string> parts)
        {
            foreach (var part in parts)
            {
                if (name.Contains(part, StringComparison.OrdinalIgnoreCase))
                    return true;
            }

            return false;
        }
    }
}
