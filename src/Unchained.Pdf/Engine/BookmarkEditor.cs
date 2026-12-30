using Unchained.Pdf.Abstractions;
using Unchained.Pdf.Core;
using Unchained.Pdf.Document;
using Unchained.Pdf.Models;

namespace Unchained.Pdf.Engine;

/// <summary>
///     Default <see cref="IBookmarkEditor" /> implementation.
///     Builds a flat or nested <c>/Outlines</c> tree and replaces the catalog entry.
/// </summary>
public sealed class BookmarkEditor : IBookmarkEditor
{
    /// <inheritdoc />
    public Task SetBookmarksAsync(
        IPdfDocument document,
        IReadOnlyList<Bookmark> bookmarks,
        CancellationToken ct = default
    ) => Task.Run(() => SetBookmarks(document, bookmarks), ct);

    private static void SetBookmarks(IPdfDocument document, IReadOnlyList<Bookmark> bookmarks)
    {
        var adapter = MutationHelper.Cast(nameof(document), document);

        var (existing, maxObjNum) = MutationHelper.CollectWithMax(adapter);
        var builder = new ObjectGraphBuilder(maxObjNum + 1);

        // Build the page object-number lookup: page N → object number.
        var pageObjNums = BuildPageObjectNumbers(existing, adapter.Core);

        // Build outline tree; get catalog reference.
        var catalogObj = existing.First(static o =>
            o.Value is PdfDictionary d && d.IsCatalog()
        );

        PdfObject outlinesEntry;
        if (bookmarks.Count == 0)
        {
            // Remove /Outlines — rebuild catalog without it.
            outlinesEntry = PdfNull.Instance; // placeholder; excluded below
        }
        else
        {
            var rootNum = builder.NextNumber();
            var rootRef = new PdfIndirectReference(rootNum, 0);
            var (itemRefs, visible) = BuildOutlineItems(builder, bookmarks, rootRef, new Targets(adapter, pageObjNums, adapter.NamedPages()));
            _ = builder.AddAt(
                rootNum,
                new PdfDictionary(
                    new Dictionary<string, PdfObject>
                    {
                        [PdfName.Type.Value] = PdfName.Outlines,
                        [PdfName.First.Value] = itemRefs[0],
                        [PdfName.Last.Value] = itemRefs[^1],
                        [PdfName.Count.Value] = new PdfInteger(visible)
                    }
                )
            );
            outlinesEntry = rootRef;
        }

        // Rebuild catalog with updated /Outlines.
        var catDict = (PdfDictionary)catalogObj.Value;
        var catEntries = new Dictionary<string, PdfObject>(catDict.Entries);
        if (outlinesEntry is PdfNull)
            _ = catEntries.Remove(PdfName.Outlines.Value);
        else
            catEntries[PdfName.Outlines.Value] = outlinesEntry;

        var rebuiltCatalog = new PdfIndirectObject(catalogObj.ObjectNumber, catalogObj.Generation, new PdfDictionary(catEntries));

        var finalObjects = existing
            .Select(o => o.ObjectNumber == catalogObj.ObjectNumber ? rebuiltCatalog : o)
            .Concat(builder.Objects)
            .ToList();

        MutationHelper.SerializeAndReplace(adapter, finalObjects);
    }

    // ── Outline tree construction ─────────────────────────────────────────────

    // Also returns how many items show when this level is open (Table 152).
    private static (PdfIndirectReference[] Refs, int Visible) BuildOutlineItems(
        ObjectGraphBuilder builder,
        IReadOnlyList<Bookmark> items,
        PdfObject parentRef,
        Targets targets
    )
    {
        // Two-pass: reserve all numbers first so siblings can reference each other.
        var nums = items.Select(_ => builder.NextNumber()).ToArray();
        var refs = nums.Select(static n => new PdfIndirectReference(n, 0)).ToArray();

        var visible = items.Count;
        for (var i = 0; i < items.Count; i++)
        {
            var bm = items[i];
            var dict = new Dictionary<string, PdfObject>
            {
                [PdfName.Title.Value] = PdfString.FromText(bm.Title),
                [PdfName.Parent.Value] = parentRef
            };
            WriteTarget(dict, bm, targets);
            if (i > 0)
                dict[PdfName.Prev.Value] = refs[i - 1];
            if (i < items.Count - 1)
                dict[PdfName.Next.Value] = refs[i + 1];

            if (bm.Children is { Count: > 0 })
            {
                var (childRefs, below) = BuildOutlineItems(builder, bm.Children, refs[i], targets);
                dict[PdfName.First.Value] = childRefs[0];
                dict[PdfName.Last.Value] = childRefs[^1];
                var isClosed = bm.Origin?.IsClosed == true;
                dict[PdfName.Count.Value] = new PdfInteger(isClosed ? -below : below);
                if (!isClosed)
                    visible += below;
            }

            _ = builder.AddAt(nums[i], new PdfDictionary(dict));
        }

        return (refs, visible);
    }

    // ── What an item leads to and how it looks (§12.3.3, Table 153) ───────────

    private sealed record Targets(PdfDocumentAdapter Adapter, IReadOnlyDictionary<int, int> PageObjNums, Lazy<Dictionary<string, int>> Names);

    internal static string? UriOf(IReadOnlyDictionary<string, PdfObject>? entries) =>
        entries?.GetValueOrDefault(PdfName.A.Value) is PdfDictionary action && action.GetName(PdfName.S.Value) == "URI" ? (action[PdfName.URI] as PdfString)?.ToText() : null;

    private static void WriteTarget(Dictionary<string, PdfObject> dict, Bookmark bm, Targets targets)
    {
        var origin = bm.Origin;
        var isSameFile = ReferenceEquals(origin?.Document, targets.Adapter.Core.Identity);
        foreach (var key in (ReadOnlySpan<string>)["C", "F", "SE"])
        {
            if (origin?.Entries.GetValueOrDefault(key) is { } value && Holds(value))
                dict[key] = value;
        }

        PdfIndirectReference? page = targets.PageObjNums.TryGetValue(bm.PageNumber, out var number) ? new PdfIndirectReference(number, 0) : null;
        var readUri = UriOf(origin?.Entries);
        if (bm.Uri is not null && bm.Uri != readUri)
        {
            dict[PdfName.A.Value] = new PdfDictionary(new Dictionary<string, PdfObject> { [PdfName.S.Value] = PdfName.URI, [PdfName.URI.Value] = PdfString.FromLatin1(bm.Uri) });
            return;
        }

        // The old target counts only while the caller has changed neither the page nor the URI.
        if (origin is not null && origin.PageNumber == bm.PageNumber && bm.Uri == readUri)
        {
            if (origin.Entries.GetValueOrDefault(PdfName.Dest.Value) is { } dest && Destination(dest) is { } kept)
            {
                dict[PdfName.Dest.Value] = kept;
                return;
            }

            if (origin.Entries.GetValueOrDefault(PdfName.A.Value) is PdfDictionary action)
            {
                if (action.GetName(PdfName.S.Value) != "GoTo")
                {
                    if (Holds(action))
                    {
                        dict[PdfName.A.Value] = action;
                        return;
                    }
                }
                else if (action[PdfName.D] is { } d && Destination(d) is { } target)
                {
                    var others = action.Entries.Where(e => e.Key != "D" && Holds(e.Value));
                    dict[PdfName.A.Value] = new PdfDictionary(new Dictionary<string, PdfObject>(others) { [PdfName.D.Value] = target });
                    return;
                }
            }
        }

        if (page is not null)
            dict[PdfName.Dest.Value] = new PdfArray([page, PdfName.Fit]);

        // shortcut: what refers to other objects, such as a script in a stream, is lost once the file is rebuilt; copy those objects if a file needs it
        bool Holds(PdfObject value) => isSameFile || value switch
        {
            PdfIndirectReference or PdfStream => false,
            PdfArray array => array.Elements.All(Holds),
            PdfDictionary dictionary => dictionary.Entries.Values.All(Holds),
            _ => true
        };

        // An explicit destination gets the page anew and keeps its view; a name has to lead to the same page here.
        PdfObject? Destination(PdfObject dest) => dest switch
        {
            PdfArray { Count: > 1 } array when page is not null && array[0] is PdfIndirectReference && array.Elements.Skip(1).All(Holds) =>
                new PdfArray([page, .. array.Elements.Skip(1)]),
            PdfName or PdfString when targets.Adapter.PageOfDestination(dest, targets.Names) == bm.PageNumber => dest,
            _ => null
        };
    }

    // ── Page object number lookup ─────────────────────────────────────────────

    private static IReadOnlyDictionary<int, int> BuildPageObjectNumbers(
        IReadOnlyList<PdfIndirectObject> existing,
        PdfDocumentCore core
    )
    {
        var result = new Dictionary<int, int>();
        for (var page = 1; page <= core.PageCount; page++)
        {
            var pageDict = core.GetPage(page);
            var obj = existing.FirstOrDefault(o => ReferenceEquals(o.Value, pageDict));
            if (obj is not null)
                result[page] = obj.ObjectNumber;
        }

        return result;
    }
}
