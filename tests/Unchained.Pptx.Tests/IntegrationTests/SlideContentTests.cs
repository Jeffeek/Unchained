using System.IO.Compression;
using System.Xml.Linq;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;
using Shouldly;
using System.Net.Mime;
using Unchained.Ooxml;
using Unchained.Ooxml.Charts;
using Unchained.Ooxml.Drawing;
using Unchained.Ooxml.Text;
using Unchained.Pptx.Models;
using Unchained.Pptx.Models.Shapes;
using Unchained.Pptx.Shapes;
using Unchained.Pptx.Tests.Shared;
using Xunit;
using PresentationDocument = Unchained.Pptx.Engine.PresentationDocument;
using SaveOptions = Unchained.Pptx.Models.SaveOptions;
using Sdk = DocumentFormat.OpenXml.Packaging.PresentationDocument;

namespace Unchained.Pptx.Tests.IntegrationTests;

/// <summary>
///     Slide content that the model does not know (alternate content, OLE objects) survives a save and a clone, and
///     links and connectors are saved as they were loaded or edited, by the default writer and the SDK engine.
/// </summary>
public sealed partial class SlideContentTests : PptxTestBase
{
    private static readonly XNamespace P = PptxTestConstants.PresentationMlNamespace;
    private static readonly XNamespace A = PptxTestConstants.DrawingMlNamespace;
    private static readonly XNamespace R = PptxTestConstants.RelationshipsNamespace;
    private static readonly XNamespace Rels = "http://schemas.openxmlformats.org/package/2006/relationships";
    private static readonly XNamespace Types = "http://schemas.openxmlformats.org/package/2006/content-types";

    private static readonly byte[] Preview = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg=="
    );

    private static readonly byte[] Ole = [1, 2, 3, 4];
    private static readonly Emu Inch = Emu.FromInches(1);

    // The ids are the way PowerPoint writes them: rId1 is the VML drawing of the OLE object, not the layout.
    private static readonly string Content =
        $"""
         <x xmlns:p="{P}" xmlns:a="{A}" xmlns:r="{R}" xmlns:mc="http://schemas.openxmlformats.org/markup-compatibility/2006">
           {Box(100, "First")}
           {Equation(101)}
           {Box(102, "Second")}
           <p:graphicFrame>
             <p:nvGraphicFramePr><p:cNvPr id="103" name="Sheet"/><p:cNvGraphicFramePr/><p:nvPr/></p:nvGraphicFramePr>
             <p:xfrm><a:off x="0" y="0"/><a:ext cx="900" cy="900"/></p:xfrm>
             <a:graphic><a:graphicData uri="http://schemas.openxmlformats.org/presentationml/2006/ole">
               <mc:AlternateContent>
                 <mc:Choice xmlns:v="urn:schemas-microsoft-com:vml" Requires="v"><p:oleObj spid="_x0000_s1026" name="Sheet" r:id="rId3" imgW="900" imgH="900" progId="Excel.Sheet.12"><p:embed/></p:oleObj></mc:Choice>
                 <mc:Fallback><p:oleObj name="Sheet" r:id="rId3" imgW="900" imgH="900" progId="Excel.Sheet.12"><p:embed/>
                   <p:pic><p:nvPicPr><p:cNvPr id="0" name=""/><p:cNvPicPr/><p:nvPr/></p:nvPicPr><p:blipFill><a:blip r:embed="rId4"/><a:stretch><a:fillRect/></a:stretch></p:blipFill>
                     <p:spPr><a:xfrm><a:off x="0" y="0"/><a:ext cx="900" cy="900"/></a:xfrm><a:prstGeom prst="rect"><a:avLst/></a:prstGeom></p:spPr></p:pic></p:oleObj></mc:Fallback>
               </mc:AlternateContent>
             </a:graphicData></a:graphic>
           </p:graphicFrame>
           <p:grpSp>
             <p:nvGrpSpPr><p:cNvPr id="104" name="Group"/><p:cNvGrpSpPr/><p:nvPr/></p:nvGrpSpPr>
             <p:grpSpPr><a:xfrm><a:off x="0" y="0"/><a:ext cx="900" cy="900"/><a:chOff x="0" y="0"/><a:chExt cx="900" cy="900"/></a:xfrm></p:grpSpPr>
             {Equation(105)}
             {Box(106, "Inner")}
           </p:grpSp>
         </x>
         """;

    // ── Helpers ───────────────────────────────────────────────────────────────

    private static string Box(int id, string name) =>
        $"""<p:sp><p:nvSpPr><p:cNvPr id="{id}" name="{name}"/><p:cNvSpPr/><p:nvPr/></p:nvSpPr><p:spPr><a:xfrm><a:off x="0" y="0"/><a:ext cx="900" cy="900"/></a:xfrm><a:prstGeom prst="rect"><a:avLst/></a:prstGeom></p:spPr></p:sp>""";

    private static string Equation(int id) =>
        $"""
         <mc:AlternateContent><mc:Choice xmlns:a14="http://schemas.microsoft.com/office/drawing/2010/main" Requires="a14">{Box(id, "Equation")}</mc:Choice>
           <mc:Fallback><p:sp><p:nvSpPr><p:cNvPr id="{id}" name="Equation"/><p:cNvSpPr/><p:nvPr/></p:nvSpPr><p:spPr><a:xfrm><a:off x="0" y="0"/><a:ext cx="900" cy="900"/></a:xfrm><a:prstGeom prst="rect"><a:avLst/></a:prstGeom>
             <a:blipFill><a:blip r:embed="rId4"/><a:stretch/></a:blipFill></p:spPr></p:sp></mc:Fallback></mc:AlternateContent>
         """;

    private static async Task<byte[]> SampleAsync(string name = PptxTestConstants.SlidesDeck) =>
        await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "TestFiles", "python-pptx", name), TestContext.Current.CancellationToken);

    private static Task<byte[]> DeckAsync(string content, params (string Id, string Type, string Target, byte[]? Data)[] parts) =>
        DeckAsync("slides/slide1", content, parts);

    private static async Task<byte[]> DeckAsync(string owner, string content, (string Id, string Type, string Target, byte[]? Data)[] parts)
    {
        using var ms = new MemoryStream();
        await ms.WriteAsync(await SampleAsync(), TestContext.Current.CancellationToken);
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Update, true))
        {
            Change(zip, $"ppt/{owner}.xml", root => root.Descendants(P + "spTree").Single().Add(XElement.Parse(content).Elements()));
            Change(
                zip,
                $"ppt/{owner.Replace("/", "/_rels/")}.xml.rels",
                root =>
                {
                    // The layout of a slide, or the master of a layout.
                    root.Elements().Single().SetAttributeValue("Id", "rId2");
                    foreach (var (id, type, target, _) in parts)
                        root.Add(new XElement(Rels + "Relationship", new XAttribute("Id", id), new XAttribute("Type", type.Contains("://", StringComparison.Ordinal) ? type : $"{R}/{type}"), new XAttribute("Target", target)));
                }
            );
            Change(
                zip,
                PptxTestConstants.ContentTypesPart,
                static root =>
                {
                    foreach (var (extension, type) in new[] { ("png", MediaTypeNames.Image.Png), ("vml", "application/vnd.openxmlformats-officedocument.vmlDrawing"), ("bin", "application/vnd.openxmlformats-officedocument.oleObject"), ("wav", "audio/x-wav") })
                    {
                        if (root.Elements().All(e => (string?)e.Attribute("Extension") != extension))
                            root.AddFirst(new XElement(Types + "Default", new XAttribute("Extension", extension), new XAttribute("ContentType", type)));
                    }
                }
            );
            foreach (var (_, _, target, data) in parts.Where(static p => p.Data != null))
            {
                await using var stream = await zip.CreateEntry(target.Replace("../", "ppt/")).OpenAsync(TestContext.Current.CancellationToken);
                await stream.WriteAsync(data, TestContext.Current.CancellationToken);
            }
        }

        return ms.ToArray();
    }

    private static Task<byte[]> UnknownContentDeckAsync(string owner = "slides/slide1") => DeckAsync(
        owner,
        Content,
        [
            ("rId1", "vmlDrawing", "../drawings/vmlDrawing1.vml", """<xml xmlns:v="urn:schemas-microsoft-com:vml"/>"""u8.ToArray()),
            ("rId3", "oleObject", "../embeddings/oleObject1.bin", Ole),
            ("rId4", "image", "../media/preview.png", Preview)
        ]
    );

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
        foreach (var part in package.GetAllParts().Where(static p => p.ContentType.EndsWith("+xml", StringComparison.Ordinal)))
            ShouldResolve(part);
        return ms.ToArray();
    }

    // Every relationship id in the XML of a part is in its relationships.
    private static void ShouldResolve(OpenXmlPart part)
    {
        var ids = part.Parts.Select(static p => p.RelationshipId)
            .Concat(part.ExternalRelationships.Select(static r => r.Id))
            .Concat(part.HyperlinkRelationships.Select(static r => r.Id))
            .Concat(part.DataPartReferenceRelationships.Select(static r => r.Id))
            .ToList();
        ids.ShouldBeUnique();
        using var stream = part.GetStream();
        XDocument.Load(stream).Descendants().Attributes().Where(static a => a.Name.Namespace == R && a.Value.Length > 0)
            .ShouldAllBe(a => ids.Contains(a.Value));
    }

    private static (SlidePart Part, XElement Xml) Slide(Sdk package, int index)
    {
        var id = package.PresentationPart!.Presentation!.SlideIdList!.Elements<DocumentFormat.OpenXml.Presentation.SlideId>().ElementAt(index).RelationshipId!.Value!;
        var part = (SlidePart)package.PresentationPart.GetPartById(id);
        using var stream = part.GetStream();
        return (part, XDocument.Load(stream).Root!);
    }

    private static byte[] Data(OpenXmlPart part)
    {
        using var stream = part.GetStream();
        using var data = new MemoryStream();
        stream.CopyTo(data);
        return data.ToArray();
    }

    // Every id in the slide resolves, and the unknown content is where it was and refers to the same data.
    private static void ShouldHaveUnknownContent(byte[] deck, int index)
    {
        using var package = Sdk.Open(new MemoryStream(deck), false);
        var part = Slide(package, index).Part;
        _ = part.SlideLayoutPart.ShouldNotBeNull();
        ShouldHaveUnknownContent(part);
    }

    private static void ShouldHaveUnknownContent(OpenXmlPart part)
    {
        ShouldResolve(part);
        using var stream = part.GetStream();
        var xml = XDocument.Load(stream).Root!;

        Names(xml.Descendants(P + "spTree").Single()).TakeLast(5).ShouldBe(["First", "Equation", "Second", "Sheet", "Group"]);
        var group = xml.Descendants(P + "grpSp").Last();
        Names(group).ShouldBe(["Equation", "Inner"]);
        foreach (var fallback in xml.Descendants().Where(static e => e.Name.LocalName == "Fallback"))
            Data(part.GetPartById((string)fallback.Descendants(A + "blip").Single().Attribute(R + "embed")!)).ShouldBe(Preview);
        foreach (var ole in xml.Descendants(P + "oleObj"))
            Data(part.GetPartById((string)ole.Attribute(R + "id")!)).ShouldBe(Ole);
        _ = part.GetPartsOfType<VmlDrawingPart>().ShouldHaveSingleItem();

        static IEnumerable<string?> Names(XElement tree) =>
            tree.Elements().Where(static e => !e.Name.LocalName.EndsWith("Pr", StringComparison.Ordinal) && e.Name.LocalName != "extLst")
                .Select(static e => (string?)e.Descendants(P + "cNvPr").First().Attribute("name"));
    }

    // ── Content the model does not know ───────────────────────────────────────

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task UnknownContent_SurvivesASaveAndAClone(bool loadWithSdk, bool saveWithSdk)
    {
        await using var doc = await LoadAsync(await UnknownContentDeckAsync(), loadWithSdk);
        _ = doc.Slides.AddClone(doc.Slides[0]);
        _ = await SaveAsync(doc, saveWithSdk);
        var bytes = await SaveAsync(doc, saveWithSdk);

        ShouldHaveUnknownContent(bytes, 0);
        ShouldHaveUnknownContent(bytes, doc.Slides.Count - 1);
        await using var again = await LoadAsync(bytes);
        ShouldHaveUnknownContent(await SaveAsync(again), again.Slides.Count - 1);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UnknownContent_SurvivesACloneIntoAnotherDeck(bool openXmlEngine)
    {
        await using var source = await LoadAsync(await UnknownContentDeckAsync());
        await using var target = await LoadAsync(await SampleAsync(PptxTestConstants.ShapesDeck), openXmlEngine);
        _ = target.Slides.AddClone(source.Slides[0]);
        _ = target.Slides.AddClone(source.Slides[0]);

        var bytes = await SaveAsync(target, openXmlEngine);

        ShouldHaveUnknownContent(bytes, target.Slides.Count - 2);
        ShouldHaveUnknownContent(bytes, target.Slides.Count - 1);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MovedOleObject_AndNewShape_AreSaved(bool openXmlEngine)
    {
        await using var doc = await LoadAsync(await UnknownContentDeckAsync(), openXmlEngine);
        var shapes = doc.Slides[0].Shapes;
        shapes.Single(static s => s.Name == "Sheet").X = Inch;
        shapes.Remove(shapes.Single(static s => s.Name == "Second"));
        shapes.AddTextBox(Inch, Inch, Inch, Inch, "new").Name = "Added";

        using var package = Sdk.Open(new MemoryStream(await SaveAsync(doc, openXmlEngine)), false);

        var (_, xml) = Slide(package, 0);
        var frame = xml.Descendants(P + "graphicFrame").Single();
        ((long)frame.Element(P + "xfrm")!.Element(A + "off")!.Attribute("x")!).ShouldBe(Inch.Value);
        ((string?)frame.ElementsBeforeSelf().Last().Descendants(P + "cNvPr").First().Attribute("name")).ShouldBe("Equation");
        var added = xml.Descendants(P + "spTree").Single().Elements().Last(static e => e.Name.LocalName != "extLst").Descendants(P + "cNvPr").Single();
        ((string?)added.Attribute("name")).ShouldBe("Added");
        ((int)added.Attribute("id")!).ShouldBeGreaterThan(106); // the ids of the equations are taken too
    }

    // ── Connectors ────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ChangedConnectorType_IsSaved(bool openXmlEngine)
    {
        const string line = """<p:cxnSp><p:nvCxnSpPr><p:cNvPr id="{0}" name="{1}"/><p:cNvCxnSpPr/><p:nvPr/></p:nvCxnSpPr><p:spPr><a:xfrm><a:off x="0" y="0"/><a:ext cx="900" cy="900"/></a:xfrm><a:prstGeom prst="bentConnector4"><a:avLst/></a:prstGeom><a:ln w="12700" algn="in"/></p:spPr></p:cxnSp>""";
        var deck = await DeckAsync($"""<x xmlns:p="{P}" xmlns:a="{A}">{string.Format(line, 100, "Changed")}{string.Format(line, 101, "Same")}</x>""");
        await using var doc = await LoadAsync(deck, openXmlEngine);
        doc.Slides[0].Shapes.OfType<ConnectorShape>().Single(static s => s.Name == "Changed").ConnectorType = ConnectorType.Curved;

        using var package = Sdk.Open(new MemoryStream(await SaveAsync(doc, openXmlEngine)), false);

        var (_, xml) = Slide(package, 0);
        xml.Descendants(P + "cxnSp").Select(static e => (string?)e.Descendants(A + "prstGeom").Single().Attribute("prst")).ShouldBe(["curvedConnector3", "bentConnector4"]);
    }

    // ── Links ─────────────────────────────────────────────────────────────────

    private static string Linked(int id, string name, string link) =>
        Box(id, name).Replace("/><p:cNvSpPr/>", $"><a:hlinkClick {link}/></p:cNvPr><p:cNvSpPr/>");

    // Links from slide 1 to slide 3, to a show action and to a site.
    private static Task<byte[]> LinkedDeckAsync() => DeckAsync(
        $"""<x xmlns:p="{P}" xmlns:a="{A}" xmlns:r="{R}">{Linked(100, "Jump", """r:id="rId8" action="ppaction://hlinksldjump" tooltip="tip" """)}{Linked(101, "Next", """r:id="" action="ppaction://hlinkshowjump?jump=nextslide" """)}</x>""",
        ("rId8", "slide", "slide3.xml", null)
    );

    private static (string? Action, Uri? Target) Link(Sdk package, string name, int slide = 0)
    {
        var (part, xml) = Slide(package, slide);
        var link = xml.Descendants(P + "cNvPr").Single(e => (string?)e.Attribute("name") == name).Element(A + "hlinkClick");
        var id = (string?)link?.Attribute(R + "id");
        return ((string?)link?.Attribute("action"), string.IsNullOrEmpty(id)
            ? null
            : part.HyperlinkRelationships.FirstOrDefault(r => r.Id == id)?.Uri ?? part.GetPartById(id).Uri);
    }

    [Fact]
    public async Task SdkSave_KeepsUneditedLinks()
    {
        await using var doc = await LoadAsync(await LinkedDeckAsync(), true);
        doc.Slides.RemoveAt(1); // the link still leads to the slide it was made for

        for (var i = 0; i < 2; i++)
        {
            using var package = Sdk.Open(new MemoryStream(await SaveAsync(doc, true)), false);
            Link(package, "Jump").ShouldBe(("ppaction://hlinksldjump", Slide(package, 1).Part.Uri));
            Link(package, "Next").ShouldBe(("ppaction://hlinkshowjump?jump=nextslide", null));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EditedLinks_AreSaved(bool openXmlEngine)
    {
        await using var doc = await LoadAsync(await LinkedDeckAsync(), openXmlEngine);
        var shapes = doc.Slides[0].Shapes;
        shapes.Single(static s => s.Name == "Jump").ClickAction!.TargetSlideNumber = 2;
        shapes.Single(static s => s.Name == "Next").ClickAction = HyperlinkAction.ToUrl("https://example.com/");
        var added = shapes.AddTextBox(Inch, Inch, Inch, Inch, "new");
        added.Name = "Added";
        added.ClickAction = HyperlinkAction.ToSlide(doc.Slides.Count + 1);
        _ = doc.Slides.AddClone(doc.Slides[0]);

        _ = await SaveAsync(doc, openXmlEngine);
        using var package = Sdk.Open(new MemoryStream(await SaveAsync(doc, openXmlEngine)), false);

        foreach (var slide in (int[])[0, doc.Slides.Count - 1])
        {
            Link(package, "Jump", slide).ShouldBe(("ppaction://hlinksldjump", Slide(package, 1).Part.Uri));
            Link(package, "Next", slide).ShouldBe((null, new Uri("https://example.com/")));
            Link(package, "Added", slide).ShouldBe(("ppaction://hlinksldjump", Slide(package, doc.Slides.Count - 1).Part.Uri));
        }
    }

    [Fact]
    public async Task SdkSave_RemovesClearedLinks_AndLinksToRemovedSlides()
    {
        await using var doc = await LoadAsync(await LinkedDeckAsync(), true);
        doc.Slides.RemoveAt(2);
        doc.Slides[0].Shapes.Single(static s => s.Name == "Next").ClickAction = null;

        using var package = Sdk.Open(new MemoryStream(await SaveAsync(doc, true)), false);

        Link(package, "Jump").ShouldBe((null, null));
        Link(package, "Next").ShouldBe((null, null));
    }

    // ── Links on text ─────────────────────────────────────────────────────────

    private static string LinkedText(int id, string name, string link) =>
        Box(id, name).Replace("</p:sp>", $"""<p:txBody><a:bodyPr/><a:p><a:r><a:rPr lang="en-US">{link}</a:rPr><a:t>{name}</a:t></a:r></a:p></p:txBody></p:sp>""");

    // Text of slide 1 that leads to slides 2 and 3 (click and hover) and to a site.
    private static Task<byte[]> LinkedTextDeckAsync() => DeckAsync(
        $"""
         <x xmlns:p="{P}" xmlns:a="{A}" xmlns:r="{R}">
           {LinkedText(100, "Jump", """<a:hlinkClick r:id="rId8" action="ppaction://hlinksldjump"/>""")}
           {LinkedText(101, "Hover", """<a:hlinkMouseOver r:id="rId8" action="ppaction://hlinksldjump"/>""")}
           {LinkedText(102, "Second", """<a:hlinkClick r:id="rId7" action="ppaction://hlinksldjump"/>""")}
           {LinkedText(103, "Next", """<a:hlinkClick r:id="" action="ppaction://hlinkshowjump?jump=nextslide"/>""")}
           {LinkedText(104, "Plain", "")}
         </x>
         """,
        ("rId7", "slide", "slide2.xml", null),
        ("rId8", "slide", "slide3.xml", null)
    );

    private static Run Text(PresentationDocument doc, string name, int slide = 0) =>
        Runs(doc.Slides[slide].Shapes).Single(r => r.Text == name);

    private static IEnumerable<Run> Runs(IEnumerable<Shape> shapes) =>
        shapes.OfType<AutoShape>().SelectMany(static s => s.TextFrame.Paragraphs).SelectMany(static p => p.Runs);

    private static (string? Action, string? Target) TextLink(byte[] deck, string text, int slide = 0, string element = "hlinkClick")
    {
        using var package = Sdk.Open(new MemoryStream(deck), false);
        var (part, xml) = Slide(package, slide);
        var link = xml.Descendants(A + "r").Single(e => (string?)e.Element(A + "t") == text).Descendants(A + element).SingleOrDefault();
        var id = (string?)link?.Attribute(R + "id");
        return ((string?)link?.Attribute("action"), string.IsNullOrEmpty(id)
            ? null
            : part.HyperlinkRelationships.FirstOrDefault(r => r.Id == id)?.Uri.OriginalString ?? SlideName((SlidePart)part.GetPartById(id)));
    }

    private static string SlideName(SlidePart part)
    {
        using var stream = part.GetStream();
        return (string?)XDocument.Load(stream).Root!.Element(P + "cSld")!.Attribute("name") ?? string.Empty;
    }

    private static void NameSlides(PresentationDocument doc)
    {
        foreach (var slide in doc.Slides)
            slide.Name = $"S{slide.SlideNumber}";
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NewAndEditedTextLinks_AreSaved(bool openXmlEngine)
    {
        const string jump = "ppaction://hlinksldjump";
        await using var doc = await LoadAsync(await NamedAsync(await LinkedTextDeckAsync()), openXmlEngine);
        Text(doc, "Plain").Format.Hyperlink = RunHyperlink.ToUrl("https://example.com/a%20b");
        Text(doc, "Jump").Format.Hyperlink!.TargetSlideNumber = 2;
        Text(doc, "Second").Format.Hyperlink = RunHyperlink.ToSlide(3);
        doc.Slides[0].Shapes.AddTextBox(Inch, Inch, Inch, Inch, "Added");
        Text(doc, "Added").Format.Hyperlink = RunHyperlink.ToSlide(2);
        var group = doc.Slides[0].Shapes.AddGroup();
        group.Children.AddTextBox(Inch, Inch, Inch, Inch, "Grouped").ClickAction = HyperlinkAction.ToUrl("https://example.com/group");
        Runs(group.Children).Single().Format.Hyperlink = RunHyperlink.ToUrl("https://example.com/text");

        for (var i = 0; i < 2; i++) // the second save starts from what the first one left
        {
            var bytes = await SaveAsync(doc, openXmlEngine);
            TextLink(bytes, "Plain").ShouldBe((null, "https://example.com/a%20b"));
            TextLink(bytes, "Jump").ShouldBe((jump, "S2"));
            TextLink(bytes, "Second").ShouldBe((jump, "S3"));
            TextLink(bytes, "Added").ShouldBe((jump, "S2"));
            TextLink(bytes, "Hover", 0, "hlinkMouseOver").ShouldBe((jump, "S3"));
            TextLink(bytes, "Next").ShouldBe(("ppaction://hlinkshowjump?jump=nextslide", null));
            TextLink(bytes, "Grouped").ShouldBe((null, "https://example.com/text"));
        }

        if (!openXmlEngine)
            return;

        Text(doc, "Plain").Format.Hyperlink!.Url = null;
        TextLink(await SaveAsync(doc, openXmlEngine), "Plain").Target.ShouldBeNull();
    }

    // Gives the slides of a deck names, by which the tests tell them apart.
    private async Task<byte[]> NamedAsync(byte[] deck)
    {
        await using var doc = await LoadAsync(deck);
        NameSlides(doc);
        return await SaveAsync(doc);
    }

    // ── Jumps follow their slide ──────────────────────────────────────────────

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UneditedJumps_FollowTheirSlide(bool openXmlEngine)
    {
        await using var doc = await LoadAsync(await NamedAsync(await LinkedTextDeckAsync()), openXmlEngine);
        doc.Slides[0].Shapes.Single(static s => s.Name == "Next").ClickAction = HyperlinkAction.ToSlide(3);
        var layout = doc.Slides[0].Layout;

        _ = doc.Slides.InsertBlank(1, layout);
        await ShouldLeadToThirdAsync(4);
        doc.Slides.MoveTo(3, 0);
        await ShouldLeadToThirdAsync(1);
        doc.Slides.RemoveAt(2);
        await ShouldLeadToThirdAsync(1);
        _ = doc.Slides.InsertClone(0, doc.Slides[1]);
        await ShouldLeadToThirdAsync(2);

        async Task ShouldLeadToThirdAsync(int number)
        {
            var index = doc.Slides.ToList().FindLastIndex(static s => s.Name == "S1");
            Text(doc, "Jump", index).Format.Hyperlink!.TargetSlideNumber.ShouldBe(number);
            var bytes = await SaveAsync(doc, openXmlEngine);
            TextLink(bytes, "Jump", index).Target.ShouldBe("S3");
            TextLink(bytes, "Hover", index, "hlinkMouseOver").Target.ShouldBe("S3");
            TextLink(bytes, "Second", index).Target.ShouldBe("S2");
            using var package = Sdk.Open(new MemoryStream(bytes), false);
            var (part, xml) = Slide(package, index);
            var link = xml.Descendants(P + "cNvPr").Single(static e => (string?)e.Attribute("name") == "Next").Element(A + "hlinkClick")!;
            SlideName((SlidePart)part.GetPartById((string)link.Attribute(R + "id")!)).ShouldBe("S3");
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task JumpToARemovedSlide_IsRemoved_AndItsTextStays(bool openXmlEngine)
    {
        await using var doc = await LoadAsync(await NamedAsync(await LinkedTextDeckAsync()), openXmlEngine);
        var shared = HyperlinkAction.ToSlide(3);
        foreach (var name in (string[])["Plain", "Next"])
            doc.Slides[0].Shapes.Single(s => s.Name == name).ClickAction = shared;
        doc.Slides.RemoveAt(2);
        _ = doc.Slides.AddBlank(doc.Slides[0].Layout); // takes the number of the removed slide

        for (var i = 0; i < 2; i++)
        {
            var bytes = await SaveAsync(doc, openXmlEngine);
            TextLink(bytes, "Jump").ShouldBe((null, null));
            TextLink(bytes, "Hover", 0, "hlinkMouseOver").ShouldBe((null, null));
            TextLink(bytes, "Second").Target.ShouldBe("S2");
            using var package = Sdk.Open(new MemoryStream(bytes), false);
            Link(package, "Plain").ShouldBe((null, null));
            Link(package, "Next").ShouldBe((null, null));
            package.PresentationPart!.SlideParts.Count().ShouldBe(3);
            Slide(package, 0).Part.Parts.Select(static p => p.OpenXmlPart).OfType<SlidePart>().ShouldHaveSingleItem();
        }
    }

    // A link in alternate content is not in the model, and refers to its slide by the name of the part.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task JumpOfUnknownContent_ToARemovedSlide_DoesNotLeadToANewOne(bool openXmlEngine)
    {
        var box = Linked(101, "Equation", """r:id="rId8" action="ppaction://hlinksldjump" """);
        var deck = await DeckAsync(
            $"""
             <x xmlns:p="{P}" xmlns:a="{A}" xmlns:r="{R}" xmlns:mc="http://schemas.openxmlformats.org/markup-compatibility/2006">
               <mc:AlternateContent><mc:Choice xmlns:a14="http://schemas.microsoft.com/office/drawing/2010/main" Requires="a14">{box}</mc:Choice><mc:Fallback>{box}</mc:Fallback></mc:AlternateContent>
             </x>
             """,
            ("rId8", "slide", "slide3.xml", null)
        );
        await using var doc = await LoadAsync(deck, openXmlEngine);
        doc.Slides.Remove(doc.Slides.Single(static s => s.PartUri == "/ppt/slides/slide3.xml"));
        _ = doc.Slides.AddBlank(doc.Slides[0].Layout);

        using var package = Sdk.Open(new MemoryStream(await SaveAsync(doc, openXmlEngine)), false);

        var (part, xml) = Slide(package, 0);
        xml.Descendants(A + "hlinkClick").ShouldBeEmpty();
        part.Parts.Select(static p => p.OpenXmlPart).OfType<SlidePart>().ShouldBeEmpty();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NewTextJump_HasTheActionThatPowerPointFollows(bool openXmlEngine)
    {
        await using var doc = await LoadAsync(await SampleAsync(), openXmlEngine);
        _ = doc.Slides[0].Shapes.AddTextBox(Inch, Inch, Inch, Inch, "Go");
        Text(doc, "Go").Format.Hyperlink = RunHyperlink.ToSlide(2);

        TextLink(await SaveAsync(doc, openXmlEngine), "Go").Action.ShouldBe("ppaction://hlinksldjump");
    }

    // ── SDK save of content on loaded slides ──────────────────────────────────

    [Fact]
    public async Task SdkSave_OfAChartAddedToALoadedSlide_WritesItsPart()
    {
        await using var doc = await LoadAsync(await SampleAsync(PptxTestConstants.ChartsDeck), true);
        var before = doc.Slides[0].Shapes.OfType<ChartShape>().Count();
        doc.Slides[0].Shapes.AddChart(ChartType.Pie, Inch, Inch, Inch, Inch).ClickAction = HyperlinkAction.ToUrl("https://example.com/");
        _ = doc.Slides[0].Shapes.AddChart(ChartType.Line, Inch, Inch, Inch, Inch);

        for (var i = 0; i < 2; i++)
        {
            var bytes = await SaveAsync(doc, true);
            using var package = Sdk.Open(new MemoryStream(bytes), false);
            var charts = Slide(package, 0).Part.ChartParts.ToList();
            charts.Count.ShouldBe(before + 2);
            charts.Select(static c => c.Uri).ShouldBeUnique();

            await using var again = await LoadAsync(bytes);
            again.Slides[0].Shapes.OfType<ChartShape>().TakeLast(2).Select(static c => c.Chart.Type).ShouldBe([ChartType.Pie, ChartType.Line]);
        }
    }

    [Fact]
    public async Task SdkSave_OfAChangedShapeType_WritesTheGeometry()
    {
        var deck = await DeckAsync($"""<x xmlns:p="{P}" xmlns:a="{A}">{Box(100, "Changed")}{Box(101, "Same").Replace("rect", "decagon")}</x>""");
        await using var doc = await LoadAsync(deck, true);
        doc.Slides[0].Shapes.OfType<AutoShape>().Single(static s => s.Name == "Changed").ShapeType = AutoShapeType.Ellipse;

        using var package = Sdk.Open(new MemoryStream(await SaveAsync(doc, true)), false);

        Slide(package, 0).Xml.Descendants(A + "prstGeom").TakeLast(2).Select(static e => (string?)e.Attribute("prst")).ShouldBe(["ellipse", "decagon"]);
    }

    [Fact]
    public async Task SdkSave_WritesAddedEditedAndRemovedComments()
    {
        await using var doc = await LoadAsync(await SampleAsync(), true);
        var ann = doc.CommentAuthors.Add("Ann");
        _ = doc.Slides[0].AddComment("one", default, ann);
        _ = doc.Slides[0].AddComment("two", default, ann);
        _ = doc.Slides.AddBlank(doc.Slides[0].Layout).AddComment("new slide", default, ann);
        _ = await SaveAsync(doc, true);
        var bytes = await SaveAsync(doc, true);

        await using var again = await LoadAsync(bytes, true);
        Comments(again, 0).ShouldBe(["Ann: one", "Ann: two"]);
        Comments(again, again.Slides.Count - 1).ShouldBe(["Ann: new slide"]);
        again.Slides[0].GetComments()[0].Text = "edited";
        again.Slides[0].RemoveComment(again.Slides[0].GetComments()[1]);
        _ = again.Slides[0].AddComment("three", default, again.CommentAuthors.Add("Bob"));
        again.Slides[^1].RemoveComment(again.Slides[^1].GetComments()[0]);

        await using var last = await LoadAsync(await SaveAsync(again, true));
        Comments(last, 0).ShouldBe(["Ann: edited", "Bob: three"]);
        Comments(last, last.Slides.Count - 1).ShouldBeEmpty();

        static IEnumerable<string> Comments(PresentationDocument doc, int slide) =>
            doc.Slides[slide].GetComments().Select(static c => $"{c.Author.Name}: {c.Text}");
    }

    // ── Cloned layouts ────────────────────────────────────────────────────────

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ClonedLayout_KeepsUnknownContentAndBackground(bool openXmlEngine)
    {
        await using var doc = await LoadAsync(await UnknownContentDeckAsync("slideLayouts/slideLayout1"), openXmlEngine);
        var layouts = doc.Masters[0].Layouts;
        _ = layouts[0].Background.Fill.SetSolid(ColorSpec.FromRgb(1, 2, 3));
        var clone = layouts.AddClone(layouts[0], "Copy");
        _ = layouts[0].Background.Fill.SetSolid(ColorSpec.FromRgb(4, 5, 6));
        doc.Slides[0].Layout = clone;

        using var package = Sdk.Open(new MemoryStream(await SaveAsync(doc, openXmlEngine)), false);

        var master = package.PresentationPart!.SlideMasterParts.Single();
        master.SlideLayoutParts.Count().ShouldBe(2);
        foreach (var layout in master.SlideLayoutParts)
            ShouldHaveUnknownContent(layout);
        var copy = Slide(package, 0).Part.SlideLayoutPart!;
        using var stream = copy.GetStream();
        var data = XDocument.Load(stream).Root!.Element(P + "cSld")!;
        ((string?)data.Attribute("name")).ShouldBe("Copy");
        ((string?)data.Element(P + "bg")!.Descendants(A + "srgbClr").Single().Attribute("val")).ShouldBe("010203");
    }
}
