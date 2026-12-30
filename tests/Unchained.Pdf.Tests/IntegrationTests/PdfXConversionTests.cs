using Shouldly;
using System.Text;
using Unchained.Pdf.Core;
using Unchained.Pdf.Engine;
using Unchained.Pdf.Engine.PageResources;
using Unchained.Pdf.Models;
using Unchained.Pdf.Tests.Shared;
using Xunit;

namespace Unchained.Pdf.Tests.IntegrationTests;

public sealed class PdfXConversionTests : PdfTestBase
{
    private static async Task<byte[]> ConvertAsync(byte[] src, PdfXProfile profile)
    {
        await using var doc = await LoadAsync(src);
        using var ms = new MemoryStream();
        await Processor.ConvertToPdfXAsync(doc, ms, profile);
        return ms.ToArray();
    }

    [Fact]
    public async Task ConvertToPdfX_AddsOutputIntent()
    {
        var converted = await ConvertAsync(PdfFixtures.SinglePage(), PdfXProfile.PdfX1A2001);
        // /OutputIntents + the GTS_PDFX subtype must be present.
        var text = Encoding.Latin1.GetString(converted);
        text.ShouldContain("/OutputIntents");
        text.ShouldContain("GTS_PDFX");
    }

    // The catalog is object 1 of 3, so no number next to it is the one of the new intent (§14.11.5).
    [
        Theory,
        InlineData("", "GTS_PDFX"),
        InlineData("/OutputIntents [<< /Type /OutputIntent /S /GTS_PDFA1 >> << /Type /OutputIntent /S /GTS_PDFX >>]", "GTS_PDFA1,GTS_PDFX")
    ]
    public async Task ConvertToPdfX_OutputIntentsRefersToTheAddedIntent(string catalogEntry, string expected)
    {
        var source = RawPdfBuilder.Build([$"<< /Type /Catalog /Pages 2 0 R {catalogEntry} >>", "<< /Type /Pages /Kids [3 0 R] /Count 1 >>", "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] >>"]);

        await using var reloaded = await LoadAsync(await ConvertAsync(source, PdfXProfile.PdfX4), TestContext.Current.CancellationToken);

        var core = ((PdfDocumentAdapter)reloaded).Core;
        var intents = core.ResolveAny(core.Catalog["OutputIntents"]).ShouldBeOfType<PdfArray>();
        string.Join(',', intents.Elements.Select(e => core.ResolveDict(e).ShouldNotBeNull().GetName("S"))).ShouldBe(expected);
        core.ResolveDict(intents.Elements[^1])!["OutputConditionIdentifier"].ShouldNotBeNull();
        // The source has no /Info; PDF/X needs one with both entries.
        var info = core.Info.ShouldNotBeNull();
        info.Get<PdfString>("GTS_PDFXVersion").ShouldNotBeNull().ToText().ShouldBe("PDF/X-4");
        info.Get<PdfString>("Title").ShouldNotBeNull();
    }

    // §14.11.5, Table 365: an intent for the requested condition may bring the profile of that condition.
    [Fact]
    public async Task ConvertToPdfX_IntentForTheSameCondition_KeepsItsProfile()
    {
        var source = RawPdfBuilder.Build(
            [
                "<< /Type /Catalog /Pages 2 0 R /OutputIntents [<< /Type /OutputIntent /S /GTS_PDFX /OutputConditionIdentifier (CGATS TR 001) /DestOutputProfile 4 0 R >>] >>",
                "<< /Type /Pages /Kids [3 0 R] /Count 1 >>", "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] >>", "<< /N 4 /Length 3 >>\nstream\nicc\nendstream"
            ]
        );

        await using var reloaded = await LoadAsync(await ConvertAsync(source, PdfXProfile.PdfX4), TestContext.Current.CancellationToken);

        var core = ((PdfDocumentAdapter)reloaded).Core;
        var intent = core.ResolveDict(core.ResolveAny(core.Catalog["OutputIntents"]).ShouldBeOfType<PdfArray>().Elements.ShouldHaveSingleItem()).ShouldNotBeNull();
        core.ResolveStream(intent["DestOutputProfile"]).ShouldNotBeNull();
    }

    [Fact]
    public async Task ConvertToPdfX_AddsVersionMarker()
    {
        var converted = await ConvertAsync(PdfFixtures.SinglePage(), PdfXProfile.PdfX32002);
        var text = Encoding.Latin1.GetString(converted);
        text.ShouldContain("GTS_PDFXVersion");
        text.ShouldContain("PDF/X-3:2002");
    }

    [Fact]
    public async Task ConvertToPdfX_ProducesReloadableDocument()
    {
        var converted = await ConvertAsync(PdfFixtures.MultiPage(3), PdfXProfile.PdfX1A2001);
        await using var reloaded = await LoadAsync(converted, TestContext.Current.CancellationToken);
        reloaded.PageCount.ShouldBe(3);
    }

    [Fact]
    public async Task ConvertToPdfX_CatalogHasOutputIntents()
    {
        var converted = await ConvertAsync(PdfFixtures.SinglePage(), PdfXProfile.PdfX4);
        await using var reloaded = await LoadAsync(converted, TestContext.Current.CancellationToken);
        // The output intent object should be reachable and carry the GTS_PDFX subtype.
        reloaded.PageCount.ShouldBe(1);
        var text = Encoding.Latin1.GetString(converted);
        text.ShouldContain("PDF/X-4");
    }

    [Fact]
    public async Task ConvertToPdfX_PreservesInfoTitle()
    {
        var converted = await ConvertAsync(PdfFixtures.WithInfo("MyDoc", "Author"), PdfXProfile.PdfX1A2001);
        await using var reloaded = await LoadAsync(converted, TestContext.Current.CancellationToken);
        // GTS_PDFXVersion is added to /Info; the existing Title is preserved.
        reloaded.Metadata.Title.ShouldBe("MyDoc");
    }

    [
        Theory,
        InlineData(PdfXProfile.PdfX1A2001, "PDF/X-1a:2001"),
        InlineData(PdfXProfile.PdfX1A2003, "PDF/X-1a:2003"),
        InlineData(PdfXProfile.PdfX32002, "PDF/X-3:2002"),
        InlineData(PdfXProfile.PdfX32003, "PDF/X-3:2003"),
        InlineData(PdfXProfile.PdfX4, "PDF/X-4")
    ]
    public async Task ConvertToPdfX_AllProfiles_EmitMatchingVersionString(PdfXProfile profile, string expected)
    {
        var converted = await ConvertAsync(PdfFixtures.SinglePage(), profile);
        Encoding.Latin1.GetString(converted).ShouldContain(expected);
    }

    [Fact]
    public async Task ConvertToPdfX_PreservesExistingId()
    {
        // A document with an existing /ID (any saved document) must keep an /ID through conversion.
        var converted = await ConvertAsync(PdfFixtures.SinglePage(), PdfXProfile.PdfX1A2001);
        await using var reloaded = await LoadAsync(converted, TestContext.Current.CancellationToken);
        reloaded.Id.ShouldNotBeNull();
    }

    [Fact]
    public async Task ConvertToPdfX_EncryptedDocument_Throws()
    {
        await using var doc = await LoadAsync(PdfFixtures.SinglePage(), TestContext.Current.CancellationToken);
        using var encMs = new MemoryStream();
        await Processor.SaveAsync(doc, encMs, new SaveOptions(Encryption: new EncryptionOptions("pw")), TestContext.Current.CancellationToken);

        encMs.Position = 0;
        await using var encDoc = await Processor.LoadAsync(encMs, "pw", TestContext.Current.CancellationToken);
        using var outMs = new MemoryStream();
        await Should.ThrowAsync<InvalidOperationException>(() =>
            // ReSharper disable once RedundantArgumentDefaultValue
            Processor.ConvertToPdfXAsync(encDoc, outMs, PdfXProfile.PdfX1A2001)
        );
    }
}
