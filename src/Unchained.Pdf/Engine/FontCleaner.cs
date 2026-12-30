using System.Globalization;
using System.Text;
using Unchained.Pdf.Content;
using Unchained.Pdf.Core;
using Unchained.Pdf.Document;
using Unchained.Pdf.Engine.PageResources;
using Unchained.Pdf.Models;

namespace Unchained.Pdf.Engine;

/// <summary>
///     Removes the letters that a redaction took off the pages from the fonts too. A subset font holds only the
///     letters that the document shows (ISO 32000-1 §9.6.4), so its outlines, names and widths would tell which ones were removed.
/// </summary>
internal sealed partial class FontCleaner
{
    private readonly PdfDocumentCore _core;
    private readonly List<(int Number, PdfDictionary Dict)> _fonts;
    private readonly Dictionary<int, PdfObject> _changed = [];
    private readonly FontUsage _usage;

    private FontCleaner(PdfDocumentCore core, FontUsage usage, List<(int Number, PdfDictionary Dict)> fonts)
    {
        _core = core;
        _usage = usage;
        _fonts = fonts;
    }

    /// <summary>Returns the new values of the objects that still told about characters that only <paramref name="before" /> shows.</summary>
    internal static Dictionary<int, PdfObject> Clean(PdfDocumentCore before, PdfDocumentCore after, FontUsage usage)
    {
        var old = FontUsage.Collect(before);
        var numbers = new Dictionary<PdfDictionary, int>(ReferenceEqualityComparer.Instance);
        foreach (var (number, dict) in FontObjects(before))
            numbers[dict] = number;

        var cleaner = new FontCleaner(after, usage, FontObjects(after));
        foreach (var (dict, glyphs) in old.Glyphs)
        {
            if (!numbers.TryGetValue(dict, out var number))
            {
                // shortcut: a subset font that is no object of its own is refused, give it a number if such files turn up
                if (FontGlyphs.IsSubset(before, dict) && glyphs.Except(usage.Glyphs.Where(g => g.Key.GetName(PdfName.BaseFont.Value) == dict.GetName(PdfName.BaseFont.Value)).SelectMany(static g => g.Value)).Any())
                    throw new PdfException($"Redaction cannot remove the letters from the font {old.Font(dict).BaseFont}, which is stored inside another object. The document was not changed.");
                continue;
            }

            var font = cleaner._fonts.Find(f => f.Number == number).Dict;
            if (font is not null && glyphs.Except(cleaner.Shown(font)).Any())
                cleaner.CleanFont(number, font);
        }

        return cleaner._changed;
    }

    private static List<(int Number, PdfDictionary Dict)> FontObjects(PdfDocumentCore core) =>
        [.. core.CollectObjects().Where(static o => o.Value is PdfDictionary d && (d.IsType(PdfName.Font.Value) || d.IsSubtype(PdfConstants.FontType0) || d.IsSubtype(PdfConstants.FontType3))).Select(static o => (o.ObjectNumber, (PdfDictionary)o.Value))];

    private HashSet<TextFont.Glyph> Shown(PdfDictionary font) => _usage.Glyphs.GetValueOrDefault(font) ?? [];

    // Everything that is shown with the fonts that refer to the same object.
    private IEnumerable<(PdfDictionary Font, HashSet<TextFont.Glyph> Glyphs)> Sharing(PdfObject? value, Func<PdfDictionary, PdfObject?> select) =>
        _fonts.Where(f => value is PdfIndirectReference r ? r.Equals(select(f.Dict)) : ReferenceEquals(select(f.Dict), value)).Select(f => (f.Dict, Shown(f.Dict)));

    private void CleanFont(int number, PdfDictionary font)
    {
        var glyphs = Shown(font);
        var info = _usage.Font(font);
        var isSubset = FontGlyphs.IsSubset(_core, font);
        var entries = new Dictionary<string, PdfObject>(font.Entries);

        if (font[PdfName.ToUnicode] is { } toUnicode && _core.ResolveAny(toUnicode) is PdfStream texts)
        {
            var all = Sharing(toUnicode, static f => f[PdfName.ToUnicode]).SelectMany(static f => f.Glyphs).ToHashSet();
            var cleaned = ContentRedactor.Compress(ContentRedactor.Without(texts.Dictionary, PdfName.Filter.Value, PdfName.DecodeParms.Value, PdfName.Length.Value) ?? texts.Dictionary, WriteToUnicode(all.Select(g => (g.Code, g.Length, info.MappedText(g)))));
            Put(toUnicode, cleaned);
        }

        if (font.IsSubtype(PdfConstants.FontType3))
            CleanType3(font, info, glyphs, entries);
        if (_core.ResolveDict(font[PdfName.Encoding]) is { } encoding && encoding[PdfName.Differences] is not null)
            entries[PdfName.Encoding.Value] = new PdfDictionary(new Dictionary<string, PdfObject>(encoding.Entries) { [PdfName.Differences.Value] = WriteDifferences(info, glyphs) });
        if (isSubset)
        {
            if (font[PdfName.Widths] is not null)
                WriteWidths(_core, font, glyphs, entries);
            if (FontGlyphs.Descendant(_core, font) is { } descendant)
                CleanDescendant(font, descendant, info, glyphs, entries);
            CleanProgram(font);
        }

        _changed[number] = new PdfDictionary(entries);
    }

    private void Put(PdfObject? where, PdfObject value)
    {
        if (where is not PdfIndirectReference reference)
            throw new PdfException("a stream is not an object of its own.");

        _changed[reference.ObjectNumber] = value;
    }

    // ── Font dictionaries ─────────────────────────────────────────────────────────

    internal static byte[] WriteToUnicode(IEnumerable<(uint Code, int Length, string? Text)> glyphs) =>
        WriteCMap(
            "/CMapName /Adobe-Identity-UCS def\n/CMapType 2 def\n",
            "bfchar",
            glyphs.Where(static g => g.Text is not null).Select(static g => (g.Code, g.Length, $"<{Convert.ToHexString(Encoding.BigEndianUnicode.GetBytes(g.Text!))}>"))
        );

    /// <summary>A character map that gives each code its own value (§9.7.5.4, §9.10.3).</summary>
    internal static byte[] WriteCMap(string header, string kind, IEnumerable<(uint Code, int Length, string Value)> codes)
    {
        var known = codes.Distinct().OrderBy(static g => g.Length).ThenBy(static g => g.Code).ToList();
        var result = new StringBuilder("/CIDInit /ProcSet findresource begin\n12 dict begin\nbegincmap\n").Append(header);
        foreach (var size in known.GroupBy(static g => g.Length))
        {
            var (low, high) = (0u, 0u);
            for (var shift = 0; shift < size.Key * 8; shift += 8)
            {
                low |= size.Min(g => (g.Code >> shift) & 0xFF) << shift;
                high |= size.Max(g => (g.Code >> shift) & 0xFF) << shift;
            }

            _ = result.Append(CultureInfo.InvariantCulture, $"1 begincodespacerange\n<{Hex(low, size.Key)}> <{Hex(high, size.Key)}>\nendcodespacerange\n");
        }

        foreach (var chunk in known.Chunk(100)) // the limit of one block
        {
            _ = result.Append(CultureInfo.InvariantCulture, $"{chunk.Length} begin{kind}\n");
            foreach (var (code, length, value) in chunk)
                _ = result.Append(CultureInfo.InvariantCulture, $"<{Hex(code, length)}> {value}\n");
            _ = result.Append(CultureInfo.InvariantCulture, $"end{kind}\n");
        }

        return Encoding.ASCII.GetBytes(result.Append("endcmap\nCMapName currentdict /CMap defineresource pop\nend\nend\n").ToString());

        static string Hex(uint code, int length) => code.ToString($"X{length * 2}", CultureInfo.InvariantCulture);
    }

    private static PdfArray WriteDifferences(TextFont font, HashSet<TextFont.Glyph> glyphs)
    {
        var result = new List<PdfObject>();
        foreach (var code in glyphs.Select(static g => (int)g.Code).Distinct().Order())
        {
            if (font.SimpleEncoding?.Name(code) is { } name)
                result.AddRange([new PdfInteger(code), PdfName.Get(name)]);
        }

        return new PdfArray(result);
    }

    private static void WriteWidths(PdfDocumentCore core, PdfDictionary font, HashSet<TextFont.Glyph> glyphs, Dictionary<string, PdfObject> entries)
    {
        var old = core.ResolveAny(font[PdfName.Widths]) as PdfArray;
        var oldFirst = core.ResolveAny(font[PdfName.FirstChar]).ReadInt();
        var codes = glyphs.Select(static g => (int)g.Code).ToHashSet();
        var first = codes.Count > 0 ? codes.Min() : 0;
        var last = codes.Count > 0 ? codes.Max() : 0;
        entries[PdfName.FirstChar.Value] = new PdfInteger(first);
        entries["LastChar"] = new PdfInteger(last);
        entries[PdfName.Widths.Value] = new PdfArray([.. Enumerable.Range(first, last - first + 1).Select(c => codes.Contains(c) && c - oldFirst is >= 0 and var i && i < old?.Count ? old[i] : new PdfInteger(0))]);
    }

    private void CleanType3(PdfDictionary font, TextFont info, HashSet<TextFont.Glyph> glyphs, Dictionary<string, PdfObject> entries)
    {
        if (_core.ResolveDict(font[PdfName.CharProcs]) is not { } procedures)
            return;

        var names = glyphs.Select(g => info.SimpleEncoding!.Name((int)g.Code)).ToHashSet();
        entries[PdfName.CharProcs.Value] = new PdfDictionary(procedures.Entries.Where(e => names.Contains(e.Key)).ToDictionary());
    }

    private void CleanDescendant(PdfDictionary font, PdfDictionary descendant, TextFont info, HashSet<TextFont.Glyph> own, Dictionary<string, PdfObject> entries)
    {
        var holder = (_core.ResolveAny(font[PdfName.DescendantFonts]) as PdfArray)![0];
        var glyphs = holder is PdfIndirectReference
            ? Sharing(holder, f => (_core.ResolveAny(f[PdfName.DescendantFonts]) as PdfArray)?.Elements.FirstOrDefault()).SelectMany(static f => f.Glyphs).ToHashSet()
            : own;
        var cids = glyphs.Select(static g => g.Cid).Distinct().Order().ToList();

        var changed = new Dictionary<string, PdfObject>(descendant.Entries);
        if (descendant["W"] is not null)
            changed["W"] = new PdfArray([.. cids.Where(info.CidWidths!.ContainsKey).SelectMany(cid => (PdfObject[])[new PdfInteger(cid), new PdfArray([new PdfReal(info.CidWidths![cid])])])]);
        if (descendant["W2"] is not null)
            changed["W2"] = new PdfArray(
                [
                    .. cids.Where(info.Verticals.ContainsKey).SelectMany(cid => (PdfObject[])
                        [new PdfInteger(cid), new PdfArray([new PdfReal(info.Verticals[cid].Advance), new PdfReal(info.Verticals[cid].X), new PdfReal(info.Verticals[cid].Y)])]
                    )
                ]
            );

        if (_core.ResolveAny(descendant[PdfName.CIDToGIDMap]) is PdfStream map)
        {
            var all = Sharing(descendant[PdfName.CIDToGIDMap], f => FontGlyphs.Descendant(_core, f)?[PdfName.CIDToGIDMap]).SelectMany(static f => f.Glyphs).Select(static g => g.Cid).ToHashSet();
            var data = _core.DecodeStream(map).ToArray();
            for (var cid = 0; (2 * cid) + 1 < data.Length; cid++)
            {
                if (!all.Contains(cid))
                    data.AsSpan(2 * cid, 2).Clear();
            }

            Put(descendant[PdfName.CIDToGIDMap], WithData(map, data));
        }

        if (holder is PdfIndirectReference reference)
            _changed[reference.ObjectNumber] = new PdfDictionary(changed);
        else
            entries[PdfName.DescendantFonts.Value] = new PdfArray([new PdfDictionary(changed)]);
    }

    // ── Font programs ─────────────────────────────────────────────────────────────

    private void CleanProgram(PdfDictionary font)
    {
        var descriptor = FontGlyphs.Descriptor(_core, font);
        var key = FontGlyphs.ProgramKey(descriptor);
        if (key is null || _core.ResolveStream(descriptor![key]) is not { } stream)
            return;

        var users = Sharing(descriptor[key], f => FontGlyphs.Descriptor(_core, f) is { } other && FontGlyphs.ProgramKey(other) is { } at ? other[at] : null).ToList();
        byte[]? cleaned = null;
        int[] lengths = [];
        var names = new HashSet<string>();
        try
        {
            var data = _core.DecodeStream(stream).ToArray();
            if (CffFont.TryRead(data) is { } cff)
            {
                var kept = users.SelectMany(u => FontGlyphs.FindInCff(cff, _usage.Font(u.Font), u.Glyphs)).ToHashSet();
                cleaned = cff.Keep(kept);
                if (!cff.IsCid)
                    names.UnionWith(kept.Select(cff.Name));
            }
            else if (SfntFont.TryRead(data) is { } sfnt)
            {
                cleaned = sfnt.Keep(users.SelectMany(u => FontGlyphs.FindInSfnt(_core, sfnt, _usage.Font(u.Font), u.Glyphs)).ToHashSet());
                lengths = [cleaned.Length];
            }
            else if (Type1Font.TryRead(data) is { } type1)
            {
                names.UnionWith(users.SelectMany(u => FontGlyphs.Names(type1.GlyphNames, _usage.Font(u.Font), u.Glyphs)));
                (cleaned, lengths) = type1.Keep(names);
            }
        }
        catch (Exception e) when (e is ArgumentException or IndexOutOfRangeException or InvalidDataException or OverflowException or NotSupportedException or KeyNotFoundException)
        {
            throw NotCleaned(font, e);
        }

        var entries = ContentRedactor.Without(stream.Dictionary, "Length1", "Length2", "Length3") ?? stream.Dictionary;
        Put(
            descriptor[key],
            WithData(
                new PdfStream(new PdfDictionary(entries.Entries.Concat(lengths.Select(static (l, i) => KeyValuePair.Create($"Length{i + 1}", (PdfObject)new PdfInteger(l)))).ToDictionary()), default),
                cleaned ?? throw NotCleaned(font, null)
            )
        );

        // The lists of glyphs in the descriptor (§9.8, Tables 122 and 124).
        if (descriptor[PdfName.CharSet] is not null)
        {
            var charSet = new PdfString(Encoding.Latin1.GetBytes(string.Concat(names.Where(static n => n != PdfConstants.GlyphNotDef).Order(StringComparer.Ordinal).Select(static n => "/" + n))));
            Put((FontGlyphs.Descendant(_core, font) ?? font)[PdfName.FontDescriptor], new PdfDictionary(new Dictionary<string, PdfObject>(descriptor.Entries) { [PdfName.CharSet.Value] = charSet }));
        }

        if (_core.ResolveStream(descriptor[PdfName.CIDSet]) is { } cidSet)
        {
            var bits = new byte[_core.DecodeStream(cidSet).Length];
            foreach (var cid in users.SelectMany(static u => u.Glyphs).Select(static g => g.Cid).Append(0).Where(c => c / 8 < bits.Length))
                bits[cid / 8] |= (byte)(0x80 >> (cid % 8));
            Put(descriptor[PdfName.CIDSet], WithData(cidSet, bits));
        }
    }

    private PdfException NotCleaned(PdfDictionary font, Exception? reason) => new(
        $"Redaction cannot remove the letters from the embedded font {_usage.Font(font).BaseFont}: {reason?.Message ?? "its format is not known"}. The document was not changed.",
        reason!
    );

    private static PdfStream WithData(PdfStream stream, byte[] data) =>
        ContentRedactor.Compress(ContentRedactor.Without(stream.Dictionary, PdfName.Filter.Value, PdfName.DecodeParms.Value, PdfName.Length.Value) ?? stream.Dictionary, data);
}
