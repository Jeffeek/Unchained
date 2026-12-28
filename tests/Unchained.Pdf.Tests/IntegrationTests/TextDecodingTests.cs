using Shouldly;
using Unchained.Pdf.Content;
using Unchained.Pdf.Models;
using Unchained.Pdf.Tests.Shared;
using Xunit;

namespace Unchained.Pdf.Tests.IntegrationTests;

/// <summary>Character codes become the text that the font defines (ISO 32000-1 §9.10, Annex D, §14.9.4).</summary>
public sealed class TextDecodingTests : PdfTestBase
{
    private const string Helvetica = "/Type /Font /Subtype /Type1 /BaseFont /Helvetica";

    private static string Stream(string data, string entries = "") => $"<< {entries} /Length {data.Length} >>\nstream\n{data}\nendstream";

    // Objects: 4 font, 5 content, 6 ToUnicode, 7 descendant font.
    private static async Task<IReadOnlyList<TextSpan>> SpansAsync(string content, string font = Helvetica, string toUnicode = "", string descendant = "", string resources = "")
    {
        var pdf = RawPdfBuilder.Build(
            [
                "<< /Type /Catalog /Pages 2 0 R >>", $"<< /Type /Pages /Kids [3 0 R] /Count 1 /Resources << /Font << /F1 4 0 R >> {resources} >> >>",
                "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 400 600] /Contents 5 0 R >>", $"<< {font} >>", Stream(content), Stream(toUnicode),
                $"<< /Type /Font /Subtype /CIDFontType2 /BaseFont /X /DW 500 {descendant} >>"
            ]
        );
        await using var doc = await LoadAsync(pdf, TestContext.Current.CancellationToken);
        return doc.Pages[1].GetTextSpans();
    }

    private static async Task<string> TextAsync(string content, string font = Helvetica, string toUnicode = "", string descendant = "", string resources = "") =>
        TextExtractor.SpansToText(await SpansAsync(content, font, toUnicode, descendant, resources));

    private static string Show(string text) => $"BT /F1 20 Tf 50 500 Td {text} Tj ET";

    private static Task<string> CompositeAsync(string shown, string mappings, string encoding = "/Identity-H") => TextAsync(
        $"BT /F1 20 Tf 50 500 Td {shown} ET",
        $"/Type /Font /Subtype /Type0 /BaseFont /X /Encoding {encoding} /DescendantFonts [7 0 R] /ToUnicode 6 0 R",
        $"begincmap 1 begincodespacerange <0000> <FFFF> endcodespacerange {mappings} endcmap"
    );

    [
        Theory,
        InlineData("<00010002> Tj"),
        InlineData("[<0001> 10 <0002>] TJ"),
        InlineData("<00010002> '"),
        InlineData("0 0 <00010002> \"")
    ]
    public async Task EveryShowOperator_UsesToUnicode(string shown) =>
        (await CompositeAsync(shown, "2 beginbfchar <0001> <041C> <0002> <0438> endbfchar")).ShouldBe("Ми");

    [
        Theory,
        InlineData("1 beginbfchar <0001> <006600660069> endbfchar", "ffi"),
        InlineData("1 beginbfchar <0001> <D83DDE00> endbfchar", "\U0001F600"),
        InlineData("1 beginbfrange <0000> <0001> <D83DDE00> endbfrange", "\U0001F601"),
        InlineData("1 beginbfrange <0000> <0001> <00410061> endbfrange", "Ab"),
        InlineData("1 beginbfrange <0000> <0005> [<0041> <00780079>] endbfrange", "xy"),
        InlineData("1 beginbfrange\n<0000>\n<0001>\n<0040>\nendbfrange", "A"),
        InlineData("1 beginbfchar <0001> <0000> endbfchar", "\uFFFD"),
        InlineData("1 beginbfchar <0001> <D83D> endbfchar", "\uFFFD"),
        InlineData("", "\uFFFD")
    ]
    public async Task ToUnicode_IsReadCompletely(string mappings, string expected) =>
        (await CompositeAsync("<0001> Tj", mappings)).ShouldBe(expected);

    [Fact]
    public async Task ToUnicode_ThatCoversEverything_DoesNotHang() =>
        (await CompositeAsync("<0041> Tj", "1 beginbfrange <00000000> <FFFFFFFF> <0000> endbfrange")).ShouldBe("A");

    [
        Theory,
        InlineData("/UniJIS-UCS2-H", "<65E50041>", "日A"),
        InlineData("/UniJIS-UTF16-H", "<D842DFB70041>", "\U00020BB7A")
    ]
    public async Task UnicodeCMaps_NeedNoTables(string encoding, string shown, string expected) =>
        (await TextAsync(Show(shown), $"/Type /Font /Subtype /Type0 /BaseFont /X /Encoding {encoding} /DescendantFonts [7 0 R]")).ShouldBe(expected);

    [
        Theory,
        InlineData("/Encoding /WinAnsiEncoding", @"(\200 \226 caf\351 \223)", "€ – café “"),
        InlineData("/Encoding /MacRomanEncoding", @"(caf\216 \245 \336)", "café • ﬁ"),
        InlineData("/Encoding /StandardEncoding", @"('\256\341\267)", "’ﬁÆ•"),
        InlineData("", @"(\252)", "“"),
        InlineData("/Encoding << /BaseEncoding /WinAnsiEncoding /Differences [1 /A /fi /uni20AC 20 /afii10017 /Scaron /f_i.alt /u1F600] >>", @"(\001\002\003\024\025\026\027\351)", "AﬁАŠfi\U0001F600é", "€"),
        InlineData("/Encoding << /Differences [65 /g45 /.notdef /Omega] >>", "(ABC)", "AΩ")
    ]
    public async Task SimpleFonts_FollowTheirEncoding(string encoding, string shown, string expected, string also = "")
    {
        var text = await TextAsync(Show(shown), $"{Helvetica} {encoding}");
        text.Replace("€", also.Length > 0 ? string.Empty : "€").ShouldBe(expected);
        text.ShouldContain(also);
    }

    [Fact]
    public async Task EmbeddedType1_UsesTheEncodingOfTheProgram() =>
        // Object 6 is the font program here; its codes have nothing to do with ASCII.
        (await TextAsync(
            Show("(;ab)"),
            "/Type /Font /Subtype /Type1 /BaseFont /CMSY10 /FontDescriptor << /Type /FontDescriptor /FontFile 6 0 R >> /Encoding << /Differences [98 /Omega] >>",
            "%!PS-AdobeFont-1.0\n/Encoding 256 array\ndup 59 /emptyset put\ndup 97/arrowright put\ndup 98 /x put\ncurrentfile eexec dup 97 /y put"
        )).ShouldBe("∅→Ω");

    [
        Theory,
        InlineData("Symbol", @"(abg \245\345\376)", "αβγ ∞∑⎭"),
        InlineData("ZapfDingbats", @"(4l\254\324\376)", "✔●①➔➾"),
        InlineData("ABCDEF+Symbol", "(p)", "π")
    ]
    public async Task SymbolFonts_HaveTheirOwnEncoding(string font, string shown, string expected) =>
        (await TextAsync(Show(shown), $"/Type /Font /Subtype /Type1 /BaseFont /{font}")).ShouldBe(expected);

    [
        Theory,
        InlineData("[(Hel) 20 (lo) -400 (World)] TJ", "Hello World"),
        InlineData("[(A) -120 (V)] TJ", "AV"),
        InlineData("[(One ) -400 (two)] TJ", "One two")
    ]
    public async Task Gaps_BecomeSpaces_ButKerningDoesNot(string shown, string expected) =>
        (await TextAsync($"BT /F1 24 Tf 50 500 Td {shown} ET")).ShouldBe(expected);

    [Fact]
    public async Task Widths_ComeFromTheFont()
    {
        // The page scales the text, and the font says that every letter is one em wide.
        var span = (await SpansAsync(
            "BT /F1 1 Tf 12 0 0 12 50 500 Tm (ab) Tj ET",
            "/Type /Font /Subtype /TrueType /BaseFont /X /FirstChar 97 /LastChar 98 /Widths [1000 1000]"
        )).ShouldHaveSingleItem();

        span.Width.ShouldBe(24, 0.001);
        span.FontSize.ShouldBe(12, 0.001);
    }

    [
        Theory,
        InlineData("/Span << /ActualText (Real) >> BDC (Xyz) Tj (More) Tj EMC", "Real"),
        InlineData("/Span /P1 BDC (Xyz) Tj EMC", "Named"),
        InlineData("/Span << /ActualText (Outer) >> BDC (a) Tj /Span << /ActualText (Inner) >> BDC (b) Tj EMC (c) Tj EMC (d) Tj", "Outerd"),
        InlineData("/Span << /ActualText () >> BDC (-) Tj EMC (next) Tj", "next"),
        InlineData("/P << /MCID 0 >> BDC (Plain) Tj EMC", "Plain")
    ]
    public async Task ActualText_ReplacesTheGlyphs(string shown, string expected) =>
        (await TextAsync($"BT /F1 24 Tf 50 500 Td {shown} ET", resources: "/Properties << /P1 << /ActualText (Named) >> >>")).ShouldBe(expected);

    [Fact]
    public async Task HebrewDrawnFromLeftToRight_IsReadFromRightToLeft()
    {
        // Codes 1 to 5 are alef to he; the page shows "dalet gimel  bet alef".
        const string map = "1 beginbfrange <0001> <0005> <05D0> endbfrange 1 beginbfrange <0020> <007A> <0020> endbfrange";
        (await CompositeAsync("[<00040003> -600 <00020001>] TJ", map)).ShouldBe("אב גד");
        (await CompositeAsync("<003400330020000200010020> Tj", map)).ShouldBe("43 אב ");
    }

    [
        Theory,
        InlineData("0 1 -1 0 200 200 Tm [(Side) -400 (ways)] TJ"),
        InlineData(".707 .707 -.707 .707 50 50 Tm (Side) Tj ( ) Tj (ways) Tj"),
        InlineData("-1 0 0 -1 300 300 Tm [(Side) -400 (ways)] TJ")
    ]
    public async Task TurnedText_StaysTogether(string shown) =>
        (await TextAsync($"BT /F1 24 Tf {shown} ET")).ShouldBe("Side ways");

    [Fact]
    public async Task StateBeforeTheTextObject_AndRestoredState_AreUsed()
    {
        // q and Q save and restore the text state too (§8.4.1).
        var spans = await SpansAsync("/F1 20 Tf q /F1 5 Tf BT 50 500 Td (small) Tj ET Q BT 50 400 Td (large) Tj ET");
        spans.Select(static s => (s.Text, s.FontSize)).ShouldBe([("small", 5), ("large", 20)]);
    }

    [Fact]
    public void GlyphNames_CoverTheStandardLatinSet()
    {
        foreach (var (name, text) in (IEnumerable<(string, string)>)[("space", " "), ("Aacute", "Á"), ("zcaron", "ž"), ("Ohungarumlaut", "Ő"), ("commaaccent", null!), ("afii10049", "Я"), ("afii10097", "я"), ("afii10071", "ё"), ("uni00410042", "AB"), ("a.sc", "a"), ("nonsense", null!)])
            GlyphNames.ToText(name).ShouldBe(text);
    }
}
