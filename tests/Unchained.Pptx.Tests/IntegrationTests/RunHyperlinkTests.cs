using Unchained.Pptx.Models;
using Unchained.Ooxml.Opc;
using Unchained.Drawing.Encoders;
using Unchained.Drawing;
using Shouldly;
using Unchained.Ooxml;
using Unchained.Ooxml.Text;
using Unchained.Pptx.Engine;
using Unchained.Pptx.Shapes;
using Unchained.Pptx.Tests.Shared;
using Xunit;

namespace Unchained.Pptx.Tests.IntegrationTests;

/// <summary>
///     Run-level (text) hyperlinks via <see cref="RunFormat.Hyperlink" /> (M-G). External URLs and
///     internal slide jumps round-trip and preserve the run's other formatting.
/// </summary>
public sealed class RunHyperlinkTests : PptxTestBase
{
    private static Run AddLinkedRun(PresentationDocument doc, int slideIndex, string text)
    {
        var box = doc.Slides[slideIndex]
            .Shapes.AddTextBox(
                Emu.Zero,
                Emu.Zero,
                Emu.FromInches(4),
                Emu.FromInches(1)
            );
        var para = box.TextFrame.Paragraphs.Add();
        return para.Runs.Add(text);
    }

    [Fact]
    public async Task RunUrlHyperlink_RoundTrips()
    {
        var doc = PptxFixtures.WithSlides(1);
        var run = AddLinkedRun(doc, 0, "click me");
        run.Format.Bold = InheritableBool.True;
        run.Format.Hyperlink = RunHyperlink.ToUrl("https://example.com");
        run.Format.Hyperlink.Tooltip = "Go";

        var reloaded = await PptxFixtures.RoundTripAsync(doc);
        var reRun = reloaded.Slides[0]
            .Shapes
            .OfType<AutoShape>()
            .First()
            .TextFrame.Paragraphs[0]
            .Runs[0];

        reRun.Format.Hyperlink.ShouldNotBeNull();
        reRun.Format.Hyperlink.Url.ShouldBe("https://example.com");
        reRun.Format.Hyperlink.Tooltip.ShouldBe("Go");
        reRun.Format.Bold.ShouldBe(InheritableBool.True, "run formatting must survive alongside the link");
    }

    [Fact]
    public async Task RunSlideJumpHyperlink_RoundTripsAsSlideNumber()
    {
        var doc = PptxFixtures.WithSlides(3);
        var run = AddLinkedRun(doc, 0, "to slide 3");
        run.Format.Hyperlink = RunHyperlink.ToSlide(3);

        var reloaded = await PptxFixtures.RoundTripAsync(doc);
        var reRun = reloaded.Slides[0]
            .Shapes
            .OfType<AutoShape>()
            .First()
            .TextFrame.Paragraphs[0]
            .Runs[0];

        reRun.Format.Hyperlink.ShouldNotBeNull();
        reRun.Format.Hyperlink.TargetSlideNumber.ShouldBe(3);
        reRun.Format.Hyperlink.Url.ShouldBeNull();
    }

    [Fact]
    public async Task MultipleRunLinks_OnSameSlide_RoundTrip()
    {
        var doc = PptxFixtures.WithSlides(1);
        var box = doc.Slides[0].Shapes.AddTextBox(Emu.Zero, Emu.Zero, Emu.FromInches(4), Emu.FromInches(1));
        var para = box.TextFrame.Paragraphs.Add();
        var a = para.Runs.Add("one ");
        a.Format.Hyperlink = RunHyperlink.ToUrl("https://one.example");
        var b = para.Runs.Add("two");
        b.Format.Hyperlink = RunHyperlink.ToUrl("https://two.example");

        var reloaded = await PptxFixtures.RoundTripAsync(doc);
        var runs = reloaded.Slides[0]
            .Shapes
            .OfType<AutoShape>()
            .First()
            .TextFrame.Paragraphs[0].Runs;

        runs.Count.ShouldBe(2);
        runs[0].Format.Hyperlink!.Url.ShouldBe("https://one.example");
        runs[1].Format.Hyperlink!.Url.ShouldBe("https://two.example");
    }

    [Fact]
    public async Task RunWithoutLink_StaysNull()
    {
        var doc = PptxFixtures.WithSlides(1);
        AddLinkedRun(doc, 0, "plain");

        var reloaded = await PptxFixtures.RoundTripAsync(doc);
        var reRun = reloaded.Slides[0]
            .Shapes
            .OfType<AutoShape>()
            .First()
            .TextFrame.Paragraphs[0]
            .Runs[0];

        reRun.Format.Hyperlink.ShouldBeNull();
    }

    [Theory, InlineData(false), InlineData(true)]
    public async Task ReloadedDeck_WithLinksPicturesAndNotes_SavesUniqueRelationshipIds(bool useOpenXmlEngine)
    {
        var ct = TestContext.Current.CancellationToken;
        var png = PngEncoder.Encode(new RasterBuffer(2, 2));
        var doc = PptxFixtures.WithSlides(2);
        for (var i = 0; i < 2; i++)
        {
            var slide = doc.Slides[i];
            if (i == 1) // the shared image gets its id on slide 1, where that id is still free
                AddLinkedRun(doc, i, "run before").Format.Hyperlink = RunHyperlink.ToUrl("https://example.com/before");
            slide.Shapes.AddPicture(doc.Media.AddImage(png, "image/png"), Emu.Zero, Emu.Zero, Emu.FromInches(1), Emu.FromInches(1));
            slide.Shapes[^1].ClickAction = HyperlinkAction.ToUrl($"https://example.com/shape{i}");
            AddLinkedRun(doc, i, "run").Format.Hyperlink = RunHyperlink.ToUrl($"https://example.com/run{i}");
            slide.Notes.NotesText = "note";
        }

        using var first = new MemoryStream();
        await Processor.SaveAsync(doc, first, cancellationToken: ct);
        await using var reopened = await Processor.LoadAsync(first.ToArray(), new OpenOptions { UseOpenXmlEngine = useOpenXmlEngine }, ct);
        AddLinkedRun(reopened, 0, "added").Format.Hyperlink = RunHyperlink.ToUrl("https://example.com/added");
        reopened.Slides[0].Shapes.AddPicture(reopened.Media.AddImage((byte[])[.. png, 0], "image/png"), Emu.Zero, Emu.Zero, Emu.FromInches(1), Emu.FromInches(1));

        using var second = new MemoryStream();
        await Processor.SaveAsync(reopened, second, cancellationToken: ct);

        var package = OpcPackage.Open(second.ToArray());
        foreach (var part in package.Parts)
            part.Relationships.Select(static r => r.Id).ShouldBeUnique(part.Uri);

        await using var last = await Processor.LoadAsync(second.ToArray(), new OpenOptions { UseOpenXmlEngine = useOpenXmlEngine }, ct);
        for (var i = 0; i < 2; i++)
        {
            var pictures = last.Slides[i].Shapes.OfType<PictureShape>().ToList();
            pictures[0].ClickAction!.Url.ShouldBe($"https://example.com/shape{i}");
            if (!useOpenXmlEngine)
                pictures.ShouldAllBe(static p => p.Image != null);
        }

        if (useOpenXmlEngine)
            return; // that reader resolves neither run links nor the r:id that PresentationWriter puts on pictures

        Links(last, 0).ShouldBe(["https://example.com/run0", "https://example.com/added"]);
        Links(last, 1).ShouldBe(["https://example.com/before", "https://example.com/run1"]);

        static IEnumerable<string?> Links(PresentationDocument deck, int slide) =>
            deck.Slides[slide].Shapes.OfType<AutoShape>()
                .SelectMany(static s => s.TextFrame.Paragraphs)
                .SelectMany(static p => p.Runs)
                .Select(static r => r.Format.Hyperlink?.Url)
                .Where(static u => u is not null);
    }
}
