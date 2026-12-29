using Shouldly;
using Unchained.Pdf.Models;
using Unchained.Pdf.Rendering.Proprietary.Rendering;
using Xunit;

namespace Unchained.Pdf.Rendering.Tests.UnitTests.Rendering;

/// <summary>
///     Unit tests for <see cref="ShadingMath" /> — the pure, state-free gradient mathematics
///     (axial/radial parametric coordinate).
/// </summary>
public sealed class ShadingMathTests
{
    private static ShadingInfo Axial(bool extendStart = false, bool extendEnd = false) =>
        new(2, [0, 0, 10, 0], extendStart, extendEnd, new byte[256 * 3]);

    private static ShadingInfo Radial(bool extendStart = false, bool extendEnd = false) =>
        new(3, [0, 0, 0, 0, 0, 10], extendStart, extendEnd, new byte[256 * 3]);

    [Fact]
    public void ShadingT_Axial_Start_ReturnsZero()
    {
        ShadingMath.ShadingT(Axial(), 0, 0, out var t).ShouldBeTrue();
        t.ShouldBe(0.0, 0.0001);
    }

    [Fact]
    public void ShadingT_Axial_End_ReturnsOne()
    {
        ShadingMath.ShadingT(Axial(), 10, 0, out var t).ShouldBeTrue();
        t.ShouldBe(1.0, 0.0001);
    }

    [Fact]
    public void ShadingT_Axial_Midpoint_ReturnsHalf()
    {
        ShadingMath.ShadingT(Axial(), 5, 0, out var t).ShouldBeTrue();
        t.ShouldBe(0.5, 0.0001);
    }

    [Fact]
    public void ShadingT_Axial_BeforeStart_NoExtend_ReturnsFalse() =>
        ShadingMath.ShadingT(Axial(), -5, 0, out _).ShouldBeFalse();

    [Fact]
    public void ShadingT_Axial_BeforeStart_WithExtend_ClampsToZero()
    {
        ShadingMath.ShadingT(Axial(true), -5, 0, out var t).ShouldBeTrue();
        t.ShouldBe(0.0);
    }

    [Fact]
    public void ShadingT_Axial_PastEnd_NoExtend_ReturnsFalse() =>
        ShadingMath.ShadingT(Axial(), 20, 0, out _).ShouldBeFalse();

    [Fact]
    public void ShadingT_Axial_PastEnd_WithExtend_ClampsToOne()
    {
        ShadingMath.ShadingT(Axial(extendEnd: true), 20, 0, out var t).ShouldBeTrue();
        t.ShouldBe(1.0);
    }

    [Fact]
    public void ShadingT_Axial_DegenerateAxis_ReturnsZero()
    {
        var sh = new ShadingInfo(2, [5, 5, 5, 5], false, false, new byte[256 * 3]);
        ShadingMath.ShadingT(sh, 5, 5, out var t).ShouldBeTrue();
        t.ShouldBe(0.0);
    }

    [Fact]
    public void ShadingT_Radial_AtOuterRadius_ReturnsOne()
    {
        ShadingMath.ShadingT(Radial(), 10, 0, out var t).ShouldBeTrue();
        t.ShouldBe(1.0, 0.0001);
    }

    [Fact]
    public void ShadingT_Radial_AtCentre_ReturnsZero()
    {
        ShadingMath.ShadingT(Radial(), 0, 0, out var t).ShouldBeTrue();
        t.ShouldBe(0.0, 0.0001);
    }
}
