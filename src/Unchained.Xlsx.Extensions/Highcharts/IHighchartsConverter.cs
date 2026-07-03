using Unchained.Xlsx.Drawings;
using Unchained.Xlsx.Extensions.Highcharts.Models;

namespace Unchained.Xlsx.Extensions.Highcharts;

/// <summary>
///     Converts an <see cref="ChartDrawing" /> from an <c>Unchained.Xlsx</c> workbook into
///     a strongly-typed <see cref="HighchartsOptions" /> configuration that serialises
///     cleanly to camelCase JSON via <c>System.Text.Json</c>.
/// </summary>
public interface IHighchartsConverter
{
    /// <summary>
    ///     Converts the given chart drawing into a Highcharts-compatible options model.
    ///     Formula values are read from the chart's underlying data (call
    ///     <c>chart.Workbook?.Recalculate()</c> first to force a recalculation pass).
    /// </summary>
    /// <param name="excelChart">The chart drawing to convert.</param>
    /// <returns>A <see cref="HighchartsOptions" /> ready for JSON serialisation.</returns>
    HighchartsOptions Convert(ChartDrawing excelChart);
}
