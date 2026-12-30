using Unchained.Drawing.Primitives;
using Unchained.Pdf.Core;
using Unchained.Pdf.Document;
using Unchained.Pdf.Engine.PageResources;

namespace Unchained.Pdf.Engine;

/// <summary>Finds the appearance of an annotation and its place on the page (ISO 32000-1 §12.5.5).</summary>
internal static class AnnotationAppearance
{
    /// <summary>The entry that leads to the normal appearance in the current state, or null.</summary>
    internal static PdfObject? GetNormal(PdfDocumentCore core, PdfDictionary annotation)
    {
        var normal = core.ResolveDict(annotation[PdfName.AP])?[PdfName.N];
        if (core.ResolveAny(normal) is PdfDictionary states)
        {
            // A missing /AS is an error; the value of the field usually tells the state.
            var state = (core.ResolveAny(annotation[PdfName.AS]) ?? core.GetInherited(annotation, PdfName.V)) as PdfName;
            normal = states[state?.Value ?? PdfConstants.StateOff];
        }

        return core.ResolveStream(normal) is null ? null : normal;
    }

    /// <summary>The opacity of an annotation without an appearance; one with an appearance ignores it (§12.5.6.2, Table 170). /ca is from PDF 2.0.</summary>
    internal static double GetOpacity(PdfDocumentCore core, PdfDictionary annotation) =>
        Math.Min(core.ResolveAny(annotation[PdfName.FillAlpha]).ReadIntOrReal(1), core.ResolveAny(annotation[PdfName.StrokeAlpha]).ReadIntOrReal(1));

    /// <summary>/Rect as left, bottom, right, top; null when it is missing or not a rectangle.</summary>
    internal static double[]? GetRect(PdfDocumentCore core, PdfDictionary annotation) =>
        (core.ResolveAny(annotation[PdfName.Rect]) as PdfArray)?.Elements.Select(e => core.ResolveAny(e).ReadIntOrReal()).ToArray() is { Length: >= 4 } r && r.All(double.IsFinite)
            ? [Math.Min(r[0], r[2]), Math.Min(r[1], r[3]), Math.Max(r[0], r[2]), Math.Max(r[1], r[3])]
            : null;

    /// <summary>The matrix that fits the transformed /BBox onto <paramref name="rect" />, to be applied after /Matrix; null when either is empty.</summary>
    internal static double[]? GetPlacement(PdfStream form, double[] rect)
    {
        var box = form.GetFormBBox();
        var matrix = form.GetFormMatrix();
        (double X, double Y)[] corners =
        [
            Matrix2D.Transform(matrix, box[0], box[1]), Matrix2D.Transform(matrix, box[2], box[1]),
            Matrix2D.Transform(matrix, box[2], box[3]), Matrix2D.Transform(matrix, box[0], box[3])
        ];
        var (left, bottom) = (corners.Min(static c => c.X), corners.Min(static c => c.Y));
        var scaleX = (rect[2] - rect[0]) / (corners.Max(static c => c.X) - left);
        var scaleY = (rect[3] - rect[1]) / (corners.Max(static c => c.Y) - bottom);
        return double.IsFinite(scaleX) && double.IsFinite(scaleY) && scaleX > 0 && scaleY > 0
            ? [scaleX, 0, 0, scaleY, rect[0] - (left * scaleX), rect[1] - (bottom * scaleY)]
            : null;
    }
}
