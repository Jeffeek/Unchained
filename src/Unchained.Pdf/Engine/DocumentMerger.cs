using Unchained.Pdf.Abstractions;
using Unchained.Pdf.Core;
using Unchained.Pdf.Document;
using Unchained.Pdf.Models;

namespace Unchained.Pdf.Engine;

/// <summary>
///     Default <see cref="IDocumentMerger" /> implementation.
///     Source documents are processed sequentially so that peak memory is proportional
///     to the largest single source file, not the total size of all inputs.
/// </summary>
// ReSharper disable once MemberCanBeInternal
public sealed class DocumentMerger : IDocumentMerger
{
    /// <inheritdoc />
    public Task<IPdfDocument> MergeAsync(
        IReadOnlyList<IPdfDocument> documents,
        MergeOptions options,
        CancellationToken ct = default
    ) => Task.Run(
        () => MergeSources(documents.Select(static d => new MergeSource(d)).ToList(), options),
        ct
    );

    /// <inheritdoc />
    public Task<IPdfDocument> MergeAsync(
        IReadOnlyList<Stream> streams,
        MergeOptions options,
        CancellationToken ct = default
    ) => MergeStreamsAsync(streams, options, ct);

    /// <inheritdoc />
    public Task<IPdfDocument> MergeAsync(
        IReadOnlyList<MergeSource> sources,
        MergeOptions options,
        CancellationToken ct = default
    ) => Task.Run(() => MergeSources(sources, options), ct);

    // ── Implementation ────────────────────────────────────────────────────────

    private static IPdfDocument MergeSources(IReadOnlyList<MergeSource> sources, MergeOptions options)
    {
        if (sources.Count == 0)
            throw new ArgumentException("At least one source document is required.", nameof(sources));

        var assembler = new DocumentAssembler(options);
        var pages = new List<PdfIndirectReference>();
        foreach (var source in sources)
        {
            var core = MutationHelper.Cast(nameof(sources), source.Document).Core;
            var leaves = core.PageTree.Leaves;
            pages.AddRange(assembler.Add(core, source.PageRanges is null ? leaves : Select(source, leaves), false));
        }

        return Finish(assembler, pages, options);
    }

    private static List<(int ObjNum, PdfDictionary Dict)> Select(MergeSource source, List<(int ObjNum, PdfDictionary Dict)> leaves)
    {
        var result = new List<(int ObjNum, PdfDictionary Dict)>();
        foreach (var (start, end) in source.PageRanges!)
        {
            if (start < 1 || end > leaves.Count || start > end)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(source),
                    (start, end),
                    $"Page range [{start}, {end}] is outside the document bounds [1, {leaves.Count}]."
                );
            }

            result.AddRange(leaves[(start - 1)..end]);
        }

        return result;
    }

    // Sequential: parse, take over, dispose, so that only one source is open at a time.
    private static async Task<IPdfDocument> MergeStreamsAsync(IReadOnlyList<Stream> streams, MergeOptions options, CancellationToken ct)
    {
        if (streams.Count == 0)
            throw new ArgumentException("At least one source stream is required.", nameof(streams));

        var assembler = new DocumentAssembler(options);
        var pages = new List<PdfIndirectReference>();
        foreach (var stream in streams)
        {
            ct.ThrowIfCancellationRequested();

            using var ms = new MemoryStream();
            await stream.CopyToAsync(ms, ct).ConfigureAwait(false);
            using var core = PdfDocumentCore.Load(ms.ToArray());
            pages.AddRange(assembler.Add(core, core.PageTree.Leaves, true));
        }

        return Finish(assembler, pages, options);
    }

    private static IPdfDocument Finish(DocumentAssembler assembler, IReadOnlyList<PdfIndirectReference> pages, MergeOptions options)
    {
        var result = assembler.Build(pages, false);
        if (options.OptimizeResources)
            DocumentOptimizer.OptimizeResourcesInPlace(result);
        return result;
    }
}
