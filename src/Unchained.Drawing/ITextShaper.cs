namespace Unchained.Drawing;

/// <summary>Chooses and places the glyphs of a run of text, as scripts that join or reorder letters need it.</summary>
public interface ITextShaper
{
    /// <summary>Shapes text that runs in one direction.</summary>
    /// <param name="font">A TrueType or OpenType file.</param>
    /// <param name="text">The run, in logical order.</param>
    /// <param name="isRightToLeft">The direction of the run. When true, brackets and other such characters are mirrored.</param>
    /// <returns>The glyphs from left to right.</returns>
    IReadOnlyList<ShapedGlyph> Shape(ReadOnlyMemory<byte> font, string text, bool isRightToLeft);
}

/// <summary>A glyph of shaped text. Lengths are in thousandths of the font size.</summary>
/// <param name="GlyphId">The number of the glyph in the font; 0 when the font lacks the character.</param>
/// <param name="Advance">How far the next glyph is to the right.</param>
/// <param name="OffsetX">How far the glyph is drawn to the right of its place.</param>
/// <param name="OffsetY">How far the glyph is drawn above the baseline.</param>
/// <param name="Cluster">
///     The index in the text of the first character that the glyph shows. Glyphs that show the same characters have the
///     same index.
/// </param>
public readonly record struct ShapedGlyph(int GlyphId, double Advance, double OffsetX, double OffsetY, int Cluster);
