using Unchained.Pdf.Core;
using Unchained.Pdf.Document;
using Unchained.Pdf.Engine.PageResources;

namespace Unchained.Pdf.Content;

/// <summary>
///     A PDF function (ISO 32000-1 §7.10): sampled (type 0), exponential (type 2), stitching (type 3) or
///     calculator (type 4). An array of functions with one output each acts as one function.
/// </summary>
internal sealed class PdfFunction
{
    private const int MaxSampledInputs = 8;

    private readonly double[] _domain;
    private readonly Func<double[], double[]> _evaluate;
    private readonly double[]? _range;

    private PdfFunction(double[] domain, double[]? range, Func<double[], double[]> evaluate)
    {
        _domain = domain;
        _range = range;
        _evaluate = evaluate;
    }

    /// <summary>Builds a function; null when it is missing or cannot be used.</summary>
    internal static PdfFunction? Build(PdfObject? obj, PdfDocumentCore core, int depth = 0)
    {
        if (depth > 16)
            return null;

        obj = core.ResolveAny(obj);
        if (obj is PdfArray { Count: > 0 } parts)
        {
            var functions = parts.Elements.Select(f => Build(f, core, depth + 1)).ToArray();
            return functions.Contains(null) ? null : new PdfFunction([], null, x => [.. functions.SelectMany(f => f!.Eval(x))]);
        }

        var dict = (obj as PdfStream)?.Dictionary ?? obj as PdfDictionary;
        if (dict is null)
            return null;

        var domain = Doubles("Domain") is { Length: >= 2 } d ? d : [0, 1];
        var range = Doubles("Range");
        var evaluate = (core.ResolveAny(dict[PdfName.FunctionType]).ReadInt(-1), obj) switch
        {
            (0, PdfStream stream) when range is { Length: >= 2 } => Sampled(
                core.DecodeStream(stream),
                domain,
                range,
                Doubles("Size"),
                core.ResolveAny(dict["BitsPerSample"]).ReadInt(),
                Doubles("Encode"),
                Doubles("Decode")
            ),
            (4, PdfStream stream) when range is { Length: >= 2 } => CalculatorFunction.Parse(core.DecodeStream(stream).Span, range.Length / 2),
            (3, _) => Stitching(),
            (2, _) => Exponential(Doubles("C0") ?? [0], Doubles("C1") ?? [1], core.ResolveAny(dict[PdfName.N]).ReadIntOrReal(1)),
            _ when Doubles("C0") is { } c0 && Doubles("C1") is { } c1 => Exponential(c0, c1, 1),
            _ => null
        };
        return evaluate is null ? null : new PdfFunction(domain, range, evaluate);

        double[]? Doubles(string key) => (core.ResolveAny(dict[key]) as PdfArray)?.Elements.Select(e => core.ResolveAny(e).ReadIntOrReal()).ToArray();

        Func<double[], double[]>? Stitching()
        {
            var functions = (core.ResolveAny(dict["Functions"]) as PdfArray)?.Elements.Select(f => Build(f, core, depth + 1)).OfType<PdfFunction>().ToArray() ?? [];
            var bounds = Doubles("Bounds") ?? [];
            var encode = Doubles("Encode") ?? [];
            return functions.Length == 0
                ? null
                : input =>
                {
                    var x = input[0];
                    var k = 0;
                    while (k < bounds.Length && k < functions.Length - 1 && x >= bounds[k])
                        k++;
                    var low = k == 0 ? domain[0] : bounds[k - 1];
                    var high = k < bounds.Length ? bounds[k] : domain[1];
                    return functions[k].Eval(Interpolate(x, low, high, encode.ElementAtOrDefault(2 * k), (2 * k) + 1 < encode.Length ? encode[(2 * k) + 1] : 1));
                };
        }
    }

    /// <summary>Evaluates the function; inputs are limited to the domain and outputs to the range.</summary>
    internal double[] Eval(params double[] input)
    {
        if (input.Length == 0)
            input = [0];
        if (_domain.Length > 0)
        {
            var limited = new double[Math.Max(1, _domain.Length / 2)];
            for (var i = 0; i < limited.Length; i++)
                limited[i] = Limit(i < input.Length ? input[i] : 0, _domain, i);
            input = limited;
        }

        var result = _evaluate(input);
        for (var i = 0; i < result.Length; i++)
            result[i] = _range is null ? double.IsFinite(result[i]) ? result[i] : 0 : Limit(result[i], _range, i);
        return result;
    }

    private static double Limit(double value, IReadOnlyList<double> limits, int index)
    {
        if ((2 * index) + 1 >= limits.Count)
            return value;

        var (low, high) = (limits[2 * index], limits[(2 * index) + 1]);
        return double.IsNaN(value) || value < low ? low : value > high ? high : value;
    }

    private static double Interpolate(double x, double fromLow, double fromHigh, double toLow, double toHigh) =>
        Math.Abs(fromHigh - fromLow) < 1e-12 ? toLow : toLow + ((x - fromLow) * (toHigh - toLow) / (fromHigh - fromLow));

    private static Func<double[], double[]> Exponential(IReadOnlyCollection<double> c0, IReadOnlyCollection<double> c1, double n) =>
        input =>
        {
            var power = n.Equals(1d) ? input[0] : Math.Pow(input[0], n);
            var result = new double[Math.Max(c0.Count, c1.Count)];
            for (var i = 0; i < result.Length; i++)
            {
                var start = c0.ElementAtOrDefault(i);
                result[i] = start + (power * (c1.ElementAtOrDefault(i) - start));
            }

            return result;
        };

    // Linear interpolation between the samples around the point, in every dimension (§7.10.2).
    private static Func<double[], double[]>? Sampled(
        ReadOnlyMemory<byte> data,
        IReadOnlyList<double> domain,
        double[] range,
        double[]? sizes,
        int bits,
        double[]? encode,
        double[]? decode
    )
    {
        var inputs = domain.Count / 2;
        var outputs = range.Length / 2;
        if (sizes is null || sizes.Length < inputs || inputs > MaxSampledInputs || bits is not (1 or 2 or 4 or 8 or 12 or 16 or 24 or 32) || sizes.Any(static s => s is < 1 or > int.MaxValue))
            return null;

        decode = decode is { } d && d.Length >= range.Length ? d : range;
        var max = Math.Pow(2, bits) - 1;
        return input =>
        {
            Span<double> positions = stackalloc double[inputs];
            for (var i = 0; i < inputs; i++)
            {
                var last = sizes[i] - 1;
                var (low, high) = encode is not null && (2 * i) + 1 < encode.Length ? (encode[2 * i], encode[(2 * i) + 1]) : (0, last);
                positions[i] = Math.Clamp(Interpolate(input[i], domain[2 * i], domain[(2 * i) + 1], low, high), 0, last);
            }

            var result = new double[outputs];
            for (var corner = 0; corner < 1 << inputs; corner++)
            {
                double weight = 1, index = 0, step = 1;
                for (var i = 0; i < inputs; i++)
                {
                    var floor = Math.Floor(positions[i]);
                    var fraction = positions[i] - floor;
                    var upper = ((corner >> i) & 1) != 0;
                    weight *= upper ? fraction : 1 - fraction;
                    index += (floor + (upper ? 1 : 0)) * step;
                    step *= sizes[i];
                }

                if (weight == 0)
                    continue;
                for (var j = 0; j < outputs; j++)
                    result[j] += weight * ReadSample(data.Span, ((index * outputs) + j) * bits, bits);
            }

            for (var j = 0; j < outputs; j++)
                result[j] = Interpolate(result[j], 0, max, decode[2 * j], decode[(2 * j) + 1]);
            return result;
        };
    }

    private static double ReadSample(ReadOnlySpan<byte> data, double position, int bits)
    {
        if (position + bits > data.Length * 8.0)
            return 0;

        var bit = (long)position;
        var value = 0ul;
        for (var i = bit / 8; i <= (bit + bits - 1) / 8; i++)
            value = (value << 8) | data[(int)i];
        return (value >> (int)(7 - ((bit + bits - 1) % 8))) & ((1ul << bits) - 1);
    }
}
