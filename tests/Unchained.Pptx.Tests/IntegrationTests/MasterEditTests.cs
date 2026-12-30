using System.IO.Compression;
using System.Xml.Linq;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;
using Shouldly;
using System.Net.Mime;
using Unchained.Ooxml;
using Unchained.Ooxml.Drawing;
using Unchained.Ooxml.Text;
using Unchained.Pptx.Engine;
using Unchained.Pptx.Models;
using Unchained.Pptx.Models.Shapes;
using Unchained.Pptx.Models.Themes;
using Unchained.Pptx.Shapes;
using Unchained.Pptx.Tests.Shared;
using Xunit;
using PresentationDocument = Unchained.Pptx.Engine.PresentationDocument;
using SaveOptions = Unchained.Pptx.Models.SaveOptions;
using Sdk = DocumentFormat.OpenXml.Packaging.PresentationDocument;

namespace Unchained.Pptx.Tests.IntegrationTests;

/// <summary>
///     Edits to a loaded master, layout or theme are saved, and everything that was not edited stays as it was loaded.
///     Loading through the SDK engine keeps as much for the default writer as the default parser does.
/// </summary>
public sealed class MasterEditTests : PptxTestBase
{
    private const string ThemePart = "ppt/theme/theme1.xml";

    private const string MasterPath = "ppt/slideMasters/slideMaster1.xml";
    private const string LayoutPath = "ppt/slideLayouts/slideLayout1.xml";

    private static readonly XNamespace P = PptxTestConstants.PresentationMlNamespace;
    private static readonly XNamespace A = PptxTestConstants.DrawingMlNamespace;
    private static readonly XNamespace R = PptxTestConstants.RelationshipsNamespace;
    private static readonly XNamespace Rels = "http://schemas.openxmlformats.org/package/2006/relationships";

    private static readonly byte[] Png = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg=="
    );

    private static readonly byte[] Logo = [.. Png, 1];
    private static readonly byte[] NewPicture = [.. Png, 2];
    private static readonly Emu Inch = Emu.FromInches(1);

    // Content the model does not know, so it only survives where the loaded XML is kept.
    private static readonly string Decoration =
        $"""
         <x xmlns:p="{P}" xmlns:a="{A}" xmlns:r="{R}" xmlns:mc="http://schemas.openxmlformats.org/markup-compatibility/2006">
           <p:pic>
             <p:nvPicPr><p:cNvPr id="900" name="Logo"><a:hlinkClick r:id="rId91"/></p:cNvPr><p:cNvPicPr/><p:nvPr userDrawn="1"/></p:nvPicPr>
             <p:blipFill><a:blip r:embed="rId90"/><a:srcRect l="1000"/><a:stretch><a:fillRect/></a:stretch></p:blipFill>
             <p:spPr><a:xfrm><a:off x="0" y="0"/><a:ext cx="900" cy="900"/></a:xfrm><a:prstGeom prst="rect"><a:avLst/></a:prstGeom></p:spPr>
           </p:pic>
           <mc:AlternateContent><mc:Choice xmlns:p14="http://schemas.microsoft.com/office/powerpoint/2010/main" Requires="p14"/><mc:Fallback/></mc:AlternateContent>
           <p:cxnSp>
             <p:nvCxnSpPr><p:cNvPr id="901" name="Line"/><p:cNvCxnSpPr/><p:nvPr userDrawn="1"/></p:nvCxnSpPr>
             <p:spPr><a:xfrm><a:off x="0" y="0"/><a:ext cx="900" cy="0"/></a:xfrm><a:prstGeom prst="line"><a:avLst/></a:prstGeom><a:ln w="12700" algn="in"/></p:spPr>
           </p:cxnSp>
           <p:sp>
             <p:nvSpPr><p:cNvPr id="902" name="Box"/><p:cNvSpPr/><p:nvPr userDrawn="1"/></p:nvSpPr>
             <p:spPr><a:xfrm><a:off x="0" y="0"/><a:ext cx="900" cy="900"/></a:xfrm><a:prstGeom prst="rect"><a:avLst/></a:prstGeom>
               <a:blipFill><a:blip r:embed="rId90"/><a:stretch/></a:blipFill></p:spPr>
             <p:txBody><a:bodyPr/><a:lstStyle/><a:p><a:r><a:rPr lang="en-US"><a:hlinkClick r:id="rId91"/></a:rPr><a:t>old text</a:t></a:r></a:p></p:txBody>
           </p:sp>
         </x>
         """;

    // ── Helpers ───────────────────────────────────────────────────────────────

    private static async Task<byte[]> SampleAsync(string name) =>
        await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "TestFiles", "python-pptx", name), TestContext.Current.CancellationToken);

    // The sample with a picture, a line, alternate content and a linked text box on its master and layout.
    private static async Task<byte[]> DecoratedDeckAsync()
    {
        using var ms = new MemoryStream();
        await ms.WriteAsync(await SampleAsync(PptxTestConstants.SlidesDeck), TestContext.Current.CancellationToken);
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Update, true))
        {
            await using (var image = await zip.CreateEntry("ppt/media/logo.png").OpenAsync(TestContext.Current.CancellationToken))
                await image.WriteAsync(Logo, TestContext.Current.CancellationToken);
            Change(
                zip,
                PptxTestConstants.ContentTypesPart,
                static root =>
                {
                    if (root.Elements().All(static e => (string?)e.Attribute("Extension") != "png"))
                        root.AddFirst(new XElement(root.Name.Namespace + "Default", new XAttribute("Extension", "png"), new XAttribute("ContentType", MediaTypeNames.Image.Png)));
                }
            );
            foreach (var path in (string[])[MasterPath, LayoutPath])
            {
                Change(zip, path, static root => root.Descendants(P + "spTree").Single().Add(XElement.Parse(Decoration).Elements()));
                Change(
                    zip,
                    path.Insert(path.LastIndexOf('/'), "/_rels") + ".rels",
                    static root => root.Add(
                        Relationship("rId90", "image", "../media/logo.png"),
                        Relationship("rId91", "hyperlink", "https://example.com/loaded", new XAttribute("TargetMode", "External"))
                    )
                );
            }
        }

        return ms.ToArray();

        static XElement Relationship(string id, string type, string target, XAttribute? mode = null) =>
            new(Rels + "Relationship", mode, new XAttribute("Id", id), new XAttribute("Type", $"{R}/{type}"), new XAttribute("Target", target));
    }

    private static void Change(ZipArchive zip, string path, Action<XElement> change)
    {
        var entry = zip.GetEntry(path)!;
        XDocument xml;
        using (var stream = entry.Open())
            xml = XDocument.Load(stream);
        change(xml.Root!);
        entry.Delete();
        using var target = zip.CreateEntry(path).Open();
        xml.Save(target);
    }

    private async Task<PresentationDocument> LoadAsync(byte[] bytes, bool openXmlEngine = false) =>
        await Processor.LoadAsync(bytes, new OpenOptions { UseOpenXmlEngine = openXmlEngine }, TestContext.Current.CancellationToken);

    private async Task<byte[]> SaveAsync(PresentationDocument doc, bool openXmlEngine = false)
    {
        using var ms = new MemoryStream();
        await Processor.SaveAsync(doc, ms, new SaveOptions { UseOpenXmlEngine = openXmlEngine }, TestContext.Current.CancellationToken);
        using var package = Sdk.Open(new MemoryStream(ms.ToArray()), false);
        new OpenXmlValidator(FileFormatVersions.Office2016).Validate(package, TestContext.Current.CancellationToken)
            .Select(static e => $"{e.Part?.Uri}{e.Path?.XPath}: {e.Description}")
            .ShouldBeEmpty();
        return ms.ToArray();
    }

    private static XElement Xml(OpenXmlPart part)
    {
        using var stream = part.GetStream();
        return XDocument.Load(stream).Root!;
    }

    private static XElement Xml(byte[] deck, string path)
    {
        using var zip = new ZipArchive(new MemoryStream(deck));
        using var stream = zip.GetEntry(path)!.Open();
        return XDocument.Load(stream).Root!;
    }

    private static XElement Named(XElement root, string name) =>
        root.Descendants(P + "cNvPr").Single(e => (string?)e.Attribute("name") == name).Parent!.Parent!;

    private static byte[] Picture(OpenXmlPart part, XElement shape)
    {
        using var stream = part.GetPartById((string)shape.Descendants(A + "blip").Single().Attribute(R + "embed")!).GetStream();
        using var data = new MemoryStream();
        stream.CopyTo(data);
        return data.ToArray();
    }

    private static Uri Link(OpenXmlPart part, XElement shape) =>
        part.HyperlinkRelationships.Single(r => r.Id == (string)shape.Descendants(A + "hlinkClick").First().Attribute(R + "id")!).Uri;

    private static (OpenXmlPart Part, XElement Xml) Part(Sdk package, bool layout, int master = 0)
    {
        var id = package.PresentationPart!.Presentation!.SlideMasterIdList!
            .Elements<DocumentFormat.OpenXml.Presentation.SlideMasterId>().ElementAt(master).RelationshipId!.Value!;
        var masterPart = (SlideMasterPart)package.PresentationPart.GetPartById(id);
        OpenXmlPart part = layout ? masterPart.SlideLayoutParts.First() : masterPart;
        return (part, Xml(part));
    }

    // Moves every loaded shape, changes the text and background, and adds a picture and a linked text box.
    private static void Edit(PresentationDocument doc, bool layout)
    {
        var master = doc.Masters[0];
        var shapes = layout ? master.Layouts[0].Shapes : master.Shapes;
        foreach (var name in (string[])["Logo", "Line", "Box"])
            shapes.Single(s => s.Name == name).X = Inch;
        shapes.OfType<AutoShape>().Single(static s => s.Name == "Box").TextFrame.Paragraphs[0].Runs[0].Text = "new text";

        _ = (layout ? master.Layouts[0].Background : master.Background).Fill.SetSolid(ColorSpec.FromRgb(0x12, 0x34, 0x56));
        shapes.AddPicture(doc.Media.AddImage(NewPicture, MediaTypeNames.Image.Png), Inch, Inch, Inch, Inch).Name = "Added";
        var linked = shapes.AddTextBox(Inch, Inch, Inch, Inch, "link");
        linked.Name = "AddedLink";
        linked.ClickAction = new HyperlinkAction { Url = "https://example.com/added" };
        if (layout)
            master.Layouts[0].Name = "Renamed";
        else
            master.Name = "Renamed";
    }

    private static void ShouldBeEdited(byte[] deck, bool layout, int master = 0)
    {
        using var package = Sdk.Open(new MemoryStream(deck), false);
        var (part, xml) = Part(package, layout, master);

        foreach (var name in (string[])["Logo", "Line", "Box"])
            ((long)Named(xml, name).Descendants(A + "off").Single().Attribute("x")!).ShouldBe(Inch.Value, name);

        // What the model does not know is still there, and the ids still point to the same things.
        var logo = Named(xml, "Logo");
        Picture(part, logo).ShouldBe(Logo);
        _ = logo.Descendants(A + "srcRect").ShouldHaveSingleItem();
        Link(part, logo).ShouldBe(new Uri("https://example.com/loaded"));
        ((string?)Named(xml, "Line").Descendants(A + "ln").Single().Attribute("algn")).ShouldBe("in");
        var box = Named(xml, "Box");
        Picture(part, box).ShouldBe(Logo);
        Link(part, box).ShouldBe(new Uri("https://example.com/loaded"));
        box.Descendants(A + "t").Single().Value.ShouldBe("new text");

        Picture(part, Named(xml, "Added")).ShouldBe(NewPicture);
        Link(part, Named(xml, "AddedLink")).ShouldBe(new Uri("https://example.com/added"));

        var data = xml.Element(P + "cSld")!;
        ((string?)data.Attribute("name")).ShouldBe("Renamed");
        ((string?)data.Element(P + "bg")!.Descendants(A + "srgbClr").Single().Attribute("val")).ShouldBe("123456");

        // Alternate content keeps its place after the picture.
        logo.ElementsAfterSelf().First().Name.LocalName.ShouldBe("AlternateContent");
    }

    // ── Masters and layouts ───────────────────────────────────────────────────

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task EditedMasterOrLayout_IsSaved(bool layout, bool openXmlEngine)
    {
        var deck = await DecoratedDeckAsync();
        await using var doc = await LoadAsync(deck, openXmlEngine);
        Edit(doc, layout);

        ShouldBeEdited(await SaveAsync(doc), layout);
        var bytes = await SaveAsync(doc);
        ShouldBeEdited(bytes, layout);
        await using var again = await LoadAsync(bytes, openXmlEngine);
        ShouldBeEdited(await SaveAsync(again), layout);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EditedMasterOrLayout_IsSavedByTheSdkEngine(bool layout)
    {
        await using var doc = await LoadAsync(await DecoratedDeckAsync(), true);
        Edit(doc, layout);

        ShouldBeEdited(await SaveAsync(doc, true), layout);
        var bytes = await SaveAsync(doc, true);
        ShouldBeEdited(bytes, layout);
        ShouldBeEdited(await SaveAsync(doc), layout);

        using var zip = new ZipArchive(new MemoryStream(bytes));
        zip.Entries.Count(static e => e.FullName.StartsWith("ppt/theme/", StringComparison.Ordinal)).ShouldBe(1);
        zip.Entries.Count(e => Read(e).AsSpan().SequenceEqual(Logo)).ShouldBe(1);
    }

    [Fact]
    public async Task SdkSave_WithoutMasterEdits_LeavesMastersLayoutsAndThemeUntouched()
    {
        var deck = await DecoratedDeckAsync();
        await using var doc = await LoadAsync(deck, true);
        _ = doc.Slides[0].Shapes.AddTextBox(Inch, Inch, Inch, Inch, "edited");

        using var before = new ZipArchive(new MemoryStream(deck));
        using var after = new ZipArchive(new MemoryStream(await SaveAsync(doc, true)));

        foreach (var entry in before.Entries.Where(static e => e.FullName.Contains("/slideMasters/slide") || e.FullName.Contains("/slideLayouts/slide") || e.FullName.Contains("/theme")))
            Read(after.GetEntry(entry.FullName)!).ShouldBe(Read(entry), entry.FullName);
    }

    [Fact]
    public async Task SdkSave_WritesNewLayoutsChartsAndMasters()
    {
        await using var other = await LoadAsync(await DecoratedDeckAsync());
        await using var doc = await LoadAsync(await SampleAsync(PptxTestConstants.ChartsDeck), true);
        var layout = doc.Masters[0].Layouts.AddLayout("Added layout");
        _ = layout.Shapes.AddChart(Unchained.Ooxml.Charts.ChartType.ColumnClustered, Inch, Inch, Inch, Inch);
        _ = doc.Slides.AddBlank(layout);
        _ = doc.Slides.AddClone(other.Slides[0]);
        var slides = doc.Slides.Count;

        _ = await SaveAsync(doc, true);
        var bytes = await SaveAsync(doc, true);

        ShouldBeDecorated(bytes);
        await using var again = await LoadAsync(bytes);
        again.Slides.Count.ShouldBe(slides);
        again.Masters.Count.ShouldBe(2);
        again.Slides[^2].Layout.Name.ShouldBe("Added layout");
        again.Slides[^1].Layout.Name.ShouldBe(other.Slides[0].Layout.Name);
        again.Slides[^1].Master.ShouldBeSameAs(again.Masters[1]);

        static void ShouldBeDecorated(byte[] deck)
        {
            using var package = Sdk.Open(new MemoryStream(deck), false);
            var (master, masterXml) = Part(package, false, 1);
            Picture(master, Named(masterXml, "Logo")).ShouldBe(Logo);
            var added = ((SlideMasterPart)Part(package, false).Part).SlideLayoutParts.Single(static l => l.ChartParts.Any());
            ((string?)Xml(added).Element(P + "cSld")!.Attribute("name")).ShouldBe("Added layout");
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Layouts_KeepTheOrderOfTheMaster(bool openXmlEngine)
    {
        using var ms = new MemoryStream();
        await ms.WriteAsync(await SampleAsync(PptxTestConstants.SlideLayoutsDeck), TestContext.Current.CancellationToken);
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Update, true))
            Change(zip, "ppt/slideMasters/_rels/slideMaster1.xml.rels", static root => root.ReplaceNodes(root.Elements().Reverse().ToList()));
        await using var expected = await LoadAsync(await SampleAsync(PptxTestConstants.SlideLayoutsDeck));
        await using var doc = await LoadAsync(ms.ToArray(), openXmlEngine);

        doc.Masters[0].Layouts.Select(static l => l.Name).ShouldBe(expected.Masters[0].Layouts.Select(static l => l.Name));
    }

    // ── Pictures of masters and layouts ───────────────────────────────────────

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PictureOfMasterAndLayout_IsReadable_AndStoredOnce(bool openXmlEngine)
    {
        await using var doc = await LoadAsync(await DecoratedDeckAsync(), openXmlEngine);
        var master = doc.Masters[0];
        foreach (var shapes in (ShapeCollection[])[master.Shapes, master.Layouts[0].Shapes])
        {
            shapes.OfType<PictureShape>().Single(static s => s.Name == "Logo").Image!.Data.ToArray().ShouldBe(Logo);
            shapes.Single(static s => s.Name == "Box").Fill.Picture!.Image!.Data.ToArray().ShouldBe(Logo);
        }

        _ = doc.Media.RemoveUnused(doc.Slides);
        doc.Media.Images.Count(static i => i.Data.Span.SequenceEqual(Logo)).ShouldBe(1);
        var bytes = await SaveAsync(doc);

        Copies(bytes, Logo).ShouldBe(1);
        using var package = Sdk.Open(new MemoryStream(bytes), false);
        foreach (var layout in (bool[])[false, true])
        {
            var (part, xml) = Part(package, layout);
            Picture(part, Named(xml, "Logo")).ShouldBe(Logo);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReplacedPictureOfAMaster_IsSaved_AndTheOldOneIsNot(bool openXmlEngine)
    {
        await using var doc = await LoadAsync(await DecoratedDeckAsync(), openXmlEngine);
        var image = doc.Media.AddImage(NewPicture, MediaTypeNames.Image.Png);
        foreach (var shapes in (ShapeCollection[])[doc.Masters[0].Shapes, doc.Masters[0].Layouts[0].Shapes])
        {
            shapes.OfType<PictureShape>().Single(static s => s.Name == "Logo").Image = image;
            shapes.Single(static s => s.Name == "Box").Fill.Picture!.Image = image;
        }

        _ = doc.Media.RemoveUnused(doc.Slides);

        var bytes = await SaveAsync(doc, openXmlEngine);

        Copies(bytes, Logo).ShouldBe(0);
        Copies(bytes, NewPicture).ShouldBe(1);
        using var package = Sdk.Open(new MemoryStream(bytes), false);
        var (part, xml) = Part(package, false);
        Picture(part, Named(xml, "Logo")).ShouldBe(NewPicture);
        Picture(part, Named(xml, "Box")).ShouldBe(NewPicture);
        _ = Named(xml, "Logo").Descendants(A + "srcRect").ShouldHaveSingleItem();
    }

    private static int Copies(byte[] deck, byte[] picture)
    {
        using var zip = new ZipArchive(new MemoryStream(deck));
        return zip.Entries.Count(e => Read(e).AsSpan().SequenceEqual(picture));
    }

    private static byte[] Read(ZipArchiveEntry entry)
    {
        using var stream = entry.Open();
        using var data = new MemoryStream();
        stream.CopyTo(data);
        return data.ToArray();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EditOfOneShape_LeavesTheRestAsLoaded(bool openXmlEngine)
    {
        var deck = await DecoratedDeckAsync();
        await using var doc = await LoadAsync(deck, openXmlEngine);
        doc.Masters[0].Shapes.Single(static s => s.Name == "Box").X = Inch;

        var bytes = await SaveAsync(doc);

        foreach (var path in (string[])[MasterPath, LayoutPath])
        {
            var before = Xml(deck, path);
            var after = Xml(bytes, path);
            foreach (var root in (XElement[])[before, after])
            {
                root.Element(P + "sldLayoutIdLst")?.Remove();
                if (path == MasterPath)
                    Named(root, "Box").Remove();
            }

            after.ToString().ShouldBe(before.ToString());
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EditsOfMasterAndLayout_AreClonedIntoAnotherDeck(bool saveFirst)
    {
        await using var source = await LoadAsync(await DecoratedDeckAsync());
        Edit(source, false);
        Edit(source, true);
        if (saveFirst)
            _ = await SaveAsync(source); // gives the new pictures ids that mean nothing in the other deck

        await using var target = await LoadAsync(await SampleAsync(PptxTestConstants.ShapesDeck));
        _ = target.Slides.AddClone(source.Slides[0]);
        await using var again = await LoadAsync(await SaveAsync(target));
        var bytes = await SaveAsync(again);

        ShouldBeEdited(bytes, false, 1);
        ShouldBeEdited(bytes, true, 1);
    }

    [Fact]
    public async Task RemovedShapeAndNewLayoutType_AreSaved()
    {
        await using var doc = await LoadAsync(await DecoratedDeckAsync());
        var layout = doc.Masters[0].Layouts[0];
        layout.Shapes.Remove(layout.Shapes.Single(static s => s.Name == "Logo"));
        layout.LayoutType = LayoutType.SectionHeader;

        using var package = Sdk.Open(new MemoryStream(await SaveAsync(doc)), false);
        var (_, xml) = Part(package, true);

        xml.Descendants(P + "cNvPr").ShouldNotContain(static e => (string?)e.Attribute("name") == "Logo");
        xml.Descendants(P + "cNvPr").ShouldContain(static e => (string?)e.Attribute("name") == "Box");
        xml.Descendants().ShouldContain(static e => e.Name.LocalName == "AlternateContent");
        ((string?)xml.Attribute("type")).ShouldBe("secHead");
    }

    [Fact]
    public async Task ChartAddedToALoadedLayout_IsSavedWithItsPart()
    {
        await using var doc = await LoadAsync(await SampleAsync(PptxTestConstants.ChartsDeck));
        _ = doc.Masters[0].Layouts[0].Shapes.AddChart(Unchained.Ooxml.Charts.ChartType.ColumnClustered, Inch, Inch, Inch, Inch);
        _ = await SaveAsync(doc);

        using var package = Sdk.Open(new MemoryStream(await SaveAsync(doc)), false);

        var (part, xml) = Part(package, true);
        var id = (string)xml.Descendants().Single(static e => e.Name.LocalName == "chart").Attribute(R + "id")!;
        _ = part.GetPartById(id).ShouldBeOfType<ChartPart>();
        package.PresentationPart!.SlideParts.SelectMany(static s => s.ChartParts).ShouldNotContain(c => c.Uri == part.GetPartById(id).Uri);
    }

    // ── Lines and frames on slides ────────────────────────────────────────────

    [Fact]
    public async Task MovedChartOnASlide_IsSaved()
    {
        await using var doc = await LoadAsync(await SampleAsync(PptxTestConstants.ChartsDeck));
        var chart = doc.Slides[0].Shapes.OfType<ChartShape>().First();
        chart.X = Inch;
        chart.Name = "Moved";

        await using var again = await LoadAsync(await SaveAsync(doc));

        var saved = again.Slides[0].Shapes.OfType<ChartShape>().First();
        saved.X.ShouldBe(Inch);
        saved.Name.ShouldBe("Moved");
        saved.Chart.Data.Series.Count.ShouldBe(chart.Chart.Data.Series.Count);
    }

    // ── Theme fonts ───────────────────────────────────────────────────────────

    private static async Task<byte[]> DeckWithFontDetailsAsync()
    {
        using var ms = new MemoryStream();
        await ms.WriteAsync(await SampleAsync(PptxTestConstants.SlidesDeck), TestContext.Current.CancellationToken);
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Update, true))
        {
            Change(
                zip,
                ThemePart,
                static root => root.Descendants(A + "fontScheme").Single().ReplaceWith(
                    XElement.Parse(
                        $"""
                         <a:fontScheme xmlns:a="{A}" name="Details">
                           <a:majorFont><a:latin typeface="Tw Cen MT" panose="020B0602020104020603" pitchFamily="34" charset="0"/><a:ea typeface=""/><a:cs typeface=""/><a:font script="Jpan" typeface="Old"/></a:majorFont>
                           <a:minorFont><a:latin typeface="Rockwell" panose="02060603020205020403"/><a:ea typeface=""/><a:cs typeface=""/></a:minorFont>
                         </a:fontScheme>
                         """
                    )
                )
            );
        }

        return ms.ToArray();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ThemeFonts_StayAsLoaded_ExceptTheChangedOnes(bool openXmlEngine)
    {
        var deck = await DeckWithFontDetailsAsync();
        await using var doc = await LoadAsync(deck, openXmlEngine);
        Fonts(await SaveAsync(doc)).ToString().ShouldBe(Fonts(deck).ToString());

        doc.Masters[0].Theme.Fonts.MinorFont.LatinFont = "Georgia";
        doc.Masters[0].Theme.Fonts.MajorFont.ScriptFonts["Jpan"] = "New";
        var saved = Fonts(await SaveAsync(doc));

        var major = saved.Element(A + "majorFont")!;
        ((string?)major.Element(A + "latin")!.Attribute("panose")).ShouldBe("020B0602020104020603");
        ((string?)major.Element(A + "font")!.Attribute("typeface")).ShouldBe("New");
        var minor = saved.Element(A + "minorFont")!.Element(A + "latin")!;
        ((string?)minor.Attribute("typeface")).ShouldBe("Georgia");
        minor.Attribute("panose").ShouldBeNull(); // it described the old font

        static XElement Fonts(byte[] bytes) => Xml(bytes, ThemePart).Descendants(A + "fontScheme").Single();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Theme_StaysAsLoaded_ExceptTheChangedColor(bool openXmlEngine)
    {
        using var ms = new MemoryStream();
        await ms.WriteAsync(await SampleAsync(PptxTestConstants.SlidesDeck), TestContext.Current.CancellationToken);
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Update, true))
        {
            Change(
                zip,
                ThemePart,
                static root =>
                {
                    root.Descendants(A + "clrScheme").Single().SetAttributeValue("name", "Company");
                    root.Elements().Where(static e => e.Name != A + "themeElements").Remove();
                    root.Add(
                        XElement.Parse(
                            $"""
                             <x xmlns:a="{A}">
                               <a:objectDefaults><a:spDef><a:spPr><a:noFill/></a:spPr><a:bodyPr/><a:lstStyle/></a:spDef></a:objectDefaults>
                               <a:extraClrSchemeLst><a:extraClrScheme>{root.Descendants(A + "clrScheme").Single()}<a:clrMap bg1="lt1" tx1="dk1" bg2="lt2" tx2="dk2" accent1="accent1" accent2="accent2" accent3="accent3" accent4="accent4" accent5="accent5" accent6="accent6" hlink="hlink" folHlink="folHlink"/></a:extraClrScheme></a:extraClrSchemeLst>
                               <a:custClrLst><a:custClr name="Brand"><a:srgbClr val="ABCDEF"/></a:custClr></a:custClrLst>
                               <a:extLst><a:ext uri="urn:test"><t:kept xmlns:t="urn:test"/></a:ext></a:extLst>
                             </x>
                             """
                        ).Elements()
                    );
                }
            );
        }

        await using var doc = await LoadAsync(ms.ToArray(), openXmlEngine);
        var expected = Theme(ms.ToArray());
        Theme(await SaveAsync(doc)).ToString().ShouldBe(expected.ToString());

        doc.Masters[0].Theme.Colors.Accent1 = ColorSpec.FromRgb(0x12, 0x34, 0x56);
        doc.Masters[0].Theme.Name = "Renamed";

        expected.SetAttributeValue("name", "Renamed");
        expected.Element(A + "themeElements")!.Element(A + "clrScheme")!.Element(A + "accent1")!
            .ReplaceNodes(new XElement(A + "srgbClr", new XAttribute("val", "123456")));
        Theme(await SaveAsync(doc)).ToString().ShouldBe(expected.ToString());
        if (openXmlEngine)
            Theme(await SaveAsync(doc, true)).ToString().ShouldBe(expected.ToString());

        static XElement Theme(byte[] bytes) => Xml(bytes, ThemePart);
    }

    // ── SDK engine ────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(PptxTestConstants.ShapesDeck)]
    [InlineData(PptxTestConstants.PictureDeck)]
    [InlineData("sld-background.pptx")]
    [InlineData(PptxTestConstants.TableCellsDeck)]
    [InlineData(PptxTestConstants.ChartsDeck)]
    [InlineData(PptxTestConstants.FillDeck)]
    [InlineData("txt-font-props.pptx")]
    [InlineData(PptxTestConstants.NotesDeck)]
    public async Task DefaultSave_AfterSdkLoad_GivesTheSameSlidesAsAfterDefaultLoad(string name)
    {
        var deck = await SampleAsync(name);
        await using var byParser = await LoadAsync(deck);
        await using var bySdk = await LoadAsync(deck, true);

        Slides(await SaveAsync(bySdk)).ShouldBe(Slides(await SaveAsync(byParser)));

        static List<string> Slides(byte[] bytes)
        {
            using var package = Sdk.Open(new MemoryStream(bytes), false);
            return [.. package.PresentationPart!.SlideParts.OrderBy(static s => s.Uri.ToString()).Select(static s => Xml(s).ToString())];
        }
    }

    [Fact]
    public async Task IsoStrictFile_LoadsThroughTheSdk()
    {
        using var ms = new MemoryStream();
        await ms.WriteAsync(await SampleAsync(PptxTestConstants.ShapesDeck), TestContext.Current.CancellationToken);
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Update, true))
        {
            foreach (var path in zip.Entries.Select(static e => e.FullName).Where(static n => n.EndsWith(".xml", StringComparison.Ordinal) || n.EndsWith(".rels", StringComparison.Ordinal)).ToList())
            {
                string text;
                using (var reader = new StreamReader(zip.GetEntry(path)!.Open()))
                    text = await reader.ReadToEndAsync(TestContext.Current.CancellationToken);
                zip.GetEntry(path)!.Delete();
                await using var writer = new StreamWriter(zip.CreateEntry(path).Open());
                await writer.WriteAsync(
                    text.Replace("http://schemas.openxmlformats.org/officeDocument/2006/", "http://purl.oclc.org/ooxml/officeDocument/")
                        .Replace("http://schemas.openxmlformats.org/presentationml/2006/", "http://purl.oclc.org/ooxml/presentationml/")
                        .Replace("http://schemas.openxmlformats.org/drawingml/2006/", "http://purl.oclc.org/ooxml/drawingml/")
                );
            }
        }

        await using var doc = await LoadAsync(ms.ToArray(), true);

        doc.Slides.SelectMany(static s => s.Shapes).OfType<PictureShape>().First().Image.ShouldNotBeNull();
        doc.Masters[0].Shapes.ShouldNotBeEmpty();
    }

    [Fact]
    public async Task SdkSave_OfAPlaceholderWithoutPosition_LeavesItInherited()
    {
        await using var doc = await LoadAsync(await SampleAsync(PptxTestConstants.ShapesDeck), true);
        var before = Transforms(await SampleAsync(PptxTestConstants.ShapesDeck));

        Transforms(await SaveAsync(doc, true)).ShouldBe(before);

        static int Transforms(byte[] bytes)
        {
            using var package = Sdk.Open(new MemoryStream(bytes), false);
            return package.PresentationPart!.SlideParts.Sum(static s => Xml(s).Descendants(P + "sp").Elements(P + "spPr").Elements(A + "xfrm").Count());
        }
    }

    [Fact]
    public async Task SdkSave_LeavesUneditedTransitionAndBackgroundAsLoaded()
    {
        using var ms = new MemoryStream();
        await ms.WriteAsync(await SampleAsync(PptxTestConstants.PictureDeck), TestContext.Current.CancellationToken);
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Update, true))
        {
            Change(
                zip,
                PptxTestConstants.Slide1Part,
                static root =>
                {
                    var id = (string)root.Descendants(A + "blip").First().Attribute(R + "embed")!;
                    root.Element(P + "cSld")!.AddFirst(
                        XElement.Parse($"""<p:bg xmlns:p="{P}" xmlns:a="{A}" xmlns:r="{R}"><p:bgPr><a:blipFill><a:blip r:embed="{id}"/><a:srcRect l="5000"/><a:stretch/></a:blipFill><a:effectLst/></p:bgPr></p:bg>""")
                    );
                    (root.Element(P + "clrMapOvr") ?? root.Element(P + "cSld"))!.AddAfterSelf(
                        XElement.Parse($"""<p:transition xmlns:p="{P}" xmlns:a="{A}" spd="slow"><p:fade thruBlk="1"/><p:extLst><p:ext uri="unknown"><x:kept xmlns:x="urn:test"/></p:ext></p:extLst></p:transition>""")
                    );
                }
            );
        }

        await using var doc = await LoadAsync(ms.ToArray(), true);
        var before = Parts(ms.ToArray());
        Parts(await SaveAsync(doc, true)).ShouldBe(before);

        static (string, string) Parts(byte[] bytes)
        {
            var slide = Xml(bytes, PptxTestConstants.Slide1Part);
            return (slide.Descendants(P + "bg").Single().ToString(), slide.Element(P + "transition")!.ToString());
        }
    }

    [Fact]
    public async Task SdkSave_OfAClonedPicture_ShowsTheSamePicture()
    {
        await using var doc = await LoadAsync(await SampleAsync(PptxTestConstants.PictureDeck), true);
        var source = doc.Slides[0].Shapes.OfType<PictureShape>().First().Image!.Data.ToArray();
        _ = doc.Slides.AddClone(doc.Slides[0]);

        await using var again = await LoadAsync(await SaveAsync(doc, true), true);

        again.Slides[^1].Shapes.OfType<PictureShape>().First().Image!.Data.ToArray().ShouldBe(source);
    }
}
