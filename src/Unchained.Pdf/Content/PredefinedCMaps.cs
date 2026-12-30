using System.Collections.Concurrent;
using System.IO.Compression;
using System.Text;

namespace Unchained.Pdf.Content;

/// <summary>
///     The CMaps that a PDF can use by name (ISO 32000-1 §9.7.5.2, Table 118), and the text of the CIDs in the
///     Adobe character collections (§9.10.2). They come from Adobe's cmap-resources and mapping-resources-pdf.
/// </summary>
internal static class PredefinedCMaps
{
    private static readonly Lazy<(byte[] Data, Dictionary<string, (int Start, int Length)> Entries)> Resource = new(ReadIndex);
    private static readonly ConcurrentDictionary<string, Table?> Tables = new();
    private static readonly ConcurrentDictionary<string, string?[]?> Collections = new();

    /// <summary>The table with a name, or null when there is none.</summary>
    internal static Table? Get(string name) => Tables.GetOrAdd(name, static n => n.EndsWith("-UCS2", StringComparison.Ordinal) || Open(n) is not { } reader ? null : ReadTable(reader));

    /// <summary>The text for every CID of a collection such as Japan1, or null when the collection is not known.</summary>
    internal static string?[]? GetTexts(string ordering) => Collections.GetOrAdd(ordering, static o => Open($"Adobe-{o}-UCS2") is { } reader ? ReadTexts(reader) : null);

    private static (byte[] Data, Dictionary<string, (int Start, int Length)> Entries) ReadIndex()
    {
        using var stream = typeof(PredefinedCMaps).Assembly.GetManifestResourceStream("Unchained.Pdf.Resources.cmaps.bin")!;
        var data = new byte[stream.Length];
        stream.ReadExactly(data);

        var reader = new Reader(data);
        var entries = Enumerable.Range(0, reader.Number()).Select(_ => (Name: reader.Name(), Start: reader.Number(), Length: reader.Number())).ToList();
        return (data, entries.ToDictionary(static e => e.Name, e => (reader.Position + e.Start, e.Length)));
    }

    private static Reader? Open(string name)
    {
        var (data, entries) = Resource.Value;
        if (!entries.TryGetValue(name, out var entry))
            return null;

        using var source = new DeflateStream(new MemoryStream(data, entry.Start, entry.Length), CompressionMode.Decompress);
        using var result = new MemoryStream();
        source.CopyTo(result);
        return new Reader(result.ToArray());
    }

    private static Table ReadTable(Reader reader)
    {
        var isVertical = reader.Number() == 1;
        var parent = reader.Name();
        var codespaces = Enumerable.Range(0, reader.Number()).Select(_ => (reader.Number(), (uint)reader.Number(), (uint)reader.Number())).ToList();
        var ranges = new Range[5][];
        for (var sizes = reader.Number(); sizes > 0; sizes--)
        {
            var size = reader.Number();
            var list = ranges[size] = new Range[reader.Number()];
            // Three columns: the gap in front of a range, its length, and the step from the CID before.
            var gaps = list.Select(_ => reader.Number()).ToArray();
            var lengths = list.Select(_ => reader.Number()).ToArray();
            var (code, cid) = (0L, 0);
            for (var i = 0; i < list.Length; i++)
            {
                code += gaps[i];
                cid += reader.Step();
                list[i] = new Range((uint)code, (uint)(code + lengths[i]), cid);
                code += lengths[i];
                cid += lengths[i];
            }
        }

        return new Table(isVertical, codespaces, ranges, parent.Length > 0 ? Get(parent) : null);
    }

    private static string?[] ReadTexts(Reader reader)
    {
        var result = new string?[reader.Number()];
        var lengths = result.Select(_ => reader.Number()).ToArray();
        var last = 0;
        for (var i = 0; i < result.Length; i++)
        {
            if (lengths[i] == 0)
                continue;

            var text = new StringBuilder();
            for (var k = 0; k < lengths[i]; k++)
            {
                last += reader.Step() + 1;
                _ = text.Append(new Rune(last).ToString());
            }

            result[i] = text.ToString();
        }

        return result;
    }

    internal readonly record struct Range(uint Low, uint High, int Cid);

    internal sealed record Table(bool IsVertical, List<(int Length, uint Low, uint High)> Codespaces, Range[][] Ranges, Table? Parent)
    {
        internal int? Find(uint code, int length)
        {
            var list = Ranges[length] ?? [];
            var (low, high) = (0, list.Length - 1);
            while (low <= high)
            {
                var middle = (low + high) / 2;
                if (code < list[middle].Low)
                    high = middle - 1;
                else if (code > list[middle].High)
                    low = middle + 1;
                else
                    return list[middle].Cid + (int)(code - list[middle].Low);
            }

            return Parent?.Find(code, length);
        }
    }

    // Numbers have seven bits per byte, the lowest first; steps have their sign in the lowest bit.
    private sealed class Reader(byte[] data)
    {
        internal int Position { get; private set; }

        internal int Number()
        {
            var value = 0u;
            for (var shift = 0; ; shift += 7)
            {
                var b = data[Position++];
                value |= (uint)(b & 0x7F) << shift;
                if (b < 0x80)
                    return (int)value;
            }
        }

        internal int Step()
        {
            var value = Number();
            return (value & 1) == 0 ? value >> 1 : -(value >> 1) - 1;
        }

        internal string Name()
        {
            var length = Number();
            Position += length;
            return Encoding.ASCII.GetString(data, Position - length, length);
        }
    }
}
