using System.Text;
using System.Text.RegularExpressions;
using Shouldly;
using Unchained.Pdf.Core;
using Unchained.Pdf.Engine;
using Unchained.Pdf.Models;
using Unchained.Pdf.Tests.Shared;
using Xunit;

namespace Unchained.Pdf.Tests.IntegrationTests;

/// <summary>Saved files are structurally valid and keep every string byte (ISO 32000-1 §7.3.4, §7.5).</summary>
public sealed class LosslessSaveTests : PdfTestBase
{
    private const string Catalog = "<< /Type /Catalog /Pages 2 0 R >>";
    private const string Pages = "<< /Type /Pages /Kids [3 0 R] /Count 1 >>";
    private const string Page = "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] >>";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<byte[]> SaveAsync(byte[] source, SaveOptions? options = null, int times = 1)
    {
        for (var i = 0; i < times; i++)
        {
            await using var doc = await LoadAsync(source, Ct);
            using var ms = new MemoryStream();
            await Processor.SaveAsync(doc, ms, options, Ct);
            source = ms.ToArray();
        }

        return source;
    }

    private static async Task<PdfDictionary> ReadObject4Async(byte[] pdf)
    {
        await using var doc = await LoadAsync(pdf, Ct);
        return (await Processor.GetObjectByIdAsync(doc, 4, Ct)).ShouldBeOfType<PdfDictionary>();
    }

    [Fact]
    public async Task Save_XrefEntries_AreExactlyTwentyBytes()
    {
        var saved = Encoding.Latin1.GetString(await SaveAsync(RawPdfBuilder.Build([Catalog, Pages, Page])));

        var start = int.Parse(Regex.Match(saved, @"startxref\n(\d+)\n").Groups[1].Value);
        var table = saved[start..saved.IndexOf("trailer", start, StringComparison.Ordinal)];
        var header = Regex.Match(table, @"^xref\n0 (\d+)\n");
        var count = int.Parse(header.Groups[1].Value);

        (table.Length - header.Length).ShouldBe(count * 20);
        Regex.Matches(table[header.Length..], @"\d{10} \d{5} [nf]( \n|\r\n)").Count.ShouldBe(count);
    }

    [
        Theory,
        InlineData("<416461>", "Ada"),
        InlineData("<41 64\n6>", "Ad`"),
        InlineData(@"(a \(b\))", "a (b)"),
        InlineData(@"(a (b) c)", "a (b) c"),
        InlineData(@"(\q\53\0053)", "q+\u00053"),
        InlineData("(x\\\r\ny)", "xy"),
        InlineData("(x\r\ny\rz)", "x\ny\nz"),
        InlineData(@"(\n\r\t\b\f\\)", "\n\r\t\b\f\\")
    ]
    public async Task Strings_AreDecodedOnceAndSurviveFourSaves(string token, string expected)
    {
        var source = RawPdfBuilder.Build(["<< /Type /Catalog /Pages 2 0 R /PieceInfo 4 0 R >>", Pages, Page, $"<< /V {token} >>"]);

        var before = (await ReadObject4Async(source)).Get<PdfString>("V").ShouldNotBeNull();
        var once = (await ReadObject4Async(await SaveAsync(source))).Get<PdfString>("V").ShouldNotBeNull();
        var four = (await ReadObject4Async(await SaveAsync(source, times: 4))).Get<PdfString>("V").ShouldNotBeNull();

        Encoding.Latin1.GetString(before.Bytes.Span).ShouldBe(expected);
        Encoding.Latin1.GetString(once.Bytes.Span).ShouldBe(expected);
        Encoding.Latin1.GetString(four.Bytes.Span).ShouldBe(expected);
    }

    [Fact]
    public async Task Metadata_WithEscapesAndUnicode_SurvivesRepeatedSaves()
    {
        await using var doc = await LoadAsync(PdfFixtures.SinglePage(), Ct);
        await Processor.SetMetadataAsync(doc, new DocumentMetadata("Title (1) \\ x", "Žluťoučký €", null, null, null, null, null, null), Ct);
        using var ms = new MemoryStream();
        await Processor.SaveAsync(doc, ms, cancellationToken: Ct);

        await using var reloaded = await LoadAsync(await SaveAsync(ms.ToArray(), times: 3), Ct);
        reloaded.Metadata.Title.ShouldBe("Title (1) \\ x");
        reloaded.Metadata.Author.ShouldBe("Žluťoučký €");
    }

    [
        Theory,
        InlineData(PdfVersion.Pdf14, "%PDF-1.4"),
        InlineData(PdfVersion.Pdf15, "%PDF-1.5"),
        InlineData(PdfVersion.Pdf17, "%PDF-1.7")
    ]
    public async Task Save_WritesRequestedVersion(PdfVersion version, string header)
    {
        var source = RawPdfBuilder.Build(["<< /Type /Catalog /Version /1.6 /Pages 2 0 R >>", Pages, Page]);

        var saved = Encoding.Latin1.GetString(await SaveAsync(source, new SaveOptions(version)));

        saved.ShouldStartWith(header + "\n");
        saved.ShouldNotContain("/Version"); // §7.5.2: a later catalog version would override the header
    }

    [Fact]
    public async Task Save_WrongOrIndirectLength_IsReplacedByTheActualLength()
    {
        var source = RawPdfBuilder.Build(
        [
            Catalog, Pages,
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Contents 4 0 R >>",
            "<< /Length 5 0 R >>\nstream\n0 0 9 9 re f\nendstream",
            "999"
        ]);

        Encoding.Latin1.GetString(await SaveAsync(source)).ShouldContain("/Length 12\n");
    }

    [Fact]
    public async Task Save_NonZeroGeneration_HeaderReferenceAndXrefAgree()
    {
        var text = Encoding.Latin1.GetString(RawPdfBuilder.Build([Catalog, Pages, Page]))
            .Replace("[3 0 R]", "[3 2 R]")
            .Replace("\n3 0 obj", "\n3 2 obj");

        var saved = Encoding.Latin1.GetString(await SaveAsync(Encoding.Latin1.GetBytes(text)));

        saved.ShouldContain("[3 0 R]");
        saved.ShouldContain("\n3 0 obj");
    }

    [Fact]
    public async Task RotatePages_CatalogKeepsItsType()
    {
        await using var doc = await LoadAsync(PdfFixtures.MultiPage(2), Ct);
        await new PageOrganizer().RotatePagesAsync(doc, [1], 90, cancellationToken: Ct);
        using var ms = new MemoryStream();
        await Processor.SaveAsync(doc, ms, cancellationToken: Ct);

        Encoding.Latin1.GetString(ms.ToArray()).ShouldContain("/Type /Catalog");
    }

    [Fact]
    public async Task InsertPages_BringsInTheSourcePageContent()
    {
        await using var dest = await LoadAsync(PageWithText("DEST"), Ct);
        await using var source = await LoadAsync(PageWithText("SOURCE"), Ct);

        await new PageOrganizer().InsertPagesAsync(dest, 2, source, Ct);

        dest.PageCount.ShouldBe(2);
        dest.Pages[1].ExtractText().ShouldContain("DEST");
        dest.Pages[2].ExtractText().ShouldContain("SOURCE");
        return;

        static byte[] PageWithText(string text)
        {
            var content = $"BT /F1 12 Tf 20 100 Td ({text}) Tj ET";
            return RawPdfBuilder.Build(
            [
                Catalog, Pages,
                "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Contents 4 0 R /Resources << /Font << /F1 5 0 R >> >> >>",
                $"<< /Length {content.Length} >>\nstream\n{content}\nendstream",
                "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>"
            ]);
        }
    }

    [
        Theory,
        InlineData(0.00001, "0.00001"),
        InlineData(-0.5, "-0.5"),
        InlineData(595.276, "595.276")
    ]
    public void Real_IsNeverWrittenWithAnExponent(double value, string expected)
    {
        var buffer = new System.Buffers.ArrayBufferWriter<byte>();
        using var writer = new Writing.PdfWriter(buffer);
        writer.WriteValue(new PdfReal(value));
        Encoding.ASCII.GetString(buffer.WrittenSpan).ShouldBe(expected);
    }
}
