using Shouldly;
using Unchained.Pdf.Abstractions;
using Unchained.Pdf.Engine;
using Unchained.Pdf.Models;
using Unchained.Pdf.Rendering.Engine;
using Unchained.Pdf.Tests.Shared;
using Xunit;

namespace Unchained.Pdf.Rendering.Tests.UnitTests.Engine;

public sealed class UnchainedPdfRendererTests
{
    private static readonly IDocumentProcessor Processor = new DocumentProcessor();

    private static async Task<IPdfDocument> LoadTestDocumentAsync()
    {
        // ReSharper disable BadListLineBreaks
        var testPdfPath = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "Unchained.Pdf.Tests", "TestFiles", "simple.pdf");
        // ReSharper restore BadListLineBreaks
        if (!File.Exists(testPdfPath))
            testPdfPath = Path.Combine(AppContext.BaseDirectory, "TestFiles", "simple.pdf");

        var bytes = await File.ReadAllBytesAsync(testPdfPath);
        return await Processor.LoadAsync(new MemoryStream(bytes), CancellationToken.None);
    }

    [Fact]
    public async Task RenderPageAsync_WithValidPdf_RendersPage()
    {
        await using var doc = await LoadTestDocumentAsync();
        using var renderer = new UnchainedPdfRenderer();
        var page = doc.Pages[1];

        var result = await renderer.RenderPageAsync(page, new RenderOptions { Dpi = 96 }, TestContext.Current.CancellationToken);

        result.ShouldNotBeNull();
        result.ShouldNotBeEmpty();
    }

    [Fact]
    public async Task RenderPageAsync_WithHighDpi_ProducesLargerImage()
    {
        await using var doc = await LoadTestDocumentAsync();
        using var renderer = new UnchainedPdfRenderer();
        var page = doc.Pages[1];

        var result72 = await renderer.RenderPageAsync(page, new RenderOptions { Dpi = 72 }, TestContext.Current.CancellationToken);
        var result144 = await renderer.RenderPageAsync(page, new RenderOptions { Dpi = 144 }, TestContext.Current.CancellationToken);

        result144.Length.ShouldBeGreaterThan(result72.Length);
    }

    [Fact]
    public async Task RenderPageAsync_ProducesPngOutput()
    {
        await using var doc = await LoadTestDocumentAsync();
        using var renderer = new UnchainedPdfRenderer();
        var page = doc.Pages[1];

        var result = await renderer.RenderPageAsync(page, new RenderOptions { Dpi = 96 }, TestContext.Current.CancellationToken);

        result.Length.ShouldBeGreaterThan(8);
        result[0].ShouldBe((byte)0x89);
        result[1].ShouldBe((byte)'P');
        result[2].ShouldBe((byte)'N');
        result[3].ShouldBe((byte)'G');
    }

    [Fact]
    public void Dispose_CanBeCalledMultipleTimes()
    {
        var renderer = new UnchainedPdfRenderer();
        renderer.Dispose();
        renderer.Dispose();
    }

    [Fact]
    public async Task RenderPageAsync_WithCancellationToken_CanBeCancelled()
    {
        await using var doc = await LoadTestDocumentAsync();
        using var renderer = new UnchainedPdfRenderer();
        using var cts = new CancellationTokenSource();
        var page = doc.Pages[1];

        await cts.CancelAsync();

        await Should.ThrowAsync<TaskCanceledException>(async () => await renderer.RenderPageAsync(page, new RenderOptions { Dpi = 96 }, cts.Token));
    }

    [Fact]
    public async Task RenderPageAsync_MultiplePages_RendersCorrectly()
    {
        await using var doc = await LoadTestDocumentAsync();
        using var renderer = new UnchainedPdfRenderer();

        for (var i = 1; i <= doc.PageCount; i++)
        {
            var page = doc.Pages[i];
            var result = await renderer.RenderPageAsync(page, new RenderOptions { Dpi = 96 }, TestContext.Current.CancellationToken);
            result.ShouldNotBeNull();
            result.ShouldNotBeEmpty();
        }
    }

    [Fact]
    public async Task RenderPageAsync_WithLowDpi_ProducesValidImage()
    {
        await using var doc = await LoadTestDocumentAsync();
        using var renderer = new UnchainedPdfRenderer();
        var page = doc.Pages[1];

        var result = await renderer.RenderPageAsync(page, new RenderOptions { Dpi = 36 }, TestContext.Current.CancellationToken);

        result.ShouldNotBeNull();
        result.ShouldNotBeEmpty();
    }

    [Fact]
    public async Task RenderPageAsync_WithHighDpi_ProducesValidImage()
    {
        await using var doc = await LoadTestDocumentAsync();
        using var renderer = new UnchainedPdfRenderer();
        var page = doc.Pages[1];

        var result = await renderer.RenderPageAsync(page, new RenderOptions { Dpi = 300 }, TestContext.Current.CancellationToken);

        result.ShouldNotBeNull();
        result.ShouldNotBeEmpty();
    }

    [Fact]
    public async Task RenderDocumentAsync_GivesOneImagePerPage()
    {
        await using var doc = await Processor.LoadAsync(new MemoryStream(PdfFixtures.MultiPage(3)), TestContext.Current.CancellationToken);
        using var renderer = new UnchainedPdfRenderer();

        var pages = await renderer.RenderDocumentAsync(doc, new RenderOptions { Dpi = 72 }, TestContext.Current.CancellationToken);

        pages.Count.ShouldBe(3);
        for (var i = 0; i < 3; i++)
            pages[i].ShouldBe(await renderer.RenderPageAsync(doc.Pages[i + 1], new RenderOptions { Dpi = 72 }, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Format_AndJpegQuality_AreUsed()
    {
        await using var doc = await Processor.LoadAsync(new MemoryStream(PdfFixtures.WithTextContent()), TestContext.Current.CancellationToken);
        using var renderer = new UnchainedPdfRenderer();

        var bmp = await renderer.RenderPageAsync(doc.Pages[1], new RenderOptions(72, OutputFormat.Bmp), TestContext.Current.CancellationToken);
        var good = await renderer.RenderPageAsync(doc.Pages[1], new RenderOptions(72, OutputFormat.Jpeg, 95), TestContext.Current.CancellationToken);
        var bad = await renderer.RenderPageAsync(doc.Pages[1], new RenderOptions(72, OutputFormat.Jpeg, 10), TestContext.Current.CancellationToken);

        bmp.AsSpan(0, 2).SequenceEqual("BM"u8).ShouldBeTrue();
        good.AsSpan(0, 2).SequenceEqual((ReadOnlySpan<byte>)[0xFF, 0xD8]).ShouldBeTrue();
        bad.Length.ShouldBeLessThan(good.Length);
    }

    [Fact]
    public async Task EncryptedDocument_LooksLikeTheOriginal()
    {
        await using var doc = await Processor.LoadAsync(new MemoryStream(PdfFixtures.WithTextContent()), TestContext.Current.CancellationToken);
        using var output = new MemoryStream();
        await Processor.SaveAsync(doc, output, new SaveOptions(Encryption: new EncryptionOptions("user", "owner")), TestContext.Current.CancellationToken);
        await using var encrypted = await Processor.LoadAsync(new MemoryStream(output.ToArray()), "user", TestContext.Current.CancellationToken);
        using var renderer = new UnchainedPdfRenderer();

        (await renderer.RenderPageAsync(encrypted.Pages[1], new RenderOptions(72), TestContext.Current.CancellationToken))
            .ShouldBe(await renderer.RenderPageAsync(doc.Pages[1], new RenderOptions(72), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task RenderPageAsync_WithVeryLowDpi_ProducesValidImage()
    {
        await using var doc = await LoadTestDocumentAsync();
        using var renderer = new UnchainedPdfRenderer();
        var page = doc.Pages[1];

        var result = await renderer.RenderPageAsync(page, new RenderOptions { Dpi = 1 }, TestContext.Current.CancellationToken);

        result.ShouldNotBeNull();
        result.ShouldNotBeEmpty();
        result[0].ShouldBe((byte)0x89);
        result[1].ShouldBe((byte)'P');
    }

    [Fact]
    public async Task RenderPageAsync_WithVeryHighDpi_ProducesValidImage()
    {
        await using var doc = await LoadTestDocumentAsync();
        using var renderer = new UnchainedPdfRenderer();
        var page = doc.Pages[1];

        var result = await renderer.RenderPageAsync(page, new RenderOptions { Dpi = 600 }, TestContext.Current.CancellationToken);

        result.ShouldNotBeNull();
        result.ShouldNotBeEmpty();
        result[0].ShouldBe((byte)0x89);
    }

    [Fact]
    public async Task RenderPageAsync_MultipleConcurrentRenders_WorksCorrectly()
    {
        await using var doc = await LoadTestDocumentAsync();
        using var renderer = new UnchainedPdfRenderer();
        var page = doc.Pages[1];

        var tasks = Enumerable.Range(0, 5)
            .Select(_ => renderer.RenderPageAsync(page, new RenderOptions { Dpi = 96 }, TestContext.Current.CancellationToken))
            .ToArray();

        var results = await Task.WhenAll(tasks);

        results.ShouldAllBe(static r => r.Length > 0);
    }

    [Fact]
    public async Task RenderPageAsync_SamePageMultipleTimes_ProducesSameOutput()
    {
        await using var doc = await LoadTestDocumentAsync();
        using var renderer = new UnchainedPdfRenderer();
        var page = doc.Pages[1];

        var result1 = await renderer.RenderPageAsync(page, new RenderOptions { Dpi = 96 }, TestContext.Current.CancellationToken);
        var result2 = await renderer.RenderPageAsync(page, new RenderOptions { Dpi = 96 }, TestContext.Current.CancellationToken);

        result1.Length.ShouldBe(result2.Length);
    }

    [Fact]
    public async Task RenderPageAsync_DifferentDpiValues_ProduceDifferentSizes()
    {
        await using var doc = await LoadTestDocumentAsync();
        using var renderer = new UnchainedPdfRenderer();
        var page = doc.Pages[1];

        var result96 = await renderer.RenderPageAsync(page, new RenderOptions { Dpi = 96 }, TestContext.Current.CancellationToken);
        var result192 = await renderer.RenderPageAsync(page, new RenderOptions { Dpi = 192 }, TestContext.Current.CancellationToken);
        var result288 = await renderer.RenderPageAsync(page, new RenderOptions { Dpi = 288 }, TestContext.Current.CancellationToken);

        result192.Length.ShouldBeGreaterThan(result96.Length);
        result288.Length.ShouldBeGreaterThan(result192.Length);
    }

    [Fact]
    public async Task RenderPageAsync_ProducesValidPngStructure()
    {
        await using var doc = await LoadTestDocumentAsync();
        using var renderer = new UnchainedPdfRenderer();
        var page = doc.Pages[1];

        var result = await renderer.RenderPageAsync(page, new RenderOptions { Dpi = 96 }, TestContext.Current.CancellationToken);

        result.Length.ShouldBeGreaterThan(8);
        result[0].ShouldBe((byte)0x89);
        result[1].ShouldBe((byte)'P');
        result[2].ShouldBe((byte)'N');
        result[3].ShouldBe((byte)'G');
        result[4].ShouldBe((byte)0x0D);
        result[5].ShouldBe((byte)0x0A);
        result[6].ShouldBe((byte)0x1A);
        result[7].ShouldBe((byte)0x0A);
    }

    [Fact]
    public void Dispose_MultipleInstancesCanBeDisposed()
    {
        var renderer1 = new UnchainedPdfRenderer();
        var renderer2 = new UnchainedPdfRenderer();

        renderer1.Dispose();
        renderer2.Dispose();
    }

    [Fact]
    public async Task RenderPageAsync_AfterDispose_Throws()
    {
        await using var doc = await LoadTestDocumentAsync();
        var renderer = new UnchainedPdfRenderer();
        renderer.Dispose();

        await Should.ThrowAsync<ObjectDisposedException>(() => renderer.RenderPageAsync(doc.Pages[1], new RenderOptions { Dpi = 96 }, TestContext.Current.CancellationToken));
    }

    [Theory, InlineData(true), InlineData(false)]
    public async Task RenderPageAsync_DrawsAnnotations_UnlessSwitchedOff(bool isDrawn)
    {
        var pdf = RawPdfBuilder.Build(
            [
                "<< /Type /Catalog /Pages 2 0 R >>", "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
                "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 50 50] /Resources << >> /Annots [4 0 R] >>",
                "<< /Type /Annot /Subtype /Stamp /F 4 /Rect [10 10 40 40] /AP << /N 5 0 R >> >>",
                "<< /Type /XObject /Subtype /Form /BBox [0 0 30 30] /Length 14 >>\nstream\n0 0 30 30 re f\nendstream"
            ]
        );
        await using var doc = await Processor.LoadAsync(new MemoryStream(pdf), TestContext.Current.CancellationToken);
        using var renderer = new UnchainedPdfRenderer();

        var drawn = await renderer.RenderPageAsync(doc.Pages[1], new RenderOptions(72) { DrawAnnotations = isDrawn }, TestContext.Current.CancellationToken);
        var blank = await renderer.RenderPageAsync(doc.Pages[1], new RenderOptions(72) { DrawAnnotations = false }, TestContext.Current.CancellationToken);

        drawn.SequenceEqual(blank).ShouldBe(!isDrawn);
    }
}
