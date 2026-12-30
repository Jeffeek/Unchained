using System.Globalization;
using Unchained.Xlsx.Cell;
using Unchained.Xlsx.Models.Cell;

namespace Unchained.Studio.Studio.Xlsx;

/// <summary>Produces the text a cell shows when it is opened for editing (formula bar or in-grid editor).</summary>
internal static class CellEditText
{
    public static string For(Cell? cell) =>
        cell switch
        {
            null => string.Empty,
            { FormulaText: { } f } => f,
            _ => cell.CellType switch
            {
                CellType.Number => cell.GetDouble()?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
                CellType.Boolean => cell.GetBoolean() == true ? "TRUE" : "FALSE",
                _ => cell.GetString() ?? cell.GetFormattedString()
            }
        };
}
