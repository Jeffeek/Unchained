using Unchained.Ooxml.Charts;
using Unchained.Xlsx.Drawings;
using Unchained.Xlsx.Extensions.Highcharts.Models;

namespace Unchained.Xlsx.Extensions.Highcharts;

/// <summary>Maps <c>options.Title</c>.</summary>
internal sealed class TitleParser : IChartSectionParser
{
    public int Priority => 1;

    public void Configure(HighchartsConverter converter, ChartModel model, ChartDrawing chartDrawing, HighchartsOptions options)
    {
        options.Title = new TitleConfig
        {
            Text = string.IsNullOrEmpty(model.Title) ? "Untitled Chart" : model.Title,
            Enabled = model.HasTitle
        };
    }
}
