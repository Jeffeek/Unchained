using Unchained.Drawing.Primitives;
using Unchained.Pdf.Models;

namespace Unchained.Pdf.Rendering.Proprietary.Rendering;

/// <summary>
///     Pure, state-free gradient mathematics extracted from <see cref="PageRenderer" />:
///     the parametric shading coordinate (axial/radial) and the device→user-space affine
///     inverse used to map each pixel back to shading space. Kept side-effect-free so the
///     correctness-critical gradient math can be reasoned about and tested in isolation,
///     independent of the renderer's mutable graphics state.
/// </summary>
internal static class ShadingMath
{
    // Computes parametric t∈[0,1] for a user-space point under the shading, applying the
    // extend flags. Returns false when the point is outside a non-extended shading.
    internal static bool ShadingT(
        ShadingInfo sh,
        double x,
        double y,
        out double t
    )
    {
        t = 0;
        if (sh.ShadingType == 2)
        {
            // Axial: project (x,y) onto the axis (x0,y0)->(x1,y1).
            var x0 = sh.Coords[0];
            var y0 = sh.Coords[1];
            var x1 = sh.Coords[2];
            var y1 = sh.Coords[3];
            var dx = x1 - x0;
            var dy = y1 - y0;
            var len2 = (dx * dx) + (dy * dy);
            if (len2 < RenderingConstants.DeterminantEpsilon)
            {
                t = 0;
                return true;
            }

            t = (((x - x0) * dx) + ((y - y0) * dy)) / len2;
        }
        else
            return RadialT(sh, x, y, out t);

        if (t < 0)
        {
            if (!sh.ExtendStart)
                return false;

            t = 0;
        }

        if (t <= 1)
            return true;

        if (!sh.ExtendEnd)
            return false;

        t = 1;

        return true;
    }

    // Inverse of the device→user transform used by PageRenderer.UToPixel (CTM + Y-flip + scale).
    // Returns false when the composed affine is singular.
    internal static bool TryInvertDeviceToUser(
        double[] ctm,
        double scale,
        double pageHeightPt,
        out double[] inv
    )
    {
        inv = Matrix2D.Invert(Matrix2D.Multiply(ctm, [scale, 0, 0, -scale, 0, pageHeightPt * scale])) ?? [];
        return inv.Length > 0;
    }

    // The largest circle through the point wins, because later circles are painted over earlier ones (§8.7.4.5.4).
    private static bool RadialT(ShadingInfo sh, double x, double y, out double t)
    {
        var (x0, y0, r0) = (sh.Coords[0], sh.Coords[1], sh.Coords[2]);
        var (dx, dy, dr) = (sh.Coords[3] - x0, sh.Coords[4] - y0, sh.Coords[5] - r0);
        var (px, py) = (x - x0, y - y0);
        // |p - s·d| = r0 + s·dr, as a·s² - 2·b·s + c = 0.
        var a = (dx * dx) + (dy * dy) - (dr * dr);
        var b = (px * dx) + (py * dy) + (r0 * dr);
        var c = (px * px) + (py * py) - (r0 * r0);
        t = 0;
        if (Math.Abs(a) < RenderingConstants.DeterminantEpsilon)
            return Math.Abs(b) > RenderingConstants.DeterminantEpsilon && Accept(c / (2 * b), out t);

        var root = (b * b) - (a * c);
        if (root < 0)
            return false;

        root = Math.Sqrt(root);
        var (first, second) = ((b + root) / a, (b - root) / a);
        return Accept(Math.Max(first, second), out t) || Accept(Math.Min(first, second), out t);

        bool Accept(double s, out double value)
        {
            value = Math.Clamp(s, 0, 1);
            return r0 + (s * dr) >= 0 && (s >= 0 || sh.ExtendStart) && (s <= 1 || sh.ExtendEnd);
        }
    }

    internal static (double X, double Y) ApplyInv(IReadOnlyList<double> m, double px, double py) =>
        Matrix2D.Transform([.. m], px, py);
}
