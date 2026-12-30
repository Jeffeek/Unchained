using Unchained.Drawing.Primitives;
using Unchained.Pdf.Content;

namespace Unchained.Pdf.Models;

/// <summary>
///     A resolved color space from a PDF /Resources /ColorSpace entry.
///     Carries enough information for the renderer to convert component values to sRGB.
///     ISO 32000-1 §8.6.
/// </summary>
internal sealed class ColorSpaceInfo
{
    /// <summary>Canonical color space kind name (e.g. "DeviceRGB", "Separation", "ICCBased").</summary>
    public string Kind { get; init; } = PdfConstants.DeviceRgb;

    /// <summary>
    ///     For Separation and DeviceN: the tint transform function that maps component
    ///     values (0–1 each) to the alternate color space. Null for Device/Cal/ICC spaces.
    /// </summary>
    public PdfFunction? TintTransform { get; init; }

    /// <summary>
    ///     For Separation and DeviceN: the alternate color space name after tint transform
    ///     (e.g. "DeviceCMYK", "DeviceRGB"). Used to interpret the function output.
    /// </summary>
    public string AlternateSpace { get; init; } = PdfConstants.DeviceRgb;

    /// <summary>
    ///     For Indexed: the palette lookup table (one entry per index, BaseChannels bytes each).
    /// </summary>
    public byte[]? IndexedLookup { get; init; }

    /// <summary>For Indexed: bytes per palette entry (1 = Gray, 3 = RGB, 4 = CMYK).</summary>
    public int IndexedBaseChannels { get; init; }

    /// <summary>For Indexed: base color space name used by the palette.</summary>
    public string IndexedBaseSpace { get; init; } = PdfConstants.DeviceRgb;

    /// <summary>For CalRGB: gamma [Gr, Gg, Gb] and XYZ matrix [Mxx…Mzz].</summary>
    public double[]? CalRgbGamma { get; init; }

    /// <summary>For CalRGB: 3×3 column-major XYZ matrix.</summary>
    public double[]? CalRgbMatrix { get; init; }

    /// <summary>For CalGray: gamma value.</summary>
    public double CalGrayGamma { get; init; } = 1.0;

    // ── Convenience factories ────────────────────────────────────────────────

    internal static ColorSpaceInfo Device(string name) => new() { Kind = name };

    internal static ColorSpaceInfo Separation(PdfFunction? fn, string alternate) =>
        new() { Kind = PdfConstants.Separation, TintTransform = fn, AlternateSpace = alternate };

    internal static ColorSpaceInfo DeviceN(PdfFunction? fn, string alternate) =>
        new() { Kind = PdfConstants.DeviceN, TintTransform = fn, AlternateSpace = alternate };

    internal static ColorSpaceInfo Indexed(byte[] lookup, int channels, string baseSpace) =>
        new() { Kind = PdfConstants.Indexed, IndexedLookup = lookup, IndexedBaseChannels = channels, IndexedBaseSpace = baseSpace };

    internal static ColorSpaceInfo IccBased(string alternate) =>
        new() { Kind = PdfConstants.IccBased, AlternateSpace = alternate };

    internal static ColorSpaceInfo CalRgb(double[]? gamma, double[]? matrix) =>
        new() { Kind = PdfConstants.CalRgb, CalRgbGamma = gamma, CalRgbMatrix = matrix };

    internal static ColorSpaceInfo CalGrayInfo(double gamma) =>
        new() { Kind = PdfConstants.CalGray, CalGrayGamma = gamma };

    internal static ColorSpaceInfo Lab() => new() { Kind = PdfConstants.Lab, AlternateSpace = PdfConstants.DeviceRgb };

    // ── Structure ─────────────────────────────────────────────────────────────

    /// <summary>The full alternate or base space, when it is more than the device space named by the other properties.</summary>
    internal ColorSpaceInfo? Base { get; init; }

    /// <summary>The profile of an ICCBased space; null when it is damaged, or does what the alternate space does anyway.</summary>
    internal IccProfile? Profile { get; init; }

    /// <summary>The colorant names of a Separation or DeviceN space.</summary>
    internal IReadOnlyList<string> Colorants { get; init; } = [];

    /// <summary>The highest index of an Indexed space.</summary>
    internal int HighestIndex { get; init; } = 255;

    /// <summary>The /Range of a Lab space: the limits of a* and b*.</summary>
    internal double[] LabRange { get; init; } = [-100, 100, -100, 100];

    /// <summary>The /WhitePoint of a CalRGB space.</summary>
    internal double[]? WhitePoint { get; init; }

    /// <summary>Number of values that make up a colour.</summary>
    internal int Components => Kind switch
    {
        PdfConstants.DeviceCmyk => 4,
        PdfConstants.DeviceGray or PdfConstants.CalGray or PdfConstants.Indexed or PdfConstants.Separation => 1,
        PdfConstants.DeviceN => Math.Max(1, Colorants.Count),
        PdfConstants.IccBased => (Base ?? Device(AlternateSpace)).Components,
        _ => 3
    };

    /// <summary>A Separation or DeviceN space without a visible colorant leaves no marks (§8.6.6.4).</summary>
    internal bool IsInvisible => Colorants.Count > 0 && Colorants.All(static c => c == "None");

    /// <summary>The colour after the space is selected (§8.6.8).</summary>
    internal double[] InitialColor => Kind switch
    {
        PdfConstants.DeviceCmyk => [0, 0, 0, 1],
        PdfConstants.IccBased => (Base ?? Device(AlternateSpace)).InitialColor,
        PdfConstants.Separation or PdfConstants.DeviceN => [.. Enumerable.Repeat(1.0, Components)],
        PdfConstants.Lab => [0, Math.Clamp(0, LabRange[0], LabRange[1]), Math.Clamp(0, LabRange[2], LabRange[3])],
        _ => new double[Components]
    };

    /// <summary>The /Decode array that an image in this space has by default (§8.9.5.2, Table 90).</summary>
    internal double[] DefaultDecode(int bitsPerComponent) => Kind switch
    {
        PdfConstants.Indexed => [0, (1 << bitsPerComponent) - 1],
        PdfConstants.Lab => [0, 100, .. LabRange],
        _ => [.. Enumerable.Range(0, 2 * Components).Select(static i => (double)(i % 2))]
    };

    // ── Conversion ────────────────────────────────────────────────────────────

    /// <summary>
    ///     Converts <paramref name="components" /> to sRGB. <paramref name="cmyk" /> replaces the plain
    ///     DeviceCMYK conversion of §10.3.5.
    /// </summary>
    public (byte R, byte G, byte B) ToRgb(double[] components, PdfFunction? overrideFn = null, Func<double, double, double, double, (double R, double G, double B)>? cmyk = null)
    {
        static byte B255(double v) => ColorMath.ToByteRounded(v);

        // D65 XYZ → linear sRGB → sRGB (IEC 61966-2-1)
        static (byte R, byte G, byte B) XyzToRgb(double x, double y, double z) =>
        (
            B255(ColorMath.LinearToSrgb((ColorConversionConstants.XyzToSRgbM00 * x) + (ColorConversionConstants.XyzToSRgbM01 * y) + (ColorConversionConstants.XyzToSRgbM02 * z))),
            B255(ColorMath.LinearToSrgb((ColorConversionConstants.XyzToSRgbM10 * x) + (ColorConversionConstants.XyzToSRgbM11 * y) + (ColorConversionConstants.XyzToSRgbM12 * z))),
            B255(ColorMath.LinearToSrgb((ColorConversionConstants.XyzToSRgbM20 * x) + (ColorConversionConstants.XyzToSRgbM21 * y) + (ColorConversionConstants.XyzToSRgbM22 * z)))
        );

        switch (Kind)
        {
            case PdfConstants.DeviceGray:
            case PdfConstants.CalGray:
            {
                var v = components.Length > 0 ? components[0] : 0.5;
                // The gamma leads to linear light, which sRGB stores with a gamma of its own.
                if (Kind == PdfConstants.CalGray)
                    v = ColorMath.LinearToSrgb(Math.Pow(Math.Clamp(v, 0, 1), CalGrayGamma));
                var b = B255(v);
                return (b, b, b);
            }

            case PdfConstants.DeviceRgb:
                return components.Length >= 3
                    ? (B255(components[0]), B255(components[1]), B255(components[2]))
                    : ((byte)128, (byte)128, (byte)128);

            case PdfConstants.IccBased when Profile is not null && components.Length >= Profile.Components:
                return Profile.ToRgb(components);

            case PdfConstants.IccBased when Base is not null:
                return Base.ToRgb(components, null, cmyk);

            case PdfConstants.DeviceCmyk:
            case PdfConstants.IccBased when AlternateSpace == PdfConstants.DeviceCmyk:
            {
                if (components.Length < 4)
                    return (128, 128, 128);

                var c = components[0];
                var m = components[1];
                var y = components[2];
                var k = components[3];
                var (r, g, b) = (cmyk ?? ColorMath.CmykToRgb)(c, m, y, k);
                return (B255(r), B255(g), B255(b));
            }

            case PdfConstants.IccBased:
            {
                // Use alternate space for conversion.
                var alt = new ColorSpaceInfo { Kind = AlternateSpace };
                return alt.ToRgb(components, null, cmyk);
            }

            case PdfConstants.Separation:
            case PdfConstants.DeviceN:
            {
                var fn = overrideFn ?? TintTransform;
                if (fn is null)
                    return (128, 128, 128);
                return (Base ?? Device(AlternateSpace)).ToRgb(fn.Eval(components.Length > 0 ? components : [0.5]), null, cmyk);
            }

            case PdfConstants.Indexed:
            {
                if (IndexedLookup is null || components.Length == 0)
                    return (128, 128, 128);

                var idx = (int)Math.Clamp(Math.Round(components[0]), 0, (IndexedLookup.Length / Math.Max(1d, IndexedBaseChannels)) - 1);
                var offset = idx * IndexedBaseChannels;
                if (offset + IndexedBaseChannels > IndexedLookup.Length)
                    return (128, 128, 128);

                var palette = IndexedLookup.AsSpan(offset, IndexedBaseChannels);
                if (Base is { } space)
                {
                    // The bytes cover the range of every component of the base space (§8.6.6.3).
                    var decode = space.DefaultDecode(8);
                    var values = new double[palette.Length];
                    for (var i = 0; i < values.Length; i++)
                        values[i] = decode[2 * i] + (palette[i] / 255.0 * (decode[(2 * i) + 1] - decode[2 * i]));
                    return space.ToRgb(values, null, cmyk);
                }

                return IndexedBaseChannels switch
                {
                    1 => (palette[0], palette[0], palette[0]),
                    3 => (palette[0], palette[1], palette[2]),
                    4 => (B255((1 - (palette[0] / 255.0)) * (1 - (palette[3] / 255.0))),
                        B255((1 - (palette[1] / 255.0)) * (1 - (palette[3] / 255.0))),
                        B255((1 - (palette[2] / 255.0)) * (1 - (palette[3] / 255.0)))),
                    _ => (128, 128, 128)
                };
            }

            case PdfConstants.CalRgb:
            {
                if (components.Length < 3)
                    return (128, 128, 128);
                // Apply gamma then matrix to get CIE XYZ, then convert to sRGB.
                var gamma = CalRgbGamma ?? [1.0, 1.0, 1.0];
                var ar = Math.Pow(Math.Max(0, components[0]), gamma.Length > 0 ? gamma[0] : 1.0);
                var ag = Math.Pow(Math.Max(0, components[1]), gamma.Length > 1 ? gamma[1] : 1.0);
                var ab = Math.Pow(Math.Max(0, components[2]), gamma.Length > 2 ? gamma[2] : 1.0);
                double xr, yg, zb;
                if (CalRgbMatrix is { Length: >= 9 } m)
                {
                    xr = (m[0] * ar) + (m[3] * ag) + (m[6] * ab);
                    yg = (m[1] * ar) + (m[4] * ag) + (m[7] * ab);
                    zb = (m[2] * ar) + (m[5] * ag) + (m[8] * ab);
                }
                else
                {
                    xr = ar;
                    yg = ag;
                    zb = ab;
                }

                if (WhitePoint is [> 0, > 0, > 0])
                {
                    xr *= ColorConversionConstants.D65WhiteX / WhitePoint[0];
                    yg /= WhitePoint[1];
                    zb *= ColorConversionConstants.D65WhiteZ / WhitePoint[2];
                }

                return XyzToRgb(xr, yg, zb);
            }

            case PdfConstants.Lab:
            {
                if (components.Length < 3)
                    return (128, 128, 128);
                // L*a*b* → XYZ D50 → linear sRGB (approximate)
                var lStar = components[0];
                var a = Math.Clamp(components[1], LabRange[0], LabRange[1]);
                var b2 = Math.Clamp(components[2], LabRange[2], LabRange[3]);
                var fy = (lStar + ColorConversionConstants.LabLinearOffsetNumerator) / ColorConversionConstants.LabLinearOffsetDenominator;
                var fx = (a / 500.0) + fy;
                var fz = fy - (b2 / 200.0);
                return XyzToRgb(
                    ColorConversionConstants.D65WhiteX * F(fx),
                    ColorConversionConstants.D65WhiteY * F(fy),
                    ColorConversionConstants.D65WhiteZ * F(fz)
                );

                static double F(double t) => t > ColorConversionConstants.LabCubeRootThreshold
                    ? t * t * t
                    : (t - (ColorConversionConstants.LabLinearOffsetNumerator / ColorConversionConstants.LabLinearOffsetDenominator)) / ColorConversionConstants.LabLinearSlope;
            }

            default:
                return components.Length >= 3
                    ? (B255(components[0]), B255(components[1]), B255(components[2]))
                    : ((byte)128, (byte)128, (byte)128);
        }
    }
}
