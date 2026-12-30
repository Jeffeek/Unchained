using System.Xml.Linq;
using Unchained.Ooxml;
using Unchained.Ooxml.Text;
using Unchained.Ooxml.Xml;
using Unchained.Pptx.Core.Xml;

namespace Unchained.Pptx.Writing;

/// <summary>
///     Serializes <see cref="TextFrame" /> objects to DrawingML <c>&lt;p:txBody&gt;</c> /
///     <c>&lt;a:txBody&gt;</c> XML elements.
/// </summary>
internal static partial class TextWriter
{
    /// <summary>
    ///     Returns a complete <c>&lt;p:txBody&gt;</c> element for the given <paramref name="frame" />,
    ///     using the PresentationML namespace for the root element name.
    ///     <paramref name="inPlaceholder" /> leaves what new content does not set to the layout.
    /// </summary>
    public static XElement WriteAsShape(TextFrame frame, bool inPlaceholder = false, IReadOnlySet<string>? written = null) =>
        Write(frame, PmlNames.TextBody, inPlaceholder, written);

    /// <summary>
    ///     Returns a complete <c>&lt;a:txBody&gt;</c> element for the given <paramref name="frame" />,
    ///     using the DrawingML namespace (used inside table cells).
    /// </summary>
    public static XElement WriteAsDml(TextFrame frame, IReadOnlySet<string>? written = null) =>
        Write(frame, DmlNames.TextBody, false, written);

    private static XElement Write(TextFrame frame, XName rootName, bool inPlaceholder, IReadOnlySet<string>? written)
    {
        var txBody = new XElement(rootName);
        txBody.Add(BodyProperties(frame, inPlaceholder, written));

        if (frame.Source is not { } source)
            txBody.Add(new XElement(DmlNames.ListStyle));
        else if (source.Element(DmlNames.ListStyle) is { } listStyle)
            txBody.Add(WithoutRelationships(listStyle, written));

        foreach (var para in frame.Paragraphs)
            txBody.Add(WriteParagraph(para, inPlaceholder, written));

        // Ensure at least one paragraph exists (required by OOXML spec)
        if (frame.Paragraphs.Count == 0)
        {
            txBody.Add(
                new XElement(
                    DmlNames.Paragraph,
                    new XElement(DmlNames.EndParagraphRunProperties, new XAttribute(DmlNames.AttributeLanguage, "en-US"))
                )
            );
        }

        return txBody;
    }

    // ── Body properties ───────────────────────────────────────────────────────

    // withDefaults also states the anchor and autofit that were never set, which would otherwise be inherited.
    private static XElement WriteBodyProperties(TextFrameFormat format, bool withDefaults)
    {
        var bodyPr = new XElement(DmlNames.BodyProperties);

        if (!format.WrapText)
            bodyPr.Add(new XAttribute("wrap", "none"));
        else if (format.Specified.HasFlag(TextFrameParts.Wrap))
            bodyPr.Add(new XAttribute("wrap", "square"));

        if (withDefaults || format.Specified.HasFlag(TextFrameParts.Anchor))
            bodyPr.Add(new XAttribute("anchor", AnchorToString(format.VerticalAnchor)));

        if (format.Specified.HasFlag(TextFrameParts.MarginLeft))
            bodyPr.Add(new XAttribute("lIns", format.MarginLeft.Value));
        if (format.Specified.HasFlag(TextFrameParts.MarginRight))
            bodyPr.Add(new XAttribute("rIns", format.MarginRight.Value));
        if (format.Specified.HasFlag(TextFrameParts.MarginTop))
            bodyPr.Add(new XAttribute("tIns", format.MarginTop.Value));
        if (format.Specified.HasFlag(TextFrameParts.MarginBottom))
            bodyPr.Add(new XAttribute("bIns", format.MarginBottom.Value));

        if (format.ColumnCount > 1)
        {
            bodyPr.Add(new XAttribute("numCol", format.ColumnCount));
            bodyPr.Add(new XAttribute("spcCol", format.ColumnSpacing.Value));
        }

        if (format.Specified.HasFlag(TextFrameParts.Direction))
            bodyPr.Add(new XAttribute("vert", DirectionToString(format.Direction)));

        // WordArt warp (<a:prstTxWarp>) precedes the autofit elements per the bodyPr schema.
        if (format.Warp is { } warp && !string.IsNullOrEmpty(warp.Preset))
        {
            bodyPr.Add(
                new XElement(
                    DmlNames.Dml + "prstTxWarp",
                    new XAttribute(DmlNames.AttributePreset, warp.Preset),
                    new XElement(DmlNames.Dml + "avLst")
                )
            );
        }

        // Autofit
        switch (format.Autofit)
        {
            case TextAutofit.ShrinkText:
                bodyPr.Add(new XElement(DmlNames.Dml + "normAutofit"));
            break;
            case TextAutofit.ResizeShape:
                bodyPr.Add(new XElement(DmlNames.Dml + "spAutoFit"));
            break;
            case TextAutofit.None:
            default:
                if (withDefaults || format.Specified.HasFlag(TextFrameParts.Autofit))
                    bodyPr.Add(new XElement(DmlNames.Dml + "noAutofit"));
            break;
        }

        return bodyPr;
    }

    // ── Paragraph ─────────────────────────────────────────────────────────────

    private static XElement WriteParagraph(Paragraph para, bool inPlaceholder, IReadOnlySet<string>? written) =>
        new(
            DmlNames.Paragraph,
            ParagraphProperties(para, inPlaceholder, written),
            para.Runs.Select(run => WriteRunElement(run, written)),
            EndParagraphProperties(para, written)
        );

    private static XElement WriteParagraphProperties(Paragraph para, bool withDefaults)
    {
        var pPr = new XElement(DmlNames.ParagraphProperties);

        if (para.Alignment.HasValue)
            pPr.Add(new XAttribute(DmlNames.AttributeAlignment, AlignmentToString(para.Alignment.Value)));

        if (para.MarginLeft.HasValue)
            pPr.Add(new XAttribute("marL", para.MarginLeft.Value.Value));

        if (para.MarginRight.HasValue)
            pPr.Add(new XAttribute("marR", para.MarginRight.Value.Value));

        if (para.Indent.HasValue)
            pPr.Add(new XAttribute("indent", para.Indent.Value.Value));

        if (para.OutlineLevel > 0)
            pPr.Add(new XAttribute("lvl", para.OutlineLevel));

        if (para.RightToLeft)
            pPr.Add(new XAttribute("rtl", "1"));

        if (para.Spacing.HasValue)
            pPr.Add(WriteLineSpacing(para.Spacing.Value));

        if (para.SpaceBeforePoints.HasValue)
            pPr.Add(WriteSpacing(DmlNames.SpaceBefore, DmlNames.SpacingPoints, (int)(para.SpaceBeforePoints.Value * 100)));

        if (para.SpaceAfterPoints.HasValue)
            pPr.Add(WriteSpacing(DmlNames.SpaceAfter, DmlNames.SpacingPoints, (int)(para.SpaceAfterPoints.Value * 100)));

        WriteBullet(pPr, para.Bullet, withDefaults);

        return pPr;
    }

    private static void WriteBullet(XContainer pPr, BulletFormat bullet, bool withDefaults)
    {
        if (bullet.Type == BulletType.None)
        {
            if (withDefaults || bullet.IsTypeSpecified)
                pPr.Add(new XElement(DmlNames.BulletNone));
            return;
        }

        // Colour, size, and font precede the bullet itself per the pPr schema.
        if (bullet.Color.HasValue)
            pPr.Add(new XElement(DmlNames.BulletColor, ColorWriter.Write(bullet.Color.Value)));

        if (bullet.SizePercent.HasValue)
        {
            pPr.Add(
                new XElement(
                    DmlNames.BulletSizePercent,
                    new XAttribute(DmlNames.AttributeValue, (int)(bullet.SizePercent.Value * 1_000))
                )
            );
        }

        if (bullet.Font != null)
            pPr.Add(WriteTypeface(DmlNames.BulletFont, bullet.Font));

        switch (bullet.Type)
        {
            case BulletType.Character:
                if (bullet.Character != null)
                {
                    pPr.Add(
                        new XElement(
                            DmlNames.BulletChar,
                            new XAttribute("char", bullet.Character)
                        )
                    );
                }

            break;
            case BulletType.Numbered when bullet.Numbered != null:
                pPr.Add(
                    new XElement(
                        DmlNames.BulletAutoNumber,
                        new XAttribute("type", NumberedStyleToString(bullet.Numbered.Style)),
                        new XAttribute("startAt", bullet.Numbered.StartAt)
                    )
                );
            break;
            case BulletType.Picture:
            break;
            default:
                throw new ArgumentOutOfRangeException();
        }
    }

    private static XElement WriteLineSpacing(LineSpacing spacing) =>
        spacing.Mode == LineSpacingMode.Points
            ? WriteSpacing(DmlNames.LineSpacing, DmlNames.SpacingPoints, (int)(spacing.Value * 100))
            : WriteSpacing(DmlNames.LineSpacing, DmlNames.SpacingPercent, (int)(spacing.Value * 1_000));

    private static XElement WriteSpacing(XName name, XName unit, int value) =>
        new(name, new XElement(unit, new XAttribute(DmlNames.AttributeValue, value)));

    /// <summary>A font element that carries only a <c>typeface</c> attribute.</summary>
    internal static XElement WriteTypeface(XName name, string typeface) =>
        new(name, new XAttribute(DmlNames.AttributeTypeface, typeface));

    // ── Run ───────────────────────────────────────────────────────────────────

    private static XElement WriteField(Run run, IReadOnlySet<string>? written)
    {
        var fEl = new XElement(
            DmlNames.Field,
            new XAttribute("id", Guid.NewGuid().ToString("B").ToUpperInvariant()),
            new XAttribute("type", FieldTypeToString(run.Field!.Value))
        );
        fEl.Add(RunProperties(run, written));
        fEl.Add(new XElement(DmlNames.Text, run.Text));
        return fEl;
    }

    private static XElement WriteRunProperties(RunFormat format)
    {
        var rPr = new XElement(
            DmlNames.RunProperties,
            new XAttribute(DmlNames.AttributeLanguage, format.LanguageTag ?? "en-US"),
            new XAttribute(DmlNames.AttributeDirty, "0")
        );

        if (format.FontSizePoints.HasValue)
            rPr.Add(new XAttribute(DmlNames.AttributeFontSize, (int)(format.FontSizePoints.Value * 100)));

        if (format.Bold.IsSet)
            rPr.Add(new XAttribute(DmlNames.AttributeBold, format.Bold.Value!.Value ? "1" : "0"));

        if (format.Italic.IsSet)
            rPr.Add(new XAttribute(DmlNames.AttributeItalic, format.Italic.Value!.Value ? "1" : "0"));

        if (format.Underline != TextUnderlineType.None)
            rPr.Add(new XAttribute(DmlNames.AttributeUnderline, UnderlineToString(format.Underline)));

        if (format.Strikethrough != TextStrikethrough.None)
            rPr.Add(new XAttribute(DmlNames.AttributeStrike, StrikethroughToString(format.Strikethrough)));

        if (format.Capitalisation != TextCapType.None)
            rPr.Add(new XAttribute("cap", CapTypeToString(format.Capitalisation)));

        if (format.CharacterSpacingPoints.HasValue)
            rPr.Add(new XAttribute("spc", (int)(format.CharacterSpacingPoints.Value * 100)));

        if (format.BaselineShiftPercent.HasValue)
            rPr.Add(new XAttribute("baseline", (int)(format.BaselineShiftPercent.Value * 1_000)));

        // WordArt glyph outline (<a:ln>) precedes the fill per the rPr schema order.
        if (format.Outline != null)
            LineWriter.Write(rPr, format.Outline);

        // Fill (text colour)
        if (format.Fill != null)
            FillWriter.Write(rPr, format.Fill);

        // Text effects (<a:effectLst>) follow the fill, before the font elements.
        if (EffectWriter.Write(format.Effects) is { } runEffects)
            rPr.Add(runEffects);

        if (format.LatinFont != null)
            rPr.Add(WriteTypeface(DmlNames.LatinFont, format.LatinFont));

        if (format.EastAsianFont != null)
            rPr.Add(WriteTypeface(DmlNames.EastAsianFont, format.EastAsianFont));

        if (format.ComplexScriptFont != null)
            rPr.Add(WriteTypeface(DmlNames.ComplexScriptFont, format.ComplexScriptFont));

        // Click hyperlink (<a:hlinkClick>) follows the font elements per the rPr schema order.
        // The relationship id is assigned by PresentationWriter before this runs.
        // ReSharper disable once InvertIf
        if (format.Hyperlink is { } link)
        {
            var hlink = new XElement(
                DmlNames.HyperlinkClick,
                new XAttribute(PmlNames.Relationships + "id", link.RelationshipId)
            );
            if (!string.IsNullOrEmpty(link.Tooltip))
                hlink.Add(new XAttribute("tooltip", link.Tooltip));
            rPr.Add(hlink);
        }

        return rPr;
    }

    // ── Enum → string ─────────────────────────────────────────────────────────

    private static string AnchorToString(TextAnchor anchor) => anchor switch
    {
        TextAnchor.Middle => "ctr",
        TextAnchor.Bottom => "b",
        _ => "t"
    };

    private static string DirectionToString(TextDirection direction) => direction switch
    {
        TextDirection.Vertical90 => TransitionStrings.DirVert,
        TextDirection.Vertical270 => TransitionStrings.DirVert270,
        TextDirection.Stacked => TransitionStrings.DirMongolianVert,
        _ => TransitionStrings.DirHorz
    };

    private static string AlignmentToString(TextAlignment alignment) => alignment switch
    {
        TextAlignment.Center => "ctr",
        TextAlignment.Right => "r",
        TextAlignment.Justify => "just",
        TextAlignment.JustifyLow => "justLow",
        TextAlignment.Distributed => "dist",
        TextAlignment.ThaiDistributed => "thaiDist",
        _ => "l"
    };

    private static string UnderlineToString(TextUnderlineType underline) => underline switch
    {
        TextUnderlineType.Single => "sng",
        TextUnderlineType.Double => "dbl",
        TextUnderlineType.Heavy => "heavy",
        TextUnderlineType.Dotted => "dotted",
        TextUnderlineType.DottedHeavy => "dottedHeavy",
        TextUnderlineType.Dash => "dash",
        TextUnderlineType.DashHeavy => "dashHeavy",
        TextUnderlineType.DashLong => "dashLong",
        TextUnderlineType.DashLongHeavy => "dashLongHeavy",
        TextUnderlineType.DotDash => "dotDash",
        TextUnderlineType.DotDashHeavy => "dotDashHeavy",
        TextUnderlineType.DotDotDash => "dotDotDash",
        TextUnderlineType.DotDotDashHeavy => "dotDotDashHeavy",
        TextUnderlineType.Wavy => "wavy",
        TextUnderlineType.WavyHeavy => "wavyHeavy",
        TextUnderlineType.WavyDouble => "wavyDbl",
        TextUnderlineType.Words => "words",
        _ => "none"
    };

    private static string StrikethroughToString(TextStrikethrough strike) => strike switch
    {
        TextStrikethrough.Single => "sngStrike",
        TextStrikethrough.Double => "dblStrike",
        _ => "noStrike"
    };

    private static string CapTypeToString(TextCapType cap) => cap switch
    {
        TextCapType.SmallCaps => "small",
        TextCapType.AllCaps => "all",
        _ => "none"
    };

    private static string NumberedStyleToString(NumberedBulletStyle style) => style switch
    {
        NumberedBulletStyle.ArabicPeriod => "arabicPeriod",
        NumberedBulletStyle.ArabicParenthesis => "arabicParenR",
        NumberedBulletStyle.RomanUpperCase => "romanUcPeriod",
        NumberedBulletStyle.RomanLowerCase => "romanLcPeriod",
        NumberedBulletStyle.LetterUpperCasePeriod => "alphaUcPeriod",
        NumberedBulletStyle.LetterLowerCasePeriod => "alphaLcPeriod",
        NumberedBulletStyle.LetterUpperCase => "alphaUcParenR",
        NumberedBulletStyle.LetterLowerCase => "alphaLcParenR",
        _ => "arabicPeriod"
    };

    private static string FieldTypeToString(FieldType fieldType) => fieldType switch
    {
        FieldType.SlideNumber => "slidenum",
        FieldType.Date => "datetime1",
        FieldType.Time => "datetime",
        // ReSharper disable once RedundantSwitchExpressionArms
        FieldType.TotalSlides => "slidenum",
        _ => "slidenum"
    };
}
