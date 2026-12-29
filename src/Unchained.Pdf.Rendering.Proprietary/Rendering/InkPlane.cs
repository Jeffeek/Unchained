namespace Unchained.Pdf.Rendering.Proprietary.Rendering;

/// <summary>
///     The four process inks of every pixel. Only overprinting needs them, since the colour on the screen no longer
///     tells which inks made it (ISO 32000-1 §8.6.7 and §11.7.4.3).
/// </summary>
internal sealed class InkPlane(Mask bounds)
{
    // Cyan, magenta, yellow, black, and whether they are only guessed from an RGB colour.
    private const int Size = 5;

    private readonly byte[] _data = new byte[bounds.Width * bounds.Height * Size];

    internal (double C, double M, double Y, double K, bool IsGuess) this[int x, int y]
    {
        get
        {
            var i = IndexOf(x, y);
            return (_data[i] / 255.0, _data[i + 1] / 255.0, _data[i + 2] / 255.0, _data[i + 3] / 255.0, _data[i + 4] != 0);
        }
    }

    internal void Paint(int x, int y, (double C, double M, double Y, double K, bool IsGuess) inks, double alpha)
    {
        if (alpha <= 0)
            return;

        var pixel = _data.AsSpan(IndexOf(x, y), Size);
        ReadOnlySpan<double> values = [inks.C, inks.M, inks.Y, inks.K];
        for (var i = 0; i < values.Length; i++)
            pixel[i] = (byte)(pixel[i] + (((values[i] * 255) - pixel[i]) * alpha) + 0.5);
        pixel[4] = inks.IsGuess || (alpha < 1 && pixel[4] != 0) ? (byte)1 : (byte)0;
    }

    internal void CopyFrom(InkPlane? other, int x, int y)
    {
        if (other is not null)
            other._data.AsSpan(other.IndexOf(x, y), Size).CopyTo(_data.AsSpan(IndexOf(x, y)));
    }

    /// <summary>Some inks that give about this colour.</summary>
    internal static (double C, double M, double Y, double K, bool IsGuess) Guess((byte R, byte G, byte B) color)
    {
        var black = 1 - (Math.Max(color.R, Math.Max(color.G, color.B)) / 255.0);
        return black >= 1 ? (0, 0, 0, 1, true) : (Ink(color.R), Ink(color.G), Ink(color.B), black, true);

        double Ink(byte light) => 1 - (light / 255.0 / (1 - black));
    }

    private int IndexOf(int x, int y) => (((y - bounds.Top) * bounds.Width) + x - bounds.Left) * Size;
}
