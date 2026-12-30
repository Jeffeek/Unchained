using System.IO.Compression;
using System.Xml.Linq;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;
using Shouldly;
using System.Net.Mime;
using Unchained.Ooxml;
using Unchained.Pptx.Engine;
using Unchained.Pptx.Models;
using Unchained.Pptx.Shapes;
using Unchained.Pptx.Tests.Shared;
using Xunit;
using Sdk = DocumentFormat.OpenXml.Packaging.PresentationDocument;
using SlideMasterId = DocumentFormat.OpenXml.Presentation.SlideMasterId;
using SaveOptions = Unchained.Pptx.Models.SaveOptions;
using PresentationDocument = Unchained.Pptx.Engine.PresentationDocument;

namespace Unchained.Pptx.Tests.IntegrationTests;

/// <summary>
///     Masters, layouts, themes and cloned slides are saved so that PowerPoint can open the file: ids and part
///     names are unique, and everything the XML refers to is in the package.
/// </summary>
public sealed class MasterAndCloneSaveTests : PptxTestBase
{
    private static readonly XNamespace P = PptxTestConstants.PresentationMlNamespace;
    private static readonly XNamespace A = PptxTestConstants.DrawingMlNamespace;
    private static readonly XNamespace R = PptxTestConstants.RelationshipsNamespace;

    private static readonly byte[] Png = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg=="
    );

    // Bytes after the end of a PNG are ignored, so these differ but all show the same picture.
    private static readonly byte[] MasterLogo = [.. Png, 1];
    private static readonly byte[] LayoutLogo = [.. Png, 2];
    private static readonly byte[] ThemePicture = [.. Png, 3];

    private static async Task<byte[]> SampleAsync(string name) =>
        await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "TestFiles", "python-pptx", name), TestContext.Current.CancellationToken);

    private async Task<PresentationDocument> LoadAsync(byte[] bytes, bool openXmlEngine = false) =>
        await Processor.LoadAsync(bytes, new OpenOptions { UseOpenXmlEngine = openXmlEngine }, TestContext.Current.CancellationToken);

    // Saves and checks what makes PowerPoint refuse a file: the schema, dangling ids and shared id ranges.
    private async Task<byte[]> SaveAsync(PresentationDocument doc, bool openXmlEngine = false)
    {
        using var ms = new MemoryStream();
        await Processor.SaveAsync(doc, ms, new SaveOptions { UseOpenXmlEngine = openXmlEngine }, TestContext.Current.CancellationToken);
        var bytes = ms.ToArray();

        using var package = Sdk.Open(new MemoryStream(bytes), false);
        new OpenXmlValidator(FileFormatVersions.Office2016).Validate(package, TestContext.Current.CancellationToken)
            .Select(static e => $"{e.Part?.Uri}{e.Path?.XPath}: {e.Description}")
            .ShouldBeEmpty();

        var ids = package.PresentationPart!.Presentation!.SlideMasterIdList!.Elements<SlideMasterId>()
            .Select(static m => m.Id!.Value)
            .Concat(
                package.PresentationPart.SlideMasterParts.SelectMany(static m =>
                    m.SlideMaster!.SlideLayoutIdList!.Elements<DocumentFormat.OpenXml.Presentation.SlideLayoutId>().Select(static l => l.Id!.Value)
                )
            )
            .ToList();
        ids.ShouldBeUnique();
        return bytes;
    }

    // The bytes of the pictures that the XML of a part shows.
    private static List<byte[]> Pictures(OpenXmlPart part)
    {
        using var stream = part.GetStream();
        return
        [
            .. XDocument.Load(stream).Descendants(A + "blip").Select(blip =>
                {
                    using var image = part.GetPartById((string)blip.Attribute(R + "embed")!).GetStream();
                    using var data = new MemoryStream();
                    image.CopyTo(data);
                    return data.ToArray();
                }
            )
        ];
    }

    // A deck with one picture on the master, one on every layout and one in the theme's background fills.
    private static async Task<byte[]> DeckWithMasterPicturesAsync()
    {
        using var ms = new MemoryStream();
        await ms.WriteAsync(await SampleAsync(PptxTestConstants.SlidesDeck), TestContext.Current.CancellationToken);
        using (var package = Sdk.Open(ms, true))
        {
            var master = package.PresentationPart!.SlideMasterParts.Single();
            AddPicture(master, master.AddImagePart(ImagePartType.Png), MasterLogo);

            // The sample has one layout; a copy of it makes two.
            var second = master.AddNewPart<SlideLayoutPart>();
            using (var first = master.SlideLayoutParts.First().GetStream())
                second.FeedData(first);
            _ = second.AddPart(master);
            Change(
                master,
                root => root.Element(P + "sldLayoutIdLst")!.Add(
                    new XElement(P + "sldLayoutId", new XAttribute("id", 2147483700), new XAttribute(R + "id", master.GetIdOfPart(second)))
                )
            );

            ImagePart? shared = null;
            foreach (var layout in master.SlideLayoutParts)
            {
                if (shared != null)
                    _ = layout.AddPart(shared);
                shared ??= layout.AddImagePart(ImagePartType.Png);
                AddPicture(layout, shared, LayoutLogo);
            }

            var theme = master.ThemePart!;
            var image = theme.AddImagePart(ImagePartType.Png);
            image.FeedData(new MemoryStream(ThemePicture));
            Change(
                theme,
                root => root.Descendants(A + "bgFillStyleLst").Single().Elements().Last()
                    .ReplaceWith(XElement.Parse($"""<a:blipFill xmlns:a="{A}" xmlns:r="{R}"><a:blip r:embed="{theme.GetIdOfPart(image)}"/><a:stretch/></a:blipFill>"""))
            );
        }

        return ms.ToArray();
    }

    private static void AddPicture(OpenXmlPart owner, ImagePart image, byte[] data)
    {
        image.FeedData(new MemoryStream(data));
        Change(
            owner,
            root => root.Descendants(P + "spTree").Single().Add(
                XElement.Parse(
                    $"""
                     <p:pic xmlns:p="{P}" xmlns:a="{A}" xmlns:r="{R}">
                       <p:nvPicPr><p:cNvPr id="900" name="Logo"/><p:cNvPicPr/><p:nvPr userDrawn="1"/></p:nvPicPr>
                       <p:blipFill><a:blip r:embed="{owner.GetIdOfPart(image)}"/><a:stretch><a:fillRect/></a:stretch></p:blipFill>
                       <p:spPr><a:xfrm><a:off x="0" y="0"/><a:ext cx="900" cy="900"/></a:xfrm><a:prstGeom prst="rect"><a:avLst/></a:prstGeom></p:spPr>
                     </p:pic>
                     """
                )
            )
        );
    }

    private static void Change(OpenXmlPart part, Action<XElement> change)
    {
        XDocument xml;
        using (var stream = part.GetStream())
            xml = XDocument.Load(stream);
        change(xml.Root!);
        using var target = part.GetStream(FileMode.Create);
        xml.Save(target);
    }

    private static void ShouldHavePictures(byte[] bytes, int masterIndex)
    {
        using var package = Sdk.Open(new MemoryStream(bytes), false);
        var masterId = package.PresentationPart!.Presentation!.SlideMasterIdList!.Elements<SlideMasterId>()
            .ElementAt(masterIndex).RelationshipId!.Value!;
        var master = (SlideMasterPart)package.PresentationPart.GetPartById(masterId);

        Pictures(master).ShouldHaveSingleItem().ShouldBe(MasterLogo);
        Pictures(master.ThemePart!).ShouldHaveSingleItem().ShouldBe(ThemePicture);
        master.SlideLayoutParts.Count().ShouldBeGreaterThan(1);
        foreach (var layout in master.SlideLayoutParts)
            Pictures(layout).ShouldHaveSingleItem().ShouldBe(LayoutLogo);

        // The layouts share one picture.
        _ = master.SlideLayoutParts.Select(static l => l.ImageParts.Single().Uri).Distinct().ShouldHaveSingleItem();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PicturesOfMasterLayoutAndTheme_SurviveRepeatedSaves(bool openXmlEngine)
    {
        await using var doc = await LoadAsync(await DeckWithMasterPicturesAsync(), openXmlEngine);
        _ = await SaveAsync(doc);
        await using var again = await LoadAsync(await SaveAsync(doc));

        ShouldHavePictures(await SaveAsync(again), 0);
    }

    [Fact]
    public async Task SlideClonedIntoAnotherDeck_BringsItsMasterLayoutsAndPictures()
    {
        await using var source = await LoadAsync(await DeckWithMasterPicturesAsync());
        await using var target = await LoadAsync(await SampleAsync(PptxTestConstants.ShapesDeck));
        var masterXml = source.Masters[0].RawElement!.Element(P + "txStyles")!.ToString();
        var before = target.Slides.Count;
        foreach (var slide in source.Slides)
            _ = target.Slides.AddClone(slide);

        await using var again = await LoadAsync(await SaveAsync(target));
        var bytes = await SaveAsync(again);

        ShouldHavePictures(bytes, 1);
        using var package = Sdk.Open(new MemoryStream(bytes), false);
        package.PresentationPart!.SlideParts.Count().ShouldBe(before + source.Slides.Count);
        again.Masters.Count.ShouldBe(2);
        again.Masters[1].RawElement!.Element(P + "txStyles")!.ToString().ShouldBe(masterXml);
        again.Slides[before].Layout.Master.ShouldBeSameAs(again.Masters[1]);
        again.Slides[before].Layout.Name.ShouldBe(source.Slides[0].Layout.Name);
    }

    [Fact]
    public async Task PictureAddedToANewMasterAndLayout_IsSaved()
    {
        await using var doc = PptxFixtures.WithSlides(1);
        var image = doc.Media.AddImage(MasterLogo, MediaTypeNames.Image.Png);
        var length = Emu.FromInches(1);
        _ = doc.Masters[0].Shapes.AddPicture(image, length, length, length, length);
        _ = doc.Masters[0].Layouts[0].Shapes.AddPicture(image, length, length, length, length);
        _ = doc.Media.RemoveUnused(doc.Slides);

        using var package = Sdk.Open(new MemoryStream(await SaveAsync(doc)), false);

        var master = package.PresentationPart!.SlideMasterParts.Single();
        Pictures(master).ShouldHaveSingleItem().ShouldBe(MasterLogo);
        master.SlideLayoutParts.SelectMany(Pictures).ShouldHaveSingleItem().ShouldBe(MasterLogo);
    }

    [Fact]
    public async Task LinkOnAMaster_IsKept_UntilItsSlideIsRemoved()
    {
        using var ms = new MemoryStream();
        await ms.WriteAsync(await SampleAsync(PptxTestConstants.SlidesDeck), TestContext.Current.CancellationToken);
        using (var package = Sdk.Open(ms, true))
        {
            var presentation = package.PresentationPart!;
            var master = presentation.SlideMasterParts.Single();
            var first = presentation.Presentation!.SlideIdList!.Elements<DocumentFormat.OpenXml.Presentation.SlideId>().First();
            var link = master.CreateRelationshipToPart(presentation.GetPartById(first.RelationshipId!.Value!));
            Change(
                master,
                root => root.Descendants(P + "cNvPr").Last().Add(
                    XElement.Parse($"""<a:hlinkClick xmlns:a="{A}" xmlns:r="{R}" r:id="{link}" action="ppaction://hlinksldjump"/>""")
                )
            );
        }

        await using var doc = await LoadAsync(ms.ToArray());
        Links(await SaveAsync(doc)).ShouldBe(1);

        doc.Slides.Remove(doc.Slides[0]);
        Links(await SaveAsync(doc)).ShouldBe(0);

        static int Links(byte[] bytes)
        {
            using var package = Sdk.Open(new MemoryStream(bytes), false);
            using var stream = package.PresentationPart!.SlideMasterParts.Single().GetStream();
            return XDocument.Load(stream).Descendants(A + "hlinkClick").Count();
        }
    }

    [Fact]
    public async Task ClonedCharts_GetTheirOwnParts()
    {
        await using var doc = await LoadAsync(await SampleAsync(PptxTestConstants.ChartsDeck));
        var charts = doc.Slides[0].Shapes.OfType<ChartShape>().Count();
        _ = doc.Slides.AddClone(doc.Slides[0]);

        await using var again = await LoadAsync(await SaveAsync(doc));
        _ = again.Slides.AddClone(again.Slides[0]);
        using var package = Sdk.Open(new MemoryStream(await SaveAsync(again)), false);

        var parts = package.PresentationPart!.SlideParts.SelectMany(static s => s.ChartParts).ToList();
        parts.Count.ShouldBe(3 * charts);
        parts.Select(static c => c.Uri).ShouldBeUnique();
        parts.Select(static c => c.EmbeddedPackagePart!.Uri).ShouldBeUnique();
    }

    [Fact]
    public async Task SmartArtClonedAgainAfterReload_GetsItsOwnParts()
    {
        await using var doc = await LoadAsync(await SampleAsync(PptxTestConstants.ShapesDeck));
        _ = doc.Slides.AddClone(doc.Slides[0]);

        await using var again = await LoadAsync(await SaveAsync(doc));
        _ = again.Slides.AddClone(again.Slides[0]);
        using var package = Sdk.Open(new MemoryStream(await SaveAsync(again)), false);

        var parts = package.PresentationPart!.SlideParts.SelectMany(static s => s.DiagramDataParts).ToList();
        parts.Count.ShouldBe(3);
        parts.Select(static d => d.Uri).ShouldBeUnique();
    }

    [Fact]
    public async Task SlideAddedAfterARemoval_DoesNotReplaceALoadedSlide()
    {
        await using var doc = await LoadAsync(await SampleAsync(PptxTestConstants.SlidesDeck));
        var count = doc.Slides.Count;
        doc.Slides.Remove(doc.Slides.Single(static s => s.PartUri == "/ppt/slides/slide1.xml"));
        _ = doc.Slides.AddBlank(doc.Masters[0].Layouts[0]);

        using var package = Sdk.Open(new MemoryStream(await SaveAsync(doc)), false);

        package.PresentationPart!.SlideParts.Select(static s => s.Uri).Distinct().Count().ShouldBe(count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RunOfOnlySpaces_KeepsItsText(bool openXmlEngine)
    {
        using var ms = new MemoryStream();
        await ms.WriteAsync(await SampleAsync(PptxTestConstants.SlidesDeck), TestContext.Current.CancellationToken);
        await using (var zip = new ZipArchive(ms, ZipArchiveMode.Update, true))
        {
            var entry = zip.GetEntry(PptxTestConstants.Slide1Part)!;
            XDocument xml;
            await using (var stream = await entry.OpenAsync(TestContext.Current.CancellationToken))
                xml = XDocument.Load(stream);
            xml.Descendants(P + "spTree").Single().Add(
                XElement.Parse(
                    $"""
                     <p:sp xmlns:p="{P}" xmlns:a="{A}">
                       <p:nvSpPr><p:cNvPr id="77" name="Spaces"/><p:cNvSpPr/><p:nvPr/></p:nvSpPr><p:spPr/>
                       <p:txBody><a:bodyPr/><a:p><a:r><a:t>STYLED</a:t></a:r><a:r><a:rPr spc="500"/><a:t> </a:t></a:r><a:r><a:t>text</a:t></a:r></a:p></p:txBody>
                     </p:sp>
                     """,
                    LoadOptions.PreserveWhitespace
                )
            );
            entry.Delete();
            await using var target = await zip.CreateEntry(PptxTestConstants.Slide1Part).OpenAsync(TestContext.Current.CancellationToken);
            xml.Save(target);
        }

        await using var doc = await LoadAsync(ms.ToArray(), openXmlEngine);
        Text(doc).ShouldBe("STYLED text");
        await using var again = await LoadAsync(await SaveAsync(doc, openXmlEngine), openXmlEngine);
        Text(again).ShouldBe("STYLED text");

        static string Text(PresentationDocument doc) =>
            string.Concat(doc.Slides[0].Shapes.OfType<AutoShape>().Single(static s => s.Name == "Spaces").TextFrame.Paragraphs[0].Runs.Select(static r => r.Text));
    }
}
