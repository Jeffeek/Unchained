using Shouldly;
using Unchained.Pdf.Core;
using Unchained.Pdf.Models;
using Unchained.Pdf.Rendering.Tests.Helpers;
using Unchained.Pdf.Tests.Shared;
using Xunit;

namespace Unchained.Pdf.Rendering.Tests.IntegrationTests;

/// <summary>Small pages whose pixels follow from the text of ISO 32000-1.</summary>
public sealed class ImagingModelTests : RendererTestBase
{
    private const string Helvetica = "/Font << /F << /Type /Font /Subtype /Type1 /BaseFont /Helvetica >> >>";

    // One unit is one pixel. The position is in user space, and the pixel is the one above and to the right of it.
    private sealed record Picture(byte[] Raw, int Width, int Height, int Stride)
    {
        internal (int R, int G, int B) At(int x, int y)
        {
            var i = ((Height - 1 - y) * Stride) + 1 + (x * 4);
            return (Raw[i], Raw[i + 1], Raw[i + 2]);
        }

        internal void ShouldShow(int x, int y, int r, int g, int b, int tolerance = 3)
        {
            var (red, green, blue) = At(x, y);
            new[] { Math.Abs(red - r), Math.Abs(green - g), Math.Abs(blue - b) }.Max().ShouldBeLessThanOrEqualTo(tolerance, $"({x}, {y}) is {red} {green} {blue}, expected {r} {g} {b}");
        }

        // Left, bottom, right and top of all that is not white.
        internal (int Left, int Bottom, int Right, int Top) Ink()
        {
            var (left, bottom, right, top) = (Width, Height, -1, -1);
            for (var y = 0; y < Height; y++)
            {
                for (var x = 0; x < Width; x++)
                {
                    var (r, g, b) = At(x, y);
                    if (r + g + b > 600)
                        continue;
                    (left, bottom, right, top) = (Math.Min(left, x), Math.Min(bottom, y), Math.Max(right, x), Math.Max(top, y));
                }
            }

            return (left, bottom, right, top);
        }
    }

    private static string Stream(string data, string entries = "") => $"<< {entries} /Length {data.Length} >>\nstream\n{data}\nendstream";

    // Objects of <paramref name="more" /> are numbered from 5.
    private async Task<Picture> DrawAsync(string content, string resources = "", string page = "/MediaBox [0 0 100 100]", string catalog = "", RenderOptions? options = null, params string[] more)
    {
        await using var doc = await LoadAsync(
            RawPdfBuilder.Build(
                [
                    $"<< /Type /Catalog /Pages 2 0 R {catalog} >>", "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
                    $"<< /Type /Page /Parent 2 0 R /Contents 4 0 R /Resources << {resources} >> {page} >>", Stream(content), .. more
                ]
            ),
            TestContext.Current.CancellationToken
        );
        var png = await Renderer.RenderPageAsync(doc.Pages[1], options ?? new RenderOptions(72), TestContext.Current.CancellationToken);
        var raw = PdfTestConstants.DecodePdfEncoderPng(png, out var width, out var height, out var stride);
        return new Picture(raw, width, height, stride);
    }

    // ── Annotations (§12.5.5) ─────────────────────────────────────────────────

    [Fact]
    public async Task Annotation_AppearanceIsFittedIntoItsRectangle()
    {
        var picture = await DrawAsync(
            "",
            page: "/MediaBox [0 0 100 100] /Annots [5 0 R]",
            more: ["<< /Type /Annot /Subtype /Stamp /Rect [20 20 60 40] /AP << /N 6 0 R >> >>", Stream("1 0 0 rg 0 0 5 10 re f 0 0 1 rg 5 0 5 10 re f", "/Type /XObject /Subtype /Form /BBox [0 0 10 10]")]
        );

        picture.ShouldShow(22, 22, 255, 0, 0);
        picture.ShouldShow(38, 38, 255, 0, 0);
        picture.ShouldShow(42, 22, 0, 0, 255);
        picture.ShouldShow(62, 22, 255, 255, 255);
    }

    [Theory, InlineData(2), InlineData(32)]
    public async Task Annotation_HiddenOrNoView_IsNotDrawn(int flags)
    {
        var picture = await DrawAsync(
            "",
            page: "/MediaBox [0 0 100 100] /Annots [5 0 R]",
            more: [$"<< /Type /Annot /Subtype /Stamp /F {flags} /Rect [20 20 60 40] /AP << /N 6 0 R >> >>", Stream("0 0 10 10 re f", "/Type /XObject /Subtype /Form /BBox [0 0 10 10]")]
        );

        picture.ShouldShow(30, 30, 255, 255, 255);
    }

    [Theory, InlineData(true, 0), InlineData(false, 255)]
    public async Task FormField_IsDrawn_UnlessSwitchedOff(bool isDrawn, int gray)
    {
        var picture = await DrawAsync(
            "",
            page: "/MediaBox [0 0 100 100] /Annots [5 0 R]",
            catalog: "/AcroForm << /Fields [5 0 R] >>",
            options: new RenderOptions(72) { DrawAnnotations = isDrawn },
            more:
            [
                "<< /Type /Annot /Subtype /Widget /FT /Btn /T (box) /AS /Yes /Rect [20 20 40 40] /AP << /N << /Yes 6 0 R >> >> >>",
                Stream("0 0 20 20 re f", "/Type /XObject /Subtype /Form /BBox [0 0 20 20]")
            ]
        );

        picture.ShouldShow(30, 30, gray, gray, gray);
    }

    [Fact]
    public async Task Highlight_WithoutAppearance_KeepsTheTextReadable_EvenOutsideItsRectangle()
    {
        var picture = await DrawAsync(
            "0 g 20 20 10 10 re f",
            page: "/MediaBox [0 0 100 100] /Annots [<< /Type /Annot /Subtype /Highlight /C [1 1 0] /Rect [70 70 90 90] /QuadPoints [10 40 50 40 10 10 50 10] >>]"
        );

        picture.ShouldShow(40, 30, 255, 255, 0);
        picture.ShouldShow(25, 25, 0, 0, 0);
        picture.ShouldShow(80, 80, 255, 255, 255);
    }

    [Fact]
    public async Task NoRotateAnnotation_TurnsAroundItsUpperLeftCorner()
    {
        // Seen upright, the page is turned to the right; the corner (40, 60) of the page then lies at (60, 60).
        var picture = await DrawAsync(
            "",
            page: "/MediaBox [0 0 100 100] /Rotate 90 /Annots [5 0 R]",
            more: ["<< /Type /Annot /Subtype /Text /F 16 /Rect [40 40 60 60] /AP << /N 6 0 R >> >>", Stream("1 0 0 rg 0 0 5 10 re f 0 0 1 rg 5 0 5 10 re f", "/Type /XObject /Subtype /Form /BBox [0 0 10 10]")]
        );

        picture.ShouldShow(62, 50, 255, 0, 0);
        picture.ShouldShow(77, 50, 0, 0, 255);
        picture.ShouldShow(50, 50, 255, 255, 255);
    }

    // ── Layers (§8.11) ────────────────────────────────────────────────────────

    [Fact]
    public async Task HiddenLayer_IsNotDrawn()
    {
        var picture = await DrawAsync(
            "/OC /Off BDC 1 0 0 rg 0 0 50 50 re f EMC /OC /On BDC 0 1 0 rg 50 50 50 50 re f EMC /X Do",
            "/Properties << /Off 5 0 R /On 6 0 R >> /XObject << /X 7 0 R >>",
            catalog: "/OCProperties << /OCGs [5 0 R 6 0 R] /D << /OFF [5 0 R] >> >>",
            more: ["<< /Type /OCG /Name (Off) >>", "<< /Type /OCG /Name (On) >>", Stream("0 0 1 rg 60 0 20 20 re f", "/Type /XObject /Subtype /Form /BBox [0 0 100 100] /OC 5 0 R")]
        );

        picture.ShouldShow(20, 20, 255, 255, 255);
        picture.ShouldShow(70, 70, 0, 255, 0);
        picture.ShouldShow(70, 10, 255, 255, 255);
    }

    // ── Text (§9) ─────────────────────────────────────────────────────────────

    [Theory, InlineData("0 1 -1 0 60 10 Tm", ""), InlineData("1 0 0 1 10 60 Tm", "/Rotate 90")]
    public async Task TurnedText_RunsAlongTheTurnedLine(string matrix, string rotate)
    {
        var picture = await DrawAsync($"BT /F 20 Tf {matrix} (HHHHH) Tj ET", Helvetica, $"/MediaBox [0 0 100 100] {rotate}");

        var (left, bottom, right, top) = picture.Ink();
        (top - bottom).ShouldBeInRange(60, 75);
        (right - left).ShouldBeInRange(10, 18);
    }

    [Fact]
    public async Task SubstituteFont_KeepsTheWidthsOfTheStandardFont()
    {
        // Four times 833 / 1000 of 25 units, less the space beside the letters; the bundled font is wider.
        var (left, _, right, _) = (await DrawAsync("BT /F 25 Tf 5 50 Td (mmmm) Tj ET", Helvetica)).Ink();

        (right - left).ShouldBeInRange(76, 82);
    }

    [Theory, InlineData("Helvetica-Oblique"), InlineData("Times-Italic"), InlineData("Courier-BoldOblique")]
    public async Task ItalicFont_LeansToTheRight(string name)
    {
        var picture = await DrawAsync("BT /F 80 Tf 20 20 Td (I) Tj ET", $"/Font << /F << /Type /Font /Subtype /Type1 /BaseFont /{name} >> >>");

        double Middle(int from, int to) => Enumerable.Range(from, to - from).SelectMany(y => Enumerable.Range(0, 100).Where(x => picture.At(x, y).R < 128)).Average();
        (Middle(60, 70) - Middle(28, 38)).ShouldBeGreaterThan(4);
    }

    [Fact]
    public async Task ZapfDingbats_WithALatinEncoding_ShowsItsOwnSigns()
    {
        const string font = "/Font << /F << /Type /Font /Subtype /Type1 /BaseFont /ZapfDingbats {0} >> >>";
        var plain = await DrawAsync("BT /F 60 Tf 20 20 Td (3) Tj ET", font.Replace("{0}", ""));
        var latin = await DrawAsync("BT /F 60 Tf 20 20 Td (3) Tj ET", font.Replace("{0}", "/Encoding /WinAnsiEncoding"));

        latin.Ink().Right.ShouldBeGreaterThan(20);
        latin.Raw.ShouldBe(plain.Raw);
    }

    [Fact]
    public async Task ClippingText_LimitsWhatFollows()
    {
        // Both stems show the fill, the space around them does not.
        var picture = await DrawAsync("BT /F 100 Tf 7 Tr 10 15 Td (I) Tj 40 0 Td (I) Tj ET 0 0 1 rg 0 0 100 100 re f", Helvetica);

        var row = Enumerable.Range(0, 100).Select(x => picture.At(x, 50)).ToList();
        row[..45].ShouldContain((0, 0, 255));
        row[50..].ShouldContain((0, 0, 255));
        row[2].ShouldBe((255, 255, 255));
        row[45].ShouldBe((255, 255, 255));
        row[97].ShouldBe((255, 255, 255));
    }

    [Fact]
    public async Task PatternColour_FillsTextAndStrokes()
    {
        const string pattern = "/Pattern << /P << /PatternType 2 /Shading << /ShadingType 2 /ColorSpace /DeviceRGB /Coords [0 0 100 0] /Extend [true true] /Function << /FunctionType 2 /Domain [0 1] /C0 [1 0 0] /C1 [0 0 1] /N 1 >> >> >> >>";
        var picture = await DrawAsync("/Pattern CS /P SCN 10 w 0 80 m 100 80 l S /Pattern cs /P scn BT /F 60 Tf 40 10 Td (I) Tj ET", $"{pattern} {Helvetica}");

        picture.ShouldShow(5, 80, 241, 0, 14, 6);
        picture.ShouldShow(95, 80, 12, 0, 243, 6);
        Enumerable.Range(40, 20).Select(x => picture.At(x, 30)).ShouldContain(static c => c.R > 80 && c.R < 170 && c.B > 80 && c.B < 170 && c.G < 10);
    }

    // ── Paths (§8.4.3) ────────────────────────────────────────────────────────

    [Fact]
    public async Task LineCaps_HaveTheirShapes()
    {
        var picture = await DrawAsync("20 w 0 J 30 80 m 70 80 l S 1 J 30 50 m 70 50 l S 2 J 30 20 m 70 20 l S 1 J 90 80 m 90 80 l S");

        picture.ShouldShow(25, 80, 255, 255, 255);
        picture.ShouldShow(22, 50, 0, 0, 0);
        picture.ShouldShow(21, 58, 255, 255, 255);
        picture.ShouldShow(21, 28, 0, 0, 0);
        picture.ShouldShow(90, 80, 0, 0, 0);
        picture.ShouldShow(81, 88, 255, 255, 255);
    }

    [Theory, InlineData(0, 10, 0), InlineData(0, 1, 255), InlineData(2, 10, 255)]
    public async Task LineJoin_MiterReachesTheTip_WithinItsLimit(int join, int limit, int gray)
    {
        var picture = await DrawAsync($"20 w {join} j {limit} M 10 30 m 60 30 l 60 90 l S");

        picture.ShouldShow(68, 21, gray, gray, gray);
    }

    // ── Functions and shadings (§7.10, §8.7.4.5) ──────────────────────────────

    [Theory, InlineData("/FunctionType 0 /Domain [0 1] /Range [0 1 0 1 0 1] /Size [2] /BitsPerSample 8", "\u0000\u0000\u0000\u00FF\u0000\u0000"),
     InlineData("/FunctionType 4 /Domain [0 1] /Range [0 1 0 1 0 1]", "{ 0 0 }"),
     InlineData("/FunctionType 4 /Domain [0 1] /Range [0 1 0 1 0 1]", "{ dup 0 lt { pop 1 } if 0 dup }")]
    public async Task AxialShading_TakesItsColoursFromTheFunction(string dictionary, string data)
    {
        var picture = await DrawAsync("/S sh", "/Shading << /S << /ShadingType 2 /ColorSpace /DeviceRGB /Coords [0 0 100 0] /Function 5 0 R >> >>", more: [Stream(data, dictionary)]);

        picture.ShouldShow(25, 50, 64, 0, 0, 4);
        picture.ShouldShow(75, 50, 192, 0, 0, 4);
    }

    [Fact]
    public async Task FunctionShading_PaintsEachPoint()
    {
        var picture = await DrawAsync(
            "/S sh",
            "/Shading << /S << /ShadingType 1 /ColorSpace /DeviceRGB /Matrix [100 0 0 100 0 0] /Function 5 0 R >> >>",
            more: [Stream("{ 0 }", "/FunctionType 4 /Domain [0 1 0 1] /Range [0 1 0 1 0 1]")]
        );

        picture.ShouldShow(20, 80, 52, 205, 0, 4);
        picture.ShouldShow(80, 20, 205, 52, 0, 4);
    }

    [Fact]
    public async Task RadialShading_BetweenTwoCircles_FormsACone()
    {
        // The circles grow from a point at the left to a radius of 20 at x = 60, and go on beyond it.
        var picture = await DrawAsync(
            "/S sh",
            "/Shading << /S << /ShadingType 3 /ColorSpace /DeviceGray /Coords [10 50 0 60 50 20] /Extend [false false] /Function << /FunctionType 2 /Domain [0 1] /C0 [0] /C1 [.5] /N 1 >> >> >>"
        );

        picture.At(79, 50).R.ShouldBeInRange(120, 130);
        picture.At(12, 50).R.ShouldBeLessThan(40);
        picture.ShouldShow(20, 70, 255, 255, 255);
        picture.ShouldShow(90, 50, 255, 255, 255);
    }

    [Fact]
    public async Task TilingPattern_FollowsItsMatrix_NotTheOneOfThePage()
    {
        // Cells of 20 units whose left half is painted, moved by 10; the scale in the content does not matter (§8.7.3.1).
        var picture = await DrawAsync(
            "2 0 0 2 0 0 cm /Pattern cs /P scn 0 0 50 50 re f",
            "/Pattern << /P 5 0 R >>",
            more: [Stream("1 0 0 rg 0 0 10 20 re f", "/Type /Pattern /PatternType 1 /PaintType 1 /TilingType 1 /BBox [0 0 20 20] /XStep 20 /YStep 20 /Matrix [1 0 0 1 10 0] /Resources << >>")]
        );

        picture.ShouldShow(5, 50, 255, 255, 255);
        picture.ShouldShow(15, 50, 255, 0, 0);
        picture.ShouldShow(25, 50, 255, 255, 255);
        picture.ShouldShow(35, 50, 255, 0, 0);
    }

    [Fact]
    public async Task TilingPattern_WithCellsSmallerThanAPixel_ShowsTheirAverage()
    {
        var picture = await DrawAsync(
            "/Pattern cs /P scn 0 0 100 100 re f",
            "/Pattern << /P 5 0 R >>",
            more: [Stream("0 0 .005 .01 re f", "/Type /Pattern /PatternType 1 /PaintType 1 /TilingType 1 /BBox [0 0 .01 .01] /XStep .01 /YStep .01 /Resources << >>")]
        );

        picture.ShouldShow(50, 50, 128, 128, 128, 8);
    }

    // ── Colour spaces (§8.6) ──────────────────────────────────────────────────

    [Theory,
     InlineData("[/Lab << /WhitePoint [.9642 1 .8249] >>]", "50 0 0", 119, 119, 119),
     InlineData("[/Lab << /WhitePoint [.9642 1 .8249] /Range [-100 100 -100 100] >>]", "100 0 0", 255, 255, 255),
     InlineData("[/Separation /Spot /DeviceRGB << /FunctionType 2 /Domain [0 1] /C0 [1 1 1] /C1 [1 .5 0] /N 1 >>]", "1", 255, 128, 0),
     InlineData("[/Separation /None /DeviceRGB << /FunctionType 2 /Domain [0 1] /C0 [1 1 1] /C1 [1 .5 0] /N 1 >>]", "1", 255, 255, 255),
     InlineData("[/DeviceN [/A /B] /DeviceRGB 5 0 R]", ".2 .6", 51, 153, 0),
     InlineData("[/Indexed /DeviceRGB 1 <FF000000FF00>]", "1", 0, 255, 0)]
    public async Task ColourSpace_GivesItsColour(string space, string values, int r, int g, int b)
    {
        var picture = await DrawAsync($"/C cs {values} scn 0 0 100 100 re f", $"/ColorSpace << /C {space} >>", more: [Stream("{ 0 }", "/FunctionType 4 /Domain [0 1 0 1] /Range [0 1 0 1 0 1]")]);

        picture.ShouldShow(50, 50, r, g, b, 4);
    }

    [Theory, InlineData("1 0 0 0", 0, 174, 239), InlineData("0 1 0 0", 236, 0, 140), InlineData("0 0 1 0", 255, 242, 0), InlineData("0 0 0 0", 255, 255, 255)]
    public async Task Cmyk_LooksLikeInk(string values, int r, int g, int b)
    {
        // The usual screen colours of process inks (SWOP); not the bright ones of 1 - C.
        var picture = await DrawAsync($"{values} k 0 0 100 100 re f");

        picture.ShouldShow(50, 50, r, g, b, 6);
    }

    // ── Images (§8.9) ─────────────────────────────────────────────────────────

    private Task<Picture> DrawImageAsync(string entries, string data, params string[] more) =>
        DrawAsync("0 0 1 rg 0 0 100 100 re f 1 0 0 rg q 100 0 0 100 0 0 cm /I Do Q", "/XObject << /I 5 0 R >>", more: [Stream(data, $"/Type /XObject /Subtype /Image {entries}"), .. more]);

    [Theory, InlineData("", 255, 0, 0, 255), InlineData("/Decode [1 0]", 0, 255, 255, 0)]
    public async Task StencilMask_PaintsZerosWithTheFillColour(string decode, int leftRed, int leftBlue, int rightRed, int rightBlue)
    {
        // The bits are 0 and 1, from left to right.
        var picture = await DrawImageAsync($"/ImageMask true /Width 2 /Height 1 /BitsPerComponent 1 {decode}", "\u0040");

        picture.ShouldShow(25, 50, leftRed, 0, leftBlue);
        picture.ShouldShow(75, 50, rightRed, 0, rightBlue);
    }

    [Fact]
    public async Task ColourKey_LeavesPixelsOut()
    {
        var picture = await DrawImageAsync("/Width 2 /Height 1 /BitsPerComponent 8 /ColorSpace /DeviceGray /Mask [0 100]", "\u0032\u00C8");

        picture.ShouldShow(25, 50, 0, 0, 255);
        picture.ShouldShow(75, 50, 200, 200, 200);
    }

    [Theory, InlineData("/Mask 6 0 R", "/ImageMask true /BitsPerComponent 1", "\u0040"), InlineData("/SMask 6 0 R", "/ColorSpace /DeviceGray /BitsPerComponent 8", "\u00FF\u0000")]
    public async Task MaskImage_ShowsOnlyItsPart(string entry, string mask, string maskData)
    {
        var picture = await DrawImageAsync($"/Width 1 /Height 1 /BitsPerComponent 8 /ColorSpace /DeviceGray {entry}", "\u00C8", Stream(maskData, $"/Type /XObject /Subtype /Image /Width 2 /Height 1 {mask}"));

        picture.ShouldShow(25, 50, 200, 200, 200);
        picture.ShouldShow(75, 50, 0, 0, 255);
    }

    [Theory, InlineData("/BitsPerComponent 8 /ColorSpace /DeviceGray /Decode [1 0]", "\u0032", 205, 205, 205), InlineData("/BitsPerComponent 8 /ColorSpace /DeviceCMYK", "\u00FF\u0000\u0000\u0000", 0, 174, 239),
     InlineData("/BitsPerComponent 16 /ColorSpace /DeviceGray", "\u0080\u0000", 128, 128, 128)]
    public async Task ImageSamples_BecomeColours(string entries, string data, int r, int g, int b)
    {
        var picture = await DrawImageAsync($"/Width 1 /Height 1 {entries}", data);

        picture.ShouldShow(50, 50, r, g, b, 6);
    }

    // ── Transparency (§11) ────────────────────────────────────────────────────

    [Theory, InlineData("Multiply", 0, 255, 0), InlineData("Screen", 255, 255, 255), InlineData("Difference", 255, 0, 255)]
    public async Task BlendMode_LeavesTheRestOfTheShapeAlone(string mode, int r, int g, int b)
    {
        // The page is a group: outside the first square there is nothing to blend with, not even white paper (§11.4.7).
        var picture = await DrawAsync("1 1 0 rg 0 0 60 60 re f /G gs 0 1 1 rg 40 40 60 60 re f", $"/ExtGState << /G << /BM /{mode} >> >>");

        picture.ShouldShow(20, 20, 255, 255, 0);
        picture.ShouldShow(50, 50, r, g, b);
        picture.ShouldShow(80, 80, 0, 255, 255);
    }

    [Fact]
    public async Task GroupOpacity_AppliesToTheGroupAsAWhole()
    {
        var picture = await DrawAsync(
            "/G gs /X Do",
            "/ExtGState << /G << /ca .5 >> >> /XObject << /X 5 0 R >>",
            more: [Stream("1 0 0 rg 0 0 60 60 re f 0 0 1 rg 40 40 60 60 re f", "/Type /XObject /Subtype /Form /BBox [0 0 100 100] /Group << /S /Transparency /I true >>")]
        );

        picture.ShouldShow(20, 20, 255, 128, 128);
        picture.ShouldShow(50, 50, 128, 128, 255);
    }

    [Theory, InlineData("true", 128, 128, 255), InlineData("false", 128, 64, 191)]
    public async Task KnockoutGroup_ShowsOnlyTheLastObject(string isKnockout, int r, int g, int b)
    {
        var picture = await DrawAsync(
            "/X Do",
            "/XObject << /X 5 0 R >>",
            more: [Stream("/G gs 1 0 0 rg 0 0 60 60 re f 0 0 1 rg 40 40 60 60 re f", $"/Type /XObject /Subtype /Form /BBox [0 0 100 100] /Group << /S /Transparency /I true /K {isKnockout} >> /Resources << /ExtGState << /G << /ca .5 >> >> >>")]
        );

        picture.ShouldShow(20, 20, 255, 128, 128);
        picture.ShouldShow(50, 50, r, g, b);
    }

    [Fact]
    public async Task LuminositySoftMask_IsOpaqueWhereItIsWhite()
    {
        var picture = await DrawAsync(
            "/G gs 0 g 0 0 100 100 re f",
            "/ExtGState << /G << /SMask << /S /Luminosity /G 5 0 R >> >> >>",
            more: [Stream("1 g 0 0 40 100 re f .5 g 40 0 30 100 re f", "/Type /XObject /Subtype /Form /BBox [0 0 100 100] /Group << /S /Transparency /CS /DeviceGray >>")]
        );

        picture.ShouldShow(20, 50, 0, 0, 0);
        picture.ShouldShow(55, 50, 128, 128, 128);
        picture.ShouldShow(85, 50, 255, 255, 255);
    }

    // ── Page size (§14.11.2, §7.9.5) ──────────────────────────────────────────

    [Theory,
     InlineData("/MediaBox [0 0 100 100] /CropBox [50 50 300 300]", 50, 50),
     InlineData("/MediaBox [100 80 0 0]", 100, 80),
     InlineData("/MediaBox [0 0 100 80] /Rotate 90", 80, 100),
     InlineData("/MediaBox [0 0 100 80] /UserUnit 2", 200, 160),
     InlineData("", 612, 792)]
    public async Task PageSize_FollowsItsBoxes(string page, int width, int height)
    {
        var picture = await DrawAsync("0 g 60 60 5 5 re f", page: page);

        (picture.Width, picture.Height).ShouldBe((width, height));
        picture.Ink().Right.ShouldBeGreaterThan(0);
    }

    [Fact]
    public Task PageBeyondTheLimit_IsAnError() => Should.ThrowAsync<PdfException>(() => DrawAsync("", page: "/MediaBox [0 0 1000000 1000000]"));
}
