using System.Globalization;
using System.Xml.Linq;
using Unchained.Ooxml.Charts;
using Unchained.Ooxml.Xml;
using Unchained.Xlsx.Core.Xml;
using Unchained.Xlsx.Drawings;
using Unchained.Xlsx.Models.Drawings;

namespace Unchained.Xlsx.Writing;

/// <summary>
///     Serializes a worksheet's drawing layer (<c>xl/drawings/drawing*.xml</c>) — the <c>xdr:wsDr</c>
///     root holding one anchor per picture or chart. Coordinates are converted from the 1-based
///     <see cref="DrawingAnchor" /> grid to the 0-based <c>xdr:col</c>/<c>xdr:row</c> the format uses.
/// </summary>
internal static class DrawingWriter
{
    private static readonly XNamespace Xdr = SmlNames.XDR;
    private static readonly XNamespace A = DmlNames.Dml;
    private static readonly XNamespace R = SmlNames.R;
    private static readonly XNamespace C = SmlNames.CH;

    public static byte[] Write(IReadOnlyList<WorksheetDrawing> drawings)
    {
        var root = new XElement(
            Xdr + "wsDr",
            new XAttribute(XNamespace.Xmlns + "xdr", Xdr.NamespaceName),
            new XAttribute(XNamespace.Xmlns + "a", A.NamespaceName),
            new XAttribute(XNamespace.Xmlns + "r", R.NamespaceName),
            new XAttribute(XNamespace.Xmlns + "c", C.NamespaceName)
        );

        foreach (var drawing in drawings)
            root.Add(WriteAnchor(drawing));

        return root.ToPartBytes();
    }

    private static XElement WriteAnchor(WorksheetDrawing drawing)
    {
        var anchor = drawing.Anchor;
        var element = anchor.AnchorType switch
        {
            DrawingAnchorType.TwoCell => new XElement(
                Xdr + "twoCellAnchor",
                new XAttribute("editAs", "oneCell"),
                WriteMarker("from", anchor.From.Row, anchor.From.Column, anchor.FromOffsetX.Value, anchor.FromOffsetY.Value),
                WriteMarker("to", anchor.To.Row, anchor.To.Column, anchor.ToOffsetX.Value, anchor.ToOffsetY.Value)
            ),

            DrawingAnchorType.Absolute => new XElement(
                Xdr + "absoluteAnchor",
                new XElement(SmlNames.DrawingPosition, new XAttribute(DmlNames.AttributeX, anchor.OffsetX.Value), new XAttribute(DmlNames.AttributeY, anchor.OffsetY.Value)),
                new XElement(SmlNames.DrawingExtents, new XAttribute(DmlNames.AttributeWidth, anchor.Width.Value), new XAttribute(DmlNames.AttributeHeight, anchor.Height.Value))
            ),

            _ => new XElement(
                Xdr + "oneCellAnchor",
                WriteMarker("from", anchor.From.Row, anchor.From.Column, anchor.FromOffsetX.Value, anchor.FromOffsetY.Value),
                new XElement(SmlNames.DrawingExtents, new XAttribute(DmlNames.AttributeWidth, anchor.Width.Value), new XAttribute(DmlNames.AttributeHeight, anchor.Height.Value))
            )
        };

        element.Add(WriteContent(drawing));
        element.Add(new XElement(Xdr + "clientData"));
        return element;
    }

    private static XElement WriteMarker(string name, int row1Based, int col1Based, long offsetX, long offsetY) =>
        new(
            Xdr + name,
            new XElement(Xdr + "col", (col1Based - 1).ToString(CultureInfo.InvariantCulture)),
            new XElement(Xdr + "colOff", offsetX.ToString(CultureInfo.InvariantCulture)),
            new XElement(Xdr + "row", (row1Based - 1).ToString(CultureInfo.InvariantCulture)),
            new XElement(Xdr + "rowOff", offsetY.ToString(CultureInfo.InvariantCulture))
        );

    private static XElement WriteContent(WorksheetDrawing drawing) => drawing switch
    {
        PictureDrawing picture => WritePicture(picture),
        ChartDrawing chart => WriteChartFrame(chart),
        _ => new XElement(Xdr + "sp")
    };

    private static XElement WritePicture(WorksheetDrawing picture)
    {
        var name = string.IsNullOrEmpty(picture.Name) ? $"Picture {picture.ShapeId}" : picture.Name;

        return new XElement(
            SmlNames.DrawingPicture,
            new XElement(
                Xdr + "nvPicPr",
                new XElement(
                    Xdr + SmlNames.XdrCnVPr,
                    new XAttribute(SmlNames.AttributeId, picture.ShapeId.ToString(CultureInfo.InvariantCulture)),
                    new XAttribute(SmlNames.AttributeName, name)
                ),
                new XElement(
                    Xdr + SmlNames.XdrCnVPicPr,
                    new XElement(DmlNames.PictureLocks, new XAttribute("noChangeAspect", "1"))
                )
            ),
            new XElement(
                SmlNames.DrawingBlipFill,
                new XElement(DmlNames.Blip, new XAttribute(RelationshipNames.Embed, picture.RelationshipId)),
                new XElement(DmlNames.Stretch, new XElement(DmlNames.FillRect))
            ),
            new XElement(
                Xdr + SmlNames.XdrSpPr,
                new XElement(
                    DmlNames.Transform,
                    new XElement(DmlNames.Offset, new XAttribute(DmlNames.AttributeX, "0"), new XAttribute(DmlNames.AttributeY, "0")),
                    new XElement(
                        DmlNames.Extents,
                        new XAttribute(DmlNames.AttributeWidth, picture.Anchor.Width.Value),
                        new XAttribute(DmlNames.AttributeHeight, picture.Anchor.Height.Value)
                    )
                ),
                new XElement(
                    DmlNames.PresetGeometry,
                    new XAttribute(DmlNames.AttributePreset, "rect"),
                    new XElement(DmlNames.AdjustValueList)
                )
            )
        );
    }

    private static XElement WriteChartFrame(WorksheetDrawing chart)
    {
        var name = string.IsNullOrEmpty(chart.Name) ? $"Chart {chart.ShapeId}" : chart.Name;

        return new XElement(
            SmlNames.DrawingGraphicFrame,
            new XAttribute("macro", string.Empty),
            new XElement(
                Xdr + SmlNames.XdrNvGraphicFramePr,
                new XElement(
                    Xdr + SmlNames.XdrCnVPr,
                    new XAttribute(SmlNames.AttributeId, chart.ShapeId.ToString(CultureInfo.InvariantCulture)),
                    new XAttribute(SmlNames.AttributeName, name)
                ),
                new XElement(Xdr + "cNvGraphicFramePr")
            ),
            new XElement(
                Xdr + "xfrm",
                new XElement(DmlNames.Offset, new XAttribute(DmlNames.AttributeX, "0"), new XAttribute(DmlNames.AttributeY, "0")),
                new XElement(DmlNames.Extents, new XAttribute(DmlNames.AttributeWidth, "0"), new XAttribute(DmlNames.AttributeHeight, "0"))
            ),
            new XElement(
                DmlNames.Graphic,
                new XElement(
                    DmlNames.GraphicData,
                    new XAttribute(DmlNames.AttributeUri, C.NamespaceName),
                    new XElement(
                        CmlNames.Chart,
                        new XAttribute(RelationshipNames.Id, chart.RelationshipId)
                    )
                )
            )
        );
    }
}
