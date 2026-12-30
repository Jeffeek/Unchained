using System.Buffers;
using System.Globalization;
using Unchained.Pdf.Content;

namespace Unchained.Pdf.Engine;

/// <summary>
///     Low-level PDF content stream builder. Writes operands and operator keywords
///     directly into an <see cref="ArrayBufferWriter{T}" /> without intermediate allocations.
/// </summary>
internal sealed class ContentStreamWriter(IBufferWriter<byte> buffer)
{
    // Writes "value ". A PDF number has no exponent (§7.3.3).
    internal void Float(float v)
    {
        WriteAscii(v.ToString("0.######", CultureInfo.InvariantCulture));
        buffer.Write(" "u8);
    }

    // Writes "value " (integer, followed by a space).
    internal void Int(int v)
    {
        WriteAscii(v.ToString(CultureInfo.InvariantCulture));
        buffer.Write(" "u8);
    }

    // Writes "/name " including the leading slash.
    internal void Name(string name)
    {
        buffer.Write("/"u8);
        WriteAscii(name);
        buffer.Write(" "u8);
    }

    // Writes "(escaped text) " for a standard font as StandardFont creates it; throws when the font has no such character.
    internal void LiteralString(string text, string fontName = PdfConstants.FontHelvetica) => LiteralString(StandardFont.Encode(text, fontName));

    // Writes "(escaped codes) " as a PDF literal string operand.
    internal void LiteralString(ReadOnlySpan<byte> codes)
    {
        buffer.Write("("u8);
        foreach (var b in codes)
        {
            if (b is (byte)'(' or (byte)')' or (byte)'\\' or (byte)'\r')
                buffer.Write("\\"u8);

            buffer.GetSpan(1)[0] = b == '\r' ? (byte)'r' : b;
            buffer.Advance(1);
        }

        buffer.Write(") "u8);
    }

    // Writes "1 0 0 1 x y Tm\n" — moves the text position without scaling or rotating.
    internal void TextAt(float x, float y)
    {
        Float(1);
        Float(0);
        Float(0);
        Float(1);
        Float(x);
        Float(y);
        Op("Tm"u8);
    }

    // Writes "keyword\n" — the operator keyword followed by a newline.
    internal void Op(ReadOnlySpan<byte> keyword)
    {
        buffer.Write(keyword);
        buffer.Write("\n"u8);
    }

    // Writes "/tag <</MCID n>> BDC\n" — begins a marked-content sequence with an MCID property list.
    // Used for tagged PDF (ISO 32000-1 §14.6): every logical content unit is wrapped in BDC/EMC.
    // <paramref name="tag"/> must be a standard structure type name (e.g. "P", "H1", "Figure").
    // <paramref name="mcid"/> is the marked-content identifier; must be unique per page.
    internal void MarkedContentBegin(string tag, int mcid)
    {
        buffer.Write("/"u8);
        WriteAscii(tag);
        buffer.Write(" <<"u8);
        buffer.Write("/MCID "u8);
        WriteAscii(mcid.ToString(CultureInfo.InvariantCulture));
        buffer.Write(">> BDC\n"u8);
    }

    // Writes "EMC\n" — ends a marked-content sequence opened by MarkedContentBegin.
    internal void MarkedContentEnd() => buffer.Write("EMC\n"u8);

    private void WriteAscii(string s)
    {
        // ASCII range is identical to Latin-1 for printable chars; float/int strings
        // only contain ASCII digits, '.', '-', 'E', and 'G' format chars.
        var span = buffer.GetSpan(s.Length);
        for (var i = 0; i < s.Length; i++)
            span[i] = (byte)s[i];
        buffer.Advance(s.Length);
    }
}
