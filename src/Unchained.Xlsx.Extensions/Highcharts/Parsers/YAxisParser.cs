using Unchained.Ooxml.Charts;
using Unchained.Xlsx.Drawings;
using Unchained.Xlsx.Extensions.Highcharts.Models;

namespace Unchained.Xlsx.Extensions.Highcharts.Parsers;

/// <summary>Maps <c>options.YAxis</c> including dual-axis detection.</summary>
internal sealed class YAxisParser : IChartSectionParser
{
    public int Priority => 11;

    public void Configure(HighchartsConverter converter, ChartModel model, ChartDrawing chartDrawing, HighchartsOptions options)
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
            options.YAxis.Add(
                new YAxisConfig
                {
                    Index = 1,
                    Opposite = true,
                    Labels = new LabelConfig(),
                    Scrollbar = null
                }
            );
        }
    }
}
