using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Unchained.Pdf.Content;

namespace Unchained.Pdf.Engine;

/// <summary>
///     The glyphs and subroutines of a Type 1 font program, and a way to write it without some of them
///     (Adobe Type 1 Font Format, chapters 2, 6 and 7).
/// </summary>
internal sealed partial class Type1Font
{
    private const ushort ProgramKey = 55665;
    private const ushort CharStringKey = 4330;
    private const int LeadingBytes = 4; // random bytes in front of the encrypted part

    private readonly byte[] _clear;
    private readonly byte[] _private;
    private readonly int _randomBytes;
    private readonly Dictionary<string, Item> _glyphs = [];
    private readonly Dictionary<int, Item> _subrs = [];
    private readonly byte[] _trailer;

    private Type1Font(byte[] data)
    {
        var start = data.AsSpan().IndexOf("eexec"u8);
        if (start < 0 || data[0] == 0x80)
            throw new InvalidDataException("no encrypted part");

        start += 5;
        while (data[start] is (byte)' ' or (byte)'\r' or (byte)'\n' or (byte)'\t')
            start++;

        // The end is marked by 512 zeros and a keyword.
        var end = data.AsSpan().LastIndexOf("cleartomark"u8);
        end = end < start ? data.Length : end;
        while (end > start && data[end - 1] is (byte)'0' or (byte)' ' or (byte)'\r' or (byte)'\n' or (byte)'\t')
            end--;

        _clear = data[..start];
        _trailer = data[end..];
        var secret = data.AsSpan(start, end - start);
        if (secret[..LeadingBytes].IndexOfAnyExceptInRange((byte)'0', (byte)'f') < 0 && !secret[..LeadingBytes].ContainsAnyInRange((byte)'G', (byte)'`'))
            secret = Convert.FromHexString(Encoding.Latin1.GetString(secret).Where(char.IsAsciiHexDigit).ToArray());
        _private = Crypt(secret, ProgramKey, false);

        var text = Encoding.Latin1.GetString(_private);
        _randomBytes = LenIv().Match(text) is { Success: true } m ? int.Parse(m.Groups[1].ValueSpan, CultureInfo.InvariantCulture) : 4;
        var glyphs = text.LastIndexOf("/CharStrings", StringComparison.Ordinal);
        if (glyphs < 0)
            throw new InvalidDataException("no CharStrings");

        var subrs = text.IndexOf("/Subrs", StringComparison.Ordinal);
        if (subrs >= 0)
        {
            for (var at = subrs; Subr().Match(text, at) is { Success: true } match && match.Index < glyphs;)
            {
                var item = Read(match);
                _subrs[int.Parse(match.Groups[1].ValueSpan, CultureInfo.InvariantCulture)] = item;
                at = item.End;
            }
        }

        for (var at = glyphs + 1; Glyph().Match(text, at) is { Success: true } match;)
        {
            var item = Read(match);
            _ = _glyphs.TryAdd(match.Groups[1].Value, item);
            at = item.End;
        }

        return;

        Item Read(Match match)
        {
            var from = match.Index + match.Length;
            var length = int.Parse(match.Groups[2].ValueSpan, CultureInfo.InvariantCulture);
            return from + length <= _private.Length ? new Item(match.Index, from, from + length) : throw new InvalidDataException("a charstring is too long");
        }
    }

    internal IReadOnlyCollection<string> GlyphNames => _glyphs.Keys;

    /// <summary>Returns null when the data is no Type 1 font.</summary>
    internal static Type1Font? TryRead(byte[] data)
    {
        try
        {
            return data.Length > 0 ? new Type1Font(data) : null;
        }
        catch (Exception e) when (e is ArgumentException or IndexOutOfRangeException or InvalidDataException or FormatException or OverflowException)
        {
            return null;
        }
    }

    /// <summary>Writes the font without all glyphs outside <paramref name="names" />, and gives the lengths of its three parts.</summary>
    internal (byte[] Data, int[] Lengths) Keep(IEnumerable<string> names)
    {
        var kept = new HashSet<string>(names.Where(_glyphs.ContainsKey)) { ".notdef" };
        var usedSubrs = new HashSet<int>();
        var waiting = new Stack<string>(kept.Where(_glyphs.ContainsKey));
        while (waiting.TryPop(out var name))
        {
            foreach (var part in Follow(_glyphs[name], usedSubrs))
            {
                if (_glyphs.ContainsKey(part) && kept.Add(part))
                    waiting.Push(part);
            }
        }

        var secret = (byte[])_private.Clone();
        foreach (var (number, item) in _subrs)
        {
            if (usedSubrs.Contains(number) || item.End - item.Start <= _randomBytes)
                continue;

            var empty = new byte[item.End - item.Start];
            empty[Math.Max(0, _randomBytes)] = 11; // return
            (_randomBytes < 0 ? empty : Crypt(empty, CharStringKey, true)).CopyTo(secret, item.Start);
        }

        var body = new List<byte>(secret.Length);
        var at = 0;
        foreach (var (_, item) in _glyphs.Where(g => !kept.Contains(g.Key)).OrderBy(static g => g.Value.Entry))
        {
            body.AddRange(secret[at..item.Entry]);
            // The definition ends with the word behind the data, "ND" or "|-".
            at = item.End;
            while (at < secret.Length && secret[at] is (byte)' ')
                at++;
            while (at < secret.Length && secret[at] is not ((byte)' ' or (byte)'\r' or (byte)'\n' or (byte)'/'))
                at++;
        }

        body.AddRange(secret[at..]);

        var clear = EncodingEntry().Replace(Encoding.Latin1.GetString(_clear), m => kept.Contains(m.Groups[1].Value) ? m.Value : new string(' ', m.Length));
        var encrypted = Crypt([.. body], ProgramKey, true);
        return ([.. Encoding.Latin1.GetBytes(clear), .. encrypted, .. _trailer], [clear.Length, encrypted.Length, _trailer.Length]);
    }

    /// <summary>The width of a glyph in thousandths of the font size, from "hsbw" or "sbw"; null when it cannot be told.</summary>
    internal double? Width(string name)
    {
        // shortcut: only the usual matrix of 1000 units is measured
        if (!_glyphs.TryGetValue(name, out var item) || _clear.AsSpan().IndexOf("0.001 0"u8) < 0)
            return null;

        var code = Decode(item);
        var numbers = new List<double>();
        for (var i = 0; i < code.Length;)
        {
            var b = code[i++];
            if (b >= 32)
                numbers.Add(Number(code, b, ref i));
            else
                return b == 13 && numbers.Count >= 2 ? numbers[1] : b == 12 && code[i] == 7 && numbers.Count >= 4 ? numbers[2] : null;
        }

        return null;
    }

    private byte[] Decode(Item item)
    {
        var data = _private.AsSpan(item.Start, item.End - item.Start);
        return _randomBytes < 0 ? data.ToArray() : Crypt(data, CharStringKey, false)[Math.Min(_randomBytes, data.Length)..];
    }

    private static int Number(byte[] code, byte b, ref int i) => b switch
    {
        <= 246 => b - 139,
        <= 250 => ((b - 247) * 256) + code[i++] + 108,
        <= 254 => -((b - 251) * 256) - code[i++] - 108,
        _ => (code[i++] << 24) | (code[i++] << 16) | (code[i++] << 8) | code[i++]
    };

    // Collects the subroutines of a charstring and returns the glyphs that it is made of.
    private List<string> Follow(Item item, HashSet<int> usedSubrs)
    {
        var code = Decode(item);
        var numbers = new List<int>();
        var parts = new List<string>();
        for (var i = 0; i < code.Length;)
        {
            var b = code[i++];
            if (b >= 32)
            {
                numbers.Add(Number(code, b, ref i));
                continue;
            }

            if (b == 12 && code[i++] == 6 && numbers.Count >= 2) // two glyphs of StandardEncoding put together
                parts.AddRange(((ReadOnlySpan<int>)[numbers[^2], numbers[^1]]).ToArray().Select(CffFont.StandardName).OfType<string>());
        }

        // The number of a subroutine can take a detour through another call, so every number counts as one.
        foreach (var number in numbers)
        {
            if (_subrs.TryGetValue(number, out var subr) && usedSubrs.Add(number))
                parts.AddRange(Follow(subr, usedSubrs));
        }

        return parts;
    }

    // The random bytes in front stay in the result, so that they can be written again.
    private static byte[] Crypt(ReadOnlySpan<byte> data, ushort key, bool encrypt)
    {
        var result = new byte[data.Length];
        for (var i = 0; i < data.Length; i++)
        {
            result[i] = (byte)(data[i] ^ (key >> 8));
            key = (ushort)(((encrypt ? result[i] : data[i]) + key) * 52845 + 22719);
        }

        return result;
    }

    [GeneratedRegex(@"/lenIV\s+(-?\d+)")]
    private static partial Regex LenIv();

    [GeneratedRegex(@"\bdup\s+(\d+)\s+(\d+)\s+\S+ ")]
    private static partial Regex Subr();

    [GeneratedRegex(@"/(\S+)\s+(\d+)\s+\S+ ")]
    private static partial Regex Glyph();

    [GeneratedRegex(@"\bdup\s+\d+\s*/([^\s/]+)\s+put\b")]
    private static partial Regex EncodingEntry();

    // Where an entry begins, and where its data begins and ends.
    private sealed record Item(int Entry, int Start, int End);
}
