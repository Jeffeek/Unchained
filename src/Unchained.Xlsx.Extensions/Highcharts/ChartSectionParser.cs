using Unchained.Ooxml.Charts;
using Unchained.Xlsx.Drawings;
using Unchained.Xlsx.Extensions.Highcharts.Models;

namespace Unchained.Xlsx.Extensions.Highcharts;

/// <summary>
///     A parser that produces one section of a <see cref="HighchartsOptions" /> from a <see cref="ChartModel" />.
///     Parsers run in priority order so dependent sections (e.g. series before drilldown) are processed first.
/// </summary>
public interface IChartSectionParser
{
    /// <summary>Execution priority. Lower values run first.</summary>
    int Priority { get; }

    /// <summary>
    ///     Configure the options from the chart model.
    ///     Implementations may mutate <paramref name="options" /> in place.
    /// </summary>
    void Configure(HighchartsConverter converter, ChartModel model, ChartDrawing chartDrawing, HighchartsOptions options);
}
