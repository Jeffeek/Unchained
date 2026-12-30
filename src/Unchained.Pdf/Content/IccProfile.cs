using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using Unchained.Drawing.Primitives;
using Unchained.Pdf.Core;

namespace Unchained.Pdf.Content;

/// <summary>
///     Converts the colours of an ICC input, display or output profile to sRGB (ICC.1:2010 and earlier versions).
///     Reads curves with a matrix, and look-up tables of the types mft1, mft2 and mAB. The colorimetric table is
///     preferred, since RelativeColorimetric is the default intent (ISO 32000-1 §8.6.5.8).
/// </summary>
internal sealed class IccProfile
{
    // The white point of the connection space, D50.
    private const double WhiteX = 0.9642;
    private const double WhiteZ = 0.8249;
    private const int TagTable = 128;

    private static readonly ConditionalWeakTable<PdfStream, IccProfile> Known = [];

    // Values from 0 to 1 become a colour of the connection space: XYZ, or L*, a* and b*.
    private readonly Func<double[], double[]> _toConnection;
    private readonly bool _isLab;
    private readonly bool _isNeutral;

    private IccProfile(byte[] data)
    {
        Components = Name(data, 16) switch { "GRAY" => 1, "RGB " => 3, PdfConstants.AbbreviatedCmyk => 4, _ => throw new InvalidDataException("unknown colour space") };
        _isLab = Name(data, 20) == "Lab ";
        var tags = new Dictionary<string, (int Start, int Length)>();
        for (var i = 0; i < Int(data, TagTable); i++)
            tags[Name(data, TagTable + 4 + (12 * i))] = (Int(data, TagTable + 8 + (12 * i)), Int(data, TagTable + 12 + (12 * i)));

        if (tags.TryGetValue("A2B1", out var table) || tags.TryGetValue("A2B0", out table))
            _toConnection = ReadTable(data.AsMemory(table.Start, table.Length), Components, _isLab);
        else if (Components == 1)
        {
            _isNeutral = true;
            var curve = ReadCurve(Tag("kTRC").Span, out _);
            _toConnection = _isLab ? v => [100 * curve(v[0]), 0, 0] : v => [WhiteX * curve(v[0]), curve(v[0]), WhiteZ * curve(v[0])];
        }
        else if (Components == 3)
        {
            Func<double, double>[] curves = [ReadCurve(Tag("rTRC").Span, out _), ReadCurve(Tag("gTRC").Span, out _), ReadCurve(Tag("bTRC").Span, out _)];
            double[][] columns = [ReadXyz(Tag("rXYZ").Span), ReadXyz(Tag("gXYZ").Span), ReadXyz(Tag("bXYZ").Span)];
            _isLab = false;
            _toConnection = v =>
            {
                var (r, g, b) = (curves[0](v[0]), curves[1](v[1]), curves[2](v[2]));
                return [.. Enumerable.Range(0, 3).Select(i => (columns[0][i] * r) + (columns[1][i] * g) + (columns[2][i] * b))];
            };
        }
        else
            throw new InvalidDataException("no table");

        IsPlain = Components < 4 && LooksPlain();
        return;

        ReadOnlyMemory<byte> Tag(string name) => tags.TryGetValue(name, out var t) ? data.AsMemory(t.Start, t.Length) : throw new InvalidDataException($"no {name}");
    }

    internal int Components { get; }

    /// <summary>Whether the profile gives the same colours as plain sRGB, or plain grey, to within two steps of 255.</summary>
    internal bool IsPlain { get; }

    /// <summary>The profile in a stream, or null when it is damaged or of a kind that does not describe colours.</summary>
    internal static IccProfile? TryRead(PdfStream stream, Func<ReadOnlyMemory<byte>> decode)
    {
        if (Known.TryGetValue(stream, out var known))
            return known;

        try
        {
            return Known.GetValue(stream, _ => new IccProfile(decode().ToArray()));
        }
        catch (Exception e) when (e is ArgumentException or IndexOutOfRangeException or InvalidDataException or OverflowException or PdfException or NotSupportedException)
        {
            return null;
        }
    }

    internal (byte R, byte G, byte B) ToRgb(double[] components)
    {
        var values = new double[Components];
        for (var i = 0; i < values.Length; i++)
            values[i] = Math.Clamp(components[i], 0, 1);

        var color = _toConnection(values);
        var (x, y, z) = (color[0], color[1], color[2]);
        if (_isLab)
        {
            var fy = (color[0] + ColorConversionConstants.LabLinearOffsetNumerator) / ColorConversionConstants.LabLinearOffsetDenominator;
            (x, y, z) = (WhiteX * Cube(fy + (color[1] / 500)), Cube(fy), WhiteZ * Cube(fy - (color[2] / 200)));
        }

        // Rounding must not tint a grey.
        if (_isNeutral)
            return Compress(y) is var gray ? (gray, gray, gray) : default;

        // From XYZ under D50 to linear sRGB, with the Bradford adaptation built in.
        return (
            Compress((3.1338561 * x) - (1.6168667 * y) - (0.4906146 * z)),
            Compress((-0.9787684 * x) + (1.9161415 * y) + (0.0334540 * z)),
            Compress((0.0719453 * x) - (0.2289914 * y) + (1.4052427 * z))
        );

        static double Cube(double t) => t > 6.0 / 29 ? t * t * t : (t - (ColorConversionConstants.LabLinearOffsetNumerator / ColorConversionConstants.LabLinearOffsetDenominator)) * 3 * 36 / 841;
        static byte Compress(double v) => ColorMath.ToByteRounded(ColorMath.LinearToSrgb(v));
    }

    private bool LooksPlain()
    {
        const int steps = 5;
        for (var i = 0; i < (int)Math.Pow(steps, Components); i++)
        {
            double[] values = Components == 1 ? [i / (steps - 1.0)] : [i % steps / (steps - 1.0), i / steps % steps / (steps - 1.0), i / steps / steps / (steps - 1.0)];
            var (r, g, b) = ToRgb(values);
            ReadOnlySpan<byte> result = [r, g, b];
            for (var c = 0; c < 3; c++)
            {
                if (Math.Abs(result[c] - (values[c % Components] * 255)) > 2.5)
                    return false;
            }
        }

        return true;
    }

    // ── Tags ──────────────────────────────────────────────────────────────────

    private static double[] ReadXyz(ReadOnlySpan<byte> tag) => [Fixed(tag, 8), Fixed(tag, 12), Fixed(tag, 16)];

    // 'curv' or 'para'; both have a clear end, since several of them may follow each other.
    private static Func<double, double> ReadCurve(ReadOnlySpan<byte> tag, out int length)
    {
        if (Name(tag, 0) == "para")
        {
            var type = Short(tag, 8);
            var p = new double[7];
            var count = type switch { 0 => 1, 1 => 3, 2 => 4, 3 => 5, 4 => 7, _ => throw new InvalidDataException("unknown curve") };
            for (var i = 0; i < count; i++)
                p[i] = Fixed(tag, 12 + (4 * i));
            length = 12 + (4 * count);
            var (g, a, b, c, d, e, f) = (p[0], p[1], p[2], p[3], p[4], p[5], p[6]);
            return type switch
            {
                0 => x => Math.Pow(x, g),
                1 => x => x >= -b / a ? Power(x) : 0,
                2 => x => x >= -b / a ? Power(x) + c : c,
                3 => x => x >= d ? Power(x) : c * x,
                _ => x => x >= d ? Power(x) + e : (c * x) + f
            };

            double Power(double x) => Math.Pow(Math.Max(0, (a * x) + b), g);
        }

        if (Name(tag, 0) != "curv")
            throw new InvalidDataException("no curve");

        var points = Int(tag, 8);
        length = checked(12 + (2 * points));
        if (points == 0)
            return static x => x;

        if (points == 1)
        {
            var gamma = Short(tag, 12) / 256.0;
            return x => Math.Pow(x, gamma);
        }

        var values = new double[points];
        for (var i = 0; i < points; i++)
            values[i] = Short(tag, 12 + (2 * i)) / 65535.0;
        return x => Interpolate(values, x);
    }

    private static double Interpolate(double[] values, double x)
    {
        var position = Math.Clamp(x, 0, 1) * (values.Length - 1);
        var i = Math.Min((int)position, values.Length - 2);
        return i < 0 ? values[0] : values[i] + ((values[i + 1] - values[i]) * (position - i));
    }

    private static Func<double[], double[]> ReadTable(ReadOnlyMemory<byte> memory, int inputs, bool isLab)
    {
        var tag = memory.Span;
        var type = Name(tag, 0);
        if (tag[8] != inputs || tag[9] != 3)
            throw new InvalidDataException("wrong number of channels");
        if (type == "mAB ")
            return ReadModernTable(memory, inputs, isLab);
        if (type is not ("mft1" or "mft2"))
            throw new InvalidDataException("unknown table");

        // Bytes, or 16-bit numbers in which 0xFF00 stands for 100 % of L*.
        var isWide = type == "mft2";
        var grid = tag[10];
        var (inputEntries, outputEntries, start) = isWide ? (Short(tag, 48), Short(tag, 50), 52) : (256, 256, 48);
        var input = Enumerable.Range(0, inputs).Select(_ => Take(inputEntries, memory.Span)).ToArray();
        var cube = new Cube(Take(checked((int)Math.Pow(grid, inputs) * 3), memory.Span), [.. Enumerable.Repeat((int)grid, inputs)]);
        var output = Enumerable.Range(0, 3).Select(_ => Take(outputEntries, memory.Span)).ToArray();
        var full = isWide && isLab ? 65535.0 / 65280 : 1;
        return v =>
        {
            for (var i = 0; i < v.Length; i++)
                v[i] = Interpolate(input[i], v[i]);
            var color = cube.Find(v);
            for (var i = 0; i < 3; i++)
                color[i] = Interpolate(output[i], color[i]);
            return Scale(color, isLab, full);
        };

        double[] Take(int count, ReadOnlySpan<byte> data)
        {
            var values = new double[count];
            for (var i = 0; i < count; i++, start += isWide ? 2 : 1)
                values[i] = isWide ? Short(data, start) / 65535.0 : data[start] / 255.0;
            return values;
        }
    }

    // A curves, a grid, M curves, a matrix and B curves, all but the last optional.
    private static Func<double[], double[]> ReadModernTable(ReadOnlyMemory<byte> memory, int inputs, bool isLab)
    {
        var tag = memory.Span;
        var (b, matrix, m, grid, a) = (Int(tag, 12), Int(tag, 16), Int(tag, 20), Int(tag, 24), Int(tag, 28));
        var last = Curves(b, 3)!;
        var middle = Curves(m, 3);
        var first = Curves(a, inputs);
        double[]? numbers = matrix == 0 ? null : [.. Enumerable.Range(0, 12).Select(i => Fixed(memory.Span, matrix + (4 * i)))];
        Cube? cube = null;
        if (grid != 0)
        {
            var sizes = tag.Slice(grid, inputs).ToArray().Select(static s => (int)s).ToArray();
            var isWide = tag[grid + 16] == 2;
            var values = new double[checked(sizes.Aggregate(1, static (x, y) => checked(x * y)) * 3)];
            for (var i = 0; i < values.Length; i++)
                values[i] = isWide ? Short(tag, grid + 20 + (2 * i)) / 65535.0 : tag[grid + 20 + i] / 255.0;
            cube = new Cube(values, sizes);
        }
        else if (inputs != 3)
            throw new InvalidDataException("no grid");

        return v =>
        {
            Apply(first, v);
            var color = cube?.Find(v) ?? v;
            Apply(middle, color);
            if (numbers is not null)
                color = [.. Enumerable.Range(0, 3).Select(i => Math.Clamp((numbers[3 * i] * color[0]) + (numbers[(3 * i) + 1] * color[1]) + (numbers[(3 * i) + 2] * color[2]) + numbers[9 + i], 0, 1))];
            Apply(last, color);
            return Scale(color, isLab, 1);
        };

        static void Apply(Func<double, double>[]? curves, double[] values)
        {
            for (var i = 0; i < curves?.Length; i++)
                values[i] = curves[i](values[i]);
        }

        Func<double, double>[]? Curves(int offset, int count)
        {
            if (offset == 0)
                return null;

            var curves = new Func<double, double>[count];
            for (var i = 0; i < count; i++)
            {
                curves[i] = ReadCurve(memory.Span[offset..], out var length);
                offset += (length + 3) & ~3;
            }

            return curves;
        }
    }

    private static double[] Scale(double[] color, bool isLab, double full)
    {
        if (isLab)
            (color[0], color[1], color[2]) = (color[0] * full * 100, (color[1] * full * 255) - 128, (color[2] * full * 255) - 128);
        else
        {
            for (var i = 0; i < 3; i++)
                color[i] *= 65535.0 / 32768;
        }

        return color;
    }

    /// <summary>Three values for every point of a grid. In between, the closest points count by their distance.</summary>
    private sealed class Cube
    {
        private readonly int[] _sizes;
        private readonly double[] _values;

        internal Cube(double[] values, int[] sizes)
        {
            if (sizes.Any(static s => s < 2))
                throw new InvalidDataException("grid too small");
            (_values, _sizes) = (values, sizes);
        }

        internal double[] Find(double[] position)
        {
            var n = _sizes.Length;
            Span<double> part = stackalloc double[n];
            Span<int> step = stackalloc int[n];
            var origin = 0;
            for (int i = n - 1, width = 3; i >= 0; width *= _sizes[i--])
            {
                var at = Math.Clamp(position[i], 0, 1) * (_sizes[i] - 1);
                var cell = Math.Min((int)at, _sizes[i] - 2);
                (part[i], step[i]) = (at - cell, width);
                origin += cell * width;
            }

            var result = new double[3];
            for (var corner = 0; corner < 1 << n; corner++)
            {
                var (weight, index) = (1.0, origin);
                for (var i = 0; i < n; i++)
                {
                    var isUpper = (corner & (1 << i)) != 0;
                    weight *= isUpper ? part[i] : 1 - part[i];
                    index += isUpper ? step[i] : 0;
                }

                if (weight <= 0)
                    continue;

                for (var c = 0; c < 3; c++)
                    result[c] += weight * _values[index + c];
            }

            return result;
        }
    }

    private static string Name(ReadOnlySpan<byte> data, int at) => System.Text.Encoding.Latin1.GetString(data.Slice(at, 4));
    private static int Int(ReadOnlySpan<byte> data, int at) => BinaryPrimitives.ReadInt32BigEndian(data[at..]);
    private static int Short(ReadOnlySpan<byte> data, int at) => BinaryPrimitives.ReadUInt16BigEndian(data[at..]);
    private static double Fixed(ReadOnlySpan<byte> data, int at) => Int(data, at) / 65536.0;
}
