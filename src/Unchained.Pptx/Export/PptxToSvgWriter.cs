using System.Globalization;
using System.Text;
using Unchained.Drawing.Primitives;
using Unchained.Ooxml;
using Unchained.Ooxml.Drawing;
using Unchained.Ooxml.Media;
using Unchained.Ooxml.Text;
using Unchained.Pptx.Core;
using Unchained.Pptx.Engine;
using Unchained.Pptx.Shapes;
using Unchained.Pptx.Slides;

namespace Unchained.Pptx.Export;

/// <summary>
///     Exports presentation slides to SVG — one SVG document per slide.
///     Shapes are rendered as SVG elements; text is embedded as
///     <c>&lt;text&gt;</c>; images are optionally inlined as Base64 data URIs.
/// </summary>
internal static class PptxToSvgWriter
{
    // EMU → SVG user units (points): 1 pt = 12700 EMU
    private const double EmuToPt = Emu.EmuToPoints;

    /// <summary>
    ///     Returns the SVG bytes for a single slide.
    /// </summary>
    public static byte[] WriteSlide(Slide slide, SlideSize slideSize, SvgSaveOptions options) =>
        WriteSlide(slide, slideSize, options, slide.Master.Theme.Fonts, []).Svg;

    /// <summary>
    ///     Returns the SVG bytes for a single slide, along with any font substitution warnings.
    /// </summary>
    public static (byte[] Svg, IReadOnlyList<string> FontWarnings) WriteSlide(
        Slide slide,
        SlideSize slideSize,
        SvgSaveOptions options,
        FontScheme fontScheme,
        IReadOnlyList<EmbeddedFont> embeddedFonts
    )
    {
        var w = slideSize.Width.Value * EmuToPt;
        var h = slideSize.Height.Value * EmuToPt;
        var colorScheme = slide.Master.Theme.Colors;

        var sb = new StringBuilder();
        _ = sb.AppendLine("<?xml version=\"1.0\" encoding=\"utf-8\"?>");

        _ = options.Responsive
            ? sb.AppendLine(
                CultureInfo.InvariantCulture,
                $"<svg xmlns=\"http://www.w3.org/2000/svg\" xmlns:xlink=\"http://www.w3.org/1999/xlink\" " +
                $"viewBox=\"0 0 {w:F4} {h:F4}\">"
            )
            : sb.AppendLine(
                CultureInfo.InvariantCulture,
                $"<svg xmlns=\"http://www.w3.org/2000/svg\" xmlns:xlink=\"http://www.w3.org/1999/xlink\" " +
                $"width=\"{w:F4}pt\" height=\"{h:F4}pt\" viewBox=\"0 0 {w:F4} {h:F4}\">"
            );

        WriteBackground(sb, slide, w, h, colorScheme);

        var unresolved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        CollectUnresolvedFonts(slide.Shapes, fontScheme, embeddedFonts, unresolved);

        // Write embedded font @font-face rules.
        if (options.EmbedFonts && embeddedFonts.Count > 0)
        {
            _ = sb.AppendLine("<defs><style>");
            var written = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var font in embeddedFonts)
            {
                if (written.Contains(font.Typeface))
                    continue;

                var base64 = Convert.ToBase64String(font.Data.Span);
                var family = ExportText.EscapeCssIdentifier(font.Typeface);
                var styleAttr = font.Style switch
                {
                    EmbeddedFontStyle.BoldItalic => "font-weight:bold;font-style:italic",
                    EmbeddedFontStyle.Bold => "font-weight:bold",
                    EmbeddedFontStyle.Italic => "font-style:italic",
                    _ => string.Empty
                };
                _ = sb.AppendLine($"@font-face {{font-family:\"{family}\";src:url(data:font/otf;base64,{base64}) format(\"opentype\"){(string.IsNullOrEmpty(styleAttr) ? "" : $";{styleAttr}")}}}");
                _ = written.Add(font.Typeface);
            }

            _ = sb.AppendLine("</style></defs>");
        }

        // Shapes
        for (var i = 0; i < slide.Shapes.Count; i++)
            // ReSharper disable BadListLineBreaks
            WriteShape(sb, slide.Shapes[i], options, colorScheme, i, fontScheme);
        // ReSharper restore BadListLineBreaks

        _ = sb.AppendLine("</svg>");
        return (Encoding.UTF8.GetBytes(sb.ToString()), unresolved.ToList());
    }

    private static void CollectUnresolvedFonts(
        IEnumerable<Shape> shapes,
        FontScheme fontScheme,
        // ReSharper disable once ParameterTypeCanBeEnumerable.Local
        IReadOnlyCollection<EmbeddedFont> embeddedFonts,
        ISet<string> unresolved
    )
    {
        foreach (var shape in shapes)
        {
            switch (shape)
            {
                case AutoShape { TextFrame.Paragraphs.Count: > 0 } auto:
                {
                    foreach (var resolved in auto.TextFrame.Paragraphs
                                 .SelectMany(para => from run in para.Runs
                                                     select ExportText.ResolveFontFamily(run.Format.LatinFont, fontScheme)
                                                     into resolved
                                                     let isEmbedded = embeddedFonts.Any(ef => ef.Typeface.Equals(resolved, StringComparison.OrdinalIgnoreCase))
                                                     where !isEmbedded
                                                     select resolved
                                 ))
                        _ = unresolved.Add(resolved);

                    break;
                }
                case GroupShape group:
                    CollectUnresolvedFonts(group.Children, fontScheme, embeddedFonts, unresolved);
                break;
            }
        }
    }

    /// <summary>
    ///     Returns SVG bytes for every non-hidden slide in the document.
    /// </summary>
    public static byte[][] WriteAll(PresentationDocument document, SvgSaveOptions options)
    {
        var slides = document.Slides;
        var result = (from t in slides
                      where !t.IsHidden || options.IncludeHiddenSlides
                      select WriteSlide(t, document.SlideSize, options)).ToList();

        return [.. result];
    }

    private static void WriteBackground(
        StringBuilder sb,
        Slide slide,
        double w,
        double h,
        ColorScheme? colorScheme
    )
    {
        var fill = slide.ResolveBackgroundFill();
        if (fill is null || fill.Type != FillType.Solid || fill.Solid == null)
            return;

        var color = ToSvgColor(fill.Solid.Color.Resolve(colorScheme));
        _ = sb.AppendLine(CultureInfo.InvariantCulture, $"<rect x=\"0\" y=\"0\" width=\"{w:F4}\" height=\"{h:F4}\" fill=\"{color}\"/>");
    }

    private static void WriteShape(
        StringBuilder sb,
        Shape shape,
        SvgSaveOptions options,
        ColorScheme? colorScheme,
        int index,
        FontScheme fontScheme
    )
    {
        var x = shape.X.Value * EmuToPt;
        var y = shape.Y.Value * EmuToPt;
        var w = shape.Width.Value * EmuToPt;
        var h = shape.Height.Value * EmuToPt;

        // Resolve fill — spPr solid → style fill → noFill.
        var fillAttr = shape.Fill switch
        {
            { Type: FillType.Solid, Solid: not null } => $"fill=\"{ToSvgColor(shape.Fill.Solid.Color.Resolve(colorScheme))}\"",
            _ => shape.Fill.Type switch
            {
                FillType.None when shape.StyleFillColor.HasValue => $"fill=\"{ToSvgColor(shape.StyleFillColor.Value.Resolve(colorScheme))}\"",
                FillType.None => "fill=\"none\"",
                _ => "fill=\"#f0f0f0\""
            }
        };

        var strokeAttr = string.Empty;
        if (shape.Line.Fill is { Type: FillType.Solid, Solid: not null })
        {
            var lw = shape.Line.WidthPoints ?? 1.0;
            strokeAttr = string.Create(CultureInfo.InvariantCulture, $"stroke=\"{ToSvgColor(shape.Line.Fill.Solid.Color.Resolve(colorScheme))}\" stroke-width=\"{lw:F2}\"");
        }

        var idAttr = options.AnnotateShapes ? $" data-shape-index=\"{index}\"" : string.Empty;
        _ = sb.AppendLine(CultureInfo.InvariantCulture, $"<g transform=\"translate({x:F4},{y:F4})\"{idAttr}>");

        // Shape background
        _ = sb.AppendLine(CultureInfo.InvariantCulture, $"<rect x=\"0\" y=\"0\" width=\"{w:F4}\" height=\"{h:F4}\" {fillAttr} {strokeAttr}/>");

        // Shape content
        switch (shape)
        {
            case AutoShape { TextFrame.Paragraphs.Count: > 0 } auto:
                // ReSharper disable BadListLineBreaks
                WriteTextFrame(sb, auto, w, h, colorScheme, fontScheme);
                // ReSharper restore BadListLineBreaks
            break;
            case PictureShape { Image: not null } pic when options.EmbedImages:
                WritePicture(sb, pic, w, h);
            break;
        }

        _ = sb.AppendLine("</g>");
    }

    private static void WriteTextFrame(
        StringBuilder sb,
        AutoShape shape,
        double w,
        double h,
        ColorScheme? colorScheme,
        FontScheme fontScheme
    )
    {
        const double paddingPt = 4.0;
        var cursorY = paddingPt;

        // Default text color: StyleTextColor → dk1 → black.
        var defaultColor = shape.StyleTextColor.HasValue
            ? ToSvgColor(shape.StyleTextColor.Value.Resolve(colorScheme))
            : colorScheme is not null
                ? ToSvgColor(colorScheme.Dark1.Resolve(colorScheme))
                : "#000000";

        foreach (var para in shape.TextFrame.Paragraphs)
        {
            if (para.Runs.Count == 0)
            {
                cursorY += 14.0 * TextConstants.DefaultLineHeightFactor;
                continue;
            }

            var maxSize = para.Runs.Max(static r => r.Format.FontSizePoints ?? TextConstants.DefaultFontSizePt);
            var lineHeight = maxSize * TextConstants.DefaultLineHeightFactor;
            cursorY += maxSize; // advance to baseline

            if (cursorY > h - paddingPt)
                break;

            var anchor = para.Alignment switch
            {
                TextAlignment.Center => SvgTextAnchor.Middle,
                TextAlignment.Right => SvgTextAnchor.End,
                _ => SvgTextAnchor.Start
            };

            var textX = para.Alignment switch
            {
                TextAlignment.Center => w / 2,
                TextAlignment.Right => w - paddingPt,
                _ => paddingPt
            };

            _ = sb.Append(CultureInfo.InvariantCulture, $"<text x=\"{textX:F4}\" y=\"{cursorY:F4}\" text-anchor=\"{anchor}\">");

            foreach (var run in para.Runs.Where(static run => !string.IsNullOrEmpty(run.Text)))
            {
                var fs = run.Format.FontSizePoints ?? TextConstants.DefaultFontSizePt;
                var weight = run.Format.Bold.Value == true ? "bold" : "normal";
                var style = run.Format.Italic.Value == true ? "italic" : "normal";
                var fill = run.Format.Fill?.Solid != null
                    ? ToSvgColor(run.Format.Fill.Solid.Color.Resolve(colorScheme))
                    : defaultColor;
                var fontFamily = ExportText.ResolveFontFamily(run.Format.LatinFont, fontScheme);

                _ = sb.Append(
                    CultureInfo.InvariantCulture,
                    $"<tspan font-size=\"{fs:F1}\" font-weight=\"{weight}\" " +
                    $"font-style=\"{style}\" font-family=\"{ExportText.EscapeCssIdentifier(fontFamily)}\" " +
                    $"fill=\"{fill}\">" +
                    $"{EscapeSvg(run.Text)}</tspan>"
                );
            }

            _ = sb.AppendLine("</text>");
            cursorY += lineHeight - maxSize; // remaining line gap
        }
    }

    private static void WritePicture(
        StringBuilder sb,
        PictureShape pic,
        double w,
        double h
    )
    {
        var dataUri = ExportText.ToBase64DataUri(pic.Image!.Data, pic.Image.ContentType);
        _ = sb.AppendLine(
            CultureInfo.InvariantCulture,
            $"<image x=\"0\" y=\"0\" width=\"{w:F4}\" height=\"{h:F4}\" " +
            $"preserveAspectRatio=\"none\" " +
            $"href=\"{dataUri}\"/>"
        );
    }

    private static string ToSvgColor(uint argb)
    {
        var (a, r, g, b) = ColorMath.UnpackArgb(argb);
        return a < 255
            ? string.Create(CultureInfo.InvariantCulture, $"rgba({r},{g},{b},{a / 255.0:F3})")
            : $"#{r:X2}{g:X2}{b:X2}";
    }

    private static string EscapeSvg(string text) =>
        text.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;");
}
