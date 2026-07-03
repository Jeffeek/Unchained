using Unchained.Ooxml.Charts;
using Unchained.Xlsx.Drawings;
using Unchained.Xlsx.Extensions.Highcharts.Models;

namespace Unchained.Xlsx.Extensions.Highcharts.Parsers;

/// <summary>Maps <c>options.XAxis</c> including datetime detection and gridlines.</summary>
internal sealed class XAxisParser : IChartSectionParser
{
    public int Priority => 10;

    public void Configure(HighchartsConverter converter, ChartModel model, ChartDrawing chartDrawing, HighchartsOptions options)
    {
        var hasCategories = model.Data.Categories.Count > 0;
        var isDatetime = model.CategoryAxis.NumberFormat is not null &&
                         (model.CategoryAxis.NumberFormat.Contains("yyyy")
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
