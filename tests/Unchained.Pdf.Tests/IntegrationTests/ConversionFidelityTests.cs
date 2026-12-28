using System.Globalization;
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

/// <summary>What survives XFDF, SVG and PDF/A conversion.</summary>
public sealed class ConversionFidelityTests : PdfTestBase
{
    private const string Colour = "/C [1 0 0]";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static byte[] WithAnnotation(string entries) =>
        RawPdfBuilder.Build(
            [
                "<< /Type /Catalog /Pages 2 0 R >>",
                "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
                "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 400 600] /Annots [4 0 R] >>",
                $"<< /Type /Annot /Rect [20 30 120 60] {entries} >>"
            ]
        );

    private static async Task<(string Xfdf, PdfDictionary? Copy)> RoundTripAsync(string entries)
    {
        await using var source = await LoadAsync(WithAnnotation(entries), Ct);
        var xfdf = new XfdfEditor().ExportAnnotationsToXfdf(source);
        await using var target = await LoadAsync(PdfFixtures.SinglePage(), Ct);
        await new XfdfEditor().ImportAnnotationsFromXfdfAsync(target, xfdf, Ct);
        var core = ((PdfDocumentAdapter)target).Core;
        return (xfdf, core.ResolveDict(core.ResolveAnnots(core.GetPage(1))?[0]));
    }

    [
        Theory,
        InlineData("Line", "/L [20 20 100 60] /LE [/OpenArrow /None]", "L", "LE"),
        InlineData("Polygon", "/Vertices [20 20 60 60 100 20] /IC [0 1 0]", "Vertices", "IC"),
        InlineData("PolyLine", "/Vertices [20 20 60 60 100 20]", "Vertices"),
        InlineData("Highlight", "/QuadPoints [20 60 120 60 20 30 120 30] /CA 0.5", "QuadPoints", "CA"),
        InlineData("Underline", "/QuadPoints [20 60 120 60 20 30 120 30]", "QuadPoints"),
        InlineData("Squiggly", "/QuadPoints [20 60 120 60 20 30 120 30]", "QuadPoints"),
        InlineData("StrikeOut", "/QuadPoints [20 60 120 60 20 30 120 30]", "QuadPoints"),
        InlineData("Stamp", "/Name /Draft", "Name"),
        InlineData("Caret", "/RD [1 2 3 4]", "RD"),
        InlineData("Ink", "/InkList [[20 20 50 60 90 30] [1 2 3 4]]", "InkList"),
        InlineData("FreeText", "/DA (/F1 12 Tf 0 g) /Q 2", "DA", "Q"),
        InlineData("Square", "/BS << /W 3 >> /F 4", "BS", "F"),
        InlineData("Link", "/A << /S /URI /URI (http://example.com) >>", "A")
    ]
    public async Task Xfdf_KeepsTypeAndShape(string type, string entries, params string[] keys)
    {
        const string texts = "/T (Ann) /NM (id-1) /Contents <FEFF017D006C00750165>";
        var (_, copy) = await RoundTripAsync($"/Subtype /{type} {Colour} {texts} {entries}");
        copy.ShouldNotBeNull();
        copy.GetName("Subtype").ShouldBe(type);
        ((PdfString)copy["Contents"]!).ToText().ShouldBe("Žluť");
        ((PdfString)copy["T"]!).ToText().ShouldBe("Ann");

        await using var source = await LoadAsync(WithAnnotation($"/Subtype /{type} {entries}"), Ct);
        var original = ((PdfDocumentAdapter)source).Core.ResolveDict(new PdfIndirectReference(4, 0))!;
        foreach (var key in (string[])["Rect", .. keys])
            Plain(copy[key]!).ShouldBe(Plain(original[key]!), key);
    }

    // Numbers compare by value: 20 and 20.0 are the same.
    private static string Plain(PdfObject value) => value switch
    {
        PdfInteger or PdfReal => value.ReadIntOrReal().ToString("F3", CultureInfo.InvariantCulture),
        PdfArray a => $"[{string.Join(' ', a.Elements.Select(Plain))}]",
        PdfDictionary d => string.Join(' ', d.Entries.Where(static e => e.Key != "Type").OrderBy(static e => e.Key, StringComparer.Ordinal).Select(static e => $"{e.Key}={Plain(e.Value)}")),
        PdfString s => s.ToText(),
        PdfName n => n.Value,
        _ => value.ToString()!
    };

    [
        Theory,
        InlineData("Widget"),
        InlineData("FileAttachment"),
        InlineData("Movie")
    ]
    public async Task Xfdf_TypesItCannotExpress_AreLeftOut(string type)
    {
        var (xfdf, copy) = await RoundTripAsync($"/Subtype /{type}");
        xfdf.ShouldNotContain("page=");
        copy.ShouldBeNull();
    }

    [Fact]
    public async Task Xfdf_UnknownElement_IsNotTurnedIntoANote()
    {
        await using var doc = await LoadAsync(PdfFixtures.SinglePage(), Ct);
        await new XfdfEditor().ImportAnnotationsFromXfdfAsync(doc, "<xfdf xmlns='http://ns.adobe.com/xfdf/'><annots><sound page='0' rect='1,2,3,4'/><line page='0' rect='1,2,3,4' start='1,2' end='NaN,4'/></annots></xfdf>", Ct);
        doc.Pages[1].GetAnnotations().ShouldHaveSingleItem().Subtype.ShouldBe(AnnotationSubtype.Line);
    }

    [
        Theory,
        InlineData("Line", AnnotationSubtype.Line),
        InlineData("StrikeOut", AnnotationSubtype.StrikeOut),
        InlineData("Widget", AnnotationSubtype.Widget),
        InlineData("3D", AnnotationSubtype.Text)
    ]
    public async Task GetAnnotations_ReportsTheType(string type, AnnotationSubtype expected)
    {
        await using var doc = await LoadAsync(WithAnnotation($"/Subtype /{type}"), Ct);
        doc.Pages[1].GetAnnotations().ShouldHaveSingleItem().Subtype.ShouldBe(expected);
    }

    [Fact]
    public async Task AddAnnotation_GivesATextMarkupItsRequiredShape()
    {
        await using var doc = await LoadAsync(PdfFixtures.SinglePage(), Ct);
        await new AnnotationEditor().AddAnnotationAsync(doc, 1, new Annotation(AnnotationSubtype.Underline, 10, 20, 100, 12), Ct);
        var core = ((PdfDocumentAdapter)doc).Core;
        core.ResolveDict(core.ResolveAnnots(core.GetPage(1))![0])!["QuadPoints"].ReadDoubleArray().ShouldBe([10, 32, 110, 32, 10, 20, 110, 20]);
        await Should.ThrowAsync<ArgumentException>(() => new AnnotationEditor().AddAnnotationAsync(doc, 1, new Annotation(AnnotationSubtype.FileAttachment, 1, 1, 1, 1), Ct));
    }

    [Fact]
    public async Task Svg_TextIsUprightAtItsPlace()
    {
        await using var doc = await Processor.LoadFromSvgAsync("<svg xmlns='http://www.w3.org/2000/svg' width='200' height='100'><text x='10' y='80'>SvgText</text></svg>", cancellationToken: Ct);
        var operators = doc.Pages[1].GetContentOperators();
        var page = operators.First(static o => o.Name == "cm").Operands.Select(static o => o.ReadIntOrReal()).ToArray();
        var text = operators.Single(static o => o.Name == "Tm").Operands.Select(static o => o.ReadIntOrReal()).ToArray();
        (page[3] * text[3]).ShouldBeGreaterThan(0); // two flips
        doc.Pages[1].GetTextSpans().ShouldHaveSingleItem().Text.ShouldBe("SvgText");
        ((double)doc.Pages[1].GetTextSpans()[0].Y).ShouldBe((page[3] * 80) + page[5], 0.01);
    }

    [Fact]
    public async Task PdfA_ReportsWhatItCouldNotFix()
    {
        await using var doc = await LoadAsync(
            RawPdfBuilder.Build(
                [
                    "<< /Type /Catalog /Pages 2 0 R >>",
                    "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
                    "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 400 600] /Resources << /Font << /F1 4 0 R >> >> >>",
                    "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>"
                ]
            ),
            Ct
        );
        using var output = new MemoryStream();
        var report = await Processor.ConvertToPdfAWithReportAsync(doc, output, cancellationToken: Ct);
        report.IsConformant.ShouldBeFalse();
        report.Errors.ShouldAllBe(static v => v.RuleId == "6.3.3"); // the font is not embedded
        output.Length.ShouldBeGreaterThan(0);
        Encoding.ASCII.GetString(output.ToArray(), 0, 8).ShouldBe("%PDF-1.4");

        await using var empty = await LoadAsync(PdfFixtures.SinglePage(), Ct);
        (await Processor.ConvertToPdfAWithReportAsync(empty, new MemoryStream(), PdfAProfile.PdfA2B, Ct)).IsConformant.ShouldBeTrue();
    }
}
