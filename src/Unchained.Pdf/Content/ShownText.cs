using System.Text;
using Unchained.Drawing.Primitives;
using Unchained.Pdf.Core;

namespace Unchained.Pdf.Content;

/// <summary>A glyph on a page: its text, and where it starts and ends.</summary>
// ReSharper disable BadListLineBreaks
internal readonly record struct ShownGlyph(string Text, (double X, double Y) Start, (double X, double Y) End, double Size, bool IsRemoved);
// ReSharper restore BadListLineBreaks

/// <summary>Puts glyphs together to text and finds terms in it.</summary>
internal static class ShownText
{
    /// <summary>
    ///     The text of the glyphs in the order they are drawn, with a space for a gap and a line break for a new line,
    ///     and the number of the glyph for every character of it.
    /// </summary>
    internal static (string Text, List<int> Glyphs) Join(IReadOnlyList<ShownGlyph> glyphs, bool onlyRemoved = false)
    {
        var text = new StringBuilder();
        var numbers = new List<int>();
        ShownGlyph? last = null;
        for (var i = 0; i < glyphs.Count; i++)
        {
            var glyph = glyphs[i];
            if (onlyRemoved && !glyph.IsRemoved)
                continue;

            if (last is { } before)
            {
                var gap = Vector2D.Distance(before.End.X, before.End.Y, glyph.Start.X, glyph.Start.Y);
                if (gap > 0.2 * glyph.Size)
                {
                    _ = text.Append(gap > 2 * glyph.Size ? '\n' : ' ');
                    numbers.Add(i);
                }
            }

            _ = text.Append(glyph.Text);
            numbers.AddRange(Enumerable.Repeat(i, glyph.Text.Length));
            last = glyph;
        }

        return (text.ToString(), numbers);
    }

    /// <summary>Finds a term as whole words. Case, white space and ligatures make no difference.</summary>
    internal static List<(int Start, int End)> Find(string text, string term)
    {
        var result = new List<(int Start, int End)>();
        var (folded, positions) = Fold(text);
        foreach (var wanted in ((ReadOnlySpan<string>)[term, TextExtractor.ToLogicalOrder(term)]).ToArray().Select(static t => Fold(t).Text).Distinct().Where(static t => t.Length > 0))
        {
            for (var at = folded.IndexOf(wanted, StringComparison.Ordinal); at >= 0; at = folded.IndexOf(wanted, at + 1, StringComparison.Ordinal))
            {
                var (start, end) = (positions[at], positions[at + wanted.Length - 1] + 1);
                if (!(start > 0 && IsWord(text[start - 1]) && IsWord(text[start])) && !(end < text.Length && IsWord(text[end - 1]) && IsWord(text[end])) &&
                    (result.Count == 0 || start >= result[^1].End))
                    result.Add((start, end));
            }
        }

        result.Sort();
        return result;

        // Chinese and Japanese are written without spaces, so a word can start anywhere.
        static bool IsWord(char c) => char.IsLetterOrDigit(c) && c < '\u2E80';
    }

    private static (string Text, List<int> Positions) Fold(string text)
    {
        var result = new StringBuilder(text.Length);
        var positions = new List<int>(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            if (char.IsWhiteSpace(text[i]) || text[i] == '\u00AD')
                continue;

            // Ligatures and full-width letters.
            var part = text[i] is >= '\uFB00' and <= '\uFB06' or >= '\uFF01' and <= '\uFF5E' ? Nfkc.Normalize(text[i].ToString()) : text[i].ToString();
            _ = result.Append(part.ToUpperInvariant());
            positions.AddRange(Enumerable.Repeat(i, part.Length));
        }

        return (result.ToString(), positions);
    }
}
