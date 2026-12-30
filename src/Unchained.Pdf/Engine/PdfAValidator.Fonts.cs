using System.Text;
using Unchained.Pdf.Content;
using Unchained.Pdf.Core;
using Unchained.Pdf.Document;
using Unchained.Pdf.Engine.PageResources;
using Unchained.Pdf.Models;

namespace Unchained.Pdf.Engine;

// Fonts: embedded, described consistently, and complete for the text that is shown (ISO 19005-1 §6.3, ISO 19005-2 §6.2.11).
internal static partial class PdfAValidator
{
    // One unit of the thousand, and the rounding of the floating point numbers.
    private const double WidthTolerance = 1.0001;

    private static readonly HashSet<string> Standard14 =
    [
        with(StringComparer.Ordinal),
        "Courier", "Courier-Bold", "Courier-Oblique", "Courier-BoldOblique", "Helvetica", "Helvetica-Bold", "Helvetica-Oblique", "Helvetica-BoldOblique",
        "Times-Roman", "Times-Bold", "Times-Italic", "Times-BoldItalic", "Symbol", "ZapfDingbats"
    ];

    // §6.3.5 — a part of a font has to list the characters that it holds.
    private static void CheckSubsetLists(PdfDocumentCore core, ICollection<PdfAViolation> v)
    {
        foreach (var obj in core.CollectObjects())
        {
            if (obj.Value is not PdfDictionary font || !(font.IsSubtype(PdfConstants.FontType0) || font.IsSubtype("Type1")) || !FontGlyphs.IsSubset(core, font) || FontGlyphs.Descriptor(core, font) is not { } descriptor)
                continue;

            var key = font.IsSubtype(PdfConstants.FontType0) ? "CIDSet" : "CharSet";
            if (descriptor[key] is null)
                v.Add(E("6.3.5", $"The descriptor of the font subset {font.GetName(PdfName.BaseFont.Value)} has no /{key}.", obj.ObjectNumber));
        }
    }

    private static void CheckFontsEmbedded(PdfDocumentCore core, FontUsage usage, ICollection<PdfAViolation> v)
    {
        // Text of rendering mode 3 needs no font program (§6.3.4).
        var painted = usage.Painted.Select(static p => (PdfObject)p.Font).ToHashSet(ReferenceEqualityComparer.Instance);
        // Fonts that are no objects of their own are found by their use.
        var numbered = core.CollectObjects().Select(static o => o.Value).ToHashSet<PdfObject>(ReferenceEqualityComparer.Instance);
        foreach (var font in usage.Glyphs.Keys.Where(f => painted.Contains(f) && !numbered.Contains(f) && !f.IsSubtype(PdfConstants.FontType3) && FontGlyphs.ProgramKey(FontGlyphs.Descriptor(core, f)) is null))
            v.Add(E("6.3.3", $"Font '{font.GetName(PdfName.BaseFont.Value) ?? "(unnamed)"}' is not embedded."));

        // Not used, so they need no file: fonts that only the form keeps for later (/DR), and fonts of invisible text.
        var unused = new HashSet<PdfObject>(ReferenceEqualityComparer.Instance);
        var defaults = core.ResolveDict(core.ResolveDict(core.Catalog[PdfName.AcroForm])?[PdfName.DR]);
        foreach (var font in core.ResolveDict(defaults?[PdfName.Font])?.Entries.Values.Select(core.ResolveDict).OfType<PdfDictionary>() ?? [])
            Add(unused, font);
        foreach (var (font, glyphs) in usage.Glyphs)
        {
            if (glyphs.Count > 0)
                Add(unused, font);
        }

        var used = new HashSet<PdfObject>(ReferenceEqualityComparer.Instance);
        foreach (var font in painted.Cast<PdfDictionary>())
            Add(used, font);
        unused.ExceptWith(used);

        foreach (var obj in core.CollectObjects())
        {
            var dict = obj.Value as PdfDictionary ?? (obj.Value as PdfStream)?.Dictionary;
            if (dict is null || dict.GetName(PdfName.Type.Value) != PdfName.Font.Value || unused.Contains(dict))
                continue;

            var subtype = dict.GetName(PdfName.Subtype.Value);
            if (subtype is PdfConstants.FontType0 or PdfConstants.FontType3)
                continue; // the descendant font counts, or the font has procedures and no file

            var baseName = dict.GetName(PdfName.BaseFont.Value);
            var descriptor = core.ResolveAs<PdfDictionary>(dict[PdfName.FontDescriptor]);
            if (descriptor is null)
                v.Add(E("6.3.3", $"Font '{baseName ?? "(unnamed)"}' (obj {obj.ObjectNumber}) is missing /FontDescriptor.", obj.ObjectNumber));
            else if (FontGlyphs.ProgramKey(descriptor) is null)
            {
                v.Add(
                    E(
                        "6.3.3",
                        $"Font '{baseName ?? "(unnamed)"}' (obj {obj.ObjectNumber}) is not embedded. " +
                        "All fonts — including Standard 14 — must be embedded in PDF/A-1.",
                        obj.ObjectNumber
                    )
                );
            }
        }

        return;

        void Add(HashSet<PdfObject> set, PdfDictionary font)
        {
            _ = set.Add(font);
            if (FontGlyphs.Descendant(core, font) is { } descendant)
                _ = set.Add(descendant);
        }
    }

    private static void CheckUsedFonts(PdfDocumentCore core, FontUsage usage, bool isPart1, ICollection<PdfAViolation> v)
    {
        foreach (var (font, glyphs) in usage.Glyphs)
        {
            var name = font.GetName(PdfName.BaseFont.Value) ?? "(unnamed)";
            try
            {
                CheckUsedFont(core, usage, font, glyphs, name, isPart1, v);
            }
            catch (Exception e) when (e is PdfException or ArgumentException or IndexOutOfRangeException or InvalidDataException or OverflowException or KeyNotFoundException or NotSupportedException)
            {
                v.Add(E("6.3.3", $"The font {name} is damaged: {e.Message}"));
            }
        }
    }

    private static void CheckUsedFont(PdfDocumentCore core, FontUsage usage, PdfDictionary font, HashSet<TextFont.Glyph> glyphs, string name, bool isPart1, ICollection<PdfAViolation> v)
    {
        CheckFontDictionary(core, font, isPart1, v);
        if (font.IsSubtype(PdfConstants.FontType3))
        {
            CheckType3Widths(core, usage, font, glyphs, name, v);
            return;
        }

        var descriptor = FontGlyphs.Descriptor(core, font);
        var key = FontGlyphs.ProgramKey(descriptor);
        var stream = key is null ? null : core.ResolveStream(descriptor![key]);
        var composite = font.IsSubtype(PdfConstants.FontType0);
        if (composite)
            CheckCompositeFont(core, font, stream is not null && glyphs.Any(g => usage.Painted.Contains((font, g.Code))), isPart1, v);
        if (stream is null)
            return;

        if (core.ResolveAny(stream.Dictionary[PdfName.Subtype]) is PdfName { Value: var kind } && !(kind is "Type1C" or "CIDFontType0C" || (kind == "OpenType" && !isPart1)))
        {
            v.Add(E("6.3.2", $"The font file of {name} has the subtype /{kind}, which is not permitted."));
            return; // the glyphs of a file of the wrong kind do not count
        }

        var data = core.DecodeStream(stream).ToArray();
        var sfnt = SfntFont.TryRead(data);
        var cff = CffFont.TryRead(sfnt?.CffProgram() ?? data);
        if (!composite && font.IsSubtype(PdfConstants.FontTrueType))
            CheckTrueTypeEncoding(core, font, descriptor!, sfnt, isPart1, v);

        var program = new FontProgram(core, usage.Font(font), sfnt, cff, sfnt is null && cff is null ? Type1Font.TryRead(data) : null);
        if (!program.IsKnown)
            return;

        CheckGlyphs(usage, font, glyphs, program, name, isPart1, v);
        if (FontGlyphs.IsSubset(core, font))
            CheckSubsetContent(core, font, descriptor!, glyphs, program, name, isPart1, v);
    }

    // §6.3.6 — a Type 3 glyph states its width with d0 or d1 (ISO 32000-1 §9.6.5).
    private static void CheckType3Widths(PdfDocumentCore core, FontUsage usage, PdfDictionary font, HashSet<TextFont.Glyph> glyphs, string name, ICollection<PdfAViolation> v)
    {
        var info = usage.Font(font);
        var procedures = core.ResolveDict(font[PdfName.CharProcs]);
        var scale = core.ResolveAny(font[PdfName.FontMatrix]).ReadDoubleArray() is { Length: >= 6 } matrix ? matrix[0] : FontConstants.Type3DefaultMatrixScale;
        foreach (var glyph in glyphs)
        {
            if (!usage.Painted.Contains((font, glyph.Code)) || info.SimpleEncoding?.Name((int)glyph.Code) is not { } code || core.ResolveStream(procedures?[code]) is not { } procedure)
                continue;

            if (ContentStreamParser.Parse(core.DecodeStream(procedure)).FirstOrDefault() is { Name: "d0" or "d1", Operands: [var width, ..] } &&
                Math.Abs((width.ReadIntOrReal() * scale) - glyph.Width) * 1000 > WidthTolerance)
            {
                v.Add(E("6.3.6", $"The width of code {glyph.Code} of {name} differs between the PDF and its glyph procedure."));
                return;
            }
        }
    }

    // §6.3.5, §6.3.6, ISO 19005-2 §6.2.11.8 — every glyph is there, has the stated width, and is not .notdef.
    private static void CheckGlyphs(FontUsage usage, PdfDictionary font, HashSet<TextFont.Glyph> glyphs, FontProgram program, string name, bool isPart1, ICollection<PdfAViolation> v)
    {
        uint? missing = null, wrong = null;
        var undefined = false;
        foreach (var glyph in glyphs)
        {
            var found = program.Find(glyph);
            undefined |= !isPart1 && found.NotDef;
            if (!usage.Painted.Contains((font, glyph.Code)))
                continue;

            if (!found.Present)
                missing ??= glyph.Code;
            else if (!program.HasWidth(glyph, found.Glyph))
                wrong ??= glyph.Code;
        }

        if (missing is not null)
            v.Add(E("6.3.5", $"The font file of {name} lacks the glyph of code {missing}, which the text shows."));
        if (wrong is not null)
            v.Add(E("6.3.6", $"The width of code {wrong} of {name} differs between the PDF and the font file."));
        if (undefined)
            v.Add(E("6.2.11.8", $"Text shows the .notdef glyph of {name}."));
    }

    // Part 1 wants the used characters listed (§6.3.5); part 2 wants a list that is there to be exact (§6.2.11.4.2).
    private static void CheckSubsetContent(
        PdfDocumentCore core,
        PdfDictionary font,
        PdfDictionary descriptor,
        HashSet<TextFont.Glyph> glyphs,
        FontProgram program,
        string name,
        bool isPart1,
        ICollection<PdfAViolation> v
    )
    {
        var rule = isPart1 ? "6.3.5" : "6.2.11.4.2";
        if (font.IsSubtype(PdfConstants.FontType0))
        {
            if (core.ResolveStream(descriptor[PdfName.CIDSet]) is not { } stream)
                return;

            var bits = core.DecodeStream(stream).Span;
            var listed = new HashSet<int>();
            for (var cid = 1; cid < bits.Length * 8; cid++)
            {
                if ((bits[cid / 8] & (0x80 >> (cid % 8))) != 0)
                    _ = listed.Add(cid);
            }

            var complete = isPart1 ? glyphs.All(g => g.Cid == 0 || listed.Contains(g.Cid)) : listed.SetEquals(program.Cids().Where(static c => c > 0));
            if (!complete)
                v.Add(E(rule, $"The /CIDSet of {name} does not list the glyphs of the font."));
        }
        else if (!font.IsSubtype(PdfConstants.FontTrueType) && core.ResolveAny(descriptor[PdfName.CharSet]) is PdfString set)
        {
            var listed = Encoding.Latin1.GetString(set.Bytes.Span).Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet(StringComparer.Ordinal);
            _ = listed.Remove(PdfConstants.GlyphNotDef);
            var complete = isPart1
                ? glyphs.All(g => program.Name(g) is not { } used || used == PdfConstants.GlyphNotDef || listed.Contains(used))
                : listed.SetEquals(program.Names().Where(static n => n != PdfConstants.GlyphNotDef));
            if (!complete)
                v.Add(E(rule, $"The /CharSet of {name} does not list the glyphs of the font."));
        }
    }

    // §6.3.2 — the entries that a font dictionary must have.
    private static void CheckFontDictionary(PdfDocumentCore core, PdfDictionary font, bool isPart1, ICollection<PdfAViolation> v)
    {
        var name = (core.ResolveAny(font[PdfName.BaseFont]) as PdfName)?.Value;
        var subtype = (core.ResolveAny(font[PdfName.Subtype]) as PdfName)?.Value;
        if ((core.ResolveAny(font[PdfName.Type]) as PdfName)?.Value != PdfName.Font.Value || subtype is not ("Type1" or "MMType1" or PdfConstants.FontTrueType or PdfConstants.FontType3 or PdfConstants.FontType0) || (name is null && subtype != PdfConstants.FontType3))
            v.Add(E("6.3.2", $"The font {name ?? "(unnamed)"} lacks a valid /Type, /Subtype or /BaseFont."));
        if (subtype == PdfConstants.FontType0 || (name is not null && Standard14.Contains(name)))
            return;

        var first = core.ResolveAny(font[PdfName.FirstChar]);
        var last = core.ResolveAny(font["LastChar"]);
        if (first is not PdfInteger from || last is not PdfInteger to || core.ResolveAny(font[PdfName.Widths]) is not PdfArray widths || widths.Count != to.Value - from.Value + 1)
            v.Add(E("6.3.2", $"The font {name ?? "(unnamed)"} needs /FirstChar, /LastChar and /Widths with one width for each of these codes."));
    }

    // §6.3.3 — CID fonts and their CMaps.
    private static void CheckCompositeFont(PdfDocumentCore core, PdfDictionary font, bool isPainted, bool isPart1, ICollection<PdfAViolation> v)
    {
        var name = font.GetName(PdfName.BaseFont.Value) ?? "(unnamed)";
        var descendant = FontGlyphs.Descendant(core, font);
        if (isPainted && descendant.IsSubtype(PdfConstants.FontCidType2) && descendant![PdfName.CIDToGIDMap] is null)
            v.Add(E("6.3.3.2", $"The CIDFontType2 of {name} has no /CIDToGIDMap."));

        var encoding = core.ResolveAny(font[PdfName.Encoding]);
        if (encoding is PdfName predefined)
        {
            if (!IsPermittedCMap(predefined.Value))
                v.Add(E("6.3.3.3", $"The CMap /{predefined.Value} of {name} has to be embedded."));
            return;
        }

        if (encoding is not PdfStream map)
            return;

        var system = core.ResolveDict(descendant?[PdfName.CIDSystemInfo]);
        var mapped = core.ResolveDict(map.Dictionary[PdfName.CIDSystemInfo]);
        if (Text(system, "Registry") is not { } registry || registry != Text(mapped, "Registry") || Text(system, "Ordering") != Text(mapped, "Ordering") ||
            (!isPart1 && core.ResolveAny(system?[PdfName.Supplement]).ReadInt() > core.ResolveAny(mapped?[PdfName.Supplement]).ReadInt()))
            v.Add(E("6.3.3.1", $"The /CIDSystemInfo of the font {name} and of its CMap do not match."));

        if (!isPart1 && core.ResolveAny(map.Dictionary["UseCMap"]) is { } parent &&
            (parent as PdfName ?? (parent as PdfStream)?.Dictionary["CMapName"] as PdfName) is { } used && !IsPermittedCMap(used.Value))
            v.Add(E("6.3.3.3", $"The CMap of {name} builds on /{used.Value}, which is no predefined CMap."));

        var mode = 0L;
        var largest = 0L;
        foreach (var op in ContentStreamParser.Parse(core.DecodeStream(map)))
        {
            var o = op.Operands;
            if (op.Name == "def" && o is [PdfName { Value: "WMode" }, PdfInteger written])
                mode = written.Value;
            for (var i = 0; op.Name == "endcidchar" && i + 1 < o.Count; i += 2)
                largest = Math.Max(largest, (o[i + 1] as PdfInteger)?.Value ?? 0);
            for (var i = 0; op.Name == "endcidrange" && i + 2 < o.Count; i += 3)
            {
                if (o[i] is PdfString low && o[i + 1] is PdfString high && o[i + 2] is PdfInteger cid)
                    largest = Math.Max(largest, cid.Value + Code(high) - Code(low));
            }
        }

        if (mode != core.ResolveAny(map.Dictionary[PdfName.WMode]).ReadInt())
            v.Add(E("6.3.3.3", $"The /WMode of the CMap of {name} differs from the one inside it."));
        if (largest > 65535)
            v.Add(E("6.1.12", $"The CMap of {name} has a CID above 65535."));
        return;

        bool IsPermittedCMap(string cmap) => cmap is PdfConstants.EncodingIdentityH or PdfConstants.EncodingIdentityV || (!isPart1 && PredefinedCMaps.Get(cmap) is not null);

        string? Text(PdfDictionary? dict, string key) => (core.ResolveAny(dict?[key]) as PdfString)?.ToText();

        static long Code(PdfString code)
        {
            var value = 0L;
            foreach (var b in code.Bytes.Span)
                value = (value << 8) | b;
            return value;
        }
    }

    // §6.3.7 (part 2: §6.2.11.6) — how a TrueType font finds its glyphs.
    private static void CheckTrueTypeEncoding(PdfDocumentCore core, PdfDictionary font, PdfDictionary descriptor, SfntFont? program, bool isPart1, ICollection<PdfAViolation> v)
    {
        var name = font.GetName(PdfName.BaseFont.Value);
        var encoding = core.ResolveAny(font[PdfName.Encoding]);
        var symbolMap = program?.Maps.Any(static m => m is { Platform: 3, Encoding: 0 }) == true;
        if ((core.ResolveAny(descriptor[PdfName.Flags]).ReadInt() & 4) != 0)
        {
            if (encoding is not null and not PdfNull)
                v.Add(E("6.3.7", $"The symbolic TrueType font {name} must not have /Encoding."));
            if (program is not null && program.Maps.Count != 1 && (isPart1 || !symbolMap))
                v.Add(E("6.3.7", $"The file of the symbolic TrueType font {name} needs exactly one character map."));
            return;
        }

        var dict = encoding as PdfDictionary;
        var baseName = (encoding as PdfName ?? core.ResolveAny(dict?["BaseEncoding"]) as PdfName)?.Value;
        var differences = core.ResolveAny(dict?[PdfName.Differences]) as PdfArray;
        if (baseName is not ("MacRomanEncoding" or PdfConstants.EncodingWinAnsi) ||
            (differences is not null && (isPart1 || differences.Elements.Select(core.ResolveAny).OfType<PdfName>().Any(static n => n.Value != PdfConstants.GlyphNotDef && GlyphNames.ToText(n.Value) is null))))
            v.Add(E("6.3.7", $"The TrueType font {name} needs /MacRomanEncoding or /WinAnsiEncoding, without other names."));
        if (!isPart1 && program is not null && program.Maps.Count <= (symbolMap ? 1 : 0))
            v.Add(E("6.3.7", $"The file of the TrueType font {name} has no character map for text."));
    }

    // The glyphs of one embedded program, found by the rules of ISO 32000-1 §9.6.6 and §9.7.4.2.
    private sealed class FontProgram
    {
        private readonly TextFont _font;
        private readonly SfntFont? _sfnt;
        private readonly CffFont? _cff;
        private readonly Type1Font? _type1;
        private readonly Dictionary<string, int> _names = new(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _byText = new(StringComparer.Ordinal);
        private readonly Dictionary<int, int> _cids = [];
        private readonly ReadOnlyMemory<byte> _cidToGid;

        internal FontProgram(PdfDocumentCore core, TextFont font, SfntFont? sfnt, CffFont? cff, Type1Font? type1)
        {
            (_font, _sfnt, _cff, _type1) = (font, sfnt, cff, type1);
            if (cff is not null)
            {
                for (var g = 0; g < cff.GlyphCount; g++)
                {
                    if (cff.IsCid)
                        _ = _cids.TryAdd(cff.Cid(g), g);
                    else
                        _ = _names.TryAdd(cff.Name(g), g);
                }
            }
            else if (sfnt is not null && font.SimpleEncoding is null && core.ResolveStream(FontGlyphs.Descendant(core, font.Dictionary!)?[PdfName.CIDToGIDMap]) is { } map)
                _cidToGid = core.DecodeStream(map);

            foreach (var glyphName in type1?.GlyphNames ?? [])
                _ = _names.TryAdd(glyphName, 0);
            foreach (var glyphName in _names.Keys)
            {
                if (GlyphNames.ToText(glyphName) is { } text)
                    _ = _byText.TryAdd(text, glyphName);
            }
        }

        internal bool IsKnown => _sfnt is not null || _cff is not null || _type1 is not null;

        /// <summary>The name that a code of a font with names stands for, or null.</summary>
        internal string? Name(TextFont.Glyph glyph)
        {
            if (_font.SimpleEncoding is not { } encoding)
                return null;

            var code = (int)glyph.Code;
            // A base encoding tells the character only; then the name is the one in the program that stands for it.
            return encoding.Name(code) ?? (encoding.Text(code) is { } text && _byText.TryGetValue(text, out var same) ? same
                : _cff is { IsCid: false } && _cff.EncodedGlyph(code) is var g and > 0 ? _cff.Name(g) : null);
        }

        internal IEnumerable<string> Names() => _names.Keys;

        /// <summary>The CIDs that the program has a glyph for.</summary>
        internal IEnumerable<int> Cids()
        {
            if (_cff is { IsCid: true })
                return _cids.Keys;

            var map = _cidToGid;
            return map.IsEmpty
                ? Enumerable.Range(0, _cff?.GlyphCount ?? _sfnt!.GlyphCount)
                : Enumerable.Range(0, map.Length / 2).Where(c => Mapped(c) > 0);
        }

        internal (int Glyph, bool Present, bool NotDef) Find(TextFont.Glyph glyph)
        {
            if (_font.SimpleEncoding is not { } encoding)
            {
                if (_cff is { IsCid: true })
                    return _cids.TryGetValue(glyph.Cid, out var found) ? (found, true, glyph.Cid == 0) : (0, false, true);

                var id = _cidToGid.IsEmpty ? glyph.Cid : Mapped(glyph.Cid);
                return (id, id < (_cff?.GlyphCount ?? _sfnt?.GlyphCount ?? 0), id == 0);
            }

            var code = (int)glyph.Code;
            if (_cff is null && _type1 is null)
            {
                var id = _sfnt!.Find(code, encoding.Name(code), encoding.Text(code)).FirstOrDefault(g => g > 0 && g < _sfnt.GlyphCount);
                return (id, id > 0, id == 0);
            }

            var name = Name(glyph);
            return name is not null && _names.TryGetValue(name, out var named) ? (named, true, name == PdfConstants.GlyphNotDef) : (0, false, true);
        }

        // Whether the width that the PDF states is the one of the program, within one unit of the thousand (§6.3.6).
        internal bool HasWidth(TextFont.Glyph glyph, int found)
        {
            var stated = glyph.Width * 1000;
            var code = (int)glyph.Code;
            // A program may map one character in several ways; any of them may be the one that counts.
            if (_cff is null && _type1 is null && _font.SimpleEncoding is { } encoding)
                return _sfnt!.Find(code, encoding.Name(code), encoding.Text(code)).Any(g => g > 0 && g < _sfnt.GlyphCount && Math.Abs((_sfnt.Advance(g) * 1000) - stated) <= WidthTolerance);

            var width = _cff is not null ? _cff.Width(found) : _type1 is not null ? _type1.Width(Name(glyph)!) : _sfnt!.Advance(found) * 1000;
            return width is not { } own || Math.Abs(own - stated) <= WidthTolerance;
        }

        private int Mapped(int cid) => (2 * cid) + 1 < _cidToGid.Length ? (_cidToGid.Span[2 * cid] << 8) | _cidToGid.Span[(2 * cid) + 1] : 0;
    }
}
