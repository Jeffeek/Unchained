using Unchained.Pdf.Core;
using Unchained.Pdf.Models;

namespace Unchained.Pdf.Rendering.Proprietary.Rendering;

/// <summary>
///     The part of the graphics state (§8.4) that only painting needs. The transformation matrix, the line width and
///     the text state belong to <see cref="Content.ContentState" />.
/// </summary>
internal sealed record GraphicsState
{
    internal required Mask Clip { get; init; }
    internal PaintColor Fill { get; init; } = PaintColor.Black;
    internal PaintColor Stroke { get; init; } = PaintColor.Black;
    internal double FillAlpha { get; init; } = 1;
    internal double StrokeAlpha { get; init; } = 1;
    internal bool FillOverprint { get; init; }
    internal bool StrokeOverprint { get; init; }
    internal int OverprintMode { get; init; }
    internal string BlendMode { get; init; } = RenderingConstants.BlendNormal;
    internal SoftMask? SoftMask { get; init; }
    internal int LineCap { get; init; }
    internal int LineJoin { get; init; }
    internal double MiterLimit { get; init; } = 10;

    /// <summary>Lengths of dashes and gaps in turn; empty for a solid line.</summary>
    internal double[] Dashes { get; init; } = [];

    internal double DashPhase { get; init; }
    internal int TextMode { get; init; }

    /// <summary>Whether the glyphs of a text object replace each other where they overlap (§9.3.8).</summary>
    internal bool TextKnockout { get; init; } = true;
}

/// <summary>The current colour space and colour. With a pattern, <see cref="Rgb" /> is the colour of an uncoloured one.</summary>
internal sealed record PaintColor(ColorSpaceInfo? Space, (byte R, byte G, byte B) Rgb)
{
    internal static readonly PaintColor Black = new(ColorSpaceInfo.Device(PdfConstants.DeviceGray), default);

    internal bool IsPattern => Space?.Kind == "Pattern";
    internal PdfObject? Pattern { get; init; }

    /// <summary>The components in <see cref="Space" />.</summary>
    internal double[] Values { get; init; } = [];
}

/// <summary>The opacity that a soft mask gives to every pixel (§11.5).</summary>
internal sealed record SoftMask(Mask Values, byte Outside)
{
    internal double At(int x, int y) => (x >= Values.Left && x < Values.Right && y >= Values.Top && y < Values.Bottom ? Values[x, y] : Outside) / 255.0;
}
