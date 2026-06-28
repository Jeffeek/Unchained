namespace Unchained.Xlsx.Extensions.Highcharts.Models;

/// <summary>
///     Gradient fill configuration for a series or data point.
/// </summary>
public class GradientConfig
{
    /// <summary>Linear gradient definition.</summary>
    public LinearGradient? LinearGradient { get; set; }

    /// <summary>Radial gradient definition.</summary>
    public RadialGradient? RadialGradient { get; set; }

    /// <summary>Gradient stops: [position, color] pairs.</summary>
    public List<object[]> Stops { get; set; } = new();
}

/// <summary>Linear gradient definition.</summary>
public class LinearGradient
{
    /// <summary>Start X coordinate (0–1).</summary>
    public double X1 { get; set; }

    /// <summary>Start Y coordinate (0–1).</summary>
    public double Y1 { get; set; }

    /// <summary>End X coordinate (0–1).</summary>
    public double X2 { get; set; }

    /// <summary>End Y coordinate (0–1).</summary>
    public double Y2 { get; set; }
}

/// <summary>Radial gradient definition.</summary>
public class RadialGradient
{
    /// <summary>Center X coordinate (0–1).</summary>
    public double Cx { get; set; }

    /// <summary>Center Y coordinate (0–1).</summary>
    public double Cy { get; set; }

    /// <summary>Gradient radius (0–1).</summary>
    public double R { get; set; }
}
