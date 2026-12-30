using Unchained.Pdf.Core;

namespace Unchained.Pdf.Content;

/// <summary>The font dictionaries and strings for text that the library draws with the standard 14 fonts (ISO 32000-1 §9.6.2.2).</summary>
internal static class StandardFont
{
    /// <summary>A font without an embedded program. Text fonts use WinAnsiEncoding, the symbol fonts their own.</summary>
    internal static PdfDictionary Create(string baseFont)
    {
        var entries = new Dictionary<string, PdfObject>
        {
            [PdfName.Type.Value] = PdfName.Font,
            [PdfName.Subtype.Value] = PdfName.Type1,
            [PdfName.BaseFont.Value] = PdfName.Get(baseFont)
        };
        if (baseFont is not (PdfConstants.FontSymbol or PdfConstants.FontZapfDingbats))
            entries[PdfName.Encoding.Value] = PdfName.Get(PdfConstants.EncodingWinAnsi);
        return new PdfDictionary(entries);
    }

    /// <summary>The character codes of <paramref name="text" /> in the font that <see cref="Create" /> makes.</summary>
    /// <exception cref="PdfException">Thrown when the font has no such character.</exception>
    internal static byte[] Encode(string text, string baseFont)
    {
        var encoding = SimpleEncoding.ForStandardFont(baseFont);
        return encoding.Encode(text, out var missing)
               ?? throw new PdfException($"The font {baseFont} cannot show the character '{missing}' (U+{(missing!.Length == 2 ? char.ConvertToUtf32(missing, 0) : missing[0]):X4}).");
    }
}
