using System.Xml.Linq;
using Unchained.Ooxml;
using Unchained.Ooxml.Drawing;
using Unchained.Ooxml.Xml;
using Unchained.Pptx.Parsing;
using Unchained.Pptx.Themes;

namespace Unchained.Pptx.Writing;

/// <summary>
///     Serializes a <see cref="PptxTheme" /> to a DrawingML <c>&lt;a:theme&gt;</c> root element.
/// </summary>
internal static class ThemeWriter
{
    /// <summary>Returns an <c>&lt;a:theme&gt;</c> element for the given theme.</summary>
    public static XElement Write(PptxTheme theme, IReadOnlySet<string> relationshipIds)
    {
        var dml = DmlNames.Dml;

        var themeEl = new XElement(
            DmlNames.Theme,
            new XAttribute(XNamespace.Xmlns + "a", dml.NamespaceName),
            new XAttribute("name", theme.Name)
        );

        var elements = new XElement(DmlNames.ThemeElements);

        elements.Add(WriteColorScheme(theme.Colors));
        elements.Add(WriteFontScheme(theme.Fonts, theme.FontSchemeElement));
        elements.Add(LoadedFill.Detach(theme.FormatScheme, relationshipIds) ?? WriteFormatScheme());

        themeEl.Add(elements);
        themeEl.Add(new XElement(dml + "objectDefaults"));
        themeEl.Add(new XElement(dml + "extraClrSchemeLst"));

        return themeEl;
    }

    private static XElement WriteColorScheme(ColorScheme colors)
    {
        var scheme = new XElement(
            DmlNames.ColorScheme,
            new XAttribute("name", "Custom")
        );

        scheme.Add(WrapSlot(DmlNames.Dark1, colors.Dark1));
        scheme.Add(WrapSlot(DmlNames.Light1, colors.Light1));
        scheme.Add(WrapSlot(DmlNames.Dark2, colors.Dark2));
        scheme.Add(WrapSlot(DmlNames.Light2, colors.Light2));
        scheme.Add(WrapSlot(DmlNames.Accent1, colors.Accent1));
        scheme.Add(WrapSlot(DmlNames.Accent2, colors.Accent2));
        scheme.Add(WrapSlot(DmlNames.Accent3, colors.Accent3));
        scheme.Add(WrapSlot(DmlNames.Accent4, colors.Accent4));
        scheme.Add(WrapSlot(DmlNames.Accent5, colors.Accent5));
        scheme.Add(WrapSlot(DmlNames.Accent6, colors.Accent6));
        scheme.Add(WrapSlot(DmlNames.Hyperlink, colors.HyperlinkColor));
        scheme.Add(WrapSlot(DmlNames.FollowedHyperlink, colors.FollowedHyperlinkColor));

        return scheme;

        static XElement WrapSlot(XName name, ColorSpec color)
        {
            var el = new XElement(name);
            el.Add(ColorWriter.Write(color));
            return el;
        }
    }

    private static XElement WriteFontScheme(FontScheme fonts, XElement? raw)
    {
        if (raw != null)
            return UpdateFontScheme(fonts, raw);

        var scheme = new XElement(
            DmlNames.FontScheme,
            new XAttribute("name", fonts.Name.Length > 0 ? fonts.Name : "Office")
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
            scheme.SetAttributeValue("name", fonts.Name);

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

            var script = DmlNames.Dml + "font";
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
                    DmlNames.Dml + "font",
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
            new XAttribute("name", "Office")
        );

        // Minimal fill, line, and effect style lists required by OOXML
        scheme.Add(WriteFillStyleList(dml + "fillStyleLst"));

        var lnStyleLst = new XElement(dml + "lnStyleLst");
        foreach (var width in (ReadOnlySpan<int>)[6350, (int)Emu.EmusPerPoint, 19050])
            lnStyleLst.Add(new XElement(DmlNames.Line, new XAttribute(DmlNames.AttributeLineWidth, width), WritePlaceholderFill()));
        scheme.Add(lnStyleLst);

        var effectStyleLst = new XElement(dml + "effectStyleLst");
        effectStyleLst.Add(new XElement(dml + "effectStyle", new XElement(dml + "effectLst")));
        effectStyleLst.Add(new XElement(dml + "effectStyle", new XElement(dml + "effectLst")));
        effectStyleLst.Add(new XElement(dml + "effectStyle", new XElement(dml + "effectLst")));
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
