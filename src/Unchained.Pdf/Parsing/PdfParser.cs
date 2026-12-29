using System.Globalization;
using System.Text;
using Unchained.Drawing.Constants;
using Unchained.Drawing.Primitives.Extensions;
using Unchained.Pdf.Core;
using Unchained.Pdf.Parsing.Filters;

namespace Unchained.Pdf.Parsing;

/// <summary>
///     Parses a raw PDF byte buffer into a structured object graph
///     (ISO 32000-1 §7.3 object types + §7.5 file structure).
///     <para>
///         <b>Read strategy:</b>
///         <list type="number">
///             <item>Locate <c>startxref</c> near the end of the file (§7.5.5).</item>
///             <item>Parse the cross-reference table or stream at that offset (§7.5.4 / §7.5.8).</item>
///             <item>Read the trailer dictionary to locate the <c>/Root</c> catalog object.</item>
///             <item>Resolve individual objects lazily via their cross-reference byte offsets.</item>
///         </list>
///         Incremental updates (§7.5.6) are handled by chaining multiple xref sections
///         through the <c>/Prev</c> entry; the most-recent definition of any object wins.
///     </para>
/// </summary>
internal sealed class PdfParser(ReadOnlyMemory<byte> source)
{
    // Far deeper than any real document, and well inside the default thread stack.
    private const int MaxNesting = 500;

    // Unreadable objects cost a scan each; a file full of them is not worth a precise recovery.
    private const int MaxUnreadableObjects = 100;

    private bool _isResolvingLength;

    /// <summary>Resolves an indirect /Length; without it the stream is measured by its <c>endstream</c>.</summary>
    internal Func<PdfIndirectReference, PdfObject>? ResolveReference { get; init; }

    /// <summary>Tells whether a reference names a generation that does not exist, which makes it null (§7.3.10).</summary>
    internal Func<PdfIndirectReference, bool>? IsStale { get; init; }

    /// <summary><see langword="true" /> once a stream was read whose /Length is wrong.</summary>
    internal bool FoundWrongLength { get; private set; }

    // ── Entry points ──────────────────────────────────────────────────────────

    /// <summary>
    ///     Performs the initial structural parse: locates and reads the cross-reference table
    ///     (including incremental-update chains) and returns the merged table together with
    ///     the most-recent trailer dictionary.
    ///     Individual objects are <b>not</b> loaded — they are resolved on demand by
    ///     <see cref="Unchained.Pdf.Document.PdfDocumentCore" /> via <see cref="ReadObject" />.
    /// </summary>
    /// <returns>
    ///     A tuple of the merged <see cref="CrossReferenceTable" /> and the trailer
    ///     <see cref="PdfDictionary" /> from the most-recent update section.
    /// </returns>
    /// <exception cref="PdfException">
    ///     Thrown when <c>startxref</c> cannot be found or the xref section is malformed.
    /// </exception>
    public (CrossReferenceTable Xref, PdfDictionary Trailer) ParseStructure()
    {
        var startXref = FindStartXref();
        return ParseXrefChain(startXref);
    }

    /// <summary>
    ///     Reads and fully parses the indirect object whose body begins at
    ///     <paramref name="byteOffset" /> in the source buffer.
    ///     Called on demand by <see cref="Unchained.Pdf.Document.PdfDocumentCore.ResolveIndirect" />
    ///     when an indirect reference is first dereferenced.
    /// </summary>
    /// <param name="byteOffset">
    ///     The absolute byte offset from the start of the source buffer, as stored in the
    ///     <see cref="CrossReferenceEntry.Offset" /> of an in-use cross-reference entry.
    /// </param>
    /// <returns>The parsed <see cref="PdfIndirectObject" />.</returns>
    /// <exception cref="PdfException">Thrown when the object header or body is malformed.</exception>
    public PdfIndirectObject ReadObject(long byteOffset) => ReadObject(byteOffset, out _);

    private PdfIndirectObject ReadObject(long byteOffset, out int end)
    {
        var lexer = new Lexer(source, (int)byteOffset);

        // If the stored offset is stale (e.g., CRLF-converted file), scan forward for
        // the nearest "N G obj" header within 256 bytes.
        if (!lexer.Peek().Is(PdfTokenKind.Integer))
        {
            var adjusted = ScanForwardForObjectHeader(byteOffset);
            if (adjusted >= 0)
                lexer = new Lexer(source, adjusted);
        }

        var objNum = ExpectInteger(lexer);
        var generation = ExpectInteger(lexer);
        Expect(lexer, PdfTokenKind.Obj);

        var value = ReadValue(lexer);

        // A stream object follows with "stream" keyword — consume it if present.
        var next = lexer.Peek();
        end = lexer.Position;
        if (!next.Is(PdfTokenKind.Stream) || value is not PdfDictionary dict)
            return new PdfIndirectObject((int)objNum, (int)generation, value);

        _ = lexer.ReadNext(); // consume "stream"
        SkipNewline(lexer);

        var data = source.Slice(lexer.Position, ReadStreamLength(dict, lexer.Position));
        end = lexer.Position + data.Length;
        value = new PdfStream(dict, data);

        return new PdfIndirectObject((int)objNum, (int)generation, value);
    }

    // ── Object value parser ───────────────────────────────────────────────────

    /// <summary>
    ///     Reads one complete PDF value from <paramref name="lexer" /> and returns it as
    ///     the appropriate <see cref="PdfObject" /> subtype. Handles all eight PDF primitive
    ///     types plus arrays, dictionaries, and indirect references.
    /// </summary>
    /// <exception cref="PdfException">Thrown when an unexpected token is encountered.</exception>
    internal PdfObject ReadValue(Lexer lexer)
    {
        var token = lexer.ReadNext();
        return token.Kind switch
        {
            PdfTokenKind.Integer => ReadIntegerOrRef(token, lexer),
            PdfTokenKind.Real => ParseReal(token),
            PdfTokenKind.BooleanTrue => PdfBoolean.True,
            PdfTokenKind.BooleanFalse => PdfBoolean.False,
            PdfTokenKind.Null => PdfNull.Instance,
            PdfTokenKind.Name => ParseName(token),
            PdfTokenKind.LiteralString => ParseLiteralString(token),
            PdfTokenKind.HexString => ParseHexString(token),
            PdfTokenKind.ArrayBegin => ReadNested(lexer, token, true),
            PdfTokenKind.DictionaryBegin => ReadNested(lexer, token, false),
            // ReSharper disable PatternIsRedundant
            PdfTokenKind.DictionaryEnd or
                PdfTokenKind.ArrayEnd or
                PdfTokenKind.Stream or
                PdfTokenKind.EndStream or
                PdfTokenKind.Obj or
                PdfTokenKind.EndObj or
                PdfTokenKind.IndirectRef or
                PdfTokenKind.Xref or
                PdfTokenKind.Trailer or
                PdfTokenKind.StartXref or
                PdfTokenKind.Comment or
                PdfTokenKind.EndOfFile or
                // ReSharper restore PatternIsRedundant
                _ => throw new PdfException($"Unexpected token {token.Kind} while reading value.", token.Offset)
        };
    }

    // Disambiguates between a bare integer and the start of an indirect reference "N G R".
    private PdfObject ReadIntegerOrRef(PdfToken first, Lexer lexer)
    {
        var next = lexer.Peek();
        if (next.Kind != PdfTokenKind.Integer)
            return ParseInteger(first);

        var saved = lexer.Position;
        var second = lexer.ReadNext();
        var third = lexer.Peek();
        if (third.Kind == PdfTokenKind.IndirectRef)
        {
            _ = lexer.ReadNext(); // consume R
            var reference = new PdfIndirectReference(
                (int)ParseRawInteger(first.Raw.Span),
                (int)ParseRawInteger(second.Raw.Span)
            );
            return IsStale?.Invoke(reference) == true ? PdfNull.Instance : reference;
        }

        lexer.Seek(saved);
        return ParseInteger(first);
    }

    private PdfObject ReadNested(Lexer lexer, PdfToken token, bool isArray)
    {
        if (lexer.Nesting >= MaxNesting)
            throw new PdfException($"Objects are nested deeper than {MaxNesting} levels.", token.Offset);

        lexer.Nesting++;
        try
        {
            return isArray ? ReadArray(lexer) : ReadDictionary(lexer);
        }
        finally
        {
            lexer.Nesting--;
        }
    }

    private PdfArray ReadArray(Lexer lexer)
    {
        var items = new List<PdfObject>();
        while (true)
        {
            var peek = lexer.Peek();
            if (peek.Is(PdfTokenKind.ArrayEnd))
            {
                _ = lexer.ReadNext();
                break;
            }

            if (peek.Is(PdfTokenKind.EndOfFile))
                throw new PdfException("Unexpected end of file inside array.", peek.Offset);

            items.Add(ReadValue(lexer));
        }

        return new PdfArray(items);
    }

    private PdfDictionary ReadDictionary(Lexer lexer)
    {
        var entries = new Dictionary<string, PdfObject>();
        while (true)
        {
            var peek = lexer.Peek();
            if (peek.Is(PdfTokenKind.DictionaryEnd))
            {
                _ = lexer.ReadNext();
                break;
            }

            if (peek.Is(PdfTokenKind.EndOfFile))
                throw new PdfException("Unexpected end of file inside dictionary.", peek.Offset);

            var keyToken = lexer.ReadNext();
            if (keyToken.Kind != PdfTokenKind.Name)
                throw new PdfException($"Expected name key in dictionary, got {keyToken.Kind}.", keyToken.Offset);

            var key = ParseRawName(keyToken.Raw.Span);
            var value = ReadValue(lexer);
            entries[key] = value;
        }

        return new PdfDictionary(entries);
    }

    // ── Stream length fallback ────────────────────────────────────────────────

    // §7.3.8.2 — /Length is right when "endstream" follows the data; otherwise that keyword decides.
    private int ReadStreamLength(PdfDictionary dict, int start)
    {
        var data = source.Span[start..];
        var declared = DeclaredLength(dict[PdfName.Length]);
        if (declared >= 0 && declared <= data.Length && data[(int)declared..].TrimStart(" \t\r\n\f\0"u8).StartsWith("endstream"u8))
            return (int)declared.Value;

        FoundWrongLength |= declared is not null;
        var length = data.IndexOf("endstream"u8);
        if (length < 0)
            length = data.IndexOf("endobj"u8);
        if (length < 0)
            return data.Length;

        if (length > 0 && data[length - 1] == '\n')
            length--;
        if (length > 0 && data[length - 1] == '\r')
            length--;
        return length;
    }

    private long? DeclaredLength(PdfObject? value)
    {
        // The flag stops a /Length that refers to its own stream.
        if (value is PdfIndirectReference reference && ResolveReference is not null && !_isResolvingLength)
        {
            _isResolvingLength = true;
            try
            {
                value = ResolveReference(reference);
            }
            catch (PdfException)
            {
                return null;
            }
            finally
            {
                _isResolvingLength = false;
            }
        }

        return (value as PdfInteger)?.Value;
    }

    // ── Recovery ──────────────────────────────────────────────────────────────

    /// <summary>Whether the object header "<paramref name="number" /> G obj" starts at <paramref name="offset" />.</summary>
    internal bool HasHeaderAt(long offset, int number, int? generation = null)
    {
        var span = source.Span;
        if (offset <= 0 || offset >= span.Length)
            return false;

        span = span[(int)offset..].TrimStart(" \t\r\n\f\0"u8);
        return ReadDigits(ref span) == number && ReadDigits(ref span) is >= 0 and var found && (generation ?? found) == found && span.StartsWith("obj"u8);

        static long ReadDigits(ref ReadOnlySpan<byte> span)
        {
            var count = span.IndexOfAnyExceptInRange((byte)'0', (byte)'9');
            if (count is < 1 or > 10)
                return -1;

            var value = PdfNumericExtensions.ParseRawInteger(span[..count]);
            span = span[count..].TrimStart(" \t\r\n\f\0"u8);
            return value;
        }
    }

    /// <summary>
    ///     Finds every object of the file by its "N G obj" header, in file order and without the cross-reference table.
    ///     The type is the object's /Type, if it can be read.
    /// </summary>
    internal List<(int Number, int Generation, int Offset, string? Type)> ScanObjects()
    {
        var result = new List<(int, int, int, string?)>();
        var span = source.Span;
        var unreadable = 0;
        var position = 0;
        while (span[position..].IndexOf("obj"u8) is var found and >= 0)
        {
            var header = position + found;
            position = header + 3;
            var before = span[..header];
            if (!TryReadBackwards(ref before, out var generation) || !TryReadBackwards(ref before, out var number) || number == 0)
                continue;

            string? type = null;
            if (unreadable < MaxUnreadableObjects)
            {
                try
                {
                    // Continuing behind the object skips whatever its stream data looks like.
                    var value = ReadObject(before.Length, out var end).Value;
                    type = ((value as PdfStream)?.Dictionary ?? value as PdfDictionary)?.GetName(PdfName.Type.Value);
                    position = Math.Max(position, end);
                }
                catch (Exception e) when (e is PdfException or ArgumentException or FormatException or OverflowException)
                {
                    unreadable++;
                }
            }

            result.Add((number, generation, before.Length, type));
        }

        return result;

        // Takes "digits, white space" off the end.
        static bool TryReadBackwards(ref ReadOnlySpan<byte> before, out int value)
        {
            value = 0;
            var trimmed = before.TrimEnd(" \t\r\n\f\0"u8);
            var start = trimmed.LastIndexOfAnyExceptInRange((byte)'0', (byte)'9') + 1;
            if (trimmed.Length == before.Length || start == trimmed.Length || !int.TryParse(trimmed[start..], NumberStyles.None, CultureInfo.InvariantCulture, out value))
                return false;

            before = before[..start];
            return true;
        }
    }

    /// <summary>The last classic trailer dictionary that names a catalog, wherever it is in the file.</summary>
    internal PdfDictionary? ScanTrailer()
    {
        var before = source.Span;
        for (var attempt = 0; attempt < MaxUnreadableObjects && before.LastIndexOf("trailer"u8) is var found and >= 0; attempt++)
        {
            try
            {
                if (ReadValue(new Lexer(source, found + 7)) is PdfDictionary trailer && trailer[PdfName.Root] is not null)
                    return trailer;
            }
            catch (PdfException)
            {
                // an earlier trailer may be intact
            }

            before = before[..found];
        }

        return null;
    }

    // ── Cross-reference parsing ───────────────────────────────────────────────

    // Returns the offset that follows the last "startxref"; any amount of data may trail it.
    internal long FindStartXref() =>
        source.Span.LastIndexOf("startxref"u8) is var found and >= 0
            ? ExpectInteger(new Lexer(source, found + 9))
            : throw new PdfException("Could not locate 'startxref'.");

    // Follows the /Prev chain, merging all xref sections into a single table.
    // Earlier sections take priority: TryAdd ensures the first (most-recent) definition wins.
    private (CrossReferenceTable, PdfDictionary) ParseXrefChain(long xrefOffset)
    {
        var allEntries = new Dictionary<int, CrossReferenceEntry>();
        PdfDictionary? trailer = null;

        var seen = new HashSet<long>();
        while (xrefOffset > 0 && seen.Add(xrefOffset))
        {
            var (entries, trailerDict, prev) = ParseSingleXref(xrefOffset);
            foreach (var (k, v) in entries)
                _ = allEntries.TryAdd(k, v);

            // §7.5.8.4 — a hybrid file lists further objects in a stream, looked up before /Prev.
            if (trailerDict.Get<PdfInteger>("XRefStm")?.Value is { } hidden && seen.Add(hidden))
            {
                foreach (var (k, v) in ParseXrefStream(hidden).Item1)
                    _ = allEntries.TryAdd(k, v);
            }

            trailer ??= trailerDict;
            xrefOffset = prev;
        }

        return (new CrossReferenceTable(allEntries, xrefOffset), trailer!);
    }

    private (Dictionary<int, CrossReferenceEntry> Entries, PdfDictionary Trailer, long Prev) ParseSingleXref(long offset)
    {
        var lexer = new Lexer(source, (int)offset);
        var peek = lexer.Peek();

        if (peek.Is(PdfTokenKind.Xref))
            return ParseTraditionalXref(lexer);

        if (peek.Is(PdfTokenKind.Integer))
            return ParseXrefStream(offset);

        // The stored offset is stale — common when CRLF-converted files shift every byte
        // position after generation. Scan forward up to 1 KB for the "xref" keyword.
        var adjusted = ScanForwardForXref(offset);
        if (adjusted >= 0)
        {
            var adjustedLexer = new Lexer(source, adjusted);
            return adjustedLexer.Peek().Is(PdfTokenKind.Xref)
                ? ParseTraditionalXref(adjustedLexer)
                : ParseXrefStream(adjusted);
        }

        throw new PdfException($"Cross-reference table not found at or near offset 0x{offset:X}.", offset);
    }

    // Scans forward from startOffset (up to 1 KB) for a "xref" keyword at a line boundary.
    private int ScanForwardForXref(long startOffset)
    {
        var span = source.Span;
        var limit = (int)Math.Min(startOffset + PdfConstants.XrefScanWindowBytes, span.Length - 4);

        for (var i = (int)startOffset; i < limit; i++)
        {
            if (span[i] != (byte)'x')
                continue;

            if (!span.Slice(i, 4).SequenceEqual(KeywordsConstants.KeywordXref.ToUtf8Span()))
                continue;

            if (i == 0 || span[i - 1] is (byte)'\r' or (byte)'\n')
                return i;
        }

        return -1;
    }

    // Scans forward from startOffset (up to 256 bytes) for an indirect-object header
    // ("N G obj") at a line boundary — used to recover from stale xref offsets.
    private int ScanForwardForObjectHeader(long startOffset)
    {
        var span = source.Span;
        var limit = (int)Math.Min(startOffset + 256, span.Length);
        for (var i = (int)startOffset; i < limit; i++)
        {
            if (span[i] is < (byte)'0' or > (byte)'9')
                continue;

            if (i > 0 && span[i - 1] is not ((byte)'\r' or (byte)'\n'))
                continue;

            // Verify this looks like "N G obj": two integers separated by space, then " obj"
            var testLexer = new Lexer(source, i);
            if (!testLexer.Peek().Is(PdfTokenKind.Integer))
                continue;

            _ = testLexer.ReadNext();
            if (!testLexer.Peek().Is(PdfTokenKind.Integer))
                continue;

            _ = testLexer.ReadNext();
            if (testLexer.Peek().Is(PdfTokenKind.Obj))
                return i;
        }

        return -1;
    }

    // Parses a traditional "xref\n<subsection> ... trailer\n<dict>" block (§7.5.4).
    private (Dictionary<int, CrossReferenceEntry>, PdfDictionary, long) ParseTraditionalXref(Lexer lexer)
    {
        _ = lexer.ReadNext(); // consume "xref"
        var entries = new Dictionary<int, CrossReferenceEntry>();

        while (lexer.Peek().Kind == PdfTokenKind.Integer)
        {
            var firstObj = (int)ExpectInteger(lexer);
            var count = (int)ExpectInteger(lexer);

            for (var i = 0; i < count; i++)
            {
                // ReSharper disable CommentTypo
                // Each entry is exactly 20 bytes: "nnnnnnnnnn ggggg f/n" + a two-character line end
                // ReSharper restore CommentTypo
                var offsetTok = lexer.ReadNext();
                var genTok = lexer.ReadNext();
                var typeTok = lexer.ReadNext();

                var entryOffset = ParseRawInteger(offsetTok.Raw.Span);
                var generation = (int)ParseRawInteger(genTok.Raw.Span);
                var entryType = typeTok.Raw.Span[0] == (byte)'f'
                    ? CrossReferenceEntryType.Free
                    : CrossReferenceEntryType.InUse;

                entries[firstObj + i] = new CrossReferenceEntry(entryOffset, generation, entryType);
            }
        }

        Expect(lexer, PdfTokenKind.Trailer);
        Expect(lexer, PdfTokenKind.DictionaryBegin);
        var trailer = ReadDictionary(lexer);
        var prev = trailer.Get<PdfInteger>(PdfName.Prev)?.Value ?? 0;

        return (entries, trailer, prev);
    }

    // Cross-reference streams (§7.5.8) — PDF 1.5+ replaces the traditional text-based
    // xref table with a compressed binary stream. The stream dictionary doubles as the
    // trailer dictionary.
    private (Dictionary<int, CrossReferenceEntry>, PdfDictionary, long) ParseXrefStream(long offset)
    {
        var xrefObj = ReadObject(offset);
        if (xrefObj.Value is not PdfStream stream)
            throw new PdfException($"Expected a cross-reference stream at offset 0x{offset:X}, found {xrefObj.Value.GetType().Name}.", offset);

        var dict = stream.Dictionary;
        var decoded = StreamFilters.Decode(stream);

        // /W — field widths: [typeWidth, offsetWidth, genWidth]
        var w = dict.Get<PdfArray>("W") ?? throw new PdfException("Cross-reference stream missing required /W entry.");
        if (w.Count != 3)
            throw new PdfException($"Cross-reference stream /W must have 3 elements, got {w.Count}.");

        var w0 = (int)((w[0] as PdfInteger)?.Value ?? 0);
        var w1 = (int)((w[1] as PdfInteger)?.Value ?? throw new PdfException("Cross-reference stream /W[1] (offset field) must not be zero."));
        var w2 = (int)((w[2] as PdfInteger)?.Value ?? 0);
        var rowSize = w0 + w1 + w2;

        // /Index — subsection ranges [first0 count0 first1 count1 ...]
        // Defaults to [0, /Size] when absent.
        var size = (int)(dict.Get<PdfInteger>(PdfName.Size)?.Value ?? throw new PdfException("Cross-reference stream missing required /Size entry."));

        var indexArray = dict.Get<PdfArray>("Index");
        var subsections = new List<(int First, int Count)>();
        if (indexArray is not null)
        {
            for (var i = 0; i + 1 < indexArray.Count; i += 2)
                subsections.Add(((int)(indexArray[i] as PdfInteger)!.Value, (int)(indexArray[i + 1] as PdfInteger)!.Value));
        }
        else
            subsections.Add((0, size));

        // Parse binary rows
        var entries = new Dictionary<int, CrossReferenceEntry>();
        var span = decoded.Span;
        var pos = 0;

        foreach (var (first, count) in subsections)
        {
            for (var i = 0; i < count; i++)
            {
                if (pos + rowSize > span.Length)
                    throw new PdfException("Cross-reference stream data is shorter than declared entry count.");

                // Type field (default 1 when w0 == 0)
                var type = w0 == 0 ? 1 : (int)ReadBigEndian(span, pos, w0);
                var field1 = ReadBigEndian(span, pos + w0, w1);
                var gen = w2 == 0 ? 0 : (int)ReadBigEndian(span, pos + w0 + w1, w2);
                pos += rowSize;

                var entryType = type switch
                {
                    0 => CrossReferenceEntryType.Free,
                    1 => CrossReferenceEntryType.InUse,
                    2 => CrossReferenceEntryType.Compressed,
                    _ => CrossReferenceEntryType.InUse // unknown types treated as in-use per spec
                };

                entries[first + i] = new CrossReferenceEntry(field1, gen, entryType);
            }
        }

        var prev = dict.Get<PdfInteger>(PdfName.Prev)?.Value ?? 0;
        return (entries, dict, prev);
    }

    // Reads a big-endian unsigned integer of <paramref name="count"/> bytes from <paramref name="span"/>.
    private static long ReadBigEndian(ReadOnlySpan<byte> span, int offset, int count)
    {
        long value = 0;
        for (var i = 0; i < count; i++)
            value = (value << 8) | span[offset + i];
        return value;
    }

    // ── Token utilities ───────────────────────────────────────────────────────

    private static long ExpectInteger(Lexer lexer)
    {
        var t = lexer.ReadNext();
        return t.Kind != PdfTokenKind.Integer
            ? throw new PdfException($"Expected integer, got {t.Kind}.", t.Offset)
            : ParseRawInteger(t.Raw.Span);
    }

    private static void Expect(Lexer lexer, PdfTokenKind kind)
    {
        var t = lexer.ReadNext();
        if (t.Kind != kind)
            throw new PdfException($"Expected {kind}, got {t.Kind}.", t.Offset);
    }

    // §7.3.8.1 — "stream" keyword must be followed by a single CR, LF, or CR+LF.
    private static void SkipNewline(Lexer lexer) => lexer.SkipLineEnding();

    // ── Raw value parsers (no string allocation) ──────────────────────────────

    private static PdfInteger ParseInteger(PdfToken token) =>
        new(ParseRawInteger(token.Raw.Span));

    private static PdfReal ParseReal(PdfToken token) =>
        new(ParseRawReal(token.Raw.Span));

    private static PdfName ParseName(PdfToken token) =>
        PdfName.Get(ParseRawName(token.Raw.Span));

    // §7.3.4.2 — literal string: expands escapes and turns every bare line ending into LF.
    // Strings without either are returned as a slice of the source.
    private static PdfString ParseLiteralString(PdfToken token)
    {
        var inner = token.Raw[1..^1];
        var span = inner.Span;
        if (span.IndexOfAny((byte)'\\', (byte)'\r') < 0)
            return new PdfString(inner);

        var result = new byte[span.Length];
        var n = 0;
        for (var i = 0; i < span.Length; i++)
        {
            var b = span[i];
            if (b == '\r')
            {
                if (i + 1 < span.Length && span[i + 1] == '\n')
                    i++;
                result[n++] = (byte)'\n';
                continue;
            }

            if (b != '\\' || ++i == span.Length)
            {
                if (b != '\\')
                    result[n++] = b;
                continue;
            }

            switch (span[i])
            {
                case (byte)'n': result[n++] = (byte)'\n'; break;
                case (byte)'r': result[n++] = (byte)'\r'; break;
                case (byte)'t': result[n++] = (byte)'\t'; break;
                case (byte)'b': result[n++] = (byte)'\b'; break;
                case (byte)'f': result[n++] = (byte)'\f'; break;
                case (byte)'\n': break; // line continuation
                case (byte)'\r':
                    if (i + 1 < span.Length && span[i + 1] == '\n')
                        i++;
                break;
                case >= (byte)'0' and <= (byte)'7':
                {
                    var value = span[i] - '0';
                    for (var digits = 1; digits < 3 && i + 1 < span.Length && span[i + 1] is >= (byte)'0' and <= (byte)'7'; digits++)
                        value = (value << 3) | (span[++i] - '0');
                    result[n++] = (byte)value; // high-order overflow is ignored
                    break;
                }
                default: result[n++] = span[i]; break;
            }
        }

        return new PdfString(result.AsMemory(0, n));
    }

    // §7.3.4.3 — hex string: white space (and anything that is not a digit) is skipped, a missing last digit is 0.
    private static PdfString ParseHexString(PdfToken token)
    {
        var span = token.Raw.Span[1..^1];
        var result = new byte[(span.Length + 1) / 2];
        var n = 0;
        var high = -1;
        var damaged = false;
        foreach (var b in span)
        {
            if (!TryHexNibble(b, out var nibble))
            {
                damaged |= b is not (0 or 9 or 10 or 12 or 13 or 32);
                continue;
            }

            if (high < 0)
                high = nibble;
            else
            {
                result[n++] = (byte)((high << 4) | nibble);
                high = -1;
            }
        }

        damaged |= high >= 0; // an odd number of digits
        if (high >= 0)
            result[n++] = (byte)(high << 4);

        return new PdfString(result.AsMemory(0, n), true) { IsDamagedHex = damaged };
    }

    private static long ParseRawInteger(ReadOnlySpan<byte> span) => PdfNumericExtensions.ParseRawInteger(span);

    private static double ParseRawReal(ReadOnlySpan<byte> span) =>
        double.Parse(
            Encoding.Latin1.GetString(span),
            CultureInfo.InvariantCulture
        );

    // §7.3.5 — decodes a name token: strips the leading '/' and expands '#xx' escapes.
    private static string ParseRawName(ReadOnlySpan<byte> span)
    {
        var start = span[0] == (byte)'/' ? 1 : 0;
        if (!span[start..].Contains((byte)'#'))
            return Encoding.Latin1.GetString(span[start..]);

        var sb = new StringBuilder(span.Length);
        for (var i = start; i < span.Length; i++)
        {
            if (span[i] == (byte)'#' && i + 2 < span.Length && TryHexNibble(span[i + 1], out var hi) && TryHexNibble(span[i + 2], out var lo))
            {
                _ = sb.Append((char)((hi << 4) | lo));
                i += 2;
            }
            else
                _ = sb.Append((char)span[i]);
        }

        return sb.ToString();
    }

    private static bool TryHexNibble(byte b, out int value)
    {
        value = b switch
        {
            >= (byte)'0' and <= (byte)'9' => b - '0',
            >= (byte)'a' and <= (byte)'f' => b - 'a' + 10,
            >= (byte)'A' and <= (byte)'F' => b - 'A' + 10,
            _ => -1
        };
        return value >= 0;
    }
}
