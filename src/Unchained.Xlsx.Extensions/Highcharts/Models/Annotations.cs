namespace Unchained.Xlsx.Extensions.Highcharts.Models;

/// <summary>
///     Annotations for a chart — custom shapes, lines, and labels overlaid on the plot area.
/// </summary>
public class Annotations
{
    /// <summary>List of annotation items.</summary>
    public List<AnnotationItem> Items { get; set; } = new();
}

/// <summary>
///     A single annotation item.
/// </summary>
public class AnnotationItem
{
    /// <summary>Unique identifier for the annotation.</summary>
    public string? Id { get; set; }

    /// <summary>Annotation title.</summary>
    public string? Title { get; set; }

    /// <summary>Shapes in this annotation.</summary>
    public List<ShapeItem> Shapes { get; set; } = new();

    /// <summary>Labels in this annotation.</summary>
    public List<LabelItem> Labels { get; set; } = new();

    /// <summary>
    ///     Points that the annotation is anchored to.
    ///     For data-point annotations, use the series index and data point index.
    /// </summary>
    public List<AnnotationPoint> Points { get; set; } = new();
}

/// <summary>
///     A point that an annotation is anchored to.
/// </summary>
public class AnnotationPoint
{
    /// <summary>Series index in the chart.</summary>
    public int Series { get; set; }

    /// <summary>Data point index within the series.</summary>
    public int X { get; set; }

    /// <summary>Y value of the point.</summary>
    public double? Y { get; set; }

    /// <summary>Category name of the point (for category axes).</summary>
    public string? Category { get; set; }
}

/// <summary>
///     A shape within an annotation.
/// </summary>
public class ShapeItem
{
    /// <summary>Shape type: "rect", "ellipse", "path", "marker".</summary>
    public string? Type { get; set; }

    /// <summary>Shape fill color.</summary>
    public string? Fill { get; set; }

    /// <summary>Shape stroke color.</summary>
    public string? Stroke { get; set; }

    /// <summary>Stroke width in pixels.</summary>
    public double? StrokeWidth { get; set; }

    /// <summary>Corner radius for rectangles.</summary>
    public double? BorderRadius { get; set; }

    /// <summary>
    ///     Path definition (M, L, C, Z commands).
    ///     Used when <see cref="Type" /> is "path".
    /// </summary>
    public string? Path { get; set; }

    /// <summary>Shape width in pixels.</summary>
    public double? Width { get; set; }

    /// <summary>Shape height in pixels.</summary>
    public double? Height { get; set; }

    /// <summary>X position (pixels or percentage).</summary>
    public double? X { get; set; }

    /// <summary>Y position (pixels or percentage).</summary>
    public double? Y { get; set; }
}

/// <summary>
///     A label within an annotation.
/// </summary>
public class LabelItem
{
    /// <summary>Label text content.</summary>
    public string? Text { get; set; }

    /// <summary>Label background color.</summary>
    public string? BackgroundColor { get; set; }

    /// <summary>Label text color.</summary>
    public string? Color { get; set; }

    /// <summary>Label font size in pixels.</summary>
    public double? FontSize { get; set; }

    /// <summary>Label horizontal alignment.</summary>
    public string? Align { get; set; }

    /// <summary>Label vertical alignment.</summary>
    public string? VerticalAlign { get; set; }

    /// <summary>Label X position offset.</summary>
    public double? X { get; set; }

    /// <summary>Label Y position offset.</summary>
    public double? Y { get; set; }

    /// <summary>Border radius for the label background.</summary>
    public double? BorderRadius { get; set; }

    /// <summary>Padding inside the label in pixels.</summary>
    public double? Padding { get; set; }
}
