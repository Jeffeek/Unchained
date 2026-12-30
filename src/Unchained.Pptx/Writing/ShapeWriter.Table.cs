using System.Xml.Linq;
using Unchained.Ooxml;
using Unchained.Ooxml.Drawing;
using Unchained.Ooxml.Xml;
using Unchained.Pptx.Core.Xml;
using Unchained.Pptx.Parsing;
using Unchained.Pptx.Shapes;

namespace Unchained.Pptx.Writing;

internal static partial class ShapeWriter
{
    private static XElement WriteTable(TableShape shape, IReadOnlySet<string>? written)
    {
        var table = WriteTableElement(shape, written);
        if (Loaded(shape, PmlNames.GraphicFrame) is not { } raw)
            return WriteGraphicFrame(shape, DmlNames.GraphicDataTableUri, table, written);

        // The loaded frame has locks and extensions that the model does not know.
        var frame = WriteLoadedFrame(shape, LoadedFill.Detach(raw, written), written);
        frame.Element(PmlNames.NonVisualGraphicFrameProperties)?.Element(PmlNames.ApplicationNonVisualProperties)
            ?.ReplaceWith(PlaceholderWriter.WriteApplicationProperties(shape, written));
        frame.Element(DmlNames.Graphic)?.Element(DmlNames.GraphicData)?.Element(DmlNames.Table)?.ReplaceWith(table);
        return frame;
    }

    private static XElement WriteTableElement(TableShape shape, IReadOnlySet<string>? written)
    {
        var tbl = new XElement(DmlNames.Table, WriteTableProperties(shape, written));

        // Column grid
        var tblGrid = new XElement(DmlNames.TableGrid);
        for (var c = 0; c < shape.Grid.ColumnCount; c++)
        {
            tblGrid.Add(
                new XElement(
                    DmlNames.GridColumn,
                    new XAttribute(PmlNames.AttributeWidthPx, shape.Grid.ColumnWidths[c].Value),
                    CopyExtensions(LoadedGridColumn(shape.Grid, c), written)
                )
            );
        }

        tbl.Add(tblGrid);

        // Rows
        for (var r = 0; r < shape.Grid.RowCount; r++)
        {
            var tr = new XElement(
                DmlNames.TableRow,
                new XAttribute(DmlNames.AttributeRowHeight, shape.Grid.RowHeights[r].Value)
            );

            XElement? loadedRow = null;
            for (var c = 0; c < shape.Grid.ColumnCount; c++)
            {
                var cell = shape.Grid[c, r];
                loadedRow ??= cell.RawElement?.Parent;
                var tc = new XElement(DmlNames.TableCell, cell.RawElement?.Attributes());
                tc.SetAttributeValue("gridSpan", cell.ColumnSpan > 1 ? cell.ColumnSpan : null);
                tc.SetAttributeValue("rowSpan", cell.RowSpan > 1 ? cell.RowSpan : null);
                tc.SetAttributeValue("hMerge", cell.IsHorizontalMergeContinuation ? "1" : null);
                tc.SetAttributeValue("vMerge", cell.IsVerticalMergeContinuation ? "1" : null);

                tc.Add(TextWriter.WriteAsDml(cell.TextFrame, written));
                tc.Add(WriteCellProperties(cell, shape.RawElement != null, written));
                tc.Add(CopyExtensions(cell.RawElement, written));

                tr.Add(tc);
            }

            tr.Add(CopyExtensions(loadedRow, written));
            tbl.Add(tr);
        }

        return tbl;
    }

    private static XElement? WriteTableProperties(TableShape shape, IReadOnlySet<string>? written)
    {
        (string Name, bool Value)[] flags =
        [
            ("firstRow", shape.HasHeaderRow),
            ("lastRow", shape.HasTotalRow),
            ("bandRow", shape.HasBandedRows),
            ("bandCol", shape.HasBandedColumns),
            ("firstCol", shape.HasFirstColumn),
            ("lastCol", shape.HasLastColumn)
        ];

        var raw = shape.RawElement?.Descendants(DmlNames.Table).FirstOrDefault()?.Element(DmlNames.TableProperties);
        if (raw == null)
        {
            // A loaded table without a:tblPr keeps none until a flag is turned on.
            return shape.RawElement != null && !flags.Any(static f => f.Value)
                ? null
                : new XElement(DmlNames.TableProperties, flags.Select(static f => new XAttribute(f.Name, f.Value ? "1" : "0")));
        }

        // Only changed flags are touched, so tableStyleId and unknown content stay.
        var tblPr = LoadedFill.Detach(raw, written);
        foreach (var (name, value) in flags)
        {
            if ((raw.GetAttrBool(name) ?? false) != value)
                tblPr.SetAttributeValue(name, value ? "1" : "0");
        }

        return tblPr;
    }

    private static XElement? WriteCellProperties(TableCell cell, bool isLoadedTable, IReadOnlySet<string>? written)
    {
        var raw = cell.RawElement?.Element(DmlNames.TableCellProperties);
        var tcPr = new XElement(DmlNames.TableCellProperties, raw?.Attributes());

        // Schema order: lnL, lnR, lnT, lnB, lnTlToBr, lnBlToTr, cell3D, fill, headers, extLst.
        tcPr.Add(
            WriteBorder(raw, "lnL", cell.LeftBorder, written),
            WriteBorder(raw, "lnR", cell.RightBorder, written),
            WriteBorder(raw, "lnT", cell.TopBorder, written),
            WriteBorder(raw, "lnB", cell.BottomBorder, written),
            CopyChild(raw, "lnTlToBr", written),
            CopyChild(raw, "lnBlToTr", written),
            CopyChild(raw, "cell3D", written)
        );

        var fill = LoadedFill.Write(raw, cell.Fill, written);
        // A new table has no style to inherit from; in a loaded one an absent fill keeps the style visible.
        if (fill == null && !isLoadedTable && cell.Fill.Type == FillType.None)
            fill = new XElement(DmlNames.NoFill);

        tcPr.Add(fill, CopyChild(raw, "headers", written), CopyExtensions(raw, written));

        return cell.RawElement != null && raw == null && !tcPr.HasElements ? null : tcPr;
    }

    private static XElement? WriteBorder(XElement? rawProperties, string name, LineFormat border, IReadOnlySet<string>? written)
    {
        var raw = rawProperties?.Element(DmlNames.Dml + name);
        var loaded = new LineFormat();
        if (raw != null)
            LineParser.ParseElement(raw, loaded);

        var now = Generate(border);
        if (border.Fill.IsSpecified != loaded.Fill.IsSpecified || !XNode.DeepEquals(Generate(loaded), now))
            return now;

        return raw == null ? null : LoadedFill.Detach(raw, written);

        XElement Generate(LineFormat line)
        {
            var holder = new XElement("holder");
            LineWriter.Write(holder, line);
            var element = holder.Elements().Single();
            element.Name = DmlNames.Dml + name;
            return element;
        }
    }

    private static XElement? CopyChild(XElement? raw, string name, IReadOnlySet<string>? written) =>
        raw?.Element(DmlNames.Dml + name) is { } child ? LoadedFill.Detach(child, written) : null;

    private static XElement? CopyExtensions(XElement? raw, IReadOnlySet<string>? written) => CopyChild(raw, "extLst", written);

    // Rows and columns are not objects, so their preserved XML is found through a cell loaded with them.
    private static XElement? LoadedGridColumn(TableGrid grid, int column)
    {
        for (var r = 0; r < grid.RowCount; r++)
        {
            if (grid[column, r].RawElement is { Parent.Parent: { } tbl } tc)
            {
                return tbl.Element(DmlNames.TableGrid)?
                    .Elements(DmlNames.GridColumn)
                    .ElementAtOrDefault(tc.ElementsBeforeSelf(DmlNames.TableCell).Count());
            }
        }

        return null;
    }
}
