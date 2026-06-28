namespace Unchained.Xlsx.Extensions.Highcharts.Models;

/// <summary>
///     Legend configuration.
/// </summary>
public class LegendConfig
{
    /// <summary>Whether the legend is displayed. Default <c>true</c>.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    ///     Horizontal alignment: <c>"left"</c>, <c>"center"</c>, <c>"right"</c>.
    ///     Maps from the chart's legend position.
    /// </summary>
    public string? Align { get; set; }

    /// <summary>
    ///     Vertical alignment: <c>"top"</c>, <c>"middle"</c>, <c>"bottom"</c>.
    ///     Maps from the chart's legend position.
    /// </summary>
    public string? VerticalAlign { get; set; }

    /// <summary>
    ///     Layout direction: <c>"horizontal"</c> or <c>"vertical"</c>.
    ///     <c>"vertical"</c> is used when the legend is on the left or right.
    /// </summary>
    public string? LayoutAlign { get; set; }

    /// <summary>Legend border color.</summary>
    public string? BorderColor { get; set; }

    /// <summary>Legend border radius in pixels.</summary>
    public double? BorderRadius { get; set; }

    /// <summary>Margin around the legend in pixels.</summary>
    public double? Margin { get; set; }

    /// <summary>Padding inside the legend in pixels.</summary>
    public double? Padding { get; set; }

    /// <summary>Whether the legend floats above the plot area.</summary>
    public bool? Floating { get; set; }
}
