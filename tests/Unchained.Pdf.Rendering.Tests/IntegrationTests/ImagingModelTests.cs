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

        // In pixels that are fully black.
        internal double InkAmount()
        {
            var sum = 0.0;
            for (var y = 0; y < Height; y++)
            {
                for (var x = 0; x < Width; x++)
                    sum += (255 - At(x, y).G) / 255.0;
            }

            return sum;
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

    [Theory, InlineData("Helvetica", 52), InlineData("Times-Roman", 46)]
    public async Task SubstituteFont_HasTheShapesOfTheStandardFont(string name, int height)
    {
        // The height of x in the metrics of the standard fonts; that of DejaVu is 55 and 52.
        var (_, top, _, bottom) = (await DrawAsync("BT /F 100 Tf 10 10 Td (x) Tj ET", $"/Font << /F << /Type /Font /Subtype /Type1 /BaseFont /{name} >> >>")).Ink();

        (bottom - top + 1).ShouldBeInRange(height - 1, height + 2);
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
    public async Task TextRunningOffThePage_ShowsWhatLiesOnIt()
    {
        // The first and the last glyph are cut by the edges, those between and beyond them change nothing.
        var cut = await DrawAsync("BT /F 100 Tf -14 15 Td [(I) -712 (I)] TJ ET", Helvetica);
        var run = await DrawAsync($"BT /F 100 Tf -14 15 Td [(I) -712 (I) -100000 ({new string('I', 100)})] TJ ET", Helvetica);

        cut.Ink().Left.ShouldBe(0);
        cut.Ink().Right.ShouldBe(99);
        run.Raw.ShouldBe(cut.Raw);
    }

    [Fact]
    public async Task ClippingText_OutsideThePage_LeavesNothingToPaint()
    {
        var picture = await DrawAsync("BT /F 100 Tf 7 Tr 200 15 Td (I) Tj ET 0 0 100 100 re f", Helvetica);

        picture.InkAmount().ShouldBe(0);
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

    // ── CJK substitute font (§9.7.5.2) ────────────────────────────────────────

    // A CID font without a font program, so the bundled fonts have to supply the shapes.
    private Task<Picture> DrawCjkAsync(string encoding, string ordering, string codes, string name = "Missing", string descriptor = "", string position = "10 20") => DrawAsync(
        $"BT /F 80 Tf {position} Td <{codes}> Tj ET",
        $"/Font << /F << /Type /Font /Subtype /Type0 /BaseFont /{name} /Encoding /{encoding} /DescendantFonts [<< /Type /Font /Subtype /CIDFontType0 /BaseFont /{name} {descriptor} /CIDSystemInfo << /Registry (Adobe) /Ordering ({ordering}) /Supplement 0 >> >>] >> >>"
    );

    [Theory, InlineData("UniJIS-UTF16-H", "Japan1", "6F22"), InlineData("90ms-RKSJ-H", "Japan1", "8ABF"), InlineData("UniKS-UTF16-H", "Korea1", "D55C"), InlineData("UniCNS-UTF16-H", "CNS1", "6F22")]
    public async Task CidFontWithoutProgram_IsDrawnWithTheCjkFont(string encoding, string ordering, string codes)
    {
        var (left, bottom, right, top) = (await DrawCjkAsync(encoding, ordering, codes)).Ink();

        (right - left).ShouldBeInRange(55, 80);
        (top - bottom).ShouldBeInRange(55, 85);
    }

    [Fact]
    public async Task CidFontWithoutProgram_HasTheShapesOfItsCharacterCollection()
    {
        // U+76F4 is written differently in Japan and in mainland China.
        var japanese = await DrawCjkAsync("UniJIS-UTF16-H", "Japan1", "76F4");
        var chinese = await DrawCjkAsync("UniGB-UTF16-H", "GB1", "76F4");
        // Without a collection of its own the CMap tells the language.
        var byCMap = await DrawCjkAsync("UniGB-UTF16-H", "Identity", "76F4");

        japanese.Ink().Right.ShouldBeGreaterThan(0);
        chinese.Ink().Right.ShouldBeGreaterThan(0);
        chinese.Raw.ShouldNotBe(japanese.Raw);
        byCMap.Raw.ShouldBe(chinese.Raw);
    }

    // The position vector puts the cell of 80 units where horizontal text at (10, 20) has it (§9.7.4.3).
    private Task<Picture> DrawVerticalAsync(string encoding, string codes) => DrawCjkAsync(encoding, "Japan1", codes, position: "50 90");

    [Theory,
     InlineData("UniJIS-UTF16-V", "3002"),
     InlineData("UniJIS-UTF16-V", "3001"),
     InlineData("90ms-RKSJ-V", "8142"),
     InlineData("90ms-RKSJ-V", "8141")]
    public async Task VerticalCjkText_HasItsPunctuationInTheUpperRight(string encoding, string codes)
    {
        var (left, bottom, _, _) = (await DrawVerticalAsync(encoding, codes)).Ink();

        left.ShouldBeGreaterThan(48);
        bottom.ShouldBeGreaterThan(48);
    }

    // The long vowel mark runs down, and brackets lie on their side.
    [Theory,
     InlineData("UniJIS-UTF16-V", "30FC", true),
     InlineData("90ms-RKSJ-V", "815B", true),
     InlineData("UniJIS-UTF16-V", "300C", false),
     InlineData("UniJIS-UTF16-V", "FF08", false),
     InlineData("90ms-RKSJ-V", "8169", false)]
    public async Task VerticalCjkText_TurnsMarksAndBrackets(string encoding, string codes, bool isUpright)
    {
        var (left, bottom, right, top) = (await DrawVerticalAsync(encoding, codes)).Ink();

        right.ShouldBeGreaterThan(0);
        (top - bottom > right - left).ShouldBe(isUpright, $"{left} {bottom} {right} {top}");
    }

    [Theory,
     InlineData("Missing,Bold", ""),
     InlineData("HeiseiKakuGo-W7", ""),
     InlineData("Missing-Heavy", ""),
     InlineData("Missing", "/FontDescriptor << /Type /FontDescriptor /FontName /Missing /Flags 262148 >>")]
    public async Task BoldCjkFontWithoutProgram_IsEmboldened(string name, string descriptor)
    {
        // U+9B31, a dense character, whose counters have to stay open.
        var regular = await DrawCjkAsync("UniJIS-UTF16-H", "Japan1", "9B31");
        var bold = await DrawCjkAsync("UniJIS-UTF16-H", "Japan1", "9B31", name, descriptor);

        (bold.InkAmount() / regular.InkAmount()).ShouldBeInRange(1.2, 1.6);
        Math.Abs(bold.Ink().Left - regular.Ink().Left).ShouldBeLessThanOrEqualTo(2);
        Math.Abs(bold.Ink().Right - regular.Ink().Right).ShouldBeLessThanOrEqualTo(2);
    }

    // ── Fill and stroke together (§11.7.4.4) ──────────────────────────────────

    // A red square from 30 to 70, and a blue line of width 20 around it.
    private const string SquareWithBorder = "1 0 0 rg 0 0 1 RG 20 w /G gs 30 30 40 40 re ";

    [Theory,
     InlineData("B", "/ca .5 /CA .5", 255, 128, 128, 128, 128, 255),
     InlineData("b", "/ca .5 /CA .5", 255, 128, 128, 128, 128, 255),
     InlineData("B*", "/ca .2 /CA .8", 255, 204, 204, 51, 51, 255),
     InlineData("b*", "/ca 1 /CA .5", 255, 0, 0, 128, 128, 255),
     InlineData("B", "/ca .5", 255, 128, 128, 0, 0, 255),
     InlineData("B", "/ca .5 /CA 0", 255, 128, 128, 255, 255, 255)]
    public async Task FillAndStroke_TheStrokeReplacesTheFillUnderIt(string op, string state, int fr, int fg, int fb, int sr, int sg, int sb)
    {
        var picture = await DrawAsync(SquareWithBorder + op, $"/ExtGState << /G << {state} >> >>");

        picture.ShouldShow(50, 50, fr, fg, fb);
        picture.ShouldShow(35, 50, sr, sg, sb);
        picture.ShouldShow(25, 50, sr, sg, sb);
        picture.ShouldShow(10, 50, 255, 255, 255);
    }

    [Fact]
    public async Task FillAndStroke_WithABlendMode_EachBlendsWithWhatIsBelowBoth()
    {
        // Magenta multiplied with yellow is red; multiplied with the cyan fill as well it would be black.
        var picture = await DrawAsync("1 1 0 rg 0 0 100 100 re f 0 1 1 rg 1 0 1 RG 20 w /G gs 30 30 40 40 re B", "/ExtGState << /G << /BM /Multiply >> >>");

        picture.ShouldShow(50, 50, 0, 255, 0);
        picture.ShouldShow(35, 50, 255, 0, 0);
        picture.ShouldShow(25, 50, 255, 0, 0);
    }

    [Fact]
    public async Task FillAndStroke_WithASoftMask_IsMaskedOnce()
    {
        var picture = await DrawAsync(
            SquareWithBorder + "B",
            "/ExtGState << /G << /SMask << /S /Luminosity /G 5 0 R >> >> >>",
            more: [Stream(".5 g 0 0 100 100 re f", "/Type /XObject /Subtype /Form /BBox [0 0 100 100] /Group << /S /Transparency /CS /DeviceGray >>")]
        );

        picture.ShouldShow(50, 50, 255, 127, 127);
        picture.ShouldShow(35, 50, 127, 127, 255);
    }

    [Theory,
     // Overprinting with equal alphas keeps the cyan under the yellow line; otherwise the line knocks it out (NOTE 3).
     InlineData("/ca .5 /CA .5", true),
     InlineData("/ca 1 /CA 1", true),
     InlineData("/ca .5 /CA .8", false),
     InlineData("/ca .5 /CA 1", false)]
    public async Task FillAndStroke_Overprinting(string alphas, bool keepsCyan)
    {
        var picture = await DrawAsync(
            "1 0 0 0 k 0 0 1 0 K 20 w /G gs 30 30 40 40 re B",
            $"/ExtGState << /G << /OP true /OPM 1 {alphas} >> >>",
            "/MediaBox [0 0 100 100] /Group << /S /Transparency /CS /DeviceCMYK >>"
        );

        // Yellow alone has much red, over cyan it has much less.
        var inside = picture.At(35, 50);
        var outside = picture.At(25, 50);
        (outside.R - inside.R > 60).ShouldBe(keepsCyan, $"{inside} {outside}");
    }

    [Fact]
    public async Task FillAndStroke_OfText_TheStrokeReplacesTheFillUnderIt()
    {
        var picture = await DrawAsync("BT /F 100 Tf 2 Tr 1 0 0 rg 0 0 1 RG 4 w /G gs 35 15 Td (I) Tj ET", $"/ExtGState << /G << /ca .5 /CA .5 >> >> {Helvetica}");

        // The line is on both sides of the stem, the fill shows between them.
        picture.ShouldShow(48, 50, 255, 128, 128);
        picture.ShouldShow(44, 50, 128, 128, 255);
        picture.ShouldShow(53, 50, 128, 128, 255);
        // The fill under the line would take away green, down to 64.
        Enumerable.Range(0, 100).Min(x => picture.At(x, 50).G).ShouldBeGreaterThan(115);
    }

    // Two letters "I", the second 5 units right of the first: its fill lies over the right line of the first at 53,
    // and its left line over the fill of the first at 49. §9.3.6: glyphs are filled and stroked "one at a time,
    // producing the appearance of stacked opaque glyphs"; §9.3.8: they knock each other out unless /TK is false.
    [Theory,
     InlineData("2", "", 255, 0, 0, 0, 0, 255),
     InlineData("6", "", 255, 0, 0, 0, 0, 255),
     InlineData("2", "/ca .5 /CA .5", 255, 128, 128, 128, 128, 255),
     InlineData("2", "/ca .5 /CA .5 /TK false", 192, 64, 128, 128, 64, 192),
     InlineData("2", "/TK false", 255, 0, 0, 0, 0, 255)]
    public async Task FillAndStroke_OfOverlappingGlyphs_StacksThem(string mode, string state, int r, int g, int b, int sr, int sg, int sb)
    {
        var picture = await DrawAsync($"/G gs BT /F 100 Tf {mode} Tr 1 0 0 rg 0 0 1 RG 4 w 35 15 Td [(I) 228 (I)] TJ ET", $"/ExtGState << /G << {state} >> >> {Helvetica}");

        picture.ShouldShow(53, 50, r, g, b);
        picture.ShouldShow(49, 50, sr, sg, sb);
        picture.ShouldShow(44, 50, state.Contains("ca") ? 128 : 0, state.Contains("ca") ? 128 : 0, 255);
        picture.ShouldShow(10, 50, 255, 255, 255);
    }

    // The second case has so many operators in its cell that one cell is drawn and copied.
    [Theory, InlineData(0), InlineData(5000)]
    public async Task FillAndStroke_WithAHalfTransparentPatternAsStroke_TheFillDoesNotShowThrough(int operators)
    {
        var cell = string.Concat(Enumerable.Repeat("n ", operators)) + "/H gs 0 0 1 rg 0 0 10 10 re f";
        var picture = await DrawAsync(
            "1 0 0 rg /Pattern CS /P SCN 20 w 30 30 40 40 re B",
            "/Pattern << /P 5 0 R >>",
            more: [Stream(cell, "/PatternType 1 /PaintType 1 /TilingType 1 /BBox [0 0 10 10] /XStep 10 /YStep 10 /Resources << /ExtGState << /H << /ca .5 >> >> >>")]
        );

        picture.ShouldShow(50, 50, 255, 0, 0);
        picture.ShouldShow(35, 50, 128, 128, 255);
        picture.ShouldShow(25, 50, 128, 128, 255);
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

    // ── Second round ──────────────────────────────────────────────────────────

    // Made by invisible/PDF/bench/tools/tinyassets.py.
    private const string JpxWithOpacity =
        "AAAADGpQICANCocKAAAAFGZ0eXBqcDIgAAAAAGpwMiAAAABPanAyaAAAABZpaGRyAAAACAAAAAgABAcHAAAAAAAPY29scgEAAAAAABAAAAAiY2RlZgAEAAAAAAABAAEAAAACAAIAAAADAAMAAQAAAAABN2pwMmP/T/9RADIAAAAAAAgAAAAIAAAAAAAAAAAAAAAIAAAACAAAAAAAAAAAAAQHAQEHAQEHAQEHAQH/UgAMAAAAAQAABAQAAf9cAARAQP9kACUAAUNyZWF0ZWQgYnkgT3BlbkpQRUcgdmVyc2lvbiAyLjUuNP+QAAoAAAAAALwAAf+T34HAJokM/IHZAL7QDBwinRwDAgp7SjzYfmw/Nh+bD82H5sPzYfmw/Nh+bD82H5sPzYfmw/Nh+bD82H/fgCgRUFSjb9+BsBFQQnbCw6dHOAYSBP1gAAL8Tl1RtWn7Ec2H5sPzYfmw/Nh+bD82H5sPzYfmw/Nh+bD82H5sP9+BeCaJCyyBx8smaPn9GJiwkH/oprBgWj7EiVWy8GBaVTOKIMC0q8xlgwLSttpoGBaf/9k=";

    // An OpenType file around a CFF program with CIDs: CID 10 is glyph 1 and 300 units high, CID 20 is glyph 2 and 900 units high.
    private const string CidFont =
        "T1RUTwAHAEAAAgAwQ0ZGILDl/IgAAAEsAAAAjmNtYXAADABGAAAA4AAAACxoZWFkLceSAgAAAHwAAAA2aGhlYQOFAAIAAAC0AAAAJGhtdHgB9AAAAAABvAAAAAhtYXhwAANQAAAAANgAAAAGcG9zdAADAAAAAAEMAAAAIAABAAAAAQAA3CHGiF8PPPUAAwPoAAAAAOdYqJEAAAAA51iokQAAAAAAAAAAAAAAAwACAAAAAAAAAAEAAAOEAAAAAAAAAAAAAAAAAAEAAAAAAAAAAAAAAAAAAAABAABQAAADAAAAAAACAAAAAwAAABQAAwABAAAAFAAEABgAAAACAAIAAAAA//8AAP//AAEAAAADAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAQAEAQABAQEFVGlueQABAQEZ+Bv4HIsMHvgdAu8MItYP2wwl9xUMJOMRAAQBAQYOEhhBZG9iZUlkZW50aXR5VGlueVRpbnktMAAAAAAKABQDAAEAAAAAAwADAQELFyOLFpUH+IgGgQcOixb3wAf4iAb7wAcOixb6GAf4iAb+GAcOAAEBAQn4Hgwmi/ciEgAAAfQAAAAAAAA=";

    private static string Binary(string base64, string entries) => Stream(System.Text.Encoding.Latin1.GetString(Convert.FromBase64String(base64)), entries);

    [Theory, InlineData(0, 0, 0, 255), InlineData(1, 255, 255, 255)]
    public async Task JpxOpacity_IsUsedWhenSMaskInDataSaysSo(int code, int r, int g, int b)
    {
        // The right half is blue, its upper part is transparent and its lower part half so (Table 89).
        var picture = await DrawAsync(
            "80 0 0 80 0 0 cm /I Do",
            "/XObject << /I 5 0 R >>",
            more: [Binary(JpxWithOpacity, $"/Type /XObject /Subtype /Image /Width 8 /Height 8 /ColorSpace /DeviceRGB /Filter /JPXDecode /SMaskInData {code}")]
        );

        picture.ShouldShow(20, 60, 255, 0, 0);
        picture.ShouldShow(60, 60, r, g, b);
        picture.ShouldShow(60, 20, code == 0 ? 0 : 127, code == 0 ? 0 : 127, 255);
    }

    [Fact]
    public async Task CidFontInsideOpenType_FindsGlyphsByCid()
    {
        var picture = await DrawAsync(
            "BT /F 50 Tf 10 10 Td <000A0014> Tj ET",
            "/Font << /F << /Type /Font /Subtype /Type0 /BaseFont /Tiny /Encoding /Identity-H /DescendantFonts [<< /Type /Font /Subtype /CIDFontType0 /BaseFont /Tiny /DW 600 /CIDSystemInfo << /Registry (Adobe) /Ordering (Identity) /Supplement 0 >> /FontDescriptor << /Type /FontDescriptor /FontName /Tiny /Flags 4 /FontFile3 5 0 R >> >>] >> >>",
            more: [Binary(CidFont, "/Subtype /OpenType")]
        );

        picture.ShouldShow(20, 20, 0, 0, 0);
        picture.ShouldShow(20, 40, 255, 255, 255);
        picture.ShouldShow(50, 50, 0, 0, 0);
    }

    [Fact]
    public async Task GroupInsideAKnockoutGroup_ReplacesWhatItCovers_NotOnlyWhereItIsOpaque()
    {
        // The inner group is half transparent, so without its shape the red square would show through (§11.4.6).
        const string group = "/Type /XObject /Subtype /Form /BBox [0 0 100 100] /Group << /S /Transparency /I true ";
        const string half = "/ExtGState << /G << /ca .5 >> >>";
        var picture = await DrawAsync(
            "/X Do",
            "/XObject << /X 5 0 R >>",
            more:
            [
                Stream("1 0 0 rg 0 0 60 60 re f /Y Do", group + "/K true >> /Resources << /XObject << /Y 6 0 R >> >>"),
                Stream("/G gs 0 0 1 rg 40 40 60 60 re f", $"{group} >> /Resources << {half} >>")
            ]
        );

        picture.ShouldShow(20, 20, 255, 0, 0);
        picture.ShouldShow(80, 80, 128, 128, 255);
        picture.ShouldShow(50, 50, 128, 128, 255);
    }

    [Fact]
    public async Task MissingPattern_PaintsNothing()
    {
        // The colour after "cs" is a pattern that paints nothing (§8.6.8), and there is no other to replace it.
        var picture = await DrawAsync("/Pattern cs /P1 scn 10 10 80 80 re f");

        picture.Ink().Right.ShouldBe(-1);
    }

    [Theory,
     // Black text over yellow keeps the yellow; without /OP it knocks the yellow out.
     InlineData("/OP true /OPM 1", "0 0 0 .5 k", true),
     InlineData("/OP true /OPM 0", "0 0 0 .5 k", false),
     InlineData("/OPM 1", "0 0 0 .5 k", false),
     InlineData("/OP true", "/Spot cs .5 scn", true)]
    public async Task Overprint_KeepsTheOtherInks(string state, string color, bool keepsYellow)
    {
        var picture = await DrawAsync(
            $"0 0 1 0 k 0 0 100 100 re f /G gs {color} 20 20 60 60 re f",
            $"/ExtGState << /G << {state} >> >> /ColorSpace << /Spot [/Separation /Gold /DeviceCMYK << /FunctionType 2 /Domain [0 1] /N 1 /C0 [0 0 0 0] /C1 [0 0 0 1] >>] >>",
            "/MediaBox [0 0 100 100] /Group << /S /Transparency /CS /DeviceCMYK >>"
        );

        var (r, g, b) = picture.At(50, 50);
        (r - b > 60 && g - b > 60).ShouldBe(keepsYellow, $"{r} {g} {b}");
        picture.ShouldShow(5, 5, 255, 242, 0);
    }

    [Theory,
     InlineData("/Subtype /Text /Name /Help /C [1 1 0]", 11, 88),
     InlineData("/Subtype /Text", 11, 88),
     InlineData("/Subtype /Stamp /Name /NotApproved", 12, 88),
     InlineData("/Subtype /Caret", 50, 15),
     InlineData("/Subtype /FreeText /DA (/Helv 12 Tf 1 0 0 rg) /Contents (A line of text)", 10, 50)]
    public async Task Annotation_WithoutAppearance_IsDrawn(string entries, int x, int y)
    {
        var picture = await DrawAsync("", page: $"/MediaBox [0 0 100 100] /Annots [<< /Type /Annot {entries} /Rect [10 10 90 90] >>]");

        picture.At(x, y).ShouldNotBe((255, 255, 255));
        var (left, bottom, right, top) = picture.Ink();
        (left >= 10 && bottom >= 10 && right < 90 && top < 90).ShouldBeTrue($"{left} {bottom} {right} {top}");
    }

    [Theory,
     InlineData("/Subtype /Square /C [1 0 0] /IC [1 0 0]", "/CA .5", 255, 128, 128),
     InlineData("/Subtype /Square /C [1 0 0] /IC [1 0 0]", "", 255, 0, 0),
     InlineData("/Subtype /Highlight /C [1 1 0] /QuadPoints [10 90 90 90 10 10 90 10]", "/CA .5", 255, 255, 128)]
    public async Task Annotation_WithoutAppearance_HasItsOpacity(string entries, string opacity, int r, int g, int b)
    {
        var picture = await DrawAsync("", page: $"/MediaBox [0 0 100 100] /Annots [<< /Type /Annot {entries} {opacity} /Rect [10 10 90 90] >>]");

        picture.ShouldShow(50, 50, r, g, b);
    }

    [Fact]
    public async Task Annotation_WithAppearance_IgnoresItsOpacity()
    {
        var picture = await DrawAsync(
            "",
            page: "/MediaBox [0 0 100 100] /Annots [<< /Type /Annot /Subtype /Square /CA .5 /Rect [10 10 90 90] /AP << /N 5 0 R >> >>]",
            more: Stream("1 0 0 rg 0 0 80 80 re f", "/Type /XObject /Subtype /Form /BBox [0 0 80 80]")
        );

        picture.ShouldShow(50, 50, 255, 0, 0);
    }

    [Fact]
    public async Task Note_KeepsItsSizeAndDirection_OnATurnedPage()
    {
        // The upper left corner of the note is at (10, 90), which is at (90, 90) of the picture (§12.5.6.4).
        var picture = await DrawAsync("", page: "/MediaBox [0 0 100 100] /Rotate 90 /Annots [<< /Type /Annot /Subtype /Text /C [0 0 1] /Rect [10 50 40 90] >>]");

        picture.ShouldShow(93, 87, 0, 0, 255);
        picture.ShouldShow(87, 87, 255, 255, 255);
    }

    // ── ICC profiles (§8.6.5.5) ───────────────────────────────────────────────

    internal static string Profile(string space, string connection, params (string Name, byte[] Data)[] tags)
    {
        List<byte> data = [.. new byte[16], .. System.Text.Encoding.ASCII.GetBytes(space + connection), .. new byte[104]];
        data.AddRange(Big(tags.Length));
        var start = 132 + (12 * tags.Length);
        foreach (var (name, bytes) in tags)
        {
            data.AddRange([.. System.Text.Encoding.ASCII.GetBytes(name), .. Big(start), .. Big(bytes.Length)]);
            start += bytes.Length;
        }

        foreach (var (_, bytes) in tags)
            data.AddRange(bytes);
        return System.Text.Encoding.Latin1.GetString([.. data]);
    }

    internal static byte[] Big(int value) => [(byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value];

    private static byte[] Xyz(double x, double y, double z) => [.. "XYZ \0\0\0\0"u8, .. Big((int)(x * 65536)), .. Big((int)(y * 65536)), .. Big((int)(z * 65536))];

    private static byte[] Gamma(byte whole) => [.. "curv\0\0\0\0"u8, .. Big(1), whole, 0];

    [Theory, InlineData("1 0 0", 255, 0, 0), InlineData(".5 .5 .5", 188, 188, 188), InlineData("0 .2 0", 0, 124, 0)]
    public async Task IccProfile_WithCurvesAndMatrix_IsApplied(string color, int r, int g, int b)
    {
        // The primaries of sRGB with linear values: half the light is 188 of 255.
        var profile = Profile("RGB ", "XYZ ", ("rXYZ", Xyz(.4361, .2225, .0139)), ("gXYZ", Xyz(.3851, .7169, .0971)), ("bXYZ", Xyz(.1431, .0606, .7141)), ("rTRC", Gamma(1)), ("gTRC", Gamma(1)), ("bTRC", Gamma(1)));
        var picture = await DrawAsync($"/C cs {color} sc 0 0 100 100 re f", "/ColorSpace << /C [/ICCBased 5 0 R] >>", more: [Stream(profile, "/N 3")]);

        picture.ShouldShow(50, 50, r, g, b);
    }

    [Theory, InlineData("0 0 0 0", 255, 255, 255), InlineData("0 0 0 1", 0, 0, 0), InlineData("1 0 0 0", 119, 119, 119), InlineData("0 0 0 .5", 119, 119, 119)]
    public async Task IccProfile_WithATable_IsApplied(string color, int r, int g, int b)
    {
        // Two points per ink. Paper is L* 100, cyan alone L* 50, and any black L* 0; a* and b* are 0 at 128.
        var line = Enumerable.Range(0, 256).Select(static i => (byte)i).ToArray();
        var grid = Enumerable.Range(0, 16).SelectMany(static i => new byte[] { (i & 1) != 0 ? (byte)0 : (i & 8) != 0 ? (byte)128 : (byte)255, 128, 128 });
        byte[] table = [.. "mft1\0\0\0\0"u8, 4, 3, 2, 0, .. new byte[36], .. line, .. line, .. line, .. line, .. grid, .. line, .. line, .. line];
        var picture = await DrawAsync($"/C cs {color} sc 0 0 100 100 re f", "/ColorSpace << /C [/ICCBased 5 0 R] >>", more: [Stream(Profile("CMYK", "Lab ", ("A2B0", table)), "/N 4")]);

        picture.ShouldShow(50, 50, r, g, b);
    }

    [Fact]
    public async Task IccProfile_ThatIsDamaged_LeavesTheAlternateSpace()
    {
        var picture = await DrawAsync("/C cs 0 1 0 sc 0 0 100 100 re f", "/ColorSpace << /C [/ICCBased 5 0 R] >>", more: [Stream("no profile", "/N 3 /Alternate /DeviceRGB")]);

        picture.ShouldShow(50, 50, 0, 255, 0);
    }
}
