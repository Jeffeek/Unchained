using Shouldly;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using Unchained.Ooxml;
using Unchained.Ooxml.Drawing;
using Unchained.Ooxml.Media;
using Unchained.Pptx.Engine;
using Unchained.Pptx.Media;
using Unchained.Pptx.Models.Shapes;
using Unchained.Pptx.Shapes;
using Unchained.Pptx.Tests.Shared;
using Xunit;

namespace Unchained.Pptx.Tests.IntegrationTests;

/// <summary>
///     Exporters must emit invariant decimals: output under a comma-decimal culture equals invariant-culture output.
/// </summary>
public sealed class CultureInvariantExportTests : PptxTestBase
{
    [Fact]
    public async Task Export_UnderCommaDecimalCulture_MatchesInvariantOutput()
    {
        var doc = FractionalDeck();
        var original = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
            var expected = await ExportAllAsync(doc);

            CultureInfo.CurrentCulture = new CultureInfo("de-DE");
            var actual = await ExportAllAsync(doc);

            actual.ShouldSatisfyAllConditions(
                () => actual.Pdf.ShouldBe(expected.Pdf, "PDF"),
                () => actual.Svg.ShouldBe(expected.Svg, "SVG"),
                () => actual.Html.ShouldBe(expected.Html, "HTML"),
                () => actual.OdpContent.ShouldBe(expected.OdpContent, "ODP content.xml"),
                () => actual.OdpStyles.ShouldBe(expected.OdpStyles, "ODP styles.xml")
            );
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
        }
    }

    private static PresentationDocument FractionalDeck()
    {
        var doc = PptxFixtures.WithSlides(1);
        var slide = doc.Slides[0];
        slide.Background.Fill.SetSolid(ColorSpec.FromRgb(0x20, 0x40, 0x60));

        var shape = slide.Shapes.AddShape(AutoShapeType.Rectangle, new Emu(123_456), new Emu(234_567), new Emu(3_456_789), new Emu(2_345_678));
        shape.Fill.SetSolid(ColorSpec.FromArgb(128, 200, 100, 50));
        shape.Line.SetSolid(ColorSpec.FromArgb(128, 0, 0, 0), 1.5);
        var runs = shape.TextFrame.Paragraphs.Add().Runs;
        runs.Add("First").Format.FontSizePoints = 10.5;
        var second = runs.Add("Second").Format;
        second.FontSizePoints = 14.5;
        second.Fill = new FillFormat();
        _ = second.Fill.SetSolid(ColorSpec.FromRgb(1, 2, 3));

        var table = slide.Shapes.AddTable(new Emu(123_456), new Emu(3_000_001), [new Emu(1_234_567)], [new Emu(765_432)]);
        table.Grid[0, 0].Fill.SetSolid(ColorSpec.FromRgb(0xEE, 0xEE, 0xEE));
        table.Grid[0, 0].TextFrame.Paragraphs.Add("Cell");

        var image = new EmbeddedImage("image/jpeg", new byte[] { 0xFF, 0xD8, 0xFF, 0xE0 })
        {
            PartUri = "/ppt/media/image1.jpg",
            PixelWidth = 4,
            PixelHeight = 4
        };
        doc.Media.AddImage(image);
        _ = slide.Shapes.AddPicture(image, new Emu(4_000_001), new Emu(123_456), new Emu(1_234_567), new Emu(765_432));

        return doc;
    }

    private async Task<(string Pdf, string Svg, string Html, string OdpContent, string OdpStyles)> ExportAllAsync(PresentationDocument doc)
    {
        var token = TestContext.Current.CancellationToken;

        using var pdf = new MemoryStream();
        await Processor.SaveAsPdfAsync(doc, pdf, null, token);
        var svg = await Processor.ExportSlideAsSvgAsync(doc.Slides[0], doc.SlideSize, cancellationToken: token);
        var html = await PresentationProcessor.ExportHtmlPlayerAsync(doc, cancellationToken: token);
        var odp = await Processor.ExportOdpAsync(doc, cancellationToken: token);

        using var zip = new ZipArchive(new MemoryStream(odp), ZipArchiveMode.Read);
        return (
            Encoding.Latin1.GetString(pdf.ToArray()),
            Encoding.UTF8.GetString(svg),
            Encoding.UTF8.GetString(html),
            ReadEntry(zip, "content.xml"),
            ReadEntry(zip, "styles.xml")
        );
    }

    private static string ReadEntry(ZipArchive zip, string name)
    {
        using var reader = new StreamReader(zip.GetEntry(name)!.Open(), Encoding.UTF8);
        return reader.ReadToEnd();
    }
}
