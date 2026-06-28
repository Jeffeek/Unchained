namespace Unchained.Xlsx.Extensions.Highcharts.Models;

/// <summary>
///     Global plot options applied to all series.
/// </summary>
public class PlotOptions
{
    /// <summary>Per-series defaults.</summary>
    public PlotOptionsSeries? Series { get; set; }

    /// <summary>Area chart defaults.</summary>
    public PlotOptionsArea? Area { get; set; }

    /// <summary>Bar chart defaults.</summary>
    public PlotOptionsBar? Bar { get; set; }

    /// <summary>Line chart defaults.</summary>
    public PlotOptionsLine? Line { get; set; }

    /// <summary>Pie chart defaults.</summary>
    public PlotOptionsPie? Pie { get; set; }

    /// <summary>Bubble chart defaults.</summary>
    public PlotOptionsBubble? Bubble { get; set; }

    /// <summary>Radar chart defaults.</summary>
    public PlotOptionsRadar? Radar { get; set; }

    /// <summary>Scatter chart defaults.</summary>
    public PlotOptionsScatter? Scatter { get; set; }
}

/// <summary>
///     Per-series defaults within <see cref="PlotOptions"/>.
/// </summary>
public class PlotOptionsSeries
{
    /// <summary>
    ///     Stacking mode: <c>null</c> = no stacking, <c>"normal"</c> = stacked,
    ///     <c>"percent"</c> = 100% stacked.
    /// </summary>
    public string? Stacking { get; set; }

    /// <summary>Mouse cursor style.</summary>
    public string? Cursor { get; set; }

    /// <summary>Whether to show this series in the legend.</summary>
    public bool? ShowInLegend { get; set; }

    /// <summary>Series states (hover, select, inactive).</summary>
    public PlotOptionsStates? States { get; set; }

    /// <summary>Data labels for this series.</summary>
    public PlotOptionsDataLabels? DataLabels { get; set; }
}

/// <summary>Per-series defaults for area charts.</summary>
public class PlotOptionsArea : PlotOptionsSeries { }

/// <summary>Per-series defaults for bar charts.</summary>
public class PlotOptionsBar : PlotOptionsSeries { }

/// <summary>Per-series defaults for line charts.</summary>
public class PlotOptionsLine : PlotOptionsSeries { }

/// <summary>Per-series defaults for pie charts.</summary>
public class PlotOptionsPie
{
    /// <summary>Whether slices are pulled apart (exploded) on hover.</summary>
    public bool AllowPointSelect { get; set; } = true;

    /// <summary>Show percentage in labels.</summary>
    public bool ShowInLegend { get; set; }

    /// <summary>Series states (hover, select, inactive).</summary>
    public PlotOptionsStates? States { get; set; }

    /// <summary>Data labels for this series.</summary>
    public PlotOptionsDataLabels? DataLabels { get; set; }
}

/// <summary>Per-series defaults for bubble charts.</summary>
public class PlotOptionsBubble
{
    /// <summary>Minimum bubble size in pixels.</summary>
    public double? MinSize { get; set; }

    /// <summary>Maximum bubble size in pixels.</summary>
    public double? MaxSize { get; set; }
}

/// <summary>Per-series defaults for radar charts.</summary>
public class PlotOptionsRadar : PlotOptionsLine { }

/// <summary>Per-series defaults for scatter charts.</summary>
public class PlotOptionsScatter : PlotOptionsLine { }

/// <summary>Series states (hover, select, inactive).</summary>
public class PlotOptionsStates
{
    /// <summary>Hover state configuration.</summary>
    public PlotOptionsState Hover { get; set; } = new();

    /// <summary>Select state configuration.</summary>
    public PlotOptionsState Select { get; set; } = new();

    /// <summary>Inactive state configuration.</summary>
    public PlotOptionsState Inactive { get; set; } = new();
}

/// <summary>A single series state.</summary>
public class PlotOptionsState
{
    /// <summary>Whether the state is enabled.</summary>
    public bool Enabled { get; set; } = true;
}

/// <summary>Per-series data labels configuration.</summary>
public class PlotOptionsDataLabels
{
    /// <summary>Whether data labels are enabled.</summary>
    public bool Enabled { get; set; }
}
