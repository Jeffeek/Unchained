namespace Unchained.Xlsx.Extensions.Highcharts.Models;

/// <summary>
///     Drilldown configuration. Maps parent series to drilldown child series.
/// </summary>
public class Drilldown
{
    /// <summary>
    ///     Active-series style when a series is drilled into.
    /// </summary>
    public DrilldownSeriesStyle? ActiveSeriesStyle { get; set; }

    /// <summary>
    ///     Active-axis style when a series is drilled into.
    /// </summary>
    public DrilldownAxisStyle? ActiveAxisStyle { get; set; }

    /// <summary>
    ///     Drilldown series keyed by parent series name.
    /// </summary>
    public Dictionary<string, List<DrilldownSeries>> Series { get; set; } = new();
}

/// <summary>
///     A drilldown series linked to a parent series.
/// </summary>
public class DrilldownSeries
{
    /// <summary>The name of the parent series to link to.</summary>
    public string? ParentSeriesName { get; set; }

    /// <summary>The name of the child worksheet containing drilldown data.</summary>
    public string? ChildSheetName { get; set; }

    /// <summary>The title shown when drilling into this series.</summary>
    public string? Title { get; set; }

    /// <summary>Data series for the drilldown level.</summary>
    public List<SeriesConfig> Data { get; set; } = new();
}

/// <summary>Style for an active drilldown series.</summary>
public class DrilldownSeriesStyle
{
    /// <summary>Series color when active.</summary>
    public string? Color { get; set; }

    /// <summary>Border color when active.</summary>
    public string? BorderColor { get; set; }

    /// <summary>Opacity when active.</summary>
    public double? Opacity { get; set; }
}

/// <summary>Style for an active drilldown axis.</summary>
public class DrilldownAxisStyle
{
    /// <summary>Axis title text when active.</summary>
    public string? Title { get; set; }

    /// <summary>Axis color when active.</summary>
    public string? Color { get; set; }
}
