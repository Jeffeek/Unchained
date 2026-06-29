using Unchained.Ooxml.Charts;
using Unchained.Xlsx.Drawings;
using Unchained.Xlsx.Extensions.Highcharts.Models;

namespace Unchained.Xlsx.Extensions.Highcharts;

/// <summary>Maps <c>options.Pane</c> for polar/radar charts.</summary>
internal sealed class PaneParser : IChartSectionParser
{
    public int Priority => 51;

    public void Configure(HighchartsConverter converter, ChartModel model, ChartDrawing chartDrawing, HighchartsOptions options)
    {
        // Radar charts in Highcharts are rendered as polar line charts.
        if (model.Type != ChartType.Radar && model.Type != ChartType.RadarWithMarkers
            && model.Type != ChartType.RadarFilled)
            return;

        options.Pane = new Pane
        {
            StartAngle = 0,
            EndAngle = 360,
            InnerRadius = null,
            OuterRadius = null,
            Background = []
        };
    }
}
