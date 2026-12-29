using Unchained.Pdf.Core;

namespace Unchained.Pdf.Document;

/// <summary>
///     Object-graph reachability walk shared by page-level operations (page organisation,
///     page-range merging). Starting from a set of page leaves, returns every object number
///     transitively referenced by indirect reference. References are followed by object number
///     (no inlining), so surviving objects stay byte-for-byte identical to the source.
/// </summary>
internal static class PdfReachability
{
    /// <summary>
    ///     Walks the object graph from <paramref name="leaves" /> and returns every reachable
    ///     object number, including the leaves themselves. Callers that must prevent the walk
    ///     from climbing the page tree (via <c>/Parent</c>) should strip <c>/Parent</c> from the
    ///     leaf dictionaries before passing them in. Objects free in the old xref are skipped
    ///     defensively.
    /// </summary>
    internal static HashSet<int> CollectReachableFromLeaves(
        IEnumerable<PdfIndirectObject> leaves,
        PdfDocumentCore core
    )
    {
        var roots = leaves.ToList();
        return Walk(
            roots.Select(static l => l.Value),
            [.. roots.Select(static l => l.ObjectNumber)],
            number =>
            {
                try
                {
                    return core.ResolveIndirect(number).Value;
                }
                catch (PdfException)
                {
                    return null; // free in the old xref (belonged to a deleted page)
                }
            }
        );
    }

    /// <summary>
    ///     Drops the objects that nothing in <paramref name="trailer" /> leads to: replaced versions,
    ///     removed content, and the object and cross-reference streams of the source.
    /// </summary>
    internal static List<PdfIndirectObject> Prune(IReadOnlyCollection<PdfIndirectObject> objects, PdfDictionary trailer)
    {
        var values = new Dictionary<int, PdfObject>();
        foreach (var o in objects)
            values[o.ObjectNumber] = o.Value;
        var reachable = Walk([trailer], [], number => values.GetValueOrDefault(number));
        return [.. objects.Where(o => reachable.Contains(o.ObjectNumber))];
    }

    /// <summary>Adds every object number that the roots lead to; an object that <paramref name="resolve" /> does not give is an end.</summary>
    internal static HashSet<int> Walk(IEnumerable<PdfObject> roots, HashSet<int> reachable, Func<int, PdfObject?> resolve)
    {
        var queue = new Queue<PdfObject>(roots);

        while (queue.Count > 0)
        {
            var obj = queue.Dequeue();
            switch (obj)
            {
                case PdfIndirectReference r:
                    if (reachable.Add(r.ObjectNumber) && resolve(r.ObjectNumber) is { } target)
                        queue.Enqueue(target);

                break;
                case PdfArray arr:
                    foreach (var el in arr.Elements)
                        queue.Enqueue(el);
                break;
                case PdfDictionary dict:
                    foreach (var entry in dict.Entries.Values)
                        queue.Enqueue(entry);
                break;
                case PdfStream stream:
                    foreach (var entry in stream.Dictionary.Entries.Values)
                        queue.Enqueue(entry);
                break;
            }
        }

        return reachable;
    }
}
