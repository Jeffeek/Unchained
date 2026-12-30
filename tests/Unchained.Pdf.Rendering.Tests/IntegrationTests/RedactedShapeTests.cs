using System.Globalization;
using System.Text;
using Shouldly;
using Unchained.Pdf.Core;
using Unchained.Pdf.Engine;
using Unchained.Pdf.Models;
using Unchained.Pdf.Rendering.Tests.Helpers;
using Unchained.Pdf.Tests.Shared;
using Xunit;

namespace Unchained.Pdf.Rendering.Tests.IntegrationTests;

/// <summary>A shape loses the part in the region and keeps the rest (ISO 32000-1 §12.5.6.23).</summary>
public sealed class RedactedShapeTests : RendererTestBase
{
    // Pixels 30 to 60 in both directions, on a page of 100 by 100.
    private static readonly RedactionRegion Region = new(1, 30, 30, 30, 30);

    // The renderer allows a curve to be 0.1 pixels off, which is up to 26 levels of grey.
    private const double Tolerance = 26;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static byte[] Pdf(string content) => RawPdfBuilder.Build(
        [
            "<< /Type /Catalog /Pages 2 0 R >>", "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /Contents 4 0 R /Resources << /Font << /F1 << /Type /Font /Subtype /Type1 /BaseFont /Helvetica >> >> >> >>",
            $"<< /Length {content.Length} >>\nstream\n{content}\nendstream"
        ]
    );

    private async Task<Func<int, int, double>> DrawAsync(string content)
    {
        await using var doc = await LoadAsync(Pdf(content), Ct);
        var png = await Renderer.RenderPageAsync(doc.Pages[1], new RenderOptions(72), Ct);
        var raw = PdfTestConstants.DecodePdfEncoderPng(png, out _, out var height, out var stride);
        return (x, y) => (double)raw[((height - 1 - y) * stride) + 1 + (x * 4)];
    }

    // The content of the redacted page without the cover, so that a test sees what is below it.
    private static async Task<string> RedactAsync(string content)
    {
        await using var doc = await LoadAsync(Pdf(content), Ct);
        await new Redactor().RedactAsync(doc, [Region], Ct);
        var operators = doc.Pages[1].GetContentOperators().ToList();
        var result = new StringBuilder();
        foreach (var op in operators.Take(operators.FindLastIndex(static o => o.Name == "q")))
            result.Append(string.Join(' ', op.Operands.Select(Write))).Append(' ').Append(op.Name).Append('\n');
        return result.ToString();

        static string Write(PdfObject value) => value switch
        {
            PdfArray array => $"[{string.Join(' ', array.Elements.Select(Write))}]",
            PdfInteger i => i.Value.ToString(CultureInfo.InvariantCulture),
            PdfName name => $"/{name.Value}",
            PdfString text => $"<{Convert.ToHexString(text.Bytes.Span)}>",
            PdfReal r => r.Value.ToString("0.############", CultureInfo.InvariantCulture),
            _ => throw new NotSupportedException()
        };
    }

    [
        Theory,
        InlineData("10 10 60 60 re f"),
        InlineData("10 40 80 10 re f"),
        InlineData("40 40 10 10 re f"),
        InlineData("5 5 90 90 re 20 20 60 60 re f*"),
        InlineData("5 5 90 90 re 35 35 60 20 re f*"),
        InlineData("5 5 90 90 re 35 35 60 20 re f"),
        InlineData("10 10 m 90 45 l 10 90 l f"),
        InlineData("10 50 m 10 90 90 90 90 50 c 90 10 10 10 10 50 c f"),
        InlineData("q 0.7 0.7 -0.7 0.7 50 0 cm 10 10 50 50 re f Q"),
        InlineData("q 0.01 0 0 0.02 0 0 cm 1000 500 6000 3000 re f Q"),
        InlineData("2 w 10 45 m 90 45 l S"),
        InlineData("12 w 45 5 m 45 95 l S"),
        InlineData("12 w 10 20 m 90 70 l S"),
        InlineData("8 w 1 J 10 20 m 90 70 l S"),
        InlineData("8 w 2 J 10 20 m 90 70 l S"),
        InlineData("6 w 26 5 m 26 95 l S"),
        InlineData("8 w 27 5 m 27 95 l S"),
        InlineData("4 w 20 20 50 50 re S"),
        InlineData("4 w 1 j 20 20 m 70 20 l 45 45 l s"),
        InlineData("4 w 5 45 m 28 45 l 5 50 l S"),
        InlineData("10 w 1 J 25 45 m 25 45 l S"),
        InlineData("10 w 1 J 27 45 m 27 45 l S"),
        InlineData("4 w [10 5] 3 d 5 45 m 95 45 l S"),
        InlineData("3 w [7 4] 0 d 20 20 50 50 re S"),
        InlineData("4 w 0.5 G 0.8 g 20 20 50 50 re B"),
        InlineData("4 w 0.5 G 0.8 g 20 20 m 70 20 l 45 75 l b*"),
        InlineData("q 2 0 0 0.5 0 0 cm 4 w 5 80 m 45 90 l S Q"),
        InlineData("q 20 20 m 80 20 l 50 80 l h W n 0 0 100 100 re f Q"),
        InlineData("q 40 40 m 50 40 l 45 50 l h W n 0 0 100 100 re f Q 5 5 10 10 re f"),
        InlineData("q 10 10 60 60 re W n 0 0 100 100 re f Q")
    ]
    public async Task Shape_LosesOnlyItsPartInTheRegion(string content)
    {
        var before = await DrawAsync(content);
        var redacted = await RedactAsync(content);
        var after = await DrawAsync(redacted);

        for (var y = 0; y < 100; y++)
        {
            for (var x = 0; x < 100; x++)
            {
                var inside = x is >= 30 and < 60 && y is >= 30 and < 60;
                // Slanted ends of lines are cut across the line, so the pixels next to the region may differ.
                var near = x is >= 21 and < 69 && y is >= 21 and < 69;
                if (inside)
                    after(x, y).ShouldBe(255, $"({x}, {y}) is painted by\n{redacted}");
                else if (!near)
                    after(x, y).ShouldBe(before(x, y), Tolerance, $"({x}, {y}) differs after\n{redacted}");
            }
        }
    }

    [Theory, InlineData("10 10 60 60 re f"), InlineData("10 w 1 0 0 1 0 0 cm 10 45 m 90 45 l S"), InlineData("10 50 m 10 90 90 90 90 50 c 90 10 10 10 10 50 c f")]
    public async Task ACutAcrossALine_IsExact(string content)
    {
        var (before, after) = (await DrawAsync(content), await DrawAsync(await RedactAsync(content)));

        for (var i = 0; i < 100; i++)
        {
            foreach (var (x, y) in new[] { (29, i), (60, i), (i, 29), (i, 60) })
                after(x, y).ShouldBe(before(x, y), Tolerance, $"({x}, {y})");
        }
    }

    // §9.3.6: the painting after the text shows only through its glyphs.
    [Fact]
    public async Task TextUsedAsAClip_StillClips_WhenAllItsGlyphsAreRemoved()
    {
        var redacted = await RedactAsync("q BT /F1 20 Tf 7 Tr 35 40 Td (AB) Tj ET 0 0 100 100 re f Q 5 5 10 10 re f");
        var after = await DrawAsync(redacted);

        after(5, 90).ShouldBe(255);
        after(80, 20).ShouldBe(255);
        after(8, 8).ShouldBe(0);
    }

    [Theory, InlineData("5 5 90 90 re 20 20 60 60 re f*"), InlineData("2 w 20 20 50 50 re S"), InlineData("30 5 m 30 95 l 10 95 l f"), InlineData("0 0 100 100 re W n 1 w 5 5 m 95 5 l S")]
    public async Task ShapeAroundTheRegion_StaysAsItIs(string content) =>
        (await RedactAsync(content)).Split((char[])[' ', '\n'], StringSplitOptions.RemoveEmptyEntries).ShouldBe($"q {content} Q".Split(' '));
}
