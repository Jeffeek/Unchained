using System.Buffers;
using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using Unchained.Drawing.Primitives.Extensions;
using Unchained.Pdf.Core;

namespace Unchained.Pdf.Writing;

/// <summary>
///     Serializes a graph of <see cref="PdfObject" /> instances to a standards-compliant
///     PDF byte stream (ISO 32000-1 §7.3 + §7.5).
///     <para>
///         Write order:
///         <list type="number">
///             <item>Header — <c>%PDF-x.y</c> + binary-content marker (§7.5.2).</item>
///             <item>Body — each <see cref="PdfIndirectObject" /> at a tracked byte offset.</item>
///             <item>Cross-reference table — maps object numbers to byte offsets (§7.5.4).</item>
///             <item>Trailer — trailer dictionary + <c>startxref</c> + <c>%%EOF</c> (§7.5.5).</item>
///         </list>
///         All output is written to the <see cref="IBufferWriter{T}" /> supplied at construction,
///         keeping the serializer allocation-free on the hot path.
///     </para>
/// </summary>
internal sealed class PdfWriter(IBufferWriter<byte> output) : IDisposable
{
    private const int XrefRowLength = 11;

    // Maps object number → byte offset of the corresponding "N G obj" header.
    private readonly Dictionary<int, long> _objectOffsets = [];
    // Generations other than 0; only an update has them.
    private IReadOnlyDictionary<int, int> _generations = new Dictionary<int, int>();
    // Tracks the current byte position so that xref offsets can be recorded accurately.
    private long _position;

    /// <inheritdoc />
    public void Dispose() { }

    // ── High-level document write ─────────────────────────────────────────────

    /// <summary>
    ///     Writes a complete, structurally valid PDF document.
    ///     The caller is responsible for populating the trailer dictionary with at minimum
    ///     <c>/Size</c> and <c>/Root</c> before calling this method.
    /// </summary>
    /// <param name="objects">
    ///     Ordered list of all indirect objects to include in the document body.
    ///     Object numbers must be unique and non-zero.
    /// </param>
    /// <param name="trailer">
    ///     The trailer dictionary. Must contain at least <c>/Size</c> (total number of
    ///     objects + 1) and <c>/Root</c> (reference to the document catalog).
    /// </param>
    /// <param name="version">Version digits for the header (§7.5.2).</param>
    public void Write(IReadOnlyList<PdfIndirectObject> objects, PdfDictionary trailer, string version = "1.7")
    {
        WriteAscii($"%PDF-{version}\n");
        WriteBinaryMarker();
        foreach (var obj in objects)
            WriteIndirectObject(obj);
        var xrefOffset = _position;
        // Max object number determines the xref section size.
        // Objects may not be consecutively numbered when re-serializing a loaded document.
        var maxObjNum = objects.Count > 0 ? objects.Max(static o => o.ObjectNumber) : 0;
        WriteXrefTable(maxObjNum);
        WriteTrailer(new PdfDictionary(new Dictionary<string, PdfObject>(trailer.Entries) { [PdfName.Size.Value] = new PdfInteger(maxObjNum + 1) }), xrefOffset);
    }

    /// <summary>Writes a Forms Data Format file, which needs no cross-reference table (§12.7.7.2).</summary>
    internal void WriteFdf(IReadOnlyList<PdfIndirectObject> objects, PdfDictionary trailer)
    {
        WriteBytes("%FDF-1.2\n"u8);
        WriteBinaryMarker();
        foreach (var obj in objects)
            WriteIndirectObject(obj);
        WriteBytes("trailer\n"u8);
        WriteDictionary(trailer);
        WriteBytes("\n%%EOF\n"u8);
    }

    /// <summary>Writes an existing file unchanged and appends an update section to it (§7.5.6).</summary>
    /// <param name="original">The existing file.</param>
    /// <param name="objects">New and changed objects, sorted by number.</param>
    /// <param name="trailer">Trailer with <c>/Prev</c>, <c>/Root</c> and <c>/Size</c>.</param>
    /// <param name="generations">Generations of existing objects, where they are not 0.</param>
    /// <param name="asStream">Whether to write a cross-reference stream instead of a table.</param>
    internal void WriteUpdate(ReadOnlySpan<byte> original, IReadOnlyList<PdfIndirectObject> objects, PdfDictionary trailer, IReadOnlyDictionary<int, int> generations, bool asStream)
    {
        _generations = generations;
        WriteBytes(original);
        if (original[^1] is not (byte)'\n' and not (byte)'\r')
            WriteByte((byte)'\n');
        foreach (var obj in objects)
            WriteIndirectObject(obj);

        var xrefOffset = _position;
        var size = trailer.Get<PdfInteger>(PdfName.Size)!.Value;
        if (asStream)
            _objectOffsets[(int)size] = xrefOffset;

        var sections = new List<(int First, int Count)>();
        foreach (var number in _objectOffsets.Keys.Order())
        {
            if (sections is [.., var last] && last.First + last.Count == number)
                sections[^1] = (last.First, last.Count + 1);
            else
                sections.Add((number, 1));
        }

        if (asStream)
        {
            WriteXrefStream((int)size, sections, trailer);
            WriteBytes("startxref\n"u8);
            WriteAscii(xrefOffset.ToString());
            WriteBytes("\n%%EOF\n"u8);
            return;
        }

        WriteBytes("xref\n"u8);
        foreach (var (first, count) in sections)
        {
            WriteAscii($"{first} {count}\n");
            for (var i = first; i < first + count; i++)
                WriteAscii($"{_objectOffsets[i]:D10} {_generations.GetValueOrDefault(i):D5} n\r\n");
        }

        WriteTrailer(trailer, xrefOffset);
    }

    // §7.5.8 — one row per object: type 1, offset, generation. The stream lists itself too.
    private void WriteXrefStream(int number, IReadOnlyList<(int First, int Count)> sections, PdfDictionary trailer)
    {
        var rows = new ArrayBufferWriter<byte>();
        foreach (var (first, count) in sections)
        {
            for (var i = first; i < first + count; i++)
            {
                var row = rows.GetSpan(XrefRowLength);
                row[0] = 1;
                BinaryPrimitives.WriteInt64BigEndian(row[1..], _objectOffsets[i]);
                BinaryPrimitives.WriteUInt16BigEndian(row[9..], (ushort)_generations.GetValueOrDefault(i));
                rows.Advance(XrefRowLength);
            }
        }

        var entries = new Dictionary<string, PdfObject>(trailer.Entries)
        {
            [PdfName.Type.Value] = PdfName.Get("XRef"),
            [PdfName.Size.Value] = new PdfInteger(number + 1),
            ["W"] = new PdfArray([new PdfInteger(1), new PdfInteger(8), new PdfInteger(2)]),
            ["Index"] = new PdfArray([.. sections.SelectMany(static s => (PdfObject[])[new PdfInteger(s.First), new PdfInteger(s.Count)])])
        };
        WriteIndirectObject(new PdfIndirectObject(number, 0, new PdfStream(new PdfDictionary(entries), rows.WrittenMemory)));
    }

    // ── Header ────────────────────────────────────────────────────────────────

    // §7.5.2 — The header line is followed by a comment containing four bytes > 127.
    // The high-byte comment signals to file-transfer tools that the file is binary.
    private void WriteBinaryMarker() => WriteBytes([(byte)'%', 0xE2, 0xE3, 0xCF, 0xD3, (byte)'\n']);

    // ── Object serialization ──────────────────────────────────────────────────

    /// <summary>
    ///     Writes a single <c>N G obj ... endobj</c> block and records its byte offset
    ///     in the internal offset table for use in the cross-reference section.
    /// </summary>
    // ReSharper disable once MemberCanBePrivate.Global
    public void WriteIndirectObject(PdfIndirectObject obj)
    {
        _objectOffsets[obj.ObjectNumber] = _position;
        // A full rewrite starts a new file, so every object gets generation 0 (§7.3.10).
        WriteAscii($"{obj.ObjectNumber} {_generations.GetValueOrDefault(obj.ObjectNumber)} obj\n");
        WriteValue(obj.Value);
        WriteBytes("\nendobj\n"u8);
    }

    /// <summary>
    ///     Writes the PDF syntax representation of <paramref name="obj" /> to the output.
    ///     Supports all eight PDF object types plus <see cref="PdfIndirectReference" />.
    /// </summary>
    /// <exception cref="PdfException">
    ///     Thrown when <paramref name="obj" /> is of an unrecognized type that has no
    ///     PDF syntax representation.
    /// </exception>
    // ReSharper disable once MemberCanBePrivate.Global
    public void WriteValue(PdfObject obj)
    {
        switch (obj)
        {
            case PdfBoolean b:
                WriteBytes(b.Value ? "true"u8 : "false"u8);
            break;
            case PdfInteger i:
                WriteAscii(i.Value.ToString());
            break;
            case PdfReal r:
                WriteReal(r.Value);
            break;
            case PdfNull:
                WriteBytes("null"u8);
            break;
            case PdfName n:
                WriteName(n);
            break;
            case PdfString s:
                WriteString(s);
            break;
            case PdfArray a:
                WriteArray(a);
            break;
            case PdfDictionary d:
                WriteDictionary(d);
            break;
            case PdfStream s:
                WriteStream(s);
            break;
            case PdfIndirectReference r:
                WriteAscii($"{r.ObjectNumber} {_generations.GetValueOrDefault(r.ObjectNumber)} R");
            break;
            default:
                throw new PdfException($"Cannot serialize {obj.GetType().Name}.");
        }
    }

    // §7.3.3 — exponents are not allowed in PDF numbers.
    private void WriteReal(double value)
    {
        var text = value.ToString("G", CultureInfo.InvariantCulture);
        WriteAscii(text.Contains('E') ? value.ToString("0.####################", CultureInfo.InvariantCulture) : text);
    }

    // Writes "/Name" with '#xx' escaping for bytes that require it (§7.3.5).
    private void WriteName(PdfName name)
    {
        WriteBytes("/"u8);
        var span = Encoding.Latin1.GetBytes(name.Value).AsSpan();
        foreach (var b in span)
        {
            if (NeedsNameEscape(b))
                WriteAscii($"#{b:X2}");
            else
                WriteByte(b);
        }
    }

    // Writes a string as either <hex> or (literal) depending on IsHex.
    private void WriteString(PdfString str)
    {
        if (str.IsHex)
        {
            WriteBytes("<"u8);
            foreach (var b in str.Bytes.Span)
                WriteAscii(b.ToHex2());
            WriteBytes(">"u8);
        }
        else
        {
            WriteBytes("("u8);
            foreach (var b in str.Bytes.Span)
            {
                if (b == (byte)'\r')
                {
                    WriteBytes("\\r"u8); // a bare CR would be read back as LF
                    continue;
                }

                if (b is (byte)'(' or (byte)')' or (byte)'\\')
                    WriteByte((byte)'\\');
                WriteByte(b);
            }

            WriteBytes(")"u8);
        }
    }

    private void WriteArray(PdfArray array)
    {
        WriteBytes("["u8);
        for (var i = 0; i < array.Count; i++)
        {
            if (i > 0)
                WriteBytes(" "u8);
            WriteValue(array[i]);
        }

        WriteBytes("]"u8);
    }

    private void WriteDictionary(PdfDictionary dict, bool skipLength = false)
    {
        WriteBytes("<<"u8);
        foreach (var (key, value) in dict.Entries)
        {
            if (skipLength && key == PdfName.Length.Value)
                continue;

            WriteBytes("\n"u8);
            WriteName(PdfName.Get(key));
            WriteBytes(" "u8);
            WriteValue(value);
        }

        if (!skipLength)
            WriteBytes("\n>>"u8);
    }

    // The declared /Length may be wrong, missing or indirect in the source; write the real one.
    private void WriteStream(PdfStream stream)
    {
        WriteDictionary(stream.Dictionary, true);
        WriteAscii($"\n/Length {stream.Data.Length}\n>>");
        WriteBytes("\nstream\n"u8);
        WriteBytes(stream.Data.Span);
        WriteBytes("\nendstream"u8);
    }

    // ── Cross-reference table ─────────────────────────────────────────────────

    // Writes the traditional xref section (§7.5.4).
    // Covers objects 0..<paramref name="maxObjectNumber"/> inclusive.
    // Objects with no recorded offset are written as free entries so the
    // xref section is contiguous even when object numbers have gaps.
    private void WriteXrefTable(int maxObjectNumber)
    {
        var count = maxObjectNumber + 1;
        WriteBytes("xref\n"u8);
        WriteAscii($"0 {count}\n");
        WriteAscii("0000000000 65535 f\r\n"); // free object 0
        for (var i = 1; i <= maxObjectNumber; i++)
        {
            WriteAscii(
                _objectOffsets.TryGetValue(i, out var offset)
                    ? $"{offset:D10} 00000 n\r\n"
                    : "0000000000 65535 f\r\n"
            ); // gap — mark as free
        }
    }

    // ── Trailer ───────────────────────────────────────────────────────────────

    private void WriteTrailer(PdfDictionary trailer, long xrefOffset)
    {
        WriteBytes("trailer\n"u8);
        WriteDictionary(trailer);
        WriteBytes("\nstartxref\n"u8);
        WriteAscii(xrefOffset.ToString());
        WriteBytes("\n%%EOF\n"u8);
    }

    // ── Low-level output ──────────────────────────────────────────────────────

    private void WriteBytes(ReadOnlySpan<byte> bytes)
    {
        var span = output.GetSpan(bytes.Length);
        bytes.CopyTo(span);
        output.Advance(bytes.Length);
        _position += bytes.Length;
    }

    private void WriteByte(byte b)
    {
        var span = output.GetSpan(1);
        span[0] = b;
        output.Advance(1);
        _position++;
    }

    private void WriteAscii(string s)
    {
        var bytes = Encoding.ASCII.GetBytes(s);
        WriteBytes(bytes);
    }

    // §7.3.5 — bytes that must be escaped with '#xx' in a name token.
    private static bool NeedsNameEscape(byte b) =>
        b is <= PdfConstants.PrintableAsciiMin or >= 0x7F or (byte)'(' or (byte)')' or (byte)'<' or (byte)'>' or
            (byte)'[' or (byte)']' or (byte)'{' or (byte)'}' or
            (byte)'/' or (byte)'%' or (byte)'#';
}
