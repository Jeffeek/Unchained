namespace Unchained.Xlsx.Extensions.Highcharts.Models;

/// <summary>
///     Chart configuration (type, colors, plot options, etc.).
/// </summary>
public class ChartConfig
{
    /// <summary>The chart type: "column", "line", "bar", "pie", etc.</summary>
    public string Type { get; set; } = string.Empty;

    /// <summary>Background color of the plot area.</summary>
    public string? PlotBackgroundColor { get; set; }

    /// <summary>Width of the plot area border in pixels.</summary>
    public double? PlotBorderWidth { get; set; }

    /// <summary>Whether the plot area is rendered as a shadow.</summary>
    public bool PlotShadow { get; set; }

    /// <summary>Spacing between the chart and the plot area (top, bottom, left, right).</summary>
    public double? SpacingTop { get; set; }
    public double? SpacingBottom { get; set; }
    public double? SpacingLeft { get; set; }
    public double? SpacingRight { get; set; }

    /// <summary>Overall chart background color.</summary>
    public string? BackgroundColor { get; set; }

    /// <summary>Chart border radius in pixels.</summary>
    public double? BorderRadius { get; set; }

    /// <summary>Chart border width in pixels.</summary>
    public double? BorderWidth { get; set; }

    /// <summary>Overall chart style (font family, size, color, etc.).</summary>
    public StyleConfig? Style { get; set; }
}
