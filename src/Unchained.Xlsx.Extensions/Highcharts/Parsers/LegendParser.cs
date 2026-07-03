using Unchained.Ooxml.Charts;
using Unchained.Xlsx.Drawings;
using Unchained.Xlsx.Extensions.Highcharts.Models;

namespace Unchained.Xlsx.Extensions.Highcharts.Parsers;

/// <summary>Maps <c>options.Legend</c>.</summary>
internal sealed class LegendParser : IChartSectionParser
{
    public int Priority => 30;

    public void Configure(HighchartsConverter converter, ChartModel model, ChartDrawing chartDrawing, HighchartsOptions options)
    {
        var legend = model.Legend;

        if (!legend.IsVisible)
        {
            options.Legend = new() { Enabled = false };
            return;
        }

        options.Legend = legend.Position switch
        {
            ChartLegendPosition.Top => new()
            {
                Enabled = true, VerticalAlign = HighchartsStrings.LegVertTop, Align = HighchartsStrings.LegAlignCenter,
                LayoutAlign = HighchartsStrings.LegLayoutHorizontal
            },
            ChartLegendPosition.Bottom => new()
            {
                Enabled = true, VerticalAlign = HighchartsStrings.LegVertBottom, Align = HighchartsStrings.LegAlignCenter,
                LayoutAlign = HighchartsStrings.LegLayoutHorizontal
            },
            ChartLegendPosition.Left => new()
            {
                Enabled = true, VerticalAlign = HighchartsStrings.LegVertMiddle, Align = HighchartsStrings.LegAlignLeft, LayoutAlign = HighchartsStrings.LegLayoutVertical
            },
            ChartLegendPosition.Right => new()
            {
                Enabled = true, VerticalAlign = HighchartsStrings.LegVertMiddle, Align = HighchartsStrings.LegAlignRight,
                LayoutAlign = HighchartsStrings.LegLayoutVertical
            },
            ChartLegendPosition.TopRight => new() { Enabled = true, VerticalAlign = HighchartsStrings.LegVertTop, Align = HighchartsStrings.LegAlignRight },
            _ => new()
            {
                Enabled = true, VerticalAlign = HighchartsStrings.LegVertBottom, Align = HighchartsStrings.LegAlignCenter,
                LayoutAlign = HighchartsStrings.LegLayoutHorizontal
            }
        };
    }
}
