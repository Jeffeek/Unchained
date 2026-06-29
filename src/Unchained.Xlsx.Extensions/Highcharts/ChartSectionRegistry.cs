using Unchained.Ooxml.Charts;
using Unchained.Xlsx.Drawings;
using Unchained.Xlsx.Extensions.Highcharts.Models;

namespace Unchained.Xlsx.Extensions.Highcharts;

/// <summary>
///     Ordered registry of section parsers.
///     Provides the core composition mechanism for the converter pipeline.
/// </summary>
internal sealed class ChartSectionRegistry
{
    private readonly List<IChartSectionParser> _parsers = new();

    /// <summary>Adds a parser to the registry. Call before the first conversion.</summary>
    public void Register(IChartSectionParser parser) => _parsers.Add(parser);

    /// <summary>Sorts by priority and invokes each parser in order.</summary>
    public void Invoke(HighchartsConverter converter, ChartModel model, ChartDrawing chartDrawing, HighchartsOptions options)
    {
        var sorted = _parsers.OrderBy(static p => p.Priority).ToList();
        foreach (var parser in sorted)
            parser.Configure(converter, model, chartDrawing, options);
    }
}
