namespace Unchained.Xlsx.Extensions.Highcharts.Models;

/// <summary>
///     Scrollbar configuration for axes and navigators.
/// </summary>
public class ScrollbarConfig
{
    /// <summary>Whether the scrollbar is enabled. Default <c>true</c>.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Scrollbar width in pixels.</summary>
    public double? Width { get; set; }

    /// <summary>Scrollbar arrow button size in pixels.</summary>
    public double? ButtonBorderWidth { get; set; }

    /// <summary>Scrollbar background color.</summary>
    public string? BackgroundColor { get; set; }

    /// <summary>Scrollbar thumb color.</summary>
    public string? BarBackgroundColor { get; set; }

    /// <summary>Scrollbar button color.</summary>
    public string? ButtonBackgroundColor { get; set; }
}
