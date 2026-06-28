using Unchained.Ooxml.Charts;
using Unchained.Xlsx.Extensions.Highcharts.Models;

namespace Unchained.Xlsx.Extensions.Highcharts;

/// <summary>Maps <c>options.Chart</c>.</summary>
internal sealed class ChartConfigParser : IChartSectionParser
{
    public int Priority => 0;

    public void Configure(HighchartsConverter converter, ChartModel model, HighchartsOptions options)
    {
        options.Chart = new ChartConfig
        {
            Type = HighchartsConverter.MapChartType(model.Type),
            PlotShadow = false,
            PlotBackgroundColor = null,
            PlotBorderWidth = null,
            SpacingTop = 15,
            SpacingBottom = 10,
            SpacingLeft = 10,
            SpacingRight = 10,
            BackgroundColor = null,
            BorderRadius = null,
            BorderWidth = null,
            Style = null
        };
    }
}

/// <summary>Maps <c>options.Title</c>.</summary>
internal sealed class TitleParser : IChartSectionParser
{
    public int Priority => 1;

    public void Configure(HighchartsConverter converter, ChartModel model, HighchartsOptions options)
    {
        options.Title = new TitleConfig
        {
            Text = string.IsNullOrEmpty(model.Title) ? "Untitled Chart" : model.Title,
            Enabled = model.HasTitle
        };
    }
}

/// <summary>Maps <c>options.Subtitle</c>.</summary>
internal sealed class SubtitleParser : IChartSectionParser
{
    public int Priority => 2;

    public void Configure(HighchartsConverter converter, ChartModel model, HighchartsOptions options)
    {
        options.Subtitle = new SubtitleConfig
        {
            Text = string.Empty,
            Align = "left"
        };
    }
}

/// <summary>Maps <c>options.XAxis</c> including datetime detection and gridlines.</summary>
internal sealed class XAxisParser : IChartSectionParser
{
    public int Priority => 10;

    public void Configure(HighchartsConverter converter, ChartModel model, HighchartsOptions options)
    {
        var hasCategories = model.Data.Categories.Count > 0;
        var isDatetime = model.CategoryAxis.NumberFormat is not null
            && (model.CategoryAxis.NumberFormat.Contains("yyyy")
                || model.CategoryAxis.NumberFormat.Contains("mm/dd")
                || model.CategoryAxis.NumberFormat.Contains("dd/mm"));

        options.XAxis = new AxisConfig
        {
            Categories = hasCategories ? [.. model.Data.Categories] : null,
            Type = isDatetime ? "datetime" : null,
            Title = string.IsNullOrEmpty(model.CategoryAxis.Title) ? string.Empty : model.CategoryAxis.Title,
            Min = model.CategoryAxis.Minimum,
            Max = model.CategoryAxis.Maximum,
            MinGridline = model.CategoryAxis.Minimum,
            MaxGridline = model.CategoryAxis.Maximum,
            LineColor = "#000",
            TickColor = "#000",
            LineWidth = 1,
            TickLength = 8,
            TickWidth = 1,
            MinorTickLength = 8,
            MinorTickWidth = 1,
            MinorTickColor = "#000",
            MinPadding = 0,
            MaxPadding = 0,
            StartOnTick = false,
            EndOnTick = null,
            MinorTickInterval = null,
            ScrollableAxisLabel = null,
            Labels = new LabelConfig
            {
                Format = model.CategoryAxis.NumberFormat,
                Rotation = model.CategoryAxis.Position switch { "r" => 45, "b" => 0, _ => null },
                Style = new StyleConfig
                {
                    Color = "#000",
                    FontFamily = "sans-serif",
                    FontSize = "12px",
                    FontWeight = "400",
                    LineHeight = "14px"
                }
            },
            PlotLines = null,
            Scrollbar = null
        };
    }
}

/// <summary>Maps <c>options.YAxis</c> including dual-axis detection.</summary>
internal sealed class YAxisParser : IChartSectionParser
{
    public int Priority => 11;

    public void Configure(HighchartsConverter converter, ChartModel model, HighchartsOptions options)
    {
        var hasSecondary = HighchartsConverter.DetectSecondaryAxis(model);

        // Primary axis
        options.YAxis =
        [
            new YAxisConfig
            {
                Index = 0,
                Title = string.IsNullOrEmpty(model.ValueAxis.Title) ? string.Empty : model.ValueAxis.Title,
                Min = model.ValueAxis.Minimum,
                Max = model.ValueAxis.Maximum,
                MinGridline = model.ValueAxis.Minimum,
                MaxGridline = model.ValueAxis.Maximum,
                Opposite = false,
                LineColor = "#000",
                TickColor = "#000",
                LineWidth = 1,
                TickLength = 8,
                TickWidth = 1,
                MinorTickLength = 8,
                MinorTickWidth = 1,
                MinorTickColor = "#000",
                MinPadding = 0,
                MaxPadding = 0,
                StartOnTick = true,
                EndOnTick = null,
                MinorTickInterval = null,
                Labels = new LabelConfig
                {
                    Format = model.ValueAxis.NumberFormat,
                    Step = model.ValueAxis.MajorUnit.HasValue ? 1 : null,
                    Style = new StyleConfig
                    {
                        Color = "#000",
                        FontFamily = "sans-serif",
                        FontSize = "12px",
                        FontWeight = "400",
                        LineHeight = "14px"
                    }
                },
                PlotLines = [new PlotLine { Value = 0, Color = "#000", Width = 1 }],
                ScrollableAxisLabel = null,
                Scrollbar = new ScrollbarConfig { Enabled = false }
            }
        ];

        if (hasSecondary)
        {
            options.YAxis.Add(new YAxisConfig
            {
                Index = 1,
                Opposite = true,
                Labels = new LabelConfig(),
                Scrollbar = null
            });
        }
    }
}

/// <summary>Maps <c>options.Series</c> including gradients, data points, and dual-axis routing.</summary>
internal sealed class SeriesParser : IChartSectionParser
{
    public int Priority => 20;

    public void Configure(HighchartsConverter converter, ChartModel model, HighchartsOptions options)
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

            // Handle gradient fills
            if (series.Fill?.Gradient is not null)
            {
                seriesConfig.Color = null; // Solid color comes from gradient
                seriesConfig.GradientFill = HighchartsConverter.MapGradient(series.Fill.Gradient, converter._colorScheme);
            }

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

/// <summary>Maps <c>options.PlotOptions</c> including stacking rules.</summary>
internal sealed class PlotOptionsParser : IChartSectionParser
{
    public int Priority => 21;

    public void Configure(HighchartsConverter converter, ChartModel model, HighchartsOptions options)
    {
        var stacking = model.Type switch
        {
            ChartType.ColumnStacked or ChartType.BarStacked or
            ChartType.LineStacked or ChartType.LineWithMarkersStacked or
            ChartType.AreaStacked
                => "normal",
            ChartType.ColumnFullStacked or ChartType.BarFullStacked or
            ChartType.LineFullStacked or ChartType.LineWithMarkersFullStacked or
            ChartType.AreaFullStacked
                => "percent",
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
                ? new PlotOptionsArea { Stacking = stacking, Cursor = "pointer", ShowInLegend = true,
                    States = baseOptions.States, DataLabels = baseOptions.DataLabels }
                : null,
            Bar = model.Type is ChartType.BarClustered or ChartType.BarStacked or ChartType.BarFullStacked
                ? new PlotOptionsBar { Stacking = stacking, Cursor = "pointer", ShowInLegend = true,
                    States = baseOptions.States, DataLabels = baseOptions.DataLabels }
                : null,
            Line = model.Type is ChartType.Line or ChartType.LineStacked or ChartType.LineFullStacked or ChartType.LineWithMarkers or ChartType.LineWithMarkersStacked or ChartType.LineWithMarkersFullStacked
                ? new PlotOptionsLine { Stacking = stacking, Cursor = "pointer", ShowInLegend = true,
                    States = baseOptions.States, DataLabels = baseOptions.DataLabels }
                : null,
            Pie = model.Type is ChartType.Pie or ChartType.PieExploded
                ? new PlotOptionsPie { AllowPointSelect = true, ShowInLegend = true,
                    States = baseOptions.States, DataLabels = baseOptions.DataLabels }
                : null,
            Bubble = model.Type == ChartType.Bubble ? new PlotOptionsBubble() : null,
            Radar = model.Type is ChartType.Radar or ChartType.RadarWithMarkers or ChartType.RadarFilled
                ? new PlotOptionsRadar { Cursor = "pointer", ShowInLegend = true,
                    States = baseOptions.States, DataLabels = baseOptions.DataLabels }
                : null,
            Scatter = model.Type is ChartType.ScatterWithMarkersOnly or ChartType.ScatterWithStraightLines or ChartType.ScatterWithSmoothLines or ChartType.ScatterWithStraightLinesAndMarkers or ChartType.ScatterWithSmoothLinesAndMarkers
                ? new PlotOptionsScatter { Cursor = "pointer", ShowInLegend = true,
                    States = baseOptions.States, DataLabels = baseOptions.DataLabels }
                : null
        };
    }
}

/// <summary>Maps <c>options.Legend</c>.</summary>
internal sealed class LegendParser : IChartSectionParser
{
    public int Priority => 30;

    public void Configure(HighchartsConverter converter, ChartModel model, HighchartsOptions options)
    {
        var legend = model.Legend;

        if (!legend.IsVisible)
        {
            options.Legend = new() { Enabled = false };
            return;
        }

        options.Legend = legend.Position switch
        {
            ChartLegendPosition.Top     => new() { Enabled = true, VerticalAlign = "top", Align = "center", LayoutAlign = "horizontal" },
            ChartLegendPosition.Bottom  => new() { Enabled = true, VerticalAlign = "bottom", Align = "center", LayoutAlign = "horizontal" },
            ChartLegendPosition.Left    => new() { Enabled = true, VerticalAlign = "middle", Align = "left", LayoutAlign = "vertical" },
            ChartLegendPosition.Right   => new() { Enabled = true, VerticalAlign = "middle", Align = "right", LayoutAlign = "vertical" },
            ChartLegendPosition.TopRight => new() { Enabled = true, VerticalAlign = "top", Align = "right" },
            _ => new() { Enabled = true, VerticalAlign = "bottom", Align = "center", LayoutAlign = "horizontal" }
        };
    }
}

/// <summary>Maps <c>options.Tooltip</c>.</summary>
internal sealed class TooltipParser : IChartSectionParser
{
    public int Priority => 31;

    public void Configure(HighchartsConverter converter, ChartModel model, HighchartsOptions options)
    {
        var dataLabels = model.DataLabels;

        options.Tooltip = new Tooltip
        {
            Crosshairs = true,
            Snap = true,
            HeaderFormat = dataLabels.ShowSeriesName ? "<b>{series.name}</b><br/>" : null,
            PointFormat = dataLabels.ShowValue ? "{point.y}" : null,
            Shared = true,
            Outside = true,
            Formatter = null,
            Style = new StyleConfig
            {
                Color = "#000",
                FontFamily = "sans-serif",
                FontSize = "14px",
                FontWeight = "400",
                LineHeight = "18px",
                ZIndex = 1000
            }
        };
    }
}

/// <summary>Maps <c>options.Drilldown</c> using hybrid detection (auto + explicit).</summary>
internal sealed class DrilldownParser : IChartSectionParser
{
    public int Priority => 40;

    public void Configure(HighchartsConverter converter, ChartModel model, HighchartsOptions options)
    {
        var workbook = converter.FindWorkbook(model);
        if (workbook is null) return;

        var drilldown = new Drilldown();
        var detected = DetectDrilldownFromWorkbook(workbook, model);
        var explicitDrilldown = GetExplicitDrilldown(model);

        foreach (var dd in detected.Concat(explicitDrilldown))
        {
            if (dd.ParentSeriesName is not null)
            {
                drilldown.Series.TryAdd(dd.ParentSeriesName, new List<DrilldownSeries>());
                drilldown.Series[dd.ParentSeriesName].Add(dd);
            }
        }

        if (drilldown.Series.Count > 0)
            options.Drilldown = drilldown;
    }

    private static List<DrilldownSeries> DetectDrilldownFromWorkbook(
        Engine.SpreadsheetDocument workbook, ChartModel model)
    {
        var results = new List<DrilldownSeries>();

        foreach (var sheet in workbook.Sheets)
        {
            var sheetName = sheet.Name;

            // Heuristic: "ParentName Detail" or "ParentName-Child" or "ParentName.Child"
            foreach (var parentSeries in model.Data.Series)
            {
                var parentName = parentSeries.Name;
                if (string.IsNullOrEmpty(parentName)) continue;

                if (MatchesNamingConvention(sheetName, parentName))
                {
                    results.Add(new DrilldownSeries
                    {
                        ParentSeriesName = parentName,
                        ChildSheetName = sheetName,
                        Title = sheetName
                    });
                }
            }
        }

        return results;
    }

    private static List<DrilldownSeries> GetExplicitDrilldown(ChartModel model)
    {
        // Placeholder for explicit drilldown configuration via model.DrilldownSeries property.
        // Will be wired when DrilldownSeries is added to ChartModel via partial class.
        return [];
    }

    private static bool MatchesNamingConvention(string sheetName, string parentName)
    {
        // "Parent Detail" — space-separated
        if (sheetName.StartsWith(parentName, StringComparison.OrdinalIgnoreCase)
            && sheetName.Length > parentName.Length
            && char.IsWhiteSpace(sheetName[parentName.Length]))
            return true;

        // "Parent-Child" or "Parent.Child"
        if (sheetName.StartsWith(parentName, StringComparison.OrdinalIgnoreCase)
            && sheetName.Length > parentName.Length)
        {
            var sep = sheetName[parentName.Length];
            return sep == '-' || sep == '.';
        }

        return false;
    }
}

/// <summary>Maps <c>options.Annotations</c>.</summary>
internal sealed class AnnotationsParser : IChartSectionParser
{
    public int Priority => 41;

    public void Configure(HighchartsConverter converter, ChartModel model, HighchartsOptions options)
    {
        // Placeholder — annotations would come from ChartModel.Annotations if present.
        // The OOXML chart model doesn't currently support annotations, but the structure
        // is ready for future extensions (e.g. via partial class on ChartModel).
    }
}

/// <summary>Maps <c>options.Navigator</c>.</summary>
internal sealed class NavigatorParser : IChartSectionParser
{
    public int Priority => 50;

    public void Configure(HighchartsConverter converter, ChartModel model, HighchartsOptions options)
    {
        // Navigator is typically used for time-series charts.
        // Auto-enable if XAxis type is datetime and there are many data points.
        if (options.XAxis?.Type != "datetime" || options.Series.Count == 0)
            return;

        var series = options.Series[0];
        if (series.Data.Count < 10) return;

        options.Navigator = new Navigator
        {
            Series = new SeriesConfig
            {
                Name = "Overview",
                Type = HighchartsConverter.MapChartType(model.Type),
                Color = series.Color,
                Data = series.Data.ToList()
            },
            Height = 60,
            Margin = 20,
            Scrollbar = null
        };
    }
}

/// <summary>Maps <c>options.Pane</c> for polar/radar charts.</summary>
internal sealed class PaneParser : IChartSectionParser
{
    public int Priority => 51;

    public void Configure(HighchartsConverter converter, ChartModel model, HighchartsOptions options)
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

/// <summary>Maps <c>options.Credits</c>.</summary>
internal sealed class CreditsParser : IChartSectionParser
{
    public int Priority => 60;

    public void Configure(HighchartsConverter converter, ChartModel model, HighchartsOptions options)
    {
        options.Credits = new CreditsConfig
        {
            Enabled = false,
            Text = null,
            Href = null,
            Position = null,
            Style = null
        };
    }
}

/// <summary>Maps <c>options.Exporting</c>.</summary>
internal sealed class ExportingParser : IChartSectionParser
{
    public int Priority => 61;

    public void Configure(HighchartsConverter converter, ChartModel model, HighchartsOptions options)
    {
        options.Exporting = new ExportingConfig
        {
            Enabled = false,
            Csv = new ExportingCsvConfig { ItemDelimiter = ";" },
            ChartOptions = new ExportingChartOptionsConfig
            {
                Title = new StyleConfig
                {
                    FontFamily = "sans-serif",
                    FontSize = "20px"
                },
                XAxis = new StyleConfig
                {
                    FontFamily = "sans-serif",
                    FontSize = "12px"
                },
                YAxis = new StyleConfig
                {
                    FontFamily = "sans-serif",
                    FontSize = "12px"
                }
            }
        };
    }
}

/// <summary>Maps <c>options.Colors</c> — the global series color palette.</summary>
internal sealed class ColorsParser : IChartSectionParser
{
    public int Priority => 100;

    public void Configure(HighchartsConverter converter, ChartModel model, HighchartsOptions options)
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
