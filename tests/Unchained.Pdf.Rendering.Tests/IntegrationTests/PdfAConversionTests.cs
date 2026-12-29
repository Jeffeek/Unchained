using System.Text;
using Shouldly;
using Unchained.Drawing.Primitives.Fonts;
using Unchained.Pdf.Abstractions;
using Unchained.Pdf.Content;
using Unchained.Pdf.Core;
using Unchained.Pdf.Engine;
using Unchained.Pdf.Engine.PageResources;
using Unchained.Pdf.Models;
using Unchained.Pdf.Rendering.Tests.Helpers;
using Unchained.Pdf.Tests.Shared;
using Xunit;

namespace Unchained.Pdf.Rendering.Tests.IntegrationTests;

/// <summary>What a conversion to PDF/A changes (ISO 19005-1 and 19005-2). veraPDF accepts files that are converted this way.</summary>
public sealed class PdfAConversionTests : RendererTestBase
{
    private static readonly DocumentProcessor Converter = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Stream(string data, string entries = "") => $"<< {entries} /Length {data.Length} >>\nstream\n{data}\nendstream";

    // Object 4 is the content; "resources" and the objects from 5 on belong to the test.
    private static byte[] Page(string content, string resources, params string[] more) => Page(content, resources, string.Empty, more);

    private static byte[] Page(string content, string resources, string entries, string[] more) => RawPdfBuilder.Build(
        ["<< /Type /Catalog /Pages 2 0 R >>", "<< /Type /Pages /Kids [3 0 R] /Count 1 >>", $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 100] /Contents 4 0 R /Resources << {resources} >> {entries} >>", Stream(content), .. more]
    );

    private static async Task<(PdfAValidationResult Report, PdfDocumentAdapter Doc)> ConvertAsync(byte[] pdf, PdfAConversionOptions options)
    {
        await using var doc = await LoadAsync(pdf, Ct);
        using var output = new MemoryStream();
        var report = await Converter.ConvertToPdfAWithReportAsync(doc, output, options, Ct);
        return (report, (PdfDocumentAdapter)await LoadAsync(output.ToArray(), Ct));
    }

    private static PdfAConversionOptions With(PdfAProfile profile, Action<string>? asked = null) => new(profile)
    {
        FindFont = name =>
        {
            asked?.Invoke(name);
            return LoadDejaVuSansRegular();
        }
    };

    // The codes, the widths and the text stay; the font file has the widths of the document.
    [Theory, InlineData(PdfAProfile.PdfA1B), InlineData(PdfAProfile.PdfA2B), InlineData(PdfAProfile.PdfA2U)]
    public async Task SimpleFont_IsEmbeddedWithTheWidthsOfTheDocument(PdfAProfile profile)
    {
        const string content = "BT /F 20 Tf 10 50 Td (W\\344i A) Tj ET";
        var pdf = Page(content, "/Font << /F 5 0 R >>", "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica-Bold /Encoding << /Type /Encoding /BaseEncoding /WinAnsiEncoding /Differences [65 /Omega] >> >>");
        string? asked = null;
        var (report, doc) = await ConvertAsync(pdf, With(profile, name => asked = name));
        await using var _ = doc;
        await using var before = await LoadAsync(pdf, Ct);

        report.Errors.ShouldBeEmpty();
        asked.ShouldBe("Helvetica-Bold");
        doc.Pages[1].ExtractText().ShouldBe("Wäi Ω");
        doc.Pages[1].GetTextSpans().Select(static s => (s.X, s.Y, s.Width)).ShouldBe(before.Pages[1].GetTextSpans().Select(static s => (s.X, s.Y, s.Width)));

        var font = doc.Core.ResolveDict(doc.Core.ResolveDict(doc.Core.ResolveDict(doc.Core.GetPage(1)["Resources"])!["Font"])!["F"])!;
        font["Encoding"].ShouldBeNull(); // §6.3.7: a symbolic font finds its glyphs with its own table
        var program = SfntFont.TryRead(doc.Core.DecodeStream(doc.Core.ResolveStream(FontGlyphs.Descriptor(doc.Core, font)!["FontFile2"])!).ToArray())!;
        var map = program.Maps.ShouldHaveSingleItem();
        (map.Platform, map.Encoding).ShouldBe((3, 0));
        var full = SfntFont.TryRead(LoadDejaVuSansRegular())!.Maps.First(static m => m.Platform == 3).Glyphs;
        map.Glyphs[0xF041].ShouldBe(full['Ω']);
        program.Advance(full['W']).ShouldBe(0.944, 0.001); // Helvetica-Bold; DejaVu Sans has 0.989
    }

    [Theory, InlineData(PdfAProfile.PdfA1B), InlineData(PdfAProfile.PdfA2B)]
    public async Task CompositeFont_IsEmbeddedWithItsCodes(PdfAProfile profile)
    {
        // "Идт" as the codes 0001, 0002 and 0003, which only /ToUnicode explains.
        var toUnicode = Encoding.Latin1.GetString(FontCleaner.WriteToUnicode([(1, 2, "И"), (2, 2, "д"), (3, 2, "т")]));
        var pdf = Page(
            "BT /F 20 Tf 10 50 Td <000100020003> Tj ET",
            "/Font << /F 5 0 R >>",
            "<< /Type /Font /Subtype /Type0 /BaseFont /Missing /Encoding /Identity-H /DescendantFonts [6 0 R] /ToUnicode 7 0 R >>",
            "<< /Type /Font /Subtype /CIDFontType2 /BaseFont /Missing /CIDSystemInfo << /Registry (Adobe) /Ordering (Identity) /Supplement 0 >> /DW 500 /W [1 [700 650]] /FontDescriptor 8 0 R >>",
            Stream(toUnicode),
            "<< /Type /FontDescriptor /FontName /Missing /Flags 4 /FontBBox [0 0 1000 1000] /ItalicAngle 0 /Ascent 800 /Descent -200 /CapHeight 700 /StemV 80 >>"
        );
        var (report, doc) = await ConvertAsync(pdf, With(profile));
        await using var _ = doc;
        report.Errors.ShouldBeEmpty();
        doc.Pages[1].ExtractText().ShouldBe("Идт");
        ((double)doc.Pages[1].GetTextSpans().Sum(static s => s.Width)).ShouldBe(20 * 1.85, 0.05);
    }

    [Fact]
    public async Task FontWithoutAllCharacters_IsNotUsed_AndReported()
    {
        var pdf = Page("BT /F 20 Tf 10 50 Td (A) Tj ET", "/Font << /F 5 0 R >>", "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding << /Differences [65 /uni4E00] >> >>");
        var (report, doc) = await ConvertAsync(pdf, With(PdfAProfile.PdfA2B));
        await using var _ = doc;
        report.Errors.ShouldHaveSingleItem().RuleId.ShouldBe("6.3.3");
        await Should.ThrowAsync<ArgumentException>(() => ConvertAsync(pdf, new PdfAConversionOptions { FindFont = static _ => "no font"u8.ToArray() }));
    }

    [Fact]
    public async Task FontInsideTheResources_IsEmbedded()
    {
        var pdf = Page("BT /F 20 Tf 10 50 Td (Inside) Tj ET", "/Font << /F << /Type /Font /Subtype /Type1 /BaseFont /Helvetica >> >>");
        var (without, other) = await ConvertAsync(pdf, new PdfAConversionOptions());
        await using var __ = other;
        without.Errors.ShouldHaveSingleItem().RuleId.ShouldBe("6.3.3");

        var (report, doc) = await ConvertAsync(pdf, With(PdfAProfile.PdfA1B));
        await using var _ = doc;
        report.Errors.ShouldBeEmpty();
        doc.Pages[1].ExtractText().ShouldBe("Inside");
    }

    [Fact]
    public void SrgbProfile_MeansSrgb()
    {
        var data = SrgbProfile.Create();
        var profile = IccProfile.TryRead(new PdfStream(new PdfDictionary(), data), () => data).ShouldNotBeNull();
        profile.Components.ShouldBe(3);
        profile.IsPlain.ShouldBeTrue();
        data[8].ShouldBe((byte)2); // §6.2.3.2: PDF 1.4 knows version 2
    }

    [Fact]
    public async Task OutputIntent_IsAdded_AndOneThatExistsStays()
    {
        var (report, doc) = await ConvertAsync(Page("1 0 0 rg 0 0 50 50 re f", string.Empty), new PdfAConversionOptions());
        await using var _ = doc;
        report.Errors.ShouldBeEmpty();

        using var again = new MemoryStream();
        await Converter.ConvertToPdfAAsync(doc, again, cancellationToken: Ct);
        await using var twice = (PdfDocumentAdapter)await LoadAsync(again.ToArray(), Ct);
        twice.Core.ResolveAny(twice.Core.Catalog["OutputIntents"]).ShouldBeOfType<PdfArray>().Count.ShouldBe(1);

        // One file cannot use both kinds of device colour (§6.2.3.3).
        var (cmyk, other) = await ConvertAsync(Page("1 0 0 0 k 0 0 50 50 re f", string.Empty), new PdfAConversionOptions());
        await using var __ = other;
        cmyk.Errors.ShouldHaveSingleItem().RuleId.ShouldBe("6.2.3.3");
    }

    // ── Transparency in PDF/A-1 (§6.4) ────────────────────────────────────────

    private const string Group = "/Group << /Type /Group /S /Transparency /CS /DeviceRGB >>";

    private static string Image(string mask) => Stream("\x10\x20", $"/Type /XObject /Subtype /Image /Width 2 /Height 1 /BitsPerComponent 8 /ColorSpace /DeviceGray {mask}");

    [
        Theory,
        InlineData("\xFF\xFF", 0, true), // opaque
        InlineData("\xFF\x00", 0b0100_0000, true), // the right pixel is hidden
        InlineData("\xFF\x80", null, false)
    ]
    public async Task SoftMask_IsRemovedWhenItIsNoMoreThanAnExplicitMask(string alpha, int? hidden, bool isFixed)
    {
        var pdf = Page("100 0 0 100 0 0 cm /I Do", "/XObject << /I 5 0 R >>", Group, [Image("/SMask 6 0 R"), Image(string.Empty).Replace("\x10\x20", alpha)]);
        var (report, doc) = await ConvertAsync(pdf, new PdfAConversionOptions());
        await using var _ = doc;
        report.IsConformant.ShouldBe(isFixed);
        doc.Core.GetPage(1)["Group"].ShouldBe(isFixed ? null : doc.Core.GetPage(1)["Group"]);

        var image = doc.Core.ResolveStream(doc.Core.ResolveDict(doc.Core.ResolveDict(doc.Core.GetPage(1)["Resources"])!["XObject"])!["I"])!;
        (image.Dictionary["SMask"] is null).ShouldBe(isFixed);
        if (hidden is > 0)
            doc.Core.DecodeStream(doc.Core.ResolveStream(image.Dictionary["Mask"])!).ToArray().ShouldBe([(byte)hidden]);
        else
            image.Dictionary["Mask"].ShouldBeNull();

        // PDF/A-2 allows all of it, so nothing changes there.
        var (later, second) = await ConvertAsync(pdf, new PdfAConversionOptions(PdfAProfile.PdfA2B));
        await using var __ = second;
        later.Errors.ShouldBeEmpty();
        second.Core.GetPage(1)["Group"].ShouldNotBeNull();
    }

    [Theory, InlineData("/ca .5"), InlineData("/BM /Multiply"), InlineData("/CA 0"), InlineData("/SMask << /S /Alpha /G 6 0 R >>")]
    public async Task VisibleTransparency_StaysAndIsReported(string state)
    {
        var pdf = Page("/G gs 0 0 50 50 re f", $"/ExtGState << /G << {state} >> >>", Group, ["null", Stream("0 0 9 9 re f", "/Type /XObject /Subtype /Form /BBox [0 0 9 9]")]);
        var (report, doc) = await ConvertAsync(pdf, new PdfAConversionOptions());
        await using var _ = doc;
        report.Errors.ShouldAllBe(static e => e.RuleId == "6.4");
        report.Errors.ShouldNotBeEmpty();
    }

    // ── Other entries ─────────────────────────────────────────────────────────

    [Fact]
    public async Task Info_AndMetadata_SayTheSame()
    {
        const string xmp = "<x:xmpmeta xmlns:x='adobe:ns:meta/'><rdf:RDF xmlns:rdf='http://www.w3.org/1999/02/22-rdf-syntax-ns#'><rdf:Description rdf:about='' xmlns:xmp='http://ns.adobe.com/xap/1.0/' xmp:CreatorTool='Old'/></rdf:RDF></x:xmpmeta>";
        var pdf = RawPdfBuilder.Build(
            [
                "<< /Type /Catalog /Pages 2 0 R /Metadata 4 0 R >>", "<< /Type /Pages /Kids [3 0 R] /Count 1 >>", "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 9 9] >>",
                Stream(xmp, "/Type /Metadata /Subtype /XML"), "<< /Title (A & B ) /Author (Me) /Creator (New) /CreationDate (D:20260102030405+01'30') >>"
            ]
        );
        pdf = Encoding.Latin1.GetBytes(Encoding.Latin1.GetString(pdf).Replace("/Root 1 0 R", "/Root 1 0 R /Info 5 0 R"));
        var (report, doc) = await ConvertAsync(pdf, new PdfAConversionOptions());
        await using var _ = doc;
        report.Errors.ShouldBeEmpty();
        var text = Encoding.UTF8.GetString(doc.Core.DecodeStream(doc.Core.ResolveStream(doc.Core.Catalog["Metadata"])!).Span);
        text.ShouldContain("2026-01-02T03:04:05+01:30");
        text.ShouldNotContain("Old");
        (await Converter.ValidatePdfAAsync(Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(doc.Bytes.Span)), cancellationToken: Ct)).ShouldNotBeNull();
    }

    [Fact]
    public async Task Annotation_GetsItsLook_AndLosesTheOthers()
    {
        var pdf = Page(
            string.Empty,
            string.Empty,
            "/Annots [5 0 R << /Type /Annot /Subtype /Square /Rect [10 10 50 50] /C [1 0 0] >>]",
            ["<< /Type /Annot /Subtype /Stamp /Rect [60 10 90 50] /AP << /N 6 0 R /D 6 0 R /R 6 0 R >> >>", Stream("0 0 9 9 re f", "/Type /XObject /Subtype /Form /BBox [0 0 9 9]")]
        );
        var (report, doc) = await ConvertAsync(pdf, new PdfAConversionOptions(PdfAProfile.PdfA2B));
        await using var _ = doc;
        report.Errors.ShouldBeEmpty();
        foreach (var annotation in doc.Core.ResolveAnnots(doc.Core.GetPage(1))!.Elements.Select(doc.Core.ResolveDict))
        {
            annotation!["F"].ReadInt().ShouldBe(4);
            doc.Core.ResolveDict(annotation["AP"])!.Entries.ShouldHaveSingleItem().Key.ShouldBe("N");
        }
    }

    // A viewer fits /BBox into /Rect (ISO 32000-1 §12.5.5); the added look must end up where the annotation is.
    [
        Theory,
        InlineData("/Subtype /Square /Rect [10 10 50 50]", 10, 10, 50, 50),
        InlineData("/Subtype /Highlight /Rect [20 20 30 30] /QuadPoints [10 40 90 40 10 20 90 20]", 5, 15, 95, 45)
    ]
    public async Task AddedLook_IsNotScaled(string annotation, double left, double bottom, double right, double top)
    {
        var pdf = Page(string.Empty, string.Empty, $"/Annots [<< /Type /Annot {annotation} /C [1 0 0] >>]", []);
        var (_, doc) = await ConvertAsync(pdf, new PdfAConversionOptions(PdfAProfile.PdfA2B));
        await using var __ = doc;
        var fixedOne = doc.Core.ResolveDict(doc.Core.ResolveAnnots(doc.Core.GetPage(1))![0])!;
        var form = doc.Core.ResolveStream(AnnotationAppearance.GetNormal(doc.Core, fixedOne))!;
        var rect = AnnotationAppearance.GetRect(doc.Core, fixedOne)!;
        rect.ShouldBe([left, bottom, right, top]);
        AnnotationAppearance.GetPlacement(form, rect).ShouldBe([1, 0, 0, 1, 0, 0]);
    }

    [Fact]
    public async Task Lzw_IsReplaced()
    {
        // "-----A---B" (ISO 32000-1 §7.4.4.2, example 1).
        var pdf = Page(string.Empty, string.Empty, string.Empty, []);
        pdf = Encoding.Latin1.GetBytes(Encoding.Latin1.GetString(pdf).Replace("<<  /Length 0 >>\nstream\n\n", "<< /Filter [/ASCIIHexDecode /LZWDecode] /Length 19 >>\nstream\n800B6050220C0C8501>\n"));
        var (report, doc) = await ConvertAsync(pdf, new PdfAConversionOptions());
        await using var _ = doc;
        report.Errors.ShouldBeEmpty();
        Encoding.Latin1.GetString(doc.Core.DecodeStream(doc.Core.ResolveStream(doc.Core.GetPage(1)["Contents"])!).Span).ShouldBe("-----A---B");
    }
}
