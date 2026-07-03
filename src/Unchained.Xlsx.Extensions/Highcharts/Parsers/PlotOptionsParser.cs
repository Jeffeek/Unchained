using Unchained.Ooxml.Charts;
using Unchained.Xlsx.Drawings;
using Unchained.Xlsx.Extensions.Highcharts.Models;

namespace Unchained.Xlsx.Extensions.Highcharts.Parsers;

/// <summary>Maps <c>options.PlotOptions</c> including stacking rules.</summary>
internal sealed class PlotOptionsParser : IChartSectionParser
{
    public int Priority => 21;

    public void Configure(HighchartsConverter converter, ChartModel model, ChartDrawing chartDrawing, HighchartsOptions options)
    {
        var stacking = model.Type switch
        {
            ChartType.ColumnStacked
                or ChartType.BarStacked
                or ChartType.LineStacked
                or ChartType.LineWithMarkersStacked
                or ChartType.AreaStacked => "normal",
            ChartType.ColumnFullStacked
                or ChartType.BarFullStacked
                or ChartType.LineFullStacked
                or ChartType.LineWithMarkersFullStacked
                or ChartType.AreaFullStacked => "percent",
            _ => null
        };

        var baseOptions = new PlotOptionsSeries
        {
            Stacking = stacking,
            Cursor = "pointer",
            ShowInLegend = true,
            States = new()
            {
                Hover = new() { Enabled = true },
                Select = new() { Enabled = true },
                Inactive = new() { Enabled = true }
            },
            DataLabels = new() { Enabled = false }
        };

        options.PlotOptions = new PlotOptions
        {
            Series = baseOptions,
            Area = model.Type is ChartType.Area or ChartType.AreaStacked or ChartType.AreaFullStacked
                ? new PlotOptionsArea
                {
                    Stacking = stacking,
                    Cursor = "pointer",
                    ShowInLegend = true,
                    States = baseOptions.States, DataLabels = baseOptions.DataLabels
                }
                : null,
            Bar = model.Type is ChartType.BarClustered or ChartType.BarStacked or ChartType.BarFullStacked
                ? new PlotOptionsBar
                {
                    Stacking = stacking,
                    Cursor = "pointer",
                    ShowInLegend = true,
                    States = baseOptions.States, DataLabels = baseOptions.DataLabels
                }
                : null,
            Line = model.Type is ChartType.Line or ChartType.LineStacked or ChartType.LineFullStacked or ChartType.LineWithMarkers or ChartType.LineWithMarkersStacked
                or ChartType.LineWithMarkersFullStacked
                ? new PlotOptionsLine
                {
                    Stacking = stacking,
                    Cursor = "pointer",
                    ShowInLegend = true,
                    States = baseOptions.States,
                    DataLabels = baseOptions.DataLabels
                }
                : null,
            Pie = model.Type is ChartType.Pie or ChartType.PieExploded
                ? new PlotOptionsPie
                {
                    AllowPointSelect = true,
                    ShowInLegend = true,
                    States = baseOptions.States,
                    DataLabels = baseOptions.DataLabels
                }
                : null,
            Bubble = model.Type == ChartType.Bubble ? new PlotOptionsBubble() : null,
            Radar = model.Type is ChartType.Radar or ChartType.RadarWithMarkers or ChartType.RadarFilled
                ? new PlotOptionsRadar
                {
                    Cursor = "pointer",
                    ShowInLegend = true,
                    States = baseOptions.States,
                    DataLabels = baseOptions.DataLabels
                }
                : null,
            Scatter = model.Type is ChartType.ScatterWithMarkersOnly or ChartType.ScatterWithStraightLines or ChartType.ScatterWithSmoothLines
                or ChartType.ScatterWithStraightLinesAndMarkers or ChartType.ScatterWithSmoothLinesAndMarkers
                ? new PlotOptionsScatter
                {
                    Cursor = "pointer",
                    ShowInLegend = true,
                    States = baseOptions.States,
                    DataLabels = baseOptions.DataLabels
                }
                : null
        };
    }
}
