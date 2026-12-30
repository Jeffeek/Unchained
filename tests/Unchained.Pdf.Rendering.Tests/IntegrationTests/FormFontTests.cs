using System.Text;
using Shouldly;
using Unchained.Drawing.Text;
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

    // ── Shaping ───────────────────────────────────────────────────────────────

    private static FormFiller Shaping() => new(LoadDejaVuSansRegular(), new HarfBuzzTextShaper());

    // The glyphs of the first field in the order they are drawn, and what /ToUnicode says about each.
    private static (List<int> Glyphs, List<string?> Texts, string Content) Drawn(IPdfDocument doc, int field = 0)
    {
        var core = ((PdfDocumentAdapter)doc).Core;
        var form = core.ResolveStream(AnnotationAppearance.GetNormal(core, core.ResolveDict(core.ResolveAnnots(core.GetPage(1))![field])!))!;
        var content = core.DecodeStream(form);
        var font = TextFont.Create(core, core.ResolveDict(FontOf(doc, field).Font));
        var glyphs = new List<(int Glyph, string? Text)>();
        foreach (var op in ContentStreamParser.Parse(content).Where(static o => o.Name == "TJ"))
        {
            foreach (var part in ((PdfArray)op.Operands[0]).Elements.OfType<PdfString>())
            {
                var bytes = part.Bytes.Span;
                glyphs.Add(((bytes[0] << 8) | bytes[1], font.ToText(font.Next(bytes))));
            }
        }

        return ([.. glyphs.Select(static g => g.Glyph)], [.. glyphs.Select(static g => g.Text)], Encoding.Latin1.GetString(content.Span));
    }

    private static int Nominal(char letter) => SfntFont.TryRead(LoadDejaVuSansRegular())!.Maps.First(static m => m.Platform == 3).Glyphs[letter];

    [Fact]
    public async Task Shaper_ArabicLetters_AreJoinedAndDrawnFromRightToLeft()
    {
        const string word = "مرحبا";
        await using var doc = await LoadAsync(Form(Helvetica), Ct);
        await FillAsync(Shaping(), doc, word);

        var (glyphs, texts, _) = Drawn(doc);
        string.Concat(texts).ShouldBe(string.Concat(word.Reverse()));
        glyphs.Intersect(word.Select(Nominal)).ShouldBeEmpty(); // initial, medial and final forms, not the isolated ones
        ((PdfDocumentAdapter)doc).Core.ResolveDict(((PdfDocumentAdapter)doc).Core.Catalog["AcroForm"])!["NeedAppearances"].ShouldBeNull();
        doc.GetFormFields()[0].Value.ShouldBe(word);

        await new FormFiller().FlattenAsync(doc, Ct); // the same appearance goes into the page
        await using var reloaded = await SaveAndReloadAsync(doc, Ct);
        reloaded.Pages[1].ExtractText().ShouldBe(word);
        CountInk(await Renderer.RenderPageAsync(reloaded.Pages[1], new RenderOptions(72), Ct)).ShouldBeGreaterThan(30);
    }

    [Fact]
    public async Task Shaper_HebrewWithNumberAndLatinWords_KeepsTheirOrder()
    {
        const string text = "שלום 123 abc (א)";
        await using var doc = await LoadAsync(Form(Helvetica), Ct);
        await FillAsync(Shaping(), doc, text, "Привет (x)"); // the second field has the same font, unshaped

        // Numbers and Latin words run from left to right, and the brackets are mirrored.
        var (glyphs, texts, _) = Drawn(doc);
        glyphs[0].ShouldBe(Nominal('('));
        glyphs[1].ShouldBe(Nominal('א'));
        glyphs[2].ShouldBe(Nominal(')'));
        string.Concat(texts.Skip(4).Take(8)).ShouldBe("abc 123 ");
        string.Concat(texts.TakeLast(4)).ShouldBe("םולש");

        await new FormFiller().FlattenAsync(doc, Ct);
        await using var reloaded = await SaveAndReloadAsync(doc, Ct);
        reloaded.Pages[1].ExtractText().ShouldBe($"{text}\nПривет (x)");
    }

    [Fact]
    public async Task Shaper_Ligature_ShowsTwoCharacters()
    {
        await using var doc = await LoadAsync(Form(Helvetica), Ct);
        await FillAsync(Shaping(), doc, "لا");

        Drawn(doc).Texts.ShouldBe(["لا"]);
        await new FormFiller().FlattenAsync(doc, Ct);
        doc.Pages[1].ExtractText().ShouldBe("لا");
    }

    // Shin with its dot and qamats: marks that the font places over and under the letter.
    [Fact]
    public async Task Shaper_Marks_ArePlaced()
    {
        const string text = "שָׁ بَّ";
        await using var doc = await LoadAsync(Form(Helvetica), Ct);
        await FillAsync(Shaping(), doc, text);

        var content = Drawn(doc).Content;
        content.ShouldContain(" Ts");
        content.ShouldContain("\n0 Ts");
        await new FormFiller().FlattenAsync(doc, Ct);
        doc.Pages[1].ExtractText().ShouldBe(text);
    }

    private static byte[] OneField(string entries, string rect = "[10 10 110 90]") => RawPdfBuilder.Build(
        [
            "<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [4 0 R] /DA (/F 12 Tf 0 g) >> >>", "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 100] /Annots [4 0 R] >>",
            $"<< /Type /Annot /Subtype /Widget /FT /Tx /T (a) /F 4 /P 3 0 R /Rect {rect} {entries} >>"
        ]
    );

    [Fact]
    public async Task Shaper_LongArabicText_BreaksBetweenWords()
    {
        const string text = "يولد جميع الناس أحرارا متساوين في الكرامة والحقوق";
        await using var doc = await LoadAsync(OneField("/Ff 4096"), Ct);
        await Shaping().FillAsync(doc, new Dictionary<string, string> { ["a"] = text }, Ct);
        await new FormFiller().FlattenAsync(doc, Ct);

        var spans = doc.Pages[1].GetTextSpans();
        spans.Count.ShouldBeGreaterThan(2);
        string.Join(' ', spans.OrderByDescending(static s => s.Y).Select(static s => s.Text)).ShouldBe(text);
        spans.ShouldAllBe(static s => s.Width <= 97);
    }

    [Fact]
    public async Task Shaper_CombField_HasOneClusterInEachCell()
    {
        await using var doc = await LoadAsync(OneField("/Ff 16777216 /MaxLen 6", "[0 0 120 20]"), Ct);
        await Shaping().FillAsync(doc, new Dictionary<string, string> { ["a"] = "אבָג" }, Ct);

        Drawn(doc).Content.Split(" Td").Length.ShouldBe(4); // three clusters
        await new FormFiller().FlattenAsync(doc, Ct);
        doc.Pages[1].ExtractText().ShouldBe("אבָג");
    }

    [Fact]
    public async Task Shaper_ListBox_DrawsEveryOption()
    {
        await using var doc = await LoadAsync(
            RawPdfBuilder.Build(
                [
                    "<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [4 0 R] /DA (/F 12 Tf 0 g) >> >>", "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
                    "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 100] /Annots [4 0 R] >>",
                    "<< /Type /Annot /Subtype /Widget /FT /Ch /T (a) /F 4 /P 3 0 R /Rect [10 10 110 90] /Opt [<FEFF05D005D1> (Latin)] >>"
                ]
            ),
            Ct
        );
        await Shaping().FillAsync(doc, new Dictionary<string, string> { ["a"] = "אב" }, Ct);
        await new FormFiller().FlattenAsync(doc, Ct);
        doc.Pages[1].ExtractText().ShouldBe("אב\nLatin");
    }

    // A value without an appearance is drawn when the form is flattened.
    [Fact]
    public async Task Shaper_Flatten_DrawsAValueThatHasNoAppearance()
    {
        await using var doc = await LoadAsync(Form(Helvetica), Ct);
        await FillAsync(new FormFiller(LoadDejaVuSansRegular()), doc, "שלום");
        await Should.ThrowAsync<PdfException>(() => new FormFiller(LoadDejaVuSansRegular()).FlattenAsync(doc, Ct));

        await Shaping().FlattenAsync(doc, Ct);
        doc.Pages[1].ExtractText().ShouldBe("שלום");
    }

    [Fact]
    public async Task Shaper_CharacterThatTheFontLacks_IsLeftToTheViewer()
    {
        await using var doc = await LoadAsync(Form(Helvetica), Ct);
        await FillAsync(Shaping(), doc, "नमस्ते");
        var core = ((PdfDocumentAdapter)doc).Core;
        core.ResolveDict(core.Catalog["AcroForm"])!["NeedAppearances"].ShouldBe(PdfBoolean.True);
    }

    [Fact]
    public async Task Shaper_TextThatNeedsNone_IsDrawnAsWithoutIt()
    {
        await using var plain = await LoadAsync(Form(Helvetica), Ct);
        await using var shaped = await LoadAsync(Form(Helvetica), Ct);
        await FillAsync(new FormFiller(LoadDejaVuSansRegular()), plain, "Привет", "Hello");
        await FillAsync(Shaping(), shaped, "Привет", "Hello");

        foreach (var field in (ReadOnlySpan<int>)[0, 1])
            Appearance(shaped, field).ShouldBe(Appearance(plain, field));

        static byte[] Appearance(IPdfDocument doc, int field)
        {
            var core = ((PdfDocumentAdapter)doc).Core;
            return core.DecodeStream(core.ResolveStream(AnnotationAppearance.GetNormal(core, core.ResolveDict(core.ResolveAnnots(core.GetPage(1))![field])!))!).ToArray();
        }
    }

    // A field hardly higher than the text: U+0645 reaches 0.24 em below the baseline and must not be cut off by the clip.
    [Theory, InlineData("/Ff 16777216 /MaxLen 6", "سلام"), InlineData("", "سم")]
    public async Task Shaper_DeepLetters_AreInsideALowField(string flags, string text)
    {
        var rows = new List<int>();
        foreach (var rect in (string[])["[10 10 130 32]", "[10 10 130 90]"])
        {
            await using var doc = await LoadAsync(OneField($"/DA (/F 20 Tf 0 g) {flags}", rect), Ct);
            await Shaping().FillAsync(doc, new Dictionary<string, string> { ["a"] = text }, Ct);
            await new FormFiller().FlattenAsync(doc, Ct);
            var raw = PdfTestConstants.DecodePdfEncoderPng(await Renderer.RenderPageAsync(doc.Pages[1], new RenderOptions(72), Ct), out var width, out var height, out var stride);
            rows.Add(Enumerable.Range(0, height).Count(y => Enumerable.Range(0, width).Any(x => raw[(y * stride) + 1 + (x * 4)] < 128)));
        }

        rows[0].ShouldBeInRange(rows[1] - 1, rows[1] + 1); // the same letters in a field that is tall enough
    }

    // A value whose stored appearance is good is kept, when the flattening filler cannot draw it (§12.7.2, /NeedAppearances).
    [Theory, InlineData("مرحبا", true), InlineData("سلام", false)]
    public async Task Flatten_KeepsAStoredAppearanceThatShowsTheValue(string value, bool isKept)
    {
        await using var doc = await LoadAsync(Form(Helvetica), Ct);
        await FillAsync(Shaping(), doc, "مرحبا");
        var changes = new DocumentChanges((PdfDocumentAdapter)doc) { NeedsAppearances = true };
        changes.Set(6, PdfName.V, PdfString.FromText(value)); // the field "a"
        changes.Apply();

        if (!isKept)
        {
            await Should.ThrowAsync<PdfException>(() => new FormFiller().FlattenAsync(doc, Ct));
            return;
        }

        await new FormFiller().FlattenAsync(doc, Ct);
        doc.Pages[1].ExtractText().ShouldBe(value);
    }

    [Fact]
    public async Task Shaper_FdfImport_DrawsTheImportedValue()
    {
        var value = Convert.ToHexString(Encoding.BigEndianUnicode.GetBytes("مرحبا"));
        var fdf = Encoding.ASCII.GetBytes($"%FDF-1.2\n1 0 obj << /FDF << /Fields [<< /T (a) /V <FEFF{value}> >>] >> >> endobj\ntrailer << /Root 1 0 R >>\n%%EOF");
        await using var doc = await LoadAsync(Form(Helvetica), Ct);
        await new FdfEditor(LoadDejaVuSansRegular(), new HarfBuzzTextShaper()).ImportAsync(doc, fdf, Ct);

        string.Concat(Drawn(doc).Texts).ShouldBe(string.Concat("مرحبا".Reverse()));
    }

    // Made by invisible/PDF/bench/tools/tinyindic.py: a subset of Noto Sans Devanagari, Copyright 2022 The Noto Project
    // Authors (https://github.com/notofonts/devanagari), SIL Open Font License 1.1. It has the glyphs and tables for one word.
    private const string DevanagariFont = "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AAAAAAAAAAAAAAAAAAEAAgAOAAAAAAAAAB4AAQABAAUAAQABAAEAAQADAAEAAQAAAAgAAQABAAUAAQAAAAoAOABSAANERkxUABRkZXYyACBkZXZhACAABAAAAAD//wABAAAABAAAAAD//wACAAAAAQACYWJ2bQAOZGlzdAAUAAAAAQABAAAAAQAAAAIABgBwAAIACAACAAoAIgABAAwABAAAAAEAEgABAAEABwABAAP/ygACACIABAAAACwANgADAAMAAP/F/8AAAP/K/9UAAAAAAAAAAQADAAYABwAIAAEABwACAAEAAgABAAIABgACAAEAAAAAAAIAAQAEAAAAAQAIAAEADAASAAEAHAAoAAEAAQAFAAIAAQABAAQAAAABAAAABgAB/1b/7AAEAAoAEAAWABwAAQBZ/+wAAQF5/+wAAQGY/+wAAQIj/+wAAQAAAAoAOgBiAANERkxUABRkZXYyACBkZXZhACAABAAAAAD//wABAAAABAAAAAD//wADAAAAAQACAANha2huABRoYWxmABpwcmVzACAAAAABAAoAAAABAAsAAAACAAAABQAMABoApACyAMABxgDOAaoBuAHGAdQB6AIKAAYAAAAFABAAIgA6AFIAaAADAAAAAQG4AAEBzgABAAAAAQADAAAAAQGmAAEAEgABAAAAAgABAAEAAwADAAAAAQGOAAEAEgABAAAAAwABAAEABAADAAAAAQF2AAMALgAuAbIAAQAAAAQAAwAAAAEBYAAEABgAGAAYAZwAAQAAAAQAAQADAAYABwAIAAEAAAABAAgAAQE2AAgAAQAAAAEACAABASgACQABAAAAAQAIAAEBGgAKAAYAAAABAAgAAgEMABAAFAAcAAIAAAAwAAIAAAABAAEAAQABAAEAAgAHAAEAAgADAAAABQAEAAYACQAUACQANABEAFQAZAB0AIQAlAAAAAEAAgAFAAEAAQAAAAcAAAABAAIABQACAAEAAAAHAAAAAQACAAUAAwABAAAACAAAAAEAAgAEAAEAAQAAAAkAAAABAAIABAACAAEAAAAJAAAAAQACAAQAAwABAAAABgAAAAEAAgAGAAEAAQAAAAYAAAABAAIABgACAAEAAAAGAAAAAQACAAYAAwABAAAACAABAAAAAQAIAAEAMAAMAAEAAAABAAgAAQAiAA0AAQAAAAEACAABABQADgABAAAAAQAIAAEABgALAAEAAQABAAQAAAABAAgAAQAIAAEADgABAAEAAgABAAQABAADAAUAAwAEAAAAAQAIAAEADAADABYAIAAqAAEAAwACAAMABAABAAQABgACAAUAAQAEAAcAAgAFAAEABAAIAAIABQ==";

    // KA, virama, SSA, vowel sign I: the sign is drawn first, and the three letters before it become one conjunct.
    [Fact]
    public async Task Shaper_DevanagariConjunct_HasTheVowelSignBeforeIt()
    {
        const string word = "क्षि";
        var file = Convert.FromBase64String(DevanagariFont);
        await using var doc = await LoadAsync(Form(Helvetica), Ct);
        await FillAsync(new FormFiller(file, new HarfBuzzTextShaper()), doc, word);

        using var shaper = new HarfBuzzTextShaper();
        var conjunct = shaper.Shape(file, word[..3], false).ShouldHaveSingleItem().GlyphId;
        var (glyphs, texts, _) = Drawn(doc);
        glyphs.Count.ShouldBe(2);
        glyphs[0].ShouldNotBe(conjunct); // the vowel sign, although it is the last character
        glyphs[1].ShouldBe(conjunct);
        texts[0].ShouldBe(word); // the variant of the sign is not the glyph of its character, so it takes the text of both

        await new FormFiller().FlattenAsync(doc, Ct);
        await using var reloaded = await SaveAndReloadAsync(doc, Ct);
        reloaded.Pages[1].ExtractText().ShouldBe(word);
    }

    private static int CountInk(byte[] png)
    {
        var raw = PdfTestConstants.DecodePdfEncoderPng(png, out var width, out var height, out var stride);
        return Enumerable.Range(0, height).Sum(y => Enumerable.Range(0, width).Count(x => raw[(y * stride) + 1 + (x * 4)] < 128));
    }
}
