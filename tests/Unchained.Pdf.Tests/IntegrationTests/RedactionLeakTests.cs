using System.Text;
using Shouldly;
using Unchained.Pdf.Core;
using Unchained.Pdf.Engine;
using Unchained.Pdf.Models;
using Unchained.Pdf.Parsing.Filters;
using Unchained.Pdf.Tests.Shared;
using Xunit;

namespace Unchained.Pdf.Tests.IntegrationTests;

/// <summary>Redacted content is gone from the saved file, and everything else stays in place (ISO 32000-1 §12.5.6.23).</summary>
public sealed class RedactionLeakTests : PdfTestBase
{
    private const string Pages = "<< /Type /Pages /Kids [3 0 R] /Count 1 >>";
    private const string Font = "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>";
    private const string Secret = "BT /F1 24 Tf 100 500 Td (SECRET) Tj ET";
    private static readonly RedactionRegion Region = new(1, 90, 480, 120, 40);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Stream(string data, string entries = "") => $"<< {entries} /Length {data.Length} >>\nstream\n{data}\nendstream";

    private static string Form(string data, string entries = "") =>
        Stream(data, $"/Type /XObject /Subtype /Form /BBox [0 0 400 600] {entries}");

    // Objects: 1 catalog, 2 pages, 3 page, 4 font, 5 content, 6 and up from `more`.
    private static byte[] Pdf(string content, string resources = "", string page = "", string catalog = "", params string[] more) =>
        RawPdfBuilder.Build(
            [
                $"<< /Type /Catalog /Pages 2 0 R {catalog} >>", Pages,
                $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 400 600] /Contents 5 0 R /Resources << /Font << /F1 4 0 R >> {resources} >> {page} >>",
                Font, Stream(content), .. more
            ]
        );

    private static async Task<byte[]> RedactAsync(byte[] source, params RedactionRegion[] regions)
    {
        await using var doc = await LoadAsync(source, Ct);
        await new Redactor().RedactAsync(doc, regions.Length > 0 ? regions : [Region], Ct);
        using var ms = new MemoryStream();
        await Processor.SaveAsync(doc, ms, cancellationToken: Ct);
        return ms.ToArray();
    }

    private static async Task ShouldNotHoldAsync(byte[] pdf, string secret)
    {
        Encoding.Latin1.GetString(pdf).ShouldNotContain(secret);
        await using var doc = await LoadAsync(pdf, Ct);
        foreach (var o in ((PdfDocumentAdapter)doc).Core.CollectObjects())
        {
            if (o.Value is PdfStream s)
                Encoding.Latin1.GetString(StreamFilters.Decode(s).Span).ShouldNotContain(secret);
        }
    }

    private static async Task<(string Text, IReadOnlyList<ContentOperator> Operators)> ReadPageAsync(byte[] pdf, int page = 1)
    {
        await using var doc = await LoadAsync(pdf, Ct);
        return (doc.Pages[page].ExtractText(), doc.Pages[page].GetContentOperators());
    }

    [
        Theory,
        InlineData(Secret),
        InlineData("q 2 0 0 2 0 0 cm BT /F1 12 Tf 50 250 Td (SECRET) Tj ET Q"),
        InlineData("BT /F1 24 Tf 10 500 Td (Visible SECRET tail) Tj ET"),
        InlineData("BT /F1 24 Tf 0 1 -1 0 150 420 Tm (Go to SECRET x) Tj ET"),
        InlineData("BT /F1 24 Tf 30 TL 100 530 Td (Top) Tj (SECRET) ' (Below) ' ET"),
        InlineData("BT /F1 24 Tf 30 TL 100 530 Td (Top) Tj 1 0 (SECRET) \" ET"),
        InlineData("BT /F1 24 Tf 3 Tr 100 500 Td (SECRET) Tj ET"),
        InlineData("/F1 24 Tf BT 100 500 Td (SECRET) Tj ET")
    ]
    public async Task Text_ThatTouchesTheRegion_IsNotInTheFile(string content) =>
        await ShouldNotHoldAsync(await RedactAsync(Pdf(content)), "SECRET");

    [Fact]
    public async Task OnlyTouchedGlyphs_AreRemoved_AndTheRestKeepsItsPosition()
    {
        var pdf = await RedactAsync(Pdf("BT /F1 24 Tf 100 500 Td (SECRET) Tj ( and after) Tj 0 -200 Td (Keep this) Tj ET"), new RedactionRegion(1, 90, 480, 100, 40));

        await using var doc = await LoadAsync(pdf, Ct);
        var spans = doc.Pages[1].GetTextSpans();
        string.Concat(spans.Select(static s => s.Text)).ShouldBe(" and afterKeep this");
        // SECRET is 4056/1000 em wide in Helvetica.
        spans[0].X.ShouldBe(100 + (4.056 * 24), 0.01);
        spans[^1].Y.ShouldBe(300, 0.01);
    }

    [Fact]
    public async Task RemovedGlyphs_AreReplacedByOneAdjustment()
    {
        var (_, ops) = await ReadPageAsync(await RedactAsync(Pdf("BT /F1 24 Tf 2 Tc 150 Tz 50 500 Td [(ab) -50 (cdefgh) 20 (ij)] TJ ET"), new RedactionRegion(1, 90, 480, 30, 40)));

        var parts = ((PdfArray)ops.Single(static o => o.Name == "TJ").Operands[0]).Elements;
        parts.Count(static p => p is PdfString).ShouldBe(3); // a, defgh, ij
        parts.Count(static p => p is PdfReal or PdfInteger).ShouldBeLessThanOrEqualTo(2);
    }

    [
        Theory,
        InlineData("/Fm Do"),
        InlineData("q 1 0 0 1 0 0 cm /Fm Do Q")
    ]
    public async Task FormXObject_IsRewritten(string content) =>
        await ShouldNotHoldAsync(await RedactAsync(Pdf(content, "/XObject << /Fm 6 0 R >>", more: [Form(Secret + " BT /F1 12 Tf 10 10 Td (kept) Tj ET", "/Resources << /Font << /F1 4 0 R >> >>")])), "SECRET");

    [Fact]
    public async Task FormXObject_WithoutOwnResources_IsRewritten()
    {
        var pdf = await RedactAsync(Pdf("/Fm Do", "/XObject << /Fm 6 0 R >>", more: [Form(Secret + " BT /F1 12 Tf 10 10 Td (kept) Tj ET")]));

        await ShouldNotHoldAsync(pdf, "SECRET");
        (await ReadPageAsync(pdf)).Text.ShouldContain("kept");
    }

    [Fact]
    public async Task FormXObject_DrawnTwice_LosesOnlyTheTouchedPlacement()
    {
        var pdf = await RedactAsync(Pdf("/Fm Do q 1 0 0 1 0 -300 cm /Fm Do Q", "/XObject << /Fm 6 0 R >>", more: [Form(Secret, "/Resources << /Font << /F1 4 0 R >> >>")]));

        await using var doc = await LoadAsync(pdf, Ct);
        doc.Pages[1].GetTextSpans().ShouldHaveSingleItem().Y.ShouldBe(200, 0.01);
    }

    [Fact]
    public async Task FormXObject_InSharedResourcesOfAnotherPageThatDoesNotDrawIt_IsRemoved()
    {
        var pdf = await RedactAsync(
            RawPdfBuilder.Build(
                [
                    "<< /Type /Catalog /Pages 2 0 R >>",
                    "<< /Type /Pages /Kids [3 0 R 6 0 R] /Count 2 /MediaBox [0 0 400 600] /Resources << /Font << /F1 4 0 R >> /XObject << /Fm 7 0 R >> >> >>",
                    "<< /Type /Page /Parent 2 0 R /Contents 5 0 R >>", Font, Stream("/Fm Do"),
                    "<< /Type /Page /Parent 2 0 R /Contents 8 0 R >>", Form(Secret), Stream("BT /F1 12 Tf 10 10 Td (other) Tj ET")
                ]
            )
        );

        await ShouldNotHoldAsync(pdf, "SECRET");
    }

    [
        Theory,
        InlineData("<< /Type /Annot /Subtype /FreeText /Rect [95 485 205 515] /Contents (SECRET) /Popup 7 0 R >>"),
        InlineData("<< /Type /Annot /Subtype /Link /Rect [205 515 95 485] /A << /S /URI /URI (http://SECRET) >> /Popup 7 0 R >>"),
        InlineData("<< /Type /Annot /Subtype /Widget /FT /Tx /T (f) /V (SECRET) /DV (SECRET) /Rect [95 485 205 515] /MK << /CA (SECRET) >> /AP << /N 8 0 R >> >>"),
        InlineData("<< /Type /Annot /Subtype /Widget /Rect [95 485 205 515] /Parent 9 0 R /AP << /N 8 0 R >> >>")
    ]
    public async Task Annotations_AndFieldValues_AreRemoved(string annotation)
    {
        var pdf = await RedactAsync(
            Pdf(
                "BT /F1 12 Tf 10 10 Td (Body) Tj ET",
                "",
                "/Annots [6 0 R 7 0 R]", "/AcroForm << /Fields [6 0 R 9 0 R] /XFA (SECRET) >>",
                annotation, annotation.Contains("/Popup") ? "<< /Type /Annot /Subtype /Popup /Rect [0 0 9 9] /Contents (SECRET) /Parent 6 0 R >>" : "null",
                Form("BT /F1 12 Tf 2 8 Td (SECRET) Tj ET"),
                annotation.Contains("/Parent 9") ? "<< /FT /Tx /T (parent) /V (SECRET) /Kids [6 0 R] >>" : "null"
            )
        );

        await ShouldNotHoldAsync(pdf, "SECRET");
        (await ReadPageAsync(pdf)).Text.ShouldContain("Body");
    }

    [
        Theory,
        InlineData("/Span << /MCID 0 /ActualText (SECRET) >> BDC BT /F1 24 Tf 100 500 Td (S3CR3T) Tj ET EMC"),
        InlineData("/Span /P1 BDC BT /F1 24 Tf 100 500 Td (S3CR3T) Tj ET EMC")
    ]
    public async Task ReplacementText_IsRemoved(string content)
    {
        var pdf = await RedactAsync(
            Pdf(
                content,
                content.Contains("/P1") ? "/Properties << /P1 << /MCID 0 /Alt (SECRET) >> >>" : "",
                "/StructParents 0",
                "/StructTreeRoot 6 0 R",
                "<< /Type /StructTreeRoot /K 7 0 R >>",
                "<< /Type /StructElem /S /Sect /P 6 0 R /ActualText (SECRET) /K [8 0 R] >>",
                "<< /Type /StructElem /S /P /P 7 0 R /Pg 3 0 R /Alt (SECRET) /E (SECRET) /K [0] >>"
            )
        );

        await ShouldNotHoldAsync(pdf, "SECRET");
    }

    [Fact]
    public async Task ImagePartlyInside_LosesOnlyTheCoveredPixels()
    {
        // A 4x4 image over the whole page: columns are 100 wide, rows 150 high.
        var pixels = string.Concat(Enumerable.Range(1, 16).Select(static i => i.ToString("X2")));
        var pdf = await RedactAsync(
            Pdf(
                "q 400 0 0 600 0 0 cm /Im Do Q",
                "/XObject << /Im 6 0 R >>",
                more:
                [
                    Stream(pixels + ">", "/Type /XObject /Subtype /Image /Width 4 /Height 4 /ColorSpace /DeviceGray /BitsPerComponent 8 /Filter /ASCIIHexDecode /SMask 7 0 R"),
                    Stream(pixels + ">", "/Type /XObject /Subtype /Image /Width 4 /Height 4 /ColorSpace /DeviceGray /BitsPerComponent 8 /Filter /AHx")
                ]
            )
        );

        // The region x 90..210, y 480..520 touches columns 0-2 of the top row.
        await using var doc = await LoadAsync(pdf, Ct);
        var streams = ((PdfDocumentAdapter)doc).Core.CollectObjects().Select(static o => o.Value).OfType<PdfStream>().Where(static s => s.Dictionary.IsSubtype("Image")).ToList();
        streams.Count.ShouldBe(2);
        foreach (var s in streams)
            StreamFilters.Decode(s).ToArray().ShouldBe([0, 0, 0, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16]);
    }

    [
        Theory,
        InlineData("q 100 0 0 30 100 485 cm BI /W 2 /H 1 /CS /RGB /BPC 8 /F /AHx ID AB0000CD0000> EI Q", 0),
        InlineData("q 400 0 0 30 100 485 cm BI /W 2 /H 1 /CS /RGB /BPC 8 /F /AHx ID AB0000CD0000> EI Q", 1),
        InlineData("q 400 0 0 30 0 85 cm BI /W 2 /H 1 /CS /RGB /BPC 8 /F /AHx ID AB0000CD0000> EI Q", 2)
    ]
    public async Task InlineImage_IsRemovedCutOrKept(string content, int kept)
    {
        var pdf = await RedactAsync(Pdf(content));

        await using var doc = await LoadAsync(pdf, Ct);
        var data = ((PdfDocumentAdapter)doc).Core.CollectObjects().Select(static o => o.Value).OfType<PdfStream>().Select(static s => StreamFilters.Decode(s).ToArray()).ToList();
        data.Any(static d => Encoding.Latin1.GetString(d).Contains("AB0000")).ShouldBe(kept == 2);
        data.Any(static d => d.AsSpan().SequenceEqual(new byte[] { 0, 0, 0, 0xCD, 0, 0 })).ShouldBe(kept == 1);
    }

    [Fact]
    public async Task VectorPaths_InsideTheRegion_AreRemoved()
    {
        var (_, ops) = await ReadPageAsync(await RedactAsync(Pdf("1 0 0 rg 100 490 80 20 re 10 10 30 30 re f")));

        ops.Where(static o => o.Name == "re").Select(static o => o.Operands[0].ToString()).Count().ShouldBe(2); // the other rectangle and the cover
        ops.Any(static o => o.Name == "re" && o.Operands[0] is PdfInteger { Value: 100 }).ShouldBeFalse();
    }

    [Fact]
    public async Task Cover_IsPlacedInPageSpace_WhenTheContentLeavesATransformBehind()
    {
        var (_, ops) = await ReadPageAsync(await RedactAsync(Pdf("0.5 0 0 0.5 0 0 cm q Q Q")));

        var depth = ops.TakeWhile(static o => o.Name != "re")
            .Sum(static op => op.Name switch
                {
                    "q" => 1,
                    "Q" => -1,
                    _ => 0
                }
            );
        depth.ShouldBe(1); // only the q of the cover itself is open
    }

    [Fact]
    public async Task ImageThatCannotBeDecoded_StopsTheOperation_AndKeepsTheDocument()
    {
        await using var doc = await LoadAsync(
            Pdf("q 400 0 0 600 0 0 cm /Im Do Q", "/XObject << /Im 6 0 R >>", more: [Stream("junk", "/Type /XObject /Subtype /Image /Width 4 /Height 4 /ColorSpace /DeviceGray /BitsPerComponent 8 /Filter /JPXDecode")]),
            Ct
        );

        (await Should.ThrowAsync<PdfException>(() => new Redactor().RedactAsync(doc, [Region], Ct))).Message.ShouldContain("Page 1");
        doc.Pages[1].GetContentOperators().ShouldContain(static o => o.Name == "Do");
    }

    [Fact]
    public async Task TextInAnUnknownEncoding_StopsOnlyWhenItCanReachTheRegion()
    {
        const string cjk = "<< /Type /Font /Subtype /Type0 /BaseFont /X /Encoding /Unknown-H /DescendantFonts [<< /Type /Font /Subtype /CIDFontType0 /BaseFont /X >>] >>";
        const string res = "/Dummy << >> /Font << /F1 4 0 R /F2 6 0 R >>";

        await Should.ThrowAsync<PdfException>(static () => RedactAsync(Pdf("BT /F2 24 Tf 20 500 Td (abcdef) Tj ET", res, more: [cjk])));
        _ = await RedactAsync(Pdf("BT /F2 24 Tf 20 100 Td (abcdef) Tj ET", res, more: [cjk]));
    }

    [Fact]
    public async Task EmbeddedCMap_WithTwoByteCodes_IsRedactedByGlyph()
    {
        const string cmap = "1 begincodespacerange <0000> <FFFF> endcodespacerange 1 begincidrange <0041> <0050> 1 endcidrange";
        var pdf = await RedactAsync(
            Pdf(
                "BT /F2 20 Tf 50 500 Td <004100420043004400450046> Tj ET", "/Font << /F2 6 0 R >>",
                more:
                [
                    "<< /Type /Font /Subtype /Type0 /BaseFont /X /Encoding 7 0 R /DescendantFonts [<< /Type /Font /Subtype /CIDFontType2 /BaseFont /X /DW 500 /W [1 [1000 1000 1000]] >>] >>",
                    Stream(cmap, "/Type /CMap /CMapName /T")
                ]
            )
        );

        // Glyphs are 20, 20, 20, 10, 10, 10 wide from x 50; the region starts at 90, so the first two stay.
        var parts = ((PdfArray)(await ReadPageAsync(pdf)).Operators.Single(static o => o.Name == "TJ").Operands[0]).Elements;
        parts.OfType<PdfString>().ShouldHaveSingleItem().Bytes.ToArray().ShouldBe([0, 0x41, 0, 0x42]);
    }

    // §9.7.4.3: advance and origin come from /W2 or /DW2. The region covers y 480 to 520.
    [
        Theory,
        InlineData("", new[] { 0x41, 0x45 }),
        InlineData("/DW2 [500 -2000]", new[] { 0x41, 0x43, 0x44, 0x45 }),
        InlineData("/W2 [65 [-2000 500 880] 66 69 -500 500 880]", new[] { 0x41, 0x45 }),
        InlineData("/W2 [65 69 -1000 -8000 880]", new[] { 0x41, 0x42, 0x43, 0x44, 0x45 })
    ]
    public async Task VerticalText_IsRedactedByItsOwnMetrics(string metrics, int[] kept)
    {
        var pdf = await RedactAsync(
            Pdf(
                "BT /F2 20 Tf 100 545 Td <00410042004300440045> Tj ET", "/Font << /F2 6 0 R >>",
                more:
                [
                    $"<< /Type /Font /Subtype /Type0 /BaseFont /X /Encoding /Identity-V /DescendantFonts [<< /Type /Font /Subtype /CIDFontType2 /BaseFont /X /DW 1000 {metrics} /FontDescriptor << /Type /FontDescriptor /Ascent 880 /Descent -120 >> >>] >>"
                ]
            )
        );

        var show = (await ReadPageAsync(pdf)).Operators.Single(static o => o.Name is "TJ" or "Tj").Operands[0];
        var bytes = (show as PdfArray)?.Elements.OfType<PdfString>().SelectMany(static s => s.Bytes.ToArray()) ?? ((PdfString)show).Bytes.ToArray();
        bytes.Where(static (_, i) => i % 2 == 1).Select(static b => (int)b).ShouldBe(kept);
    }

    [Fact]
    public async Task EarlierRevisions_AndUnusedObjects_AreNotSaved()
    {
        await using var doc = await LoadAsync(Pdf("BT /F1 12 Tf 10 10 Td (x) Tj ET", more: [Stream("UNUSED")]), Ct);
        using var ms = new MemoryStream();
        await Processor.SaveAsync(doc, ms, cancellationToken: Ct);

        Encoding.Latin1.GetString(ms.ToArray()).ShouldNotContain("UNUSED");
    }

    [Fact]
    public async Task ContentsThatReferToAnArray_AreReadAndRedacted()
    {
        var source = RawPdfBuilder.Build(
            [
                "<< /Type /Catalog /Pages 2 0 R >>", Pages, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 400 600] /Contents 5 0 R /Resources << /Font << /F1 4 0 R >> >> >>",
                Font, "[6 0 R 7 0 R]", Stream(Secret), Stream("BT /F1 12 Tf 100 100 Td (Keep this) Tj ET")
            ]
        );
        await using (var doc = await LoadAsync(source, Ct))
            doc.Pages[1].ExtractText().ShouldContain("SECRET");

        var redacted = await RedactAsync(source);

        await ShouldNotHoldAsync(redacted, "SECRET");
        (await ReadPageAsync(redacted)).Text.ShouldContain("Keep this");
    }
}
