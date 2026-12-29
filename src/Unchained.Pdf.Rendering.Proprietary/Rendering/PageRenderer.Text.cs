using Unchained.Drawing.Primitives;
using Unchained.Pdf.Content;
using Unchained.Pdf.Core;
using Unchained.Pdf.Engine.PageResources;

namespace Unchained.Pdf.Rendering.Proprietary.Rendering;

// Text (§9). Glyphs are ordinary paths, placed with the widths of the PDF.
internal sealed partial class PageRenderer
{
    private void ShowText(PdfObject operand)
    {
        var content = _scope.Content;
        var font = content.Current.Font;
        var isType3 = font.Dictionary.IsSubtype("Type3");
        var path = new VectorPath(ScaleOf(content.Current.Ctm));
        var toUser = Matrix2D.Invert(content.Current.Ctm);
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
                        AddGlyph(path, _glyphFonts[font], glyph, Matrix2D.Multiply(place, toUser));
                }

                _ = content.AdvanceGlyph(glyph);
            }
        }

        if (path.Subpaths.Count == 0)
            return;

        // One text object is one element, so its glyphs do not show through each other (§9.3.8).
        var mode = _gs.TextMode & 3;
        if (mode is RenderingConstants.TextModeFill or RenderingConstants.TextModeFillStroke)
            Paint(Rasterizer.Fill(path.ToDevice(content.Current.Ctm), false, _gs.Clip), _gs.Fill, _gs.FillAlpha, _gs.FillOverprint);
        if (mode is RenderingConstants.TextModeStroke or RenderingConstants.TextModeFillStroke)
            StrokePath(path);
        if (_gs.TextMode >= RenderingConstants.TextModeFillClip)
            (_scope.TextClip ??= []).AddRange(path.ToDevice(content.Current.Ctm));
    }

    private void AddGlyph(VectorPath path, GlyphFont font, TextFont.Glyph glyph, double[] toUser)
    {
        var (outline, shape) = font.Get(glyph);
        if (outline is null)
        {
            GlyphsSkipped++;
            return;
        }

        if (outline.Contours.Count > 0)
            GlyphsAttempted++;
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
