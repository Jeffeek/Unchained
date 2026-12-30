namespace Unchained.Drawing.Primitives;

/// <summary>
///     Pure colour-component arithmetic shared across the rendering and document assemblies.
///     No image or PDF types — just scalar math — so it belongs in the Drawing layer.
/// </summary>
internal static class ColorMath
{
    /// <summary>
    ///     Naive (non-ICC) DeviceCMYK → DeviceRGB conversion (ISO 32000-1 §8.6.4.4), returning
    ///     components in the [0,1] range. Callers apply their own [0,255] byte conversion so the
    ///     existing rounding/truncation behaviour at each call site is preserved.
    /// </summary>
    internal static (double R, double G, double B) CmykToRgb(
        double c,
        double m,
        double y,
        double k
    ) => ((1 - c) * (1 - k), (1 - m) * (1 - k), (1 - y) * (1 - k));

    /// <summary>Encodes a linear-light component with the sRGB transfer function (IEC 61966-2-1).</summary>
    internal static double LinearToSrgb(double v) => v <= ColorConversionConstants.SRgbGammaThreshold
        ? ColorConversionConstants.SRgbGammaLinearSlope * Math.Max(0, v)
        : (ColorConversionConstants.SRgbGammaScale * Math.Pow(v, 1.0 / ColorConversionConstants.SRgbGammaExponent)) - ColorConversionConstants.SRgbGammaOffset;

    /// <summary>
    ///     Maps a colour component in [0,1] to an 8-bit channel value, rounding to nearest.
    ///     Note: this is the rounding variant; renderer fill colours use a separate truncating
    ///     conversion and must not be routed through here.
    /// </summary>
    internal static byte ToByteRounded(double value) =>
        (byte)Math.Clamp((int)Math.Round(value * 255), 0, 255);

    /// <summary>
    ///     Splits a packed 0xAARRGGBB value into its alpha, red, green and blue byte components.
    /// </summary>
    internal static (byte A, byte R, byte G, byte B) UnpackArgb(uint argb) =>
        ((byte)((argb >> 24) & 0xFF),
            (byte)((argb >> 16) & 0xFF),
            (byte)((argb >> 8) & 0xFF),
            (byte)(argb & 0xFF));
}
