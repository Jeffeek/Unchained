using System.IO.Compression;
using System.Xml.Linq;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Validation;
using Shouldly;
using Unchained.Ooxml;
using Unchained.Ooxml.Drawing;
using Unchained.Ooxml.Text;
using Unchained.Pptx.Engine;
using Unchained.Pptx.Shapes;
using Unchained.Pptx.Tests.Shared;
using Xunit;

namespace Unchained.Pptx.Tests.IntegrationTests;

/// <summary>
///     A re-saved deck keeps the placeholder references and text formatting it was loaded with,
///     and still takes every edit made through the model.
/// </summary>
public sealed class TextAndPlaceholderPreservationTests : PptxTestBase
{
    private const string SlidePart = "ppt/slides/slide1.xml";
    private const string SlideRels = "ppt/slides/_rels/slide1.xml.rels";

    private static readonly XNamespace P = "http://schemas.openxmlformats.org/presentationml/2006/main";
    private static readonly XNamespace A = "http://schemas.openxmlformats.org/drawingml/2006/main";
    private static readonly XNamespace R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";

    private const string RichBody =
        """
        <p:txBody>
          <a:bodyPr rot="60000" spcFirstLastPara="1" vert="eaVert" wrap="square" lIns="12700" tIns="25400" numCol="2" spcCol="100" rtlCol="0">
            <a:prstTxWarp prst="textWave1"><a:avLst><a:gd name="adj1" fmla="val 12500"/></a:avLst></a:prstTxWarp>
            <a:normAutofit fontScale="70000" lnSpcReduction="10000"/>
            <a:scene3d><a:camera prst="orthographicFront"/><a:lightRig rig="threePt" dir="t"/></a:scene3d>
          </a:bodyPr>
          <a:lstStyle><a:lvl1pPr algn="r"><a:defRPr sz="4000"/></a:lvl1pPr></a:lstStyle>
          <a:p>
            <a:pPr lvl="1" defTabSz="457200" eaLnBrk="0">
              <a:spcBef><a:spcPct val="20000"/></a:spcBef>
              <a:buFont typeface="Wingdings" pitchFamily="2" charset="2"/>
              <a:tabLst><a:tab pos="914400" algn="l"/></a:tabLst>
            </a:pPr>
            <a:r>
              <a:rPr lang="de-DE" kern="1200" err="1">
                <a:gradFill><a:gsLst><a:gs pos="0"><a:schemeClr val="accent1"/></a:gs><a:gs pos="100000"><a:schemeClr val="accent2"/></a:gs></a:gsLst></a:gradFill>
                <a:highlight><a:srgbClr val="FFFF00"/></a:highlight>
                <a:latin typeface="Arial" pitchFamily="34" charset="0"/>
                <a:sym typeface="Wingdings"/>
              </a:rPr>
              <a:t>Hello World</a:t>
            </a:r>
            <a:br><a:rPr lang="de-DE" sz="900"/></a:br>
            <a:fld id="{11111111-2222-3333-4444-555555555555}" type="datetime4"><a:rPr lang="en-GB"/><a:pPr/><a:t>1 May 2026</a:t></a:fld>
            <a:r><a:t>bare</a:t></a:r>
            <a:endParaRPr lang="de-DE" sz="3200"/>
          </a:p>
          <a:p/>
        </p:txBody>
        """;

    private static string TextShape(string nvPr, string txBody, int id = 2) =>
        $"""
         <p:sp>
           <p:nvSpPr><p:cNvPr id="{id}" name="Text {id}"/><p:cNvSpPr/>{nvPr}</p:nvSpPr>
           <p:spPr><a:xfrm><a:off x="0" y="0"/><a:ext cx="100" cy="100"/></a:xfrm></p:spPr>
           {txBody}
         </p:sp>
         """;

    private static XElement Fragment(string xml) =>
        XElement.Parse($"""<p:spTree xmlns:p="{P}" xmlns:a="{A}" xmlns:r="{R}">{xml}</p:spTree>""");

    // Puts the given shapes, written as PowerPoint would write them, onto the slide of a new deck and loads it.
    private async Task<PresentationDocument> LoadAsync(string shapes, string relationships = "")
    {
        using var ms = new MemoryStream();
        await Processor.SaveAsync(PptxFixtures.WithSlides(1), ms, cancellationToken: TestContext.Current.CancellationToken);

        await using (var zip = new ZipArchive(ms, ZipArchiveMode.Update, true))
        {
            await RewriteAsync(zip, SlidePart, root => root.Descendants(P + "spTree").Single().Add(Fragment(shapes).Elements()));
            await RewriteAsync(
                zip,
                SlideRels,
                root => root.Add(
                    XElement.Parse($"""<x xmlns="{root.Name.NamespaceName}">{relationships}</x>""").Elements()
                )
            );
        }

        return await Processor.LoadAsync(ms.ToArray(), cancellationToken: TestContext.Current.CancellationToken);
    }

    private static async Task RewriteAsync(ZipArchive zip, string name, Action<XElement> change)
    {
        var entry = zip.GetEntry(name)!;
        XDocument xml;
        await using (var stream = await entry.OpenAsync(TestContext.Current.CancellationToken))
            xml = XDocument.Load(stream);

        change(xml.Root!);
        entry.Delete();
        await using var target = await zip.CreateEntry(name).OpenAsync(TestContext.Current.CancellationToken);
        xml.Save(target);
    }

    // Saves, checks the file against the schema, and returns the bytes.
    private async Task<byte[]> SaveAsync(PresentationDocument doc)
    {
        using var ms = new MemoryStream();
        await Processor.SaveAsync(doc, ms, cancellationToken: TestContext.Current.CancellationToken);
        var bytes = ms.ToArray();

        using var package = DocumentFormat.OpenXml.Packaging.PresentationDocument.Open(new MemoryStream(bytes), false);
        new OpenXmlValidator(FileFormatVersions.Office2016).Validate(package, TestContext.Current.CancellationToken)
            .Select(static e => $"{e.Part?.Uri}{e.Path?.XPath}: {e.Description}")
            .ShouldBeEmpty();
        return bytes;
    }

    private static XElement Part(byte[] bytes, string name)
    {
        using var zip = new ZipArchive(new MemoryStream(bytes));
        using var stream = zip.GetEntry(name)!.Open();
        return XDocument.Load(stream).Root!;
    }

    private static List<XElement> Saved(byte[] bytes, XName name, string part = SlidePart) =>
        [.. Part(bytes, part).Descendants(name)];

    private static void ShouldMatch(XElement actual, XElement expected) =>
        XNode.DeepEquals(Normalized(actual), Normalized(expected)).ShouldBeTrue($"expected:\n{expected}\nbut was:\n{actual}");

    // Without namespace declarations and the difference between <a/> and <a></a>.
    private static XElement Normalized(XElement element) =>
        new(
            element.Name,
            element.Attributes().Where(static a => !a.IsNamespaceDeclaration),
            element.HasElements ? element.Elements().Select(Normalized) : element.Value.Length > 0 ? element.Value : null
        );

    private static XElement Source(string xml, XName name) =>
        Fragment(xml).Descendants(name).First();

    private static TextFrame Frame(PresentationDocument doc, int slide = 0) =>
        doc.Slides[slide].Shapes.OfType<AutoShape>().First().TextFrame;

    // ── Placeholders ──────────────────────────────────────────────────────────

    private const string FullNvPr =
        """
        <p:nvPr userDrawn="1">
          <p:ph type="title" idx="4" sz="half" orient="vert" hasCustomPrompt="1"/>
          <p:extLst><p:ext uri="{BB962C8B-B14F-4D97-AF65-F5344CB8AC3E}"><p14:modId xmlns:p14="http://schemas.microsoft.com/office/powerpoint/2010/main" val="1"/></p:ext></p:extLst>
        </p:nvPr>
        """;

    [Fact]
    public async Task PlaceholderReference_SurvivesResaveAndClone_OnEveryShapeKind()
    {
        var shapes = TextShape(FullNvPr, "<p:txBody><a:bodyPr/><a:p/></p:txBody>")
                     + """
                       <p:graphicFrame>
                         <p:nvGraphicFramePr><p:cNvPr id="3" name="Table"/><p:cNvGraphicFramePr/><p:nvPr><p:ph idx="1"/></p:nvPr></p:nvGraphicFramePr>
                         <p:xfrm><a:off x="0" y="0"/><a:ext cx="100" cy="100"/></p:xfrm>
                         <a:graphic><a:graphicData uri="http://schemas.openxmlformats.org/drawingml/2006/table">
                           <a:tbl><a:tblPr/><a:tblGrid><a:gridCol w="100"/></a:tblGrid><a:tr h="100"><a:tc><a:txBody><a:bodyPr/><a:p/></a:txBody><a:tcPr/></a:tc></a:tr></a:tbl>
                         </a:graphicData></a:graphic>
                       </p:graphicFrame>
                       <p:grpSp>
                         <p:nvGrpSpPr><p:cNvPr id="4" name="Group"/><p:cNvGrpSpPr/><p:nvPr userDrawn="1"/></p:nvGrpSpPr>
                         <p:grpSpPr/>
                       </p:grpSp>
                       """;
        var expected = Fragment(shapes).Descendants(P + "nvPr").ToList();

        await using var doc = await LoadAsync(shapes);
        doc.Slides.AddClone(doc.Slides[0]);
        var first = await SaveAsync(doc);
        var second = await SaveAsync(doc);

        foreach (var (bytes, part) in new[] { (first, SlidePart), (second, SlidePart), (first, "ppt/slides/slide2.xml") })
        {
            var actual = Saved(bytes, P + "nvPr", part).Skip(1).ToList(); // the first is the shape tree's own
            actual.Count.ShouldBe(expected.Count);
            for (var i = 0; i < expected.Count; i++)
                ShouldMatch(actual[i], expected[i]);
        }
    }

    [Fact]
    public async Task MediaReferences_AreDropped_ButThePlaceholderStays()
    {
        const string picture =
            """
            <p:pic>
              <p:nvPicPr><p:cNvPr id="2" name="Video"/><p:cNvPicPr/>
                <p:nvPr>
                  <p:ph type="pic" idx="2"/>
                  <a:videoFile r:link="rId8"/>
                  <p:extLst><p:ext uri="{DAA4B4D4-6D71-4841-9C94-3DE7FCFB9230}"><p14:media xmlns:p14="http://schemas.microsoft.com/office/powerpoint/2010/main" r:embed="rId9"/></p:ext></p:extLst>
                </p:nvPr>
              </p:nvPicPr>
              <p:blipFill/><p:spPr/>
            </p:pic>
            """;

        await using var doc = await LoadAsync(picture);
        var nvPr = Saved(await SaveAsync(doc), P + "nvPr").Last();

        ShouldMatch(nvPr, Source("""<p:nvPr><p:ph type="pic" idx="2"/></p:nvPr>""", P + "nvPr"));
    }

    [Fact]
    public async Task EditedPlaceholder_Wins()
    {
        await using var doc = await LoadAsync(TextShape(FullNvPr, "<p:txBody><a:bodyPr/><a:p/></p:txBody>"));
        var shape = doc.Slides[0].Shapes[0];

        shape.PlaceholderType = PlaceholderType.Body;
        shape.PlaceholderIndex = 7;
        var ph = Saved(await SaveAsync(doc), P + "ph").Single();
        (ph.Attribute("type")!.Value, ph.Attribute("idx")!.Value, ph.Attribute("sz")!.Value).ShouldBe(("body", "7", "half"));

        shape.PlaceholderType = PlaceholderType.None;
        Saved(await SaveAsync(doc), P + "ph").ShouldBeEmpty();
    }

    [Fact]
    public async Task NewPlaceholderShape_IsWritten_AndLeavesDefaultsToTheLayout()
    {
        var doc = PptxFixtures.WithSlides(1);
        var shape = doc.Slides[0].Shapes.AddTextBox(Emu.Zero, Emu.Zero, Emu.FromInches(1), Emu.FromInches(1));
        shape.PlaceholderType = PlaceholderType.Title;
        shape.TextFrame.Paragraphs.Add("title");

        var bytes = await SaveAsync(doc);

        Saved(bytes, P + "ph").Single().Attribute("type")!.Value.ShouldBe("title");
        Saved(bytes, A + "bodyPr").Single().HasAttributes.ShouldBeFalse();
        Saved(bytes, A + "bodyPr").Single().HasElements.ShouldBeFalse();
        Saved(bytes, A + "buNone").ShouldBeEmpty();
    }

    [Fact]
    public async Task ParagraphAddedToALoadedPlaceholder_KeepsTheInheritedBullet()
    {
        await using var doc = await LoadAsync(TextShape(FullNvPr, "<p:txBody><a:bodyPr/><a:p><a:r><a:t>a</a:t></a:r></a:p></p:txBody>"));
        Frame(doc).Paragraphs.Add("b");

        var bytes = await SaveAsync(doc);

        Saved(bytes, A + "t").Select(static t => t.Value).ShouldBe(["a", "b"]);
        Saved(bytes, A + "buNone").ShouldBeEmpty();
    }

    [Fact]
    public async Task ValuesSetToTheirDefault_OverrideWhatTheLayoutDefines()
    {
        await using var doc = await LoadAsync(TextShape(FullNvPr, "<p:txBody><a:bodyPr/><a:p><a:r><a:t>a</a:t></a:r></a:p></p:txBody>"));
        var frame = Frame(doc);
        frame.Paragraphs[0].Bullet.Type = BulletType.None;
        frame.Format.VerticalAnchor = TextAnchor.Top;
        frame.Format.Autofit = TextAutofit.None;
        frame.Format.MarginLeft = new TextFrameFormat().MarginLeft;
        frame.Format.WrapText = true;
        frame.Format.Direction = TextDirection.Horizontal;

        var bytes = await SaveAsync(doc);

        _ = Saved(bytes, A + "buNone").ShouldHaveSingleItem();
        ShouldMatch(
            Saved(bytes, A + "bodyPr").Single(),
            XElement.Parse($"""<a:bodyPr xmlns:a="{A}" wrap="square" anchor="t" lIns="91440" vert="horz"><a:noAutofit/></a:bodyPr>""")
        );
    }

    // ── Text ──────────────────────────────────────────────────────────────────

    [Fact]
    public async Task UneditedText_IsSavedAsLoaded()
    {
        var shapes = TextShape("<p:nvPr/>", RichBody);
        var expected = Source(shapes, P + "txBody");

        await using var doc = await LoadAsync(shapes);
        doc.Slides.AddClone(doc.Slides[0]);
        var first = await SaveAsync(doc);
        var second = await SaveAsync(doc);

        ShouldMatch(Saved(first, P + "txBody").Single(), expected);
        ShouldMatch(Saved(second, P + "txBody").Single(), expected);
        ShouldMatch(Saved(first, P + "txBody", "ppt/slides/slide2.xml").Single(), expected);

        await using var reloaded = await Processor.LoadAsync(first, cancellationToken: TestContext.Current.CancellationToken);
        ShouldMatch(Saved(await SaveAsync(reloaded), P + "txBody").Single(), expected);
    }

    [Fact]
    public async Task ClonedIntoAnotherPresentation_KeepsTheText()
    {
        var shapes = TextShape(FullNvPr, RichBody);
        await using var source = await LoadAsync(shapes);
        var target = PptxFixtures.WithSlides(0);
        target.Slides.AddClone(source.Slides[0]);

        var bytes = await SaveAsync(target);

        ShouldMatch(Saved(bytes, P + "txBody").Single(), Source(shapes, P + "txBody"));
        Saved(bytes, P + "ph").Single().Attribute("idx")!.Value.ShouldBe("4");
    }

    [Fact]
    public async Task EditedValues_Win_AndTheRestIsKept()
    {
        await using var doc = await LoadAsync(TextShape("<p:nvPr/>", RichBody));
        var frame = Frame(doc);
        frame.Format.VerticalAnchor = TextAnchor.Bottom;
        frame.Format.Autofit = TextAutofit.ResizeShape;
        var paragraph = frame.Paragraphs[0];
        paragraph.Alignment = TextAlignment.Center;
        paragraph.Bullet.Type = BulletType.Character;
        paragraph.Bullet.Character = "-";
        paragraph.Runs[0].Format.Bold = InheritableBool.True;
        paragraph.Runs[0].Format.Fill = new FillFormat();
        paragraph.Runs[0].Format.Fill!.SetSolid(ColorSpec.FromRgb(1, 2, 3));
        paragraph.Runs[1].Format.FontSizePoints = 14; // the line break

        var bytes = await SaveAsync(doc);

        var bodyPr = Saved(bytes, A + "bodyPr").Single();
        (bodyPr.Attribute("anchor")!.Value, bodyPr.Attribute("rot")!.Value, bodyPr.Attribute("vert")!.Value).ShouldBe(("b", "60000", "eaVert"));
        bodyPr.Elements().Select(static e => e.Name.LocalName).ShouldBe(["prstTxWarp", "spAutoFit", "scene3d"]);

        var pPr = Saved(bytes, A + "pPr").First();
        (pPr.Attribute("algn")!.Value, pPr.Attribute("defTabSz")!.Value).ShouldBe(("ctr", "457200"));
        pPr.Elements().Select(static e => e.Name.LocalName).ShouldBe(["spcBef", "buFont", "buChar", "tabLst"]);

        var rPr = Saved(bytes, A + "rPr");
        (rPr[0].Attribute("b")!.Value, rPr[0].Attribute("kern")!.Value, rPr[0].Attribute("lang")!.Value).ShouldBe(("1", "1200", "de-DE"));
        rPr[0].Elements().Select(static e => e.Name.LocalName).ShouldBe(["solidFill", "highlight", "latin", "sym"]);
        (rPr[1].Attribute("sz")!.Value, rPr[1].Attribute("lang")!.Value).ShouldBe(("1400", "de-DE"));
    }

    [Fact]
    public async Task FindAndReplace_KeepsTheRunProperties()
    {
        var shapes = TextShape("<p:nvPr/>", RichBody);
        await using var doc = await LoadAsync(shapes);
        Frame(doc).ReplaceText("World", "there").ShouldBe(1);

        var run = Saved(await SaveAsync(doc), A + "r").First();

        run.Element(A + "t")!.Value.ShouldBe("Hello there");
        ShouldMatch(run.Element(A + "rPr")!, Source(shapes, A + "rPr"));
    }

    [Fact]
    public async Task FieldOfUnmodelledType_BecomesText_WhenEdited()
    {
        await using var doc = await LoadAsync(TextShape("<p:nvPr/>", RichBody));
        Saved(await SaveAsync(doc), A + "fld").Single().Attribute("type")!.Value.ShouldBe("datetime4");

        Frame(doc).Paragraphs[0].Runs[2].Text = "tomorrow";

        var bytes = await SaveAsync(doc);

        Saved(bytes, A + "fld").ShouldBeEmpty();
        Saved(bytes, A + "t").Select(static t => t.Value).ShouldContain("tomorrow");
    }

    [Fact]
    public async Task TableCell_KeepsItsBodyPropertiesAndListStyle()
    {
        const string body = """<a:txBody><a:bodyPr wrap="none"/><a:lstStyle><a:lvl1pPr algn="r"/></a:lstStyle><a:p><a:r><a:t>x</a:t></a:r></a:p></a:txBody>""";
        var table =
            $"""
             <p:graphicFrame>
               <p:nvGraphicFramePr><p:cNvPr id="3" name="Table"/><p:cNvGraphicFramePr/><p:nvPr/></p:nvGraphicFramePr>
               <p:xfrm><a:off x="0" y="0"/><a:ext cx="100" cy="100"/></p:xfrm>
               <a:graphic><a:graphicData uri="http://schemas.openxmlformats.org/drawingml/2006/table">
                 <a:tbl><a:tblPr/><a:tblGrid><a:gridCol w="100"/></a:tblGrid><a:tr h="100"><a:tc>{body}<a:tcPr/></a:tc></a:tr></a:tbl>
               </a:graphicData></a:graphic>
             </p:graphicFrame>
             """;

        await using var doc = await LoadAsync(table);
        doc.Slides.AddClone(doc.Slides[0]);
        var bytes = await SaveAsync(doc);

        ShouldMatch(Saved(bytes, A + "txBody").Single(), Source(table, A + "txBody"));
        ShouldMatch(Saved(bytes, A + "txBody", "ppt/slides/slide2.xml").Single(), Source(table, A + "txBody"));
    }

    [Fact]
    public async Task Insets_AreWrittenUnderTheirSchemaNames()
    {
        var doc = PptxFixtures.WithSlides(1);
        var frame = doc.Slides[0].Shapes.AddTextBox(Emu.Zero, Emu.Zero, Emu.FromInches(1), Emu.FromInches(1)).TextFrame;
        (frame.Format.MarginLeft, frame.Format.MarginRight, frame.Format.MarginTop, frame.Format.MarginBottom) = (new Emu(1), new Emu(2), new Emu(3), new Emu(4));

        var bodyPr = Saved(await SaveAsync(doc), A + "bodyPr").Single();

        new[] { "lIns", "rIns", "tIns", "bIns" }.Select(n => bodyPr.Attribute(n)?.Value).ShouldBe(["1", "2", "3", "4"]);
    }

    [Theory, InlineData("lIns"), InlineData("marL")] // marL: as earlier versions of this library saved it
    public async Task LoadedInset_IsReadAndSavedUnderItsSchemaName(string attribute)
    {
        await using var doc = await LoadAsync(TextShape("<p:nvPr/>", $"""<p:txBody><a:bodyPr {attribute}="5"/><a:p/></p:txBody>"""));

        Frame(doc).Format.MarginLeft.Value.ShouldBe(5);
        ShouldMatch(Saved(await SaveAsync(doc), A + "bodyPr").Single(), Source("""<a:bodyPr lIns="5"/>""", A + "bodyPr"));
    }

    [Fact]
    public async Task NewBulletAndSpacing_FollowTheSchemaOrder()
    {
        var doc = PptxFixtures.WithSlides(1);
        var paragraph = doc.Slides[0].Shapes.AddTextBox(Emu.Zero, Emu.Zero, Emu.FromInches(1), Emu.FromInches(1)).TextFrame.Paragraphs.Add("x");
        paragraph.SpaceBeforePoints = 1;
        paragraph.SpaceAfterPoints = 2;
        paragraph.Spacing = LineSpacing.Double;
        paragraph.Bullet.Type = BulletType.Character;
        paragraph.Bullet.Character = "-";
        paragraph.Bullet.Font = "Arial";
        paragraph.Bullet.Color = ColorSpec.FromRgb(1, 2, 3);
        paragraph.Bullet.SizePercent = 80;

        var bytes = await SaveAsync(doc); // validates the order

        Saved(bytes, A + "pPr").Single().Elements().Select(static e => e.Name.LocalName)
            .ShouldBe(["lnSpc", "spcBef", "spcAft", "buClr", "buSzPct", "buFont", "buChar"]);
    }

    // ── Hyperlinks ────────────────────────────────────────────────────────────

    [Theory, InlineData(false), InlineData(true)]
    public async Task RunHyperlinks_PointAtTheirTargets(bool clone)
    {
        const string body =
            """
            <p:txBody><a:bodyPr/><a:p><a:r>
              <a:rPr><a:hlinkClick r:id="rId7" action="ppaction://hlinkfile" highlightClick="1"/><a:hlinkMouseOver r:id="rId8"/></a:rPr>
              <a:t>x</a:t>
            </a:r></a:p></p:txBody>
            """;
        const string type = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/hyperlink";
        await using var doc = await LoadAsync(
            TextShape("<p:nvPr/>", body),
            $"""<Relationship Id="rId7" Type="{type}" Target="http://click.test/" TargetMode="External"/><Relationship Id="rId8" Type="{type}" Target="http://hover.test/" TargetMode="External"/>"""
        );
        var part = SlidePart;
        if (clone)
        {
            doc.Slides.AddClone(doc.Slides[0]);
            part = "ppt/slides/slide2.xml";
        }

        var bytes = await SaveAsync(doc);

        var targets = Part(bytes, part.Replace("slides/", "slides/_rels/") + ".rels").Elements()
            .ToDictionary(static r => r.Attribute("Id")!.Value, static r => r.Attribute("Target")!.Value);
        var click = Saved(bytes, A + "hlinkClick", part).Single();
        targets[click.Attribute(R + "id")!.Value].ShouldBe("http://click.test/");
        click.Attribute("highlightClick")!.Value.ShouldBe("1");
        targets[Saved(bytes, A + "hlinkMouseOver", part).Single().Attribute(R + "id")!.Value].ShouldBe("http://hover.test/");
    }
}
