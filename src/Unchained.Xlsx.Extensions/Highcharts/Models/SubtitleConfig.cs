namespace Unchained.Xlsx.Extensions.Highcharts.Models;

/// <summary>
///     Subtitle configuration.
/// </summary>
public class SubtitleConfig
{
    /// <summary>Subtitle text.</summary>
    public string? Text { get; set; }

    /// <summary>Horizontal alignment: "left", "center", "right".</summary>
    public string? Align { get; set; }

    /// <summary>Vertical alignment: "top", "middle", "bottom".</summary>
    public string? VerticalAlign { get; set; }

    /// <summary>Subtitle X offset in pixels.</summary>
    public double? X { get; set; }

    /// <summary>Subtitle Y offset in pixels.</summary>
    public double? Y { get; set; }

    /// <summary>Subtitle style (font family, size, color, etc.).</summary>
    public StyleConfig? Style { get; set; }
}
