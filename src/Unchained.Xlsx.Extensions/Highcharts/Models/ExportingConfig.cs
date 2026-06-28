namespace Unchained.Xlsx.Extensions.Highcharts.Models;

/// <summary>
///     Exporting configuration for the chart.
/// </summary>
public class ExportingConfig
{
    /// <summary>Whether exporting is enabled. Default <c>true</c>.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>CSV export options.</summary>
    public ExportingCsvConfig? Csv { get; set; }

    /// <summary>Nested chart options applied to exported charts.</summary>
    public ExportingChartOptionsConfig? ChartOptions { get; set; }
}

/// <summary>CSV export options.</summary>
public class ExportingCsvConfig
{
    /// <summary>Character separating CSV items (default ",").</summary>
    public string? ItemDelimiter { get; set; }

    /// <summary>Character separating CSV lines (default "\n").</summary>
    public string? LineDelimiter { get; set; }

    /// <summary>Decimal separator for numbers (default ".").</summary>
    public string? DecimalSeparator { get; set; }
}

/// <summary>Chart options applied to exported charts.</summary>
public class ExportingChartOptionsConfig
{
    /// <summary>Title style for exported charts.</summary>
    public StyleConfig? Title { get; set; }

    /// <summary>X-axis labels style for exported charts.</summary>
    public StyleConfig? XAxis { get; set; }

    /// <summary>Y-axis labels style for exported charts.</summary>
    public StyleConfig? YAxis { get; set; }
}
