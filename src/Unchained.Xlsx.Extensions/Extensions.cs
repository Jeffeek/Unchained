using Unchained.Xlsx.Drawings;
using Unchained.Xlsx.Extensions.Highcharts;

namespace Unchained.Xlsx.Extensions;

/// <summary>
///     Extension methods for <see cref="Highcharts.IHighchartsConverter" />
///     that provide fluent convenience overloads.
/// </summary>
public static class Extensions
{
    /// <summary>
    ///     Converts the chart drawing and returns the JSON string directly.
    /// </summary>
    public static string ToHighchartsJson(this ChartDrawing chart)
    {
        var converter = new HighchartsConverter();
        return converter.Convert(chart).ToJson();
    }
}
