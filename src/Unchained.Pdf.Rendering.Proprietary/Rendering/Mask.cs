namespace Unchained.Pdf.Rendering.Proprietary.Rendering;

/// <summary>How much of every pixel in a rectangle is covered, 0 to 255; nothing outside. Never changes.</summary>
/// <param name="Left">First column.</param>
/// <param name="Top">First row.</param>
/// <param name="Right">Column after the last one.</param>
/// <param name="Bottom">Row after the last one.</param>
/// <param name="Coverage">The values by row, or null when the whole rectangle is covered.</param>
internal sealed record Mask(int Left, int Top, int Right, int Bottom, byte[]? Coverage = null)
{
    internal static readonly Mask Empty = new(0, 0, 0, 0);

    internal int Width => Right - Left;
    internal int Height => Bottom - Top;
    internal bool IsEmpty => Right <= Left || Bottom <= Top;

    internal byte this[int x, int y] => Coverage is null ? (byte)255 : Coverage[((y - Top) * Width) + x - Left];

    /// <summary>The common part of two rectangles, fully covered.</summary>
    internal Mask Bounds(Mask other)
    {
        var bounds = new Mask(Math.Max(Left, other.Left), Math.Max(Top, other.Top), Math.Min(Right, other.Right), Math.Min(Bottom, other.Bottom));
        return bounds.IsEmpty ? Empty : bounds;
    }

    /// <summary>The smallest rectangle around two fully covered ones.</summary>
    internal Mask Around(Mask other) => IsEmpty ? other
        : other.IsEmpty ? this
        : new Mask(Math.Min(Left, other.Left), Math.Min(Top, other.Top), Math.Max(Right, other.Right), Math.Max(Bottom, other.Bottom));

    internal Mask Intersect(Mask other)
    {
        var bounds = Bounds(other);
        if (bounds.IsEmpty || (Coverage is null && other.Coverage is null))
            return bounds;

        var coverage = new byte[bounds.Width * bounds.Height];
        var i = 0;
        for (var y = bounds.Top; y < bounds.Bottom; y++)
        {
            for (var x = bounds.Left; x < bounds.Right; x++)
                coverage[i++] = (byte)(this[x, y] * other[x, y] / 255);
        }

        return bounds with { Coverage = coverage };
    }
}
