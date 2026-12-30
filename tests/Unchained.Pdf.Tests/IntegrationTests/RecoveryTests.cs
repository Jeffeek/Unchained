using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using Shouldly;
using Unchained.Pdf.Core;
using Unchained.Pdf.Document;
using Unchained.Pdf.Models;
using Unchained.Pdf.Tests.Shared;
using Xunit;

namespace Unchained.Pdf.Tests.IntegrationTests;

/// <summary>Damaged files that <c>LoadAsync</c> opens by itself (ISO 32000-1 §7.3.8.2, §7.3.10, §7.5).</summary>
public sealed class RecoveryTests : PdfTestBase
{
    private const string Catalog = "<< /Type /Catalog /Pages 2 0 R >>";
    private const string Pages = "<< /Type /Pages /Kids [3 0 R] /Count 1 >>";
    private const string Page = "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Contents 4 0 R /Resources << /Font << /F1 5 0 R >> >> >>";
    private const string Font = "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>";
    private const string Hello = "BT /F1 12 Tf 10 100 Td (Hello) Tj ET";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Stream(string data, string? length = null) => $"<< /Length {length ?? data.Length.ToString()} >>\nstream\n{data}\nendstream";

    private static string Intact(string pages = Pages, string page = Page, string? content = null) =>
        Text(RawPdfBuilder.Build([Catalog, pages, page, content ?? Stream(Hello), Font]));

    private static string Text(byte[] pdf) => Encoding.Latin1.GetString(pdf);

    private static byte[] Bytes(string pdf) => Encoding.Latin1.GetBytes(pdf);

    // Loads, reads the text of every page, then checks that a saved copy has the same text and is intact.
    private static async Task<string> ReadAsync(byte[] pdf, bool isDamaged, string? password = null)
    {
        await using var doc = password is null
            ? await Processor.LoadAsync(new MemoryStream(pdf), Ct)
            : await Processor.LoadAsync(new MemoryStream(pdf), password, Ct);
        var text = string.Join("|", Enumerable.Range(1, doc.PageCount).Select(p => doc.Pages[p].ExtractText()));
        doc.WasRepaired.ShouldBe(isDamaged);

        using var saved = new MemoryStream();
        await Processor.SaveAsync(doc, saved, cancellationToken: Ct);
        await using var copy = await Processor.LoadAsync(new MemoryStream(saved.ToArray()), Ct);
        copy.WasRepaired.ShouldBeFalse();
        string.Join("|", Enumerable.Range(1, copy.PageCount).Select(p => copy.Pages[p].ExtractText())).ShouldBe(text);
        return text;
    }

    [Fact]
    public async Task IntactFile_IsNotRepaired() => (await ReadAsync(Bytes(Intact()), false)).ShouldBe("Hello");

    public static TheoryData<string, string> DamagedFiles
    {
        get
        {
            var pdf = Intact();
            var shifted = pdf;
            for (var i = 1; i <= 5; i++)
            {
                var at = pdf.IndexOf($"{i} 0 obj", StringComparison.Ordinal);
                shifted = shifted.Replace($"{at:D10} 00000 n", $"{at + 3:D10} 00000 n");
            }

            var fontAt = $"{pdf.IndexOf("5 0 obj", StringComparison.Ordinal):D10}";
            var contentAt = $"{pdf.IndexOf("4 0 obj", StringComparison.Ordinal):D10}";
            return new TheoryData<string, string>
            {
                { "bytes before the header", "JUNK LINE\r\nJUNK LINE\r\n" + pdf },
                { "offsets too large", shifted },
                { "two offsets swapped", pdf.Replace(fontAt, "swap").Replace(contentAt, fontAt).Replace("swap", contentAt) },
                { "startxref points nowhere", pdf.Replace("startxref\n", "startxref\n9") },
                { "cut before the table", pdf[..pdf.IndexOf("xref\n0", StringComparison.Ordinal)] },
                { "trailer without /Root", pdf.Replace("/Root 1 0 R", "           ") },
                { "/Length too small", Intact(content: Stream(Hello, "5")) },
                { "/Length beyond the end", Intact(content: Stream(Hello, "5000")) },
                { "/Length of itself", Intact(content: Stream(Hello, "4 0 R")).Replace("trailer", "%\ntrailer").Replace("startxref\n", "startxref\n9") }
            };
        }
    }

    [Theory,MemberData(nameof(DamagedFiles), DisableDiscoveryEnumeration = true)]
    public async Task DamagedFile_OpensAndIsReported(string damage, string pdf) =>
        (await ReadAsync(Bytes(pdf), true)).ShouldBe("Hello", damage);

    [Fact]
    public async Task ManyBytesAfterTheEnd_AreIgnored() =>
        (await ReadAsync(Bytes(Intact() + new string('\0', 3000)), false)).ShouldBe("Hello");

    [
        Theory,
        InlineData("<< /Type /Pages /Kids [3 0 R] /Count 7 >>", "Hello"),
        InlineData("<< /Type /Pages /Kids [3 0 R] /Count 0 >>", "Hello"),
        InlineData("<< /Type /Pages /Kids [99 0 R 3 0 R null 2 0 R] /Count 1 >>", "Hello"),
        InlineData("<< /Type /Pages /Kids [3 0 R 3 0 R] /Count 2 >>", "Hello|Hello")
    ]
    public async Task PageTree_CountsTheReachablePages(string pages, string expected) =>
        (await ReadAsync(Bytes(Intact(pages)), false)).ShouldBe(expected);

    [Fact]
    public async Task PageWithoutType_IsAPageAndSavedAsOne()
    {
        var pdf = Bytes(Intact(page: Page.Replace("/Type /Page ", "")));
        (await ReadAsync(pdf, false)).ShouldBe("Hello");
        using var core = PdfDocumentCore.Load(pdf);
        core.CollectObjects().Count(static o => (o.Value as PdfDictionary).IsPage()).ShouldBe(1);
    }

    [Fact]
    public async Task ReferenceToAFreeOrUndefinedObject_IsNull()
    {
        var pdf = Intact(page: Page.Replace("/Contents", "/Annots 777 0 R /Metadata 0 0 R /Contents"));
        (await ReadAsync(Bytes(pdf), false)).ShouldBe("Hello");
        await using var doc = await Processor.LoadAsync(new MemoryStream(Bytes(pdf)), Ct);
        doc.Pages[1].GetAnnotations().ShouldBeEmpty();
    }

    [Fact]
    public async Task WrongFlateChecksum_KeepsTheData()
    {
        using var ms = new MemoryStream();
        await using (var z = new ZLibStream(ms, CompressionLevel.Optimal, true))
            z.Write(Bytes(Hello));
        var data = ms.ToArray();
        data[^1] ^= 0xFF;
        var pdf = RawPdfBuilder.BuildWithStream([Catalog, Pages, Page, "", Font], 4, "<< /Filter /FlateDecode >>", data);
        (await ReadAsync(pdf, false)).ShouldBe("Hello");
    }

    [Fact]
    public async Task HybridFile_FindsObjectsOfTheCrossReferenceStream()
    {
        // The font exists only in an object stream: free in the first table, listed by the /XRefStm of the update.
        var pdf = Text(RawPdfBuilder.Build([Catalog, Pages, Page, Stream(Hello)]))
            .Replace("xref\n0 5\n", "xref\n0 6\n")
            .Replace("trailer\n", "0000000000 00001 f \ntrailer\n") + "\n";
        var objects = pdf.Length;
        const string head = "5 0 ";
        pdf += $"6 0 obj\n<< /Type /ObjStm /N 1 /First {head.Length} /Length {head.Length + Font.Length} >>\nstream\n{head}{Font}\nendstream\nendobj\n";
        var stream = pdf.Length;
        var rows = $"0200060001{objects:X4}0001{stream:X4}00";
        pdf += $"7 0 obj\n<< /Type /XRef /Size 8 /W [1 2 1] /Index [5 3] /Filter /ASCIIHexDecode /Length {rows.Length} >>\nstream\n{rows}\nendstream\nendobj\n";
        var previous = pdf.Split("startxref\n")[1].Split('\n')[0];
        var table = pdf.Length;
        pdf += $"xref\n0 0\ntrailer\n<< /Size 8 /Root 1 0 R /Prev {previous} /XRefStm {stream} >>\nstartxref\n{table}\n%%EOF";

        (await ReadAsync(Bytes(pdf), false)).ShouldBe("Hello");
        using var core = PdfDocumentCore.Load(Bytes(pdf));
        core.ResolveIndirect(5).Value.ShouldBeOfType<PdfDictionary>()["BaseFont"].ShouldBe(PdfName.Get("Helvetica"));
    }

    [Fact]
    public async Task CompressedObjects_AreFoundWithoutTheCrossReferenceStream()
    {
        var pdf = Text(PdfFixtures.WithCompressedXref(3));
        var cut = pdf[..pdf.LastIndexOf("startxref", StringComparison.Ordinal)];
        await using var doc = await Processor.LoadAsync(new MemoryStream(Bytes(cut)), Ct);
        doc.PageCount.ShouldBe(3);
        doc.WasRepaired.ShouldBeTrue();
    }

    [Fact]
    public async Task EncryptedFile_IsRecoveredWithItsPassword()
    {
        await using var doc = await Processor.LoadAsync(new MemoryStream(Bytes(Intact())), Ct);
        using var saved = new MemoryStream();
        await Processor.SaveAsync(doc, saved, new SaveOptions { Encryption = new EncryptionOptions("secret", "owner") }, Ct);
        var damaged = Bytes(Text(saved.ToArray()).Replace("startxref\n", "startxref\n9"));

        (await ReadAsync(damaged, true, "secret")).ShouldBe("Hello");
        await Should.ThrowAsync<PdfEncryptedException>(() => Processor.LoadAsync(new MemoryStream(damaged), Ct));
    }

    [
        Theory,
        InlineData(""),
        InlineData("This is not a PDF file at all."),
        InlineData("%PDF-1.7\n1 0 obj\n<< /Type /Other >>\nendobj\n")
    ]
    public async Task NotAPdf_IsAClearError(string file) =>
        await Should.ThrowAsync<PdfException>(() => Processor.LoadAsync(new MemoryStream(Bytes(file)), Ct));

    // §7.3.10: the generation is part of the name, so object 4 1 does not exist here.
    [Fact]
    public async Task ReferenceWithAWrongGeneration_IsNull()
    {
        var pdf = Intact(page: Page.Replace("/Contents 4 0 R", "/Contents 4 1 R"));
        (await ReadAsync(Bytes(pdf), false)).ShouldBeEmpty();
        // The table of a damaged file proves nothing, so there the reference still counts.
        (await ReadAsync(Bytes("JUNK\n" + pdf), true)).ShouldBe("Hello");
        // A file that names its own root wrongly is damaged.
        (await ReadAsync(Bytes(Intact().Replace("/Root 1 0 R", "/Root 1 1 R")), true)).ShouldBe("Hello");
    }

    [Fact]
    public async Task DamagedFile_CannotBeUpdatedInPlace()
    {
        await using var doc = await Processor.LoadAsync(new MemoryStream(Bytes("JUNK\n" + Intact())), Ct);
        using var saved = new MemoryStream();
        await Should.ThrowAsync<PdfException>(() => Processor.SaveAsync(doc, saved, new SaveOptions { Incremental = true }, Ct));
    }

    [
        Theory,
        InlineData("1 0 obj ("),
        InlineData("1 0 obj <<>> stream\n"),
        InlineData("1 0 obj ["),
        InlineData("trailer << ")
    ]
    public void ManyBrokenObjects_FailQuickly(string piece)
    {
        var clock = Stopwatch.StartNew();
        Should.Throw<PdfException>(() => PdfDocumentCore.Load(Bytes(string.Concat(Enumerable.Repeat(piece, 200_000)))));
        clock.Elapsed.ShouldBeLessThan(TimeSpan.FromSeconds(20));
    }
}
