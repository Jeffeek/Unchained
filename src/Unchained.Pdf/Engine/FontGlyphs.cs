using Unchained.Pdf.Content;
using Unchained.Pdf.Core;
using Unchained.Pdf.Document;
using Unchained.Pdf.Engine.PageResources;

namespace Unchained.Pdf.Engine;

/// <summary>Finds the glyphs of an embedded font program that stand for the codes of a string (ISO 32000-1 §9.6.6, §9.7.4.2).</summary>
internal static class FontGlyphs
{
    internal static PdfDictionary? Descendant(PdfDocumentCore core, PdfDictionary font) =>
        core.ResolveAny(font[PdfName.DescendantFonts]) is PdfArray { Count: > 0 } a ? core.ResolveDict(a[0]) : null;

    internal static PdfDictionary? Descriptor(PdfDocumentCore core, PdfDictionary font) => core.ResolveDict((Descendant(core, font) ?? font)[PdfName.FontDescriptor]);

    internal static string? ProgramKey(PdfDictionary? descriptor) =>
        ((ReadOnlySpan<string>)[PdfName.FontFile.Value, PdfName.FontFile2.Value, "FontFile3"]).ToArray().FirstOrDefault(k => descriptor?[k] is not null);

    /// <summary>Whether the font is a part of a font, which has six capital letters in front of its name (§9.6.4).</summary>
    internal static bool IsSubset(PdfDocumentCore core, PdfDictionary font) =>
        ((ReadOnlySpan<string?>)[font.GetName(PdfName.BaseFont.Value), Descendant(core, font)?.GetName(PdfName.BaseFont.Value), Descriptor(core, font)?.GetName(PdfName.FontName.Value)])
        .ToArray().Any(HasTag);

    internal static bool HasTag(string? name) => name is [_, _, _, _, _, _, '+', ..] && name.AsSpan(0, 6).IndexOfAnyExceptInRange('A', 'Z') < 0;

    /// <summary>
    ///     Whether the font draws every character of <paramref name="codes" />. A subset may lack a glyph, whatever its
    ///     encoding says. A font without a program that can be read counts as complete, unless it is a subset.
    /// </summary>
    internal static bool HasAll(PdfDocumentCore core, TextFont font, ReadOnlySpan<byte> codes)
    {
        var descriptor = Descriptor(core, font.Dictionary!);
        if (ProgramKey(descriptor) is not { } key || core.ResolveStream(descriptor![key]) is not { } stream)
            return !IsSubset(core, font.Dictionary!);

        var glyphs = new HashSet<TextFont.Glyph>();
        for (var at = 0; at < codes.Length;)
        {
            var glyph = font.Next(codes[at..]);
            _ = glyphs.Add(glyph);
            at += glyph.Length;
        }

        try
        {
            var data = core.DecodeStream(stream).ToArray();
            if (CffFont.TryRead(data) is { } cff)
                return glyphs.All(g => FindInCff(cff, font, [g]).Any(i => i > 0 && (IsBlank(g) || cff.HasOutline(i))));
            if (SfntFont.TryRead(data) is { } sfnt)
                return glyphs.All(g => FindInSfnt(core, sfnt, font, [g]).Any(i => i > 0 && (IsBlank(g) || sfnt.HasOutline(i))));
            if (Type1Font.TryRead(data) is { } type1)
                return glyphs.All(g => Names(type1.GlyphNames, font, [g]).Any());
        }
        catch (Exception e) when (e is ArgumentException or IndexOutOfRangeException or InvalidDataException or OverflowException or NotSupportedException or PdfException)
        {
            // as for a program of an unknown kind
        }

        return !IsSubset(core, font.Dictionary!);

        bool IsBlank(TextFont.Glyph glyph) => string.IsNullOrWhiteSpace(font.ToText(glyph));
    }

    internal static IEnumerable<int> FindInCff(CffFont program, TextFont font, HashSet<TextFont.Glyph> glyphs)
    {
        if (font.SimpleEncoding is null)
        {
            var cids = glyphs.Select(static g => g.Cid).ToHashSet();
            return Enumerable.Range(0, program.GlyphCount).Where(g => cids.Contains(program.IsCid ? program.Cid(g) : g));
        }

        if (program.IsCid)
            return glyphs.Select(static g => (int)g.Code);

        var byName = new Dictionary<string, int>();
        for (var g = 0; g < program.GlyphCount; g++)
            _ = byName.TryAdd(program.Name(g), g);
        var named = Names(byName.Keys, font, glyphs).Select(n => byName[n]).ToHashSet();
        // Codes that lead to no name use the table of the program itself.
        return named.Concat(glyphs.Where(g => !Names(byName.Keys, font, [g]).Any()).Select(g => program.EncodedGlyph((int)g.Code)));
    }

    // The names in the program that stand for the characters.
    internal static IEnumerable<string> Names(IReadOnlyCollection<string> all, TextFont font, IEnumerable<TextFont.Glyph> glyphs)
    {
        var encoding = font.SimpleEncoding!;
        foreach (var glyph in glyphs)
        {
            var code = (int)glyph.Code;
            if (encoding.Name(code) is { } name && all.Contains(name))
            {
                yield return name;
                continue;
            }

            if (encoding.Text(code) is { } text)
            {
                foreach (var same in all.Where(n => GlyphNames.ToText(n) == text))
                    yield return same;
            }
        }
    }

    internal static IEnumerable<int> FindInSfnt(PdfDocumentCore core, SfntFont program, TextFont font, HashSet<TextFont.Glyph> glyphs)
    {
        if (font.SimpleEncoding is { } encoding)
            return program.CffProgram() is { } inner && CffFont.TryRead(inner) is { } named
                ? FindInCff(named, font, glyphs).Concat(glyphs.SelectMany(g => program.Find((int)g.Code, encoding.Name((int)g.Code), encoding.Text((int)g.Code))))
                : glyphs.SelectMany(g => program.Find((int)g.Code, encoding.Name((int)g.Code), encoding.Text((int)g.Code)));

        if (program.CffProgram() is { } bare && CffFont.TryRead(bare) is { } cff)
            return FindInCff(cff, font, glyphs);

        var map = core.ResolveStream(Descendant(core, font.Dictionary!)?[PdfName.CIDToGIDMap]) is { } stream ? core.DecodeStream(stream) : default;
        return glyphs.Select(g => map.IsEmpty ? g.Cid : (2 * g.Cid) + 1 < map.Length ? (map.Span[2 * g.Cid] << 8) | map.Span[(2 * g.Cid) + 1] : 0);
    }
}
