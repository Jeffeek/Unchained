using System.Globalization;
using System.Text;
using Unchained.Drawing;
using Unchained.Pdf.Core;
using Unchained.Pdf.Document;

namespace Unchained.Pdf.Engine;

// Text of scripts that need a shaper: the order of the runs (UAX #9), the glyphs, and their places.
internal sealed partial class FieldAppearance
{
    // Only the font of the caller can be shaped: the fonts of a form have lost the tables for it, or never had them.
    private static FieldAppearance? SelectShaped(PdfDocumentCore core, string key, IReadOnlyList<string> lines, (EmbeddedFont Font, PdfIndirectReference Reference)? spare)
    {
        if (spare is not { Font.Shaper: not null } s)
            return null;

        var result = new FieldAppearance(core, key + "Spare", s.Reference, s.Font, true);
        foreach (var line in lines)
        {
            var paragraph = Bidi.Resolve(Printable(line));
            if (result.Shape(paragraph, 0, paragraph.Text.Length).Exists(static g => g.Glyph.GlyphId == 0))
                return null; // the font lacks a character
        }

        return result;
    }

    // Line breaks, tabs and the like are shown as spaces, as without a shaper.
    private static string Printable(string text) =>
        text.Any(char.IsControl) ? string.Create(text.Length, text, static (span, source) =>
        {
            for (var i = 0; i < span.Length; i++)
                span[i] = char.IsControl(source[i]) ? ' ' : source[i];
        }) : text;

    // Each line as a part of its paragraph, which sets the direction of the line (UAX #9, 3.4).
    private List<(Bidi.Paragraph Paragraph, int Start, int Length)> Place(IReadOnlyList<string> source, double size, double room, bool wraps)
    {
        var result = new List<(Bidi.Paragraph, int, int)>();
        foreach (var text in source)
        {
            var paragraph = Bidi.Resolve(Printable(text));
            if (!wraps)
            {
                result.Add((paragraph, 0, text.Length));
                continue;
            }

            var at = 0;
            foreach (var line in Wrap([text], size, room))
            {
                var start = text.IndexOf(line, at, StringComparison.Ordinal);
                result.Add((paragraph, start, line.Length));
                at = start + line.Length;
            }
        }

        return result;
    }

    // The glyphs of a line from left to right, each with the text that it shows.
    private List<(ShapedGlyph Glyph, string? Text)> Shape(Bidi.Paragraph paragraph, int start, int length)
    {
        var result = new List<(ShapedGlyph, string?)>();
        foreach (var run in paragraph.Runs(start, length))
            result.AddRange(Shape(paragraph.Text.Substring(run.Start, run.Length), run.IsRightToLeft));
        return result;
    }

    // For /ToUnicode: a ligature shows several characters, and of several glyphs for some characters, each shows its own.
    private List<(ShapedGlyph Glyph, string? Text)> Shape(string run, bool isRightToLeft)
    {
        var glyphs = _embedded!.Shape(run, isRightToLeft);
        var starts = glyphs.Select(static g => g.Cluster).Distinct().Order().ToList();
        var result = glyphs.Select(static g => (Glyph: g, Text: (string?)null)).ToList();
        foreach (var cluster in glyphs.Select(static (g, i) => (g.Cluster, Index: i)).GroupBy(static g => g.Cluster, static g => g.Index))
        {
            var next = starts.BinarySearch(cluster.Key) + 1;
            var part = run[cluster.Key..(next < starts.Count ? starts[next] : run.Length)];
            var indexes = cluster.ToList();
            var rest = part.EnumerateRunes().Where(static r => Rune.GetUnicodeCategory(r) != UnicodeCategory.Format).ToList();
            if (indexes.Count == 1)
            {
                if (rest.Count > 0)
                    result[indexes[0]] = (glyphs[indexes[0]], part);
                continue;
            }

            foreach (var i in indexes)
            {
                var own = rest.FindIndex(r => _embedded.Glyph(r) == glyphs[i].GlyphId);
                if (own < 0)
                    continue;
                result[i] = (glyphs[i], rest[own].ToString());
                rest.RemoveAt(own);
            }

            if (rest.Count > 0 && indexes.FindIndex(i => result[i].Text is null) is var free and >= 0)
                result[indexes[free]] = (glyphs[indexes[free]], string.Concat(rest));
        }

        return result;
    }

    // The grapheme clusters of a line from left to right.
    private static List<(string Text, bool IsRightToLeft)> Graphemes(Bidi.Paragraph paragraph, int start, int length)
    {
        var starts = StringInfo.ParseCombiningCharacters(paragraph.Text.Substring(start, length));
        var result = new List<(string, bool)>(starts.Length);
        foreach (var run in paragraph.Runs(start, length))
        {
            var inRun = new List<(string, bool)>();
            for (var i = 0; i < starts.Length; i++)
            {
                var at = start + starts[i];
                if (at >= run.Start && at < run.Start + run.Length)
                    inRun.Add((paragraph.Text[at..(start + (i + 1 < starts.Length ? starts[i + 1] : length))], run.IsRightToLeft));
            }

            if (run.IsRightToLeft)
                inRun.Reverse();
            result.AddRange(inRun);
        }

        return result;
    }

    // In units of the font size.
    private static double Width(List<(ShapedGlyph Glyph, string? Text)> glyphs) => glyphs.Sum(static g => g.Glyph.Advance) / 1000;

    // TJ moves the glyphs along the line, Ts above and below it (§9.4.3).
    private void ShowGlyphs(ContentStreamWriter w, List<(ShapedGlyph Glyph, string? Text)> glyphs, double size)
    {
        var (shift, rise) = (0.0, 0.0); // what is still to move left, in thousandths; how far the baseline is raised
        w.Op("["u8);
        foreach (var (glyph, text) in glyphs)
        {
            if (glyph.OffsetY != rise)
            {
                rise = glyph.OffsetY;
                w.Op("] TJ"u8);
                w.Float((float)(rise * size / 1000));
                w.Op("Ts ["u8);
            }

            shift -= glyph.OffsetX;
            if (Math.Abs(shift) >= 0.001)
                w.Float((float)Math.Round(shift, 3));

            var code = _embedded!.Use(glyph.GlyphId, text);
            w.LiteralString([(byte)(code >> 8), (byte)code]);
            shift = glyph.OffsetX + _embedded.Width(glyph.GlyphId) - glyph.Advance;
        }

        w.Op("] TJ"u8);
        if (rise != 0)
            w.Op("0 Ts"u8);
    }
}
