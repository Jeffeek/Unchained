using Unchained.Ooxml.Charts;
using Unchained.Ooxml.Drawing;
using Unchained.Xlsx.Drawings;
using Unchained.Xlsx.Extensions.Highcharts.Models;

namespace Unchained.Xlsx.Extensions.Highcharts;

/// <summary>
///     Converts an <see cref="ChartDrawing"/> from an <c>Unchained.Xlsx</c> workbook into
///     a strongly-typed <see cref="HighchartsOptions"/> configuration that serialises
///     cleanly to camelCase JSON via <c>System.Text.Json</c>.
/// </summary>
public interface IHighchartsConverter
{
    /// <summary>
    ///     Converts the given chart drawing into a Highcharts-compatible options model.
    ///     Formula values are read from the chart's underlying data (call
    ///     <c>chart.Workbook?.Recalculate()</c> first to force a recalculation pass).
    /// </summary>
    /// <param name="excelChart">The chart drawing to convert.</param>
    /// <returns>A <see cref="HighchartsOptions"/> ready for JSON serialisation.</returns>
    HighchartsOptions Convert(ChartDrawing excelChart);
}

/// <summary>
///     A sub-parser that processes one section of the chart model and populates the corresponding
///     Highcharts options object. Parsers are sorted by priority so dependent sections run in order.
/// </summary>
public interface IChartSectionParser
{
    /// <summary>Execution priority. Lower values run first.</summary>
    int Priority { get; }

    /// <summary>Converts the chart model section and populates the options.</summary>
    void Configure(HighchartsConverter converter, ChartModel model, HighchartsOptions options);
}

/// <summary>
///     Sorted collection of chart section parsers. Built-in parsers are registered in the converter
///     constructor; users may add custom parsers via <see cref="RegisterParser"/>.
/// </summary>
public sealed class ChartSectionRegistry
{
    private readonly List<IChartSectionParser> _parsers = new();

    /// <summary>Registers a parser into the registry.</summary>
    public void RegisterParser(IChartSectionParser parser) => _parsers.Add(parser);

    /// <summary>
    ///     Returns all parsers sorted by <see cref="IChartSectionParser.Priority"/>.
    ///     Stable sort preserves insertion order among equal priorities.
    /// </summary>
    public IReadOnlyList<IChartSectionParser> SortedParsers => _parsers.OrderBy(p => p.Priority).ToList().AsReadOnly();
}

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
        RegisterParser(new SubtitleParser());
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
        RegisterParser(new CreditsParser());
        RegisterParser(new ExportingParser());
        RegisterParser(new ColorsParser());
    }

    /// <summary>Registers a custom parser at runtime.</summary>
    public void RegisterParser(IChartSectionParser parser) => _registry.RegisterParser(parser);

    /// <summary>Finds the workbook that owns a chart drawing.</summary>
    internal Engine.SpreadsheetDocument? FindWorkbook(ChartModel model) =>
        model.Data.Series.Count > 0
            ? null // Placeholder — workbook reference comes from ChartDrawing.Workbook
            : null;

    /// <inheritdoc />
    public HighchartsOptions Convert(ChartDrawing excelChart)
    {
        var model = excelChart.Chart;

        var options = new HighchartsOptions
        {
            Series = [],
            YAxis = [new YAxisConfig()]
        };

        // Run all parsers in priority order.
        foreach (var parser in _registry.SortedParsers)
            parser.Configure(this, model, options);

        return options;
    }

    // ── Helpers shared by parsers ────────────────────────────────────────

    /// <summary>Maps Excel chart types to their Highcharts string equivalents.</summary>
    internal static string MapChartType(ChartType type) =>
        type switch
        {
            // Column charts
            ChartType.ColumnClustered => "column",
            ChartType.ColumnStacked => "column",
            ChartType.ColumnFullStacked => "column",

            // Bar charts (horizontal)
            ChartType.BarClustered => "bar",
            ChartType.BarStacked => "bar",
            ChartType.BarFullStacked => "bar",

            // Line charts
            ChartType.Line => "line",
            ChartType.LineStacked => "line",
            ChartType.LineFullStacked => "line",
            ChartType.LineWithMarkers => "line",
            ChartType.LineWithMarkersStacked => "line",
            ChartType.LineWithMarkersFullStacked => "line",

            // Pie / Doughnut
            ChartType.Pie => "pie",
            ChartType.PieExploded => "pie",
            ChartType.Doughnut => "doughnut",
            ChartType.DoughnutExploded => "doughnut",

            // Area charts
            ChartType.Area => "area",
            ChartType.AreaStacked => "area",
            ChartType.AreaFullStacked => "area",

            // Scatter
            ChartType.ScatterWithMarkersOnly => "scatter",
            ChartType.ScatterWithStraightLines => "scatter",
            ChartType.ScatterWithSmoothLines => "scatter",
            ChartType.ScatterWithStraightLinesAndMarkers => "scatter",
            ChartType.ScatterWithSmoothLinesAndMarkers => "scatter",

            // Bubble
            ChartType.Bubble => "bubble",

            // Radar (rendered as polar line in Highcharts)
            ChartType.Radar => "line",
            ChartType.RadarWithMarkers => "line",
            ChartType.RadarFilled => "line",

            _ => "line"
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

    /// <summary>Converts an OOXML gradient to a Highcharts gradient config.</summary>
    internal static GradientConfig? MapGradient(GradientFill? gradient, ColorScheme? colorScheme)
    {
        if (gradient is null || gradient.Stops.Count == 0)
            return null;

        var config = new GradientConfig();

        if (gradient.IsLinear)
        {
            var angle = gradient.LinearAngleDegrees;
            var rad = angle * Math.PI / 180.0;
            // OOXML angle: 0=top-to-bottom, 90=left-to-right
            // Highcharts linearGradient: x1,y1 → x2,y2
            config.LinearGradient = new()
            {
                X1 = 0.5 - Math.Sin(rad) * 0.5,
                Y1 = 0.5 - Math.Cos(rad) * 0.5,
                X2 = 0.5 + Math.Sin(rad) * 0.5,
                Y2 = 0.5 + Math.Cos(rad) * 0.5
            };
        }
        else
        {
            config.RadialGradient = new() { Cx = 0.5, Cy = 0.5, R = 0.5 };
        }

        foreach (var stop in gradient.Stops)
        {
            var color = stop.Color.Resolve(colorScheme);
            var r = (color >> 16) & 0xFF;
            var g = (color >> 8) & 0xFF;
            var b = color & 0xFF;
            config.Stops.Add([stop.Position, $"#{r:X2}{g:X2}{b:X2}"]);
        }

        return config;
    }

    /// <summary>
    ///     Detects whether the chart has a secondary axis by inspecting series data labels.
    /// </summary>
    internal static bool DetectSecondaryAxis(ChartModel model) =>
        model.Data.Series.Any(s => s.DataLabels?.Position == "secondary");
}
