using Unchained.Drawing.Primitives;
using Unchained.Pdf.Content;
using Unchained.Pdf.Core;
using Unchained.Pdf.Engine.PageResources;

namespace Unchained.Pdf.Rendering.Engine;

// Text (§9). Glyphs are ordinary paths, placed with the widths of the PDF.
internal sealed partial class PageRenderer
{
    private void ShowText(PdfObject operand)
    {
        var content = _scope.Content;
        var font = content.Current.Font;
        var isType3 = font.Dictionary.IsSubtype(PdfConstants.FontType3);
        var path = new VectorPath(ScaleOf(content.Current.Ctm));
        var toUser = Matrix2D.Invert(content.Current.Ctm);
        var mode = _gs.TextMode & 3;
        // Where each glyph ends in the path; only needed where glyphs are both filled and stroked.
        var ends = mode == RenderingConstants.TextModeFillStroke && !isType3 ? new List<int>() : null;
        // Filled glyphs outside the clip paint nothing. shortcut: stroked and clipping text is not culled; strokes reach
        // beyond the outline, and clipping needs a path even when all of it is outside.
        var isCulled = _gs.TextMode == RenderingConstants.TextModeFill;
        if (!isType3 && !_glyphFonts.ContainsKey(font))
            _glyphFonts[font] = new GlyphFont(_core, font, _fontNames.GetValueOrDefault(content.Current.FontName, content.Current.FontName), _fonts);

        foreach (var item in operand is PdfArray array ? array.Elements : [operand])
        {
            if (item is not PdfString text)
            {
                content.AdvanceNumber(item.ReadIntOrReal());
                continue;
            }

            for (var bytes = text.Bytes.Span; !bytes.IsEmpty;)
            {
                var glyph = font.Next(bytes);
                bytes = bytes[glyph.Length..];
                var place = Matrix2D.Multiply(Matrix2D.Translate(glyph.X, glyph.Y), content.GlyphMatrix);
                if (_gs.TextMode != RenderingConstants.TextModeInvisible)
                {
                    if (isType3)
                        PaintType3Glyph(font, (int)glyph.Code, place);
                    else if (toUser is not null)
                        AddGlyph(path, _glyphFonts[font], glyph, Matrix2D.Multiply(place, toUser), isCulled ? place : null);
                    ends?.Add(path.Subpaths.Count);
                }

                _ = content.AdvanceGlyph(glyph);
            }
        }

        if (path.Subpaths.Count == 0)
            return;

        if (ends is not null)
            PaintStacked(path, ends);
        else
        {
            // One text object is one element, so its glyphs do not show through each other (§9.3.8).
            PaintShapes(
                mode is RenderingConstants.TextModeFill or RenderingConstants.TextModeFillStroke ? Rasterizer.Fill(path.ToDevice(content.Current.Ctm), false, _gs.Clip) : null,
                mode == RenderingConstants.TextModeStroke ? StrokeShape(path) : null
            );
        }

        if (_gs.TextMode >= RenderingConstants.TextModeFillClip)
            (_scope.TextClip ??= []).AddRange(path.ToDevice(content.Current.Ctm));
    }

    // §9.3.6: "If any of the glyphs overlap, the result shall be equivalent to filling and stroking them one at a
    // time". Glyphs apart from each other look the same when painted together, which is quicker.
    private void PaintStacked(VectorPath path, List<int> ends)
    {
        var current = _scope.Content.Current;
        var glyphs = new List<(List<(double X, double Y)[]> Fill, List<(double X, double Y)[]> Stroke)>(ends.Count);
        var boxes = new List<(double Left, double Top, double Right, double Bottom)>(ends.Count);
        var (left, top, right, bottom) = (double.MaxValue, double.MaxValue, double.MinValue, double.MinValue);
        for (int i = 0, start = 0; i < ends.Count; start = ends[i++])
        {
            if (ends[i] == start)
                continue;

            var part = new VectorPath(ScaleOf(current.Ctm));
            part.Subpaths.AddRange(path.Subpaths.GetRange(start, ends[i] - start));
            var glyph = (Fill: part.ToDevice(current.Ctm), Stroke: Stroker.Stroke(part, _gs, current.LineWidth, current.Ctm));
            var box = (Left: double.MaxValue, Top: double.MaxValue, Right: double.MinValue, Bottom: double.MinValue);
            Include(glyph.Fill);
            Include(glyph.Stroke);
            glyphs.Add(glyph);
            boxes.Add(box);
            (left, top, right, bottom) = (Math.Min(left, box.Left), Math.Min(top, box.Top), Math.Max(right, box.Right), Math.Max(bottom, box.Bottom));

            void Include(List<(double X, double Y)[]> polygons)
            {
                foreach (var polygon in polygons)
                {
                    foreach (var (x, y) in polygon)
                        box = (Math.Min(box.Left, x), Math.Min(box.Top, y), Math.Max(box.Right, x), Math.Max(box.Bottom, y));
                }
            }
        }

        if (!Overlap(boxes))
        {
            PaintShapes(
                Rasterizer.Fill([.. glyphs.SelectMany(static g => g.Fill)], false, _gs.Clip),
                Rasterizer.Fill([.. glyphs.SelectMany(static g => g.Stroke)], false, _gs.Clip)
            );
            return;
        }

        // §9.3.8: with text knockout, "later glyphs shall overwrite ('knock out') earlier ones". Opaque ones do so anyway.
        var isOpaque = _gs is { FillAlpha: 1, StrokeAlpha: 1, BlendMode: RenderingConstants.BlendNormal, SoftMask: null, Fill.IsPattern: false, Stroke.IsPattern: false };
        if (!_gs.TextKnockout || isOpaque)
        {
            PaintEach();
            return;
        }

        // shortcut: each show operator is a knockout group of its own, not the whole text object (§9.3.8), so transparent
        // glyphs of two operators show through each other where they overlap; keep the group from BT to ET when a real
        // file needs it. Its bounds are not known at BT, so it would cover the whole clip.
        var bounds = Outward((left, top, right, bottom)).Bounds(_gs.Clip).Bounds(_layer.Bounds);
        // The glyphs take the transparency parameters one by one; the group goes on the page as it is.
        PaintGroup(bounds, true, _gs with { Clip = bounds }, _ => PaintEach(), _gs with { BlendMode = RenderingConstants.BlendNormal }, 1, true);

        void PaintEach()
        {
            foreach (var (fill, stroke) in glyphs)
            {
                var (inner, outline) = (Rasterizer.Fill(fill, false, _gs.Clip), Rasterizer.Fill(stroke, false, _gs.Clip));
                // Many large glyphs on top of each other must not take forever.
                _work -= (long)outline.Width * outline.Height / 100;
                if (_work < 0)
                    return;

                PaintShapes(inner, outline);
            }
        }
    }

    // Whether any two of the rectangles share some area. After very many comparisons the answer is yes, which is safe.
    private static bool Overlap(List<(double Left, double Top, double Right, double Bottom)> boxes)
    {
        var comparisons = 1_000_000;
        boxes.Sort(static (a, b) => a.Left.CompareTo(b.Left));
        for (var i = 0; i < boxes.Count; i++)
        {
            for (var j = i + 1; j < boxes.Count && boxes[j].Left < boxes[i].Right; j++)
            {
                if (--comparisons < 0 || (boxes[j].Top < boxes[i].Bottom && boxes[i].Top < boxes[j].Bottom))
                    return true;
            }
        }

        return false;
    }

    private void AddGlyph(VectorPath path, GlyphFont font, TextFont.Glyph glyph, double[] toUser, double[]? toDevice)
    {
        var (outline, shape, box) = font.Get(glyph);
        if (outline is null)
        {
            GlyphsSkipped++;
            return;
        }

        if (outline.Contours.Count > 0)
            GlyphsAttempted++;
        // A long string may run far off the page, and flattening all its curves is what costs.
        if (toDevice is not null && IsOutsideClip(box, Matrix2D.Multiply(shape, toDevice)))
            return;

        var matrix = Matrix2D.Multiply(shape, toUser);
        foreach (var contour in outline.Contours)
        {
            var (x, y) = Matrix2D.Transform(matrix, contour[0].X, contour[0].Y);
            path.MoveTo(x, y);
            for (var i = 1; i + 2 < contour.Length; i += 3)
            {
                var (x1, y1) = Matrix2D.Transform(matrix, contour[i].X, contour[i].Y);
                var (x2, y2) = Matrix2D.Transform(matrix, contour[i + 1].X, contour[i + 1].Y);
                var (x3, y3) = Matrix2D.Transform(matrix, contour[i + 2].X, contour[i + 2].Y);
                // ReSharper disable once BadListLineBreaks
                path.CurveTo(x1, y1, x2, y2, x3, y3);
            }

            path.Close();
        }
    }

    // Curves stay within the box of their control points, also after the matrix. One pixel of margin covers rounding.
    private bool IsOutsideClip((double Left, double Top, double Right, double Bottom) box, double[] toDevice)
    {
        var (left, right) = Range(toDevice[0], toDevice[2], toDevice[4]);
        var (top, bottom) = Range(toDevice[1], toDevice[3], toDevice[5]);
        var clip = _gs.Clip;
        return right < clip.Left - 1 || left > clip.Right + 1 || bottom < clip.Top - 1 || top > clip.Bottom + 1;

        (double, double) Range(double x, double y, double offset) => (
            offset + Math.Min(x * box.Left, x * box.Right) + Math.Min(y * box.Top, y * box.Bottom),
            offset + Math.Max(x * box.Left, x * box.Right) + Math.Max(y * box.Top, y * box.Bottom)
        );
    }

    // A glyph of a Type 3 font is a small content stream (§9.6.5).
    private void PaintType3Glyph(TextFont font, int code, double[] place)
    {
        if (font.SimpleEncoding?.Name(code) is not { } name || _core.ResolveStream(_core.ResolveDict(font.Dictionary![PdfName.CharProcs])?[name]) is not { } glyph)
        {
            GlyphsSkipped++;
            return;
        }

        GlyphsAttempted++;
        var matrix = _core.ResolveAny(font.Dictionary[PdfName.FontMatrix]).ReadDoubleArray() is { Length: >= 6 } m ? m : [0.001, 0, 0, 0.001, 0, 0];
        var isUncolored = Parse(glyph).Any(static op => op.Name == "d1");
        // The glyph may contain text of its own, which starts from the default mode.
        if (IsVisible)
            RunNested(glyph, _core.ResolveDict(font.Dictionary[PdfName.Resources]), Matrix2D.Multiply(matrix, place), _gs with { TextMode = 0, Stroke = isUncolored ? _gs.Fill : _gs.Stroke }, isUncolored);
    }
}
