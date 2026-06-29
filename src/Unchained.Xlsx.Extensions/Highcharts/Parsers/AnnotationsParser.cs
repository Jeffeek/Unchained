using Unchained.Ooxml.Charts;
using Unchained.Xlsx.Drawings;
using Unchained.Xlsx.Extensions.Highcharts.Models;

namespace Unchained.Xlsx.Extensions.Highcharts;

/// <summary>Maps <c>options.Annotations</c>.</summary>
internal sealed class AnnotationsParser : IChartSectionParser
{
    public int Priority => 41;

    public void Configure(HighchartsConverter converter, ChartModel model, ChartDrawing chartDrawing, HighchartsOptions options)
    {
        // Map annotations from ChartDrawing.Annotations (set via extension method).
        if (chartDrawing.Annotations is Annotations ann && ann.Items.Count > 0)
            options.Annotations = ann;
    }
}
