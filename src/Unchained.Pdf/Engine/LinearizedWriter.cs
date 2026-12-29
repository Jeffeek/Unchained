using System.Buffers;
using System.IO.Compression;
using System.Numerics;
using System.Text;
using Unchained.Pdf.Core;
using Unchained.Pdf.Document;
using Unchained.Pdf.Writing;

namespace Unchained.Pdf.Engine;

/// <summary>
///     Writes a file that shows its first page before the rest has arrived (ISO 32000-1 Annex F).
///     The parts of §F.3.1, in this order: header (1), linearization dictionary (2), first cross-reference table (3),
///     catalogue (4), hint stream (5), first page (6), other pages (7), what these share (8), the rest (9),
///     main cross-reference table (11).
/// </summary>
internal static class LinearizedWriter
{
    // No offset has more digits; the head of the file is measured with it and padded.
    private const long WidestOffset = 9_999_999_999;

    private static readonly string[] DocumentLevelKeys = [PdfName.ViewerPreferences.Value, PdfName.PageMode.Value, "Threads", PdfName.OpenAction.Value, PdfName.AcroForm.Value];

    /// <summary>The bytes of the file, or null when its page tree cannot be put into the order that Annex F asks for.</summary>
    /// <param name="objects">All objects of the document.</param>
    /// <param name="trailer">Trailer entries; <c>/Encrypt</c> must be a reference.</param>
    /// <param name="core">The document that the objects come from.</param>
    /// <param name="version">Version digits for the header.</param>
    /// <param name="firstPage">The index of the page that shows when the file is opened (§F.3.7).</param>
    /// <param name="encryption">Encrypts every object but the encryption dictionary.</param>
    internal static byte[]? Write(IReadOnlyList<PdfIndirectObject> objects, PdfDictionary trailer, PdfDocumentCore core, string version, int firstPage, PdfEncryptionContext? encryption = null)
    {
        var values = objects.ToDictionary(static o => o.ObjectNumber, static o => o.Value);
        var (leaves, nodes) = core.PageTree;
        // A page listed twice would need two numbers.
        if (trailer[PdfName.Root] is not PdfIndirectReference root || values.GetValueOrDefault(root.ObjectNumber) is not PdfDictionary catalog || leaves.Count == 0 ||
            leaves.Any(l => values.GetValueOrDefault(l.ObjNum) is not PdfDictionary) || leaves.DistinctBy(static l => l.ObjNum).Count() != leaves.Count)
            return null;

        // §F.3.8: the other pages follow in their order.
        leaves = [leaves[firstPage], .. leaves.Where((_, i) => i != firstPage)];
        PushDownInherited(values, leaves, nodes);
        var plan = Plan.Create(values, trailer, root.ObjectNumber, catalog, leaves, nodes);

        // ── Numbers: the second group from 1, then the first one (§F.3.1) ──────────────────────
        var secondGroup = plan.Pages.Skip(1).SelectMany(static p => p.Objects).Concat(plan.Shared).Concat(plan.Rest).ToList();
        var parameterNumber = secondGroup.Count + 1;
        var firstGroup = plan.DocumentLevel.Concat(plan.Pages[0].Objects).ToList();
        var hintNumber = parameterNumber + firstGroup.Count + 1;
        var numbers = new Dictionary<int, int>();
        foreach (var old in secondGroup)
            numbers[old] = numbers.Count + 1;
        foreach (var old in firstGroup)
            numbers[old] = numbers.Count + 2;
        // Beyond the end, a reference that leads nowhere stays null (§7.3.10).
        foreach (var missing in values.Values.SelectMany(static v => Plan.Walk([v], [], static _ => PdfNull.Instance)).Where(n => !numbers.ContainsKey(n)).ToList())
            numbers[missing] = hintNumber + 1;

        // ── Body without the hint stream ───────────────────────────────────────────────────────
        var body = new ArrayBufferWriter<byte>();
        using var bodyWriter = new PdfWriter(body);
        var spans = new Dictionary<int, (long Start, long Length)>();
        var encryptNumber = (trailer[PdfName.Encrypt] as PdfIndirectReference)?.ObjectNumber;
        foreach (var old in firstGroup.Concat(secondGroup))
        {
            var start = body.WrittenCount;
            var obj = new PdfIndirectObject(numbers[old], 0, PdfObjectRemapper.RemapSelective(values[old], numbers));
            bodyWriter.WriteIndirectObject(encryption is null || old == encryptNumber ? obj : encryption.EncryptObject(obj));
            spans[old] = (start, body.WrittenCount - start);
        }

        // ── Head: its length must be known before the offsets are ──────────────────────────────
        var trailerEntries = new Dictionary<string, PdfObject>(((PdfDictionary)PdfObjectRemapper.RemapSelective(trailer, numbers)).Entries) { [PdfName.Size.Value] = new PdfInteger(hintNumber + 1) };
        var (measured, headTable) = WriteHead(new long[firstGroup.Count + 1], WidestOffset, WidestOffset, WidestOffset, WidestOffset, WidestOffset, WidestOffset);
        var headLength = measured.Length;
        var hint = WriteHintStream(plan, spans, numbers, headLength, hintNumber, encryption);
        var hintStart = headLength + plan.DocumentLevel.Sum(o => spans[o].Length);
        var mainTable = headLength + body.WrittenCount + hint.Length;
        var mainHeader = $"xref\n0 {secondGroup.Count + 1}";
        var mainTrailer = $"trailer\n<<\n/Size {secondGroup.Count + 1}\n>>\nstartxref\n{headTable}\n%%EOF\n";
        var fileLength = mainTable + mainHeader.Length + 1 + ((secondGroup.Count + 1) * 20) + mainTrailer.Length;
        var firstPageEnd = headLength + plan.DocumentLevel.Concat(plan.Pages[0].Objects).Sum(o => spans[o].Length) + hint.Length;
        var (head, _) = WriteHead([.. firstGroup.Select(Locate), hintStart], fileLength, hintStart, hint.Length, firstPageEnd, mainTable + mainHeader.Length, mainTable);

        var output = new ArrayBufferWriter<byte>(checked((int)fileLength));
        output.Write(head);
        output.Write(body.WrittenSpan[..(int)(hintStart - headLength)]);
        output.Write(hint);
        output.Write(body.WrittenSpan[(int)(hintStart - headLength)..]);
        Append(output, $"{mainHeader}\n0000000000 65535 f\r\n");
        foreach (var old in secondGroup)
            Append(output, $"{Locate(old):D10} 00000 n\r\n");
        Append(output, mainTrailer);
        return output.WrittenSpan.ToArray();

        // Where an object lies in the finished file.
        long Locate(int old) => headLength + spans[old].Start + (headLength + spans[old].Start >= hintStart ? hint.Length : 0);

        // Parts 1 to 3. The numbers are padded, so the first call can measure without knowing them.
        (byte[] Bytes, int Table) WriteHead(long[] entries, long length, long hintOffset, long hintLength, long pageEnd, long mainEntry, long previous)
        {
            var buffer = new ArrayBufferWriter<byte>();
            Append(buffer, $"%PDF-{version}\n%");
            buffer.Write((ReadOnlySpan<byte>)[0xE2, 0xE3, 0xCF, 0xD3, (byte)'\n']);
            var parameters = buffer.WrittenCount;
            Append(buffer, $"{parameterNumber} 0 obj\n<<\n/Linearized 1\n/L {length,-10}\n/H [{hintOffset,-10} {hintLength,-10}]\n/O {numbers[plan.Pages[0].Objects[0]]}\n/E {pageEnd,-10}\n/N {leaves.Count}\n{(firstPage > 0 ? $"/P {firstPage}\n" : string.Empty)}/T {mainEntry,-10}\n>>\nendobj\n");
            var table = buffer.WrittenCount;
            Append(buffer, $"xref\n{parameterNumber} {firstGroup.Count + 2}\n{parameters:D10} 00000 n\r\n");
            foreach (var entry in entries)
                Append(buffer, $"{entry:D10} 00000 n\r\n");
            Append(buffer, "trailer\n");
            trailerEntries[PdfName.Prev.Value] = new PdfInteger(previous);
            using var writer = new PdfWriter(buffer);
            writer.WriteValue(new PdfDictionary(trailerEntries));
            Append(buffer, $"{new string(' ', 10 - previous.ToString().Length)}\nstartxref\n0\n%%EOF\n");
            return (buffer.WrittenSpan.ToArray(), table);
        }
    }

    private static void Append(ArrayBufferWriter<byte> buffer, string text) => Encoding.ASCII.GetBytes(text, buffer);

    // Every page must bring its own attributes, since the page tree comes last (§F.3.7, §F.3.10).
    private static void PushDownInherited(Dictionary<int, PdfObject> values, List<(int ObjNum, PdfDictionary Dict)> leaves, HashSet<int> nodes)
    {
        foreach (var (number, merged) in leaves)
        {
            var entries = new Dictionary<string, PdfObject>(((PdfDictionary)values[number]).Entries);
            foreach (var key in PdfDocumentCore.InheritableKeys)
            {
                if (merged[key] is { } value)
                    _ = entries.TryAdd(key, value);
            }

            values[number] = new PdfDictionary(entries);
        }

        foreach (var number in nodes)
        {
            if (values.GetValueOrDefault(number) is PdfDictionary node)
                values[number] = new PdfDictionary(node.Entries.Where(static e => !PdfDocumentCore.InheritableKeys.Contains(e.Key)).ToDictionary());
        }
    }

    // ── Hint tables (§F.4) ────────────────────────────────────────────────────────────────────

    // Offsets in these tables count as if the hint stream itself were not there.
    private static byte[] WriteHintStream(Plan plan, Dictionary<int, (long Start, long Length)> spans, Dictionary<int, int> numbers, long headLength, int number, PdfEncryptionContext? encryption)
    {
        var bits = new BitWriter();
        var identifiers = plan.Pages[0].Objects.Concat(plan.Shared).Select(static (o, i) => (o, i)).ToDictionary(static x => x.o, static x => x.i);
        // Of the first page nothing is listed here (Table F.4, item 3).
        var references = plan.Pages.Select((p, i) => i == 0 ? [] : p.Reachable.Where(identifiers.ContainsKey).Select(o => identifiers[o]).Order().ToList()).ToList();

        // Tables F.3 and F.4.
        var counts = plan.Pages.Select(static p => (long)p.Objects.Count).ToList();
        var lengths = plan.Pages.Select(p => p.Objects.Sum(o => spans[o].Length)).ToList();
        var contentStarts = plan.Pages.Select(p => p.Contents.Count == 0 ? 0 : spans[p.Contents[0]].Start - spans[p.Objects[0]].Start).ToList();
        var contentLengths = plan.Pages.Select(p => p.Contents.Sum(o => spans[o].Length)).ToList();
        var referenceBits = Width(references.Max(static r => r.Count));
        var identifierBits = Width(references.SelectMany(static r => r).DefaultIfEmpty().Max());
        bits.Write(counts.Min(), 32);
        bits.Write(headLength + spans[plan.Pages[0].Objects[0]].Start, 32);
        bits.Write(Spread(counts), 16);
        foreach (var column in (List<long>[])[lengths, contentStarts, contentLengths])
        {
            bits.Write(column.Min(), 32);
            bits.Write(Spread(column), 16);
        }

        bits.Write(referenceBits, 16);
        bits.Write(identifierBits, 16);
        // Without the numerators, a reader takes every shared object to be needed from the start.
        bits.Write(0, 16);
        bits.Write(1, 16);

        WriteColumn(bits, counts);
        WriteColumn(bits, lengths);
        bits.WriteAll(references.Select(static r => (long)r.Count), referenceBits);
        bits.WriteAll(references.SelectMany(static r => r).Select(static i => (long)i), identifierBits);
        WriteColumn(bits, contentStarts);
        WriteColumn(bits, contentLengths);

        // Tables F.5 and F.6; every object is a group of its own.
        var sharedTable = bits.Length;
        var groupLengths = identifiers.Keys.Select(o => spans[o].Length).ToList();
        bits.Write(plan.Shared.Count == 0 ? 0 : numbers[plan.Shared[0]], 32);
        bits.Write(plan.Shared.Count == 0 ? 0 : headLength + spans[plan.Shared[0]].Start, 32);
        bits.Write(plan.Pages[0].Objects.Count, 32);
        bits.Write(identifiers.Count, 32);
        bits.Write(0, 16);
        bits.Write(groupLengths.Min(), 32);
        bits.Write(Spread(groupLengths), 16);
        WriteColumn(bits, groupLengths);
        bits.WriteAll(groupLengths.Select(static _ => 0L), 1);

        var entries = new Dictionary<string, PdfObject> { [PdfName.Filter.Value] = PdfName.FlateDecode, ["S"] = new PdfInteger(sharedTable) };
        // Table F.9 for the bookmarks, which lie together.
        if (plan.Outlines is [var firstOutline, ..])
        {
            entries["O"] = new PdfInteger(bits.Length);
            bits.Write(numbers[firstOutline], 32);
            bits.Write(headLength + spans[firstOutline].Start, 32);
            bits.Write(plan.Outlines.Count, 32);
            bits.Write(plan.Outlines.Sum(o => spans[o].Length), 32);
        }

        using var compressed = new MemoryStream();
        using (var zlib = new ZLibStream(compressed, CompressionLevel.Optimal, true))
            zlib.Write(bits.ToArray());
        var stream = new PdfIndirectObject(number, 0, new PdfStream(new PdfDictionary(entries), compressed.ToArray()));
        var output = new ArrayBufferWriter<byte>();
        using var writer = new PdfWriter(output);
        writer.WriteIndirectObject(encryption is null ? stream : encryption.EncryptObject(stream));
        return output.WrittenSpan.ToArray();
    }

    private static void WriteColumn(BitWriter bits, List<long> values)
    {
        var least = values.Min();
        bits.WriteAll(values.Select(v => v - least), Spread(values));
    }

    private static int Spread(List<long> values) => Width(values.Max() - values.Min());

    private static int Width(long value) => 64 - BitOperations.LeadingZeroCount((ulong)value);

    private sealed class BitWriter
    {
        private readonly List<byte> _bytes = [];
        private int _free;

        internal int Length => _bytes.Count;

        internal void Write(long value, int width)
        {
            for (var i = width - 1; i >= 0; i--)
            {
                if (_free == 0)
                {
                    _bytes.Add(0);
                    _free = 8;
                }

                _bytes[^1] |= (byte)(((value >> i) & 1) << --_free);
            }
        }

        // Readers expect each item, with its values for all pages, to start at a new byte.
        internal void WriteAll(IEnumerable<long> values, int width)
        {
            foreach (var value in values)
                Write(value, width);
            _free = 0;
        }

        internal byte[] ToArray() => [.. _bytes];
    }

    // ── Order of the objects (§F.3) ───────────────────────────────────────────────────────────

    /// <summary>A page: all it needs, what lies in its own part of the file, and which of that are contents.</summary>
    private sealed record PagePlan(List<int> Reachable, List<int> Objects, List<int> Contents);

    /// <summary>Which old object numbers go where, in file order.</summary>
    private sealed record Plan(List<int> DocumentLevel, List<PagePlan> Pages, List<int> Shared, List<int> Rest, List<int> Outlines)
    {
        internal static Plan Create(Dictionary<int, PdfObject> values, PdfDictionary trailer, int root, PdfDictionary catalog, List<(int ObjNum, PdfDictionary Dict)> leaves, HashSet<int> nodes)
        {
            var documentLevel = new List<int> { root };
            Add(trailer[PdfName.Encrypt]);
            foreach (var key in DocumentLevelKeys)
                Add(catalog[key]);
            if (Resolve(catalog["Threads"]) is PdfArray threads)
            {
                foreach (var thread in threads.Elements)
                    Add(thread);
            }

            // The way from a page never leads to another page or up the page tree.
            HashSet<int> borders = [.. leaves.Select(static l => l.ObjNum), .. nodes, .. documentLevel];
            var reachable = leaves.Select(l => (List<int>)
                [
                    l.ObjNum,
                    .. Walk(((PdfDictionary)values[l.ObjNum]).Entries.Where(static e => e.Key is not ("Parent" or "Thumb")).Select(static e => e.Value), [], ResolveInPage)
                ]
            ).ToList();
            var placed = new HashSet<int>([.. documentLevel, .. reachable.SelectMany(static r => r)]);
            var outlines = catalog[PdfName.Outlines] is { } outlineRoot ? Walk([outlineRoot], placed, ResolveInPage) : [];
            var outlineSet = outlines.ToHashSet();
            var isFirst = Resolve(catalog[PdfName.PageMode]) is PdfName { Value: "UseOutlines" };
            if (isFirst)
                reachable[0] = [reachable[0][0], .. outlines, .. reachable[0].Skip(1)];

            placed = [.. documentLevel, .. reachable[0]];
            var uses = reachable.Skip(1).SelectMany(static r => r).CountBy(static o => o).ToDictionary();
            var pages = reachable.Select((r, i) => Arrange(r, i == 0 ? r : [.. r.Where(o => uses[o] == 1 && placed.Add(o))])).ToList();
            var shared = reachable.Skip(1).SelectMany(static r => r).Where(placed.Add).ToList();
            List<int> rest = isFirst ? [] : outlines;
            placed.UnionWith(rest);
            rest = [.. rest, .. Walk([.. documentLevel.Select(o => values[o]), trailer], placed, values.GetValueOrDefault)];
            rest.AddRange(values.Keys.Where(placed.Add).Order());
            return new Plan(documentLevel, pages, shared, rest, outlines);

            PdfObject? ResolveInPage(int number) => borders.Contains(number) ? null : values.GetValueOrDefault(number);

            PdfObject? Resolve(PdfObject? value) => value is PdfIndirectReference r ? values.GetValueOrDefault(r.ObjectNumber) : value;

            void Add(PdfObject? value)
            {
                if (value is PdfIndirectReference r && values.ContainsKey(r.ObjectNumber) && !documentLevel.Contains(r.ObjectNumber))
                    documentLevel.Add(r.ObjectNumber);
            }

            // The page object, the bookmarks if they show at once, the contents, and what is large last (§F.3.7).
            PagePlan Arrange(List<int> all, List<int> own)
            {
                var contents = ((PdfDictionary)values[all[0]])[PdfName.Contents];
                var streams = (Resolve(contents) is PdfArray parts ? parts.Elements : contents is null ? [] : [contents]).OfType<PdfIndirectReference>().Select(static r => r.ObjectNumber).ToHashSet();
                List<int> ordered = [.. own.OrderBy(o => o == all[0] ? 0 : all == reachable[0] && outlineSet.Contains(o) ? 1 : streams.Contains(o) ? 2 : (values[o] as PdfStream)?.Dictionary switch
                    {
                        null => 3,
                        var d when d[PdfName.Subtype] is PdfName { Value: "Image" } => 4,
                        var d when d["Length1"] is not null || d[PdfName.Subtype] is PdfName { Value: "Type1C" or "CIDFontType0C" or "OpenType" } => 5,
                        _ => 3
                    })
                ];
                return new PagePlan(all, ordered, [.. ordered.Where(streams.Contains)]);
            }
        }

        /// <summary>The objects that <paramref name="roots" /> lead to and that are not in <paramref name="seen" />, in the order of a reader who opens each at once.</summary>
        internal static List<int> Walk(IEnumerable<PdfObject> roots, HashSet<int> seen, Func<int, PdfObject?> resolve)
        {
            var found = new List<int>();
            var pending = new Stack<PdfObject>();
            Push(roots);
            while (pending.TryPop(out var next))
            {
                switch (next)
                {
                    case PdfIndirectReference r when resolve(r.ObjectNumber) is { } target:
                        if (!seen.Add(r.ObjectNumber))
                            break;
                        found.Add(r.ObjectNumber);
                        pending.Push(target);
                    break;
                    case PdfArray array:
                        Push(array.Elements);
                    break;
                    case PdfDictionary dictionary:
                        PushEntries(dictionary);
                    break;
                    case PdfStream stream:
                        // The writer puts /Length into the stream itself.
                        PushEntries(stream.Dictionary, "Length");
                    break;
                }
            }

            return found;

            void Push(IEnumerable<PdfObject> values)
            {
                foreach (var value in values.Reverse())
                    pending.Push(value);
            }

            // Outline items come before their next neighbour.
            void PushEntries(PdfDictionary dictionary, string? unused = null) =>
                Push(dictionary.Entries.Where(e => e.Key != unused).OrderBy(static e => e.Key == "Next").Select(static e => e.Value));
        }
    }
}
