using Unchained.Ooxml.Charts;
using Unchained.Xlsx.Drawings;
using Unchained.Xlsx.Extensions.Highcharts.Models;

namespace Unchained.Xlsx.Extensions.Highcharts.Parsers;

/// <summary>Maps <c>options.Navigator</c>.</summary>
internal sealed class NavigatorParser : IChartSectionParser
{
    public int Priority => 50;

    public void Configure(HighchartsConverter converter, ChartModel model, ChartDrawing chartDrawing, HighchartsOptions options)
    {
        // Navigator is typically used for time-series charts.
        // Auto-enable if XAxis type is datetime and there are many data points.
        if (options.XAxis?.Type != "datetime" || options.Series.Count == 0)
            return;

        var series = options.Series[0];
        if (series.Data.Count < 10) return;

        options.Navigator = new Navigator
        {
            Series = new SeriesConfig
            {
                Name = "Overview",
                Type = HighchartsConverter.MapChartType(model.Type),
                Color = series.Color,
                Data = series.Data.ToList()
            },
            Height = 60,
            Margin = 20,
            Scrollbar = null
        };
    }
}
