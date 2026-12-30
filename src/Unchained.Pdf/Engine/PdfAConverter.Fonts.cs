using System.Globalization;
using System.Text;
using Unchained.Pdf.Content;
using Unchained.Pdf.Core;
using Unchained.Pdf.Document;
using Unchained.Pdf.Engine.PageResources;

namespace Unchained.Pdf.Engine;

// Fonts: every font must be in the file, with the glyphs and widths that the text uses.
internal sealed partial class PdfAConverter
{
    private void FixFonts(List<PdfIndirectObject> objects, PdfDocumentCore core, Func<PdfObject, PdfIndirectReference> add)
    {
        var usage = FontUsage.Collect(core);
        // Fonts that are written inside the resources have no number, so what holds them is written again.
        var numbered = objects.Select(static o => o.Value).ToHashSet<PdfObject>(ReferenceEqualityComparer.Instance);
        var replaced = new Dictionary<PdfObject, PdfObject>(ReferenceEqualityComparer.Instance);
        foreach (var (font, glyphs) in usage.Glyphs)
        {
            if (!numbered.Contains(font) && !font.IsSubtype(PdfConstants.FontType3) && FontGlyphs.ProgramKey(FontGlyphs.Descriptor(core, font)) is null && Embed(usage.Font(font), glyphs, add) is { } embedded)
                replaced[font] = add(embedded);
        }

        for (var i = 0; i < objects.Count; i++)
        {
            if (replaced.Count > 0 && Swap(objects[i].Value, replaced) is var swapped && !ReferenceEquals(swapped, objects[i].Value))
                objects[i] = new PdfIndirectObject(objects[i].ObjectNumber, 0, swapped);
            if (objects[i].Value is not PdfDictionary font || !(font.IsType(PdfName.Font.Value) || font.IsSubtype(PdfConstants.FontType0)) || font.IsSubtype(PdfConstants.FontType3) || (font.GetName(PdfName.Subtype.Value) ?? string.Empty).StartsWith("CIDFont", StringComparison.Ordinal))
                continue;

            var glyphs = usage.Glyphs.GetValueOrDefault(font) ?? [];
            if (FontGlyphs.ProgramKey(FontGlyphs.Descriptor(core, font)) is null)
            {
                if (Embed(usage.Font(font), glyphs, add) is { } embedded)
                    objects[i] = new PdfIndirectObject(objects[i].ObjectNumber, 0, embedded);
            }
            else
                CompleteEmbedded(objects, core, usage.Font(font), font, glyphs, add);
        }
    }

    // Returns the same instance when it holds none of the old values.
    private static PdfObject Swap(PdfObject value, Dictionary<PdfObject, PdfObject> replaced)
    {
        if (replaced.TryGetValue(value, out var other))
            return other;

        switch (value)
        {
            case PdfStream s:
                return Swap(s.Dictionary, replaced) is PdfDictionary dict && !ReferenceEquals(dict, s.Dictionary) ? new PdfStream(dict, s.Data) : s;
            case PdfArray a:
                var elements = a.Elements.Select(e => Swap(e, replaced)).ToArray();
                return elements.Zip(a.Elements, ReferenceEquals).All(static same => same) ? a : new PdfArray(elements);
            case PdfDictionary d:
                var entries = d.Entries.ToDictionary(static e => e.Key, e => Swap(e.Value, replaced));
                return entries.All(e => ReferenceEquals(e.Value, d.Entries[e.Key])) ? d : new PdfDictionary(entries);
            default:
                return value;
        }
    }

    // The new font keeps the codes and the widths of the old one, so the pages and their layout stay as they are.
    private PdfDictionary? Embed(TextFont font, HashSet<TextFont.Glyph> glyphs, Func<PdfObject, PdfIndirectReference> add)
    {
        var fontName = font.BaseFont is [_, _, _, _, _, _, '+', .. var rest] ? rest : font.BaseFont;
        // shortcut: vertical text is left alone, support it when such a file turns up; it needs the vertical forms of the glyphs
        if (font.Vertical || !font.IsKnown || options.FindFont?.Invoke(fontName) is not { } data)
            return null;

        var program = SfntFont.TryRead(data) is { } read && read.CffProgram() is null ? read : throw new ArgumentException($"The font for {fontName} is no TrueType font.");
        var characters = program.Maps.Where(static m => m is { Platform: 0 } or { Platform: 3, Encoding: 1 or 10 }).MaxBy(static m => m.Glyphs.Count)?.Glyphs
                         ?? throw new ArgumentException($"The font for {fontName} has no Unicode character map.");

        var found = new Dictionary<TextFont.Glyph, int>();
        var widths = new Dictionary<int, double>();
        foreach (var glyph in glyphs)
        {
            var text = (font.SimpleEncoding?.Text((int)glyph.Code) ?? font.ToText(glyph))?.Normalize(NormalizationForm.FormC);
            if (text is null || !Rune.TryGetRuneAt(text, 0, out var rune) || rune.Utf16SequenceLength != text.Length || !characters.TryGetValue((uint)rune.Value, out var id))
                return null; // a missing glyph is not allowed either

            if (!widths.TryAdd(id, glyph.Width) && Math.Abs(widths[id] - glyph.Width) > 0.001)
                return null;

            found[glyph] = id;
        }

        var isSimple = font.SimpleEncoding is not null;
        var kept = program.Keep(widths.Keys.ToHashSet(), widths, isSimple ? found.ToDictionary(static g => g.Key.Code, static g => g.Value) : null);
        var name = EmbeddedFont.SubsetName(program, kept);
        var descriptor = EmbeddedFont.Descriptor(data, name, kept, false, add);
        var toUnicode = add(ContentRedactor.Compress(new PdfDictionary(), FontCleaner.WriteToUnicode(glyphs.Select(g => (g.Code, g.Length, font.ToText(g))))));
        var result = new Dictionary<string, PdfObject>
        {
            [PdfName.Type.Value] = PdfName.Font,
            [PdfName.Subtype.Value] = PdfName.Get(isSimple ? PdfConstants.FontTrueType : PdfConstants.FontType0),
            [PdfName.BaseFont.Value] = name,
            [PdfName.ToUnicode.Value] = toUnicode
        };
        if (isSimple)
        {
            // A symbolic font has no /Encoding; its codes are in the font file (ISO 19005-1 §6.3.7).
            var first = glyphs.Count > 0 ? glyphs.Min(static g => g.Code) : 0;
            var last = glyphs.Count > 0 ? glyphs.Max(static g => g.Code) : 0;
            var byCode = glyphs.ToDictionary(static g => g.Code, static g => g.Width);
            result[PdfName.FirstChar.Value] = new PdfInteger(first);
            result["LastChar"] = new PdfInteger(last);
            result[PdfName.Widths.Value] = new PdfArray([.. Enumerable.Range((int)first, (int)(last - first) + 1).Select(c => Width(byCode.GetValueOrDefault((uint)c)))]);
            result[PdfName.FontDescriptor.Value] = add(descriptor);
            return new PdfDictionary(result);
        }

        var system = new PdfDictionary(new Dictionary<string, PdfObject> { [PdfName.Registry.Value] = PdfString.FromText("Adobe"), [PdfName.Ordering.Value] = PdfString.FromText(PdfConstants.IdentityName), [PdfName.Supplement.Value] = new PdfInteger(0) });
        var map = FontCleaner.WriteCMap(
            "/CIDSystemInfo 3 dict dup begin /Registry (Adobe) def /Ordering (Identity) def /Supplement 0 def end def\n/CMapName /Codes-H def\n/CMapType 1 def\n/WMode 0 def\n",
            "cidchar",
            found.Select(static g => (g.Key.Code, g.Key.Length, g.Value.ToString(CultureInfo.InvariantCulture)))
        );
        result[PdfName.Encoding.Value] = add(
            ContentRedactor.Compress(new PdfDictionary(new Dictionary<string, PdfObject> { [PdfName.Type.Value] = PdfName.Get("CMap"), ["CMapName"] = PdfName.Get("Codes-H"), [PdfName.CIDSystemInfo.Value] = system, [PdfName.WMode.Value] = new PdfInteger(0) }), map)
        );
        if (IsPart1)
            descriptor = descriptor.With(PdfName.CIDSet.Value, add(CidSet(widths.Keys)));
        result[PdfName.DescendantFonts.Value] = new PdfArray(
            [
                add(
                    new PdfDictionary(
                        new Dictionary<string, PdfObject>
                        {
                            [PdfName.Type.Value] = PdfName.Font,
                            [PdfName.Subtype.Value] = PdfName.Get(PdfConstants.FontCidType2),
                            [PdfName.BaseFont.Value] = name,
                            [PdfName.CIDSystemInfo.Value] = system,
                            [PdfName.CIDToGIDMap.Value] = PdfName.Get(PdfConstants.IdentityName),
                            ["W"] = new PdfArray([.. widths.OrderBy(static w => w.Key).SelectMany(static w => (PdfObject[])[new PdfInteger(w.Key), new PdfArray([Width(w.Value)])])]),
                            [PdfName.FontDescriptor.Value] = add(descriptor)
                        }
                    )
                )
            ]
        );
        return new PdfDictionary(result);

        static PdfObject Width(double width) => new PdfReal(Math.Round(width * 1000, 3));
    }

    // Lists that PDF/A wants although ISO 32000-1 makes them optional.
    private void CompleteEmbedded(List<PdfIndirectObject> objects, PdfDocumentCore core, TextFont info, PdfDictionary font, HashSet<TextFont.Glyph> glyphs, Func<PdfObject, PdfIndirectReference> add)
    {
        var descriptor = FontGlyphs.Descriptor(core, font)!;
        var descendant = FontGlyphs.Descendant(core, font);
        if (descendant.IsSubtype(PdfConstants.FontCidType2) && descendant![PdfName.CIDToGIDMap] is null)
            Replace(objects, descendant, descendant.With(PdfName.CIDToGIDMap.Value, PdfName.Get(PdfConstants.IdentityName))); // the default (§9.7.4.2)
        if (!IsPart1 && ContentRedactor.Without(descriptor, "CIDSet", "CharSet") is { } shorter)
            Replace(objects, descriptor, shorter); // later parts do not need these lists, and forbid wrong ones (ISO 19005-2 §6.2.11.4.2)
        if (!IsPart1 || !FontGlyphs.IsSubset(core, font) || core.ResolveStream(descriptor[FontGlyphs.ProgramKey(descriptor)!]) is not { } stream)
            return;

        try
        {
            var data = core.DecodeStream(stream).ToArray();
            var cff = CffFont.TryRead(data);
            if (descendant is not null)
            {
                IEnumerable<int> present = [];
                if (cff is not null)
                    present = Enumerable.Range(0, cff.GlyphCount).Select(g => cff.IsCid ? cff.Cid(g) : g);
                else if (SfntFont.TryRead(data) is { } sfnt)
                {
                    present = core.ResolveAny(descendant[PdfName.CIDToGIDMap]) is PdfStream map && core.DecodeStream(map) is var ids
                        ? Enumerable.Range(0, ids.Length / 2).Where(c => sfnt.HasOutline((ids.Span[2 * c] << 8) | ids.Span[(2 * c) + 1]))
                        : Enumerable.Range(0, sfnt.GlyphCount).Where(sfnt.HasOutline);
                }

                Replace(objects, descriptor, descriptor.With(PdfName.CIDSet.Value, add(CidSet(present.Concat(glyphs.Select(static g => g.Cid))))));
            }
            else if (info.SimpleEncoding is not null && !font.IsSubtype(PdfConstants.FontTrueType))
            {
                var names = cff is { IsCid: false } ? Enumerable.Range(1, Math.Max(0, cff.GlyphCount - 1)).Select(cff.Name) : Type1Font.TryRead(data)?.GlyphNames.Where(static n => n != PdfConstants.GlyphNotDef);
                if (names is not null)
                    Replace(objects, descriptor, descriptor.With(PdfName.CharSet.Value, new PdfString(Encoding.Latin1.GetBytes(string.Concat(names.Order(StringComparer.Ordinal).Select(static n => "/" + n))))));
            }
        }
        catch (Exception e) when (e is ArgumentException or IndexOutOfRangeException or InvalidDataException or OverflowException or NotSupportedException or PdfException)
        {
            // a damaged font program stays, and the validation reports what is missing
        }
    }

    // One bit per CID, the first one in the highest bit (§9.8.3.1, Table 124).
    private static PdfStream CidSet(IEnumerable<int> cids)
    {
        var all = cids.Append(0).ToHashSet();
        var bits = new byte[(all.Max() / 8) + 1];
        foreach (var cid in all)
            bits[cid / 8] |= (byte)(0x80 >> (cid % 8));
        return ContentRedactor.Compress(new PdfDictionary(), bits);
    }

    // Does nothing for a dictionary that is not an object of its own.
    private static void Replace(List<PdfIndirectObject> objects, PdfObject old, PdfObject value)
    {
        var index = objects.FindIndex(o => ReferenceEquals(o.Value, old));
        if (index >= 0)
            objects[index] = new PdfIndirectObject(objects[index].ObjectNumber, 0, value);
    }
}
