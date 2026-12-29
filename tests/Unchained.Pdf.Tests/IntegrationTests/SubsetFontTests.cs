using System.Text;
using Shouldly;
using Unchained.Pdf.Content;
using Unchained.Pdf.Core;
using Unchained.Pdf.Engine;
using Unchained.Pdf.Models;
using Unchained.Pdf.Parsing.Filters;
using Unchained.Pdf.Tests.Shared;
using Xunit;

namespace Unchained.Pdf.Tests.IntegrationTests;

/// <summary>A subset font holds the letters that the document shows (ISO 32000-1 §9.6.4), so removed letters have to leave it too.</summary>
public sealed class SubsetFontTests : PdfTestBase
{
    // Drawn for these tests: every glyph is a box of its own size. S and x take their box from a subroutine.
    // The glyphs are .notdef S E C R T x y, and secretname in the CFF font.
    internal const string Cff =
        "AQAEAQABAQEFVGlueQABAQET+BwCvYv3/PdIBcUPjfdNEtYRAAIBAQsPc2VjcmV0bmFtZVRpbnkAAAAANAAmACQAMwA1AFkAWgGHAAkBAQoPHCk2Q0hVYu8W7wbvBycGDr0WIAoO9wwW9wwG9wwH+w" +
        "wGDvcWFvcWBvcWB/sWBg73IBb3IAb3IAf7IAYO9yoW9yoG9yoH+yoGDr0WIQoO9z4W9z4G9z4H+z4GDvdIFvdIBvdIB/tIBg6NEwACAQEIDfcPBvcPBwu4BrgHCw==";

    // The same font; the codes 1 to 8 are its glyphs.
    private const string CffWithEncoding =
        "AQAEAQABAQEFVGlueQABAQEV+BwCvYv3/PdIBccP2BCN91MS3BEAAgEBCw9zZWNyZXRuYW1lVGlueQAAAAA0ACYAJAAzADUAWQBaAYcBAQEHAAkBAQoPHCk2Q0hVYu8W7wbvBycGDr0WIAoO9wwW9w" +
        "wG9wwH+wwGDvcWFvcWBvcWB/sWBg73IBb3IAb3IAf7IAYO9yoW9yoG9yoH+yoGDr0WIQoO9z4W9z4G9z4H+z4GDvdIFvdIBvdIB/tIBg6NEwACAQEIDfcPBvcPBwu4BrgHCw==";

    private const string Type1 =
        "JSFGb250VHlwZTEtMS4wOiBUaW55CjExIGRpY3QgYmVnaW4KL0ZvbnROYW1lIC9UaW55IGRlZgovUGFpbnRUeXBlIDAgZGVmCi9Gb250VHlwZSAxIGRlZgovRm9udE1hdHJpeCBbMC4wMDEgMCAwID" +
        "AuMDAxIDAgMF0gcmVhZG9ubHkgZGVmCi9Gb250QkJveCB7MCAwIDUwMCA1MDB9IHJlYWRvbmx5IGRlZgovRW5jb2RpbmcgMjU2IGFycmF5CjAgMSAyNTUgezEgaW5kZXggZXhjaCAvLm5vdGRlZiBw" +
        "dXR9IGZvcgpkdXAgMSAvUyBwdXQKZHVwIDIgL0UgcHV0CmR1cCAzIC9DIHB1dApkdXAgNCAvUiBwdXQKZHVwIDUgL1QgcHV0CmR1cCA2IC94IHB1dApkdXAgNyAveSBwdXQKcmVhZG9ubHkgZGVmCm" +
        "N1cnJlbnRkaWN0IGVuZApjdXJyZW50ZmlsZSBlZXhlYwrZ1m9jO4RqmJuZdLAXn8bMRFKVTTpPwnJZaZm6h2zGlhhcurEUygIFWz8QjyJpTyJ2LeYHI+nFU8RQlaTyN+qSuMVh9LVHCDf7IlVgDiXx" +
        "6FgYFbMvhwiSJiAn9i0hPoiDZLcpzaddR3vCjgVQ7HebPAhBap1PXUVEXow5Q5i6d7a1iQIfO8L/x/P2XUx3LQhLCoqARK07O9LPawqyGDpJ0Qkuq4FU8Esdx/9tWeveJjacbVnh60ux9uZIW7hHpK" +
        "WSFPllJdh2Z7ZES04WZ01YoZxpMfGEhbDdtlqhgzGLMsYrXHsqeQR+St/uF5PzWUCbnTJW154k7xPWWR9eWurzUO5AvKFeR86Oj5QgYJCtOc7hxmBCpQfNg2qC8G+1CX/afiXXcFXpq/V6nsE9e/uj" +
        "FVJcwRtigwDSIYeXnpzAklZItJU/nWLXmVYjKqYqxxiTljhhyG0R4bBkorUtV/yDknhZjtVKhhitS5NOL9XQy7DSYKHPcXQkkMoux0EqznBXzUpqigFRpCOxixgccrrPDdtLQJ7gl9F+Jk36Dwoz8K" +
        "TZMngXoADtYmEi02zWTinOlBC0rP4B3y3Lk4YkalN0YqsLJ+IMK4V5SSKKifQ7LsQaBveMD88zkjbSvsU7xAjdbCMilJqP4XUnTsOE0JvnVeMqC+/ji1iMZPqOCQPPvCZ6SBflNiegC3wEF67DOwBx" +
        "lnOQivKUXy2yT9aYNZdEmYp8M52EhaGlZF9nERtv91tpxp75iP9PYKnRPKCQsfZZlrbkiYYMcuVHmHq4mpNIotu8k9wbInTLRMS14cf2T0knunjoSgKtbOcwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMD" +
        "AwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwCjAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAKMDAwMDAw" +
        "MDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMAowMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMD" +
        "AwMDAwMDAwMDAwCjAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAKMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAw" +
        "MDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMAowMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwCjAwMDAwMDAwMDAwMDAwMDAwMD" +
        "AwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAKY2xlYXJ0b21hcmsK";

    // CID-keyed, made by invisible/PDF/bench/tools/tinyassets.py: CID 10 is glyph 1 and CID 20 is glyph 2.
    private const string CidCff =
        "AQAEAQABAQEFVGlueQABAQEZ+Bv4HIsMHvgdAu8MItYP2wwl9xUMJOMRAAQBAQYOEhhBZG9iZUlkZW50aXR5VGlueVRpbnktMAAAAAAKABQDAAEAAAAAAwADAQELFyOLFpUH+IgGgQcOixb3wAf4iAb7wAcOixb6GAf4iAb+GAcOAAEBAQn4Hgwmi/ciEg==";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Stream(byte[] data, string entries = "") => $"<< {entries} /Length {data.Length} >>\nstream\n{Encoding.Latin1.GetString(data)}\nendstream";

    private static byte[] Pdf(string font, params string[] more) => RawPdfBuilder.Build(
        [
            "<< /Type /Catalog /Pages 2 0 R >>", "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 400 600] /Contents 5 0 R /Resources << /Font << /F1 4 0 R >> >> >>", font,
            Stream("BT /F1 24 Tf 100 500 Td (SExyS) Tj 0 -200 Td (xCy) Tj ET"u8.ToArray()), .. more
        ]
    );

    private static async Task<List<PdfObject>> RedactAsync(byte[] source)
    {
        await using var doc = await LoadAsync(source, Ct);
        await new Redactor().RedactAsync(doc, [new RedactionRegion(1, 90, 480, 200, 40)], Ct);
        using var ms = new MemoryStream();
        await Processor.SaveAsync(doc, ms, cancellationToken: Ct);
        await using var saved = await LoadAsync(ms.ToArray(), Ct);
        return [.. ((PdfDocumentAdapter)saved).Core.CollectObjects().Select(static o => o.Value)];
    }

    private static PdfDictionary Dictionary(List<PdfObject> objects, string type) => objects.OfType<PdfDictionary>().Single(d => d.GetName("Type") == type);

    private static byte[] Marked(List<PdfObject> objects, string marker) =>
        StreamFilters.Decode(objects.OfType<PdfStream>().Single(s => s.Dictionary["Marker"] is PdfName n && n.Value == marker)).ToArray();

    private static string Descriptor(string program, string more = "") => $"<< /Type /FontDescriptor /FontName /ABCDEF+Tiny /Flags 4 {program} {more} >>";

    [Fact]
    public async Task CffFont_LosesOutlinesNamesAndCodes()
    {
        var objects = await RedactAsync(
            Pdf(
                $"<< /Type /Font /Subtype /Type1 /BaseFont /ABCDEF+Tiny /FirstChar 67 /LastChar 121 /Widths [{string.Join(' ', Enumerable.Range(67, 55))}] /FontDescriptor 6 0 R /ToUnicode 8 0 R" +
                " /Encoding << /Type /Encoding /Differences [67 /C 69 /E 83 /S 120 /x /y] >> >>",
                Descriptor("/FontFile3 7 0 R", "/CharSet (/S/E/C/x/y)"),
                Stream(Convert.FromBase64String(Cff), "/Subtype /Type1C /Marker /P"),
                Stream("1 begincodespacerange <00> <FF> endcodespacerange 5 beginbfchar <43> <0043> <45> <0045> <53> <0053> <78> <0078> <79> <0079> endbfchar"u8.ToArray(), "/Marker /U")
            )
        );

        var before = CffFont.TryRead(Convert.FromBase64String(Cff)).ShouldNotBeNull();
        before.Name(8).ShouldBe("secretname");
        var data = Marked(objects, "P");
        var after = CffFont.TryRead(data).ShouldNotBeNull();
        Enumerable.Range(0, after.GlyphCount).Select(after.Name).ShouldBe([".notdef", ".notdef", ".notdef", "C", ".notdef", ".notdef", "x", "y", ".notdef"]);
        Encoding.Latin1.GetString(data).ShouldNotContain("secretname");
        // The box of S is 123 units wide, which only its subroutine says: 247 15 is 123, and 6 is hlineto.
        Convert.FromBase64String(Cff).AsSpan().IndexOf(new byte[] { 247, 15, 6 }).ShouldBeGreaterThan(0);
        data.AsSpan().IndexOf(new byte[] { 247, 15, 6 }).ShouldBe(-1);

        var font = Dictionary(objects, "Font");
        font["Widths"].ShouldBeOfType<PdfArray>().Elements.Select(static w => ((PdfInteger)w).Value).Where(static w => w > 0).ShouldBe([67, 120, 121]);
        ((PdfDictionary)font["Encoding"]!)["Differences"].ShouldBeOfType<PdfArray>().Elements.OfType<PdfName>().Select(static n => n.Value).ShouldBe(["C", "x", "y"]);
        Dictionary(objects, "FontDescriptor")["CharSet"].ShouldBeOfType<PdfString>().ToText().ShouldBe("/C/x/y");
        CMap.ReadToUnicode(Marked(objects, "U")).OrderBy(static t => t.Key).Select(static t => t.Value).ShouldBe(["C", "x", "y"]);
    }

    [Fact]
    public async Task Type1Font_LosesOutlinesAndNames()
    {
        var objects = await RedactAsync(
            Pdf(
                "<< /Type /Font /Subtype /Type1 /BaseFont /ABCDEF+Tiny /FontDescriptor 6 0 R /Encoding /WinAnsiEncoding >>",
                Descriptor("/FontFile 7 0 R"),
                Stream(Convert.FromBase64String(Type1), "/Length1 1 /Length2 1 /Length3 1 /Marker /P")
            )
        );

        Type1Font.TryRead(Convert.FromBase64String(Type1)).ShouldNotBeNull().GlyphNames.Count.ShouldBe(8);
        var data = Marked(objects, "P");
        Type1Font.TryRead(data).ShouldNotBeNull().GlyphNames.ShouldBe([".notdef", "C", "x", "y"]);
        Encoding.Latin1.GetString(data).ShouldNotContain("/S put");

        var program = objects.OfType<PdfStream>().Single(static s => s.Dictionary["Marker"] is PdfName).Dictionary;
        new[] { "Length1", "Length2", "Length3" }.Sum(k => ((PdfInteger)program[k]!).Value).ShouldBe(data.Length);
    }

    [Fact]
    public async Task Type3Font_LosesTheProcedures()
    {
        var objects = await RedactAsync(
            Pdf(
                $"<< /Type /Font /Subtype /Type3 /FontBBox [0 0 1000 1000] /FontMatrix [0.001 0 0 0.001 0 0] /FirstChar 0 /LastChar 255 /Widths [{string.Join(' ', Enumerable.Repeat("500", 256))}]" +
                " /Encoding << /Type /Encoding /Differences [67 /C 69 /E 83 /S 120 /x /y] >> /CharProcs << /C 6 0 R /E 7 0 R /S 8 0 R /x 6 0 R /y 6 0 R >> /Resources << >> >>",
                Stream("500 0 d0 0 0 100 100 re f"u8.ToArray()),
                Stream("500 0 d0 0 0 222 222 re f"u8.ToArray()),
                Stream("500 0 d0 0 0 333 333 re f"u8.ToArray())
            )
        );

        ((PdfDictionary)Dictionary(objects, "Font")["CharProcs"]!).Entries.Keys.Order().ShouldBe(["C", "x", "y"]);
        objects.OfType<PdfStream>().Select(static s => Encoding.Latin1.GetString(StreamFilters.Decode(s).Span)).Any(static s => s.Contains("222 re") || s.Contains("333 re")).ShouldBeFalse();
    }

    // §9.6.6.1, Table 114: without /Encoding, the table inside the font program counts.
    [Fact]
    public async Task BuiltInEncodingOfACffFont_GivesTheText()
    {
        await using var doc = await LoadAsync(
            RawPdfBuilder.Build(
                [
                    "<< /Type /Catalog /Pages 2 0 R >>", "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
                    "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 400 600] /Contents 5 0 R /Resources << /Font << /F1 4 0 R >> >> >>",
                    "<< /Type /Font /Subtype /Type1 /BaseFont /ABCDEF+Tiny /FontDescriptor 6 0 R >>",
                    Stream([.. "BT /F1 24 Tf 100 500 Td <010203> Tj ET"u8]), Descriptor("/FontFile3 7 0 R"), Stream(Convert.FromBase64String(CffWithEncoding), "/Subtype /Type1C")
                ]
            ),
            Ct
        );

        doc.Pages[1].ExtractText().ShouldBe("SEC");
    }

    // A hole in a complete font would tell which letters were removed.
    [Fact]
    public async Task CompleteFont_StaysAsItIs()
    {
        var objects = await RedactAsync(
            Pdf(
                "<< /Type /Font /Subtype /Type1 /BaseFont /Tiny /FontDescriptor 6 0 R /Encoding /WinAnsiEncoding >>",
                "<< /Type /FontDescriptor /FontName /Tiny /Flags 32 /FontFile3 7 0 R >>",
                Stream(Convert.FromBase64String(Cff), "/Subtype /Type1C /Marker /P")
            )
        );

        Marked(objects, "P").ShouldBe(Convert.FromBase64String(Cff));
    }

    [Fact]
    public async Task DamagedSubsetFont_StopsTheOperation()
    {
        var pdf = Pdf("<< /Type /Font /Subtype /Type1 /BaseFont /ABCDEF+Tiny /FontDescriptor 6 0 R >>", Descriptor("/FontFile3 7 0 R"), Stream("no font"u8.ToArray(), "/Subtype /Type1C"));

        (await Should.ThrowAsync<PdfException>(() => RedactAsync(pdf))).Message.ShouldContain("ABCDEF+Tiny");
    }

    // ── SubsetFontsAsync ──────────────────────────────────────────────────────────

    private static async Task<List<PdfObject>> SubsetAsync(byte[] source)
    {
        await using var doc = await LoadAsync(source, Ct);
        await Processor.SubsetFontsAsync(doc, Ct);
        using var ms = new MemoryStream();
        await Processor.SaveAsync(doc, ms, cancellationToken: Ct);
        await using var saved = await LoadAsync(ms.ToArray(), Ct);
        return [.. ((PdfDocumentAdapter)saved).Core.CollectObjects().Select(static o => o.Value)];
    }

    private static string Name(List<PdfObject> objects, string type, string key) => Dictionary(objects, type).GetName(key).ShouldNotBeNull();

    // §9.6.4: the name of a subset begins with six capital letters and a plus sign.
    [Fact]
    public async Task Subset_CffFont_KeepsTheShownOutlinesOnly()
    {
        var objects = await SubsetAsync(
            Pdf(
                "<< /Type /Font /Subtype /Type1 /BaseFont /Tiny /FontDescriptor 6 0 R /Encoding /WinAnsiEncoding >>",
                "<< /Type /FontDescriptor /FontName /Tiny /Flags 32 /CharSet (/S/E/C/R/T/x/y) /FontFile3 7 0 R >>",
                Stream(Convert.FromBase64String(Cff), "/Subtype /Type1C /Marker /P")
            )
        );

        var after = CffFont.TryRead(Marked(objects, "P")).ShouldNotBeNull();
        Enumerable.Range(1, 8).Select(after.HasOutline).ShouldBe([true, true, true, false, false, true, true, false]);
        Name(objects, "Font", "BaseFont").ShouldMatch("^[A-Z]{6}\\+Tiny$");
        Name(objects, "FontDescriptor", "FontName").ShouldBe(Name(objects, "Font", "BaseFont"));
        Dictionary(objects, "FontDescriptor")["CharSet"].ShouldBeOfType<PdfString>().ToText().ShouldBe("/C/E/S/x/y");
    }

    [Fact]
    public async Task Subset_Type1Font_KeepsTheShownGlyphsOnly()
    {
        var objects = await SubsetAsync(
            Pdf(
                "<< /Type /Font /Subtype /Type1 /BaseFont /ABCDEF+Tiny /FontDescriptor 6 0 R /Encoding /WinAnsiEncoding >>",
                Descriptor("/FontFile 7 0 R"),
                Stream(Convert.FromBase64String(Type1), "/Length1 1 /Length2 1 /Length3 1 /Marker /P")
            )
        );

        var data = Marked(objects, "P");
        Type1Font.TryRead(data).ShouldNotBeNull().GlyphNames.ShouldBe([".notdef", "S", "E", "C", "x", "y"]);
        var program = objects.OfType<PdfStream>().Single(static s => s.Dictionary["Marker"] is PdfName).Dictionary;
        new[] { "Length1", "Length2", "Length3" }.Sum(k => ((PdfInteger)program[k]!).Value).ShouldBe(data.Length);
        // A name that has its six letters already keeps them.
        Name(objects, "Font", "BaseFont").ShouldBe("ABCDEF+Tiny");
        Name(objects, "FontDescriptor", "FontName").ShouldBe("ABCDEF+Tiny");
    }

    // §9.7.4.2: in a CID-keyed CFF font, the charset says which glyph belongs to a CID.
    [Fact]
    public async Task Subset_CidKeyedCffFont_KeepsTheShownCidOnly()
    {
        var objects = await SubsetAsync(
            RawPdfBuilder.Build(
                [
                    "<< /Type /Catalog /Pages 2 0 R >>", "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
                    "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 400 600] /Contents 5 0 R /Resources << /Font << /F1 4 0 R >> >> >>",
                    "<< /Type /Font /Subtype /Type0 /BaseFont /Tiny /Encoding /Identity-H /DescendantFonts [8 0 R] >>",
                    Stream([.. "BT /F1 24 Tf 100 500 Td <0014> Tj ET"u8]),
                    "<< /Type /FontDescriptor /FontName /Tiny /Flags 4 /FontFile3 7 0 R >>",
                    // In hexadecimal, so that the smaller program is also the shorter stream; the font is tiny.
                    Stream(Encoding.ASCII.GetBytes(Convert.ToHexString(Convert.FromBase64String(CidCff))), "/Subtype /CIDFontType0C /Filter /ASCIIHexDecode /Marker /P"),
                    "<< /Type /Font /Subtype /CIDFontType0 /BaseFont /Tiny /CIDSystemInfo << /Registry (Adobe) /Ordering (Identity) /Supplement 0 >> /FontDescriptor 6 0 R >>"
                ]
            )
        );

        var before = CffFont.TryRead(Convert.FromBase64String(CidCff)).ShouldNotBeNull();
        before.IsCid.ShouldBeTrue();
        Enumerable.Range(1, 2).Select(before.HasOutline).ShouldBe([true, true]);
        var after = CffFont.TryRead(Marked(objects, "P")).ShouldNotBeNull();
        // A removed glyph loses its CID too.
        Enumerable.Range(1, 2).Select(after.Cid).ShouldBe([0, 20]);
        Enumerable.Range(1, 2).Select(after.HasOutline).ShouldBe([false, true]);
        objects.OfType<PdfDictionary>().Where(static d => d.GetName("Type") == "Font").Select(static d => d.GetName("BaseFont"))
            .Distinct().ShouldHaveSingleItem().ShouldNotBeNull().ShouldMatch("^[A-Z]{6}\\+Tiny$");
    }

    // §12.7.3.3: a form types with the fonts of its /DR, or with those that /DA names.
    [Theory]
    [InlineData("/DR << /Font << /Helv 4 0 R >> >>", "", "")]
    [InlineData("", "/Helv 12 Tf 0 g", "/Helv 4 0 R")]
    public async Task Subset_FontOfAForm_StaysComplete(string resources, string appearance, string appearanceFont)
    {
        var objects = await SubsetAsync(
            RawPdfBuilder.Build(
                [
                    $"<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [8 0 R] {resources} >> >>", "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
                    "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 400 600] /Contents 5 0 R /Annots [8 0 R] /Resources << /Font << /F1 4 0 R >> >> >>",
                    "<< /Type /Font /Subtype /Type1 /BaseFont /Tiny /FontDescriptor 6 0 R /Encoding /WinAnsiEncoding >>",
                    Stream([.. "BT /F1 24 Tf 100 500 Td (S) Tj ET"u8]),
                    "<< /Type /FontDescriptor /FontName /Tiny /Flags 32 /FontFile3 7 0 R >>",
                    Stream(Convert.FromBase64String(Cff), "/Subtype /Type1C /Marker /P"),
                    $"<< /Type /Annot /Subtype /Widget /FT /Tx /T (a) /Rect [0 0 100 20] /DA ({appearance}) /AP << /N 9 0 R >> >>",
                    $"<< /Type /XObject /Subtype /Form /BBox [0 0 100 20] /Resources << /Font << {appearanceFont} >> >> /Length 0 >>\nstream\n\nendstream"
                ]
            )
        );

        Marked(objects, "P").ShouldBe(Convert.FromBase64String(Cff));
        Name(objects, "Font", "BaseFont").ShouldBe("Tiny");
    }

    // §12.5.6.6: the text of a free text annotation is typed anew with the font that its /DA names.
    [Fact]
    public async Task Subset_FontOfAFreeTextAnnotation_StaysComplete()
    {
        var objects = await SubsetAsync(
            RawPdfBuilder.Build(
                [
                    "<< /Type /Catalog /Pages 2 0 R >>", "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
                    "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 400 600] /Annots [<< /Type /Annot /Subtype /FreeText /Rect [0 0 100 20] /Contents (S) /DA (/Helv 12 Tf 0 g) /AP << /N 7 0 R >> >>] >>",
                    "<< /Type /Font /Subtype /Type1 /BaseFont /Tiny /FontDescriptor 5 0 R /Encoding /WinAnsiEncoding >>",
                    "<< /Type /FontDescriptor /FontName /Tiny /Flags 32 /FontFile3 6 0 R >>",
                    Stream(Convert.FromBase64String(Cff), "/Subtype /Type1C /Marker /P"),
                    Stream([.. "BT /Helv 12 Tf 5 5 Td (S) Tj ET"u8], "/Type /XObject /Subtype /Form /BBox [0 0 100 20] /Resources << /Font << /Helv 4 0 R >> >>")
                ]
            )
        );

        Marked(objects, "P").ShouldBe(Convert.FromBase64String(Cff));
        Name(objects, "Font", "BaseFont").ShouldBe("Tiny");
    }

    // §9.6.5: without resources of its own, a Type 3 font takes those of the page that uses it.
    [Fact]
    public async Task Subset_TextOfAType3FontWithoutResources_KeepsItsGlyphs()
    {
        var objects = await SubsetAsync(
            RawPdfBuilder.Build(
                [
                    "<< /Type /Catalog /Pages 2 0 R >>", "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
                    "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 400 600] /Contents 5 0 R /Resources << /Font << /F1 4 0 R /T 8 0 R >> >> >>",
                    "<< /Type /Font /Subtype /Type1 /BaseFont /Tiny /FontDescriptor 6 0 R /Encoding /WinAnsiEncoding >>",
                    Stream([.. "BT /F1 24 Tf 100 500 Td (S) Tj /T 24 Tf (a) Tj ET"u8]),
                    "<< /Type /FontDescriptor /FontName /Tiny /Flags 32 /FontFile3 7 0 R >>",
                    Stream(Convert.FromBase64String(Cff), "/Subtype /Type1C /Marker /P"),
                    "<< /Type /Font /Subtype /Type3 /FontBBox [0 0 1 1] /FontMatrix [1 0 0 1 0 0] /FirstChar 97 /LastChar 97 /Widths [1] /Encoding << /Differences [97 /a] >> /CharProcs << /a 9 0 R >> >>",
                    Stream([.. "1 0 d0 BT /F1 1 Tf (R) Tj ET"u8])
                ]
            )
        );

        var after = CffFont.TryRead(Marked(objects, "P")).ShouldNotBeNull();
        Enumerable.Range(1, 8).Select(after.HasOutline).ShouldBe([true, false, false, true, false, false, false, false]);
    }

    // §12.7.6: a template is a hidden page, which a script can add to the document later.
    [Fact]
    public async Task Subset_TextOfATemplate_KeepsItsGlyphs()
    {
        var objects = await SubsetAsync(
            RawPdfBuilder.Build(
                [
                    "<< /Type /Catalog /Pages 2 0 R /Names << /Templates << /Names [(T) 8 0 R] >> >> >>", "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
                    "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 400 600] /Contents 5 0 R /Resources << /Font << /F1 4 0 R >> >> >>",
                    "<< /Type /Font /Subtype /Type1 /BaseFont /Tiny /FontDescriptor 6 0 R /Encoding /WinAnsiEncoding >>",
                    Stream([.. "BT /F1 24 Tf 100 500 Td (S) Tj ET"u8]),
                    "<< /Type /FontDescriptor /FontName /Tiny /Flags 32 /FontFile3 7 0 R >>",
                    Stream(Convert.FromBase64String(Cff), "/Subtype /Type1C /Marker /P"),
                    "<< /Type /Template /MediaBox [0 0 400 600] /Contents 9 0 R /Resources << /Font << /F1 4 0 R >> >> >>",
                    Stream([.. "BT /F1 24 Tf 100 500 Td (R) Tj ET"u8])
                ]
            )
        );

        var after = CffFont.TryRead(Marked(objects, "P")).ShouldNotBeNull();
        Enumerable.Range(1, 8).Select(after.HasOutline).ShouldBe([true, false, false, true, false, false, false, false]);
    }

    [Theory]
    [InlineData("")]
    [InlineData("/Filter /NoSuchDecode")]
    public async Task Subset_UnreadableFont_StaysAsItIs(string filter)
    {
        var objects = await SubsetAsync(
            Pdf("<< /Type /Font /Subtype /Type1 /BaseFont /Tiny /FontDescriptor 6 0 R >>", Descriptor("/FontFile3 7 0 R"), Stream("no font"u8.ToArray(), $"/Subtype /Type1C {filter}"))
        );

        Encoding.Latin1.GetString(objects.OfType<PdfStream>().Single(static s => s.Dictionary.GetName("Subtype") == "Type1C").Data.Span).ShouldBe("no font");
        Name(objects, "Font", "BaseFont").ShouldBe("Tiny");
    }
}
