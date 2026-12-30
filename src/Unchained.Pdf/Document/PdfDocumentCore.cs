using Unchained.Pdf.Core;
using Unchained.Pdf.Engine.PageResources;
using Unchained.Pdf.Models;
using Unchained.Pdf.Parsing;
using Unchained.Pdf.Parsing.Filters;

namespace Unchained.Pdf.Document;

/// <summary>
///     Internal document model. Owns the source byte buffer and provides lazy,
///     cached resolution of indirect objects via the cross-reference table.
///     <para>
///         Objects are parsed on first access and stored in an internal cache;
///         subsequent dereferences of the same object number return the cached instance
///         without reparsing. Memory consumption is proportional to the number of
///         objects accessed, not the total number present in the file.
///     </para>
/// </summary>
internal sealed class PdfDocumentCore : IDisposable
{
    internal static readonly string[] InheritableKeys = [PdfName.MediaBox.Value, "CropBox", "Resources", "Rotate"];

    private readonly Dictionary<int, PdfIndirectObject> _cache = [];
    // Object stream cache: stream object number → (objectNumber → decoded PdfObject)
    // Avoids re-decompressing the same object stream when multiple objects are resolved from it.
    private readonly Dictionary<int, Dictionary<int, PdfObject>> _objectStreamCache = [];
    private readonly PdfParser _parser;

    // ReSharper disable once NotAccessedField.Local
    private readonly CrossReferenceTable _xref;
    private readonly HashSet<int> _untypedPages = [];
    private (List<(int ObjNum, PdfDictionary Dict)> Leaves, HashSet<int> Nodes)? _pageTree;
    private bool _isRebuilt;
    private bool _disposed;

    // ── Document properties ───────────────────────────────────────────────────

    // ── Encryption state ──────────────────────────────────────────────────────

    private PdfEncryptionContext? _encryption;
    private int _encryptObjNum = -1; // object number of /Encrypt — not decrypted

    private PdfDocumentCore(ReadOnlyMemory<byte> source, CrossReferenceTable xref, PdfDictionary trailer)
    {
        Source = source;
        _xref = xref;
        Trailer = trailer;
        _parser = new PdfParser(source) { ResolveReference = Dereference, IsStale = IsStale };
    }

    // The table of a recovered file is not reliable enough to reject anything.
    private bool IsStale(PdfIndirectReference reference) =>
        !_isRebuilt && _xref.TryGetEntry(reference.ObjectNumber, out var entry) && reference.Generation != (entry.Type == CrossReferenceEntryType.Compressed ? 0 : entry.Generation);

    // Object numbers are only valid in the file that was parsed here.
    internal object Identity { get; } = new();

    /// <summary>
    ///     When <see langword="true" />, <see cref="ResolveIndirect" /> returns
    ///     <see cref="PdfNull.Instance" /> instead of throwing when an object cannot be parsed.
    ///     Useful for processing real-world PDFs with isolated corrupt objects.
    /// </summary>
    internal bool IgnoreCorruptedObjects { get; set; }

    /// <summary>
    ///     The raw bytes of the loaded PDF file.
    /// </summary>
    internal ReadOnlyMemory<byte> Source { get; }

    /// <summary>
    ///     <see langword="true" /> when the PDF was saved in linearized (web-optimized) form.
    ///     Detected by scanning the first 1024 bytes for the <c>/Linearized</c> keyword,
    ///     as specified in ISO 32000-1 Annex F §F.3.1.
    /// </summary>
    public bool IsLinearized
    {
        get
        {
            // Scan up to the first 1024 bytes per spec.
            var span = Source.Span;
            var limit = Math.Min(span.Length, PdfConstants.XrefScanWindowBytes);
            var target = "/Linearized"u8;
            for (var i = 0; i <= limit - target.Length; i++)
            {
                if (span.Slice(i, target.Length).SequenceEqual(target))
                    return true;
            }

            return false;
        }
    }

    /// <summary><see langword="true" /> when the source PDF was password-protected.</summary>
    public bool IsEncrypted => _encryption is not null;

    /// <summary>The password that opened the file.</summary>
    internal string? Password { get; private set; }

    /// <summary>The object that holds the /Encrypt dictionary, or -1.</summary>
    internal int EncryptObjectNumber => _encryptObjNum;

    /// <summary>Encrypts an object the way the rest of this file is encrypted; the generation is part of the key.</summary>
    internal PdfIndirectObject Encrypt(PdfIndirectObject obj) => _encryption?.EncryptObject(obj, obj.Generation) ?? obj;

    /// <summary>
    ///     The encryption algorithm used to protect this document,
    ///     or <see langword="null" /> for unencrypted documents.
    /// </summary>
    public PdfEncryptionAlgorithm? EncryptionAlgorithm => _encryption?.Algorithm;

    /// <summary>
    ///     Operations permitted when the document is opened with the user password.
    ///     Returns <see cref="PdfPermissions.All" /> for unencrypted documents.
    /// </summary>
    public PdfPermissions EncryptionPermissions => _encryption?.Permissions ?? PdfPermissions.All;

    /// <summary>The raw trailer dictionary from the most-recent update section.</summary>
    // ReSharper disable once MemberCanBePrivate.Global
    public PdfDictionary Trailer { get; private set; }

    /// <summary>
    ///     <see langword="true" /> when the file is damaged and was read by recovering its structure or a stream length.
    /// </summary>
    public bool WasRepaired => _isRebuilt || _parser.FoundWrongLength;

    /// <summary>
    ///     The document catalog dictionary (<c>/Type /Catalog</c>), resolved from
    ///     the <c>/Root</c> entry in <see cref="Trailer" />.
    /// </summary>
    /// <exception cref="PdfException">Thrown when <c>/Root</c> is absent or malformed.</exception>
    // ReSharper disable once MemberCanBePrivate.Global
    public PdfDictionary Catalog => Resolve<PdfDictionary>(GetRequiredRef("Root"), "Catalog must be a dictionary.");

    /// <summary>
    ///     The document information dictionary (<c>/Info</c>), or <see langword="null" />
    ///     if the document does not carry one.
    /// </summary>
    public PdfDictionary? Info =>
        Trailer[PdfName.Info.Value] is PdfIndirectReference infoRef
            ? Resolve<PdfDictionary>(infoRef, "Info must be a dictionary.")
            : null;

    /// <summary>The number of pages the page tree leads to.</summary>
    public int PageCount => PageTree.Leaves.Count;

    /// <summary>
    ///     Clears the object cache and marks the instance as disposed.
    ///     The source byte buffer is not freed here; its lifetime is managed externally.
    /// </summary>
    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _cache.Clear();
        _objectStreamCache.Clear();
    }

    /// <summary>
    ///     Evicts all resolved objects from the in-memory cache.
    ///     Subsequent accesses will reparse from the source buffer.
    ///     Call this to reduce memory pressure after processing a large document.
    /// </summary>
    internal void TrimCache()
    {
        _cache.Clear();
        _objectStreamCache.Clear();
    }

    // ── Factory ───────────────────────────────────────────────────────────────
    /// <summary>
    ///     Opens a document and recovers it when its cross-reference data, object offsets, or root
    ///     objects are damaged; <see cref="WasRepaired" /> tells whether that was necessary.
    /// </summary>
    /// <exception cref="PdfException">Thrown when no document can be recovered.</exception>
    public static PdfDocumentCore Load(ReadOnlyMemory<byte> source, string? password = null)
    {
        (CrossReferenceTable Xref, PdfDictionary Trailer)? structure = null;
        try
        {
            structure = new PdfParser(source).ParseStructure();
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // recovered below
        }

        if (structure is { } s && s.Xref.InUseObjectNumbers.All(n => IsEntryRight(s.Xref, n)))
        {
            var core = new PdfDocumentCore(source, s.Xref, s.Trailer);
            if (!s.Trailer.Entries.Values.OfType<PdfIndirectReference>().Any(core.IsStale))
            {
                core.InitializeEncryption(password);
                if (core.HasPageTree())
                    return core;
            }
        }

        var repaired = Repair(source, structure, password);
        return repaired.HasPageTree() ? repaired : throw new PdfException("The file is damaged and its page tree cannot be recovered.");

        bool IsEntryRight(CrossReferenceTable xref, int number) => xref.GetEntry(number) is var e && (e.Type == CrossReferenceEntryType.Compressed || new PdfParser(source).HasHeaderAt(e.Offset, number, e.Generation));
    }

    /// <summary>
    ///     Rebuilds the cross-reference table from the found objects, and returns a
    ///     <see cref="PdfDocumentCore" /> suitable for reading recovered content.
    ///     Use this when <see cref="Parse" /> throws due to a corrupted xref.
    /// </summary>
    public static PdfDocumentCore Repair(ReadOnlyMemory<byte> source) => Repair(source, null, null);

    private static PdfDocumentCore Repair(ReadOnlyMemory<byte> source, (CrossReferenceTable Xref, PdfDictionary Trailer)? structure, string? password)
    {
        var parser = new PdfParser(source);
        var scanned = parser.ScanObjects();
        if (scanned.Count == 0)
            throw new PdfException("The file is not a PDF document, or is damaged beyond recovery: it contains no objects.");

        var found = new Dictionary<int, CrossReferenceEntry>();
        foreach (var (number, generation, offset, _) in scanned)
            found[number] = new CrossReferenceEntry(offset, generation, CrossReferenceEntryType.InUse); // the newest definition wins

        // A readable table still knows which objects are deleted or compressed, so only its wrong offsets are replaced.
        if (structure is { } s)
        {
            var entries = new Dictionary<int, CrossReferenceEntry>();
            foreach (var number in s.Xref.InUseObjectNumbers)
            {
                var entry = s.Xref.GetEntry(number);
                if (entry.Type == CrossReferenceEntryType.Compressed || parser.HasHeaderAt(entry.Offset, number) || found.TryGetValue(number, out entry))
                    entries[number] = entry;
            }

            var core = Create(entries, s.Trailer);
            if (core.HasPageTree() || core.FindCatalog())
                return core;
        }

        var trailer = parser.ScanTrailer() ?? scanned.Where(static o => o.Type == "XRef")
            .Select(o => (parser.ReadObject(o.Offset).Value as PdfStream)?.Dictionary)
            .LastOrDefault(static d => d?[PdfName.Root] is not null);
        var rebuilt = Create(found, trailer ?? new PdfDictionary());
        rebuilt.AddCompressedObjects(scanned.Where(o => o.Type == "ObjStm" && found[o.Number].Offset == o.Offset).Select(static o => (o.Number, o.Offset)), found);
        return rebuilt.HasPageTree() || rebuilt.FindCatalog() || trailer is not null ? rebuilt : throw new PdfException("Repair failed: could not locate document catalog.");

        PdfDocumentCore Create(Dictionary<int, CrossReferenceEntry> entries, PdfDictionary trailerDict)
        {
            var core = new PdfDocumentCore(source, new CrossReferenceTable(entries, 0), trailerDict) { _isRebuilt = true, IgnoreCorruptedObjects = true };
            // A document that needs a password must not come back as unencrypted garbage.
            core.InitializeEncryption(password);
            return core;
        }
    }

    // The members of each object stream count as defined where the stream is, so a later object replaces them.
    private void AddCompressedObjects(IEnumerable<(int Number, int Offset)> streams, Dictionary<int, CrossReferenceEntry> entries)
    {
        foreach (var (stream, offset) in streams)
        {
            try
            {
                var members = _objectStreamCache[stream] = DecodeObjectStream(stream);
                foreach (var number in members.Keys)
                {
                    if (!entries.TryGetValue(number, out var known) || known.Type == CrossReferenceEntryType.Compressed || known.Offset < offset)
                        entries[number] = new CrossReferenceEntry(stream, 0, CrossReferenceEntryType.Compressed);
                }
            }
            catch (PdfException)
            {
                // the other streams may be intact
            }
        }
    }

    // Points /Root at a catalog that leads to a page tree.
    private bool FindCatalog()
    {
        var damaged = Trailer;
        foreach (var number in _xref.InUseObjectNumbers)
        {
            if (!(ResolveIndirect(number).Value as PdfDictionary).IsCatalog())
                continue;

            Trailer = new PdfDictionary(new Dictionary<string, PdfObject>(damaged.Entries) { [PdfName.Root.Value] = new PdfIndirectReference(number, 0) });
            if (HasPageTree())
                return true;
        }

        Trailer = damaged;
        return false;
    }

    private bool HasPageTree()
    {
        try
        {
            return Resolve<PdfDictionary>(GetRefFromDict(Catalog, PdfName.Pages.Value), "Pages must be a dictionary.") is not null;
        }
        catch (PdfException)
        {
            return false;
        }
    }

    /// <summary>
    ///     Parses the structural skeleton of a PDF document from <paramref name="source" />
    ///     and returns a ready-to-use <see cref="PdfDocumentCore" />.
    ///     Only the cross-reference table and trailer dictionary are parsed at this point;
    ///     all other objects are resolved lazily on first access.
    /// </summary>
    /// <exception cref="PdfException">
    ///     Thrown when the file structure (<c>startxref</c>, cross-reference table,
    ///     or trailer dictionary) is missing or malformed.
    /// </exception>
    public static PdfDocumentCore Parse(ReadOnlyMemory<byte> source, string? password = null)
    {
        var parser = new PdfParser(source);
        var (xref, trailer) = parser.ParseStructure();
        var doc = new PdfDocumentCore(source, xref, trailer);
        doc.InitializeEncryption(password);
        return doc;
    }

    private void InitializeEncryption(string? password)
    {
        var encryptEntry = Trailer[PdfName.Encrypt];
        if (encryptEntry is null)
            return;

        PdfDictionary encryptDict;

        switch (encryptEntry)
        {
            case PdfIndirectReference r:
            {
                _encryptObjNum = r.ObjectNumber;
                // Read the /Encrypt object raw (bypassing decryption — it is never encrypted).
                var entry = _xref.GetEntry(r.ObjectNumber);
                var rawObj = entry.Type == CrossReferenceEntryType.Compressed
                    ? ResolveFromObjectStream(r.ObjectNumber, (int)entry.Offset)
                    : _parser.ReadObject(entry.Offset);
                _cache[r.ObjectNumber] = rawObj; // cache the unencrypted version
                encryptDict = rawObj.Value as PdfDictionary ?? throw new PdfException("/Encrypt entry is not a dictionary.");
                break;
            }
            case PdfDictionary d:
            {
                encryptDict = d;
                break;
            }
            default:
            {
                throw new PdfException($"Unexpected /Encrypt type: {encryptEntry.GetType().Name}.");
            }
        }

        // Get the first element of the /ID array as the file identifier.
        var fileId = Array.Empty<byte>();
        if (Trailer.Get<PdfArray>(PdfName.ID) is [PdfString idStr, ..])
            fileId = idStr.Bytes.ToArray();

        Password = password;
        _encryption = PdfEncryption.CreateReadContext(encryptDict, fileId, password ?? string.Empty)
                      ?? throw new PdfEncryptedException(
                          $"Unsupported PDF encryption (V={encryptDict.Get<PdfInteger>(PdfName.V.Value)?.Value}, " +
                          $"R={encryptDict.Get<PdfInteger>(PdfName.R.Value)?.Value})."
                      );
    }

    // ── Object resolution ─────────────────────────────────────────────────────

    /// <summary>
    ///     Follows one level of indirection: if <paramref name="obj" /> is a
    ///     <see cref="PdfIndirectReference" /> it is resolved and its value returned;
    ///     otherwise <paramref name="obj" /> is returned unchanged.
    ///     Does not recurse — call again if the resolved value is itself a reference.
    /// </summary>
    // ReSharper disable once MemberCanBePrivate.Global
    public PdfObject Dereference(PdfObject obj) => obj switch
    {
        PdfIndirectReference r => ResolveIndirect(r.ObjectNumber).Value,
        _ => obj
    };

    /// <summary>
    ///     Resolves <paramref name="reference" />, dereferences one level, and casts to
    ///     <typeparamref name="T" />.
    /// </summary>
    /// <exception cref="PdfException">
    ///     Thrown when the resolved value cannot be cast to <typeparamref name="T" />.
    ///     <paramref name="errorMessage" /> is used as the exception message.
    /// </exception>
    private T Resolve<T>(PdfIndirectReference reference, string errorMessage)
        where T : PdfObject => Dereference(ResolveIndirect(reference.ObjectNumber).Value) as T ?? throw new PdfException(errorMessage);

    /// <summary>
    ///     Resolves and parses the indirect object identified by <paramref name="objectNumber" />,
    ///     caching it for subsequent requests. A free or undefined object is null (ISO 32000-1 §7.3.10).
    /// </summary>
    /// <exception cref="PdfException">
    ///     Thrown when the object cannot be parsed or its number differs from the requested one.
    /// </exception>
    /// <exception cref="NotImplementedException">
    ///     Thrown when the object lives in a compressed object stream (§7.5.7),
    ///     which is not yet implemented.
    /// </exception>
    public PdfIndirectObject ResolveIndirect(int objectNumber)
    {
        if (_cache.TryGetValue(objectNumber, out var cached))
            return cached;

        if (!_xref.TryGetEntry(objectNumber, out var entry) || entry.IsFree)
            return new PdfIndirectObject(objectNumber, 0, PdfNull.Instance);

        PdfIndirectObject obj;
        try
        {
            obj = entry.Type == CrossReferenceEntryType.Compressed
                ? ResolveFromObjectStream(objectNumber, (int)entry.Offset)
                : _parser.ReadObject(entry.Offset);
            if (obj.ObjectNumber != objectNumber)
                throw new PdfException($"The cross-reference entry of object {objectNumber} points at object {obj.ObjectNumber}.");
        }
        catch when (IgnoreCorruptedObjects)
        {
            obj = new PdfIndirectObject(objectNumber, 0, PdfNull.Instance);
        }

        // Decrypt if the document is encrypted (skip the /Encrypt object itself).
        // Objects from an object stream were decrypted together with that stream (§7.5.7).
        if (_encryption is not null && objectNumber != _encryptObjNum && entry.Type != CrossReferenceEntryType.Compressed)
            obj = _encryption.DecryptObject(obj);

        if (_untypedPages.Contains(objectNumber) && obj.Value is PdfDictionary page)
            obj = new PdfIndirectObject(objectNumber, obj.Generation, new PdfDictionary(new Dictionary<string, PdfObject>(page.Entries) { [PdfName.Type.Value] = PdfName.Page }));

        _cache[objectNumber] = obj;

        return obj;
    }

    // ── Serialization support ─────────────────────────────────────────────────

    /// <summary>Where the "N G obj" header of an object starts, or null for an object that has no header of its own.</summary>
    internal long? OffsetOf(int objectNumber) =>
        _xref.TryGetEntry(objectNumber, out var entry) && entry is { IsFree: false, Type: not CrossReferenceEntryType.Compressed } ? entry.Offset : null;

    /// <summary>
    ///     Resolves every in-use indirect object in the document and returns them
    ///     sorted by object number. Called by the serialization layer to collect
    ///     the full object graph for a full-rewrite save.
    /// </summary>
    internal IReadOnlyList<PdfIndirectObject> CollectObjects()
    {
        if (HasPageTree())
            _ = PageTree; // finds pages without /Type, which are completed when they are resolved

        return _xref.InUseObjectNumbers
            .Select(ResolveIndirect)
            .OrderBy(static o => o.ObjectNumber)
            .ToList();
    }

    // ── Object stream resolution (§7.5.7) ────────────────────────────────────

    /// <summary>
    ///     Resolves an object that is stored inside a compressed object stream.
    ///     The stream is decoded and its embedded objects are parsed and cached so
    ///     subsequent calls for siblings from the same stream are free.
    /// </summary>
    private PdfIndirectObject ResolveFromObjectStream(int objectNumber, int streamObjNum)
    {
        if (_objectStreamCache.TryGetValue(streamObjNum, out var streamObjects))
        {
            return !streamObjects.TryGetValue(objectNumber, out var value)
                ? throw new PdfException($"Object {objectNumber} not found in object stream {streamObjNum}.")
                : new PdfIndirectObject(objectNumber, 0, value);
        }

        streamObjects = DecodeObjectStream(streamObjNum);
        _objectStreamCache[streamObjNum] = streamObjects;

        return !streamObjects.TryGetValue(objectNumber, out var value2)
            ? throw new PdfException($"Object {objectNumber} not found in object stream {streamObjNum}.")
            : new PdfIndirectObject(objectNumber, 0, value2);
    }

    // Decompresses an object stream and parses all embedded objects.
    // Returns a map from object number → decoded PdfObject.
    private Dictionary<int, PdfObject> DecodeObjectStream(int streamObjNum)
    {
        // The object stream is itself a regular in-use indirect object.
        var streamEntry = _xref.GetEntry(streamObjNum);
        if (streamEntry.Type == CrossReferenceEntryType.Compressed)
            throw new PdfException($"Object stream {streamObjNum} is itself compressed — nested object streams are not supported.");

        var streamIndirect = _parser.ReadObject(streamEntry.Offset);
        if (_encryption is not null)
            streamIndirect = _encryption.DecryptObject(streamIndirect);
        if (streamIndirect.Value is not PdfStream objStream)
            throw new PdfException($"Object {streamObjNum} is expected to be an object stream but is {streamIndirect.Value.GetType().Name}.");

        var n = (int)(objStream.Dictionary.Get<PdfInteger>(PdfName.N.Value)?.Value ??
                      throw new PdfException($"Object stream {streamObjNum} missing required /N entry."));
        var first = (int)(objStream.Dictionary.Get<PdfInteger>(PdfName.First.Value)?.Value ??
                          throw new PdfException($"Object stream {streamObjNum} missing required /First entry."));

        var decoded = StreamFilters.Decode(objStream);

        // Header section: N pairs of "<objectNumber> <byteOffset>" separated by whitespace.
        // All byte offsets are relative to the start of the body (i.e., offset <first>).
        var headerParser = new PdfParser(decoded) { IsStale = IsStale };
        var headerLexer = new Lexer(decoded);

        var index = new (int ObjNum, int Offset)[n];
        for (var i = 0; i < n; i++)
        {
            var objNum = (int)ExpectIntegerFromLexer(headerLexer);
            var byteOffset = (int)ExpectIntegerFromLexer(headerLexer);
            index[i] = (objNum, byteOffset);
        }

        // Body section: parse each object value at its declared offset within the stream.
        var result = new Dictionary<int, PdfObject>(n);
        foreach (var (objNum, byteOffset) in index)
        {
            var bodyLexer = new Lexer(decoded, first + byteOffset);
            result[objNum] = headerParser.ReadValue(bodyLexer);
        }

        return result;
    }

    private static long ExpectIntegerFromLexer(Lexer lexer)
    {
        var t = lexer.ReadNext();

        return t.Kind != PdfTokenKind.Integer
            ? throw new PdfException($"Expected integer in object stream header, got {t.Kind}.", t.Offset)
            : PdfNumericExtensions.ParseRawInteger(t.Raw.Span);
    }

    // ── Page access ───────────────────────────────────────────────────────────

    /// <summary>
    ///     The pages in order, each with the attributes it inherits (ISO 32000-1 §7.7.3.4), and the object
    ///     numbers of the other tree nodes. /Count is not used: damaged files get it wrong.
    /// </summary>
    internal (List<(int ObjNum, PdfDictionary Dict)> Leaves, HashSet<int> Nodes) PageTree => _pageTree ??= ReadPageTree();

    private (List<(int ObjNum, PdfDictionary Dict)>, HashSet<int>) ReadPageTree()
    {
        var leaves = new List<(int, PdfDictionary)>();
        var nodes = new HashSet<int>();
        var pending = new Stack<(PdfIndirectReference Reference, Dictionary<string, PdfObject> Inherited)>();
        pending.Push((GetRefFromDict(Catalog, PdfName.Pages.Value), []));
        while (pending.TryPop(out var next))
        {
            var number = next.Reference.ObjectNumber;
            // A page may be listed twice, as merging a page with itself does; following another node twice may never end.
            if (nodes.Contains(number) || Dereference(next.Reference) is not PdfDictionary node)
                continue;

            var attributes = new Dictionary<string, PdfObject>(next.Inherited);
            foreach (var key in InheritableKeys)
            {
                if (node[key] is { } value)
                    attributes[key] = value;
            }

            var kids = Dereference(node[PdfName.Kids] ?? PdfNull.Instance) as PdfArray;
            if (node.IsPage() || (kids is null && node[PdfName.Type] is null))
            {
                if (!node.IsPage())
                {
                    _ = _untypedPages.Add(number);
                    _ = _cache.Remove(number);
                    node = (PdfDictionary)ResolveIndirect(number).Value;
                }

                foreach (var (key, value) in node.Entries)
                    attributes[key] = value;
                leaves.Add((number, new PdfDictionary(attributes)));
                continue;
            }

            _ = nodes.Add(number);
            foreach (var kid in (kids?.Elements ?? []).OfType<PdfIndirectReference>().Reverse())
                pending.Push((kid, attributes));
        }

        return (leaves, nodes);
    }

    /// <summary>
    ///     Returns the page dictionary for the given 1-based <paramref name="pageNumber" />
    ///     (ISO 32000-1 §7.7.3).
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">
    ///     Thrown when <paramref name="pageNumber" /> is less than 1 or greater than <see cref="PageCount" />.
    /// </exception>
    /// <exception cref="PdfException">Thrown when the page tree declares the page but does not lead to it.</exception>
    public PdfDictionary GetPage(int pageNumber)
    {
        if (pageNumber >= 1 && pageNumber <= PageCount)
            return (PdfDictionary)ResolveIndirect(PageTree.Leaves[pageNumber - 1].ObjNum).Value;

        var declared = this.ResolveDict(Catalog[PdfName.Pages])?.Get<PdfInteger>(PdfName.Count)?.Value ?? 0;
        throw pageNumber >= 1 && pageNumber <= declared
            ? new PdfException($"The page tree declares {declared} pages, but page {pageNumber} cannot be found.")
            : new ArgumentOutOfRangeException(nameof(pageNumber), pageNumber, $"Page number must be between 1 and {PageCount}.");
    }

    /// <summary>The indirect reference of the page at the 1-based <paramref name="pageNumber" />; throws as <see cref="GetPage" /> does.</summary>
    internal PdfIndirectReference GetPageReference(int pageNumber)
    {
        _ = GetPage(pageNumber); // range check
        var page = ResolveIndirect(PageTree.Leaves[pageNumber - 1].ObjNum);
        return new PdfIndirectReference(page.ObjectNumber, page.Generation);
    }

    // ── Utilities ─────────────────────────────────────────────────────────────

    private PdfIndirectReference GetRequiredRef(string key) =>
        Trailer[key] as PdfIndirectReference ?? throw new PdfException($"Trailer is missing required /{key} indirect reference.");

    private static PdfIndirectReference GetRefFromDict(PdfDictionary dict, string key) =>
        dict[key] as PdfIndirectReference ?? throw new PdfException($"Dictionary is missing required /{key} indirect reference.");
}
