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

    // Every place that shows text has a letter of its own: the page, a form, a pattern, an appearance and a soft mask.
    [Fact]
    public async Task SubsetFonts_KeepsWhatEveryContentShows_AndLooksTheSame()
    {
        var ct = TestContext.Current.CancellationToken;
        var program = LoadDejaVuSansRegular();
        const string font = "<< /Type /Font /Subtype /TrueType /BaseFont /DejaVu /Encoding /WinAnsiEncoding /FontDescriptor 6 0 R >>";
        static string Form(string entries, string content) => $"<< {entries} /Length {content.Length} >>\nstream\n{content}\nendstream";
        await using var doc = await LoadAsync(
            RawPdfBuilder.Build(
                [
                    "<< /Type /Catalog /Pages 2 0 R >>", "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
                    "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /Contents 4 0 R /Annots [<< /Type /Annot /Subtype /Stamp /Rect [50 0 100 30] /AP << /N 10 0 R >> >>]" +
                    " /Resources << /Font << /F1 5 0 R >> /XObject << /X 8 0 R >> /Pattern << /P 9 0 R >> /ExtGState << /G << /SMask << /S /Luminosity /G 11 0 R >> >> >> >> >>",
                    Form("", "BT /F1 20 Tf 5 70 Td <E9> Tj ET /X Do /Pattern cs /P scn 0 30 50 30 re f q /G gs 0 g 50 30 50 30 re f Q"),
                    font,
                    "<< /Type /FontDescriptor /FontName /DejaVu /Flags 32 /FontFile2 7 0 R >>",
                    $"<< /Length {program.Length} >>\nstream\n{Encoding.Latin1.GetString(program)}\nendstream",
                    // The form has a font dictionary of its own, written inside its resources.
                    Form($"/Type /XObject /Subtype /Form /BBox [0 0 100 100] /Resources << /Font << /F2 {font} >> >>", "BT /F2 20 Tf 50 70 Td (B) Tj ET"),
                    Form("/PatternType 1 /PaintType 1 /TilingType 1 /BBox [0 0 25 30] /XStep 25 /YStep 30 /Resources << /Font << /F1 5 0 R >> >>", "0 g BT /F1 20 Tf 3 8 Td (C) Tj ET"),
                    Form("/Type /XObject /Subtype /Form /BBox [0 0 50 30] /Resources << /Font << /F1 5 0 R >> >>", "BT /F1 20 Tf 5 8 Td (D) Tj ET"),
                    Form("/Type /XObject /Subtype /Form /BBox [0 0 100 100] /Group << /S /Transparency /CS /DeviceGray >> /Resources << /Font << /F1 5 0 R >> >>", "1 g BT /F1 30 Tf 60 35 Td (O) Tj ET")
                ]
            ),
            ct
        );
        var before = await Renderer.RenderPageAsync(doc.Pages[1], new RenderOptions(72), ct);

        await Processor.SubsetFontsAsync(doc, ct);

        var after = await Renderer.RenderPageAsync(doc.Pages[1], new RenderOptions(72), ct);
        PdfTestConstants.DecodePdfEncoderPng(after, out _, out _, out _).ShouldBe(PdfTestConstants.DecodePdfEncoderPng(before, out _, out _, out _));

        var core = ((PdfDocumentAdapter)doc).Core;
        var descriptor = core.CollectObjects().Select(static o => o.Value).OfType<PdfDictionary>().Single(static d => d.GetName("Type") == "FontDescriptor");
        var stream = core.ResolveStream(descriptor["FontFile2"])!;
        var data = core.DecodeStream(stream).ToArray();
        var subset = SfntFont.TryRead(data).ShouldNotBeNull();
        // The Mac character map has é at 0x8E, and a reader may also look up its code 0xE9 there (ISO 32000-1 §9.6.6.4).
        subset.Maps.SelectMany(static m => m.Glyphs.Keys).Distinct().Order().Select(static c => (char)c).ShouldBe(['B', 'C', 'D', 'O', '\u008e', '\u00c8', '\u00e9']);
        // The parts of the composite glyph stay, the other outlines go.
        var glyphs = SfntFont.TryRead(program)!.Maps.First(static m => m.Platform == 3).Glyphs;
        "BCDOe".Select(c => subset.HasOutline(glyphs[c])).ShouldAllBe(static kept => kept);
        subset.HasOutline(glyphs['A']).ShouldBeFalse();
        ((PdfName)stream.Dictionary["Filter"]!).Value.ShouldBe("FlateDecode");
        ((PdfInteger)stream.Dictionary["Length1"]!).Value.ShouldBe(data.Length);

        var names = core.CollectObjects().Select(static o => o.Value).OfType<PdfDictionary>().Where(static d => d.GetName("Type") == "Font").Select(static d => d.GetName("BaseFont")).ToList();
        names.Add(descriptor.GetName("FontName"));
        var inForm = core.CollectObjects().Select(static o => o.Value).OfType<PdfStream>().Select(s => core.ResolveDict(core.ResolveDict(s.Dictionary["Resources"])?["Font"])?["F2"]).OfType<PdfDictionary>().Single();
        names.Add(inForm.GetName("BaseFont"));
        names.Distinct().ShouldHaveSingleItem().ShouldNotBeNull().ShouldMatch("^[A-Z]{6}\\+DejaVu$");
    }

    // §9.6.6.4: the codes of a symbolic font may be at 0xF100 and up in its (3, 0) character map.
    [Fact]
    public async Task SubsetFonts_SymbolicFontWithCodesAt0xF100_KeepsTheShownGlyphs()
    {
        var ct = TestContext.Current.CancellationToken;
        var full = SfntFont.TryRead(LoadDejaVuSansRegular()).ShouldNotBeNull();
        var glyphs = full.Maps.First(static m => m.Platform == 3).Glyphs;
        var (a, b, c) = (glyphs['A'], glyphs['B'], glyphs['C']);
        // Keep() puts the codes at 0xF000 | key, so these land at 0xF141 to 0xF143.
        var program = full.Keep(new HashSet<int> { a, b, c }, symbols: new Dictionary<uint, int> { [0x141] = a, [0x142] = b, [0x143] = c });
        const string content = "BT /F1 40 Tf 5 30 Td (AB) Tj ET";
        await using var doc = await LoadAsync(
            RawPdfBuilder.Build(
                [
                    "<< /Type /Catalog /Pages 2 0 R >>", "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
                    "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /Contents 4 0 R /Resources << /Font << /F1 5 0 R >> >> >>",
                    $"<< /Length {content.Length} >>\nstream\n{content}\nendstream",
                    "<< /Type /Font /Subtype /TrueType /BaseFont /DejaVu /FontDescriptor 6 0 R >>",
                    "<< /Type /FontDescriptor /FontName /DejaVu /Flags 4 /FontFile2 7 0 R >>",
                    $"<< /Length {program.Length} >>\nstream\n{Encoding.Latin1.GetString(program)}\nendstream"
                ]
            ),
            ct
        );
        var before = await Renderer.RenderPageAsync(doc.Pages[1], new RenderOptions(72), ct);

        await Processor.SubsetFontsAsync(doc, ct);

        var after = await Renderer.RenderPageAsync(doc.Pages[1], new RenderOptions(72), ct);
        var pixels = PdfTestConstants.DecodePdfEncoderPng(after, out _, out _, out _);
        pixels.ShouldBe(PdfTestConstants.DecodePdfEncoderPng(before, out _, out _, out _));
        pixels.ShouldContain(static v => v < 128);

        var core = ((PdfDocumentAdapter)doc).Core;
        var descriptor = core.CollectObjects().Select(static o => o.Value).OfType<PdfDictionary>().Single(static d => d.GetName("Type") == "FontDescriptor");
        var subset = SfntFont.TryRead(core.DecodeStream(core.ResolveStream(descriptor["FontFile2"])!).ToArray()).ShouldNotBeNull();
        subset.Maps.SelectMany(static m => m.Glyphs.Keys).Order().ShouldBe([0xF141u, 0xF142u]);
        new[] { a, b, c }.Select(subset.HasOutline).ShouldBe([true, true, false]);
    }

    [Fact]
    public async Task SubsetFonts_CompositeTrueTypeFont_KeepsTheShownGlyphs()
    {
        var ct = TestContext.Current.CancellationToken;
        var program = LoadDejaVuSansRegular();
        var glyphs = SfntFont.TryRead(program)!.Maps.First(static m => m.Platform == 3).Glyphs;
        var content = $"BT /F1 40 Tf 5 30 Td <{glyphs['H']:X4}{glyphs['i']:X4}> Tj ET";
        await using var doc = await LoadAsync(
            RawPdfBuilder.Build(
                [
                    "<< /Type /Catalog /Pages 2 0 R >>", "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
                    "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /Contents 4 0 R /Resources << /Font << /F1 5 0 R >> >> >>",
                    $"<< /Length {content.Length} >>\nstream\n{content}\nendstream",
                    "<< /Type /Font /Subtype /Type0 /BaseFont /DejaVu /Encoding /Identity-H /DescendantFonts [8 0 R] >>",
                    "<< /Type /FontDescriptor /FontName /DejaVu /Flags 4 /FontFile2 7 0 R >>",
                    $"<< /Length {program.Length} >>\nstream\n{Encoding.Latin1.GetString(program)}\nendstream",
                    "<< /Type /Font /Subtype /CIDFontType2 /BaseFont /DejaVu /CIDSystemInfo << /Registry (Adobe) /Ordering (Identity) /Supplement 0 >> /CIDToGIDMap /Identity /FontDescriptor 6 0 R >>"
                ]
            ),
            ct
        );
        var before = await Renderer.RenderPageAsync(doc.Pages[1], new RenderOptions(72), ct);

        await Processor.SubsetFontsAsync(doc, ct);

        var after = await Renderer.RenderPageAsync(doc.Pages[1], new RenderOptions(72), ct);
        PdfTestConstants.DecodePdfEncoderPng(after, out _, out _, out _).ShouldBe(PdfTestConstants.DecodePdfEncoderPng(before, out _, out _, out _));

        var core = ((PdfDocumentAdapter)doc).Core;
        var objects = core.CollectObjects().Select(static o => o.Value).OfType<PdfDictionary>().ToList();
        var subset = SfntFont.TryRead(core.DecodeStream(core.ResolveStream(objects.Single(static d => d.GetName("Type") == "FontDescriptor")["FontFile2"])!).ToArray()).ShouldNotBeNull();
        "Hi".Select(c => subset.HasOutline(glyphs[c])).ShouldAllBe(static kept => kept);
        subset.HasOutline(glyphs['A']).ShouldBeFalse();
        objects.Where(static d => d.GetName("Type") == "Font").Select(static d => d.GetName("BaseFont")).Distinct().ShouldHaveSingleItem().ShouldNotBeNull().ShouldMatch("^[A-Z]{6}\\+DejaVu$");
    }
}
