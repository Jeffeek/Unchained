using System.Text;
using Shouldly;
using Unchained.Pdf.Abstractions;
using Unchained.Pdf.Core;
using Unchained.Pdf.Engine;
using Unchained.Pdf.Models;
using Unchained.Pdf.Tests.Shared;
using Xunit;

namespace Unchained.Pdf.Tests.IntegrationTests;

/// <summary>
///     Page operations keep outlines, destinations, labels, fields and tags, and clean up what pointed at
///     removed pages (ISO 32000-1 §7.7.2, §12.3, §12.4.2, §12.7, §14.7).
/// </summary>
public sealed class PageOperationDataTests : PdfTestBase
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Stream(string data) => $"<< /Length {data.Length} >>\nstream\n{data}\nendstream";

    // Three pages (3, 4, 5). Outline: "two" with child "three". Names d1 -> page 2, d2 -> page 3.
    // Labels i, ii, A-7. Page 2 has a text field, a link to page 3 and the first widget of a two-page field.
    private static byte[] Rich(string tag, string font = "Helvetica", string fieldType = "/Tx", string extra = "") =>
        RawPdfBuilder.Build(
            [
                "<< /Type /Catalog /Pages 2 0 R /Lang (en) /Outlines 6 0 R /OpenAction [5 0 R /Fit] " +
                "/Names << /Dests << /Names [(d1) [4 0 R /Fit] (d2) << /D [5 0 R /Fit] >>] >> >> " +
                "/PageLabels << /Nums [0 << /S /r >> 2 << /S /D /St 7 /P (A-) >>] >> " +
                "/MarkInfo << /Marked true >> /StructTreeRoot 16 0 R " +
                $"/AcroForm << /Fields [9 0 R 11 0 R] /CO [9 0 R] /DA (/F1 9 Tf 0 g) /DR << /Font << /F1 14 0 R >> >> >> {extra} >>",
                "<< /Type /Pages /Kids [3 0 R 4 0 R 5 0 R] /Count 3 /MediaBox [0 0 400 600] /Resources << /Font << /F1 14 0 R >> >> >>",
                "<< /Type /Page /Parent 2 0 R /Contents 15 0 R /StructParents 0 >>",
                "<< /Type /Page /Parent 2 0 R /Contents 15 0 R /StructParents 1 /Annots [9 0 R 10 0 R 12 0 R] >>",
                "<< /Type /Page /Parent 2 0 R /Contents 15 0 R /StructParents 2 /Annots [13 0 R] >>",
                "<< /Type /Outlines /First 7 0 R /Last 7 0 R /Count 2 >>",
                $"<< /Title ({tag} two) /Parent 6 0 R /First 8 0 R /Last 8 0 R /Count 1 /Dest (d1) >>",
                $"<< /Title ({tag} three) /Parent 7 0 R /A << /S /GoTo /D (d2) >> >>",
                $"<< /Type /Annot /Subtype /Widget /FT {fieldType} /T (name) /V ({tag}) /Rect [50 50 200 80] /P 4 0 R >>",
                "<< /Type /Annot /Subtype /Link /Rect [50 200 200 230] /A << /S /GoTo /D (d2) >> >>",
                $"<< /FT /Tx /T (both) /V ({tag}) /Kids [12 0 R 13 0 R] >>",
                "<< /Type /Annot /Subtype /Widget /Parent 11 0 R /Rect [50 90 200 120] /P 4 0 R /DA (/F1 7 Tf) >>",
                "<< /Type /Annot /Subtype /Widget /Parent 11 0 R /Rect [50 90 200 120] /P 5 0 R >>",
                $"<< /Type /Font /Subtype /Type1 /BaseFont /{font} >>",
                Stream("/P << /MCID 0 >> BDC BT /F1 24 Tf 50 500 Td (Text) Tj ET EMC"),
                "<< /Type /StructTreeRoot /K [17 0 R 18 0 R 19 0 R] /ParentTree << /Nums [0 [17 0 R] 1 [18 0 R] 2 [19 0 R]] >> /ParentTreeNextKey 3 >>",
                $"<< /Type /StructElem /S /P /P 16 0 R /Pg 3 0 R /K 0 /ActualText ({tag} tag one) >>",
                $"<< /Type /StructElem /S /P /P 16 0 R /Pg 4 0 R /K 0 /ActualText ({tag} tag two) >>",
                $"<< /Type /StructElem /S /P /P 16 0 R /Pg 5 0 R /K 0 /ActualText ({tag} tag three) >>"
            ]
        );

    private static byte[] Plain(int pages = 1) => RawPdfBuilder.Build(
        [
            "<< /Type /Catalog /Pages 2 0 R >>",
            $"<< /Type /Pages /Kids [{string.Join(' ', Enumerable.Range(3, pages).Select(static n => $"{n} 0 R"))}] /Count {pages} /MediaBox [0 0 400 600] >>",
            .. Enumerable.Repeat("<< /Type /Page /Parent 2 0 R /Resources << >> >>", pages)
        ]
    );

    private static async Task<View> SaveAsync(IPdfDocument document)
    {
        using var ms = new MemoryStream();
        await Processor.SaveAsync(document, ms, cancellationToken: Ct);
        return new View(ms.ToArray());
    }

    private static async Task<View> EditAsync(byte[] source, Func<PageOrganizer, IPdfDocument, Task> edit)
    {
        await using var doc = await LoadAsync(source, Ct);
        await edit(new PageOrganizer(), doc);
        return await SaveAsync(doc);
    }

    private static async Task<View> MergeAsync(MergeOptions options, params byte[][] sources)
    {
        var documents = new List<IPdfDocument>();
        foreach (var source in sources)
            documents.Add(await LoadAsync(source, Ct));
        await using var merged = await new DocumentMerger().MergeAsync(documents, options, Ct);
        return await SaveAsync(merged);
    }

    [
        Theory,
        InlineData("rotate"),
        InlineData("reorder")
    ]
    public async Task ChangingPages_KeepsEverything(string operation)
    {
        var view = await EditAsync(
            Rich("A"),
            (o, d) => operation == "rotate" ? o.RotatePagesAsync(d, [1], 90, true, Ct) : o.ReorderPagesAsync(d, [3, 1, 2], Ct)
        );
        var (one, two, three) = operation == "rotate" ? (1, 2, 3) : (2, 3, 1);

        view.Outline().ShouldBe([$"A two -> {two}", $"  A three -> {three}"]);
        view.Destinations().ShouldBe([$"d1 -> {two}", $"d2 -> {three}"]);
        view.Fields().ShouldBe(["name=A", "both=A"]);
        view.Labels()[one - 1].ShouldBe("r:1");
        view.Labels()[two - 1].ShouldBe("r:2");
        view.Labels()[three - 1].ShouldBe("A-D:7");
        view.Tags().ShouldBe(["A tag one", "A tag two", "A tag three"]);
        view.Catalog.ContainsKey("Lang").ShouldBeTrue();
        view.Catalog.ContainsKey("OpenAction").ShouldBeTrue();
        view.Core.Trailer[PdfName.ID].ShouldNotBeNull();
    }

    [Fact]
    public async Task DeletingAPage_RemovesWhatPointedAtIt()
    {
        var view = await EditAsync(Rich("A"), static (o, d) => o.DeletePagesAsync(d, [3], Ct));

        view.Outline().ShouldBe(["A two -> 2"]);
        view.Destinations().ShouldBe(["d1 -> 2"]);
        view.Labels().ShouldBe(["r:1", "r:2"]);
        view.Fields().ShouldBe(["name=A", "both=A"]);
        view.Field("both")[PdfName.Kids].ShouldBeOfType<PdfArray>().Count.ShouldBe(1);
        view.Catalog.ContainsKey("OpenAction").ShouldBeFalse();
        view.Tags().ShouldBe(["A tag one", "A tag two"]);
        Encoding.Latin1.GetString(view.Bytes).ShouldNotContain("tag three");
        view.Core.CollectObjects().Count(static o => o.Value is PdfDictionary d && d.IsType("Page")).ShouldBe(2);
        view.Annotations(2).Single(static a => a.GetName("Subtype") == "Link")[PdfName.A].ShouldBeNull();
    }

    [Fact]
    public async Task DeletingAPage_KeepsAnOutlineItem_ThatStillHasChildren()
    {
        var view = await EditAsync(Rich("A"), static (o, d) => o.DeletePagesAsync(d, [2], Ct));

        view.Outline().ShouldBe(["A two -> 0", "  A three -> 2"]);
        view.Fields().ShouldBe(["both=A"]);
        view.Form()["CO"].ShouldBeNull();
        view.Labels().ShouldBe(["r:1", "A-D:7"]);
    }

    [Fact]
    public async Task DeletingAllPagesOfAField_RemovesTheField()
    {
        var view = await EditAsync(Rich("A"), static (o, d) => o.DeletePagesAsync(d, [2, 3], Ct));

        view.Fields().ShouldBeEmpty();
        view.Outline().ShouldBeEmpty();
        view.Destinations().ShouldBeEmpty();
        view.Tags().ShouldBe(["A tag one"]);
    }

    [Fact]
    public async Task InsertingABlankPage_KeepsEverything()
    {
        await using var doc = await LoadAsync(Rich("A"), Ct);
        await new PageContentEditor().AddBlankPageAsync(doc, atPageNumber: 1, ct: Ct);
        var view = await SaveAsync(doc);

        view.Outline().ShouldBe(["A two -> 3", "  A three -> 4"]);
        view.Fields().ShouldBe(["name=A", "both=A"]);
        view.Labels().ShouldBe(["D:1", "r:1", "r:2", "A-D:7"]);
        view.Pages[0][PdfName.Resources].ShouldNotBeNull();
    }

    [Fact]
    public async Task Merge_RenamesCollisions_AndLinksFollow()
    {
        var view = await MergeAsync(MergeOptions.Default, Rich("A"), Rich("B", "Courier", "/Btn"));

        view.Outline().ShouldBe(["A two -> 2", "  A three -> 3", "B two -> 5", "  B three -> 6"]);
        view.Destinations().ShouldBe(["d1 -> 2", "d1_2 -> 5", "d2 -> 3", "d2_2 -> 6"]);
        view.Labels().ShouldBe(["r:1", "r:2", "A-D:7", "r:1", "r:2", "A-D:7"]);
        view.Fields().ShouldBe(["name=A", "both=A", "name_2=B", "both_2=B"]);
        view.Tags().ShouldBe(["A tag one", "A tag two", "A tag three", "B tag one", "B tag two", "B tag three"]);
        view.PageOf(view.Resolve<PdfDictionary>(view.Annotations(5).Single(static a => a.GetName("Subtype") == "Link")[PdfName.A])[PdfName.D]).ShouldBe(6);

        // /F1 means Courier in the second form, so it gets a name of its own (§12.7.2).
        var fonts = view.Resolve<PdfDictionary>(view.Resolve<PdfDictionary>(view.Form()["DR"])[PdfName.Font]);
        view.Resolve<PdfDictionary>(fonts["F1"]).GetName("BaseFont").ShouldBe("Helvetica");
        view.Resolve<PdfDictionary>(fonts["F1_2"]).GetName("BaseFont").ShouldBe("Courier");
        view.Text(view.Field("name_2")["DA"]).ShouldBe("/F1_2 9 Tf 0 g");
        view.Text(view.Resolve<PdfDictionary>(view.Resolve<PdfArray>(view.Field("both_2")[PdfName.Kids])[0])["DA"]).ShouldBe("/F1_2 7 Tf");
    }

    [Fact]
    public async Task Merge_ConnectsEveryPageToItsOwnTags()
    {
        var view = await MergeAsync(MergeOptions.Default, Rich("A"), Rich("B"));

        var numbers = view.Resolve<PdfArray>(view.Resolve<PdfDictionary>(view.Resolve<PdfDictionary>(view.Catalog["StructTreeRoot"])["ParentTree"])["Nums"]);
        var elements = Enumerable.Range(0, numbers.Count / 2).ToDictionary(i => ((PdfInteger)numbers[2 * i]).Value, i => view.Resolve<PdfArray>(numbers[(2 * i) + 1]));
        view.Pages.Select(p => view.Text(view.Resolve<PdfDictionary>(elements[((PdfInteger)p["StructParents"]!).Value][0])["ActualText"]))
            .ShouldBe(["A tag one", "A tag two", "A tag three", "B tag one", "B tag two", "B tag three"]);
    }

    [Fact]
    public async Task Merge_LabelsAnUnlabelledSourceFromOne()
    {
        (await MergeAsync(MergeOptions.Default, Rich("A"), Plain(2))).Labels().ShouldBe(["r:1", "r:2", "A-D:7", "D:1", "D:2"]);
        (await MergeAsync(MergeOptions.Default, Plain(2), Rich("A"))).Labels().ShouldBe(["D:1", "D:2", "r:1", "r:2", "A-D:7"]);
        (await MergeAsync(MergeOptions.Default, Plain(), Plain())).Catalog.ContainsKey("PageLabels").ShouldBeFalse();
    }

    [Fact]
    public async Task Merge_TakesDataFromALaterSource_WhenTheFirstHasNone()
    {
        var view = await MergeAsync(MergeOptions.Default, Plain(), Rich("B"));

        view.Outline().ShouldBe(["B two -> 3", "  B three -> 4"]);
        view.Destinations().ShouldBe(["d1 -> 3", "d2 -> 4"]);
        view.Fields().ShouldBe(["name=B", "both=B"]);
        view.Tags().ShouldBe(["B tag one", "B tag two", "B tag three"]);
        view.Catalog.ContainsKey("MarkInfo").ShouldBeTrue();
    }

    [Fact]
    public async Task Merge_WithoutOutlinesAndDestinations_LeavesThemOut()
    {
        var view = await MergeAsync(MergeOptions.Fast, Rich("A"), Rich("B"));

        view.Outline().ShouldBeEmpty();
        view.Destinations().ShouldBeEmpty();
        view.Fields().Count.ShouldBe(4);
    }

    [Fact]
    public async Task Split_KeepsOnlyWhatBelongsToThePart()
    {
        await using var doc = await LoadAsync(Rich("A"), Ct);
        var parts = await new PageOrganizer().SplitAsync(doc, [(1, 2), (3, 3)], Ct);
        var first = await SaveAsync(parts[0]);
        var second = await SaveAsync(parts[1]);

        first.Outline().ShouldBe(["A two -> 2"]);
        first.Labels().ShouldBe(["r:1", "r:2"]);
        first.Tags().ShouldBe(["A tag one", "A tag two"]);
        second.Outline().ShouldBe(["A two -> 0", "  A three -> 1"]);
        second.Destinations().ShouldBe(["d2 -> 1"]);
        second.Labels().ShouldBe(["A-D:7"]);
        second.Fields().ShouldBe(["both=A"]);
        Encoding.Latin1.GetString(second.Bytes).ShouldNotContain("A tag one");
    }

    [Fact]
    public async Task OptimizeResources_SharesEqualResources_ButNotDifferentStreams()
    {
        // Same length, same first and last 64 bytes, different middle.
        var pad = new string(' ', 80);
        byte[] Source(string word) => RawPdfBuilder.Build(
            [
                "<< /Type /Catalog /Pages 2 0 R >>", "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
                "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 400 600] /Contents 5 0 R /Resources << /Font << /F1 4 0 R >> >> >>",
                "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>", Stream($"{pad}BT /F1 24 Tf 50 500 Td ({word}) Tj ET{pad}")
            ]
        );

        var view = await MergeAsync(new MergeOptions(OptimizeResources: true), Source("ONE"), Source("TWO"), Source("ONE"));

        view.Core.CollectObjects().Count(static o => o.Value is PdfDictionary d && d.IsType("Font")).ShouldBe(1);
        view.Core.CollectObjects().Count(static o => o.Value is PdfStream).ShouldBe(2);
        await using var doc = await LoadAsync(view.Bytes, Ct);
        Enumerable.Range(1, 3).Select(i => doc.Pages[i].ExtractText().Trim()).ShouldBe(["ONE", "TWO", "ONE"]);
    }

    [Fact]
    public async Task Editing_KeepsTheDocumentInformation()
    {
        await using var doc = await LoadAsync(Rich("A"), Ct);
        await Processor.SetMetadataAsync(doc, DocumentMetadata.Empty with { Title = "Kept" }, Ct);
        await new PageOrganizer().RotatePagesAsync(doc, [1], 90, true, Ct);
        await new DocumentOptimizer().OptimizeAsync(doc, Ct);
        var view = await SaveAsync(doc);

        view.Text(view.Resolve<PdfDictionary>(view.Core.Trailer[PdfName.Info])[PdfName.Title]).ShouldBe("Kept");
        view.Core.Trailer[PdfName.ID].ShouldNotBeNull();
    }

    // Reads the saved file object by object, independent of the readers of the library.
    private sealed class View(byte[] bytes)
    {
        internal byte[] Bytes => bytes;
        internal Document.PdfDocumentCore Core { get; } = Document.PdfDocumentCore.Parse(bytes);
        internal IReadOnlyDictionary<string, PdfObject> Catalog => Core.Catalog.Entries;

        internal T Resolve<T>(PdfObject? value) where T : PdfObject => Core.Dereference(value ?? PdfNull.Instance).ShouldBeOfType<T>();

        internal string Text(PdfObject? value) => Resolve<PdfString>(value).ToText();

        private PdfArray Kids => Resolve<PdfArray>(Resolve<PdfDictionary>(Catalog["Pages"])[PdfName.Kids]);

        internal List<PdfDictionary> Pages => [.. Kids.Elements.Select(Resolve<PdfDictionary>)];

        internal List<PdfDictionary> Annotations(int page) => [.. Resolve<PdfArray>(Pages[page - 1]["Annots"]).Elements.Select(Resolve<PdfDictionary>)];

        // The page number that a destination leads to; 0 when there is none.
        internal int PageOf(PdfObject? destination)
        {
            var value = Core.Dereference(destination ?? PdfNull.Instance);
            if (value is PdfString name)
                value = Names().Single(n => n.Name == name.ToText()).Value;
            if (value is PdfDictionary dict)
                value = Core.Dereference(dict[PdfName.D] ?? PdfNull.Instance);
            return value is PdfArray a ? Kids.Elements.ToList().FindIndex(k => k is PdfIndirectReference r && r.ObjectNumber == ((PdfIndirectReference)a[0]).ObjectNumber) + 1 : 0;
        }

        private List<(string Name, PdfObject? Value)> Names()
        {
            if (!Catalog.TryGetValue("Names", out var names) || Resolve<PdfDictionary>(names)["Dests"] is not { } tree)
                return [];
            var pairs = Resolve<PdfArray>(Resolve<PdfDictionary>(tree)["Names"]);
            return [.. Enumerable.Range(0, pairs.Count / 2).Select(i => (Text(pairs[2 * i]), Core.Dereference(pairs[(2 * i) + 1])))];
        }

        internal List<string> Destinations() => [.. Names().Select(n => $"{n.Name} -> {PageOf(n.Value)}")];

        internal List<string> Outline()
        {
            var result = new List<string>();
            if (Catalog.TryGetValue("Outlines", out var root))
                Level(Resolve<PdfDictionary>(root), (PdfIndirectReference)root, "");
            return result;

            // Returns how many items show, and checks the links between them (§12.3.3).
            long Level(PdfDictionary parent, PdfIndirectReference parentRef, string indent)
            {
                long count = 0;
                PdfIndirectReference? previous = null;
                for (var next = parent[PdfName.First] as PdfIndirectReference; next is not null; next = Resolve<PdfDictionary>(next)[PdfName.Next] as PdfIndirectReference)
                {
                    var item = Resolve<PdfDictionary>(next);
                    var action = item[PdfName.A] is { } a ? Resolve<PdfDictionary>(a)[PdfName.D] : null;
                    result.Add($"{indent}{Text(item[PdfName.Title])} -> {PageOf(item[PdfName.Dest] ?? action)}");
                    ((PdfIndirectReference)item[PdfName.Parent]!).ObjectNumber.ShouldBe(parentRef.ObjectNumber);
                    (item["Prev"] as PdfIndirectReference)?.ObjectNumber.ShouldBe(previous?.ObjectNumber ?? -1);
                    count += 1 + (item[PdfName.First] is null ? 0 : Level(item, next, indent + "  "));
                    previous = next;
                }

                ((PdfIndirectReference)parent["Last"]!).ObjectNumber.ShouldBe(previous!.ObjectNumber);
                ((PdfInteger)parent["Count"]!).Value.ShouldBe(count);
                return count;
            }
        }

        // One "prefix + style:number" per page.
        internal List<string> Labels()
        {
            var numbers = Resolve<PdfArray>(Resolve<PdfDictionary>(Catalog["PageLabels"])["Nums"]);
            var ranges = Enumerable.Range(0, numbers.Count / 2).Select(i => (Start: ((PdfInteger)numbers[2 * i]).Value, Dict: Resolve<PdfDictionary>(numbers[(2 * i) + 1]))).ToList();
            ranges[0].Start.ShouldBe(0);
            return
            [
                .. Enumerable.Range(0, Kids.Count).Select(i =>
                    {
                        var (start, dict) = ranges.Last(r => r.Start <= i);
                        return $"{(dict["P"] is { } p ? Text(p) : "")}{dict.GetName("S")}:{((dict["St"] as PdfInteger)?.Value ?? 1) + i - start}";
                    }
                )
            ];
        }

        internal PdfDictionary Form() => Resolve<PdfDictionary>(Catalog["AcroForm"]);

        private IEnumerable<PdfDictionary> RootFields() => Resolve<PdfArray>(Form()["Fields"]).Elements.Select(Resolve<PdfDictionary>);

        internal PdfDictionary Field(string name) => RootFields().Single(f => Text(f["T"]) == name);

        internal List<string> Fields() => [.. RootFields().Select(f => $"{Text(f["T"])}={Text(f["V"])}")];

        internal List<string> Tags()
        {
            var root = (PdfIndirectReference)Catalog["StructTreeRoot"];
            var elements = Resolve<PdfArray>(Resolve<PdfDictionary>(root)["K"]).Elements.Select(Resolve<PdfDictionary>).ToList();
            elements.ShouldAllBe(e => ((PdfIndirectReference)e["P"]!).ObjectNumber == root.ObjectNumber);
            return [.. elements.Select(e => Text(e["ActualText"]))];
        }
    }
}
