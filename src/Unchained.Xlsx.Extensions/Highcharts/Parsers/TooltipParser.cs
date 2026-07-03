using Unchained.Ooxml.Charts;
using Unchained.Xlsx.Drawings;
using Unchained.Xlsx.Extensions.Highcharts.Models;

namespace Unchained.Xlsx.Extensions.Highcharts.Parsers;

/// <summary>Maps <c>options.Tooltip</c>.</summary>
internal sealed class TooltipParser : IChartSectionParser
{
    public int Priority => 31;

    public void Configure(HighchartsConverter converter, ChartModel model, ChartDrawing chartDrawing, HighchartsOptions options)
    {
        var dataLabels = model.DataLabels;

        options.Tooltip = new Tooltip
        {
            Crosshairs = true,
            Snap = true,
            HeaderFormat = dataLabels.ShowSeriesName ? "<b>{series.name}</b><br/>" : null,
            PointFormat = dataLabels.ShowValue ? "{point.y}" : null,
            Shared = true,
            Outside = true,
            Formatter = null,
            Style = new StyleConfig
            {
                Color = "#000",
                FontFamily = "sans-serif",
                FontSize = "14px",
                FontWeight = "400",
                LineHeight = "18px",
                ZIndex = 1000
            }
        };
    }
}
