using System.Buffers.Binary;
using System.Text;
using Unchained.Drawing.Primitives.Fonts;
using Unchained.Pdf.Content;

namespace Unchained.Pdf.Engine;

/// <summary>The tables of a TrueType or OpenType file that connect characters and glyphs (ISO/IEC 14496-22).</summary>
internal sealed class SfntFont
{
    private const string Cff = "CFF ";
    private const int PostNamesStart = 32;
    private const int MacGlyphCount = 258;

    private readonly byte[] _data;
    private readonly Dictionary<string, (int Start, int Length)> _tables = [];

    private SfntFont(byte[] data)
    {
        _data = data;
        var count = U16(4);
        for (var i = 0; i < count; i++)
        {
            var entry = 12 + (16 * i);
            var (start, length) = ((int)U32(entry + 8), (int)U32(entry + 12));
            if (start >= 0 && length > 0 && start < data.Length)
                _tables[Encoding.Latin1.GetString(data, entry, 4)] = (start, Math.Min(length, data.Length - start));
        }

        GlyphCount = _tables.TryGetValue(TrueTypeMetrics.TableMaxp, out var maxp) ? U16(maxp.Start + 4) : 0;
        Maps = ReadMaps();
        GlyphNames = ReadNames();
    }

    internal int GlyphCount { get; }

    /// <summary>Character code to glyph, for every table of the font that maps codes.</summary>
    internal List<CharacterMap> Maps { get; }

    /// <summary>Glyph names that the font brings itself; standard names are left out.</summary>
    internal Dictionary<string, int> GlyphNames { get; }

    /// <summary>Returns null when the data is no such font.</summary>
    internal static SfntFont? TryRead(byte[] data)
    {
        try
        {
            return data.Length > 12 && BinaryPrimitives.ReadUInt32BigEndian(data) is 0x00010000 or 0x74727565 or 0x4F54544F ? new SfntFont(data) : null;
        }
        catch (Exception e) when (e is ArgumentException or IndexOutOfRangeException or InvalidDataException)
        {
            return null;
        }
    }

    /// <summary>The name of the font in PDF files (name 6), or null.</summary>
    internal string? PostScriptName()
    {
        if (!_tables.TryGetValue("name", out var names))
            return null;

        for (var entry = names.Start + 6; entry < names.Start + 6 + (12 * U16(names.Start + 2)); entry += 12)
        {
            var text = _data.AsSpan(names.Start + U16(names.Start + 4) + U16(entry + 10), U16(entry + 8));
            if (U16(entry + 6) == 6)
                return (U16(entry) == 1 ? Encoding.Latin1 : Encoding.BigEndianUnicode).GetString(text);
        }

        return null;
    }

    /// <summary>The width of a glyph in units of the font size.</summary>
    internal double Advance(int glyph)
    {
        var last = U16(_tables[TrueTypeMetrics.TableHhea].Start + 34) - 1; // the other glyphs are as wide as this one
        return (double)U16(_tables[TrueTypeMetrics.TableHmtx].Start + (4 * Math.Min(glyph, last))) / U16(_tables[TrueTypeMetrics.TableHead].Start + 18);
    }

    /// <summary>Whether a TrueType glyph has a shape.</summary>
    internal bool HasOutline(int glyph)
    {
        if (glyph >= GlyphCount || !_tables.TryGetValue(TrueTypeMetrics.TableLoca, out var loca))
            return false;

        var isLong = U16(_tables[TrueTypeMetrics.TableHead].Start + 50) != 0;
        return isLong ? U32(loca.Start + (4 * glyph) + 4) > U32(loca.Start + (4 * glyph)) : U16(loca.Start + (2 * glyph) + 2) > U16(loca.Start + (2 * glyph));
    }

    /// <summary>How far a TrueType glyph reaches below and above the baseline, in units of the font size; null without a shape.</summary>
    internal (double Low, double High)? Bounds(int glyph)
    {
        if (!HasOutline(glyph))
            return null;

        var isLong = U16(_tables[TrueTypeMetrics.TableHead].Start + 50) != 0;
        var start = _tables[TrueTypeMetrics.TableGlyf].Start + (int)(isLong ? U32(_tables[TrueTypeMetrics.TableLoca].Start + (4 * glyph)) : 2u * U16(_tables[TrueTypeMetrics.TableLoca].Start + (2 * glyph)));
        var units = (double)U16(_tables[TrueTypeMetrics.TableHead].Start + 18);
        return (BinaryPrimitives.ReadInt16BigEndian(_data.AsSpan(start + 4)) / units, BinaryPrimitives.ReadInt16BigEndian(_data.AsSpan(start + 8)) / units); // yMin, yMax
    }

    internal byte[]? CffProgram() => _tables.TryGetValue(Cff, out var t) ? _data.AsSpan(t.Start, t.Length).ToArray() : null;

    /// <summary>The glyphs for a character, for every way in which a reader may look it up (ISO 32000-1 §9.6.6.4).</summary>
    internal IEnumerable<int> Find(int code, string? name, string? text)
    {
        foreach (var map in Maps)
        {
            if (map is { Platform: 3, Encoding: 0 } or { Platform: 1 })
            {
                // A symbolic font may have its codes at 0x0000, 0xF000, 0xF100 or 0xF200 (ISO 32000-1 §9.6.6.4).
                yield return map.Glyphs.GetValueOrDefault((uint)code);
                for (var high = 0xF000u; high <= 0xF200; high += 0x100)
                    yield return map.Glyphs.GetValueOrDefault(high | (uint)code);
            }

            if (text is not null && map.Platform != 1 && Rune.TryGetRuneAt(text, 0, out var rune))
                yield return map.Glyphs.GetValueOrDefault((uint)rune.Value);
            if (map.Platform == 1 && SimpleEncoding.MacRomanCode(text) is { } mac)
                yield return map.Glyphs.GetValueOrDefault((uint)mac);
        }

        if (name is not null)
            yield return GlyphNames.GetValueOrDefault(name);
    }

    // ── Reading ───────────────────────────────────────────────────────────────────

    private ushort U16(int at) => BinaryPrimitives.ReadUInt16BigEndian(_data.AsSpan(at));

    private uint U32(int at) => BinaryPrimitives.ReadUInt32BigEndian(_data.AsSpan(at));

    private List<CharacterMap> ReadMaps()
    {
        var result = new List<CharacterMap>();
        if (!_tables.TryGetValue(TrueTypeMetrics.TableCmap, out var cmap))
            return result;

        for (var i = 0; i < U16(cmap.Start + 2); i++)
        {
            var entry = cmap.Start + 4 + (8 * i);
            var at = cmap.Start + (int)U32(entry + 4);
            var format = U16(at);
            if (format == 14)
                continue; // variants of characters that the other tables have

            result.Add(new CharacterMap(U16(entry), U16(entry + 2), format, ReadMap(at, format)));
        }

        return result;
    }

    private Dictionary<uint, int> ReadMap(int at, int format)
    {
        var glyphs = new Dictionary<uint, int>();
        switch (format)
        {
            case 0:
                for (var code = 0; code < 256; code++)
                    Add((uint)code, _data[at + 6 + code]);
            break;
            case 4:
            {
                var size = U16(at + 6); // twice the number of segments
                for (var s = 0; s < size; s += 2)
                {
                    var end = U16(at + 14 + s);
                    var start = U16(at + 16 + size + s);
                    var delta = U16(at + 16 + (2 * size) + s);
                    var rangeAt = at + 16 + (3 * size) + s;
                    var range = U16(rangeAt);
                    for (int code = start; code <= end && code < 0xFFFF; code++)
                    {
                        var target = rangeAt + range + (2 * (code - start));
                        var glyph = range == 0 ? code : target + 2 <= _data.Length ? U16(target) : 0;
                        if (range == 0 || glyph != 0)
                            Add((uint)code, (glyph + delta) & 0xFFFF);
                    }
                }

                break;
            }
            case 6:
                for (var i = 0; i < U16(at + 8); i++)
                    Add((uint)(U16(at + 6) + i), U16(at + 10 + (2 * i)));
            break;
            case 12 or 13:
                for (var group = 0; group < U32(at + 12); group++)
                {
                    var (first, last, glyph) = (U32(at + 16 + (12 * group)), U32(at + 20 + (12 * group)), (int)U32(at + 24 + (12 * group)));
                    for (var code = first; code <= last && code - first < 0x10000; code++)
                        Add(code, format == 13 ? glyph : glyph + (int)(code - first));
                }

            break;
            default:
                throw new InvalidDataException($"character map format {format} is not supported");
        }

        return glyphs;

        void Add(uint code, int glyph)
        {
            if (glyph != 0)
                glyphs[code] = glyph;
        }
    }

    private Dictionary<string, int> ReadNames()
    {
        var result = new Dictionary<string, int>();
        if (!_tables.TryGetValue(TrueTypeMetrics.TablePost, out var post) || post.Length < PostNamesStart + 2 || U32(post.Start) != 0x00020000)
            return result;

        var names = PostStrings(post).ToList();
        for (var glyph = 0; glyph < U16(post.Start + PostNamesStart); glyph++)
        {
            var index = U16(post.Start + PostNamesStart + 2 + (2 * glyph)) - MacGlyphCount;
            if (index >= 0 && index < names.Count)
                result[Encoding.Latin1.GetString(_data, names[index].Start, names[index].Length)] = glyph;
        }

        return result;
    }

    private IEnumerable<(int Start, int Length)> PostStrings((int Start, int Length) post)
    {
        var end = post.Start + post.Length;
        for (var at = post.Start + PostNamesStart + 2 + (2 * U16(post.Start + PostNamesStart)); at < end && at + 1 + _data[at] <= end; at += 1 + _data[at])
            yield return (at + 1, _data[at]);
    }

    // ── Removing glyphs ───────────────────────────────────────────────────────────

    /// <summary>Writes the font without the outlines, codes, names and widths of all glyphs outside <paramref name="glyphs" />.</summary>
    /// <param name="glyphs">The glyphs to keep.</param>
    /// <param name="widths">Other widths for some glyphs, in units of the font size.</param>
    /// <param name="symbols">One-byte codes to use instead of the character maps, as for a symbolic font (ISO 32000-1 §9.6.6.4).</param>
    internal byte[] Keep(IReadOnlySet<int> glyphs, IReadOnlyDictionary<int, double>? widths = null, IReadOnlyDictionary<uint, int>? symbols = null)
    {
        var kept = new HashSet<int>(glyphs) { 0 };
        var source = this;
        var replaced = new Dictionary<string, byte[]>();
        if (CffProgram() is { } program)
            replaced[Cff] = (CffFont.TryRead(program) ?? throw new InvalidDataException("the CFF table is damaged")).Keep(kept);
        else if (_tables.ContainsKey(TrueTypeMetrics.TableGlyf) && GlyphCount > 0)
            source = new SfntFont(TrueTypeSubsetter.SubsetCore((byte[])_data.Clone(), kept));
        else
            throw new InvalidDataException("the font has no outlines");

        // The parts of composite glyphs need their metrics too, as a composite can take them over.
        if (widths is not null)
            (replaced[TrueTypeMetrics.TableHmtx], replaced[TrueTypeMetrics.TableHhea]) = WriteWidths([.. kept, .. Enumerable.Range(0, GlyphCount).Where(source.HasOutline)], widths);
        if (symbols is not null)
            replaced[TrueTypeMetrics.TableCmap] = [0, 0, 0, 1, 0, 3, 0, 0, 0, 0, 0, 12, .. WriteSegments([.. symbols.Select(static s => KeyValuePair.Create(0xF000 | s.Key, s.Value)).OrderBy(static s => s.Key)])];
        return source.Write(kept, replaced);
    }

    private (byte[] Hmtx, byte[] Hhea) WriteWidths(HashSet<int> kept, IReadOnlyDictionary<int, double> widths)
    {
        var (hmtx, hhea) = (_tables[TrueTypeMetrics.TableHmtx], _tables[TrueTypeMetrics.TableHhea]);
        var unitsPerEm = U16(_tables[TrueTypeMetrics.TableHead].Start + 18);
        var full = U16(hhea.Start + 34); // the glyphs after these have a side bearing only
        var table = new byte[4 * GlyphCount];
        foreach (var glyph in kept.Where(g => g < GlyphCount))
        {
            BinaryPrimitives.WriteUInt16BigEndian(table.AsSpan(4 * glyph), (ushort)Math.Round((widths.TryGetValue(glyph, out var width) ? width : Advance(glyph)) * unitsPerEm));
            _data.AsSpan(hmtx.Start + (glyph < full ? (4 * glyph) + 2 : (4 * full) + (2 * (glyph - full))), 2).CopyTo(table.AsSpan((4 * glyph) + 2));
        }

        var header = _data.AsSpan(hhea.Start, hhea.Length).ToArray();
        BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(34), (ushort)GlyphCount);
        return (table, header);
    }

    private byte[] Write(HashSet<int> kept, Dictionary<string, byte[]> replaced)
    {
        if (Maps.Count > 0 && !replaced.ContainsKey(TrueTypeMetrics.TableCmap))
            replaced[TrueTypeMetrics.TableCmap] = WriteMaps(kept);
        if (_tables.TryGetValue(TrueTypeMetrics.TablePost, out var post) && post.Length >= PostNamesStart + 2 && U32(post.Start) == 0x00020000)
            replaced[TrueTypeMetrics.TablePost] = ClearNames(post, kept);
        if (!replaced.ContainsKey(TrueTypeMetrics.TableHmtx) && _tables.TryGetValue(TrueTypeMetrics.TableHmtx, out var hmtx) && _tables.TryGetValue(TrueTypeMetrics.TableHhea, out var hhea))
        {
            var table = _data.AsSpan(hmtx.Start, hmtx.Length).ToArray();
            for (var glyph = 0; glyph < U16(hhea.Start + 34) && (4 * glyph) + 4 <= table.Length; glyph++)
            {
                if (!kept.Contains(glyph) && !HasOutline(glyph))
                    table.AsSpan(4 * glyph, 4).Clear();
            }

            replaced[TrueTypeMetrics.TableHmtx] = table;
        }

        var tags = _tables.Keys.Union(replaced.Keys).Order(StringComparer.Ordinal).ToList();
        var result = new List<byte>(_data[..4]);
        var power = 1 << (int)Math.Log2(tags.Count);
        foreach (var value in (ReadOnlySpan<int>)[tags.Count, power * 16, (int)Math.Log2(power), (tags.Count - power) * 16])
            result.AddRange([(byte)(value >> 8), (byte)value]);

        var offset = 12 + (16 * tags.Count);
        var body = new List<byte>();
        foreach (var tag in tags)
        {
            var table = replaced.TryGetValue(tag, out var changed) ? changed : _data.AsSpan(_tables[tag].Start, _tables[tag].Length).ToArray();
            result.AddRange(Encoding.Latin1.GetBytes(tag));
            foreach (var value in (ReadOnlySpan<uint>)[CheckSum(table), (uint)(offset + body.Count), (uint)table.Length])
                AddU32(result, value);
            body.AddRange(table);
            while (body.Count % 4 != 0)
                body.Add(0);
        }

        return [.. result, .. body];
    }

    private byte[] WriteMaps(HashSet<int> kept)
    {
        var tables = Maps.ConvertAll(map =>
            {
                var glyphs = map.Glyphs.Where(g => kept.Contains(g.Value)).OrderBy(static g => g.Key).ToList();
                return map.Format switch
                {
                    0 => WriteBytes(glyphs),
                    4 or 6 => WriteSegments(glyphs),
                    _ => WriteGroups(glyphs)
                };
            }
        );
        var result = new List<byte> { 0, 0, 0, (byte)tables.Count };
        var offset = 4 + (8 * tables.Count);
        for (var i = 0; i < tables.Count; i++)
        {
            AddU16(result, Maps[i].Platform);
            AddU16(result, Maps[i].Encoding);
            AddU32(result, (uint)offset);
            offset += tables[i].Count;
        }

        return [.. result, .. tables.SelectMany(static t => t)];
    }

    private static List<byte> WriteBytes(List<KeyValuePair<uint, int>> glyphs)
    {
        var result = new byte[262];
        (result[2], result[3]) = (1, 6); // length 262
        foreach (var (code, glyph) in glyphs)
            result[6 + code] = (byte)glyph;
        return [.. result];
    }

    // Format 4: runs of codes whose glyphs follow each other too.
    private static List<byte> WriteSegments(List<KeyValuePair<uint, int>> glyphs)
    {
        var runs = Runs(glyphs);
        runs.Add((0xFFFF, 0xFFFF, 0x10000)); // the end marker gives glyph 0
        var size = runs.Count * 2;
        if (16 + (4 * size) > 0xFFFF)
            throw new InvalidDataException("too many characters for the character map");

        var power = 1 << (int)Math.Log2(runs.Count);
        var result = new List<byte>();
        foreach (var value in (ReadOnlySpan<int>)[4, 16 + (4 * size), 0, size, power * 2, (int)Math.Log2(power), size - (power * 2)])
            AddU16(result, value);
        runs.ForEach(r => AddU16(result, (int)r.Last));
        AddU16(result, 0);
        runs.ForEach(r => AddU16(result, (int)r.First));
        runs.ForEach(r => AddU16(result, r.Glyph - (int)r.First));
        runs.ForEach(_ => AddU16(result, 0));
        return result;
    }

    private static List<byte> WriteGroups(List<KeyValuePair<uint, int>> glyphs)
    {
        var runs = Runs(glyphs);
        var result = new List<byte> { 0, 12, 0, 0 };
        AddU32(result, (uint)(16 + (12 * runs.Count)));
        AddU32(result, 0);
        AddU32(result, (uint)runs.Count);
        foreach (var (first, last, glyph) in runs)
        {
            AddU32(result, first);
            AddU32(result, last);
            AddU32(result, (uint)glyph);
        }

        return result;
    }

    private static List<(uint First, uint Last, int Glyph)> Runs(List<KeyValuePair<uint, int>> glyphs)
    {
        var result = new List<(uint First, uint Last, int Glyph)>();
        foreach (var (code, glyph) in glyphs)
        {
            if (result.Count > 0 && result[^1] is var run && code == run.Last + 1 && glyph - run.Glyph == code - run.First)
                result[^1] = run with { Last = code };
            else
                result.Add((code, code, glyph));
        }

        return result;
    }

    private byte[] ClearNames((int Start, int Length) post, HashSet<int> kept)
    {
        var table = _data.AsSpan(post.Start, post.Length).ToArray();
        var used = new HashSet<int>();
        for (var glyph = 0; glyph < U16(post.Start + PostNamesStart); glyph++)
        {
            var at = PostNamesStart + 2 + (2 * glyph);
            if (kept.Contains(glyph))
                _ = used.Add(U16(post.Start + at) - MacGlyphCount);
            else
                table.AsSpan(at, 2).Clear();
        }

        var i = 0;
        foreach (var (start, length) in PostStrings(post))
        {
            if (!used.Contains(i++))
                table.AsSpan(start - post.Start, length).Fill((byte)'x');
        }

        return table;
    }

    /// <summary>The sum of a table's big-endian words, the last one padded with zeros.</summary>
    internal static uint CheckSum(ReadOnlySpan<byte> table)
    {
        var sum = 0u;
        for (var i = 0; i < table.Length; i++)
            sum += (uint)table[i] << (24 - (8 * (i % 4)));
        return sum;
    }

    private static void AddU16(List<byte> result, int value) => result.AddRange([(byte)(value >> 8), (byte)value]);

    private static void AddU32(List<byte> result, uint value) => result.AddRange([(byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value]);

    internal sealed record CharacterMap(int Platform, int Encoding, int Format, Dictionary<uint, int> Glyphs);
}
