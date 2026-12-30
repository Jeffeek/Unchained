using System.Collections.Frozen;
using System.Globalization;
using System.Text;

namespace Unchained.Pdf.Content;

/// <summary>Finds the text that a glyph name stands for (ISO 32000-1 §9.10.2; naming rules of the Adobe Glyph List).</summary>
internal static class GlyphNames
{
    private static readonly FrozenDictionary<string, string> Names = Parse(
        """
        space 0020 nbspace 00A0 exclam 0021 quotedbl 0022 numbersign 0023 dollar 0024 percent 0025 ampersand 0026 quotesingle 0027 parenleft 0028 parenright 0029
        asterisk 002A plus 002B comma 002C hyphen 002D minus 2212 period 002E slash 002F zero 0030 one 0031 two 0032 three 0033 four 0034 five 0035 six 0036 seven 0037
        eight 0038 nine 0039 colon 003A semicolon 003B less 003C equal 003D greater 003E question 003F at 0040 bracketleft 005B backslash 005C bracketright 005D
        asciicircum 005E underscore 005F grave 0060 braceleft 007B bar 007C braceright 007D asciitilde 007E exclamdown 00A1 cent 00A2 sterling 00A3 currency 00A4 yen 00A5
        brokenbar 00A6 section 00A7 dieresis 00A8 copyright 00A9 ordfeminine 00AA guillemotleft 00AB logicalnot 00AC sfthyphen 00AD registered 00AE macron 00AF degree 00B0
        plusminus 00B1 twosuperior 00B2 threesuperior 00B3 acute 00B4 mu 00B5 mu1 00B5 paragraph 00B6 periodcentered 00B7 middot 00B7 cedilla 00B8 onesuperior 00B9
        ordmasculine 00BA guillemotright 00BB onequarter 00BC onehalf 00BD threequarters 00BE questiondown 00BF AE 00C6 Eth 00D0 multiply 00D7 Oslash 00D8 Thorn 00DE
        germandbls 00DF ae 00E6 eth 00F0 divide 00F7 oslash 00F8 thorn 00FE Dcroat 0110 dcroat 0111 dmacron 0111 Hbar 0126 hbar 0127 dotlessi 0131 dotlessj 0237 IJ 0132 ij 0133
        kgreenlandic 0138 Ldot 013F ldot 0140 Lslash 0141 lslash 0142 napostrophe 0149 Eng 014A eng 014B OE 0152 oe 0153 Tbar 0166 tbar 0167 longs 017F florin 0192
        onedotenleader 2024 twodotenleader 2025 threequartersemdash 2014 figuredash 2012 colonmonetary 20A1 onefitted 0031 rupiah 20A8
        oneeighth 215B threeeighths 215C fiveeighths 215D seveneighths 215E onethird 2153 twothirds 2154
        circumflex 02C6 caron 02C7 breve 02D8 dotaccent 02D9 ring 02DA ogonek 02DB tilde 02DC hungarumlaut 02DD
        Alpha 0391 Beta 0392 Gamma 0393 Delta 0394 Epsilon 0395 Zeta 0396 Eta 0397 Theta 0398 Iota 0399 Kappa 039A Lambda 039B Mu 039C Nu 039D Xi 039E Omicron 039F Pi 03A0
        Rho 03A1 Sigma 03A3 Tau 03A4 Upsilon 03A5 Phi 03A6 Chi 03A7 Psi 03A8 Omega 03A9 alpha 03B1 beta 03B2 gamma 03B3 delta 03B4 epsilon 03B5 zeta 03B6 eta 03B7 theta 03B8
        iota 03B9 kappa 03BA lambda 03BB nu 03BD xi 03BE omicron 03BF pi 03C0 rho 03C1 sigma1 03C2 sigma 03C3 tau 03C4 upsilon 03C5 phi 03C6 chi 03C7 psi 03C8 omega 03C9
        theta1 03D1 Upsilon1 03D2 phi1 03D5 omega1 03D6
        endash 2013 emdash 2014 horizontalbar 2015 afii00208 2015 quoteleft 2018 quoteright 2019 quotesinglbase 201A quotereversed 201B quotedblleft 201C quotedblright 201D
        quotedblbase 201E dagger 2020 daggerdbl 2021 bullet 2022 ellipsis 2026 perthousand 2030 minute 2032 second 2033 guilsinglleft 2039 guilsinglright 203A fraction 2044
        Euro 20AC afii61352 2116 numero 2116 trademark 2122 Ifraktur 2111 weierstrass 2118 Rfraktur 211C aleph 2135 arrowleft 2190 arrowup 2191 arrowright 2192 arrowdown 2193
        arrowboth 2194 arrowupdn 2195 carriagereturn 21B5 arrowdblleft 21D0 arrowdblup 21D1 arrowdblright 21D2 arrowdbldown 21D3 arrowdblboth 21D4 universal 2200
        partialdiff 2202 existential 2203 emptyset 2205 gradient 2207 element 2208 notelement 2209 suchthat 220B product 220F summation 2211 asteriskmath 2217 radical 221A
        proportional 221D infinity 221E angle 2220 logicaland 2227 logicalor 2228 intersection 2229 union 222A integral 222B therefore 2234 similar 223C congruent 2245
        approxequal 2248 notequal 2260 equivalence 2261 lessequal 2264 greaterequal 2265 propersubset 2282 propersuperset 2283 notsubset 2284 reflexsubset 2286
        reflexsuperset 2287 circleplus 2295 circlemultiply 2297 perpendicular 22A5 dotmath 22C5 integraltp 2320 integralbt 2321 angleleft 2329 angleright 232A lozenge 25CA
        spade 2660 club 2663 heart 2665 diamond 2666 ff FB00 fi FB01 fl FB02 ffi FB03 ffl FB04 openbullet 25E6 filledbox 25A0 H22073 25A1 circle 25CB H18533 25CF triagup 25B2 triagdn 25BC
        afii10023 0401 afii10071 0451 afii10050 0490 afii10098 0491 afii10051 0402 afii10099 0452 afii10052 0403 afii10100 0453 afii10053 0404 afii10101 0454 afii10054 0405
        afii10102 0455 afii10055 0406 afii10103 0456 afii10056 0407 afii10104 0457 afii10057 0408 afii10105 0458 afii10058 0409 afii10106 0459 afii10059 040A afii10107 045A
        afii10060 040B afii10108 045B afii10061 040C afii10109 045C afii10062 040E afii10110 045E afii10145 040F afii10193 045F
        aacute 00E1 cacute 0107 eacute 00E9 gacute 01F5 iacute 00ED kacute 1E31 lacute 013A macute 1E3F nacute 0144 oacute 00F3 pacute 1E55 racute 0155 sacute 015B
        uacute 00FA wacute 1E83 yacute 00FD zacute 017A Aacute 00C1 Cacute 0106 Eacute 00C9 Gacute 01F4 Iacute 00CD Kacute 1E30 Lacute 0139 Macute 1E3E Nacute 0143
        Oacute 00D3 Pacute 1E54 Racute 0154 Sacute 015A Uacute 00DA Wacute 1E82 Yacute 00DD Zacute 0179 abreve 0103 ebreve 0115 gbreve 011F ibreve 012D obreve 014F
        ubreve 016D Abreve 0102 Ebreve 0114 Gbreve 011E Ibreve 012C Obreve 014E Ubreve 016C acaron 01CE ccaron 010D dcaron 010F ecaron 011B gcaron 01E7 hcaron 021F
        icaron 01D0 jcaron 01F0 kcaron 01E9 lcaron 013E ncaron 0148 ocaron 01D2 rcaron 0159 scaron 0161 tcaron 0165 ucaron 01D4 zcaron 017E Acaron 01CD Ccaron 010C
        Dcaron 010E Ecaron 011A Gcaron 01E6 Hcaron 021E Icaron 01CF Kcaron 01E8 Lcaron 013D Ncaron 0147 Ocaron 01D1 Rcaron 0158 Scaron 0160 Tcaron 0164 Ucaron 01D3
        Zcaron 017D ccedilla 00E7 dcedilla 1E11 ecedilla 0229 gcedilla 0123 hcedilla 1E29 kcedilla 0137 lcedilla 013C ncedilla 0146 rcedilla 0157 scedilla 015F tcedilla 0163
        Ccedilla 00C7 Dcedilla 1E10 Ecedilla 0228 Gcedilla 0122 Hcedilla 1E28 Kcedilla 0136 Lcedilla 013B Ncedilla 0145 Rcedilla 0156 Scedilla 015E Tcedilla 0162
        acircumflex 00E2 ccircumflex 0109 ecircumflex 00EA gcircumflex 011D hcircumflex 0125 icircumflex 00EE jcircumflex 0135 ocircumflex 00F4 scircumflex 015D
        ucircumflex 00FB wcircumflex 0175 ycircumflex 0177 zcircumflex 1E91 Acircumflex 00C2 Ccircumflex 0108 Ecircumflex 00CA Gcircumflex 011C Hcircumflex 0124
        Icircumflex 00CE Jcircumflex 0134 Ocircumflex 00D4 Scircumflex 015C Ucircumflex 00DB Wcircumflex 0174 Ycircumflex 0176 Zcircumflex 1E90 dcommaaccent 1E11
        ecommaaccent 0229 gcommaaccent 0123 hcommaaccent 1E29 kcommaaccent 0137 lcommaaccent 013C ncommaaccent 0146 rcommaaccent 0157 scommaaccent 0219 tcommaaccent 0163
        Dcommaaccent 1E10 Ecommaaccent 0228 Gcommaaccent 0122 Hcommaaccent 1E28 Kcommaaccent 0136 Lcommaaccent 013B Ncommaaccent 0145 Rcommaaccent 0156 Scommaaccent 0218
        Tcommaaccent 0162 adieresis 00E4 edieresis 00EB hdieresis 1E27 idieresis 00EF odieresis 00F6 tdieresis 1E97 udieresis 00FC wdieresis 1E85 xdieresis 1E8D
        ydieresis 00FF Adieresis 00C4 Edieresis 00CB Hdieresis 1E26 Idieresis 00CF Odieresis 00D6 Udieresis 00DC Wdieresis 1E84 Xdieresis 1E8C Ydieresis 0178 adotaccent 0227
        bdotaccent 1E03 cdotaccent 010B ddotaccent 1E0B edotaccent 0117 fdotaccent 1E1F gdotaccent 0121 hdotaccent 1E23 mdotaccent 1E41 ndotaccent 1E45 odotaccent 022F
        pdotaccent 1E57 rdotaccent 1E59 sdotaccent 1E61 tdotaccent 1E6B wdotaccent 1E87 xdotaccent 1E8B ydotaccent 1E8F zdotaccent 017C Adotaccent 0226 Bdotaccent 1E02
        Cdotaccent 010A Ddotaccent 1E0A Edotaccent 0116 Fdotaccent 1E1E Gdotaccent 0120 Hdotaccent 1E22 Idotaccent 0130 Mdotaccent 1E40 Ndotaccent 1E44 Odotaccent 022E
        Pdotaccent 1E56 Rdotaccent 1E58 Sdotaccent 1E60 Tdotaccent 1E6A Wdotaccent 1E86 Xdotaccent 1E8A Ydotaccent 1E8E Zdotaccent 017B agrave 00E0 egrave 00E8 igrave 00EC
        ngrave 01F9 ograve 00F2 ugrave 00F9 wgrave 1E81 ygrave 1EF3 Agrave 00C0 Egrave 00C8 Igrave 00CC Ngrave 01F8 Ograve 00D2 Ugrave 00D9 Wgrave 1E80 Ygrave 1EF2
        ohungarumlaut 0151 uhungarumlaut 0171 Ohungarumlaut 0150 Uhungarumlaut 0170 amacron 0101 emacron 0113 gmacron 1E21 imacron 012B omacron 014D umacron 016B ymacron 0233
        Amacron 0100 Emacron 0112 Gmacron 1E20 Imacron 012A Omacron 014C Umacron 016A Ymacron 0232 aogonek 0105 eogonek 0119 iogonek 012F oogonek 01EB uogonek 0173
        Aogonek 0104 Eogonek 0118 Iogonek 012E Oogonek 01EA Uogonek 0172 aring 00E5 uring 016F wring 1E98 yring 1E99 Aring 00C5 Uring 016E atilde 00E3 etilde 1EBD itilde 0129
        ntilde 00F1 otilde 00F5 utilde 0169 vtilde 1E7D ytilde 1EF9 Atilde 00C3 Etilde 1EBC Itilde 0128 Ntilde 00D1 Otilde 00D5 Utilde 0168 Vtilde 1E7C Ytilde 1EF8
        """
    );

    internal static string? ToText(string name)
    {
        // Everything after a dot is only a variant, and an underscore joins the parts of a ligature.
        var dot = name.IndexOf('.');
        if (dot > 0)
            name = name[..dot];
        if (!name.Contains('_') || name.Length == 1)
            return Single(name);

        var result = new StringBuilder();
        foreach (var part in name.Split('_'))
        {
            if (Single(part) is not { } text)
                return null;

            _ = result.Append(text);
        }

        return result.ToString();
    }

    /// <summary>The name of a letter with an accent or another special form; null for other characters.</summary>
    internal static string? ToName(char letter) =>
        // The fonts name the mark below every letter except c and s a comma.
        Names.Where(n => n.Value == letter.ToString())
            .Select(static n => n.Key)
            .OrderBy(static n => n.EndsWith("cedilla", StringComparison.Ordinal))
            .ThenBy(static n => n, StringComparer.Ordinal)
            .FirstOrDefault();

    private static string? Single(string name)
    {
        if (name.Length == 1 && char.IsAsciiLetter(name[0]))
            return name;
        if (Names.TryGetValue(name, out var known))
            return known;

        // The special forms of the expert fonts stand for the plain character.
        foreach (var form in (ReadOnlySpan<string>)["small", "oldstyle", "superior", "inferior"])
        {
            if (name.Length > form.Length && name.EndsWith(form, StringComparison.Ordinal))
                return Single(name[..^form.Length]) ?? Single(name[..^form.Length].ToLowerInvariant());
        }

        // uniXXXX holds UTF-16 units, uXXXX to uXXXXXX one code point.
        if (name.StartsWith("uni", StringComparison.Ordinal) && name.Length >= 7 && name.Length % 4 == 3 && ReadUnits(name.AsSpan(3)) is { } units)
            return units;
        if (name[0] == 'u' && name.Length is >= 5 and <= 7 && int.TryParse(name.AsSpan(1), NumberStyles.AllowHexSpecifier, null, out var codePoint) && Rune.TryCreate(codePoint, out var rune))
            return rune.ToString();

        // Russian letters, without io, which has a number of its own.
        if (name.Length != 9 || !name.StartsWith("afii100", StringComparison.Ordinal) || !int.TryParse(name.AsSpan(7), out var n))
            return null;

        return n switch
        {
            >= 17 and <= 49 => ((char)(0x410 + n - (n > 23 ? 18 : 17))).ToString(),
            >= 65 and <= 97 => ((char)(0x430 + n - (n > 71 ? 66 : 65))).ToString(),
            _ => null
        };
    }

    private static string? ReadUnits(ReadOnlySpan<char> hex)
    {
        var result = new StringBuilder();
        for (; hex.Length >= 4; hex = hex[4..])
        {
            if (!ushort.TryParse(hex[..4], NumberStyles.AllowHexSpecifier, null, out var unit))
                return null;

            _ = result.Append((char)unit);
        }

        return result.ToString();
    }

    private static FrozenDictionary<string, string> Parse(string table)
    {
        var tokens = table.Split((char[])[' ', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries);
        var result = new Dictionary<string, string>(tokens.Length / 2);
        for (var i = 0; i + 1 < tokens.Length; i += 2)
            result.Add(tokens[i], ((char)ushort.Parse(tokens[i + 1], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture)).ToString());
        return result.ToFrozenDictionary();
    }
}
