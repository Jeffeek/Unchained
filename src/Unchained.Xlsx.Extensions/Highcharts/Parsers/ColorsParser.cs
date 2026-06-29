using Unchained.Ooxml.Charts;
using Unchained.Xlsx.Drawings;
using Unchained.Xlsx.Extensions.Highcharts.Models;

namespace Unchained.Xlsx.Extensions.Highcharts;

/// <summary>Maps <c>options.Colors</c> — the global series color palette.</summary>
internal sealed class ColorsParser : IChartSectionParser
{
    public int Priority => 100;

    public void Configure(HighchartsConverter converter, ChartModel model, ChartDrawing chartDrawing, HighchartsOptions options)
    {
        // Default palette if no explicit colors are set.
        options.Colors =
        [
            "#001489", "#3343a1", "#6672b8", "#99a1d0", "#ccd0e7",
            "#2D4B84", "#cdd5e7", "#425D90", "#C0C9DA", "#576F9D",
            "#D5DBE6", "#6C81A8", "#8193B5", "#96A5C1", "#ABB7CE",
            "#EAEDF2", "#2b384e", "#85514c", "#d7b0de", "#ef7dbf", "#523585"
        ];
    }
}
