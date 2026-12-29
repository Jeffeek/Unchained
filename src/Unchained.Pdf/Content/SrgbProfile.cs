using System.Buffers.Binary;
using System.Text;
using Unchained.Drawing.Primitives;

namespace Unchained.Pdf.Content;

/// <summary>Writes an ICC version 2 display profile for sRGB (ICC.1:2001-04), which every part of PDF/A allows.</summary>
internal static class SrgbProfile
{
    private const int CurvePoints = 1024;

    // IEC 61966-2-1 primaries, adapted to the white point D50 of the connection space.
    private static readonly double[] White = [0.9642, 1, 0.8249];
    private static readonly double[] Red = [0.43607, 0.22249, 0.01392];
    private static readonly double[] Green = [0.38515, 0.71687, 0.09708];
    private static readonly double[] Blue = [0.14307, 0.06061, 0.71410];

    internal static byte[] Create()
    {
        const string name = "sRGB IEC61966-2.1";
        var curve = new byte[12 + (2 * CurvePoints)];
        "curv"u8.CopyTo(curve);
        BinaryPrimitives.WriteInt32BigEndian(curve.AsSpan(8), CurvePoints);
        for (var i = 0; i < CurvePoints; i++)
        {
            var v = i / (CurvePoints - 1.0);
            var linear = v <= ColorConversionConstants.SRgbEncodedThreshold
                ? v / ColorConversionConstants.SRgbGammaLinearSlope
                : Math.Pow((v + ColorConversionConstants.SRgbGammaOffset) / ColorConversionConstants.SRgbGammaScale, ColorConversionConstants.SRgbGammaExponent);
            BinaryPrimitives.WriteUInt16BigEndian(curve.AsSpan(12 + (2 * i)), (ushort)Math.Round(65535 * linear));
        }

        // textDescriptionType: the ASCII name, then empty Unicode and Macintosh names.
        byte[] description = [.. "desc\0\0\0\0"u8, 0, 0, 0, (byte)(name.Length + 1), .. Encoding.ASCII.GetBytes(name), 0, .. new byte[4 + 4 + 2 + 1 + 67]];
        (string Tag, byte[] Data)[] tags =
        [
            ("desc", description), ("cprt", [.. "text\0\0\0\0No copyright, use freely\0"u8]), ("wtpt", Xyz(White)),
            ("rXYZ", Xyz(Red)), ("gXYZ", Xyz(Green)), ("bXYZ", Xyz(Blue)), ("rTRC", curve), ("gTRC", curve), ("bTRC", curve)
        ];

        var result = new byte[128 + 4 + (12 * tags.Length)].ToList();
        var starts = new Dictionary<byte[], int>();
        foreach (var (_, data) in tags)
        {
            if (!starts.TryAdd(data, result.Count))
                continue;

            result.AddRange(data);
            result.AddRange(new byte[-result.Count & 3]);
        }

        var profile = result.ToArray();
        Put(0, profile.Length);
        Put(8, 0x02100000);
        "mntrRGB XYZ "u8.CopyTo(profile.AsSpan(12));
        foreach (var (at, value) in (ReadOnlySpan<(int, int)>)[(24, 2000), (26, 1), (28, 1)])
            BinaryPrimitives.WriteUInt16BigEndian(profile.AsSpan(at), (ushort)value);
        "acsp"u8.CopyTo(profile.AsSpan(36));
        Xyz(White).AsSpan(8).CopyTo(profile.AsSpan(68));
        Put(128, tags.Length);
        for (var i = 0; i < tags.Length; i++)
        {
            Encoding.ASCII.GetBytes(tags[i].Tag).CopyTo(profile, 132 + (12 * i));
            Put(136 + (12 * i), starts[tags[i].Data]);
            Put(140 + (12 * i), tags[i].Data.Length);
        }

        return profile;

        void Put(int at, int value) => BinaryPrimitives.WriteInt32BigEndian(profile.AsSpan(at), value);
    }

    private static byte[] Xyz(double[] values)
    {
        var result = new byte[20];
        "XYZ "u8.CopyTo(result);
        for (var i = 0; i < 3; i++)
            BinaryPrimitives.WriteInt32BigEndian(result.AsSpan(8 + (4 * i)), (int)Math.Round(values[i] * 65536));
        return result;
    }
}
