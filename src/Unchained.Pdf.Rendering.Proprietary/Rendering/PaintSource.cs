using Unchained.Drawing.Primitives;
using Unchained.Pdf.Content;
using Unchained.Pdf.Engine.PageResources;
using Unchained.Pdf.Models;

namespace Unchained.Pdf.Rendering.Proprietary.Rendering;

/// <summary>Where the colour of a painted pixel comes from. An alpha of 0 leaves the pixel alone.</summary>
internal abstract class PaintSource
{
    internal abstract (byte R, byte G, byte B, double A) this[int x, int y] { get; }

    /// <summary>How much of the pixel the source covers, whatever its opacity. <paramref name="alpha" /> is what the indexer gave.</summary>
    internal virtual double GetShape(int x, int y, double alpha) => alpha;

    /// <summary>The inks behind a colour that the indexer gave.</summary>
    internal virtual (double C, double M, double Y, double K, bool IsGuess) GetInks(int x, int y, (byte R, byte G, byte B) color) => InkPlane.Guess(color);

    internal sealed class Solid((byte R, byte G, byte B, double A) color, double[]? inks = null) : PaintSource
    {
        internal override (byte R, byte G, byte B, double A) this[int x, int y] => color;

        internal override (double C, double M, double Y, double K, bool IsGuess) GetInks(int x, int y, (byte R, byte G, byte B) solid) =>
            inks is null ? base.GetInks(x, y, solid) : (inks[0], inks[1], inks[2], inks[3], false);
    }

    /// <summary>
    ///     A colour that leaves some inks as they are. <paramref name="process" /> replaces the process inks where it has
    ///     a value, and <paramref name="spot" /> shows a spot colour as process inks on top of the others.
    ///     shortcut: a spot colour printed twice gets darker instead of being replaced; needs one plane per spot colour
    /// </summary>
    internal sealed class Overprint(Layer layer, double?[] process, double[]? spot) : PaintSource
    {
        internal override (byte R, byte G, byte B, double A) this[int x, int y]
        {
            get
            {
                var (r, g, b) = ToRgb(GetInks(x, y, default));
                if (!layer.TryGetColor(x, y, out var under) || layer.Inks![x, y] is not { IsGuess: true } guess)
                    return (r, g, b, 1);

                // The inks are a guess, so only the change of the colour counts.
                var before = ToRgb(guess);
                return (Change(under.R, before.R, r), Change(under.G, before.G, g), Change(under.B, before.B, b), 1);
            }
        }

        internal override (double C, double M, double Y, double K, bool IsGuess) GetInks(int x, int y, (byte R, byte G, byte B) color)
        {
            var old = layer.TryGetColor(x, y, out _) ? layer.Inks![x, y] : default;
            return (Mix(0, old.C), Mix(1, old.M), Mix(2, old.Y), Mix(3, old.K), old.IsGuess);
        }

        private double Mix(int i, double old) => 1 - ((1 - (process[i] ?? old)) * (1 - (spot?[i] ?? 0)));

        private static byte Change(byte color, byte before, byte after) => (byte)Math.Clamp(color * Math.Max(after, 1.0) / Math.Max(before, 1.0), 0, 255);

        private static (byte R, byte G, byte B) ToRgb((double C, double M, double Y, double K, bool IsGuess) inks)
        {
            var (r, g, b) = CmykColor.ToRgb(inks.C, inks.M, inks.Y, inks.K);
            return (ColorMath.ToByteRounded(r), ColorMath.ToByteRounded(g), ColorMath.ToByteRounded(b));
        }
    }

    /// <summary>A finished group, a set of pattern cells or a mesh.</summary>
    internal sealed class Painted(Layer layer) : PaintSource
    {
        internal override (byte R, byte G, byte B, double A) this[int x, int y]
        {
            get
            {
                if (x < layer.Bounds.Left || x >= layer.Bounds.Right || y < layer.Bounds.Top || y >= layer.Bounds.Bottom)
                    return default;

                var (r, g, b, a) = layer.GetResult(x, y);
                return (r, g, b, a / 255.0);
            }
        }

        internal override double GetShape(int x, int y, double alpha) =>
            x < layer.Bounds.Left || x >= layer.Bounds.Right || y < layer.Bounds.Top || y >= layer.Bounds.Bottom ? 0 : layer.GetShape(x, y);

        internal override (double C, double M, double Y, double K, bool IsGuess) GetInks(int x, int y, (byte R, byte G, byte B) color) =>
            layer.Inks is null ? base.GetInks(x, y, color) : layer.Inks[x, y];
    }

    /// <summary>One pattern cell, repeated. Used when drawing every cell would take too long.</summary>
    internal sealed class Repeated(Layer cell, double[] toPattern, double xStep, double yStep) : PaintSource
    {
        internal override (byte R, byte G, byte B, double A) this[int x, int y]
        {
            get
            {
                var (column, row) = CellAt(x, y);
                var (r, g, b, a) = cell.GetResult(column, row);
                return (r, g, b, a / 255.0);
            }
        }

        internal override double GetShape(int x, int y, double alpha)
        {
            var (column, row) = CellAt(x, y);
            return cell.GetShape(column, row);
        }

        private (int Column, int Row) CellAt(int x, int y)
        {
            var (px, py) = Matrix2D.Transform(toPattern, x + 0.5, y + 0.5);
            return (Math.Min(cell.Bounds.Width - 1, (int)(((px / xStep) - Math.Floor(px / xStep)) * cell.Bounds.Width)),
                Math.Min(cell.Bounds.Height - 1, (int)(((py / yStep) - Math.Floor(py / yStep)) * cell.Bounds.Height)));
        }
    }

    /// <summary>An axial or radial shading (types 2 and 3).</summary>
    internal sealed class Gradient(ShadingInfo shading, double[] toShading) : PaintSource
    {
        internal override (byte R, byte G, byte B, double A) this[int x, int y]
        {
            get
            {
                var (sx, sy) = Matrix2D.Transform(toShading, x + 0.5, y + 0.5);
                if (!ShadingMath.ShadingT(shading, sx, sy, out var t))
                    return default;

                var (r, g, b) = shading.ColorAt(t);
                return (r, g, b, 1);
            }
        }
    }

    /// <summary>A shading that is a function of the position (type 1).</summary>
    internal sealed class Function(PdfFunction function, ColorSpaceInfo space, double[] toDomain, IReadOnlyList<double> domain) : PaintSource
    {
        internal override (byte R, byte G, byte B, double A) this[int x, int y]
        {
            get
            {
                var (dx, dy) = Matrix2D.Transform(toDomain, x + 0.5, y + 0.5);
                if (dx < domain[0] || dx > domain[1] || dy < domain[2] || dy > domain[3])
                    return default;

                var (r, g, b) = space.ToRgb(function.Eval(dx, dy), null, CmykColor.ToRgb);
                return (r, g, b, 1);
            }
        }
    }

    /// <summary>Limits a shading to its /BBox, and puts its /Background behind it.</summary>
    internal sealed class Framed(PaintSource inner, double[] toShading, double[]? box, (byte R, byte G, byte B)? background) : PaintSource
    {
        internal override (byte R, byte G, byte B, double A) this[int x, int y]
        {
            get
            {
                var (sx, sy) = Matrix2D.Transform(toShading, x + 0.5, y + 0.5);
                var color = box is null || (sx >= box[0] && sx <= box[2] && sy >= box[1] && sy <= box[3]) ? inner[x, y] : default;
                return color.A > 0 || background is not { } back ? color : (back.R, back.G, back.B, 1);
            }
        }
    }

    /// <summary>An image. A pixel shows the average of the samples that it covers.</summary>
    internal sealed class Picture(DecodedImage image, double[] toUnit) : PaintSource
    {
        internal override (byte R, byte G, byte B, double A) this[int x, int y]
        {
            get
            {
                Span<double> color = stackalloc double[3];
                double alpha = 1;
                if (image.Alpha is not null)
                {
                    Span<double> a = stackalloc double[1];
                    // ReSharper disable once BadListLineBreaks
                    Sample(image.Alpha, image.AlphaWidth, image.AlphaHeight, x, y, a);
                    alpha = a[0] / 255;
                }

                if (image.Rgb is null || alpha <= 0)
                    return (0, 0, 0, alpha);

                // ReSharper disable once BadListLineBreaks
                Sample(image.Rgb, image.Width, image.Height, x, y, color);
                return ((byte)(color[0] + 0.5), (byte)(color[1] + 0.5), (byte)(color[2] + 0.5), alpha);
            }
        }

        // A soft mask is opacity, every other mask is shape (§11.6.4.3).
        internal override double GetShape(int x, int y, double alpha) => image.HasSoftMask ? 1 : alpha;

        private void Sample(byte[] data, int width, int height, int x, int y, Span<double> result)
        {
            // The first row of an image is at the top of the unit square.
            var (ux, uy) = Matrix2D.Transform(toUnit, x + 0.5, y + 0.5);
            var halfX = (Math.Abs(toUnit[0]) + Math.Abs(toUnit[2])) * width / 2;
            var halfY = (Math.Abs(toUnit[1]) + Math.Abs(toUnit[3])) * height / 2;
            // An enlarged image keeps its sharp blocks, unless it asks for a smooth transition (§8.9.5.3).
            if (image.Interpolate)
                (halfX, halfY) = (Math.Max(halfX, 0.5), Math.Max(halfY, 0.5));
            var (left, right) = Range(ux * width, halfX, width);
            var (top, bottom) = Range((1 - uy) * height, halfY, height);
            var total = 0.0;
            var channels = result.Length;
            for (var row = (int)top; row < bottom; row++)
            {
                var weightY = Math.Min(bottom, row + 1) - Math.Max(top, row);
                for (var column = (int)left; column < right; column++)
                {
                    var weight = weightY * (Math.Min(right, column + 1) - Math.Max(left, column));
                    total += weight;
                    var i = ((row * width) + column) * channels;
                    for (var c = 0; c < channels; c++)
                        result[c] += weight * data[i + c];
                }
            }

            for (var c = 0; c < channels; c++)
                result[c] /= total;
        }

        // The part of a row or column of samples under a pixel, at least a sliver of one sample.
        private static (double From, double To) Range(double center, double half, int size)
        {
            center = Math.Clamp(center, 0, size);
            var from = Math.Max(0, center - half);
            var to = Math.Min(size, center + half);
            return to - from > 1e-9 ? (from, to) : (Math.Max(0, Math.Min(from, size - 1e-6)), Math.Min(size, Math.Min(from, size - 1e-6) + 1e-6));
        }
    }
}
