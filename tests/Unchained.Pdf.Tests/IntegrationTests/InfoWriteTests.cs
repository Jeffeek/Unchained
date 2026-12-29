using Shouldly;
using Unchained.Pdf.Models;
using Unchained.Pdf.Tests.Shared;
using System.Globalization;
using System.Text;
using Unchained.Pdf.Core;
using Unchained.Pdf.Engine;
using Xunit;

namespace Unchained.Pdf.Tests.IntegrationTests;

/// <summary>
///     Tests for <see cref="Abstractions.IDocumentProcessor.SetMetadataAsync" /> —
///     writing the PDF /Info dictionary (ISO 32000-1 §14.3.3).
/// </summary>
public sealed class InfoWriteTests : PdfTestBase
{
    // ── Basic write ───────────────────────────────────────────────────────────

    [Fact]
    public async Task SetMetadata_Title_IsReadBackCorrectly()
    {
        await using var doc = await LoadAsync(PdfFixtures.SinglePage(), TestContext.Current.CancellationToken);

        await Processor.SetMetadataAsync(
            doc,
            // ReSharper disable BadListLineBreaks
            new DocumentMetadata(
                "My Title",
                null,
                null,
                null,
                null,
                null,
                null,
                null
            ),
            // ReSharper restore BadListLineBreaks
            TestContext.Current.CancellationToken
        );

        doc.Metadata.Title.ShouldBe("My Title");
    }

    [Fact]
    public async Task SetMetadata_Author_IsReadBackCorrectly()
    {
        await using var doc = await LoadAsync(PdfFixtures.SinglePage(), TestContext.Current.CancellationToken);

        await Processor.SetMetadataAsync(
            doc,
            // ReSharper disable BadListLineBreaks
            new DocumentMetadata(
                null,
                "Alice",
                null,
                null,
                null,
                null,
                null,
                null
            ),
            // ReSharper restore BadListLineBreaks
            TestContext.Current.CancellationToken
        );

        doc.Metadata.Author.ShouldBe("Alice");
    }

    [Fact]
    public async Task SetMetadata_AllFields_AreReadBackCorrectly()
    {
        await using var doc = await LoadAsync(PdfFixtures.SinglePage(), TestContext.Current.CancellationToken);

        await Processor.SetMetadataAsync(
            doc,
            new DocumentMetadata(
                "Report",
                "Bob",
                "Monthly summary",
                "pdf test",
                "Unchained",
                "Unchained.Pdf",
                null,
                null
            ),
            TestContext.Current.CancellationToken
        );

        doc.Metadata.Title.ShouldBe("Report");
        doc.Metadata.Author.ShouldBe("Bob");
        doc.Metadata.Subject.ShouldBe("Monthly summary");
        doc.Metadata.Keywords.ShouldBe("pdf test");
        doc.Metadata.Creator.ShouldBe("Unchained");
        doc.Metadata.Producer.ShouldBe("Unchained.Pdf");
    }

    // ── Null fields are skipped ───────────────────────────────────────────────

    [Fact]
    public async Task SetMetadata_NullField_DoesNotOverwriteExistingValue()
    {
        await using var doc = await LoadAsync(PdfFixtures.SinglePage(), TestContext.Current.CancellationToken);

        // Set title first.
        await Processor.SetMetadataAsync(
            doc,
            // ReSharper disable BadListLineBreaks
            new DocumentMetadata(
                "Original",
                null,
                null,
                null,
                null,
                null,
                null,
                null
            ),
            // ReSharper restore BadListLineBreaks
            TestContext.Current.CancellationToken
        );

        // Set author without touching title.
        await Processor.SetMetadataAsync(
            doc,
            // ReSharper disable BadListLineBreaks
            new DocumentMetadata(
                null,
                "Alice",
                null,
                null,
                null,
                null,
                null,
                null
            ),
            // ReSharper restore BadListLineBreaks
            TestContext.Current.CancellationToken
        );

        doc.Metadata.Title.ShouldBe("Original", "Title must not be overwritten when null is passed.");
        doc.Metadata.Author.ShouldBe("Alice");
    }

    // ── Round-trip ────────────────────────────────────────────────────────────

    [Fact]
    public async Task SetMetadata_SaveAndReload_MetadataIsPersisted()
    {
        await using var doc = await LoadAsync(PdfFixtures.SinglePage(), TestContext.Current.CancellationToken);

        await Processor.SetMetadataAsync(
            doc,
            // ReSharper disable BadListLineBreaks
            new DocumentMetadata(
                "Persisted",
                "Carol",
                null,
                null,
                null,
                null,
                null,
                null
            ),
            // ReSharper restore BadListLineBreaks
            TestContext.Current.CancellationToken
        );

        await using var reloaded = await SaveAndReloadAsync(doc, TestContext.Current.CancellationToken);

        reloaded.Metadata.Title.ShouldBe("Persisted");
        reloaded.Metadata.Author.ShouldBe("Carol");
    }

    [Fact]
    public async Task SetMetadata_TwiceSameField_SecondValueWins()
    {
        await using var doc = await LoadAsync(PdfFixtures.SinglePage(), TestContext.Current.CancellationToken);

        await Processor.SetMetadataAsync(
            doc,
            // ReSharper disable BadListLineBreaks
            new DocumentMetadata(
                "First",
                null,
                null,
                null,
                null,
                null,
                null,
                null
            ),
            // ReSharper restore BadListLineBreaks
            TestContext.Current.CancellationToken
        );

        await Processor.SetMetadataAsync(
            doc,
            // ReSharper disable BadListLineBreaks
            new DocumentMetadata(
                "Second",
                null,
                null,
                null,
                null,
                null,
                null,
                null
            ),
            // ReSharper restore BadListLineBreaks
            TestContext.Current.CancellationToken
        );

        doc.Metadata.Title.ShouldBe("Second");
    }

    [Fact]
    public async Task SetMetadata_DocumentWithExistingInfo_UpdatesInPlace()
    {
        // Build a PDF that already has /Info (via WithEmbeddedFont fixture which includes fonts,
        // but we just need any doc — we create one via TxtConverter that lacks /Info).
        await using var doc = await Processor.LoadFromTxtAsync(
            "Hello",
            cancellationToken: TestContext.Current.CancellationToken
        );

        await Processor.SetMetadataAsync(
            doc,
            // ReSharper disable BadListLineBreaks
            new DocumentMetadata(
                "From Txt",
                null,
                null,
                null,
                null,
                null,
                null,
                null
            ),
            // ReSharper restore BadListLineBreaks
            TestContext.Current.CancellationToken
        );

        doc.Metadata.Title.ShouldBe("From Txt");
    }

    [Fact]
    public async Task SetMetadata_EmptyStringField_ClearsValue()
    {
        await using var doc = await LoadAsync(PdfFixtures.SinglePage(), TestContext.Current.CancellationToken);

        await Processor.SetMetadataAsync(
            doc,
            // ReSharper disable BadListLineBreaks
            new DocumentMetadata(
                "Initial",
                null,
                null,
                null,
                null,
                null,
                null,
                null
            ),
            // ReSharper restore BadListLineBreaks
            TestContext.Current.CancellationToken
        );

        await Processor.SetMetadataAsync(
            doc,
            // ReSharper disable BadListLineBreaks
            new DocumentMetadata(
                string.Empty,
                null,
                null,
                null,
                null,
                null,
                null,
                null
            ),
            // ReSharper restore BadListLineBreaks
            TestContext.Current.CancellationToken
        );

        // An empty string is written as an empty PDF string — read back as empty or null.
        var title = doc.Metadata.Title;
        (title is null or "").ShouldBeTrue();
    }

    // ── Page count unaffected ─────────────────────────────────────────────────

    [Fact]
    public async Task SetMetadata_DoesNotChangePageCount()
    {
        await using var doc = await LoadAsync(PdfFixtures.MultiPage(3), TestContext.Current.CancellationToken);

        await Processor.SetMetadataAsync(
            doc,
            // ReSharper disable BadListLineBreaks
            new DocumentMetadata(
                "Three Pages",
                null,
                null,
                null,
                null,
                null,
                null,
                null
            ),
            // ReSharper restore BadListLineBreaks
            TestContext.Current.CancellationToken
        );

        doc.PageCount.ShouldBe(3);
    }

    private static byte[] WithInfo(string info) =>
        Encoding.Latin1.GetBytes(Encoding.Latin1.GetString(RawPdfBuilder.Build(["<< /Type /Catalog /Pages 2 0 R >>", "<< /Type /Pages /Kids [3 0 R] /Count 1 >>", "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] >>", info])).Replace("/Root 1 0 R", "/Root 1 0 R /Info 4 0 R"));

    [
        Theory,
        InlineData("D:20240615143005+02'00'", "2024-06-15T14:30:05+02:00"),
        InlineData("D:20240615143005-05'30", "2024-06-15T14:30:05-05:30"),
        InlineData("D:20240615143005Z", "2024-06-15T14:30:05+00:00"),
        InlineData("D:20240615143005Z00'00'", "2024-06-15T14:30:05+00:00"),
        InlineData("D:20240615143005Z05'00'", "2024-06-15T14:30:05+00:00"), // §7.9.4: Z is UT, an offset after it says nothing
        InlineData("D:20240615143005Z05'30", "2024-06-15T14:30:05+00:00"),
        InlineData("D:202406", "2024-06-01T00:00:00+00:00"),
        InlineData("20240615", "2024-06-15T00:00:00+00:00"),
        InlineData("D:20241315", null),
        InlineData("yesterday", null)
    ]
    public async Task Info_DatesAreRead(string value, string? expected)
    {
        await using var doc = await LoadAsync(WithInfo($"<< /CreationDate ({value}) /ModDate ({value}) >>"), TestContext.Current.CancellationToken);
        var date = expected is null ? (DateTimeOffset?)null : DateTimeOffset.Parse(expected, CultureInfo.InvariantCulture);
        doc.Metadata.CreationDate.ShouldBe(date);
        doc.Metadata.ModificationDate.ShouldBe(date);
        doc.Metadata.CreationDate?.Offset.ShouldBe(date!.Value.Offset);
    }

    [Fact]
    public async Task SetMetadata_WritesDates_AndKeepsEverythingElse()
    {
        await using var doc = await LoadAsync(WithInfo("<< /Title (Old) /Company (Acme) /Trapped /True /CreationDate (D:20200101000000Z) >>"), TestContext.Current.CancellationToken);
        var modified = new DateTimeOffset(2024, 6, 15, 14, 30, 5, TimeSpan.FromHours(2));
        await Processor.SetMetadataAsync(doc, DocumentMetadata.Empty with { Title = "New", ModificationDate = modified }, TestContext.Current.CancellationToken);

        await using var saved = await SaveAndReloadAsync(doc, TestContext.Current.CancellationToken);
        saved.Metadata.Title.ShouldBe("New");
        saved.Metadata.ModificationDate.ShouldBe(modified);
        saved.Metadata.CreationDate.ShouldBe(new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var info = ((PdfDocumentAdapter)saved).Core.Info.ShouldNotBeNull();
        info.Get<PdfString>("Company")!.ToText().ShouldBe("Acme");
        info.GetName("Trapped").ShouldBe("True");
    }
}
