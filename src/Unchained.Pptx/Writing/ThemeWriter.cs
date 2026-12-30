using System.Xml.Linq;
using Unchained.Ooxml;
using Unchained.Ooxml.Drawing;
using Unchained.Ooxml.Xml;
using Unchained.Pptx.Core.Xml;
using Unchained.Pptx.Parsing;
using Unchained.Pptx.Themes;

namespace Unchained.Pptx.Writing;

/// <summary>
///     Serializes a <see cref="PptxTheme" /> to a DrawingML <c>&lt;a:theme&gt;</c> root element.
/// </summary>
internal static class ThemeWriter
{
    private static readonly (XName Name, ThemeColorSlot Slot)[] Slots =
    [
        (DmlNames.Dark1, ThemeColorSlot.Dark1), (DmlNames.Light1, ThemeColorSlot.Light1),
        (DmlNames.Dark2, ThemeColorSlot.Dark2), (DmlNames.Light2, ThemeColorSlot.Light2),
        (DmlNames.Accent1, ThemeColorSlot.Accent1), (DmlNames.Accent2, ThemeColorSlot.Accent2),
        (DmlNames.Accent3, ThemeColorSlot.Accent3), (DmlNames.Accent4, ThemeColorSlot.Accent4),
        (DmlNames.Accent5, ThemeColorSlot.Accent5), (DmlNames.Accent6, ThemeColorSlot.Accent6),
        (DmlNames.Hyperlink, ThemeColorSlot.Hyperlink), (DmlNames.FollowedHyperlink, ThemeColorSlot.FollowedHyperlink)
    ];

    /// <summary>Returns an <c>&lt;a:theme&gt;</c> element for the given theme.</summary>
    public static XElement Write(PptxTheme theme, IReadOnlySet<string> relationshipIds)
    {
        var dml = DmlNames.Dml;
        var themeEl = LoadedFill.Detach(theme.RawElement, relationshipIds)
                      ?? new XElement(
                          DmlNames.Theme,
                          new XAttribute(XNamespace.Xmlns + "a", dml.NamespaceName),
                          new XElement(DmlNames.ThemeElements),
                          new XElement(dml + "objectDefaults"),
                          new XElement(dml + "extraClrSchemeLst")
                      );
        if (theme.Name != ((string?)themeEl.Attribute(PmlNames.AttributeName) ?? string.Empty) || theme.RawElement == null)
            themeEl.SetAttributeValue(PmlNames.AttributeName, theme.Name);

        // The three schemes are required, in this order; the rest of the loaded XML stays.
        var elements = themeEl.Element(DmlNames.ThemeElements)!;
        XElement[] schemes =
        [
            WriteColorScheme(theme.Colors, elements.Element(DmlNames.ColorScheme)),
            WriteFontScheme(theme.Fonts, elements.Element(DmlNames.FontScheme)),
            elements.Element(DmlNames.FormatScheme) ?? WriteFormatScheme()
        ];
        foreach (var scheme in schemes)
            elements.Element(scheme.Name)?.Remove();
        elements.AddFirst(schemes);

        return themeEl;
    }

    private static XElement WriteColorScheme(ColorScheme colors, XElement? raw)
    {
        var loaded = raw == null ? null : ThemeParser.ParseColorScheme(raw);
        var scheme = new XElement(DmlNames.ColorScheme, raw?.Attributes() ?? [new XAttribute(PmlNames.AttributeName, "Custom")]);
        foreach (var (name, slot) in Slots)
        {
            var color = ColorWriter.Write(colors[slot]);
            var source = raw?.Element(name);
            scheme.Add(source != null && XNode.DeepEquals(color, ColorWriter.Write(loaded![slot])) ? source : new XElement(name, color));
        }

        scheme.Add(raw?.Element(DmlNames.Extended));
        return scheme;
    }

    private static XElement WriteFontScheme(FontScheme fonts, XElement? raw)
    {
        if (raw != null)
            return UpdateFontScheme(fonts, raw);

        var scheme = new XElement(
            DmlNames.FontScheme,
            new XAttribute(PmlNames.AttributeName, fonts.Name.Length > 0 ? fonts.Name : "Office")
        );

        scheme.Add(WriteFontSet(DmlNames.MajorFont, fonts.MajorFont));
        scheme.Add(WriteFontSet(DmlNames.MinorFont, fonts.MinorFont));

        return scheme;
    }

    // A changed font replaces its element, because the panose and charset describe the old one.
    private static XElement UpdateFontScheme(FontScheme fonts, XElement raw)
    {
        var loaded = ThemeParser.ParseFontScheme(raw);
        var scheme = new XElement(raw);
        if (fonts.Name != loaded.Name)
            scheme.SetAttributeValue(PmlNames.AttributeName, fonts.Name);

        UpdateFontSet(DmlNames.MajorFont, fonts.MajorFont, loaded.MajorFont);
        UpdateFontSet(DmlNames.MinorFont, fonts.MinorFont, loaded.MinorFont);
        return scheme;

        void UpdateFontSet(XName name, ThemeFontSet fontSet, ThemeFontSet loadedSet)
        {
            var after = WriteFontSet(name, fontSet);
            var before = WriteFontSet(name, loadedSet);
            var set = scheme.Element(name);
            if (set == null)
                return;

            foreach (var font in (ReadOnlySpan<XName>)[DmlNames.LatinFont, DmlNames.EastAsianFont, DmlNames.ComplexScriptFont])
            {
                if (!XNode.DeepEquals(after.Element(font), before.Element(font)))
                    set.Element(font)?.ReplaceWith(after.Element(font));
            }

            var script = DmlNames.SupplementalFont;
            if (after.Elements(script).SequenceEqual(before.Elements(script), XNode.EqualityComparer))
                return;

            set.Elements(script).Remove();
            set.Element(DmlNames.ComplexScriptFont)?.AddAfterSelf(after.Elements(script));
        }
    }

    private static XElement WriteFontSet(XName elementName, ThemeFontSet fontSet)
    {
        var el = new XElement(elementName);

        el.Add(TextWriter.WriteTypeface(DmlNames.LatinFont, fontSet.LatinFont.Length > 0 ? fontSet.LatinFont : "Calibri"));
        el.Add(TextWriter.WriteTypeface(DmlNames.EastAsianFont, fontSet.EastAsianFont));
        el.Add(TextWriter.WriteTypeface(DmlNames.ComplexScriptFont, fontSet.ComplexScriptFont));

        foreach (var (script, typeface) in fontSet.ScriptFonts)
        {
            el.Add(
                new XElement(
                    DmlNames.SupplementalFont,
                    new XAttribute("script", script),
                    new XAttribute(DmlNames.AttributeTypeface, typeface)
                )
            );
        }

        return el;
    }

    private static XElement WriteFormatScheme()
    {
        var dml = DmlNames.Dml;
        var scheme = new XElement(
            DmlNames.FormatScheme,
            new XAttribute(PmlNames.AttributeName, "Office")
        );

        // Minimal fill, line, and effect style lists required by OOXML
        scheme.Add(WriteFillStyleList(dml + "fillStyleLst"));

        var lnStyleLst = new XElement(dml + "lnStyleLst");
        foreach (var width in (ReadOnlySpan<int>)[6350, (int)Emu.EmusPerPoint, 19050])
            lnStyleLst.Add(new XElement(DmlNames.Line, new XAttribute(DmlNames.AttributeLineWidth, width), WritePlaceholderFill()));
        scheme.Add(lnStyleLst);

        var effectStyleLst = new XElement(dml + "effectStyleLst");
        effectStyleLst.Add(new XElement(DmlNames.EffectStyle, new XElement(DmlNames.EffectList)));
        effectStyleLst.Add(new XElement(DmlNames.EffectStyle, new XElement(DmlNames.EffectList)));
        effectStyleLst.Add(new XElement(DmlNames.EffectStyle, new XElement(DmlNames.EffectList)));
        scheme.Add(effectStyleLst);

        scheme.Add(WriteFillStyleList(dml + "bgFillStyleLst"));

        return scheme;
    }

    // The fill and background-fill style lists have the same content.
    private static XElement WriteFillStyleList(XName name) =>
        new(name, WritePlaceholderFill(), WritePlaceholderFill(), WritePlaceholderFill());

    // The colour of the shape that uses the style.
    private static XElement WritePlaceholderFill() =>
        new(
            DmlNames.SolidFill,
            new XElement(DmlNames.SchemeColor, new XAttribute(DmlNames.AttributeValue, DmlNames.SchemeColorPhClr))
        );
}
