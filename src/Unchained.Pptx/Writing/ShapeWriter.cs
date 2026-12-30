using System.Xml.Linq;
using Unchained.Ooxml.Drawing;
using Unchained.Ooxml.Media;
using Unchained.Ooxml.Xml;
using Unchained.Pptx.Core.Xml;
using Unchained.Pptx.Models.Shapes;
using Unchained.Pptx.Parsing;
using Unchained.Pptx.Shapes;

namespace Unchained.Pptx.Writing;

/// <summary>
///     Serializes <see cref="Shape" /> objects to PresentationML XML elements.
/// </summary>
internal static partial class ShapeWriter
{
    /// <summary>
    ///     Returns the PresentationML element(s) for <paramref name="shape" />.
    ///     Unknown types return <see langword="null" /> and are skipped by the caller.
    ///     Relationship ids in <paramref name="written" /> still resolve in the saved part and stay in loaded XML.
    ///     On slides that holds only for content the model does not know, whose ids are in <paramref name="kept" />.
    /// </summary>
    public static XElement? Write(Shape shape, IReadOnlySet<string>? written = null, IReadOnlySet<string>? kept = null) => shape switch
    {
        // An unknown graphic frame, e.g. an OLE object.
        AutoShape { RawElement: { } raw } frame when raw.Name == PmlNames.GraphicFrame =>
            WriteLoadedFrame(frame, LoadedFill.Detach(raw, kept ?? written), written),
        AutoShape auto => WriteAutoShape(auto, written),
        PictureShape pic => WritePicture(pic, written),
        TableShape table => WriteTable(table, written),
        ConnectorShape connector => WriteConnector(connector, written),
        GroupShape group => WriteGroup(group, written, kept ?? written),
        ChartShape chart => WriteChart(chart, written),
        SmartArtShape { RawElement: { } raw } smartArt => WriteLoadedFrame(smartArt, raw, written),
        _ => shape.RawElement // preserve unknown shape types verbatim
    };

    // ── AutoShape / TextBox ───────────────────────────────────────────────────

    private static XElement WriteAutoShape(AutoShape shape, IReadOnlySet<string>? written)
    {
        var loaded = Loaded(shape, PmlNames.Shape);
        var spEl = new XElement(PmlNames.Shape, loaded?.Attributes());

        // Non-visual properties
        var nvSpPr = new XElement(PmlNames.NonVisualShapeProperties);
        nvSpPr.Add(WriteCommonNonVisualProperties(shape, written));
        var cNvSpPr = LoadedFill.Detach(loaded?.Element(PmlNames.NonVisualShapeProperties)?.Element(PmlNames.Pml + "cNvSpPr"), written)
                      ?? new XElement(PmlNames.Pml + "cNvSpPr");
        cNvSpPr.SetAttributeValue("txBox", shape.IsTextBox ? "1" : null);
        nvSpPr.Add(cNvSpPr);
        nvSpPr.Add(PlaceholderWriter.WriteApplicationProperties(shape, written));
        spEl.Add(nvSpPr);

        // Shape properties
        spEl.Add(WriteShapeProperties(shape, loaded?.Element(PmlNames.ShapeProperties), PmlNames.ShapeProperties, written));
        spEl.Add(LoadedFill.Detach(loaded?.Element(PmlNames.Pml + "style"), written));

        // Text body
        spEl.Add(TextWriter.WriteAsShape(shape.TextFrame, shape.IsPlaceholder, written));
        spEl.Add(LoadedFill.Detach(loaded?.Element(PmlNames.Pml + "extLst"), written));

        return spEl;
    }

    // ── Picture ───────────────────────────────────────────────────────────────

    private static XElement WritePicture(PictureShape shape, IReadOnlySet<string>? written)
    {
        var loaded = Loaded(shape, PmlNames.Picture);
        var picEl = new XElement(PmlNames.Picture, loaded?.Attributes());

        var nvPicPr = new XElement(PmlNames.NonVisualPictureProperties);
        nvPicPr.Add(WriteCommonNonVisualProperties(shape, written));
        nvPicPr.Add(
            LoadedFill.Detach(loaded?.Element(PmlNames.NonVisualPictureProperties)?.Element(PmlNames.Pml + "cNvPicPr"), written)
            ?? new XElement(
                PmlNames.Pml + "cNvPicPr",
                new XElement(
                    DmlNames.Dml + "picLocks",
                    new XAttribute("noChangeAspect", "1")
                )
            )
        );
        nvPicPr.Add(PlaceholderWriter.WriteApplicationProperties(shape, written));
        picEl.Add(nvPicPr);

        // Blip fill: crop, tiling and image adjustments live only in the loaded XML.
        var blipFill = LoadedFill.Detach(loaded?.Element(PmlNames.BlipFill), written)
                       ?? new XElement(PmlNames.BlipFill, new XElement(DmlNames.Stretch, new XElement(DmlNames.FillRect)));
        SetEmbed(blipFill, shape.Image);
        picEl.Add(blipFill);

        picEl.Add(WriteShapeProperties(shape, loaded?.Element(PmlNames.ShapeProperties), PmlNames.ShapeProperties, written));
        picEl.Add(LoadedFill.Detach(loaded?.Element(PmlNames.Pml + "style"), written));
        picEl.Add(LoadedFill.Detach(loaded?.Element(PmlNames.Pml + "extLst"), written));

        return picEl;
    }

    // ── Connector ─────────────────────────────────────────────────────────────

    private static XElement WriteConnector(ConnectorShape shape, IReadOnlySet<string>? written)
    {
        var loaded = Loaded(shape, PmlNames.Connector);
        var cxnEl = new XElement(PmlNames.Connector, loaded?.Attributes());

        var nvCxnSpPr = new XElement(PmlNames.NonVisualConnectorProperties);
        nvCxnSpPr.Add(WriteCommonNonVisualProperties(shape, written));
        nvCxnSpPr.Add(
            LoadedFill.Detach(loaded?.Element(PmlNames.NonVisualConnectorProperties)?.Element(PmlNames.Pml + "cNvCxnSpPr"), written)
            ?? new XElement(PmlNames.Pml + "cNvCxnSpPr")
        );
        nvCxnSpPr.Add(PlaceholderWriter.WriteApplicationProperties(shape, written));
        cxnEl.Add(nvCxnSpPr);

        if (loaded != null)
        {
            cxnEl.Add(WriteShapeProperties(shape, loaded.Element(PmlNames.ShapeProperties), PmlNames.ShapeProperties, written));
            cxnEl.Add(LoadedFill.Detach(loaded.Element(PmlNames.Pml + "style"), written));
            cxnEl.Add(LoadedFill.Detach(loaded.Element(PmlNames.Pml + "extLst"), written));
            return cxnEl;
        }

        var spPr = new XElement(PmlNames.ShapeProperties);
        spPr.Add(CreateTransform(shape));

        spPr.Add(CreateGeometry(shape));

        LineWriter.Write(spPr, shape.Line);
        cxnEl.Add(spPr);

        return cxnEl;
    }

    // ── Group ─────────────────────────────────────────────────────────────────

    private static XElement WriteGroup(GroupShape shape, IReadOnlySet<string>? written, IReadOnlySet<string>? kept)
    {
        var loaded = Loaded(shape, PmlNames.GroupShape);
        var grpEl = new XElement(PmlNames.GroupShape, loaded?.Attributes());

        var nvGrpSpPr = new XElement(PmlNames.NonVisualGroupShapeProperties);
        nvGrpSpPr.Add(WriteCommonNonVisualProperties(shape, written));
        nvGrpSpPr.Add(
            LoadedFill.Detach(loaded?.Element(PmlNames.NonVisualGroupShapeProperties)?.Element(PmlNames.Pml + "cNvGrpSpPr"), written)
            ?? new XElement(PmlNames.Pml + "cNvGrpSpPr")
        );
        nvGrpSpPr.Add(PlaceholderWriter.WriteApplicationProperties(shape, written));
        grpEl.Add(nvGrpSpPr);

        grpEl.Add(WriteShapeProperties(shape, loaded?.Element(PmlNames.GroupShapeProperties), PmlNames.GroupShapeProperties, written));

        grpEl.Add(SlideWriter.WriteChildren(loaded, shape.Children, child => Write(child, written, kept), kept));
        grpEl.Add(LoadedFill.Detach(loaded?.Element(PmlNames.Pml + "extLst"), written));

        return grpEl;
    }

    // ── Chart ─────────────────────────────────────────────────────────────────

    private static XElement WriteChart(ChartShape shape, IReadOnlySet<string>? written)
    {
        // The loaded frame already contains the correct c:chart r:id="..." reference.
        if (shape.RawElement != null)
            return WriteLoadedFrame(shape, shape.RawElement, written);

        // New charts: generate the p:graphicFrame that references the chart part by relationship ID.
        return WriteGraphicFrame(
            shape,
            DmlNames.GraphicDataChartUri,
            new XElement(
                DmlNames.Chart + "chart",
                new XAttribute(PmlNames.RelationshipId, shape.RelationshipId)
            ),
            written
        );
    }

    // A loaded chart, SmartArt or unknown frame. Its content refers to parts that PresentationWriter writes under
    // the loaded relationship ids, so only the shape's own properties and its position are taken from the model.
    private static XElement WriteLoadedFrame(Shape shape, XElement raw, IReadOnlySet<string>? written)
    {
        var frame = new XElement(raw);
        frame.Element(PmlNames.NonVisualGraphicFrameProperties)
            ?.Element(PmlNames.CommonNonVisualProperties)
            ?.ReplaceWith(WriteCommonNonVisualProperties(shape, written));

        if (frame.Element(PmlNames.Pml + "xfrm") is { } xfrm)
        {
            xfrm.Elements().Where(static e => e.Name == DmlNames.Offset || e.Name == DmlNames.Extents).Remove();
            WriteXfrmOffsetExtents(xfrm, shape);
        }

        return frame;
    }

    // ── Shared helpers ─────────────────────────────────────────────────────────

    // The p:graphicFrame wrapper shared by tables and charts.
    private static XElement WriteGraphicFrame(Shape shape, string graphicDataUri, XElement content, IReadOnlySet<string>? written)
    {
        var frameEl = new XElement(PmlNames.GraphicFrame);

        var nvGraphicFramePr = new XElement(PmlNames.NonVisualGraphicFrameProperties);
        nvGraphicFramePr.Add(WriteCommonNonVisualProperties(shape, written));
        nvGraphicFramePr.Add(
            new XElement(
                PmlNames.Pml + "cNvGraphicFramePr",
                new XElement(
                    DmlNames.Dml + "graphicFrameLocks",
                    new XAttribute("noGrp", "1")
                )
            )
        );
        nvGraphicFramePr.Add(PlaceholderWriter.WriteApplicationProperties(shape, written));
        frameEl.Add(nvGraphicFramePr);

        // Frame transform (p:xfrm, not a:xfrm)
        var xfrm = new XElement(PmlNames.Pml + "xfrm");
        WriteXfrmOffsetExtents(xfrm, shape);
        frameEl.Add(xfrm);

        // Graphic data
        var graphic = new XElement(DmlNames.Graphic);
        var graphicData = new XElement(
            DmlNames.GraphicData,
            new XAttribute(DmlNames.AttributeUri, graphicDataUri)
        );
        graphicData.Add(content);
        graphic.Add(graphicData);
        frameEl.Add(graphic);

        return frameEl;
    }

    // Starts from the loaded p:cNvPr, so that hover links, extensions and unknown attributes survive.
    private static XElement WriteCommonNonVisualProperties(Shape shape, IReadOnlySet<string>? written)
    {
        var source = shape.RawElement?.Elements()
            .Select(static e => e.Element(PmlNames.CommonNonVisualProperties))
            .FirstOrDefault(static e => e != null);
        var raw = LoadedFill.Detach(source, written);

        var cNvPr = new XElement(PmlNames.CommonNonVisualProperties, raw?.Attributes());
        cNvPr.SetAttributeValue(PmlNames.AttributeId, shape.ShapeId);
        cNvPr.SetAttributeValue(PmlNames.AttributeName, shape.Name);
        cNvPr.SetAttributeValue("title", string.IsNullOrEmpty(shape.AltTextTitle) ? null : shape.AltTextTitle);
        cNvPr.SetAttributeValue(DmlNames.AttributeDescription, string.IsNullOrEmpty(shape.AltText) ? null : shape.AltText);
        cNvPr.SetAttributeValue("hidden", shape.IsHidden ? "1" : null);

        // Schema order: hlinkClick, hlinkHover, extLst.
        // Click hyperlink (<a:hlinkClick>) — relationship id assigned by PresentationWriter.
        if (shape.ClickAction is { } action && !IsLostLink(action.RelationshipId, action.Url, action.TargetSlideNumber, written))
            cNvPr.Add(WriteClickAction(action, source?.Element(DmlNames.HyperlinkClick), raw?.Element(DmlNames.HyperlinkClick)));

        cNvPr.Add(raw?.Element(DmlNames.Dml + "hlinkHover"));
        cNvPr.Add(WriteNonVisualExtensions(shape, raw?.Element(DmlNames.Dml + "extLst")));

        return cNvPr;
    }

    // IsDecorative: written as a16:decorative extension element.
    private static XElement? WriteNonVisualExtensions(Shape shape, XElement? raw)
    {
        if (shape.IsDecorative == ShapeParser.IsDecorative(raw))
            return raw;

        const string uri = "{FF2B5EF4-FFF2-40B4-BE49-F238E27FC236}";
        var extLst = new XElement(
            DmlNames.Dml + "extLst",
            raw?.Elements().Where(static ext =>
                (string?)ext.Attribute("uri") != uri && ext.Elements().All(static e => e.Name.LocalName != "decorative")
            )
        );

        if (shape.IsDecorative)
        {
            var a16 = XNamespace.Get("http://schemas.microsoft.com/office/drawing/2014/main");
            extLst.Add(
                new XElement(
                    DmlNames.Dml + "ext",
                    new XAttribute("uri", uri),
                    new XElement(
                        a16 + "decorative",
                        new XAttribute(DmlNames.AttributeValue, "1")
                    )
                )
            );
        }

        return extLst.HasElements ? extLst : null;
    }

    /// <summary>
    ///     The <c>a:hlinkClick</c> for <paramref name="action" />. It starts from <paramref name="raw" />, a copy of the
    ///     loaded <paramref name="source" />, while the target is still of the same kind.
    /// </summary>
    internal static XElement WriteClickAction(HyperlinkAction action, XElement? source, XElement? raw)
    {
        if (source == null || raw == null || !FitsTarget(source, action))
            return WriteHyperlink(DmlNames.HyperlinkClick, action);

        raw.SetAttributeValue(PmlNames.Relationships + "id", action.RelationshipId);
        raw.SetAttributeValue("tooltip", string.IsNullOrEmpty(action.Tooltip) ? null : action.Tooltip);
        return raw;
    }

    /// <summary>
    ///     True for a loaded, never resolved link of a master or layout whose target is not saved, e.g. a removed slide.
    /// </summary>
    internal static bool IsLostLink(string relationshipId, string? url, int? slideNumber, IReadOnlySet<string>? written) =>
        written != null && relationshipId.Length > 0 && string.IsNullOrEmpty(url) && slideNumber == null && !written.Contains(relationshipId);

    // The loaded "action" attribute (next slide, slide jump, macro...) only fits the same kind of target.
    private static bool FitsTarget(XElement source, HyperlinkAction action) =>
        (string?)source.Attribute("action") switch
        {
            null => !action.TargetSlideNumber.HasValue || !string.IsNullOrEmpty(action.Url),
            // A link of a master or layout is not resolved, so it has its target only after an edit.
            _ when action.TargetSlideNumber == null
                   && string.IsNullOrEmpty(action.Url)
                   && action.RelationshipId == (string?)source.Attribute(PmlNames.Relationships + "id") => true,
            "ppaction://hlinksldjump" => action.TargetSlideNumber.HasValue && string.IsNullOrEmpty(action.Url),
            _ => !action.TargetSlideNumber.HasValue
                 && string.IsNullOrEmpty((string?)source.Attribute(PmlNames.Relationships + "id")) == string.IsNullOrEmpty(action.Url)
        };

    /// <summary>
    ///     Builds an <c>&lt;a:hlinkClick&gt;</c>/<c>&lt;a:hlinkHover&gt;</c> element. External and
    ///     slide-jump links carry the assigned <c>r:id</c>; action-only links may carry none.
    /// </summary>
    private static XElement WriteHyperlink(XName name, HyperlinkAction action)
    {
        var el = new XElement(name);

        // r:id is empty string for links with no backing relationship (e.g. unresolved); OOXML
        // permits r:id="" to mean "no external target".
        el.Add(new XAttribute(PmlNames.Relationships + "id", action.RelationshipId));

        // PowerPoint follows a link to a slide only with this action.
        if (action.TargetSlideNumber.HasValue && string.IsNullOrEmpty(action.Url))
            el.Add(new XAttribute("action", "ppaction://hlinksldjump"));

        if (!string.IsNullOrEmpty(action.Tooltip))
            el.Add(new XAttribute("tooltip", action.Tooltip));

        return el;
    }

    // p:spPr or p:grpSpPr. Each part keeps its loaded XML (or stays absent) until the model differs
    // from what loading that XML gave.
    private static XElement WriteShapeProperties(Shape shape, XElement? source, XName name, IReadOnlySet<string>? written)
    {
        // A new autoshape states its fill and outline even when they are unset.
        var isNewAutoShape = source == null && shape is AutoShape;
        var isGroup = shape is GroupShape;
        var raw = LoadedFill.Detach(source, written) ?? new XElement(name);

        Shape loaded = isGroup ? new GroupShape() : new AutoShape();
        ShapeParser.ReadShapeProperties(raw, loaded);
        if (shape.InheritedGeometry is { } inherited)
            (loaded.X, loaded.Y, loaded.Width, loaded.Height) = inherited;

        var transform = CreateTransform(shape);
        if (source != null
            && (shape.InheritedGeometry == null || shape.IsPlaceholder)
            && XNode.DeepEquals(CreateTransform(loaded), transform))
            transform = raw.Element(DmlNames.Transform);

        XElement? geometry = null;
        if (!isGroup)
        {
            var isEdited = shape switch
            {
                AutoShape auto => auto.ShapeType != ((AutoShape)loaded).ShapeType,
                ConnectorShape connector => connector.ConnectorType != ShapeParser.ReadConnectorType(raw),
                _ => false
            };
            geometry = source != null && !isEdited
                ? raw.Element(DmlNames.PresetGeometry) ?? raw.Element(DmlNames.CustomGeometry)
                : CreateGeometry(shape);
        }

        XElement? fill;
        if (isNewAutoShape)
            fill = LoadedFill.Generate(shape.Fill);
        else if (!isGroup || shape.Fill.IsSpecified)
            fill = LoadedFill.Write(source, shape.Fill, written);
        else
        {
            // shortcut: a group's picture fill has no image in the model, so it is dropped; load it when needed.
            fill = LoadedFill.Find(raw);
            if (fill?.Name == DmlNames.BlipFill && fill.Element(DmlNames.Blip)?.Attribute(PmlNames.RelationshipEmbed) == null)
                fill = null;
        }

        // CT_GroupShapeProperties has no a:ln and no a:sp3d.
        XElement? line = null;
        XElement? threeD = null;
        if (!isGroup)
        {
            line = isNewAutoShape ? CreateLine(shape.Line) : MergeLine(shape.Line, loaded.Line, raw.Element(DmlNames.Line), written);
            var threeDNow = Shape3DWriter.Write(shape.ThreeD);
            threeD = XNode.DeepEquals(threeDNow, Shape3DWriter.Write(loaded.ThreeD)) ? raw.Element(DmlNames.Dml + "sp3d") : threeDNow;
        }

        var effects = EffectWriter.Write(shape.Effects);
        // An empty list is written for removed effects, or the p:style ones would come back.
        effects = XNode.DeepEquals(effects, EffectWriter.Write(loaded.Effects))
            ? raw.Element(DmlNames.Dml + "effectLst") ?? raw.Element(DmlNames.Dml + "effectDag")
            : effects ?? new XElement(DmlNames.Dml + "effectLst");

        return new XElement(
            name,
            raw.Attributes(),
            transform,
            geometry,
            fill,
            line,
            effects,
            raw.Element(DmlNames.Dml + "scene3d"),
            threeD,
            raw.Element(DmlNames.Dml + "extLst")
        );
    }

    /// <summary>The preset geometry for the type of <paramref name="shape" />.</summary>
    internal static XElement CreateGeometry(Shape shape)
    {
        var preset = shape switch
        {
            AutoShape auto => PresetGeometryToString(auto.ShapeType),
            ConnectorShape { ConnectorType: ConnectorType.Bent } => "bentConnector3",
            ConnectorShape { ConnectorType: ConnectorType.Curved } => "curvedConnector3",
            ConnectorShape => "straightConnector1",
            _ => "rect"
        };
        return new XElement(DmlNames.PresetGeometry, new XAttribute(DmlNames.AttributePreset, preset), new XElement(DmlNames.AdjustValueList));
    }

    // a:ln is merged part by part, so that an edit keeps the other parts and what the model does not know.
    private static XElement? MergeLine(LineFormat model, LineFormat loaded, XElement? raw, IReadOnlySet<string>? written)
    {
        var before = CreateLine(loaded);
        var after = CreateLine(model);
        var ln = new XElement(DmlNames.Line, raw?.Attributes());

        var width = (string?)after.Attribute(DmlNames.AttributeLineWidth);
        if (width != (string?)before.Attribute(DmlNames.AttributeLineWidth))
            ln.SetAttributeValue(DmlNames.AttributeLineWidth, width);

        ln.Add(
            LoadedFill.Write(raw, model.Fill, written),
            Part(DmlNames.PresetDash, DmlNames.Dml + "custDash"),
            raw?.Elements().Where(static e => e.Name.LocalName is "round" or "bevel" or "miter"),
            Part(DmlNames.HeadEnd),
            Part(DmlNames.TailEnd),
            raw?.Element(DmlNames.Dml + "extLst")
        );

        return raw != null || ln.HasAttributes || ln.HasElements ? ln : null;

        XElement? Part(XName name, XName? alternative = null) =>
            XNode.DeepEquals(before.Element(name), after.Element(name))
                ? raw?.Element(name) ?? (alternative == null ? null : raw?.Element(alternative))
                : after.Element(name);
    }

    private static XElement CreateLine(LineFormat line)
    {
        var holder = new XElement("holder");
        LineWriter.Write(holder, line);
        return holder.Elements().First();
    }

    // The element the shape was loaded from, when it is of the kind written here.
    private static XElement? Loaded(Shape shape, XName name) =>
        shape.RawElement is { } raw && raw.Name == name ? raw : null;

    private static void SetEmbed(XElement blipFill, EmbeddedImage? image)
    {
        if (image?.RelationshipId is not { Length: > 0 } relationshipId)
            return;

        var blip = blipFill.Element(DmlNames.Blip);
        if (blip == null)
        {
            blip = new XElement(DmlNames.Blip);
            blipFill.AddFirst(blip);
        }

        blip.SetAttributeValue(PmlNames.RelationshipEmbed, relationshipId);
    }

    private static XElement CreateTransform(Shape shape)
    {
        var xfrm = new XElement(DmlNames.Transform);

        if (shape.RotationDegrees != 0)
        {
            xfrm.Add(
                new XAttribute(
                    DmlNames.AttributeRotation,
                    OoXmlHelper.DegreesToOoxmlRotation(shape.RotationDegrees)
                )
            );
        }

        if (shape.FlipHorizontal)
            xfrm.Add(new XAttribute(DmlNames.AttributeFlipHorizontal, "1"));

        if (shape.FlipVertical)
            xfrm.Add(new XAttribute(DmlNames.AttributeFlipVertical, "1"));

        WriteXfrmOffsetExtents(xfrm, shape);

        // The child coordinate space, which the children's positions are expressed in.
        if (shape is GroupShape group
            && (group.ChildOffsetX.Value | group.ChildOffsetY.Value | group.ChildExtentWidth.Value | group.ChildExtentHeight.Value) != 0)
        {
            xfrm.Add(
                new XElement(
                    DmlNames.ChildOffset,
                    new XAttribute(DmlNames.AttributeX, group.ChildOffsetX.Value),
                    new XAttribute(DmlNames.AttributeY, group.ChildOffsetY.Value)
                ),
                new XElement(
                    DmlNames.ChildExtent,
                    new XAttribute(DmlNames.AttributeWidth, group.ChildExtentWidth.Value),
                    new XAttribute(DmlNames.AttributeHeight, group.ChildExtentHeight.Value)
                )
            );
        }

        return xfrm;
    }

    private static void WriteXfrmOffsetExtents(XContainer xfrm, Shape shape)
    {
        xfrm.Add(
            new XElement(
                DmlNames.Offset,
                new XAttribute(DmlNames.AttributeX, shape.X.Value),
                new XAttribute(DmlNames.AttributeY, shape.Y.Value)
            )
        );
        xfrm.Add(
            new XElement(
                DmlNames.Extents,
                new XAttribute(DmlNames.AttributeWidth, shape.Width.Value),
                new XAttribute(DmlNames.AttributeHeight, shape.Height.Value)
            )
        );
    }

    private static string PresetGeometryToString(AutoShapeType type) => type switch
    {
        AutoShapeType.RoundedRectangle => "roundRect",
        AutoShapeType.Ellipse => "ellipse",
        AutoShapeType.IsoscelesTriangle => "triangle",
        AutoShapeType.RightTriangle => "rtTriangle",
        AutoShapeType.Diamond => "diamond",
        AutoShapeType.Parallelogram => "parallelogram",
        AutoShapeType.Trapezoid => "trapezoid",
        AutoShapeType.Pentagon => "pentagon",
        AutoShapeType.Hexagon => "hexagon",
        AutoShapeType.Heptagon => "heptagon",
        AutoShapeType.Octagon => "octagon",
        AutoShapeType.Star4 => "star4",
        AutoShapeType.Star5 => "star5",
        AutoShapeType.Star6 => "star6",
        AutoShapeType.Star8 => "star8",
        AutoShapeType.RightArrow => "rightArrow",
        AutoShapeType.LeftArrow => "leftArrow",
        AutoShapeType.UpArrow => "upArrow",
        AutoShapeType.DownArrow => "downArrow",
        AutoShapeType.Plus => "plus",
        AutoShapeType.Donut => "donut",
        AutoShapeType.Heart => "heart",
        AutoShapeType.LightningBolt => "lightningBolt",
        AutoShapeType.Sun => "sun",
        AutoShapeType.Moon => "moon",
        AutoShapeType.Cloud => "cloud",
        AutoShapeType.Arc => "arc",
        AutoShapeType.Wave => "wave",
        AutoShapeType.FlowChartProcess => "flowChartProcess",
        AutoShapeType.FlowChartDecision => "flowChartDecision",
        AutoShapeType.FlowChartTerminator => "flowChartTerminator",
        AutoShapeType.MathPlus => "mathPlus",
        AutoShapeType.MathMinus => "mathMinus",
        AutoShapeType.MathMultiply => "mathMultiply",
        AutoShapeType.MathDivide => "mathDivide",
        AutoShapeType.MathEqual => "mathEqual",
        AutoShapeType.MathNotEqual => "mathNotEqual",
        _ => "rect"
    };
}
