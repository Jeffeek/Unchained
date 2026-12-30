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
    /// </summary>
    public static XElement? Write(Shape shape) => shape switch
    {
        AutoShape auto => WriteAutoShape(auto),
        PictureShape pic => WritePicture(pic),
        TableShape table => WriteTable(table),
        ConnectorShape connector => WriteConnector(connector),
        GroupShape group => WriteGroup(group),
        ChartShape chart => WriteChart(chart),
        SmartArtShape smartArt => WriteSmartArt(smartArt),
        _ => shape.RawElement // preserve unknown shape types verbatim
    };

    // ── AutoShape / TextBox ───────────────────────────────────────────────────

    private static XElement WriteAutoShape(AutoShape shape)
    {
        // Unknown graphic frames are loaded as AutoShape too, so the element kind is checked.
        var loaded = Loaded(shape, PmlNames.Shape);
        var spEl = new XElement(PmlNames.Shape, loaded?.Attributes());

        // Non-visual properties
        var nvSpPr = new XElement(PmlNames.NonVisualShapeProperties);
        nvSpPr.Add(WriteCommonNonVisualProperties(shape));
        var cNvSpPr = LoadedFill.Detach(loaded?.Element(PmlNames.NonVisualShapeProperties)?.Element(PmlNames.Pml + "cNvSpPr"))
                      ?? new XElement(PmlNames.Pml + "cNvSpPr");
        cNvSpPr.SetAttributeValue("txBox", shape.IsTextBox ? "1" : null);
        nvSpPr.Add(cNvSpPr);
        nvSpPr.Add(PlaceholderWriter.WriteApplicationProperties(shape));
        spEl.Add(nvSpPr);

        // Shape properties
        spEl.Add(WriteShapeProperties(shape, loaded?.Element(PmlNames.ShapeProperties), PmlNames.ShapeProperties));
        spEl.Add(LoadedFill.Detach(loaded?.Element(PmlNames.Pml + "style")));

        // Text body
        spEl.Add(TextWriter.WriteAsShape(shape.TextFrame, shape.IsPlaceholder));
        spEl.Add(LoadedFill.Detach(loaded?.Element(PmlNames.Pml + "extLst")));

        return spEl;
    }

    // ── Picture ───────────────────────────────────────────────────────────────

    private static XElement WritePicture(PictureShape shape)
    {
        var loaded = Loaded(shape, PmlNames.Picture);
        var picEl = new XElement(PmlNames.Picture, loaded?.Attributes());

        var nvPicPr = new XElement(PmlNames.NonVisualPictureProperties);
        nvPicPr.Add(WriteCommonNonVisualProperties(shape));
        nvPicPr.Add(
            LoadedFill.Detach(loaded?.Element(PmlNames.NonVisualPictureProperties)?.Element(PmlNames.Pml + "cNvPicPr"))
            ?? new XElement(
                PmlNames.Pml + "cNvPicPr",
                new XElement(
                    DmlNames.Dml + "picLocks",
                    new XAttribute("noChangeAspect", "1")
                )
            )
        );
        nvPicPr.Add(PlaceholderWriter.WriteApplicationProperties(shape));
        picEl.Add(nvPicPr);

        // Blip fill: crop, tiling and image adjustments live only in the loaded XML.
        var blipFill = LoadedFill.Detach(loaded?.Element(PmlNames.BlipFill))
                       ?? new XElement(PmlNames.BlipFill, new XElement(DmlNames.Stretch, new XElement(DmlNames.FillRect)));
        SetEmbed(blipFill, shape.Image);
        picEl.Add(blipFill);

        picEl.Add(WriteShapeProperties(shape, loaded?.Element(PmlNames.ShapeProperties), PmlNames.ShapeProperties));
        picEl.Add(LoadedFill.Detach(loaded?.Element(PmlNames.Pml + "style")));
        picEl.Add(LoadedFill.Detach(loaded?.Element(PmlNames.Pml + "extLst")));

        return picEl;
    }

    // ── Connector ─────────────────────────────────────────────────────────────

    private static XElement WriteConnector(ConnectorShape shape)
    {
        // If we have raw XML (parsed from file), use it verbatim
        if (shape.RawElement != null)
            return shape.RawElement;

        var cxnEl = new XElement(PmlNames.Connector);

        var nvCxnSpPr = new XElement(PmlNames.NonVisualConnectorProperties);
        nvCxnSpPr.Add(WriteCommonNonVisualProperties(shape));
        nvCxnSpPr.Add(new XElement(PmlNames.Pml + "cNvCxnSpPr"));
        nvCxnSpPr.Add(PlaceholderWriter.WriteApplicationProperties(shape));
        cxnEl.Add(nvCxnSpPr);

        var spPr = new XElement(PmlNames.ShapeProperties);
        spPr.Add(CreateTransform(shape));

        var prst = shape.ConnectorType switch
        {
            ConnectorType.Bent => "bentConnector3",
            ConnectorType.Curved => "curvedConnector3",
            _ => "straightConnector1"
        };
        spPr.Add(
            new XElement(
                DmlNames.PresetGeometry,
                new XAttribute(DmlNames.AttributePreset, prst),
                new XElement(DmlNames.AdjustValueList)
            )
        );

        LineWriter.Write(spPr, shape.Line);
        cxnEl.Add(spPr);

        return cxnEl;
    }

    // ── Group ─────────────────────────────────────────────────────────────────

    private static XElement WriteGroup(GroupShape shape)
    {
        var loaded = Loaded(shape, PmlNames.GroupShape);
        var grpEl = new XElement(PmlNames.GroupShape, loaded?.Attributes());

        var nvGrpSpPr = new XElement(PmlNames.NonVisualGroupShapeProperties);
        nvGrpSpPr.Add(WriteCommonNonVisualProperties(shape));
        nvGrpSpPr.Add(
            LoadedFill.Detach(loaded?.Element(PmlNames.NonVisualGroupShapeProperties)?.Element(PmlNames.Pml + "cNvGrpSpPr"))
            ?? new XElement(PmlNames.Pml + "cNvGrpSpPr")
        );
        nvGrpSpPr.Add(PlaceholderWriter.WriteApplicationProperties(shape));
        grpEl.Add(nvGrpSpPr);

        grpEl.Add(WriteShapeProperties(shape, loaded?.Element(PmlNames.GroupShapeProperties), PmlNames.GroupShapeProperties));

        foreach (var childEl in shape.Children.Select(Write).OfType<XElement>())
            grpEl.Add(childEl);

        grpEl.Add(LoadedFill.Detach(loaded?.Element(PmlNames.Pml + "extLst")));

        return grpEl;
    }

    // ── Chart ─────────────────────────────────────────────────────────────────

    private static XElement WriteChart(ChartShape shape)
    {
        // Loaded charts: preserve the original graphic-frame XML verbatim.
        // The raw element already contains the correct c:chart r:id="..." reference.
        if (shape.RawElement != null)
            return shape.RawElement;

        // New charts: generate the p:graphicFrame that references the chart part by relationship ID.
        return WriteGraphicFrame(
            shape,
            DmlNames.GraphicDataChartUri,
            new XElement(
                DmlNames.Chart + "chart",
                new XAttribute(PmlNames.RelationshipId, shape.RelationshipId)
            )
        );
    }

    // ── SmartArt (diagram) ───────────────────────────────────────────────────────

    private static XElement? WriteSmartArt(Shape shape) =>
        // SmartArt is only ever loaded (no programmatic authoring API yet). The preserved
        // graphic-frame element already carries the correct <dgm:relIds> references, so emit it
        // verbatim. The referenced diagram parts are written by PresentationWriter using the
        // same relationship IDs.
        shape.RawElement;

    // ── Shared helpers ─────────────────────────────────────────────────────────

    // The p:graphicFrame wrapper shared by tables and charts.
    private static XElement WriteGraphicFrame(Shape shape, string graphicDataUri, XElement content)
    {
        var frameEl = new XElement(PmlNames.GraphicFrame);

        var nvGraphicFramePr = new XElement(PmlNames.NonVisualGraphicFrameProperties);
        nvGraphicFramePr.Add(WriteCommonNonVisualProperties(shape));
        nvGraphicFramePr.Add(
            new XElement(
                PmlNames.Pml + "cNvGraphicFramePr",
                new XElement(
                    DmlNames.Dml + "graphicFrameLocks",
                    new XAttribute("noGrp", "1")
                )
            )
        );
        nvGraphicFramePr.Add(PlaceholderWriter.WriteApplicationProperties(shape));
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
    private static XElement WriteCommonNonVisualProperties(Shape shape)
    {
        var source = shape.RawElement?.Elements()
            .Select(static e => e.Element(PmlNames.CommonNonVisualProperties))
            .FirstOrDefault(static e => e != null);
        var raw = LoadedFill.Detach(source);

        var cNvPr = new XElement(PmlNames.CommonNonVisualProperties, raw?.Attributes());
        cNvPr.SetAttributeValue(PmlNames.AttributeId, shape.ShapeId);
        cNvPr.SetAttributeValue(PmlNames.AttributeName, shape.Name);
        cNvPr.SetAttributeValue("title", string.IsNullOrEmpty(shape.AltTextTitle) ? null : shape.AltTextTitle);
        cNvPr.SetAttributeValue(DmlNames.AttributeDescription, string.IsNullOrEmpty(shape.AltText) ? null : shape.AltText);
        cNvPr.SetAttributeValue("hidden", shape.IsHidden ? "1" : null);

        // Schema order: hlinkClick, hlinkHover, extLst.
        // Click hyperlink (<a:hlinkClick>) — relationship id assigned by PresentationWriter.
        if (shape.ClickAction is { } action)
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

    private static XElement WriteClickAction(HyperlinkAction action, XElement? source, XElement? raw)
    {
        if (source == null || raw == null || !FitsTarget(source, action))
            return WriteHyperlink(DmlNames.HyperlinkClick, action);

        raw.SetAttributeValue(PmlNames.Relationships + "id", action.RelationshipId);
        raw.SetAttributeValue("tooltip", string.IsNullOrEmpty(action.Tooltip) ? null : action.Tooltip);
        return raw;
    }

    // The loaded "action" attribute (next slide, slide jump, macro...) only fits the same kind of target.
    private static bool FitsTarget(XElement source, HyperlinkAction action) =>
        (string?)source.Attribute("action") switch
        {
            null => true,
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

        if (!string.IsNullOrEmpty(action.Tooltip))
            el.Add(new XAttribute("tooltip", action.Tooltip));

        return el;
    }

    // p:spPr or p:grpSpPr. Each part keeps its loaded XML (or stays absent) until the model differs
    // from what loading that XML gave.
    private static XElement WriteShapeProperties(Shape shape, XElement? source, XName name)
    {
        // A new autoshape states its fill and outline even when they are unset.
        var isNewAutoShape = source == null && shape is AutoShape;
        var isGroup = shape is GroupShape;
        var raw = LoadedFill.Detach(source) ?? new XElement(name);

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
            var type = (shape as AutoShape)?.ShapeType;
            geometry = source != null && (type == null || type == ((AutoShape)loaded).ShapeType)
                ? raw.Element(DmlNames.PresetGeometry) ?? raw.Element(DmlNames.CustomGeometry)
                : new XElement(
                    DmlNames.PresetGeometry,
                    new XAttribute(DmlNames.AttributePreset, PresetGeometryToString(type ?? AutoShapeType.Rectangle)),
                    new XElement(DmlNames.AdjustValueList)
                );
        }

        XElement? fill;
        if (isNewAutoShape)
            fill = LoadedFill.Generate(shape.Fill);
        else if (!isGroup || shape.Fill.IsSpecified)
            fill = LoadedFill.Write(source, shape.Fill);
        else
        {
            // shortcut: a group's picture fill has no image in the model, so it is dropped; load it when needed.
            fill = LoadedFill.Find(raw);
            if (fill?.Name == DmlNames.BlipFill)
                fill = null;
        }

        // CT_GroupShapeProperties has no a:ln and no a:sp3d.
        XElement? line = null;
        XElement? threeD = null;
        if (!isGroup)
        {
            line = isNewAutoShape ? CreateLine(shape.Line) : MergeLine(shape.Line, loaded.Line, raw.Element(DmlNames.Line));
            var written = Shape3DWriter.Write(shape.ThreeD);
            threeD = XNode.DeepEquals(written, Shape3DWriter.Write(loaded.ThreeD)) ? raw.Element(DmlNames.Dml + "sp3d") : written;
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

    // a:ln is merged part by part, so that an edit keeps the other parts and what the model does not know.
    private static XElement? MergeLine(LineFormat model, LineFormat loaded, XElement? raw)
    {
        var before = CreateLine(loaded);
        var after = CreateLine(model);
        var ln = new XElement(DmlNames.Line, raw?.Attributes());

        var width = (string?)after.Attribute(DmlNames.AttributeLineWidth);
        if (width != (string?)before.Attribute(DmlNames.AttributeLineWidth))
            ln.SetAttributeValue(DmlNames.AttributeLineWidth, width);

        ln.Add(
            LoadedFill.Write(raw, model.Fill),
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
