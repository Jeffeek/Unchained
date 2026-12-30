using Shouldly;
using Unchained.Drawing.Decoders;
using Xunit;

namespace Unchained.Drawing.Tests.Decoders;

/// <summary>
///     Tests for <see cref="GifDecoder" /> — GIF signature detection and single-frame decoding,
///     including the reject paths (truncated, wrong signature, zero size, trailer, unknown block).
/// </summary>
public sealed class GifDecoderTests
{
    // A canonical 1×1 GIF89a: header + logical screen descriptor + 2-colour global colour
    // table (black, white) + graphic-control extension + image descriptor + LZW data + trailer.
    private static readonly byte[] OnePixelGif =
    [
        0x47, 0x49, 0x46, 0x38, 0x39, 0x61, // "GIF89a"
        0x01, 0x00, 0x01, 0x00,             // width=1, height=1
        0x80, 0x00, 0x00,                   // GCT present, size 2; bg=0; aspect=0
        0x00, 0x00, 0x00, 0xFF, 0xFF, 0xFF, // GCT: black, white
        0x21, 0xF9, 0x04, 0x01, 0x00, 0x00, 0x00, 0x00, // graphic-control extension
        0x2C, 0x00, 0x00, 0x00, 0x00, 0x01, 0x00, 0x01, 0x00, 0x00, // image descriptor
        0x02, 0x02, 0x44, 0x01, 0x00,       // LZW min-code-size 2 + one sub-block + terminator
        0x3B                                // trailer
    ];

    [
        Theory,
        InlineData(true, new byte[] { 0x47, 0x49, 0x46, 0x38, 0x39, 0x61 }),
        InlineData(true, new byte[] { 0x47, 0x49, 0x46, 0x38, 0x37, 0x61 }),
        InlineData(false, new byte[] { 0x47, 0x49, 0x46, 0x38, 0x38, 0x61 }), // no such version
        InlineData(false, new byte[] { 0x47, 0x49, 0x46 }),                    // too short
        InlineData(false, new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A })   // PNG signature
    ]
    public void IsGif_MatchesTheKnownSignatures(bool expected, byte[] bytes) =>
        GifDecoder.IsGif(bytes).ShouldBe(expected);

    [Fact]
    public void TryDecodeToRgb_OnePixelGif_ReturnsSingleRgbTriple()
    {
        var rgb = GifDecoder.TryDecodeToRgb(OnePixelGif, out var width, out var height);

        rgb.ShouldNotBeNull();
        width.ShouldBe(1);
        height.ShouldBe(1);
        rgb.Length.ShouldBe(3);
    }

    [Fact]
    public void TryDecodeToRgb_TooShort_ReturnsNull()
    {
        var rgb = GifDecoder.TryDecodeToRgb("GIF"u8, out var width, out var height);

        rgb.ShouldBeNull();
        width.ShouldBe(0);
        height.ShouldBe(0);
    }

    [Fact]
    public void TryDecodeToRgb_NotAGif_ReturnsNull() =>
        GifDecoder.TryDecodeToRgb(new byte[13], out _, out _).ShouldBeNull();

    [Fact]
    public void TryDecodeToRgb_ZeroDimensions_ReturnsNull()
    {
        // Valid signature but width = height = 0.
        var bytes = "GIF89a\0\0\0\0\0\0\0"u8.ToArray();

        GifDecoder.TryDecodeToRgb(bytes, out _, out _).ShouldBeNull();
    }

    [Fact]
    public void TryDecodeToRgb_TrailerBeforeImage_ReturnsNull()
    {
        // Signature, 1×1, no GCT (flags=0), then an immediate trailer block.
        byte[] bytes = [0x47, 0x49, 0x46, 0x38, 0x39, 0x61, 0x01, 0x00, 0x01, 0x00, 0x00, 0x00, 0x00, 0x3B];

        GifDecoder.TryDecodeToRgb(bytes, out _, out _).ShouldBeNull();
    }

    [Fact]
    public void TryDecodeToRgb_UnknownBlock_ReturnsNull()
    {
        // Signature, 1×1, no GCT, then an unrecognised block marker.
        byte[] bytes = [0x47, 0x49, 0x46, 0x38, 0x39, 0x61, 0x01, 0x00, 0x01, 0x00, 0x00, 0x00, 0x00, 0xAB];

        GifDecoder.TryDecodeToRgb(bytes, out _, out _).ShouldBeNull();
    }

    [Fact]
    public void IsGif_EmptyBytes_ReturnsFalse() =>
        GifDecoder.IsGif([]).ShouldBeFalse();

    [Fact]
    public void IsGif_ShortBytes_ReturnsFalse() =>
        GifDecoder.IsGif("GIF"u8).ShouldBeFalse();

    [Fact]
    public void TryDecodeToRgb_TruncatedAfterSignature_ReturnsNull()
    {
        byte[] bytes = [.. "GIF89a"u8]; // Only signature
        GifDecoder.TryDecodeToRgb(bytes, out _, out _).ShouldBeNull();
    }

    [Fact]
    public void TryDecodeToRgb_TruncatedPalette_Throws()
    {
        // GIF with GCT flag but not enough bytes for palette - decoder throws
        byte[] bytes =
        [
            0x47, 0x49, 0x46, 0x38, 0x39, 0x61, // "GIF89a"
            0x01, 0x00, 0x01, 0x00,             // 1×1
            0x80, 0x00, 0x00                    // GCT flag set, but no palette data
        ];

        Should.Throw<ArgumentOutOfRangeException>(() => GifDecoder.TryDecodeToRgb(bytes, out _, out _));
    }

    // A 10×10 picture of four colours (minimum code size 2), whose codes grow from 3 to 5 bits.
    private static readonly byte[] TenByTenGif = Convert.FromHexString(
        "4749463839610A000A00910000FFFFFFFF00000000FF00000021F90400000000002C000000000A000A0000"
        + "02168C2D99872A1CDC33A00275EC95FAA8DE608C04914C01003B"
    );

    private const string TenByTenPixels =
        "RRRRRBBBBB" + "RRRRRBBBBB" + "RRRRRBBBBB" + "RRRWWWWBBB" + "RRRWWWWBBB"
        + "BBBWWWWRRR" + "BBBWWWWRRR" + "BBBBBRRRRR" + "BBBBBRRRRR" + "BBBBBRRRRR";

    // Written by Pillow: 32×32, interlaced, minimum code size 8, codes grow from 9 to 10 bits.
    private const string InterlacedGif =
        "R0lGODlhIAAgAIEAAP8AAAD/AAAA////ACH+AXgALAAAAAAgACAAQAj/AAUICDCgoIABAAYiBECwocCDBgcEEACAoUCEDgcCkEhQ4MSF"
        + "ExsiVJiRY8UBBz1CTHiw4kaVCgsWfLkxwMaXDSt+DMDTZsWBEykyPMmQY0uRBXky7FnzocChPAdSnClR5tKnPZmiZEkxKEqIE096rSrx"
        + "50aEMxNKpHgwbEiqF68+ZHkVpc+kUG2W5blWr0e0creqHRk2YdaTewmetXlXatKtbEeuBXoRsMKlhMUC9dpRKVbDPhWfLUq4ZcqfaHO2"
        + "3WqzLU6ikHfeDekT6FK6lVPaXVuWpFKXDw3+Jq3Q48ngfA0eTflR6vKwXVlGlTn568+YdwUTLIuS+2K1Qnemih0d16j1nhAdFy46lCrv"
        + "uIa7YgW6+3zCmvertu5pNznZzRxh1FVHGmG1kG963QRSaxoZtlZR+/m20nZRuTXUXPSBhdR2U0V1k26KpdYdaaJtt9R00U1lW2tlgRYi"
        + "Y/ydNRVIU7G0UFq5uZSUUut9RxRbFQr1FG7y8cWWR0H9xRd0iaUUF5KUSRViQAA7";

    private static string Letters(byte[] rgb) =>
        string.Concat(
            rgb.Chunk(3).Select(static c => (c[0], c[1], c[2]) switch
                {
                    (255, 255, 255) => 'W',
                    (255, 0, 0) => 'R',
                    (0, 0, 255) => 'B',
                    _ => '.'
                }
            )
        );

    [Fact]
    public void TryDecodeToRgb_SmallMinimumCodeSize_ReturnsEveryPixel()
    {
        var rgb = GifDecoder.TryDecodeToRgb(TenByTenGif, out _, out _);

        Letters(rgb.ShouldNotBeNull()).ShouldBe(TenByTenPixels);
    }

    [Fact]
    public void TryDecodeToRgb_Gif87a_ReturnsEveryPixel()
    {
        byte[] bytes = [.. "GIF87a"u8, .. TenByTenGif.AsSpan(6, 19), .. TenByTenGif.AsSpan(33)]; // 87a has no extensions

        Letters(GifDecoder.TryDecodeToRgb(bytes, out _, out _).ShouldNotBeNull()).ShouldBe(TenByTenPixels);
    }

    [Fact]
    public void TryDecodeToRgb_InterlacedImage_PutsRowsInOrder()
    {
        byte[][] palette = [[255, 0, 0], [0, 255, 0], [0, 0, 255], [255, 255, 0]];
        var expected = new List<byte>();
        var value = 1;
        for (var i = 0; i < 32 * 32; i++)
        {
            value = unchecked((value * 1103515245) + 12345) & 0x7FFFFFFF;
            expected.AddRange(palette[(value >> 16) & 3]);
        }

        GifDecoder.TryDecodeToRgb(Convert.FromBase64String(InterlacedGif), out _, out _).ShouldBe(expected.ToArray());
    }

    [Fact]
    public void TryDecodeToRgb_FrameSmallerThanScreen_IsPlacedAtItsOffset()
    {
        var bytes = TenByTenGif.ToArray();
        bytes[6] = 12; // screen 12×11; the frame stays 10×10
        bytes[8] = 11;
        bytes[34] = 2; // frame left; its top stays 0

        var letters = Letters(GifDecoder.TryDecodeToRgb(bytes, out var width, out var height).ShouldNotBeNull());

        (width, height).ShouldBe((12, 11));
        letters[..12].ShouldBe("..RRRRRBBBBB");
        letters[^12..].ShouldBe("............");
    }

    [Fact]
    public void TryDecodeToRgb_FrameOutsideScreen_IsClipped()
    {
        var bytes = TenByTenGif.ToArray();
        bytes[34] = 7;
        bytes[36] = 7;

        var letters = Letters(GifDecoder.TryDecodeToRgb(bytes, out _, out _).ShouldNotBeNull());

        letters[^10..].ShouldBe(".......RRR");
    }

    [Fact]
    public void TryDecodeToRgb_TruncatedPixelData_KeepsTheDecodedRows()
    {
        // The only data block is cut to 8 of its 22 bytes.
        byte[] bytes = [.. TenByTenGif.AsSpan(0, 44), 8, .. TenByTenGif.AsSpan(45, 8), 0, 0x3B];

        Letters(GifDecoder.TryDecodeToRgb(bytes, out _, out _).ShouldNotBeNull()).ShouldStartWith("RRRRRBBBBB");
    }
}
