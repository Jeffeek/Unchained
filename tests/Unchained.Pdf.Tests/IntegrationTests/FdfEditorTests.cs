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

/// <summary>Forms Data Format (ISO 32000-1 §12.7.7).</summary>
public sealed class FdfEditorTests : PdfTestBase
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static byte[] Form(string text = "", string list = "", string box = "/Off", string annotations = "", params string[] more) => RawPdfBuilder.Build(
        [
            "<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [5 0 R 8 0 R 9 0 R 10 0 R] /DA (/Helv 0 Tf 0 g) >> >>",
            "<< /Type /Pages /Kids [3 0 R 4 0 R] /Count 2 >>",
            $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 300] /Annots [6 0 R 7 0 R 8 0 R 9 0 R 10 0 R {annotations}] >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 300] >>",
            "<< /T (person) /Kids [6 0 R 7 0 R] >>",
            $"<< /Type /Annot /Subtype /Widget /Parent 5 0 R /T (name) /FT /Tx /F 4 /Rect [10 10 100 30] {text} >>",
            "<< /Type /Annot /Subtype /Widget /Parent 5 0 R /T (city) /FT /Tx /F 4 /Ff 1 /Rect [10 40 100 60] >>",
            $"<< /Type /Annot /Subtype /Widget /T (list) /FT /Ch /Ff 2097152 /F 4 /Opt [(One) (Two) (Three)] /Rect [10 70 100 130] {list} >>",
            $"<< /Type /Annot /Subtype /Widget /T (agree) /FT /Btn /F 4 /V {box} /AS {box} /Rect [10 140 30 160] /AP << /N << /Yes 11 0 R >> >> >>",
            "<< /Type /Annot /Subtype /Widget /T (push) /FT /Btn /Ff 65536 /F 4 /Rect [10 170 30 190] >>",
            "<< /Type /XObject /Subtype /Form /BBox [0 0 20 20] /Length 0 >>\nstream\n\nendstream",
            .. more
        ]
    );

    private static byte[] Fdf(string content, string objects = "") => Encoding.Latin1.GetBytes($"%FDF-1.2\n1 0 obj\n<< /FDF << {content} >> >>\nendobj\n{objects}trailer\n<< /Root 1 0 R >>\n%%EOF\n");

    private static PdfDictionary Annotation(IPdfDocument doc, int page, int index)
    {
        var core = ((PdfDocumentAdapter)doc).Core;
        return core.ResolveDict(core.ResolveAnnots(core.GetPage(page))![index])!;
    }

    [Fact]
    public async Task ExportAndImport_CarryValuesAndAnnotations()
    {
        await using var source = await LoadAsync(
            Form(
                "/V (Ann \\(1\\) \\304)",
                "/V [(One) (Three)]",
                "/Yes",
                "12 0 R 13 0 R 15 0 R",
                "<< /Type /Annot /Subtype /FileAttachment /P 3 0 R /Rect [200 200 220 220] /Popup 13 0 R /FS << /Type /Filespec /F (a.txt) /EF << /F 14 0 R >> >> /A << /S /JavaScript /JS (bad) >> >>",
                "<< /Type /Annot /Subtype /Popup /Parent 12 0 R /P 3 0 R /Rect [200 100 280 180] >>",
                "<< /Type /EmbeddedFile /Length 4 >>\nstream\ndata\nendstream",
                "<< /Type /Annot /Subtype /Link /Rect [0 0 5 5] >>"
            ),
            Ct
        );
        var editor = new FdfEditor();
        var fdf = editor.Export(source);
        var text = Encoding.Latin1.GetString(fdf);
        text.ShouldStartWith("%FDF-1.2\n");
        text.ShouldEndWith("%%EOF\n");
        text.ShouldNotContain("push");
        text.ShouldNotContain("JavaScript");
        text.ShouldNotContain("/Pages");

        await using var target = await LoadAsync(Form(), Ct);
        await editor.ImportAsync(target, fdf, Ct);
        await using var result = await SaveAndReloadAsync(target, Ct);
        var fields = result.GetFormFields().ToDictionary(static f => f.Name);
        fields["person.name"].Value.ShouldBe("Ann (1) Ä");
        fields["person.city"].Value.ShouldBeNull();
        fields["list"].Values.ShouldBe(["One", "Three"]);
        fields["agree"].Value.ShouldBe("Yes");
        Annotation(result, 1, 3).GetName("AS").ShouldBe("Yes");
        Annotation(result, 1, 0)["AP"].ShouldNotBeNull();

        var core = ((PdfDocumentAdapter)result).Core;
        var annotations = core.ResolveAnnots(core.GetPage(1))!;
        annotations.Count.ShouldBe(7);
        var file = Annotation(result, 1, 5);
        file["Page"].ShouldBeNull();
        file["Popup"].ShouldBe(annotations[6]);
        Annotation(result, 1, 6)["Parent"].ShouldBe(annotations[5]);
        core.ResolveDict(file["P"]).ShouldBe(core.GetPage(1));
        var data = core.ResolveStream(core.ResolveDict(core.ResolveDict(file["FS"])!["EF"])!["F"])!;
        Encoding.ASCII.GetString(core.DecodeStream(data).Span).ShouldBe("data");
    }

    // §12.7.4.3, Table 228 — a password is not to be stored.
    [Fact]
    public async Task Export_LeavesOutPasswords()
    {
        await using var doc = await LoadAsync(Form("/Ff 8192 /V (secret)", "/V (Two)"), Ct);
        var text = Encoding.Latin1.GetString(new FdfEditor().Export(doc));
        text.ShouldNotContain("secret");
        text.ShouldContain("(Two)");
    }

    // §12.7.8 — either a stream or an array of packets.
    [Theory, InlineData("/XFA 4 0 R", true), InlineData("/XFA [(template) 4 0 R]", true), InlineData("", false)]
    public async Task XfaForm_IsReported(string entry, bool expected)
    {
        await using var doc = await LoadAsync(
            RawPdfBuilder.Build(
                [
                    $"<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [] {entry} >> >>", "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
                    "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 300] >>", "<< /Length 6 >>\nstream\n<xdp/>\nendstream"
                ]
            ),
            Ct
        );
        doc.HasXfaForm.ShouldBe(expected);
    }

    // Table 246 — /Ff wins over /SetFf and /ClrFf, and bits are set before others are cleared. Names may contain a period.
    [
        Theory,
        InlineData("/SetFf 2 /ClrFf 1", 2),
        InlineData("/SetFf 3 /ClrFf 1", 2),
        InlineData("/Ff 4 /SetFf 2", 4),
        InlineData("", 1)
    ]
    public async Task Import_Flags(string entries, int expected)
    {
        await using var doc = await LoadAsync(Form(), Ct);
        await new FdfEditor().ImportAsync(doc, Fdf($"/Fields [<< /T (person.city) /V (Rome) /SetF 2 {entries} >> << /T (unknown) /V (x) >>]"), Ct);
        doc.GetFormFields().Single(static f => f.Name == "person.city").Value.ShouldBe("Rome");
        Annotation(doc, 1, 1)["Ff"].ReadInt().ShouldBe(expected);
        Annotation(doc, 1, 1)["F"].ReadInt().ShouldBe(6);
    }

    [
        Theory,
        InlineData("/utf_8", "<D09FD180D0B8>", "При"),
        InlineData("/Shift_JIS", "<8ABF8E9A>", "漢字"),
        InlineData("/utf_8", "<FEFF6F22>", "漢"),
        InlineData("/PDFDocEncoding", "(\\200)", "•")
    ]
    public async Task Import_UsesTheDeclaredEncoding(string encoding, string value, string expected)
    {
        await using var doc = await LoadAsync(Form(), Ct);
        await new FdfEditor().ImportAsync(doc, Fdf($"/Encoding {encoding} /Fields [2 0 R]", $"2 0 obj << /T (person) /Kids [<< /T (name) /V {value} >>] >> endobj\n"), Ct);
        doc.GetFormFields()[0].Value.ShouldBe(expected);
    }

    [Fact]
    public async Task Import_AnnotationsGoToTheirPage_AndOthersAreSkipped()
    {
        await using var doc = await LoadAsync(Form(), Ct);
        await new FdfEditor().ImportAsync(
            doc,
            Fdf(
                "/Annots [2 0 R << /Type /Annot /Subtype /Text /Page 1 /Rect [1 1 9 9] /IRT 2 0 R /Contents (reply) >> << /Subtype /Text /Page 9 /Rect [1 1 9 9] >> << /Subtype /Link /Page 1 /Rect [1 1 9 9] >>]",
                "2 0 obj << /Type /Annot /Subtype /Highlight /Page 1 /Rect [1 1 9 9] /QuadPoints [1 9 9 9 1 1 9 1] /Contents (first) /A << /S /JavaScript /JS (bad) >> >> endobj\n"
            ),
            Ct
        );
        doc.Pages[2].GetAnnotations().Select(static a => a.Contents).ShouldBe(["first", "reply"]);
        var core = ((PdfDocumentAdapter)doc).Core;
        Annotation(doc, 2, 1)["IRT"].ShouldBe(core.ResolveAnnots(core.GetPage(2))![0]);
        Annotation(doc, 2, 0)["A"].ShouldBeNull();
    }

    [Fact]
    public async Task Import_AValueThatDoesNotFit_ChangesNothing()
    {
        await using var doc = await LoadAsync(Form("/V (old)"), Ct);
        await Should.ThrowAsync<ArgumentException>(() => new FdfEditor().ImportAsync(doc, Fdf("/Fields [<< /T (person) /Kids [<< /T (name) /V (new) >>] >> << /T (list) /V (Nine) >>]"), Ct));
        doc.GetFormFields()[0].Value.ShouldBe("old");
    }

    [Theory, InlineData("nothing"), InlineData("%FDF-1.2\n1 0 obj\n<< /Other 1 >>\nendobj\ntrailer\n<< /Root 1 0 R >>\n%%EOF")]
    public async Task Import_OtherData_IsAnError(string data)
    {
        await using var doc = await LoadAsync(Form(), Ct);
        await Should.ThrowAsync<PdfException>(() => new FdfEditor().ImportAsync(doc, Encoding.ASCII.GetBytes(data), Ct));
    }
}
