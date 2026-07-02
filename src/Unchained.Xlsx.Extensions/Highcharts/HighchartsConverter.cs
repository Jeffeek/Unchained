using Unchained.Ooxml.Charts;
using Unchained.Ooxml.Drawing;
using Unchained.Xlsx.Drawings;
using Unchained.Xlsx.Extensions.Highcharts.Models;

namespace Unchained.Xlsx.Extensions.Highcharts;

/// <summary>
///     Maps an <see cref="ChartDrawing"/> to <see cref="HighchartsOptions"/>.
///     Uses a pipeline of registered <see cref="IChartSectionParser"/> instances so each chart
///     section (axes, series, legend, etc.) is processed by its own dedicated converter.
/// </summary>
public class HighchartsConverter : IHighchartsConverter
{
    internal readonly ColorScheme? _colorScheme;
    private readonly ChartSectionRegistry _registry = new();

    /// <summary>
    ///     Creates a converter with the given theme colour scheme (optional).
    ///     When <paramref name="colorScheme"/> is <see langword="null"/> only
    ///     explicitly-set RGB colours on series fills are emitted; theme colours
    ///     are silently skipped.
    /// </summary>
    public HighchartsConverter(ColorScheme? colorScheme = null)
    {
        _colorScheme = colorScheme;

        // Register built-in parsers in priority order.
        RegisterParser(new ChartConfigParser());
        RegisterParser(new TitleParser());
        RegisterParser(new XAxisParser());
        RegisterParser(new YAxisParser());
        RegisterParser(new SeriesParser());
        RegisterParser(new PlotOptionsParser());
        RegisterParser(new LegendParser());
        RegisterParser(new TooltipParser());
        RegisterParser(new DrilldownParser());
        RegisterParser(new AnnotationsParser());
        RegisterParser(new NavigatorParser());
        RegisterParser(new PaneParser());
        RegisterParser(new ColorsParser());
    }

    /// <summary>Registers a custom parser at runtime.</summary>
    public void RegisterParser(IChartSectionParser parser) => _registry.Register(parser);

    public HighchartsOptions Convert(ChartDrawing excelChart)
    {
        var model = excelChart.Chart;

        var options = new HighchartsOptions
        {
            Series = [],
            YAxis = [new YAxisConfig()]
        };

        _registry.Invoke(this, model, excelChart, options);

        return options;
    }

    // ── Helpers shared by parsers ────────────────────────────────────────

    /// <summary>Maps Excel chart types to their Highcharts string equivalents.</summary>
    internal static string MapChartType(ChartType type) =>
        type switch
        {
            // Column charts
            ChartType.ColumnClustered => HighchartsStrings.ChartColumn,
            ChartType.ColumnStacked => HighchartsStrings.ChartColumn,
            ChartType.ColumnFullStacked => HighchartsStrings.ChartColumn,

            // Bar charts (horizontal)
            ChartType.BarClustered => HighchartsStrings.ChartBar,
            ChartType.BarStacked => HighchartsStrings.ChartBar,
            ChartType.BarFullStacked => HighchartsStrings.ChartBar,

            // Line charts
            ChartType.Line => HighchartsStrings.ChartLine,
            ChartType.LineStacked => HighchartsStrings.ChartLine,
            ChartType.LineFullStacked => HighchartsStrings.ChartLine,
            ChartType.LineWithMarkers => HighchartsStrings.ChartLine,
            ChartType.LineWithMarkersStacked => HighchartsStrings.ChartLine,
            ChartType.LineWithMarkersFullStacked => HighchartsStrings.ChartLine,

            // Pie / Doughnut
            ChartType.Pie => HighchartsStrings.ChartPie,
            ChartType.PieExploded => HighchartsStrings.ChartPie,
            ChartType.Doughnut => HighchartsStrings.ChartDoughnut,
            ChartType.DoughnutExploded => HighchartsStrings.ChartDoughnut,

            // Area charts
            ChartType.Area => HighchartsStrings.ChartArea,
            ChartType.AreaStacked => HighchartsStrings.ChartArea,
            ChartType.AreaFullStacked => HighchartsStrings.ChartArea,

            // Scatter
            ChartType.ScatterWithMarkersOnly => HighchartsStrings.ChartScatter,
            ChartType.ScatterWithStraightLines => HighchartsStrings.ChartScatter,
            ChartType.ScatterWithSmoothLines => HighchartsStrings.ChartScatter,
            ChartType.ScatterWithStraightLinesAndMarkers => HighchartsStrings.ChartScatter,
            ChartType.ScatterWithSmoothLinesAndMarkers => HighchartsStrings.ChartScatter,

            // Bubble
            ChartType.Bubble => HighchartsStrings.ChartBubble,

            // Radar (rendered as polar line in Highcharts)
            ChartType.Radar => HighchartsStrings.ChartRadar,
            ChartType.RadarWithMarkers => HighchartsStrings.ChartRadar,
            ChartType.RadarFilled => HighchartsStrings.ChartRadar,

            _ => HighchartsStrings.ChartLine
        };

    /// <summary>Extracts a solid fill colour from a series.</summary>
    internal static string? ExtractColor(FillFormat? fill)
    {
        if (fill is null || fill.Type != FillType.Solid || fill.Solid is null)
            return null;

        var colorSpec = fill.Solid.Color;
        if (colorSpec.Type != ColorSpecType.Rgb)
            return null;

        var argb = colorSpec.Resolve(null!);
        var r = (argb >> 16) & 0xFF;
        var g = (argb >> 8) & 0xFF;
        var b = argb & 0xFF;

        return $"#{r:X2}{g:X2}{b:X2}";
    }

    /// <summary>
    ///     Detects whether the chart has a secondary axis by inspecting series data labels.
    /// </summary>
    internal static bool DetectSecondaryAxis(ChartModel model) =>
        model.Data.Series.Any(s => s.DataLabels?.Position == "secondary");
}
