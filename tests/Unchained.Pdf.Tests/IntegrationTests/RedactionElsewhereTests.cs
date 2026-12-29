using System.Text;
using Shouldly;
using Unchained.Pdf.Abstractions;
using Unchained.Pdf.Core;
using Unchained.Pdf.Engine;
using Unchained.Pdf.Models;
using Unchained.Pdf.Parsing.Filters;
using Unchained.Pdf.Tests.Shared;
using Xunit;

namespace Unchained.Pdf.Tests.IntegrationTests;

/// <summary>The redacted words are reported, and on request removed, outside the regions too (ISO 32000-1 §12.5.6.23).</summary>
public sealed class RedactionElsewhereTests : PdfTestBase
{
    private const string Secret = "John Smith";
    private static readonly RedactionRegion Region = new(1, 90, 480, 200, 40);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Stream(string data, string entries = "") => $"<< {entries} /Length {data.Length} >>\nstream\n{data}\nendstream";

    // The name is on page 1 in the region, and in every other place that a PDF has for text.
    private static byte[] Pdf() => RawPdfBuilder.Build(
        [
            "<< /Type /Catalog /Pages 2 0 R /Outlines 8 0 R /Metadata 10 0 R /Names << /EmbeddedFiles << /Names [(a) 11 0 R (b) 13 0 R] >> >> /AcroForm << /Fields [16 0 R] >> >>",
            "<< /Type /Pages /Kids [3 0 R 4 0 R] /Count 2 /MediaBox [0 0 400 600] /Resources << /Font << /F1 5 0 R >> >> >>",
            "<< /Type /Page /Parent 2 0 R /Contents 6 0 R >>",
            "<< /Type /Page /Parent 2 0 R /Contents 7 0 R /Annots [15 0 R 16 0 R] >>",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
            Stream("BT /F1 20 Tf 100 500 Td (John ) Tj (Smith) Tj 0 -100 Td (Page one stays) Tj ET"),
            Stream("BT /F1 20 Tf 50 300 Td [(Dear Jo) 20 (hn) -300 (SMITH, hello)] TJ 0 -50 Td (Mr John) Tj 0 -24 Td (Smithson and Johnny stay) Tj ET"),
            "<< /Type /Outlines /First 9 0 R /Last 9 0 R /Count 1 >>",
            "<< /Title (About John Smith) /Parent 8 0 R /Dest [4 0 R /Fit] >>",
            Stream("<x:xmpmeta><dc:title>Letter to John Smith</dc:title></x:xmpmeta>", "/Type /Metadata /Subtype /XML"),
            "<< /Type /Filespec /F (john smith.txt) /UF (notes.txt) /EF << /F 12 0 R >> >>",
            Stream("Call John\nSmith today.", "/Type /EmbeddedFile /Params << /Size 22 /CheckSum (0123456789abcdef) >>"),
            "<< /Type /Filespec /F (photo.bin) /EF << /F 14 0 R >> >>",
            Stream("\u0089PNG\0\u00FF", "/Type /EmbeddedFile"),
            "<< /Type /Annot /Subtype /FreeText /Rect [50 100 200 120] /Contents (See John Smith) /AP << /N 17 0 R >> >>",
            "<< /Type /Annot /Subtype /Widget /FT /Tx /T (john smith) /V (JOHN SMITH) /Rect [50 50 200 70] >>",
            Stream("BT /F1 10 Tf 2 5 Td (See John Smith) Tj ET", "/Type /XObject /Subtype /Form /BBox [0 0 150 20] /Resources << /Font << /F1 5 0 R >> >>")
        ]
    );

    private static async Task<(RedactionReport Report, byte[] Saved)> RedactAsync(RedactionOptions options, params RedactionRegion[] regions)
    {
        await using var doc = await LoadAsync(Pdf(), Ct);
        await Processor.SetMetadataAsync(doc, doc.Metadata with { Title = "Contract with John Smith" }, Ct);
        var report = await new Redactor().RedactAsync(doc, regions, options, Ct);
        using var ms = new MemoryStream();
        await Processor.SaveAsync(doc, ms, cancellationToken: Ct);
        return (report, ms.ToArray());
    }

    [Fact]
    public async Task Terms_AreTheRemovedLines_AndEveryPlaceIsReported()
    {
        var (report, saved) = await RedactAsync(new RedactionOptions(), Region);

        report.Terms.ShouldBe([Secret]);
        report.Occurrences.ShouldAllBe(static o => !o.IsRemoved && o.Term == Secret);
        report.Occurrences.Where(static o => o.Place == RedactionPlace.Page).Select(static o => o.PageNumber).ShouldBe([2]);
        report.Occurrences.Select(static o => o.Place).Distinct().Order().ShouldBe(
            [RedactionPlace.Page, RedactionPlace.Annotation, RedactionPlace.FormField, RedactionPlace.Bookmark, RedactionPlace.Metadata, RedactionPlace.Attachment]
        );
        report.Occurrences.Single(static o => o.Place == RedactionPlace.Bookmark).Context.ShouldBe("About John Smith");
        report.NotSearched.ShouldHaveSingleItem().ShouldContain("photo.bin");

        await using var doc = await LoadAsync(saved, Ct);
        doc.GetBookmarks()[0].Title.ShouldBe("About John Smith");
        doc.Pages[2].ExtractText().ShouldContain("SMITH");
    }

    [Theory, InlineData(true), InlineData(false)]
    public async Task RemoveElsewhere_TakesTheTermOutOfEveryPlace(bool byTerm)
    {
        var (report, saved) = byTerm
            ? await RedactAsync(new RedactionOptions(["john smith"], true))
            : await RedactAsync(new RedactionOptions(RemoveElsewhere: true), Region);

        // The name of the field is what scripts and data files refer to.
        report.Occurrences.Where(static o => !o.IsRemoved).ShouldHaveSingleItem().Place.ShouldBe(RedactionPlace.FormField);

        await using var doc = await LoadAsync(saved, Ct);
        doc.GetBookmarks()[0].Title.ShouldBe("About ");
        doc.Metadata.Title.ShouldBe("Contract with ");
        doc.GetFormFields()[0].Value.ShouldBeNullOrEmpty();
        var text = doc.Pages[2].ExtractText();
        text.ShouldContain("Dear");
        text.ShouldContain(", hello");
        text.ShouldContain("Smithson and Johnny stay");
        text.ShouldNotContain("SMITH,");
        doc.Pages[1].ExtractText().ShouldContain("Page one stays");
        var files = new EmbeddedFileEditor().GetEmbeddedFiles(doc);
        Encoding.ASCII.GetString(files.Single(static f => f.FileName == "notes.txt").Data).ShouldBe("Call  today.");

        // Nothing but the field name holds it, in any stream or string.
        foreach (var o in ((PdfDocumentAdapter)doc).Core.CollectObjects().Where(static o => o.Value is PdfStream))
        {
            var data = Encoding.Latin1.GetString(StreamFilters.Decode((PdfStream)o.Value).Span);
            data.ShouldNotContain("John Smith");
            data.ShouldNotContain("SMITH,");
        }
    }

    [Fact]
    public async Task TextNextToATerm_KeepsItsPosition()
    {
        await using var original = await LoadAsync(Pdf(), Ct);
        var (_, saved) = await RedactAsync(new RedactionOptions([Secret], true));
        await using var doc = await LoadAsync(saved, Ct);

        // The first line ends with ", hello", which stands behind the removed name.
        LineEnd(doc).ShouldBe(LineEnd(original), 0.01);
        doc.Pages[2].GetTextSpans()[^1].X.ShouldBe(original.Pages[2].GetTextSpans()[^1].X, 0.01);

        static double LineEnd(IPdfDocument document) => document.Pages[2].GetTextSpans().Where(static t => Math.Abs(t.Y - 300) < 1).Max(static t => t.X + t.Width);
    }

    [Theory, InlineData("Smithson", "Smith", 0), InlineData("a ﬁne day", "FINE", 1), InlineData("山田太郎様", "太郎", 1), InlineData("John\n  Smith John Smith", "john smith", 2), InlineData("אבג", "גבא", 1)]
    public void Find_MatchesWholeWords(string text, string term, int count) => Content.ShownText.Find(text, term).Count.ShouldBe(count);
}
