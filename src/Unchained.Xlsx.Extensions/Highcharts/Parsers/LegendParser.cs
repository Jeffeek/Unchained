using Unchained.Ooxml.Charts;
using Unchained.Xlsx.Drawings;
using Unchained.Xlsx.Extensions.Highcharts.Models;

namespace Unchained.Xlsx.Extensions.Highcharts;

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
            ChartLegendPosition.Top     => new() { Enabled = true, VerticalAlign = "top", Align = "center", LayoutAlign = "horizontal" },
            ChartLegendPosition.Bottom  => new() { Enabled = true, VerticalAlign = "bottom", Align = "center", LayoutAlign = "horizontal" },
            ChartLegendPosition.Left    => new() { Enabled = true, VerticalAlign = "middle", Align = "left", LayoutAlign = "vertical" },
            ChartLegendPosition.Right   => new() { Enabled = true, VerticalAlign = "middle", Align = "right", LayoutAlign = "vertical" },
            ChartLegendPosition.TopRight => new() { Enabled = true, VerticalAlign = "top", Align = "right" },
            _ => new() { Enabled = true, VerticalAlign = "bottom", Align = "center", LayoutAlign = "horizontal" }
        };
    }
}
