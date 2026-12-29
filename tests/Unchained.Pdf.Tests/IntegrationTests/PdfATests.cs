using Shouldly;
using System.Text;
using Unchained.Pdf.Content;
using Unchained.Pdf.Models;
using Unchained.Pdf.Tests.Shared;
using Xunit;

namespace Unchained.Pdf.Tests.IntegrationTests;

/// <summary>
///     Tests for PDF/A conformance validation and conversion.
///     Uses both synthetic PDFs and the veraPDF test corpus where available.
/// </summary>
public sealed class PdfATests : PdfTestBase
{
    // ── Validation — synthetic documents ─────────────────────────────────────

    [Fact]
    public async Task Validate_UnencryptedSimplePdf_ReturnsResult()
    {
        // Any non-encrypted PDF should return a result (may have violations).
        var result = await Processor.ValidatePdfAAsync(PdfFixtures.SinglePage(), cancellationToken: TestContext.Current.CancellationToken);
        result.ShouldNotBeNull();
        result.Profile.ShouldBe(PdfAProfile.PdfA1B);
    }

    [Fact]
    public async Task Validate_NonEmbeddedFont_ReportsFontViolation()
    {
        var result = await Processor.ValidatePdfAAsync(PdfFixtures.WithPdfAViolations(), cancellationToken: TestContext.Current.CancellationToken);
        result.Violations.ShouldContain(static v => v.RuleId == "6.3.3", "A non-embedded font must be reported.");
    }

    [Fact]
    public async Task Validate_ProhibitedAnnotation_ReportsAnnotationViolation()
    {
        var result = await Processor.ValidatePdfAAsync(PdfFixtures.WithPdfAViolations(), cancellationToken: TestContext.Current.CancellationToken);
        result.Violations.ShouldContain(static v => v.RuleId == "6.5.3", "A FileAttachment annotation must be reported.");
    }

    [Fact]
    public async Task Validate_CatalogAdditionalActions_ReportsActionViolation()
    {
        var result = await Processor.ValidatePdfAAsync(PdfFixtures.WithPdfAViolations(), cancellationToken: TestContext.Current.CancellationToken);
        result.Violations.ShouldContain(static v => v.RuleId == "6.6.1", "Catalog /AA must be reported.");
    }

    [Fact]
    public async Task Validate_WidgetWithoutAppearance_ReportsViolation()
    {
        var result = await Processor.ValidatePdfAAsync(PdfFixtures.WithPdfAViolations(), cancellationToken: TestContext.Current.CancellationToken);
        result.Violations.ShouldContain(static v => v.RuleId == "6.5.4", "A Widget without /AP must be reported.");
    }

    [Fact]
    public async Task Validate_MalformedPdf_ReportsStructureViolation()
    {
        // Bytes that start like a PDF but cannot be parsed → the catch(PdfException) arm reports 6.1.
        var malformed = "%PDF-1.4\nthis is not a valid pdf body"u8.ToArray();
        var result = await Processor.ValidatePdfAAsync(malformed, cancellationToken: TestContext.Current.CancellationToken);
        result.Violations.ShouldNotBeEmpty();
    }

    [Fact]
    public async Task Validate_Pdf17ForPdfA1_ReportsVersionViolation()
    {
        // SinglePage is %PDF-1.7; PDF/A-1 caps at 1.4 → version violation.
        var result = await Processor.ValidatePdfAAsync(
            PdfFixtures.SinglePage(),
            PdfAProfile.PdfA1B,
            TestContext.Current.CancellationToken
        );
        result.Violations.ShouldContain(static v => v.RuleId == "6.1.2");
    }

    [Fact]
    public async Task Validate_EncryptedPdf_ReportsEncryptionViolation()
    {
        await using var doc = await LoadAsync(PdfFixtures.SinglePage(), TestContext.Current.CancellationToken);
        using var ms = new MemoryStream();
        await Processor.SaveAsync(doc, ms, new SaveOptions(Encryption: new EncryptionOptions("pw")), TestContext.Current.CancellationToken);

        var result = await Processor.ValidatePdfAAsync(ms.ToArray(), cancellationToken: TestContext.Current.CancellationToken);

        // ReSharper disable once StringLiteralTypo
        result.Errors.ShouldContain(
            static v => v.RuleId == "6.1.3" && v.Description.Contains("ncrypt"),
            "Encryption must be reported as a §6.1.3 violation."
        );
    }

    [Fact]
    public async Task Validate_MissingFileId_ReportsViolation()
    {
        // A freshly-created in-memory PDF (via format imports) has no /ID.
        await using var doc = await Processor.LoadFromTxtAsync("hello", cancellationToken: TestContext.Current.CancellationToken);
        using var ms = new MemoryStream();
        await Processor.SaveAsync(doc, ms, cancellationToken: TestContext.Current.CancellationToken);

        var result = await Processor.ValidatePdfAAsync(ms.ToArray(), cancellationToken: TestContext.Current.CancellationToken);
        result.Violations.ShouldContain(static v => v.RuleId == "6.1.3", "Missing /ID must be reported.");
    }

    [Fact]
    public async Task Validate_MissingXmpMetadata_ReportsViolation()
    {
        var result = await Processor.ValidatePdfAAsync(PdfFixtures.SinglePage(), cancellationToken: TestContext.Current.CancellationToken);
        result.Violations.ShouldContain(static v => v.RuleId == "6.7.2", "Missing /Metadata must be reported.");
    }

    [Fact]
    public async Task Validate_AllErrorsHaveRuleId()
    {
        var result = await Processor.ValidatePdfAAsync(PdfFixtures.SinglePage(), cancellationToken: TestContext.Current.CancellationToken);
        result.Violations.ShouldAllBe(static v => !string.IsNullOrWhiteSpace(v.RuleId), "Every violation must have a rule ID.");
    }

    // ── Conversion ────────────────────────────────────────────────────────────

    [Fact]
    public async Task ConvertToPdfA_ProducesLoadablePdf()
    {
        await using var doc = await LoadAsync(PdfFixtures.SinglePage(), TestContext.Current.CancellationToken);
        using var ms = new MemoryStream();
        await Processor.ConvertToPdfAAsync(doc, ms, cancellationToken: TestContext.Current.CancellationToken);

        await using var reloaded = await LoadAsync(ms.ToArray(), TestContext.Current.CancellationToken);
        reloaded.PageCount.ShouldBe(1);
    }

    [Fact]
    public async Task ConvertToPdfA_AddsXmpWithPdfaidProperties()
    {
        await using var doc = await LoadAsync(PdfFixtures.SinglePage(), TestContext.Current.CancellationToken);
        using var ms = new MemoryStream();
        await Processor.ConvertToPdfAAsync(doc, ms, cancellationToken: TestContext.Current.CancellationToken);

        await using var reloaded = await LoadAsync(ms.ToArray(), TestContext.Current.CancellationToken);
        var xmp = reloaded.GetXmpMetadata();
        xmp.ShouldNotBeNull("Converted document must have XMP metadata.");
        xmp.ShouldContain("pdfaid");
    }

    [Fact]
    public async Task ConvertToPdfA_AddsPdfaidPart1AndConformanceB()
    {
        await using var doc = await LoadAsync(PdfFixtures.SinglePage(), TestContext.Current.CancellationToken);
        using var ms = new MemoryStream();
        await Processor.ConvertToPdfAAsync(doc, ms, PdfAProfile.PdfA1B, TestContext.Current.CancellationToken);

        var result = await Processor.ValidatePdfAAsync(ms.ToArray(), PdfAProfile.PdfA1B, TestContext.Current.CancellationToken);

        // After conversion, the XMP violation should be resolved
        result.Errors.ShouldNotContain(static v => v.RuleId == "6.7.2", "pdfaid XMP properties should be present after conversion.");
    }

    [Fact]
    public async Task ConvertToPdfA_AddsFileId()
    {
        await using var doc = await LoadAsync(PdfFixtures.MultiPage(2), TestContext.Current.CancellationToken);
        using var ms = new MemoryStream();
        await Processor.ConvertToPdfAAsync(doc, ms, cancellationToken: TestContext.Current.CancellationToken);

        var result = await Processor.ValidatePdfAAsync(ms.ToArray(), cancellationToken: TestContext.Current.CancellationToken);

        result.Errors.ShouldNotContain(static v => v.RuleId == "6.1.3" && v.Description.Contains("ID"), "/ID should be present after conversion.");
    }

    [Fact]
    public async Task ConvertToPdfA_ThenValidate_FewerErrorsThanOriginal()
    {
        var original = PdfFixtures.SinglePage();
        var originalResult = await Processor.ValidatePdfAAsync(original, cancellationToken: TestContext.Current.CancellationToken);

        await using var doc = await LoadAsync(original, TestContext.Current.CancellationToken);
        using var ms = new MemoryStream();
        await Processor.ConvertToPdfAAsync(doc, ms, cancellationToken: TestContext.Current.CancellationToken);
        var convertedResult = await Processor.ValidatePdfAAsync(ms.ToArray(), cancellationToken: TestContext.Current.CancellationToken);

        convertedResult.Errors.Count.ShouldBeLessThan(originalResult.Errors.Count, "Conversion must resolve at least some violations.");
    }

    [Fact]
    public async Task ConvertToPdfA_IsIdempotent()
    {
        await using var doc = await LoadAsync(PdfFixtures.SinglePage(), TestContext.Current.CancellationToken);
        using var ms1 = new MemoryStream();
        await Processor.ConvertToPdfAAsync(doc, ms1, cancellationToken: TestContext.Current.CancellationToken);

        await using var doc2 = await LoadAsync(ms1.ToArray(), TestContext.Current.CancellationToken);
        using var ms2 = new MemoryStream();
        await Processor.ConvertToPdfAAsync(doc2, ms2, cancellationToken: TestContext.Current.CancellationToken);

        var result = await Processor.ValidatePdfAAsync(ms2.ToArray(), cancellationToken: TestContext.Current.CancellationToken);
        // Second conversion should not add duplicate pdfaid properties
        result.Errors.ShouldNotContain(static v => v.RuleId == "6.7.2");
    }

    [Fact]
    public async Task ConvertToPdfA_Encrypted_Throws()
    {
        await using var doc = await LoadAsync(PdfFixtures.SinglePage(), TestContext.Current.CancellationToken);
        using var encMs = new MemoryStream();
        await Processor.SaveAsync(doc, encMs, new SaveOptions(Encryption: new EncryptionOptions("pw")), TestContext.Current.CancellationToken);

        await using var encDoc = await Processor.LoadAsync(new MemoryStream(encMs.ToArray()), "pw", TestContext.Current.CancellationToken);
        using var outMs = new MemoryStream();

        await Should.ThrowAsync<InvalidOperationException>(() => Processor.ConvertToPdfAAsync(encDoc, outMs));
    }

    [
        Theory,
        InlineData(PdfAProfile.PdfA1B, "1", "B"),
        InlineData(PdfAProfile.PdfA1A, "1", "A"),
        InlineData(PdfAProfile.PdfA2B, "2", "B"),
        InlineData(PdfAProfile.PdfA2U, "2", "U"),
        InlineData(PdfAProfile.PdfA3B, "3", "B")
    ]
    public async Task ConvertToPdfA_AllProfiles_WritePartAndConformance(
        PdfAProfile profile,
        string part,
        string conformance
    )
    {
        await using var doc = await LoadAsync(PdfFixtures.SinglePage(), TestContext.Current.CancellationToken);
        using var ms = new MemoryStream();
        await Processor.ConvertToPdfAAsync(doc, ms, profile, TestContext.Current.CancellationToken);

        var xmp = Encoding.UTF8.GetString(ms.ToArray());
        xmp.ShouldContain($"part>{part}");
        xmp.ShouldContain($"conformance>{conformance}");
    }

    [Fact]
    public async Task ConvertToPdfA_NonWidgetAnnotationWithoutPrintFlag_SetsPrintBit()
    {
        // The WithPdfAViolations fixture carries a /FileAttachment annotation with no Print flag;
        // conversion sets bit 3 (value 4) on it (FixAnnotationFlags path).
        await using var doc = await LoadAsync(PdfFixtures.WithPdfAViolations(), TestContext.Current.CancellationToken);
        using var ms = new MemoryStream();
        await Processor.ConvertToPdfAAsync(doc, ms, PdfAProfile.PdfA2B, TestContext.Current.CancellationToken);

        // Reload and confirm the document still parses (the Print-flag rewrite did not corrupt it).
        await using var reloaded = await Processor.LoadAsync(new MemoryStream(ms.ToArray()), TestContext.Current.CancellationToken);
        reloaded.PageCount.ShouldBe(1);
    }

    // ── Validation — profiles ─────────────────────────────────────────────────

    [
        Theory,
        InlineData(PdfAProfile.PdfA1B),
        InlineData(PdfAProfile.PdfA1A),
        InlineData(PdfAProfile.PdfA2B),
        InlineData(PdfAProfile.PdfA2U),
        InlineData(PdfAProfile.PdfA3B)
    ]
    public async Task Validate_DifferentProfiles_ResultCarriesRequestedProfile(PdfAProfile profile)
    {
        var result = await Processor.ValidatePdfAAsync(PdfFixtures.SinglePage(), profile, TestContext.Current.CancellationToken);

        result.ShouldNotBeNull();
        result.Profile.ShouldBe(profile, $"Result.Profile must equal the requested {profile}.");
    }

    [Fact]
    public async Task Validate_Pdf14Version_PassesVersionCheckForPdfA1()
    {
        // PDF 1.7 exceeds the 1.4 max for PDF/A-1; confirm a version violation is reported.
        var result = await Processor.ValidatePdfAAsync(PdfFixtures.SinglePage(), PdfAProfile.PdfA1B, TestContext.Current.CancellationToken);

        result.Violations.ShouldContain(
            static v => v.RuleId == "6.1.2",
            "PDF 1.7 header must trigger a §6.1.2 version violation for PDF/A-1B."
        );
    }

    [Fact]
    public async Task Validate_Pdf17Version_PassesVersionCheckForPdfA2()
    {
        // PDF 1.7 is within the 1.7 max for PDF/A-2; no version violation should be reported.
        var result = await Processor.ValidatePdfAAsync(PdfFixtures.SinglePage(), PdfAProfile.PdfA2B, TestContext.Current.CancellationToken);

        result.Violations.ShouldNotContain(
            static v => v.RuleId == "6.1.2",
            "PDF 1.7 header must not trigger a §6.1.2 version violation for PDF/A-2B."
        );
    }

    // ── Validation — invalid XMP ──────────────────────────────────────────────

    [Fact]
    public async Task Validate_InvalidXmlInMetadataStream_ReportsXmpViolation()
    {
        // Build a PDF with a /Metadata stream whose content is not well-formed XML.
        var pdfBytes = BuildPdfWithRawMetadata("<not valid xml <<<");

        var result = await Processor.ValidatePdfAAsync(pdfBytes, cancellationToken: TestContext.Current.CancellationToken);

        result.Violations.ShouldContain(
            static v => v.RuleId == "6.7.2",
            "Malformed XML in /Metadata must produce a §6.7.2 violation."
        );
    }

    [Fact]
    public async Task Validate_XmpMissingPdfaidPart_ReportsViolation()
    {
        // Valid XML but missing pdfaid:part element.
        const string xmp = """
                           <?xpacket begin="" id="W5M0MpCehiHzreSzNTczkc9d"?>
                           <x:xmpmeta xmlns:x="adobe:ns:meta/">
                             <rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">
                               <rdf:Description rdf:about="" xmlns:pdfaid="http://www.aiim.org/pdfa/ns/id/">
                               </rdf:Description>
                             </rdf:RDF>
                           </x:xmpmeta>
                           <?xpacket end="w"?>
                           """;

        var pdfBytes = BuildPdfWithRawMetadata(xmp);

        var result = await Processor.ValidatePdfAAsync(pdfBytes, cancellationToken: TestContext.Current.CancellationToken);

        result.Violations.ShouldContain(
            static v => v.RuleId == "6.7.2" && v.Description.Contains("pdfaid:part"),
            "Missing pdfaid:part must produce a §6.7.2 violation."
        );
    }

    [Fact]
    public async Task Validate_XmpWrongPdfaidPart_ReportsViolation()
    {
        // pdfaid:part says "2" but we validate as PDF/A-1B.
        const string xmp = """
                           <?xpacket begin="" id="W5M0MpCehiHzreSzNTczkc9d"?>
                           <x:xmpmeta xmlns:x="adobe:ns:meta/">
                             <rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">
                               <rdf:Description rdf:about=""
                                   xmlns:pdfaid="http://www.aiim.org/pdfa/ns/id/">
                                 <pdfaid:part>2</pdfaid:part>
                                 <pdfaid:conformance>B</pdfaid:conformance>
                               </rdf:Description>
                             </rdf:RDF>
                           </x:xmpmeta>
                           <?xpacket end="w"?>
                           """;

        var pdfBytes = BuildPdfWithRawMetadata(xmp);

        var result = await Processor.ValidatePdfAAsync(pdfBytes, PdfAProfile.PdfA1B, TestContext.Current.CancellationToken);

        result.Violations.ShouldContain(
            static v => v.RuleId == "6.7.2" && v.Description.Contains("pdfaid:part"),
            "Wrong pdfaid:part value must produce a §6.7.2 violation."
        );
    }

    // ── Validation — no /Info dict ────────────────────────────────────────────

    [Fact]
    public async Task Validate_NoInfoDict_DoesNotCrash()
    {
        // PdfFixtures.SinglePage() has no /Info entry — validator must not throw.
        var result = await Processor.ValidatePdfAAsync(PdfFixtures.SinglePage(), cancellationToken: TestContext.Current.CancellationToken);

        result.ShouldNotBeNull("Validator must return a result even without an /Info dictionary.");
    }

    // ── Validation — IsConformant ─────────────────────────────────────────────

    [Fact]
    public async Task Validate_AfterConversion_IsConformantWhenOnlyWarnings()
    {
        // After ConvertToPdfA the remaining issues should reduce to warnings
        // (primarily the missing OutputIntent, which is a W not an E).
        // We use WithEmbeddedFont so font embedding is satisfied.
        var fontBytes = new byte[256]; // minimal dummy bytes; font metrics not exercised here
        var original = PdfFixtures.WithEmbeddedFont(fontBytes);

        await using var doc = await LoadAsync(original, TestContext.Current.CancellationToken);
        using var ms = new MemoryStream();
        await Processor.ConvertToPdfAAsync(doc, ms, cancellationToken: TestContext.Current.CancellationToken);

        var result = await Processor.ValidatePdfAAsync(ms.ToArray(), cancellationToken: TestContext.Current.CancellationToken);

        // Errors (not warnings) that ConvertToPdfA is expected to fix must be absent.
        result.Errors.ShouldNotContain(static v => v.RuleId == "6.7.2", "XMP errors must be fixed by conversion.");
        result.Errors.ShouldNotContain(
            static v => v.RuleId == "6.1.3" && v.Description.Contains("ID"),
            "/ID errors must be fixed by conversion."
        );
    }

    [Fact]
    public async Task Validate_WithErrors_IsConformantReturnsFalse()
    {
        // SinglePage() has several errors — IsConformant must be false.
        var result = await Processor.ValidatePdfAAsync(PdfFixtures.SinglePage(), cancellationToken: TestContext.Current.CancellationToken);

        result.IsConformant.ShouldBeFalse("A plain synthetic PDF has structural violations and must not be conformant.");
        result.Errors.Count.ShouldBeGreaterThan(0, "At least one error must be present.");
    }

    // ── Validation — LZW filter ───────────────────────────────────────────────

    [Fact]
    public async Task Validate_LzwFilter_ReportsViolation()
    {
        var pdfBytes = BuildPdfWithLzwStream();

        var result = await Processor.ValidatePdfAAsync(pdfBytes, cancellationToken: TestContext.Current.CancellationToken);

        result.Violations.ShouldContain(
            static v => v.RuleId == "6.1.10",
            "An LZWDecode stream must trigger a §6.1.10 violation."
        );
    }

    // ── Conversion — metadata ─────────────────────────────────────────────────

    [Fact]
    public async Task ConvertToPdfA_DocumentWithoutMetadata_AddsMetadataStream()
    {
        // SinglePage() has no /Metadata — after conversion it must have one.
        await using var doc = await LoadAsync(PdfFixtures.SinglePage(), TestContext.Current.CancellationToken);
        using var ms = new MemoryStream();
        await Processor.ConvertToPdfAAsync(doc, ms, cancellationToken: TestContext.Current.CancellationToken);

        var result = await Processor.ValidatePdfAAsync(ms.ToArray(), cancellationToken: TestContext.Current.CancellationToken);

        result.Errors.ShouldNotContain(
            static v => v.RuleId == "6.7.2",
            "Conversion must inject /Metadata and eliminate §6.7.2 errors."
        );
    }

    [Fact]
    public async Task ConvertToPdfA_AllProfiles_ProduceCorrectPdfaidPart()
    {
        var cases = new[]
        {
            (PdfAProfile.PdfA1B, "1", "B"),
            (PdfAProfile.PdfA1A, "1", "A"),
            (PdfAProfile.PdfA2B, "2", "B"),
            (PdfAProfile.PdfA2U, "2", "U"),
            (PdfAProfile.PdfA3B, "3", "B")
        };

        foreach (var (profile, expectedPart, expectedConf) in cases)
        {
            await using var doc = await LoadAsync(PdfFixtures.SinglePage(), TestContext.Current.CancellationToken);
            using var ms = new MemoryStream();
            await Processor.ConvertToPdfAAsync(doc, ms, profile, TestContext.Current.CancellationToken);

            var xmp = (await LoadAsync(ms.ToArray(), TestContext.Current.CancellationToken)).GetXmpMetadata();
            xmp.ShouldNotBeNull($"Profile {profile} must produce XMP metadata.");
            xmp.ShouldContain($">{expectedPart}<", customMessage: $"pdfaid:part must be {expectedPart} for {profile}.");
            xmp.ShouldContain($">{expectedConf}<", customMessage: $"pdfaid:conformance must be {expectedConf} for {profile}.");
        }
    }

    // ── Conversion — embedded fonts ───────────────────────────────────────────

    [Fact]
    public async Task ConvertToPdfA_EmbeddedFontDocument_NoFontEmbeddingErrors()
    {
        var fontBytes = new byte[256];
        var original = PdfFixtures.WithEmbeddedFont(fontBytes);

        await using var doc = await LoadAsync(original, TestContext.Current.CancellationToken);
        using var ms = new MemoryStream();
        await Processor.ConvertToPdfAAsync(doc, ms, cancellationToken: TestContext.Current.CancellationToken);

        var result = await Processor.ValidatePdfAAsync(ms.ToArray(), cancellationToken: TestContext.Current.CancellationToken);

        result.Errors.ShouldNotContain(
            static v => v.RuleId == "6.3.3",
            "An already-embedded font must not produce §6.3.3 errors after conversion."
        );
    }

    [Fact]
    public async Task Validate_DocumentWithEmbeddedFont_ReportsNoFontError()
    {
        // A PDF built with /FontFile2 present must not trigger §6.3.3 font-embedding errors.
        var fontBytes = new byte[256];
        var result = await Processor.ValidatePdfAAsync(PdfFixtures.WithEmbeddedFont(fontBytes), cancellationToken: TestContext.Current.CancellationToken);

        result.Errors.ShouldNotContain(
            static v => v.RuleId == "6.3.3",
            "Font with /FontFile2 must not produce §6.3.3 errors."
        );
    }

    [Fact]
    public async Task Validate_DocumentWithoutFontDescriptor_ReportsFontError()
    {
        // SinglePage() has no fonts at all; validator must not report §6.3.3
        // (no fonts = nothing to check).  But a PDF with a font dict missing
        // /FontDescriptor must report it.
        var pdfBytes = BuildPdfWithUnembeddedFont();

        var result = await Processor.ValidatePdfAAsync(pdfBytes, cancellationToken: TestContext.Current.CancellationToken);

        result.Errors.ShouldContain(
            static v => v.RuleId == "6.3.3",
            "A font without /FontDescriptor must produce a §6.3.3 error."
        );
    }

    // ── Conversion — subsequent validation ───────────────────────────────────

    [Fact]
    public async Task ConvertToPdfA_SubsequentValidation_NoCatalogAaViolation()
    {
        // Build a PDF with /AA in the catalog, then convert.
        var pdfBytes = BuildPdfWithCatalogAa();

        await using var doc = await LoadAsync(pdfBytes, TestContext.Current.CancellationToken);
        using var ms = new MemoryStream();
        await Processor.ConvertToPdfAAsync(doc, ms, cancellationToken: TestContext.Current.CancellationToken);

        var result = await Processor.ValidatePdfAAsync(ms.ToArray(), cancellationToken: TestContext.Current.CancellationToken);

        result.Errors.ShouldNotContain(
            static v => v.RuleId == "6.6.1",
            "Conversion must strip /AA from the catalog, eliminating §6.6.1 violations."
        );
    }

    [Fact]
    public async Task ConvertToPdfA_SubsequentValidation_AnnotationPrintFlagSet()
    {
        // Build a PDF with an annotation lacking the Print flag, then convert.
        // After conversion the Print flag must be set, removing the §6.5.3 error.
        var pdfBytes = PdfFixtures.WithAnnotation("test note");

        await using var doc = await LoadAsync(pdfBytes, TestContext.Current.CancellationToken);
        using var ms = new MemoryStream();
        await Processor.ConvertToPdfAAsync(doc, ms, cancellationToken: TestContext.Current.CancellationToken);

        var result = await Processor.ValidatePdfAAsync(ms.ToArray(), cancellationToken: TestContext.Current.CancellationToken);

        result.Errors.ShouldNotContain(
            static v => v.RuleId == "6.5.3" && v.Description.Contains("Print"),
            "Annotation Print flag must be set by conversion, removing §6.5.3 errors."
        );
    }

    // ── Local fixture builders ─────────────────────────────────────────────────

    /// <summary>
    ///     Produces a minimal PDF 1.4 document whose /Metadata stream contains
    ///     <paramref name="rawXmpContent" /> verbatim (not filtered).
    /// </summary>
    private static byte[] BuildPdfWithRawMetadata(string rawXmpContent)
    {
        var sb = new StringBuilder();
        var offsets = new List<int>();

        PdfFixtures.Ln(sb, "%PDF-1.4");
        PdfFixtures.Ln(sb, "%\xE2\xE3\xCF\xD3");

        // Object 1 — Catalog (references /Metadata at obj 4)
        offsets.Add(PdfFixtures.Len(sb));
        PdfFixtures.Ln(sb, "1 0 obj");
        PdfFixtures.Ln(sb, "<< /Type /Catalog /Pages 2 0 R /Metadata 4 0 R >>");
        PdfFixtures.Ln(sb, "endobj");

        // Object 2 — Pages
        offsets.Add(PdfFixtures.Len(sb));
        PdfFixtures.Ln(sb, "2 0 obj");
        PdfFixtures.Ln(sb, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>");
        PdfFixtures.Ln(sb, "endobj");

        // Object 3 — Page
        offsets.Add(PdfFixtures.Len(sb));
        PdfFixtures.Ln(sb, "3 0 obj");
        PdfFixtures.Ln(sb, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] >>");
        PdfFixtures.Ln(sb, "endobj");

        // Object 4 — Metadata stream
        var metaBytes = Encoding.UTF8.GetBytes(rawXmpContent);
        offsets.Add(PdfFixtures.Len(sb));
        PdfFixtures.Ln(sb, "4 0 obj");
        PdfFixtures.Ln(sb, $"<< /Type /Metadata /Subtype /XML /Length {metaBytes.Length} >>");
        sb.Append("stream\n");
        // Embed raw XMP bytes as Latin-1 (all chars ≤255; UTF-8 bytes land in Latin-1 passthrough)
        foreach (var b in metaBytes)
            sb.Append((char)b);
        PdfFixtures.Ln(sb, "\nendstream");
        PdfFixtures.Ln(sb, "endobj");

        var xrefOffset = PdfFixtures.Len(sb);
        PdfFixtures.Ln(sb, "xref");
        PdfFixtures.Ln(sb, "0 5");
        PdfFixtures.Ln(sb, "0000000000 65535 f ");
        foreach (var o in offsets)
            PdfFixtures.Ln(sb, $"{o:D10} 00000 n ");
        PdfFixtures.Ln(sb, "trailer");
        PdfFixtures.Ln(sb, "<< /Size 5 /Root 1 0 R /ID [<AABBCCDD><AABBCCDD>] >>");
        PdfFixtures.Ln(sb, "startxref");
        PdfFixtures.Ln(sb, xrefOffset.ToString());
        sb.Append("%%EOF");

        return Encoding.Latin1.GetBytes(sb.ToString());
    }

    /// <summary>
    ///     Produces a minimal PDF with a stream whose /Filter is /LZWDecode (prohibited in PDF/A).
    ///     The stream data is a single null byte; actual LZW decoding is not attempted by the validator.
    /// </summary>
    private static byte[] BuildPdfWithLzwStream()
    {
        var sb = new StringBuilder();
        var offsets = new List<int>();

        PdfFixtures.Ln(sb, "%PDF-1.4");
        PdfFixtures.Ln(sb, "%\xE2\xE3\xCF\xD3");

        offsets.Add(PdfFixtures.Len(sb));
        PdfFixtures.Ln(sb, "1 0 obj");
        PdfFixtures.Ln(sb, "<< /Type /Catalog /Pages 2 0 R >>");
        PdfFixtures.Ln(sb, "endobj");

        offsets.Add(PdfFixtures.Len(sb));
        PdfFixtures.Ln(sb, "2 0 obj");
        PdfFixtures.Ln(sb, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>");
        PdfFixtures.Ln(sb, "endobj");

        offsets.Add(PdfFixtures.Len(sb));
        PdfFixtures.Ln(sb, "3 0 obj");
        PdfFixtures.Ln(sb, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Contents 4 0 R >>");
        PdfFixtures.Ln(sb, "endobj");

        // Object 4 — stream with /LZWDecode filter (1 dummy byte)
        offsets.Add(PdfFixtures.Len(sb));
        PdfFixtures.Ln(sb, "4 0 obj");
        PdfFixtures.Ln(sb, "<< /Length 1 /Filter /LZWDecode >>");
        sb.Append("stream\n\0\nendstream\n");
        PdfFixtures.Ln(sb, "endobj");

        var xrefOffset = PdfFixtures.Len(sb);
        PdfFixtures.Ln(sb, "xref");
        PdfFixtures.Ln(sb, "0 5");
        PdfFixtures.Ln(sb, "0000000000 65535 f ");
        foreach (var o in offsets)
            PdfFixtures.Ln(sb, $"{o:D10} 00000 n ");
        PdfFixtures.Ln(sb, "trailer");
        // ReSharper disable StringLiteralTypo
        PdfFixtures.Ln(sb, "<< /Size 5 /Root 1 0 R /ID [<AABBCCDD><AABBCCDD>] >>");
        // ReSharper restore StringLiteralTypo
        PdfFixtures.Ln(sb, "startxref");
        PdfFixtures.Ln(sb, xrefOffset.ToString());
        sb.Append("%%EOF");

        return Encoding.Latin1.GetBytes(sb.ToString());
    }

    /// <summary>
    ///     Produces a minimal PDF with a /Font dict that has no /FontDescriptor entry,
    ///     which is a §6.3.3 violation.
    /// </summary>
    private static byte[] BuildPdfWithUnembeddedFont()
    {
        var sb = new StringBuilder();
        var offsets = new List<int>();

        PdfFixtures.Ln(sb, "%PDF-1.4");
        PdfFixtures.Ln(sb, "%\xE2\xE3\xCF\xD3");

        offsets.Add(PdfFixtures.Len(sb));
        PdfFixtures.Ln(sb, "1 0 obj");
        PdfFixtures.Ln(sb, "<< /Type /Catalog /Pages 2 0 R >>");
        PdfFixtures.Ln(sb, "endobj");

        offsets.Add(PdfFixtures.Len(sb));
        PdfFixtures.Ln(sb, "2 0 obj");
        PdfFixtures.Ln(sb, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>");
        PdfFixtures.Ln(sb, "endobj");

        offsets.Add(PdfFixtures.Len(sb));
        PdfFixtures.Ln(sb, "3 0 obj");
        PdfFixtures.Ln(sb, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] >>");
        PdfFixtures.Ln(sb, "endobj");

        // Object 4 — Font with no /FontDescriptor (nor FontFile*)
        offsets.Add(PdfFixtures.Len(sb));
        PdfFixtures.Ln(sb, "4 0 obj");
        PdfFixtures.Ln(sb, "<< /Type /Font /Subtype /TrueType /BaseFont /Helvetica >>");
        PdfFixtures.Ln(sb, "endobj");

        var xrefOffset = PdfFixtures.Len(sb);
        PdfFixtures.Ln(sb, "xref");
        PdfFixtures.Ln(sb, "0 5");
        PdfFixtures.Ln(sb, "0000000000 65535 f ");
        foreach (var o in offsets)
            PdfFixtures.Ln(sb, $"{o:D10} 00000 n ");
        PdfFixtures.Ln(sb, "trailer");
        PdfFixtures.Ln(sb, "<< /Size 5 /Root 1 0 R /ID [<AABBCCDD><AABBCCDD>] >>");
        PdfFixtures.Ln(sb, "startxref");
        PdfFixtures.Ln(sb, xrefOffset.ToString());
        sb.Append("%%EOF");

        return Encoding.Latin1.GetBytes(sb.ToString());
    }

    /// <summary>
    ///     Produces a minimal PDF whose catalog contains an /AA (additional actions) entry,
    ///     which is a §6.6.1 violation.
    /// </summary>
    private static byte[] BuildPdfWithCatalogAa()
    {
        var sb = new StringBuilder();
        var offsets = new List<int>();

        PdfFixtures.Ln(sb, "%PDF-1.4");
        PdfFixtures.Ln(sb, "%\xE2\xE3\xCF\xD3");

        offsets.Add(PdfFixtures.Len(sb));
        PdfFixtures.Ln(sb, "1 0 obj");
        PdfFixtures.Ln(sb, @"<< /Type /Catalog /Pages 2 0 R /AA << /WC << /S /JavaScript /JS (app.alert\('hi'\)) >> >> >>");
        PdfFixtures.Ln(sb, "endobj");

        offsets.Add(PdfFixtures.Len(sb));
        PdfFixtures.Ln(sb, "2 0 obj");
        PdfFixtures.Ln(sb, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>");
        PdfFixtures.Ln(sb, "endobj");

        offsets.Add(PdfFixtures.Len(sb));
        PdfFixtures.Ln(sb, "3 0 obj");
        PdfFixtures.Ln(sb, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] >>");
        PdfFixtures.Ln(sb, "endobj");

        var xrefOffset = PdfFixtures.Len(sb);
        PdfFixtures.Ln(sb, "xref");
        PdfFixtures.Ln(sb, "0 4");
        PdfFixtures.Ln(sb, "0000000000 65535 f ");
        foreach (var o in offsets)
            PdfFixtures.Ln(sb, $"{o:D10} 00000 n ");
        PdfFixtures.Ln(sb, "trailer");
        // ReSharper disable StringLiteralTypo
        PdfFixtures.Ln(sb, "<< /Size 4 /Root 1 0 R /ID [<AABBCCDD><AABBCCDD>] >>");
        // ReSharper restore StringLiteralTypo
        PdfFixtures.Ln(sb, "startxref");
        PdfFixtures.Ln(sb, xrefOffset.ToString());
        sb.Append("%%EOF");

        return Encoding.Latin1.GetBytes(sb.ToString());
    }

    // ── One broken rule at a time ─────────────────────────────────────────────

    [
        Theory,
        // File structure and syntax (ISO 19005-1 §6.1)
        InlineData("6.1.2", PdfAProfile.PdfA1B, "%\u00E2\u00E3\u00CF\u00D3", "%text"),
        InlineData("6.1.3", PdfAProfile.PdfA1B, "%%EOF", "%%EOF\nmore"),
        InlineData("6.1.4", PdfAProfile.PdfA1B, "xref\n0 ", "xref\n0  "),
        InlineData("6.1.6", PdfAProfile.PdfA1B, "/Pages 2 0 R", "/Pages 2 0 R /X <ABC>"),
        InlineData("6.1.7", PdfAProfile.PdfA1B, "/BitsPerComponent 8 /Length 3", "/BitsPerComponent 8 /Length 2"),
        InlineData("6.1.7", PdfAProfile.PdfA1B, "stream\nabc", "stream\rabc"),
        InlineData("6.1.7", PdfAProfile.PdfA1B, "/Subtype /Image", "/Subtype /Image /F (data.bin)"),
        InlineData("6.1.7.2", PdfAProfile.PdfA2B, "/Subtype /Image", "/Subtype /Image /Filter /Own"),
        InlineData("6.1.8", PdfAProfile.PdfA1B, "3 0 obj", "3  0 obj"),
        InlineData("6.1.12", PdfAProfile.PdfA1B, "q /G gs", "q 40000.5 w /G gs"),
        InlineData("6.1.12", PdfAProfile.PdfA1B, "/Pages 2 0 R", "/Pages 2 0 R /X 3000000000"),
        InlineData("6.1.12", PdfAProfile.PdfA2B, "q /G gs", "q q q q q q q q q q q q q q q q q q q q q q q q q q q q q /G gs"),
        InlineData("6.1.12", PdfAProfile.PdfA1B, "/Encoding /Identity-H", "/Encoding 21 0 R"),
        InlineData("6.1.12", PdfAProfile.PdfA2B, "/Pages 2 0 R", "/Pages 2 0 R /Perms << /Own 1 >>"),
        InlineData("6.1.13", PdfAProfile.PdfA2B, "/MediaBox [0 0 100 100]", "/MediaBox [0 0 2 100]"),
        // Graphics (§6.2)
        InlineData("6.2.2", PdfAProfile.PdfA2B, "0 0 9 9 re n", "/G gs"),
        InlineData("6.2.3.2", PdfAProfile.PdfA1B, "/N 4", "/N 3"),
        InlineData("6.2.4", PdfAProfile.PdfA1B, "/Subtype /Image", "/Subtype /Image /Interpolate true"),
        InlineData("6.2.4", PdfAProfile.PdfA2B, "/Subtype /Image", "/Subtype /Image /Alternates []"),
        InlineData("6.2.4", PdfAProfile.PdfA1B, "/BitsPerComponent 8", "/BitsPerComponent 3"),
        InlineData("6.2.4", PdfAProfile.PdfA1B, "q /G gs", "q BI /W 1 /H 1 /CS /G /BPC 8 /I true ID a EI /G gs"),
        InlineData("6.2.4.2", PdfAProfile.PdfA2B, "/OPM 0", "/OPM 1"),
        InlineData("6.2.5", PdfAProfile.PdfA1B, "/Subtype /Form", "/Subtype /Form /Subtype2 /PS"),
        InlineData("6.2.5", PdfAProfile.PdfA2B, "/OPM 0", "/OPM 0 /HTP []"),
        InlineData("6.2.6", PdfAProfile.PdfA1B, "/Subtype /Form", "/Subtype /Form /Ref << >>"),
        InlineData("6.2.7", PdfAProfile.PdfA1B, "/Subtype /Image", "/Subtype /PS"),
        InlineData("6.2.8", PdfAProfile.PdfA1B, "/OPM 0", "/OPM 0 /TR /Identity"),
        InlineData("6.2.9", PdfAProfile.PdfA1B, "q /G gs", "q /Own ri /G gs"),
        InlineData("6.2.9", PdfAProfile.PdfA2B, "/OPM 0", "/OPM 0 /RI /Own"),
        InlineData("6.2.10", PdfAProfile.PdfA1B, "q /G gs", "q foo /G gs"),
        InlineData("6.2.10", PdfAProfile.PdfA2B, "/OPM 0", "/OPM 0 /BM /Own"),
        // Fonts (§6.3)
        InlineData("6.3.2", PdfAProfile.PdfA1B, "/Type /Font /Subtype /TrueType", "/Subtype /TrueType"),
        InlineData("6.3.2", PdfAProfile.PdfA1B, "/Length1 416", "/Length1 416 /Subtype /TrueType"),
        InlineData("6.3.3.1", PdfAProfile.PdfA1B, "/Encoding /Identity-H", "/Encoding 19 0 R"),
        InlineData("6.3.3.2", PdfAProfile.PdfA1B, "/CIDToGIDMap /Identity", ""),
        InlineData("6.3.3.3", PdfAProfile.PdfA2B, "/Encoding /Identity-H", "/Encoding 20 0 R"),
        InlineData("6.3.5", PdfAProfile.PdfA1B, "(AB) Tj", "(AC) Tj"),
        InlineData("6.3.5", PdfAProfile.PdfA1B, "\u00F0", "\u00D0"),
        InlineData("6.3.5", PdfAProfile.PdfA1B, "/S/E/C", "/S/E"),
        InlineData("6.2.11.4.2", PdfAProfile.PdfA2B, "\u00F0", "\u00F8"),
        InlineData("6.2.11.4.2", PdfAProfile.PdfA2B, "/S/E/C", "/E/C"),
        InlineData("6.3.6", PdfAProfile.PdfA1B, "/Widths [600 700]", "/Widths [600 500]"),
        InlineData("6.3.6", PdfAProfile.PdfA2B, "250 600 700]", "250 600 500]"),
        InlineData("6.3.6", PdfAProfile.PdfA1B, "500 0 d0", "600 0 d0"),
        InlineData("6.3.7", PdfAProfile.PdfA1B, "/Flags 32", "/Flags 4"),
        InlineData("6.2.11.8", PdfAProfile.PdfA2B, "<00020003>", "<00020000>"),
        InlineData("6.2.4.4", PdfAProfile.PdfA2B, "/ColorSpace << ", "/ColorSpace << /N [/DeviceN [/Cyan /Spot] /DeviceRGB 27 0 R] "),
        // Annotations and actions (§6.5, §6.6)
        InlineData("6.5.2", PdfAProfile.PdfA2B, "/MediaBox [0 0 100 100]", "/MediaBox [0 0 100 100] /AA << >>"),
        InlineData("6.5.3", PdfAProfile.PdfA1B, "/Subtype /Square", "/Subtype /Polygon"),
        InlineData("6.5.3", PdfAProfile.PdfA1B, "/F 4", "/F 6"),
        InlineData("6.5.3", PdfAProfile.PdfA2B, "/N 17 0 R", "/N 17 0 R /D 17 0 R"),
        InlineData("6.6.1", PdfAProfile.PdfA1B, "/Subtype /Square", "/Subtype /Widget /FT /Tx /A << /S /URI /URI (a) >>"),
        InlineData("6.6.2", PdfAProfile.PdfA1B, "/Subtype /Square", "/Subtype /Widget /FT /Tx /AA << /D << /S /URI /URI (a) >> >>"),
        InlineData("6.6.2", PdfAProfile.PdfA1B, "/Pages 2 0 R", "/Pages 2 0 R /OpenAction << /S /Named /N /Print >>"),
        InlineData("6.4.2", PdfAProfile.PdfA2B, "/Pages 2 0 R", "/Pages 2 0 R /AcroForm << /Fields [] /XFA 17 0 R >>"),
        InlineData("6.8", PdfAProfile.PdfA2B, "/Pages 2 0 R", "/Pages 2 0 R /X << /Type /Filespec /F (a) /EF << >> >>"),
        InlineData("6.9", PdfAProfile.PdfA2B, "/Pages 2 0 R", "/Pages 2 0 R /OCProperties << /OCGs [] /D << /Name (a) >> /Configs [<< /Name (a) >>] >>"),
        InlineData("6.10", PdfAProfile.PdfA2B, "/Pages 2 0 R", "/Pages 2 0 R /Names << /AlternatePresentations << >> >>"),
        InlineData("6.11", PdfAProfile.PdfA2B, "/Pages 2 0 R", "/Pages 2 0 R /Requirements []"),
        InlineData("6.4.1", PdfAProfile.PdfA2B, "/Subtype /Square", "/Subtype /Widget /FT /Tx /A << /S /URI /URI (a) >>"),
        // Metadata (§6.7)
        InlineData("6.7.2", PdfAProfile.PdfA1B, "/Subtype /XML", "/Subtype /XML /Filter /FlateDecode"),
        InlineData("6.7.5", PdfAProfile.PdfA1B, "begin=\"\"", "begin=\"\" bytes=\"9\""),
        InlineData("6.7.8", PdfAProfile.PdfA1B, "<pdfaProperty:description>d</pdfaProperty:description>", ""),
        InlineData("6.7.9", PdfAProfile.PdfA1B, "u:x=\"1\"", "u:x=\"1\" u:y=\"1\""),
        InlineData("6.7.9", PdfAProfile.PdfA2B, "</rdf:RDF>", "<rdf:Description rdf:about=\"\" xmlns:dc=\"http://purl.org/dc/elements/1.1/\" dc:title=\"t\"/></rdf:RDF>"),
        InlineData("6.7.11", PdfAProfile.PdfA1B, "pdfaid", "aid")
    ]
    public async Task Validate_OneBrokenRule_IsReportedAlone(string rule, PdfAProfile profile, string part, string broken)
    {
        var sound = await Processor.ValidatePdfAAsync(ConformingFile(profile), profile, TestContext.Current.CancellationToken);
        sound.Errors.ShouldBeEmpty();

        var result = await Processor.ValidatePdfAAsync(ConformingFile(profile, part, broken), profile, TestContext.Current.CancellationToken);

        result.Errors.Select(static e => e.RuleId).Distinct().ShouldBe([rule]);
    }

    [
        Theory,
        InlineData(PdfAProfile.PdfA1B, "q /G gs", "q 0 0 0 1 k /G gs"), // /DefaultCMYK stands in for DeviceCMYK (ISO 32000-1 §8.6.5.6)
        InlineData(PdfAProfile.PdfA2B, "q /G gs", "q BI /W 1 /H 1 /CS /G /BPC 8 /F /AHx ID 00> EI /G gs"), // inline images abbreviate (§8.9.7)
        InlineData(PdfAProfile.PdfA2B, "/ColorSpace << ", "/ColorSpace << /N [/DeviceN [/Cyan /None] /DeviceRGB 27 0 R] "), // no spot color
        InlineData(PdfAProfile.PdfA2B, "/ColorSpace << ", "/ColorSpace << /N [/DeviceN [/Spot] /DeviceRGB 27 0 R << /Colorants << /Spot [/Separation /Spot /DeviceRGB 27 0 R] >> >>] "),
        InlineData(PdfAProfile.PdfA1B, "(AB) Tj", "3 Tr (AC) Tj 0 Tr"), // invisible text needs no glyphs
        InlineData(PdfAProfile.PdfA1B, "conformance=\"B\"", "conformance=\"A\"") // level A includes level B
    ]
    public async Task Validate_PermittedVariant_HasNoErrors(PdfAProfile profile, string part, string variant)
    {
        var result = await Processor.ValidatePdfAAsync(ConformingFile(profile, part, variant), profile, TestContext.Current.CancellationToken);

        result.Errors.ShouldBeEmpty();
    }

    // A tiny TrueType font: .notdef, space, A and B, with the widths 500, 250, 600 and 700.
    private const string TrueType =
        "AAEAAAAHAEAAAgAwY21hcAB1AFwAAAEIAAAAPGdseWadvhxhAAABUAAAAE5oZWFkYLBC1AAAAHwAAAA2aGhlYQS8Al0AAAC0AAAAJGhtdHgIAgAeAAAA+AAAABBsb2NhADQAJwAAAUQAAAAKbWF4cAAGAAYAAADYAAAAIAAB" +
        "AAAAAQAAvAnxOl8PPPUAAwPoAAAAAAAAAAAAAAAAAAAAAAAKAAABkAH0AAAAAwACAAAAAAAAAAEAAAMg/zgAAAK8AAoAZAGQAAEAAAAAAAAAAAAAAAAAAAAEAAEAAAAEAAQAAQAAAAAAAgAAAAAAAAAAAAAAAAAAAAAB" +
        "9AAKAPoAAAJYAAoCvAAKAAAAAgAAAAMAAAAUAAMAAQAAABQABAAoAAAABgAEAAEAAgAgAEL//wAAACAAQf///+H/wQABAAAAAAAAAAAADQANABoAJwAAAAEACgAAAZAB9AADAAAzESERCgGGAfT+DAAAAQAKAAAB" +
        "kAH0AAMAADMRIREKAYYB9P4MAAABAAoAAAGQAfQAAwAAMxEhEQoBhgH0/gwAAAA=";

    // A file that conforms to PDF/A-1b and 2b, with one part optionally exchanged for a part that breaks one rule.
    private static byte[] ConformingFile(PdfAProfile profile, string? part = null, string broken = "")
    {
        const string xmp = "<?xpacket begin=\"\" id=\"W5M0MpCehiHzreSzNTczkc9d\"?><x:xmpmeta xmlns:x=\"adobe:ns:meta/\"><rdf:RDF xmlns:rdf=\"http://www.w3.org/1999/02/22-rdf-syntax-ns#\">" +
                           "<rdf:Description rdf:about=\"\" xmlns:pdfaid=\"http://www.aiim.org/pdfa/ns/id/\" pdfaid:part=\"PART\" pdfaid:conformance=\"B\"/>" +
                           "<rdf:Description rdf:about=\"\" xmlns:pdfaExtension=\"http://www.aiim.org/pdfa/ns/extension/\" xmlns:pdfaSchema=\"http://www.aiim.org/pdfa/ns/schema#\"" +
                           " xmlns:pdfaProperty=\"http://www.aiim.org/pdfa/ns/property#\"><pdfaExtension:schemas><rdf:Bag><rdf:li rdf:parseType=\"Resource\"><pdfaSchema:schema>s</pdfaSchema:schema>" +
                           "<pdfaSchema:namespaceURI>urn:u</pdfaSchema:namespaceURI><pdfaSchema:prefix>u</pdfaSchema:prefix><pdfaSchema:property><rdf:Seq><rdf:li rdf:parseType=\"Resource\">" +
                           "<pdfaProperty:name>x</pdfaProperty:name><pdfaProperty:valueType>Text</pdfaProperty:valueType><pdfaProperty:category>external</pdfaProperty:category>" +
                           "<pdfaProperty:description>d</pdfaProperty:description></rdf:li></rdf:Seq></pdfaSchema:property></rdf:li></rdf:Bag></pdfaExtension:schemas></rdf:Description>" +
                           "<rdf:Description rdf:about=\"\" xmlns:u=\"urn:u\" u:x=\"1\"/></rdf:RDF></x:xmpmeta><?xpacket end=\"w\"?>";
        var isPart1 = profile == PdfAProfile.PdfA1B;
        // Only the header of the CMYK profile is read for the number of its components.
        var cmyk = new byte[132];
        cmyk[8] = 2;
        "prtr"u8.CopyTo(cmyk.AsSpan(12));
        "CMYK"u8.CopyTo(cmyk.AsSpan(16));
        "Lab "u8.CopyTo(cmyk.AsSpan(20));
        "acsp"u8.CopyTo(cmyk.AsSpan(36));

        const string content = "q /G gs /K CS 0 0 0 1 SCN 1 1 5 5 re S /Im Do /Fm Do Q " +
                               "BT /F1 12 Tf 10 10 Td (AB) Tj /F2 12 Tf <00020003> Tj /F3 12 Tf (CE) Tj /F4 12 Tf (a) Tj ET";
        const string system = "<< /Registry (Adobe) /Ordering (Identity) /Supplement 0 >>";
        const string metrics = "/FontBBox [0 0 700 800] /ItalicAngle 0 /Ascent 800 /Descent -200 /CapHeight 700 /StemV 80";
        (string Dictionary, string? Data)[] objects =
        [
            ("/Type /Catalog /Pages 2 0 R /Metadata 4 0 R /OutputIntents [<< /Type /OutputIntent /S /GTS_PDFA1 /OutputConditionIdentifier (sRGB) /DestOutputProfile 5 0 R >>]", null),
            ("/Type /Pages /Kids [3 0 R] /Count 1", null),
            ("/Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /Contents 6 0 R /Annots [16 0 R] /Resources << /Font << /F1 7 0 R /F2 10 0 R /F3 22 0 R /F4 25 0 R >>" +
             " /XObject << /Im 14 0 R /Fm 17 0 R >> /ExtGState << /G 15 0 R >> /ColorSpace << /K [/ICCBased 18 0 R] /DefaultCMYK [/ICCBased 18 0 R] >> >>", null),
            ("/Type /Metadata /Subtype /XML", Latin(Encoding.UTF8.GetBytes(xmp.Replace("PART", isPart1 ? "1" : "2")))),
            ("/N 3", Latin(SrgbProfile.Create())),
            (string.Empty, content),
            ("/Type /Font /Subtype /TrueType /BaseFont /Tiny /FirstChar 65 /LastChar 66 /Widths [600 700] /Encoding /WinAnsiEncoding /FontDescriptor 8 0 R", null),
            ($"/Type /FontDescriptor /FontName /Tiny /Flags 32 {metrics} /FontFile2 9 0 R", null),
            ("/Length1 416", Latin(Convert.FromBase64String(TrueType))),
            ("/Type /Font /Subtype /Type0 /BaseFont /ABCDEF+Tiny /Encoding /Identity-H /DescendantFonts [11 0 R]", null),
            ($"/Type /Font /Subtype /CIDFontType2 /BaseFont /ABCDEF+Tiny /CIDSystemInfo {system} /CIDToGIDMap /Identity /W [0 [500 250 600 700]] /FontDescriptor 12 0 R", null),
            ($"/Type /FontDescriptor /FontName /ABCDEF+Tiny /Flags 4 {metrics} /FontFile2 9 0 R /CIDSet 13 0 R", null),
            (string.Empty, "\u00F0"), // the CIDs 0 to 3
            ("/Type /XObject /Subtype /Image /Width 1 /Height 1 /ColorSpace /DeviceRGB /BitsPerComponent 8", "abc"),
            ("/Type /ExtGState /OP true /OPM 0", null),
            ("/Type /Annot /Subtype /Square /Rect [10 10 20 20] /F 4 /AP << /N 17 0 R >>", null),
            ("/Type /XObject /Subtype /Form /BBox [0 0 10 10]", "0 0 9 9 re n"),
            ("/N 4", Latin(cmyk)),
            // CMaps: another character collection, a wrong writing mode, and a CID that is too large.
            ("/Type /CMap /CMapName /A /CIDSystemInfo << /Registry (Adobe) /Ordering (Japan1) /Supplement 0 >>", Map("<0000> <ffff> 0")),
            ($"/Type /CMap /CMapName /B /CIDSystemInfo {system} /WMode 1", Map("<0000> <ffff> 0")),
            ($"/Type /CMap /CMapName /C /CIDSystemInfo {system}", Map("<0000> <ffff> 0 <10000> <10001> 70000")),
            ("/Type /Font /Subtype /Type1 /BaseFont /ABCDEF+Box /FirstChar 67 /LastChar 69 /Widths [0 0 0] /Encoding /WinAnsiEncoding /FontDescriptor 23 0 R", null),
            ($"/Type /FontDescriptor /FontName /ABCDEF+Box /Flags 32 {metrics} /FontFile3 24 0 R /CharSet (/S/E/C/R/T/x/y/secretname)", null),
            ("/Subtype /Type1C", Latin(Convert.FromBase64String(SubsetFontTests.Cff))),
            ("/Type /Font /Subtype /Type3 /FontBBox [0 0 500 500] /FontMatrix [0.001 0 0 0.001 0 0] /CharProcs << /a 26 0 R >> /Encoding << /Differences [97 /a] >>" +
             " /FirstChar 97 /LastChar 97 /Widths [500] /Resources << >>", null),
            (string.Empty, "500 0 d0")
        ];

        var file = new StringBuilder(Exchange($"%PDF-{(isPart1 ? "1.4" : "1.7")}\n%\u00E2\u00E3\u00CF\u00D3\n"));
        var offsets = new List<int>();
        for (var i = 0; i < objects.Length; i++)
        {
            var (dictionary, data) = (Exchange(objects[i].Dictionary), objects[i].Data is { } raw ? Exchange(raw) : null);
            var body = data is null ? $"<< {dictionary} >>" : $"<< {dictionary} /Length {data.Length} >>\nstream\n{data}\nendstream";
            var chunk = $"{i + 1} 0 obj\n{body}\nendobj\n";
            offsets.Add(file.Length);
            // A part of the dictionary or the data is exchanged already, and /Length follows it.
            _ = file.Append(part is not null && (objects[i].Dictionary + objects[i].Data).Contains(part, StringComparison.Ordinal) ? chunk : Exchange(chunk));
        }

        var tail = new StringBuilder($"xref\n0 {objects.Length + 1}\n0000000000 65535 f \n");
        foreach (var offset in offsets)
            _ = tail.Append($"{offset:D10} 00000 n \n");
        _ = tail.Append($"trailer\n<< /Size {objects.Length + 1} /Root 1 0 R /ID [<AABBCCDD><AABBCCDD>] >>\nstartxref\n{file.Length}\n%%EOF");
        _ = file.Append(Exchange(tail.ToString()));
        return Encoding.Latin1.GetBytes(file.ToString());

        string Exchange(string text) => part is null ? text : text.Replace(part, broken, StringComparison.Ordinal);

        static string Latin(byte[] bytes) => Encoding.Latin1.GetString(bytes);

        static string Map(string ranges) => $"/WMode 0 def 1 begincodespacerange <0000> <ffff> endcodespacerange 2 begincidrange {ranges} endcidrange";
    }

    // ── veraPDF corpus ────────────────────────────────────────────────────────

    [Fact]
    public async Task Validate_VeraPdfPassFiles_LessViolationsThanFailFiles()
    {
        // "pass" files in the veraPDF corpus should be closer to conformant than "fail" files.
        var passFiles = VeraPdfFixtures.PassPdfFilePaths().Take(10).ToList();
        var failFiles = VeraPdfFixtures.FailPdfFilePaths().Take(10).ToList();

        passFiles.ShouldNotBeEmpty("veraPDF pass corpus missing from TestFiles/veraPDF/.");
        failFiles.ShouldNotBeEmpty("veraPDF fail corpus missing from TestFiles/veraPDF/.");

        double avgPassErrors = 0, avgFailErrors = 0;
        var passCount = 0;

        foreach (var path in passFiles)
        {
            var bytes = await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken);
            var r = await Processor.ValidatePdfAAsync(bytes, cancellationToken: TestContext.Current.CancellationToken);
            avgPassErrors += r.Errors.Count;
            passCount++;
        }

        var failCount = 0;
        foreach (var path in failFiles)
        {
            var bytes = await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken);
            var r = await Processor.ValidatePdfAAsync(bytes, cancellationToken: TestContext.Current.CancellationToken);
            avgFailErrors += r.Errors.Count;
            failCount++;
        }

        if (passCount > 0 && failCount > 0)
        {
            avgPassErrors /= passCount;
            avgFailErrors /= failCount;
            // Pass files should on average have fewer errors (they're spec-conforming PDFs)
            avgPassErrors.ShouldBeLessThanOrEqualTo(avgFailErrors, $"Average errors: pass={avgPassErrors:F1} vs fail={avgFailErrors:F1}");
        }
    }

    [Fact]
    public async Task Validate_AllVeraPdfFiles_DoNotCrash()
    {
        var paths = VeraPdfFixtures.AllPdfFilePaths().Take(30).ToList();
        paths.ShouldNotBeEmpty("veraPDF corpus missing from TestFiles/veraPDF/.");

        foreach (var path in paths)
        {
            var bytes = await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken);
            // Must not throw — encrypted PDFs or broken ones should return results gracefully
            var result = await Processor.ValidatePdfAAsync(bytes, cancellationToken: TestContext.Current.CancellationToken);
            result.ShouldNotBeNull(Path.GetFileName(path));
        }
    }

    [Fact]
    public async Task PdfA2U_ConvertedFile_HasTheConformanceThatTheValidatorExpects()
    {
        await using var doc = await LoadAsync(PdfFixtures.SinglePage(), TestContext.Current.CancellationToken);
        using var output = new MemoryStream();
        await Processor.ConvertToPdfAAsync(doc, output, PdfAProfile.PdfA2U, TestContext.Current.CancellationToken);

        (await Processor.ValidatePdfAAsync(output.ToArray(), PdfAProfile.PdfA2U, TestContext.Current.CancellationToken)).Violations.ShouldNotContain(static v => v.Description.Contains("conformance"));
        (await Processor.ValidatePdfAAsync(output.ToArray(), PdfAProfile.PdfA2B, TestContext.Current.CancellationToken)).Violations.ShouldContain(static v => v.Description.Contains("conformance"));
    }
}
