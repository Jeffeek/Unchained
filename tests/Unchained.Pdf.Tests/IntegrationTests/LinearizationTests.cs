using Shouldly;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using Unchained.Pdf.Models;
using Unchained.Pdf.Tests.Shared;
using Xunit;

namespace Unchained.Pdf.Tests.IntegrationTests;

/// <summary>
///     Tests for PDF linearization (ISO 32000-1 Annex F / web-optimized output).
///     Verifies structural constraints without requiring an external PDF tool.
/// </summary>
public sealed class LinearizationTests : PdfTestBase
{
    // ── Helpers ───────────────────────────────────────────────────────────────

    private static async Task<byte[]> LinearizeAsync(byte[] source, CancellationToken ct = default)
    {
        await using var doc = await LoadAsync(source, ct);
        using var ms = new MemoryStream();
        await Processor.SaveAsync(doc, ms, new SaveOptions(Linearize: true), ct);
        return ms.ToArray();
    }

    private static Task<byte[]> LinearizeDocAsync(int pageCount, CancellationToken ct = default) =>
        LinearizeAsync(PdfFixtures.MultiPage(pageCount), ct);

    // ── Round-trip ────────────────────────────────────────────────────────────

    [Fact]
    public async Task Linearize_SinglePage_RoundTripsSuccessfully()
    {
        var bytes = await LinearizeDocAsync(1, TestContext.Current.CancellationToken);

        await using var doc = await LoadAsync(bytes, TestContext.Current.CancellationToken);
        doc.PageCount.ShouldBe(1);
    }

    [Fact]
    public async Task Linearize_MultiPage_RoundTripsSuccessfully()
    {
        var bytes = await LinearizeDocAsync(5, TestContext.Current.CancellationToken);

        await using var doc = await LoadAsync(bytes, TestContext.Current.CancellationToken);
        doc.PageCount.ShouldBe(5);
    }

    [Fact]
    public async Task Linearize_TenPage_RoundTripsSuccessfully()
    {
        var bytes = await LinearizeDocAsync(10, TestContext.Current.CancellationToken);

        await using var doc = await LoadAsync(bytes, TestContext.Current.CancellationToken);
        doc.PageCount.ShouldBe(10);
    }

    // ── PDF header ────────────────────────────────────────────────────────────

    [Fact]
    public async Task Linearize_Output_StartsWithPdfHeader()
    {
        var bytes = await LinearizeDocAsync(1, TestContext.Current.CancellationToken);

        var header = Encoding.ASCII.GetString(bytes, 0, 8);
        header.ShouldStartWith("%PDF-", customMessage: "Linearized output must start with a valid PDF header.");
    }

    // ── Linearization parameter dictionary ───────────────────────────────────

    [Fact]
    public async Task Linearize_Output_ContainsLinearizedEntry()
    {
        var bytes = await LinearizeDocAsync(1, TestContext.Current.CancellationToken);
        var text = Encoding.Latin1.GetString(bytes);

        text.ShouldContain("/Linearized", customMessage: "Output must contain the /Linearized linearization parameter dictionary.");
    }

    [Fact]
    public async Task Linearize_LinearizationDict_IsInFirst1024Bytes()
    {
        var bytes = await LinearizeDocAsync(1, TestContext.Current.CancellationToken);

        // ISO 32000-1 Annex F §F.3.1: readers scan the first 1024 bytes for the linearization dict.
        var preamble = Encoding.Latin1.GetString(bytes, 0, Math.Min(1024, bytes.Length));
        preamble.ShouldContain("/Linearized", customMessage: "Linearization parameter dictionary must appear in the first 1024 bytes.");
    }

    [Fact]
    public async Task Linearize_LinearizationDict_ContainsFileLengthEntry()
    {
        var bytes = await LinearizeDocAsync(1, TestContext.Current.CancellationToken);
        var preamble = Encoding.Latin1.GetString(bytes, 0, Math.Min(1024, bytes.Length));

        preamble.ShouldContain("/L ", customMessage: "Linearization parameter dict must contain /L (file length).");
    }

    [Fact]
    public async Task Linearize_LinearizationDict_FileLengthMatchesActualFileSize()
    {
        var bytes = await LinearizeDocAsync(1, TestContext.Current.CancellationToken);
        var preamble = Encoding.Latin1.GetString(bytes, 0, Math.Min(1024, bytes.Length));

        // Extract /L value.
        var lIndex = preamble.IndexOf("/L ", StringComparison.Ordinal);
        lIndex.ShouldBeGreaterThanOrEqualTo(0, "/L entry must be present.");

        var afterL = preamble[(lIndex + 3)..].TrimStart();
        var end = afterL.IndexOfAny([' ', '\n', '\r', '>']);
        var lValueStr = end >= 0 ? afterL[..end] : afterL;
        long.TryParse(lValueStr, out var lValue).ShouldBeTrue($"Could not parse /L value from '{lValueStr}'.");

        lValue.ShouldBe(bytes.Length, "/L must equal the actual file length.");
    }

    [Fact]
    public async Task Linearize_LinearizationDict_ContainsPageCountEntry()
    {
        var bytes = await LinearizeDocAsync(3, TestContext.Current.CancellationToken);
        var preamble = Encoding.Latin1.GetString(bytes, 0, Math.Min(1024, bytes.Length));

        preamble.ShouldContain("/N ", customMessage: "Linearization parameter dict must contain /N (page count).");
    }

    [Fact]
    public async Task Linearize_LinearizationDict_ContainsHintStreamEntry()
    {
        var bytes = await LinearizeDocAsync(1, TestContext.Current.CancellationToken);
        var preamble = Encoding.Latin1.GetString(bytes, 0, Math.Min(1024, bytes.Length));

        preamble.ShouldContain("/H [", customMessage: "Linearization parameter dict must contain /H hint stream offset+length array.");
    }

    [Fact]
    public async Task Linearize_LinearizationDict_ContainsFirstPageObjectEntry()
    {
        var bytes = await LinearizeDocAsync(1, TestContext.Current.CancellationToken);
        var preamble = Encoding.Latin1.GetString(bytes, 0, Math.Min(1024, bytes.Length));

        preamble.ShouldContain("/O ", customMessage: "Linearization parameter dict must contain /O (first page object number).");
    }

    [Fact]
    public async Task Linearize_LinearizationDict_ContainsEndOfFirstPageEntry()
    {
        var bytes = await LinearizeDocAsync(1, TestContext.Current.CancellationToken);
        var preamble = Encoding.Latin1.GetString(bytes, 0, Math.Min(1024, bytes.Length));

        preamble.ShouldContain("/E ", customMessage: "Linearization parameter dict must contain /E (end of first-page section offset).");
    }

    [Fact]
    public async Task Linearize_LinearizationDict_ContainsMainXrefOffsetEntry()
    {
        var bytes = await LinearizeDocAsync(1, TestContext.Current.CancellationToken);
        var preamble = Encoding.Latin1.GetString(bytes, 0, Math.Min(1024, bytes.Length));

        preamble.ShouldContain("/T ", customMessage: "Linearization parameter dict must contain /T (main xref offset).");
    }

    // ── Hint stream ───────────────────────────────────────────────────────────

    [Fact]
    public async Task Linearize_Output_ContainsHintStream()
    {
        var bytes = await LinearizeDocAsync(1, TestContext.Current.CancellationToken);
        var text = Encoding.Latin1.GetString(bytes);

        // Hint stream has /Filter /FlateDecode per our implementation.
        text.ShouldContain("FlateDecode", customMessage: "Hint stream must be FlateDecode-compressed.");
    }

    // ── xref structure ────────────────────────────────────────────────────────

    [Fact]
    public async Task Linearize_Output_ContainsTwoXrefSections()
    {
        var bytes = await LinearizeDocAsync(2, TestContext.Current.CancellationToken);
        var text = Encoding.Latin1.GetString(bytes);

        var count = CountOccurrences(text, "xref\n");
        count.ShouldBeGreaterThanOrEqualTo(2, "A linearized PDF must have at least two xref sections.");
    }

    [Fact]
    public async Task Linearize_Output_ContainsTwoEofMarkers()
    {
        var bytes = await LinearizeDocAsync(2, TestContext.Current.CancellationToken);
        var text = Encoding.Latin1.GetString(bytes);

        var count = CountOccurrences(text, "%%EOF");
        count.ShouldBeGreaterThanOrEqualTo(2, "A linearized PDF must have %%EOF after the first-page section and at the end.");
    }

    [Fact]
    public async Task Linearize_Output_EndsWithEofMarker()
    {
        var bytes = await LinearizeDocAsync(1, TestContext.Current.CancellationToken);
        var text = Encoding.Latin1.GetString(bytes).TrimEnd();

        text.ShouldEndWith("%%EOF", customMessage: "Linearized PDF must end with %%EOF.");
    }

    // ── SaveOptions.WebOptimized ──────────────────────────────────────────────

    [Fact]
    public async Task WebOptimized_StaticPreset_ProducesLinearizedOutput()
    {
        await using var doc = await LoadAsync(PdfFixtures.SinglePage(), TestContext.Current.CancellationToken);
        using var ms = new MemoryStream();
        await Processor.SaveAsync(doc, ms, SaveOptions.WebOptimized, TestContext.Current.CancellationToken);

        var bytes = ms.ToArray();
        var preamble = Encoding.Latin1.GetString(bytes, 0, Math.Min(1024, bytes.Length));
        preamble.ShouldContain("/Linearized", customMessage: "SaveOptions.WebOptimized must produce a linearized PDF.");
    }

    [Fact]
    public async Task WebOptimized_AndExplicitLinearize_ProduceEquivalentStructure()
    {
        var source = PdfFixtures.SinglePage();

        await using var doc1 = await LoadAsync(source, TestContext.Current.CancellationToken);
        using var ms1 = new MemoryStream();
        await Processor.SaveAsync(doc1, ms1, SaveOptions.WebOptimized, TestContext.Current.CancellationToken);

        await using var doc2 = await LoadAsync(source, TestContext.Current.CancellationToken);
        using var ms2 = new MemoryStream();
        await Processor.SaveAsync(doc2, ms2, new SaveOptions(Linearize: true), TestContext.Current.CancellationToken);

        // Both must be parseable and have the same page count.
        await using var r1 = await LoadAsync(ms1.ToArray(), TestContext.Current.CancellationToken);
        await using var r2 = await LoadAsync(ms2.ToArray(), TestContext.Current.CancellationToken);
        r1.PageCount.ShouldBe(r2.PageCount);
    }

    // ── Non-linearized path unaffected ────────────────────────────────────────

    [Fact]
    public async Task NonLinearized_Save_DoesNotContainLinearizedEntry()
    {
        await using var doc = await LoadAsync(PdfFixtures.SinglePage(), TestContext.Current.CancellationToken);
        using var ms = new MemoryStream();
        await Processor.SaveAsync(doc, ms, SaveOptions.Default, TestContext.Current.CancellationToken);

        var text = Encoding.Latin1.GetString(ms.ToArray());
        text.ShouldNotContain("/Linearized", customMessage: "Non-linearized save must not contain /Linearized entry.");
    }

    // ── Content preservation ──────────────────────────────────────────────────

    [Fact]
    public async Task Linearize_TextDocument_PreservesExtractedText()
    {
        await using var source = await Processor.LoadFromTxtAsync(
            "Hello linearized world",
            cancellationToken: TestContext.Current.CancellationToken
        );
        using var ms = new MemoryStream();
        await Processor.SaveAsync(source, ms, new SaveOptions(Linearize: true), TestContext.Current.CancellationToken);

        await using var reloaded = await LoadAsync(ms.ToArray(), TestContext.Current.CancellationToken);
        var text = reloaded.Pages[1].ExtractText();
        text.ShouldContain("Hello", customMessage: "Text content must be preserved through linearization.");
    }

    [Fact]
    public async Task Linearize_MultiPageDocument_AllPagesAccessible()
    {
        var bytes = await LinearizeDocAsync(4, TestContext.Current.CancellationToken);
        await using var doc = await LoadAsync(bytes, TestContext.Current.CancellationToken);

        doc.PageCount.ShouldBe(4);
        for (var i = 1; i <= 4; i++)
            doc.Pages[i].ShouldNotBeNull($"Page {i} must be accessible after linearization.");
    }

    // ── Utility ───────────────────────────────────────────────────────────────

    private static int CountOccurrences(string text, string pattern)
    {
        var count = 0;
        var index = 0;
        while ((index = text.IndexOf(pattern, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += pattern.Length;
        }

        return count;
    }

    // ── Structure of Annex F ──────────────────────────────────────────────────

    // Three pages that inherit size and font; the last two share a form; one bookmark.
    private static byte[] Sample(string catalog = "", string pages = "[3 0 R 4 0 R 5 0 R]")
    {
        static string Text(string text) => $"<< /Length {text.Length} >>\nstream\n{text}\nendstream";
        return RawPdfBuilder.Build(
            [
                $"<< /Type /Catalog /Pages 2 0 R /Outlines 11 0 R {catalog} >>",
                $"<< /Type /Pages /Kids {pages} /Count 3 /MediaBox [0 0 300 300] /Resources << /Font << /F 9 0 R >> /XObject << /X 10 0 R >> >> >>",
                "<< /Type /Page /Parent 2 0 R /Contents 6 0 R /Resources << /Font << /F 9 0 R >> >> >>", "<< /Type /Page /Parent 2 0 R /Contents 7 0 R >>", "<< /Type /Page /Parent 2 0 R /Contents 8 0 R >>",
                Text("BT /F 12 Tf 20 200 Td (First page) Tj ET"), Text("BT /F 12 Tf 20 200 Td (Second page) Tj ET /X Do"), Text("BT /F 12 Tf 20 200 Td (Third page) Tj ET /X Do"),
                "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>", "<< /Type /XObject /Subtype /Form /BBox [0 0 9 9] /Length 0 >>\nstream\n\nendstream",
                "<< /Type /Outlines /First 12 0 R /Last 12 0 R /Count 1 >>", "<< /Title (Mark) /Parent 11 0 R /Dest [4 0 R /Fit] >>"
            ]
        );
    }

    private static int[] ReadEntry(string text, string key) => [.. Regex.Match(text, $@"/{key} \[?([\d ]+)").Groups[1].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(int.Parse)];

    [Fact]
    public async Task Parameters_LeadToThePartsOfTheFile()
    {
        var bytes = await LinearizeAsync(Sample(), TestContext.Current.CancellationToken);
        var text = Encoding.Latin1.GetString(bytes);

        ReadEntry(text, "L").ShouldBe([bytes.Length]);
        ReadEntry(text, "N").ShouldBe([3]);
        var hint = ReadEntry(text, "H");
        text[hint[0]..(hint[0] + hint[1])].ShouldMatch(@"\A\d+ 0 obj\n(.|\n)*endstream\nendobj\n\z");
        // Table F.1: the first page starts after the hint stream here, and the second one after its end.
        text[(hint[0] + hint[1])..].ShouldStartWith($"{ReadEntry(text, "O")[0]} 0 obj");
        text[ReadEntry(text, "E")[0]..].ShouldStartWith("1 0 obj");
        text[ReadEntry(text, "T")[0]..].ShouldStartWith("\n0000000000 65535 f");
        // §F.3.11: the end of the file leads to the first table.
        var firstTable = int.Parse(Regex.Match(text, @"startxref\n(\d+)\n%%EOF\n\z").Groups[1].Value);
        text[firstTable..].ShouldStartWith("xref\n");
        text[ReadEntry(text, "Prev")[0]..].ShouldStartWith("xref\n0 ");
    }

    [Theory,
     InlineData("/OpenAction [5 0 R /Fit]"),
     InlineData("/OpenAction << /S /GoTo /D [5 0 R /Fit] >>"),
     InlineData("/OpenAction << /S /GoTo /D (end) >> /Names << /Dests << /Names [(end) << /D [5 0 R /Fit] >>] >> >>"),
     InlineData("/OpenAction << /S /GoTo /D /end >> /Dests << /end [5 0 R /Fit] >>")]
    public async Task OpenAction_DecidesWhichPageComesFirst(string catalog)
    {
        var bytes = await LinearizeAsync(Sample(catalog), TestContext.Current.CancellationToken);
        var text = Encoding.Latin1.GetString(bytes);

        // §F.3.7 and §F.3.8: the third page is in the first-page section, then come the first and the second one.
        ReadEntry(text, "P").ShouldBe([2]);
        var hint = ReadEntry(text, "H");
        text[(hint[0] + hint[1])..].ShouldStartWith($"{ReadEntry(text, "O")[0]} 0 obj");
        var order = new[] { "Third page", "First page", "Second page" }.Select(t => text.IndexOf(t, StringComparison.Ordinal)).ToArray();
        order.ShouldBeInOrder();
        order[0].ShouldBeLessThan(ReadEntry(text, "E")[0]);
        order[1].ShouldBeGreaterThan(ReadEntry(text, "E")[0]);

        await using var again = await LoadAsync(bytes, TestContext.Current.CancellationToken);
        again.Pages[1].ExtractText().ShouldContain("First page");
        again.Pages[3].ExtractText().ShouldContain("Third page");
    }

    [Fact]
    public async Task BothTables_ListEveryObject_AtItsPlace()
    {
        var text = Encoding.Latin1.GetString(await LinearizeAsync(Sample(), TestContext.Current.CancellationToken));

        var sections = Regex.Matches(text, @"(?<!start)xref\n(\d+) (\d+)\n((?:\d{10} \d{5} [nf]\r\n)+)");
        sections.Count.ShouldBe(2);
        var (first, main) = (int.Parse(sections[0].Groups[1].Value), int.Parse(sections[1].Groups[2].Value));
        // §F.3.1: the numbers of the first page follow those of the rest.
        first.ShouldBe(main);
        foreach (Match section in sections)
        {
            var entries = section.Groups[3].Value.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
            entries.Length.ShouldBe(int.Parse(section.Groups[2].Value));
            for (var i = 0; i < entries.Length; i++)
            {
                if (entries[i].EndsWith('n'))
                    text[int.Parse(entries[i][..10])..].ShouldStartWith($"{int.Parse(section.Groups[1].Value) + i} 0 obj");
            }
        }
    }

    [Fact]
    public async Task HintTables_LeadToEveryPage()
    {
        var bytes = await LinearizeAsync(Sample(), TestContext.Current.CancellationToken);
        var text = Encoding.Latin1.GetString(bytes);
        var hint = ReadEntry(text, "H");
        var data = hint[0] + text[hint[0]..].IndexOf("stream\n", StringComparison.Ordinal) + "stream\n".Length;
        using var zlib = new ZLibStream(new MemoryStream(bytes[data..]), CompressionMode.Decompress);
        using var table = new MemoryStream();
        zlib.CopyTo(table);
        var bits = new BitReader(table.ToArray());

        // Table F.3.
        var (leastCount, firstPage, countBits, leastLength, lengthBits) = (bits.Read(32), bits.Read(32), bits.Read(16), bits.Read(32), bits.Read(16));
        bits.Position = 36 * 8;
        var counts = bits.ReadRow(3, countBits);
        var lengths = bits.ReadRow(3, lengthBits);

        // Positions leave out the hint stream (§F.4).
        firstPage.ShouldBe(hint[0]);
        var (number, start) = (1, firstPage + hint[1] + leastLength + lengths[0]);
        for (var page = 1; page < 3; page++)
        {
            text[start..].ShouldStartWith($"{number} 0 obj");
            var part = text[start..(start + leastLength + lengths[page])];
            part.ShouldEndWith("endobj\n");
            part.ShouldContain(page == 1 ? "Second page" : "Third page");
            part.ShouldContain("/MediaBox");
            (number, start) = (number + leastCount + counts[page], start + leastLength + lengths[page]);
        }

        // Table F.5: the shared form is the first object after the pages.
        bits.Position = ReadEntry(text[hint[0]..], "S")[0] * 8;
        bits.Read(32).ShouldBe(number);
        (bits.Read(32) + hint[1]).ShouldBe(start);
        text[start..].ShouldMatch(@"\A\d+ 0 obj\n<<[^>]*/Subtype /Form");

        // Table F.9: the bookmarks.
        bits.Position = ReadEntry(text[hint[0]..], "O")[0] * 8;
        var outline = bits.Read(32);
        text[(bits.Read(32) + hint[1])..].ShouldStartWith($"{outline} 0 obj");
        bits.Read(32).ShouldBe(2);
    }

    [Theory, InlineData("", false), InlineData("/PageMode /UseOutlines", true)]
    public async Task Bookmarks_BelongToTheFirstPage_WhenTheyShowAtOnce(string catalog, bool isFirst)
    {
        var text = Encoding.Latin1.GetString(await LinearizeAsync(Sample(catalog), TestContext.Current.CancellationToken));

        (text.IndexOf("(Mark)", StringComparison.Ordinal) < ReadEntry(text, "E")[0]).ShouldBe(isFirst);
    }

    [Theory, InlineData(PdfEncryptionAlgorithm.Rc4_128), InlineData(PdfEncryptionAlgorithm.Aes128), InlineData(PdfEncryptionAlgorithm.Aes256)]
    public async Task EncryptedFile_CanBeLinearized(PdfEncryptionAlgorithm algorithm)
    {
        await using var doc = await LoadAsync(Sample(), TestContext.Current.CancellationToken);
        using var output = new MemoryStream();
        await Processor.SaveAsync(doc, output, new SaveOptions(Linearize: true, Encryption: new EncryptionOptions("user", "owner", algorithm)), TestContext.Current.CancellationToken);

        output.Position = 0;
        await using var reloaded = await Processor.LoadAsync(output, "user", TestContext.Current.CancellationToken);
        reloaded.IsLinearized.ShouldBeTrue();
        reloaded.WasRepaired.ShouldBeFalse();
        reloaded.Pages.Count.ShouldBe(3);
        reloaded.Pages[3].ExtractText().ShouldContain("Third page");
        var text = Encoding.Latin1.GetString(output.ToArray());
        text.ShouldNotContain("(Mark)");
        text[ReadEntry(text, "E")[0]..].ShouldStartWith("1 0 obj");
    }

    [Fact]
    public async Task PageListedTwice_IsSavedInTheOrdinaryWay()
    {
        var bytes = await LinearizeAsync(Sample(pages: "[3 0 R 4 0 R 4 0 R]"), TestContext.Current.CancellationToken);

        await using var doc = await LoadAsync(bytes, TestContext.Current.CancellationToken);
        doc.IsLinearized.ShouldBeFalse();
        doc.Pages[3].ExtractText().ShouldContain("Second page");
    }

    private sealed class BitReader(byte[] data)
    {
        internal int Position { get; set; }

        internal int Read(int width)
        {
            var value = 0;
            for (var i = 0; i < width; i++, Position++)
                value = (value << 1) | ((data[Position / 8] >> (7 - (Position % 8))) & 1);
            return value;
        }

        internal int[] ReadRow(int count, int width)
        {
            var row = Enumerable.Range(0, count).Select(_ => Read(width)).ToArray();
            Position = (Position + 7) / 8 * 8;
            return row;
        }
    }
}
