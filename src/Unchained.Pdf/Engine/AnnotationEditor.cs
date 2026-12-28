using Unchained.Pdf.Abstractions;
using Unchained.Pdf.Core;
using Unchained.Pdf.Document;
using Unchained.Pdf.Engine.PageResources;
using Unchained.Pdf.Models;

namespace Unchained.Pdf.Engine;

/// <summary>
///     Default <see cref="IAnnotationEditor" /> implementation.
///     Annotations live in the page's <c>/Annots</c> array and are persisted via full-rewrite.
/// </summary>
public sealed class AnnotationEditor : IAnnotationEditor
{
    /// <inheritdoc />
    public Task AddAnnotationAsync(
        IPdfDocument document,
        int pageNumber,
        Annotation annotation,
        CancellationToken ct = default
    ) => Task.Run(() => AddAnnotation(document, pageNumber, annotation), ct);

    /// <inheritdoc />
    public Task RemoveAnnotationAsync(
        IPdfDocument document,
        int pageNumber,
        int annotationIndex,
        CancellationToken ct = default
    ) => Task.Run(() => RemoveAnnotation(document, pageNumber, annotationIndex), ct);

    /// <inheritdoc />
    public Task UpdateAnnotationAsync(
        IPdfDocument document,
        int pageNumber,
        int annotationIndex,
        Annotation annotation,
        CancellationToken ct = default
    ) => Task.Run(() => UpdateAnnotation(document, pageNumber, annotationIndex, annotation), ct);

    private static void AddAnnotation(IPdfDocument document, int pageNumber, Annotation annotation) =>
        AddAnnotations(document, pageNumber, [BuildAnnotationDict(annotation)]);

    internal static void AddAnnotations(IPdfDocument document, int pageNumber, IEnumerable<PdfDictionary> annotations)
    {
        var adapter = MutationHelper.Cast(nameof(document), document);
        var (existing, builder) = MutationHelper.CollectWithBuilder(adapter);

        var references = annotations.Select(a => builder.Add(a).ToReference()).ToList();
        var targetDict = adapter.Core.GetPage(pageNumber);

        CommitPageAnnots(
            adapter,
            existing,
            targetDict,
            builder.Objects,
            current => [.. current, .. references]
        );
    }

    private static void RemoveAnnotation(IPdfDocument document, int pageNumber, int annotationIndex)
    {
        var adapter = MutationHelper.Cast(nameof(document), document);
        var existing = adapter.Core.CollectObjects().ToList();
        var targetDict = adapter.Core.GetPage(pageNumber);

        CommitPageAnnots(
            adapter,
            existing,
            targetDict,
            [],
            current =>
            {
                var arrayIndex = MapToArrayIndex(current, adapter.Core, annotationIndex);
                var updated = current.ToList();
                updated.RemoveAt(arrayIndex);
                return updated;
            }
        );
    }

    private static void UpdateAnnotation(IPdfDocument document, int pageNumber, int annotationIndex, Annotation annotation)
    {
        var adapter = MutationHelper.Cast(nameof(document), document);
        var (existing, builder) = MutationHelper.CollectWithBuilder(adapter);

        var annotObj = builder.Add(BuildAnnotationDict(annotation));
        var targetDict = adapter.Core.GetPage(pageNumber);

        CommitPageAnnots(
            adapter,
            existing,
            targetDict,
            builder.Objects,
            current =>
            {
                var arrayIndex = MapToArrayIndex(current, adapter.Core, annotationIndex);
                var updated = current.ToList();
                updated[arrayIndex] = annotObj.ToReference();
                return updated;
            }
        );
    }

    /// <summary>
    ///     Applies <paramref name="transform" /> to the target page's resolved <c>/Annots</c> element
    ///     list, rebuilds every object that shares the page dictionary, appends
    ///     <paramref name="extraObjects" />, and re-serialises. When the transform yields an empty
    ///     list the <c>/Annots</c> entry is removed entirely.
    /// </summary>
    private static void CommitPageAnnots(
        PdfDocumentAdapter adapter,
        IReadOnlyCollection<PdfIndirectObject> existing,
        PdfDictionary targetDict,
        IEnumerable<PdfIndirectObject> extraObjects,
        Func<List<PdfObject>, List<PdfObject>> transform
    )
    {
        var swaps = new Dictionary<int, PdfIndirectObject>();

        foreach (var obj in existing.Where(obj => ReferenceEquals(obj.Value, targetDict)))
        {
            var pd = (PdfDictionary)obj.Value;
            var current = ResolveAnnotArray(pd[PdfName.Annots], adapter.Core).ToList();
            var newAnnots = transform(current);

            var entries = new Dictionary<string, PdfObject>(pd.Entries);
            if (newAnnots.Count == 0)
                _ = entries.Remove(PdfName.Annots.Value);
            else
                entries[PdfName.Annots.Value] = new PdfArray(newAnnots.ToArray());

            swaps[obj.ObjectNumber] = new PdfIndirectObject(
                obj.ObjectNumber,
                obj.Generation,
                new PdfDictionary(entries)
            );
        }

        var finalObjects = existing
            .Select(o => swaps.GetValueOrDefault(o.ObjectNumber, o))
            .Concat(extraObjects)
            .ToList();

        MutationHelper.SerializeAndReplace(adapter, finalObjects);
    }

    internal static PdfDictionary BuildAnnotationDict(Annotation annotation)
    {
        if (annotation.Subtype is AnnotationSubtype.Popup or AnnotationSubtype.FileAttachment or AnnotationSubtype.Sound or AnnotationSubtype.Movie or AnnotationSubtype.Widget
            or AnnotationSubtype.Screen or AnnotationSubtype.PrinterMark or AnnotationSubtype.TrapNet or AnnotationSubtype.Watermark)
            throw new ArgumentException($"An annotation of type {annotation.Subtype} needs more than a place and a text, so it cannot be created here.", nameof(annotation));

        var annotEntries = new Dictionary<string, PdfObject>
        {
            [PdfName.Type.Value] = PdfName.Annot,
            [PdfName.Subtype.Value] = PdfName.Get(annotation.Subtype.ToString()),
            [PdfName.Rect.Value] = new PdfArray(
                [
                    new PdfReal(annotation.X),
                    new PdfReal(annotation.Y),
                    new PdfReal(annotation.X + annotation.Width),
                    new PdfReal(annotation.Y + annotation.Height)
                ]
            )
        };
        if (annotation.Contents is not null)
            annotEntries[PdfName.Contents.Value] = PdfString.FromText(annotation.Contents);
        if (annotation.Color is { Length: 3 } c)
            annotEntries["C"] = new PdfArray([new PdfReal(c[0]), new PdfReal(c[1]), new PdfReal(c[2])]);

        // The shape that these types must have (§12.5.6.7, .9, .10, .13), taken from the rectangle.
        var (left, bottom, right, top) = (annotation.X, annotation.Y, annotation.X + annotation.Width, annotation.Y + annotation.Height);
        (string Key, PdfObject Value)? shape = annotation.Subtype switch
        {
            AnnotationSubtype.Highlight or AnnotationSubtype.Underline or AnnotationSubtype.Squiggly or AnnotationSubtype.StrikeOut => ("QuadPoints", Numbers(left, top, right, top, left, bottom, right, bottom)),
            AnnotationSubtype.Line => ("L", Numbers(left, bottom, right, top)),
            AnnotationSubtype.Polygon or AnnotationSubtype.PolyLine => ("Vertices", Numbers(left, bottom, right, bottom, right, top, left, top)),
            AnnotationSubtype.Ink => ("InkList", new PdfArray([Numbers(left, bottom, right, top)])),
            _ => null
        };
        if (shape is var (key, value))
            annotEntries[key] = value;

        return new PdfDictionary(annotEntries);

        static PdfArray Numbers(params ReadOnlySpan<float> values)
        {
            var items = new List<PdfObject>(values.Length);
            foreach (var number in values)
                items.Add(new PdfReal(number));
            return new PdfArray(items);
        }
    }

    /// <summary>
    ///     Maps a caller-facing annotation index — the position among annotations returned by
    ///     <see cref="IPdfPage.GetAnnotations" /> (which skips elements that do not resolve to a
    ///     dictionary) — to the raw index within the <c>/Annots</c> element list.
    /// </summary>
    private static int MapToArrayIndex(IReadOnlyList<PdfObject> elements, PdfDocumentCore core, int annotationIndex)
    {
        if (annotationIndex < 0)
            throw new ArgumentOutOfRangeException(nameof(annotationIndex), annotationIndex, "Annotation index must be non-negative.");

        var resolvable = -1;
        for (var i = 0; i < elements.Count; i++)
        {
            if (core.ResolveDict(elements[i]) is null)
                continue;

            resolvable++;
            if (resolvable == annotationIndex)
                return i;
        }

        throw new ArgumentOutOfRangeException(nameof(annotationIndex), annotationIndex, "Annotation index is out of range for the page.");
    }

    private static IEnumerable<PdfObject> ResolveAnnotArray(PdfObject? obj, PdfDocumentCore core)
    {
        var arr = obj switch
        {
            PdfArray a => a,
            PdfIndirectReference r => core.ResolveIndirect(r.ObjectNumber).Value as PdfArray,
            _ => null
        };
        return arr?.Elements ?? [];
    }
}
