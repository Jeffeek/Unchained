namespace Unchained.Pdf.Rendering.Proprietary.Rendering;

/// <summary>
///     Named constants for the PDF page rasterizer — a geometric tolerance, text-rendering modes, and the colour-space / blend-mode name
///     strings defined by ISO 32000-1. Promoting the repeated and non-obvious literals here
///     keeps <see cref="PageRenderer" /> readable and the values in one auditable place.
/// </summary>
internal static class RenderingConstants
{
    // ── Geometric tolerances ────────────────────────────────────────────────

    /// <summary>Near-zero tolerance for matrix determinant / degeneracy checks.</summary>
    internal const double DeterminantEpsilon = 1e-9;

    // ── Text rendering modes (ISO 32000-1 §9.3.6, the Tr operator) ───────────

    internal const int TextModeFill = 0;
    internal const int TextModeStroke = 1;
    internal const int TextModeFillStroke = 2;
    internal const int TextModeInvisible = 3;
    internal const int TextModeFillClip = 4;
    internal const int TextModeStrokeClip = 5;
    internal const int TextModeFillStrokeClip = 6;
    internal const int TextModeClip = 7;

    // ── Colour-space / blend-mode / soft-mask name strings ───────────────────

    internal const string DeviceGray = "DeviceGray";
    internal const string DeviceRgb = "DeviceRGB";
    internal const string DeviceCmyk = "DeviceCMYK";

    /// <summary>Default blend mode — simple alpha compositing (ISO 32000-1 §11.3.5).</summary>
    internal const string BlendNormal = "Normal";

    /// <summary>The blend modes of §11.3.5; "Compatible" is an old name for "Normal".</summary>
    internal static readonly IReadOnlySet<string> BlendModes = new HashSet<string>
    {
        BlendNormal, "Compatible", "Multiply", "Screen", "Overlay", "Darken", "Lighten", "ColorDodge", "ColorBurn", "HardLight",
        "SoftLight", "Difference", "Exclusion", "Hue", "Saturation", "Color", "Luminosity"
    };

    /// <summary>Soft-mask subtype that derives opacity from rendered luminance.</summary>
    internal const string SoftMaskLuminosity = "Luminosity";
}
