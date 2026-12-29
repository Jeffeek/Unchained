using Unchained.Drawing;

namespace Unchained.Pdf.Rendering.Proprietary.Rendering;

/// <summary>
///     The page, or a transparency group while it is being painted (§11.3, §11.4). Four bytes per pixel: the colour,
///     not multiplied by the alpha, and the alpha that the group itself has collected.
/// </summary>
internal sealed class Layer
{
    // The colour and alpha under a non-isolated group when it began; null for an isolated group.
    private readonly byte[]? _backdrop;
    private readonly byte[] _data;
    private readonly bool _isKnockout;

    // How much of each pixel the objects cover, whatever their opacity; kept for members of a knockout group (§11.4.6).
    private readonly byte[]? _shape;

    internal Layer(Mask bounds, bool keepsInks = false, bool keepsShape = false)
    {
        Bounds = bounds;
        _data = new byte[bounds.Width * bounds.Height * 4];
        _shape = keepsShape ? new byte[bounds.Width * bounds.Height] : null;
        Inks = keepsInks ? new InkPlane(bounds) : null;
    }

    /// <summary>A transparency group that is going to be painted on <paramref name="parent" />.</summary>
    internal Layer(Mask bounds, Layer parent, bool isIsolated, bool isKnockout, bool keepsInks) : this(bounds, keepsInks)
    {
        _isKnockout = isKnockout;
        if (parent.NeedsShape)
            _shape = new byte[bounds.Width * bounds.Height];
        // In a knockout group every member starts from what the group itself started from (§11.4.6, NOTE 6).
        if (isIsolated || parent is { _isKnockout: true, _backdrop: null })
            return;

        _backdrop = new byte[_data.Length];
        for (var y = bounds.Top; y < bounds.Bottom; y++)
        {
            for (var x = bounds.Left; x < bounds.Right; x++)
            {
                var (from, to) = (parent.IndexOf(x, y), IndexOf(x, y));
                var source = parent._isKnockout ? parent._backdrop! : parent._data;
                source.AsSpan(from, 3).CopyTo(_backdrop.AsSpan(to));
                source.AsSpan(from, 3).CopyTo(_data.AsSpan(to));
                _backdrop[to + 3] = parent._isKnockout ? source[from + 3] : ToByte(parent.AlphaWithBackdrop(from));
                Inks?.CopyFrom(parent.Inks, x, y);
            }
        }
    }

    internal Mask Bounds { get; }

    /// <summary>The inks of a group whose colour space is DeviceCMYK, when something is overprinted; null otherwise.</summary>
    internal InkPlane? Inks { get; }

    /// <summary>Whether the shape of an object counts apart from its opacity.</summary>
    internal bool NeedsShape => _isKnockout || _shape is not null;

    /// <summary>What the objects of a group in a knockout group cover, 0 to 1.</summary>
    internal double GetShape(int x, int y) => (_shape is null ? _data[IndexOf(x, y) + 3] : _shape[IndexOf(x, y) / 4]) / 255.0;

    /// <summary>The colour under the next object; false where nothing was painted yet.</summary>
    internal bool TryGetColor(int x, int y, out (byte R, byte G, byte B) color)
    {
        var i = IndexOf(x, y);
        color = (_data[i], _data[i + 1], _data[i + 2]);
        return AlphaWithBackdrop(i) > 0;
    }

    /// <summary>Paints one pixel. <paramref name="shape" /> is how much of it the object covers.</summary>
    // ReSharper disable BadListLineBreaks
    internal void Paint(int x, int y, (byte R, byte G, byte B) color, double shape, double opacity, string blendMode)
        // ReSharper restore BadListLineBreaks
    {
        var i = IndexOf(x, y);
        var pixel = _data.AsSpan(i, 4);
        var isNormal = blendMode == RenderingConstants.BlendNormal;
        if (_shape is not null)
            _shape[i / 4] = ToByte(Union(_shape[i / 4] / 255.0, shape));
        if (_isKnockout)
        {
            // Every object replaces the earlier ones, to the extent that it covers them (§11.4.6).
            var initial = _backdrop is null ? default : _backdrop.AsSpan(i, 4);
            var under = initial.IsEmpty ? 0 : initial[3] / 255.0;
            var over = Union(under, opacity);
            var before = AlphaWithBackdrop(i) * (1 - shape);
            var total = before + (over * shape);
            var initialColor = initial.IsEmpty ? default : (initial[0], initial[1], initial[2]);
            for (var c = 0; c < 3 && total > 0; c++)
            {
                pixel[c] = Round(
                    ((before * pixel[c]) + (over * shape * Blend(
                        initialColor,
                        under,
                        color,
                        opacity,
                        blendMode,
                        isNormal,
                        c
                    ))) / total
                );
            }

            pixel[3] = ToByte(((1 - shape) * pixel[3] / 255.0) + (shape * opacity));
            return;
        }

        var alpha = shape * opacity;
        if (alpha <= 0)
            return;

        if (alpha < 0.999 || !isNormal)
        {
            var backdrop = (pixel[0], pixel[1], pixel[2]);
            var under = AlphaWithBackdrop(i);
            for (var c = 0; c < 3; c++)
                // ReSharper disable BadListLineBreaks
                pixel[c] = Round(Blend(backdrop, under, color, alpha, blendMode, isNormal, c));
            // ReSharper restore BadListLineBreaks
            pixel[3] = ToByte(Union(pixel[3] / 255.0, alpha));
            return;
        }

        (pixel[0], pixel[1], pixel[2], pixel[3]) = (color.R, color.G, color.B, 255);
    }

    /// <summary>The colour and alpha of the finished group, without the part that its backdrop contributed (§11.4.8).</summary>
    internal (byte R, byte G, byte B, byte A) GetResult(int x, int y)
    {
        var i = IndexOf(x, y);
        var alpha = _data[i + 3];
        if (_backdrop is null || alpha is 0 or 255)
            return (_data[i], _data[i + 1], _data[i + 2], alpha);

        var factor = _backdrop[i + 3] / 255.0 * ((255.0 / alpha) - 1);
        return (Without(0), Without(1), Without(2), alpha);

        byte Without(int c) => Round(_data[i + c] + ((_data[i + c] - _backdrop[i + c]) * factor));
    }

    /// <summary>The colour of the whole layer when it is too small to see.</summary>
    internal (byte R, byte G, byte B, double A) GetAverage()
    {
        var (r, g, b, a) = (0.0, 0.0, 0.0, 0.0);
        for (var i = 0; i < _data.Length; i += 4)
        {
            var alpha = _data[i + 3];
            (r, g, b, a) = (r + (_data[i] * alpha), g + (_data[i + 1] * alpha), b + (_data[i + 2] * alpha), a + alpha);
        }

        return a > 0 ? (Round(r / a), Round(g / a), Round(b / a), a / 255 / (_data.Length / 4d)) : default;
    }

    private int IndexOf(int x, int y) => (((y - Bounds.Top) * Bounds.Width) + x - Bounds.Left) * 4;

    private double AlphaWithBackdrop(int i) => _backdrop is null ? _data[i + 3] / 255.0 : Union(_backdrop[i + 3] / 255.0, _data[i + 3] / 255.0);

    // The basic compositing formula (§11.3.6), for one channel.
    // ReSharper disable BadListLineBreaks
    private static double Blend((byte R, byte G, byte B) backdrop, double under, (byte R, byte G, byte B) source, double alpha, string mode, bool isNormal, int channel)
        // ReSharper restore BadListLineBreaks
    {
        var b = Channel(backdrop, channel);
        var s = Channel(source, channel);
        if (!isNormal && under > 0)
        {
            // ReSharper disable BadListLineBreaks
            RasterBuffer.Blend(mode, backdrop.R, backdrop.G, backdrop.B, source.R, source.G, source.B, 255, out var red, out var green, out var blue);
            // ReSharper restore BadListLineBreaks
            s = ((1 - under) * s) + (under * Channel((red, green, blue), channel));
        }

        var union = Union(under, alpha);
        return union <= 0 ? s : b + ((s - b) * alpha / union);
    }

    private static double Channel((byte R, byte G, byte B) color, int channel) => channel switch { 0 => color.R, 1 => color.G, _ => color.B };
    private static double Union(double a, double b) => a + b - (a * b);
    private static byte ToByte(double value) => Round(value * 255);
    private static byte Round(double value) => (byte)Math.Clamp(value + 0.5, 0, 255);
}
