namespace Unchained.Pdf.Rendering.Proprietary.Rendering;

/// <summary>
///     Shows DeviceCMYK as printed ink looks. The formula of §10.3.5 gives much brighter colours than PDFium, MuPDF and
///     PDFBox, which agree with each other; so the sixteen full mixtures have the colours that those three show, and
///     everything else lies in between.
/// </summary>
internal static class CmykColor
{
    // Index: 8 for cyan + 4 for magenta + 2 for yellow + 1 for black.
    private static readonly (byte R, byte G, byte B)[] Corners =
    [
        (255, 255, 255), (35, 31, 32), (255, 242, 0), (25, 26, 0), (236, 0, 140), (21, 0, 0), (237, 28, 36), (23, 0, 0),
        (0, 174, 239), (0, 5, 36), (0, 166, 80), (0, 5, 0), (46, 48, 146), (0, 0, 0), (54, 54, 57), (0, 0, 0)
    ];

    internal static (double R, double G, double B) ToRgb(double c, double m, double y, double k)
    {
        (c, m, y, k) = (Math.Clamp(c, 0, 1), Math.Clamp(m, 0, 1), Math.Clamp(y, 0, 1), Math.Clamp(k, 0, 1));
        var (r, g, b) = (0.0, 0.0, 0.0);
        for (var i = 0; i < 16; i++)
        {
            var weight = ((i & 8) != 0 ? c : 1 - c) * ((i & 4) != 0 ? m : 1 - m) * ((i & 2) != 0 ? y : 1 - y) * ((i & 1) != 0 ? k : 1 - k);
            r += weight * Corners[i].R;
            g += weight * Corners[i].G;
            b += weight * Corners[i].B;
        }

        return (r / 255, g / 255, b / 255);
    }
}
