using Unchained.Ooxml.Charts;
using Unchained.Xlsx.Drawings;
using Unchained.Xlsx.Extensions.Highcharts.Models;

namespace Unchained.Xlsx.Extensions.Highcharts;

/// <summary>Maps <c>options.Series</c> including gradients, data points, and dual-axis routing.</summary>
internal sealed class SeriesParser : IChartSectionParser
{
    public int Priority => 20;

    public void Configure(HighchartsConverter converter, ChartModel model, ChartDrawing chartDrawing, HighchartsOptions options)
    {
        var hasSecondary = HighchartsConverter.DetectSecondaryAxis(model);

        foreach (var series in model.Data.Series)
        {
            var seriesConfig = new SeriesConfig
            {
                Name = string.IsNullOrEmpty(series.Name) ? "Series" : series.Name,
                Type = HighchartsConverter.MapChartType(model.Type),
                Color = HighchartsConverter.ExtractColor(series.Fill),
                YAxis = hasSecondary && series.DataLabels?.Position == "secondary" ? 1 : 0
            };

            // Build data points
            var isBubble = model.Type == ChartType.Bubble;
            var isScatter = model.Type >= ChartType.ScatterWithMarkersOnly && model.Type <= ChartType.ScatterWithSmoothLinesAndMarkers;

            for (var i = 0; i < series.Values.Count; i++)
            {
                var value = series.Values[i];

                if (double.IsNaN(value) || double.IsInfinity(value))
                {
                    seriesConfig.Data.Add(null);
                    continue;
                }

                // Bubble/scatter: build DataPoint with X and Size
                if (isBubble || isScatter)
                {
                    var dp = new DataPoint { Y = value, X = isBubble ? null : (i < series.XValues.Count ? series.XValues[i] : (double?)null) };

                    // Bubble size from XValues index 2+ or a dedicated Size property if available
                    if (isBubble && series.XValues.Count > i)
                        dp.Size = series.XValues[i];

                    seriesConfig.DataPoints.Add(dp);
                }
                else
                {
                    // Simple data point — check for per-point override
                    seriesConfig.Data.Add(value);
                }
            }

            options.Series.Add(seriesConfig);
        }
    }
}
