using System.Text;
using Shouldly;
using Unchained.Pdf.Abstractions;
using Unchained.Pdf.Core;
using Unchained.Pdf.Engine;
using Unchained.Pdf.Engine.PageResources;
using Unchained.Pdf.Models;
using Unchained.Pdf.Tests.Shared;
using Xunit;

namespace Unchained.Pdf.Tests.IntegrationTests;

/// <summary>Field names, values, new appearances and flattening (ISO 32000-1 §12.5.5, §12.7.3, §12.7.4).</summary>
public sealed class FormAppearanceTests : PdfTestBase
{
    private const string Wd = "/Type /Annot /Subtype /Widget /F 4 /P 3 0 R";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Form(string content, string size, string extra = "") =>
        $"<< /Type /XObject /Subtype /Form /BBox [0 0 {size}] {extra} /Length {content.Length} >>\nstream\n{content}\nendstream";

    // Objects 6 and up are the fields and their appearances.
    private static byte[] Build(string fields, string annots, string pageContent, params string[] objects) =>
        RawPdfBuilder.Build(
            [
                $"<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [{fields}] /DA (/Helv 0 Tf 0 g) /DR << /Font << /Helv 5 0 R >> >> >> >>",
                "<< /Type /Pages /Kids [3 0 R] /Count 1 /Resources << /Font << /F1 5 0 R >> >> >>",
                $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 400 600] /Contents 4 0 R /Annots [{annots}] >>",
                $"<< /Length {pageContent.Length} >>\nstream\n{pageContent}\nendstream",
                "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>",
                .. objects
            ]
        );

    private static byte[] TextField(string entries, string page = "") => Build("6 0 R", "6 0 R", page, $"<< {Wd} /FT /Tx /T (name) /Rect [100 520 300 545] {entries} >>");

    private static Task FillAsync(IPdfDocument doc, string name, string value) => new FormFiller().FillAsync(doc, new Dictionary<string, string> { [name] = value }, Ct);

    // The appearance of the annotation with the given index, as content operators.
    private static (string Text, PdfStream Form) Appearance(IPdfDocument doc, int index)
    {
        var core = ((PdfDocumentAdapter)doc).Core;
        var form = core.ResolveStream(AnnotationAppearance.GetNormal(core, core.ResolveDict(core.ResolveAnnots(core.GetPage(1))![index])!))!;
        return (Encoding.Latin1.GetString(core.DecodeStream(form).Span), form);
    }

    private static PdfDictionary Annotation(IPdfDocument doc, int index)
    {
        var core = ((PdfDocumentAdapter)doc).Core;
        return core.ResolveDict(core.ResolveAnnots(core.GetPage(1))![index])!;
    }

    [Fact]
    public async Task Fields_AreListedAndFilledByFullName()
    {
        var pdf = Build(
            "6 0 R",
            "8 0 R 9 0 R",
            "",
            "<< /T (person) /FT /Tx /V (inherited) /Kids [7 0 R 9 0 R] >>",
            "<< /T (address) /Parent 6 0 R /Kids [8 0 R] >>",
            $"<< {Wd} /T (city) /Parent 7 0 R /Rect [100 480 300 505] >>",
            $"<< {Wd} /T (first) /Parent 6 0 R /V (own) /Rect [100 440 300 465] >>"
        );
        await using var doc = await LoadAsync(pdf, Ct);
        doc.GetFormFields().ShouldBe([new FormField("person.address.city", "Tx", "inherited"), new FormField("person.first", "Tx", "own")]);

        await FillAsync(doc, "person.address.city", "Berlin");
        doc.GetFormFields().Select(static f => f.Value).ShouldBe(["Berlin", "own"]);
        Appearance(doc, 0).Text.ShouldContain("(Berlin) Tj");
    }

    [Fact]
    public async Task Fill_WidgetsWithoutName_AllShowTheValue()
    {
        var pdf = Build("6 0 R", "7 0 R 8 0 R", "", "<< /T (name) /FT /Tx /Kids [7 0 R 8 0 R] >>", $"<< {Wd} /Parent 6 0 R /Rect [100 480 300 505] >>", $"<< {Wd} /Parent 6 0 R /Rect [100 440 300 465] >>");
        await using var doc = await LoadAsync(pdf, Ct);
        await FillAsync(doc, "name", "Both");
        doc.GetFormFields().ShouldHaveSingleItem().Name.ShouldBe("name");
        Appearance(doc, 0).Text.ShouldContain("(Both) Tj");
        Appearance(doc, 1).Text.ShouldContain("(Both) Tj");
    }

    [Fact]
    public async Task Fill_ExistingAppearance_OnlyTheTextChanges()
    {
        var old = Form("1 0 0 rg 0 0 200 25 re f\n/Tx BMC BT /Helv 12 Tf 2 8 Td (old) Tj ET EMC\n0 G 0 0 200 25 re S", "200 25", "/Resources << /ExtGState << /Keep << >> >> >>");
        var pdf = Build("6 0 R", "6 0 R", "", $"<< {Wd} /FT /Tx /T (name) /V (old) /Rect [100 520 300 545] /DA (/Helv 12 Tf 0 0 1 rg) /AP << /N 7 0 R >> >>", old);
        await using var doc = await LoadAsync(pdf, Ct);
        await FillAsync(doc, "name", "new (1)");

        var (text, form) = Appearance(doc, 0);
        text.ShouldStartWith("1 0 0 rg 0 0 200 25 re f");
        text.ShouldEndWith("0 G 0 0 200 25 re S");
        text.ShouldContain("(new \\(1\\)) Tj");
        text.ShouldContain("0 0 1 rg");
        text.ShouldContain("/Helv 12 Tf");
        text.ShouldNotContain("old");
        ((PdfDictionary)form.Dictionary["Resources"]!)["ExtGState"].ShouldNotBeNull();
        doc.Pages[1].GetAnnotations().Count.ShouldBe(1);
    }

    [
        Theory,
        InlineData("Žluťoučký (kůň)"),
        InlineData("Łódź, €5 – “ok”"),
        InlineData("Привет 漢字")
    ]
    public async Task Fill_AnyText_IsStoredWhole(string value)
    {
        await using var doc = await LoadAsync(TextField(""), Ct);
        await FillAsync(doc, "name", value);
        await using var reloaded = await SaveAndReloadAsync(doc, Ct);
        reloaded.GetFormFields()[0].Value.ShouldBe(value);
    }

    [Fact]
    public async Task Fill_AccentedLatin_GetsAFontThatHasTheLetters()
    {
        await using var doc = await LoadAsync(TextField(""), Ct);
        await FillAsync(doc, "name", "Žluťoučký kůň");
        await new FormFiller().FlattenAsync(doc, Ct);
        await using var reloaded = await SaveAndReloadAsync(doc, Ct);
        var core = ((PdfDocumentAdapter)reloaded).Core;
        var names = core.CollectObjects().Select(static o => o.Value).OfType<PdfStream>().Select(s => core.ResolveDict(core.ResolveDict(s.Dictionary["Resources"])?["Font"])).Single(static f => f is not null)!;
        var differences = (PdfArray)((PdfDictionary)((PdfDictionary)names["HelvText"]!)["Encoding"]!)["Differences"]!;
        differences.Elements.OfType<PdfName>().Select(static n => n.Value).ShouldBe(["tcaron", "ccaron", "uring", "ncaron"], true);
    }

    // Every letter by itself: names must not depend on string normalization, which .NET skips in invariant globalization mode.
    [Fact]
    public async Task Fill_EveryAccentedLetterOfTheStandardFonts_CanBeRead()
    {
        foreach (var letter in "ĂăĀāĄąĆćČčĎďĐđĒēĖėĘęĚěĞğĢģĪīĮįİıĶķĹĺĻļĽľŁłŃńŅņŇňŌōŐőŔŕŖŗŘřŚśŞşȘșŤťŢţŪūŮůŰűŲųŹźŻż")
        {
            await using var doc = await LoadAsync(TextField(""), Ct);
            await FillAsync(doc, "name", $"x{letter}");
            await new FormFiller().FlattenAsync(doc, Ct);
            string.Concat(doc.Pages[1].GetTextSpans().Select(static s => s.Text)).ShouldContain($"x{letter}");
        }
    }

    [Fact]
    public async Task Fill_TextNoFontCanShow_LeavesTheDrawingToTheViewer()
    {
        var pdf = Build("6 0 R", "6 0 R", "", $"<< {Wd} /FT /Tx /T (name) /V (old) /Rect [100 520 300 545] /AP << /N 7 0 R >> >>", Form("/Tx BMC BT /Helv 12 Tf (old) Tj ET EMC", "200 25"));
        await using var doc = await LoadAsync(pdf, Ct);
        await FillAsync(doc, "name", "漢字");
        var core = ((PdfDocumentAdapter)doc).Core;
        ((PdfDictionary)core.Catalog["AcroForm"]!)["NeedAppearances"].ShouldBe(PdfBoolean.True);
        Annotation(doc, 0)["AP"].ShouldBeNull();
        (await Should.ThrowAsync<PdfException>(() => new FormFiller().FlattenAsync(doc, Ct))).Message.ShouldContain("'name'");
    }

    [Fact]
    public async Task Fill_Layout_FollowsTheField()
    {
        await using var multiline = await LoadAsync(TextField("/Ff 4096 /DA (/Helv 12 Tf 0 g)"), Ct);
        await FillAsync(multiline, "name", "one\ntwo words that are much longer than the width of the field");
        var lines = Appearance(multiline, 0).Text;
        lines.ShouldContain("(one) Tj");
        lines.Split(" Tj").Length.ShouldBeGreaterThan(3);

        await using var comb = await LoadAsync(TextField("/Ff 16777216 /MaxLen 4 /DA (/Helv 12 Tf 0 g)"), Ct);
        await FillAsync(comb, "name", "AB");
        // The cells are 50 wide, and the letters 8.004 each.
        Appearance(comb, 0).Text.ReplaceLineEndings(" ").ShouldContain("20.998 8.18 Td (A) Tj 50 0 Td (B) Tj");

        await using var right = await LoadAsync(TextField("/Q 2 /DA (/Helv 12 Tf 0 g)"), Ct);
        await FillAsync(right, "name", "A");
        Appearance(right, 0).Text.ReplaceLineEndings(" ").ShouldContain("189.996 8.18 Td (A) Tj");

        await using var password = await LoadAsync(TextField("/Ff 8192"), Ct);
        await FillAsync(password, "name", "secret");
        Appearance(password, 0).Text.ShouldContain("(******) Tj");
    }

    [Fact]
    public async Task Fill_MoreThanMaxLen_IsAnErrorAndChangesNothing()
    {
        await using var doc = await LoadAsync(TextField("/V (old) /MaxLen 4"), Ct);
        await Should.ThrowAsync<ArgumentException>(() => FillAsync(doc, "name", "too long"));
        doc.GetFormFields()[0].Value.ShouldBe("old");
    }

    [Fact]
    public async Task Fill_Choice_StoresTheExportValueAndShowsTheText()
    {
        var combo = Build("6 0 R", "6 0 R", "", $"<< {Wd} /FT /Ch /Ff 131072 /T (choice) /Opt [[(1) (One)] [(2) (Two)]] /V (1) /I [0] /Rect [100 360 300 385] >>");
        await using var doc = await LoadAsync(combo, Ct);
        await FillAsync(doc, "choice", "Two");
        doc.GetFormFields()[0].Value.ShouldBe("2");
        Appearance(doc, 0).Text.ShouldContain("(Two) Tj");
        ((PdfArray)Annotation(doc, 0)["I"]!)[0].ShouldBeOfType<PdfInteger>().Value.ShouldBe(1);
        await Should.ThrowAsync<ArgumentException>(() => FillAsync(doc, "choice", "Three"));

        await using var list = await LoadAsync(Build("6 0 R", "6 0 R", "", $"<< {Wd} /FT /Ch /T (choice) /Opt [(One) (Two)] /Rect [100 360 300 400] >>"), Ct);
        await FillAsync(list, "choice", "Two");
        var text = Appearance(list, 0).Text;
        text.ShouldContain("(One) Tj");
        text.ShouldContain("(Two) Tj");
    }

    [Fact]
    public async Task Fill_RadioGroup_TurnsOnOneButton()
    {
        var on = Form("0 1 0 rg 0 0 20 20 re f", "20 20");
        var pdf = Build(
            "6 0 R",
            "7 0 R 8 0 R",
            "",
            "<< /FT /Btn /Ff 49152 /T (color) /V /red /Kids [7 0 R 8 0 R] >>",
            $"<< {Wd} /Parent 6 0 R /AS /red /Rect [100 400 120 420] /AP << /N << /red 9 0 R >> >> >>",
            $"<< {Wd} /Parent 6 0 R /AS /Off /Rect [140 400 160 420] /AP << /N << /green 9 0 R >> >> >>",
            on
        );
        await using var doc = await LoadAsync(pdf, Ct);
        await FillAsync(doc, "color", "green");
        doc.GetFormFields()[0].Value.ShouldBe("green");
        Annotation(doc, 0).GetName("AS").ShouldBe("Off");
        Annotation(doc, 1).GetName("AS").ShouldBe("green");
        await Should.ThrowAsync<ArgumentException>(() => FillAsync(doc, "color", "blue"));
    }

    // §12.7.4.2.1, Table 226 — with NoToggleToOff exactly one button is selected at all times.
    [
        Theory,
        InlineData(49152, "/red", true),
        InlineData(32768, "/red", false),
        InlineData(49152, "/Off", false)
    ]
    public async Task Fill_RadioGroup_NoToggleToOff_KeepsAButtonOn(int flags, string value, bool isRefused)
    {
        var pdf = Build(
            "6 0 R",
            "7 0 R",
            "",
            $"<< /FT /Btn /Ff {flags} /T (color) /V {value} /Kids [7 0 R] >>",
            $"<< {Wd} /Parent 6 0 R /AS {value} /Rect [100 400 120 420] /AP << /N << /red 8 0 R >> >> >>",
            Form("0 1 0 rg 0 0 20 20 re f", "20 20")
        );
        await using var doc = await LoadAsync(pdf, Ct);
        if (isRefused)
            (await Should.ThrowAsync<ArgumentException>(() => FillAsync(doc, "color", "Off"))).Message.ShouldContain("color");
        else
            await FillAsync(doc, "color", "Off");
        doc.GetFormFields()[0].Value.ShouldBe(isRefused ? "red" : "Off");
        Annotation(doc, 0).GetName("AS").ShouldBe(isRefused ? "red" : "Off");
    }

    private static byte[] ListField(int flags, string entries) =>
        Build("6 0 R", "6 0 R", "", $"<< {Wd} /FT /Ch /Ff {flags} /T (list) /Opt [[(1) (One)] [(2) (Two)] [(3) (Three)]] /Rect [100 340 300 400] {entries} >>");

    private static Task FillManyAsync(IPdfDocument doc, params string[] values) =>
        new FormFiller().FillAsync(doc, new Dictionary<string, IReadOnlyList<string>> { ["list"] = values }, Ct);

    // §12.7.4.4, Table 231 — several values are an array, and /I holds their positions in ascending order.
    [Fact]
    public async Task Fill_MultiSelect_StoresEveryValueAndMarksEveryLine()
    {
        await using var doc = await LoadAsync(ListField(1 << 21, "/V (2) /I [1]"), Ct);
        doc.GetFormFields()[0].ShouldBe(new FormField("list", "Ch", "2"));
        await FillManyAsync(doc, "Three", "1");
        await using var reloaded = await SaveAndReloadAsync(doc, Ct);

        reloaded.GetFormFields()[0].Values.ShouldBe(["1", "3"]);
        ((PdfArray)Annotation(reloaded, 0)["I"]!).Elements.Select(static e => ((PdfInteger)e).Value).ShouldBe([0, 2]);
        Appearance(reloaded, 0).Text.Split(" re\nf").Length.ShouldBe(3); // two bars

        await FillManyAsync(reloaded);
        reloaded.GetFormFields()[0].Value.ShouldBeNull();
        Annotation(reloaded, 0)["I"].ShouldBeNull();
        Appearance(reloaded, 0).Text.Split(" re\nf").Length.ShouldBe(1);
    }

    [Fact]
    public async Task Fill_SeveralValues_NeedTheMultiSelectFlag()
    {
        await using var doc = await LoadAsync(ListField(0, "/V (2)"), Ct);
        await Should.ThrowAsync<ArgumentException>(() => FillManyAsync(doc, "1", "3"));
        doc.GetFormFields()[0].Value.ShouldBe("2");
    }

    [Fact]
    public async Task Flatten_MultiSelect_PaintsTheSelection()
    {
        await using var doc = await LoadAsync(ListField(1 << 21, "/V [(1) (3)]"), Ct);
        await new FormFiller().FlattenAsync(doc, Ct);
        doc.Pages[1].ExtractText().ShouldContain("Three");
        doc.Pages[1].GetTextSpans().Count.ShouldBe(3);
    }

    [Fact]
    public async Task Flatten_PaintsEveryFieldAtItsPlace()
    {
        // The page leaves a changed coordinate system and an open "q" behind; its resources are inherited.
        var pdf = Build(
            "6 0 R 7 0 R 8 0 R",
            "6 0 R 7 0 R 8 0 R 11 0 R",
            "q 2 0 0 2 0 0 cm BT /F1 10 Tf 10 10 Td (Page) Tj ET",
            $"<< {Wd} /FT /Tx /T (name) /V (Shown) /Rect [100 520 300 545] >>",
            $"<< {Wd} /FT /Btn /T (agree) /V /Yes /AS /Yes /Rect [100 440 120 460] /AP << /N << /Yes 9 0 R >> >> >>",
            "<< /Type /Annot /Subtype /Widget /F 2 /FT /Tx /T (hidden) /V (Hidden) /Rect [100 100 200 120] /AP << /N 10 0 R >> >>",
            Form("BT /F1 5 Tf (Mark) Tj ET", "10 10", "/Resources << /Font << /F1 5 0 R >> >>"),
            Form("BT /F1 5 Tf (Hidden) Tj ET", "10 10", "/Resources << /Font << /F1 5 0 R >> >>"),
            "<< /Type /Annot /Subtype /Link /Rect [0 0 50 50] >>"
        );
        await using var loaded = await LoadAsync(pdf, Ct);
        await new FormFiller().FlattenAsync(loaded, Ct);
        await using var doc = await SaveAndReloadAsync(loaded, Ct);

        doc.GetFormFields().ShouldBeEmpty();
        doc.Pages[1].GetAnnotations().ShouldHaveSingleItem().Subtype.ShouldBe(AnnotationSubtype.Link);
        var spans = doc.Pages[1].GetTextSpans();
        spans.Select(static s => s.Text).ShouldBe(["Shown", "Mark", "Page"]);
        ((double)spans[0].X).ShouldBe(102, 0.01);
        ((double)spans[0].Y).ShouldBeInRange(521, 535);
        ((double)spans[1].X).ShouldBe(100, 0.01);
        ((double)spans[1].Y).ShouldBe(440, 0.01);
        ((double)spans[2].X).ShouldBe(20, 0.01);
    }

    [
        Theory,
        InlineData("€ – “ä”", "\u0080 \u0096 \u0093\u00E4\u0094")
    ]
    public async Task DrawText_UsesTheCodesOfTheDeclaredEncoding(string text, string codes)
    {
        await using var doc = await LoadAsync(PdfFixtures.SinglePage(), Ct);
        await new PageContentEditor().DrawTextAsync(doc, 1, text, 72, 300, ct: Ct);
        await using var reloaded = await SaveAndReloadAsync(doc, Ct);
        reloaded.Pages[1].ExtractText().ShouldBe(text);
        reloaded.Pages[1].GetContentOperators().ShouldContain(o => o.Name == "Tj" && Encoding.Latin1.GetString(((PdfString)o.Operands[0]).Bytes.ToArray()) == codes);
    }

    [
        Theory,
        InlineData("Привет"),
        InlineData("漢字"),
        InlineData("😀")
    ]
    public async Task DrawText_TextTheFontCannotShow_IsAnError(string text)
    {
        await using var doc = await LoadAsync(PdfFixtures.SinglePage(), Ct);
        await Should.ThrowAsync<PdfException>(() => new PageContentEditor().DrawTextAsync(doc, 1, text, 72, 300, ct: Ct));
        await Should.ThrowAsync<PdfException>(() => new StampApplier().StampAsync(doc, new TextStamp(text, 1, 1), Ct));
        await Should.ThrowAsync<PdfException>(() => Processor.LoadFromTxtAsync(text, cancellationToken: Ct));
    }

    [Fact]
    public async Task DrawText_SymbolFonts_TakeTheCharacterOrItsCode()
    {
        await using var doc = await LoadAsync(PdfFixtures.SinglePage(), Ct);
        var editor = new PageContentEditor();
        await editor.DrawTextAsync(doc, 1, "α✓", 72, 300, new TextDrawOptions { FontName = "Symbol" }, Ct).ShouldThrowAsync<PdfException>();
        await editor.DrawTextAsync(doc, 1, "✔4", 72, 300, new TextDrawOptions { FontName = "ZapfDingbats" }, Ct);
        doc.Pages[1].ExtractText().ShouldBe("✔✔");
    }
}
