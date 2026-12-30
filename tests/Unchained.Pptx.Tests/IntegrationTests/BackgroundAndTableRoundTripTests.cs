using System.IO.Compression;
using System.Xml.Linq;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Validation;
using Shouldly;
using System.Net.Mime;
using Unchained.Drawing;
using Unchained.Drawing.Encoders;
using Unchained.Ooxml;
using Unchained.Ooxml.Drawing;
using Unchained.Pptx.Engine;
using Unchained.Pptx.Models;
using Unchained.Pptx.Shapes;
using Unchained.Pptx.Tests.Shared;
using Xunit;
using SaveOptions = Unchained.Pptx.Models.SaveOptions;

namespace Unchained.Pptx.Tests.IntegrationTests;

/// <summary>
///     Slide backgrounds and tables survive load → save: preserved XML is copied while the model is
///     unchanged, and an edit through the API wins.
/// </summary>
public sealed class BackgroundAndTableRoundTripTests : PptxTestBase
{
    private const string Slide1 = "ppt/slides/slide1.xml";
    private const string StylesPart = "ppt/tableStyles.xml";
    private const string CustomStyleId = "{11111111-2222-3333-4444-555555555555}";

    private static readonly XNamespace A = PptxTestConstants.DrawingMlNamespace;
    private static readonly XNamespace P = PptxTestConstants.PresentationMlNamespace;
    private static readonly XNamespace R = PptxTestConstants.RelationshipsNamespace;

    private static readonly string Namespaces = $"xmlns:a=\"{A}\" xmlns:p=\"{P}\" xmlns:r=\"{R}\"";

    public static TheoryData<string> Backgrounds =>
    [
        """<p:bg><p:bgRef idx="1002"><a:schemeClr val="accent2"><a:tint val="50000"/></a:schemeClr></p:bgRef></p:bg>""",
        """<p:bg bwMode="gray"><p:bgPr shadeToTitle="1"><a:gradFill rotWithShape="1"><a:gsLst><a:gs pos="0"><a:schemeClr val="bg1"/></a:gs><a:gs pos="100000"><a:srgbClr val="0000FF"/></a:gs></a:gsLst><a:path path="circle"/></a:gradFill><a:effectLst><a:softEdge rad="12700"/></a:effectLst></p:bgPr></p:bg>""",
        """<p:bg><p:bgPr><a:noFill/><a:effectLst/></p:bgPr></p:bg>"""
    ];

    // ── Backgrounds ───────────────────────────────────────────────────────────

    [Theory, MemberData(nameof(Backgrounds))]
    public async Task LoadedBackground_IsKept_ThroughSaveTwiceAndClones(string background)
    {
        var expected = Fragment(background);
        await using var doc = await LoadAsync(await DeckWithBackgroundAsync(expected));
        _ = doc.Slides.AddClone(doc.Slides[0]);

        _ = await SaveAsync(doc);
        var saved = await SaveAsync(doc);

        ShouldBeXml(Background(saved, Slide1), expected);
        ShouldBeXml(Background(saved, PptxTestConstants.Slide2Part), expected);

        await using var other = PptxFixtures.WithSlides(1);
        _ = other.Slides.AddClone(doc.Slides[0]);
        ShouldBeXml(Background(await SaveAsync(other), PptxTestConstants.Slide2Part), expected);
    }

    [Fact]
    public async Task SampleBackground_IsParsedAndKept()
    {
        await using var doc = await LoadAsync(await SampleAsync("sld-background.pptx"));
        doc.Slides[1].Background.Fill.Solid!.Color.ShouldBe(ColorSpec.FromRgb(255, 0, 0));

        var saved = await SaveAsync(doc);

        Background(saved, Slide1).ShouldBeNull();
        Background(saved, PptxTestConstants.Slide2Part)!.Descendants(A + "srgbClr").Single().Attribute("val")!.Value.ShouldBe("FF0000");
    }

    [Fact]
    public async Task EditedBackground_Wins_AndKeepsWhatWasNotEdited()
    {
        var bytes = await DeckWithBackgroundAsync(Fragment(Backgrounds.Select(static row => (string)row.Data).ElementAt(1)));
        await using var doc = await LoadAsync(bytes);
        _ = doc.Slides[0].Background.Fill.SetSolid(ColorSpec.FromRgb(1, 2, 3));

        var bg = Background(await SaveAsync(doc), Slide1)!;

        bg.Attribute("bwMode")!.Value.ShouldBe("gray");
        var properties = bg.Element(P + "bgPr")!;
        properties.Attribute("shadeToTitle")!.Value.ShouldBe("1");
        properties.Elements().Select(static e => e.Name.LocalName).ShouldBe(["solidFill", "effectLst"]);
        properties.Descendants(A + "softEdge").ShouldNotBeEmpty();

        doc.Slides[0].Background.Fill.SetNone();
        Background(await SaveAsync(doc), Slide1).ShouldBeNull();
    }

    [Fact]
    public async Task FillSetOverThemeReference_ReplacesIt()
    {
        var bytes = await DeckWithBackgroundAsync(Fragment(Backgrounds.Select(static row => (string)row.Data).First()));
        await using var doc = await LoadAsync(bytes);
        _ = doc.Slides[0].Background.Fill.SetSolid(ColorSpec.FromRgb(1, 2, 3));

        var bg = Background(await SaveAsync(doc), Slide1)!;

        bg.Elements().Single().Name.ShouldBe(P + "bgPr");
        bg.Descendants(A + "srgbClr").Single().Attribute("val")!.Value.ShouldBe("010203");
    }

    [Fact]
    public async Task BackgroundSetOnNewSlide_IsWritten()
    {
        await using var doc = PptxFixtures.WithSlides(1);
        _ = doc.Slides[0].Background.Fill.SetSolid(ColorSpec.FromRgb(1, 2, 3));

        var saved = await SaveAsync(doc);

        Part(saved, Slide1).Element(P + "cSld")!.Elements().First().Name.ShouldBe(P + "bg");
        await using var reloaded = await LoadAsync(saved);
        reloaded.Slides[0].Background.Fill.Solid!.Color.ShouldBe(ColorSpec.FromRgb(1, 2, 3));
    }

    [Fact]
    public async Task PictureBackground_KeepsItsImage_ThroughReloadClonesAndRemoveUnused()
    {
        var data = PngEncoder.Encode(new RasterBuffer(3, 3));
        await using var created = PptxFixtures.WithSlides(1);
        var fill = created.Slides[0].Background.Fill;
        fill.Type = FillType.Picture;
        fill.Picture = new PictureFill { Image = created.Media.AddImage(data, MediaTypeNames.Image.Png) };

        // Settings the model does not carry, and a second relationship the writer cannot keep.
        var bytes = Patch(
            await SaveAsync(created),
            Slide1,
            static xml =>
            {
                var blip = xml.Descendants(A + "blip").Single();
                blip.Add(Fragment($"<a:extLst><a:ext uri=\"svg\"><a:hlinkClick r:id=\"{blip.Attribute(R + "embed")!.Value}\"/></a:ext></a:extLst>"));
                blip.AddAfterSelf(Fragment("""<a:srcRect l="10000"/>"""));
            }
        );
        await using var doc = await LoadAsync(bytes);
        doc.Media.RemoveUnused(doc.Slides).ShouldBe(0);
        _ = doc.Slides.AddClone(doc.Slides[0]);
        await using var other = PptxFixtures.WithSlides(1);
        _ = other.Media.AddImage(PngEncoder.Encode(new RasterBuffer(5, 5)), MediaTypeNames.Image.Png);
        _ = other.Slides.AddClone(doc.Slides[0]);

        _ = await SaveAsync(doc);
        var saved = await SaveAsync(doc);

        ShouldShowImage(saved, "slide1.xml", data);
        ShouldShowImage(saved, "slide2.xml", data);
        ShouldShowImage(await SaveAsync(other), "slide2.xml", data);
        Background(saved, Slide1)!.Descendants(A + "srcRect").Single().Attribute("l")!.Value.ShouldBe("10000");
        Background(saved, Slide1)!.Descendants(A + "hlinkClick").ShouldBeEmpty();
    }

    [Fact]
    public async Task MasterBackground_IsInherited_AndFollowsASlideIntoAnotherDeck()
    {
        var master = Fragment("""<p:bg><p:bgPr><a:solidFill><a:schemeClr val="tx2"/></a:solidFill><a:effectLst/></p:bgPr></p:bg>""");
        await using var blank = PptxFixtures.WithSlides(1);
        var bytes = Patch(await SaveAsync(blank), PptxTestConstants.SlideMaster1Part, xml => xml.Element(P + "cSld")!.AddFirst(master));
        await using var doc = await LoadAsync(bytes);

        doc.Slides[0].ResolveBackgroundFill()!.Solid!.Color.ShouldBe(ColorSpec.FromTheme(ThemeColorSlot.Dark2));

        await using var other = PptxFixtures.WithSlides(1);
        _ = other.Slides.AddClone(doc.Slides[0]);
        ShouldBeXml(Background(await SaveAsync(other), other.Masters[1].PartUri.TrimStart('/')), master);
    }

    [Fact]
    public async Task ThemeReferenceBackground_StopsInheritance()
    {
        await using var doc = await LoadAsync(await DeckWithBackgroundAsync(Fragment(Backgrounds.Select(static row => (string)row.Data).First())));
        _ = doc.Slides[0].Master.Background.Fill.SetSolid(ColorSpec.FromRgb(0, 0, 0));

        doc.Slides[0].ResolveBackgroundFill().ShouldBeNull();
    }

    // ── Tables ────────────────────────────────────────────────────────────────

    [Fact]
    public async Task SampleTable_KeepsCellPropertiesAndTableStyles()
    {
        var original = await SampleAsync(PptxTestConstants.TableCellsDeck);
        await using var doc = await LoadAsync(original);

        _ = await SaveAsync(doc);
        var saved = await SaveAsync(doc);

        foreach (var slide in (string[])[Slide1, PptxTestConstants.Slide2Part, "ppt/slides/slide3.xml"])
        {
            foreach (var name in (XName[])[A + "tblPr", A + "tcPr"])
                Elements(saved, slide, name).ShouldBe(Elements(original, slide, name));
        }

        Part(saved, StylesPart).ToString().ShouldBe(Part(original, StylesPart).ToString());
        Part(saved, PptxTestConstants.PresentationRelationshipsPart).Elements()
            .Count(static e => e.Attribute("Target")!.Value.EndsWith("tableStyles.xml", StringComparison.Ordinal))
            .ShouldBe(1);
    }

    [Fact]
    public async Task LoadedTable_IsKept_ThroughSaveTwiceAndClones()
    {
        var bytes = await DeckWithRichTableAsync();
        var expected = Part(bytes, Slide1).Descendants(A + "tbl").Single();
        await using var doc = await LoadAsync(bytes);
        _ = doc.Slides.AddClone(doc.Slides[0]);

        _ = await SaveAsync(doc);
        var saved = await SaveAsync(doc);

        ShouldBeSameTable(saved, Slide1, expected);
        ShouldBeSameTable(saved, PptxTestConstants.Slide2Part, expected);
    }

    [Fact]
    public async Task EditedTable_Wins_AndKeepsWhatWasNotEdited()
    {
        await using var doc = await LoadAsync(await DeckWithRichTableAsync());
        var table = Table(doc);
        table.HasHeaderRow = false;
        table.HasBandedColumns = true;
        table[0, 0].LeftBorder.SetSolid(ColorSpec.FromRgb(9, 9, 9), 3);
        table[0, 0].RightBorder.SetNone();
        _ = table[0, 0].Fill.SetSolid(ColorSpec.FromRgb(8, 8, 8));
        table[1, 1].Fill.SetNone();

        var tbl = Part(await SaveAsync(doc), Slide1).Descendants(A + "tbl").Single();

        var tblPr = tbl.Element(A + "tblPr")!;
        (tblPr.Attribute("firstRow")!.Value, tblPr.Attribute("bandCol")!.Value, tblPr.Attribute("rtl")!.Value).ShouldBe(("0", "1", "0"));
        tblPr.Element(A + "tableStyleId")!.Value.ShouldBe(CustomStyleId);

        var tcPr = tbl.Descendants(A + "tcPr").First();
        tcPr.Elements().Select(static e => e.Name.LocalName)
            .ShouldBe(["lnL", "lnR", "lnT", "lnTlToBr", "cell3D", "solidFill"]);
        tcPr.Element(A + "lnL")!.Attribute("w")!.Value.ShouldBe("38100");
        tcPr.Element(A + "lnL")!.Descendants(A + "srgbClr").Single().Attribute("val")!.Value.ShouldBe("090909");
        tcPr.Element(A + "lnR")!.Element(A + "noFill").ShouldNotBeNull();
        tcPr.Element(A + "lnT")!.Attribute("cmpd")!.Value.ShouldBe("dbl");
        tcPr.Attribute("marL")!.Value.ShouldBe("182880");
        tbl.Descendants(A + "tcPr").Last().Element(A + "noFill").ShouldNotBeNull();
    }

    [Fact]
    public async Task FillAndBorderSetToNone_OverrideTheTableStyle()
    {
        await using var doc = await LoadAsync(await SampleAsync(PptxTestConstants.TableCellsDeck));
        var cell = Table(doc)[0, 0];
        cell.Fill.SetNone();
        cell.TopBorder.SetNone();

        var tcPr = Part(await SaveAsync(doc), Slide1).Descendants(A + "tc").First().Element(A + "tcPr")!;

        tcPr.Element(A + "noFill").ShouldNotBeNull();
        tcPr.Element(A + "lnT")!.Element(A + "noFill").ShouldNotBeNull();
    }

    [Fact]
    public async Task InsertedAndRemovedRowsAndColumns_KeepPreservedDataWithItsCell()
    {
        await using var doc = await LoadAsync(await DeckWithRichTableAsync());
        var grid = Table(doc).Grid;
        grid.InsertRow(0, new Emu(100));
        grid.InsertColumn(0, new Emu(200));
        grid.RemoveColumn(2);

        var tbl = Part(await SaveAsync(doc), Slide1).Descendants(A + "tbl").Single();

        var columns = tbl.Element(A + "tblGrid")!.Elements().ToList();
        columns.Select(static c => c.Element(A + "extLst")?.Element(A + "ext")!.Attribute("uri")!.Value).ShouldBe([null, "col0"]);
        var rows = tbl.Elements(A + "tr").ToList();
        rows.Select(static r => r.Element(A + "extLst")?.Element(A + "ext")!.Attribute("uri")!.Value).ShouldBe([null, "row0", "row1"]);
        rows[1].Elements(A + "tc").Last().Element(A + "tcPr")!.Attribute("marL")!.Value.ShouldBe("182880");
        // New cells of a styled table carry no fill, so the style shows through them.
        rows[0].Descendants(A + "noFill").ShouldBeEmpty();
    }

    [Fact]
    public async Task BordersAndPictureFillSetOnNewTable_AreWritten()
    {
        var data = PngEncoder.Encode(new RasterBuffer(3, 3));
        await using var doc = PptxFixtures.WithSlides(1);
        var table = doc.Slides[0].Shapes.AddTable(new Emu(0), new Emu(0), [new Emu(100), new Emu(100)], [new Emu(100)]);
        table[0, 0].TopBorder.SetSolid(ColorSpec.FromRgb(1, 2, 3));
        table[0, 0].BottomBorder.SetSolid(ColorSpec.FromRgb(4, 5, 6), 2);
        table[1, 0].Fill.Type = FillType.Picture;
        table[1, 0].Fill.Picture = new PictureFill { Image = doc.Media.AddImage(data, MediaTypeNames.Image.Png) };

        var saved = await SaveAsync(doc);

        var cells = Part(saved, Slide1).Descendants(A + "tcPr").ToList();
        cells[0].Elements().Select(static e => e.Name.LocalName).ShouldBe(["lnT", "lnB", "noFill"]);
        ShouldShowImage(saved, "slide1.xml", data);

        await using var reloaded = await LoadAsync(saved);
        Table(reloaded)[0, 0].BottomBorder.WidthPoints.ShouldBe(2);
        _ = reloaded.Slides.AddClone(reloaded.Slides[0]);
        await using var other = PptxFixtures.WithSlides(1);
        _ = other.Slides.AddClone(reloaded.Slides[0]);
        ShouldShowImage(await SaveAsync(reloaded), "slide2.xml", data);
        ShouldShowImage(await SaveAsync(other), "slide2.xml", data);
    }

    [Fact]
    public async Task CustomTableStyle_FollowsASlideIntoAnotherDeck_Once()
    {
        await using var doc = await LoadAsync(await DeckWithRichTableAsync());
        await using var blank = PptxFixtures.WithSlides(1);
        _ = blank.Slides.AddClone(doc.Slides[0]);

        var first = await SaveAsync(blank);
        await using var loadedTarget = await LoadAsync(await SampleAsync(PptxTestConstants.TableCellsDeck));
        _ = loadedTarget.Slides.AddClone(doc.Slides[0]);
        _ = loadedTarget.Slides.AddClone(doc.Slides[0]);
        var second = await SaveAsync(loadedTarget);

        foreach (var saved in (byte[][])[first, second])
        {
            Part(saved, StylesPart).Elements(A + "tblStyle").Count(static s => s.Attribute("styleId")!.Value == CustomStyleId).ShouldBe(1);
            await using var reloaded = await LoadAsync(saved);
            var again = await SaveAsync(reloaded);
            Part(again, StylesPart).ToString().ShouldBe(Part(saved, StylesPart).ToString());
        }
    }

    [Theory, InlineData(true), InlineData(false)]
    public async Task SdkSave_BringsTheStyleOfAClonedTable(bool hasStyles)
    {
        await using var source = await LoadAsync(await DeckWithRichTableAsync());
        var deck = await SaveAsync(PptxFixtures.WithSlides(1));
        if (hasStyles)
            deck = AddTableStyles(deck, $"""<a:tblStyleLst xmlns:a="{A}" def="{CustomStyleId}"><a:tblStyle styleId="{CustomStyleId.Replace('1', '9')}" styleName="Other"/></a:tblStyleLst>""");
        await using var target = await Processor.LoadAsync(deck, new OpenOptions { UseOpenXmlEngine = true }, TestContext.Current.CancellationToken);
        _ = target.Slides.AddClone(source.Slides[0]);

        var saved = await SaveAsync(target, new SaveOptions { UseOpenXmlEngine = true });

        Part(saved, StylesPart).Elements(A + "tblStyle").Select(static s => s.Attribute("styleName")!.Value).ShouldBe(hasStyles ? ["Other", "Mine"] : ["Mine"]);
        await using var reloaded = await LoadAsync(saved);
        reloaded.Slides[1].Shapes.OfType<TableShape>().Single().StyleDefinition.ShouldNotBeNull();
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private static TableShape Table(PresentationDocument doc) => doc.Slides[0].Shapes.OfType<TableShape>().Single();

    // A 2×2 table with everything the model does not carry, referring to a custom table style.
    private async Task<byte[]> DeckWithRichTableAsync()
    {
        await using var doc = PptxFixtures.WithSlides(1);
        _ = doc.Slides[0].Shapes.AddTable(new Emu(0), new Emu(0), [new Emu(100), new Emu(100)], [new Emu(100), new Emu(100)]);

        static string Ext(string uri) => $"<a:extLst><a:ext uri=\"{uri}\"/></a:extLst>";
        const string text = "<a:txBody><a:bodyPr/><a:lstStyle/><a:p/></a:txBody>";
        var rich = $"""
                    <a:tc>{text}<a:tcPr marL="182880" marR="1" marT="2" marB="3" vert="vert" anchor="ctr" anchorCtr="1" horzOverflow="overflow">
                    <a:lnL w="12700" cap="flat" cmpd="sng" algn="ctr"><a:solidFill><a:schemeClr val="tx1"/></a:solidFill><a:prstDash val="solid"/><a:round/></a:lnL>
                    <a:lnR w="12700"><a:solidFill><a:srgbClr val="FF0000"/></a:solidFill></a:lnR>
                    <a:lnT w="25400" cmpd="dbl"><a:solidFill><a:prstClr val="green"/></a:solidFill></a:lnT>
                    <a:lnTlToBr w="6350"><a:solidFill><a:srgbClr val="00FF00"/></a:solidFill></a:lnTlToBr>
                    <a:cell3D><a:bevel/></a:cell3D></a:tcPr>{Ext("tc00")}</a:tc>
                    """;
        var tbl = Fragment(
            $"""
             <a:tbl><a:tblPr rtl="0" firstRow="1"><a:tableStyleId>{CustomStyleId}</a:tableStyleId></a:tblPr>
             <a:tblGrid><a:gridCol w="100">{Ext("col0")}</a:gridCol><a:gridCol w="100">{Ext("col1")}</a:gridCol></a:tblGrid>
             <a:tr h="100">{rich}<a:tc>{text}<a:tcPr/></a:tc>{Ext("row0")}</a:tr>
             <a:tr h="100"><a:tc>{text}</a:tc><a:tc>{text}<a:tcPr><a:solidFill><a:schemeClr val="bg2"/></a:solidFill></a:tcPr></a:tc>{Ext("row1")}</a:tr>
             </a:tbl>
             """
        );

        var bytes = Patch(await SaveAsync(doc), Slide1, xml => xml.Descendants(A + "tbl").Single().ReplaceWith(tbl));
        var styles = $"""<a:tblStyleLst xmlns:a="{A}" def="{CustomStyleId}"><a:tblStyle styleId="{CustomStyleId}" styleName="Mine"/></a:tblStyleLst>""";
        return AddTableStyles(bytes, styles);
    }

    private static byte[] AddTableStyles(byte[] pptx, string styles)
    {
        using var stream = Copy(pptx);
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Update, true))
        {
            using var writer = new StreamWriter(zip.CreateEntry(StylesPart).Open());
            writer.Write(styles);
        }

        var withPart = Patch(
            stream.ToArray(),
            PptxTestConstants.ContentTypesPart,
            static xml => xml.Add(
                new XElement(
                    xml.Name.Namespace + "Override",
                    new XAttribute("PartName", "/" + StylesPart),
                    new XAttribute("ContentType", "application/vnd.openxmlformats-officedocument.presentationml.tableStyles+xml")
                )
            )
        );
        return Patch(
            withPart,
            PptxTestConstants.PresentationRelationshipsPart,
            static xml => xml.Add(
                new XElement(
                    xml.Name.Namespace + "Relationship",
                    new XAttribute("Id", "rId999"),
                    new XAttribute("Type", R.NamespaceName + "/tableStyles"),
                    new XAttribute("Target", "tableStyles.xml")
                )
            )
        );
    }

    private async Task<byte[]> DeckWithBackgroundAsync(XElement background)
    {
        await using var doc = PptxFixtures.WithSlides(1);
        return Patch(await SaveAsync(doc), Slide1, xml => xml.Element(P + "cSld")!.AddFirst(background));
    }

    private Task<PresentationDocument> LoadAsync(byte[] bytes) =>
        Processor.LoadAsync(bytes, cancellationToken: TestContext.Current.CancellationToken);

    private static Task<byte[]> SampleAsync(string name) =>
        File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "TestFiles", "python-pptx", name), TestContext.Current.CancellationToken);

    // Every saved deck must pass the schema validator and have unique relationship ids.
    private async Task<byte[]> SaveAsync(PresentationDocument doc, SaveOptions? options = null)
    {
        using var ms = new MemoryStream();
        await Processor.SaveAsync(doc, ms, options, cancellationToken: TestContext.Current.CancellationToken);
        var bytes = ms.ToArray();

        using var package = DocumentFormat.OpenXml.Packaging.PresentationDocument.Open(new MemoryStream(bytes), false);
        var errors = new OpenXmlValidator(FileFormatVersions.Office2016).Validate(package, TestContext.Current.CancellationToken)
            .Select(static e => $"{e.Part?.Uri}{e.Path?.XPath}: {e.Description}")
            .ToList();
        errors.ShouldBeEmpty(string.Join("\n", errors));
        return bytes;
    }

    private static XElement Fragment(string xml) =>
        XElement.Parse($"<x {Namespaces}>{xml}</x>").Elements().Single();

    private static MemoryStream Copy(byte[] bytes)
    {
        var stream = new MemoryStream();
        stream.Write(bytes);
        stream.Position = 0;
        return stream;
    }

    private static XElement Part(byte[] pptx, string name)
    {
        using var zip = new ZipArchive(Copy(pptx), ZipArchiveMode.Read);
        using var stream = zip.GetEntry(name)!.Open();
        return XElement.Load(stream);
    }

    private static byte[] Patch(byte[] pptx, string name, Action<XElement> change)
    {
        var xml = Part(pptx, name);
        change(xml);
        using var stream = Copy(pptx);
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Update, true))
        {
            zip.GetEntry(name)!.Delete();
            using var entry = zip.CreateEntry(name).Open();
            xml.Save(entry);
        }

        return stream.ToArray();
    }

    private static XElement? Background(byte[] pptx, string part) =>
        Part(pptx, part).Element(P + "cSld")!.Element(P + "bg");

    private static List<string> Elements(byte[] pptx, string part, XName name) =>
        Part(pptx, part).Descendants(name).Select(static e => Normalize(e).ToString()).ToList();

    // Namespace declarations depend on where an element was cut from, not on what it says.
    private static XElement Normalize(XElement element)
    {
        var copy = new XElement(element);
        copy.DescendantsAndSelf().Attributes().Where(static a => a.IsNamespaceDeclaration).Remove();
        return copy;
    }

    private static void ShouldBeXml(XElement? actual, XElement expected) =>
        Normalize(actual.ShouldNotBeNull()).ToString().ShouldBe(Normalize(expected).ToString());

    // Cell text is written by the text writer, so it is left out of the comparison.
    private static void ShouldBeSameTable(byte[] pptx, string part, XElement expected)
    {
        var actual = Part(pptx, part).Descendants(A + "tbl").Single();
        var wanted = new XElement(expected);
        actual.Descendants(A + "txBody").Remove();
        wanted.Descendants(A + "txBody").Remove();
        ShouldBeXml(actual, wanted);
    }

    // Every blip of the slide points at a part holding the expected image.
    private static void ShouldShowImage(byte[] pptx, string slide, byte[] data)
    {
        var id = Part(pptx, $"ppt/slides/{slide}").Descendants(A + "blip").Single().Attribute(R + "embed")!.Value;
        var target = Part(pptx, $"ppt/slides/_rels/{slide}.rels").Elements()
            .Single(e => e.Attribute("Id")!.Value == id)
            .Attribute("Target")!.Value;
        using var zip = new ZipArchive(Copy(pptx), ZipArchiveMode.Read);
        using var stream = zip.GetEntry(new Uri(new Uri($"http://x/ppt/slides/{slide}"), target).AbsolutePath.TrimStart('/'))!.Open();
        using var image = new MemoryStream();
        stream.CopyTo(image);
        image.ToArray().ShouldBe(data);
    }
}
