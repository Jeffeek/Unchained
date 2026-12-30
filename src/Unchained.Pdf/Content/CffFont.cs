using System.Buffers.Binary;
using System.Text;

namespace Unchained.Pdf.Content;

/// <summary>
///     Reads the glyph list and the encoding of a CFF font program, and can write it back without some of its
///     glyphs (Adobe Technical Notes #5176 and #5177).
/// </summary>
internal sealed partial class CffFont
{
    // Operators of a DICT; two-byte operators have 12 in the high byte.
    private const int CharsetOperator = 15;
    private const int EncodingOperator = 16;
    private const int CharStringsOperator = 17;
    private const int PrivateOperator = 18;
    private const int SubrsOperator = 19;
    private const int RosOperator = 0xC1E;
    private const int FdArrayOperator = 0xC24;
    private const int FdSelectOperator = 0xC25;

    // Operators whose operand is the number of a string: version to Weight, Copyright, PostScript, BaseFontName and FontName.
    private static readonly int[] StringOperators = [0, 1, 2, 3, 4, 0xC00, 0xC15, 0xC16, 0xC26, RosOperator];

    private readonly Index _charStrings;
    private readonly int[] _charset;
    private readonly byte[] _data;
    private readonly byte[] _encoding = [];
    private readonly Index _fontDicts;
    private readonly Index _globalSubrs;
    private readonly Index _names;
    private readonly Index _strings;
    private readonly Index _tops;
    private readonly List<Entry> _top;

    private CffFont(byte[] data)
    {
        _data = data;
        _names = new Index(data, data[2]);
        _tops = new Index(data, _names.End);
        _strings = new Index(data, _tops.End);
        _globalSubrs = new Index(data, _strings.End);
        _top = ReadDict(_tops[0]);
        _charStrings = new Index(data, Offset(CharStringsOperator) ?? throw new InvalidDataException("no CharStrings"));
        IsCid = _top.Exists(static e => e.Operator == RosOperator);
        if (Offset(FdArrayOperator) is { } fdArray)
            _fontDicts = new Index(data, fdArray);

        _charset = ReadCharset(Offset(CharsetOperator) ?? 0, out _);
        if (IsCid)
            return;

        var encoding = Offset(EncodingOperator) ?? 0;
        // shortcut: the predefined Expert encoding (1) is not known, so such a font needs /Encoding in the PDF
        if (encoding > 1)
            _encoding = ReadEncoding(encoding, out _);
        else
            HasStandardEncoding = encoding == 0;
    }

    /// <summary>Whether the glyphs have CIDs instead of names.</summary>
    internal bool IsCid { get; }

    /// <summary>Whether the built-in encoding is StandardEncoding and not a table of its own.</summary>
    internal bool HasStandardEncoding { get; }

    internal int GlyphCount => _charStrings.Count;

    /// <summary>Returns null when the data is no CFF font.</summary>
    internal static CffFont? TryRead(byte[] data)
    {
        try
        {
            return data.Length > 4 && data[0] == 1 ? new CffFont(data) : null;
        }
        catch (Exception e) when (e is ArgumentException or IndexOutOfRangeException or InvalidDataException or OverflowException)
        {
            return null;
        }
    }

    /// <summary>False for a glyph that does no more than end, as one that was taken out of a subset.</summary>
    internal bool HasOutline(int glyph) => glyph < GlyphCount && _charStrings[glyph].Length > 1;

    internal int Cid(int glyph) => _charset[glyph];

    internal string Name(int glyph) => String(_charset[glyph]);

    /// <summary>The glyph that the font's own encoding table gives a code; zero for none.</summary>
    internal int EncodedGlyph(int code) => code < _encoding.Length ? _encoding[code] : 0;

    private string String(int id) => id < StandardStrings.Length ? StandardStrings[id]
        : id - StandardStrings.Length < _strings.Count ? Encoding.Latin1.GetString(Span(_strings[id - StandardStrings.Length])) : PdfConstants.GlyphNotDef;

    // ── Reading ───────────────────────────────────────────────────────────────────

    private ReadOnlySpan<byte> Span((int Start, int Length) range) => _data.AsSpan(range.Start, range.Length);

    private int? Offset(int op) => _top.Find(e => e.Operator == op)?.Values is [.., var value] ? (int)value : null;

    private int[] ReadCharset(int offset, out int end)
    {
        var result = new int[GlyphCount];
        end = offset;
        if (offset <= 2)
        {
            var ids = (offset switch { 0 => IsoAdobeCharset, 1 => ExpertCharset, _ => ExpertSubsetCharset }).SelectMany(static r => Enumerable.Range(r.First, r.Last - r.First + 1)).ToArray();
            for (var i = 0; i < result.Length; i++)
                result[i] = IsCid ? i : i < ids.Length ? ids[i] : 0;
            return result;
        }

        var format = _data[end++];
        for (var glyph = 1; glyph < result.Length;)
        {
            var id = BinaryPrimitives.ReadUInt16BigEndian(_data.AsSpan(end));
            end += 2;
            var left = 0;
            if (format == 1)
                left = _data[end++];
            else if (format == 2)
            {
                left = BinaryPrimitives.ReadUInt16BigEndian(_data.AsSpan(end));
                end += 2;
            }

            for (var i = 0; i <= left && glyph < result.Length; i++)
                result[glyph++] = id + i;
        }

        return result;
    }

    private byte[] ReadEncoding(int offset, out int end)
    {
        var result = new byte[256];
        end = offset;
        var format = _data[end++];
        int count = _data[end++];
        var glyph = 1;
        for (var i = 0; i < count; i++)
        {
            int code = _data[end++];
            var left = (format & 0x7F) == 1 ? _data[end++] : 0;
            for (var k = 0; k <= left && code + k < 256; k++)
                result[code + k] = (byte)glyph++;
        }

        if ((format & 0x80) == 0)
            return result;

        count = _data[end++];
        for (var i = 0; i < count; i++, end += 3)
        {
            var known = Array.IndexOf(_charset, BinaryPrimitives.ReadUInt16BigEndian(_data.AsSpan(end + 1)));
            if (known is > 0 and < 256)
                result[_data[end]] = (byte)known;
        }

        return result;
    }

    private List<Entry> ReadDict((int Start, int Length) range)
    {
        var result = new List<Entry>();
        var values = new List<double>();
        var (start, end) = (range.Start, range.Start + range.Length);
        for (var i = start; i < end;)
        {
            var b = _data[i++];
            switch (b)
            {
                case <= 21:
                    var op = b == 12 ? 0xC00 | _data[i++] : b;
                    result.Add(new Entry(op, [.. values], (start, i - start)));
                    values.Clear();
                    start = i;
                break;
                case 30: // a real number, two digits per byte
                    while ((_data[i] & 0xF) != 0xF && _data[i] >> 4 != 0xF)
                        i++;
                    i++;
                    values.Add(0);
                break;
                default:
                    values.Add(ReadNumber(b, ref i, false));
                break;
            }
        }

        return result;
    }

    private double ReadNumber(byte b, ref int i, bool isCharString)
    {
        switch (b)
        {
            case 28:
                i += 2;
                return BinaryPrimitives.ReadInt16BigEndian(_data.AsSpan(i - 2));
            case 29 when !isCharString:
            case 255:
                i += 4;
                return BinaryPrimitives.ReadInt32BigEndian(_data.AsSpan(i - 4)) / (isCharString ? 65536.0 : 1);
            case <= 246:
                return b - 139;
            case <= 250:
                return ((b - 247) * 256) + _data[i++] + 108;
            default:
                return -((b - 251) * 256) - _data[i++] - 108;
        }
    }

    // ── Removing glyphs ───────────────────────────────────────────────────────────

    /// <summary>
    ///     Writes the font with empty outlines for all glyphs outside <paramref name="glyphs" />. Their names, codes
    ///     and subroutines go too. The other glyphs keep their numbers.
    /// </summary>
    internal byte[] Keep(IEnumerable<int> glyphs)
    {
        var kept = new HashSet<int>(glyphs.Where(g => g < GlyphCount)) { 0 };
        var usedGlobals = new HashSet<int>();
        var fonts = _fontDicts.Count > 0
            ? Enumerable.Range(0, _fontDicts.Count).Select(i => new LocalFont(this, ReadDict(_fontDicts[i]))).ToArray()
            : [new LocalFont(this, _top)];
        var fontOf = _fontDicts.Count > 0 ? ReadFdSelect() : new byte[GlyphCount];
        var waiting = new Stack<int>(kept);
        while (waiting.TryPop(out var glyph))
        {
            foreach (var part in new CharStringWalker(this, fonts[fontOf[glyph]], usedGlobals).Walk(_charStrings[glyph]))
            {
                if (kept.Add(part))
                    waiting.Push(part);
            }
        }

        var data = (byte[])_data.Clone();
        ClearSubrs(_globalSubrs, usedGlobals);
        foreach (var font in fonts)
            ClearSubrs(font.Subrs, font.Used);
        ClearStrings();

        // Everything after the top DICT moves by the same distance, and the new tables go to the end.
        var tail = new List<byte>();
        var newOffsets = new Dictionary<int, int>();
        var head = _data.AsSpan(0, _names.End).ToArray();
        // A font that relied on the default charset gets an entry for its new one.
        List<Entry> top = _top.Exists(static e => e.Operator == CharsetOperator) ? _top : [.. _top, new Entry(CharsetOperator, [0], default)];
        var delta = head.Length + WriteIndex([WriteDict(top, static (_, _) => 0)]).Length - _tops.End;

        Append(CharStringsOperator, WriteIndex([.. Enumerable.Range(0, GlyphCount).Select(g => kept.Contains(g) ? Span(_charStrings[g]).ToArray() : [14])]));
        data.AsSpan(_charStrings.Start, _charStrings.End - _charStrings.Start).Clear();

        var charset = Offset(CharsetOperator) ?? 0;
        if (charset > 2)
        {
            _ = ReadCharset(charset, out var end);
            data.AsSpan(charset, end - charset).Clear();
        }

        var ids = new byte[1 + (2 * (GlyphCount - 1))];
        for (var g = 1; g < GlyphCount; g++)
            BinaryPrimitives.WriteUInt16BigEndian(ids.AsSpan((2 * g) - 1), (ushort)(kept.Contains(g) ? _charset[g] : 0));
        Append(CharsetOperator, ids);

        if (_encoding.Length > 0)
        {
            var encoding = Offset(EncodingOperator)!.Value;
            _ = ReadEncoding(encoding, out var end);
            data.AsSpan(encoding, end - encoding).Clear();
            Append(EncodingOperator, WriteEncoding(kept));
        }

        if (_fontDicts.Count > 0)
        {
            Append(FdArrayOperator, WriteIndex([.. fonts.Select(f => WriteDict(f.Dict, (_, old) => old + delta))]));
            data.AsSpan(_fontDicts.Start, _fontDicts.End - _fontDicts.Start).Clear();
        }

        return
        [
            .. head,
            .. WriteIndex([WriteDict(top, (op, old) => newOffsets.TryGetValue(op, out var moved) ? moved : op is CharsetOperator or EncodingOperator && old <= 2 ? old : old + delta)]),
            .. data.AsSpan(_tops.End),
            .. tail
        ];

        void Append(int op, byte[] table)
        {
            newOffsets[op] = _data.Length + delta + tail.Count;
            tail.AddRange(table);
        }

        void ClearSubrs(Index subrs, HashSet<int> used)
        {
            for (var i = 0; i < subrs.Count; i++)
            {
                var (start, length) = subrs[i];
                if (used.Contains(i) || length == 0)
                    continue;

                data.AsSpan(start, length).Clear();
                data[start] = 11; // return
            }
        }

        // The names of removed glyphs, unless something else has the same name.
        void ClearStrings()
        {
            if (IsCid)
                return;

            var used = kept.Select(g => _charset[g]).Concat(_top.Where(static e => StringOperators.Contains(e.Operator)).SelectMany(static e => e.Values).Select(static v => (int)v)).ToHashSet();
            for (var i = 0; i < _strings.Count; i++)
            {
                if (!used.Contains(i + StandardStrings.Length))
                    data.AsSpan(_strings[i].Start, _strings[i].Length).Fill((byte)'x');
            }
        }
    }

    private byte[] ReadFdSelect()
    {
        var result = new byte[GlyphCount];
        var at = Offset(FdSelectOperator) ?? throw new InvalidDataException("no FDSelect");
        if (_data[at] == 0)
        {
            _data.AsSpan(at + 1, GlyphCount).CopyTo(result);
            return result;
        }

        var count = BinaryPrimitives.ReadUInt16BigEndian(_data.AsSpan(at + 1));
        for (var i = 0; i < count; i++)
        {
            var range = _data.AsSpan(at + 3 + (3 * i));
            var first = BinaryPrimitives.ReadUInt16BigEndian(range);
            var next = Math.Min(GlyphCount, (int)BinaryPrimitives.ReadUInt16BigEndian(range[3..]));
            for (int g = first; g < next; g++)
                result[g] = range[2];
        }

        return result;
    }

    // Format 0 lists one code per glyph; the other codes of a glyph follow as a supplement.
    private byte[] WriteEncoding(HashSet<int> kept)
    {
        var codes = new byte[Math.Min(255, GlyphCount - 1)];
        var more = new List<byte>();
        for (var code = 0; code < 256; code++)
        {
            int glyph = _encoding[code];
            if (glyph == 0 || !kept.Contains(glyph))
                continue;

            if (glyph <= codes.Length && codes[glyph - 1] == 0)
                codes[glyph - 1] = (byte)code;
            else
                more.AddRange([(byte)code, (byte)(_charset[glyph] >> 8), (byte)_charset[glyph]]);
        }

        return more.Count == 0 ? [0, (byte)codes.Length, .. codes] : [0x80, (byte)codes.Length, .. codes, (byte)(more.Count / 3), .. more];
    }

    // Offsets are always written with five bytes, so that the size does not depend on them.
    private byte[] WriteDict(IEnumerable<Entry> entries, Func<int, int, int> move)
    {
        var result = new List<byte>();
        foreach (var entry in entries)
        {
            if (entry.Operator is not (CharsetOperator or EncodingOperator or CharStringsOperator or PrivateOperator or FdArrayOperator or FdSelectOperator))
            {
                result.AddRange(Span(entry.Raw));
                continue;
            }

            if (entry.Operator == PrivateOperator)
                AddNumber((int)entry.Values[0]);
            AddNumber(move(entry.Operator, (int)entry.Values[^1]));
            if (entry.Operator > 0xFF)
                result.Add(12);
            result.Add((byte)entry.Operator);
        }

        return [.. result];

        void AddNumber(int value) => result.AddRange([29, (byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value]);
    }

    private static byte[] WriteIndex(IReadOnlyList<byte[]> items)
    {
        var result = new List<byte> { (byte)(items.Count >> 8), (byte)items.Count, 4 };
        var offset = 1;
        AddOffset();
        foreach (var item in items)
        {
            offset += item.Length;
            AddOffset();
        }

        foreach (var item in items)
            result.AddRange(item);
        return [.. result];

        void AddOffset() => result.AddRange([(byte)(offset >> 24), (byte)(offset >> 16), (byte)(offset >> 8), (byte)offset]);
    }

    private sealed record Entry(int Operator, double[] Values, (int Start, int Length) Raw);

    // An INDEX: a list of byte ranges.
    private readonly struct Index
    {
        private readonly byte[] _data;
        private readonly int _offsetSize;

        internal Index(byte[] data, int start)
        {
            _data = data;
            Start = start;
            Count = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(start));
            if (Count == 0)
            {
                End = start + 2;
                return;
            }

            _offsetSize = data[start + 2];
            if (_offsetSize is < 1 or > 4)
                throw new InvalidDataException("wrong offset size");
            var (last, length) = this[Count - 1];
            End = last + length;
        }

        internal int Start { get; }
        internal int Count { get; }
        internal int End { get; }

        internal (int Start, int Length) this[int i]
        {
            get
            {
                var origin = Start + 2 + ((Count + 1) * _offsetSize);
                var (from, to) = (ReadOffset(i), ReadOffset(i + 1));
                if (from < 1 || to < from || origin + to > _data.Length)
                    throw new InvalidDataException("wrong offset");
                return (origin + from, to - from);
            }
        }

        private int ReadOffset(int i)
        {
            var value = 0;
            foreach (var b in _data.AsSpan(Start + 3 + (i * _offsetSize), _offsetSize))
                value = checked((value << 8) | b);
            return value;
        }
    }

    // The part of a font that has its own subroutines.
    private sealed class LocalFont
    {
        internal LocalFont(CffFont font, List<Entry> dict)
        {
            Dict = dict;
            if (dict.Find(static e => e.Operator == PrivateOperator)?.Values is not [var size, var offset] || size <= 0)
                return;

            if (font.ReadDict(((int)offset, (int)size)).Find(static e => e.Operator == SubrsOperator)?.Values is [var subrs])
                Subrs = new Index(font._data, (int)offset + (int)subrs);
        }

        internal List<Entry> Dict { get; }
        internal Index Subrs { get; }
        internal HashSet<int> Used { get; } = [];
    }

    // Follows a charstring to find the subroutines and glyphs that it uses. It does not draw.
    private sealed class CharStringWalker(CffFont font, LocalFont local, HashSet<int> usedGlobals)
    {
        private const int MaxDepth = 10;
        private readonly List<int> _parts = [];
        private readonly List<double> _stack = [];
        private int _hints;

        internal List<int> Walk((int Start, int Length) range)
        {
            _ = Walk(range, 0);
            return _parts;
        }

        // Returns false when the glyph ends.
        private bool Walk((int Start, int Length) range, int depth)
        {
            if (depth > MaxDepth)
                throw new InvalidDataException("subroutines are nested too deep");

            var end = range.Start + range.Length;
            for (var i = range.Start; i < end;)
            {
                var b = font._data[i++];
                if (b is 28 or >= 32)
                {
                    _stack.Add(font.ReadNumber(b, ref i, true));
                    continue;
                }

                switch (b)
                {
                    case 10 or 29:
                        var subrs = b == 10 ? local.Subrs : font._globalSubrs;
                        var number = (int)_stack[^1] + (subrs.Count < 1240 ? 107 : subrs.Count < 33900 ? 1131 : 32768);
                        _stack.RemoveAt(_stack.Count - 1);
                        _ = (b == 10 ? local.Used : usedGlobals).Add(number);
                        if (!Walk(subrs[number], depth + 1))
                            return false;
                    break;
                    case 11:
                        return true;
                    case 14:
                        // Two glyphs of StandardEncoding put together (Appendix C of the note).
                        if (_stack.Count >= 4)
                            _parts.AddRange(((ReadOnlySpan<double>)[_stack[^2], _stack[^1]]).ToArray().Select(c => font.FindStandard((int)c)).Where(static g => g > 0));
                        return false;
                    case 1 or 3 or 18 or 23:
                        _hints += _stack.Count / 2;
                        _stack.Clear();
                    break;
                    case 19 or 20:
                        _hints += _stack.Count / 2;
                        _stack.Clear();
                        i += (_hints + 7) / 8;
                    break;
                    case 12:
                        if (font._data[i++] >= 34)
                            _stack.Clear();
                    break;
                    default:
                        _stack.Clear();
                    break;
                }
            }

            return true;
        }
    }

    private int FindStandard(int code) =>
        StandardName(code) is { } name ? Enumerable.Range(0, GlyphCount).FirstOrDefault(g => Name(g) == name) : 0;

    /// <summary>The name that StandardEncoding gives a code. The strings 1 to 149 are in the order of its codes.</summary>
    internal static string? StandardName(int code) => code switch
    {
        >= 0x20 and <= 0x7E => StandardStrings[code - 0x1F],
        >= 0xA1 and <= 0xFB when SimpleEncoding.StandardHigh[code - 0xA1] != '\0' => StandardStrings[96 + SimpleEncoding.StandardHigh.AsSpan(0, code - 0xA1).ToArray().Count(static c => c != '\0')],
        _ => null
    };
}
