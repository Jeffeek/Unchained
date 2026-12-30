using System.Text;
using Shouldly;
using Unchained.Pdf.Content;
using Unchained.Pdf.Core;
using Unchained.Pdf.Models;
using Unchained.Pdf.Tests.Shared;
using Xunit;

namespace Unchained.Pdf.Tests.IntegrationTests;

/// <summary>Text in East Asian encodings, replaced by the structure tree, and set in columns (ISO 32000-1 §9.7.5.2, §9.10.2, §14.8.2.3, §14.9.4).</summary>
public sealed class ReadingTests : PdfTestBase
{
    private static string Stream(string data) => $"<< /Length {data.Length} >>\nstream\n{data}\nendstream";

    // Objects: 4 font, 5 content, 6 and up from `more`.
    private static async Task<PageText> ReadAsync(string content, string font = "/Type /Font /Subtype /Type1 /BaseFont /Helvetica", string page = "", string catalog = "", params string[] more)
    {
        await using var doc = await LoadAsync(
            RawPdfBuilder.Build(
                [
                    $"<< /Type /Catalog /Pages 2 0 R {catalog} >>", "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
                    $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 600 800] /Contents 5 0 R /Resources << /Font << /F1 4 0 R >> >> {page} >>",
                    $"<< {font} >>", Stream(content), .. more
                ]
            ),
            TestContext.Current.CancellationToken
        );
        return new PageText(doc.Pages[1].ExtractText(), doc.Pages[1].GetTextSpans());
    }

    private sealed record PageText(string Text, IReadOnlyList<TextSpan> Spans);

    private static string Cid(string encoding, string ordering, string more = "") =>
        $"/Type /Font /Subtype /Type0 /BaseFont /X /Encoding /{encoding} /DescendantFonts [<< /Type /Font /Subtype /CIDFontType0 /BaseFont /X /DW 1000 /CIDSystemInfo << /Registry (Adobe) /Ordering ({ordering}) /Supplement 0 >> {more} >>]";

    // ── Predefined CMaps ──────────────────────────────────────────────────────

    [
        Theory,
        InlineData("90ms-RKSJ-H", "Japan1", "82A08ABF8E9A", "あ漢字"),
        InlineData("90ms-RKSJ-H", "Japan1", "4142B1", "ABｱ"),
        InlineData("EUC-H", "Japan1", "A4A2B4C1", "あ漢"),
        InlineData("H", "Japan1", "24223441", "あ漢"),
        InlineData("GBK-EUC-H", "GB1", "C4E3BAC3", "你好"),
        InlineData("GB-EUC-H", "GB1", "D6D0CEC4", "中文"),
        InlineData("GBK2K-H", "GB1", "D6D041", "中A"),
        InlineData("ETen-B5-H", "CNS1", "A7DAAABA", "我的"),
        InlineData("KSCms-UHC-H", "Korea1", "C7D1B1DB", "한글"),
        InlineData("UniJIS-UTF16-H", "Japan1", "6F225B57", "漢字"),
        InlineData("Identity-H", "Japan1", "034B034D", "あい")
    ]
    public async Task PredefinedEncoding_GivesItsText(string encoding, string ordering, string codes, string expected) =>
        (await ReadAsync($"BT /F1 20 Tf 50 500 Td <{codes}> Tj ET", Cid(encoding, ordering))).Text.ShouldBe(expected);

    [Fact]
    public async Task PredefinedEncoding_GivesTheCidsForTheWidths()
    {
        // Half-width Latin letters begin at CID 231, hiragana A is CID 843.
        var page = await ReadAsync("BT /F1 10 Tf 50 500 Td <2082A0> Tj ET", Cid("90ms-RKSJ-H", "Japan1", "/W [231 [500] 843 [900]]"));

        page.Spans.ShouldHaveSingleItem().Width.ShouldBe(14, 0.001);
    }

    [Fact]
    public void EveryPredefinedEncoding_CanBeRead()
    {
        // Table 118 without the two Identity CMaps.
        foreach (var name in new[]
                 {
                     "GB-EUC-H", "GB-EUC-V", "GBpc-EUC-H", "GBpc-EUC-V", "GBK-EUC-H", "GBK-EUC-V", "GBKp-EUC-H", "GBKp-EUC-V", "GBK2K-H", "GBK2K-V", "UniGB-UCS2-H", "UniGB-UCS2-V", "UniGB-UTF16-H",
                     "UniGB-UTF16-V", "B5pc-H", "B5pc-V", "HKscs-B5-H", "HKscs-B5-V", "ETen-B5-H", "ETen-B5-V", "ETenms-B5-H", "ETenms-B5-V", "CNS-EUC-H", "CNS-EUC-V", "UniCNS-UCS2-H", "UniCNS-UCS2-V",
                     "UniCNS-UTF16-H", "UniCNS-UTF16-V", "83pv-RKSJ-H", "90ms-RKSJ-H", "90ms-RKSJ-V", "90msp-RKSJ-H", "90msp-RKSJ-V", "90pv-RKSJ-H", "Add-RKSJ-H", "Add-RKSJ-V", "EUC-H", "EUC-V",
                     "Ext-RKSJ-H", "Ext-RKSJ-V", "H", "V", "UniJIS-UCS2-H", "UniJIS-UCS2-V", "UniJIS-UCS2-HW-H", "UniJIS-UCS2-HW-V", "UniJIS-UTF16-H", "UniJIS-UTF16-V", "KSC-EUC-H", "KSC-EUC-V",
                     "KSCms-UHC-H", "KSCms-UHC-V", "KSCms-UHC-HW-H", "KSCms-UHC-HW-V", "KSCpc-EUC-H", "UniKS-UCS2-H", "UniKS-UCS2-V", "UniKS-UTF16-H", "UniKS-UTF16-V"
                 })
        {
            var map = CMap.Read(PdfName.Get(name), static o => o).ShouldNotBeNull(name);
            map.Vertical.ShouldBe(name[^1] == 'V', name);
            Enumerable.Range(0x2121, 0x8000).Count(c => map.Next([(byte)(c >> 8), (byte)c]).Cid > 0).ShouldBeGreaterThan(300, name);
        }
    }

    // ── Vertical writing ──────────────────────────────────────────────────────

    [Fact]
    public async Task VerticalColumns_AreReadFromRightToLeft()
    {
        var page = await ReadAsync(
            "BT /F1 20 Tf 1 0 0 1 300 700 Tm <8ABF8E9A> Tj 1 0 0 1 340 700 Tm <82A082A2> Tj 1 0 0 1 340 300 Tm <82A4> Tj 1 0 0 1 300 300 Tm <82A6> Tj ET",
            Cid("90ms-RKSJ-V", "Japan1")
        );

        page.Text.ShouldBe("あい\n漢字\nう\nえ");
    }

    // ── Simple encodings ──────────────────────────────────────────────────────

    // Annex D.4: 0x61 is Asmall, 0x30 zerooldstyle, 0x59 ffi, 0x47 onequarter.
    [Fact]
    public async Task MacExpertEncoding_IsRead() =>
        (await ReadAsync("BT /F1 20 Tf 50 500 Td <61305947> Tj ET", "/Type /Font /Subtype /Type1 /BaseFont /X /FirstChar 0 /LastChar 0 /Widths [0] /Encoding /MacExpertEncoding")).Text.ShouldBe("A0ﬃ¼");

    // ── Structure tree ────────────────────────────────────────────────────────

    [Fact]
    public async Task ActualTextOfAnElement_StandsOnceForAllItsContent()
    {
        var page = await ReadAsync(
            "BT /F1 20 Tf 50 500 Td /Span << /MCID 0 >> BDC (Dru) Tj EMC /Span << /MCID 1 >> BDC (kker) Tj EMC /P << /MCID 2 >> BDC ( end) Tj EMC ET",
            page: "/StructParents 7",
            catalog: "/StructTreeRoot 6 0 R",
            more:
            [
                "<< /Type /StructTreeRoot /K 7 0 R /ParentTree << /Kids [<< /Limits [0 3] /Nums [3 null] >> << /Limits [7 7] /Nums [7 [8 0 R 8 0 R 7 0 R]] >>] >> >>",
                "<< /Type /StructElem /S /P /P 6 0 R /Pg 3 0 R /K [8 0 R 2] >>", "<< /Type /StructElem /S /Span /P 7 0 R /Pg 3 0 R /K [0 1] /ActualText (Drucker) >>"
            ]
        );

        page.Text.ShouldBe("Drucker end");
    }

    // ── Columns ───────────────────────────────────────────────────────────────

    private static string Lines(int x, double top, string name, int count, string text) =>
        string.Concat(Enumerable.Range(0, count).Select(i => FormattableString.Invariant($"1 0 0 1 {x} {top - (12 * i)} Tm ({name}{i} {text}) Tj ")));

    [Theory, InlineData(0), InlineData(5)]
    public async Task ColumnsOfRunningText_AreReadOneAfterTheOther(double offset)
    {
        const string text = "words of a line that fills the column";
        var page = await ReadAsync(
            $"BT /F1 10 Tf 1 0 0 1 50 750 Tm (A heading that runs across both of the columns of this page, from the left to the right side) Tj {Lines(50, 720, "a", 6, text)} {Lines(300, 720 - offset, "b", 6, text)}" +
            $" 1 0 0 1 50 600 Tm (A second heading that also runs across both of the columns of the page, as the first one) Tj {Lines(50, 580, "c", 5, text)} {Lines(300, 580 - offset, "d", 5, text)} ET"
        );

        string.Concat(page.Text.Split('\n').Select(static l => l[..2])).ShouldBe("A a0a1a2a3a4a5b0b1b2b3b4b5A c0c1c2c3c4d0d1d2d3d4");
    }

    [Fact]
    public async Task RowsOfATable_AreReadAcross()
    {
        var page = await ReadAsync($"BT /F1 10 Tf {Lines(50, 720, "name", 8, "x")} {Lines(200, 720, "price", 8, "9.99")} ET");

        page.Text.Split('\n')[1].ShouldBe("name1 x price1 9.99");
    }
}
