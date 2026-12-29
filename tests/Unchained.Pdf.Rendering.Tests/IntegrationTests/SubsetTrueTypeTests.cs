using System.Text;
using Shouldly;
using Unchained.Pdf.Core;
using Unchained.Pdf.Engine;
using Unchained.Pdf.Engine.PageResources;
using Unchained.Pdf.Models;
using Unchained.Pdf.Rendering.Tests.Helpers;
using Unchained.Pdf.Tests.Shared;
using Xunit;

namespace Unchained.Pdf.Rendering.Tests.IntegrationTests;

/// <summary>Letters that a redaction removes also leave an embedded TrueType subset, and the others look the same.</summary>
public sealed class SubsetTrueTypeTests : RendererTestBase
{
    [Fact]
    public async Task TrueTypeFont_KeepsOnlyTheLettersThatAreStillShown()
    {
        var ct = TestContext.Current.CancellationToken;
        var program = LoadDejaVuSansRegular();
        const string content = "BT /F1 20 Tf 5 70 Td (SECx) Tj 0 -60 Td (xyC) Tj ET";
        await using var doc = await LoadAsync(
            RawPdfBuilder.Build(
                [
                    "<< /Type /Catalog /Pages 2 0 R >>", "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
                    "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /Contents 4 0 R /Resources << /Font << /F1 5 0 R >> >> >>",
                    $"<< /Length {content.Length} >>\nstream\n{content}\nendstream",
                    $"<< /Type /Font /Subtype /TrueType /BaseFont /ABCDEF+DejaVu /Encoding /WinAnsiEncoding /FirstChar 0 /LastChar 255 /Widths [{string.Join(' ', Enumerable.Repeat("650", 256))}] /FontDescriptor 6 0 R >>",
                    "<< /Type /FontDescriptor /FontName /ABCDEF+DejaVu /Flags 32 /FontFile2 7 0 R >>",
                    $"<< /Length {program.Length} >>\nstream\n{Encoding.Latin1.GetString(program)}\nendstream"
                ]
            ),
            ct
        );
        var before = await Renderer.RenderPageAsync(doc.Pages[1], new RenderOptions(72), ct);

        await new Redactor().RedactAsync(doc, [new RedactionRegion(1, 0, 60, 100, 40)], ct);

        // The lower half of the page is not redacted.
        var after = await Renderer.RenderPageAsync(doc.Pages[1], new RenderOptions(72), ct);
        var a = PdfTestConstants.DecodePdfEncoderPng(before, out _, out _, out var stride).AsSpan(50 * stride).ToArray();
        PdfTestConstants.DecodePdfEncoderPng(after, out _, out _, out _).AsSpan(50 * stride).ToArray().ShouldBe(a);
        a.Any(static v => v is > 0 and < 255).ShouldBeTrue();

        var core = ((PdfDocumentAdapter)doc).Core;
        var descriptor = core.CollectObjects().Select(static o => o.Value).OfType<PdfDictionary>().Single(static d => d.GetName("Type") == "FontDescriptor");
        var data = core.DecodeStream(core.ResolveStream(descriptor["FontFile2"])!).ToArray();
        var font = SfntFont.TryRead(data).ShouldNotBeNull();
        font.Maps.SelectMany(static m => m.Glyphs.Keys).Distinct().Order().Select(static c => (char)c).ShouldBe(['C', 'x', 'y']);
        data.Length.ShouldBeLessThan(program.Length / 2);
    }
}
