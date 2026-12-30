using System.Xml.Linq;
using Unchained.Ooxml.Text;
using Unchained.Ooxml.Xml;
using Unchained.Pptx.Core.Xml;
using Unchained.Pptx.Parsing;

namespace Unchained.Pptx.Writing;

/// <summary>
///     Keeps the XML a loaded text body came from, changing only what was edited through the model,
///     so that absent properties stay inherited and unmodelled ones survive.
/// </summary>
internal static partial class TextWriter
{
    // Child order of each element per the schema. The names of one slot are alternatives.
    private static readonly string[][] BodySlots =
    [
        ["prstTxWarp"], ["noAutofit", "normAutofit", "spAutoFit"], ["scene3d"], ["sp3d", "flatTx"], ["extLst"]
    ];

    private static readonly string[][] ParagraphSlots =
    [
        ["lnSpc"], ["spcBef"], ["spcAft"], ["buClrTx", "buClr"], ["buSzTx", "buSzPct", "buSzPts"], ["buFontTx", "buFont"],
        ["buNone", "buAutoNum", "buChar", "buBlip"], ["tabLst"], ["defRPr"], ["extLst"]
    ];

    private static readonly string[][] RunSlots =
    [
        ["ln"], ["noFill", "solidFill", "gradFill", "blipFill", "pattFill", "grpFill"], ["effectLst", "effectDag"], ["highlight"],
        ["uLnTx", "uLn"], ["uFillTx", "uFill"], ["latin"], ["ea"], ["cs"], ["sym"], ["hlinkClick"], ["hlinkMouseOver"], ["rtl"], ["extLst"]
    ];

    private static readonly XName HyperlinkMouseOver = DmlNames.HyperlinkMouseOver;

    // Earlier versions of this library wrote the body insets under the names of the paragraph margins.
    private static readonly (string Legacy, string Name)[] LegacyInsets = [("marL", "lIns"), ("marR", "rIns"), ("marT", "tIns"), ("marB", "bIns")];

    /// <summary>
    ///     A copy of <paramref name="element" /> without the descendants that refer to a relationship,
    ///     because the writer does not carry those relationships over to the saved part.
    /// </summary>
    private static XElement WithoutRelationships(XElement element, IReadOnlySet<string>? written)
    {
        var copy = new XElement(element);
        copy.Descendants()
            .Where(e => HasLostRelationship(e, written))
            // A picture bullet or picture fill is invalid without its blip.
            .Select(e => e.Parent is { } parent && parent != copy && parent.Name.LocalName is "buBlip" or "blipFill" ? parent : e)
            .Distinct()
            .ToList()
            .Remove();
        return copy;
    }

    // Ids in written still resolve in the saved part.
    internal static bool HasLostRelationship(XElement element, IReadOnlySet<string>? written) =>
        element.Attributes().Any(a => a.Name.Namespace == PmlNames.Relationships && a.Value.Length > 0 && written?.Contains(a.Value) != true);

    // loaded = what the writer makes of the loaded element, now = what it makes of the model. Where they agree the
    // model was not edited and the loaded XML stays as it is; where they differ the model wins.
    internal static XElement Merge(XElement? raw, XElement loaded, XElement now, string[][] slots, IReadOnlySet<string>? written)
    {
        var result = raw is null ? new XElement(now.Name) : WithoutRelationships(raw, written);

        foreach (var name in loaded.Attributes().Concat(now.Attributes()).Select(static a => a.Name).Distinct().ToList())
        {
            var value = (string?)now.Attribute(name);
            if ((string?)loaded.Attribute(name) != value)
                result.SetAttributeValue(name, value);
        }

        foreach (var slot in slots)
        {
            var after = InSlot(now, slot);
            if (XNode.DeepEquals(InSlot(loaded, slot), after))
                continue;

            InSlot(result, slot)?.Remove();
            if (after is not null)
                Insert(result, new XElement(after), slots);
        }

        return result;
    }

    private static XElement? InSlot(XElement parent, string[] slot) =>
        parent.Elements().FirstOrDefault(e => slot.Contains(e.Name.LocalName));

    internal static void Insert(XElement parent, XElement child, string[][] slots)
    {
        var index = SlotIndex(child, slots);
        if (parent.Elements().FirstOrDefault(e => SlotIndex(e, slots) > index) is { } next)
            next.AddBeforeSelf(child);
        else
            parent.Add(child);

        return;

        static int SlotIndex(XElement element, string[][] slots) =>
            Array.FindIndex(slots, slot => slot.Contains(element.Name.LocalName));
    }

    private static XElement? NullIfEmpty(XElement element, XElement? raw) =>
        raw is not null || element.HasElements || element.HasAttributes ? element : null;

    // ── Parts ─────────────────────────────────────────────────────────────────

    // In a placeholder, new content does not state the defaults (top anchor, no autofit, no bullet),
    // because they would override what the layout defines.
    private static XElement BodyProperties(TextFrame frame, bool inPlaceholder, IReadOnlySet<string>? written)
    {
        if (frame.Source is null && !inPlaceholder)
            return WriteBodyProperties(frame.Format, true);

        var raw = frame.Source?.Element(DmlNames.BodyProperties);
        if (raw is not null)
        {
            raw = new XElement(raw);
            foreach (var (legacy, name) in LegacyInsets)
            {
                if (raw.Attribute(legacy) is not { } old)
                    continue;

                raw.SetAttributeValue(name, old.Value);
                old.Remove();
            }
        }

        var loaded = new TextFrameFormat();
        TextParser.ParseBodyProperties(raw, loaded);
        return Merge(raw, WriteBodyProperties(loaded, false), WriteBodyProperties(frame.Format, false), BodySlots, written);
    }

    private static XElement? ParagraphProperties(Paragraph para, bool inPlaceholder, IReadOnlySet<string>? written)
    {
        if (para.Source is null && !inPlaceholder)
            return NullIfEmpty(WriteParagraphProperties(para, true), null);

        var raw = para.Source?.Element(DmlNames.ParagraphProperties);
        var loaded = new Paragraph();
        if (raw is not null)
            TextParser.ParseParagraphProperties(raw, loaded);

        return NullIfEmpty(Merge(raw, WriteParagraphProperties(loaded, false), WriteParagraphProperties(para, false), ParagraphSlots, written), raw);
    }

    private static XElement? EndParagraphProperties(Paragraph para, IReadOnlySet<string>? written)
    {
        if (para.Source is not { } source)
        {
            return new XElement(
                DmlNames.EndParagraphRunProperties,
                new XAttribute(DmlNames.AttributeLanguage, DmlNames.DefaultLanguage),
                new XAttribute(DmlNames.AttributeDirty, "0")
            );
        }

        var raw = source.Element(DmlNames.EndParagraphRunProperties);
        return raw is null ? null : WithoutRelationships(raw, written);
    }

    private static XElement? RunProperties(Run run, IReadOnlySet<string>? written)
    {
        if (run.Source is not { } source)
            return WriteRunProperties(run.Format);

        var raw = source.Element(DmlNames.RunProperties);
        var loaded = new RunFormat();
        // The parser leaves the properties of a line break out of the model.
        if (raw is not null && source.Name != DmlNames.LineBreak)
            TextParser.ParseRunProperties(raw, loaded);

        var rPr = Merge(raw, WriteRunProperties(loaded), WriteRunProperties(run.Format), RunSlots, written);
        var click = run.Format.Hyperlink;
        if (click != null && ShapeWriter.IsLostLink(click.RelationshipId, click.Url, click.TargetSlideNumber, written))
            click = null;
        Relink(rPr, raw, DmlNames.HyperlinkClick, click, written);

        // A hover link whose target was never resolved would be left with a stale relationship id.
        var hover = run.Format.HoverHyperlink;
        if (hover is { RelationshipId.Length: > 0, TargetSlideNumber: null } && string.IsNullOrEmpty(hover.Url) && written?.Contains(hover.RelationshipId) != true)
            hover = null;
        Relink(rPr, raw, HyperlinkMouseOver, hover, written);

        return NullIfEmpty(rPr, raw);
    }

    // Rebuilds a hyperlink element with the relationship id assigned for this save, keeping its other attributes.
    private static void Relink(XElement rPr, XElement? raw, XName name, RunHyperlink? link, IReadOnlySet<string>? written = null)
    {
        rPr.Element(name)?.Remove();
        if (link is null)
            return;

        var loaded = raw?.Element(name);
        var element = loaded is null ? new XElement(name) : new XElement(loaded);
        element.Elements(DmlNames.Sound).Where(sound => HasLostRelationship(sound, written)).Remove();
        element.SetAttributeValue(PmlNames.RelationshipId, link.RelationshipId);
        element.SetAttributeValue(DmlNames.AttributeTooltip, string.IsNullOrEmpty(link.Tooltip) ? null : link.Tooltip);

        // A loaded link may have been retargeted between a slide jump and a URL.
        var action = (string?)element.Attribute(DmlNames.AttributeAction);
        if (!string.IsNullOrEmpty(link.Url))
        {
            if (action?.StartsWith(DmlNames.SlideJumpAction, StringComparison.Ordinal) == true
                || action?.StartsWith("ppaction://hlinkshowjump", StringComparison.Ordinal) == true)
                element.SetAttributeValue(DmlNames.AttributeAction, null);
        }
        else if (link.TargetSlideNumber.HasValue) // PowerPoint follows a link to a slide only with this action
            element.SetAttributeValue(DmlNames.AttributeAction, DmlNames.SlideJumpAction);

        Insert(rPr, element, RunSlots);
    }

    // ── Runs, fields, and line breaks ─────────────────────────────────────────

    private static XElement WriteRunElement(Run run, IReadOnlySet<string>? written)
    {
        var field = run.Source?.Name == DmlNames.Field ? run.Source : null;
        // A field type the model cannot name (datetime4, ...) stays a field until its text is edited.
        var keepsField = field is not null
                         && run.Field == TextParser.ParseFieldType((string?)field.Attribute(PmlNames.AttributeType))
                         && (run.Field.HasValue || run.Text == (field.Element(DmlNames.Text)?.Value ?? string.Empty));

        if (keepsField)
        {
            var pPr = field!.Element(DmlNames.ParagraphProperties);
            return new XElement(
                DmlNames.Field,
                field.Attributes(),
                RunProperties(run, written),
                pPr is null ? null : WithoutRelationships(pPr, written),
                new XElement(DmlNames.Text, run.Text)
            );
        }

        if (run.Field.HasValue)
            return WriteField(run, written);

        if (run.Text != "\n")
            return new XElement(DmlNames.Run, RunProperties(run, written), new XElement(DmlNames.Text, run.Text));

        return new XElement(DmlNames.LineBreak, run.Source is null ? null : RunProperties(run, written));
    }
}
