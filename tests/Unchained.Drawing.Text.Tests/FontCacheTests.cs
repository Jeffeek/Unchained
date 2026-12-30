using Shouldly;
using Unchained.Drawing.Constants;
using Xunit;

namespace Unchained.Drawing.Text.Tests;

/// <summary>
///     Direct unit tests for <see cref="FontCache" /> — substitute-font selection across the Standard
///     14 family, embedded-byte caching, the malformed-font fallback, and the
///     <see cref="FontCache.DiagnoseGlyphRender" /> success/failure summaries. Requires the FreeType2
///     native library; skipped when it is unavailable.
/// </summary>
public sealed class FontCacheTests
{
    [
        Theory,
        InlineData("Helvetica-Bold"),
        InlineData("Helvetica-BoldOblique"),
        InlineData("Arial-Bold"),
        InlineData("Arial-BoldItalic"),
        InlineData("Helvetica-Oblique"),
        InlineData("Arial-Italic"),
        InlineData("Helvetica"),
        InlineData("Arial"),
        InlineData("Calibri"),
        InlineData(FontFallbackNames.TimesBold),
        InlineData("Times-BoldItalic"),
        InlineData("Times-Roman"),
        InlineData("Times-Italic"),
        InlineData("Courier"),
        InlineData("Courier-Bold"),
        InlineData("Courier-Oblique"),
        InlineData("Courier-BoldOblique"),
        InlineData("SomeUnknownFont")
    ]
    public void GetFace_SubstituteFonts_ResolveWithoutThrowing(string fontName)
    {
        using var cache = new FontCache();
        var face = cache.GetFace(fontName);
        face.ShouldNotBeNull();
    }

    [Fact]
    public void GetFonts_SameKey_ReturnsCachedInstance()
    {
        using var cache = new FontCache();
        var (face, hbFont) = cache.GetFonts("Helvetica");
        var second = cache.GetFonts("Helvetica");

        second.Face.ShouldBeSameAs(face);
        second.HbFont.ShouldBeSameAs(hbFont);
    }

    [Fact]
    public void GetFace_Liberation_IsAFontOfItsOwn_AndHelveticaStaysTheSame()
    {
        using var cache = new FontCache();
        double WidthOfM(string font) => cache.GetFace(font) is var face ? face.GetOutline(face.GetCharIndex('m'))!.Advance : 0;

        foreach (var name in from family in new[] { "Sans", "Serif", "Mono" } from style in new[] { "Regular", "Bold", "Italic", "BoldItalic" } select $"Liberation{family}-{style}")
            cache.GetFace(name).GetCharIndex('m').ShouldBeGreaterThan(0u);
        WidthOfM("LiberationSans-Regular").ShouldBe(0.833, 0.001);
        WidthOfM("Helvetica").ShouldBe(0.974, 0.001);
    }

    [Fact]
    public void GetCjkFace_EveryFaceHasHanAndHangul_AndAllReadTheSameData()
    {
        using var cache = new FontCache();
        using var other = new FontCache();
        var faces = Enum.GetValues<CjkFace>().Select(cache.GetCjkFace).ToList();

        foreach (var face in faces)
        {
            face.GetCharIndex('漢').ShouldBeGreaterThan(0u);
            face.GetCharIndex('한').ShouldBeGreaterThan(0u);
            face.IsSubstitute.ShouldBeTrue();
        }

        // U+76F4 is written differently in Japan and in mainland China.
        cache.GetCjkFace(CjkFace.Japanese).GetCharIndex('直').ShouldNotBe(cache.GetCjkFace(CjkFace.SimplifiedChinese).GetCharIndex('直'));
        cache.GetCjkFace(CjkFace.Korean).ShouldBeSameAs(faces[(int)CjkFace.Korean]);
        // Nothing is copied: every face of every cache reads the same memory.
        faces.Append(other.GetCjkFace(CjkFace.Japanese)).Select(static f => f.Data).Distinct().Count().ShouldBe(1);
    }

    [Fact]
    public void GetVerticalGlyph_IsTheFormThatVerticalWritingNeeds()
    {
        using var cache = new FontCache();
        var face = cache.GetCjkFace(CjkFace.Japanese);
        foreach (var character in "、。「」（）ー")
            cache.GetVerticalGlyph(CjkFace.Japanese, character).ShouldBeGreaterThan(0u, character.ToString());
        cache.GetVerticalGlyph(CjkFace.Japanese, '漢').ShouldBe(0u);

        // The ideographic full stop moves from the lower left of the em square to the upper right.
        var points = face.GetOutline(cache.GetVerticalGlyph(CjkFace.Japanese, '。'))!.Contours.SelectMany(static c => c).ToList();
        points.Min(static p => p.X).ShouldBeGreaterThan(0.5);
        points.Min(static p => p.Y).ShouldBeGreaterThan(0.38);
    }

    [Fact]
    public void GetOutline_Emboldened_GrowsAroundItsMiddle_AndKeepsItsAdvance()
    {
        using var cache = new FontCache();
        var face = cache.GetCjkFace(CjkFace.Japanese);
        var glyph = face.GetCharIndex('一');

        var regular = face.GetOutline(glyph)!;
        var bold = face.GetOutline(glyph, 0.04)!;

        (double Left, double Bottom, double Right, double Top) Box(GlyphOutline outline)
        {
            var points = outline.Contours.SelectMany(static c => c).ToList();
            return (points.Min(static p => p.X), points.Min(static p => p.Y), points.Max(static p => p.X), points.Max(static p => p.Y));
        }

        var (before, after) = (Box(regular), Box(bold));
        (before.Left - after.Left).ShouldBe(0.02, 0.003);
        (after.Right - before.Right).ShouldBe(0.02, 0.003);
        (before.Bottom - after.Bottom).ShouldBe(0.02, 0.003);
        (after.Top - before.Top).ShouldBe(0.02, 0.003);
        bold.Advance.ShouldBe(regular.Advance);
        // Only the loaded copy changed.
        Box(face.GetOutline(glyph)!).ShouldBe(before);
    }

    [Fact]
    public void GetFonts_EmbeddedBytes_AreUsed()
    {
        var bytes = BundledFonts.DejaVuSansRegular();
        using var cache = new FontCache();
        var (face, _) = cache.GetFonts("Embedded+Font", bytes);
        face.ShouldNotBeNull();
    }

    [Fact]
    public void GetFonts_MalformedEmbeddedBytes_FallsBackToSubstitute()
    {
        // Garbage "font" bytes: CreatePair throws, GetFonts falls back to the substitute font.
        var garbage = new byte[256];
        new Random(7).NextBytes(garbage);

        using var cache = new FontCache();
        var (face, _) = cache.GetFonts("Helvetica", garbage);
        face.ShouldNotBeNull();
    }

    [Fact]
    public void Dispose_IsIdempotent()
    {
        var cache = new FontCache();
        cache.GetFace("Helvetica");
        cache.Dispose();
        Should.NotThrow(cache.Dispose);
    }

    [Fact]
    public void DiagnoseGlyphRender_KnownGlyph_ReturnsOkSummary()
    {
        using var cache = new FontCache();
        var result = cache.DiagnoseGlyphRender("Helvetica", null, 'A', 24);
        result.ShouldStartWith("OK:");
        result.ShouldContain("glyphId=");
    }

    [Fact]
    public void DiagnoseGlyphRender_ReturnsStringNeverThrows()
    {
        using var cache = new FontCache();
        // A control character may produce a .notdef glyph but must still return a summary string.
        var result = cache.DiagnoseGlyphRender("Courier", null, '\0', 12);
        result.ShouldNotBeNullOrEmpty();
    }

    [Fact]
    public void GetFonts_SameNameWithAnotherProgram_IsAnotherFont()
    {
        using var cache = new FontCache();
        var sans = BundledFonts.DejaVuSansRegular();
        var bold = BundledFonts.DejaVuSansBold();

        var first = cache.GetFonts("Font", sans).Face;
        cache.GetFonts("Font", bold).Face.ShouldNotBeSameAs(first);
        cache.GetFonts("Font", [.. sans]).Face.ShouldBeSameAs(first);
        first.IsSubstitute.ShouldBeFalse();
        cache.GetFonts("Helvetica").Face.IsSubstitute.ShouldBeTrue();
    }
}
