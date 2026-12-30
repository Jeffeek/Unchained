using System.Xml.Linq;
using Unchained.Ooxml.Xml;
using Unchained.Xlsx.Core.Xml;
using Unchained.Xlsx.Models.Cell;
using Unchained.Xlsx.Models.Tables;
using Unchained.Xlsx.Tables;

namespace Unchained.Xlsx.Parsing;

/// <summary>Parses a <c>xl/tables/table*.xml</c> part into a <see cref="ListObject" />.</summary>
internal static class TableParser
{
    private static readonly XName TableColumns = SmlNames.TableColumns;
    private static readonly XName TableColumn = SmlNames.TableColumn;
    private static readonly XName TableStyleInfo = SmlNames.TableStyleInfo;

    public static ListObject Parse(XElement root)
    {
        var id = root.GetAttrInt(SmlNames.AttributeId, 0);
        var name = root.GetAttr(SmlNames.AttributeName) ?? root.GetAttr(SmlNames.AttributeDisplayName) ?? $"Table{id}";
        var range = CellRange.FromA1(root.GetAttr(SmlNames.AttributeRef) ?? "A1");

        var table = new ListObject(id, name, range)
        {
            DisplayName = root.GetAttr(SmlNames.AttributeDisplayName) ?? name,
            ShowHeaderRow = root.GetAttrInt("headerRowCount", 1) > 0,
            ShowTotalsRow = root.GetAttrInt("totalsRowCount", 0) > 0
        };

        foreach (var column in (root.Child(TableColumns)?.Children(TableColumn) ?? []).Select(static columnElement => new ListColumn(
                         columnElement.GetAttrInt(SmlNames.AttributeId, 0),
                         columnElement.GetAttr(SmlNames.AttributeName) ?? string.Empty
                     )
                     {
                         TotalsLabel = columnElement.GetAttr("totalsRowLabel"),
                         TotalsFunction = ParseTotalsFunction(columnElement.GetAttr("totalsRowFunction")),
                         TotalsFormula = columnElement.Child(SmlNames.TotalsRowFormula)?.Value,
                         ColumnFormula = columnElement.Child(SmlNames.CalculatedColumnFormula)?.Value
                     }
                 ))
            table.AddColumnRaw(column);

        var styleInfo = root.Child(TableStyleInfo);
        if (styleInfo == null)
            return table;

        table.StyleName = styleInfo.GetAttr(SmlNames.AttributeName) ?? table.StyleName;
        table.ShowFirstColumn = styleInfo.GetAttrBool("showFirstColumn") == true;
        table.ShowLastColumn = styleInfo.GetAttrBool("showLastColumn") == true;
        table.ShowBandedRows = styleInfo.GetAttrBool("showRowStripes") != false;
        table.ShowBandedColumns = styleInfo.GetAttrBool("showColumnStripes") == true;

        return table;
    }

    private static TotalsRowFunction ParseTotalsFunction(string? literal) => literal switch
    {
        "sum" => TotalsRowFunction.Sum,
        "count" => TotalsRowFunction.Count,
        "average" => TotalsRowFunction.Average,
        "max" => TotalsRowFunction.Max,
        "min" => TotalsRowFunction.Min,
        "stdDev" => TotalsRowFunction.StdDev,
        "var" => TotalsRowFunction.Var,
        "countNums" => TotalsRowFunction.CountNumbers,
        "custom" => TotalsRowFunction.Custom,
        _ => TotalsRowFunction.None
    };
}
