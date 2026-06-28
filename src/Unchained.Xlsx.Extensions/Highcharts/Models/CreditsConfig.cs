namespace Unchained.Xlsx.Extensions.Highcharts.Models;

/// <summary>
///     Credits configuration.
/// </summary>
public class CreditsConfig
{
    /// <summary>Whether credits are shown. Default <c>true</c>.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Credits text (default "Highcharts.com").</summary>
    public string? Text { get; set; }

    /// <summary>Credits href URL.</summary>
    public string? Href { get; set; }

    /// <summary>Credits position.</summary>
    public PositionConfig? Position { get; set; }

    /// <summary>Credits style (font family, size, color, etc.).</summary>
    public StyleConfig? Style { get; set; }
}

/// <summary>Position configuration for credits and other anchored items.</summary>
public class PositionConfig
{
    /// <summary>Horizontal alignment: "left", "center", "right".</summary>
    public string? Align { get; set; }

    /// <summary>Vertical alignment: "top", "middle", "bottom".</summary>
    public string? VerticalAlign { get; set; }

    /// <summary>X offset in pixels.</summary>
    public double? X { get; set; }

    /// <summary>Y offset in pixels.</summary>
    public double? Y { get; set; }
}
