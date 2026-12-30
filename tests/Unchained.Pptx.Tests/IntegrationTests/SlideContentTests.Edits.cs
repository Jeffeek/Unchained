using System.Xml.Linq;
using DocumentFormat.OpenXml.Packaging;
using Shouldly;
using System.Net.Mime;
using Unchained.Ooxml;
using Unchained.Ooxml.Charts;
using Unchained.Ooxml.Drawing;
using Unchained.Ooxml.Text;
using Unchained.Pptx.Core;
using Unchained.Pptx.Engine;
using Unchained.Pptx.Models;
using Unchained.Pptx.Models.Shapes;
using Unchained.Pptx.Shapes;
using Unchained.Pptx.Slides;
using Xunit;
using PresentationDocument = Unchained.Pptx.Engine.PresentationDocument;
using SaveOptions = Unchained.Pptx.Models.SaveOptions;
using Sdk = DocumentFormat.OpenXml.Packaging.PresentationDocument;

namespace Unchained.Pptx.Tests.IntegrationTests;

public sealed partial class SlideContentTests
{
    private const string Jump = "ppaction://hlinksldjump";
    private const string JumpTo3 = $"""r:id="rId8" action="{Jump}" """;

    private static readonly XNamespace P14 = "http://schemas.microsoft.com/office/powerpoint/2010/main";

    // ── Decks ─────────────────────────────────────────────────────────────────

    private static string Cell(string text, string link = "") =>
        $"""<a:tc><a:txBody><a:bodyPr/><a:lstStyle/><a:p><a:r><a:rPr lang="de-DE">{link}</a:rPr><a:t>{text}</a:t></a:r></a:p></a:txBody><a:tcPr/></a:tc>""";

    private static string Row(string cells, int id) =>
        $"""<a:tr h="900">{cells}<a:extLst><a:ext uri="row{id}"/></a:extLst></a:tr>""";

    // A table and a group on slide 1, with links to slide 3 and to a site, and a hover link on a shape.
    private static readonly string Nested =
        $"""
         <x xmlns:p="{P}" xmlns:a="{A}" xmlns:r="{R}" xmlns:mc="http://schemas.openxmlformats.org/markup-compatibility/2006">
           <p:graphicFrame>
             <p:nvGraphicFramePr><p:cNvPr id="100" name="Table"/><p:cNvGraphicFramePr><a:graphicFrameLocks noGrp="1" noMove="1"/></p:cNvGraphicFramePr><p:nvPr/></p:nvGraphicFramePr>
             <p:xfrm><a:off x="0" y="0"/><a:ext cx="1800" cy="1800"/></p:xfrm>
             <a:graphic><a:graphicData uri="http://schemas.openxmlformats.org/drawingml/2006/table">
               <a:tbl><a:tblPr firstRow="1"/><a:tblGrid><a:gridCol w="900"/><a:gridCol w="900"/></a:tblGrid>
                 {Row(Cell("CellJump", $"<a:hlinkClick {JumpTo3}/>") + Cell("CellSite", """<a:hlinkClick r:id="rId7"/>"""), 1)}
                 {Row(Cell("CellHover", $"<a:hlinkMouseOver {JumpTo3}/>") + Cell("CellPlain"), 2)}
               </a:tbl>
             </a:graphicData></a:graphic>
           </p:graphicFrame>
           <p:grpSp>
             <p:nvGrpSpPr><p:cNvPr id="104" name="Group"/><p:cNvGrpSpPr/><p:nvPr/></p:nvGrpSpPr>
             <p:grpSpPr><a:xfrm><a:off x="0" y="0"/><a:ext cx="900" cy="900"/><a:chOff x="0" y="0"/><a:chExt cx="900" cy="900"/></a:xfrm></p:grpSpPr>
             {Linked(105, "InnerJump", JumpTo3)}
             {Equation(106).Replace(""" r:embed="rId4" """.Trim(), "")}
             {LinkedText(107, "InnerText", $"<a:hlinkClick {JumpTo3}/>")}
             <p:grpSp>
               <p:nvGrpSpPr><p:cNvPr id="108" name="Deep"/><p:cNvGrpSpPr/><p:nvPr/></p:nvGrpSpPr><p:grpSpPr/>
               {LinkedText(109, "DeepText", """<a:hlinkClick r:id="rId7"/>""")}
               {Box(110, "DeepBox")}
             </p:grpSp>
           </p:grpSp>
           {Box(111, "ShapeHover").Replace("/><p:cNvSpPr/>", $"><a:hlinkHover {JumpTo3}/></p:cNvPr><p:cNvSpPr/>")}
         </x>
         """;

    private static async Task<byte[]> NestedDeckAsync()
    {
        var deck = await DeckAsync(Nested, ("rId8", "slide", "slide3.xml", null));
        return Edit(
            deck,
            (PptxTestConstants.Slide1RelationshipsPart, static root => root.Add(
                new XElement(
                    Rels + "Relationship",
                    new XAttribute("Id", "rId7"),
                    new XAttribute("Type", $"{R}/hyperlink"),
                    new XAttribute("Target", "https://example.com/loaded"),
                    new XAttribute("TargetMode", "External")
                )
            )),
            (PptxTestConstants.Slide1Part, static root => root.Element(P + "cSld")!.SetAttributeValue("name", "S1")),
            (PptxTestConstants.Slide2Part, static root => root.Element(P + "cSld")!.SetAttributeValue("name", "S2")),
            ("ppt/slides/slide3.xml", static root => root.Element(P + "cSld")!.SetAttributeValue("name", "S3"))
        );
    }

    private static byte[] Edit(byte[] deck, params (string Path, Action<XElement> Change)[] changes)
    {
        using var ms = new MemoryStream();
        ms.Write(deck);
        using (var zip = new System.IO.Compression.ZipArchive(ms, System.IO.Compression.ZipArchiveMode.Update, true))
        {
            foreach (var (path, change) in changes)
                Change(zip, path, change);
        }

        return ms.ToArray();
    }

    private static XElement Xml(OpenXmlPart part)
    {
        using var stream = part.GetStream();
        return XDocument.Load(stream).Root!;
    }

    private static TableShape Table(PresentationDocument doc) => doc.Slides[0].Shapes.OfType<TableShape>().Single();

    private static GroupShape Group(PresentationDocument doc) => doc.Slides[0].Shapes.OfType<GroupShape>().Single(static s => s.Name == "Group");

    private static Run CellRun(PresentationDocument doc, int column, int row) => Table(doc)[column, row].TextFrame.Paragraphs[0].Runs[0];

    // No slide is in the package that is not in the presentation, whoever refers to it.
    private static void ShouldHaveNoOtherSlides(byte[] deck, PresentationDocument doc)
    {
        using var package = Sdk.Open(new MemoryStream(deck), false);
        package.GetAllParts().OfType<SlidePart>().Count().ShouldBe(doc.Slides.Count);
        using var zip = new System.IO.Compression.ZipArchive(new MemoryStream(deck));
        zip.Entries.Count(static e => e.FullName.StartsWith("ppt/slides/slide", StringComparison.Ordinal)).ShouldBe(doc.Slides.Count);
    }

    // ── 1. Jumps in tables, groups and hover links ────────────────────────────

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NestedJumps_FollowTheirSlide_AndGoWithIt(bool openXmlEngine)
    {
        await using var doc = await LoadAsync(await NestedDeckAsync(), openXmlEngine);
        _ = doc.Slides.InsertBlank(1, doc.Slides[0].Layout);
        doc.Slides.MoveTo(3, 2);
        _ = doc.Slides.AddClone(doc.Slides[0]);

        for (var i = 0; i < 2; i++)
        {
            var bytes = await SaveAsync(doc, openXmlEngine);
            foreach (var slide in (int[])[0, doc.Slides.Count - 1])
            {
                TextLink(bytes, "CellJump", slide).ShouldBe((Jump, "S3"));
                TextLink(bytes, "CellHover", slide, "hlinkMouseOver").ShouldBe((Jump, "S3"));
                TextLink(bytes, "CellSite", slide).Target.ShouldBe("https://example.com/loaded");
                TextLink(bytes, "InnerText", slide).ShouldBe((Jump, "S3"));
                TextLink(bytes, "DeepText", slide).Target.ShouldBe("https://example.com/loaded");
                using var package = Sdk.Open(new MemoryStream(bytes), false);
                Link(package, "InnerJump", slide).ShouldBe((Jump, Slide(package, 2).Part.Uri));
            }
        }

        doc.Slides.RemoveAt(2);
        _ = doc.Slides.AddBlank(doc.Slides[0].Layout);
        for (var i = 0; i < 2; i++)
        {
            var bytes = await SaveAsync(doc, openXmlEngine);
            ShouldHaveNoOtherSlides(bytes, doc);
            foreach (var slide in (int[])[0, doc.Slides.Count - 2])
            {
                foreach (var text in (string[])["CellJump", "InnerText"])
                    TextLink(bytes, text, slide).ShouldBe((null, null));
                TextLink(bytes, "CellHover", slide, "hlinkMouseOver").ShouldBe((null, null));
                TextLink(bytes, "CellSite", slide).Target.ShouldBe("https://example.com/loaded");
                using var package = Sdk.Open(new MemoryStream(bytes), false);
                Link(package, "InnerJump", slide).ShouldBe((null, null));
                Slide(package, slide).Xml.Descendants(A + "hlinkHover").ShouldBeEmpty();
            }
        }
    }

    [Theory]
    [InlineData(false, "slideLayouts/slideLayout1")]
    [InlineData(true, "slideLayouts/slideLayout1")]
    [InlineData(false, "slideMasters/slideMaster1")]
    [InlineData(true, "slideMasters/slideMaster1")]
    public async Task JumpsOfLayoutsAndMasters_FollowTheirSlide_AndGoWithIt(bool openXmlEngine, string owner)
    {
        var deck = Edit(
            await NamedAsync(await SampleAsync()),
            ($"ppt/{owner}.xml", static root => root.Descendants(P + "spTree").Single().Add(
                XElement.Parse($"""<x xmlns:p="{P}" xmlns:a="{A}" xmlns:r="{R}">{Linked(100, "Loaded", """r:id="rId80" action="ppaction://hlinksldjump" """)}{Box(101, "Plain")}</x>""").Elements()
            )),
            ($"ppt/{owner.Replace("/", "/_rels/")}.xml.rels", static root => root.Add(
                new XElement(Rels + "Relationship", new XAttribute("Id", "rId80"), new XAttribute("Type", $"{R}/slide"), new XAttribute("Target", "../slides/slide3.xml"))
            ))
        );
        await using var doc = await LoadAsync(deck, openXmlEngine);
        var shapes = owner.StartsWith("slideL", StringComparison.Ordinal) ? doc.Masters[0].Layouts[0].Shapes : doc.Masters[0].Shapes;
        shapes.Single(static s => s.Name == "Plain").ClickAction = HyperlinkAction.ToSlide(3);
        _ = doc.Slides.InsertBlank(1, doc.Slides[0].Layout);
        _ = await SaveAsync(doc, openXmlEngine);
        Targets(await SaveAsync(doc, openXmlEngine)).ShouldBe(["S3", "S3"]);

        doc.Slides.RemoveAt(3);
        _ = doc.Slides.AddBlank(doc.Slides[0].Layout);

        _ = await SaveAsync(doc, openXmlEngine);
        var bytes = await SaveAsync(doc, openXmlEngine);
        ShouldHaveNoOtherSlides(bytes, doc);
        Targets(bytes).ShouldBe([null, null]);

        List<string?> Targets(byte[] saved)
        {
            using var package = Sdk.Open(new MemoryStream(saved), false);
            var master = package.PresentationPart!.SlideMasterParts.Single();
            OpenXmlPart part = owner.StartsWith("slideL", StringComparison.Ordinal) ? master.SlideLayoutParts.Single(p => p.Uri.OriginalString.EndsWith("slideLayout1.xml", StringComparison.Ordinal)) : master;
            return
            [
                .. new[] { "Loaded", "Plain" }.Select(name => (string?)Xml(part).Descendants(P + "cNvPr").Single(e => (string?)e.Attribute("name") == name)
                        .Element(A + "hlinkClick")?.Attribute(R + "id"))
                    .Select(id => id is null ? null : SlideName((SlidePart)part.GetPartById(id)))
            ];
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RemovedSlidesThatLinkToEachOther_AreNotSaved(bool openXmlEngine)
    {
        await using var doc = await LoadAsync(await NamedAsync(await SampleAsync()), openXmlEngine);
        foreach (var (from, to) in ((int, int)[])[(0, 1), (1, 2), (2, 1)])
            doc.Slides[from].Shapes.AddTextBox(Inch, Inch, Inch, Inch, $"To{to}").ClickAction = HyperlinkAction.ToSlide(to + 1);
        await using var loaded = await LoadAsync(await SaveAsync(doc, openXmlEngine), openXmlEngine);
        loaded.Slides.RemoveAt(2);
        loaded.Slides.RemoveAt(1);

        var bytes = await SaveAsync(loaded, openXmlEngine);

        ShouldHaveNoOtherSlides(bytes, loaded);
        ShouldHaveNoOtherSlides(await SaveAsync(loaded, openXmlEngine), loaded);
    }

    // Custom shows, sections and notes refer to slides too.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RemovedSlide_LeavesCustomShowsSectionsAndNotes(bool openXmlEngine)
    {
        await using var source = await LoadAsync(await SampleAsync());
        source.Slides[0].Notes.NotesText = "note";
        _ = source.Sections.Add("All", source.Slides.Select(static s => s.SlideId));
        var deck = Edit(
            await SaveAsync(source),
            (PptxTestConstants.PresentationPart, static root => root.Element(P + "notesSz")!.AddAfterSelf(
                new XElement(
                    P + "custShowLst",
                    new XElement(
                        P + "custShow",
                        new XAttribute("name", "Show"),
                        new XAttribute("id", 0),
                        new XElement(P + "sldLst", root.Element(P + "sldIdLst")!.Elements().Select(static e => new XElement(P + "sld", new XAttribute(R + "id", (string)e.Attribute(R + "id")!))))
                    )
                )
            )),
            ("ppt/notesSlides/notesSlide1.xml", static root => root.Descendants(A + "rPr").Single().Add(
                new XElement(A + "hlinkClick", new XAttribute(R + "id", "rId50"), new XAttribute("action", Jump))
            )),
            (PptxTestConstants.Slide1Part, static _ => { })
        );
        deck = AddRelationships(deck, "ppt/notesSlides/_rels/notesSlide1.xml.rels", ("rId50", "slide", "../slides/slide3.xml"));
        await using var doc = await LoadAsync(deck, openXmlEngine);
        var removed = doc.Slides.Single(static s => s.PartUri == "/ppt/slides/slide3.xml");
        doc.Slides.Remove(removed);

        for (var i = 0; i < 2; i++)
        {
            var bytes = await SaveAsync(doc, openXmlEngine);
            ShouldHaveNoOtherSlides(bytes, doc);
            using var package = Sdk.Open(new MemoryStream(bytes), false);
            var presentation = Xml(package.PresentationPart!);
            presentation.Descendants(P14 + "sldId").Select(static e => (uint)e.Attribute("id")!).ShouldBe(doc.Slides.Select(static s => s.SlideId));
            Slide(package, 0).Part.NotesSlidePart.ShouldNotBeNull();
        }
    }

    private static byte[] AddRelationships(byte[] deck, string path, params (string Id, string Type, string Target)[] relationships)
    {
        using var ms = new MemoryStream();
        ms.Write(deck);
        using (var zip = new System.IO.Compression.ZipArchive(ms, System.IO.Compression.ZipArchiveMode.Update, true))
        {
            if (zip.GetEntry(path) is null)
            {
                using var stream = zip.CreateEntry(path).Open();
                new XDocument(new XElement(Rels + "Relationships")).Save(stream);
            }

            Change(
                zip,
                path,
                root =>
                {
                    foreach (var (id, type, target) in relationships)
                        root.Add(
                            new XElement(
                                Rels + "Relationship",
                                new XAttribute("Id", id),
                                new XAttribute("Type", $"{R}/{type}"),
                                new XAttribute("Target", target),
                                type == "hyperlink" ? new XAttribute("TargetMode", "External") : null
                            )
                        );
                }
            );
        }

        return ms.ToArray();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task JumpSetInCode_FollowsItsSlide(bool openXmlEngine)
    {
        await using var doc = await LoadAsync(await NamedAsync(await SampleAsync()), openXmlEngine);
        var action = HyperlinkAction.ToSlide(3);
        doc.Slides[0].Shapes.AddGroup().Children.AddTextBox(Inch, Inch, Inch, Inch, "Go").ClickAction = action;

        _ = doc.Slides.InsertBlank(1, doc.Slides[0].Layout);

        action.TargetSlideNumber.ShouldBe(4);
        doc.Slides[0].Shapes.Last().Name = "Group";
        Group(doc).Children[0].Name = "Go";
        using var package = Sdk.Open(new MemoryStream(await SaveAsync(doc, openXmlEngine)), false);
        Link(package, "Go").Target.ShouldBe(Slide(package, 3).Part.Uri);
        SlideName(Slide(package, 3).Part).ShouldBe("S3");
    }

    // A removed slide can still be copied back, and the slides may have moved since.
    [Fact]
    public async Task CloneOfARemovedSlide_KeepsItsJumps()
    {
        await using var doc = await LoadAsync(await NamedAsync(await SampleAsync()));
        doc.Slides[1].Shapes.AddTextBox(Inch, Inch, Inch, Inch, "Go").ClickAction = HyperlinkAction.ToSlide(3);
        var removed = doc.Slides[1];
        doc.Slides.Remove(removed);

        var clone = doc.Slides.AddClone(removed);

        doc.Slides[1].Name.ShouldBe("S3");
        clone.Shapes.Last().ClickAction!.TargetSlideNumber.ShouldBe(2);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NewSlide_NeverGetsTheNameOfARemovedOne(bool openXmlEngine)
    {
        await using var doc = await LoadAsync(await SampleAsync(), openXmlEngine);
        var used = doc.Slides.Select(static s => s.PartUri).ToHashSet();
        for (var i = 0; i < 3; i++)
        {
            doc.Slides.RemoveAt(doc.Slides.Count - 1);
            var added = i == 1 ? doc.Slides.AddClone(doc.Slides[0]) : doc.Slides.AddBlank(doc.Slides[0].Layout);
            _ = await SaveAsync(doc, openXmlEngine);
            used.Add(added.PartUri).ShouldBeTrue();
        }
    }

    // ── 2. SDK save of loaded tables and groups ───────────────────────────────

    [Fact]
    public async Task SdkSave_WritesEditsInALoadedTable()
    {
        await using var doc = await LoadAsync(await NestedDeckAsync(), true);
        CellRun(doc, 1, 1).Text = "Edited";
        CellRun(doc, 1, 1).Format.Hyperlink = RunHyperlink.ToUrl("https://example.com/new");
        CellRun(doc, 1, 0).Format.Hyperlink = null;
        CellRun(doc, 0, 0).Format.Hyperlink!.TargetSlideNumber = 2;
        _ = Table(doc)[1, 0].Fill.SetSolid(ColorSpec.FromRgb(1, 2, 3));
        Table(doc).HasBandedRows = true;
        Table(doc).Grid.AddRow(Inch);
        Table(doc)[0, 2].TextFrame.PlainText = "Added";

        for (var i = 0; i < 2; i++)
        {
            var bytes = await SaveAsync(doc, true);
            TextLink(bytes, "Edited").Target.ShouldBe("https://example.com/new");
            TextLink(bytes, "CellSite").Target.ShouldBeNull();
            TextLink(bytes, "CellJump").ShouldBe((Jump, "S2"));
            TextLink(bytes, "CellHover", 0, "hlinkMouseOver").ShouldBe((Jump, "S3"));
            TextLink(bytes, "Added").Target.ShouldBeNull();
            using var package = Sdk.Open(new MemoryStream(bytes), false);
            var frame = Slide(package, 0).Xml.Descendants(P + "graphicFrame").Single();
            ((string?)frame.Descendants(A + "graphicFrameLocks").Single().Attribute("noMove")).ShouldBe("1");
            ((string?)frame.Descendants(A + "tblPr").Single().Attribute("bandRow")).ShouldBe("1");
            ((string?)frame.Descendants(A + "tcPr").Descendants(A + "srgbClr").Single().Attribute("val")).ShouldBe("010203");
            frame.Descendants(A + "tr").Count().ShouldBe(3);
            frame.Descendants(A + "ext").Select(static e => (string?)e.Attribute("uri")).OfType<string>().ShouldBe(["row1", "row2"]);
            frame.Descendants(A + "rPr").Take(4).ShouldAllBe(static e => (string?)e.Attribute("lang") == "de-DE");
        }
    }

    [Fact]
    public async Task SdkSave_WritesEditsInALoadedGroup()
    {
        await using var doc = await LoadAsync(await NestedDeckAsync(), true);
        var group = Group(doc).Children;
        var deep = group.OfType<GroupShape>().Single().Children;
        Runs(group).Single().Text = "Edited";
        group.Single(static s => s.Name == "InnerJump").ClickAction = HyperlinkAction.ToUrl("https://example.com/new");
        Runs(deep).Single().Format.Hyperlink!.Url = "https://example.com/other";
        deep.Remove(deep.Single(static s => s.Name == "DeepBox"));
        deep.AddTextBox(Inch, Inch, Inch, Inch, "Added").ClickAction = HyperlinkAction.ToSlide(2);
        _ = deep.AddPicture(doc.Media.AddImage(Preview, MediaTypeNames.Image.Png), Inch, Inch, Inch, Inch);
        Group(doc).ChildExtentWidth = new Emu(1800);

        for (var i = 0; i < 2; i++)
        {
            var bytes = await SaveAsync(doc, true);
            TextLink(bytes, "Edited").ShouldBe((Jump, "S3"));
            TextLink(bytes, "DeepText").Target.ShouldBe("https://example.com/other");
            using var package = Sdk.Open(new MemoryStream(bytes), false);
            Link(package, "InnerJump").ShouldBe((null, new Uri("https://example.com/new")));
            var (part, xml) = Slide(package, 0);
            var inner = xml.Descendants(P + "grpSp").Single(static e => (string?)e.Element(P + "nvGrpSpPr")!.Element(P + "cNvPr")!.Attribute("name") == "Group");
            ((string?)inner.Element(P + "grpSpPr")!.Descendants(A + "chExt").Single().Attribute("cx")).ShouldBe("1800");
            // The equation, which the model does not know, stays between the shapes it was between.
            inner.Elements().Select(static e => e.Name.LocalName).ShouldBe(["nvGrpSpPr", "grpSpPr", "sp", "AlternateContent", "sp", "grpSp"]);
            var last = inner.Elements(P + "grpSp").Single();
            last.Descendants(A + "t").Select(static e => e.Value).ShouldBe(["DeepText", "Added"]);
            last.Descendants(P + "cNvPr").ShouldNotContain(static e => (string?)e.Attribute("name") == "DeepBox");
            Data(part.GetPartById((string)last.Descendants(A + "blip").Single().Attribute(R + "embed")!)).ShouldBe(Preview);
            part.ImageParts.Count().ShouldBe(1);
        }
    }

    // What the model reads only in part has to stay as it was, on the first save and the next ones.
    [Fact]
    public async Task SdkSave_LeavesUneditedContentAsLoaded()
    {
        const string body = """<a:prstGeom prst="wedgeRectCallout"><a:avLst><a:gd name="adj1" fmla="val 1"/></a:avLst></a:prstGeom><a:solidFill><a:srgbClr val="112233"><a:hueOff val="5"/></a:srgbClr></a:solidFill><a:ln w="12700" algn="in"><a:custDash><a:ds d="100000" sp="100000"/></a:custDash></a:ln><a:effectLst><a:prstShdw prst="shdw1" dist="5"/></a:effectLst>""";
        var rich = LinkedText(120, "Rich", """<a:hlinkClick r:id="rId8" action="ppaction://hlinksldjump"/>""")
            .Replace("""<a:prstGeom prst="rect"><a:avLst/></a:prstGeom>""", body)
            .Replace("<a:p>", """<a:p><a:pPr><a:buBlip><a:blip r:embed="rId4"/></a:buBlip></a:pPr>""");
        var twin = Box(120, "Twin"); // files with the same id twice exist
        var deck = AddRelationships(
            await DeckAsync(
                Nested.Replace("</x>", $"{rich}{twin}</x>"),
                ("rId8", "slide", "slide3.xml", null),
                ("rId4", "image", "../media/preview.png", Preview)
            ),
            PptxTestConstants.Slide1RelationshipsPart,
            ("rId7", "hyperlink", "https://example.com/loaded")
        );
        await using var doc = await LoadAsync(deck, true);
        XElement before;
        using (var package = Sdk.Open(new MemoryStream(deck), false))
            before = Slide(package, 0).Xml;

        for (var i = 0; i < 2; i++)
        {
            using var saved = Sdk.Open(new MemoryStream(await SaveAnyAsync(doc)), false);
            Shapes(Slide(saved, 0).Xml).ShouldBe(Shapes(before));
        }

        doc.Slides[0].Shapes.Single(static s => s.Name == "Rich").X = Inch;
        using var edited = Sdk.Open(new MemoryStream(await SaveAnyAsync(doc)), false);
        var sp = Slide(edited, 0).Xml.Descendants(P + "sp").Single(static e => (string?)e.Descendants(P + "cNvPr").First().Attribute("name") == "Rich");
        ((long)sp.Descendants(A + "off").Single().Attribute("x")!).ShouldBe(Inch.Value);
        foreach (var name in (string[])["gd", "hueOff", "custDash", "prstShdw", "buBlip", "hlinkClick"])
            sp.Descendants(A + name).ShouldHaveSingleItem();

        static IEnumerable<string> Shapes(XElement slide) =>
            slide.Descendants(P + "spTree").Single().Elements().Skip(2).Select(static e => string.Concat(e.DescendantsAndSelf().Select(Describe)));

        static string Describe(XElement e) =>
            $"<{e.Name.LocalName} {string.Join(' ', e.Attributes().Where(static a => !a.IsNamespaceDeclaration).Select(static a => $"{a.Name.LocalName}={a.Value}").Order())}>{(e.HasElements ? "" : e.Value)}";
    }

    // Without the validator, which rejects two shapes with one id.
    private async Task<byte[]> SaveAnyAsync(PresentationDocument doc)
    {
        using var ms = new MemoryStream();
        await Processor.SaveAsync(doc, ms, new SaveOptions { UseOpenXmlEngine = true }, TestContext.Current.CancellationToken);
        return ms.ToArray();
    }

    // ── 3. Hidden slides and notes ────────────────────────────────────────────

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HiddenSlides_AreSaved(bool openXmlEngine)
    {
        await using var doc = await LoadAsync(await SampleAsync(), openXmlEngine);
        doc.Slides[0].IsHidden = true;
        var bytes = await SaveAsync(doc, openXmlEngine);
        await using var again = await LoadAsync(bytes, openXmlEngine);
        again.Slides.Select(static s => s.IsHidden).ShouldBe([true, false, false]);

        again.Slides[0].IsHidden = false;
        await using var last = await LoadAsync(await SaveAsync(again, openXmlEngine));
        last.Slides.ShouldAllBe(static s => !s.IsHidden);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NewAndEditedNotes_AreSaved(bool openXmlEngine)
    {
        await using var source = await LoadAsync(await SampleAsync(PptxTestConstants.NotesDeck));
        source.Slides[0].Notes.NotesText = "loaded";
        _ = source.Slides.InsertBlank(1, source.Slides[0].Layout);
        var deck = AddRelationships(
            Edit(
                await SaveAsync(source),
                ("ppt/notesSlides/notesSlide1.xml", static root => root.Descendants(A + "r").Last().AddAfterSelf(
                    XElement.Parse($"""<a:r xmlns:a="{A}" xmlns:r="{R}"><a:rPr lang="de-DE"><a:hlinkClick r:id="rId50"/></a:rPr><a:t> site</a:t></a:r>""")
                ))
            ),
            "ppt/notesSlides/_rels/notesSlide1.xml.rels",
            ("rId50", "hyperlink", "https://example.com/note")
        );
        await using var doc = await LoadAsync(deck, openXmlEngine);
        doc.Slides[0].Notes.NotesText.ShouldBe("loaded site");
        doc.Slides[0].Notes.NotesTextFrame!.Paragraphs[0].Runs[0].Text = "edited";
        doc.Slides[1].Notes.NotesText = "new";

        for (var i = 0; i < 2; i++)
        {
            var bytes = await SaveAsync(doc, openXmlEngine);
            await using var again = await LoadAsync(bytes);
            again.Slides[0].Notes.NotesText.ShouldBe("edited site");
            again.Slides[1].Notes.NotesText.ShouldBe("new");
            using var package = Sdk.Open(new MemoryStream(bytes), false);
            var notes = Slide(package, 0).Part.NotesSlidePart!;
            var id = (string)Xml(notes).Descendants(A + "hlinkClick").Single().Attribute(R + "id")!;
            notes.HyperlinkRelationships.Single(r => r.Id == id).Uri.OriginalString.ShouldBe("https://example.com/note");
        }

        doc.Slides[0].Notes.NotesText = "";
        await using var cleared = await LoadAsync(await SaveAsync(doc, openXmlEngine));
        cleared.Slides[0].Notes.NotesText.ShouldBeEmpty();
    }

    // ── 4. Links of slides from another deck ──────────────────────────────────

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MergedJumps_LeadToTheMergedCopies(bool openXmlEngine)
    {
        await using var source = await LoadAsync(await NestedDeckAsync());
        source.Slides[2].Shapes.AddTextBox(Inch, Inch, Inch, Inch, "Back").ClickAction = HyperlinkAction.ToSlide(1);
        source.Slides[2].Shapes.Last().Name = "Back";
        source.Slides[2].Shapes.AddTextBox(Inch, Inch, Inch, Inch, "Dead").ClickAction = HyperlinkAction.ToSlide(9);
        source.Slides[2].Shapes.Last().Name = "Dead";
        source.Masters[0].Shapes.AddTextBox(Inch, Inch, Inch, Inch, "Home").ClickAction = HyperlinkAction.ToSlide(2);
        await using var target = await LoadAsync(await SampleAsync(PptxTestConstants.ShapesDeck), openXmlEngine);
        var count = target.Slides.Count;

        var merged = target.MergeSlidesFrom(source);

        merged[2].Shapes.Single(static s => s.Name == "Dead").ClickAction.ShouldBeNull();
        merged[0].Master.Shapes.Last().ClickAction!.TargetSlideNumber.ShouldBe(count + 2);
        for (var i = 0; i < 2; i++)
        {
            var bytes = await SaveAsync(target, openXmlEngine);
            TextLink(bytes, "CellJump", count).ShouldBe((Jump, "S3"));
            TextLink(bytes, "CellHover", count, "hlinkMouseOver").ShouldBe((Jump, "S3"));
            TextLink(bytes, "InnerText", count).ShouldBe((Jump, "S3"));
            using var package = Sdk.Open(new MemoryStream(bytes), false);
            Link(package, "InnerJump", count).Target.ShouldBe(Slide(package, count + 2).Part.Uri);
            Link(package, "Back", count + 2).Target.ShouldBe(Slide(package, count).Part.Uri);
        }

        source.Slides[2].Shapes.Single(static s => s.Name == "Back").ClickAction!.TargetSlideNumber.ShouldBe(1);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ClonedJumps_IntoAnotherDeck_AreRemoved_UnlessTheyLeadToTheirOwnSlide(bool openXmlEngine)
    {
        await using var source = await LoadAsync(await NestedDeckAsync());
        source.Slides[0].Shapes.AddTextBox(Inch, Inch, Inch, Inch, "Self").ClickAction = HyperlinkAction.ToSlide(1);
        source.Slides[0].Shapes.Last().Name = "Self";
        await using var target = await LoadAsync(await SampleAsync(PptxTestConstants.ShapesDeck), openXmlEngine);

        var added = target.Slides.AddClone(source.Slides[0]);
        var inserted = target.Slides.InsertClone(0, source.Slides[0]);

        foreach (var clone in (Slide[])[added, inserted])
        {
            clone.Shapes.Single(static s => s.Name == "Self").ClickAction!.TargetSlideNumber.ShouldBe(clone.SlideNumber);
            var bytes = await SaveAsync(target, openXmlEngine);
            TextLink(bytes, "CellJump", clone.SlideNumber - 1).ShouldBe((null, null));
            TextLink(bytes, "InnerText", clone.SlideNumber - 1).ShouldBe((null, null));
            TextLink(bytes, "CellSite", clone.SlideNumber - 1).Target.ShouldBe("https://example.com/loaded");
        }
    }

    // ── 5. Charts in groups ───────────────────────────────────────────────────

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ChartsInGroups_AreSaved(bool openXmlEngine)
    {
        await using var source = await LoadAsync(await SampleAsync(PptxTestConstants.ChartsDeck), openXmlEngine);
        var children = source.Slides[0].Shapes.AddGroup().Children;
        children.AddGroup().Children.AddChart(ChartType.Pie, Inch, Inch, Inch, Inch).Name = "Pie";

        for (var i = 0; i < 2; i++)
        {
            var bytes = await SaveAsync(source, openXmlEngine);
            ShouldHaveCharts(bytes, 0, ["Pie"]);

            // The chart is loaded now, and gets another one beside it.
            await using var doc = await LoadAsync(bytes, openXmlEngine);
            var group = doc.Slides[0].Shapes.OfType<GroupShape>().Last();
            group.Children.OfType<GroupShape>().Single().Children.OfType<ChartShape>().Single().Chart.Type.ShouldBe(ChartType.Pie);
            group.Children.AddChart(ChartType.Line, Inch, Inch, Inch, Inch).Name = "Line";
            _ = doc.Slides.AddClone(doc.Slides[0]);
            _ = await SaveAsync(doc, openXmlEngine);
            var both = await SaveAsync(doc, openXmlEngine);
            ShouldHaveCharts(both, 0, ["Pie", "Line"]);
            ShouldHaveCharts(both, doc.Slides.Count - 1, ["Pie", "Line"]);
        }

        static void ShouldHaveCharts(byte[] deck, int slide, string[] names)
        {
            using var package = Sdk.Open(new MemoryStream(deck), false);
            var (part, xml) = Slide(package, slide);
            var frames = xml.Descendants(P + "grpSp").First().Descendants(P + "graphicFrame").ToList();
            frames.Select(static f => (string)f.Descendants(P + "cNvPr").First().Attribute("name")!).ShouldBe(names);
            var charts = frames.Select(f => part.GetPartById((string)f.Descendants().Single(static e => e.Name.LocalName == "chart").Attribute(R + "id")!)).ToList();
            charts.ShouldAllBe(static c => c is ChartPart);
            charts.Select(static c => c.Uri).ShouldBeUnique();
        }
    }

    // ── 6. Links without a target, and shared ones ────────────────────────────

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task JumpToANumberThatDoesNotExist_IsNotSaved(bool openXmlEngine)
    {
        await using var doc = await LoadAsync(await SampleAsync(), openXmlEngine);
        foreach (var number in (int[])[0, -1, 99])
        {
            var box = doc.Slides[0].Shapes.AddTextBox(Inch, Inch, Inch, Inch, $"N{number}");
            box.Name = $"N{number}";
            box.ClickAction = HyperlinkAction.ToSlide(number);
            Text(doc, box.Name).Format.Hyperlink = RunHyperlink.ToSlide(number);
        }

        doc.Masters[0].Shapes.AddTextBox(Inch, Inch, Inch, Inch, "Master").ClickAction = HyperlinkAction.ToSlide(99);

        for (var i = 0; i < 2; i++)
        {
            var bytes = await SaveAsync(doc, openXmlEngine);
            using var package = Sdk.Open(new MemoryStream(bytes), false);
            Slide(package, 0).Xml.Descendants(A + "hlinkClick").ShouldBeEmpty();
            Slide(package, 0).Xml.Descendants(A + "t").Count(static t => t.Value.StartsWith('N')).ShouldBe(3);
            Xml(package.PresentationPart!.SlideMasterParts.First()).Descendants(A + "hlinkClick").ShouldBeEmpty();
        }

        doc.Slides[0].Shapes.Last().ClickAction!.TargetSlideNumber.ShouldBe(99); // the model is not changed by a save
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SharedLinks_AreSaved(bool openXmlEngine)
    {
        await using var doc = await LoadAsync(await NamedAsync(await SampleAsync()), openXmlEngine);
        var action = HyperlinkAction.ToUrl("https://example.com/shape");
        var link = RunHyperlink.ToSlide(3);
        foreach (var slide in doc.Slides.Take(2))
        {
            foreach (var name in (string[])["One", "Two"])
            {
                var box = slide.Shapes.AddTextBox(Inch, Inch, Inch, Inch, name);
                box.Name = name;
                box.ClickAction = action;
                Runs([box]).Single().Format.Hyperlink = link;
            }
        }

        for (var i = 0; i < 2; i++)
        {
            var bytes = await SaveAsync(doc, openXmlEngine);
            using var package = Sdk.Open(new MemoryStream(bytes), false);
            foreach (var slide in (int[])[0, 1])
            {
                foreach (var name in (string[])["One", "Two"])
                {
                    Link(package, name, slide).Target.ShouldBe(new Uri("https://example.com/shape"));
                    TextLink(bytes, name, slide).ShouldBe((Jump, "S3"));
                }
            }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ClearedTargets_LeadNowhere(bool openXmlEngine)
    {
        await using var source = await LoadAsync(await SampleAsync());
        foreach (var name in (string[])["One", "Two", "Three"])
        {
            var box = source.Slides[0].Shapes.AddTextBox(Inch, Inch, Inch, Inch, name);
            box.Name = name;
            box.ClickAction = HyperlinkAction.ToUrl($"https://example.com/shape/{name}");
            Text(source, name).Format.Hyperlink = RunHyperlink.ToUrl($"https://example.com/text/{name}");
        }

        await using var doc = await LoadAsync(await SaveAsync(source), openXmlEngine);
        doc.Slides[0].FindShapeByName("One")!.ClickAction!.Url = null;
        Text(doc, "One").Format.Hyperlink!.Url = null;
        for (var i = 0; i < 2; i++)
        {
            var bytes = await SaveAsync(doc, openXmlEngine);
            using var package = Sdk.Open(new MemoryStream(bytes), false);
            Link(package, "One").Target.ShouldBeNull();
            TextLink(bytes, "One").Target.ShouldBeNull();
            Link(package, "Two").Target.ShouldBe(new Uri("https://example.com/shape/Two"));
            TextLink(bytes, "Three").Target.ShouldBe("https://example.com/text/Three");
        }

        Text(doc, "One").Format.Hyperlink!.Url = "https://example.com/again";
        TextLink(await SaveAsync(doc, openXmlEngine), "One").Target.ShouldBe("https://example.com/again");
    }

    // ── 7. Shape types ────────────────────────────────────────────────────────

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EveryShapeType_IsSavedAndReadBack(bool openXmlEngine)
    {
        // Custom geometry has no preset name.
        var types = Enum.GetValues<AutoShapeType>().Where(static t => t != AutoShapeType.Custom).ToList();
        await using var doc = await LoadAsync(await SampleAsync(), openXmlEngine);
        var slide = doc.Slides.AddBlank(doc.Slides[0].Layout);
        foreach (var type in types)
            _ = slide.Shapes.AddShape(type, Inch, Inch, Inch, Inch);

        var bytes = await SaveAsync(doc, openXmlEngine);

        using var package = Sdk.Open(new MemoryStream(bytes), false);
        Slide(package, doc.Slides.Count - 1).Xml.Descendants(A + "prstGeom").Select(static e => (string)e.Attribute("prst")!).ShouldBeUnique();
        await using var again = await LoadAsync(bytes);
        again.Slides[^1].Shapes.OfType<AutoShape>().Select(static s => s.ShapeType).ShouldBe(types);
    }

    // ── 8. Text of a shape without a text body ────────────────────────────────

    [Fact]
    public async Task SdkSave_WritesTextAddedToAShapeWithoutATextBody()
    {
        var deck = await DeckAsync($"""<x xmlns:p="{P}" xmlns:a="{A}">{Box(100, "Changed")}{Box(101, "Moved")}</x>""");
        await using var doc = await LoadAsync(deck, true);
        ((AutoShape)doc.Slides[0].FindShapeByName("Changed")!).Text = "Added";
        doc.Slides[0].FindShapeByName("Moved")!.X = Inch;

        using var package = Sdk.Open(new MemoryStream(await SaveAsync(doc, true)), false);

        var shapes = Slide(package, 0).Xml.Descendants(P + "sp").TakeLast(2).ToList();
        shapes[0].Descendants(A + "t").Single().Value.ShouldBe("Added");
        shapes[1].Element(P + "txBody").ShouldBeNull();
    }

    // ── 9. Settings of the presentation ───────────────────────────────────────

    [Fact]
    public async Task SdkSave_WithAPassword_EncryptsTheFile()
    {
        await using var doc = await LoadAsync(await SampleAsync(), true);
        using var ms = new MemoryStream();
        await Processor.SaveAsync(doc, ms, new SaveOptions { UseOpenXmlEngine = true, Password = "secret" }, TestContext.Current.CancellationToken);

        _ = await Should.ThrowAsync<PptxEncryptedException>(() => Processor.LoadAsync(ms.ToArray(), null, TestContext.Current.CancellationToken));
        await using var again = await Processor.LoadAsync(ms.ToArray(), new OpenOptions { Password = "secret" }, TestContext.Current.CancellationToken);
        again.Slides.Count.ShouldBe(doc.Slides.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SettingsOfThePresentation_AreSaved(bool openXmlEngine)
    {
        await using var doc = await LoadAsync(await SampleAsync(), openXmlEngine);
        doc.Properties.Title = "New title";
        doc.Properties.Company = "Company";
        doc.SlideSize = SlideSize.A4Landscape;
        _ = doc.Sections.Add("First", [doc.Slides[0].SlideId]);
        _ = doc.Sections.Add("Rest", doc.Slides.Skip(1).Select(static s => s.SlideId));
        doc.SlideShow.Loop = true;
        doc.SlideShow.PenColorHex = "FF0000";
        doc.Protection.SetWriteProtection("secret");

        _ = await SaveAsync(doc, openXmlEngine);
        await using var again = await LoadAsync(await SaveAsync(doc, openXmlEngine), openXmlEngine);
        again.Properties.Title.ShouldBe("New title");
        again.SlideSize.ShouldBe(SlideSize.A4Landscape);
        again.Sections.Select(static s => (s.Name, s.SlideIds.Count)).ShouldBe([("First", 1), ("Rest", doc.Slides.Count - 1)]);
        again.SlideShow.Loop.ShouldBeTrue();
        again.SlideShow.PenColorHex.ShouldBe("FF0000");
        again.Protection.CheckWriteProtection("secret").ShouldBeTrue();

        again.Properties.Title = null;
        again.Sections.Clear();
        again.SlideShow.Loop = false;
        again.SlideShow.PenColorHex = null;
        again.Protection.RemoveWriteProtection();
        await using var last = await LoadAsync(await SaveAsync(again, openXmlEngine));
        last.Properties.Title.ShouldBeNull();
        last.Sections.ShouldBeEmpty();
        last.SlideShow.Loop.ShouldBeFalse();
        last.SlideShow.PenColorHex.ShouldBeNull();
        last.Protection.IsWriteProtected.ShouldBeFalse();
    }

    [Fact]
    public async Task SdkSave_LeavesUneditedSettingsAsLoaded()
    {
        await using var source = await LoadAsync(await SampleAsync(), true);
        var original = await SaveAsync(source, true);
        await using var doc = await LoadAsync(original, true);

        using var before = Sdk.Open(new MemoryStream(original), false);
        using var after = Sdk.Open(new MemoryStream(await SaveAsync(doc, true)), false);

        foreach (var part in (string[])["/ppt/presentation.xml", "/ppt/presProps.xml", "/docProps/core.xml", "/docProps/app.xml"])
            XNode.DeepEquals(Part(before, part), Part(after, part)).ShouldBeTrue(part);

        static XElement? Part(Sdk package, string uri) =>
            package.GetAllParts().FirstOrDefault(p => p.Uri.OriginalString == uri) is { } part ? Xml(part) : null;
    }
}
