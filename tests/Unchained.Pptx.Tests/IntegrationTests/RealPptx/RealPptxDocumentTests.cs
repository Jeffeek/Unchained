using Shouldly;
using Unchained.Pptx.Shapes;
using Unchained.Pptx.Tests.Helpers;
using Xunit;

namespace Unchained.Pptx.Tests.IntegrationTests.RealPptx;

/// <summary>
///     Integration tests that run against real .pptx files placed in TestFiles/.
///     All tests skip gracefully when the file is absent.
/// </summary>
public sealed class RealPptxDocumentTests : PptxTestBase
{
    private static string TestFilesDir =>
        Path.Combine(AppContext.BaseDirectory, "TestFiles");

    private static string FilePath(string name) =>
        Path.Combine(TestFilesDir, name);

    [Fact]
    public async Task Simple_LoadsWithoutException()
    {
        var path = FilePath("simple.pptx");
        Assert.SkipUnless(File.Exists(path), "sample missing: simple.pptx");

        await using var stream = File.OpenRead(FilePath("simple.pptx"));
        var doc = await Processor.LoadAsync(stream);
        doc.ShouldNotBeNull();
        doc.Slides.Count.ShouldBeGreaterThan(0);
    }

    [Fact]
    public async Task Simple_RoundTrip_PreservesSlideCount()
    {
        var path = FilePath("simple.pptx");
        Assert.SkipUnless(File.Exists(path), "sample missing: simple.pptx");

        await using var stream = File.OpenRead(FilePath("simple.pptx"));
        var doc = await Processor.LoadAsync(stream);
        var count = doc.Slides.Count;

        var reloaded = await PptxFixtures.RoundTripAsync(doc);
        reloaded.Slides.Count.ShouldBe(count);
    }

    [Fact]
    public async Task Multipage_HasExpectedSlideCount()
    {
        var path = FilePath("multipage.pptx");
        Assert.SkipUnless(File.Exists(path), "sample missing: multipage.pptx");

        await using var stream = File.OpenRead(FilePath("multipage.pptx"));
        var doc = await Processor.LoadAsync(stream);
        doc.Slides.Count.ShouldBeGreaterThanOrEqualTo(5);
    }

    [Fact]
    public async Task WithTables_ContainsTableShape()
    {
        var path = FilePath("with-tables.pptx");
        Assert.SkipUnless(File.Exists(path), "sample missing: with-tables.pptx");

        await using var stream = File.OpenRead(FilePath("with-tables.pptx"));
        var doc = await Processor.LoadAsync(stream);

        var hasTable = doc.Slides
            .Any(static s => s.Shapes.OfType<TableShape>().Any());
        hasTable.ShouldBeTrue();
    }

    [Fact]
    public async Task WithImages_ContainsPictureShape()
    {
        var path = FilePath("with-images.pptx");
        Assert.SkipUnless(File.Exists(path), "sample missing: with-images.pptx");

        await using var stream = File.OpenRead(FilePath("with-images.pptx"));
        var doc = await Processor.LoadAsync(stream);

        var hasPicture = doc.Slides
            .Any(static s => s.Shapes.OfType<PictureShape>().Any());
        hasPicture.ShouldBeTrue();
    }

    [Fact]
    public async Task AnyPptx_GetAllText_DoesNotThrow()
    {
        var path = FilePath("simple.pptx");
        Assert.SkipUnless(File.Exists(path), "sample missing: simple.pptx");

        await using var stream = File.OpenRead(FilePath("simple.pptx"));
        var doc = await Processor.LoadAsync(stream);

        foreach (var text in doc.Slides.Select(static slide => slide.GetAllText())) text.ShouldNotBeNull();
    }
}
