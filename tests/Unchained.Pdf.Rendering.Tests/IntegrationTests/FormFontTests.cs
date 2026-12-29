using System.Text;
using Shouldly;
using Unchained.Pdf.Abstractions;
using Unchained.Pdf.Core;
using Unchained.Pdf.Engine;
using Unchained.Pdf.Engine.PageResources;
using Unchained.Pdf.Models;
using Unchained.Pdf.Rendering.Tests.Helpers;
using Unchained.Pdf.Tests.Shared;
using Xunit;

namespace Unchained.Pdf.Rendering.Tests.IntegrationTests;

/// <summary>Fonts of filled fields: embedded subsets, composite fonts, and a font of the caller (ISO 32000-1 §9.6.4, §9.7, §12.7.3.3).</summary>
public sealed class FormFontTests : RendererTestBase
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Stream(byte[] data, string entries = "") => $"<< {entries} /Length {data.Length} >>\nstream\n{Encoding.Latin1.GetString(data)}\nendstream";

    private static byte[] Subset(string letters)
    {
        var font = SfntFont.TryRead(LoadDejaVuSansRegular())!;
        var map = font.Maps.First(static m => m.Platform == 3).Glyphs;
        return font.Keep(letters.Select(c => map[c]).ToHashSet());
    }

    // Object 5 is the font of the form; the fields "a" and "b" are the objects 6 and 7.
    private static byte[] Form(string font, params string[] more) => RawPdfBuilder.Build(
        [
            "<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [6 0 R 7 0 R] /DA (/F 20 Tf 0 g) /DR << /Font << /F 5 0 R >> >> >> >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 100] /Annots [6 0 R 7 0 R] >>",
            "<< /Unused true >>",
            font,
            "<< /Type /Annot /Subtype /Widget /FT /Tx /T (a) /F 4 /P 3 0 R /Rect [10 60 290 90] >>",
            "<< /Type /Annot /Subtype /Widget /FT /Tx /T (b) /F 4 /P 3 0 R /Rect [10 20 290 50] >>",
            .. more
        ]
    );

    private static Task FillAsync(FormFiller filler, IPdfDocument doc, string a, string b = "") => filler.FillAsync(doc, new Dictionary<string, string> { ["a"] = a, ["b"] = b }, Ct);

    private static (string Name, PdfObject Font) FontOf(IPdfDocument doc, int field)
    {
        var core = ((PdfDocumentAdapter)doc).Core;
        var form = core.ResolveStream(AnnotationAppearance.GetNormal(core, core.ResolveDict(core.ResolveAnnots(core.GetPage(1))![field])!))!;
        var (name, font) = ((PdfDictionary)((PdfDictionary)form.Dictionary["Resources"]!)["Font"]!).Entries.ShouldHaveSingleItem();
        return (name, font);
    }

    private const string Helvetica = "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>";

    [Theory, InlineData("Hello", "F"), InlineData("World", "FText"), InlineData("Hell o", "F")]
    public async Task SubsetFont_IsUsedForTheLettersThatItHas(string text, string expected)
    {
        var program = Subset("Helo ");
        await using var doc = await LoadAsync(
            Form(
                "<< /Type /Font /Subtype /TrueType /BaseFont /ABCDEF+DejaVuSans /Encoding /WinAnsiEncoding /FirstChar 32 /LastChar 33 /Widths [318 400] /FontDescriptor 8 0 R >>",
                "<< /Type /FontDescriptor /FontName /ABCDEF+DejaVuSans /Flags 32 /MissingWidth 600 /FontFile2 9 0 R >>",
                Stream(program, $"/Length1 {program.Length}")
            ),
            Ct
        );
        await FillAsync(new FormFiller(), doc, text);
        FontOf(doc, 0).Name.ShouldBe(expected);
    }

    // "Идет" in a composite font whose codes only /ToUnicode explains.
    [Theory, InlineData("Идет", "F"), InlineData("тиДе", null), InlineData("Go", "FText")]
    public async Task CompositeFont_IsUsedForTheLettersThatItHas(string text, string? expected)
    {
        var map = SfntFont.TryRead(LoadDejaVuSansRegular())!.Maps.First(static m => m.Platform == 3).Glyphs;
        var lines = string.Concat("Идети".Distinct().Select(c => $"<{map[c]:X4}> <{(int)c:X4}>\n"));
        var program = Subset("Идети");
        await using var doc = await LoadAsync(
            Form(
                "<< /Type /Font /Subtype /Type0 /BaseFont /ABCDEF+DejaVuSans /Encoding /Identity-H /DescendantFonts [8 0 R] /ToUnicode 11 0 R >>",
                "<< /Type /Font /Subtype /CIDFontType2 /BaseFont /ABCDEF+DejaVuSans /CIDSystemInfo << /Registry (Adobe) /Ordering (Identity) /Supplement 0 >> /CIDToGIDMap /Identity /DW 600 /FontDescriptor 9 0 R >>",
                "<< /Type /FontDescriptor /FontName /ABCDEF+DejaVuSans /Flags 4 /FontFile2 10 0 R >>",
                Stream(program, $"/Length1 {program.Length}"),
                Stream(Encoding.ASCII.GetBytes($"1 begincodespacerange <0000> <FFFF> endcodespacerange\n5 beginbfchar\n{lines}endbfchar"))
            ),
            Ct
        );
        await FillAsync(new FormFiller(), doc, text);
        if (expected is null)
        {
            ((PdfDocumentAdapter)doc).Core.ResolveDict(((PdfDocumentAdapter)doc).Core.Catalog["AcroForm"])!["NeedAppearances"].ShouldBe(PdfBoolean.True);
            return;
        }

        FontOf(doc, 0).Name.ShouldBe(expected);
        await new FormFiller().FlattenAsync(doc, Ct);
        await using var reloaded = await SaveAndReloadAsync(doc, Ct);
        reloaded.Pages[1].ExtractText().ShouldBe(text);
    }

    [Fact]
    public async Task FontOfTheCaller_ShowsTextThatNoFontOfTheFormHas()
    {
        var font = LoadDejaVuSansRegular();
        await using var doc = await LoadAsync(Form(Helvetica), Ct);
        await FillAsync(new FormFiller(font), doc, "Привет, мир", "Καλημέρα");
        FontOf(doc, 0).Name.ShouldBe("FSpare");
        FontOf(doc, 0).Font.ShouldBe(FontOf(doc, 1).Font); // one font for all fields
        ((PdfDocumentAdapter)doc).Core.ResolveDict(((PdfDocumentAdapter)doc).Core.Catalog["AcroForm"])!["NeedAppearances"].ShouldBeNull();

        using var saved = new MemoryStream();
        await Processor.SaveAsync(doc, saved, cancellationToken: Ct);
        saved.Length.ShouldBeLessThan(40_000); // the whole font has 750 KB
        await using var reloaded = await SaveAndReloadAsync(doc, Ct);
        reloaded.GetFormFields().Select(static f => f.Value).ShouldBe(["Привет, мир", "Καλημέρα"]);
        await new FormFiller(font).FlattenAsync(reloaded, Ct);
        reloaded.Pages[1].ExtractText().ShouldContain("Привет, мир");
        reloaded.Pages[1].ExtractText().ShouldContain("Καλημέρα");
        CountInk(await Renderer.RenderPageAsync(reloaded.Pages[1], new RenderOptions(72), Ct)).ShouldBeGreaterThan(300);
    }

    // Made by invisible/PDF/bench/tools/tinycjk.py: U+6F22 is CID 10, a box of 300 units, and U+5B57 is CID 20, a box of 900 units.
    private const string CjkFont = "T1RUTwAHAEAAAgAwQ0ZGILDl/IgAAAE8AAAAjmNtYXCDAEfoAAAA4AAAADxoZWFkLceZEAAAAHwAAAA2aGhlYQOFAAIAAAC0AAAAJGhtdHgB9AAAAAABzAAAAAhtYXhwAANQAAAAANgAAAAGcG9zdAADAAAAAAEcAAAAIAABAAAAAQAA1jko6F8PPPUAAwPoAAAAAOdYrBgAAAAA51isGAAAAAAAAAAAAAAAAwACAAAAAAAAAAEAAAOEAAAAAAAAAAAAAAAAAAEAAAAAAAAAAAAAAAAAAAABAABQAAADAAAAAAACAAAAAwAAABQAAwABAAAAFAAEACgAAAAGAAQAAQACW1dvIv//AABbV28i//+kq5DfAAEAAAAAAAAAAwAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAEABAEAAQEBBVRpbnkAAQEBGfgb+ByLDB74HQLvDCLWD9sMJfcVDCTjEQAEAQEGDhIYQWRvYmVJZGVudGl0eVRpbnlUaW55LTAAAAAACgAUAwABAAAAAAMAAwEBCxcjixaVB/iIBoEHDosW98AH+IgG+8AHDosW+hgH+IgG/hgHDgABAQEJ+B4MJov3IhIAAAH0AAAAAAAA";

    [Fact]
    public async Task FontOfTheCaller_CanHaveCidKeyedOutlines()
    {
        await using var doc = await LoadAsync(Form(Helvetica), Ct);
        await FillAsync(new FormFiller(Convert.FromBase64String(CjkFont)), doc, "字", "漢");
        await new FormFiller().FlattenAsync(doc, Ct);
        await using var reloaded = await SaveAndReloadAsync(doc, Ct);
        reloaded.Pages[1].GetTextSpans().Select(static s => s.Text).ShouldBe(["字", "漢"]);
        // Boxes of 10 by 18 and 10 by 6 pixels.
        CountInk(await Renderer.RenderPageAsync(reloaded.Pages[1], new RenderOptions(72), Ct)).ShouldBeInRange(210, 270);
    }

    [Fact]
    public async Task FontOfTheCaller_ScriptsThatNeedShaping_AreLeftToTheViewer()
    {
        await using var doc = await LoadAsync(Form(Helvetica), Ct);
        await FillAsync(new FormFiller(LoadDejaVuSansRegular()), doc, "مرحبا", "Привет");
        var core = ((PdfDocumentAdapter)doc).Core;
        core.ResolveDict(core.Catalog["AcroForm"])!["NeedAppearances"].ShouldBe(PdfBoolean.True);
        core.ResolveDict(core.ResolveAnnots(core.GetPage(1))![0])!["AP"].ShouldBeNull();
        FontOf(doc, 1).Name.ShouldBe("FSpare");
    }

    [Fact]
    public void FontOfTheCaller_ThatIsNoFont_IsAnError() => Should.Throw<ArgumentException>(static () => new FormFiller("no font"u8.ToArray()));

    [Fact]
    public async Task TextWithoutSpaces_BreaksWhereTheLineIsFull()
    {
        await using var doc = await LoadAsync(
            RawPdfBuilder.Build(
                [
                    "<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [4 0 R] /DA (/F 20 Tf 0 g) >> >>", "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
                    "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 100] /Annots [4 0 R] >>",
                    "<< /Type /Annot /Subtype /Widget /FT /Tx /Ff 4096 /T (a) /F 4 /P 3 0 R /Rect [10 10 110 90] >>"
                ]
            ),
            Ct
        );
        await FillAsync(new FormFiller(LoadDejaVuSansRegular()), doc, "ДДДДДДДДДДДД");
        await new FormFiller().FlattenAsync(doc, Ct);
        var spans = doc.Pages[1].GetTextSpans();
        spans.Count.ShouldBeGreaterThan(1);
        spans.Sum(static s => s.Text.Length).ShouldBe(12);
    }

    private static int CountInk(byte[] png)
    {
        var raw = PdfTestConstants.DecodePdfEncoderPng(png, out var width, out var height, out var stride);
        return Enumerable.Range(0, height).Sum(y => Enumerable.Range(0, width).Count(x => raw[(y * stride) + 1 + (x * 4)] < 128));
    }
}
