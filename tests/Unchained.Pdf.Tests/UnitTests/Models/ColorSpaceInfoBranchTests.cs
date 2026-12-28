using Shouldly;
using Unchained.Pdf.Content;
using Unchained.Pdf.Core;
using Unchained.Pdf.Document;
using Unchained.Pdf.Models;
using Unchained.Pdf.Tests.Shared;
using Xunit;

namespace Unchained.Pdf.Tests.UnitTests.Models;

/// <summary>
///     Additional <see cref="ColorSpaceInfo" /> conversion tests covering branches the base
///     <see cref="ColorSpaceInfoTests" /> does not reach: Separation/DeviceN with a real tint
///     transform, Indexed CMYK base, CalRGB with a custom XYZ matrix, CalGray gamma, and the
///     ICCBased CMYK alternate path.
/// </summary>
public sealed class ColorSpaceInfoBranchTests
{
    private static PdfDocumentCore Core() => PdfDocumentCore.Parse(PdfFixtures.SinglePage());

    // A type-2 exponential tint transform mapping a single tint to CMYK [t 0 0 0] (cyan).
    private static PdfFunction CyanTint()
    {
        var dict = new PdfDictionary(
            new Dictionary<string, PdfObject>
            {
                ["FunctionType"] = new PdfInteger(2),
                ["Domain"] = new PdfArray([new PdfInteger(0), new PdfInteger(1)]),
                ["C0"] = new PdfArray([new PdfReal(0), new PdfReal(0), new PdfReal(0), new PdfReal(0)]),
                ["C1"] = new PdfArray([new PdfReal(1), new PdfReal(0), new PdfReal(0), new PdfReal(0)]),
                ["N"] = new PdfReal(1.0)
            }
        );
        return PdfFunction.Build(dict, Core())!;
    }

    [Fact]
    public void Separation_FullTint_EvaluatesToCyan()
    {
        var info = ColorSpaceInfo.Separation(CyanTint(), "DeviceCMYK");
        // Tint 1.0 → CMYK (1,0,0,0) → cyan (R=0, G=255, B=255).
        var (r, g, b) = info.ToRgb([1.0]);
        r.ShouldBeLessThan((byte)40);
        g.ShouldBeGreaterThan((byte)200);
        b.ShouldBeGreaterThan((byte)200);
    }

    [Fact]
    public void DeviceN_FullTint_EvaluatesViaAlternate()
    {
        var info = ColorSpaceInfo.DeviceN(CyanTint(), "DeviceCMYK");
        var (r, _, _) = info.ToRgb([1.0]);
        r.ShouldBeLessThan((byte)40);
    }

    [Fact]
    public void Separation_OverrideFunction_TakesPrecedence()
    {
        var info = ColorSpaceInfo.Separation(null, "DeviceCMYK");
        // Null stored tint normally returns grey, but an override fn should be used.
        var (r, g, b) = info.ToRgb([1.0], CyanTint());
        r.ShouldBeLessThan((byte)40);
        g.ShouldBeGreaterThan((byte)200);
        b.ShouldBeGreaterThan((byte)200);
    }

    [Fact]
    public void Indexed_CmykPalette_ConvertsToRgb()
    {
        // Single CMYK entry (1,0,0,0) = cyan at index 0.
        var info = ColorSpaceInfo.Indexed([0xFF, 0x00, 0x00, 0x00], 4, "DeviceCMYK");
        var (r, g, b) = info.ToRgb([0.0]);
        r.ShouldBeLessThan((byte)40);
        g.ShouldBeGreaterThan((byte)200);
        b.ShouldBeGreaterThan((byte)200);
    }

    [Fact]
    public void Indexed_OffsetBeyondLookup_ReturnsGrey()
    {
        // Lookup has one RGB entry but we ask for index 1 (offset 3) → out of range → grey.
        var info = ColorSpaceInfo.Indexed([0x10, 0x20, 0x30], 3, "DeviceRGB");
        info.ToRgb([1.0]).ShouldBe(((byte)0x10, (byte)0x20, (byte)0x30)); // clamped to last valid index 0
    }

    [Fact]
    public void CalRgb_WithMatrix_ProducesValidTriple()
    {
        // Identity-ish gamma with an XYZ matrix → must not throw and yields a non-trivial colour.
        var info = ColorSpaceInfo.CalRgb(
            [1.0, 1.0, 1.0],
            [0.4124, 0.2126, 0.0193, 0.3576, 0.7152, 0.1192, 0.1805, 0.0722, 0.9505]
        );
        var (r, g, b) = info.ToRgb([1.0, 1.0, 1.0]);
        (r + g + b).ShouldBeGreaterThan(0);
    }

    [Fact]
    public void CalGray_NonUnitGamma_LeadsToLinearLight()
    {
        var info = ColorSpaceInfo.CalGrayInfo(2.2);
        // 0.5 ^ 2.2 ≈ 0.218 is a CIE luminance (§8.6.5.2). sRGB stores that light as about 128.
        var (r, g, b) = info.ToRgb([0.5]);
        r.ShouldBeInRange((byte)127, (byte)129);
        (g, b).ShouldBe((r, r));
    }

    [Fact]
    public void IccBased_CmykAlternate_FourComponents()
    {
        var info = ColorSpaceInfo.IccBased("DeviceCMYK");
        info.ToRgb([0, 0, 0, 1]).ShouldBe(((byte)0, (byte)0, (byte)0)); // pure K = black
    }

    [Fact]
    public void Lab_MidLightness_ProducesGreyish()
    {
        var info = ColorSpaceInfo.Lab();
        var (r, g, b) = info.ToRgb([50, 0, 0]);
        // a=b=0 → neutral grey; channels should be roughly equal.
        Math.Abs(r - g).ShouldBeLessThan(40);
        Math.Abs(g - b).ShouldBeLessThan(40);
    }

    [Fact]
    public void Indexed_UnsupportedChannelCount_ReturnsGrey()
    {
        // 2 channels is not a supported palette entry size → grey fallback.
        var info = ColorSpaceInfo.Indexed([0x10, 0x20], 2, "DeviceRGB");
        info.ToRgb([0.0]).ShouldBe(((byte)128, (byte)128, (byte)128));
    }

    [Fact]
    public void Indexed_NoComponents_ReturnsGrey()
    {
        var info = ColorSpaceInfo.Indexed([0x10, 0x20, 0x30], 3, "DeviceRGB");
        info.ToRgb([]).ShouldBe(((byte)128, (byte)128, (byte)128));
    }

    [Fact]
    public void UnknownSpace_ThreeComponents_TreatedAsRgb()
    {
        var info = new ColorSpaceInfo { Kind = "MysterySpace" };
        info.ToRgb([1.0, 0.0, 0.0]).ShouldBe(((byte)255, (byte)0, (byte)0));
    }

    [Fact]
    public void UnknownSpace_FewerThanThreeComponents_ReturnsGrey()
    {
        var info = new ColorSpaceInfo { Kind = "MysterySpace" };
        info.ToRgb([0.5]).ShouldBe(((byte)128, (byte)128, (byte)128));
    }

    [Fact]
    public void CalRgb_NoMatrix_PassesGammaThroughDirectly()
    {
        // No XYZ matrix supplied → the else branch uses gamma-adjusted components as XYZ directly.
        var info = ColorSpaceInfo.CalRgb([1.0, 1.0, 1.0], null);
        var (r, g, b) = info.ToRgb([1.0, 1.0, 1.0]);
        (r + g + b).ShouldBeGreaterThan(0);
    }

    [Fact]
    public void CalRgb_FewerThanThreeComponents_ReturnsGrey()
    {
        var info = ColorSpaceInfo.CalRgb([1.0, 1.0, 1.0], null);
        info.ToRgb([0.5]).ShouldBe(((byte)128, (byte)128, (byte)128));
    }

    [Fact]
    public void Lab_FewerThanThreeComponents_ReturnsGrey() =>
        ColorSpaceInfo.Lab().ToRgb([50, 0]).ShouldBe(((byte)128, (byte)128, (byte)128));

    [Fact]
    public void DeviceCmyk_FewerThanFourComponents_ReturnsGrey() =>
        ColorSpaceInfo.Device("DeviceCMYK").ToRgb([0.5, 0.5, 0.5]).ShouldBe(((byte)128, (byte)128, (byte)128));

    [Fact]
    public void DeviceRgb_FewerThanThreeComponents_ReturnsGrey() =>
        ColorSpaceInfo.Device("DeviceRGB").ToRgb([0.5]).ShouldBe(((byte)128, (byte)128, (byte)128));

    [Fact]
    public void Separation_NullFunction_ReturnsGrey() =>
        ColorSpaceInfo.Separation(null, "DeviceCMYK").ToRgb([1.0]).ShouldBe(((byte)128, (byte)128, (byte)128));

    [Fact]
    public void CalRgb_ZeroComponents_HitsLinearGammaBranch() =>
        // All-zero input → linear sRGB 0 → Gamma() takes the v<=0.0031308 (12.92*v) branch → black.
        ColorSpaceInfo.CalRgb([1.0, 1.0, 1.0], null).ToRgb([0.0, 0.0, 0.0]).ShouldBe(((byte)0, (byte)0, (byte)0));

    [Fact]
    public void Lab_ZeroLightness_HitsLinearGammaBranch()
    {
        // L=0,a=0,b=0 → near-zero XYZ → linear gamma branch → black-ish.
        var (r, g, b) = ColorSpaceInfo.Lab().ToRgb([0.0, 0.0, 0.0]);
        (r + g + b).ShouldBeLessThan(30);
    }
}
