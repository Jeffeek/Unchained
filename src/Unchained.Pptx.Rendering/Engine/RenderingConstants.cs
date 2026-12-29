namespace Unchained.Pptx.Rendering.Engine;

/// <summary>
///     Rendering-specific constants used by <see cref="SlideRasterizer" /> and related helpers.
/// </summary>
internal static class RenderingConstants
{
    // ── DPI and scale ─────────────────────────────────────────────────────────

    /// <summary>
    ///     Points per inch. Used to convert font sizes in points to device pixels:
    ///     <c>pixelSize = fontSizePt * (dpi / PointsPerInch)</c>.
    /// </summary>
    internal const double PointsPerInch = 72.0;

    // ── Chart rendering ───────────────────────────────────────────────────────

    /// <summary>Left axis margin in pixels reserved for value-axis labels.</summary>
    internal const int ChartAxisMarginLeft = 40;

    /// <summary>Bottom margin in pixels reserved for category-axis labels.</summary>
    internal const int ChartAxisMarginBottom = 18;

    // ── Fill / background colours (RGB) ───────────────────────────────────────

    /// <summary>White (255).</summary>
    internal const byte White = 255;

    /// <summary>Muted grey for borders (180).</summary>
    internal const byte BorderMuted = 180;

    /// <summary>Dark grey for axis tick labels (100).</summary>
    internal const byte TextAxis = 100;

    /// <summary>Medium grey for chart labels (80).</summary>
    internal const byte LabelGrey = 80;
}
