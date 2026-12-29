using System.Globalization;
using Shouldly;
using Unchained.Pdf.Abstractions;
using Unchained.Pdf.Core;
using Unchained.Pdf.Engine;
using Unchained.Pdf.Engine.PageResources;
using Unchained.Pdf.Models;
using Unchained.Pdf.Tests.Shared;
using Xunit;

namespace Unchained.Pdf.Tests.IntegrationTests;

public sealed class BookmarkEditorTests : PdfTestBase
{
    private static readonly BookmarkEditor Editor = new();


    // ── GetBookmarks (reading existing) ──────────────────────────────────────

    [Fact]
    public async Task GetBookmarks_WithOutlines_ReturnsItems()
    {
        await using var doc = await LoadAsync(PdfFixtures.WithOutlines(("Chapter 1", 1), ("Chapter 2", 2)), TestContext.Current.CancellationToken);
        doc.GetBookmarks().Count.ShouldBe(2);
    }

    [Fact]
    public async Task GetBookmarks_Titles_Match()
    {
        await using var doc = await LoadAsync(PdfFixtures.WithOutlines(("Introduction", 1)), TestContext.Current.CancellationToken);
        doc.GetBookmarks()[0].Title.ShouldBe("Introduction");
    }

    [Fact]
    public async Task GetBookmarks_PageNumbers_Match()
    {
        await using var doc = await LoadAsync(PdfFixtures.WithOutlines(("Ch1", 1), ("Ch2", 2)), TestContext.Current.CancellationToken);
        doc.GetBookmarks()[0].PageNumber.ShouldBe(1);
        doc.GetBookmarks()[1].PageNumber.ShouldBe(2);
    }

    [Fact]
    public async Task GetBookmarks_NoOutlines_ReturnsEmpty()
    {
        await using var doc = await LoadAsync(PdfFixtures.SinglePage(), TestContext.Current.CancellationToken);
        doc.GetBookmarks().ShouldBeEmpty();
    }

    // Every form of a destination (§12.3.2.3) and of a GoTo action (§12.6.4.2). The name tree has a loop and indirect arrays.
    [
        Theory,
        InlineData("/Dest [4 0 R /Fit]", 2),
        InlineData("/Dest /array", 2),
        InlineData("/Dest /dictionary", 2),
        InlineData("/Dest (array)", 2),
        InlineData("/Dest (dictionary)", 2),
        InlineData("/A << /S /GoTo /D [4 0 R /Fit] >>", 2),
        InlineData("/A << /S /GoTo /D /array >>", 2),
        InlineData("/A << /S /GoTo /D /dictionary >>", 2),
        InlineData("/A << /S /GoTo /D (array) >>", 2),
        InlineData("/A 11 0 R", 2),
        InlineData("/Dest (missing)", 0),
        InlineData("/A << /S /URI /URI (https://example.com) >>", 0),
        InlineData("/A << /S /GoToR /F (other.pdf) /D [1 /Fit] >>", 0)
    ]
    public async Task GetBookmarks_ResolvesEveryFormOfTarget(string target, int page)
    {
        var source = RawPdfBuilder.Build(
            [
                "<< /Type /Catalog /Pages 2 0 R /Outlines 5 0 R /Dests << /array [4 0 R /Fit] /dictionary << /D [4 0 R /Fit] >> >> /Names << /Dests 7 0 R >> >>",
                "<< /Type /Pages /Kids [3 0 R 4 0 R] /Count 2 >>",
                "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] >>",
                "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] >>",
                "<< /Type /Outlines /First 6 0 R /Last 6 0 R /Count 1 >>",
                $"<< /Title (T) /Parent 5 0 R {target} >>",
                "<< /Kids 8 0 R >>",
                "[7 0 R 9 0 R]",
                "<< /Names 10 0 R >>",
                "[(array) [4 0 R /Fit] (dictionary) << /D [4 0 R /Fit] >>]",
                "<< /S /GoTo /D 12 0 R >>",
                "(dictionary)"
            ]
        );
        await using var doc = await LoadAsync(source, TestContext.Current.CancellationToken);

        var bookmarks = doc.GetBookmarks();
        bookmarks.ShouldHaveSingleItem().PageNumber.ShouldBe(page);

        await Editor.SetBookmarksAsync(doc, bookmarks, TestContext.Current.CancellationToken);
        await using var saved = await SaveAndReloadAsync(doc, TestContext.Current.CancellationToken);
        saved.GetBookmarks().ShouldBe(bookmarks);
    }

    [
        Theory,
        InlineData("/Next 7 0 R", "/Next 6 0 R", "A,B"), // the siblings form a loop
        InlineData("/First 7 0 R", "/First 6 0 R", "A(B)"), // the child leads back to its parent
        InlineData("/First 7 0 R", "/Next 5 0 R", "A(B)") // and to the root
    ]
    public async Task GetBookmarks_LoopInOutline_ReadsEachItemOnce(string first, string second, string expected)
    {
        await using var doc = await LoadAsync(WithOutlineItems([$"<< /Title (A) {first} >>", $"<< /Title (B) {second} >>"]), TestContext.Current.CancellationToken);

        Describe(doc.GetBookmarks()).ShouldBe(expected);

        static string Describe(IReadOnlyList<Bookmark> items) =>
            string.Join(',', items.Select(static b => b.Children is null ? b.Title : $"{b.Title}({Describe(b.Children)})"));
    }

    [Fact]
    public async Task GetBookmarks_VeryDeepOutline_StopsAtTheDepthLimit()
    {
        // Item i is object 6 + i and the parent of the next one.
        var items = Enumerable.Range(0, 300).Select(static i => i < 299 ? $"<< /Title (T) /First {7 + i} 0 R >>" : "<< /Title (T) >>");
        await using var doc = await LoadAsync(WithOutlineItems(items), TestContext.Current.CancellationToken);

        var depth = 0;
        for (var level = doc.GetBookmarks(); level is not null; level = level[0].Children)
            depth++;

        depth.ShouldBe(200);
    }

    // The items are the objects 6 and up; the first one is the first of the outline.
    private static byte[] WithOutlineItems(IEnumerable<string> items) =>
        RawPdfBuilder.Build(
            [
                "<< /Type /Catalog /Pages 2 0 R /Outlines 5 0 R >>",
                "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
                "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] >>",
                "null",
                "<< /Type /Outlines /First 6 0 R >>",
                .. items
            ]
        );

    // ── What an item keeps (§12.3.3, Table 153) ───────────────────────────────

    [
        Theory,
        InlineData("/A << /S /URI /URI (https://example.com) /IsMap true >>", "/A<</S/URI/URI(https://example.com)/IsMap true>>"),
        InlineData("/A 7 0 R", "/A<</S/URI/URI(a:b)>>"),
        InlineData("/A << /S /GoToR /F (other.pdf) /D [1 /Fit] >>", "/A<</S/GoToR/F(other.pdf)/D[1/Fit]>>"),
        InlineData("/A << /S /Launch /F (run.txt) >>", "/A<</S/Launch/F(run.txt)>>"),
        InlineData("/A << /S /JavaScript /JS (app.beep\\(\\)) >>", "/A<</S/JavaScript/JS(app.beep\\(\\))>>"),
        InlineData("/Dest [4 0 R /XYZ 10 20 2]", "/Dest[P2/XYZ 10 20 2]"),
        InlineData("/A << /S /GoTo /D [4 0 R /FitH 30] >>", "/A<</S/GoTo/D[P2/FitH 30]>>"),
        InlineData("/Dest (named)", "/Dest(named)"),
        InlineData("/Dest [3 0 R /Fit] /C [1 0 0] /F 3", "/C[1 0 0]/F 3/Dest[P1/Fit]")
    ]
    public async Task SetBookmarksAsync_ReadItems_KeepTheirTargetAndStyle(string item, string expected)
    {
        await using var doc = await LoadAsync(WithTarget(item), TestContext.Current.CancellationToken);
        var bookmarks = doc.GetBookmarks().Select(static b => b with { Title = "New" }).ToList();

        // Twice: the second call writes into a document that the first one has rebuilt.
        await Editor.SetBookmarksAsync(doc, bookmarks, TestContext.Current.CancellationToken);
        await Editor.SetBookmarksAsync(doc, bookmarks, TestContext.Current.CancellationToken);
        await using var saved = await SaveAndReloadAsync(doc, TestContext.Current.CancellationToken);

        saved.GetBookmarks()[0].Title.ShouldBe("New");
        Target(saved).ShouldBe(expected);
    }

    [
        Theory,
        InlineData("/Dest [4 0 R /XYZ 10 20 2]"),
        InlineData("/A << /S /GoTo /D [4 0 R /FitH 30] >>"),
        InlineData("/Dest (named)"),
        InlineData("/A << /S /URI /URI (a:b) >>")
    ]
    public async Task SetBookmarksAsync_ChangedPageNumber_WinsOverTheOldTarget(string item)
    {
        await using var doc = await LoadAsync(WithTarget(item), TestContext.Current.CancellationToken);
        await Editor.SetBookmarksAsync(doc, [doc.GetBookmarks()[0] with { PageNumber = 1 }], TestContext.Current.CancellationToken);
        Target(doc).ShouldBe("/Dest[P1/Fit]");
    }

    // Object numbers mean something else in another file, and so may the name of a destination.
    [
        Theory,
        InlineData("/A << /S /URI /URI (a:b) >>", "/A<</S/URI/URI(a:b)>>"),
        InlineData("/Dest [4 0 R /XYZ 10 20 2]", "/Dest[P2/XYZ 10 20 2]"),
        InlineData("/Dest (named) /C [1 0 0]", "/C[1 0 0]/Dest[P2/Fit]"),
        InlineData("/A << /S /Launch /F 7 0 R >>", "")
    ]
    public async Task SetBookmarksAsync_BookmarksOfAnotherDocument_PointIntoTheTargetOnly(string item, string expected)
    {
        IReadOnlyList<Bookmark> bookmarks;
        await using (var source = await LoadAsync(WithTarget(item), TestContext.Current.CancellationToken))
            bookmarks = source.GetBookmarks();
        await using var doc = await LoadAsync(PdfFixtures.MultiPage(2), TestContext.Current.CancellationToken);

        await Editor.SetBookmarksAsync(doc, bookmarks, TestContext.Current.CancellationToken);

        Target(doc).ShouldBe(expected);
    }

    // Table 152: a negative /Count marks a closed item, and the items below it are not counted as visible.
    [Fact]
    public async Task SetBookmarksAsync_ClosedItem_StaysClosed()
    {
        await using var doc = await LoadAsync(
            WithOutlineItems(["<< /Title (A) /First 7 0 R /Last 7 0 R /Count -1 >>", "<< /Title (B) >>"]),
            TestContext.Current.CancellationToken
        );

        await Editor.SetBookmarksAsync(doc, doc.GetBookmarks(), TestContext.Current.CancellationToken);

        var core = ((PdfDocumentAdapter)doc).Core;
        var root = core.ResolveDict(core.Catalog["Outlines"]).ShouldNotBeNull();
        root["Count"].ShouldBeOfType<PdfInteger>().Value.ShouldBe(1);
        core.ResolveDict(root["First"]).ShouldNotBeNull()["Count"].ShouldBeOfType<PdfInteger>().Value.ShouldBe(-1);
    }

    [Fact]
    public async Task Uri_IsReadAndWritten()
    {
        await using var doc = await LoadAsync(PdfFixtures.MultiPage(2), TestContext.Current.CancellationToken);
        var link = new Bookmark("Site", 0) { Uri = "https://example.com/" };

        await Editor.SetBookmarksAsync(doc, [link], TestContext.Current.CancellationToken);
        var read = doc.GetBookmarks()[0];
        read.ShouldBe(link);
        read.ShouldNotBe(new Bookmark("Site", 0));

        await Editor.SetBookmarksAsync(doc, [read with { Uri = "a:b" }], TestContext.Current.CancellationToken);
        doc.GetBookmarks()[0].Uri.ShouldBe("a:b");

        await Editor.SetBookmarksAsync(doc, [doc.GetBookmarks()[0] with { Uri = null }], TestContext.Current.CancellationToken);
        Target(doc).ShouldBe("");
    }

    [Fact]
    public async Task GetBookmarks_PlainItem_EqualsOneThatIsBuiltByHand()
    {
        await using var doc = await LoadAsync(PdfFixtures.WithOutlines(("Ch1", 1)), TestContext.Current.CancellationToken);
        doc.GetBookmarks()[0].ShouldBe(new Bookmark("Ch1", 1));
    }

    // Two pages (objects 3 and 4), a named destination on the second one, one outline item and an object 7.
    private static byte[] WithTarget(string item) =>
        RawPdfBuilder.Build(
            [
                "<< /Type /Catalog /Pages 2 0 R /Outlines 5 0 R /Names << /Dests << /Names [(named) [4 0 R /Fit]] >> >> >>",
                "<< /Type /Pages /Kids [3 0 R 4 0 R] /Count 2 >>",
                "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] >>",
                "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] >>",
                "<< /Type /Outlines /First 6 0 R /Last 6 0 R /Count 1 >>",
                $"<< /Title (T) /Parent 5 0 R {item} >>",
                "<< /S /URI /URI (a:b) >>"
            ]
        );

    // The entries of the first item apart from its place in the tree; Pn stands for a reference to page n.
    private static string Target(IPdfDocument document)
    {
        var core = ((PdfDocumentAdapter)document).Core;
        var item = core.ResolveDict(core.ResolveDict(core.Catalog["Outlines"])!["First"])!;
        return string.Concat(new[] { "C", "F", "A", "Dest" }.Where(k => item[k] is not null).Select(k => $"/{k}{Gap(item[k]!)}{Write(item[k]!)}"));

        static string Gap(PdfObject value) => value is PdfInteger or PdfBoolean ? " " : string.Empty;

        string Write(PdfObject value) => value switch
        {
            PdfDictionary d => $"<<{string.Concat(d.Entries.Select(e => $"/{e.Key}{Gap(e.Value)}{Write(e.Value)}"))}>>",
            PdfArray a => $"[{string.Join(string.Empty, a.Elements.Select((e, i) => (i > 0 && e is PdfInteger or PdfReal ? " " : string.Empty) + Write(e)))}]",
            PdfName n => $"/{n.Value}",
            PdfString s => $"({s.ToText().Replace("(", "\\(").Replace(")", "\\)")})",
            PdfInteger i => i.Value.ToString(CultureInfo.InvariantCulture),
            PdfBoolean b => b.Value ? "true" : "false",
            PdfIndirectReference r => $"P{Enumerable.Range(1, document.PageCount).Single(n => ReferenceEquals(core.GetPage(n), core.Dereference(r)))}",
            _ => value.GetType().Name
        };
    }

    // ── SetBookmarksAsync ─────────────────────────────────────────────────────

    [Fact]
    public async Task SetBookmarksAsync_FlatList_BookmarksPresent()
    {
        await using var doc = await LoadAsync(PdfFixtures.MultiPage(2), TestContext.Current.CancellationToken);
        var bms = new List<Bookmark>
        {
            new("Part 1", 1),
            new("Part 2", 2)
        };
        await Editor.SetBookmarksAsync(doc, bms, TestContext.Current.CancellationToken);
        doc.GetBookmarks().Count.ShouldBe(2);
    }

    [Fact]
    public async Task SetBookmarksAsync_Titles_RoundTripped()
    {
        await using var doc = await LoadAsync(PdfFixtures.SinglePage(), TestContext.Current.CancellationToken);
        await Editor.SetBookmarksAsync(doc, [new("MyChapter", 1)], TestContext.Current.CancellationToken);
        doc.GetBookmarks()[0].Title.ShouldBe("MyChapter");
    }

    [Fact]
    public async Task SetBookmarksAsync_PageNumbers_RoundTripped()
    {
        await using var doc = await LoadAsync(PdfFixtures.MultiPage(2), TestContext.Current.CancellationToken);
        await Editor.SetBookmarksAsync(
            doc,
            [
                new("A", 1),
                new("B", 2)
            ],
            TestContext.Current.CancellationToken
        );
        doc.GetBookmarks()[0].PageNumber.ShouldBe(1);
        doc.GetBookmarks()[1].PageNumber.ShouldBe(2);
    }

    [Fact]
    public async Task SetBookmarksAsync_EmptyList_RemovesBookmarks()
    {
        await using var doc = await LoadAsync(PdfFixtures.WithOutlines(("Ch1", 1)), TestContext.Current.CancellationToken);
        await Editor.SetBookmarksAsync(doc, [], TestContext.Current.CancellationToken);
        doc.GetBookmarks().ShouldBeEmpty();
    }

    [Fact]
    public async Task SetBookmarksAsync_PageCountUnchanged()
    {
        await using var doc = await LoadAsync(PdfFixtures.MultiPage(3), TestContext.Current.CancellationToken);
        await Editor.SetBookmarksAsync(doc, [new("A", 1)], TestContext.Current.CancellationToken);
        doc.PageCount.ShouldBe(3);
    }

    [Fact]
    public async Task SetBookmarksAsync_RoundTrip_ParseableAfterSave()
    {
        await using var doc = await LoadAsync(PdfFixtures.MultiPage(2), TestContext.Current.CancellationToken);
        await Editor.SetBookmarksAsync(doc, [new("X", 1), new("Y", 2)], TestContext.Current.CancellationToken);
        using var ms = new MemoryStream();
        await Processor.SaveAsync(doc, ms, cancellationToken: TestContext.Current.CancellationToken);
        ms.Position = 0;
        await using var reloaded = await LoadAsync(ms, TestContext.Current.CancellationToken);
        reloaded.GetBookmarks().Count.ShouldBe(2);
    }

    [Fact]
    public async Task SetBookmarksAsync_NestedBookmarks_CountCorrect()
    {
        await using var doc = await LoadAsync(PdfFixtures.MultiPage(2), TestContext.Current.CancellationToken);
        var bms = new List<Bookmark>
        {
            new("Parent", 1, [new("Child", 2)])
        };
        await Editor.SetBookmarksAsync(doc, bms, TestContext.Current.CancellationToken);
        var top = doc.GetBookmarks();
        top.Count.ShouldBe(1);
        top[0].Children.ShouldNotBeNull();
        top[0].Children!.Count.ShouldBe(1);
    }

    [Fact]
    public async Task SetBookmarksAsync_Cancellation_ThrowsOperationCanceledException()
    {
        await using var doc = await LoadAsync(PdfFixtures.SinglePage(), TestContext.Current.CancellationToken);
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        await Should.ThrowAsync<OperationCanceledException>(() => Editor.SetBookmarksAsync(doc, [new("A", 1)], cts.Token));
    }
}
