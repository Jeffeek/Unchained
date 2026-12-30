namespace Unchained.Pdf.Content;

// The advance widths, which the /Widths of a PDF font have to agree with (ISO 19005-1 §6.3.6).
internal sealed partial class CffFont
{
    private const int DefaultWidthOperator = 20;
    private const int NominalWidthOperator = 21;
    private const int FontMatrixOperator = 0xC07;

    private LocalFont[]? _locals;
    private byte[]? _fontOf;

    /// <summary>The width of a glyph in thousandths of the font size, or null when it cannot be told.</summary>
    internal double? Width(int glyph)
    {
        // shortcut: a font with a matrix of its own is not measured, as the real numbers of a dictionary are not read
        if (glyph >= GlyphCount || _top.Exists(static e => e.Operator == FontMatrixOperator))
            return null;

        _locals ??= _fontDicts.Count > 0
            ? Enumerable.Range(0, _fontDicts.Count).Select(i => new LocalFont(this, ReadDict(_fontDicts[i]))).ToArray()
            : [new LocalFont(this, _top)];
        _fontOf ??= _fontDicts.Count > 0 ? ReadFdSelect() : new byte[GlyphCount];
        var local = _locals[_fontOf[glyph]];
        var settings = local.Dict.Find(static e => e.Operator == PrivateOperator)?.Values is [var size, var offset] && size > 0 ? ReadDict(((int)offset, (int)size)) : [];
        var width = OwnWidth(_charStrings[glyph], local, [], 0) ?? double.NaN;
        return double.IsNaN(width) ? Setting(DefaultWidthOperator) : Setting(NominalWidthOperator) + width;

        double Setting(int op) => settings.Find(e => e.Operator == op)?.Values is [var value] ? value : 0;
    }

    // The width is an extra operand in front of those of the first operator that clears the stack (Type 2 charstrings, §3.1).
    // NaN: there is none. Null: a subroutine ended before such an operator.
    private double? OwnWidth((int Start, int Length) range, LocalFont local, List<double> stack, int depth)
    {
        if (depth > 10)
            return double.NaN;

        for (var i = range.Start; i < range.Start + range.Length;)
        {
            var b = _data[i++];
            if (b is 28 or >= 32)
            {
                stack.Add(ReadNumber(b, ref i, true));
                continue;
            }

            switch (b)
            {
                case 10 or 29 when stack.Count > 0:
                    var subrs = b == 10 ? local.Subrs : _globalSubrs;
                    var number = (int)stack[^1] + (subrs.Count < 1240 ? 107 : subrs.Count < 33900 ? 1131 : 32768);
                    stack.RemoveAt(stack.Count - 1);
                    if (OwnWidth(subrs[number], local, stack, depth + 1) is { } found)
                        return found;
                break;
                case 11:
                    return null;
                default:
                    var extra = b switch
                    {
                        4 or 22 => stack.Count > 1, // vmoveto, hmoveto
                        21 => stack.Count > 2, // rmoveto
                        14 => stack.Count is 1 or 5, // endchar
                        _ => stack.Count % 2 == 1 // stems and masks
                    };
                    return extra ? stack[0] : double.NaN;
            }
        }

        return double.NaN;
    }
}
