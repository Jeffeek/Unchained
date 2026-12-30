using System.Buffers;
using Unchained.Pdf.Core;
using Unchained.Pdf.Document;
using Unchained.Pdf.Engine.PageResources;

namespace Unchained.Pdf.Engine;

/// <summary>
///     Draws markup annotations that bring no appearance of their own from their other entries (ISO 32000-1 §12.5.6).
///     How notes, stamps and carets look is up to every viewer; these are simple pictures of what they mean.
/// </summary>
internal static class AnnotationShape
{
    // Control points at this part of the radius make four curves look like a circle.
    private const double Kappa = 0.5523;
    private const double Everywhere = 1e6;

    // A note has the same size everywhere (§12.5.6.4).
    private const double NoteSize = 20;

    /// <summary>The appearance in the coordinates of the page, or null for other types and incomplete annotations.</summary>
    internal static PdfStream? Create(PdfDocumentCore core, PdfDictionary annotation)
    {
        if (AnnotationAppearance.GetRect(core, annotation) is not { } rect)
            return null;

        var content = new ArrayBufferWriter<byte>();
        var w = new ContentStreamWriter(content);
        var type = (core.ResolveAny(annotation[PdfName.Subtype]) as PdfName)?.Value;
        PdfDictionary? text = null;
        var isDrawn = type switch
        {
            "FreeText" => (text = DrawFreeText(w, content, core, annotation, rect)) is not null,
            "Stamp" => (text = DrawStamp(w, content, core, annotation, rect)) is not null,
            "Text" => (text = DrawNote(w, content, core, annotation, rect)) is not null,
            "Caret" => DrawCaret(w, core, annotation, rect),
            "Highlight" or "Underline" or "StrikeOut" or "Squiggly" => DrawMarkup(w, core, annotation, type),
            "Square" or "Circle" => DrawFrame(w, core, annotation, rect, type == "Circle"),
            "Line" => DrawLines(w, core, annotation, [core.ResolveAny(annotation["L"])], false),
            "PolyLine" or "Polygon" => DrawLines(w, core, annotation, [core.ResolveAny(annotation[PdfName.Vertices])], type == "Polygon"),
            "Ink" => DrawLines(w, core, annotation, (core.ResolveAny(annotation[PdfName.InkList]) as PdfArray)?.Elements.Select(core.ResolveAny) ?? [], false),
            _ => false
        };
        if (!isDrawn)
            return null;

        var resources = new Dictionary<string, PdfObject>(text?.Entries ?? new Dictionary<string, PdfObject>());
        // Marked text stays readable under the colour.
        if (type == "Highlight")
        {
            var multiply = new PdfDictionary(new Dictionary<string, PdfObject> { [PdfName.BM.Value] = PdfName.Get("Multiply") });
            resources[PdfName.ExtGState.Value] = new PdfDictionary(new Dictionary<string, PdfObject> { ["GS"] = multiply });
        }

        return new PdfStream(
            new PdfDictionary(
                new Dictionary<string, PdfObject>
                {
                    [PdfName.Subtype.Value] = PdfName.Get(PdfConstants.XObjectForm),
                    // Not /Rect: producers get it wrong, and viewers draw these shapes where their points are.
                    [PdfName.BBox.Value] = new PdfArray([new PdfReal(-Everywhere), new PdfReal(-Everywhere), new PdfReal(Everywhere), new PdfReal(Everywhere)]),
                    [PdfName.Resources.Value] = new PdfDictionary(resources)
                }
            ),
            content.WrittenMemory.ToArray()
        );
    }

    // §12.5.6.6: a box with text, and perhaps a line that leads to what it is about.
    private static PdfDictionary? DrawFreeText(ContentStreamWriter w, ArrayBufferWriter<byte> content, PdfDocumentCore core, PdfDictionary annotation, double[] rect)
    {
        var (left, bottom, right, top) = Inner(core, annotation, rect, 0);
        if (right <= left || top <= bottom)
            return null;

        if (FieldAppearance.WriteColor(w, core, annotation[PdfName.C], false))
        {
            FieldAppearance.WriteRect(w, left, bottom, right - left, top - bottom);
            w.Op("f"u8);
        }

        var width = FieldAppearance.ReadBorderWidth(core, annotation);
        if (width > 0 && core.ResolveAny(annotation["IT"]) is not PdfName { Value: "FreeTextTypeWriter" })
        {
            w.Float((float)width);
            w.Op("w"u8);
            FieldAppearance.WriteRect(w, left + (width / 2), bottom + (width / 2), right - left - width, top - bottom - width);
            var line = core.ResolveAny(annotation["CL"]).ReadDoubleArray() ?? [];
            for (var i = 0; i + 1 < line.Length; i += 2)
                Point(w, line[i], line[i + 1], i == 0 ? "m"u8 : "l"u8);
            w.Op("S"u8);
        }

        var text = (core.ResolveAny(annotation[PdfName.Contents]) as PdfString)?.ToText() ?? string.Empty;
        var style = (core.ResolveAny(annotation[PdfName.DA]) as PdfString)?.ToText() ?? string.Empty;
        return FieldAppearance.WriteText(core, content, [left + width, bottom + width, right - width, top - width], text, style, core.ResolveAny(annotation["Q"]).ReadInt(), true);
    }

    // §12.5.6.12: "NotForPublicRelease" becomes NOT FOR PUBLIC RELEASE in a frame.
    private static PdfDictionary? DrawStamp(ContentStreamWriter w, ArrayBufferWriter<byte> content, PdfDocumentCore core, PdfDictionary annotation, double[] rect)
    {
        var name = (core.ResolveAny(annotation[PdfName.Name]) as PdfName)?.Value ?? "Draft";
        var words = string.Concat(name.TrimStart('#').Select(static (c, i) => i > 0 && char.IsUpper(c) ? $" {c}" : char.ToUpperInvariant(c).ToString()));
        var width = Math.Min(rect[2] - rect[0], rect[3] - rect[1]) / 12;
        if (width <= 0)
            return null;

        w.Op("q"u8);
        _ = SetColor(w, core, annotation, true, [0.75, 0, 0]);
        w.Float((float)width);
        w.Op("w"u8);
        FieldAppearance.WriteRect(w, rect[0] + (width / 2), rect[1] + (width / 2), rect[2] - rect[0] - width, rect[3] - rect[1] - width);
        w.Op("S"u8);
        _ = SetColor(w, core, annotation, false, [0.75, 0, 0]);
        var resources = FieldAppearance.WriteText(core, content, [rect[0] + (2 * width), rect[1] + (2 * width), rect[2] - (2 * width), rect[3] - (2 * width)], words.ToUpperInvariant(), string.Empty, 1, false);
        w.Op("Q"u8);
        return resources;
    }

    // §12.5.6.4: a small sheet at the upper left corner, with a sign for its kind.
    private static PdfDictionary? DrawNote(ContentStreamWriter w, ArrayBufferWriter<byte> content, PdfDocumentCore core, PdfDictionary annotation, double[] rect)
    {
        var (left, bottom) = (rect[0], rect[3] - NoteSize);
        w.Op("q"u8);
        _ = SetColor(w, core, annotation, false, [1, 1, 0]);
        FieldAppearance.WriteRect(w, left + 1, bottom + 1, NoteSize - 2, NoteSize - 2);
        w.Op("B"u8);
        w.Op("0 g"u8);
        var sign = (core.ResolveAny(annotation[PdfName.Name]) as PdfName)?.Value switch
        {
            "Help" => "?",
            "Paragraph" or "NewParagraph" => "\u00B6",
            "Insert" => "^",
            "Comment" => "\u201C",
            "Key" => "*",
            _ => string.Empty
        };
        if (sign.Length == 0)
        {
            for (var y = bottom + 5; y < rect[3] - 4; y += 3.5)
            {
                Point(w, left + 4, y, "m"u8);
                Point(w, left + NoteSize - 4, y, "l"u8);
            }

            w.Op("S"u8);
        }

        var resources = FieldAppearance.WriteText(core, content, [left, bottom, left + NoteSize, rect[3]], sign, string.Empty, 1, false);
        w.Op("Q"u8);
        return resources;
    }

    // §12.5.6.11: a wedge that points to where text was edited. shortcut: the paragraph sign of /Sy is not drawn; add when a file needs it
    private static bool DrawCaret(ContentStreamWriter w, PdfDocumentCore core, PdfDictionary annotation, double[] rect)
    {
        var (left, bottom, right, top) = Inner(core, annotation, rect, 0);
        if (right <= left || top <= bottom || !SetColor(w, core, annotation, false, [0]))
            return false;

        var middle = (left + right) / 2;
        Point(w, left, bottom, "m"u8);
        Curve(w, middle, bottom, middle, bottom, middle, top);
        Curve(w, middle, bottom, middle, bottom, right, bottom);
        w.Op("f"u8);
        return true;
    }

    // /Rect without the margins of /RD and half a line on every side.
    private static (double Left, double Bottom, double Right, double Top) Inner(PdfDocumentCore core, PdfDictionary annotation, double[] rect, double width)
    {
        var margin = core.ResolveAny(annotation["RD"]).ReadDoubleArray() is { Length: >= 4 } d ? d : [0, 0, 0, 0];
        return (rect[0] + margin[0] + (width / 2), rect[1] + margin[1] + (width / 2), rect[2] - margin[2] - (width / 2), rect[3] - margin[3] - (width / 2));
    }

    private static void Curve(ContentStreamWriter w, double x1, double y1, double x2, double y2, double x3, double y3)
    {
        foreach (var value in (ReadOnlySpan<double>)[x1, y1, x2, y2])
            w.Float((float)value);
        Point(w, x3, y3, "c"u8);
    }

    private static bool DrawMarkup(ContentStreamWriter w, PdfDocumentCore core, PdfDictionary annotation, string type)
    {
        var points = core.ResolveAny(annotation[PdfName.QuadPoints]).ReadDoubleArray() ?? [];
        var isHighlight = type == "Highlight";
        if (points.Length < 8 || !SetColor(w, core, annotation, !isHighlight, isHighlight ? [1, 1, 0] : [0]))
            return false;

        if (isHighlight)
        {
            w.Name("GS");
            w.Op("gs"u8);
        }

        for (var i = 0; i + 8 <= points.Length; i += 8)
        {
            // Producers write the corners as top left, top right, bottom left, bottom right, against §12.5.6.10.
            var q = points.AsSpan(i, 8);
            if (isHighlight)
            {
                Point(w, q[0], q[1], "m"u8);
                Point(w, q[2], q[3], "l"u8);
                Point(w, q[6], q[7], "l"u8);
                Point(w, q[4], q[5], "l"u8);
                w.Op("f"u8);
                continue;
            }

            // The line lies at this part of the height, measured from below.
            var (part, height) = (type == "StrikeOut" ? 0.4 : 0.1, Math.Abs(q[1] - q[5]));
            var (x1, y1, x2, y2) = (q[4] + ((q[0] - q[4]) * part), q[5] + ((q[1] - q[5]) * part), q[6] + ((q[2] - q[6]) * part), q[7] + ((q[3] - q[7]) * part));
            w.Float((float)Math.Max(0.5, height / 16));
            w.Op("w"u8);
            Point(w, x1, y1, "m"u8);
            var steps = type == "Squiggly" ? (int)Math.Clamp(Math.Abs(x2 - x1) / Math.Max(1, height / 8), 1, 1000) : 1;
            for (var s = 1; s <= steps; s++)
                Point(w, x1 + ((x2 - x1) * s / steps), y1 + ((y2 - y1) * s / steps) + (s % 2 == 1 && s < steps ? height / 10 : 0), "l"u8);
            w.Op("S"u8);
        }

        return true;
    }

    private static bool DrawFrame(ContentStreamWriter w, PdfDocumentCore core, PdfDictionary annotation, double[] rect, bool isCircle)
    {
        var width = FieldAppearance.ReadBorderWidth(core, annotation);
        var (left, bottom, right, top) = Inner(core, annotation, rect, width);
        if (right <= left || top <= bottom || Begin(w, core, annotation, width, true) is not { } paint)
            return false;

        if (isCircle)
        {
            var (x, y, rx, ry) = ((left + right) / 2, (bottom + top) / 2, (right - left) / 2, (top - bottom) / 2);
            Point(w, right, y, "m"u8);
            Curve(w, right, y + (ry * Kappa), x + (rx * Kappa), top, x, top);
            Curve(w, x - (rx * Kappa), top, left, y + (ry * Kappa), left, y);
            Curve(w, left, y - (ry * Kappa), x - (rx * Kappa), bottom, x, bottom);
            Curve(w, x + (rx * Kappa), bottom, right, y - (ry * Kappa), right, y);
        }
        else
            FieldAppearance.WriteRect(w, left, bottom, right - left, top - bottom);

        w.Op("h"u8);
        w.Op(paint);
        return true;
    }

    private static bool DrawLines(ContentStreamWriter w, PdfDocumentCore core, PdfDictionary annotation, IEnumerable<PdfObject?> lines, bool isClosed)
    {
        if (Begin(w, core, annotation, FieldAppearance.ReadBorderWidth(core, annotation), isClosed) is not { } paint)
            return false;

        foreach (var line in lines)
        {
            var points = line.ReadDoubleArray() ?? [];
            for (var i = 0; i + 1 < points.Length; i += 2)
                Point(w, points[i], points[i + 1], i == 0 ? "m"u8 : "l"u8);
            if (isClosed && points.Length >= 2)
                w.Op("h"u8);
        }

        w.Op(paint);
        return true;
    }

    // Colours and line width. Returns the operator that paints the shape, or null when nothing would show.
    private static byte[]? Begin(ContentStreamWriter w, PdfDocumentCore core, PdfDictionary annotation, double width, bool canFill)
    {
        var isFilled = canFill && FieldAppearance.WriteColor(w, core, annotation[PdfName.IC], false);
        var isStroked = width > 0 && SetColor(w, core, annotation, true, [0]);
        w.Float((float)width);
        w.Op("w"u8);
        return (isFilled, isStroked) switch { (true, true) => [.. "B"u8], (true, false) => [.. "f"u8], (false, true) => [.. "S"u8], _ => null };
    }

    // An empty /C means transparent; without /C there is a usual colour.
    private static bool SetColor(ContentStreamWriter w, PdfDocumentCore core, PdfDictionary annotation, bool isStroke, double[] usual) =>
        FieldAppearance.WriteColor(w, core, core.ResolveAny(annotation[PdfName.C]) ?? new PdfArray([.. usual.Select(static v => new PdfReal(v))]), isStroke);

    private static void Point(ContentStreamWriter w, double x, double y, ReadOnlySpan<byte> op)
    {
        w.Float((float)x);
        w.Float((float)y);
        w.Op(op);
    }
}
