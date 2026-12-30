using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Unchained.Pdf.Core;
using Unchained.Pdf.Document;
using Unchained.Pdf.Engine;
using Unchained.Pdf.Engine.PageResources;

namespace Unchained.Pdf.Content;

/// <summary>The encoding of a simple font: glyph names and text of the 256 codes (ISO 32000-1 §9.6.6, Annex D).</summary>
internal sealed partial class SimpleEncoding
{
    // Codes 0x20 to 0x7E and 0xA0 to 0xFE of Annex D.5; '\0' marks a code without a character.
    private const string SymbolLow = " !∀#∃%&∋()∗+,−./0123456789:;<=>?≅ΑΒΧΔΕΦΓΗΙϑΚΛΜΝΟΠΘΡΣΤΥςΩΞΨΖ[∴]⊥_\u203Eαβχδεφγηιϕκλμνοπθρστυϖωξψζ{|}∼";
    private const string SymbolHigh = "€ϒ′≤⁄∞ƒ♣♦♥♠↔←↑→↓°±″≥×∝∂•÷≠≡≈…⏐⎯↵ℵℑℜ℘⊗⊕∅∩∪⊃⊇⊄⊂⊆∈∉∠∇®©™∏√⋅¬∧∨⇔⇐⇑⇒⇓◊\u2329®©™∑⎛⎜⎝⎡⎢⎣⎧⎨⎩⎪\0\u232A∫⌠⎮⌡⎞⎟⎠⎤⎥⎦⎫⎬⎭";

    // Codes 0xA1 to 0xFB of the StandardEncoding column of Annex D.2.
    internal const string StandardHigh =
        "¡¢£⁄¥ƒ§¤'“«‹›ﬁﬂ\0–†‡·\0¶•‚„”»…‰\0¿\0`´ˆ˜¯˘˙¨\0˚¸\0˝˛ˇ—\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0Æ\0ª\0\0\0\0ŁØŒº\0\0\0\0\0æ\0\0\0ı\0\0łøœß";

    private static readonly string?[] WinAnsi = Fill(static (code, table) => table[code] = code < 32 ? '\0' : table[code], CodePagesEncodingProvider.Instance.GetEncoding(1252)!);
    private static readonly string?[] MacRoman = Fill(static (code, table) => table[code] = code < 32 ? '\0' : table[code], CodePagesEncodingProvider.Instance.GetEncoding(10000)!);

    // Codes that the encoding leaves open keep the text that they have in WinAnsiEncoding.
    private static readonly string?[] Standard = Fill(
        static (code, table) => table[code] = code switch
        {
            0x27 => '’',
            0x60 => '‘',
            >= 0xA1 and <= 0xFB when StandardHigh[code - 0xA1] != '\0' => StandardHigh[code - 0xA1],
            _ => table[code]
        },
        CodePagesEncodingProvider.Instance.GetEncoding(1252)!
    );

    private static readonly string?[] Symbol = Fill(static (code, table) => table[code] = code switch
        {
            >= 0x20 and <= 0x7E => SymbolLow[code - 0x20],
            >= 0xA0 and <= 0xFE => SymbolHigh[code - 0xA0],
            _ => '\0'
        }
    );

    // The Dingbats block of Unicode follows the font, apart from the characters that existed elsewhere (Annex D.6).
    private static readonly string?[] Dingbats = Fill(static (code, table) => table[code] = (char)(code switch
        {
            0x20 => 0x20, 0x25 => 0x260E, 0x2A => 0x261B, 0x2B => 0x261E, 0x48 => 0x2605, 0x6C => 0x25CF, 0x6E => 0x25A0, 0x73 => 0x25B2, 0x74 => 0x25BC, 0x75 => 0x25C6, 0x77 => 0x25D7,
            >= 0x21 and <= 0x7E => code + 0x26E0,
            >= 0x80 and <= 0x8D => code + 0x26E8,
            0xA8 => 0x2663, 0xA9 => 0x2666, 0xAA => 0x2665, 0xAB => 0x2660,
            >= 0xA1 and <= 0xA7 => code + 0x26C0,
            >= 0xAC and <= 0xB5 => code - 0xAC + 0x2460,
            0xD5 => 0x2192, 0xD6 => 0x2194, 0xD7 => 0x2195,
            >= 0xB6 and <= 0xFE and not 0xF0 => code + 0x26C0,
            _ => 0
        })
    );

    // Annex D.4: the codes of MacExpertEncoding and their glyph names.
    private static readonly string[] MacExpert =
        """
        20 space 21 exclamsmall 22 Hungarumlautsmall 23 centoldstyle 24 dollaroldstyle 25 dollarsuperior 26 ampersandsmall 27 Acutesmall 28 parenleftsuperior
        29 parenrightsuperior 2A twodotenleader 2B onedotenleader 2C comma 2D hyphen 2E period 2F fraction 30 zerooldstyle 31 oneoldstyle 32 twooldstyle 33
        threeoldstyle 34 fouroldstyle 35 fiveoldstyle 36 sixoldstyle 37 sevenoldstyle 38 eightoldstyle 39 nineoldstyle 3A colon 3B semicolon 3D
        threequartersemdash 3F questionsmall 44 Ethsmall 47 onequarter 48 onehalf 49 threequarters 4A oneeighth 4B threeeighths 4C fiveeighths 4D seveneighths
        4E onethird 4F twothirds 56 ff 57 fi 58 fl 59 ffi 5A ffl 5B parenleftinferior 5D parenrightinferior 5E Circumflexsmall 5F hypheninferior 60 Gravesmall
        61 Asmall 62 Bsmall 63 Csmall 64 Dsmall 65 Esmall 66 Fsmall 67 Gsmall 68 Hsmall 69 Ismall 6A Jsmall 6B Ksmall 6C Lsmall 6D Msmall 6E Nsmall 6F Osmall
        70 Psmall 71 Qsmall 72 Rsmall 73 Ssmall 74 Tsmall 75 Usmall 76 Vsmall 77 Wsmall 78 Xsmall 79 Ysmall 7A Zsmall 7B colonmonetary 7C onefitted 7D rupiah
        7E Tildesmall 81 asuperior 82 centsuperior 87 Aacutesmall 88 Agravesmall 89 Acircumflexsmall 8A Adieresissmall 8B Atildesmall 8C Aringsmall 8D
        Ccedillasmall 8E Eacutesmall 8F Egravesmall 90 Ecircumflexsmall 91 Edieresissmall 92 Iacutesmall 93 Igravesmall 94 Icircumflexsmall 95 Idieresissmall
        96 Ntildesmall 97 Oacutesmall 98 Ogravesmall 99 Ocircumflexsmall 9A Odieresissmall 9B Otildesmall 9C Uacutesmall 9D Ugravesmall 9E Ucircumflexsmall 9F
        Udieresissmall A1 eightsuperior A2 fourinferior A3 threeinferior A4 sixinferior A5 eightinferior A6 seveninferior A7 Scaronsmall A9 centinferior AA
        twoinferior AC Dieresissmall AE Caronsmall AF osuperior B0 fiveinferior B2 commainferior B3 periodinferior B4 Yacutesmall B6 dollarinferior B9
        Thornsmall BB nineinferior BC zeroinferior BD Zcaronsmall BE AEsmall BF Oslashsmall C0 questiondownsmall C1 oneinferior C2 Lslashsmall C9 Cedillasmall
        CF OEsmall D0 figuredash D1 hyphensuperior D6 exclamdownsmall D8 Ydieresissmall DA onesuperior DB twosuperior DC threesuperior DD foursuperior DE
        fivesuperior DF sixsuperior E0 sevensuperior E1 ninesuperior E2 zerosuperior E4 esuperior E5 rsuperior E6 tsuperior E9 isuperior EA ssuperior EB
        dsuperior F1 lsuperior F2 Ogoneksmall F3 Brevesmall F4 Macronsmall F5 bsuperior F6 nsuperior F7 msuperior F8 commasuperior F9 periodsuperior FA
        Dotaccentsmall FB Ringsmall
        """.Split((char[])[' ', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries);

    private static readonly SimpleEncoding WinAnsiFont = new(WinAnsi);
    private static readonly SimpleEncoding SymbolFont = new(Symbol);
    private static readonly SimpleEncoding DingbatsFont = new(Dingbats);

    private Dictionary<string, byte>? _codes;
    private readonly string?[] _names = new string?[256];
    private readonly string?[] _text;

    private SimpleEncoding(string?[] text) => _text = text;

    /// <summary>The glyph name that <c>/Differences</c> gives a code.</summary>
    internal string? Name(int code) => _names[code];

    internal string? Text(int code) => _text[code];

    /// <summary>The code of a character in the Mac OS Roman character set, or null.</summary>
    internal static int? MacRomanCode(string? text) => text is not null && Array.IndexOf(MacRoman, text) is >= 0 and var code ? code : null;

    internal static SimpleEncoding ForStandardFont(string baseFont) => baseFont switch { PdfConstants.FontSymbol => SymbolFont, PdfConstants.FontZapfDingbats => DingbatsFont, _ => WinAnsiFont };

    /// <summary>
    ///     The codes of <paramref name="text" />, or null and the first character without one. Control characters
    ///     become spaces. In the symbol fonts, a character that the font does not have stands for its own code.
    /// </summary>
    internal byte[]? Encode(string text, out string? missing)
    {
        _codes ??= Enumerable.Range(0, 256).Where(c => _text[c] is not null).DistinctBy(c => _text[c]).ToDictionary(c => _text[c]!, static c => (byte)c);

        missing = null;
        var result = new List<byte>(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            var length = char.IsSurrogatePair(text, i) ? 2 : 1;
            var character = char.IsControl(text[i]) ? " " : text.Substring(i, length);
            if (_codes.TryGetValue(character, out var code))
                result.Add(code);
            else if ((_text == Symbol || _text == Dingbats) && character[0] < 256 && _text[character[0]] is not null)
                result.Add((byte)character[0]);
            else
            {
                missing = character;
                return null;
            }

            i += length - 1;
        }

        return [.. result];
    }

    internal static SimpleEncoding Read(PdfDocumentCore core, PdfDictionary? font)
    {
        var value = core.ResolveAny(font?[PdfName.Encoding]);
        var dict = value as PdfDictionary;
        var name = (value as PdfName ?? core.ResolveAny(dict?["BaseEncoding"]) as PdfName)?.Value;
        var baseFont = font?.GetName(PdfName.BaseFont.Value) ?? string.Empty;
        if (baseFont is [_, _, _, _, _, _, '+', ..])
            baseFont = baseFont[7..];

        var hasBase = name is not null;
        var result = new SimpleEncoding(
            (string?[])(name switch
            {
                // A Latin encoding names no glyph of these two fonts; viewers then use their own.
                _ when baseFont is PdfConstants.FontSymbol or PdfConstants.FontZapfDingbats => ForStandardFont(baseFont)._text,
                PdfConstants.EncodingWinAnsi => WinAnsi,
                "MacRomanEncoding" => MacRoman,
                _ => font is null || font.IsSubtype(PdfConstants.FontTrueType) ? WinAnsi : Standard
            }).Clone()
        );

        for (var i = 0; name == "MacExpertEncoding" && i < MacExpert.Length; i += 2)
            result.Set(int.Parse(MacExpert[i], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture), MacExpert[i + 1]);

        // Without a base encoding, the one of the embedded program applies (§9.6.6.1, Table 114).
        var descriptor = hasBase ? null : core.ResolveDict(font?[PdfName.FontDescriptor]);
        if (core.ResolveStream(descriptor?[PdfName.FontFile]) is { } program)
            result.ReadProgram(core.DecodeStream(program).Span);
        else if (core.ResolveStream(descriptor?[PdfName.FontFile3]) is { } compact)
            result.ReadCompactProgram(core.DecodeStream(compact).ToArray());

        var code = 0;
        foreach (var item in (core.ResolveAny(dict?[PdfName.Differences]) as PdfArray)?.Elements ?? [])
        {
            switch (core.ResolveAny(item))
            {
                case PdfInteger i:
                    code = (int)Math.Clamp(i.Value, 0, 256);
                break;
                case PdfName glyph when code < 256:
                    result.Set(code++, glyph.Value);
                break;
            }
        }

        return result;
    }

    // A name without a known meaning leaves the raw code, as other readers do.
    private void Set(int code, string glyph)
    {
        _names[code] = glyph;
        _text[code] = glyph == PdfConstants.GlyphNotDef ? null : GlyphNames.ToText(glyph) ?? (code < 32 ? null : ((char)code).ToString());
    }

    // The first part of a Type 1 program is plain text, with one "dup 65 /A put" for every code.
    private void ReadProgram(ReadOnlySpan<byte> program)
    {
        var end = program.IndexOf("eexec"u8);
        foreach (Match match in ProgramEntry().Matches(Encoding.Latin1.GetString(end < 0 ? program : program[..end])))
        {
            if (int.TryParse(match.Groups[1].ValueSpan, out var code) && code < 256)
                Set(code, match.Groups[2].Value);
        }
    }

    private void ReadCompactProgram(byte[] program)
    {
        if (CffFont.TryRead(SfntFont.TryRead(program)?.CffProgram() ?? program) is not { IsCid: false, HasStandardEncoding: false } font)
            return;

        for (var code = 0; code < 256; code++)
        {
            if (font.EncodedGlyph(code) is > 0 and var glyph && glyph < font.GlyphCount)
                Set(code, font.Name(glyph));
        }
    }

    [GeneratedRegex(@"\bdup\s+(\d+)\s*/([^\s/]+)\s+put\b")]
    private static partial Regex ProgramEntry();

    private static string?[] Fill(Action<int, char[]> change, Encoding? encoding = null)
    {
        var table = new char[256];
        encoding?.GetChars([.. Enumerable.Range(0, 256).Select(static i => (byte)i)], table);
        for (var i = 0; i < 256; i++)
            change(i, table);
        return [.. table.Select(static c => c == '\0' ? null : c.ToString())];
    }
}
