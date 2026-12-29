using System.Text;
using Shouldly;
using Unchained.Drawing.Decoders;
using Unchained.Drawing.Primitives.Fonts;
using Unchained.Pdf.Abstractions;
using Unchained.Pdf.Content;
using Unchained.Pdf.Core;
using Unchained.Pdf.Engine;
using Unchained.Pdf.Engine.PageResources;
using Unchained.Pdf.Models;
using Unchained.Pdf.Rendering.Abstractions;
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

        // One file cannot use both kinds of device colour (§6.2.3.3); with a CMYK profile the RGB ones are only reported.
        var (cmyk, other) = await ConvertAsync(Page("1 0 0 rg 0 0 50 50 re f", string.Empty), new PdfAConversionOptions { OutputProfile = CmykProfile() });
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

    // ── DeviceCMYK (§6.2.3.3) ─────────────────────────────────────────────────

    // Two points per ink. Paper is L* 100, cyan alone L* 50, and any black L* 0; a* and b* are 0 at 128.
    private static byte[] CmykProfile()
    {
        var line = Enumerable.Range(0, 256).Select(static i => (byte)i).ToArray();
        var grid = Enumerable.Range(0, 16).SelectMany(static i => new byte[] { (i & 1) != 0 ? (byte)0 : (i & 8) != 0 ? (byte)128 : (byte)255, 128, 128 });
        byte[] table = [.. "mft1\0\0\0\0"u8, 4, 3, 2, 0, .. new byte[36], .. line, .. line, .. line, .. line, .. grid, .. line, .. line, .. line];
        return Encoding.Latin1.GetBytes(ImagingModelTests.Profile("CMYK", "Lab ", ("A2B0", table)));
    }

    private static string Content(PdfDocumentAdapter doc, int page = 1) =>
        Encoding.Latin1.GetString(PageContentReader.DecodeContents(doc.Core, doc.Core.GetPage(page)["Contents"]!).Span);

    private static PdfDictionary Resources(PdfDocumentAdapter doc, string category) =>
        doc.Core.ResolveDict(doc.Core.ResolveDict(doc.Core.GetPage(1)["Resources"])![category])!;

    private static byte[] Decoded(PdfDocumentAdapter doc, PdfObject? stream) => doc.Core.DecodeStream(doc.Core.ResolveStream(stream)!).ToArray();

    // The numbers are the screen colours of process inks that viewers show, not the bright ones of 1 - C; black alone is full black.
    [Theory, InlineData(PdfAProfile.PdfA1B), InlineData(PdfAProfile.PdfA2B)]
    public async Task CmykOperators_BecomeRgb(PdfAProfile profile)
    {
        var pdf = Page(
            "0 0 0 1 k .2 .4 .6 .1 K /CS0 cs 0 1 0 0 sc /F Do /P cs 1 0 0 0 /T scn 0 0 9 9 re f /DeviceCMYK CS 0 0 1 0 SC",
            "/ColorSpace << /CS0 /DeviceCMYK /P [/Pattern /DeviceCMYK] >> /XObject << /F 5 0 R >> /Pattern << /T 6 0 R >>",
            "/Annots [<< /Type /Annot /Subtype /Square /Rect [10 10 50 50] /C [0 1 1 0] /IC [0 0 0 1] >>]",
            [
                // The form sets a colour in the space that it inherits.
                Stream("0 0 1 0 sc 0 0 9 9 re f", "/Type /XObject /Subtype /Form /BBox [0 0 9 9]"),
                Stream("0 0 5 5 re f", "/Type /Pattern /PatternType 1 /PaintType 2 /TilingType 1 /BBox [0 0 10 10] /XStep 10 /YStep 10 /Resources << >>")
            ]
        );
        var (report, doc) = await ConvertAsync(pdf, new PdfAConversionOptions(profile));
        await using var _ = doc;

        report.Errors.ShouldBeEmpty();
        Content(doc).Split('\n', StringSplitOptions.RemoveEmptyEntries).ShouldBe(
        [
            "0 0 0 rg", "0.7192 0.5272 0.3481 RG", "/CS0 cs", "0.9255 0 0.549 sc", "/F Do", "/P cs", "0 0.6824 0.9373 /T scn", "0 0 9 9 re", "f", "/DeviceRGB CS", "1 0.949 0 SC"
        ]);
        Encoding.Latin1.GetString(Decoded(doc, Resources(doc, "XObject")["F"])).ShouldStartWith("1 0.949 0 sc");
        var spaces = Resources(doc, "ColorSpace");
        ((PdfName)doc.Core.ResolveAny(spaces["CS0"])!).Value.ShouldBe("DeviceRGB");
        ((PdfName)((PdfArray)doc.Core.ResolveAny(spaces["P"])!)[1]).Value.ShouldBe("DeviceRGB");
        var annotation = doc.Core.ResolveDict(doc.Core.ResolveAnnots(doc.Core.GetPage(1))![0])!;
        annotation["C"].ReadDoubleArray().ShouldBe([0.9294, 0.1098, 0.1412]);
        annotation["IC"].ReadDoubleArray().ShouldBe([0, 0, 0]);
    }

    [Fact]
    public async Task CmykImagesShadingsAndSpotColors_BecomeRgb()
    {
        const string tint = "<< /FunctionType 2 /Domain [0 1] /C0 [0 0 0 0] /C1 [0 1 1 0] /N 1 >>";
        const string image = "/Type /XObject /Subtype /Image /Width 2 /Height 1 /BitsPerComponent 8";
        var pdf = Page(
            "q 9 0 0 9 0 0 cm /I Do /J Do Q /S sh /M sh /Sp cs 1 scn 0 0 9 9 re f BI /W 1 /H 1 /CS /CMYK /BPC 8 /F /AHx ID 00FFFF00> EI",
            "/XObject << /I 5 0 R /J 6 0 R >> /Shading << /S 7 0 R /M 8 0 R >> /ColorSpace << /Sp 9 0 R /Two 10 0 R >>",
            "/Group << /S /Transparency /CS /DeviceCMYK >>",
            [
                // The colour key hides the black pixel.
                Stream("\0\0\0\xFF\xFF\0\0\0", $"{image} /ColorSpace /DeviceCMYK /Mask [0 0 0 0 0 0 255 255]"),
                Stream("\0\x01", $"{image} /ColorSpace [/Indexed /DeviceCMYK 1 <00FF00000000FF00>]"),
                "<< /ShadingType 2 /ColorSpace /DeviceCMYK /Coords [0 0 9 0] /Function << /FunctionType 2 /Domain [0 1] /C0 [0 0 0 0] /C1 [1 0 0 0] /N 1 >> >>",
                Stream("\0\0\0\0\0\0\xFF\0\xFF\0\0\xFF\0\0\0\0\xFF\0\0\0\xFF", "/ShadingType 4 /ColorSpace /DeviceCMYK /BitsPerCoordinate 8 /BitsPerComponent 8 /BitsPerFlag 8 /Decode [0 255 0 255 0 1 0 1 0 1 0 1]"),
                $"[/Separation /Spot /DeviceCMYK {tint}]",
                // Cyan is the first colorant, magenta the second.
                "[/DeviceN [/A /B] /DeviceCMYK 11 0 R]",
                Stream("{ 0 0 }", "/FunctionType 4 /Domain [0 1 0 1] /Range [0 1 0 1 0 1 0 1]")
            ]
        );
        var (report, doc) = await ConvertAsync(pdf, new PdfAConversionOptions(PdfAProfile.PdfA2B));
        await using var _ = doc;

        report.Errors.ShouldBeEmpty();
        var xObjects = Resources(doc, "XObject");
        var keyed = doc.Core.ResolveStream(xObjects["I"])!;
        Decoded(doc, xObjects["I"]).ShouldBe([0, 0, 0, 0, 174, 239]);
        Decoded(doc, keyed.Dictionary["Mask"]).ShouldBe([(byte)0x80]);
        var indexed = (PdfArray)doc.Core.ResolveAny(doc.Core.ResolveStream(xObjects["J"])!.Dictionary["ColorSpace"])!;
        ((PdfString)indexed[3]).Bytes.ToArray().ShouldBe([236, 0, 140, 255, 242, 0]);
        Decoded(doc, xObjects["CmykImage2"]).ShouldBe([237, 28, 36]);

        var axial = doc.Core.ResolveDict(Resources(doc, "Shading")["S"])!;
        var ramp = Decoded(doc, axial["Function"]);
        ramp[..3].ShouldBe([255, 255, 255]);
        ramp[^3..].ShouldBe([0, 174, 239]);
        // Flag, x, y and then three components for every vertex.
        Decoded(doc, Resources(doc, "Shading")["M"]).ShouldBe([0, 0, 0, 0, 0, 0, 0, 255, 0, 236, 0, 140, 0, 0, 255, 0, 0, 0]);

        var spot = (PdfArray)doc.Core.ResolveAny(Resources(doc, "ColorSpace")["Sp"])!;
        ((PdfName)spot[1]).Value.ShouldBe("Spot");
        ((PdfName)spot[2]).Value.ShouldBe("DeviceRGB");
        var tints = Decoded(doc, spot[3]);
        tints[..3].ShouldBe([255, 255, 255]);
        tints[^3..].ShouldBe([237, 28, 36]);
        // A grid of 65 points per colorant, the first one running fastest (§7.10.2).
        var two = Decoded(doc, ((PdfArray)doc.Core.ResolveAny(Resources(doc, "ColorSpace")["Two"])!)[3]);
        two[(3 * 64)..(3 * 65)].ShouldBe([0, 174, 239]);
        two[(3 * 65 * 64)..(3 * ((65 * 64) + 1))].ShouldBe([236, 0, 140]);
        // PDF/A-2 wants both spot colors described on their own (§6.2.4.4).
        var colorants = doc.Core.ResolveDict(doc.Core.ResolveDict(((PdfArray)doc.Core.ResolveAny(Resources(doc, "ColorSpace")["Two"])!)[4])!["Colorants"])!;
        Decoded(doc, ((PdfArray)doc.Core.ResolveAny(colorants["A"])!)[3])[^3..].ShouldBe([0, 174, 239]);
        Decoded(doc, ((PdfArray)doc.Core.ResolveAny(colorants["B"])!)[3])[^3..].ShouldBe([236, 0, 140]);
        ((PdfName)doc.Core.ResolveDict(doc.Core.GetPage(1)["Group"])!["CS"]!).Value.ShouldBe("DeviceRGB");
    }

    // Cyan is a mid grey in the profile of the test; black stays black.
    [Theory, InlineData(true), InlineData(false)]
    public async Task CmykProfile_GivesTheNumbers(bool asOption)
    {
        var profile = CmykProfile();
        var pdf = RawPdfBuilder.Build(
            [
                $"<< /Type /Catalog /Pages 2 0 R {(asOption ? "" : "/OutputIntents [<< /Type /OutputIntent /S /GTS_PDFX /DestOutputProfile 5 0 R >>]")} >>",
                "<< /Type /Pages /Kids [3 0 R] /Count 1 >>", "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 9 9] /Contents 4 0 R >>",
                Stream("1 0 0 0 k 0 0 0 1 K"), Stream(Encoding.Latin1.GetString(profile), "/N 4")
            ]
        );
        var options = asOption ? new PdfAConversionOptions { CmykProfile = profile } : new PdfAConversionOptions { OutputProfile = SrgbProfile.Create() };
        var (_, doc) = await ConvertAsync(pdf, options);
        await using var __ = doc;

        Content(doc).ShouldBe("0.4667 0.4667 0.4667 rg\n0 0 0 RG\n");
    }

    [Theory, InlineData(true), InlineData(false)]
    public async Task DeviceCmyk_StaysWithACmykProfileOrADefaultSpace(bool hasDefault)
    {
        const string content = "1 0 0 0 k 0 0 9 9 re f";
        var pdf = Page(content, hasDefault ? "/ColorSpace << /DefaultCMYK [/ICCBased 5 0 R] >>" : string.Empty, Stream(Encoding.Latin1.GetString(CmykProfile()), "/N 4"));
        var (report, doc) = await ConvertAsync(pdf, hasDefault ? new PdfAConversionOptions() : new PdfAConversionOptions { OutputProfile = CmykProfile() });
        await using var _ = doc;

        Content(doc).ShouldBe(content);
        if (!hasDefault)
            report.Errors.ShouldBeEmpty();
    }

    // ── Flattening for PDF/A-1 (§6.4) ─────────────────────────────────────────

    private static PdfAConversionOptions Flattening(IPdfRenderer renderer) => With(PdfAProfile.PdfA1B).WithRenderer(renderer);

    // The share of pixels that differ clearly, for the worst page, at the resolution of the picture.
    private static async Task<double> DifferenceAsync(IPdfRenderer renderer, byte[] original, PdfDocumentAdapter converted)
    {
        await using var before = await LoadAsync(original, Ct);
        var worst = 0.0;
        for (var page = 1; page <= before.PageCount; page++)
        {
            var a = PngDecoder.TryDecodeToRgb(await renderer.RenderPageAsync(before.Pages[page], new RenderOptions(300), Ct), out var width, out var height)!;
            var b = PngDecoder.TryDecodeToRgb(await renderer.RenderPageAsync(converted.Pages[page], new RenderOptions(300), Ct), out var newWidth, out var newHeight)!;
            (newWidth, newHeight).ShouldBe((width, height));
            var different = Enumerable.Range(0, width * height).Count(i => Math.Abs(a[3 * i] - b[3 * i]) > 48 || Math.Abs(a[(3 * i) + 1] - b[(3 * i) + 1]) > 48 || Math.Abs(a[(3 * i) + 2] - b[(3 * i) + 2]) > 48);
            worst = Math.Max(worst, (double)different / (width * height));
        }

        return worst;
    }

    [Theory, InlineData(0), InlineData(90), InlineData(180), InlineData(270)]
    public async Task TransparentPage_BecomesItsPicture_AndKeepsItsText(int rotate)
    {
        const string content = "1 0 0 rg 20 20 80 50 re f /G gs 0 0 1 rg 60 30 80 40 re f BT /F 20 Tf 0 g 30 40 Td (Hello) Tj ET";
        const string opaque = "0 g 10 10 30 30 re f";
        var pdf = RawPdfBuilder.Build(
            [
                "<< /Type /Catalog /Pages 2 0 R >>",
                "<< /Type /Pages /Kids [3 0 R 5 0 R] /Count 2 /Resources << /Font << /F 7 0 R >> /ExtGState << /G << /ca .5 >> >> >> >>",
                $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 100] /CropBox [10 10 190 90] /Rotate {rotate} /Contents 4 0 R >>",
                Stream(content),
                "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 100] /Contents 6 0 R >>",
                Stream(opaque),
                "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>"
            ]
        );
        using var renderer = PdfRendererFactory.CreateRenderer();
        var (report, doc) = await ConvertAsync(pdf, Flattening(renderer));
        await using var _ = doc;
        await using var before = await LoadAsync(pdf, Ct);

        report.Errors.ShouldBeEmpty();
        Content(doc).ShouldContain("/PageImage Do");
        Content(doc).ShouldContain("3 Tr");
        Content(doc).ShouldNotContain(" re");
        Content(doc, 2).ShouldBe(opaque);
        doc.Pages[1].ExtractText().ShouldBe("Hello");
        doc.Pages[1].GetTextSpans().Select(static s => (s.X, s.Y)).ShouldBe(before.Pages[1].GetTextSpans().Select(static s => (s.X, s.Y)));
        // 300 DPI of the visible part of the page, as it is shown, in whole pixels.
        var picture = doc.Core.ResolveStream(Resources(doc, "XObject")["PageImage"])!.Dictionary;
        (picture["Width"].ReadInt(), picture["Height"].ReadInt()).ShouldBe(rotate % 180 == 0 ? (750, 333) : (333, 750));
        (await DifferenceAsync(renderer, pdf, doc)).ShouldBeLessThan(0.01);
    }

    [Fact]
    public async Task TransparentAnnotations_GoIntoThePicture_AndOpaqueOnesStay()
    {
        const string form = "/Type /XObject /Subtype /Form /BBox [0 0 40 20]";
        var pdf = Page(
            "0 0 1 rg 0 0 100 100 re f",
            string.Empty,
            "/Annots [5 0 R 6 0 R << /Type /Annot /Subtype /Square /Rect [150 50 190 90] /C [0 .5 0] /IC [0 .5 0] /CA .5 >>]",
            [
                "<< /Type /Annot /Subtype /Highlight /F 4 /Rect [40 40 80 60] /AP << /N 7 0 R >> >>",
                "<< /Type /Annot /Subtype /Stamp /F 4 /Rect [110 10 150 30] /AP << /N 8 0 R >> >>",
                Stream("/M gs 1 1 0 rg 0 0 40 20 re f", $"{form} /Resources << /ExtGState << /M << /BM /Multiply >> >> >>"),
                Stream("1 0 0 rg 0 0 40 20 re f", form)
            ]
        );
        using var renderer = PdfRendererFactory.CreateRenderer();
        var (report, doc) = await ConvertAsync(pdf, Flattening(renderer));
        await using var _ = doc;

        report.Errors.ShouldBeEmpty();
        var annotations = doc.Core.ResolveAnnots(doc.Core.GetPage(1))!.Elements.Select(e => doc.Core.ResolveDict(e)!).ToArray();
        var looks = annotations.Select(a => Encoding.Latin1.GetString(Decoded(doc, AnnotationAppearance.GetNormal(doc.Core, a)))).ToArray();
        looks[0].ShouldBeEmpty();
        looks[1].ShouldBe("1 0 0 rg 0 0 40 20 re f");
        looks[2].ShouldBeEmpty();
        annotations[2]["CA"].ShouldBeNull();
        (await DifferenceAsync(renderer, pdf, doc)).ShouldBeLessThan(0.01);
    }

    [Fact]
    public async Task Type3GlyphsWithTransparency_DoNotStayBehindTheInvisibleText()
    {
        var pdf = Page(
            "BT /F 20 Tf 10 50 Td (aa) Tj ET",
            "/Font << /F 5 0 R >>",
            "<< /Type /Font /Subtype /Type3 /FontBBox [0 0 1000 1000] /FontMatrix [.001 0 0 .001 0 0] /CharProcs << /a 6 0 R >> /Encoding << /Differences [97 /a] >> /FirstChar 97 /LastChar 97 /Widths [1000] /Resources << /ExtGState << /G << /ca .5 >> >> >> >>",
            Stream("1000 0 d0 /G gs 0 0 800 800 re f")
        );
        using var renderer = PdfRendererFactory.CreateRenderer();
        var (report, doc) = await ConvertAsync(pdf, Flattening(renderer));
        await using var _ = doc;
        await using var before = await LoadAsync(pdf, Ct);

        report.Errors.ShouldBeEmpty();
        doc.Pages[1].ExtractText().ShouldBe(before.Pages[1].ExtractText());
        (await DifferenceAsync(renderer, pdf, doc)).ShouldBeLessThan(0.01);
    }

    [Theory, InlineData("0 g", "DeviceGray"), InlineData("1 0 0 rg", "ICCBased")]
    public async Task Picture_FitsACmykOutputIntent(string color, string space)
    {
        var pdf = Page($"/G gs {color} 0 0 50 50 re f", "/ExtGState << /G << /ca .5 >> >>");
        using var renderer = PdfRendererFactory.CreateRenderer();
        var (report, doc) = await ConvertAsync(pdf, Flattening(renderer) with { OutputProfile = CmykProfile(), RenderDpi = 72 });
        await using var _ = doc;

        report.Errors.ShouldBeEmpty();
        var used = doc.Core.ResolveAny(doc.Core.ResolveStream(Resources(doc, "XObject")["PageImage"])!.Dictionary["ColorSpace"]);
        (used as PdfName ?? (PdfName)((PdfArray)used!)[0]).Value.ShouldBe(space);
    }
}
