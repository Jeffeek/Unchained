using Unchained.Pdf.Abstractions;
using Unchained.Pdf.Core;
using Unchained.Pdf.Document;
using Unchained.Pdf.Engine.PageResources;

namespace Unchained.Pdf.Engine;

/// <summary>Default <see cref="INamedDestinationEditor" /> implementation.</summary>
// ReSharper disable once MemberCanBeInternal
public sealed class NamedDestinationEditor : INamedDestinationEditor
{
    /// <inheritdoc />
    public Task SetDestinationAsync(
        IPdfDocument document,
        string name,
        int pageNumber,
        CancellationToken ct = default
    ) => Task.Run(() => Mutate(document, name, pageNumber), ct);

    /// <inheritdoc />
    public Task RemoveDestinationAsync(
        IPdfDocument document,
        string name,
        CancellationToken ct = default
    ) => Task.Run(() => Mutate(document, name, 0), ct);

    private static void Mutate(IPdfDocument document, string name, int pageNumber)
    {
        var adapter = MutationHelper.Cast(nameof(document), document);
        var existing = adapter.Core.CollectObjects();

        var pageRef = pageNumber > 0 ? adapter.Core.GetPageReference(pageNumber) : null;

        var catalogObj = existing.First(static o =>
            o.Value is PdfDictionary d && d.IsCatalog()
        );
        var catDict = (PdfDictionary)catalogObj.Value;

        var finalObjects = MutationHelper.ModifyCatalog(
            adapter,
            existing,
            catEntries =>
            {
                // /Names also holds other trees, such as the embedded files.
                var names = adapter.Core.ResolveDict(catDict[PdfName.Names]);
                var namesEntries = names is null ? [] : new Dictionary<string, PdfObject>(names.Entries);

                var dests = MutationHelper.NameTreeEntriesWithout(adapter.Core.ResolveDict(names?[PdfName.Dests]), adapter.Core, name);
                if (pageRef is not null)
                    dests.Add((PdfString.FromText(name), new PdfArray([pageRef, PdfName.Fit])));

                if (dests.Count > 0)
                    namesEntries[PdfName.Dests.Value] = MutationHelper.BuildNameTree(dests);
                else
                    _ = namesEntries.Remove(PdfName.Dests.Value);

                if (namesEntries.Count > 0)
                    catEntries[PdfName.Names.Value] = new PdfDictionary(namesEntries);
                else
                    _ = catEntries.Remove(PdfName.Names.Value);
            }
        );

        MutationHelper.SerializeAndReplace(adapter, finalObjects);
    }
}
