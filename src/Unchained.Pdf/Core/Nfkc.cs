using System.IO.Compression;
using System.Text;

namespace Unchained.Pdf.Core;

/// <summary>
///     Unicode normalization form KC with the tables of Unicode 3.2, which passwords need (RFC 4013, RFC 3454 §4).
///     <see cref="string.Normalize()" /> cannot be used: it changes nothing when the application runs in invariant
///     globalization mode, and the same password must open the file everywhere.
/// </summary>
internal static class Nfkc
{
    // Hangul syllables are computed (Unicode Standard Annex #15).
    private const int SyllableBase = 0xAC00;
    private const int LeadBase = 0x1100;
    private const int VowelBase = 0x1161;
    private const int TrailBase = 0x11A7;
    private const int VowelCount = 21;
    private const int TrailCount = 28;
    private const int SyllableCount = 19 * VowelCount * TrailCount;

    private static readonly Lazy<Tables> Data = new(Read);

    private sealed record Tables(Dictionary<int, int[]> Decompositions, Dictionary<int, int> Classes, Dictionary<(int, int), int> Pairs);

    internal static string Normalize(string text)
    {
        if (text.All(char.IsAscii))
            return text;

        var (decompositions, classes, pairs) = Data.Value;
        var points = new List<int>();
        foreach (var rune in text.EnumerateRunes())
        {
            var syllable = rune.Value - SyllableBase;
            if (syllable is >= 0 and < SyllableCount)
            {
                points.Add(LeadBase + (syllable / (VowelCount * TrailCount)));
                points.Add(VowelBase + (syllable / TrailCount % VowelCount));
                if (syllable % TrailCount != 0)
                    points.Add(TrailBase + (syllable % TrailCount));
            }
            else
                points.AddRange(decompositions.GetValueOrDefault(rune.Value) ?? [rune.Value]);
        }

        // Marks go into the order of their classes; equal ones keep theirs.
        for (var i = 1; i < points.Count; i++)
        {
            for (var j = i; j > 0 && Class(points[j]) != 0 && Class(points[j - 1]) > Class(points[j]); j--)
                (points[j - 1], points[j]) = (points[j], points[j - 1]);
        }

        var result = new List<int>(points.Count);
        var starter = -1;
        foreach (var point in points)
        {
            // Between the starter and this character there may only be marks of a lower class.
            var last = result.Count == 0 || starter == result.Count - 1 ? -1 : Class(result[^1]);
            if (starter >= 0 && last < Class(point) && Compose(result[starter], point) is { } composed)
            {
                result[starter] = composed;
                continue;
            }

            if (Class(point) == 0)
                starter = result.Count;
            result.Add(point);
        }

        return string.Concat(result.Select(static p => new Rune(p).ToString()));

        int Class(int point) => classes.GetValueOrDefault(point);

        int? Compose(int first, int second) => (first - LeadBase, second - VowelBase, first - SyllableBase, second - TrailBase) switch
        {
            (>= 0 and < 19, >= 0 and < VowelCount, _, _) => SyllableBase + ((((first - LeadBase) * VowelCount) + second - VowelBase) * TrailCount),
            (_, _, >= 0 and < SyllableCount, > 0 and < TrailCount) when (first - SyllableBase) % TrailCount == 0 => first + second - TrailBase,
            _ => pairs.TryGetValue((first, second), out var pair) ? pair : null
        };
    }

    // Three lists of LEB128 numbers, each after its length. The code points of the first two are differences.
    private static Tables Read()
    {
        using var resource = typeof(Nfkc).Assembly.GetManifestResourceStream("Unchained.Pdf.Resources.nfkc-3.2.bin")!;
        using var reader = new BinaryReader(new DeflateStream(resource, CompressionMode.Decompress));

        var decompositions = new Dictionary<int, int[]>();
        var point = 0;
        for (var n = Next(); n > 0; n--)
        {
            point += Next();
            var target = new int[Next()];
            for (var i = 0; i < target.Length; i++)
                target[i] = Next();
            decompositions[point] = target;
        }

        var classes = new Dictionary<int, int>();
        point = 0;
        for (var n = Next(); n > 0; n--)
        {
            point += Next();
            classes[point] = Next();
        }

        var pairs = new Dictionary<(int, int), int>();
        for (var n = Next(); n > 0; n--)
            pairs[(Next(), Next())] = Next();
        return new Tables(decompositions, classes, pairs);

        int Next() => reader.Read7BitEncodedInt();
    }
}
