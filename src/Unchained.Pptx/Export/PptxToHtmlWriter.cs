using System.Globalization;
using System.Text;
using Unchained.Drawing.Primitives;
using Unchained.Ooxml;
using Unchained.Ooxml.Drawing;
using Unchained.Ooxml.Text;
using Unchained.Pptx.Engine;
using Unchained.Pptx.Shapes;
using Unchained.Pptx.Slides;

namespace Unchained.Pptx.Export;

/// <summary>
///     Exports a <see cref="PresentationDocument" /> to HTML5 — one file per slide.
///     Shapes are positioned with CSS absolute positioning; text is embedded as
///     HTML; images are optionally inlined as Base64 data URIs.
/// </summary>
internal static class PptxToHtmlWriter
{
    // EMU → CSS pixels at 96 DPI: 1 px = 914400/96 = 9525 EMU
    private const double EmuToPx = Emu.EmuToCssPx;

    /// <summary>
    ///     Returns a dictionary mapping slide file names to their HTML content bytes.
    ///     The caller writes each entry to a file.
    /// </summary>
    public static Dictionary<string, byte[]> Write(
        PresentationDocument document,
        HtmlSaveOptions options
    )
    {
        var result = new Dictionary<string, byte[]>();
        var slides = document.Slides;
        var slideW = document.SlideSize.Width.Value * EmuToPx;
        var slideH = document.SlideSize.Height.Value * EmuToPx;

        var included = Enumerable.Range(0, slides.Count)
            .Where(i => !slides[i].IsHidden || options.IncludeHiddenSlides)
            .ToList();

        for (var idx = 0; idx < included.Count; idx++)
        {
            options.Progress?.Report((double)idx / included.Count);
            var slide = slides[included[idx]];
            var fileName = $"slide{included[idx] + 1}.html";
            var html = BuildSlideHtml(slide, slideW, slideH, options);
            result[fileName] = Encoding.UTF8.GetBytes(html);
        }

        options.Progress?.Report(1.0);
        return result;
    }

    private static string BuildSlideHtml(
        Slide slide,
        double slideW,
        double slideH,
        HtmlSaveOptions options
    )
    {
        var sb = new StringBuilder();
        _ = sb.AppendLine("<!DOCTYPE html>");
        _ = sb.AppendLine("<html lang=\"en\">");
        _ = sb.AppendLine("<head>");
        _ = sb.AppendLine("<meta charset=\"utf-8\">");
        _ = sb.AppendLine($"<meta name=\"viewport\" content=\"width={slideW:F0}, initial-scale=1\">");
        _ = sb.AppendLine($"<title>{ExportText.EscapeHtml(slide.Name.Length > 0 ? slide.Name : "Slide")}</title>");
        _ = sb.AppendLine("<style>");
        _ = sb.AppendLine("*{box-sizing:border-box;margin:0;padding:0}");
        _ = sb.AppendLine(CultureInfo.InvariantCulture, $".slide{{position:relative;width:{slideW:F2}px;height:{slideH:F2}px;overflow:hidden;background:white}}");
        _ = sb.AppendLine(".shape{position:absolute;overflow:hidden}");
        _ = sb.AppendLine(".text-frame{width:100%;height:100%;padding:4px}");
        _ = sb.AppendLine(".para{margin:0;line-height:1.25}");
        if (options.AdditionalCss != null)
            _ = sb.AppendLine(options.AdditionalCss);
        _ = sb.AppendLine("</style>");
        _ = sb.AppendLine("</head>");
        _ = sb.AppendLine("<body>");
        _ = sb.AppendLine("<div class=\"slide\">");

        WriteSlideContent(sb, slide, slideW, slideH, options);

        _ = sb.AppendLine("</div>");
        _ = sb.AppendLine("</body>");
        _ = sb.AppendLine("</html>");
        return sb.ToString();
    }

    /// <summary>
    ///     Writes the inner content of a slide (background + shapes) into <paramref name="sb" />,
    ///     without the surrounding document or <c>.slide</c> wrapper. Shared by the per-slide export
    ///     and the single-file HTML5 player.
    /// </summary>
    internal static void WriteSlideContent(
        StringBuilder sb,
        Slide slide,
        double slideW,
        double slideH,
        HtmlSaveOptions options
    )
    {
        var colorScheme = slide.Master.Theme.Colors;
        var fontScheme = slide.Master.Theme.Fonts;
        WriteBackground(sb, slide, slideW, slideH, colorScheme);
        foreach (var shape in slide.Shapes)
            WriteShape(sb, shape, options, colorScheme, fontScheme);
    }

    private static void WriteBackground(
        StringBuilder sb,
        Slide slide,
        double w,
        double h,
        ColorScheme? colorScheme
    )
    {
        var fill = ResolveBackground(slide);
        if (fill is null || fill.Type != FillType.Solid || fill.Solid == null)
            return;

        var color = ToCssColor(fill.Solid.Color.Resolve(colorScheme));
        _ = sb.AppendLine(CultureInfo.InvariantCulture, $"<div style=\"position:absolute;left:0;top:0;width:{w:F2}px;height:{h:F2}px;background:{color}\"></div>");
    }

    // Resolves background fill walking slide → layout → master.
    private static FillFormat? ResolveBackground(Slide slide) =>
        slide.Background.Fill.Type != FillType.None
            ? slide.Background.Fill
            : slide.Layout.Background.Fill.Type != FillType.None
                ? slide.Layout.Background.Fill
                : slide.Master.Background.Fill.Type != FillType.None
                    ? slide.Master.Background.Fill
                    : null;

    private static void WriteShape(
        StringBuilder sb,
        Shape shape,
        HtmlSaveOptions options,
        ColorScheme? colorScheme,
        FontScheme fontScheme
    )
    {
        var x = shape.X.Value * EmuToPx;
        var y = shape.Y.Value * EmuToPx;
        var w = shape.Width.Value * EmuToPx;
        var h = shape.Height.Value * EmuToPx;

        var style = new StringBuilder(string.Create(CultureInfo.InvariantCulture, $"left:{x:F2}px;top:{y:F2}px;width:{w:F2}px;height:{h:F2}px;"));

        _ = shape.Fill is { Type: FillType.Solid, Solid: not null }
            ? style.Append($"background:{ToCssColor(shape.Fill.Solid.Color.Resolve(colorScheme))};")
            // ReSharper disable once SwitchExpressionHandlesSomeKnownEnumValuesWithExceptionInDefault
            : shape.Fill.Type switch
            {
                FillType.None when shape.StyleFillColor.HasValue => style.Append($"background:{ToCssColor(shape.StyleFillColor.Value.Resolve(colorScheme))};"),
                FillType.None => style.Append("background:transparent;"),
                _ => throw new ArgumentOutOfRangeException()
            };

        // Border
        if (shape.Line.Fill is { Type: FillType.Solid, Solid: not null })
        {
            var lw = shape.Line.WidthPoints ?? 1.0;
            _ = style.Append(CultureInfo.InvariantCulture, $"border:{lw:F1}px solid {ToCssColor(shape.Line.Fill.Solid.Color.Resolve(colorScheme))};");
        }

        _ = sb.AppendLine($"<div class=\"shape\" style=\"{style}\">");

        switch (shape)
        {
            case AutoShape { TextFrame.Paragraphs.Count: > 0 } auto:
                WriteTextFrame(sb, auto, colorScheme, fontScheme);
            break;
            case PictureShape { Image: not null } pic when options.EmbedImages:
                WritePicture(sb, pic);
            break;
        }

        _ = sb.AppendLine("</div>");
    }

    private static void WriteTextFrame(StringBuilder sb, AutoShape shape, ColorScheme? colorScheme, FontScheme fontScheme)
    {
        // Default text color: StyleTextColor → dk1 → black.
        var defaultColor = shape.StyleTextColor.HasValue
            ? ToCssColor(shape.StyleTextColor.Value.Resolve(colorScheme))
            : colorScheme is not null
                ? ToCssColor(colorScheme.Dark1.Resolve(colorScheme))
                : "#000000";

        _ = sb.AppendLine("<div class=\"text-frame\">");
        foreach (var para in shape.TextFrame.Paragraphs)
        {
            var align = para.Alignment switch
            {
                TextAlignment.Center => HtmlTextAlign.Center,
                TextAlignment.Right => HtmlTextAlign.Right,
                TextAlignment.Justify => HtmlTextAlign.Justify,
                _ => HtmlTextAlign.Left
            };
            _ = sb.Append($"<p class=\"para\" style=\"text-align:{align}\">");

            var runStyle = new StringBuilder();
            foreach (var run in para.Runs.Where(static run => !string.IsNullOrEmpty(run.Text)))
            {
                var fs = run.Format.FontSizePoints ?? TextConstants.DefaultFontSizePt;
                _ = runStyle.Append(CultureInfo.InvariantCulture, $"font-size:{fs:F1}pt;");
                if (run.Format.Bold.Value == true)
                    _ = runStyle.Append("font-weight:bold;");
                if (run.Format.Italic.Value == true)
                    _ = runStyle.Append("font-style:italic;");
                var fontFamily = ResolveFontFamily(run.Format.LatinFont, fontScheme);
                _ = runStyle.Append($"font-family:\"{EscapeCssIdentifier(fontFamily)}\";");
                var textColor = run.Format.Fill?.Solid != null
                    ? ToCssColor(run.Format.Fill.Solid.Color.Resolve(colorScheme))
                    : defaultColor;
                _ = runStyle.Append($"color:{textColor};");

                _ = sb.Append($"<span style=\"{runStyle}\">{ExportText.EscapeHtml(run.Text)}</span>");
                _ = runStyle.Clear();
            }

            _ = sb.AppendLine("</p>");
        }

        _ = sb.AppendLine("</div>");
    }

    private static string EscapeCssIdentifier(string value) =>
        value.Replace("\\", @"\\").Replace("\"", "\\\"").Replace("'", "\\'");

    /// <summary>
    ///     Resolves the effective font family name for a run, expanding theme references
    ///     and falling back to the configured default.
    /// </summary>
    private static string ResolveFontFamily(string? latinFont, FontScheme fontScheme) =>
        !string.IsNullOrEmpty(latinFont)
            ? latinFont switch
            {
                "+mj-lt" => fontScheme.MajorFont.LatinFont is { Length: > 0 } mj ? mj : TextConstants.FallbackLatinFont,
                "+mn-lt" => fontScheme.MinorFont.LatinFont is { Length: > 0 } mn ? mn : TextConstants.FallbackLatinFont,
                _ => latinFont
            }
            : TextConstants.FallbackLatinFont;

    private static void WritePicture(StringBuilder sb, PictureShape pic)
    {
        var dataUri = ExportText.ToBase64DataUri(pic.Image!.Data, pic.Image.ContentType);
        _ = sb.AppendLine(
            $"<img style=\"width:100%;height:100%;object-fit:fill\" src=\"{dataUri}\" alt=\"{ExportText.EscapeHtml(pic.AltText ?? string.Empty)}\">"
        );
    }

    private static string ToCssColor(uint argb)
    {
        var (a, r, g, b) = ColorMath.UnpackArgb(argb);
        return a < 255
            ? string.Create(CultureInfo.InvariantCulture, $"rgba({r},{g},{b},{a / 255.0:F3})")
            : $"rgb({r},{g},{b})";
    }
}
