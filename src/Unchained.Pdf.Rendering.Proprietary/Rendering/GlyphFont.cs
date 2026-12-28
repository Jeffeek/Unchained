using System.Text;
using Unchained.Drawing.Constants;
using Unchained.Drawing.Text;
using Unchained.Pdf.Content;
using Unchained.Pdf.Core;
using Unchained.Pdf.Document;
using Unchained.Pdf.Engine.PageResources;

namespace Unchained.Pdf.Rendering.Proprietary.Rendering;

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

    private static readonly Encoding MacRoman = CodePagesEncodingProvider.Instance.GetEncoding(10000)!;

    private readonly Dictionary<(uint Code, int Length), (GlyphOutline? Outline, double[] Shape)> _cache = [];
    private readonly byte[]? _cidToGlyph;
    private readonly GlyphFace _face;
    private readonly TextFont _font;
    private readonly bool _hasEncoding;
    private readonly bool _isSymbolic;
    private readonly bool _isTrueType;
    private readonly double _slant;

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
        program ??= core.ResolveStream(descriptor?[PdfName.FontFile]) ?? core.ResolveStream(descriptor?["FontFile3"]);
        var baseFont = font.BaseFont.Length > 0 ? font.BaseFont : fallbackName;
        var (substitute, slant) = ChooseSubstitute(baseFont, flags);
        _face = fonts.GetFonts(substitute, Decode(core, program)).Face;
        if (_face.IsSubstitute)
            _slant = slant;
        if (core.ResolveAny(holder?["CIDToGIDMap"]) is PdfStream map)
            _cidToGlyph = Decode(core, map);
    }

    /// <summary>The outline of a character and the matrix that fits it into the text; null when there is nothing to draw.</summary>
    internal (GlyphOutline? Outline, double[] Shape) Get(TextFont.Glyph glyph)
    {
        if (_cache.TryGetValue((glyph.Code, glyph.Length), out var known))
            return known;

        var index = _font.SimpleEncoding is null ? FindComposite(glyph) : FindSimple((int)glyph.Code);
        var outline = index is { } i ? _face.GetOutline(i) : null;
        // A substitute must not run into the next character.
        var narrowing = _face.IsSubstitute && glyph.Width > 0 && outline?.Advance > glyph.Width ? glyph.Width / outline.Advance : 1;
        return _cache[(glyph.Code, glyph.Length)] = (outline, [narrowing, 0, _slant, 1, 0, 0]);
    }

    private uint? FindComposite(TextFont.Glyph glyph)
    {
        if (_face.IsSubstitute)
            return FindText(_font.ToText(glyph));

        // FreeType takes the CID itself for a bare CFF program with CIDs, which is what the format allows here (§9.7.4.2).
        // shortcut: the same program inside an OpenType file would need its charset; add when such a file turns up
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
            return FindText(text);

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

        return FindText(text)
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
               ?? FindText(text)
               ?? FirstOf(_face.GetCharIndex(adobePlatform, -1, (uint)code));
    }

    private uint? FindText(string? text) =>
        text is null || !Rune.TryGetRuneAt(text, 0, out var rune) ? null : FirstOf(_face.GetCharIndex((uint)rune.Value));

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

    private static (string Name, double Slant) ChooseSubstitute(string baseFont, int flags)
    {
        var name = baseFont is [_, _, _, _, _, _, '+', ..] ? baseFont[7..] : baseFont;
        var isBold = Has("bold", "black", "heavy", "demi") || (flags & ForceBoldFlag) != 0;
        var isItalic = Has("italic", "oblique") || (flags & ItalicFlag) != 0;
        var slant = isItalic ? ObliqueSlant : 0;
        if ((flags & FixedPitchFlag) != 0 || Has("courier", "mono", "consol", "typewriter"))
            return (isBold ? FontFallbackNames.CourierBold : FontFallbackNames.Courier, slant);
        if (((flags & SerifFlag) != 0 || Has(
                "times",
                "georgia",
                "garamond",
                "palatino",
                "cambria",
                "bookman",
                "century",
                "minion"
            )) && !Has("helvetica", "arial", "sans"))
            return (isBold ? FontFallbackNames.TimesBold : FontFallbackNames.TimesRoman, slant);

        return (isBold ? isItalic ? FontFallbackNames.HelveticaBoldOblique : FontFallbackNames.HelveticaBold : isItalic ? FontFallbackNames.HelveticaOblique : FontFallbackNames.Helvetica, 0);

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
