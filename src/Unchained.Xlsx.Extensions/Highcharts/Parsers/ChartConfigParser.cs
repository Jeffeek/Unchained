using Unchained.Ooxml.Charts;
using Unchained.Xlsx.Drawings;
using Unchained.Xlsx.Extensions.Highcharts.Models;

namespace Unchained.Xlsx.Extensions.Highcharts;

/// <summary>Maps <c>options.Chart</c>.</summary>
internal sealed class ChartConfigParser : IChartSectionParser
{
    public int Priority => 0;

    public void Configure(HighchartsConverter converter, ChartModel model, ChartDrawing chartDrawing, HighchartsOptions options)
    {
        options.Chart = new ChartConfig
        {
            Type = HighchartsConverter.MapChartType(model.Type),
            PlotShadow = false,
            PlotBackgroundColor = null,
            PlotBorderWidth = null,
            SpacingTop = 15,
            SpacingBottom = 10,
            SpacingLeft = 10,
            SpacingRight = 10,
            BackgroundColor = null,
            BorderRadius = null,
            BorderWidth = null,
            Style = null
        };
    }
}
