using Unchained.Pdf.Abstractions;
using Unchained.Pdf.Core;
using Unchained.Pdf.Document;
using Unchained.Pdf.Engine.PageResources;
using Unchained.Pdf.Models;
using Unchained.Pdf.Parsing.Filters;

namespace Unchained.Pdf.Engine;

/// <summary>Default <see cref="IEmbeddedFileEditor" /> implementation.</summary>
// ReSharper disable once MemberCanBeInternal
public sealed class EmbeddedFileEditor : IEmbeddedFileEditor
{
    /// <inheritdoc />
    public IReadOnlyList<EmbeddedFile> GetEmbeddedFiles(IPdfDocument document)
    {
        var adapter = MutationHelper.Cast(nameof(document), document);
        return CollectEmbeddedFiles(adapter.Core);
    }

    /// <inheritdoc />
    public Task AddEmbeddedFileAsync(
        IPdfDocument document,
        EmbeddedFile file,
        CancellationToken ct = default
    )
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(file);
        var adapter = MutationHelper.Cast(nameof(document), document);
        return Task.Run(() => AddEmbeddedFile(adapter, file), ct);
    }

    /// <inheritdoc />
    public Task RemoveEmbeddedFileAsync(
        IPdfDocument document,
        string name,
        CancellationToken ct = default
    )
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var adapter = MutationHelper.Cast(nameof(document), document);
        return Task.Run(() => RemoveEmbeddedFile(adapter, name), ct);
    }

    /// <inheritdoc />
    public Task EnablePortfolioModeAsync(
        IPdfDocument document,
        CancellationToken ct = default
    )
    {
        ArgumentNullException.ThrowIfNull(document);
        var adapter = MutationHelper.Cast(nameof(document), document);
        return Task.Run(() => SetPortfolioMode(adapter, true), ct);
    }

    /// <inheritdoc />
    public Task DisablePortfolioModeAsync(
        IPdfDocument document,
        CancellationToken ct = default
    )
    {
        ArgumentNullException.ThrowIfNull(document);
        var adapter = MutationHelper.Cast(nameof(document), document);
        return Task.Run(() => SetPortfolioMode(adapter, false), ct);
    }

    // ── Read ──────────────────────────────────────────────────────────────────

    private static IReadOnlyList<EmbeddedFile> CollectEmbeddedFiles(PdfDocumentCore core)
    {
        var result = new List<EmbeddedFile>();
        var names = core.ResolveDict(core.Catalog[PdfName.Names]);
        var efTree = names is not null ? core.ResolveDict(names[PdfName.EmbeddedFiles]) : null;
        if (efTree is null)
            return result;

        CollectNameTree(efTree, core, result);
        return result;
    }

    private static void CollectNameTree(
        PdfDictionary node,
        PdfDocumentCore core,
        ICollection<EmbeddedFile> result
    ) =>
        MutationHelper.CollectTree(
            node,
            core,
            result,
            PdfName.Names.Value,
            (_, arr, i, _) =>
            {
                var key = arr[i].ReadText();
                if (key.Length == 0)
                    return null;

                var fileSpec = core.ResolveDict(arr[i + 1]);
                return fileSpec is null ? null : BuildEmbeddedFile(key, fileSpec, core);
            }
        );

    private static EmbeddedFile? BuildEmbeddedFile(
        string name,
        PdfDictionary fileSpec,
        PdfDocumentCore core
    )
    {
        var fileName = fileSpec[PdfName.UF] is PdfString uf
            ? uf.ToText()
            : fileSpec[PdfName.F] is PdfString f
                ? f.ToText()
                : name;

        var desc = fileSpec[PdfName.Desc] is PdfString ds
            ? ds.ToText()
            : null;

        var efDict = core.ResolveDict(fileSpec[PdfName.EF]);
        var streamObj = core.ResolveStream(efDict?[PdfName.F]);

        if (streamObj is null)
            return null;

        var mimeType = core.ResolveAny(streamObj.Dictionary[PdfName.Subtype]) is PdfName mtn ? mtn.Value : null;

        byte[] data;
        try
        {
            data = StreamFilters.Decode(streamObj).ToArray();
        }
        catch
        {
            data = streamObj.Data.ToArray();
        }

        return new EmbeddedFile(name, fileName, desc, mimeType, data);
    }

    // ── Write ─────────────────────────────────────────────────────────────────

    private static void AddEmbeddedFile(PdfDocumentAdapter adapter, EmbeddedFile file)
    {
        var (existing, maxObj) = MutationHelper.CollectWithMax(adapter);
        var builder = new ObjectGraphBuilder(maxObj + 1);

        // Compress file data with FlateDecode.
        var compressed = DocumentOptimizer.Compress(file.Data);

        // Build the embedded file stream.
        var efStreamEntries = new Dictionary<string, PdfObject>
        {
            [PdfName.Type.Value] = PdfName.EmbeddedFile,
            [PdfName.Filter.Value] = PdfName.FlateDecode,
            [PdfName.Length.Value] = new PdfInteger(compressed.Length),
            ["Params"] = new PdfDictionary(
                new Dictionary<string, PdfObject>
                {
                    ["Size"] = new PdfInteger(file.Data.Length)
                }
            )
        };
        if (file.MimeType is not null)
            efStreamEntries[PdfName.Subtype.Value] = PdfName.Get(file.MimeType);

        var efStreamRef = builder.Add(
                new PdfStream(new PdfDictionary(efStreamEntries), compressed)
            )
            .ToReference();

        // Build the file specification dictionary.
        var fileSpecEntries = new Dictionary<string, PdfObject>
        {
            [PdfName.Type.Value] = PdfName.Filespec,
            [PdfName.F.Value] = PdfString.FromText(file.FileName),
            ["UF"] = PdfString.FromText(file.FileName),
            ["EF"] = new PdfDictionary(
                new Dictionary<string, PdfObject>
                {
                    [PdfName.F.Value] = efStreamRef
                }
            )
        };
        if (file.Description is not null)
            fileSpecEntries["Desc"] = PdfString.FromText(file.Description);

        var fileSpecRef = builder.Add(new PdfDictionary(fileSpecEntries)).ToReference();

        // Update /Names /EmbeddedFiles name tree.
        var (catalogIdx, catalogDict) = MutationHelper.GetCatalogDict(adapter, existing);
        var catalogEntries = new Dictionary<string, PdfObject>(catalogDict.Entries);

        // Get or create /Names dict.
        var namesRef = catalogEntries.GetValueOrDefault(PdfName.Names.Value);
        var namesDict = adapter.Core.ResolveDict(namesRef) is { } nd ? new Dictionary<string, PdfObject>(nd.Entries) : [];

        // Build a flat /EmbeddedFiles name tree leaf — collect existing + new.
        var efTree = namesDict.GetValueOrDefault("EmbeddedFiles");
        var efDict = adapter.Core.ResolveDict(efTree);

        var existingPairs = efDict?.Get<PdfArray>(PdfName.Names) is { } oldNames
            ? PairsWithout(oldNames, file.Name) // replaces any entry with the same name
            : [];

        existingPairs.Add(PdfString.FromText(file.Name));
        existingPairs.Add(fileSpecRef);

        ReplaceNameTree(adapter, existing, builder, catalogIdx, catalogEntries, namesDict, existingPairs);
    }

    private static void RemoveEmbeddedFile(PdfDocumentAdapter adapter, string name)
    {
        var existing = adapter.Core.CollectObjects().ToList();
        var (found, catalogIdx, catalogDict) = MutationHelper.TryGetCatalogDict(adapter, existing);
        if (!found)
            return;

        var namesObj = catalogDict[PdfName.Names];
        var namesDict = adapter.Core.ResolveDict(namesObj);
        if (namesDict is null)
            return;

        var efObj = namesDict[PdfName.EmbeddedFiles];
        var efDict = adapter.Core.ResolveDict(efObj);
        if (efDict?.Get<PdfArray>(PdfName.Names) is not { } oldNames)
            return;

        var newPairs = PairsWithout(oldNames, name);

        // Rebuild catalog with updated name tree.
        var maxObj = existing.Max(static o => o.ObjectNumber);
        var builder = new ObjectGraphBuilder(maxObj + 1);

        ReplaceNameTree(
            adapter,
            existing,
            builder,
            catalogIdx,
            new Dictionary<string, PdfObject>(catalogDict.Entries),
            new Dictionary<string, PdfObject>(namesDict.Entries),
            newPairs
        );
    }

    // The key/value pairs of a /Names array without the entries called name.
    private static List<PdfObject> PairsWithout(PdfArray names, string name)
    {
        var pairs = new List<PdfObject>();
        for (var i = 0; i + 1 < names.Count; i += 2)
        {
            if (names[i].ReadText() == name)
                continue;

            pairs.Add(names[i]);
            pairs.Add(names[i + 1]);
        }

        return pairs;
    }

    // Writes pairs as the new /EmbeddedFiles leaf under a new /Names dictionary and saves the document.
    private static void ReplaceNameTree(
        PdfDocumentAdapter adapter,
        List<PdfIndirectObject> existing,
        ObjectGraphBuilder builder,
        int catalogIdx,
        Dictionary<string, PdfObject> catalogEntries,
        Dictionary<string, PdfObject> namesEntries,
        List<PdfObject> pairs
    )
    {
        var treeRef = builder.Add(
                new PdfDictionary(
                    new Dictionary<string, PdfObject>
                    {
                        [PdfName.Names.Value] = new PdfArray(pairs)
                    }
                )
            )
            .ToReference();

        namesEntries["EmbeddedFiles"] = treeRef;
        catalogEntries[PdfName.Names.Value] = builder.Add(new PdfDictionary(namesEntries)).ToReference();

        existing[catalogIdx] = new PdfIndirectObject(existing[catalogIdx].ObjectNumber, 0, new PdfDictionary(catalogEntries));

        var allObjects = existing.Concat(builder.Objects).ToList();
        MutationHelper.SerializeAndReplace(adapter, allObjects);
    }

    private static void SetPortfolioMode(PdfDocumentAdapter adapter, bool enable) => _ = enable
        ? MutationHelper.TryApplyCatalogMutation(
            adapter,
            static entries =>
            {
                if (entries.ContainsKey("Collection"))
                    return; // already enabled

                entries[PdfName.Collection.Value] = new PdfDictionary(
                    new Dictionary<string, PdfObject>
                    {
                        ["Type"] = PdfName.Collection,
                        ["Sort"] = new PdfDictionary(
                            new Dictionary<string, PdfObject>
                            {
                                [PdfName.S.Value] = PdfName.ModDate,
                                [PdfName.A.Value] = PdfBoolean.True
                            }
                        )
                    }
                );
            }
        )
        : MutationHelper.TryApplyCatalogMutation(
            adapter,
            static entries =>
            {
                _ = entries.Remove("Collection");
            }
        );
}
