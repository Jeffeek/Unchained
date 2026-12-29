using System.Buffers;
using System.Security.Cryptography;
using System.Text;
using Unchained.Pdf.Abstractions;
using Unchained.Pdf.Core;
using Unchained.Pdf.Document;
using Unchained.Pdf.Engine.PageResources;
using Unchained.Pdf.Models;
using Unchained.Pdf.Parsing.Filters;
using Unchained.Pdf.Writing;

namespace Unchained.Pdf.Engine;

/// <summary>
///     Adapts <see cref="PdfDocumentCore" /> to the public <see cref="IPdfDocument" /> interface.
/// </summary>
internal sealed class PdfDocumentAdapter : IPdfDocument
{
    private int _disposed;

    internal PdfDocumentAdapter(PdfDocumentCore core)
    {
        Core = core;
        Original = core.Source;
        OriginalPassword = core.Password;
        Pages = new PdfPageCollectionAdapter(core, this);
    }

    internal PdfDocumentCore Core { get; private set; }

    /// <summary>The file as it was loaded, or empty when nothing of it may reach the output, as after a redaction.</summary>
    internal ReadOnlyMemory<byte> Original { get; private set; }

    internal string? OriginalPassword { get; }

    internal void ForgetOriginal() => Original = default;

    /// <inheritdoc />
    public ReadOnlyMemory<byte> Bytes => Core.Source;

    /// <inheritdoc />
    public int PageCount => Core.PageCount;

    /// <inheritdoc />
    public IPageCollection Pages { get; private set; }

    /// <inheritdoc />
    public DocumentMetadata Metadata
    {
        get
        {
            var info = Core.Info;
            return info is null
                ? DocumentMetadata.Empty
                : new DocumentMetadata(
                    GetInfoString(info, "Title"),
                    GetInfoString(info, "Author"),
                    GetInfoString(info, "Subject"),
                    GetInfoString(info, "Keywords"),
                    GetInfoString(info, "Creator"),
                    GetInfoString(info, "Producer"),
                    PdfDate.Parse(GetInfoString(info, "CreationDate")),
                    PdfDate.Parse(GetInfoString(info, PdfName.ModDate.Value))
                );
        }
    }

    /// <inheritdoc />
    public bool IsEncrypted => Core.IsEncrypted;

    /// <inheritdoc />
    public PdfPermissions Permissions => Core.EncryptionPermissions;

    /// <inheritdoc />
    public PdfEncryptionAlgorithm? CryptoAlgorithm => Core.EncryptionAlgorithm;

    /// <inheritdoc />
    public bool IsDisposed => _disposed == 1;

    /// <inheritdoc />
    public bool WasRepaired => Core.WasRepaired;

    /// <inheritdoc />
    public bool HasSignatures => PdfSignatureVerifier.HasSignature(Core);

    /// <inheritdoc />
    public bool HasXfaForm => Core.ResolveAny(Core.ResolveDict(Core.Catalog[PdfName.AcroForm])?["XFA"]) is PdfStream or PdfArray { Count: > 0 };

    /// <inheritdoc />
    public bool IsLinearized => Core.IsLinearized;

    /// <inheritdoc />
    public bool IsTagged
    {
        get
        {
            var markInfo = Core.Catalog[PdfName.MarkInfo];
            var dict = Core.ResolveDict(markInfo);
            return dict?[PdfName.Marked] is PdfBoolean { Value: true };
        }
    }

    /// <inheritdoc />
    public bool IsPdfaCompliant
    {
        get
        {
            var xmp = GetXmpMetadata();
            return xmp is not null &&
                   xmp.Contains("pdfaid", StringComparison.OrdinalIgnoreCase) &&
                   (xmp.Contains("part>1", StringComparison.Ordinal) ||
                    xmp.Contains("part>2", StringComparison.Ordinal) ||
                    xmp.Contains("part>3", StringComparison.Ordinal));
        }
    }

    /// <inheritdoc />
    public bool IsPdfUaCompliant
    {
        get
        {
            var xmp = GetXmpMetadata();
            return xmp is not null && xmp.Contains(PdfConstants.PdfAIdentifier, StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <inheritdoc />
    public (string First, string Second)? Id
    {
        get
        {
            var idArr = Core.Trailer.Get<PdfArray>(PdfName.ID);
            if (idArr is null || idArr.Count < 2)
                return null;

            var first = IdEntryToHex(idArr[0]);
            var second = IdEntryToHex(idArr[1]);

            return (first, second);
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
            Core.Dispose();
    }

    /// <inheritdoc />
    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }

    // ── Viewer preferences ────────────────────────────────────────────────────

    /// <inheritdoc />
    public ViewerPreferences GetViewerPreferences()
    {
        var vp = Core.ResolveDict(Core.Catalog[PdfName.ViewerPreferences]);

        return vp is null
            ? ViewerPreferences.Default
            : new ViewerPreferences(
                vp[PdfName.HideToolbar] is PdfBoolean { Value: true },
                vp[PdfName.HideMenubar] is PdfBoolean { Value: true },
                vp[PdfName.HideWindowUI] is PdfBoolean { Value: true },
                vp[PdfName.FitWindow] is PdfBoolean { Value: true },
                vp[PdfName.CenterWindow] is PdfBoolean { Value: true },
                vp[PdfName.DisplayDocTitle] is PdfBoolean { Value: true },
                (vp.GetName("Direction") ?? string.Empty) == "R2L" ? ReadingDirection.RightToLeft : ReadingDirection.LeftToRight,
                (vp.GetName("Duplex") ?? string.Empty) switch
                {
                    "Simplex" => DuplexMode.Simplex,
                    "DuplexFlipShortEdge" => DuplexMode.DuplexFlipShortEdge,
                    "DuplexFlipLongEdge" => DuplexMode.DuplexFlipLongEdge,
                    _ => DuplexMode.None
                },
                ParsePageMode(vp.GetName("NonFullScreenPageMode"))
            );
    }

    /// <inheritdoc />
    public PageLayout PageLayout => (Core.Catalog.GetName(PdfName.PageLayout.Value) ?? string.Empty) switch
    {
        "SinglePage" => PageLayout.SinglePage,
        "OneColumn" => PageLayout.OneColumn,
        "TwoColumnLeft" => PageLayout.TwoColumnLeft,
        "TwoColumnRight" => PageLayout.TwoColumnRight,
        "TwoPageLeft" => PageLayout.TwoPageLeft,
        "TwoPageRight" => PageLayout.TwoPageRight,
        _ => PageLayout.Default
    };

    /// <inheritdoc />
    public PageMode PageMode => ParsePageMode(Core.Catalog.GetName(PdfName.PageMode.Value));

    // ── XMP metadata ──────────────────────────────────────────────────────────

    /// <inheritdoc />
    public string? GetXmpMetadata()
    {
        var metaRef = Core.Catalog[PdfName.Metadata];
        var stream = Core.ResolveStream(metaRef);
        if (stream is null)
            return null;

        var decoded = StreamFilters.Decode(stream);
        return Encoding.UTF8.GetString(decoded.Span);
    }

    // ── Named destinations ────────────────────────────────────────────────────

    /// <inheritdoc />
    public IReadOnlyList<NamedDestination> GetNamedDestinations()
    {
        var result = new List<NamedDestination>();
        var catalog = Core.Catalog;

        // Try /Names /Dests name tree (PDF 1.2+)
        var namesDict = Core.ResolveDict(catalog[PdfName.Names]);
        var destsTree = Core.ResolveDict(namesDict?[PdfName.Dests]);
        if (destsTree is not null)
            CollectNameTree(destsTree, result);

        // Legacy /Dests dict (PDF 1.0)
        var legacyDests = Core.ResolveDict(catalog[PdfName.Dests]);

        if (legacyDests is null)
            return result;

        foreach (var (name, value) in legacyDests.Entries)
        {
            var resolved = value is PdfIndirectReference r
                ? Core.ResolveIndirect(r.ObjectNumber).Value
                : value;
            var pageNum = ResolveDestPageFromObject(resolved);
            if (pageNum > 0)
                result.Add(new NamedDestination(name, pageNum));
        }

        return result;
    }

    public IReadOnlyList<OptionalContentGroup> GetLayers()
    {
        var result = new List<OptionalContentGroup>();
        var ocProps = Core.ResolveDict(Core.Catalog[PdfName.OCProperties]);
        if (ocProps is null)
            return result;

        // Collect the set of OCGs that are OFF in the default (/D) configuration.
        var off = new HashSet<int>();
        var defaultCfg = Core.ResolveDict(ocProps[PdfName.D]);
        if (defaultCfg?[PdfName.OFF] is PdfArray offArr)
        {
            foreach (var offRef in offArr.Elements.OfType<PdfIndirectReference>())
                _ = off.Add(offRef.ObjectNumber);
        }

        if (ocProps[PdfName.OCGs] is not PdfArray ocgs)
            return result;

        foreach (var r in ocgs.Elements.OfType<PdfIndirectReference>())
        {
            if (Core.ResolveIndirect(r.ObjectNumber).Value is not PdfDictionary ocg)
                continue;

            var name = ocg[PdfName.Name] is PdfString s
                ? s.ToText()
                : string.Empty;
            result.Add(new OptionalContentGroup(name, r.ObjectNumber, !off.Contains(r.ObjectNumber)));
        }

        return result;
    }

    // ── Bookmarks ─────────────────────────────────────────────────────────────

    /// <inheritdoc />
    public IReadOnlyList<Bookmark> GetBookmarks()
    {
        var outlines = Core.ResolveDict(Core.Catalog[PdfName.Outlines]);
        return outlines is null ? [] : ReadOutlineLevel(outlines, NamedPages(), new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance) { outlines }, 0);
    }

    /// <inheritdoc />
    public IReadOnlyList<FormField> GetFormFields() =>
    [
        .. FormFieldNode.ReadAll(Core).Select(f =>
            {
                var values = f.GetValues(Core);
                return new FormField(f.Name, (Core.GetInherited(f.Dict, PdfName.FT) as PdfName)?.Value ?? string.Empty, values is [var value] ? value : null) { Values = values.Count > 1 ? values : null };
            }
        )
    ];

    /// <summary>
    ///     Disposes the current core and replaces it with <paramref name="newCore" />.
    ///     Called by <see cref="TableGenerator" /> and <see cref="DocumentMerger" /> after
    ///     in-place document mutation (e.g. <c>AppendTableAsync</c>, <c>MergeAsync</c>).
    /// </summary>
    internal void ReplaceCore(PdfDocumentCore newCore)
    {
        Core.Dispose();
        Core = newCore;
        Pages = new PdfPageCollectionAdapter(Core, this);
    }

    private static string IdEntryToHex(PdfObject obj) =>
        obj is PdfString s
            ? BitConverter.ToString(s.Bytes.ToArray()).Replace("-", string.Empty)
            : string.Empty;

    /// <summary>
    ///     Performs a full-rewrite serialization: collects every in-use indirect object
    ///     from the document, rebuilds the xref table with fresh byte offsets, and
    ///     writes a clean PDF via <see cref="PdfWriter" />.
    /// </summary>
    internal byte[] Serialize(SaveOptions? options)
    {
        if (options?.Incremental == true)
        {
            if (options.Encryption is not null || options.Linearize || options.OptimizeSize || options.AllowReusePageContent)
                throw new ArgumentException("An incremental save cannot be combined with encryption, linearization or size optimization.", nameof(options));
            if (Original.IsEmpty)
                throw new PdfException("A redacted document cannot be saved incrementally: the original file still holds the removed content.");

            return IncrementalUpdate.Write(Original, OriginalPassword, Core.CollectObjects(), Core.Trailer);
        }

        var objects = Core.CollectObjects().ToList();

        // ── OptimizeSize — compress streams + deduplicate objects ─────────────
        if (options?.OptimizeSize == true)
        {
            // Run both optimizers in-place via the mutation helpers before collecting.
            DocumentOptimizer.OptimizeInPlace(this);
            DocumentOptimizer.OptimizeResourcesInPlace(this);
            objects = [.. Core.CollectObjects()];
        }

        // ── AllowReusePageContent — deduplicate identical content streams ──────
        if (options?.AllowReusePageContent == true)
            objects = DeduplicateContentStreams(objects);

        var maxObjNum = objects.Count > 0 ? objects.Max(static o => o.ObjectNumber) : 0;

        var trailerEntries = new Dictionary<string, PdfObject>
        {
            [PdfName.Size.Value] = new PdfInteger(maxObjNum + 1),
            [PdfName.Root.Value] = Core.Trailer[PdfName.Root] ?? throw new PdfException("Document trailer is missing required /Root entry.")
        };

        var version = options?.Version switch
        {
            PdfVersion.Pdf14 or PdfVersion.PdfA1B => "1.4",
            PdfVersion.Pdf15 => "1.5",
            _ => "1.7"
        };
        NormalizeCatalog(objects, trailerEntries[PdfName.Root.Value]);

        if (Core.Trailer[PdfName.Info] is { } infoRef)
            trailerEntries[PdfName.Info.Value] = infoRef;

        if (Core.Trailer[PdfName.ID] is { } fileIdentifier)
            trailerEntries[PdfName.ID.Value] = fileIdentifier;

        objects = PdfReachability.Prune(objects, new PdfDictionary(trailerEntries));
        if (options?.Encryption is null && trailerEntries.TryGetValue(PdfName.ID.Value, out var identifier))
            trailerEntries[PdfName.ID.Value] = IncrementalUpdate.RenewIdentifier(identifier, objects);

        // ── Encryption ───────────────────────────────────────────────────────
        if (options?.Encryption is { } encOpts)
        {
            // Generate a fresh /ID for this save (required for key derivation).
            var fileId = RandomNumberGenerator.GetBytes(16);
            var (ctx, encryptDict) = PdfEncryption.CreateWriteContext(encOpts, fileId);

            var encObjNum = maxObjNum + 1;
            var encryptRef = new PdfIndirectReference(encObjNum, 0);
            trailerEntries[PdfName.Encrypt.Value] = encryptRef;
            trailerEntries[PdfName.ID.Value] = new PdfArray([new PdfString(fileId), new PdfString(fileId)]);
            trailerEntries[PdfName.Size.Value] = new PdfInteger(encObjNum + 1);

            var encryptObject = new PdfIndirectObject(encObjNum, 0, encryptDict);
            var trailer = new PdfDictionary(trailerEntries);
            if (options.Linearize && LinearizedWriter.Write([.. objects, encryptObject], trailer, Core, version, FindOpenPage(), ctx) is { } linearized)
                return linearized;

            // Encrypt all objects except the /Encrypt dict itself.
            var encryptedObjects = objects
                .Select(o => ctx.EncryptObject(o))
                .Append(encryptObject)
                .ToList();

            var buffer = new ArrayBufferWriter<byte>();
            using var writer = new PdfWriter(buffer);
            writer.Write(encryptedObjects, trailer, version);
            return buffer.WrittenMemory.ToArray();
        }

        // ── Unencrypted path ─────────────────────────────────────────────────
        {
            var trailer = new PdfDictionary(trailerEntries);

            if (options?.Linearize == true && LinearizedWriter.Write(objects, trailer, Core, version, FindOpenPage()) is { } linearized)
                return linearized;

            var buffer = new ArrayBufferWriter<byte>();
            using var writer = new PdfWriter(buffer);
            writer.Write(objects, trailer, version);
            return buffer.WrittenMemory.ToArray();
        }
    }

    // The catalog must name its type (§7.7.2), and its /Version would override the header (§7.5.2).
    private static void NormalizeCatalog(List<PdfIndirectObject> objects, PdfObject root)
    {
        var index = objects.FindIndex(o => o.ObjectNumber == (root as PdfIndirectReference)?.ObjectNumber);
        if (index < 0 || objects[index].Value is not PdfDictionary catalog || (catalog.IsCatalog() && catalog["Version"] is null))
            return;

        var entries = new Dictionary<string, PdfObject>(catalog.Entries) { [PdfName.Type.Value] = PdfName.Catalog };
        _ = entries.Remove("Version");
        objects[index] = new PdfIndirectObject(objects[index].ObjectNumber, 0, new PdfDictionary(entries));
    }

    private static PageMode ParsePageMode(string? name) => (name ?? string.Empty) switch
    {
        "UseNone" => PageMode.UseNone,
        "UseOutlines" => PageMode.UseOutlines,
        "UseThumbs" => PageMode.UseThumbs,
        "FullScreen" => PageMode.FullScreen,
        "UseOC" => PageMode.UseOC,
        "UseAttachments" => PageMode.UseAttachments,
        _ => PageMode.Default
    };

    private void CollectNameTree(PdfDictionary node, ICollection<NamedDestination> result) =>
        MutationHelper.CollectTree(
            node,
            Core,
            result,
            PdfName.Names.Value,
            (_, arr, i, _) =>
            {
                var key = arr[i] is PdfString ks
                    ? ks.ToText()
                    : (arr[i] as PdfName)?.Value ?? string.Empty;
                if (key.Length == 0) return null;

                var dest = arr[i + 1] is PdfIndirectReference nr
                    ? Core.ResolveIndirect(nr.ObjectNumber).Value
                    : arr[i + 1];
                var pageNum = ResolveDestPageFromObject(dest);
                return pageNum > 0 ? new NamedDestination(key, pageNum) : null;
            }
        );

    // A damaged outline can lead back to an item or nest without end, so each item is read once and only so deep.
    private List<Bookmark> ReadOutlineLevel(PdfDictionary node, Lazy<Dictionary<string, int>> names, HashSet<PdfDictionary> seen, int depth)
    {
        var result = new List<Bookmark>();
        for (var current = Core.ResolveDict(node[PdfName.First]); current is not null && seen.Add(current); current = Core.ResolveDict(current[PdfName.Next]))
        {
            var title = current[PdfName.Title] is PdfString ts
                ? ts.ToText()
                : string.Empty;

            var pageNum = ResolveDestPage(current, names);
            var children = depth + 1 < PdfConstants.MaxOutlineDepth ? ReadOutlineLevel(current, names, seen, depth + 1) : [];

            var origin = ReadOrigin(current, pageNum);
            result.Add(new Bookmark(title, pageNum, children.Count > 0 ? children : null) { Uri = BookmarkEditor.UriOf(origin.Entries), Origin = origin });
        }

        return result;
    }

    // What writing the item back needs. Resolved as far as possible, so that it holds in a rebuilt or another file too.
    private BookmarkOrigin ReadOrigin(PdfDictionary item, int pageNumber)
    {
        var entries = new Dictionary<string, PdfObject>();
        foreach (var key in (ReadOnlySpan<string>)["A", "Dest", "C", "F", "SE"])
        {
            // A structure element has to stay a reference.
            if (item[key] is { } value)
                entries[key] = key == "SE" ? value : Core.ResolveAny(value)!;
        }

        if (entries.GetValueOrDefault("A") is PdfDictionary action && action.GetName("S") == "GoTo" && action["D"] is { } target)
            entries["A"] = new PdfDictionary(new Dictionary<string, PdfObject>(action.Entries) { ["D"] = Core.ResolveAny(target)! });

        return new BookmarkOrigin(Core.Identity, pageNumber, Core.ResolveAny(item[PdfName.Count]) is PdfInteger { Value: < 0 }, entries);
    }

    // The index of the page that /OpenAction shows, 0 without one (§12.3.2, §12.6.4.2).
    private int FindOpenPage()
    {
        var target = Core.ResolveAny(Core.Catalog[PdfName.OpenAction]);
        if (target is PdfDictionary action)
            target = action.GetName("S") == "GoTo" ? action["D"] : null;
        return Math.Max(0, PageOfDestination(target, NamedPages()) - 1);
    }

    // Built on first use: without named targets no name tree has to be read.
    internal Lazy<Dictionary<string, int>> NamedPages() =>
        new(() => GetNamedDestinations().DistinctBy(static d => d.Name).ToDictionary(static d => d.Name, static d => d.PageNumber, StringComparer.Ordinal));

    // The page of a destination: explicit, or the name or string of a named one (§12.3.2.3). 0 if there is none.
    internal int PageOfDestination(PdfObject? target, Lazy<Dictionary<string, int>> names) =>
        Core.ResolveAny(target) switch
        {
            null => 0,
            PdfName n => names.Value.GetValueOrDefault(n.Value),
            PdfString s => names.Value.GetValueOrDefault(s.ToText()),
            var explicitOne => ResolveDestPageFromObject(explicitOne)
        };

    // Resolves a destination: an array, or a dictionary that has it in /D (§12.3.2.3).
    private int ResolveDestPageFromObject(PdfObject dest)
    {
        var arr = dest switch
        {
            PdfArray a => a,
            PdfDictionary d => Core.ResolveAny(d["D"] ?? d[PdfName.Dest]) as PdfArray,
            _ => null
        };
        if (arr is null || arr.Count == 0)
            return 0;

        if (arr[0] is not PdfIndirectReference pageRef)
            return 0;

        for (var i = 1; i <= Core.PageCount; i++)
        {
            if (ReferenceEquals(Core.GetPage(i), Core.Dereference(pageRef)))
                return i;
        }

        return 0;
    }

    // /Dest, or else the /D of a GoTo action (§12.3.3, §12.6.4.2).
    private int ResolveDestPage(PdfDictionary item, Lazy<Dictionary<string, int>> names)
    {
        var target = item[PdfName.Dest];
        if (target is null && Core.ResolveDict(item[PdfName.A]) is { } action && action.GetName("S") == "GoTo")
            target = action["D"];
        return PageOfDestination(target, names);
    }

    // Deduplicates identical content stream objects across pages.
    // Uses SHA256 of stream bytes as the hash key; canonical = lowest object number.
    private static List<PdfIndirectObject> DeduplicateContentStreams(
        IReadOnlyList<PdfIndirectObject> objects
    )
    {
        var seenHashes = new Dictionary<string, int>(StringComparer.Ordinal);
        var remapping = new Dictionary<int, int>();

        // Only deduplicate unfiltered, non-empty content streams (plain operators).
        var candidates = objects
            .Where(static o =>
                o.Value is PdfStream stream &&
                stream.Dictionary[PdfName.Filter] is null &&
                stream.Data.Length != 0
            );
        foreach (var obj in candidates)
        {
            var stream = (PdfStream)obj.Value;
            var hash = Convert.ToBase64String(
                SHA256.HashData(stream.Data.Span)
            );

            if (seenHashes.TryGetValue(hash, out var canonical))
                remapping[obj.ObjectNumber] = canonical;
            else
                seenHashes[hash] = obj.ObjectNumber;
        }

        return remapping.Count == 0
            ? [.. objects]
            :
            [
                .. objects
                    .Where(o => !remapping.ContainsKey(o.ObjectNumber))
                    .Select(o => PdfObjectRemapper.RemapSelective(o, remapping) as PdfIndirectObject ?? o)
            ];
    }

    private static string? GetInfoString(PdfDictionary info, string key) =>
        info[key] is not PdfString str
            ? null
            : str.ToText();
}
