using Unchained.Pdf.Abstractions;
using Unchained.Pdf.Core;
using Unchained.Pdf.Document;
using Unchained.Pdf.Models;

namespace Unchained.Pdf.Engine;

/// <summary>
///     Default <see cref="IPageOrganizer" /> implementation. Page operations rebuild the
///     document's <c>/Pages</c> tree as a single flat node so the resulting page order is
///     explicit and unambiguous.
///     <para>
///         In-place operations (rotate, delete, reorder) preserve every page leaf's object number,
///         so back-references (annotation <c>/P</c>, outline <c>/Dest</c>, structure-tree <c>/Pg</c>)
///         remain valid. Inheritable page attributes (<c>/MediaBox</c>, <c>/CropBox</c>,
///         <c>/Resources</c>, <c>/Rotate</c>) are baked onto each leaf before interior page-tree
///         nodes are dropped, per ISO 32000-1 §7.7.3.4.
///     </para>
/// </summary>
public sealed class PageOrganizer : IPageOrganizer
{

    /// <inheritdoc />
    public Task RotatePagesAsync(
        IPdfDocument document,
        IReadOnlyList<int> pageNumbers,
        int degrees,
        bool relative = true,
        CancellationToken cancellationToken = default
    ) => Task.Run(() => RotatePages(document, pageNumbers, degrees, relative), cancellationToken);

    /// <inheritdoc />
    public Task DeletePagesAsync(
        IPdfDocument document,
        IReadOnlyList<int> pageNumbers,
        CancellationToken cancellationToken = default
    ) => Task.Run(() => DeletePages(document, pageNumbers), cancellationToken);

    /// <inheritdoc />
    public Task ReorderPagesAsync(
        IPdfDocument document,
        IReadOnlyList<int> newOrder,
        CancellationToken cancellationToken = default
    ) => Task.Run(() => ReorderPages(document, newOrder), cancellationToken);

    /// <inheritdoc />
    public Task InsertPagesAsync(
        IPdfDocument document,
        int atPageNumber,
        IPdfDocument source,
        CancellationToken cancellationToken = default
    ) => Task.Run(() => InsertPages(document, atPageNumber, source), cancellationToken);

    /// <inheritdoc />
    public Task<IReadOnlyList<IPdfDocument>> SplitAsync(
        IPdfDocument document,
        IReadOnlyList<(int Start, int End)> ranges,
        CancellationToken cancellationToken = default
    ) => Task.Run(() => Split(document, ranges), cancellationToken);

    // ── Rotate ──────────────────────────────────────────────────────────────────

    private static void RotatePages(
        IPdfDocument document,
        IReadOnlyList<int> pageNumbers,
        int degrees,
        bool relative
    )
    {
        if (degrees % 90 != 0)
            throw new ArgumentException("Rotation must be a multiple of 90 degrees.", nameof(degrees));

        var adapter = MutationHelper.Cast(nameof(document), document);
        var pageCount = adapter.Core.PageCount;
        var targets = new HashSet<int>(pageNumbers);
        foreach (var n in targets.Where(n => n < 1 || n > pageCount))
            throw new ArgumentOutOfRangeException(nameof(pageNumbers), n, $"Page number must be between 1 and {pageCount}.");

        var leaves = adapter.Core.PageTree.Leaves;
        var ordered = new List<(int ObjNum, PdfDictionary Dict)>(leaves.Count);
        for (var i = 0; i < leaves.Count; i++)
        {
            var (objNum, dict) = leaves[i];
            if (targets.Contains(i + 1))
            {
                var current = (int)(dict.Get<PdfInteger>(PdfName.Rotate)?.Value ?? 0L);
                var next = Normalize(relative ? current + degrees : degrees);
                var entries = new Dictionary<string, PdfObject>(dict.Entries)
                {
                    [PdfName.Rotate.Value] = new PdfInteger(next)
                };
                dict = new PdfDictionary(entries);
            }

            ordered.Add((objNum, dict));
        }

        RebuildFlatTree(adapter, ordered);
    }

    private static int Normalize(int deg) => ((deg % 360) + 360) % 360;

    // ── Delete ──────────────────────────────────────────────────────────────────

    private static void DeletePages(IPdfDocument document, IReadOnlyList<int> pageNumbers)
    {
        var adapter = MutationHelper.Cast(nameof(document), document);
        var pageCount = adapter.Core.PageCount;
        var remove = new HashSet<int>(pageNumbers);

        foreach (var n in remove.Where(n => n < 1 || n > pageCount))
            throw new ArgumentOutOfRangeException(nameof(pageNumbers), n, $"Page number must be between 1 and {pageCount}.");

        if (remove.Count >= pageCount)
            throw new ArgumentException("Cannot delete all pages; at least one page must remain.", nameof(pageNumbers));

        var leaves = adapter.Core.PageTree.Leaves;
        var ordered = leaves.Where((_, i) => !remove.Contains(i + 1)).ToList();
        RebuildFlatTree(adapter, ordered);
    }

    // ── Reorder ─────────────────────────────────────────────────────────────────

    private static void ReorderPages(IPdfDocument document, IReadOnlyList<int> newOrder)
    {
        var adapter = MutationHelper.Cast(nameof(document), document);
        var pageCount = adapter.Core.PageCount;
        if (newOrder.Count != pageCount || newOrder.Distinct().Count() != pageCount || newOrder.Any(n => n < 1 || n > pageCount))
        {
            throw new ArgumentException(
                $"newOrder must be a permutation of 1..{pageCount}.",
                nameof(newOrder)
            );
        }

        var leaves = adapter.Core.PageTree.Leaves;
        var ordered = newOrder.Select(n => leaves[n - 1]).ToList();
        RebuildFlatTree(adapter, ordered);
    }

    // ── Insert ──────────────────────────────────────────────────────────────────

    private static void InsertPages(IPdfDocument document, int atPageNumber, IPdfDocument source)
    {
        var adapter = MutationHelper.Cast(nameof(document), document);
        var srcAdapter = MutationHelper.Cast(nameof(source), source);
        var destCount = adapter.Core.PageCount;
        if (atPageNumber < 1 || atPageNumber > destCount + 1)
        {
            throw new ArgumentOutOfRangeException(
                nameof(atPageNumber),
                atPageNumber,
                $"Insert position must be between 1 and {destCount + 1}."
            );
        }

        var assembler = new DocumentAssembler(MergeOptions.Default);
        var destination = assembler.Add(adapter.Core, adapter.Core.PageTree.Leaves, false);
        var inserted = assembler.Add(srcAdapter.Core, srcAdapter.Core.PageTree.Leaves, true);
        adapter.ReplaceCore(
            assembler.Build([.. destination.Take(atPageNumber - 1), .. inserted, .. destination.Skip(atPageNumber - 1)], true).Core
        );
    }

    // ── Split ───────────────────────────────────────────────────────────────────

    private static IReadOnlyList<IPdfDocument> Split(IPdfDocument document, IReadOnlyList<(int Start, int End)> ranges)
    {
        var adapter = MutationHelper.Cast(nameof(document), document);
        var pageCount = adapter.Core.PageCount;
        if (ranges.Count == 0)
            throw new ArgumentException("At least one page range is required.", nameof(ranges));

        foreach (var (start, end) in ranges)
        {
            if (start < 1 || end > pageCount || start > end)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(ranges),
                    (start, end),
                    $"Each range must satisfy 1 <= Start <= End <= {pageCount}."
                );
            }
        }

        var result = new List<IPdfDocument>(ranges.Count);
        foreach (var (start, end) in ranges)
            result.Add(BuildSubsetDocument(adapter.Core, Enumerable.Range(start, end - start + 1).ToList()));
        return result;
    }

    // Builds a new self-contained document from the given 1-based page numbers, in order.
    private static IPdfDocument BuildSubsetDocument(PdfDocumentCore core, IEnumerable<int> pages)
    {
        var leaves = core.PageTree.Leaves;
        var assembler = new DocumentAssembler(MergeOptions.Default);
        return assembler.Build(assembler.Add(core, [.. pages.Select(p => leaves[p - 1])], true), false);
    }

    // ── Shared rebuild ────────────────────────────────────────────────────────────

    // Rebuilds the document in place with exactly the supplied page leaves, in that order.
    private static void RebuildFlatTree(PdfDocumentAdapter adapter, IReadOnlyList<(int ObjNum, PdfDictionary Dict)> ordered)
    {
        var assembler = new DocumentAssembler(MergeOptions.Default);
        adapter.ReplaceCore(assembler.Build(assembler.Add(adapter.Core, ordered, false), true).Core);
    }
}
